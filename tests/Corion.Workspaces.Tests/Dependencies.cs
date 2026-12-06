namespace Corion.Shell;

// Profile catalog discovery/log output are isolated; real profile link checks,
// workspace persistence and the shared safe URL validator are source-linked.
internal sealed record BrowserProfile(string? Id, string Name);
internal static class ProfileCatalog { internal static IReadOnlyList<BrowserProfile> Read() => []; }
internal static class CrashLog { internal static void Write(string name, Exception error) { } }
