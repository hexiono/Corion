using System.Globalization;
using System.Reflection;

namespace Corion.Shell;

internal static class ReleaseInfo
{
    private static readonly Assembly Assembly = typeof(App).Assembly;
    private static readonly Version Version = Assembly.GetName().Version ?? new Version(0, 72);
    internal static string Number => Version.Major.ToString(CultureInfo.InvariantCulture) + "." +
        Version.Minor.ToString(Version.Major >= 3 && Version.Minor == 0 ? "D1" : "D2", CultureInfo.InvariantCulture);
    internal static string Name => Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "ReleaseName")?.Value ?? "Toolbar Cleanup";
    /// <summary>"5.0-alpha" for test stages, the plain number otherwise.</summary>
    internal static string Short => Name is "alpha" or "beta" ? Number + "-" + Name : Number;
    internal static string DisplayVersion => Name is "alpha" or "beta" ? Short : Number + " - " + Name;
}
