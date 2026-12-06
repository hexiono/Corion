using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using CefSharp;

namespace Corion.Shell;

/// <summary>Owns the durable normal profile and creates isolated private contexts.</summary>
public sealed class TabSessionFactory : IDisposable
{
    private const string TabProfilePrefix = "Tab_";
    private static readonly object ownershipGate = new();
    private static readonly HashSet<string> usedSessionIds = new(StringComparer.Ordinal);
    private static readonly HashSet<string> activeSessionIds = new(StringComparer.Ordinal);
    private static readonly HashSet<string> deletingSessionIds = new(StringComparer.Ordinal);
    private readonly object normalContextGate = new();
    private IRequestContext? normalContext;
    private int normalLeases;
    private bool resettingNormalProfile;
    // Written when Clear browsing data could not delete CEF\Normal; the next start finishes the wipe before
    // Chromium opens it. While it is there, normal tabs stay refused, as after a failed clear in the same run.
    private const string PendingResetMarker = "normal-reset-pending";
    private bool normalProfileNeedsReset = File.Exists(Path.Combine(Path.GetFullPath(ProfilePaths.FilePath("CEF")), PendingResetMarker));
    private bool disposed;
    private readonly List<WeakReference<IRequestContext>> privateContexts = new();
    private bool chromiumPasswordSaving = true;

    /// <summary>
    /// Chromium's built-in password manager ("Save password?" bubble). Corion has
    /// its own login vault, so Chromium's offer follows "Ask to save logins" (QA COR-031).
    /// </summary>
    public bool ChromiumPasswordSaving
    {
        get { lock (normalContextGate) return chromiumPasswordSaving; }
        set
        {
            List<IRequestContext> live;
            lock (normalContextGate)
            {
                if (chromiumPasswordSaving == value) return;
                chromiumPasswordSaving = value;
                live = LiveContextsLocked();
            }
            foreach (var context in live) ApplyPasswordPreference(context, value);
        }
    }

    private List<IRequestContext> LiveContextsLocked()
    {
        var live = new List<IRequestContext>();
        if (normalContext is not null) live.Add(normalContext);
        privateContexts.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (var reference in privateContexts)
            if (reference.TryGetTarget(out var context)) live.Add(context);
        return live;
    }

    private static void ApplyPasswordPreference(IRequestContext context, bool enabled)
    {
        // Preferences can only be set on CEF's UI thread; failures are harmless
        // (the context may be closing) and Corion's own vault prompt is separate.
        _ = Cef.UIThreadTaskFactory.StartNew(() =>
        {
            try { if (!context.IsDisposed) SetChromiumPreferences(context, enabled, log: false); }
            catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException) { }
        });
    }

    /// <summary>On CEF's UI thread. Chromium drops preferences set before a profile has finished initializing, so this
    /// also runs from OnRequestContextInitialized (Corion-UI issue 95: the card setting never reached Preferences).</summary>
    private static void SetChromiumPreferences(IRequestContext context, bool passwords, bool log)
    {
        void Set(string name, bool value)
        {
            string? error = "not settable";
            if ((!context.CanSetPreference(name) || !context.SetPreference(name, value, out error)) && log)
                CrashLog.Write("Chromium preference could not be set", details: name + ": " + error);
        }
        Set("credentials_enable_service", passwords);
        Set("profile.password_manager_enabled", passwords);
        // Chromium's own card saving (2 Dec 2026): its "Save card?" bubble ended the whole browser when a payment form
        // was sent, and Corion has its own encrypted vault. Always off.
        Set("autofill.credit_card_enabled", false);
    }

    /// <summary>Applies the preferences once the profile is ready (normal and private contexts).</summary>
    internal sealed class PreferencesHandler(Func<bool> passwords, Action<IRequestContext>? initialized = null) : CefSharp.Handler.RequestContextHandler
    {
        protected override void OnRequestContextInitialized(IRequestContext requestContext)
        {
            initialized?.Invoke(requestContext);
            try { SetChromiumPreferences(requestContext, passwords(), log: true); }
            catch (Exception error) { CrashLog.Write("Chromium preferences could not be set", error); }
        }
    }

    // Chrome runtime requires disk profiles to be immediate RootCachePath
    // children. Old Tab_GUID profiles are retained until explicit global clear.
    public string TabsRoot { get; } = Path.GetFullPath(ProfilePaths.FilePath("CEF"));

    /// <summary>
    /// Each lease has its own history ID. Normal leases share one durable
    /// context across tabs and windows; private leases get independent RAM-only
    /// contexts. Saved IDs restore history identity, never old isolated profiles.
    /// </summary>
    public TabSession Create(bool isPrivate, string? sessionId = null)
    {
        if (isPrivate && sessionId is not null)
            throw new ArgumentException("A private tab cannot restore a saved session.", nameof(sessionId));
        var id = sessionId is null ? Guid.NewGuid().ToString("N") : NormalizeSessionId(sessionId);

        lock (ownershipGate)
        {
            if (!usedSessionIds.Add(id) || deletingSessionIds.Contains(id))
                throw new InvalidOperationException("This tab session already has an owner in this application run.");
            activeSessionIds.Add(id);
        }

        try
        {
            if (isPrivate)
            {
                lock (normalContextGate) ObjectDisposedException.ThrowIf(disposed, this);
                var privateContext = new RequestContext(new RequestContextSettings
                {
                    CachePath = string.Empty,
                    PersistSessionCookies = false
                }, new PreferencesHandler(() => Volatile.Read(ref chromiumPasswordSaving)));
                bool savePasswords;
                lock (normalContextGate)
                {
                    privateContexts.Add(new WeakReference<IRequestContext>(privateContext));
                    savePasswords = chromiumPasswordSaving;
                }
                ApplyPasswordPreference(privateContext, savePasswords);
                return new TabSession(id, true, false, null, privateContext,
                    () => ReleaseOwnership(id), () => Task.CompletedTask);
            }

            lock (normalContextGate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (resettingNormalProfile || normalProfileNeedsReset)
                    throw new InvalidOperationException("The normal browsing profile is being cleared.");
                var cacheDirectory = GetNormalDirectory();
                if (normalContext is null)
                {
                    RejectReparseAncestors(cacheDirectory);
                    Directory.CreateDirectory(cacheDirectory);
                    RejectReparseAncestors(cacheDirectory);
                    normalContext = new RequestContext(new RequestContextSettings
                    {
                        CachePath = cacheDirectory,
                        PersistSessionCookies = true
                    }, new PreferencesHandler(() => Volatile.Read(ref chromiumPasswordSaving), AmbientBackgroundResources.NormalContextHandler.Initialize));
                    // Always applied to the disk profile, so turning the setting
                    // back on also undoes a stored "false" from an earlier run.
                    ApplyPasswordPreference(normalContext, chromiumPasswordSaving);
                }
                normalLeases++;
                return new TabSession(id, false, true, cacheDirectory, normalContext,
                    () => ReleaseNormalLease(id), () => throw new InvalidOperationException(
                        "A shared normal profile cannot be deleted by one tab."));
            }
        }
        catch
        {
            ReleaseOwnership(id);
            throw;
        }
    }

    private void ReleaseNormalLease(string id)
    {
        lock (normalContextGate)
        {
            if (normalLeases <= 0) throw new InvalidOperationException("The normal profile lease count is invalid.");
            normalLeases--;
        }
        ReleaseOwnership(id);
    }

    /// <summary>Flush normal cookies before final native/context shutdown.</summary>
    public async Task FlushNormalCookiesAsync(CancellationToken cancellationToken = default)
    {
        IRequestContext? context;
        lock (normalContextGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (resettingNormalProfile) return;
            context = normalContext;
        }
        if (context is not null)
            await TabSession.FlushContextCookiesAsync(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit global clear only. All normal native browsers must have closed
    /// and every normal lease must have been released before calling this.
    /// A failed deletion leaves the profile unavailable until this is retried.
    /// </summary>
    public async Task ResetNormalProfileAsync()
    {
        IRequestContext? context;
        lock (normalContextGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (normalLeases != 0)
                throw new InvalidOperationException("Normal tabs still own the browsing profile.");
            if (resettingNormalProfile)
                throw new InvalidOperationException("The normal browsing profile is already being cleared.");
            resettingNormalProfile = true;
            context = normalContext;
            normalContext = null;
        }

        var completed = false;
        try
        {
            context?.Dispose();
            await Task.Run(() => DeleteDirectoryWithRetriesAsync(GetNormalDirectory(), GetNormalDirectory))
                .ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            lock (normalContextGate)
            {
                // Failed deletion must not silently reopen partially erased data.
                resettingNormalProfile = false;
                normalProfileNeedsReset = !completed;
            }
            var marker = Path.Combine(TabsRoot, PendingResetMarker);
            try { if (completed) File.Delete(marker); else File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("O")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Write("Clear browsing data marker could not be updated", error); }
        }
    }

    /// <summary>Release the shared native context after all browsers and leases close.</summary>
    public void Dispose()
    {
        lock (normalContextGate)
        {
            if (disposed) return;
            if (normalLeases != 0)
                throw new InvalidOperationException("Normal tabs still own the browsing profile.");
            normalContext?.Dispose();
            normalContext = null;
            disposed = true;
        }
    }

    private void ReleaseOwnership(string id)
    {
        lock (ownershipGate) activeSessionIds.Remove(id);
    }

    /// <summary>
    /// Return normal disk profiles that have no live owner. Only prefixed GUID
    /// children and legacy Tabs/GUID directories are considered; linked ancestors
    /// or profile trees are rejected. This is a read-only operation.
    /// </summary>
    public IReadOnlyList<string> ListRetainedSessionIds()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root, legacy) in new[] { (TabsRoot, false), (Path.Combine(TabsRoot, "Tabs"), true) })
        {
            RejectReparseAncestors(root);
            if (!Directory.Exists(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(directory);
                if (!legacy)
                {
                    if (!name.StartsWith(TabProfilePrefix, StringComparison.Ordinal)) continue;
                    name = name[TabProfilePrefix.Length..];
                }
                if (!Guid.TryParseExact(name, "N", out var parsed)) continue;
                var id = parsed.ToString("N");
                lock (ownershipGate)
                {
                    if (activeSessionIds.Contains(id) || deletingSessionIds.Contains(id)) continue;
                }
                if (!string.Equals(Path.GetFullPath(directory), GetOwnedDirectory(id, legacy), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A retained tab profile is outside the owned session directory.");
                RejectReparseAncestors(directory);
                RejectReparseTree(directory);
                lock (ownershipGate)
                {
                    if (!activeSessionIds.Contains(id) && !deletingSessionIds.Contains(id)) result.Add(id);
                }
            }
        }
        var ordered = result.ToList();
        ordered.Sort(StringComparer.Ordinal);
        return ordered;
    }

    /// <summary>
    /// Delete a known saved normal session after all its browsers and context
    /// have closed, including any legacy directory for the same ID. The global
    /// CEF Default profile is never a valid target.
    /// Failure is reported to the caller and the same ID may be retried.
    /// </summary>
    public async Task DeleteRetainedSessionAsync(string sessionId)
    {
        var id = NormalizeSessionId(sessionId);
        lock (ownershipGate)
        {
            if (activeSessionIds.Contains(id))
                throw new InvalidOperationException("A live tab still owns this session.");
            if (!deletingSessionIds.Add(id))
                throw new InvalidOperationException("This tab session is already being deleted.");
        }

        try
        {
            await Task.Run(async () =>
            {
                await DeleteWithRetriesAsync(id).ConfigureAwait(false);
                await DeleteWithRetriesAsync(id, legacy: true).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (ownershipGate) deletingSessionIds.Remove(id);
        }
    }

    internal static string NormalizeSessionId(string sessionId)
    {
        if (!Guid.TryParseExact(sessionId, "N", out var id))
            throw new ArgumentException("A session ID must be a GUID in N format.", nameof(sessionId));
        return id.ToString("N");
    }

    private string GetOwnedDirectory(string id, bool legacy = false)
    {
        var normalizedId = NormalizeSessionId(id);
        var root = legacy ? Path.Combine(TabsRoot, "Tabs") : TabsRoot;
        var name = legacy ? normalizedId : TabProfilePrefix + normalizedId;
        var directory = Path.GetFullPath(Path.Combine(root, name));
        var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(directory), name, StringComparison.Ordinal))
            throw new InvalidOperationException("The tab profile is outside the owned session directory.");
        return directory;
    }

    private string GetNormalDirectory()
    {
        var directory = Path.GetFullPath(Path.Combine(TabsRoot, "Normal"));
        if (!string.Equals(Path.GetDirectoryName(directory), TabsRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(directory), "Normal", StringComparison.Ordinal))
            throw new InvalidOperationException("The normal profile is outside the owned CEF directory.");
        return directory;
    }

    private Task DeleteWithRetriesAsync(string id, bool legacy = false) =>
        DeleteDirectoryWithRetriesAsync(GetOwnedDirectory(id, legacy), () => GetOwnedDirectory(id, legacy));

    /// <summary>
    /// Runs before Cef.Initialize, only in the process that owns this profile (Corion-UI issue 94).
    /// Chromium writes profile.last_used = "Normal" into CEF\Local State, then opens Normal as its startup profile
    /// on the next run and keeps it loaded, so Clear browsing data could never delete its locked files. Startup is
    /// put back on Default (Corion never browses in it), and a clear that failed last run is finished here, while
    /// nothing holds the files.
    /// </summary>
    internal static void PrepareEngineStartup(string cefRoot)
    {
        var localState = Path.Combine(cefRoot, "Local State");
        try
        {
            if (File.Exists(localState) && JsonNode.Parse(File.ReadAllText(localState)) is JsonObject root &&
                root["profile"] is JsonObject profile)
            {
                var changed = false;
                if (profile["last_used"] is JsonValue last && last.GetValueKind() == JsonValueKind.String && (string?)last != "Default")
                { profile["last_used"] = "Default"; changed = true; }
                if (profile["last_active_profiles"] is JsonArray active && active.Count > 0) { active.Clear(); changed = true; }
                if (changed)
                {
                    var temporary = localState + ".corion-tmp";
                    File.WriteAllText(temporary, root.ToJsonString());
                    File.Move(temporary, localState, overwrite: true);
                }
            }
        }
        catch (Exception error) { CrashLog.Write("Chromium startup profile could not be reset", error); }

        // Corion keeps its own tabs. After a crash Chromium reopened its saved popup windows as stray browser windows
        // (Corion-UI issue 115), so its own session files are dropped before it starts.
        foreach (var profileName in new[] { "Default", "Normal" })
        {
            var sessions = Path.Combine(cefRoot, profileName, "Sessions");
            try { if (Directory.Exists(sessions)) Directory.Delete(sessions, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Write("Chromium session files could not be removed", error); }
        }

        var marker = Path.Combine(cefRoot, PendingResetMarker);
        if (!File.Exists(marker)) return;
        var normal = Path.GetFullPath(Path.Combine(cefRoot, "Normal"));
        try
        {
            DeleteDirectoryWithRetriesAsync(normal, () => normal).GetAwaiter().GetResult();
            File.Delete(marker);
            CrashLog.Write("Clear browsing data finished at start");
        }
        catch (Exception error) { CrashLog.Write("Clear browsing data could not finish at start", error); }
    }

    private static async Task DeleteDirectoryWithRetriesAsync(string directory, Func<string> checkedDirectory)
    {
        const int attempts = 12;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                // Recheck the absolute target and every link before each
                // attempt, then delete children explicitly without following
                // a junction or symbolic link during recursive traversal.
                if (!string.Equals(directory, checkedDirectory(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The tab profile path changed before deletion.");
                RejectReparseAncestors(directory);
                if (!Directory.Exists(directory))
                {
                    if (File.Exists(directory))
                        throw new IOException("The owned tab profile path is no longer a directory.");
                    return;
                }
                RejectReparseTree(directory);
                DeleteTree(directory);
                if (Directory.Exists(directory))
                    throw new IOException("Chromium recreated the tab profile while it was being removed.");
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == attempts - 1)
                    throw new IOException("The tab's data could not be completely removed. Retry after Chromium releases its files.", error);
                await Task.Delay(Math.Min(1000, 100 * (1 << Math.Min(attempt, 4))))
                    .ConfigureAwait(false);
            }
        }
    }

    private static void RejectReparseAncestors(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null; current = current.Parent)
        {
            try
            {
                RejectReparsePoint(current.FullName, File.GetAttributes(current.FullName));
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // A new profile can have missing ancestors before creation.
            }
        }
    }

    private static void RejectReparseTree(string directory)
    {
        foreach (var child in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(child);
            RejectReparsePoint(child, attributes);
            if ((attributes & FileAttributes.Directory) != 0) RejectReparseTree(child);
        }
    }

    private static void DeleteTree(string directory)
    {
        RejectReparsePoint(directory, File.GetAttributes(directory));
        foreach (var child in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(child);
            RejectReparsePoint(child, attributes);
            if ((attributes & FileAttributes.Directory) != 0) DeleteTree(child);
            else File.Delete(child);
        }
        Directory.Delete(directory, recursive: false);
    }

    private static void RejectReparsePoint(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"Refusing to use a linked tab profile path: {path}");
    }
}
