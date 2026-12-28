namespace Corion.Setup.CrossPlatform;

/// <summary>
/// Shortcut files for the platforms this port supports. Linux gets .desktop entries in the
/// applications menu and on the desktop. Windows .lnk creation needs COM, which this port
/// does not use; on Windows the NSIS setup (packaging/) remains the shortcut creator.
/// </summary>
internal static class ShortcutService
{
    public static IReadOnlyList<(string Path, string Content)> Paths(
        string appName, string installDir, bool desktop, bool startMenu,
        string? applicationsDir = null, string? desktopDir = null)
    {
        var result = new List<(string Path, string Content)>();
        if (OperatingSystem.IsWindows()) return result;
        var content = BuildDesktopFile(appName, installDir);
        if (startMenu)
        {
            var apps = applicationsDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications");
            result.Add((Path.Combine(apps, appName + ".desktop"), content));
        }
        if (desktop)
        {
            var desk = desktopDir ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desk)) result.Add((Path.Combine(desk, appName + ".desktop"), content));
        }
        return result;
    }

    internal static string BuildDesktopFile(string appName, string installDir)
    {
        var exec = Path.Combine(installDir, "Corion");
        if (exec.Contains(' ')) exec = "\"" + exec + "\"";
        var icon = Path.Combine(installDir, "assets", "corion-mark.png");
        var iconLine = File.Exists(icon) ? "Icon=" + icon + "\n" : "";
        return "[Desktop Entry]\n" +
            "Type=Application\n" +
            "Name=" + appName + "\n" +
            "Exec=" + exec + "\n" +
            iconLine +
            "Terminal=false\n" +
            "Categories=Network;WebBrowser;\n";
    }
}
