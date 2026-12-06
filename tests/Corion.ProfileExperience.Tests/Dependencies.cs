namespace Corion.Shell;
internal sealed record BrowserProfile(string? Id, string Name);
internal static class ProfileCatalog { internal static IReadOnlyList<BrowserProfile> Read() => []; }
internal static class CrashLog { internal static void Write(string name, Exception? error = null, string? details = null) { } }
