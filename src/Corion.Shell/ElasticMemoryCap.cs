using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Corion.Shell;

/// <summary>
/// Ultra Optimisation: elastic RAM cap for page processes (measured 26 Nov 2026, Reddit, 3 runs each:
/// page RAM while reading 179 → 75 MB, after scrolling 362 → 75 MB, reading-pace scroll 58 vs 58 fps).
///
/// While the user reads (no input for <see cref="IdleDelay"/>), every idle Chromium page process gets a hard
/// physical-RAM limit. Pages it is not touching move to Windows' compressed memory. The moment there is
/// keyboard or mouse input while Corion is in front, every limit lifts so scrolling stays smooth; when the
/// input stops, the limits close again. A page process that is busy (video, animation) is never limited.
/// Nothing on screen changes; the page's allocations stay, only what sits in RAM shrinks.
///
///   CORION_ELASTIC_CAP=off     disable (A/B benchmarks)
///   CORION_ELASTIC_CAP_MB=n    limit per page process in MB (default 35 since 27 Nov; was 75)
///   27 Nov, Reddit: in use 159 -> 120 MB at 35. Scrolling with the limit held (worse than real use, where any
///   input lifts it): 35 fps none / 34 fps at 35 MB / 7 fps at 25 MB, so 35 is the floor.
///
/// Idle purge (27 Nov 2026): once Corion has been idle a few seconds it also tells Chromium "memory is tight"
/// (DevTools Memory.simulatePressureNotification, critical). Every Chromium process then really frees memory:
/// JavaScript garbage, decoded images and caches it can rebuild. Measured on Reddit: owned 421 -> 318 MB,
/// in use 518 -> 456 MB, still down 28 s later; the page looks and works the same. Unlike the cap this
/// lowers what the processes own, not only what sits in RAM. Not sent while media plays.
///   CORION_IDLE_PURGE=off      disable the idle purge (A/B benchmarks)
/// </summary>
internal sealed class ElasticMemoryCap : IDisposable
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(5);
    // A page process above this share of one core is busy (playing, animating) and stays unlimited.
    private const double BusyCoreFraction = 0.03;
    private const double QuietCoreFraction = 0.003;
    private const ulong QuietCapBytes = 16UL * 1024 * 1024;

    private readonly ulong capBytes;
    private readonly Timer timer;
    private readonly int ownProcessId = Environment.ProcessId;
    private static bool IsHelperName(string name) => string.Equals(name, "CorionHelper.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "CefSharp.BrowserSubprocess.exe", StringComparison.OrdinalIgnoreCase);
    private readonly Dictionary<int, Helper> helpers = [];
    private readonly object gate = new();
    private uint lastInputTick;
    private long lastInputSeen = Stopwatch.GetTimestamp();
    private long lastSweep;
    private TimeSpan nextSweep = TimeSpan.Zero;
    private bool capped, disposed;
    // Idle purge schedule: first purge after PurgeDelays[0] of idle, then the next ones, then every last one.
    // The purge takes ~7 s to show, so the first minute purges more often (pages are still settling then).
    private static readonly TimeSpan[] PurgeDelays = [TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(60)];
    private readonly bool purgeEnabled = !string.Equals(Environment.GetEnvironmentVariable("CORION_IDLE_PURGE"), "off", StringComparison.OrdinalIgnoreCase);
    private int purgesThisIdle;
    private bool trimPending;
    private readonly bool trimEnabled = !string.Equals(Environment.GetEnvironmentVariable("CORION_IDLE_TRIM"), "off", StringComparison.OrdinalIgnoreCase);
    private long lastPurge;
    /// <summary>Set by App: asks the browser to send the memory-pressure signal (runs on the UI thread).</summary>
    internal static Action? PurgeRequested;
    // A page just finished loading: purge 5 s later (if still idle) instead of waiting for the idle schedule.
    // Was 2 s; that purge landed while late images and the biggest paint were still arriving (28 Nov 2026).
    private static readonly TimeSpan PurgeAfterLoad = TimeSpan.FromSeconds(5);
    private static long pageSettledAt;
    internal static void PageSettled()
    {
        Interlocked.Exchange(ref pageLoading, 0);
        Interlocked.Exchange(ref pageSettledAt, Stopwatch.GetTimestamp());
        // A new page may run in a new process: sweep and purge after it settles.
        if (current is { } cap) { cap.nextSweep = TimeSpan.Zero; cap.Schedule(LoadQuiet + TimeSpan.FromMilliseconds(50)); }
    }
    private static readonly bool Trace = Environment.GetEnvironmentVariable("CORION_PURGE_TRACE") == "1";
    // Page loads (28 Nov 2026): the cap, purge and trim are for pages the user is reading, not pages still being built.
    // Capping a loading page to 35 MB made YouTube take 2.9 s to be ready instead of 2.1 s (purge/trim another
    // ~0.25 s; Chrome 1.2 s). While the active tab loads, and for LoadQuiet after it finishes, nothing is limited.
    private static int pageLoading;
    private static long pageLoadingSince;
    private static readonly TimeSpan LoadQuiet = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LoadGiveUp = TimeSpan.FromSeconds(20); // a page that never finishes doesn't keep the cap open forever
    /// <summary>The window is coming back (restore/maximize from the taskbar or caption): lift limits before it draws.</summary>
    internal static void WindowRestoring()
    {
        if (current is not { } cap) return;
        lock (cap.gate) { if (!cap.disposed) cap.MarkInput(Stopwatch.GetTimestamp()); }
        cap.Schedule(IdleDelay);
    }

    internal static void PageLoading()
    {
        Interlocked.Exchange(ref pageLoadingSince, Stopwatch.GetTimestamp());
        Interlocked.Exchange(ref pageLoading, 1);
        current?.Schedule(TimeSpan.FromMilliseconds(20)); // lift the limits now, not at the next idle check
    }
    /// <summary>How long the current page load still keeps limits off; zero when none.</summary>
    private static TimeSpan LoadHold(long now)
    {
        if (Volatile.Read(ref pageLoading) == 1)
        {
            var loadingFor = Stopwatch.GetElapsedTime(Interlocked.Read(ref pageLoadingSince), now);
            if (loadingFor < LoadGiveUp) return LoadGiveUp - loadingFor;
        }
        var settled = Interlocked.Read(ref pageSettledAt);
        if (settled == 0) return TimeSpan.Zero;
        var since = Stopwatch.GetElapsedTime(settled, now);
        return since < LoadQuiet ? LoadQuiet - since : TimeSpan.Zero;
    }

    private sealed class Helper(int processId, IntPtr handle, bool isPage, bool isGpu = false)
    {
        public readonly int ProcessId = processId;
        public readonly IntPtr Handle = handle;
        public readonly bool IsPage = isPage;
        public readonly bool IsGpu = isGpu;
        public long CpuTicks = -1, CpuTimestamp;
        public bool Capped;
        public ulong CapBytes;
    }

    // Event-driven (27 Nov 2026): no fixed tick. The timer is one-shot and set to the next thing that is due
    // (idle start, next purge, next sweep); input and foreground changes come from InputWatch. Before, it woke
    // every 250 ms and scanned all processes every 5 s for as long as Corion ran.
    private long dueAt = long.MaxValue;
    private static ElasticMemoryCap? current;
    private static readonly TimeSpan LongSweep = TimeSpan.FromSeconds(60);
    private long purgeBaselineBytes;

    private ElasticMemoryCap(int capMb)
    {
        capBytes = (ulong)capMb * 1024 * 1024;
        lastInputTick = CurrentLastInputTick();
        timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        current = this;
        InputWatch.Input += InputArrived;
        InputWatch.ForegroundChanged += ForegroundChanged;
        InputWatch.Start();
        Schedule(IdleDelay);
    }

    /// <summary>Run <see cref="Tick"/> after <paramref name="delay"/> unless it is already due sooner.</summary>
    private void Schedule(TimeSpan delay)
    {
        if (delay < TimeSpan.FromMilliseconds(20)) delay = TimeSpan.FromMilliseconds(20);
        var at = Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);
        lock (timer)
        {
            if (disposed || at >= dueAt) return;
            dueAt = at;
            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void InputArrived()
    {
        lock (gate) { if (!disposed && CorionInFront()) MarkInput(Stopwatch.GetTimestamp()); }
        Schedule(IdleDelay);
    }

    private void ForegroundChanged(IntPtr window)
    {
        // Switching to Corion counts as input aimed at it; switching away just re-plans (stops listening).
        lock (gate) { if (!disposed && CorionInFront()) MarkInput(Stopwatch.GetTimestamp()); }
        Schedule(TimeSpan.FromMilliseconds(50));
    }

    private void MarkInput(long now)
    {
        lastInputSeen = now; purgesThisIdle = 0;
        if (capped) LiftAll();
        if (Trace) CrashLog.Write("Idle purge: input seen");
    }

    internal static ElasticMemoryCap? TryStart()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("CORION_ELASTIC_CAP"), "off", StringComparison.OrdinalIgnoreCase)) return null;
        var mb = int.TryParse(Environment.GetEnvironmentVariable("CORION_ELASTIC_CAP_MB"), out var value) && value is >= 32 and <= 4096 ? value : 35;
        CrashLog.Write("Elastic memory cap on", details: $"{mb} MB per idle page process");
        return new ElasticMemoryCap(mb);
    }

    private void Tick()
    {
        lock (timer) dueAt = long.MaxValue;
        if (!Monitor.TryEnter(gate)) { Schedule(TimeSpan.FromMilliseconds(100)); return; }
        var next = LongSweep;
        try
        {
            if (disposed) return;
            var now = Stopwatch.GetTimestamp();
            var front = CorionInFront();
            var tick = CurrentLastInputTick();
            if (tick != lastInputTick)
            {
                lastInputTick = tick;
                // Only input aimed at Corion opens the limits; typing in another app leaves them closed.
                if (front) MarkInput(now);
            }
            var idleFor = Stopwatch.GetElapsedTime(lastInputSeen, now);
            if (LoadHold(now) is var hold && hold > TimeSpan.Zero)
            {
                // A page is being built: no limits, no purge, no trim until it has settled.
                if (capped) LiftAll();
                InputWatch.ListenForInput(false);
                next = hold + TimeSpan.FromMilliseconds(50);
                return;
            }
            if (idleFor < IdleDelay)
            {
                // Still in use: check again when the idle delay would end (GetLastInputInfo tells if input continued).
                InputWatch.ListenForInput(false);
                next = IdleDelay - idleFor + TimeSpan.FromMilliseconds(50);
                return;
            }
            next = MaybePurge(now);
            var untilSweep = nextSweep - Stopwatch.GetElapsedTime(lastSweep, now);
            if (untilSweep <= TimeSpan.Zero) { Sweep(now); untilSweep = nextSweep; }
            if (untilSweep < next) next = untilSweep;
            // Reading in Corion: be told about the next input instead of asking for it (fallback: poll twice a second).
            if (front)
            {
                InputWatch.ListenForInput(true);
                if (!InputWatch.Usable && next > TimeSpan.FromMilliseconds(500)) next = TimeSpan.FromMilliseconds(500);
            }
            else InputWatch.ListenForInput(false);
        }
        catch (Exception error) { CrashLog.Write("Elastic memory cap tick failed", error); }
        finally { Monitor.Exit(gate); Schedule(next); }
    }

    /// <summary>Limit every idle page process; free any that became busy (video started, new tab loading).</summary>
    private void Sweep(long now)
    {
        lastSweep = now;
        Refresh();
        var primed = false;
        // Corion's tabs report media players (TabActivityGuard). With nothing playing, every page process is
        // idle from the user's point of view, however much its own scripts tick (Reddit: ~0.2 core after load).
        // While something plays, the busy page processes (the player's) stay unlimited.
        var mediaPlaying = TabActivityGuard.AnyMediaPlaying;
        // Idle extra page processes (27 Nov): a page process doing nothing at all (under 0.3% of a core) that
        // isn't the biggest one - a cross-site frame like Reddit's invisible reCAPTCHA, a frozen background tab -
        // gets 16 MB instead of 35. It never scrolls; any input lifts every limit as before.
        // Measured (Reddit, cap lifted then scrolled at once): none 46 fps / 35 MB 49 fps / 16 MB 38 fps on the
        // page being scrolled, so the small limit is never used for the biggest page process.
        Helper? biggest = null; long biggestOwned = -1;
        foreach (var helper in helpers.Values)
        {
            if (!helper.IsPage) continue;
            var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            if (GetProcessMemoryInfo(helper.Handle, ref counters, counters.Size) && (long)counters.PrivateUsage > biggestOwned)
            { biggestOwned = (long)counters.PrivateUsage; biggest = helper; }
        }
        foreach (var helper in helpers.Values)
        {
            if (!helper.IsPage) continue;
            var share = CpuFraction(helper, now);
            // No fresh CPU reading yet (just stopped scrolling, or a new tab): decide next second,
            // so a playing video is never limited by mistake.
            if (mediaPlaying && share is null) { primed = true; continue; }
            if (mediaPlaying && share > BusyCoreFraction) { if (helper.Capped) Lift(helper); continue; }
            var limit = share is null && helper.Capped ? helper.CapBytes
                : share is < QuietCoreFraction && helper != biggest ? QuietCapBytes : capBytes;
            if (!helper.Capped || helper.CapBytes != limit)
            {
                helper.Capped = SetProcessWorkingSetSizeEx(helper.Handle, (UIntPtr)(2 * 1024 * 1024), (UIntPtr)limit, HardMaxEnable | HardMinDisable);
                helper.CapBytes = helper.Capped ? limit : 0;
            }
        }
        if (!capped || trimPending)
        {
            TrimIdleHelpers();
            // Memory right after a purge has landed: later purges only happen if pages grow past this.
            purgeBaselineBytes = PageOwnedBytes();
        }
        capped = true;
        // Nothing playing: nothing to re-check until something changes (page load, input, purge); a slow
        // fallback still catches new page processes. While media plays, busy pages are re-checked often.
        nextSweep = primed ? TimeSpan.FromSeconds(1) : mediaPlaying ? Recheck : LongSweep;
    }

    private long PageOwnedBytes()
    {
        long total = 0;
        foreach (var helper in helpers.Values)
        {
            if (!helper.IsPage) continue;
            var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            if (GetProcessMemoryInfo(helper.Handle, ref counters, counters.Size)) total += (long)counters.PrivateUsage;
        }
        return total;
    }

    /// <summary>
    /// Idle purge: 4 s idle, then 8 s and 12 s later. After that only when the pages have grown (checked every
    /// 60 s): an unchanged page has nothing new to free, and each purge wakes every Chromium process.
    /// Returns how long until the next check is due.
    /// </summary>
    private TimeSpan MaybePurge(long now)
    {
        if (!purgeEnabled || PurgeRequested is not { } purge) { if (Trace && purgesThisIdle == 0) CrashLog.Write("Idle purge: no handler", details: $"enabled={purgeEnabled}"); return LongSweep; }
        var wait = PurgeDelays[Math.Min(purgesThisIdle, PurgeDelays.Length - 1)];
        var since = purgesThisIdle == 0 ? Stopwatch.GetElapsedTime(lastInputSeen, now) : Stopwatch.GetElapsedTime(lastPurge, now);
        var settled = Interlocked.Read(ref pageSettledAt);
        var loadPending = settled != 0 && settled > lastPurge;
        var loadDue = loadPending && Stopwatch.GetElapsedTime(settled, now) >= PurgeAfterLoad;
        if (since < wait && !loadDue)
        {
            var left = wait - since;
            if (loadPending) { var loadLeft = PurgeAfterLoad - Stopwatch.GetElapsedTime(settled, now); if (loadLeft < left) left = loadLeft; }
            return left;
        }
        lastPurge = now;
        purgesThisIdle++;
        if (TabActivityGuard.AnyMediaPlaying) return LongSweep; // video/audio keeps its buffers
        if (!loadDue && purgesThisIdle > PurgeDelays.Length - 1 && purgeBaselineBytes > 0)
        {
            var grown = PageOwnedBytes() - purgeBaselineBytes;
            if (grown < Math.Max(16L * 1024 * 1024, purgeBaselineBytes / 12)) return LongSweep;
        }
        purge();
        // The purge's effect lands a few seconds later; trim again on the sweep after it.
        trimPending = true; nextSweep = TimeSpan.FromSeconds(8); lastSweep = now;
        return LongSweep;
    }

    /// <summary>
    /// Idle trim (27 Nov 2026): once per idle stretch (and again after each idle purge), Corion's own process and
    /// its non-page helpers (GPU, network/storage utilities) hand back the RAM pages they are not touching.
    /// Unlike the page cap this is a one-off release, not a limit: whatever they touch again comes straight back
    /// from Windows' standby list. Mostly shared Chromium code in main; nothing on screen changes.
    /// CORION_IDLE_TRIM=off disables it.
    /// </summary>
    private void TrimIdleHelpers()
    {
        trimPending = false;
        if (!trimEnabled) return;
        // 29 Nov 2026: Corion's own (window) process and the GPU process are no longer trimmed. They draw every
        // frame of a restore, maximize or F11; trimmed, they had to fault their pages back in first, and the
        // window stuttered coming back from the taskbar (seen in a screen recording, vs Brave). Utilities still trim.
        foreach (var helper in helpers.Values)
            if (!helper.IsPage && !helper.IsGpu) SetProcessWorkingSetSizeEx(helper.Handle, unchecked((UIntPtr)ulong.MaxValue), unchecked((UIntPtr)ulong.MaxValue), 0);
        if (Trace) CrashLog.Write("Idle trim");
    }

    private void LiftAll()
    {
        foreach (var helper in helpers.Values) { if (helper.Capped) Lift(helper); helper.CpuTicks = -1; }
        capped = false; nextSweep = TimeSpan.Zero;
    }

    private static void Lift(Helper helper) => helper.Capped = !SetProcessWorkingSetSizeEx(helper.Handle,
        (UIntPtr)(2 * 1024 * 1024), unchecked((UIntPtr)(4UL * 1024 * 1024 * 1024)), HardMaxDisable | HardMinDisable);

    private static double? CpuFraction(Helper helper, long now)
    {
        if (!GetProcessTimes(helper.Handle, out _, out _, out var kernel, out var user)) return null;
        var ticks = kernel + user;
        double? share = null;
        if (helper.CpuTicks >= 0)
        {
            var seconds = Stopwatch.GetElapsedTime(helper.CpuTimestamp, now).TotalSeconds;
            // Sweeps can be a minute apart now (event-driven); the average over that time still tells idle from busy.
            if (seconds is > 0.5 and < 120) share = (ticks - helper.CpuTicks) / (double)TimeSpan.TicksPerSecond / seconds;
        }
        helper.CpuTicks = ticks; helper.CpuTimestamp = now;
        return share;
    }

    /// <summary>Track this Corion's Chromium helpers: new ones are opened once, exited ones are closed.</summary>
    private void Refresh()
    {
        var parents = new Dictionary<int, int>();
        var names = new Dictionary<int, string>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return;
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>(), ExeFile = string.Empty };
            if (Process32First(snapshot, ref entry))
                do { parents[(int)entry.ProcessId] = (int)entry.ParentProcessId; names[(int)entry.ProcessId] = entry.ExeFile; }
                while (Process32Next(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        var live = new HashSet<int>();
        foreach (var (id, parent) in parents)
        {
            if (!IsHelperName(names[id]) || !DescendsFromUs(id, parents)) continue;
            live.Add(id);
            if (helpers.ContainsKey(id)) continue;
            var handle = OpenProcess(ProcessSetQuota | ProcessQueryLimited, false, id);
            if (handle == IntPtr.Zero) continue;
            var commandLine = CommandLine(handle);
            helpers[id] = new Helper(id, handle, commandLine?.Contains("--type=renderer", StringComparison.Ordinal) == true,
                commandLine?.Contains("--type=gpu-process", StringComparison.Ordinal) == true);
        }
        foreach (var gone in helpers.Keys.Where(id => !live.Contains(id)).ToArray()) { CloseHandle(helpers[gone].Handle); helpers.Remove(gone); }
    }

    private bool DescendsFromUs(int id, Dictionary<int, int> parents)
    {
        for (var hops = 0; hops < 4 && parents.TryGetValue(id, out var parent); hops++)
        {
            if (parent == ownProcessId) return true;
            id = parent;
        }
        return false;
    }

    private bool CorionInFront()
    {
        var window = GetForegroundWindow();
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out var pid) != 0 && (pid == ownProcessId || helpers.ContainsKey((int)pid));
    }

    private static uint CurrentLastInputTick()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? info.Time : 0;
    }

    /// <summary>Reads a process's command line without WMI (ProcessCommandLineInformation, Windows 8.1+).</summary>
    private static string? CommandLine(IntPtr handle)
    {
        var buffer = Marshal.AllocHGlobal(32 * 1024);
        try
        {
            if (NtQueryInformationProcess(handle, 60, buffer, 32 * 1024, out _) != 0) return null;
            var length = Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            return length > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, (ushort)length / 2) : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        InputWatch.Input -= InputArrived;
        InputWatch.ForegroundChanged -= ForegroundChanged;
        InputWatch.ListenForInput(false);
        lock (gate)
        {
            if (disposed) return;
            lock (timer) disposed = true;
            timer.Dispose();
            foreach (var helper in helpers.Values) { if (helper.Capped) Lift(helper); CloseHandle(helper.Handle); }
            helpers.Clear();
        }
    }

    private const uint HardMinDisable = 0x2, HardMaxEnable = 0x4, HardMaxDisable = 0x8;
    private const uint ProcessSetQuota = 0x0100, ProcessQueryLimited = 0x1000;
    [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }
    [DllImport("psapi.dll")] private static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);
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
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, UIntPtr minimum, UIntPtr maximum, uint flags);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);
}
