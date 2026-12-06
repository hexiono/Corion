using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Shell;
using System.Windows.Threading;
using Corion.WindowsIntegration;

namespace Corion.Shell;

/// <summary>Optional native shell integration; failure must not stop browsing.</summary>
internal sealed class TaskbarJumpList : IDisposable
{
    public static readonly string AppId = AppEdition.TaskbarAppId;
    internal static string CurrentAppId => ProfilePaths.IsDefault ? AppId : AppId + ".Profile." + ProfilePaths.CurrentId;
    private readonly App application;
    private readonly TaskbarStore destinations;
    private readonly SettingsStore settings;
    private readonly List<JumpTask> items = [];
    private readonly DispatcherTimer refresh;
    private readonly string executable = Path.Combine(AppContext.BaseDirectory, "Corion.exe");
    private bool disposed;
    private bool taskbarRefreshRequested;
    private int rejectedCount;
    private readonly Dictionary<JumpItemRejectionReason, int> rejectedReasons = [];
    private string? lastPublicationDiagnostic;
    public string? LastError { get; private set; }
    public event Action? StatusChanged;

    public TaskbarJumpList(App application, BrowserServices services)
        : this(application, services.Taskbar, services.Settings) { }

    internal TaskbarJumpList(App application, TaskbarStore destinations, SettingsStore settings)
    {
        this.application = application;
        this.destinations = destinations;
        this.settings = settings;
        refresh = new DispatcherTimer(DispatcherPriority.Background, application.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        refresh.Tick += RefreshTick;
        destinations.Changed += ScheduleRefresh;
        settings.Changed += ScheduleRefresh;
    }

    public static void SetAppIdentity()
    {
        try { Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(CurrentAppId)); }
        catch (COMException error) { CrashLog.Write("Taskbar application identity unavailable", error); }
    }

    public void Start()
    {
        RefreshOwnedShortcuts();
        Publish("startup");
    }
    internal void RefreshAfterTaskbarCreated()
    {
        if (disposed || application.Dispatcher.HasShutdownStarted) return;
        taskbarRefreshRequested = true;
        ScheduleRefresh();
    }
    private void ScheduleRefresh() { if (!disposed) { refresh.Stop(); refresh.Start(); } }
    private void RefreshTick(object? sender, EventArgs e)
    {
        refresh.Stop();
        var reason = taskbarRefreshRequested ? "taskbar-created" : "data-change";
        taskbarRefreshRequested = false;
        Publish(reason);
    }

    private void Publish(string reason)
    {
        if (disposed || application.Dispatcher.HasShutdownStarted) return;
        LastError = null;
        rejectedCount = 0;
        rejectedReasons.Clear();
        items.Clear();
        var urls = new HashSet<string>(StringComparer.Ordinal);
        AddCategory("Favourites", destinations.Favourites.Where(entry => !destinations.IsHidden(entry.Url))
            .Select(entry => new TaskbarDestination(entry.Id, entry.Url, entry.Title)), 8, urls);
        if (settings.Current.ShowTaskbarHistory)
        {
            AddCategory("Most visited", destinations.MostVisited(), 4, urls);
            var closedUrls = destinations.Favourites.Select(entry => entry.Url).ToHashSet(StringComparer.Ordinal);
            AddCategory("Recently closed", destinations.RecentlyClosed(), 3, closedUrls);
            AddCategory("Recently visited", destinations.RecentlyVisited(), 3, urls);
        }
        items.Add(CreateTask("New window", "Open a new Corion window", "--corion-task=new-window"));
        items.Add(CreateTask("New private window", "Open a temporary private browsing window", "--corion-task=new-private-window"));
        items.Add(CreateTask("New tab", "Open a start tab in a normal Corion window", "--corion-task=new-tab"));
        items.Add(CreateTask("Taskbar / Favourites settings", "Manage websites shown in this menu", "--corion-task=settings"));
        var requested = items.Count;
        var applyReturned = false;
        var accepted = 0;
        var acceptedTasks = 0;
        uint visibleSlots = 0;
        try
        {
            var publication = NativeJumpListPublisher.Publish(CurrentAppId, executable, items);
            accepted = publication.Accepted.Length;
            acceptedTasks = publication.Accepted.Count(task => string.IsNullOrEmpty(task.CustomCategory));
            visibleSlots = publication.VisibleSlots;
            rejectedCount = publication.Removed.Length + publication.Rejected.Length;
            if (publication.Removed.Length > 0) rejectedReasons[JumpItemRejectionReason.RemovedByUser] = publication.Removed.Length;
            if (publication.Rejected.Length > 0) rejectedReasons[JumpItemRejectionReason.InvalidItem] = publication.Rejected.Length;
            RememberRemoved(publication.RemovedArguments);
            if (publication.Errors.Length > 0)
            {
                LastError ??= "Windows rejected some menu entries. " + string.Join("; ", publication.Errors.Distinct());
                CrashLog.Write("Taskbar category publication incomplete", details: string.Join("; ", publication.Errors.Distinct()));
            }
            applyReturned = true;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            LastError = "Windows could not update Corion's taskbar menu. Check Windows Jump List/privacy settings.";
            CrashLog.Write("Taskbar Jump List update unavailable", error);
        }
        var runtimeAppId = ReadRuntimeAppIdentity();
        if (runtimeAppId != CurrentAppId && LastError is null)
            LastError = "Windows attached the taskbar menu to a different application identity. Restart Corion and check the diagnostic log.";
        var diagnostic = $"listAppID={CurrentAppId}; runtimeAppID={runtimeAppId}; requested={requested}; accepted={accepted}; tasksAccepted={acceptedTasks}; visibleSlots={visibleSlots}; rejected={rejectedCount}; " +
            "reasons=" + (rejectedReasons.Count == 0 ? "none" : string.Join(",", rejectedReasons.OrderBy(entry => entry.Key)
                .Select(entry => entry.Key + ":" + entry.Value))) + $"; applyReturned={applyReturned}";
        // Report changes/reconnection without turning every page visit into a
        // log entry. No destination URLs, page titles or opaque IDs are logged.
        if (diagnostic != lastPublicationDiagnostic || reason != "data-change")
            CrashLog.Write("Taskbar Jump List publication", details: "trigger=" + reason + "; " + diagnostic);
        lastPublicationDiagnostic = diagnostic;
        StatusChanged?.Invoke();
        foreach (var window in application.BrowserWindows) window.RefreshTaskbarStatus();
    }

    private void AddCategory(string category, IEnumerable<TaskbarDestination> entries, int limit, HashSet<string> urls)
    {
        var added = 0;
        foreach (var entry in entries)
        {
            if (added >= limit) break;
            if (!urls.Add(entry.Url)) continue;
            var task = CreateTask(entry.Title, entry.Url, "--corion-open=" + entry.Id);
            task.CustomCategory = category;
            items.Add(task);
            added++;
        }
    }

    private JumpTask CreateTask(string title, string description, string arguments) => new()
    {
        Title = title, Description = description, Arguments = ProfilePaths.WithLaunchArgument(arguments),
        ApplicationPath = executable, WorkingDirectory = AppContext.BaseDirectory,
        IconResourcePath = executable, IconResourceIndex = 0
    };

    private void RememberRemoved(IEnumerable<string> arguments)
    {
        var urls = arguments.Select(argument => BrowserLaunchRequest.Parse(argument.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(request => request.Action == BrowserLaunchAction.OpenDestination && request.IsValidProfile && ProfilePaths.Matches(request.ProfileId))
            .Select(request => destinations.Resolve(request.DestinationId!)).OfType<string>().ToArray();
        if (urls.Length == 0) return;
        try { destinations.HideUrls(urls); }
        catch (Exception error) when (TaskbarStore.IsStorageFailure(error))
        { LastError = "Taskbar removals could not be saved. " + error.Message; }
    }

    private void RefreshOwnedShortcuts()
    {
        if (!ProfilePaths.IsDefault) return;
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppEdition.DisplayName + ".lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppEdition.DisplayName, AppEdition.DisplayName + ".lnk")
        };
        var pins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
        try
        {
            if (Directory.Exists(pins)) candidates.AddRange(Directory.EnumerateFiles(pins, AppEdition.DisplayName + "*.lnk", SearchOption.TopDirectoryOnly));
            foreach (var shortcut in candidates.Where(File.Exists))
            {
                try
                {
                    // A named profile pin can target the same executable. Its
                    // explicit profile argument identifies another shell owner.
                    if (!IsNamedProfileShortcut(shortcut)) ShortcutIdentity.SetAppId(shortcut, executable, AppId);
                }
                catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException)
                { CrashLog.Write("Existing Corion shortcut identity could not be refreshed", error); }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CrashLog.Write("Corion taskbar shortcut inspection unavailable", error); }
    }

    private bool IsNamedProfileShortcut(string shortcut)
    {
        var link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!)!;
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(shortcut, 0);
            return ShortcutIdentity.TryReadTaskArguments(link, executable, out var arguments) &&
                arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(argument => argument.StartsWith("--corion-profile", StringComparison.Ordinal));
        }
        finally { if (Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
    }

    public void Dispose()
    {
        if (disposed) return;
        // Flush close records before leaving a launcher-only taskbar button.
        refresh.Stop(); Publish("shutdown"); disposed = true;
        destinations.Changed -= ScheduleRefresh;
        settings.Changed -= ScheduleRefresh;
        refresh.Tick -= RefreshTick;
    }

    private static string ReadRuntimeAppIdentity()
    {
        var result = GetCurrentProcessExplicitAppUserModelID(out var value);
        try
        {
            return result >= 0 ? Marshal.PtrToStringUni(value) ?? "unset" : $"unavailable(0x{result:X8})";
        }
        finally { if (value != nint.Zero) Marshal.FreeCoTaskMem(value); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int GetCurrentProcessExplicitAppUserModelID(out nint appId);
}
