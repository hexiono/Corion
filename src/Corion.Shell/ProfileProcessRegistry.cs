using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>Lets the legacy different-build advisory recognize named profile processes.</summary>
internal sealed class ProfileProcessRegistry : IDisposable
{
    private sealed record Registration(string ProfileId, long StartedUtcTicks);
    private readonly string path;

    internal ProfileProcessRegistry()
    {
        using var process = Process.GetCurrentProcess();
        path = PathFor(process.Id);
        ProfilePaths.AssertNoLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new Registration(ProfilePaths.CurrentId!, process.StartTime.ToUniversalTime().Ticks)));
    }

    internal static bool IsNamedProfile(Process process)
    {
        try
        {
            var marker = PathFor(process.Id);
            ProfilePaths.AssertNoLinks(marker);
            if (!File.Exists(marker) || new FileInfo(marker).Length > 1024) return false;
            var registration = JsonSerializer.Deserialize<Registration>(File.ReadAllText(marker));
            // PID reuse must never turn an old marker into a different process's identity.
            return registration is not null && Guid.TryParseExact(registration.ProfileId, "N", out var id) &&
                id != Guid.Empty && registration.StartedUtcTicks == process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { return false; }
    }

    private static string PathFor(int pid) => Path.Combine(ProfilePaths.CorionDirectory, "Profiles", "Running", pid + ".json");

    public void Dispose()
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CrashLog.Write("Profile process marker cleanup failed", error); }
    }
}
