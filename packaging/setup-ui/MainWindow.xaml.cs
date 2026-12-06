using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CorionSetup;

public partial class MainWindow : Window
{
    private static readonly string[] Tips =
    {
        "Your profiles, extensions and settings stay exactly where they are.",
        "Ctrl+Shift+S takes a screenshot you can draw on, blur and crop.",
        "Ultra Optimisation puts quiet tabs to sleep to save memory.",
        "Settings > General > Language switches Corion to Bosanski, Deutsch or Español.",
        "Type corion://engines to see what is coming in Corion 5.0.",
        "If anything goes wrong, setup puts your previous Corion back.",
    };

    private readonly bool _motion = SystemParameters.ClientAreaAnimation;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private SetupEngine _engine;
    private Task _prepare;
    private Grid _current;
    private bool _installing, _closeAfterInstall, _isUpdate;
    private double _targetPercent, _shownPercent;
    private int _tick, _tipIndex;
    private string _lastPhase = "";
    private string _errorTitle = "", _errorReason = "";
    private string _installedFolder = "";
    private bool _finishOpensCorion;

    public MainWindow()
    {
        InitializeComponent();
        _current = WelcomePanel;
        Loaded += OnLoaded;
        Closing += OnClosing;
        FrameGrid.SizeChanged += (_, _) => FrameClip.Rect = new Rect(0, 0, FrameGrid.ActualWidth, FrameGrid.ActualHeight);
        _ticker.Tick += OnTick;
        _tipTimer.Tick += (_, _) => ShowNextTip();
    }

    // ---------- start ----------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { _engine = new SetupEngine(); }
        catch (Exception ex) { FatalStartup(ex.Message); return; }
        _prepare = _engine.PrepareAsync();
        var existing = _engine.ReadExistingInstall();
        _isUpdate = existing.IsUpdate;
        FolderBox.Text = existing.Folder;
        DesktopSwitch.IsChecked = existing.Desktop;
        StartMenuSwitch.IsChecked = existing.StartMenu;
        var version = string.IsNullOrEmpty(_engine.DisplayVersion) ? "" : _engine.DisplayVersion;
        TitleText.Text = _engine.AppName + " Setup" + (version.Length > 0 ? "  ·  " + version : "");
        Title = TitleText.Text;
        VersionText.Text = version + (string.IsNullOrEmpty(_engine.ReleaseName) ? "" : "  ·  " + _engine.ReleaseName);
        WelcomeInstallButton.Content = (_isUpdate ? "Update " : "Install ") + _engine.AppName;
        UpdateWelcomeSummary();
        BuildWordmark();
        PlayIntro();
        StartAmbient();
    }

    private void FatalStartup(string message)
    {
        MessageBox.Show(this, message, "Corion Setup", MessageBoxButton.OK, MessageBoxImage.Error);
        Close();
    }

    private void BuildWordmark()
    {
        Wordmark.Children.Clear();
        foreach (var letter in "CORION")
        {
            var text = new TextBlock
            {
                Text = letter.ToString(), FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 40, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(7, 0, 7, 0), Opacity = 0, RenderTransform = new TranslateTransform(0, 12),
            };
            Wordmark.Children.Add(text);
        }
    }

    private void PlayIntro()
    {
        var back = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
        Fade(WelcomeLogo, 1, 500, 80);
        Animate(LogoScale, ScaleTransform.ScaleXProperty, 1, 700, 80, back);
        Animate(LogoScale, ScaleTransform.ScaleYProperty, 1, 700, 80, back);
        Fade(LogoHalo, 1, 900, 200);
        Animate(HaloScale, ScaleTransform.ScaleXProperty, 1.08, 900, 200, smooth, from: 0.6);
        Animate(HaloScale, ScaleTransform.ScaleYProperty, 1.08, 900, 200, smooth, from: 0.6);
        var delay = 380;
        foreach (UIElement letter in Wordmark.Children)
        {
            Fade(letter, 1, 380, delay);
            Animate((TranslateTransform)letter.RenderTransform, TranslateTransform.YProperty, 0, 460, delay, smooth);
            delay += 70;
        }
        Animate(AccentLine, WidthProperty, 190, 650, delay, smooth, from: 0);
        Fade(VersionText, 1, 400, delay + 150);
        Fade(TaglineText, 1, 500, delay + 260);
        Fade(WelcomeActions, 1, 450, delay + 420);
        Animate(WelcomeActionsShift, TranslateTransform.YProperty, 0, 520, delay + 420, smooth);
        if (_motion)
        {
            // A slow breath on the halo once the intro has settled.
            var breath = new DoubleAnimation(1.08, 1.16, Ms(2600)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = Ms(1800), EasingFunction = new SineEase() };
            HaloScale.BeginAnimation(ScaleTransform.ScaleXProperty, breath);
            HaloScale.BeginAnimation(ScaleTransform.ScaleYProperty, breath);
        }
    }

    private void StartAmbient()
    {
        if (!_motion) return;
        Loop(GlowAShift, TranslateTransform.XProperty, 0, 120, 17000);
        Loop(GlowAShift, TranslateTransform.YProperty, 0, 70, 13000);
        Loop(GlowBShift, TranslateTransform.XProperty, 0, -140, 19000);
        Loop(GlowBShift, TranslateTransform.YProperty, 0, -90, 15000);
        Loop(GlowCShift, TranslateTransform.XProperty, 0, -90, 21000);
        Loop(GlowCShift, TranslateTransform.YProperty, 0, 60, 11000);
    }

    private void UpdateWelcomeSummary()
    {
        var shortcuts = (DesktopSwitch.IsChecked == true, StartMenuSwitch.IsChecked == true) switch
        {
            (true, true) => "desktop and Start menu shortcuts",
            (true, false) => "a desktop shortcut",
            (false, true) => "a Start menu shortcut",
            _ => "no shortcuts",
        };
        WelcomeSummary.Text = (_isUpdate ? "Updates " : "Installs to ") + FolderBox.Text.Trim() + "  ·  " + shortcuts;
    }

    // ---------- navigation ----------

    private void ShowPanel(Grid next)
    {
        if (next == _current) return;
        var previous = _current;
        _current = next;
        var smooth = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fadeOut = new DoubleAnimation(0, Ms(_motion ? 150 : 0));
        fadeOut.Completed += (_, _) => { if (_current != previous) previous.Visibility = Visibility.Collapsed; };
        previous.BeginAnimation(OpacityProperty, fadeOut);
        next.Opacity = 0;
        next.Visibility = Visibility.Visible;
        Fade(next, 1, 300, 120);
        Animate((TranslateTransform)next.RenderTransform, TranslateTransform.YProperty, 0, 380, 120, smooth, from: _motion ? 18 : 0);
    }

    private void OnShowOptions(object sender, RoutedEventArgs e)
    {
        ShowPanel(OptionsPanel);
        FolderBox.Focus();
        FolderBox.CaretIndex = FolderBox.Text.Length;
    }

    private void OnOptionsBack(object sender, RoutedEventArgs e)
    {
        UpdateWelcomeSummary();
        ShowPanel(WelcomePanel);
    }

    private void OnOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) UpdateWelcomeSummary();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var picked = FolderPicker.Pick(new WindowInteropHelper(this).Handle, "Choose a folder for Corion", FolderBox.Text.Trim());
        if (string.IsNullOrEmpty(picked)) return;
        // A picked parent folder gets its own Corion subfolder, unless it already is one.
        var name = Path.GetFileName(picked.TrimEnd('\\'));
        FolderBox.Text = string.Equals(name, "Corion", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(picked, "install-state.ini"))
            ? picked : Path.Combine(picked, "Corion");
    }

    // ---------- install ----------

    private void OnWelcomeInstall(object sender, RoutedEventArgs e) => _ = StartInstallAsync();
    private void OnOptionsInstall(object sender, RoutedEventArgs e) => _ = StartInstallAsync();

    private async Task StartInstallAsync()
    {
        if (_installing) return;
        var problem = SetupEngine.CheckFolderText(FolderBox.Text, out var folder);
        var desktop = DesktopSwitch.IsChecked == true;
        var startMenu = StartMenuSwitch.IsChecked == true;
        if (problem != null)
        {
            ShowError("Setup can't use this folder", problem, "Change the install location, then press Install again.");
            return;
        }
        SetBusy(true);
        try
        {
            await _prepare;
            // Every pre-copy check runs first, so problems show here while options can still change.
            var check = await _engine.ValidateAsync(folder, desktop, startMenu);
            if (!check.Succeeded)
            {
                ShowError("Setup can't use these options yet", check.Reason,
                    "Change the folder or shortcut options, then press Install again. Nothing has been changed.");
                return;
            }
        }
        catch (Exception ex)
        {
            ShowError("Setup could not start", ex.Message, "Download Corion Setup again from corion.space, then try again.");
            return;
        }
        finally { SetBusy(false); }

        _installedFolder = folder;
        BeginProgress();
        EngineResult result;
        try { result = await _engine.InstallAsync(folder, desktop, startMenu); }
        catch (Exception ex) { result = new EngineResult { ExitCode = 1, Reason = ex.Message }; }
        EndProgress();

        if (result.Succeeded) ShowSuccess(result.RestartRequired);
        else if (result.Canceled) ShowCanceled();
        else
        {
            var changed = _lastPhase is "copying" or "finishing";
            ShowError(changed ? "Setup stopped and restored your previous files" : "Setup stopped before changing anything",
                result.Reason, "Retry runs setup again. You can change the folder or shortcut options first.", retry: true);
        }
        if (_closeAfterInstall) Close();
    }

    private void SetBusy(bool busy)
    {
        WelcomeInstallButton.IsEnabled = !busy;
        OptionsInstallButton.IsEnabled = !busy;
        OptionsBackButton.IsEnabled = !busy;
        if (busy)
        {
            OptionsInstallButton.Content = "Checking…";
            WelcomeInstallButton.Content = "Checking…";
        }
        else
        {
            if ((string)OptionsInstallButton.Content == "Checking…") OptionsInstallButton.Content = "Install";
            WelcomeInstallButton.Content = (_isUpdate ? "Update " : "Install ") + _engine.AppName;
        }
    }

    private void BeginProgress()
    {
        _installing = true;
        _lastPhase = "";
        _targetPercent = 1;
        _shownPercent = 0;
        ProgressFillHost.Width = 0;
        PercentText.Text = "0%";
        PhaseText.Text = "Getting ready";
        DetailText.Text = " ";
        CancelButton.IsEnabled = true;
        CancelButton.Content = "Cancel";
        _tipIndex = -1;
        ShowNextTip();
        ShowPanel(ProgressPanel);
        if (_motion)
        {
            Loop(SpinAngle, RotateTransform.AngleProperty, 0, 360, 1500, autoReverse: false);
            Loop(OrbitAngle, RotateTransform.AngleProperty, 0, 360, 5200, autoReverse: false);
            Loop(PulseScale, ScaleTransform.ScaleXProperty, 1, 1.07, 1300);
            Loop(PulseScale, ScaleTransform.ScaleYProperty, 1, 1.07, 1300);
            Loop(ShimmerShift, TranslateTransform.XProperty, -1, 1, 1700, autoReverse: false);
        }
        _ticker.Start();
        _tipTimer.Start();
    }

    private void EndProgress()
    {
        _installing = false;
        _ticker.Stop();
        _tipTimer.Stop();
        foreach (var (target, property) in new (IAnimatable, DependencyProperty)[]
        {
            (SpinAngle, RotateTransform.AngleProperty), (OrbitAngle, RotateTransform.AngleProperty),
            (PulseScale, ScaleTransform.ScaleXProperty), (PulseScale, ScaleTransform.ScaleYProperty), (ShimmerShift, TranslateTransform.XProperty),
        }) target.BeginAnimation(property, null);
    }

    private void OnTick(object sender, EventArgs e)
    {
        if (++_tick % 4 == 0 && _engine.ReadProgress() is EngineProgress progress) ApplyProgress(progress);
        _shownPercent += (_targetPercent - _shownPercent) * (_motion ? 0.12 : 1);
        if (Math.Abs(_targetPercent - _shownPercent) < 0.05) _shownPercent = _targetPercent;
        ProgressFillHost.Width = Math.Max(0, ProgressTrack.ActualWidth * _shownPercent / 100.0);
        PercentText.Text = ((int)Math.Round(_shownPercent)) + "%";
    }

    private void ApplyProgress(EngineProgress progress)
    {
        var verb = _isUpdate ? "Updating Corion" : "Installing Corion";
        switch (progress.Phase)
        {
            case "checking":
                SetPhase("Checking your PC", "Install folder, open apps and file ownership");
                _targetPercent = Math.Max(_targetPercent, 4);
                break;
            case "runtimes":
                SetPhase("Checking Microsoft runtimes", "Downloads .NET or Visual C++ only if they are missing");
                _targetPercent = Math.Max(_targetPercent, 10);
                break;
            case "copying":
                var share = progress.Total > 0 ? Math.Min(1.0, progress.Files / (double)progress.Total) : 0;
                SetPhase(verb, progress.Total > 0 ? progress.Files + " of " + progress.Total + " files" : "Copying files");
                _targetPercent = Math.Max(_targetPercent, 15 + 77 * share);
                break;
            case "finishing":
                SetPhase("Finishing up", "Shortcuts, registration and a final check");
                _targetPercent = Math.Max(_targetPercent, 94);
                break;
            case "done":
                SetPhase("All done", " ");
                _targetPercent = 100;
                break;
            case "failed":
            case "canceled":
                SetPhase("Putting everything back", "Restoring the files that were there before");
                break;
        }
        if (progress.Phase is not ("failed" or "canceled")) _lastPhase = progress.Phase;
    }

    private void SetPhase(string phase, string detail)
    {
        if (PhaseText.Text != phase)
        {
            PhaseText.Text = phase;
            if (_motion) PhaseText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, Ms(260)));
        }
        DetailText.Text = detail;
    }

    private void ShowNextTip()
    {
        _tipIndex = (_tipIndex + 1) % Tips.Length;
        TipText.Text = Tips[_tipIndex];
        if (_motion) TipText.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(500)));
    }

    private void OnCancelInstall(object sender, RoutedEventArgs e) => ConfirmCancel();

    private bool ConfirmCancel()
    {
        if (!_installing) return true;
        var answer = MessageBox.Show(this, "Stop installing?\n\nSetup puts back anything it already changed.", "Corion Setup",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return false;
        _engine.RequestCancel();
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Stopping…";
        SetPhase("Stopping", "Setup stops at the next safe point and restores what it changed");
        return false;
    }

    // ---------- outcomes ----------

    private void ShowError(string title, string reason, string hint, bool retry = false)
    {
        _errorTitle = title;
        _errorReason = string.IsNullOrWhiteSpace(reason) ? "No reason was recorded. The setup log has the details." : reason.Trim();
        ErrorTitle.Text = title;
        ErrorText.Text = _errorReason;
        ErrorHint.Text = hint;
        ErrorBox.Visibility = Visibility.Visible;
        OptionsInstallButton.Content = retry ? "Retry" : "Install";
        ShowPanel(OptionsPanel);
        if (_motion)
        {
            var shake = new DoubleAnimationUsingKeyFrames { BeginTime = Ms(250) };
            foreach (var (x, t) in new[] { (-6.0, 60), (5.0, 120), (-3.0, 180), (0.0, 240) })
                shake.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromTimeSpan(Ms(t))));
            var shift = new TranslateTransform();
            ErrorBox.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.XProperty, shake);
        }
        ErrorText.Focus();
    }

    private void ShowSuccess(bool restart)
    {
        _finishOpensCorion = !restart;
        FinishTitle.Text = restart ? "Almost there" : _isUpdate ? "Corion is up to date" : "Corion is ready";
        FinishText.Text = restart
            ? "Microsoft asked for a Windows restart before Corion opens. Restart when it suits you, then open Corion."
            : "Installed for your Windows account. Your profiles, extensions and settings are ready where you left them.";
        FinishLocation.Text = "Installed in " + _installedFolder;
        FinishPrimaryButton.Content = restart ? "Done" : "Open Corion";
        FinishSecondaryButton.Content = "Done";
        FinishSecondaryButton.Visibility = restart ? Visibility.Collapsed : Visibility.Visible;
        CheckMark.Visibility = Visibility.Visible;
        ShowPanel(FinishPanel);
        PlayFinish();
        FinishPrimaryButton.Focus();
        _isUpdate = true;
    }

    private void ShowCanceled()
    {
        _finishOpensCorion = false;
        FinishTitle.Text = "Setup canceled";
        FinishText.Text = "Nothing was changed. Any Corion you already had is exactly as it was.";
        FinishLocation.Text = "";
        FinishPrimaryButton.Content = "Back to options";
        FinishSecondaryButton.Content = "Close";
        FinishSecondaryButton.Visibility = Visibility.Visible;
        CheckMark.Visibility = Visibility.Collapsed;
        ShowPanel(FinishPanel);
        PlayFinish();
    }

    private void PlayFinish()
    {
        var back = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
        Animate(DiscScale, ScaleTransform.ScaleXProperty, 1, 450, 150, back, from: 0);
        Animate(DiscScale, ScaleTransform.ScaleYProperty, 1, 450, 150, back, from: 0);
        Animate(CheckMark, System.Windows.Shapes.Shape.StrokeDashOffsetProperty, 0, 480, 420, new CubicEase { EasingMode = EasingMode.EaseOut }, from: 20);
        if (!_motion) return;
        BurstRing.BeginAnimation(OpacityProperty, new DoubleAnimation(0.8, 0, Ms(800)) { BeginTime = Ms(380) });
        var grow = new DoubleAnimation(0.8, 1.55, Ms(800)) { BeginTime = Ms(380), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        BurstScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        BurstScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private void OnFinishPrimary(object sender, RoutedEventArgs e)
    {
        if ((string)FinishPrimaryButton.Content == "Back to options") { ShowPanel(OptionsPanel); return; }
        if (_finishOpensCorion)
        {
            var exe = Path.Combine(_installedFolder, "Corion.exe");
            try { if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = _installedFolder }); }
            catch (Exception ex) { MessageBox.Show(this, "Corion could not be opened: " + ex.Message, "Corion Setup", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        Close();
    }

    private void OnFinishSecondary(object sender, RoutedEventArgs e) => Close();

    // ---------- details ----------

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        var details = string.Join("\r\n", new[]
        {
            _engine.AppName + " Setup " + _engine.DisplayVersion + " (" + _engine.ReleaseName + ")",
            "Problem: " + _errorTitle,
            "Reason: " + _errorReason,
            "Install folder: " + FolderBox.Text.Trim(),
            "Desktop shortcut: " + (DesktopSwitch.IsChecked == true ? "on" : "off") + "; Start menu shortcut: " + (StartMenuSwitch.IsChecked == true ? "on" : "off"),
            "Desktop folder: " + Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "Setup log: " + _engine.LogPath,
            "Windows: " + Environment.OSVersion.VersionString,
        });
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { Clipboard.SetText(details); break; }
            catch (System.Runtime.InteropServices.COMException) { System.Threading.Thread.Sleep(60); }
        }
        CopyDetailsButton.Content = "Copied";
        var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        reset.Tick += (_, _) => { reset.Stop(); CopyDetailsButton.Content = "Copy details"; };
        reset.Start();
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_engine.LogPath)) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + _engine.LogPath + "\"") { UseShellExecute = true });
            else MessageBox.Show(this, "No setup log has been written yet.\n\n" + _engine.LogPath, "Corion Setup");
        }
        catch { }
    }

    // ---------- window ----------

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_installing)
        {
            // Closing mid-install becomes a cancel; the window closes once rollback has finished.
            e.Cancel = true;
            if (CancelButton.IsEnabled) ConfirmCancel();
            if (!CancelButton.IsEnabled) _closeAfterInstall = true;
            return;
        }
        _engine?.Dispose();
    }

    // ---------- animation helpers ----------

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    private void Fade(UIElement element, double to, double duration, double begin) =>
        Animate(element, OpacityProperty, to, duration, begin, new CubicEase { EasingMode = EasingMode.EaseOut });

    private void Animate(IAnimatable target, DependencyProperty property, double to, double duration, double begin, IEasingFunction ease, double? from = null)
    {
        if (!_motion) { duration = 0; begin = 0; }
        var animation = new DoubleAnimation(to, Ms(duration)) { BeginTime = Ms(begin), EasingFunction = ease };
        if (from.HasValue) animation.From = from.Value;
        target.BeginAnimation(property, animation);
    }

    private static void Loop(IAnimatable target, DependencyProperty property, double from, double to, double duration, bool autoReverse = true)
    {
        var animation = new DoubleAnimation(from, to, Ms(duration)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = autoReverse };
        if (autoReverse) animation.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
        target.BeginAnimation(property, animation);
    }
}
