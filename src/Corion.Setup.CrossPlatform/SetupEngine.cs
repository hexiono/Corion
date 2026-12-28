using System.Reflection;
using System.Text.Json;

namespace Corion.Setup.CrossPlatform;

/// <summary>An existing installation found in the target folder.</summary>
public sealed record ExistingInstall(string Folder, bool Desktop, bool StartMenu, bool IsUpdate, string Version);

/// <summary>Progress line reported by the engine: "phase files total".</summary>
public readonly record struct EngineProgress(string Phase, int Files, int Total);

/// <summary>Setup failure with a user-facing reason.</summary>
public sealed class SetupException : Exception
{
    public SetupException(string reason, bool canceled = false) : base(reason) => Canceled = canceled;
    public SetupException(string reason, Exception inner) : base(reason, inner) { }
    public bool Canceled { get; }
}

/// <summary>Crash-recovery journal record for one affected file (absolute path).</summary>
internal sealed record JournalFile(string Path, string? Backup, bool Present);

/// <summary>The transaction journal written next to the verified backups.</summary>
internal sealed record TransactionJournal(int Schema, string AppId, string Target, string Phase, List<JournalFile> Files);

/// <summary>
/// Cross-platform setup engine. Validates the target, backs up every file the install will
/// replace or remove as a hash-verified copy, installs the payload, writes install-state.ini
/// and installed-files.json, and rolls everything back on failure or cancel. Mirrors the
/// safety rules of packaging/install-transaction.ps1 (verified backups before overwriting,
/// a journal for crash recovery, no links in the path, recovery stored separately).
/// </summary>
public sealed class SetupEngine
{
    private static readonly JsonSerializerOptions JournalJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonSerializerOptions JournalJsonRead = new() { PropertyNameCaseInsensitive = true };

    private readonly string? _applicationsDir;
    private readonly string? _desktopDir;

    public SetupEngine(SetupArguments args, string? logPath = null, string? recoveryRoot = null,
        string? applicationsDir = null, string? desktopDir = null)
    {
        var assembly = typeof(SetupEngine).Assembly;
        string Meta(string key) => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value ?? "";
        AppId = Meta("CorionAppId"); if (AppId.Length == 0) AppId = "Corion";
        AppName = Meta("CorionAppName"); if (AppName.Length == 0) AppName = "Corion";
        ReleaseName = Meta("CorionReleaseName");
        DisplayVersion = Meta("CorionDisplayVersion");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        LogPath = logPath ?? Path.Combine(local, AppId + "Setup", "Logs", "setup.log");
        RecoveryRoot = recoveryRoot ?? Path.Combine(local, AppId + "Setup", "Recovery");
        DefaultFolder = Path.Combine(local, "Programs", AppId);
        PayloadDir = args.PayloadDir ?? Path.Combine(AppContext.BaseDirectory, "payload");
        _applicationsDir = applicationsDir;
        _desktopDir = desktopDir;
    }

    public string AppId { get; }
    public string AppName { get; }
    public string ReleaseName { get; }
    public string DisplayVersion { get; }
    public string LogPath { get; }
    public string RecoveryRoot { get; }
    public string DefaultFolder { get; }
    public string PayloadDir { get; }

    /// <summary>Shortcuts are created as .desktop files on Linux; the Windows NSIS setup owns .lnk on Windows.</summary>
    public bool ShortcutsSupported => !OperatingSystem.IsWindows();

    /// <summary>The registered folder, and the shortcut choices of an existing install.</summary>
    public ExistingInstall ReadExistingInstall(string? folder = null)
    {
        var dir = folder ?? DefaultFolder;
        var desktop = true;
        var startMenu = true;
        var isUpdate = false;
        var version = "";
        try
        {
            var state = Path.Combine(dir, "install-state.ini");
            if (File.Exists(state))
            {
                foreach (var line in File.ReadAllLines(state))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("AppId=", StringComparison.Ordinal)) isUpdate = trimmed[6..].Trim() == AppId;
                    else if (trimmed == "DesktopShortcut=0") desktop = false;
                    else if (trimmed == "StartMenuShortcut=0") startMenu = false;
                    else if (trimmed.StartsWith("Version=", StringComparison.Ordinal)) version = trimmed[8..].Trim();
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new ExistingInstall(dir, desktop, startMenu, isUpdate, version);
    }

    /// <summary>Normalises the typed folder or returns a reason it cannot be used.</summary>
    public string? CheckFolderText(string? text, out string folder)
    {
        folder = PathSafety.TrimEndSeparators((text ?? "").Trim().Trim('"'));
        if (folder.Length == 0) return "Choose a folder for " + AppName + ".";
        if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return "The folder name contains characters this system cannot use: '" + folder + "'.";
        if (!Path.IsPathRooted(folder))
            return "Choose a full local folder path, for example " + DefaultFolder + ", not '" + folder + "'.";
        var root = Path.GetPathRoot(folder);
        if (root is not null && string.Equals(PathSafety.TrimEndSeparators(Path.GetFullPath(folder)),
                PathSafety.TrimEndSeparators(root), PathSafety.PathComparison))
            return "Choose a folder inside your home directory, not the system root.";
        return null;
    }

    /// <summary>
    /// Every check the engine makes before it writes anything. Writes nothing but the log;
    /// throws <see cref="SetupException"/> with a user-facing reason on failure.
    /// </summary>
    public Task ValidateAsync(string folder, bool desktop, bool startMenu, CancellationToken cancellation) =>
        Task.Run(() =>
        {
            try
            {
                var target = CheckedTarget(folder);
                var payloadFull = CheckedPayload();
                var manifest = ReadManifest(payloadFull);
                manifest.VerifySource(payloadFull, cancellation);
                var (affected, _) = ComputeAffected(target, manifest, desktop, startMenu);

                long required = manifest.Files.Sum(entry => entry.ByteLength);
                foreach (var path in affected)
                    if (File.Exists(path))
                    {
                        AssertUnlocked(path);
                        required += new FileInfo(path).Length;
                    }
                EnsureFreeSpace(target, required);
                Log("Installation plan checked: " + target);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            { throw new SetupException(error.Message, error); }
        }, cancellation);

    /// <summary>
    /// Installs the payload with a verified backup and rollback. Progress phases are
    /// "backup", "install" and "finalize". Throws <see cref="SetupException"/>; a canceled
    /// or failed install restores the previous files before the exception reaches the caller.
    /// </summary>
    public Task InstallAsync(string folder, bool desktop, bool startMenu, IProgress<EngineProgress> progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var target = CheckedTarget(folder);
            var payloadFull = CheckedPayload();
            var manifest = ReadManifest(payloadFull);
            manifest.VerifySource(payloadFull, cancellation);
            RecoverInterruptedTransactions();

            var (affected, shortcuts) = ComputeAffected(target, manifest, desktop, startMenu);
            var transaction = Path.Combine(RecoveryRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(transaction);
            var records = new List<JournalFile>();
            try
            {
                // Back up every existing affected file before overwriting a single byte.
                var index = 0;
                foreach (var path in affected)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var record = new JournalFile(path, null, File.Exists(path));
                    if (record.Present)
                    {
                        AssertUnlocked(path);
                        var backup = Path.Combine(transaction, index + ".bin");
                        var sha = PayloadManifest.HashFile(path);
                        File.Copy(path, backup, overwrite: true);
                        if (PayloadManifest.HashFile(backup) != sha)
                            throw new SetupException("The backup copy did not match its source: " + path);
                        record = record with { Backup = backup };
                    }
                    records.Add(record);
                    index++;
                    Report(progress, "backup", index, affected.Count);
                }
                WriteJournal(transaction, new TransactionJournal(1, AppId, target, "prepared", records));

                // Remove files the previous install owned but this payload no longer carries
                // (they are backed up above, so rollback restores them).
                var written = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in manifest.Files) written.Add(Path.Combine(target, entry.Path));
                written.Add(Path.Combine(target, "install-state.ini"));
                written.Add(Path.Combine(target, "installed-files.json"));
                foreach (var shortcut in shortcuts) written.Add(shortcut.Path);
                foreach (var record in records)
                {
                    if (!record.Present || written.Contains(record.Path)) continue;
                    cancellation.ThrowIfCancellationRequested();
                    File.Delete(record.Path);
                }

                var total = manifest.Files.Count;
                var done = 0;
                foreach (var entry in manifest.Files)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var destination = Path.Combine(target, entry.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(Path.Combine(payloadFull, entry.Path), destination, overwrite: true);
                    done++;
                    Report(progress, "install", done, total);
                }

                var useDesktop = desktop && ShortcutsSupported;
                var useStartMenu = startMenu && ShortcutsSupported;
                InstallState.Write(target, AppId, manifest.Version, useDesktop, useStartMenu);
                new InstalledFiles(1, AppId, manifest.Version, manifest.Files.Select(entry => entry.Path).ToList())
                    .Write(Path.Combine(target, "installed-files.json"));
                foreach (var shortcut in shortcuts)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(shortcut.Path)!);
                    File.WriteAllText(shortcut.Path, shortcut.Content);
                }
                Report(progress, "finalize", total, total);

                WriteJournal(transaction, new TransactionJournal(1, AppId, target, "committed", records));
                TryDeleteDirectory(transaction);
                Log("Installed " + AppName + " " + manifest.Version + " to " + target);
            }
            catch (OperationCanceledException)
            {
                var failures = Rollback(records);
                TryDeleteDirectory(transaction);
                Log("Setup canceled; the previous " + AppName + " was restored.");
                throw new SetupException("Setup canceled. Your previous " + AppName + " is unchanged.", canceled: true);
            }
            catch (Exception error)
            {
                var failures = Rollback(records);
                TryDeleteDirectory(transaction);
                Log("Setup failed: " + error.Message);
                if (error is SetupException) throw;
                throw new SetupException("Setup failed: " + error.Message +
                    (failures.Count > 0 ? " Some files could not be restored; see the setup log." : ""), error);
            }
        }, cancellation);
    }

    // ---------- plan ----------

    private string CheckedTarget(string folder)
    {
        var target = PathSafety.TrimEndSeparators(Path.GetFullPath(folder));
        try { PathSafety.AssertNoLinks(target); }
        catch (IOException error) { throw new SetupException(error.Message, error); }
        var root = Path.GetPathRoot(target);
        if (root is not null && string.Equals(target, PathSafety.TrimEndSeparators(root), PathSafety.PathComparison))
            throw new SetupException("Choose a folder inside your home directory, not the system root.");
        return target;
    }

    private string CheckedPayload()
    {
        var payloadFull = Path.GetFullPath(PayloadDir);
        try { PathSafety.AssertNoLinks(payloadFull); }
        catch (IOException error) { throw new SetupException(error.Message, error); }
        var target = PathSafety.TrimEndSeparators(Path.GetFullPath(RecoveryRoot));
        if (PathSafety.IsSameOrUnder(payloadFull, target) || PathSafety.IsSameOrUnder(target, payloadFull))
            throw new SetupException("The payload folder and the setup's recovery folder must be different.");
        return payloadFull;
    }

    private PayloadManifest ReadManifest(string payloadFull)
    {
        PayloadManifest manifest;
        try { manifest = PayloadManifest.Read(Path.Combine(payloadFull, "payload-files.json")); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { throw new SetupException("The setup payload is missing or invalid: " + error.Message, error); }
        if (!string.Equals(manifest.AppId, AppId, StringComparison.Ordinal))
            throw new SetupException("This payload is for " + manifest.AppId + ", not " + AppId + ". Download " + AppName + " again from corion.space.");
        return manifest;
    }

    /// <summary>Every file this install will replace, remove or create, plus the shortcuts to write.</summary>
    private (List<string> Affected, IReadOnlyList<(string Path, string Content)> Shortcuts) ComputeAffected(
        string target, PayloadManifest manifest, bool desktop, bool startMenu)
    {
        var payloadFull = Path.GetFullPath(PayloadDir);
        if (PathSafety.IsSameOrUnder(target, payloadFull) || PathSafety.IsSameOrUnder(payloadFull, target))
            throw new SetupException("The install folder and the setup's payload folder must be different.");
        var recoveryFull = PathSafety.TrimEndSeparators(Path.GetFullPath(RecoveryRoot));
        if (PathSafety.IsSameOrUnder(target, recoveryFull) || PathSafety.IsSameOrUnder(recoveryFull, target))
            throw new SetupException("Recovery files must stay separate from the install folder.");

        var statePath = Path.Combine(target, "install-state.ini");
        if (File.Exists(statePath))
        {
            var (existingAppId, _) = InstallState.Read(target);
            if (existingAppId is not null && existingAppId != AppId)
                throw new SetupException("This folder holds a different Corion edition (" + existingAppId + "). Choose another folder.");
        }

        var affected = new List<string>();
        foreach (var entry in manifest.Files) affected.Add(Path.Combine(target, entry.Path));
        affected.Add(statePath);
        affected.Add(Path.Combine(target, "installed-files.json"));
        var newSet = new HashSet<string>(manifest.Files.Select(entry => entry.Path), StringComparer.Ordinal);
        var previous = InstalledFiles.Read(Path.Combine(target, "installed-files.json"));
        if (previous is not null && string.Equals(previous.AppId, AppId, StringComparison.Ordinal))
            foreach (var old in previous.Files)
            {
                var relative = old.Replace('/', Path.DirectorySeparatorChar);
                if (!newSet.Contains(relative) && !PayloadManifest.ReservedNames.Contains(relative, StringComparer.Ordinal))
                    affected.Add(Path.Combine(target, relative));
            }
        var shortcuts = ShortcutService.Paths(AppName, target, desktop && ShortcutsSupported, startMenu && ShortcutsSupported,
            _applicationsDir, _desktopDir);
        affected.AddRange(shortcuts.Select(shortcut => shortcut.Path));
        return (affected.Distinct().ToList(), shortcuts);
    }

    private void AssertUnlocked(string path)
    {
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SetupException("A file is in use or cannot be read: " + path + ". Close " + AppName + " and try again.", error); }
    }

    private static void EnsureFreeSpace(string target, long required)
    {
        var drive = DriveInfo.GetDrives()
            .Where(d => { try { return d.IsReady; } catch { return false; } })
            .OrderByDescending(d => d.Name.Length)
            .FirstOrDefault(d => target.StartsWith(d.Name, PathSafety.PathComparison));
        if (drive is not null && drive.AvailableFreeSpace < required)
            throw new SetupException("There is not enough free space on " + drive.Name + " for the installation.");
    }

    // ---------- transaction journal and rollback ----------

    private void WriteJournal(string transaction, TransactionJournal journal)
    {
        var path = Path.Combine(transaction, "transaction.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(journal, JournalJson));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Restores any interrupted transaction left by a previous run (crash recovery).</summary>
    private void RecoverInterruptedTransactions()
    {
        if (!Directory.Exists(RecoveryRoot)) return;
        foreach (var dir in Directory.EnumerateDirectories(RecoveryRoot))
        {
            var journalPath = Path.Combine(dir, "transaction.json");
            if (!File.Exists(journalPath)) { TryDeleteDirectory(dir); continue; }
            TransactionJournal? journal = null;
            try { journal = JsonSerializer.Deserialize<TransactionJournal>(File.ReadAllText(journalPath), JournalJsonRead); }
            catch (Exception error) when (error is JsonException or IOException) { }
            if (journal is null) { Log("Unreadable transaction journal in " + dir + "; leaving it for inspection."); continue; }
            if (journal.Phase == "committed") { TryDeleteDirectory(dir); continue; }
            Log("Restoring an interrupted setup from " + dir);
            Rollback(journal.Files);
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>Restores every affected file; returns the paths that could not be restored.</summary>
    private List<string> Rollback(IEnumerable<JournalFile> records)
    {
        var failures = new List<string>();
        foreach (var record in records.Reverse())
        {
            try
            {
                if (record.Present)
                {
                    if (record.Backup is not null && File.Exists(record.Backup))
                        File.Copy(record.Backup, record.Path, overwrite: true);
                }
                else if (File.Exists(record.Path)) File.Delete(record.Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(record.Path);
                Log("Rollback could not restore " + record.Path + ": " + error.Message);
            }
        }
        return failures;
    }

    // ---------- helpers ----------

    private static void Report(IProgress<EngineProgress> progress, string phase, int files, int total) =>
        progress.Report(new EngineProgress(phase, files, total));

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, DateTimeOffset.Now.ToString("O") + " " + message + "\n");
        }
        catch (Exception) { /* Logging must never fail the install. */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception) { /* A leftover recovery folder is restored or inspected on the next run. */ }
    }
}
