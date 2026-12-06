using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record BrowserProfile(string? Id, string Name);

/// <summary>Only profile names/IDs are shared; browser data is never copied between roots.</summary>
internal static class ProfileCatalog
{
    private static string CatalogPath => Path.Combine(ProfilePaths.CorionDirectory, "profiles.json");
    private const int MaximumProfiles = 32;

    internal static IReadOnlyList<BrowserProfile> Read()
    {
        ProfilePaths.AssertNoLinks(CatalogPath);
        if (!File.Exists(CatalogPath)) return [new(null, "Default")];
        if (new FileInfo(CatalogPath).Length > 65536) throw new InvalidDataException("The profile catalog is too large.");
        var stored = JsonSerializer.Deserialize<List<BrowserProfile?>>(File.ReadAllText(CatalogPath))
            ?? throw new InvalidDataException("The profile catalog could not be read.");
        return [new(null, "Default"), .. Repair(stored)];
    }

    /// <summary>
    /// One bad entry must never stop Corion from starting. Entries with a broken
    /// ID are skipped, repeated IDs keep the first entry, and a repeated or
    /// reserved name gets a number ("Work (2)"). The next catalog write saves the repair.
    /// </summary>
    internal static List<BrowserProfile> Repair(IEnumerable<BrowserProfile?> stored)
    {
        var result = new List<BrowserProfile>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Default" };
        var repaired = false;
        foreach (var profile in stored)
        {
            if (result.Count >= MaximumProfiles) { repaired = true; break; }
            if (profile?.Id is null || !Guid.TryParseExact(profile.Id, "N", out var id) || id == Guid.Empty ||
                !ids.Add(id.ToString("N"))) { repaired = true; continue; }
            var name = profile.Name?.Trim() is { Length: > 0 } trimmed && !trimmed.Any(char.IsControl)
                ? (trimmed.Length > 40 ? trimmed[..40].TrimEnd() : trimmed) : "Profile";
            if (!names.Add(name))
            {
                var number = 2;
                string candidate;
                do
                {
                    var suffix = " (" + number++ + ")";
                    candidate = (name.Length + suffix.Length > 40 ? name[..(40 - suffix.Length)].TrimEnd() : name) + suffix;
                } while (!names.Add(candidate));
                name = candidate;
            }
            if (name != profile.Name || profile.Id != id.ToString("N")) repaired = true;
            result.Add(new(id.ToString("N"), name));
        }
        if (repaired) CrashLog.Write("Profile catalog repaired", details: $"{result.Count} profiles kept");
        return result;
    }

    internal static IReadOnlyList<BrowserProfile> EnsureSchoolAndPersonal()
    {
        return Update(profiles =>
        {
            foreach (var name in new[] { "School", "Personal" })
                if (!profiles.Any(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    if (profiles.Count >= MaximumProfiles) break;
                    profiles.Add(new(Guid.NewGuid().ToString("N"), name));
                }
        });
    }

    internal static IReadOnlyList<BrowserProfile> Create(string name) => Update(profiles =>
    {
        name = name.Trim();
        if (!IsValidName(name)) throw new ArgumentException("Enter a profile name between 1 and 40 characters.");
        if (profiles.Count >= MaximumProfiles) throw new InvalidOperationException("Corion supports up to 32 named profiles.");
        if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) || profiles.Any(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A profile with that name already exists.");
        profiles.Add(new(Guid.NewGuid().ToString("N"), name));
    });

    internal static IReadOnlyList<BrowserProfile> Rename(string? id, string name) => Update(profiles =>
    {
        name = name.Trim();
        if (id is null) throw new InvalidOperationException("The Default profile keeps its name.");
        if (!IsValidName(name)) throw new ArgumentException("Enter a profile name between 1 and 40 characters.");
        var at = profiles.FindIndex(profile => profile.Id == id);
        if (at < 0) throw new ArgumentException("This profile no longer exists.");
        if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) || profiles.Any(profile => profile.Id != id && profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A profile with that name already exists.");
        profiles[at] = profiles[at] with { Name = name };
        ProfilePaths.Renamed(id, name);
    });

    internal static IReadOnlyList<BrowserProfile> Remove(string id) => Update(profiles =>
    {
        if (profiles.RemoveAll(profile => profile.Id == id) == 0) throw new ArgumentException("This profile no longer exists.");
    });

    private static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 40 &&
        name == name.Trim() && !name.Any(char.IsControl);

    private static IReadOnlyList<BrowserProfile> Update(Action<List<BrowserProfile>> change)
    {
        ProfilePaths.AssertNoLinks(CatalogPath);
        ProfilePaths.AssertNoLinks(CatalogPath + ".lock");
        Directory.CreateDirectory(ProfilePaths.CorionDirectory);
        // A shared exclusive file lock serializes catalog changes across profile processes.
        var timer = Stopwatch.StartNew();
        FileStream catalogLock;
        while (true)
        {
            try { catalogLock = new FileStream(CatalogPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); break; }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(3)) { Thread.Sleep(40); }
        }
        using (catalogLock)
        {
            var profiles = Read().Where(profile => profile.Id is not null).ToList();
            change(profiles);
            var temporary = CatalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, profiles);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, CatalogPath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return [new(null, "Default"), .. profiles];
        }
    }

    internal static void Launch(BrowserProfile profile, bool activateExisting = false)
    {
        if (profile.Id is not null && !Read().Any(entry => entry.Id == profile.Id))
            throw new InvalidOperationException("This profile is no longer registered.");
        var executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Corion.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        // Always named: without it the "opens on start-up" choice could send this launch to another profile.
        start.ArgumentList.Add("--corion-profile=" + (profile.Id ?? "default"));
        if (activateExisting) start.ArgumentList.Add("--corion-task=activate-profile");
        // A cold launch may restore this profile's session. A relaunch is routed
        // by CEF to a new window in the existing owner of the same cache root.
        using var launched = Process.Start(start) ?? throw new InvalidOperationException("Corion could not open this profile.");
    }
}
