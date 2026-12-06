using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>Before anything else opens: which profile, and its PIN.</summary>
internal static class ProfileGate
{
    /// <summary>True when this start was sent to a profile by the "opens on start-up" choice.</summary>
    internal static bool ChoseForUser { get; private set; }

    internal static bool IsRunning(string? id)
    {
        if (!Mutex.TryOpenExisting("Local\\" + AppEdition.Id + ".ProfileOwner." + (id ?? "default"), out var owner)) return false;
        owner.Dispose(); return true;
    }

    /// <summary>The launch arguments with a profile picked, or null when the person closed the picker.</summary>
    internal static string[]? Resolve(string[] arguments, Application application)
    {
        if (arguments.Any(argument => argument.StartsWith("--corion-profile", StringComparison.Ordinal) || argument.StartsWith("--corion-notice", StringComparison.Ordinal))) return arguments;
        var startup = ProfileRules.Startup;
        if (startup == ProfileRules.Default) return arguments;
        IReadOnlyList<BrowserProfile> profiles;
        try { profiles = ProfileCatalog.Read(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { return arguments; }
        string? id;
        if (startup == ProfileRules.Ask)
        {
            // Already browsing in one? Then that one takes the link; nobody wants to be asked every time.
            if (profiles.FirstOrDefault(profile => IsRunning(profile.Id)) is { } open) id = open.Id;
            else
            {
                var picked = Quietly(application, () => { var window = new ProfilePickerWindow(profiles); return window.ShowDialog() == true ? window.Picked : null; });
                if (picked is null) return null;
                id = picked.Id;
            }
        }
        else
        {
            if (!profiles.Any(profile => profile.Id == startup)) return arguments;
            id = startup;
        }
        if (id is null) return arguments;
        ChoseForUser = true;
        return [.. arguments, "--corion-profile=" + id];
    }

    /// <summary>Asks for the current profile's PIN, unless it is already open in another process (which asked).</summary>
    internal static bool Unlock(Application application)
    {
        var key = ProfileRules.KeyFor(ProfilePaths.CurrentId);
        if (!ProfileRules.HasPin(key) || IsRunning(ProfilePaths.CurrentId)) return true;
        return Quietly(application, () => PinWindow.Ask(null, ProfilePaths.CurrentDisplayName + " is locked", "Type the PIN for this profile to go in.", key));
    }

    // The first window closing must not end the app.
    private static T Quietly<T>(Application application, Func<T> run)
    {
        var mode = application.ShutdownMode;
        if (!string.Equals(Environment.GetEnvironmentVariable("CORION_WPF_RENDER"), "gpu", StringComparison.OrdinalIgnoreCase)) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try { return run(); } finally { application.ShutdownMode = mode; }
    }
}

/// <summary>A PIN, asked or chosen. The web page never sees one: Settings only says which profile.</summary>
internal sealed class PinWindow : CorionStyledWindow
{
    private readonly PasswordBox first = Box(), second = Box();
    private readonly TextBlock notice = new() { Foreground = CaveStage.Ochre, FontSize = 13, TextWrapping = TextWrapping.Wrap, MinHeight = 20, Margin = new Thickness(0, 10, 0, 0) };
    private readonly string? key;
    private bool wrong;
    private string chosen = "";

    private static PasswordBox Box()
    {
        var box = new PasswordBox { MaxLength = 8, FontSize = 26, Height = 52, Padding = new Thickness(14, 6, 14, 6), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Foreground = Ink, CaretBrush = Ink, BorderThickness = new Thickness(0) };
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space) e.Handled = true; };
        DataObject.AddPastingHandler(box, (_, e) => e.CancelCommand());
        return box;
    }

    private PinWindow(Window? owner, string title, string text, string? key) : base(owner, "Corion profiles", 430, key is null ? 500 : 432)
    {
        this.key = key;
        var stage = new CaveStage(374, 128, 112, scene =>
        {
            scene.Children.Add(new Path { Data = Geometry.Parse("M0,112 C100,108 260,116 374,112 L374,128 L0,128 Z"), Fill = CaveStage.Dark });
            scene.Add(new Path { Data = Geometry.Parse("M0,92 C2,34 26,6 58,4 C92,6 116,36 120,92 Z"), Fill = CorionStyledWindow.Frozen("#E60A0807"), Stroke = CaveStage.StoneGrey, StrokeThickness = 4 }, 200, 20);
            for (var k = 0; k < 5; k++) scene.Add(CaveStage.Rock(k + 3, 26 + k % 2 * 8, CaveStage.StoneGrey), 208 + k * 20, 84 - k % 2 * 8);
            scene.Man(wrong ? scene.Two % 4 < 2 ? CavePoses.Windup() : CavePoses.Stand() : scene.Two % 12 < 8 ? CavePoses.Stand() : CavePoses.Look(scene.Two % 24 < 12), 140);
        }) { ManScale = .6 };
        var wall = new Border { Width = 374, Height = 128, CornerRadius = new CornerRadius(12), Background = stage.Background, Child = stage }; stage.Background = null;

        var body = new StackPanel { Width = 374, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 20) };
        body.Children.Add(wall);
        body.Children.Add(new TextBlock { Text = title, FontFamily = Display, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 14, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        AutomationProperties.SetName(first, "PIN"); body.Children.Add(Round(first));
        if (key is null)
        {
            body.Children.Add(new TextBlock { Text = "Once more", Foreground = Muted, Margin = new Thickness(0, 10, 0, 6) });
            AutomationProperties.SetName(second, "PIN again"); body.Children.Add(Round(second));
        }
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Assertive); body.Children.Add(notice);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = Secondary("Cancel", Close); cancel.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(cancel);
        var go = Primary(key is null ? "Set PIN" : "Open", Try); go.IsDefault = true; row.Children.Add(go);
        body.Children.Add(row);
        Show(body);
        Loaded += (_, _) => first.Focus(); Closed += (_, _) => stage.Moving = false;
#if DEBUG
        if (owner is null && Environment.GetEnvironmentVariable("CORION_TEST_PIN") is { Length: > 0 } typed)
            Loaded += async (_, _) => { foreach (var part in typed.Split('|')) { await System.Threading.Tasks.Task.Delay(2500); first.Password = part; Try(); System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "corion-pin-test.txt"), part + " -> " + (DialogResult == true ? "open" : notice.Text) + Environment.NewLine); if (DialogResult == true) return; } };
#endif
    }

    private void Try()
    {
        if (key is null)
        {
            if (!ProfileRules.IsValidPin(first.Password)) { notice.Text = "A PIN is 4 to 8 digits."; first.Focus(); return; }
            if (first.Password != second.Password) { notice.Text = "The two PINs are not the same."; second.Clear(); second.Focus(); return; }
            chosen = first.Password; DialogResult = true; return;
        }
        if (first.Password.Length == 0) return;
        string? problem;
        try { problem = ProfileRules.Check(key, first.Password); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = error.Message; }
        if (problem is null) { DialogResult = true; return; }
        notice.Text = problem; wrong = true; first.Clear(); first.Focus();
    }

    internal static bool Ask(Window? owner, string title, string text, string key) => !ProfileRules.HasPin(key) || new PinWindow(owner, title, text, key).ShowDialog() == true;
    internal static string? Choose(Window? owner, string title, string text) { var window = new PinWindow(owner, title, text, null); return window.ShowDialog() == true ? window.chosen : null; }
#if DEBUG
    internal static PinWindow ForPicture(Window owner, bool choose) => new(owner, choose ? "A PIN for School" : "School is locked", choose ? "4 to 8 digits." : "Type the PIN for this profile to go in.", choose ? null : ProfileRules.Default);
#endif
}

/// <summary>"Whose cave?" at start-up, when Corion is told to ask. One cave per profile; he looks up when the pointer comes near.</summary>
internal sealed class ProfilePickerWindow : CorionStyledWindow
{
    private static readonly string[] paintings = ["bhimbetka-hunt.jpg", "bhimbetka-horse.jpg", "bhimbetka-boar.jpg"];
    internal BrowserProfile? Picked { get; private set; }

    internal ProfilePickerWindow(IReadOnlyList<BrowserProfile> profiles, Window? owner = null) : base(owner, "Corion", 720, 620)
    {
        var rows = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
        for (var place = 0; place < profiles.Count; place++) rows.Children.Add(Cave(profiles[place], place));
        var layout = new DockPanel { Margin = new Thickness(30, 4, 18, 24) };
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(Heading("Whose cave?", 30));
        header.Children.Add(Body("Pick a cave. Each one keeps its own accounts, history, bookmarks, extensions and settings.", Muted, 14));
        layout.Children.Add(header);
        layout.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Show(layout);
#if DEBUG
        if (owner is null && int.TryParse(Environment.GetEnvironmentVariable("CORION_TEST_PICK"), out var pick))
            Loaded += async (_, _) => { await System.Threading.Tasks.Task.Delay(3000); Picked = profiles[pick]; DialogResult = true; };
#endif
    }

    private FrameworkElement Cave(BrowserProfile profile, int place)
    {
        var furs = profile.Id is null ? 0 : 1 + (place - 1) % (CaveStage.Wardrobe.Length - 1); var awake = false;
        var locked = ProfileRules.HasPin(ProfileRules.KeyFor(profile.Id));
        var stage = new CaveStage(196, 132, 116, scene =>
        {
            scene.Children.Add(new Path { Data = Geometry.Parse("M0,116 C50,113 130,119 196,116 L196,132 L0,132 Z"), Fill = CaveStage.Dark });
            scene.Fire(146, .5, awake ? .9 : .25);
            scene.Man(awake ? CavePoses.Wave(scene.Two % 4 < 2) : CavePoses.Slump(), 70);
        }, paintings[place % paintings.Length]) { ManScale = .56, Furs = CaveStage.Wardrobe[furs], Moving = false };
        var mouth = new Border { Width = 196, Height = 132, CornerRadius = new CornerRadius(12, 12, 0, 0), Background = stage.Background }; stage.Background = null; mouth.Child = stage;
        var line = new DockPanel { Margin = new Thickness(10, 9, 12, 9) };
        if (new ProfilePictureStore().Read(profile.Id)?.Image is { } picture)
        {
            var avatar = new System.Windows.Shapes.Ellipse { Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }, Width = 26, Height = 26, Margin = new Thickness(0, 0, 9, 0) }; DockPanel.SetDock(avatar, Dock.Left); line.Children.Add(avatar);
        }
        if (locked)
        {
            var mark = new Path { Data = Geometry.Parse("M2,7 L12,7 L12,14 L2,14 Z M4,7 L4,4.5 A3,3 0 0 1 10,4.5 L10,7"), Stroke = Muted, StrokeThickness = 1.5, Width = 11, Height = 13, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(mark, Dock.Right); line.Children.Add(mark);
        }
        line.Children.Add(new TextBlock { Text = profile.Name, Foreground = Ink, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var content = new StackPanel(); content.Children.Add(mouth); content.Children.Add(line);
        var card = new Border { Child = content, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), BorderBrush = Line, Background = Card, Margin = new Thickness(0, 0, 12, 12), Width = 198, Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = null };
        AutomationProperties.SetName(card, "Open " + profile.Name + (locked ? ", needs a PIN" : ""));
        void Wake(bool on) { awake = on; card.BorderBrush = on ? Ink : Line; stage.Moving = on; stage.Redraw(); }
        card.MouseEnter += (_, _) => Wake(true); card.MouseLeave += (_, _) => Wake(card.IsKeyboardFocused);
        card.GotKeyboardFocus += (_, _) => Wake(true); card.LostKeyboardFocus += (_, _) => Wake(card.IsMouseOver);
        void Open() { Picked = profile; DialogResult = true; }
        card.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(); };
        card.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Open(); } };
        return card;
    }
}
