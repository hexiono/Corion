using System.Diagnostics;
using System.IO;
using System.Runtime;

namespace Corion.Shell;

/// <summary>
/// Benchmarks only: CORION_MEMORY_TRACE=1 writes the main process's .NET heap numbers at 10, 30 and 60 s
/// to %TEMP%\corion-memory-trace.txt, so the main process's owned memory can be split into .NET and native.
/// </summary>
internal static class MemoryTrace
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("CORION_MEMORY_TRACE") == "1";

    internal static void Schedule()
    {
        if (!Enabled) return;
        foreach (var seconds in new[] { 10, 30, 60 })
            _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => Write(seconds), TaskScheduler.Default);
    }

    private static void Write(int seconds)
    {
        try
        {
            var info = GC.GetGCMemoryInfo(GCKind.Any);
            using var self = Process.GetCurrentProcess();
            var line = $"{Environment.ProcessId}\t{seconds}s\towned={self.PrivateMemorySize64 >> 20}MB\tgcHeap={info.HeapSizeBytes >> 20}MB" +
                $"\tgcCommitted={info.TotalCommittedBytes >> 20}MB\tgcFragmented={info.FragmentedBytes >> 20}MB" +
                $"\tloh={info.GenerationInfo[3].SizeAfterBytes >> 20}MB\tgen2={info.GenerationInfo[2].SizeAfterBytes >> 20}MB" +
                $"\tthreads={self.Threads.Count}\tjitted={System.Runtime.JitInfo.GetCompiledMethodCount()}" +
                $"\tjitBytes={System.Runtime.JitInfo.GetCompiledILBytes() >> 10}KB\tlatency={GCSettings.LatencyMode}";
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "corion-memory-trace.txt"), line + Environment.NewLine);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }
}
