using System.Text.Json;

namespace Corion.Setup.CrossPlatform;

/// <summary>
/// installed-files.json: the payload files this setup owns in the install folder. The
/// appId/files shape matches what packaging/install-checks.ps1 reads, so the Windows
/// ownership checks keep working on files installed by this setup.
/// </summary>
internal sealed record InstalledFiles(int Schema, string AppId, string Version, List<string> Files)
{
    public static InstalledFiles? Read(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) return null;
            return JsonSerializer.Deserialize<InstalledFiles>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this));
}

/// <summary>
/// install-state.ini, written in the same layout the Windows NSIS setup writes
/// ([AppId] section with AppId/Version/DesktopShortcut/StartMenuShortcut), so the existing
/// setup and updater can read installations made by this one.
/// </summary>
internal static class InstallState
{
    public static void Write(string installDir, string appId, string version, bool desktop, bool startMenu)
    {
        var content = "[" + appId + "]\n" +
            "AppId=" + appId + "\n" +
            "Version=" + version + "\n" +
            "DesktopShortcut=" + (desktop ? "1" : "0") + "\n" +
            "StartMenuShortcut=" + (startMenu ? "1" : "0") + "\n";
        File.WriteAllText(Path.Combine(installDir, "install-state.ini"), content);
    }

    public static (string? AppId, string? Version) Read(string installDir)
    {
        var path = Path.Combine(installDir, "install-state.ini");
        if (!File.Exists(path)) return (null, null);
        string? appId = null, version = null;
        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("AppId=", StringComparison.Ordinal)) appId = trimmed[6..].Trim();
            else if (trimmed.StartsWith("Version=", StringComparison.Ordinal)) version = trimmed[8..].Trim();
        }
        return (appId, version);
    }
}
