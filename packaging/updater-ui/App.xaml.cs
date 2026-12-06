using System.Diagnostics;
using System.IO;
using System.Windows;

namespace CorionUpdater;

public partial class App : Application
{
    private Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = UpdaterArguments.Parse(e.Args);
        if (args.Preview)
        {
            var preview = new MainWindow(new UpdaterEngine(UpdaterEngine.PreviewTarget, args), null);
            if (args.WindowAt is { } at) { preview.WindowStartupLocation = WindowStartupLocation.Manual; preview.Left = at.X; preview.Top = at.Y; }
            MainWindow = preview; preview.Show();
            return;
        }
        var installDir = args.InstallDirectory ?? AppContext.BaseDirectory;

        // Setup replaces every file in the install folder, this updater included, so it
        // never runs from there: it copies itself to a temporary folder and starts again.
        if (!args.Relocated && File.Exists(Path.Combine(AppContext.BaseDirectory, "install-state.ini")))
        {
            try { Relocate(e.Args, AppContext.BaseDirectory); Shutdown(0); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { if (!args.Background) MessageBox.Show("Corion Updater could not start: " + ex.Message, "Corion Updater"); Shutdown(1); return; }
        }
        CleanOldCopies();

        UpdaterTarget target;
        try { target = UpdaterTarget.Detect(installDir, args); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (!args.Background) MessageBox.Show(ex.Message, "Corion Updater", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1); return;
        }

        _single = new Mutex(true, @"Local\" + target.AppId + "Updater", out var created);
        if (!created) { Shutdown(0); return; }

        var engine = new UpdaterEngine(target, args);
        if (args.Background)
        {
            // Quiet check from the browser: the window only appears for a newer signed build.
            AutomaticUpdateManifestHolder found;
            try { found = new(await engine.CheckAsync(CancellationToken.None)); }
            catch (Exception) { Shutdown(0); return; }
            if (found.Manifest is null) { Shutdown(0); return; }
            var window = new MainWindow(engine, found.Manifest);
            MainWindow = window; window.Show();
            return;
        }
        var main = new MainWindow(engine, null);
        MainWindow = main; main.Show();
    }

    private sealed record AutomaticUpdateManifestHolder(Corion.Shell.AutomaticUpdateManifest? Manifest);

    private static void Relocate(string[] originalArgs, string installDir)
    {
        var temp = Path.Combine(Path.GetTempPath(), "CorionUpdater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        foreach (var name in new[] { "CorionUpdater.exe", "CorionUpdater.dll", "CorionUpdater.runtimeconfig.json", "CorionUpdater.deps.json" })
        {
            var source = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(temp, name));
        }
        var info = new ProcessStartInfo(Path.Combine(temp, "CorionUpdater.exe")) { UseShellExecute = false, WorkingDirectory = temp };
        foreach (var a in originalArgs) if (a is not ("--relocated")) info.ArgumentList.Add(a);
        if (!originalArgs.Contains("--install-dir")) { info.ArgumentList.Add("--install-dir"); info.ArgumentList.Add(installDir.TrimEnd('\\')); }
        info.ArgumentList.Add("--relocated");
        using var _ = Process.Start(info) ?? throw new IOException("The updater copy did not start.");
    }

    private static void CleanOldCopies()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), "CorionUpdater-*"))
            {
                if (string.Equals(dir.TrimEnd('\\'), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.GetCreationTimeUtc(dir) > DateTime.UtcNow.AddHours(-12)) continue;
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}

/// <summary>Command line: --background, --install-dir DIR, --relocated, and for local tests
/// --test-feed FILE / --test-package FILE (the manifest must still carry Corion's signature).</summary>
public sealed class UpdaterArguments
{
    public bool Background { get; private set; }
    public bool Relocated { get; private set; }
    public bool Preview { get; private set; }
    /// <summary>--window-at X,Y: where a preview window opens (tests use the second monitor).</summary>
    public Point? WindowAt { get; private set; }
    public string? InstallDirectory { get; private set; }
    public string? TestFeed { get; private set; }
    public string? TestPackage { get; private set; }

    public static UpdaterArguments Parse(string[] args)
    {
        var result = new UpdaterArguments();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--background": result.Background = true; break;
                case "--relocated": result.Relocated = true; break;
                case "--preview": result.Preview = true; break;
                case "--window-at":
                    var xy = Next()?.Split(',');
                    if (xy is { Length: 2 } && double.TryParse(xy[0], out var x) && double.TryParse(xy[1], out var y)) result.WindowAt = new Point(x, y);
                    break;
                case "--install-dir": result.InstallDirectory = Next(); break;
                case "--test-feed": result.TestFeed = Next(); break;
                case "--test-package": result.TestPackage = Next(); break;
            }
        }
        return result;
    }
}
