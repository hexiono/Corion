using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record SavedCard(string Id, string Label, string Name, string Number, int Month, int Year)
{
    internal string Last4 => Number.Length >= 4 ? Number[^4..] : Number;
    internal string Brand => CardNumbers.Brand(Number);
}

internal sealed record UnlockWay(string Id, string Kind, string Title, DateTimeOffset Added);

/// <summary>
/// Payment cards (2 Dec 2026). The cards are sealed with AES-256-GCM under a random key; that key is kept only wrapped,
/// once per unlock way, under a key made from the way itself (a password through PBKDF2, or a signature only Windows Hello
/// can give). Nothing in the file opens it: no copy of the key, no recovery key, no hash to compare. The whole file is
/// sealed for this Windows account as well. Security codes (CVC) are never kept.
/// </summary>
internal sealed class CardVault(string path)
{
    internal const string Password = "password", Words = "words", Computer = "computer", Hello = "hello";
    private const int Iterations = 600_000, MaximumCards = 40, MaximumWays = 8;
    private sealed record Wrapped(string Id, string Kind, string Title, DateTimeOffset Added, byte[] Salt, byte[] Nonce, byte[] Key, byte[] Tag);
    private sealed record File_(int Version, string VaultId, int Cards, bool Authenticator, Wrapped[] Ways, byte[] Nonce, byte[] Body, byte[] Tag, int Failures, DateTimeOffset RetryAfter);
    private sealed record Inside(SavedCard[] Cards, byte[]? Authenticator, long LastStep);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Corion.CardVault.v1");
    private readonly object gate = new();

    internal event Action? Changed;
    internal bool Exists => File.Exists(path);

    /// <summary>What Settings may show while the vault is locked: how many cards, and how it opens.</summary>
    internal (int Cards, bool Authenticator, UnlockWay[] Ways) Look()
    {
        lock (gate) return Exists && Read() is { } file ? (file.Cards, file.Authenticator, file.Ways.Select(way => new UnlockWay(way.Id, way.Kind, way.Title, way.Added)).ToArray()) : (0, false, []);
    }

    /// <summary>The salt a way's key is made from (for Windows Hello it is the challenge to sign).</summary>
    internal byte[] SaltOf(string wayId) { lock (gate) return Way(Read(), wayId).Salt; }

    internal static byte[] NewSalt() => RandomNumberGenerator.GetBytes(32);

    internal static byte[] KeyFromText(string text, byte[] salt)
    {
        var bytes = Encoding.UTF8.GetBytes(text.Normalize(NormalizationForm.FormC));
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Iterations, HashAlgorithmName.SHA512, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static byte[] KeyFromSignature(byte[] signature, byte[] salt) => HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, 32, salt, "Corion.CardVault.Hello"u8.ToArray());

    // ---------- opening ----------

    /// <summary>The time to wait after too many wrong tries, or null.</summary>
    internal TimeSpan? Wait() { lock (gate) { if (!Exists) return null; var left = Read().RetryAfter - DateTimeOffset.UtcNow; return left > TimeSpan.Zero ? left : null; } }

    /// <summary>Null when the key is wrong. The key given is wiped.</summary>
    internal OpenVault? Open(string wayId, byte[] key)
    {
        lock (gate)
        {
            try
            {
                var file = Read();
                if (file.RetryAfter > DateTimeOffset.UtcNow) throw new InvalidOperationException("Too many wrong tries. Wait a moment.");
                var way = Way(file, wayId); var master = new byte[32];
                try { using var aes = new AesGcm(key, 16); aes.Decrypt(way.Nonce, way.Key, way.Tag, master, About(file.VaultId, way.Id)); }
                catch (CryptographicException)
                {
                    var failures = file.Failures + 1;
                    Write(file with { Failures = failures >= 5 ? 0 : failures, RetryAfter = failures >= 5 ? DateTimeOffset.UtcNow.AddSeconds(30) : default });
                    return null;
                }
                var inside = OpenBody(file, master);
                if (file.Failures != 0 || file.RetryAfter != default) Write(file with { Failures = 0, RetryAfter = default });
                return new OpenVault(this, master, inside.Cards, inside.Authenticator, inside.LastStep);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }

    /// <summary>A new vault with its first unlock way.</summary>
    internal OpenVault Create(string kind, string title, byte[] salt, byte[] key)
    {
        lock (gate)
        {
            if (Exists) throw new InvalidOperationException("There already is a vault.");
            var master = RandomNumberGenerator.GetBytes(32); var id = Guid.NewGuid().ToString("N");
            try { Save(id, master, [Wrap(id, master, kind, title, salt, key)], new Inside([], null, 0)); }
            finally { CryptographicOperations.ZeroMemory(key); }
            return new OpenVault(this, master, [], null, 0);
        }
    }

    internal void Destroy() { lock (gate) if (Exists) File.Delete(path); Changed?.Invoke(); }

    // ---------- changing, only from an open vault ----------

    internal void SaveCards(OpenVault open) { lock (gate) { var file = Read(); Save(file.VaultId, open.Key, file.Ways, new Inside([.. open.Cards], open.Authenticator, open.LastStep)); } }

    internal void AddWay(OpenVault open, string kind, string title, byte[] salt, byte[] key)
    {
        lock (gate)
        {
            try
            {
                var file = Read(); _ = OpenBody(file, open.Key);
                if (file.Ways.Length >= MaximumWays) throw new InvalidOperationException("A vault can have up to " + MaximumWays + " ways in.");
                Write(file with { Ways = [.. file.Ways, Wrap(file.VaultId, open.Key, kind, title, salt, key)] });
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        Changed?.Invoke();
    }

    internal void RemoveWay(OpenVault open, string wayId)
    {
        lock (gate)
        {
            var file = Read(); _ = OpenBody(file, open.Key);
            if (file.Ways.Length <= 1) throw new InvalidOperationException("This is the only way in. Add another one first.");
            Write(file with { Ways = [.. file.Ways.Where(way => way.Id != wayId)] });
        }
        Changed?.Invoke();
    }

    private static Wrapped Wrap(string vaultId, byte[] master, string kind, string title, byte[] salt, byte[] key)
    {
        var id = Guid.NewGuid().ToString("N"); var nonce = RandomNumberGenerator.GetBytes(12); var wrapped = new byte[32]; var tag = new byte[16];
        using var aes = new AesGcm(key, 16); aes.Encrypt(nonce, master, wrapped, tag, About(vaultId, id));
        return new(id, kind, title.Length > 60 ? title[..60] : title, DateTimeOffset.UtcNow, salt, nonce, wrapped, tag);
    }

    private static byte[] About(string vaultId, string part) => Encoding.UTF8.GetBytes("Corion.CardVault.v1|" + vaultId + "|" + part);
    private static Wrapped Way(File_ file, string id) => file.Ways.FirstOrDefault(way => way.Id == id) ?? throw new ArgumentException("That way in no longer exists.");

    private static Inside OpenBody(File_ file, byte[] master)
    {
        var plain = new byte[file.Body.Length];
        try
        {
            using var aes = new AesGcm(master, 16); aes.Decrypt(file.Nonce, file.Body, file.Tag, plain, About(file.VaultId, "body"));
            return JsonSerializer.Deserialize<Inside>(plain) ?? throw new InvalidDataException("The card vault is damaged.");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void Save(string vaultId, byte[] master, Wrapped[] ways, Inside inside)
    {
        if (inside.Cards.Length > MaximumCards) throw new InvalidOperationException("The vault holds up to " + MaximumCards + " cards.");
        var plain = JsonSerializer.SerializeToUtf8Bytes(inside); var nonce = RandomNumberGenerator.GetBytes(12); var body = new byte[plain.Length]; var tag = new byte[16];
        try { using var aes = new AesGcm(master, 16); aes.Encrypt(nonce, plain, body, tag, About(vaultId, "body")); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Write(new File_(1, vaultId, inside.Cards.Length, inside.Authenticator is not null, ways, nonce, body, tag, 0, default));
        Changed?.Invoke();
    }

    private File_ Read()
    {
        if (new FileInfo(path).Length > 1_048_576) throw new InvalidDataException("The card vault is too large.");
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<File_>(plain) is { Version: 1, Ways: not null, Body: not null } file ? file : throw new InvalidDataException("The card vault is damaged.");
    }

    private void Write(File_ file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(file), Entropy, DataProtectionScope.CurrentUser)); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

/// <summary>An opened vault, for one short use. Dispose wipes the key.</summary>
internal sealed class OpenVault(CardVault vault, byte[] key, SavedCard[] cards, byte[]? authenticator, long lastStep) : IDisposable
{
    internal byte[] Key { get; } = key;
    internal List<SavedCard> Cards { get; } = [.. cards];
    internal byte[]? Authenticator { get; private set; } = authenticator;
    internal long LastStep { get; private set; } = lastStep;
    /// <summary>False until the authenticator's code was right, when one is set.</summary>
    internal bool Passed { get; private set; } = authenticator is null;
    internal bool Closed { get; private set; }

    internal bool CheckCode(string code)
    {
        if (Closed || Authenticator is null) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        for (var step = now - 1; step <= now + 1; step++)
            if (step > LastStep && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Totp.Code(Authenticator, step)), Encoding.ASCII.GetBytes(code)))
            { LastStep = step; Passed = true; vault.SaveCards(this); return true; }
        return false;
    }

    internal void SetAuthenticator(byte[]? secret, long step) { Must(); Authenticator = secret; LastStep = step; vault.SaveCards(this); }
    internal void Put(SavedCard card) { Must(); var at = Cards.FindIndex(item => item.Id == card.Id); if (at < 0) Cards.Add(card); else Cards[at] = card; vault.SaveCards(this); }
    internal void Remove(string id) { Must(); Cards.RemoveAll(item => item.Id == id); vault.SaveCards(this); }
    internal void AddWay(string kind, string title, byte[] salt, byte[] wayKey) { Must(); vault.AddWay(this, kind, title, salt, wayKey); }
    internal void RemoveWay(string id) { Must(); vault.RemoveWay(this, id); }
    private void Must() { if (Closed || !Passed) throw new InvalidOperationException("The vault is locked."); }

    public void Dispose() { if (Closed) return; Closed = true; CryptographicOperations.ZeroMemory(Key); Cards.Clear(); }
}

/// <summary>Six-digit codes as authenticator apps make them (RFC 6238, SHA-1, 30 seconds).</summary>
internal static class Totp
{
    internal static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    internal static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(secret, counter); var at = hash[^1] & 15;
        var number = (hash[at] & 0x7F) << 24 | hash[at + 1] << 16 | hash[at + 2] << 8 | hash[at + 3];
        return (number % 1_000_000).ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string Base32(byte[] bytes)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"; var text = new StringBuilder(); int value = 0, bits = 0;
        foreach (var item in bytes) { value = value << 8 | item; bits += 8; while (bits >= 5) { text.Append(letters[value >> bits - 5 & 31]); bits -= 5; } }
        if (bits > 0) text.Append(letters[value << 5 - bits & 31]);
        return text.ToString();
    }
}

internal static class CardNumbers
{
    internal static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    internal static bool IsValid(string digits)
    {
        if (digits.Length is < 12 or > 19) return false;
        var sum = 0;
        for (var k = 0; k < digits.Length; k++) { var digit = digits[^(k + 1)] - '0'; if (k % 2 == 1) { digit *= 2; if (digit > 9) digit -= 9; } sum += digit; }
        return sum % 10 == 0;
    }

    internal static string Brand(string digits)
    {
        int Start(int count) => digits.Length >= count ? int.Parse(digits[..count], System.Globalization.CultureInfo.InvariantCulture) : -1;
        if (digits.StartsWith('4')) return "Visa";
        if (Start(2) is >= 51 and <= 55 || Start(4) is >= 2221 and <= 2720) return "Mastercard";
        if (Start(2) is 34 or 37) return "American Express";
        if (Start(4) == 6011 || Start(2) == 65 || Start(3) is >= 644 and <= 649) return "Discover";
        if (Start(4) is >= 3528 and <= 3589) return "JCB";
        if (Start(2) is 36 or 38 or 39 || Start(3) is >= 300 and <= 305) return "Diners Club";
        if (Start(2) == 62) return "UnionPay";
        if (Start(2) is 50 or >= 56 and <= 69) return "Maestro";
        return "Card";
    }

    internal static string Grouped(string digits) => digits.Length == 15 ? digits[..4] + " " + digits[4..10] + " " + digits[10..] : string.Join(" ", Enumerable.Range(0, (digits.Length + 3) / 4).Select(part => digits.Substring(part * 4, Math.Min(4, digits.Length - part * 4))));
    internal static string Hidden(string digits) => "•••• •••• •••• " + (digits.Length >= 4 ? digits[^4..] : digits);
}
