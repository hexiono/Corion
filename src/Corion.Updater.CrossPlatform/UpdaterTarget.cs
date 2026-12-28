using System.Globalization;
using System.Text.Json;

namespace Corion.Updater.CrossPlatform;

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

    public string CorionExe => Path.Combine(InstallDirectory, OperatingSystem.IsWindows() ? "Corion.exe" : "Corion");

    public static string Display(Version version) =>
        version.Major + "." + version.Minor.ToString(version.Major >= 3 && version.Minor == 0 ? "D1" : "D2", CultureInfo.InvariantCulture) +
        (version.Build > 0 ? "." + version.Build : "");

    public static UpdaterTarget Detect(string installDirectory, UpdaterArguments args)
    {
        var dir = PathSafety.TrimEndSeparators(Path.GetFullPath(installDirectory));
        var (appId, storedVersion) = ReadInstallState(dir);
        if (appId is not ("Corion" or "CorionEarly"))
            throw new InvalidDataException("This folder holds an unknown Corion install (" + appId + ").");
        // Updates only go to the managed per-user folder setup made.
        var expected = Path.Combine(LocalApplicationData, "Programs", appId);
        if (!string.Equals(dir, expected, PathComparison))
            throw new InvalidDataException("Corion Updater only updates the standard install in " + expected + ".");
        if (storedVersion is null)
            throw new InvalidDataException("The installed " + AppNameFor(appId) + " version could not be determined. Reinstall it with its setup.");
        var current = Normalize(storedVersion)!;
        var updates = Path.Combine(LocalApplicationData, appId + "Updates");
        var channel = appId == "CorionEarly" ? "early" : ReadChannel(updates);
        return new UpdaterTarget
        {
            InstallDirectory = dir,
            AppId = appId,
            AppName = AppNameFor(appId),
            Current = current,
            Channel = channel,
            UpdatesDirectory = updates,
            Feed = new Uri("https://corion.space/updates/" + channel + ".json"),
        };
    }

    private static string AppNameFor(string appId) => appId == "CorionEarly" ? "Corion Early" : "Corion";

    /// <summary>Reads AppId and Version from install-state.ini (the layout the NSIS setup writes).</summary>
    internal static (string AppId, Version? Version) ReadInstallState(string dir)
    {
        var path = Path.Combine(dir, "install-state.ini");
        if (!File.Exists(path))
            throw new InvalidDataException("Corion Updater only works next to an installed Corion. Install Corion with its setup first.");
        string? appId = null;
        Version? version = null;
        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("AppId=", StringComparison.Ordinal)) appId = trimmed[6..].Trim();
            else if (trimmed.StartsWith("Version=", StringComparison.Ordinal)) Version.TryParse(trimmed[8..].Trim(), out version);
        }
        if (string.IsNullOrEmpty(appId))
            throw new InvalidDataException("The Corion install state is incomplete.");
        return (appId, version);
    }

    internal static bool IsManagedLocation(string dir, string appId, string localAppData) =>
        string.Equals(PathSafety.TrimEndSeparators(Path.GetFullPath(dir)),
            Path.Combine(localAppData, "Programs", appId), PathComparison);

    internal static string ReadChannel(string updatesDirectory)
    {
        try
        {
            var path = Path.Combine(updatesDirectory, "preferences.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return "stable";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("Channel", out var c) && c.GetString() == "preview" ? "preview" : "stable";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return "stable"; }
    }

    /// <summary>Normalises to three components, like the Windows updater does for FileVersionInfo.</summary>
    internal static Version? Normalize(Version? version) =>
        version is null ? null : new Version(version.Major, version.Minor, Math.Max(0, version.Build));

    internal static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal static string LocalApplicationData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}

/// <summary>Small path helpers shared by the updater (no links, consistent trimming).</summary>
internal static class PathSafety
{
    public static string TrimEndSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
