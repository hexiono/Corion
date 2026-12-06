using System.Diagnostics;
using System.IO;

namespace Corion.Shell;

/// <summary>Opt-in timing of Shield's held document requests: CORION_SHIELD_TRACE=1 → %TEMP%\corion-shield-trace.txt.</summary>
internal static class ShieldTrace
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("CORION_SHIELD_TRACE") == "1";
    private static readonly object Gate = new();

    internal static void Step(string url, string step, Stopwatch clock)
    {
        if (!Enabled) return;
        try
        {
            var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?";
            lock (Gate) File.AppendAllText(Path.Combine(Path.GetTempPath(), "corion-shield-trace.txt"),
                $"{DateTime.Now:HH:mm:ss.fff}\t{host}\t{clock.ElapsedMilliseconds}\t{step}{Environment.NewLine}");
        }
        catch (IOException) { }
    }
}
