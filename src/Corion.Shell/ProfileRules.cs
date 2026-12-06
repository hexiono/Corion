using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>
/// What each profile may do, which one opens first, and the PINs (2 Dec 2026). One file for all profiles, sealed for this
/// Windows account. A PIN stops Corion opening a profile; it does not encrypt that profile's files, and Settings says so.
/// </summary>
internal static class ProfileRules
{
    internal const string Manage = "manage", Default = "default", Ask = "ask";
    /// <summary>The things that can be switched off for a profile.</summary>
    internal static readonly string[] Limits = ["private", "downloads", "extensions", "hunting", "shield", "clear"];
    internal const int MaximumSites = 100;
    private const int Iterations = 300_000;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Corion.ProfileRules.v1");

    internal sealed record Pin(byte[] Salt, byte[] Hash, int Failures, DateTimeOffset RetryAfter);
    internal sealed record Rule(Pin? Pin, string[] Off, string[] Sites);
    private sealed record Saved(int SchemaVersion, string Startup, Pin? Manage, Dictionary<string, Rule> Profiles);

    private static readonly Saved Empty = new(1, Default, null, []);
    private static readonly object gate = new();
    private static Saved known = Empty;
    private static long looked = long.MinValue, stamp = -1;

    /// <summary>Something was refused because of a limit; the text is for the person. Raised on any thread.</summary>
    internal static event Action<string>? Refused;

    private static string FilePath => Path.Combine(ProfilePaths.CorionDirectory, "profile-rules.bin");
    internal static string KeyFor(string? profileId) => profileId ?? Default;
    private static Rule RuleFor(string key) => Read().Profiles.TryGetValue(key, out var rule) ? rule : new(null, [], []);

    // ---------- asking ----------

    /// <summary>"default", "ask" or a profile id. A profile that no longer exists means "default".</summary>
    internal static string Startup => Read().Startup;
    internal static bool HasPin(string key) => key == Manage ? Read().Manage is not null : RuleFor(key).Pin is not null;
    internal static string[] OffFor(string key) => RuleFor(key).Off;
    internal static string[] SitesFor(string key) => RuleFor(key).Sites;
    internal static bool IsOff(string limit) => RuleFor(KeyFor(ProfilePaths.CurrentId)).Off.Contains(limit);

    /// <summary>True when the limit is on; also tells the person, so callers only have to stop.</summary>
    internal static bool Refuses(string limit)
    {
        if (!IsOff(limit)) return false;
        Refused?.Invoke(limit switch
        {
            "private" => "Private browsing is off in this profile.", "downloads" => "Downloads are off in this profile.",
            "extensions" => "Extensions can't be added or changed in this profile.", "hunting" => "AI Hunting is off in this profile.",
            "shield" => "Shield can't be turned off in this profile.", _ => "Browsing data can't be cleared in this profile."
        });
        return true;
    }

    internal static bool Blocks(string? address)
    {
        var sites = RuleFor(KeyFor(ProfilePaths.CurrentId)).Sites;
        if (sites.Length == 0 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return sites.Any(site => host == site || host.EndsWith("." + site, StringComparison.Ordinal));
    }

    internal static void SayBlocked(string address) => Refused?.Invoke((Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.IdnHost : "This site") + " is blocked in this profile.");

    /// <summary>Null when the PIN is right, otherwise what to tell the person. Five wrong ones wait 30 seconds.</summary>
    internal static string? Check(string key, string code)
    {
        Pin? pin = key == Manage ? Read().Manage : RuleFor(key).Pin;
        if (pin is null) return null;
        var left = pin.RetryAfter - DateTimeOffset.UtcNow;
        if (left > TimeSpan.Zero) return "Too many wrong PINs. Try again in " + Math.Ceiling(Math.Min(left.TotalSeconds, 30)) + " seconds.";
        var tried = Derive(code, pin.Salt); bool right;
        try { right = CryptographicOperations.FixedTimeEquals(tried, pin.Hash); } finally { CryptographicOperations.ZeroMemory(tried); }
        var failures = right ? 0 : pin.Failures + 1;
        if (!right || pin.Failures != 0)
        {
            var next = pin with { Failures = failures >= 5 ? 0 : failures, RetryAfter = failures >= 5 ? DateTimeOffset.UtcNow.AddSeconds(30) : default };
            try { Put(key, next); } catch (IOException) when (right) { }
        }
        return right ? null : failures >= 5 ? "Too many wrong PINs. Try again in 30 seconds." : "That PIN is wrong.";
    }

    internal static bool IsValidPin(string code) => code.Length is >= 4 and <= 8 && code.All(char.IsAsciiDigit);

    // ---------- changing ----------

    internal static void SetPin(string key, string code)
    {
        if (!IsValidPin(code)) throw new ArgumentException("A PIN is 4 to 8 digits.");
        var salt = RandomNumberGenerator.GetBytes(16);
        Put(key, new Pin(salt, Derive(code, salt), 0, default));
        if (key == Manage) return;
        // The launch picture would show the last page before the PIN is asked.
        try { File.Delete(StartupSnapshot.PathFor(key == Default ? null : key)); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void RemovePin(string key) => Put(key, null);

    internal static void SetLimit(string key, string limit, bool off)
    {
        if (!Limits.Contains(limit)) throw new ArgumentException("Unknown limit.");
        Change(key, rule => rule with { Off = off ? [.. rule.Off.Append(limit).Distinct()] : [.. rule.Off.Where(item => item != limit)] });
    }

    internal static void SetSites(string key, string text)
    {
        var sites = new List<string>();
        foreach (var line in text.Split(['\n', '\r', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var site = TrackerProtection.GetSiteKey(line.Contains("://", StringComparison.Ordinal) ? line : "https://" + line) ?? throw new ArgumentException("\"" + (line.Length > 60 ? line[..60] : line) + "\" is not a website.");
            if (site.StartsWith("www.", StringComparison.Ordinal)) site = site[4..];
            if (!site.Contains('.')) throw new ArgumentException("\"" + site + "\" is not a website.");
            if (!sites.Contains(site)) sites.Add(site);
        }
        if (sites.Count > MaximumSites) throw new ArgumentException("A profile can block up to " + MaximumSites + " websites.");
        Change(key, rule => rule with { Sites = [.. sites] });
    }

    internal static void SetStartup(string choice)
    {
        if (choice is not (Default or Ask) && !ProfileCatalog.Read().Any(profile => profile.Id == choice)) throw new ArgumentException("That profile no longer exists.");
        Update(saved => saved with { Startup = choice });
    }

    internal static void Forget(string key) => Update(saved =>
    {
        var profiles = new Dictionary<string, Rule>(saved.Profiles, StringComparer.Ordinal); profiles.Remove(key);
        return saved with { Profiles = profiles, Startup = saved.Startup == key ? Default : saved.Startup };
    });

    private static void Put(string key, Pin? pin)
    {
        if (key == Manage) Update(saved => saved with { Manage = pin });
        else Change(key, rule => rule with { Pin = pin });
    }

    private static void Change(string key, Func<Rule, Rule> change)
    {
        if (key != Default && (!Guid.TryParseExact(key, "N", out var id) || id == Guid.Empty)) throw new ArgumentException("Unknown profile.");
        Update(saved => saved with { Profiles = new Dictionary<string, Rule>(saved.Profiles, StringComparer.Ordinal) { [key] = change(saved.Profiles.TryGetValue(key, out var rule) ? rule : new(null, [], [])) } });
    }

    private static byte[] Derive(string code, byte[] salt)
    {
        var bytes = Encoding.UTF8.GetBytes(code);
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, Iterations, HashAlgorithmName.SHA256, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    // ---------- the file ----------

    private static Saved Read()
    {
        lock (gate)
        {
            // Other profiles are other processes: look at the file again at most once a second.
            var now = Environment.TickCount64;
            if (looked != long.MinValue && now - looked < 1000) return known;
            looked = now;
            try
            {
                var info = new FileInfo(FilePath);
                var mark = info.Exists ? info.LastWriteTimeUtc.Ticks ^ info.Length : 0;
                if (mark == stamp) return known;
                known = info.Exists ? Open() : Empty; stamp = mark;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
            { if (stamp == -1) { stamp = -2; if (ProfilePaths.IsConfigured) CrashLog.Write("Profile rules could not be read", error); } }
            return known;
        }
    }

    private static Saved Open()
    {
        ProfilePaths.AssertNoLinks(FilePath);
        if (new FileInfo(FilePath).Length > 262144) throw new InvalidDataException("The profile rules are too large.");
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
        var saved = JsonSerializer.Deserialize<Saved>(plain);
        if (saved is not { SchemaVersion: 1, Profiles: not null, Startup: not null }) throw new InvalidDataException("The profile rules are unreadable.");
        var profiles = saved.Profiles.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value with { Off = [.. (pair.Value.Off ?? []).Where(Limits.Contains)], Sites = pair.Value.Sites ?? [] }, StringComparer.Ordinal);
        return saved with { Profiles = profiles };
    }

    private static void Update(Func<Saved, Saved> change)
    {
        lock (gate)
        {
            ProfilePaths.AssertNoLinks(FilePath);
            Directory.CreateDirectory(ProfilePaths.CorionDirectory);
            var timer = Stopwatch.StartNew(); FileStream held;
            while (true)
            {
                try { held = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); break; }
                catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(3)) { Thread.Sleep(40); }
            }
            using (held)
            {
                var next = change(File.Exists(FilePath) ? Open() : Empty);
                var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next), Entropy, DataProtectionScope.CurrentUser));
                    File.Move(temporary, FilePath, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                known = next; var info = new FileInfo(FilePath); stamp = info.LastWriteTimeUtc.Ticks ^ info.Length; looked = Environment.TickCount64;
            }
        }
    }
}
