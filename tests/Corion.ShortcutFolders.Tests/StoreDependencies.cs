using System.IO;
using System.Text.RegularExpressions;
namespace Corion.Shell;
// The real store reads/writes real files in a disposable test profile. Only
// application profile selection and the external media catalog are isolated.
internal static class ProfilePaths
{
    internal static string DirectoryName { get; set; } = "";
    internal static string FilePath(params string[] names) => Path.Combine(new[]{DirectoryName}.Concat(names).ToArray());
    internal static void AssertNoLinks(string path) { }
}
internal static class ShortcutMediaStore
{
    internal static bool ValidAssetId(string? id) => id is not null && Regex.IsMatch(id, "^[a-f0-9]{64}$");
}
