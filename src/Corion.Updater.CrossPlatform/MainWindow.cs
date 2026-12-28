using System.Net.Http;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Corion.Shell;

namespace Corion.Updater.CrossPlatform;

/// <summary>
/// Corion Updater (cross-platform): check, available, progress, up-to-date, done and error
/// screens. Built in code like Corion.CrossPlatform's MainWindow; the animated hunt art of
/// the Windows WPF updater is not ported.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly string[] Tips =
    {
        "If anything goes wrong, your Corion stays exactly as it was.",
        "The update is checked against Corion's signature before it installs.",
        "Your tabs come back when Corion reopens.",
        "Updates are free and never need an account.",
    };

    private readonly UpdaterEngine _engine;
    private readonly TextBlock _checkSub = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _editionText = new() { FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _welcomeFoot = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _upToDateText = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _stepText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _percentText = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100 };
    private readonly Button _cancelButton = new() { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _errorTitle = new() { FontWeight = FontWeight.SemiBold, FontSize = 18 };
    private readonly TextBlock _errorReason = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _doneText = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _tipText = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly Panel _checkPanel;
    private readonly Panel _availablePanel;
    private readonly Panel _upToDatePanel;
    private readonly Panel _progressPanel;
    private readonly Panel _errorPanel;
    private readonly Panel _donePanel;
    private readonly Grid _root;
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private AutomaticUpdateManifest? _manifest;
    private CancellationTokenSource? _work;
    private bool _busy, _installing;
    private int _tipIndex;

    internal MainWindow(UpdaterEngine engine, AutomaticUpdateManifest? found)
    {
        _engine = engine;
        Title = engine.Target.AppName + " Updater";
        Width = 560; Height = 480; MinWidth = 480; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        if (engine.Preview)
            Content = new DockPanel
            {
                Children =
                {
                    new Border
                    {
                        Background = Brushes.DarkOrange, CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Child = new TextBlock { Text = "PREVIEW — nothing is downloaded or installed", FontWeight = FontWeight.SemiBold },
                    },
                }
            };

        _checkSub.Text = engine.Target.AppName + " " + UpdaterTarget.Display(engine.Target.Current) + " is on this PC";
        _cancelButton.Click += (_, _) => _work?.Cancel();

        var laterButton = new Button { Content = "Later", HorizontalAlignment = HorizontalAlignment.Center };
        laterButton.Click += (_, _) => Close();
        var updateButton = new Button { Content = "Update now", HorizontalAlignment = HorizontalAlignment.Center };
        updateButton.Click += (_, _) => _ = UpdateAsync();
        _availablePanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "A new " + engine.Target.AppName + " is ready.", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _editionText,
                _welcomeFoot,
                updateButton,
                laterButton,
            }
        };

        var upToDateClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        upToDateClose.Click += (_, _) => Close();
        var checkAgain = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Center };
        checkAgain.Click += (_, _) => _ = CheckAsync();
        _upToDatePanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = engine.Target.AppName + " is up to date.", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _upToDateText,
                checkAgain,
                upToDateClose,
            }
        };

        _progressPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = engine.Target.AppName + " Updater", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _stepText,
                _progress,
                _percentText,
                _cancelButton,
            }
        };

        var retryButton = new Button { Content = "Back", HorizontalAlignment = HorizontalAlignment.Center };
        retryButton.Click += (_, _) => { if (_manifest is not null) ShowAvailable(_manifest); else _ = CheckAsync(); };
        var errorClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        errorClose.Click += (_, _) => Close();
        _errorPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children = { _errorTitle, _errorReason, retryButton, errorClose }
        };

        var openButton = new Button { Content = "Open " + engine.Target.AppName, HorizontalAlignment = HorizontalAlignment.Center };
        openButton.Click += (_, _) =>
        {
            try { _engine.OpenCorion(); }
            catch (Exception ex) { ShowError("Could not open " + engine.Target.AppName, ex.Message); }
        };
        var doneClose = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Center };
        doneClose.Click += (_, _) => Close();
        _donePanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Update complete", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _doneText,
                openButton,
                doneClose,
            }
        };

        _checkPanel = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(32), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Looking for updates", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                _checkSub,
                new ProgressBar { IsIndeterminate = true },
            }
        };

        _root = new Grid { Children = { _checkPanel, _availablePanel, _upToDatePanel, _progressPanel, _errorPanel, _donePanel } };
        var layout = new DockPanel { LastChildFill = true };
        layout.Children.Add(_root);
        DockPanel.SetDock(_tipText, Dock.Bottom);
        _tipText.Margin = new Thickness(16, 8, 16, 12);
        layout.Children.Add(_tipText);
        Content = layout;
        ShowPanel(_checkPanel);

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

        if (found is not null) ShowAvailable(found); else _ = CheckAsync();
    }

    private void ShowPanel(Panel panel)
    {
        foreach (var child in _root.Children) child.IsVisible = ReferenceEquals(child, panel);
    }

    private async Task CheckAsync()
    {
        if (_busy) return;
        _busy = true;
        _work = new CancellationTokenSource();
        ShowPanel(_checkPanel);
        try
        {
            var found = await _engine.CheckAsync(_work.Token);
            _busy = false;
            if (found is null) ShowUpToDate(); else ShowAvailable(found);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _busy = false;
            ShowError("Couldn't check for updates", Friendly(ex));
        }
    }

    private void ShowAvailable(AutomaticUpdateManifest manifest)
    {
        _manifest = manifest;
        var version = UpdaterTarget.Display(Version.Parse(manifest.Version));
        _editionText.Text = UpdaterTarget.Display(_engine.Target.Current) + "  →  " + version;
        _welcomeFoot.Text = (manifest.ByteLength / 1048576.0).ToString("0") +
            " MB. Checked against Corion's signature before it installs. Your tabs and settings stay.";
        ShowPanel(_availablePanel);
    }

    private void ShowUpToDate()
    {
        _upToDateText.Text = _engine.Target.AppName + " " + UpdaterTarget.Display(_engine.Target.Current) +
            " is the newest version on the " + _engine.Target.Channel + " channel.";
        ShowPanel(_upToDatePanel);
    }

    private async Task UpdateAsync()
    {
        if (_manifest is null || _busy) return;
        var manifest = _manifest;
        _busy = true;
        _installing = false;
        _work = new CancellationTokenSource();
        _stepText.Text = "Downloading the update…";
        _progress.IsIndeterminate = false;
        _progress.Value = 0;
        _percentText.Text = "";
        _cancelButton.IsVisible = true;
        ShowPanel(_progressPanel);
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                _progress.Value = p.Total <= 0 ? 0 : 100.0 * p.Done / p.Total;
                _percentText.Text = _progress.Value.ToString("0") + "%";
            });
            var package = await _engine.DownloadAsync(manifest, progress, _work.Token);

            _stepText.Text = "Verifying and installing the update…";
            _progress.IsIndeterminate = true;
            _cancelButton.IsVisible = false;
            _installing = true;
            _engine.AskCorionToClose();
            await _engine.WaitForExitAsync(TimeSpan.FromSeconds(30), _work.Token);
            await _engine.InstallAsync(package, manifest, _work.Token);

            _doneText.Text = _engine.Target.AppName + " was updated to " +
                UpdaterTarget.Display(Version.Parse(manifest.Version)) + ".";
            ShowPanel(_donePanel);
        }
        catch (OperationCanceledException)
        {
            ShowError("Update canceled", "Your installed " + _engine.Target.AppName + " is unchanged.");
        }
        catch (Exception ex)
        {
            ShowError("Update failed", Friendly(ex));
        }
        finally { _busy = false; _installing = false; }
    }

    private void ShowError(string title, string reason)
    {
        _errorTitle.Text = title;
        _errorReason.Text = reason;
        ShowPanel(_errorPanel);
    }

    private static string Friendly(Exception ex) => ex switch
    {
        CryptographicException => "The update failed its security check. Your Corion is unchanged. " + ex.Message,
        InvalidDataException => ex.Message,
        HttpRequestException => "Could not reach the update server. Check your connection and try again.",
        OperationCanceledException => "The update was canceled. Your Corion is unchanged.",
        _ => ex.Message,
    };
}
