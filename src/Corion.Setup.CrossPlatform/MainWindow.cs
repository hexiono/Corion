using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Corion.Setup.CrossPlatform;

/// <summary>
/// Corion Setup (cross-platform): welcome, install options, progress, success and error
/// screens. Built in code like Corion.CrossPlatform's MainWindow; the animated cave-painting
/// art of the Windows WPF setup is not ported.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly string[] Tips =
    {
        "Your profiles, extensions and settings stay exactly where they are.",
        "If anything goes wrong, setup puts your previous Corion back.",
        "Updates are free and never need an account.",
        "Corion keeps your browsing data on this PC.",
    };

    private readonly SetupEngine _engine;
    private readonly TextBlock _versionText = new();
    private readonly TextBlock _summaryText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _tipText = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _folderBox = new() { MinWidth = 240 };
    private readonly CheckBox _desktopSwitch = new() { Content = "Desktop shortcut" };
    private readonly CheckBox _startMenuSwitch = new() { Content = "Applications menu entry" };
    private readonly Button _installButton = new();
    private readonly Button _cancelButton = new() { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _phaseText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _percentText = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100 };
    private readonly TextBlock _errorTitle = new() { FontWeight = FontWeight.SemiBold, FontSize = 18 };
    private readonly TextBlock _errorReason = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _successText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Panel _welcomePanel;
    private readonly Panel _progressPanel;
    private readonly Panel _successPanel;
    private readonly Panel _errorPanel;
    private readonly Panel _canceledPanel;
    private readonly Grid _root;
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private CancellationTokenSource? _work;
    private bool _busy, _installing;
    private int _tipIndex;
    private string _installedFolder = "";

    public MainWindow(SetupEngine engine)
    {
        _engine = engine;
        Title = engine.AppName + " Setup" + (engine.DisplayVersion.Length > 0 ? "  ·  " + engine.DisplayVersion : "");
        Width = 560; Height = 560; MinWidth = 480; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var existing = engine.ReadExistingInstall();
        _installedFolder = existing.Folder;
        _folderBox.Text = existing.Folder;
        _desktopSwitch.IsChecked = existing.Desktop && engine.ShortcutsSupported;
        _startMenuSwitch.IsChecked = existing.StartMenu && engine.ShortcutsSupported;
        if (!engine.ShortcutsSupported)
        {
            _desktopSwitch.IsEnabled = false;
            _startMenuSwitch.IsEnabled = false;
        }
        _versionText.Text = engine.DisplayVersion + (engine.ReleaseName.Length > 0 ? "  ·  " + engine.ReleaseName : "");
        _versionText.HorizontalAlignment = HorizontalAlignment.Center;
        _summaryText.Text = existing.IsUpdate
            ? "Update " + engine.AppName + (existing.Version.Length > 0 ? " " + existing.Version + " → " + engine.DisplayVersion : "") +
              ". Your profiles and settings stay."
            : "New installation of " + engine.AppName + ".";
        _installButton.Content = (existing.IsUpdate ? "Update " : "Install ") + engine.AppName;
        _installButton.HorizontalAlignment = HorizontalAlignment.Center;
        _installButton.Click += (_, _) => _ = StartInstallAsync();
        _cancelButton.Click += (_, _) => _work?.Cancel();

        var browse = new Button { Content = "Browse…" };
        browse.Click += OnBrowse;
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        folderRow.Children.Add(_folderBox);
        Grid.SetColumn(browse, 1);
        folderRow.Children.Add(browse);

        Control optionsNote = engine.ShortcutsSupported
            ? new TextBlock()
            : new TextBlock
            {
                Text = "On Windows, shortcuts are created by the Windows (NSIS) setup.",
                Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            };

        _welcomePanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32),
            Children =
            {
                new TextBlock { Text = "CORION", FontSize = 40, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _versionText,
                _summaryText,
                new TextBlock { Text = "Install folder", FontWeight = FontWeight.SemiBold },
                folderRow,
                optionsNote,
                _desktopSwitch,
                _startMenuSwitch,
                _installButton,
                _tipText,
            }
        };

        _progressPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Installing " + engine.AppName, FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _phaseText,
                _progress,
                _percentText,
                _cancelButton,
            }
        };

        var launchButton = new Button { Content = "Launch " + engine.AppName, HorizontalAlignment = HorizontalAlignment.Center };
        launchButton.Click += (_, _) => LaunchCorion();
        var successClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        successClose.Click += (_, _) => Close();
        _successPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "All done", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _successText,
                launchButton,
                successClose,
            }
        };

        var retryButton = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Center };
        retryButton.Click += (_, _) => ShowPanel(_welcomePanel);
        var errorClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        errorClose.Click += (_, _) => Close();
        _errorPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children = { _errorTitle, _errorReason, retryButton, errorClose }
        };

        var canceledClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        canceledClose.Click += (_, _) => Close();
        _canceledPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Setup canceled", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Your previous " + engine.AppName + " is unchanged.", TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center },
                canceledClose,
            }
        };

        _root = new Grid { Children = { _welcomePanel, _progressPanel, _successPanel, _errorPanel, _canceledPanel } };
        Content = _root;
        ShowPanel(_welcomePanel);

        _tipIndex = 0;
        _tipText.Text = Tips[0];
        _tipTimer.Tick += (_, _) =>
        {
            _tipIndex = (_tipIndex + 1) % Tips.Length;
            _tipText.Text = Tips[_tipIndex];
        };
        _tipTimer.Start();

        Closing += (_, e) => { if (_busy && _installing) e.Cancel = true; };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) Close(); };
    }

    private void ShowPanel(Panel panel)
    {
        foreach (var child in _root.Children) child.IsVisible = ReferenceEquals(child, panel);
    }

    private async void OnBrowse(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the " + _engine.AppName + " install folder",
                AllowMultiple = false,
            });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) _folderBox.Text = path;
        }
        catch (Exception ex) { _tipText.Text = "Folder picker unavailable: " + ex.Message; }
    }

    private async Task StartInstallAsync()
    {
        if (_busy) return;
        var reason = _engine.CheckFolderText(_folderBox.Text, out var folder);
        if (reason is not null) { ShowError("Check the install folder", reason); return; }
        _busy = true;
        _installing = true;
        _work = new CancellationTokenSource();
        _progress.Value = 0;
        _progress.IsIndeterminate = false;
        _percentText.Text = "";
        _phaseText.Text = "Checking the installation plan…";
        ShowPanel(_progressPanel);
        try
        {
            var desktop = _desktopSwitch.IsChecked == true;
            var startMenu = _startMenuSwitch.IsChecked == true;
            await _engine.ValidateAsync(folder, desktop, startMenu, _work.Token);
            await _engine.InstallAsync(folder, desktop, startMenu, new Progress<EngineProgress>(ApplyProgress), _work.Token);
            _installedFolder = folder;
            ShowSuccess();
        }
        catch (OperationCanceledException) { ShowCanceled(); }
        catch (SetupException ex) { if (ex.Canceled) ShowCanceled(); else ShowError("Setup failed", ex.Message); }
        catch (Exception ex) { ShowError("Setup failed", ex.Message); }
        finally { _busy = false; _installing = false; }
    }

    private void ApplyProgress(EngineProgress progress)
    {
        var percent = progress.Total <= 0 ? 0 : (int)(100L * progress.Files / progress.Total);
        _progress.Value = percent;
        _percentText.Text = percent + "%";
        _phaseText.Text = progress.Phase switch
        {
            "backup" => "Backing up your previous " + _engine.AppName + "…",
            "install" => "Installing files…",
            "finalize" => "Finishing setup…",
            _ => progress.Phase,
        };
    }

    private void ShowSuccess()
    {
        _successText.Text = _engine.AppName + " " + _engine.DisplayVersion + " is installed in " + _installedFolder + ".";
        ShowPanel(_successPanel);
    }

    private void ShowCanceled() => ShowPanel(_canceledPanel);

    private void ShowError(string title, string reason)
    {
        _errorTitle.Text = title;
        _errorReason.Text = reason;
        ShowPanel(_errorPanel);
    }

    private void LaunchCorion()
    {
        foreach (var name in new[] { "Corion.exe", "Corion" })
        {
            var path = Path.Combine(_installedFolder, name);
            if (!File.Exists(path)) continue;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = false,
                    WorkingDirectory = _installedFolder,
                });
                return;
            }
            catch (Exception ex) { ShowError("Could not launch " + _engine.AppName, ex.Message); return; }
        }
        ShowError("Could not launch " + _engine.AppName, "No program was found in " + _installedFolder + ".");
    }
}
