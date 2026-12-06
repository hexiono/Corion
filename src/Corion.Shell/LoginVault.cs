using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal sealed record LoginSummary(string Id, string Origin, string Username, DateTimeOffset UpdatedAt);

/// <summary>Encrypted local logins. Secrets are decrypted only for explicit native save/fill actions.</summary>
internal sealed class LoginVault
{
    private sealed record Entry(string Id, string Origin, string Username, string ProtectedPassword, DateTimeOffset UpdatedAt);
    private sealed record Document(int Version, Entry[] Entries);
    private static readonly byte[] FileEntropy = Encoding.UTF8.GetBytes("Corion.LocalLogins.v1");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly string path;
    private Entry[] entries = [];
    private readonly object loadGate = new();
    private bool loaded;
    private string? loadError;
    public string? LoadError { get { EnsureLoaded(); return loadError; } private set => loadError = value; }
    public event Action? Changed;
    public IReadOnlyList<LoginSummary> Summaries { get { EnsureLoaded(); return entries.Select(Summary).ToArray(); } }

    public LoginVault() : this(ProfilePaths.FilePath("logins.bin")) { }

    internal LoginVault(string path)
    {
        this.path = path;
    }

    private void EnsureLoaded()
    {
        lock (loadGate)
        {
            if (loaded) return;
            try { entries = Read(); }
            catch (Exception error) when (IsStorageFailure(error))
            { loadError = "Saved logins could not be opened. The existing encrypted vault has been kept."; }
            loaded = true;
        }
    }

    public static string? Origin(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0) return null;
        try
        {
            return new UriBuilder(Uri.UriSchemeHttps, uri.IdnHost, uri.IsDefaultPort ? -1 : uri.Port)
                .Uri.GetLeftPart(UriPartial.Authority);
        }
        catch (UriFormatException) { return null; }
    }

    public LoginSummary Save(string origin, string username, string password)
    {
        EnsureReadable();
        origin = Origin(origin) ?? throw new ArgumentException("Enter a valid HTTPS site.");
        username = username.Trim();
        if (username.Length is 0 or > 512 || username.Any(char.IsControl))
            throw new ArgumentException("Enter a username or email address of up to 512 characters.");
        if (password.Length is 0 or > 4096 || password.Contains('\0'))
            throw new ArgumentException("Enter a password of up to 4,096 characters.");
        var previous = entries.FirstOrDefault(entry => entry.Origin == origin && entry.Username == username);
        if (previous is null && entries.Length >= 500) throw new InvalidOperationException("Remove a saved login before adding more. The limit is 500.");
        var bytes = Encoding.UTF8.GetBytes(password);
        string encrypted;
        try { encrypted = Convert.ToBase64String(ProtectedData.Protect(bytes, PasswordEntropy(origin, username), DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        var next = new Entry(previous?.Id ?? Guid.NewGuid().ToString("N"), origin, username, encrypted, DateTimeOffset.UtcNow);
        Write(new[] { next }.Concat(entries.Where(entry => entry.Id != previous?.Id)).ToArray());
        return Summary(next);
    }

    public string ReadPassword(string id)
    {
        EnsureReadable();
        var entry = entries.FirstOrDefault(entry => entry.Id == id) ?? throw new ArgumentException("This saved login no longer exists.");
        var plaintext = ProtectedData.Unprotect(Convert.FromBase64String(entry.ProtectedPassword),
            PasswordEntropy(entry.Origin, entry.Username), DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public void Remove(string id)
    {
        EnsureReadable();
        var next = entries.Where(entry => entry.Id != id).ToArray();
        if (next.Length != entries.Length) Write(next);
    }

    // Only the explicit, confirmed reset action may replace an unreadable vault.
    public void Clear() => Write([]);

    private void EnsureReadable()
    {
        if (LoadError is null) return;
        try { entries = Read(); LoadError = null; }
        catch (Exception error) when (IsStorageFailure(error))
        { throw new InvalidOperationException(LoadError); }
    }

    private Entry[] Read()
    {
        byte[] encrypted;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException();
            encrypted = new byte[checked((int)stream.Length)];
            stream.ReadExactly(encrypted);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return []; }
        var plaintext = ProtectedData.Unprotect(encrypted, FileEntropy, DataProtectionScope.CurrentUser);
        try
        {
            var saved = JsonSerializer.Deserialize<Document>(plaintext, JsonOptions) ?? throw new InvalidDataException();
            if (saved.Version != 1 || saved.Entries is null || saved.Entries.Length > 500 || saved.Entries.Any(entry =>
                entry is null || !Guid.TryParseExact(entry.Id, "N", out _) || string.IsNullOrEmpty(entry.Origin) || Origin(entry.Origin) != entry.Origin ||
                string.IsNullOrWhiteSpace(entry.Username) || entry.Username.Length > 512 || entry.Username.Any(char.IsControl) ||
                string.IsNullOrEmpty(entry.ProtectedPassword) || entry.ProtectedPassword.Length > 32768) ||
                saved.Entries.Select(entry => entry.Id).Distinct().Count() != saved.Entries.Length)
                throw new InvalidDataException();
            foreach (var entry in saved.Entries) _ = Convert.FromBase64String(entry.ProtectedPassword);
            return saved.Entries;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private void Write(Entry[] next)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next), JsonOptions);
        byte[] encrypted;
        try
        {
            if (plaintext.Length > 7 * 1024 * 1024)
                throw new InvalidOperationException("The saved-login vault has reached its storage limit. Remove a saved login before adding more.");
            encrypted = ProtectedData.Protect(plaintext, FileEntropy, DataProtectionScope.CurrentUser);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".logins-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(encrypted); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
            entries = next;
            LoadError = null;
            loaded = true;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (Changed is { } changed)
            foreach (Action observer in changed.GetInvocationList())
                try { observer(); }
                catch { System.Diagnostics.Trace.TraceWarning("A saved-login display could not be refreshed."); }
    }

    private static LoginSummary Summary(Entry entry) => new(entry.Id, entry.Origin, entry.Username, entry.UpdatedAt);
    private static byte[] PasswordEntropy(string origin, string username) => Encoding.UTF8.GetBytes("Corion.Password.v1|" + origin + "|" + username);
    private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or FormatException or ArgumentException;
}
