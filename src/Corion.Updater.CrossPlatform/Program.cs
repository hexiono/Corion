using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Corion.Shell;

namespace Corion.Updater.CrossPlatform;

public sealed class App : Application
{
    internal static UpdaterStartup? Startup { get; set; }
    internal static int ExitCode { get; set; }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startup = Startup ?? throw new InvalidOperationException("Updater startup state is missing.");
            if (startup.ErrorMessage is { } error)
                desktop.MainWindow = new MessageWindow("Corion Updater", error);
            else
            {
                var window = new MainWindow(new UpdaterEngine(startup.Target!, startup.Arguments), startup.Found);
                if (startup.Arguments.WindowAt is { } at)
                    window.Position = new PixelPoint((int)at.X, (int)at.Y);
                desktop.MainWindow = window;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed record UpdaterStartup(UpdaterArguments Arguments, UpdaterTarget? Target,
    AutomaticUpdateManifest? Found, string? ErrorMessage);

/// <summary>A simple startup-error window (the updater may fail before its main window exists).</summary>
internal sealed class MessageWindow : Window
{
    public MessageWindow(string title, string message)
    {
        Title = title;
        Width = 440; Height = 220;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Spacing = 16, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, ok }
        };
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var parsed = UpdaterArguments.Parse(args);
        if (parsed.SelfTest) return await EngineSelfTest.RunAsync();
        if (parsed.Preview)
        {
            App.Startup = new UpdaterStartup(parsed, UpdaterEngine.PreviewTarget, null, null);
            return StartAvalonia(args);
        }
        var installDir = parsed.InstallDirectory ?? AppContext.BaseDirectory;

        // Setup replaces every file in the install folder, this updater included, so it
        // never runs from there: it copies itself to a temporary folder and starts again.
        if (!parsed.Relocated && File.Exists(Path.Combine(AppContext.BaseDirectory, "install-state.ini")))
        {
            try { Relocate(args, AppContext.BaseDirectory); return 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (parsed.Background) { Console.Error.WriteLine(ex.Message); return 0; }
                App.ExitCode = 1;
                App.Startup = new UpdaterStartup(parsed, null, null, "Corion Updater could not start: " + ex.Message);
                return StartAvalonia(args);
            }
        }
        CleanOldCopies();

        UpdaterTarget target;
        try { target = UpdaterTarget.Detect(installDir, parsed); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (parsed.Background) { Console.Error.WriteLine(ex.Message); return 0; }
            App.ExitCode = 1;
            App.Startup = new UpdaterStartup(parsed, null, null, ex.Message);
            return StartAvalonia(args);
        }

        using var single = SingleInstance.TryAcquire(target.AppId);
        if (single is null) return 0; // another updater is already running

        var engine = new UpdaterEngine(target, parsed);
        if (parsed.Background)
        {
            // Quiet check from the browser: the window only appears for a newer signed build.
            AutomaticUpdateManifest? found;
            try { found = await engine.CheckAsync(CancellationToken.None); }
            catch (Exception) { return 0; }
            if (found is null) return 0;
            App.Startup = new UpdaterStartup(parsed, target, found, null);
            return StartAvalonia(args);
        }
        App.Startup = new UpdaterStartup(parsed, target, null, null);
        return StartAvalonia(args);
    }

    private static int StartAvalonia(string[] args)
    {
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
        return App.ExitCode;
    }

    private static void Relocate(string[] originalArgs, string installDir)
    {
        var temp = Path.Combine(Path.GetTempPath(), "CorionUpdater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
            File.Copy(file, Path.Combine(temp, Path.GetFileName(file)), overwrite: true);

        var processPath = Environment.ProcessPath;
        var baseDir = PathSafety.TrimEndSeparators(AppContext.BaseDirectory);
        ProcessStartInfo info;
        if (processPath is not null && string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = temp };
            info.ArgumentList.Add(Path.Combine(temp, typeof(Program).Assembly.GetName().Name + ".dll"));
        }
        else if (processPath is not null && string.Equals(
                     PathSafety.TrimEndSeparators(Path.GetDirectoryName(processPath)!), baseDir, UpdaterTarget.PathComparison))
        {
            info = new ProcessStartInfo(Path.Combine(temp, Path.GetFileName(processPath)))
            { UseShellExecute = false, WorkingDirectory = temp };
        }
        else throw new IOException("Corion Updater could not determine how to restart itself.");

        foreach (var argument in originalArgs) if (argument != "--relocated") info.ArgumentList.Add(argument);
        if (!originalArgs.Contains("--install-dir"))
        { info.ArgumentList.Add("--install-dir"); info.ArgumentList.Add(PathSafety.TrimEndSeparators(installDir)); }
        info.ArgumentList.Add("--relocated");
        using var _ = Process.Start(info) ?? throw new IOException("The updater copy did not start.");
    }

    private static void CleanOldCopies()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), "CorionUpdater-*"))
            {
                if (string.Equals(PathSafety.TrimEndSeparators(dir), PathSafety.TrimEndSeparators(AppContext.BaseDirectory), UpdaterTarget.PathComparison)) continue;
                if (Directory.GetCreationTimeUtc(dir) > DateTime.UtcNow.AddHours(-12)) continue;
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
