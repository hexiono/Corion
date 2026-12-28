using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Corion.Shell;
using Xilium.CefGlue;
using Xilium.CefGlue.Avalonia;
using Xilium.CefGlue.Common;

namespace Corion.CrossPlatform;

public sealed class App : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startPage = Path.Combine(AppContext.BaseDirectory, "Pages", "start.html");
            if (!File.Exists(startPage))
                throw new FileNotFoundException("Corion's start page is missing. Rebuild the application.", startPage);
            desktop.MainWindow = new MainWindow(new Uri(startPage).AbsoluteUri);
        }

        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            ProfilePaths.Configure(args);
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            Console.Error.WriteLine("Corion profile initialization failed: " + error.Message);
            return 2;
        }

        var dataDirectory = ProfilePaths.DataDirectory;
        var cachePath = ProfilePaths.CefRoot;
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(cachePath);

        AppDomain.CurrentDomain.ProcessExit += (_, _) => CefRuntime.Shutdown();

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .AfterSetup(_ => CefRuntimeLoader.Initialize(new CefSettings
            {
                RootCachePath = cachePath,
                CachePath = Path.Combine(cachePath, "Default"),
                LogFile = Path.Combine(dataDirectory, "cef.log"),
                LogSeverity = CefLogSeverity.Warning,
                // Off-screen rendering lets each tab host its own browser and
                // switch tabs by visibility without native child-window issues.
                WindowlessRenderingEnabled = true
            }))
            .StartWithClassicDesktopLifetime(args);

        return 0;
    }
}
