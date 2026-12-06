using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace CorionSetup;

public partial class App : Application
{
    /// <summary>Screen to open first (screen=options on the command line), for reviewing a single screen.</summary>
    public static string StartScreen { get; private set; } = "welcome";
    /// <summary>Preview only: hold the intro at this second (intro-at=2.7), for pictures of it.</summary>
    public static double? IntroAt { get; private set; }
    private Mutex _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        string Arg(string name) => e.Args.Select(a => a.Split(new[] { '=' }, 2)).Where(p => p.Length == 2 && p[0].TrimStart('-', '/').Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => p[1]).LastOrDefault();
        StartScreen = Arg("screen") ?? "welcome";
        Strings.Use(Arg("lang") ?? Strings.FromWindows());
        if (SetupEngine.IsPackaged)
        {
            // One setup at a time. The engine has its own lock for setup and uninstall too.
            _single = new Mutex(true, @"Local\CorionSetupWindow", out var created);
            if (!created) { Shutdown(1); return; }
            if (e.Args.Any(a => string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase)))
            {
                // Corion Updater runs "/S /D=<folder>": no window, the same engine, the install's own shortcut choices.
                RunSilent(e.Args);
                return;
            }
        }
        if (!SetupEngine.IsPackaged && double.TryParse(Arg("intro-at"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var introAt)) IntroAt = introAt;
        base.OnStartup(e);
        MainWindow = new MainWindow();
        // Preview only: test windows open on the second monitor (window-at=2100,60).
        if (!SetupEngine.IsPackaged && Arg("window-at")?.Split(',') is { Length: 2 } at && double.TryParse(at[0], out var x) && double.TryParse(at[1], out var y))
        { MainWindow.WindowStartupLocation = WindowStartupLocation.Manual; MainWindow.Left = x; MainWindow.Top = y; }
        if (IntroAt != null) MainWindow.ShowActivated = false;
        MainWindow.Show();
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
