using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// First-run setup in the installer's style: welcome, bring bookmarks from your old browser,
/// pick a search engine, pick a theme (applied live), make Corion the default. Cards instead of
/// dropdowns, real browser and engine marks, a step bar, and slide/fade between screens.
/// Saves the same settings the old setup did; finishing or skipping writes the same setup marker.
/// </summary>
internal sealed class WelcomeSetupWindow : CorionStyledWindow
{
    private readonly MainWindow shell;
    private readonly SettingsStore settings;
    private readonly Action import;
    private readonly string[] endpoints;
    private readonly List<(string Name, string Blurb, string Logo)> engines;
    private int step, engine;
    private string theme;
    private readonly HashSet<string> picked = new(StringComparer.Ordinal);
    private List<string>? brought;
    private bool bringing;
    private bool finished;

    internal WelcomeSetupWindow(MainWindow owner, SettingsStore settings, Action import) : base(owner, "Welcome to Corion", 900, 620)
    {
        shell = owner; this.settings = settings; this.import = import;
        endpoints = [NavigationRouter.DefaultSearchTemplate, NavigationRouter.DuckDuckGoSearchTemplate, NavigationRouter.GoogleSearchTemplate, "https://www.bing.com/search?q={query}"];
        engines = [("Brave Search", "Independent index, private by default", "brave-search"), ("DuckDuckGo", "Private searches, no profile", "duck"),
            ("Google", "The biggest index", "google"), ("Bing", "Microsoft's search", "bing")];
        if (!endpoints.Contains(settings.Current.SearchEndpoint)) { endpoints = [.. endpoints, settings.Current.SearchEndpoint]; engines.Add(("Your current engine", "Keep the custom search you set", "file")); }
        engine = Math.Max(0, Array.IndexOf(endpoints, settings.Current.SearchEndpoint));
        theme = settings.Current.ThemePreset;
        // Close with the profile, like the old setup did.
        var guard = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        guard.Tick += (_, _) => { if (!shell.CanUseProfileExperience) Close(); };
        Closed += (_, _) => guard.Stop();
        guard.Start();
        Render(true);
    }

    private void Render(bool forward)
    {
        SetVeil(step == 0 ? 0.55 : 0.95);
        Show(step switch { 0 => WelcomeScreen(), 1 => BookmarksScreen(), 2 => SearchScreen(), 3 => ThemeScreen(), _ => DefaultScreen() }, forward);
    }

    private void Go(int next) { var forward = next > step; step = next; Render(forward); }

    /// <summary>Test pictures only (MainWindow.TestRender).</summary>
    internal WelcomeSetupWindow ForPicture(int at)
    {
        step = at; Render(true);
        // The picture must show only this step, not the welcome still fading out underneath.
        while (Stage.Children.Count > 1) Stage.Children.RemoveAt(0);
        return this;
    }

    private void Finish(bool skipped)
    {
        if (finished) return;
        finished = true;
        BrowserSetupState.Complete(ProfilePaths.DataDirectory, skipped);
        Close();
    }

    // ---------- screens ----------

    /// <summary>
    /// 5.0 "The new age" welcome (redone 2 Dec): the picture-letter CORION, the release name, a caveman waving
    /// by his fire on the right, and the four steps listed so you know what's coming. Plain cave look:
    /// solid cards, round corners, no glass or glow.
    /// </summary>
    private FrameworkElement WelcomeScreen()
    {
        var layout = new Grid { Margin = new Thickness(56, 0, 40, 34) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 470, HorizontalAlignment = HorizontalAlignment.Left };
        var word = CorionLetters.Create(40, null); word.HorizontalAlignment = HorizontalAlignment.Left;
        column.Children.Add(word);
        column.Children.Add(new TextBlock { Text = "5.0  ·  THE NEW AGE", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = CaveStage.Ochre, Margin = new Thickness(2, 10, 0, 0) });
        var title = Heading("Welcome to the new age.", 36); title.Margin = new Thickness(0, 18, 0, 0);
        column.Children.Add(title);
        var body = Body("Four quick steps and the cave is yours. Change any of it later in Settings.", Muted, 14.5);
        body.Margin = new Thickness(0, 10, 0, 18);
        column.Children.Add(body);
        var stepsList = new StackPanel();
        foreach (var (glyph, name, what) in new[]
        {
            ("M6,3 L18,3 L18,21 L12,16 L6,21 Z", "Bring your stuff over", "Bookmarks, logins and favourite sites, by itself"),
            ("M10.5,4 A6.5,6.5 0 1 1 10.5,17 A6.5,6.5 0 1 1 10.5,4 M15.5,15.5 L20.5,20.5", "Pick a search engine", "Brave, DuckDuckGo, Google or Bing"),
            ("M12,3 A9,9 0 1 0 12,21 Z M12,3 A9,9 0 0 1 12,21", "Choose a theme", "Light, Charcoal, Black or Stone"),
            ("M4,12 L9,17 L20,6", "Make Corion your default", "Links from other apps open here"),
        })
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var badge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = Frozen("#14FFFFFF"), BorderBrush = Frozen("#26FFFFFF"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 14, 0),
                Child = new Path { Data = Geometry.Parse(glyph), Stroke = Ink, StrokeThickness = 1.6, Width = 15, Height = 15, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round } };
            DockPanel.SetDock(badge, Dock.Left); row.Children.Add(badge);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink });
            words.Children.Add(new TextBlock { Text = what, FontSize = 12, Foreground = Muted, Margin = new Thickness(0, 1, 0, 0) });
            row.Children.Add(words);
            stepsList.Children.Add(row);
        }
        column.Children.Add(stepsList);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        var start = Primary("Let's go", () => Go(1)); start.Width = 170; start.Height = 44;
        var skip = Link("Skip, I'll do it later", () => Finish(true)); skip.VerticalAlignment = VerticalAlignment.Center; skip.Margin = new Thickness(18, 0, 0, 0);
        buttons.Children.Add(start); buttons.Children.Add(skip);
        column.Children.Add(buttons);
        layout.Children.Add(column);

        // Right: he waves by a small fire.
        var stage = CampScene(out _);
        Grid.SetColumn(stage, 1); layout.Children.Add(stage);
        Stagger(column, 80, 60);
        Stagger(stepsList, 360, 70);
        Loaded += (_, _) => start.Focus();
        return layout;
    }

    /// <summary>
    /// The detailed caveman (CaveMan.cs) by a flickering fire: he waves; <paramref name="celebrate"/> makes him cheer
    /// (used when Corion becomes the default). Replaces the old stickman scene (2 Dec 2026).
    /// </summary>
    private Canvas CampScene(out Action<bool> celebrate)
    {
        var stage = new Canvas { Width = 300, Height = 300, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = false };
        stage.Children.Add(new Path { Data = Geometry.Parse("M0,262 C70,256 150,266 300,258"), Stroke = Frozen("#3A332C"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        stage.Children.Add(new Path { Data = Geometry.Parse("M196,262 L250,250 M196,250 L250,262"), Stroke = CaveMan.Wood, StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        var flame = new Path { Data = Geometry.Parse("M206,252 C200,232 216,226 220,204 C232,222 244,230 238,252 Z"), Fill = CaveStage.Ember, RenderTransformOrigin = new Point(0.5, 1) };
        var core = new Path { Data = Geometry.Parse("M214,252 C212,240 220,236 222,226 C228,236 232,242 230,252 Z"), Fill = CaveStage.FlameCore, RenderTransformOrigin = new Point(0.5, 1) };
        stage.Children.Add(flame); stage.Children.Add(core);
        var waving = new[] { CaveMan.Draw(CavePoses.Wave(true)), CaveMan.Draw(CavePoses.Wave(false)) };
        var cheering = new[] { CaveMan.Draw(CavePoses.Cheer()), CaveMan.Draw(CavePoses.CheerCrouch()) };
        var frames = waving;
        var man = new Image { Source = frames[0], Width = CaveMan.Frame.Width * 1.25, Height = CaveMan.Frame.Height * 1.25 };
        Canvas.SetLeft(man, 40); Canvas.SetTop(man, 262 - CaveMan.Frame.Height * 1.25 + 6);
        stage.Children.Add(man);
        var big = new ScaleTransform(1, 1); flame.RenderTransform = big;
        celebrate = on =>
        {
            frames = on ? cheering : waving; man.Source = frames[0];
            if (Motion) big.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.35 : 1, TimeSpan.FromMilliseconds(400)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut } });
            else big.ScaleX = on ? 1.35 : 1;
        };
        if (Motion)
        {
            big.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 1.08, TimeSpan.FromMilliseconds(420)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
            var flickCore = new ScaleTransform(1, 1); core.RenderTransform = flickCore;
            flickCore.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.1, 0.85, TimeSpan.FromMilliseconds(330)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
            var frame = 0; var shownOn = step;
            timer.Tick += (_, _) => { if (step != shownOn) { timer.Stop(); return; } frame ^= 1; man.Source = frames[frame]; };
            timer.Start();
            Closed += (_, _) => timer.Stop();
            stage.Opacity = 0;
            stage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(260) });
        }
        return stage;
    }

    /// <summary>
    /// Step 1 (redone 2 Dec 2026): pick one or more browsers; Corion reads them itself (no export): bookmarks,
    /// saved logins, favourite sites and most used pages, all locally. Browsers not on this PC are greyed out.
    /// </summary>
    private FrameworkElement BookmarksScreen()
    {
        var content = new StackPanel();
        var bring = Primary("Bring them over", () => { });
        var status = new TextBlock { FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        var grid = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        var available = BrowserDataImport.Available();
        foreach (var (id, name, found) in available.OrderByDescending(b => b.Found))
        {
            var card = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement logo = id == "corion4" ? new Image { Source = Logo(), Width = 34, Height = 34 } : BrandMark(id, 34);
            logo.HorizontalAlignment = HorizontalAlignment.Center;
            card.Children.Add(logo);
            card.Children.Add(new TextBlock { Text = name, FontSize = 12.5, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            card.Children.Add(new TextBlock { Text = found ? "On this PC" : "Not on this PC", FontSize = 11, Foreground = found ? Muted : Faint, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var choice = Choice(card, name, 150, 104);
            choice.IsEnabled = found && !bringing && brought is null;
            choice.Opacity = found ? 1 : 0.45;
            choice.IsChecked = picked.Contains(id);
            choice.Checked += (_, _) => { picked.Add(id); Pop(choice); RefreshBring(); };
            choice.Unchecked += (_, _) => { picked.Remove(id); RefreshBring(); };
            grid.Children.Add(choice);
        }
        content.Children.Add(grid);

        // What comes over, as four small marks.
        var what = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (glyph, label) in new[] { ("M6,3 L18,3 L18,21 L12,16 L6,21 Z", "Bookmarks"), ("M12,3 L14.6,8.6 L20.6,9.3 L16.1,13.4 L17.3,19.4 L12,16.4 L6.7,19.4 L7.9,13.4 L3.4,9.3 L9.4,8.6 Z", "Favourite sites"),
                     ("M4,19 L4,11 M10,19 L10,6 M16,19 L16,13 M21,19 L3,19", "Most visited pages"), ("M7,11 L7,8 A5,5 0 0 1 17,8 L17,11 M5,11 L19,11 L19,21 L5,21 Z", "Saved logins") })
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 6) };
            chip.Children.Add(new Path { Data = Geometry.Parse(glyph), Stroke = Muted, StrokeThickness = 1.5, Width = 13, Height = 13, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            chip.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            what.Children.Add(chip);
        }
        content.Children.Add(what);

        var row = new DockPanel { Margin = new Thickness(0, 12, 12, 0), LastChildFill = true };
        bring.MinWidth = 170;
        DockPanel.SetDock(bring, Dock.Left);
        row.Children.Add(bring); row.Children.Add(status);
        content.Children.Add(row);
        var file = Link("Have a bookmarks file (HTML) instead?", () => import());
        file.HorizontalAlignment = HorizontalAlignment.Left; file.Margin = new Thickness(-4, 10, 0, 0);
        content.Children.Add(file);

        void RefreshBring()
        {
            bring.IsEnabled = picked.Count > 0 && !bringing && brought is null;
            bring.Content = brought is not null ? "Brought over" : bringing ? "Bringing…" : picked.Count > 1 ? "Bring them over" : "Bring it over";
            status.Text = brought is not null ? string.Join("\n", brought)
                : bringing ? "Reading " + string.Join(", ", available.Where(b => picked.Contains(b.Id)).Select(b => b.Name)) + " on this PC…"
                : picked.Count == 0 ? (available.Any(b => b.Found) ? "Pick one or more. Nothing leaves this PC." : "No other browser found on this PC. You can skip this step.")
                : "Ready. Nothing leaves this PC.";
            status.Foreground = brought is not null ? Ink : Muted;
        }
        bring.Click += async (_, _) =>
        {
            if (bringing || brought is not null || picked.Count == 0) return;
            bringing = true; RefreshBring();
            foreach (var card in grid.Children.OfType<ToggleButton>()) card.IsEnabled = false;
            var result = await shell.ImportBrowsersAsync(picked.ToArray());
            bringing = false;
            var lines = result is { } done ? done.Lines : ["Something went wrong while reading. Nothing was changed."];
            if (result is { } r && r.Results.Any(x => x.LockedLogins > 0))
                lines.Add("Some logins are locked to their browser; Corion can bring them later from Settings > Saved logins.");
            brought = lines;
            RefreshBring();
        };
        RefreshBring();
        Stagger(grid, 120, 35);
        return StepScreen("Bring your stuff over", "Pick the browsers you're coming from. Corion reads them on this PC and brings everything in. Nothing you saved here is replaced.", content);
    }

    private FrameworkElement SearchScreen()
    {
        var grid = new WrapPanel { Margin = new Thickness(0, 22, 0, 0) };
        var cards = new List<ToggleButton>();
        for (var index = 0; index < engines.Count; index++)
        {
            var i = index;
            var (name, blurb, logo) = engines[i];
            var row = new DockPanel();
            var mark = BrandMark(logo, 36); mark.VerticalAlignment = VerticalAlignment.Center; mark.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(mark);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink });
            text.Children.Add(new TextBlock { Text = blurb, FontSize = 12, Foreground = Muted, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(text);
            var card = Choice(row, name, 380, 82);
            card.IsChecked = engine == i;
            card.Checked += (_, _) => { engine = i; foreach (var other in cards.Where(c => c != card)) other.IsChecked = false; Pop(card); };
            card.Unchecked += (_, _) => { if (engine == i) card.IsChecked = true; };
            cards.Add(card);
            grid.Children.Add(card);
        }
        Stagger(grid, 120, 45);
        return StepScreen("Choose your search engine", "Used when you type in the address bar. Search suggestions keep their current setting.", grid);
    }

    private FrameworkElement ThemeScreen()
    {
        var grid = new WrapPanel { Margin = new Thickness(0, 22, 0, 0) };
        var cards = new List<ToggleButton>();
        foreach (var (id, name, hint) in new[] { ("light", "Light", "Bright and clean"), ("charcoal", "Charcoal", "Corion's dark grey"), ("black", "Black", "True black for OLED"), ("stone", "Stone", "Warm, like the cave") })
        {
            var content = new StackPanel();
            content.Children.Add(ThemePreview(id));
            content.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(2, 12, 0, 0) });
            content.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Muted, Margin = new Thickness(2, 2, 0, 0) });
            var card = Choice(content, name + " theme", 184, 176);
            card.IsChecked = theme == id;
            card.Checked += (_, _) =>
            {
                theme = id;
                foreach (var other in cards.Where(c => c != card)) other.IsChecked = false;
                Pop(card);
                try { settings.Update("themePreset", id); } catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { }
            };
            card.Unchecked += (_, _) => { if (theme == id) card.IsChecked = true; };
            cards.Add(card);
            grid.Children.Add(card);
        }
        Stagger(grid, 120, 50);
        return StepScreen("Pick a theme", "It changes the toolbar, tabs, menus and settings. You'll see it behind this window as you pick.", grid);
    }

    private FrameworkElement DefaultScreen()
    {
        var content = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        // A resting stickman by a small fire, in the style of the painting behind
        // setup. Once Corion is the default, the fire flares and everyone celebrates.
        var scene = CampScene(out var celebrate);
        scene.HorizontalAlignment = HorizontalAlignment.Left; scene.Height = 270; scene.Margin = new Thickness(-30, -20, 0, 0);
        content.Children.Add(scene);
        var status = new TextBlock { FontSize = 13, Foreground = Muted, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        var hint = new TextBlock { Text = "Windows asks you to press Set default next to Corion. You can change it back any time.", FontSize = 13, Foreground = Muted,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        content.Children.Add(hint);
        System.Windows.Threading.DispatcherTimer? watch = null;
        Button? make = null;
        var wasDefault = false;
        void Refresh()
        {
            var isDefault = DefaultBrowserRegistration.IsDefault();
            celebrate(isDefault);
            if (make is not null) { make.Content = isDefault ? "Corion is your default" : "Make Corion default"; make.IsEnabled = !isDefault; }
            if (isDefault)
            {
                hint.Text = "Links from email, chat and other apps now open in Corion.";
                if (!wasDefault && watch is not null) status.Text = "";
                watch?.Stop();
            }
            wasDefault = isDefault;
        }
        make = Primary("Make Corion default", () =>
        {
            // Corion must be registered first, or Windows has nothing to list (QA COR-009).
            try { DefaultBrowserRegistration.Register(); }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            { status.Text = "Corion couldn't add itself to Default apps: " + error.Message; return; }
            try
            {
                using var process = Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Corion") { UseShellExecute = true });
                status.Text = "Press Set default next to Corion in Windows Settings, then come back.";
            }
            catch (System.ComponentModel.Win32Exception error) { status.Text = "Windows Settings didn't open: " + error.Message; return; }
            // Watch for the change, so the fire flares without another click.
            watch ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            watch.Tick -= WatchTick; watch.Tick += WatchTick;
            watch.Start();
        });
        void WatchTick(object? sender, EventArgs e) => Refresh();
        make.HorizontalAlignment = HorizontalAlignment.Left;
        content.Children.Add(make);
        content.Children.Add(status);
        Refresh();
        Activated += (_, _) => Refresh();
        Closed += (_, _) => watch?.Stop();
        return StepScreen("Make Corion your default", "Then links from other apps open here.", content, last: true);
    }

    /// <summary>Common frame for steps 1–4: heading, body, content, then the step bar and buttons.</summary>
    private FrameworkElement StepScreen(string title, string intro, FrameworkElement content, bool last = false)
    {
        var grid = new Grid { Margin = new Thickness(48, 8, 36, 30) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = $"STEP {step} OF 4", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = CaveStage.Ochre, Margin = new Thickness(2, 0, 0, 8) });
        head.Children.Add(Heading(title));
        var body = Body(intro); body.Margin = new Thickness(0, 6, 0, 0); body.MaxWidth = 700; body.HorizontalAlignment = HorizontalAlignment.Left;
        head.Children.Add(body);
        grid.Children.Add(head);
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);

        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        var progress = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        progress.Children.Add(new TextBlock { Text = $"Step {step} of 4", FontSize = 12, Foreground = Faint });
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        for (var i = 1; i <= 4; i++)
        {
            var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 0, 6, 0), Background = i == step ? CaveStage.Ochre : i < step ? Ink : Line, Width = i == step ? 34 : 18 };
            if (i == step && Motion) bar.BeginAnimation(WidthProperty, new DoubleAnimation(18, 34, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            bars.Children.Add(bar);
        }
        progress.Children.Add(bars);
        DockPanel.SetDock(progress, Dock.Left);
        footer.Children.Add(progress);

        var next = Primary(last ? "Finish" : "Next", () =>
        {
            try
            {
                if (step == 2) settings.Update("searchEndpoint", endpoints[engine]);
                if (step == 3) settings.Update("themePreset", theme);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { }
            if (last) Finish(false); else Go(step + 1);
        });
        var back = Secondary("Back", () => Go(step - 1)); back.Margin = new Thickness(0, 0, 12, 0);
        var skip = Link("Skip setup", () => Finish(true)); skip.Margin = new Thickness(0, 0, 18, 0); skip.VerticalAlignment = VerticalAlignment.Center;
        foreach (var element in new FrameworkElement[] { next, back, skip }) { DockPanel.SetDock(element, Dock.Right); footer.Children.Add(element); }
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);
        Stagger(head, 60, 60);
        return grid;
    }

    private void Pop(FrameworkElement card)
    {
        if (!Motion) return;
        var scale = new ScaleTransform(1, 1);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = scale;
        var pop = new DoubleAnimation(0.95, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    // ---------- pictures ----------

    /// <summary>A small browser window in the theme's colours: tab strip, toolbar, page.</summary>
    private static FrameworkElement ThemePreview(string id)
    {
        var (frame, tab, bar, field, text) = id switch
        {
            "light" => ("#F1F3F4", "#FFFFFF", "#FFFFFF", "#F1F3F4", "#3C4043"),
            "black" => ("#000000", "#262626", "#080808", "#101010", "#B8B8B8"),
            "stone" => ("#191715", "#413C36", "#211E1B", "#12110F", "#C7C0B7"),
            _ => ("#101010", "#303030", "#141414", "#090909", "#B6B6B6"),
        };
        var outer = new Border { CornerRadius = new CornerRadius(8), Background = Frozen(frame), BorderBrush = Frozen("#33FFFFFF"), BorderThickness = new Thickness(1), Height = 92, ClipToBounds = true };
        var stack = new StackPanel();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 7, 0, 0) };
        tabs.Children.Add(new Border { Width = 52, Height = 14, CornerRadius = new CornerRadius(4, 4, 0, 0), Background = Frozen(tab) });
        tabs.Children.Add(new Border { Width = 40, Height = 10, Margin = new Thickness(6, 4, 0, 0), CornerRadius = new CornerRadius(3), Background = Frozen("#22888888") });
        stack.Children.Add(tabs);
        var toolbar = new Border { Background = Frozen(bar), Height = 22, Padding = new Thickness(8, 5, 8, 5) };
        toolbar.Child = new Border { CornerRadius = new CornerRadius(6), Background = Frozen(field), BorderBrush = Frozen("#22888888"), BorderThickness = new Thickness(1) };
        stack.Children.Add(toolbar);
        var page = new StackPanel { Margin = new Thickness(10, 9, 10, 0) };
        page.Children.Add(new Border { Height = 5, Width = 70, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2.5), Background = Frozen(text), Opacity = 0.8 });
        page.Children.Add(new Border { Height = 5, Width = 110, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2.5), Background = Frozen(text), Opacity = 0.45, Margin = new Thickness(0, 6, 0, 0) });
        page.Children.Add(new Border { Height = 5, Width = 90, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2.5), Background = Frozen(text), Opacity = 0.45, Margin = new Thickness(0, 6, 0, 0) });
        stack.Children.Add(page);
        outer.Child = stack;
        return outer;
    }

    /// <summary>Browser and search engine marks, drawn as vectors (simplified versions of each brand's logo).</summary>
    internal static FrameworkElement BrandMark(string id, double size)
    {
        // Real icons first (installed app, then the bundled official icon); the drawn marks below are the last resort.
        if (BrandIcons.For(id, size) is { } real) return real;
        var c = new Canvas { Width = 48, Height = 48 };
        Path Shape(string data, string fill) => new() { Data = Geometry.Parse(data), Fill = Frozen(fill) };
        Ellipse Circle(double x, double y, double r, Brush fill) { var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill }; Canvas.SetLeft(e, x - r); Canvas.SetTop(e, y - r); return e; }
        LinearGradientBrush Gradient(string a, string b, double angle) => new((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), angle);
        switch (id)
        {
            case "chrome":
                foreach (var (k, col) in new[] { (1, "#EA4335"), (2, "#FBBC04"), (0, "#34A853") })
                    c.Children.Add(new Path { Data = RingSector(24, 24, 22, 11, k * 120.0), Fill = Frozen(col) });
                c.Children.Add(Circle(24, 24, 11, Brushes.White));
                c.Children.Add(Circle(24, 24, 8.5, Frozen("#4285F4")));
                break;
            case "edge":
                c.Children.Add(Circle(24, 24, 22, Gradient("#0C59A4", "#35C1F1", 45)));
                c.Children.Add(Shape("M10,30 C10,16 30,10 38,22 C41,27 38,33 31,33 L20,33 C21,39 30,42 38,38 C33,45 14,45 10,30 Z", "#5BE08A"));
                c.Children.Add(Shape("M20,33 C21,27 26,25 31,26 C34,27 35,30 31,33 Z", "#0C59A4"));
                break;
            case "firefox":
                c.Children.Add(Circle(24, 24, 22, Gradient("#FFBD4F", "#E31587", 60)));
                c.Children.Add(Circle(26, 25, 13, Frozen("#592ACB")));
                c.Children.Add(Shape("M7,20 C8,9 22,3 33,8 C24,8 18,13 19,20 C15,17 10,17 7,20 Z", "#FF9640"));
                break;
            case "brave":
            case "brave-search":
                c.Children.Add(Shape("M24,3 L36,6 L42,14 L39,32 L24,45 L9,32 L6,14 L12,6 Z", "#FB542B"));
                c.Children.Add(Shape("M18,18 L24,16 L30,18 L28,26 L24,30 L20,26 Z", "#FFFFFF"));
                break;
            case "opera":
                c.Children.Add(new Path { Data = Geometry.Combine(new EllipseGeometry(new Point(24, 24), 21, 22), new EllipseGeometry(new Point(24, 24), 9, 16), GeometryCombineMode.Exclude, null), Fill = Gradient("#FF1B2D", "#A70014", 90) });
                break;
            case "operagx":
                // No tile behind it: the logo sits straight on the card like the others.
                c.Children.Add(new Path { Data = Geometry.Combine(new EllipseGeometry(new Point(24, 24), 21, 22), new EllipseGeometry(new Point(24, 24), 9, 15), GeometryCombineMode.Exclude, null), Fill = Frozen("#FA1E4E") });
                c.Children.Add(new Path { Data = Geometry.Parse("M24,2 C36,2 45,12 45,24"), Stroke = Frozen("#FF6B8A"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                break;
            case "vivaldi":
                c.Children.Add(new Rectangle { Width = 44, Height = 44, RadiusX = 11, RadiusY = 11, Fill = Gradient("#EF3939", "#C6222A", 90) });
                Canvas.SetLeft(c.Children[^1], 2); Canvas.SetTop(c.Children[^1], 2);
                c.Children.Add(new Path { Data = Geometry.Parse("M13,15 L24,35 L35,15"), Stroke = Brushes.White, StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
                break;
            case "zen":
                c.Children.Add(Circle(24, 24, 22, Frozen("#1A1A1A")));
                foreach (var r in new[] { 16.0, 10.5, 5.0 })
                    c.Children.Add(new Ellipse { Width = r * 2, Height = r * 2, Stroke = Frozen("#F2F2F2"), StrokeThickness = 2.4, Margin = new Thickness(24 - r, 24 - r, 0, 0) });
                break;
            case "duck":
                c.Children.Add(Circle(24, 24, 22, Frozen("#DE5833")));
                c.Children.Add(Circle(24, 24, 15, Brushes.White));
                c.Children.Add(Circle(21, 20, 5.5, Frozen("#DE5833")));
                c.Children.Add(Circle(22, 19, 2, Frozen("#2D2D2D")));
                c.Children.Add(Shape("M18,30 C22,33 28,33 31,29 L25,27 Z", "#67BD47"));
                break;
            case "google":
                foreach (var (from, sweep, col) in new[] { (-40.0, 95.0, "#EA4335"), (55.0, 70.0, "#FBBC04"), (125.0, 100.0, "#34A853"), (225.0, 95.0, "#4285F4") })
                    c.Children.Add(new Path { Data = Arc(24, 24, 17, from + 180, sweep), Stroke = Frozen(col), StrokeThickness = 8 });
                c.Children.Add(new Rectangle { Width = 17, Height = 8, Fill = Frozen("#4285F4") });
                Canvas.SetLeft(c.Children[^1], 24); Canvas.SetTop(c.Children[^1], 20);
                break;
            case "bing":
                c.Children.Add(Shape("M10,4 L19,7 L19,35 L30,28 L25,25 L22,18 L39,24 L39,33 L19,45 L10,40 Z", "#00A99D"));
                break;
            default: // an HTML bookmarks file
                c.Children.Add(Shape("M11,4 L29,4 L39,14 L39,44 L11,44 Z", "#2A2A2A"));
                c.Children.Add(new Path { Data = Geometry.Parse("M11,4 L29,4 L39,14 L39,44 L11,44 Z M29,4 L29,14 L39,14 M17,26 L13,30 L17,34 M33,26 L37,30 L33,34 M27,23 L23,37"), Stroke = Ink, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                break;
        }
        return new Viewbox { Width = size, Height = size, Child = c };
    }

    private static Geometry RingSector(double cx, double cy, double outer, double inner, double start)
    {
        Point At(double r, double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));
        var offset = Math.Acos(inner / outer) * 180 / Math.PI;
        var f = new PathFigure { StartPoint = At(inner, start), IsClosed = true };
        f.Segments.Add(new LineSegment(At(outer, start + offset), true));
        f.Segments.Add(new ArcSegment(At(outer, start + 120 + offset), new Size(outer, outer), 0, false, SweepDirection.Clockwise, true));
        f.Segments.Add(new LineSegment(At(inner, start + 120), true));
        f.Segments.Add(new ArcSegment(At(inner, start), new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true));
        return new PathGeometry(new[] { f });
    }

    private static Geometry Arc(double cx, double cy, double r, double start, double sweep)
    {
        Point At(double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));
        var f = new PathFigure { StartPoint = At(start) };
        f.Segments.Add(new ArcSegment(At(start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { f });
    }
}
