using System.IO;

namespace Corion.Shell;

/// <summary>One immutable profile selection per process, established before CEF or stores exist.</summary>
internal static class ProfilePaths
{
    internal static string CorionDirectory { get; } = AppEdition.DataDirectory;
    internal static string? CurrentId { get; private set; }
    internal static string DataDirectory { get; private set; } = Path.Combine(CorionDirectory, "Shell");
    internal static string CurrentDisplayName { get; private set; } = "Default";
    internal static bool IsDefault => CurrentId is null;
    internal static bool IsConfigured { get; private set; }
    internal static string CefRoot => FilePath("CEF");
    internal static string LaunchArgument => CurrentId is null ? string.Empty : "--corion-profile=" + CurrentId;

    internal static void Configure(IEnumerable<string> arguments)
    {
        if (IsConfigured) throw new InvalidOperationException("The browser profile is already selected.");
        var switches = arguments.Where(argument => argument.StartsWith("--corion-profile", StringComparison.Ordinal)).ToArray();
        string? id = null;
        if (switches is ["--corion-profile=default"]) switches = [];
        if (switches.Length > 0)
        {
            if (switches.Length != 1 || !switches[0].StartsWith("--corion-profile=", StringComparison.Ordinal) ||
                !Guid.TryParseExact(switches[0]["--corion-profile=".Length..], "N", out var profileId) || profileId == Guid.Empty)
                throw new ArgumentException("The Corion profile identifier is invalid.");
            id = profileId.ToString("N");
            var profile = ProfileCatalog.Read().SingleOrDefault(entry => entry.Id == id)
                ?? throw new ArgumentException("This Corion profile is no longer registered. Open Profiles from your default browser.");
            CurrentDisplayName = profile.Name;
        }
        var dataDirectory = DirectoryFor(id);
        AssertNoLinks(dataDirectory);
        // CEF opens its global disk context before TabSessionFactory can apply
        // the normal-context checks. Validate the global root/cache now too.
        AssertNoLinks(Path.Combine(dataDirectory, "CEF", "Default"));
        CurrentId = id;
        DataDirectory = dataDirectory;
        IsConfigured = true;
    }

    internal static string DirectoryFor(string? id)
    {
        if (id is null) return Path.Combine(CorionDirectory, "Shell");
        if (!Guid.TryParseExact(id, "N", out var value) || value == Guid.Empty)
            throw new ArgumentException("Invalid profile identifier.", nameof(id));
        return Path.Combine(CorionDirectory, "Profiles", value.ToString("N"));
    }

    internal static string FilePath(params string[] parts)
    {
        var path = Path.GetFullPath(Path.Combine([DataDirectory, .. parts]));
        if (!string.Equals(path, DataDirectory, StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith(Path.TrimEndingDirectorySeparator(DataDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The profile file is outside its data directory.");
        AssertNoLinks(path);
        return path;
    }

    internal static void AssertNoLinks(string path)
    {
        for (string? cursor = Path.GetFullPath(path); cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Corion profiles cannot use a linked data path: " + cursor);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }
    internal static void Renamed(string id, string name) { if (CurrentId == id) CurrentDisplayName = name; }
    /// <summary>Set while another profile opens on start-up: Default's own tasks must then name it.</summary>
    internal static bool NameDefault { get; set; }
    internal static string WithLaunchArgument(string arguments) => IsDefault ? NameDefault ? (arguments + " --corion-profile=default").TrimStart() : arguments : arguments + " " + LaunchArgument;
    internal static bool Matches(string? profileId) => string.Equals(CurrentId, profileId, StringComparison.Ordinal);
}
