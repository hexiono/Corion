using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Corion.Setup.CrossPlatform;

public sealed class App : Application
{
    internal static SetupArguments Arguments { get; set; } = new();

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(new SetupEngine(Arguments));
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    public static int Main(string[] args)
    {
        var parsed = SetupArguments.Parse(args);
        if (parsed.SelfTest) return EngineSelfTest.Run();
        if (parsed.Silent) return SilentRun(parsed);

        App.Arguments = parsed;
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
        return 0;
    }

    /// <summary>
    /// Silent mode for the cross-platform updater. Accepts both the NSIS-style switches
    /// (/S /D=dir) and the long form (--silent --install-dir dir) so one argument set works
    /// for either kind of setup package. Exit codes: 0 installed, 1 failed, 2 canceled.
    /// </summary>
    private static int SilentRun(SetupArguments args)
    {
        var engine = new SetupEngine(args);
        var folder = args.InstallDirectory ?? engine.DefaultFolder;
        var reason = engine.CheckFolderText(folder, out var full);
        if (reason is not null) { Console.Error.WriteLine(reason); return 1; }
        try
        {
            // Silent installs do not create shortcuts; an update keeps the flags the
            // previous install recorded in install-state.ini.
            var existing = engine.ReadExistingInstall(full);
            var desktop = existing.IsUpdate && existing.Desktop;
            var startMenu = existing.IsUpdate && existing.StartMenu;
            engine.ValidateAsync(full, desktop, startMenu, CancellationToken.None).GetAwaiter().GetResult();
            engine.InstallAsync(full, desktop, startMenu,
                new InlineProgress<EngineProgress>(p => Console.WriteLine(p.Phase + " " + p.Files + "/" + p.Total)),
                CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(engine.AppName + " " + engine.DisplayVersion + " installed to " + full);
            return 0;
        }
        catch (SetupException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return ex.Canceled ? 2 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Setup failed: " + ex.Message);
            return 1;
        }
    }

    /// <summary>IProgress that invokes inline, for console and self-test use.</summary>
    internal sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public InlineProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }
}
