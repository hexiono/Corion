using System.Diagnostics;
using System.IO;

namespace Corion.Shell;

/// <summary>
/// Opt-in startup timing for finding slow steps: set CORION_STARTUP_TRACE=1 and each mark is appended to
/// %TEMP%\corion-startup-trace.txt as milliseconds since the process started. Off by default and costs nothing then.
/// </summary>
internal static class StartupTrace
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("CORION_STARTUP_TRACE") == "1";
    private static readonly DateTime ProcessStart = Enabled ? Process.GetCurrentProcess().StartTime : default;
    private static readonly object Gate = new();

    internal static void Mark(string step)
    {
        if (!Enabled) return;
        try
        {
            var ms = (DateTime.Now - ProcessStart).TotalMilliseconds;
            lock (Gate) File.AppendAllText(Path.Combine(Path.GetTempPath(), "corion-startup-trace.txt"), $"{Environment.ProcessId}\t{ms:0}\t{step}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
