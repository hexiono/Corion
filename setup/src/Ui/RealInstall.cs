using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Animation;

namespace CorionSetup;

/// <summary>
/// Real installer mode. When tools/build-early.ps1 embeds the tested NSIS engine (from the Corion
/// build), the same screens install, repair and uninstall for real: the engine does every file,
/// registry, rollback and uninstall step; these screens pass the options and follow its progress.
/// Without the engine this stays the screens-only preview.
/// </summary>
public partial class MainWindow
{
    private SetupEngine _engine;
    private Task _prepare;
    private bool Real => _engine != null;
    private bool _realJob, _engineDone;
    private double _target;
    private int _realFiles, _realTotal;
    private string _installedFolder = "", _existingFolder = "", _realStatus = "";

    private void StopRealJob()
    {
        _ticker.Stop(); _tipTimer.Stop(); _realJob = false;
        CancelButton.IsEnabled = true;
        CancelButton.Content = FindResource("s.progress.cancel");
    }

    private void InitReal()
    {
        if (!SetupEngine.IsPackaged) return;
        try { _engine = new SetupEngine(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Corion Setup"); return; }
        _prepare = _engine.PrepareAsync();
        var existing = _engine.ReadExistingInstall();
        _existingFolder = existing.Folder;
        FolderBox.Text = existing.Folder;
        DesktopSwitch.IsChecked = existing.Desktop;
        StartMenuSwitch.IsChecked = existing.StartMenu;
        ManageLink.Visibility = existing.IsUpdate ? Visibility.Visible : Visibility.Collapsed;
        // Updating: the first install already brought things in, so nothing is ticked unless the person ticks it.
        if (existing.IsUpdate)
            foreach (var chip in ImportChips.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()) chip.IsChecked = false;
        // Only what the engine really does is offered: no default-browser switch, one engine (5.0-Rust stays
        // "Coming 2027"). Import is real since 30 Nov: Corion reads the ticked browsers on its first start.
        foreach (var element in new UIElement[] { PreviewBadge, DefaultRow, ChangeEnginesRow })
            element.Visibility = Visibility.Collapsed;
        Closing += OnRealClosing;
        ApplyRealText();
    }

    private void ApplyRealText()
    {
        if (!Real) return;
        Title = _engine.AppName + " Setup";
        EditionText.Text = _engine.DisplayVersion + (string.IsNullOrEmpty(_engine.ReleaseName) ? "" : "  ·  " + _engine.ReleaseName);
    }

    private async Task RealInstallAsync(string folderText, Job job)
    {
        var problem = SetupEngine.CheckFolderText(folderText, out var folder);
        if (problem != null) { ShowEngineError(problem); Go(OptionsPanel, false); return; }
        var desktop = DesktopSwitch.IsChecked == true;
        var startMenu = StartMenuSwitch.IsChecked == true;
        // Straight to the hunt: the checks below take up to half a minute, and a button
        // that does nothing for that long looks broken.
        _installedFolder = folder;
        _realJob = true; _engineDone = false; _target = 2; _realFiles = 0; _realTotal = 0;
        _realStatus = "Checking your PC";
        StartProgress(job);
        CancelButton.IsEnabled = false;
        try
        {
            await _prepare;
            // Every check runs before anything is written, so a problem changes nothing.
            var check = await _engine.ValidateAsync(folder, desktop, startMenu);
            if (!check.Succeeded) { StopRealJob(); ShowEngineError(check.Reason); Go(job == Job.Repair ? RepairFailedPanel : OptionsPanel, false); return; }
        }
        catch (Exception ex) { StopRealJob(); ShowEngineError(ex.Message); Go(OptionsPanel, false); return; }
        _realStatus = "Starting";
        _target = 4;
        CancelButton.IsEnabled = true;
        EngineResult result;
        try { result = await _engine.InstallAsync(folder, desktop, startMenu); }
        catch (Exception ex) { result = new EngineResult { ExitCode = 1, Reason = ex.Message }; }
        if (result.Succeeded) { if (job == Job.Install) { WriteImportRequest(folder); WriteUpdatePreference(UpdatesSwitch.IsChecked == true); } _engineDone = true; _target = 100; return; }

        StopRealJob();
        if (_closeAfterCancel) { Close(); return; }
        if (result.Canceled)
        {
            Go(OptionsPanel, false);
            MessageBox.Show(this, "Setup canceled. Nothing was changed: anything setup had copied was put back.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (job == Job.Repair) { Go(RepairFailedPanel); return; }
        Go(OptionsPanel, false);
        ShowEngineError(result.Reason);
    }

    private async Task RealUninstallAsync()
    {
        var folder = _existingFolder;
        var uninstaller = Path.Combine(folder, "Uninstall.exe");
        if (!File.Exists(uninstaller)) { MessageBox.Show(this, "No uninstaller was found in " + folder + ".", Title); Go(ManagePanel, false); return; }
        var keepData = KeepDataSwitch.IsChecked == true;
        _realJob = true; _engineDone = false; _target = 1;
        StartProgress(Job.Remove);
        int code;
        try
        {
            // _?= keeps the uninstaller in place so setup can wait for it to finish.
            code = await Task.Run(() =>
            {
                using var process = Process.Start(new ProcessStartInfo(uninstaller, "/S _?=" + folder) { UseShellExecute = false, CreateNoWindow = true });
                process.WaitForExit();
                return process.ExitCode;
            });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException) { code = -1; }
        if (code != 0)
        {
            _ticker.Stop(); _realJob = false;
            MessageBox.Show(this, "Uninstall stopped (code " + code + "). Close " + _engine.AppName + " and try again. The setup log is in " + _engine.LogPath + ".", Title);
            Go(ManagePanel, false);
            return;
        }
        try { File.Delete(uninstaller); if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); } catch (Exception) { }
        if (!keepData) DeleteBrowsingData();
        _engineDone = true; _target = 100;
    }

    /// <summary>"Keep my bookmarks and settings" off: removes this edition's own profile folder only.</summary>
    private void DeleteBrowsingData()
    {
        if (_engine.AppId is not ("Corion" or "CorionEarly")) return;
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _engine.AppId);
        try { if (Directory.Exists(data)) Directory.Delete(data, true); } catch (Exception) { }
    }

    /// <summary>Real jobs follow the engine's progress file; returns false for the simulated preview.</summary>
    private bool RealTick()
    {
        if (!_realJob) return false;
        if (_tick % 4 == 0 && _job != Job.Remove && !_engineDone && _engine.ReadProgress() is EngineProgress p)
        {
            switch (p.Phase)
            {
                case "checking": _realStatus = "Checking your PC"; _target = Math.Max(_target, 5); break;
                case "runtimes": _realStatus = "Checking Microsoft runtimes"; _target = Math.Max(_target, 10); break;
                case "copying":
                    _realFiles = p.Files; _realTotal = p.Total;
                    _target = Math.Max(_target, 15 + 49 * (p.Total > 0 ? Math.Min(1.0, p.Files / (double)p.Total) : 0));
                    break;
                case "finishing": _realStatus = "Shortcuts and a final check"; _realTotal = 0; _target = Math.Max(_target, 86); break;
                case "done": _target = 100; break;
            }
        }
        if (_job == Job.Remove && !_engineDone) _target = Math.Min(92, _target + 0.35);
        _percent += (_target - _percent) * (_motion ? 0.12 : 1);
        if (Math.Abs(_target - _percent) < 0.05) _percent = _target;
        UpdateProgress();
        if (_job != Job.Remove) ProgressFiles.Text = _realTotal > 0 ? Strings.T("progress.files", _realFiles, _realTotal) : _realStatus;
        if (_engineDone && _percent >= 99.9)
        {
            _percent = 100;
            _doneTicks++;
            if (_doneTicks > (_job == Job.Install ? 34 : 44))
            {
                _ticker.Stop(); _tipTimer.Stop(); _realJob = false;
                if (_job == Job.Remove) Go(RemovedPanel); else ShowFinish();
            }
        }
        return true;
    }

    private bool _closeAfterCancel;

    /// <summary>Asks first: stopping halfway means setup has to put everything back.</summary>
    private bool ConfirmRealCancel()
    {
        if (!CancelButton.IsEnabled) return false;
        var answer = MessageBox.Show(this, "Stop installing " + _engine.AppName + "?" + Environment.NewLine + Environment.NewLine + "Setup puts back anything it already changed.",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return false;
        RealCancel();
        return true;
    }

    private void RealCancel()
    {
        _engine.RequestCancel();
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Stopping…";
    }

    private void OnRealClosing(object sender, CancelEventArgs e)
    {
        if (_realJob)
        {
            // Closing mid-install becomes a cancel; the engine rolls back first.
            // Closing mid-install asks first; on Yes the window closes once rollback has finished.
            e.Cancel = true;
            if (_job != Job.Remove && ConfirmRealCancel()) _closeAfterCancel = true;
            return;
        }
        _engine?.Dispose();
    }

    private void OnOpenInstalled(object sender, RoutedEventArgs e)
    {
        var folder = string.IsNullOrEmpty(_installedFolder) ? _existingFolder : _installedFolder;
        var exe = Path.Combine(folder, "Corion.exe");
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = folder }); Close(); }
        catch (Exception ex) { MessageBox.Show(this, _engine.AppName + " could not be opened: " + ex.Message, Title); }
    }

    private void ShowEngineError(string reason)
    {
        ErrorBody.Text = string.IsNullOrWhiteSpace(reason) ? "No reason was recorded. The setup log has the details: " + _engine?.LogPath : reason.Trim();
        ErrorCard.Visibility = Visibility.Visible;
        CopyButton.Content = FindResource("s.error.copy");
        if (_motion) ErrorCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)));
    }

    /// <summary>The browsers ticked on the options screen, for Corion's first start (it deletes the file after reading).</summary>
    private void WriteImportRequest(string folder)
    {
        var ids = ImportChips.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()
            .Where(c => c.IsChecked == true && c.Tag is string).Select(c => "\"" + (string)c.Tag + "\"").ToArray();
        if (ids.Length == 0) return;
        try { File.WriteAllText(Path.Combine(folder, "import-request.json"), "{\"browsers\":[" + string.Join(",", ids) + "]}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Corion still has Import in its own setup. */ }
    }

    // The automatic update check (corion.space, every 6 hours) is the only thing Corion sends by itself.
    // Corion reads this file (AutomaticUpdateBackend: %LOCALAPPDATA%\<AppId>Updates\preferences.json);
    // the channel already chosen is kept. Left alone when the switch is on and there is no file yet.
    private void WriteUpdatePreference(bool automatic)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _engine.AppId + "Updates");
            var path = Path.Combine(dir, "preferences.json");
            if (automatic && !File.Exists(path)) return;
            var channel = File.Exists(path) && File.ReadAllText(path).Replace(" ", "").Contains("\"Channel\":\"preview\"") ? "preview" : "stable";
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "{\"Channel\":\"" + channel + "\",\"Automatic\":" + (automatic ? "true" : "false") + "}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Settings in Corion can still turn it off. */ }
    }
}
