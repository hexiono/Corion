using System.IO;
using System.Reflection;

namespace Corion.Shell;

/// <summary>
/// Which Corion this build is. A normal build is "Corion". A tester build such as
/// "Early" (tools/build-installer.ps1 -Edition Early) is a separate app: its own install
/// folder, profile folder, taskbar identity, Windows registration and update feed, so it
/// can sit next to an installed Corion 4.x without touching it.
/// </summary>
internal static class AppEdition
{
    /// <summary>"" for normal Corion, otherwise a single word such as "Early".</summary>
    internal static string Name { get; } = Read("CorionEdition");
    internal static bool IsSeparate => Name.Length > 0;
    /// <summary>"Corion" or "Corion Early": window titles, Windows lists, shortcuts.</summary>
    internal static string DisplayName => IsSeparate ? "Corion " + Label : "Corion";
    /// <summary>Shown name of the edition; "Beta" for 5.0 Beta, which installs over Corion Early (Name stays "Early").</summary>
    internal static string Label { get; } = Read("CorionEditionLabel") is { Length: > 0 } label ? label : Name;
    /// <summary>"Corion" or "CorionEarly": install, data and setup folder names, registry keys.</summary>
    internal static string Id => "Corion" + Name;
    internal static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id);
    internal static string InstallDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Id);
    internal static string UpdatesDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Id + "Updates");
    internal static string TaskbarAppId => "CoritexStudio." + Id;

    private static string Read(string key)
    {
        var value = typeof(AppEdition).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value ?? "";
        // One plain word only; anything else falls back to normal Corion.
        return value.Length is > 0 and <= 16 && value.All(char.IsAsciiLetter) ? value : "";
    }
}
