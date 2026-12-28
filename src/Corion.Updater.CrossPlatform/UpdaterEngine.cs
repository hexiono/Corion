using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Corion.Shell;
using System.Formats.Tar;

namespace Corion.Updater.CrossPlatform;

/// <summary>
/// Check, download, verify and install. Every step fails safe: the installed Corion stays
/// as it was. On Windows the verified setup runs silently (/S /D=); on Linux the verified
/// zip/tar.gz package is extracted to a staging directory, its install-state.ini must name
/// this app and version, and the install folder is then swapped with a directory backup.
/// </summary>
internal sealed class UpdaterEngine : IDisposable
{
    private readonly UpdaterArguments _args;
    private readonly string _manifestPublicKey;
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(10),
    }) { Timeout = TimeSpan.FromMinutes(20) };

    public UpdaterEngine(UpdaterTarget target, UpdaterArguments args, string? manifestPublicKey = null)
    {
        Target = target;
        _args = args;
        _manifestPublicKey = manifestPublicKey ?? AutomaticUpdateKey.ManifestPublicKey;
    }

    public UpdaterTarget Target { get; }
    /// <summary>--preview: every screen with made-up data; nothing is downloaded, installed or opened.</summary>
    public bool Preview => _args.Preview;

    public static AutomaticUpdateManifest PreviewManifest => new(1, "early", "5.0.1", DateTimeOffset.UtcNow.AddDays(7),
        OperatingSystem.IsWindows()
            ? "https://corion.space/files/Corion-Early-5.0.1-win-x64-setup.exe"
            : "https://corion.space/files/Corion-Early-5.0.1-linux-x64.tar.gz",
        154_677_760, new string('0', 64));

    public static UpdaterTarget PreviewTarget => new()
    {
        InstallDirectory = Path.Combine(UpdaterTarget.LocalApplicationData, "Programs", "CorionEarly"),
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
        // Same trust as the browser: Corion's RSA signature, channel, expiry, size, https origin.
        var manifest = ReleaseManifest.Read(bytes, _manifestPublicKey, Target.Feed, Target.Channel, Target.Current);
        return Version.Parse(manifest.Version) == Target.Current ? null : manifest;
    }

    /// <summary>Downloads and verifies the package. Returns its local path.</summary>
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
        var extension = ReleaseManifest.PackageExtensions.First(ext =>
            new Uri(manifest.Url).AbsolutePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
        var path = Path.Combine(Target.UpdatesDirectory, Guid.NewGuid().ToString("N") + extension);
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
            if (OperatingSystem.IsWindows()) VerifyWindowsIdentity(path, manifest);
            // On Linux the package identity is checked from its install-state.ini at install
            // time; the hash inside the signed manifest already guarantees integrity.
            return path;
        }
        catch { TryDelete(path); throw; }
    }

    private void VerifyWindowsIdentity(string path, AutomaticUpdateManifest manifest)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        // Corion Early and Corion Beta are one install (CorionEarly).
        var sameInstall = Target.AppId == "CorionEarly" && info.ProductName is "Corion Early" or "Corion Beta";
        if (!sameInstall && !string.Equals(info.ProductName, Target.AppName, StringComparison.Ordinal))
            throw new InvalidDataException("The download is a setup for " + info.ProductName + ", not " + Target.AppName + ".");
        if (info.ProductVersion != manifest.Version)
            throw new InvalidDataException("The download is version " + info.ProductVersion + ", not " + manifest.Version + ".");
    }

    /// <summary>Corion processes running from the install folder.</summary>
    public List<Process> RunningCorion()
    {
        var list = new List<Process>();
        if (Preview) return list;
        var prefix = PathSafety.TrimEndSeparators(Target.InstallDirectory) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
        {
            string? file = null;
            try { file = MainModulePath(process); } catch (Exception) { }
            if (file is not null && file.StartsWith(prefix, UpdaterTarget.PathComparison) &&
                Path.GetFileName(file).Contains("corion", StringComparison.OrdinalIgnoreCase))
                list.Add(process);
            else process.Dispose();
        }
        return list;
    }

    private static string? MainModulePath(Process process)
    {
        try
        {
            var file = process.MainModule?.FileName;
            if (file is not null) return file;
        }
        catch (Exception) { /* MainModule is unavailable for some processes. */ }
        if (OperatingSystem.IsLinux())
        {
            // /proc/<pid>/exe is the reliable cross-platform source on Linux.
            try { return File.ResolveLinkTarget("/proc/" + process.Id + "/exe", returnFinalTarget: true)?.FullName; }
            catch (Exception) { return null; }
        }
        return null;
    }

    /// <summary>Asks Corion's windows to close normally (its session is saved). Never kills.</summary>
    public void AskCorionToClose()
    {
        foreach (var process in RunningCorion())
            using (process)
            {
                try
                {
                    if (OperatingSystem.IsWindows())
                    {
                        if (process.MainWindowHandle != IntPtr.Zero) process.CloseMainWindow();
                    }
                    else if (OperatingSystem.IsLinux()) kill(process.Id, 15); // SIGTERM: graceful, not a kill.
                }
                catch (Exception) { /* A process that already exited needs no attention. */ }
            }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    /// <summary>Waits for Corion to close; throws when it is still running after the timeout.</summary>
    public async Task WaitForExitAsync(TimeSpan timeout, CancellationToken cancellation)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (RunningCorion().Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new InvalidOperationException(Target.AppName + " is still running. Close it and try again.");
            await Task.Delay(250, cancellation);
        }
    }

    /// <summary>Runs or swaps in the verified package over the install folder.</summary>
    public async Task InstallAsync(string package, AutomaticUpdateManifest manifest, CancellationToken cancellation)
    {
        if (Preview) { await Task.Delay(4500, cancellation); return; }
        // Held open read-only, so the verified file can't be swapped before it starts.
        using (var guard = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await AutomaticUpdateSecurity.VerifyHashAsync(package, manifest, cancellation);
            if (OperatingSystem.IsWindows()) await InstallWindowsAsync(package, cancellation);
            else await InstallPackageAsync(package, manifest, cancellation);
        }
        var installed = ReadInstalledVersion();
        if (installed != Version.Parse(manifest.Version))
            throw new IOException(Target.AppName + " still reports " +
                (installed is null ? "an unknown version" : UpdaterTarget.Display(installed)) + " after the update.");
        TryDelete(package);
        try { File.WriteAllText(LastResultPath, "Update completed: " + manifest.Version); } catch (IOException) { }
    }

    private async Task InstallWindowsAsync(string package, CancellationToken cancellation)
    {
        // The verified setup runs silently over the install folder. The cross-platform
        // setup (Corion.Setup.CrossPlatform) accepts the same /S and /D= switches.
        var info = new ProcessStartInfo(package) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Target.UpdatesDirectory };
        info.ArgumentList.Add("/S");
        info.ArgumentList.Add("/D=" + Target.InstallDirectory);
        using var process = Process.Start(info) ?? throw new IOException("Setup did not start.");
        await process.WaitForExitAsync(cancellation);
        if (process.ExitCode is not (0 or 3010))
            throw new IOException("Setup stopped (code " + process.ExitCode + ") and put the previous files back. The setup log is in " +
                Path.Combine(UpdaterTarget.LocalApplicationData, Target.AppId + "Setup", "Logs") + ".");
    }

    private async Task InstallPackageAsync(string package, AutomaticUpdateManifest manifest, CancellationToken cancellation)
    {
        var staging = Path.Combine(Target.UpdatesDirectory, "staging-" + Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(Target.UpdatesDirectory, "backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            ExtractPackage(package, staging, cancellation);
            var (appId, version) = UpdaterTarget.ReadInstallState(staging);
            if (appId != Target.AppId)
                throw new InvalidDataException("The package is for " + appId + ", not " + Target.AppId + ".");
            if (version is null || UpdaterTarget.Normalize(version) != Version.Parse(manifest.Version))
                throw new InvalidDataException("The package is version " + version + ", not " + manifest.Version + ".");

            var hadInstall = Directory.Exists(Target.InstallDirectory);
            if (hadInstall) Directory.Move(Target.InstallDirectory, backup);
            try { Directory.Move(staging, Target.InstallDirectory); }
            catch
            {
                if (hadInstall) Directory.Move(backup, Target.InstallDirectory);
                throw;
            }
            if (hadInstall) TryDeleteDirectory(backup);
            await Task.CompletedTask;
        }
        finally { TryDeleteDirectory(staging); }
    }

    private static void ExtractPackage(string package, string staging, CancellationToken cancellation)
    {
        var lower = package.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            ZipFile.ExtractToDirectory(package, staging);
            return;
        }
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
        {
            using var file = File.OpenRead(package);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging));
            while (reader.GetNextEntry() is { } entry)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.EntryType == TarEntryType.Directory) continue; // parents are created on demand
                if (entry.EntryType != TarEntryType.RegularFile) continue; // never extract links or devices
                var destination = Path.GetFullPath(Path.Combine(root, entry.Name));
                if (!destination.StartsWith(root + Path.DirectorySeparatorChar, UpdaterTarget.PathComparison))
                    throw new InvalidDataException("The package contains an unsafe path: " + entry.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }
            return;
        }
        throw new InvalidDataException("Unknown package format: " + Path.GetFileName(package));
    }

    private Version? ReadInstalledVersion()
    {
        try { return UpdaterTarget.Normalize(UpdaterTarget.ReadInstallState(Target.InstallDirectory).Version); }
        catch (Exception) { return null; }
    }

    public void OpenCorion()
    {
        if (Preview) return;
        foreach (var name in new[] { "Corion.exe", "Corion" })
        {
            var path = Path.Combine(Target.InstallDirectory, name);
            if (!File.Exists(path)) continue;
            using var _ = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                WorkingDirectory = Target.InstallDirectory,
            });
            return;
        }
        throw new IOException(Target.AppName + " could not be found in " + Target.InstallDirectory + ".");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _client.Dispose();
}
