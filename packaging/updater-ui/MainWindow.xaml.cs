using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Corion.Shell;

namespace CorionUpdater;

/// <summary>
/// Corion Updater in the Corion 5.0 Setup look: cave paintings behind, the hunter looking out while
/// it checks, the welcome layout when an update is ready, and the hunt as the progress bar.
/// </summary>
public partial class MainWindow : Window
{
    private readonly bool _motion = SystemParameters.ClientAreaAnimation;
    private readonly UpdaterEngine _engine;
    private readonly AutomaticUpdateManifest? _found;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly List<(string Text, double Until)> _steps = new();
    private readonly List<(Grid Icon, TextBlock Label)> _stepRows = new();
    private AutomaticUpdateManifest? _manifest;
    private CancellationTokenSource? _work;
    private Grid _current;
    private double _percent, _target;
    private int _tick, _doneTicks, _tipIndex;
    private bool _busy, _installing, _finished, _looking;
    private string _errorText = "";

    private static readonly string[] Tips =
    {
        "If anything goes wrong, your Corion stays exactly as it was.",
        "The update is checked against Corion's signature before it installs.",
        "Your tabs come back when Corion reopens.",
        "Updates are free and never need an account.",
    };

    internal MainWindow(UpdaterEngine engine, AutomaticUpdateManifest? found)
    {
        InitializeComponent();
        _engine = engine;
        _found = found;
        _current = CheckPanel;
        Title = TitleText.Text = engine.Target.AppName + " Updater";
        PreviewBadge.Visibility = engine.Preview ? Visibility.Visible : Visibility.Collapsed;
        SourceInitialized += (_, _) => WindowFrame.Apply(this);
        _ticker.Tick += OnTick;
        _tipTimer.Tick += (_, _) => NextTip();
        Closing += OnClosing;
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) Close(); };
        Loaded += (_, _) =>
        {
            StartAmbient();
            BuildWordmark();
            if (_found is not null) ShowAvailable(_found); else _ = CheckAsync();
        };
    }

    private string Current => UpdaterTarget.Display(_engine.Target.Current);

    // ---------------- check: the hunter looks out over the rock ----------------

    // Looks right, peers harder, then the same the other way.
    private static readonly ImageSource[] LookArt =
    {
        CaveMan.Draw(CavePoses.Look(false)), CaveMan.Draw(CavePoses.Look(true)),
        CaveMan.Draw(CavePoses.Look(false), facingLeft: true), CaveMan.Draw(CavePoses.Look(true), facingLeft: true),
    };

    private async Task CheckAsync()
    {
        _busy = true; _looking = true;
        _work = new CancellationTokenSource();
        CheckTitle.Text = "Looking for updates";
        CheckSub.Text = _engine.Target.AppName + " " + Current + " is on this PC";
        LookerArt.Source = LookArt[0];
        Go(CheckPanel, false);
        _ticker.Start();
        try
        {
            var found = await _engine.CheckAsync(_work.Token);
            _looking = false; _ticker.Stop(); _busy = false;
            if (found is null) ShowUpToDate(); else ShowAvailable(found);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _looking = false; _ticker.Stop(); _busy = false;
            ShowError("Couldn't check for updates", Friendly(ex));
        }
    }

    private void UpdateLook()
    {
        // Drawn on twos with held poses, like the hunt: looks right, holds, turns, looks left.
        LookerArt.Source = LookArt[(_tick / 22) % 4];
        if (_tick % 6 != 0) return;
        var boil = (new Random(_tick).NextDouble() - 0.5) * 3;
        Looker.RenderTransform = new TransformGroup { Children = { new SkewTransform(boil, 0, 24, 46), new ScaleTransform(1.45, 1.45) } };
    }

    // ---------------- available: the welcome layout ----------------

    // The start page's CORION: picture letters with a cream outline.
    private void BuildWordmark() => CorionWordmark.WordmarkLetters.Build(Wordmark, 58);

    private void ShowAvailable(AutomaticUpdateManifest manifest)
    {
        _manifest = manifest;
        var version = UpdaterTarget.Display(Version.Parse(manifest.Version));
        EditionText.Text = Current + "  →  " + version + (_engine.Target.AppName.Length > 7 ? "  ·  " + _engine.Target.AppName[7..] : "");
        TaglineText.Text = "A new Corion is ready.";
        WelcomeFoot.Text = (manifest.ByteLength / 1048576.0).ToString("0") + " MB. Checked against Corion's signature before it installs. Your tabs and settings stay.";
        Go(AvailablePanel);
        var back = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
        Fade(WelcomeLogo, 1, 450, 120);
        Animate(LogoScale, ScaleTransform.ScaleXProperty, 1, 650, 120, back);
        Animate(LogoScale, ScaleTransform.ScaleYProperty, 1, 650, 120, back);
        var delay = 260;
        foreach (UIElement letter in Wordmark.Children)
        {
            Fade(letter, 1, 320, delay);
            Animate((TranslateTransform)letter.RenderTransform, TranslateTransform.YProperty, 0, 400, delay, smooth);
            delay += 45;
        }
        Fade(WelcomeCopy, 1, 600, delay + 80);
        Animate(WelcomeCopyShift, TranslateTransform.YProperty, 0, 700, delay + 80, smooth);
        Fade(WelcomeActions, 1, 500, delay + 320);
        Animate(WelcomeActionsShift, TranslateTransform.YProperty, 0, 600, delay + 320, smooth);
        UpdateButton.Focus();
        Activate();
    }

    // ---------------- update: the hunt ----------------

    private void OnUpdateNow(object sender, RoutedEventArgs e) => _ = UpdateAsync();

    private async Task UpdateAsync()
    {
        if (_manifest is null || _busy) return;
        var manifest = _manifest;
        var version = UpdaterTarget.Display(Version.Parse(manifest.Version));
        _busy = true; _finished = false;
        _work = new CancellationTokenSource();
        _steps.Clear();
        _steps.Add(("Downloading the update", 62));
        _steps.Add(("Checking Corion's signature", 68));
        _steps.Add(("Closing Corion", 72));
        _steps.Add(("Installing " + version, 96));
        _steps.Add(("Opening Corion", 100));
        BuildStepRows();
        ProgressTitle.Text = "Updating " + _engine.Target.AppName;
        ProgressFiles.Text = "Starting the download";
        CancelButton.IsEnabled = true; CancelButton.Visibility = Visibility.Visible;
        CloseCorionButton.Visibility = Visibility.Collapsed;
        _percent = 0; _target = 0; _tick = 0; _doneTicks = 0; _huntWidth = -1; _tipIndex = 0;
        TipText.Text = Tips[0];
        Go(ProgressPanel);
        _ticker.Start(); _tipTimer.Start();
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                _target = 62.0 * p.Done / Math.Max(1, p.Total);
                ProgressFiles.Text = (p.Done / 1048576.0).ToString("0") + " of " + (p.Total / 1048576.0).ToString("0") + " MB";
            });
            var setup = await _engine.DownloadAsync(manifest, progress, _work.Token);
            _target = 68;
            ProgressFiles.Text = "Signature checked";
            await Task.Delay(500, _work.Token);

            // Corion must be closed so setup can replace its files. It is asked, never forced.
            _target = 70;
            if (_engine.RunningCorion() is { Count: > 0 } running)
            {
                foreach (var p in running) p.Dispose();
                ProgressFiles.Text = "Close Corion to finish. Your tabs come back after.";
                CloseCorionButton.Visibility = Visibility.Visible;
                CloseCorionButton.IsEnabled = true;
                CloseCorionButton.Content = "Close Corion for me";
                Activate();
                while (true)
                {
                    var still = _engine.RunningCorion();
                    var count = still.Count; foreach (var p in still) p.Dispose();
                    if (count == 0) break;
                    await Task.Delay(500, _work.Token);
                }
                CloseCorionButton.Visibility = Visibility.Collapsed;
            }
            _target = 72;

            _installing = true;
            CancelButton.Visibility = Visibility.Collapsed; // setup can't be stopped halfway
            ProgressFiles.Text = "Setup puts everything back if anything goes wrong";
            // Silent setup gives no file count, so the hunt creeps on while it works.
            var creep = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            creep.Tick += (_, _) => _target = Math.Min(95, _target + (95 - _target) * 0.035 + 0.1);
            creep.Start();
            try { await _engine.InstallAsync(setup, manifest, CancellationToken.None); }
            finally { creep.Stop(); _installing = false; }
            try { _engine.OpenCorion(); } catch (Exception) { }
            ProgressFiles.Text = version + " is installed";
            _finished = true; _target = 100;
        }
        catch (OperationCanceledException)
        {
            StopWork();
            ShowError("Update canceled", "Nothing was installed. You can update later from Settings.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StopWork();
            ShowError("The update didn't finish", Friendly(ex));
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _tick++;
        if (_looking) { UpdateLook(); return; }
        _percent += (_target - _percent) * (_motion ? 0.12 : 1);
        if (Math.Abs(_target - _percent) < 0.05) _percent = _target;
        UpdateHunt();
        UpdateSteps();
        if (_finished && _percent >= 99.9)
        {
            _percent = 100;
            // The caveman cheers, then the finish screen.
            if (++_doneTicks > 34) { StopWork(); ShowUpdated(); }
        }
    }

    private void StopWork()
    {
        _ticker.Stop(); _tipTimer.Stop();
        _busy = false; _installing = false; _looking = false;
    }

    private void BuildStepRows()
    {
        StepList.Children.Clear();
        _stepRows.Clear();
        foreach (var step in _steps)
        {
            var icon = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = step.Text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
            row.Children.Add(icon);
            row.Children.Add(label);
            StepList.Children.Add(row);
            _stepRows.Add((icon, label));
        }
    }

    private void UpdateSteps()
    {
        var active = _steps.FindIndex(s => _percent < s.Until - 0.01);
        if (active < 0) active = _steps.Count;
        for (var i = 0; i < _stepRows.Count; i++)
        {
            var (icon, label) = _stepRows[i];
            var state = i < active ? 2 : i == active ? 1 : 0;
            if ((int?)icon.Tag == state)
            {
                if (state == 1 && icon.Children.Count > 1) icon.Children[1].Opacity = 0.55 + 0.45 * Math.Abs(Math.Sin(_tick / 9.0));
                continue;
            }
            icon.Tag = state;
            icon.Children.Clear();
            label.FontWeight = FontWeights.Normal;
            if (state == 2)
            {
                icon.Children.Add(new Ellipse { Fill = (Brush)FindResource("Text") });
                icon.Children.Add(new Path { Data = Geometry.Parse("M1,4 L3.6,6.6 L8.5,1.5"), Stroke = Brushes.Black, StrokeThickness = 1.6, Width = 9.5, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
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
            }
        }
    }

    private void NextTip()
    {
        _tipIndex = (_tipIndex + 1) % Tips.Length;
        if (!_motion) { TipText.Text = Tips[_tipIndex]; return; }
        var fade = new DoubleAnimation(1, 0, Ms(220));
        fade.Completed += (_, _) => { TipText.Text = Tips[_tipIndex]; TipText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(320))); };
        TipText.BeginAnimation(OpacityProperty, fade);
    }

    private void OnCloseCorion(object sender, RoutedEventArgs e)
    {
        _engine.AskCorionToClose();
        CloseCorionButton.Content = "Waiting for Corion…";
        CloseCorionButton.IsEnabled = false;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        _work?.Cancel();
        CancelButton.IsEnabled = false;
    }

    // ---------------- finish and error ----------------

    private void ShowUpToDate()
    {
        FinishTitle.Text = _engine.Target.AppName + " is up to date";
        FinishBody.Text = "You have the newest " + _engine.Target.AppName + ". Checked just now.";
        FinishPath.Text = "Version " + Current;
        FinishPrimary.Content = "Check again";
        FinishPrimary.Tag = "check";
        FinishSecondary.Visibility = Visibility.Visible;
        ShowFinish();
    }

    private void ShowUpdated()
    {
        var version = _manifest is null ? "" : UpdaterTarget.Display(Version.Parse(_manifest.Version));
        FinishTitle.Text = _engine.Target.AppName + " is updated";
        FinishBody.Text = "Version " + version + " is installed. Corion is opening again with your tabs.";
        FinishPath.Text = "Installed in " + _engine.Target.InstallDirectory;
        FinishPrimary.Content = "Done";
        FinishPrimary.Tag = "close";
        FinishSecondary.Visibility = Visibility.Collapsed;
        ShowFinish();
    }

    private void ShowFinish()
    {
        Go(FinishPanel);
        if (!_motion) return;
        DoneTick.StrokeDashOffset = 12;
        DoneTick.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(12, 0, Ms(420)) { BeginTime = Ms(380), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var pop = new DoubleAnimation(0.6, 1, Ms(520)) { BeginTime = Ms(150), EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        DoneScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        DoneScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void OnFinishPrimary(object sender, RoutedEventArgs e)
    {
        if ((string?)FinishPrimary.Tag == "check") _ = CheckAsync(); else Close();
    }

    private void ShowError(string title, string reason)
    {
        _errorText = title + ": " + reason;
        ErrorTitle.Text = title;
        ErrorBody.Text = reason;
        CopyButton.Content = "Copy details";
        Go(ErrorPanel);
        Activate();
    }

    private static string Friendly(Exception ex) => ex switch
    {
        System.Net.Http.HttpRequestException => "Corion couldn't reach corion.space. Check your internet connection and try again.",
        TaskCanceledException => "corion.space took too long to answer. Try again in a moment.",
        System.Security.Cryptography.CryptographicException => "The update failed Corion's security check, so it was not installed.",
        _ => ex.Message,
    };

    private void OnCheckAgain(object sender, RoutedEventArgs e) { if (!_busy) _ = CheckAsync(); }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        var details = string.Join("\r\n", new[]
        {
            _engine.Target.AppName + " Updater",
            "Installed: " + Current + " in " + _engine.Target.InstallDirectory,
            "Channel: " + _engine.Target.Channel + " (" + _engine.Target.Feed + ")",
            "Problem: " + _errorText,
            "Windows: " + Environment.OSVersion.VersionString,
        });
        try { Clipboard.SetText(details); CopyButton.Content = "Copied"; } catch (System.Runtime.InteropServices.COMException) { }
    }

    // ---------------- navigation and cave (same as the 5.0 Setup) ----------------

    private void Go(Grid next, bool forward = true)
    {
        if (next == _current) return;
        var previous = _current;
        _current = next;
        next.Visibility = Visibility.Visible;
        var veil = next == AvailablePanel ? 0.3 : next == ProgressPanel || next == CheckPanel ? 0.8 : 0.92;
        var wash = next == AvailablePanel ? 1.0 : 0.0;
        if (_motion)
        {
            CaveVeil.BeginAnimation(OpacityProperty, new DoubleAnimation(veil, Ms(600)));
            WelcomeWash.BeginAnimation(OpacityProperty, new DoubleAnimation(wash, Ms(600)));
        }
        else { CaveVeil.Opacity = veil; WelcomeWash.Opacity = wash; }
        if (!_motion) { previous.Visibility = Visibility.Collapsed; next.Opacity = 1; return; }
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

    private static readonly string[] Caves = { "cave-hunt.jpg", "cave-horse.jpg", "cave-boar.jpg" };
    private readonly DispatcherTimer _caveTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private int _cave;

    private void StartAmbient()
    {
        _caveTimer.Tick += (_, _) => ShowCave((_cave + 1) % Caves.Length);
        _caveTimer.Start();
        if (!_motion) return;
        Loop(CaveScale, ScaleTransform.ScaleXProperty, 1.04, 1.1, 38000);
        Loop(CaveScale, ScaleTransform.ScaleYProperty, 1.04, 1.1, 38000);
        Loop(CaveShift, TranslateTransform.XProperty, 0, -22, 29000);
        Loop(CaveShift, TranslateTransform.YProperty, 0, 10, 23000);
    }

    private void ShowCave(int index)
    {
        if (index == _cave) return;
        _cave = index;
        var next = new System.Windows.Media.Imaging.BitmapImage();
        next.BeginInit();
        next.UriSource = new Uri("pack://application:,,,/" + Caves[index]);
        next.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        next.EndInit();
        next.Freeze();
        if (!_motion) { CaveImage.Source = next; return; }
        CaveImageNext.Source = next;
        var fade = new DoubleAnimation(0, 1, Ms(1800)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        fade.Completed += (_, _) => { CaveImage.Source = next; CaveImageNext.BeginAnimation(OpacityProperty, null); CaveImageNext.Opacity = 0; };
        CaveImageNext.BeginAnimation(OpacityProperty, fade);
    }

    // ---------------- window ----------------

    private void OnTitleDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_installing) { e.Cancel = true; return; } // setup is running and can't be stopped halfway
        _work?.Cancel();
        _engine.Dispose();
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
