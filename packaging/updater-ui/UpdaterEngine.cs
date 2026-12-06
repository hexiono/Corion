using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Corion.Shell;

namespace CorionUpdater;

/// <summary>The installed Corion this updater looks after.</summary>
public sealed class UpdaterTarget
{
    public required string InstallDirectory { get; init; }
    public required string AppId { get; init; }
    public required string AppName { get; init; }
    public required Version Current { get; init; }
    public required string Channel { get; init; }
    public required Uri Feed { get; init; }
    public required string UpdatesDirectory { get; init; }
    public string CorionExe => Path.Combine(InstallDirectory, "Corion.exe");

    public static string Display(Version version) =>
        version.Major + "." + version.Minor.ToString(version.Major >= 3 && version.Minor == 0 ? "D1" : "D2", CultureInfo.InvariantCulture) +
        (version.Build > 0 ? "." + version.Build : "");

    public static UpdaterTarget Detect(string installDirectory, UpdaterArguments args)
    {
        var dir = Path.GetFullPath(installDirectory).TrimEnd('\\');
        var state = Path.Combine(dir, "install-state.ini");
        if (!File.Exists(state))
            throw new InvalidDataException("Corion Updater only works next to an installed Corion. Install Corion with its setup first.");
        var appId = File.ReadAllLines(state).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("AppId=", StringComparison.Ordinal))?[6..].Trim();
        if (appId is not ("Corion" or "CorionEarly")) throw new InvalidDataException("This folder holds an unknown Corion install (" + appId + ").");
        // Updates only go to the managed per-user folder setup made, like the browser's own updater.
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", appId);
        if (!string.Equals(dir, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Corion Updater only updates the standard install in " + expected + ".");
        var exe = Path.Combine(dir, "Corion.exe");
        var info = FileVersionInfo.GetVersionInfo(exe);
        var current = new Version(info.FileMajorPart, info.FileMinorPart, Math.Max(0, info.FileBuildPart));
        var updates = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), appId + "Updates");
        var channel = appId == "CorionEarly" ? "early" : ReadChannel(updates);
        return new UpdaterTarget
        {
            InstallDirectory = dir, AppId = appId,
            // The installed build names itself ("Corion Beta" for 5.0 Beta, which installs over Corion Early).
            AppName = info.ProductName is { Length: > 0 } product && product.StartsWith("Corion", StringComparison.Ordinal) ? product
                : appId == "CorionEarly" ? "Corion Early" : "Corion",
            Current = current, Channel = channel, UpdatesDirectory = updates,
            Feed = new Uri("https://corion.space/updates/" + channel + ".json"),
        };
    }

    private static string ReadChannel(string updates)
    {
        try
        {
            var path = Path.Combine(updates, "preferences.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return "stable";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("Channel", out var c) && c.GetString() == "preview" ? "preview" : "stable";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return "stable"; }
    }
}

/// <summary>Check, download, verify and install. Every step fails safe: the installed Corion stays as it was.</summary>
internal sealed class UpdaterEngine : IDisposable
{
    private readonly UpdaterArguments _args;
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(10),
    }) { Timeout = TimeSpan.FromMinutes(20) };

    public UpdaterEngine(UpdaterTarget target, UpdaterArguments args) { Target = target; _args = args; }

    public UpdaterTarget Target { get; }
    /// <summary>--preview: every screen with made-up data; nothing is downloaded, installed or opened.</summary>
    public bool Preview => _args.Preview;
    public static AutomaticUpdateManifest PreviewManifest => new(1, "early", "5.0.1", DateTimeOffset.UtcNow.AddDays(7),
        "https://corion.space/files/Corion-Early-5.0.1-win-x64-setup.exe", 154_677_760, new string('0', 64));
    public static UpdaterTarget PreviewTarget => new()
    {
        InstallDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CorionEarly"),
        AppId = "CorionEarly", AppName = "Corion Early", Current = new Version(5, 0, 0), Channel = "early",
        Feed = new Uri("https://corion.space/updates/early.json"),
        UpdatesDirectory = Path.Combine(Path.GetTempPath(), "CorionUpdaterPreview"),
    };
    public string LastResultPath => Path.Combine(Target.UpdatesDirectory, "last-result.txt");

    /// <summary>The newer signed release, or null when this Corion is current.</summary>
    public async Task<AutomaticUpdateManifest?> CheckAsync(CancellationToken cancellation)
    {
        if (Preview) { await Task.Delay(1800, cancellation); return PreviewManifest; }
        byte[] bytes;
        if (_args.TestFeed is not null) bytes = await File.ReadAllBytesAsync(_args.TestFeed, cancellation);
        else
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await _client.GetAsync(Target.Feed, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidDataException("No " + Target.AppName + " updates have been published yet.");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 64 * 1024) throw new InvalidDataException("The update list is too large.");
            bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
        }
        // Same checks as the browser: Corion's RSA signature, channel, expiry, size, https origin.
        var manifest = AutomaticUpdateSecurity.ReadManifest(bytes, AutomaticUpdateKey.ManifestPublicKey, Target.Feed, Target.Channel, Target.Current);
        return Version.Parse(manifest.Version) == Target.Current ? null : manifest;
    }

    /// <summary>Downloads and verifies the setup. Returns its local path.</summary>
    public async Task<string> DownloadAsync(AutomaticUpdateManifest manifest, IProgress<(long Done, long Total)> progress, CancellationToken cancellation)
    {
        if (Preview)
        {
            for (long done = 0; done < manifest.ByteLength; done += manifest.ByteLength / 90)
            { await Task.Delay(60, cancellation); progress.Report((done, manifest.ByteLength)); }
            progress.Report((manifest.ByteLength, manifest.ByteLength));
            return "preview";
        }
        Directory.CreateDirectory(Target.UpdatesDirectory);
        var path = Path.Combine(Target.UpdatesDirectory, Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            Stream input; HttpResponseMessage? response = null;
            if (_args.TestPackage is not null) input = File.OpenRead(_args.TestPackage);
            else
            {
                response = await _client.GetAsync(new Uri(manifest.Url), HttpCompletionOption.ResponseHeadersRead, cancellation);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long length && length != manifest.ByteLength)
                    throw new InvalidDataException("The download is not the size the update list promised.");
                input = await response.Content.ReadAsStreamAsync(cancellation);
            }
            using (response)
            await using (input)
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1 << 17]; long total = 0; int count;
                while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
                {
                    total += count;
                    if (total > manifest.ByteLength) throw new InvalidDataException("The download is larger than the update list promised.");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    progress.Report((total, manifest.ByteLength));
                }
            }
            await AutomaticUpdateSecurity.VerifyHashAsync(path, manifest, cancellation);
            var info = FileVersionInfo.GetVersionInfo(path);
            // Corion Early and Corion Beta are one install (CorionEarly); 5.0 Beta's setup still says "Corion Early"
            // so Early's updater (5.0.0, which only accepts that name) can take it.
            var sameInstall = Target.AppId == "CorionEarly" && info.ProductName is "Corion Early" or "Corion Beta";
            if (!sameInstall && !string.Equals(info.ProductName, Target.AppName, StringComparison.Ordinal))
                throw new InvalidDataException("The download is a setup for " + info.ProductName + ", not " + Target.AppName + ".");
            if (info.ProductVersion != manifest.Version)
                throw new InvalidDataException("The download is version " + info.ProductVersion + ", not " + manifest.Version + ".");
            return path;
        }
        catch { TryDelete(path); throw; }
    }

    /// <summary>Corion windows and page processes running from the install folder.</summary>
    public List<Process> RunningCorion()
    {
        var list = new List<Process>();
        if (Preview) return list;
        foreach (var name in new[] { "Corion", "CefSharp.BrowserSubprocess", "CorionHelper" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            try
            {
                var file = process.MainModule?.FileName;
                if (file is not null && file.StartsWith(Target.InstallDirectory + "\\", StringComparison.OrdinalIgnoreCase)) { list.Add(process); continue; }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            process.Dispose();
        }
        return list;
    }

    /// <summary>Asks Corion's windows to close normally (its session is saved). Never kills.</summary>
    public void AskCorionToClose()
    {
        foreach (var process in RunningCorion())
            using (process) { try { if (process.MainWindowHandle != IntPtr.Zero) process.CloseMainWindow(); } catch (InvalidOperationException) { } }
    }

    /// <summary>Runs the verified setup silently over the install folder.</summary>
    public async Task InstallAsync(string setup, AutomaticUpdateManifest manifest, CancellationToken cancellation)
    {
        if (Preview) { await Task.Delay(4500, cancellation); return; }
        // Held open read-only, so the verified file can't be swapped before it starts.
        using (var guard = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await AutomaticUpdateSecurity.VerifyHashAsync(setup, manifest, cancellation);
            var info = new ProcessStartInfo(setup) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Target.UpdatesDirectory };
            info.ArgumentList.Add("/S");
            info.ArgumentList.Add("/D=" + Target.InstallDirectory);
            using var process = Process.Start(info) ?? throw new IOException("Setup did not start.");
            await process.WaitForExitAsync(cancellation);
            if (process.ExitCode is not (0 or 3010))
                throw new IOException("Setup stopped (code " + process.ExitCode + ") and put the previous files back. The setup log is in " +
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Target.AppId + "Setup", "Logs") + ".");
        }
        var installed = FileVersionInfo.GetVersionInfo(Target.CorionExe);
        var now = new Version(installed.FileMajorPart, installed.FileMinorPart, Math.Max(0, installed.FileBuildPart));
        if (now != Version.Parse(manifest.Version)) throw new IOException("Setup finished, but Corion still reports " + UpdaterTarget.Display(now) + ".");
        TryDelete(setup);
        try { File.WriteAllText(LastResultPath, "Update completed: " + manifest.Version); } catch (IOException) { }
    }

    public void OpenCorion()
    {
        if (Preview) return;
        using var _ = Process.Start(new ProcessStartInfo(Target.CorionExe) { UseShellExecute = true, WorkingDirectory = Target.InstallDirectory });
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    public void Dispose() => _client.Dispose();
}
