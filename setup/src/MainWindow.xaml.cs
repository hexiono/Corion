using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CorionSetup;

/// <summary>
/// Corion 5.0 Setup, UI preview. Every screen and transition of the new installer with
/// simulated progress. It installs nothing: no files, shortcuts or registry entries are written.
/// </summary>
public partial class MainWindow : Window
{
    // Placeholder sizes for the preview; the real installer will read them from its payload.
    private const long RustBytes = 186L << 20, ChromiumBytes = 412L << 20;
    private const int RustFiles = 214, ChromiumFiles = 471;

    private readonly bool _motion = SystemParameters.ClientAreaAnimation;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly List<(string Key, double Until)> _steps = new();
    private readonly List<(Grid Icon, TextBlock Label)> _stepRows = new();
    private Grid _current;
    private double _percent;
    private int _tipIndex, _tick;
    private enum Job { Install, Remove, Repair }
    private Job _job;
    private bool _repairFails;
    private bool _removing => _job == Job.Remove;
    private int _doneTicks;

    public MainWindow()
    {
        InitializeComponent();
        _current = WelcomePanel;
        SourceInitialized += (_, _) => WindowFrame.Apply(this);
        _ticker.Tick += OnTick;
        _tipTimer.Tick += (_, _) => NextTip();
        Loaded += OnLoaded;
        KeyDown += OnKey;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FolderBox.Text = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Corion 5");
        BuildImportChips();
        InitReal();
        RefreshLanguage();
        BuildWordmark();
        StartAmbient();
        BuildEngineDecor();
        BuildEngineLogos();
        var start = App.StartScreen.ToLowerInvariant();
        if (start == "welcome") PlayCaveIntro();
        else { ShowIntroInstantly(); JumpTo(start); }
    }

    // ---------------- navigation ----------------

    private void Go(Grid next, bool forward = true)
    {
        if (next == _current) return;
        var previous = _current;
        _current = next;
        next.Visibility = Visibility.Visible;
        // End screens: the caveman cheers, waves goodbye, or sits slumped.
        if (next == FinishPanel) PlayManLoop(FinishMan, 4, ManCrouch, ManCheer);
        else if (next == RemovedPanel) PlayManLoop(ByeMan, 6, ManWave);
        else if (next == RepairFailedPanel) PlayManLoop(SadMan, 1, ManSlump);
        else _manLoop.Stop();
        // More of the cave painting shows on the welcome screen; other screens dim it for reading.
        var veil = next == WelcomePanel ? 0.3 : next == ProgressPanel ? 0.8 : 0.92;
        if (_motion) CaveVeil.BeginAnimation(OpacityProperty, new DoubleAnimation(veil, Ms(600)));
        else CaveVeil.Opacity = veil;
        var wash = next == WelcomePanel ? 1.0 : 0.0;
        if (_motion) WelcomeWash.BeginAnimation(OpacityProperty, new DoubleAnimation(wash, Ms(600)));
        else WelcomeWash.Opacity = wash;
        if (!_motion)
        {
            previous.Visibility = Visibility.Collapsed;
            next.Opacity = 1;
            return;
        }
        var shift = forward ? 24 : -24;
        var outShift = new TranslateTransform();
        previous.RenderTransform = outShift;
        var fadeOut = new DoubleAnimation(1, 0, Ms(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fadeOut.Completed += (_, _) => { if (_current != previous) previous.Visibility = Visibility.Collapsed; previous.BeginAnimation(OpacityProperty, null); previous.Opacity = 1; };
        previous.BeginAnimation(OpacityProperty, fadeOut);
        outShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -shift / 2.0, Ms(160)));

        var inShift = new TranslateTransform(shift, 0);
        next.RenderTransform = inShift;
        next.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(300)) { BeginTime = Ms(110), EasingFunction = ease });
        inShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shift, 0, Ms(340)) { BeginTime = Ms(110), EasingFunction = ease });
    }

    /// <summary>F1–F9 jump between screens (preview only); also used for screen= on the command line.</summary>
    private void JumpTo(string screen)
    {
        _ticker.Stop();
        _tipTimer.Stop();
        switch (screen)
        {
            case "engine": UpdateEngineSummary(); Go(EnginePanel); break;
            case "options": ErrorCard.Visibility = Visibility.Collapsed; FolderBox.Tag = null; UpdateSpace(); Go(OptionsPanel); break;
            case "error": UpdateSpace(); FolderBox.Text = @"D:\"; ShowFolderError(@"D:\"); Go(OptionsPanel); break;
            case "progress": StartProgress(Job.Install); break;
            case "repair": StartProgress(Job.Repair); break;
            case "repairfail": StartProgress(Job.Repair, fail: true); break;
            case "repairfailed": Go(RepairFailedPanel); break;
            case "finish": ShowFinish(); break;
            case "manage": ShowManage(); break;
            case "remove": Go(RemovePanel); break;
            case "removed": Go(RemovedPanel); break;
            case "uninstall": StartProgress(Job.Remove); break;
            default: Go(WelcomePanel, false); break;
        }
    }

    /// <summary>F1-F9 and F11/F12 jump between screens (F10 is the Windows menu key, so it is skipped).</summary>
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (IntroStage.Visibility == Visibility.Visible) { EndCaveIntro(); e.Handled = true; return; }
        var keys = new Dictionary<Key, string>
        {
            [Key.F1] = "welcome", [Key.F2] = "engine", [Key.F3] = "options", [Key.F4] = "error", [Key.F5] = "progress",
            [Key.F6] = "finish", [Key.F7] = "manage", [Key.F8] = "remove", [Key.F9] = "uninstall", [Key.F11] = "repair", [Key.F12] = "repairfail",
        };
        if (!Real && keys.TryGetValue(e.Key, out var screen)) { JumpTo(screen); e.Handled = true; }
        else if (e.Key == Key.Escape && _current != ProgressPanel) Close();
    }

    // ---------------- welcome ----------------

    // The start page's CORION: picture letters with a cream outline.
    private void BuildWordmark() => CorionWordmark.WordmarkLetters.Build(Wordmark, 58);

    private void PlayIntro(bool lettersIn = false)
    {
        var back = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
        Fade(WelcomeLogo, 1, 450, 120);
        Animate(LogoScale, ScaleTransform.ScaleXProperty, 1, 650, 120, back);
        Animate(LogoScale, ScaleTransform.ScaleYProperty, 1, 650, 120, back);
        var delay = lettersIn ? 0 : 260;
        if (!lettersIn) foreach (UIElement letter in Wordmark.Children)
        {
            Fade(letter, 1, 320, delay);
            Animate((TranslateTransform)letter.RenderTransform, TranslateTransform.YProperty, 0, 400, delay, smooth);
            delay += 45;
        }
        Fade(WelcomeCopy, 1, 600, delay + 80);
        Animate(WelcomeCopyShift, TranslateTransform.YProperty, 0, 700, delay + 80, smooth);
        Fade(WelcomeActions, 1, 500, delay + 320);
        Animate(WelcomeActionsShift, TranslateTransform.YProperty, 0, 600, delay + 320, smooth);
    }

    private void ShowIntroInstantly()
    {
        foreach (UIElement letter in Wordmark.Children) { letter.Opacity = 1; ((TranslateTransform)letter.RenderTransform).Y = 0; }
        WelcomeLogo.Opacity = WelcomeCopy.Opacity = WelcomeActions.Opacity = 1;
        LogoScale.ScaleX = LogoScale.ScaleY = 1;
        WelcomeCopyShift.Y = WelcomeActionsShift.Y = 0;
    }

    // ---------------- cave paintings ----------------

    private static readonly string[] Caves = { "cave-hunt.jpg", "cave-horse.jpg", "cave-boar.jpg" };
    private readonly DispatcherTimer _caveTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private int _cave;

    private void StartAmbient()
    {
        _caveTimer.Tick += (_, _) => ShowCave((_cave + 1) % Caves.Length);
        _caveTimer.Start();
        if (!_motion) return;
        // The cave wall drifts very slowly, like light moving over rock.
        Loop(CaveScale, ScaleTransform.ScaleXProperty, 1.04, 1.1, 38000);
        Loop(CaveScale, ScaleTransform.ScaleYProperty, 1.04, 1.1, 38000);
        Loop(CaveShift, TranslateTransform.XProperty, 0, -22, 29000);
        Loop(CaveShift, TranslateTransform.YProperty, 0, 10, 23000);
    }

    private static System.Windows.Media.Imaging.BitmapImage CaveBitmap(string file)
    {
        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri("pack://application:,,,/" + file);
        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Crossfades to another painting: the next one fades in on top, then becomes the base.</summary>
    private void ShowCave(int index)
    {
        if (index == _cave) return;
        _cave = index;
        var next = CaveBitmap(Caves[index]);
        if (!_motion) { CaveImage.Source = next; return; }
        CaveImageNext.Source = next;
        var fade = new DoubleAnimation(0, 1, Ms(1800)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        fade.Completed += (_, _) =>
        {
            CaveImage.Source = next;
            CaveImageNext.BeginAnimation(OpacityProperty, null);
            CaveImageNext.Opacity = 0;
        };
        CaveImageNext.BeginAnimation(OpacityProperty, fade);
    }

    private void OnStart(object sender, RoutedEventArgs e) { UpdateEngineSummary(); Go(EnginePanel); }
    private void OnManage(object sender, RoutedEventArgs e) => ShowManage();
    private void OnBackToWelcome(object sender, RoutedEventArgs e) => Go(WelcomePanel, false);

    // ---------------- engine ----------------

    // 5.0-Rust is still in the works (comes in 2027), so it can never be picked in this setup.
    private static readonly bool RustAvailable = false;
    private bool WantsRust => RustAvailable && RustCard.IsChecked == true;
    private bool WantsChromium => ChromiumCard.IsChecked == true;

    private void OnEngineChanged(object sender, RoutedEventArgs e)
    {
        if (!RustAvailable && ReferenceEquals(sender, RustCard) && RustCard.IsChecked == true) { RustCard.IsChecked = false; return; }
        if (IsLoaded) { UpdateEngineSummary(); UpdateDecorState(); }
    }

    /// <summary>The Rust card can't be picked: swallow clicks unless they land on its "Find out more" link.</summary>
    private void OnRustCardPreviewMouse(object sender, MouseButtonEventArgs e)
    {
        if (RustAvailable) return;
        for (var d = e.OriginalSource as DependencyObject; d != null && !ReferenceEquals(d, RustCard); d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (d is Button) return;
        e.Handled = true;
    }

    private void OnRustCardPreviewKey(object sender, KeyEventArgs e)
    {
        if (!RustAvailable && (e.Key == Key.Space || e.Key == Key.Enter) && ReferenceEquals(e.OriginalSource, RustCard)) e.Handled = true;
    }

    private void UpdateEngineSummary()
    {
        var any = WantsRust || WantsChromium;
        EngineContinue.IsEnabled = any;
        EngineHint.Text = any ? Strings.T("engine.hint") : Strings.T("engine.none");
        EngineHint.Foreground = any ? (Brush)FindResource("Faint") : (Brush)FindResource("ErrorText");
        EngineSize.Text = any ? Strings.T("engine.size", Size(NeededBytes)) : "";
    }

    private long NeededBytes => (WantsRust ? RustBytes : 0) + (WantsChromium ? ChromiumBytes : 0);

    /// <summary>"Find out more" on either card. Opens the site; it doesn't pick or unpick the card.</summary>
    private void OnFindOutMore(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenSite("https://corion.space");
    }

    private void OnEngineContinue(object sender, RoutedEventArgs e)
    {
        ErrorCard.Visibility = Visibility.Collapsed;
        FolderBox.Tag = null;
        UpdateSpace();
        Go(OptionsPanel);
    }

    // ---------------- options ----------------

    private void OnBackToEngine(object sender, RoutedEventArgs e) => Go(EnginePanel, false);

    private void OnFolderChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateSpace();
        if (ErrorCard.Visibility == Visibility.Visible) { ErrorCard.Visibility = Visibility.Collapsed; FolderBox.Tag = null; }
    }

    private void UpdateSpace()
    {
        string free = null;
        try
        {
            var root = System.IO.Path.GetPathRoot(FolderBox.Text.Trim());
            var drive = string.IsNullOrEmpty(root) ? null : new DriveInfo(root);
            if (drive != null && drive.IsReady) free = Size(drive.AvailableFreeSpace);
        }
        catch { }
        var needed = Size(Math.Max(NeededBytes, ChromiumBytes));
        SpaceText.Text = free == null ? Strings.T("options.spaceonly", needed) : Strings.T("options.space", needed, free);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var picked = FolderPicker.Pick(new WindowInteropHelper(this).Handle, Strings.T("options.folder"), FolderBox.Text);
        if (!string.IsNullOrEmpty(picked)) FolderBox.Text = System.IO.Path.Combine(picked, "Corion 5");
    }

    /// <summary>Browsers to bring bookmarks and saved logins from. Setup only checks which folders exist; the ticked ones go to
    /// import-request.json in the install folder and Corion itself reads them on its first start (BrowserDataImport.cs).</summary>
    private void BuildImportChips()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var sources = new (string Name, string Folder, string Id)[]
        {
            ("Corion 4", System.IO.Path.Combine(local, "Corion", "Shell"), "corion4"),
            ("Google Chrome", System.IO.Path.Combine(local, "Google", "Chrome", "User Data"), "chrome"),
            ("Firefox", System.IO.Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"), "firefox"),
            ("Edge", System.IO.Path.Combine(local, "Microsoft", "Edge", "User Data"), "edge"),
            ("Brave", System.IO.Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), "brave"),
            ("Vivaldi", System.IO.Path.Combine(local, "Vivaldi", "User Data"), "vivaldi"),
            ("Opera", System.IO.Path.Combine(roaming, "Opera Software", "Opera Stable"), "opera"),
            ("Opera GX", System.IO.Path.Combine(roaming, "Opera Software", "Opera GX Stable"), "operagx"),
        };
        // Every browser is always offered, so people see what's possible; the ones found on this PC
        // are listed first, and Corion 4 is picked when it's there.
        var found = sources.OrderByDescending(s => Directory.Exists(s.Folder)).ThenBy(s => Array.IndexOf(sources, s)).ToList();
        ImportChips.Children.Clear();
        foreach (var source in found)
        {
            // 2 Dec 2026: each browser's own icon beside its name (installed app icon, else the official one).
            var here = Directory.Exists(source.Folder);
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = CorionSetup.Ui.BrowserIcons.For(source.Id);
            if (icon != null)
            {
                var picture = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(-4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = here ? 1 : 0.4 };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                chipContent.Children.Add(picture);
            }
            chipContent.Children.Add(new TextBlock { Text = source.Name, VerticalAlignment = VerticalAlignment.Center });
            ImportChips.Children.Add(new ToggleButton
            {
                Style = (Style)FindResource("Chip"), Content = chipContent, Tag = source.Id, IsEnabled = here,
                IsChecked = source.Name == "Corion 4" && Directory.Exists(source.Folder), Margin = new Thickness(0, 0, 8, 8),
            });
        }
        ImportNone.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool WantsImport => ImportChips.Children.OfType<ToggleButton>().Any(c => c.IsChecked == true);

    private void OnInstall(object sender, RoutedEventArgs e)
    {
        var text = FolderBox.Text.Trim().Trim('"');
        var full = text.Length >= 3 && char.IsLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/');
        if (!full) { ShowFolderError(null); return; }
        if (text.TrimEnd('\\', '/').Length <= 2) { ShowFolderError(text.Substring(0, 2) + "\\"); return; }
        if (Real) { _ = RealInstallAsync(text, Job.Install); return; }
        StartProgress(Job.Install);
    }

    private void ShowFolderError(string driveRoot)
    {
        ErrorBody.Text = driveRoot == null ? Strings.T("error.notfull") : Strings.T("error.body", driveRoot);
        ErrorCard.Visibility = Visibility.Visible;
        FolderBox.Tag = "error";
        CopyButton.Content = FindResource("s.error.copy");
        if (_motion)
        {
            var shake = new DoubleAnimationUsingKeyFrames { Duration = Ms(360) };
            foreach (var (x, t) in new[] { (0.0, 0), (-6.0, 60), (5.0, 130), (-3.0, 200), (2.0, 270), (0.0, 360) })
                shake.KeyFrames.Add(new LinearDoubleKeyFrame(x, KeyTime.FromTimeSpan(Ms(t))));
            var shift = new TranslateTransform();
            ErrorCard.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.XProperty, shake);
            ErrorCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)));
        }
    }

    private void OnCopyError(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Strings.T("error.title") + Environment.NewLine + ErrorBody.Text); } catch { }
        CopyButton.Content = FindResource("s.error.copied");
    }

    // ---------------- progress (simulated) ----------------

    private void StartProgress(Job job, bool fail = false)
    {
        _job = job;
        _repairFails = job == Job.Repair && fail;
        var removing = job == Job.Remove;
        _steps.Clear();
        if (removing)
        {
            _steps.Add(("progress.step.remove", 70));
            _steps.Add(("progress.step.windows", 100));
        }
        else if (job == Job.Repair)
        {
            _steps.Add(("progress.step.verify", 40));
            _steps.Add(("progress.step.restore", 85));
            _steps.Add(("progress.step.finish", 100));
        }
        else
        {
            _steps.Add(("progress.step.unpack", 64));
            _steps.Add(("progress.step.check", 82));
            _steps.Add(("progress.step.shortcuts", 88));
            if (WantsImport) _steps.Add(("progress.step.import", 95));
            _steps.Add(("progress.step.finish", 100));
        }
        BuildStepRows();
        SetStageDirection(removing);
        SetRepairStage(job == Job.Repair);
        ProgressTitle.Text = Strings.T(ProgressTitleKey);
        CancelButton.Visibility = job == Job.Install ? Visibility.Visible : Visibility.Collapsed;
        TipText.Visibility = job == Job.Install ? Visibility.Visible : Visibility.Collapsed;
        _percent = 0;
        _tick = 0;
        _doneTicks = 0;
        _huntWidth = -1;
        _tipIndex = 0;
        TipText.Text = Strings.T("progress.tip1");
        UpdateProgress();
        Go(ProgressPanel);
        _ticker.Start();
        if (job == Job.Install) _tipTimer.Start();
    }

    private string ProgressTitleKey => _job switch
    {
        Job.Remove => "progress.removing",
        Job.Repair => _repairFails && _failTicks > 0 ? "progress.repairfail" : "progress.repairing",
        _ => "progress.title",
    };

    private void BuildStepRows()
    {
        StepList.Children.Clear();
        _stepRows.Clear();
        foreach (var step in _steps)
        {
            var icon = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = Strings.T(step.Key), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
            row.Children.Add(icon);
            row.Children.Add(label);
            StepList.Children.Add(row);
            _stepRows.Add((icon, label));
        }
    }

    private void OnTick(object sender, EventArgs e)
    {
        _tick++;
        if (RealTick()) return;
        // A failing repair stalls at 78%: the fire dies, he throws the stone, then the "didn't finish" screen.
        if (_repairFails && _percent >= 78)
        {
            _failTicks++;
            if (_failTicks == 1) ProgressTitle.Text = Strings.T(ProgressTitleKey);
            UpdateProgress();
            if (_failTicks > 90) { _ticker.Stop(); Go(RepairFailedPanel); }
            return;
        }
        // Uneven speed so it feels like real work: unpacking is steady, checks are quick, shortcuts pause briefly.
        var speed = _job switch
        {
            Job.Remove => 0.85,
            Job.Repair => _percent < 40 ? 0.7 : _percent < 85 ? 0.45 : 0.6,
            _ => _percent < 64 ? 0.62 : _percent < 82 ? 0.9 : _percent < 88 ? 0.35 : 0.55,
        };
        _percent = Math.Min(100, _percent + speed);
        UpdateProgress();
        if (_percent >= 100) _doneTicks++;
        // Keep animating for a moment at 100%: the hunter cheers, the man escapes, or the fire roars.
        if (_doneTicks > (_job == Job.Install ? 34 : 44))
        {
            _ticker.Stop();
            _tipTimer.Stop();
            if (_removing) Go(RemovedPanel); else ShowFinish();
        }
    }

    private void UpdateProgress()
    {
        var totalFiles = _removing ? (RustAvailable ? RustFiles : 0) + ChromiumFiles : (WantsRust ? RustFiles : 0) + (WantsChromium ? ChromiumFiles : 0);
        var unpackShare = Math.Min(1, _percent / (_job switch { Job.Remove => 70, Job.Repair => 85, _ => 64 }));
        ProgressFiles.Text = Strings.T("progress.files", (int)(totalFiles * unpackShare), totalFiles);
        if (_job == Job.Repair) UpdateFire(); else UpdateHunt();

        var active = _steps.FindIndex(s => _percent < s.Until);
        if (active < 0) active = _steps.Count;
        for (var i = 0; i < _stepRows.Count; i++)
        {
            var (icon, label) = _stepRows[i];
            var state = i < active ? 2 : i == active ? 1 : 0;
            if ((int?)icon.Tag == state) { if (state == 1) PulseActive(icon); continue; }
            icon.Tag = state;
            icon.Children.Clear();
            if (state == 2)
            {
                icon.Children.Add(new Ellipse { Fill = (Brush)FindResource("Text") });
                icon.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M1,4 L3.6,6.6 L8.5,1.5"), Stroke = Brushes.Black, StrokeThickness = 1.6, Width = 9.5, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                label.Foreground = (Brush)FindResource("Muted");
            }
            else if (state == 1)
            {
                icon.Children.Add(new Ellipse { Stroke = (Brush)FindResource("Text"), StrokeThickness = 1.5 });
                icon.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = (Brush)FindResource("Text") });
                label.Foreground = (Brush)FindResource("Text");
                label.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                icon.Children.Add(new Ellipse { Stroke = (Brush)FindResource("Line"), StrokeThickness = 1.5 });
                label.Foreground = (Brush)FindResource("Faint");
                label.FontWeight = FontWeights.Normal;
            }
            if (state != 1) label.FontWeight = FontWeights.Normal;
        }
    }

    private void PulseActive(Grid icon)
    {
        if (icon.Children.Count < 2) return;
        icon.Children[1].Opacity = 0.55 + 0.45 * Math.Abs(Math.Sin(_tick / 9.0));
    }

    private void NextTip()
    {
        _tipIndex = (_tipIndex + 1) % 5;
        if (!_motion) { TipText.Text = Strings.T("progress.tip" + (_tipIndex + 1)); return; }
        var fade = new DoubleAnimation(1, 0, Ms(220));
        fade.Completed += (_, _) => { TipText.Text = Strings.T("progress.tip" + (_tipIndex + 1)); TipText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(320))); };
        TipText.BeginAnimation(OpacityProperty, fade);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (Real) { ConfirmRealCancel(); return; }
        _ticker.Stop();
        _tipTimer.Stop();
        Go(OptionsPanel, false);
    }

    // ---------------- finish ----------------

    private void ShowFinish()
    {
        FinishPath.Text = Strings.T("finish.installed", FolderBox.Text.Trim());
        FinishTitle.Text = Strings.T(_job == Job.Repair ? "finish.repaired" : "finish.title");
        FinishBody.Text = Strings.T(_job == Job.Repair ? "finish.repaired.body" : "finish.body");
        OpenButtons.Children.Clear();
        var engines = new List<string>();
        if (WantsChromium) engines.Add("Corion Chromium");
        if (WantsRust) engines.Add("Corion Rust");
        if (engines.Count == 0) engines.Add("Corion Chromium");
        if (Real) { engines.Clear(); engines.Add(_engine.AppName); FinishPath.Text = Strings.T("finish.installed", _installedFolder); }
        for (var i = 0; i < engines.Count; i++)
        {
            var button = new Button
            {
                Style = (Style)FindResource(i == 0 ? "Primary" : "Secondary"),
                Content = Strings.T("finish.open", engines[i]),
                Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0),
                MinWidth = 190,
            };
            if (Real) button.Click += OnOpenInstalled; else button.Click += OnPreviewOnly;
            OpenButtons.Children.Add(button);
        }
        DefaultLink.Visibility = Real || DefaultSwitch.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        Go(FinishPanel);
        if (_motion)
        {
            DoneTick.StrokeDashOffset = 12;
            DoneTick.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(12, 0, Ms(420)) { BeginTime = Ms(380), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var pop = new DoubleAnimation(0.6, 1, Ms(520)) { BeginTime = Ms(150), EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
            DoneScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            DoneScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        if (!Real && DefaultSwitch.IsChecked == true) ShowToast();
    }

    // ---------------- manage / uninstall ----------------

    private void ShowManage()
    {
        ManageSub.Text = Strings.T("manage.sub", FolderBox.Text.Trim(), "5.0-Chromium");
        Go(ManagePanel);
    }

    // Preview: Repair succeeds; hold Shift while clicking it to see a failed repair.
    private void OnRepair(object sender, RoutedEventArgs e)
    {
        if (Real) { _ = RealInstallAsync(_existingFolder, Job.Repair); return; }
        StartProgress(Job.Repair, fail: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }
    private void OnRepairRetry(object sender, RoutedEventArgs e) { if (Real) _ = RealInstallAsync(_existingFolder, Job.Repair); else StartProgress(Job.Repair); }
    private void OnChangeEngines(object sender, RoutedEventArgs e) { UpdateEngineSummary(); Go(EnginePanel); }
    private void OnUninstallAsk(object sender, RoutedEventArgs e) => Go(RemovePanel);
    private void OnUninstall(object sender, RoutedEventArgs e) { if (Real) _ = RealUninstallAsync(); else StartProgress(Job.Remove); }

    // ---------------- after uninstall ----------------

    private void OnTellWhy(object sender, RoutedEventArgs e) => OpenSite("https://corion.space/goodbye.html");
    private void OnDiscord(object sender, RoutedEventArgs e) => OpenSite("https://discord.gg/rkgWMrTamV");
    private void OnPrivacy(object sender, RoutedEventArgs e) => OpenSite("https://corion.space/legal.html#privacy");

    private static void OpenSite(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ---------------- language ----------------

    private void OnLanguage(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LanguageButton, Placement = PlacementMode.Bottom };
        foreach (var (code, name) in Strings.Languages)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = code == Strings.Code, Foreground = (Brush)FindResource("Text") };
            item.Click += (_, _) => { Strings.Use(code); RefreshLanguage(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>XAML text follows DynamicResource; this refreshes the few strings built in code.</summary>
    private void RefreshLanguage()
    {
        LanguageName.Text = Strings.NameOf(Strings.Code);
        Title = Strings.T("title");
        ApplyRealText();
        UpdateEngineSummary();
        UpdateSpace();
        if (ErrorCard.Visibility == Visibility.Visible) ShowFolderError(FolderBox.Text.Trim().Length >= 2 && FolderBox.Text.Trim()[1] == ':' ? FolderBox.Text.Trim().Substring(0, 2) + "\\" : null);
        for (var i = 0; i < _stepRows.Count && i < _steps.Count; i++) _stepRows[i].Label.Text = Strings.T(_steps[i].Key);
        if (_current == ProgressPanel) { ProgressTitle.Text = Strings.T(ProgressTitleKey); TipText.Text = Strings.T("progress.tip" + (_tipIndex + 1)); UpdateProgress(); }
        if (_current == FinishPanel) ShowFinish();
        if (_current == ManagePanel) ManageSub.Text = Strings.T("manage.sub", FolderBox.Text.Trim(), "5.0-Chromium");
    }

    // ---------------- window ----------------

    private void OnTitleDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnPreviewOnly(object sender, RoutedEventArgs e) => ShowToast();

    private void ShowToast()
    {
        var show = new DoubleAnimationUsingKeyFrames { Duration = Ms(2600) };
        show.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(200))));
        show.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(2200))));
        show.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(Ms(2600))));
        Toast.BeginAnimation(OpacityProperty, show);
    }

    // ---------------- helpers ----------------

    private static string Size(long bytes)
    {
        if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0") + " GB";
        return Math.Round(bytes / (double)(1L << 20)) + " MB";
    }

    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    private void Fade(UIElement element, double to, int ms, int delay)
    {
        if (!_motion) { element.Opacity = to; return; }
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, Ms(ms)) { BeginTime = Ms(delay), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void Animate(Animatable target, DependencyProperty property, double to, int ms, int delay, IEasingFunction ease)
    {
        if (!_motion) { target.SetValue(property, to); return; }
        target.BeginAnimation(property, new DoubleAnimation(to, Ms(ms)) { BeginTime = Ms(delay), EasingFunction = ease });
    }

    private void Animate(UIElement target, DependencyProperty property, double to, int ms, int delay, IEasingFunction ease)
    {
        if (!_motion) { target.SetValue(property, to); return; }
        target.BeginAnimation(property, new DoubleAnimation(to, Ms(ms)) { BeginTime = Ms(delay), EasingFunction = ease });
    }

    private static void Loop(Animatable target, DependencyProperty property, double from, double to, int ms) =>
        target.BeginAnimation(property, new DoubleAnimation(from, to, Ms(ms)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
}
