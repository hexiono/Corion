using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Corion.Shell;

internal readonly record struct PerformanceProcessIdentity(int ProcessId, long StartedUtcTicks);
internal sealed record PerformanceProcessProbe(PerformanceProcessIdentity Identity, int ParentProcessId,
    string ExecutableName, string ExecutablePath, long CpuTicks, long WorkingSetBytes, long PrivateBytes);
internal sealed record PerformanceProcessRow(PerformanceProcessIdentity Identity, string Label, double? CpuPercent,
    long? WorkingSetBytes, long? PrivateBytes, bool Available = true)
{
    public int ProcessId => Identity.ProcessId;
    public string ProcessLabel => Label;
    public string CpuText => !Available ? "Unavailable" : CpuPercent is { } cpu ? cpu.ToString("F1", CultureInfo.CurrentCulture) + " %" : "Sampling";
    public string WorkingSetText => FormatBytes(WorkingSetBytes);
    public string PrivateBytesText => FormatBytes(PrivateBytes);
    internal static string FormatBytes(long? bytes) => bytes is { } value ? (value / (1024d * 1024)).ToString("F1", CultureInfo.InvariantCulture) + " MiB" : "Unavailable";
}
internal sealed record PerformanceSnapshot(IReadOnlyList<PerformanceProcessRow> Processes, long SampledTimestamp,
    long? TotalPrivateBytes, bool Partial)
{
    internal double? TotalCpuPercent => !Partial && Processes.Count != 0 && Processes.All(p => p.CpuPercent.HasValue)
        ? Math.Clamp(Processes.Sum(p => p.CpuPercent!.Value), 0, 100) : null;
}

/// <summary>Read-only, memory-only measurements for this shell's owned CEF tree.</summary>
internal sealed class PerformanceSampler
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly PerformanceProcessIdentity rootIdentity;
    private readonly string chromiumExecutable;
    private readonly int logicalProcessors = Math.Max(1, Environment.ProcessorCount);
    private readonly Dictionary<PerformanceProcessIdentity, (long CpuTicks, long Timestamp)> previous = [];
    private PerformanceSnapshot? lastSnapshot;
    private long lastStartedTimestamp;
    private int generation, historyGeneration;

    internal PerformanceSampler()
    {
        using var root = Process.GetCurrentProcess();
        rootIdentity = new(root.Id, root.StartTime.ToUniversalTime().Ticks);
        var native = Path.Combine(AppContext.BaseDirectory, "CorionHelper.exe");
        chromiumExecutable = Environment.GetEnvironmentVariable("CORION_NATIVE_HELPER") != "0" && File.Exists(native)
            ? native : Path.Combine(AppContext.BaseDirectory, "CefSharp.BrowserSubprocess.exe");
    }

    internal void BeginSession() => Interlocked.Increment(ref generation);

    internal async Task<PerformanceSnapshot?> SampleAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false)) return null;
        try
        {
            var session = Volatile.Read(ref generation);
            var now = Stopwatch.GetTimestamp();
            if (lastSnapshot is not null && now - lastStartedTimestamp < Stopwatch.Frequency)
                return session == historyGeneration ? lastSnapshot : null;
            lastStartedTimestamp = now;
            return await Task.Run(() => Sample(session, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private PerformanceSnapshot Sample(int session, CancellationToken cancellationToken)
    {
        var probes = new List<PerformanceProcessProbe>();
        var partial = false;
        Dictionary<int, ProcessEntry> entries;
        try { entries = ReadProcessEntries(cancellationToken); }
        catch (Win32Exception) { entries = []; partial = true; }
        if (!entries.ContainsKey(rootIdentity.ProcessId)) entries[rootIdentity.ProcessId] = new(rootIdentity.ProcessId, 0, "Corion.exe");
        var candidates = new HashSet<int> { rootIdentity.ProcessId };
        // Discover candidate CEF descendants before opening handles. Separate Corion
        // processes and arbitrary child applications do not enter this scope.
        bool added;
        do
        {
            added = false;
            foreach (var entry in entries.Values)
                if (candidates.Contains(entry.ParentProcessId) && IsChromiumName(entry.ExecutableName) && candidates.Add(entry.ProcessId)) added = true;
        } while (added);
        foreach (var id in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(id);
                var identity = new PerformanceProcessIdentity(id, process.StartTime.ToUniversalTime().Ticks);
                process.Refresh();
                var path = id == rootIdentity.ProcessId ? Environment.ProcessPath ?? string.Empty : process.MainModule?.FileName ?? string.Empty;
                var entry = entries[id];
                probes.Add(new(identity, entry.ParentProcessId, Path.GetFileNameWithoutExtension(entry.ExecutableName), path,
                    process.TotalProcessorTime.Ticks, process.WorkingSet64, process.PrivateMemorySize64));
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
            { partial = true; }
        }
        // A PID can be replaced between the ancestry snapshot and opening its
        // handle. Confirm the parent relation again before attributing resources.
        try
        {
            var currentEntries = ReadProcessEntries(cancellationToken);
            probes.RemoveAll(probe => probe.Identity != rootIdentity &&
                (!currentEntries.TryGetValue(probe.Identity.ProcessId, out var current) || current.ParentProcessId != probe.ParentProcessId));
        }
        catch (Win32Exception) { probes.RemoveAll(probe => probe.Identity != rootIdentity); partial = true; }
        var owned = SelectOwnedProcesses(rootIdentity, probes, chromiumExecutable);
        var timestamp = Stopwatch.GetTimestamp();
        if (session != historyGeneration) previous.Clear();
        var rows = new List<PerformanceProcessRow>();
        var next = new Dictionary<PerformanceProcessIdentity, (long CpuTicks, long Timestamp)>();
        foreach (var probe in owned)
        {
            double? cpu = null;
            if (previous.TryGetValue(probe.Identity, out var old))
                cpu = CalculateCpuPercent(old.CpuTicks, probe.CpuTicks, (timestamp - old.Timestamp) / (double)Stopwatch.Frequency, logicalProcessors);
            rows.Add(new(probe.Identity, probe.Identity == rootIdentity ? "Browser process" : "Chromium subprocess", cpu,
                probe.WorkingSetBytes, probe.PrivateBytes));
            next[probe.Identity] = (probe.CpuTicks, timestamp);
        }
        if (rows.All(row => row.Identity != rootIdentity))
        {
            rows.Insert(0, new(rootIdentity, "Browser process", null, null, null, Available: false));
            partial = true;
        }
        cancellationToken.ThrowIfCancellationRequested();
        previous.Clear(); foreach (var item in next) previous.Add(item.Key, item.Value);
        historyGeneration = session;
        long? privateTotal = !partial && rows.All(row => row.PrivateBytes.HasValue) ? rows.Sum(row => row.PrivateBytes!.Value) : null;
        return lastSnapshot = new(rows, timestamp, privateTotal, partial);
    }

    internal static double? CalculateCpuPercent(long previousCpuTicks, long currentCpuTicks, double elapsedSeconds, int logicalProcessors)
    {
        if (currentCpuTicks < previousCpuTicks || previousCpuTicks < 0 || elapsedSeconds <= 0 || !double.IsFinite(elapsedSeconds) || logicalProcessors <= 0) return null;
        return Math.Clamp((currentCpuTicks - previousCpuTicks) / (double)TimeSpan.TicksPerSecond / elapsedSeconds / logicalProcessors * 100, 0, 100);
    }

    internal static IReadOnlyList<PerformanceProcessProbe> SelectOwnedProcesses(PerformanceProcessIdentity root,
        IEnumerable<PerformanceProcessProbe> processes, string chromiumPath)
    {
        var byId = processes.GroupBy(probe => probe.Identity.ProcessId).ToDictionary(group => group.Key, group => group.First());
        if (!byId.TryGetValue(root.ProcessId, out var rootProbe) || rootProbe.Identity != root) return [];
        var owned = new Dictionary<int, PerformanceProcessProbe> { [root.ProcessId] = rootProbe };
        bool added;
        do
        {
            added = false;
            foreach (var probe in byId.Values)
            {
                if (owned.ContainsKey(probe.Identity.ProcessId) || !IsChromiumName(probe.ExecutableName) ||
                    !string.Equals(probe.ExecutablePath, chromiumPath, StringComparison.OrdinalIgnoreCase) ||
                    !owned.TryGetValue(probe.ParentProcessId, out var parent) || probe.Identity.StartedUtcTicks < parent.Identity.StartedUtcTicks) continue;
                owned.Add(probe.Identity.ProcessId, probe); added = true;
            }
        } while (added);
        return owned.Values.OrderBy(probe => probe.Identity == root ? 0 : 1).ThenBy(probe => probe.Identity.ProcessId).ToArray();
    }

    // Names come with or without ".exe" ("CefSharp.BrowserSubprocess" has a dot of its own, so
    // GetFileNameWithoutExtension would cut it to "CefSharp"): strip only a real ".exe".
    private static bool IsChromiumName(string name)
    {
        var file = Path.GetFileName(name);
        var stem = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        return string.Equals(stem, "CefSharp.BrowserSubprocess", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(stem, "CorionHelper", StringComparison.OrdinalIgnoreCase);
    }
    private sealed record ProcessEntry(int ProcessId, int ParentProcessId, string ExecutableName);
    private static Dictionary<int, ProcessEntry> ReadProcessEntries(CancellationToken cancellationToken)
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>(), ExeFile = string.Empty };
        var results = new Dictionary<int, ProcessEntry>();
        if (!Process32First(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.ProcessId <= int.MaxValue && entry.ParentProcessId <= int.MaxValue)
                results[(int)entry.ProcessId] = new((int)entry.ProcessId, (int)entry.ParentProcessId, entry.ExeFile);
        } while (Process32Next(snapshot, ref entry));
        return results;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClass;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry32 entry);
}
