using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The update log (redone 1 Dec 2026): one chapter per new thing, each acted out by the caveman on the cave wall.
/// He hunts with the AI, pulls the side panel in, paints the tints, smashes ads, sorts the toolbar and lights the fire for
/// the fixes. Chapters come from release-notes.json; notes without chapters fall back to plain lists.
/// Drawn on twos (12 drawings a second) and only while the window is open. Same contract as before for App.ReleaseAnnouncements.
/// </summary>
internal sealed class ReleaseAnnouncementWindow : CorionStyledWindow
{
    private const double SceneWidth = 620, SceneHeight = 218, Ground = 186, ManScale = 0.92;
    private static readonly Brush Ochre = Frozen("#D98D5C"), OchreDark = Frozen("#A7562F"), Cream = Frozen("#EFE5C8"), Ember = Frozen("#EC8A42"), FlameCore = Frozen("#F7C55A"), Stone = Frozen("#8E867B"), Dark = Frozen("#CC14100D");
    private static readonly Geometry DeerBody = Geometry.Parse("M9,19 C11,13 20,12 28,13 C32,13 35,14 36,16 C35,21 30,22 24,22 C18,22 12,23 9,19 Z M33,15 C35,11 37,8 39,6 L44,7.5 C45,8 44.5,9 43.5,9 L41,10 C39,13 38,16 36,19 Z M39,6.5 L37.5,3 L40.8,5.3 Z");
    private const string DeerHead = "M39.5,6 C38.5,3 37,1 35,0 M38.2,3 L35.5,3.6 M40.8,5.6 C42,3 43.5,1 45.5,0.3 M42.4,3 L45,3.6 M9.5,17 L6,14 ";
    private static readonly Geometry[] DeerLegs =
    [
        Geometry.Parse(DeerHead + "M33,20 L38,26 L44,28 M31,21 L35,28 L40,31 M13,20 L7,26 L1,27 M15,21 L10,28 L5,31"),
        Geometry.Parse(DeerHead + "M33,20 L34,28 L31,34 M31,21 L31,29 L29,35 M13,20 L15,28 L18,34 M15,21 L17,29 L20,35"),
        Geometry.Parse(DeerHead + "M33,20 L35,29 L36,38 M31,21 L32,30 L33,38 M13,20 L10,27 L6,31 M15,21 L12,28 L9,33"),
        Geometry.Parse(DeerHead + "M33,20 L37,27 L41,32 M31,21 L34,28 L37,33 M13,20 L12,29 L11,38 M15,21 L15,30 L16,38"),
    ];

    private readonly ReleaseChapter[] chapters;
    private readonly Canvas scene = new() { Width = SceneWidth, Height = SceneHeight, ClipToBounds = true };
    private readonly StackPanel text = new();
    private readonly List<Button> links = [];
    private readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button next, back;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / 12) };
    private readonly ScrollViewer reading;
    private int chapter = -1, drawing;

    internal bool WasPresented { get; private set; }
    internal bool OpenUpdatesRequested { get; private set; }
    internal FrameworkElement ReleaseContent { get; }

    internal ReleaseAnnouncementWindow(Window owner, ReleaseSummary summary) : base(owner, summary.Header, 940, 700, "bhimbetka-horse.jpg")
    {
        SetVeil(1);
        chapters = summary.Chapters.Length > 0 ? summary.Chapters : Plain(summary);

        var layout = new Grid { Margin = new Thickness(26, 4, 30, 24) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ReleaseContent = layout;

        // Left: the version and the chapters.
        var side = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var word = CorionLetters.Create(25, null);
        word.Margin = new Thickness(8, 2, 0, 0); word.HorizontalAlignment = HorizontalAlignment.Left;
        side.Children.Add(word);
        var version = new TextBlock { Text = summary.Name is "alpha" or "beta" ? summary.DisplayVersion + "-" + summary.Name : summary.DisplayVersion, FontFamily = Display, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Ochre, Margin = new Thickness(8, 0, 0, 0) };
        side.Children.Add(version);
        // A named release ("The new age") shows its name under the number.
        var named = summary.Name is { Length: > 0 } releaseName && releaseName is not ("alpha" or "beta") && !summary.DisplayVersion.Contains(releaseName, StringComparison.OrdinalIgnoreCase);
        var what = Body(named ? summary.Name + " · What's new" : "What's new", Muted, 13.5); what.Margin = new Thickness(8, 0, 0, 14);
        side.Children.Add(what);
        for (var index = 0; index < chapters.Length; index++)
        {
            var at = index;
            var label = new TextBlock { Text = chapters[index].Title, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var mark = new Rectangle { Width = 3, Height = 18, RadiusX = 1.5, RadiusY = 1.5, Fill = Ochre, HorizontalAlignment = HorizontalAlignment.Left };
            var inside = new Grid { Margin = new Thickness(8, 0, 8, 0) };
            label.Margin = new Thickness(13, 0, 0, 0);
            inside.Children.Add(mark); inside.Children.Add(label);
            var row = new Border { CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Height = 38, Child = inside };
            var link = new Button { Content = row, Cursor = Cursors.Hand, Margin = new Thickness(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch, Template = Bare(), FocusVisualStyle = null, Tag = (row, mark, label) };
            AutomationProperties.SetName(link, chapters[index].Title);
            link.Click += (_, _) => Open(at);
            link.MouseEnter += (_, _) => { if (at != chapter) row.Background = Hover; };
            link.MouseLeave += (_, _) => { if (at != chapter) row.Background = Brushes.Transparent; };
            links.Add(link);
            side.Children.Add(link);
        }
        // The gap to the picture sits outside the scroller, so its scrollbar no longer touches the picture.
        layout.Children.Add(new ScrollViewer { Margin = new Thickness(0, 0, 14, 0), Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });

        // Right: the scene on the cave wall, then the words.
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        var wall = new Border { Height = SceneHeight, CornerRadius = new CornerRadius(14), BorderBrush = Hairline, BorderThickness = new Thickness(1), Child = new Viewbox { Stretch = Stretch.UniformToFill, Child = scene } };
        wall.Background = Wall();
        wall.SizeChanged += (_, e) => wall.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        right.Children.Add(wall);
        reading = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, Margin = new Thickness(2, 20, 0, 0), Padding = new Thickness(0, 0, 14, 0) };
        AutomationProperties.SetName(reading, "Release notes");
        Grid.SetRow(reading, 1);
        right.Children.Add(reading);
        layout.Children.Add(right);

        var foot = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        Grid.SetRow(foot, 1); Grid.SetColumnSpan(foot, 2);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Link("Open Updates", () => { OpenUpdatesRequested = true; Close(); }));
        foot.Children.Add(left);
        dots.HorizontalAlignment = HorizontalAlignment.Center;
        // Up to 12 chapters the dashes are 22 wide; more get shorter so the row never reaches the buttons (5.0-alpha has 16).
        var dash = chapters.Length <= 12 ? 22.0 : Math.Max(8, 22 - (chapters.Length - 12) * 3.5);
        for (var index = 0; index < chapters.Length; index++) dots.Children.Add(new Rectangle { Width = dash, Height = 4, RadiusX = 2, RadiusY = 2, Margin = new Thickness(3, 0, 3, 0), Fill = Line });
        foot.Children.Add(dots);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        back = Secondary("Back", () => Open(chapter - 1)); back.MinWidth = 90; back.Margin = new Thickness(0, 0, 10, 0);
        next = Primary("Next", () => { if (chapter >= chapters.Length - 1) Close(); else Open(chapter + 1); });
        next.IsDefault = true;
        actions.Children.Add(back); actions.Children.Add(next);
        foot.Children.Add(actions);
        layout.Children.Add(foot);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Open(chapter + (e.Key == Key.Right ? 1 : -1)); }
        };
        timer.Tick += (_, _) => { drawing++; Draw(); };
        Closed += (_, _) => timer.Stop();
        Open(0);
        Show(layout);
        Loaded += (_, _) => { if (Motion) timer.Start(); next.Focus(); };
    }

    protected override void OnContentRendered(EventArgs e)
    {
        WasPresented = IsVisible;
        base.OnContentRendered(e);
    }

    private static ReleaseChapter[] Plain(ReleaseSummary summary)
    {
        var list = new List<ReleaseChapter> { new("What's new", "", summary.NewFeatures.Length > 0 ? summary.NewFeatures : ["Nothing new in this one."], "read") };
        if (summary.Fixes.Length > 0) list.Add(new("Fixed", "", summary.Fixes, "fix"));
        if (summary.Removed.Length > 0) list.Add(new("Removed", "", summary.Removed, "read"));
        list.Add(new("Coming next", "", summary.NextPlans, "wave"));
        return [.. list];
    }

    private void Open(int index)
    {
        index = Math.Clamp(index, 0, chapters.Length - 1);
        if (index == chapter) return;
        chapter = index; drawing = 0;
        for (var at = 0; at < links.Count; at++)
        {
            var (row, mark, label) = ((Border, Rectangle, TextBlock))links[at].Tag;
            row.Background = at == index ? CardHover : Brushes.Transparent;
            mark.Visibility = at == index ? Visibility.Visible : Visibility.Hidden;
            label.Foreground = at == index ? Ink : Muted;
            label.FontWeight = at == index ? FontWeights.SemiBold : FontWeights.Normal;
            ((Rectangle)dots.Children[at]).Fill = at == index ? Ochre : Line;
        }
        links[index].BringIntoView();
        back.IsEnabled = index > 0;
        next.Content = index == chapters.Length - 1 ? "Start browsing" : "Next";
        AutomationProperties.SetName(next, (string)next.Content);

        text.Children.Clear();
        text.Children.Add(Heading(chapters[index].Title, 27));
        if (chapters[index].Text.Length > 0) { var lead = Body(chapters[index].Text, Frozen("#D6D6D6"), 14.5); lead.Margin = new Thickness(0, 6, 0, 0); text.Children.Add(lead); }
        var points = new StackPanel { Margin = new Thickness(0, 14, 0, 4) };
        foreach (var point in chapters[index].Points)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            // A short painted dab instead of a bullet.
            row.Children.Add(new Path { Data = Geometry.Parse("M0,3 C2,0 8,1 11,2.500 C12,5 4,6.500 1,5.500 Z"), Fill = Ochre, Width = 12, Height = 7, Stretch = Stretch.Fill, Margin = new Thickness(0, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top });
            var at = point.IndexOf(": ", StringComparison.Ordinal);
            var words = new TextBlock { FontSize = 13.5, Foreground = Frozen("#C8C8C8"), TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
            if (at is > 0 and < 42) { words.Inlines.Add(new System.Windows.Documents.Run(point[..at]) { FontWeight = FontWeights.SemiBold, Foreground = Ink }); words.Inlines.Add(new System.Windows.Documents.Run("  " + point[(at + 2)..])); }
            else words.Text = point;
            row.Children.Add(words);
            points.Children.Add(row);
        }
        text.Children.Add(points);
        Stagger(text, 30, 45);
        Stagger(points, 110, 45);
        reading.ScrollToTop();
        Draw();
    }

    internal void ShowForPicture(int at, int tick) { Open(at); drawing = tick; Draw(); }

    // ---------- the cave wall ----------

    private static Brush Wall()
    {
        try
        {
            var file = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", "bhimbetka-hunt.jpg");
            var image = new BitmapImage();
            image.BeginInit(); image.UriSource = new Uri(file); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 900; image.EndInit(); image.Freeze();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            brush.Freeze();
            return brush;
        }
        catch (Exception error) when (error is System.IO.IOException or NotSupportedException) { return Card; }
    }

    private void Add(UIElement element, double x, double y) { Canvas.SetLeft(element, x); Canvas.SetTop(element, y); scene.Children.Add(element); }

    private void Man(CavePose pose, double feetX, double lift = 0, bool left = false)
    {
        Add(new Ellipse { Width = 74, Height = 10, Fill = Frozen("#70000000"), Opacity = Math.Max(.4, 1 - lift / 40) }, feetX - 37, Ground - 5);
        var art = new Image { Source = CaveMan.Draw(pose, left), Width = CaveMan.Frame.Width * ManScale, Height = CaveMan.Frame.Height * ManScale, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        Add(art, feetX + CaveMan.Frame.Left * ManScale, Ground + CaveMan.Frame.Top * ManScale - lift);
    }

    private Border Tile(double width, double height, Brush fill, UIElement? child = null) => new() { Width = width, Height = height, CornerRadius = new CornerRadius(9), Background = fill, BorderBrush = Cream, BorderThickness = new Thickness(1.2), Child = child };

    private static double Ease(double k) { k = Math.Clamp(k, 0, 1); return 1 - Math.Pow(1 - k, 3); }

    private void Draw()
    {
        scene.Children.Clear();
        Add(new Rectangle { Width = SceneWidth, Height = SceneHeight, Fill = Frozen("#5A0C0907") }, 0, 0);
        var two = drawing / 2; // held for two ticks
        var random = new Random(two * 13 + 3);
        double J(double range) => (random.NextDouble() - .5) * range;
        switch (chapters[chapter].Scene)
        {
            case "hunt":
            {
                // He chases the deer; ochre dabs of the trail run by under them.
                for (var i = 0; i < 14; i++) Add(new Ellipse { Width = 13, Height = 3.6, Fill = Ochre, Opacity = .8 }, (i * 52 - drawing * 13 % 52 + SceneWidth + 52) % (SceneWidth + 52) - 30, Ground + 4 + i % 3);
                var run = CavePoses.Run(CaveTool.Spear);
                Man(run[two % 4], 210 + Math.Sin(drawing / 9.0) * 14, two % 2 == 0 ? 4 : 0);
                var deer = new Canvas { RenderTransform = new ScaleTransform(2.1, 2.1) };
                deer.Children.Add(new Path { Data = DeerBody, Fill = Ochre });
                deer.Children.Add(new Path { Data = DeerLegs[(two + 1) % 4], Stroke = Ochre, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                Add(deer, 370 + Math.Sin(drawing / 7.0) * 16, Ground - 82 - new[] { 14, 5, 0, 0 }[(two + 1) % 4]);
                break;
            }
            case "chat":
            {
                Man(drawing % 24 < 14 ? CavePoses.Read(true) : CavePoses.Read(false), 130);
                string[] lines = ["Why do cats purr?", "To say all is well.", "And lions?", "They roar instead."];
                for (var i = 0; i < lines.Length; i++)
                {
                    var k = Ease((drawing - 5 - i * 9) / 5.0);
                    if (k <= 0) continue;
                    var mine = i % 2 == 0;
                    var bubble = Tile(190, 34, mine ? Frozen("#E0442A1A") : Dark, new TextBlock { Text = lines[i], Foreground = Cream, FontSize = 13.5, Margin = new Thickness(13, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center });
                    bubble.Opacity = k;
                    Add(bubble, (mine ? 372 : 290) + (1 - k) * 20, 22 + i * 42);
                }
                break;
            }
            case "peek":
            {
                // He drags the side panel in, holds it, lets it go.
                var turn = drawing % 60;
                var open = turn < 14 ? Ease(turn / 14.0) : turn < 44 ? 1 : 1 - Ease((turn - 44) / 12.0);
                Add(new Rectangle { Width = SceneWidth - 120, Height = 150, RadiusX = 12, RadiusY = 12, Fill = Dark, Stroke = Cream, StrokeThickness = 1.2 }, 60, 24);
                var panel = new StackPanel { Margin = new Thickness(10, 11, 10, 8) };
                foreach (var wide in new[] { 92, 70, 84, 60 }) panel.Children.Add(new Border { Width = wide, Height = 13, CornerRadius = new CornerRadius(5), Background = wide == 92 ? Ochre : Stone, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 11) });
                var side = Tile(124, 132, Frozen("#F2241B14"), panel); side.BorderBrush = Ochre; side.Opacity = Math.Min(1, open * 4);
                Add(side, 70 - (1 - open) * 120, 33);
                Man(turn is > 13 and < 44 ? CavePoses.Look(drawing % 16 < 8) : CavePoses.Run(CaveTool.None)[two % 4], 110 + open * 130, 0, left: turn >= 44);
                break;
            }
            case "paint":
            {
                string[] colours = ["#6d6d6d", "#4f7fb0", "#5e8f5a", "#b88a3c", "#b05a45", "#7d68b0"];
                var step = drawing % 78;
                for (var i = 0; i < colours.Length; i++)
                {
                    var k = Ease((step - 6 - i * 9) / 6.0);
                    if (k <= 0) continue;
                    Add(new Ellipse { Width = 50 * k, Height = 47 * k, Fill = Frozen(colours[i]), Stroke = Cream, StrokeThickness = 1.4, RenderTransform = new RotateTransform(i * 23) }, 272 + i % 3 * 88 - 25 * k + 25, 46 + i / 3 * 66 - 24 * k + 24);
                }
                Man(CavePoses.Paint(new[] { 0, 1, 2, 1 }[two % 4]), 190 + Math.Min(step, 60) * .4);
                break;
            }
            case "smash":
            {
                // Every swing of the club breaks an ad.
                var beat = drawing % 20;
                var hit = beat >= 10;
                var broken = drawing / 20;
                for (var i = 0; i < 3; i++)
                {
                    var mine = i == broken % 3;
                    if (mine && hit)
                    {
                        for (var c = 0; c < 9; c++) Add(new Polygon { Points = [new(-6, -3), new(2, -7), new(7, 3), new(-2, 6)], Fill = c % 2 == 0 ? Stone : Ochre, Opacity = Math.Max(0, 1 - (beat - 10) / 9.0), RenderTransform = new RotateTransform(c * 40 + beat * 22) },
                            330 + i * 92 + Math.Cos(c * .7) * (beat - 9) * 8, 96 + Math.Sin(c * .7) * (beat - 9) * 7 + (beat - 10) * (beat - 10) * .7);
                        continue;
                    }
                    Add(Tile(74, 56, Frozen("#D93A2B20"), new TextBlock { Text = i == 1 ? "BUY!" : "AD", Foreground = Cream, FontSize = 19, FontWeight = FontWeights.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }), 296 + i * 92, 74 + Math.Sin((drawing + i * 5) / 5.0) * 4);
                }
                Man(hit ? CavePoses.CheerCrouch() : CavePoses.Cheer(), 190, hit ? 0 : Math.Sin(beat / 10.0 * Math.PI) * 12);
                Add(new TextBlock { Text = (1200 + broken * 7).ToString("N0") + " blocked", Foreground = Cream, FontSize = 17, FontWeight = FontWeights.Bold }, 396, 22);
                break;
            }
            case "tools":
            {
                string[] glyphs = ["M2,14 L10.5,5.5 M8,4.2 L13.8,2.2 L11.8,8", "M3,1 L13,1 L13,15 L3,15 Z M5,3 L11,3 L11,6 L5,6 Z", "M8,2 L8,11 M4,7.5 L8,11.5 L12,7.5 M3,14 L13,14", "M6,3 L6,12 M6,3 L13,2 L13,11", "M8,1.5 L14,4 L14,8 C14,11.5 11,14 8,14.5 C5,14 2,11.5 2,8 L2,4 Z"];
                var round = drawing / 26; var k = Ease(drawing % 26 / 10.0);
                Add(new Rectangle { Width = 332, Height = 66, RadiusX = 14, RadiusY = 14, Fill = Dark, Stroke = Cream, StrokeThickness = 1.2 }, 236, 62);
                for (var i = 0; i < 5; i++)
                {
                    int Slot(int turn) => (i + turn * 2) % 5;
                    var x = Slot(round) + (Slot(round + 1) - Slot(round)) * k;
                    var lift = Math.Abs(Slot(round + 1) - Slot(round)) > 2 ? Math.Sin(k * Math.PI) * 46 : 0;
                    var icon = new Path { Data = Geometry.Parse(glyphs[i]), Stroke = i == 0 ? Ochre : Cream, StrokeThickness = 1.5, Width = 22, Height = 22, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var tile = Tile(46, 46, Frozen("#E62A211A"), icon); tile.BorderBrush = lift > 1 ? Ochre : Frozen("#55EFE5C8");
                    Add(tile, 249 + x * 64, 72 - lift);
                }
                Man(k is > .05 and < .95 ? CavePoses.Throw() : CavePoses.Windup(), 150);
                break;
            }
            case "carry":
            {
                var way = drawing % 70; var k = Math.Min(1, way / 56.0); var home = way >= 56;
                for (var i = 1; i < 8; i++) Add(new Rectangle { Width = 12, Height = 4, RadiusX = 2, RadiusY = 2, Fill = Ochre, Opacity = .8 - i * .09 }, 130 + k * 250 - i * 24, Ground + 6);
                var pile = drawing / 70 % 4;
                for (var i = 0; i <= pile; i++) if (i < pile || home) Add(Tile(34, 40, Frozen("#E62A211A"), new Path { Data = Geometry.Parse("M4,1 L11,1 L15,5 L15,18 L4,18 Z M11,1 L11,5 L15,5"), Stroke = Cream, StrokeThickness = 1.4, Width = 16, Height = 20, Stretch = Stretch.Uniform }), 440 + i * 38, Ground - 40);
                if (!home) Add(Tile(38, 44, Frozen("#E62A211A"), new Path { Data = Geometry.Parse("M8,2 L8,11 M4,7.5 L8,11.5 L12,7.5 M3,14 L13,14"), Stroke = Ochre, StrokeThickness = 1.6, Width = 18, Height = 18, Stretch = Stretch.Uniform }), 130 + k * 250 - 24, Ground - 168 + two % 2 * 4);
                Man(home ? drawing % 8 < 4 ? CavePoses.CheerCrouch() : CavePoses.Cheer() : CavePoses.Carry()[two % CavePoses.Carry().Length], 130 + k * 250);
                break;
            }
            case "night":
            {
                Add(new Rectangle { Width = SceneWidth, Height = SceneHeight, Fill = Frozen("#7A0A0E1E") }, 0, 0);
                var sky = new Random(5);
                for (var i = 0; i < 22; i++) { var x = sky.NextDouble() * SceneWidth; var y = sky.NextDouble() * 90; if (x is > 470 and < 548 && y < 80) continue; Add(new Path { Data = Geometry.Parse("M4,0 L4,8 M0,4 L8,4"), Stroke = Cream, StrokeThickness = 1.4, Opacity = (two + i) % 9 == 0 ? .3 : .85 }, x, y); }
                Add(new Path { Data = Geometry.Parse("M26,0 A26,26 0 1 0 48,36 A20,20 0 1 1 26,0 Z"), Fill = Cream }, 486, 18);
                Man(CavePoses.TorchWalk()[two % CavePoses.TorchWalk().Length], (drawing * 4.5) % (SceneWidth + 160) - 80);
                break;
            }
            case "find":
            {
                Add(new Rectangle { Width = 330, Height = 40, RadiusX = 12, RadiusY = 12, Fill = Dark, Stroke = Cream, StrokeThickness = 1.3 }, 244, 20);
                const string words = "why is the sky blue?";
                Add(new TextBlock { Text = words[..Math.Min(words.Length, drawing % 80 / 2)] + (two % 4 < 2 ? "|" : ""), Foreground = Cream, FontSize = 15 }, 262, 29);
                for (var i = 0; i < 3; i++) { var k = Ease((drawing % 80 - 34 - i * 7) / 6.0); if (k <= 0) continue; var row = Tile(330, 32, Frozen("#D91F1814"), new TextBlock { Text = new[] { "Ask AI Hunting", "Open tab: Sky", "Search the web" }[i], Foreground = i == 0 ? Ochre : Cream, FontSize = 13.5, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }); row.Opacity = k; Add(row, 244, 68 + i * 38); }
                Man(drawing % 80 < 44 ? CavePoses.Look(drawing % 12 < 6) : CavePoses.Cheer(), 150);
                break;
            }
            case "video":
            {
                Add(new Rectangle { Width = 350, Height = 172, RadiusX = 12, RadiusY = 12, Fill = Dark, Stroke = Cream, StrokeThickness = 1.4 }, 238, 16);
                var deer = new Canvas { RenderTransform = new ScaleTransform(1.9, 1.9) };
                deer.Children.Add(new Path { Data = DeerBody, Fill = Cream });
                deer.Children.Add(new Path { Data = DeerLegs[two % 4], Stroke = Cream, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                Add(deer, 250 + drawing * 7 % 260, 66 + two % 2 * 5);
                Add(new Rectangle { Width = 310, Height = 5, RadiusX = 2, RadiusY = 2, Fill = Stone }, 258, 168);
                Add(new Rectangle { Width = 310 * (drawing % 120 / 120.0), Height = 5, RadiusX = 2, RadiusY = 2, Fill = Ochre }, 258, 168);
                Man(CavePoses.Look(drawing % 20 < 10), 140);
                break;
            }
            case "fix":
            {
                var strike = CavePoses.Strike();
                var beat = drawing % 10;
                var fire = new Point(330, Ground - 4);
                Add(new Path { Data = Geometry.Parse("M0,10 L60,0 M0,0 L60,10 M8,13 L52,12"), Stroke = CaveMan.Wood, StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, fire.X - 30, fire.Y - 9);
                var flame = Math.Clamp(drawing / 70.0, 0, 1);
                if (beat is 4 or 5) for (var i = 0; i < 10; i++) Add(new Ellipse { Width = 3.4, Height = 3.4, Fill = i % 2 == 0 ? FlameCore : Ember }, fire.X - 36 + J(60), fire.Y - 36 + J(44));
                if (flame > .2)
                    foreach (var (dx, size, brush) in new[] { (-13.0, .68, Ember), (13.0, .74, Ember), (0.0, 1.0, Ember), (0.0, .55, FlameCore) })
                    {
                        var high = (20 + 60 * flame) * size; var x = fire.X + dx; var wide = 17 * (size < .6 ? .6 : 1);
                        var shape = new PathFigure { StartPoint = new Point(x - wide, fire.Y), IsClosed = true };
                        var tip = new Point(x + J(9), fire.Y - 4 - high + J(8));
                        shape.Segments.Add(new BezierSegment(new Point(x - wide - 3, fire.Y - high * .45), new Point(tip.X - 5, tip.Y + high * .3), tip, true));
                        shape.Segments.Add(new BezierSegment(new Point(tip.X + 5, tip.Y + high * .3), new Point(x + wide + 3, fire.Y - high * .45), new Point(x + wide, fire.Y), true));
                        Add(new Path { Data = new PathGeometry([shape]), Fill = brush }, 0, 0);
                    }
                Man(flame >= 1 ? drawing / 6 % 2 == 0 ? CavePoses.Cheer() : CavePoses.CheerCrouch() : strike[beat < 4 ? 0 : beat < 6 ? 1 : 2], 226, flame >= 1 && drawing / 6 % 2 == 0 ? 10 : 0);
                break;
            }
            case "wave":
                Man(CavePoses.Wave(drawing / 4 % 2 == 0), SceneWidth / 2);
                break;
            default:
                Man(drawing % 22 < 11 ? CavePoses.Read(false) : CavePoses.Read(true), SceneWidth / 2);
                break;
        }
    }

    private static ControlTemplate? bare;
    private static ControlTemplate Bare()
    {
        if (bare is not null) return bare;
        var ring = new FrameworkElementFactory(typeof(Border), "Ring");
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        ring.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        ring.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        ring.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        bare = new ControlTemplate(typeof(Button)) { VisualTree = ring };
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, Frozen("#B3FFFFFF"), "Ring"));
        bare.Triggers.Add(focus);
        bare.Seal();
        return bare;
    }
}
