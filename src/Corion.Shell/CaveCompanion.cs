using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The caveman friend (2 Dec 2026): off until it is turned on in Settings → Appearance. He stands on the bottom edge of the
/// window, can be picked up and dropped, murmurs when touched, and sharpens his axe by the fire while an agent works.
/// Left alone he sits, then sleeps. He has his own small window because nothing can be drawn over a web page.
/// It never takes the keyboard, and draws nothing new while he sleeps (one drawing a second).
/// </summary>
internal sealed class CaveCompanion : Window
{
    private enum Mood { Stand, Look, Wave, Walk, Jump, Sit, Sleep, Work, Held, Fall, Dazed, Land, Glad }
    private const double StageWidth = 236, StageHeight = 214, Floor = 204;
    private static readonly string[] Murmurs = ["Mmrh?", "Hrm hrm.", "Ooga.", "Ugh. Friend.", "Fire warm.", "Hunt soon?", "Mmm. Mammoth.", "Grrmh.", "Heh heh.", "You. Good."];
    private static readonly Brush Paper = CorionStyledWindow.Frozen("#F2EFE5C8"), Writing = CorionStyledWindow.Frozen("#241A12");

    private readonly MainWindow shell;
    private readonly CaveStage stage;
    private readonly DispatcherTimer mind = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    // In the air he moves once per screen frame. A 15 ms timer really fired every ~31 ms (Windows' timer steps) and
    // crowded out mouse moves (2 Dec 2026). Only on while he is held or flying.
    private readonly FrameClock air;
    private sealed class FrameClock(Action step)
    {
        private bool on;
        internal void Start() { if (on) return; on = true; CompositionTarget.Rendering += Frame; }
        internal void Stop() { if (!on) return; on = false; CompositionTarget.Rendering -= Frame; }
        private void Frame(object? sender, EventArgs e) => step();
    }
    private readonly Random chance = new();
    private readonly double size;
    private Mood mood = Mood.Stand;
    private long since = Environment.TickCount64, touched = Environment.TickCount64, next;
    private string said = "";
    private long saidUntil;
    private bool left, working, asking;
    private double place = .86;
    private Point grab; private bool pressed, dragging;
    // His body in the air: where his middle is on the desktop (this window's units), how fast he flies and turns.
    private Vector speed; private double angle, turning, swing, swingSpeed;
    private readonly Queue<(long At, Point Spot)> trail = new();
    private long lastStep; private Vector handSpeed;

    internal CaveCompanion(MainWindow owner, string sizeName, int furs)
    {
        shell = owner; Owner = owner; Title = "Caveman friend";
        size = sizeName == "small" ? .42 : sizeName == "big" ? .78 : .58;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Focusable = false; Width = StageWidth; Height = StageHeight;
        stage = new CaveStage(StageWidth, StageHeight, Floor, Draw, null) { ManScale = size, Furs = furs > 0 && furs < CaveStage.Wardrobe.Length ? CaveStage.Wardrobe[furs] : null };
        // Only he and his bubble catch the pointer; everything else lets clicks through to the page.
        var body = new Border { Background = Brushes.Transparent, Width = 120 * size, Height = 158 * size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, StageHeight - Floor), Cursor = Cursors.Hand, ToolTip = null };
        AutomationProperties.SetName(body, "Caveman friend");
        Content = new Grid { Children = { stage, body } };
        body.MouseLeftButtonDown += Press; body.MouseMove += Drag; body.MouseLeftButtonUp += Release; body.LostMouseCapture += (_, _) => { if (pressed) LetGo(); };
        body.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(); };
        try { if (double.TryParse(File.ReadAllText(PlaceFile), NumberStyles.Float, CultureInfo.InvariantCulture, out var kept) && kept is >= 0 and <= 1) place = kept; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 /* never active */ | 0x80 /* not in Alt+Tab */);
        };
        air = new FrameClock(Drift); mind.Tick += (_, _) => Think();
        Loaded += (_, _) => { Settle(); mind.Start(); Think(); };
        Closed += (_, _) => { mind.Stop(); air.Stop(); stage.Moving = false; };
    }

    private static string PlaceFile => ProfilePaths.FilePath("companion.txt");
    private static bool Motion => ShellMotion.Enabled;

    // ---------- where he stands ----------

    private Rect Ground()
    {
        // The bottom edge of the browser window, in this window's units.
        var corner = shell.PointToScreen(new Point(0, 0)); var far = shell.PointToScreen(new Point(shell.ActualWidth, shell.ActualHeight));
        var back = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return new Rect(back.Transform(corner), back.Transform(far));
    }

    /// <summary>Back on the floor where he was, after the browser window moved or changed size.</summary>
    internal void Settle()
    {
        if (dragging || mood is Mood.Held or Mood.Fall || !shell.IsVisible || PresentationSource.FromVisual(shell) is null) return;
        var ground = Ground();
        Left = ground.Left + place * Math.Max(0, ground.Width - Width);
        Top = ground.Bottom - Height + 4;
    }

    private void KeepPlace()
    {
        var ground = Ground();
        place = Math.Clamp((Left - ground.Left) / Math.Max(1, ground.Width - Width), 0, 1);
    }

    // ---------- what he does ----------

    private void Be(Mood to) { mood = to; since = Environment.TickCount64; stage.Tick = 0; stage.Moving = Motion && to is not (Mood.Sleep or Mood.Sit or Mood.Held or Mood.Fall); stage.Redraw(); }
    private void Say(string words, int milliseconds = 2600) { said = words; saidUntil = Environment.TickCount64 + milliseconds; stage.Redraw(); }
    private double In => (Environment.TickCount64 - since) / 1000.0;

    private void Think()
    {
        var now = Environment.TickCount64;
        var away = !shell.IsActive && !working;
        if (saidUntil != 0 && now > saidUntil) { said = ""; saidUntil = 0; stage.Redraw(); }
        if (mood is Mood.Held or Mood.Fall) return;

        var (busy, waiting) = MainWindow.HuntingState();
        if (busy && !working) { working = true; asking = false; Say("Me work."); Be(Mood.Work); return; }
        if (!busy && working) { working = asking = false; touched = now; Say("Done!", 5000); Be(Mood.Glad); return; }
        if (working)
        {
            if (waiting && !asking) { asking = true; Say("Need your yes.", 60000); }
            else if (!waiting && asking) { asking = false; said = ""; saidUntil = 0; }
            return;
        }
        if (mood is Mood.Jump or Mood.Land && In > .9 || mood is Mood.Wave or Mood.Look && In > 2.6 || mood == Mood.Glad && In > 4 || mood == Mood.Dazed && In > 2.2 || mood == Mood.Walk && In > 3) Be(Mood.Stand);
        var alone = (now - touched) / 1000.0;
        if (alone > 150 && mood is Mood.Sit or Mood.Stand && alone > 150) { if (mood != Mood.Sleep) Be(Mood.Sleep); }
        else if (alone > 45 && mood is Mood.Stand) Be(Mood.Sit);
        if (mood == Mood.Sleep) { stage.Tick += 2; stage.Redraw(); return; } // one drawing a second: only the Zs move
        if (mood == Mood.Sit && alone > 150) { Be(Mood.Sleep); return; }
        if (mood != Mood.Stand || away || now < next) return;
        next = now + 6000 + chance.Next(9000);
        switch (chance.Next(6))
        {
            case 0: Be(Mood.Jump); break;
            case 1: case 2: left = place > .8 || place > .15 && chance.Next(2) == 0; Be(Mood.Walk); break;
            case 3: Be(Mood.Wave); break;
            default: Be(Mood.Look); break;
        }
    }

    // ---------- being touched, picked up and dropped ----------

    private Matrix ToUnits => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    /// <summary>Where his scruff is inside this window while he hangs: that point stays under the pointer.</summary>
    private Point Scruff => new(StageWidth / 2 - 6 * size, Floor - 118 * size);
    /// <summary>The back of his collar in the hanging pose (his own drawing units): the point that hangs from the hand.
    /// It was (-6, -118), which is empty air above his head in that pose; measured from the picture (2 Dec 2026).</summary>
    private static readonly Point Collar = new(-2, -78);

    private void Press(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        pressed = true; dragging = false; grab = PointToScreen(e.GetPosition(this)); air.Stop(); trail.Clear();
        ((UIElement)sender).CaptureMouse();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
        var at = PointToScreen(e.GetPosition(this));
        if (!dragging && (at - grab).Length < 5) return;
        if (!dragging) PickUp();
        Carry(ToUnits.Transform(at));
    }

    // Picked up by the back of his furs: he hangs from that point and swings like a pendulum.
    private void PickUp()
    {
        dragging = true; touched = Environment.TickCount64; speed = default; angle = turning = 0; swing = swingSpeed = 0; handSpeed = default;
        Say(chance.Next(2) == 0 ? "Hey! Furs!" : "Put down!", 1200); Be(Mood.Held); lastStep = Environment.TickCount64; air.Start();
    }

    private void Carry(Point hand)
    {
        MoveTo(hand.X - Scruff.X, hand.Y - Scruff.Y);
        var now = Environment.TickCount64; trail.Enqueue((now, hand));
        while (trail.Count > 2 && now - trail.Peek().At > 110) trail.Dequeue();
    }

    /// <summary>How fast the hand moved over the last tenth of a second, in units a second.</summary>
    private Vector HandSpeed()
    {
        if (trail.Count < 2) return default;
        var first = trail.Peek(); var last = trail.Last(); var time = (last.At - first.At) / 1000.0;
        if (time < .012 || Environment.TickCount64 - last.At > 90) return default; // the hand had stopped
        var thrown = (last.Spot - first.Spot) / time;
        return thrown.Length > 4200 ? thrown * (4200 / thrown.Length) : thrown;
    }

    private void Release(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!pressed) return;
        var wasDrag = dragging;
        LetGo(); ((UIElement)sender).ReleaseMouseCapture();
        if (!wasDrag) Touch();
    }

    private void LetGo()
    {
        pressed = false;
        if (!dragging) return;
        dragging = false;
        Throw(HandSpeed());
    }

    private void Throw(Vector with)
    {
        // From hanging to flying: his middle keeps the hand's speed, and the swing he had becomes a tumble.
        speed = with; angle = swing; turning = Math.Clamp(swingSpeed * .6 + with.X * .22, -1100, 1100);
        if (with.Length > 1500) Say("WAAAH!", 1500);
        if (!Motion) { air.Stop(); angle = 0; Be(Mood.Stand); Settle(); KeepPlace(); SavePlace(); return; }
        flying = new Point(Left, Top); Be(Mood.Fall); lastStep = Environment.TickCount64; air.Start();
    }
    // Where the window is in the air, unrounded: the window itself only moves in whole pixels.
    private Point flying;

    private void SavePlace() { try { File.WriteAllText(PlaceFile, place.ToString("0.###", CultureInfo.InvariantCulture)); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }

    internal int Steps, Moves; internal double StepMilliseconds, MoveMilliseconds;
    private void Drift()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); DriftStep(); Steps++; StepMilliseconds += clock.Elapsed.TotalMilliseconds;
    }

    private void DriftStep()
    {
        var now = Environment.TickCount64; var time = Math.Clamp((now - lastStep) / 1000.0, .004, .04); lastStep = now;
        if (mood == Mood.Held)
        {
            // A pendulum hung from the hand: gravity pulls him straight, the hand's acceleration swings him.
            var hand = HandSpeed(); var pull = (hand - handSpeed) / time; handSpeed = hand;
            pull = new Vector(Math.Clamp(pull.X, -30000, 30000), Math.Clamp(pull.Y, -9000, 9000));
            var radians = swing * Math.PI / 180; const double reach = 95;
            var force = -((2600 - pull.Y * .25) / reach) * Math.Sin(radians) - pull.X * .34 / reach * Math.Cos(radians);
            swingSpeed += force * 180 / Math.PI * time; swingSpeed *= Math.Exp(-2.6 * time); swing = Math.Clamp(swing + swingSpeed * time, -115, 115);
            if (Math.Abs(swing) >= 115) swingSpeed *= -.3;
            if (trail.Count > 0 && now - trail.Last().At > 120) { var rest = trail.Last().Spot; trail.Clear(); trail.Enqueue((now, rest)); }
            stage.Tick++; stage.Redraw(); return;
        }
        if (mood != Mood.Fall) { air.Stop(); return; }
        var ground = Ground(); var floor = ground.Bottom - Height + 4; var slack = StageWidth / 2 - 24 * size;
        speed.Y += 2600 * time; speed *= Math.Exp(-.22 * time);
        var x = flying.X + speed.X * time; var y = flying.Y + speed.Y * time; angle += turning * time;
        // The window's sides are walls; the top is open sky and he comes back down.
        if (x < ground.Left - slack) { x = ground.Left - slack; Wall(); }
        else if (x > ground.Right - Width + slack) { x = ground.Right - Width + slack; Wall(); }
        void Wall() { if (Math.Abs(speed.X) > 900) Say("Bonk.", 1100); speed.X *= -.2; turning *= -.6; }
        var landed = y >= floor; if (landed) y = floor;
        flying = new Point(x, y); MoveSoon(x, y);
        if (landed)
        {
            var hit = speed.Y;
            if (hit > 260) { speed.Y = -hit * .38; speed.X *= .78; turning = turning * .5 + speed.X * .12; if (hit > 1500) { hardHit = true; Say("OOF!", 1500); } }
            else
            {
                // On the floor: he slides, rolls upright and stops.
                speed.Y = 0; speed.X *= Math.Exp(-5.5 * time); var upright = Math.Round(angle / 360) * 360;
                angle += (upright - angle) * Math.Min(1, 9 * time); turning = 0;
                if (Math.Abs(speed.X) < 24 && Math.Abs(upright - angle) < 4)
                {
                    air.Stop(); moveTo = null; MoveTo(flying.X, flying.Y); angle = 0; speed = default; touched = now; KeepPlace(); SavePlace(); Be(hardHit ? Mood.Dazed : Mood.Land); hardHit = false; return;
                }
            }
        }
        stage.Tick++; stage.Redraw();
    }
    private bool hardHit;

    internal void Touch()
    {
        var asleep = mood == Mood.Sleep;
        touched = Environment.TickCount64;
        if (asking || mood == Mood.Glad && said == "Done!") { shell.ShowWorkingHunt(); return; }
        Say(working ? "Axe not sharp yet." : asleep ? "Hmmh? Awake." : Murmurs[chance.Next(Murmurs.Length)]);
        if (shell.CompanionVoice) CaveVoice.Murmur(chance.Next(4));
        if (!working) Be(asleep ? Mood.Look : Mood.Jump);
    }

    private void OpenMenu()
    {
        touched = Environment.TickCount64;
        shell.Activate();
        // Placed against the browser window: that is where its colours and corners come from.
        var menu = new ContextMenu { Style = (Style)shell.FindResource("TabMenuStyle"), Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint, PlacementTarget = shell, MinWidth = 264 };
        var face = new CaveStage(52, 52, 78, scene => scene.Man(CavePoses.Stand(CaveTool.None), 25, 0, false, .62), null) { Moving = false, ManScale = .62, Furs = stage.Furs };
        var round = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = CaveStage.Wall("bhimbetka-hunt.jpg"), ClipToBounds = true, Clip = new EllipseGeometry(new Point(23, 23), 23, 23), Child = face };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
        head.Children.Add(round);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 0, 0) };
        TextBlock Line(string text, double at, string brush, FontWeight weight) { var line = new TextBlock { Text = text, FontSize = at, FontWeight = weight }; line.SetResourceReference(TextBlock.ForegroundProperty, brush); return line; }
        words.Children.Add(Line("Caveman friend", 14, "ChromeText", FontWeights.SemiBold));
        words.Children.Add(Line(working ? asking ? "Waits for your yes" : "Sharpens his axe" : mood switch { Mood.Sleep => "Asleep", Mood.Sit => "Sits by the fire", _ => "Looks around" }, 12, "ChromeSecondaryText", FontWeights.Normal));
        head.Children.Add(words);
        menu.Items.Add(new MenuItem { Header = head, IsHitTestVisible = false, Focusable = false, Style = (Style)shell.FindResource("TabMenuItemStyle"), Padding = new Thickness(-20, 0, 8, 0) });
        void Line_() => menu.Items.Add(new Separator { Style = (Style)shell.FindResource("AppMenuSeparatorStyle") });
        void Add(string label, string drawing, Action run, bool enabled = true)
        {
            var icon = new Path { Data = Geometry.Parse(drawing), Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            icon.SetResourceReference(Shape.StrokeProperty, "ChromeSecondaryText");
            var item = new MenuItem { Header = label, Icon = icon, IsEnabled = enabled, Style = (Style)shell.FindResource("TabMenuItemStyle") };
            item.Click += (_, _) => run(); menu.Items.Add(item);
        }
        Line_();
        Add(shell.CompanionHasAgent ? "Give him a task…" : "Connect an agent…", "M4,20 L18,6 M13,4 L20,4 L20,11 M4,20 L5,15 M4,20 L9,19", () => shell.OpenCompanionTask(this));
        if (working) Add("Show what he's doing", "M2,12 C6,5 18,5 22,12 C18,19 6,19 2,12 Z M9,12 A3,3 0 1 1 15,12 A3,3 0 1 1 9,12", shell.ShowWorkingHunt);
        Line_();
        Add("Jump", "M12,20 L12,5 M6,11 L12,5 L18,11", () => Be(Mood.Jump), !working);
        Add("Sit down", "M4,20 L20,20 M8,20 C8,15 16,15 16,20 M12,14 C9,10 13,8 12,4 C16,8 15,11 12,14", () => Be(Mood.Sit), !working);
        Add("Sleep", "M20,14 A8,8 0 0 1 10,4 A8,8 0 1 0 20,14 Z", () => { touched = Environment.TickCount64 - 200_000; Be(Mood.Sleep); }, !working);
        Line_();
        Add("His settings", "M4,7 L13,7 M17,7 L20,7 M4,17 L7,17 M11,17 L20,17 M15,4.5 L15,9.5 M9,14.5 L9,19.5", shell.OpenCompanionSettings);
        Add("Send him home", "M4,12 L12,5 L20,12 M6,10.5 L6,20 L18,20 L18,10.5", shell.SendCompanionHome);
        menu.IsOpen = true;
    }

    internal void TaskGiven() { touched = Environment.TickCount64; Say("Me go.", 1600); Be(Mood.Jump); }

    // ---------- the drawing ----------

    private void Draw(CaveStage scene)
    {
        var middle = StageWidth / 2; var tick = scene.Tick;
        switch (mood)
        {
            case Mood.Look: scene.Man(CavePoses.Look(tick % 12 < 6), middle, 0, left); break;
            case Mood.Wave: scene.Man(CavePoses.Wave(scene.Two % 4 < 2), middle); break;
            case Mood.Walk:
                var run = CavePoses.Run(CaveTool.Club);
                scene.Man(run[scene.Two % run.Length], middle, 0, left);
                if (IsLoaded && tick > 0) { var ground = Ground(); Left = Math.Clamp(Left + (left ? -4 : 4), ground.Left, Math.Max(ground.Left, ground.Right - Width)); KeepPlace(); }
                break;
            case Mood.Jump: scene.Man(tick is < 2 or > 8 ? CavePoses.CheerCrouch() : CavePoses.Cheer(), middle, tick is < 2 or > 8 ? 0 : Math.Sin((tick - 2) / 6.0 * Math.PI) * 46 * size); break;
            case Mood.Glad: scene.Man(tick % 8 < 4 ? CavePoses.CheerCrouch() : CavePoses.Cheer(), middle, tick % 8 < 4 ? 0 : 12 * size); break;
            case Mood.Sit: scene.Man(CavePoses.Kneel(24, 30, CaveTool.None), middle - 22 * size); scene.Fire(middle + 42 * size, .42 * size / .58, .45); break;
            case Mood.Sleep:
                scene.Man(CavePoses.Slump(), middle - 16 * size); scene.Fire(middle + 46 * size, .42 * size / .58, .16);
                for (var k = 0; k < 3; k++)
                {
                    var life = (tick / 10.0 + k / 3.0) % 1;
                    scene.Add(new Path { Data = Geometry.Parse("M0,0 L9,0 L0,11 L9,11"), Stroke = CaveStage.Cream, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, Opacity = Motion ? 1 - life : .8, RenderTransform = new ScaleTransform(.6 + life * .6, .6 + life * .6) }, middle + 6 + life * 26, Floor - 96 * size - life * 46);
                }
                break;
            case Mood.Work: DrawWork(scene, middle); break;
            case Mood.Held: Body(scene, HangingPicture(tick), Scruff, Collar, swing); DrawGrip(scene); break;
            case Mood.Fall: Body(scene, speed.Length > 500 ? FlyingPicture(tick / 5) : HangingPicture(tick), new Point(middle, Floor - 66 * size), new Point(0, -66), angle); break;
            case Mood.Dazed:
                scene.Man(CavePoses.Slump(), middle - 10 * size);
                for (var k = 0; k < 3; k++) { var around = tick / 4.0 + k * 2.1; scene.Add(new Path { Data = Geometry.Parse("M0,5 C0,0 8,0 8,5 C8,9 2,9 2,5"), Stroke = CaveStage.Cream, StrokeThickness = 1.8 }, middle + Math.Cos(around) * 22 * size - 4, Floor - (100 - Math.Sin(around) * 5) * size); }
                break;
            case Mood.Land: scene.Man(tick < 4 ? CavePoses.CheerCrouch() : CavePoses.Stand(), middle); if (tick < 5) for (var k = 0; k < 6; k++) scene.Add(new Ellipse { Width = 7, Height = 5, Fill = CaveStage.StoneGrey, Opacity = .7 - tick * .13 }, middle + (k - 2.5) * (16 + tick * 5) * size - 3, Floor - 4 - tick * 2); break;
            default: scene.Man(tick % 60 < 54 ? CavePoses.Stand() : CavePoses.Look(false), middle, 0, left); break;
        }
        if (said.Length > 0) DrawWords(scene, middle);
    }

    /// <summary>Held by the back of his furs: bent a little forward, arms and legs straight down, trailing the swing.</summary>
    private static CavePose Hanging(double lag, double kick) =>
        new() { Tool = CaveTool.None, Lean = 16, Head = 26, BackArm = 2 + lag * .7, BackElbow = 5, FrontArm = 10 + lag, FrontElbow = 6, BackLeg = -6 + lag * .8 + kick, BackKnee = -6, FrontLeg = 5 + lag - kick, FrontKnee = -8 };

    // Drawing the detailed caveman takes about 15 ms; in the air he is drawn every 15 ms. So each picture is made once and
    // kept: the swing's lag in 4-degree steps, the kick in whole degrees (at most about 160 small pictures), the flying poses.
    private readonly Dictionary<(int Kind, int A, int B), ImageSource> pictures = [];
    private ImageSource Kept((int, int, int) key, Func<CavePose> pose)
    {
        if (pictures.TryGetValue(key, out var made)) return made;
        made = stage.Picture(pose()); if (made.CanFreeze) made.Freeze();
        return pictures[key] = made;
    }
    private ImageSource HangingPicture(int tick)
    {
        var lag = (int)Math.Round(Math.Clamp(-swingSpeed * .05, -34, 34) / 4) * 4; var kick = (int)Math.Round(Math.Sin(tick / 5.0) * 4);
        return Kept((0, lag, kick), () => Hanging(lag, kick));
    }
    private ImageSource FlyingPicture(int frame)
    {
        var count = CavePoses.Flee().Length; var index = frame % count;
        return Kept((1, index, 0), () => CavePoses.Flee()[index]);
    }

    /// <summary>The whole figure, with one point of his body fixed in the scene and turned around it.</summary>
    private void Body(CaveStage scene, ImageSource picture, Point at, Point held, double degrees)
    {
        var art = new Image { Source = picture, Width = CaveMan.Frame.Width * size, Height = CaveMan.Frame.Height * size, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        var x = (held.X - CaveMan.Frame.Left) * size; var y = (held.Y - CaveMan.Frame.Top) * size;
        art.RenderTransform = new RotateTransform(degrees, x, y);
        scene.Add(art, at.X - x, at.Y - y);
    }

    private void DrawGrip(CaveStage scene)
    {
        // The pinch of fur between the fingers.
        var fur = stage.Furs?.Fur ?? CaveMan.Fur; var mark = stage.Furs?.Mark ?? CaveMan.FurMark;
        scene.Add(new Path { Data = Geometry.Parse("M0,16 L7,0 L11,3 L15,0 L22,17 L15,13 L11,17 L7,13 Z"), Fill = fur, Stroke = mark, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, RenderTransform = new TransformGroup { Children = { new ScaleTransform(size * 1.1, size * 1.1), new RotateTransform(swing * .5, 11 * size, 0) } } }, Scruff.X - 12 * size, Scruff.Y - 3 * size);
    }

    // By the fire, axe across a flat stone; every stroke throws sparks.
    private void DrawWork(CaveStage scene, double middle)
    {
        double k = size / .58;
        scene.Fire(middle + 66 * k, .62 * k, .95);
        scene.Add(new Ellipse { Width = 36 * k, Height = 14 * k, Fill = CaveStage.StoneGrey, Stroke = CaveStage.Dark, StrokeThickness = 1 }, middle + 6 * k, Floor - 14 * k);
        var stroke = scene.Two % 4; var slide = stroke switch { 0 => -5, 1 => 1, 2 => 6, _ => 1 } * k;
        var axe = new Canvas { RenderTransform = new TransformGroup { Children = { new ScaleTransform(k, k), new RotateTransform(10) } } };
        axe.Children.Add(new Path { Data = Geometry.Parse("M0,16 L44,16"), Stroke = CaveMan.Wood, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        axe.Children.Add(new Path { Data = Geometry.Parse("M34,14 C32,4 40,0 50,3 C53,10 53,20 49,27 C42,28 35,26 35,18 Z"), Fill = CorionStyledWindow.Frozen("#B7B1A6"), Stroke = CaveStage.Dark, StrokeThickness = 1.2 });
        axe.Children.Add(new Path { Data = Geometry.Parse("M36,11 L42,20 M42,11 L36,20"), Stroke = CaveStage.OchreDark, StrokeThickness = 2 });
        scene.Man(CavePoses.Kneel(stroke switch { 0 => 58, 1 => 66, 2 => 76, _ => 66 }, 26, CaveTool.None), middle - 32 * k);
        scene.Add(axe, middle - 8 * k + slide, Floor - 42 * k);
        if (stroke is 2) for (var s = 0; s < 6; s++) scene.Add(new Ellipse { Width = 2.6, Height = 2.6, Fill = s % 2 == 0 ? CaveStage.FlameCore : CaveStage.Ember }, middle + 24 * k + Math.Cos(s * 1.1) * (8 + s * 2) * k, Floor - 20 * k - Math.Abs(Math.Sin(s * 1.7)) * 18 * k);
    }

    private void DrawWords(CaveStage scene, double middle)
    {
        var words = new TextBlock { Text = said, Foreground = Writing, FontFamily = CorionStyledWindow.UiFont, FontSize = 13, FontWeight = FontWeights.SemiBold };
        var bubble = new Border { Child = words, Background = Paper, CornerRadius = new CornerRadius(10), Padding = new Thickness(11, 5, 11, 6) };
        bubble.Measure(new Size(StageWidth, 100));
        var wide = bubble.DesiredSize.Width; var high = bubble.DesiredSize.Height;
        var tall = mood is Mood.Work or Mood.Sit or Mood.Sleep ? 108 : mood == Mood.Jump ? 190 : 138;
        var top = Math.Max(0, Floor - tall * size - high - 12);
        scene.Add(new Path { Data = Geometry.Parse("M0,0 L12,0 L5,9 Z"), Fill = Paper }, middle - 4, top + high - 1);
        scene.Add(bubble, Math.Clamp(middle - wide / 2, 0, StageWidth - wide), top);
    }

#if DEBUG
    internal FrameworkElement ForPicture(string name, int tick)
    {
        mood = Enum.Parse<Mood>(name); if (mood == Mood.Held) { swing = tick * 9 - 30; swingSpeed = tick * 60 - 200; } if (mood == Mood.Fall) { angle = tick * 24; speed = new Vector(900, -300); }
        said = mood switch { Mood.Work => "Need your yes.", Mood.Glad => "Done!", Mood.Jump => "Ooga.", _ => "" };
        var content = (FrameworkElement)Content; Content = null; stage.Moving = false; stage.Tick = tick; stage.Redraw();
        return new Border { Background = CorionStyledWindow.Frozen("#2A3A4A"), Child = content };
    }
    internal string ForTest => mood + " said=" + said + " at " + (int)Left + "," + (int)Top + " place=" + place.ToString("0.00", CultureInfo.InvariantCulture);
    internal void TestAlone(int seconds) { touched = Environment.TickCount64 - seconds * 1000L; Think(); }
    internal void TestThrow(double x, double y, double vx, double vy) { dragging = false; Left = x; Top = y; Be(Mood.Held); Throw(new Vector(vx, vy)); }
    internal void TestCarry(Func<int, Point> hand, int step) { if (step == 0) PickUp(); dragging = true; Carry(hand(step)); }
    internal void TestLetGo() { pressed = false; dragging = true; LetGo(); }
    internal string TestBody => $"speed {speed.X:0},{speed.Y:0} angle {angle:0} swing {swing:0}";
#endif

    [DllImport("user32.dll")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    // Moving a see-through window waits for a screen frame (~15 ms). Inside the frame callback that wait doubled each frame,
    // so flight moves happen just after the frame, and only the newest place is used.
    private Point? moveTo;
    private void MoveSoon(double x, double y)
    {
        var first = moveTo is null; moveTo = new Point(x, y);
        if (first) Dispatcher.BeginInvoke(() => { if (moveTo is { } spot) { moveTo = null; MoveTo(spot.X, spot.Y); } }, DispatcherPriority.Normal);
    }

    /// <summary>One move for both coordinates (setting Left and then Top moves the see-through window twice).</summary>
    private void MoveTo(double x, double y)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) { Left = x; Top = y; return; }
        var device = target.TransformToDevice.Transform(new Point(x, y)); var clock = System.Diagnostics.Stopwatch.StartNew();
        SetWindowPos(handle, 0, (int)Math.Round(device.X), (int)Math.Round(device.Y), 0, 0, 0x0001 | 0x0004 | 0x0010 /* no size, no order, no activate */);
        Moves++; MoveMilliseconds += clock.Elapsed.TotalMilliseconds;
    }
}

/// <summary>A short low murmur, made up on the spot; off unless it is turned on.</summary>
internal static class CaveVoice
{
    internal static void Murmur(int kind)
    {
        try
        {
            const int rate = 22050; var length = (int)(rate * (.28 + kind * .07)); var samples = new short[length]; double phase = 0;
            var random = new Random(kind * 7 + 1);
            for (var k = 0; k < length; k++)
            {
                var t = k / (double)length; var pitch = 92 + kind * 9 + Math.Sin(t * Math.PI * (2 + kind)) * 12 - t * 14;
                phase += pitch / rate * Math.PI * 2;
                // A hum through a nearly closed mouth: a few low harmonics, softer higher up.
                var wave = Math.Sin(phase) * .6 + Math.Sin(phase * 2) * .34 + Math.Sin(phase * 3) * .24 + Math.Sin(phase * 5) * .08 + (random.NextDouble() - .5) * .05;
                var loud = Math.Sin(Math.PI * Math.Min(1, t * 1.02)) * (.7 + .3 * Math.Sin(t * Math.PI * 4));
                samples[k] = (short)(wave * loud * 5200);
            }
            var file = new MemoryStream(); var write = new BinaryWriter(file);
            write.Write("RIFF"u8); write.Write(36 + length * 2); write.Write("WAVEfmt "u8); write.Write(16); write.Write((short)1); write.Write((short)1); write.Write(rate); write.Write(rate * 2); write.Write((short)2); write.Write((short)16); write.Write("data"u8); write.Write(length * 2);
            foreach (var sample in samples) write.Write(sample);
            file.Position = 0;
            new System.Media.SoundPlayer(file).Play();
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException) { System.Diagnostics.Trace.TraceWarning("Murmur: {0}", error.Message); }
    }
}
