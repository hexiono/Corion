using System;
using System.Threading;
using System.Windows;

namespace CorionSetup;

public partial class App : Application
{
    private Mutex _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        var silent = Array.Exists(e.Args, a => string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase));
        // One setup window at a time. The engine has its own lock for setup/uninstall.
        _single = new Mutex(true, @"Local\CorionSetupWindow", out var created);
        if (!created)
        {
            if (!silent) MessageBox.Show("Corion Setup is already open.", "Corion Setup", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }
        if (silent)
        {
            // Corion's self-update helper runs "/S /D=<folder>" (QA COR-025): no window, the
            // same tested engine, the existing install's shortcut choices, the engine's exit code.
            StartupUri = null;
            RunSilent(e.Args);
            return;
        }
        base.OnStartup(e);
    }

    private async void RunSilent(string[] args)
    {
        var code = 1;
        try
        {
            using var engine = new SetupEngine();
            var existing = engine.ReadExistingInstall();
            var folder = existing.Folder;
            foreach (var a in args)
                if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase) && a.Length > 3) folder = a.Substring(3);
            if (SetupEngine.CheckFolderText(folder, out var checkedFolder) is null)
            {
                await engine.PrepareAsync();
                code = (await engine.InstallAsync(checkedFolder, existing.Desktop, existing.StartMenu)).ExitCode;
            }
        }
        catch (Exception) { code = 1; }
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
