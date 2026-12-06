using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CorionSetup;

/// <summary>Result of a validation or install run.</summary>
public sealed class EngineResult
{
    public int ExitCode { get; init; }
    public string Reason { get; init; } = "";
    public bool Succeeded => ExitCode == 0 || ExitCode == 3010;
    public bool RestartRequired => ExitCode == 3010;
    public bool Canceled => ExitCode == 2;
}

/// <summary>Progress line written by the engine: "phase files total".</summary>
public readonly struct EngineProgress
{
    public EngineProgress(string phase, int files, int total) { Phase = phase; Files = files; Total = total; }
    public string Phase { get; }
    public int Files { get; }
    public int Total { get; }
}

/// <summary>
/// Runs the embedded NSIS engine silently. The engine keeps every safety rule
/// (ownership checks, verified rollback backup, OneDrive-aware link checks, mutex);
/// this class only passes options and reads its progress and failure reason.
/// </summary>
public sealed class SetupEngine : IDisposable
{
    private readonly string _work;
    private Process _process;

    /// <summary>True when this exe carries the NSIS engine (a real installer, not the screens-only preview).</summary>
    public static bool IsPackaged => Assembly.GetExecutingAssembly().GetManifestResourceInfo("CorionSetup.engine.exe") != null;

    public SetupEngine()
    {
        var assembly = Assembly.GetExecutingAssembly();
        string Meta(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";
        AppId = Meta("CorionAppId");
        AppName = Meta("CorionAppName");
        ReleaseName = Meta("CorionReleaseName");
        DisplayVersion = Meta("CorionDisplayVersion");
        if (string.IsNullOrEmpty(AppId)) AppId = "Corion";
        if (string.IsNullOrEmpty(AppName)) AppName = "Corion";
        _work = Path.Combine(Path.GetTempPath(), "CorionSetup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_work);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        LogPath = Path.Combine(local, AppId + "Setup", "Logs", "setup.log");
        DefaultFolder = Path.Combine(local, "Programs", AppId);
    }

    public string AppId { get; }
    public string AppName { get; }
    public string ReleaseName { get; }
    public string DisplayVersion { get; }
    public string LogPath { get; }
    public string DefaultFolder { get; }
    private string EnginePath => Path.Combine(_work, "engine.exe");
    private string ProgressPath => Path.Combine(_work, "progress.txt");
    private string CancelPath => Path.Combine(_work, "cancel.flag");
    private string ReasonPath => Path.Combine(_work, "reason.txt");

    public string DesktopShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
    public string StartMenuShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName, AppName + ".lnk");

    /// <summary>Unpacks the engine and its check scripts. Runs once, off the UI thread.</summary>
    public Task PrepareAsync() => Task.Run(() =>
    {
        Extract("CorionSetup.engine.exe", EnginePath);
        Extract("CorionSetup.install-checks.ps1", Path.Combine(_work, "install-checks.ps1"));
        Extract("CorionSetup.install-transaction.ps1", Path.Combine(_work, "install-transaction.ps1"));
        Extract("CorionSetup.payload-files.json", Path.Combine(_work, "payload-files.json"));
    });

    private static void Extract(string resource, string destination)
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Setup is incomplete: " + resource + " is missing. Download Corion again from corion.space.");
        using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        source.CopyTo(target, 1 << 20);
    }

    /// <summary>The registered or default folder, and the shortcut choices of an existing install.</summary>
    public (string Folder, bool Desktop, bool StartMenu, bool IsUpdate) ReadExistingInstall()
    {
        var folder = DefaultFolder;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId);
            if (key?.GetValue("InstallLocation") is string registered && registered.Length > 3) folder = registered;
        }
        catch { }
        bool desktop = true, startMenu = true, isUpdate = false;
        var state = Path.Combine(folder, "install-state.ini");
        try
        {
            if (File.Exists(state))
            {
                foreach (var line in File.ReadAllLines(state))
                {
                    if (line.StartsWith("AppId=", StringComparison.Ordinal) && line.Substring(6).Trim() == AppId) isUpdate = true;
                    if (line.Trim() == "DesktopShortcut=0") desktop = false;
                    if (line.Trim() == "StartMenuShortcut=0") startMenu = false;
                }
            }
        }
        catch { }
        return (folder, desktop, startMenu, isUpdate);
    }

    /// <summary>Normalises the typed folder or returns a reason it cannot be used.</summary>
    public static string CheckFolderText(string text, out string folder)
    {
        folder = (text ?? "").Trim().Trim('"').TrimEnd('\\', '/');
        if (folder.Length == 0) return "Choose a folder for Corion.";
        if (folder.IndexOfAny(new[] { '"', '<', '>', '|', '?', '*' }) >= 0) return "Folder names can't contain \" < > | ? or *: '" + folder + "'.";
        if (folder.Length < 3 || folder[1] != ':' || (folder[2] != '\\' && folder[2] != '/')) return "Choose a full local folder path, for example C:\\Apps\\Corion, not '" + folder + "'.";
        return null;
    }

    /// <summary>
    /// Every check the engine makes before it writes anything (install folder, ownership,
    /// locked files, the shortcuts that will be written). Writes nothing but the log.
    /// </summary>
    public Task<EngineResult> ValidateAsync(string folder, bool desktop, bool startMenu) => Task.Run(() =>
    {
        TryDelete(ReasonPath);
        var args = new StringBuilder("-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ");
        args.Append(Quote(Path.Combine(_work, "install-transaction.ps1")));
        args.Append(" -Action Validate -InstallDirectory ").Append(Quote(folder));
        args.Append(" -AppId ").Append(AppId);
        args.Append(" -AppName ").Append(Quote(AppName)); // shown name, e.g. "Corion Beta" over Corion Early
        args.Append(" -PayloadManifestPath ").Append(Quote(Path.Combine(_work, "payload-files.json")));
        if (desktop) args.Append(" -DesktopShortcutPath ").Append(Quote(DesktopShortcutPath));
        if (startMenu) args.Append(" -StartMenuShortcutPath ").Append(Quote(StartMenuShortcutPath));
        args.Append(" -LogPath ").Append(Quote(LogPath));
        args.Append(" -ReasonPath ").Append(Quote(ReasonPath));
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
        var info = new ProcessStartInfo(PowerShellPath, args.ToString())
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _work,
        };
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var reason = ReadReason();
        if (process.ExitCode != 0 && reason.Length == 0)
        {
            var lines = (output.Result + "\n" + error.Result).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            reason = lines.LastOrDefault(l => l.StartsWith("Setup Validate failed:", StringComparison.Ordinal))?.Substring(22).Trim()
                ?? lines.LastOrDefault() ?? "The installation check failed. See the setup log.";
        }
        return new EngineResult { ExitCode = process.ExitCode, Reason = reason };
    });

    /// <summary>Starts the engine silently. Progress is read with <see cref="ReadProgress"/>.</summary>
    public Task<EngineResult> InstallAsync(string folder, bool desktop, bool startMenu)
    {
        TryDelete(ReasonPath);
        TryDelete(CancelPath);
        TryDelete(ProgressPath);
        // NSIS reads /D= last and unquoted; the other values are quoted for GetOptions.
        var args = new StringBuilder("/S");
        args.Append(" /PROGRESSFILE=").Append(Quote(ProgressPath));
        args.Append(" /CANCELFILE=").Append(Quote(CancelPath));
        args.Append(" /REASONFILE=").Append(Quote(ReasonPath));
        if (!desktop) args.Append(" /NODESKTOP");
        if (!startMenu) args.Append(" /NOSTARTMENU");
        args.Append(" /D=").Append(folder);
        var info = new ProcessStartInfo(EnginePath, args.ToString()) { UseShellExecute = false, WorkingDirectory = _work };
        var completion = new TaskCompletionSource<EngineResult>();
        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            var code = _process.ExitCode;
            var reason = code == 0 || code == 2 || code == 3010 ? "" : ReadReason();
            if (code != 0 && code != 2 && code != 3010 && reason.Length == 0)
                reason = "Setup stopped (code " + code + "). Another Corion setup may be open, or Corion is still running. The setup log has the details.";
            completion.TrySetResult(new EngineResult { ExitCode = code, Reason = reason });
        };
        _process.Start();
        return completion.Task;
    }

    /// <summary>Asks the engine to stop at its next safe point; it then rolls back.</summary>
    public void RequestCancel()
    {
        try { File.WriteAllText(CancelPath, "cancel"); } catch { }
    }

    public EngineProgress? ReadProgress()
    {
        try
        {
            using var stream = new FileStream(ProgressPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var parts = (reader.ReadLine() ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return null;
            int.TryParse(parts[1], out var files);
            int.TryParse(parts[2], out var total);
            return new EngineProgress(parts[0], files, total);
        }
        catch { return null; }
    }

    private string ReadReason()
    {
        try { return File.Exists(ReasonPath) ? File.ReadAllText(ReasonPath, Encoding.Unicode).Trim() : ""; }
        catch { return ""; }
    }

    private static string PowerShellPath
    {
        get
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var native = Path.Combine(windows, Environment.Is64BitProcess ? "System32" : "Sysnative", "WindowsPowerShell", "v1.0", "powershell.exe");
            return File.Exists(native) ? native : Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        }
    }

    // Paths are checked for quotes first; a trailing backslash would escape the closing quote.
    private static string Quote(string value) => "\"" + value.TrimEnd('\\') + "\"";

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        try { if (_process != null && !_process.HasExited) return; } catch { }
        try { Directory.Delete(_work, true); } catch { }
    }
}
