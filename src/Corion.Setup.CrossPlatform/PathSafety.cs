namespace Corion.Setup.CrossPlatform;

/// <summary>Path safety rules shared by the setup engine and its self-test.</summary>
internal static class PathSafety
{
    public static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>Same rule as Corion.Shell/ProfilePaths.AssertNoLinks: no reparse points in the path.</summary>
    public static void AssertNoLinks(string path)
    {
        for (string? cursor = Path.GetFullPath(path); cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            try
            {
                if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Corion cannot use a linked path: " + cursor);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    public static bool IsUnder(string path, string directory) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, PathComparison);

    public static bool IsSameOrUnder(string path, string directory) =>
        string.Equals(path, Path.TrimEndingDirectorySeparator(directory), PathComparison) || IsUnder(path, directory);

    public static string TrimEndSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
