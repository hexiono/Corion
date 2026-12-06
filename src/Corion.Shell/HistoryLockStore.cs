using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal enum HistoryPasscodeAction { Enable, Unlock, Change, Disable, Reset }

/// <summary>A Settings-only gate. Search recording and address suggestions remain available.</summary>
internal sealed class HistoryLockStore
{
    private const int Iterations = 600_000;
    private sealed record Document(int Version, bool Enabled, byte[] Salt, byte[] Hash, int Failures, DateTimeOffset RetryAfter);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Corion.SettingsHistoryLock.v1");
    private static readonly JsonSerializerOptions JsonOptions = new()
    { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly string path = ProfilePaths.FilePath("history-lock.bin");
    private readonly SemaphoreSlim gate = new(1, 1);
    private Document document = Disabled();
    public bool IsEnabled => LoadError is not null || document.Enabled;
    public string? LoadError { get; private set; }
    public long Generation { get; private set; }
    public event Action? Changed;

    public HistoryLockStore()
    {
        try { document = Read(); }
        catch (Exception error) when (IsStorageFailure(error))
        { LoadError = "The Search History lock could not be opened. Reset it to erase saved searches and recover access."; }
    }

    // Called from WPF. Crypto runs off the dispatcher; all state/file changes and
    // observers resume on the caller's UI context. One gate covers every window.
    public async Task<long> ApplyAsync(HistoryPasscodeAction action, string currentCode, string newCode,
        Func<bool> isCurrentDocument, Action? clearHistory = null)
    {
        await gate.WaitAsync();
        try
        {
            RequireCurrent(isCurrentDocument);
            if (action == HistoryPasscodeAction.Reset)
            {
                // Never expose old history through a forgotten/corrupt-code reset.
                (clearHistory ?? throw new InvalidOperationException("History clearing is required."))();
                Write(Disabled(), configurationChanged: true);
                return Generation;
            }
            if (LoadError is not null) throw new InvalidOperationException(LoadError);
            if (action == HistoryPasscodeAction.Enable)
            {
                if (document.Enabled) throw new InvalidOperationException("Search History is already protected.");
                ValidateCode(newCode);
            }
            else
            {
                if (!document.Enabled) throw new InvalidOperationException("The Search History lock is off.");
                ValidateCode(currentCode);
                var remaining = document.RetryAfter - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero)
                    throw new InvalidOperationException("Too many incorrect codes. Try again in " + Math.Ceiling(remaining.TotalSeconds) + " seconds.");
                var candidate = await DeriveAsync(currentCode, document.Salt);
                bool matches;
                try { matches = CryptographicOperations.FixedTimeEquals(candidate, document.Hash); }
                finally { CryptographicOperations.ZeroMemory(candidate); }
                RequireCurrent(isCurrentDocument);
                if (!matches)
                {
                    var attempts = document.Failures + 1;
                    Write(document with { Failures = attempts >= 5 ? 0 : attempts,
                        RetryAfter = attempts >= 5 ? DateTimeOffset.UtcNow.AddSeconds(30) : default }, configurationChanged: false);
                    throw new ArgumentException(attempts >= 5 ? "Too many incorrect codes. Try again in 30 seconds." : "Incorrect passcode. Enter your 5-digit code again.");
                }
            }
            if (action is HistoryPasscodeAction.Enable or HistoryPasscodeAction.Change)
            {
                ValidateCode(newCode);
                var salt = RandomNumberGenerator.GetBytes(16);
                var hash = await DeriveAsync(newCode, salt);
                RequireCurrent(isCurrentDocument);
                Write(new(1, true, salt, hash, 0, default), configurationChanged: true);
            }
            else if (action == HistoryPasscodeAction.Disable) Write(Disabled(), configurationChanged: true);
            else if (document.Failures != 0 || document.RetryAfter != default)
                Write(document with { Failures = 0, RetryAfter = default }, configurationChanged: false);
            return Generation;
        }
        finally { gate.Release(); }
    }

    internal static void ValidateCode(string code)
    {
        if (code.Length != 5 || code.Any(character => character is < '0' or > '9'))
            throw new ArgumentException("Enter exactly 5 digits (0–9). Leading zeroes are allowed.");
    }
    private static void RequireCurrent(Func<bool> isCurrentDocument)
    { if (!isCurrentDocument()) throw new InvalidOperationException("This Search History page is no longer active. Open it again."); }
    private static Task<byte[]> DeriveAsync(string code, byte[] salt) => Task.Run(() =>
    {
        var bytes = Encoding.UTF8.GetBytes(code);
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Iterations, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    });
    private static Document Disabled() => new(1, false, [], [], 0, default);
    private Document Read()
    {
        byte[] encrypted;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is 0 or > 16384) throw new InvalidDataException("Invalid history lock file.");
            encrypted = new byte[checked((int)stream.Length)];
            stream.ReadExactly(encrypted);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return Disabled(); }
        var plaintext = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var saved = JsonSerializer.Deserialize<Document>(plaintext, JsonOptions) ?? throw new InvalidDataException();
            if (saved.Version != 1 || saved.Salt is null || saved.Hash is null || saved.Failures is < 0 or > 4 ||
                (saved.Enabled ? saved.Salt.Length != 16 || saved.Hash.Length != 32 :
                    saved.Salt.Length != 0 || saved.Hash.Length != 0 || saved.Failures != 0 || saved.RetryAfter != default))
                throw new InvalidDataException("Invalid history lock data.");
            return saved;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
    private void Write(Document next, bool configurationChanged)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".history-lock-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(encrypted); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
            document = next; LoadError = null;
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
        if (!configurationChanged) return;
        Generation++;
        if (Changed is { } changed)
            foreach (Action observer in changed.GetInvocationList())
                try { observer(); } catch { System.Diagnostics.Trace.TraceWarning("History lock display could not be refreshed."); }
    }
    private static bool IsStorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException;
}
