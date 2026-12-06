using System.IO;
using CefSharp;

namespace Corion.Shell;

internal readonly record struct DownloadIdentity(Guid Source, int BrowserId, int ItemId);

internal enum DownloadState { ChoosingLocation, Downloading, Paused, Complete, Cancelled, Interrupted }
internal enum DownloadControl { Pause, Resume, Cancel }

internal sealed record DownloadSnapshot(DownloadIdentity Identity, string FileName, string FullPath,
    string Domain, long ReceivedBytes, long TotalBytes, long BytesPerSecond, int PercentComplete,
    DownloadState State, DateTime StartedUtc, bool IsPrivate, string PrivateScope,
    bool CanControl = false, string ControlFeedback = "")
{
    public bool IsActive => State is DownloadState.ChoosingLocation or DownloadState.Downloading or DownloadState.Paused;
    public TimeSpan? Remaining => State == DownloadState.Downloading && TotalBytes > 0 && BytesPerSecond > 0 &&
        ReceivedBytes < TotalBytes ? TimeSpan.FromSeconds(Math.Min((TotalBytes - ReceivedBytes) / (double)BytesPerSecond,
            TimeSpan.MaxValue.TotalSeconds - 1)) : null;
}

/// <summary>Copies CEF download values while callback objects are valid. No browsing URLs or download history are persisted.</summary>
internal sealed class DownloadService : IDisposable
{
    private const int MaximumFinishedItems = 100;
    private readonly object gate = new();
    private readonly Dictionary<DownloadIdentity, DownloadSnapshot> items = [];
    private readonly Dictionary<DownloadIdentity, IDownloadItemCallback> callbacks = [];
    // Only so a dropped download can be picked up again. Memory only; goes with its row.
    private readonly Dictionary<DownloadIdentity, string> addresses = [];
    private readonly HashSet<Guid> closedSources = [];
    private readonly HashSet<string> closedPrivateScopes = new(StringComparer.Ordinal);
    private readonly HashSet<DownloadIdentity> completedIdentities = [];
    private readonly Queue<DownloadIdentity> completionOrder = new();
    private bool disposed;
    public event Action? Changed;
    internal event Action<DownloadSnapshot>? Completed;
    internal DownloadRuleStore? Rules { get; set; }
    internal void RoutingFeedback(DownloadIdentity id, string message)
    {
        lock (gate) if (items.TryGetValue(id, out var item)) items[id] = item with { ControlFeedback = message };
        Changed?.Invoke();
    }

    public IReadOnlyList<DownloadSnapshot> GetSnapshot(string privateScope, bool privateWindow)
    {
        lock (gate)
            return items.Values.Where(item => item.IsPrivate ? item.PrivateScope == privateScope : !privateWindow)
                .OrderByDescending(item => item.StartedUtc).ToArray();
    }

    // Takes ownership of the update callback. Never retain DownloadItem itself.
    public void Observe(Guid source, int browserId, DownloadItem item, bool beginning, bool isPrivate, string privateScope,
        IDownloadItemCallback? callback = null)
    {
        if (!item.IsValid) { callback?.Dispose(); return; }
        var identity = new DownloadIdentity(source, browserId, item.Id);
        DownloadSnapshot? completion = null;
        lock (gate)
        {
            if (disposed || closedSources.Contains(source) || isPrivate && closedPrivateScopes.Contains(privateScope))
            { callback?.Dispose(); return; }
            items.TryGetValue(identity, out var previous);
            var fullPath = string.IsNullOrWhiteSpace(item.FullPath) ? previous?.FullPath ?? string.Empty : item.FullPath;
            var fileName = item.SuggestedFileName;
            if (string.IsNullOrWhiteSpace(fileName)) fileName = previous?.FileName;
            if (string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrEmpty(fullPath)) fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "Download";
            var domain = Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ? uri.IdnHost : string.Empty;
            var state = item.IsComplete ? DownloadState.Complete : item.IsCancelled ? DownloadState.Cancelled :
                item.IsInterrupted ? DownloadState.Interrupted : item.IsPaused ? DownloadState.Paused :
                beginning && string.IsNullOrEmpty(fullPath) ? DownloadState.ChoosingLocation : DownloadState.Downloading;
            if (callback is not null)
            {
                ReleaseCallback(identity);
                if (state is DownloadState.Downloading or DownloadState.Paused && !callback.IsDisposed)
                    callbacks[identity] = callback;
                else callback.Dispose();
            }
            if (state is DownloadState.Complete or DownloadState.Cancelled or DownloadState.Interrupted)
                ReleaseCallback(identity);
            // Updates can precede OnBeforeDownload. Keep their original ordering and any selected path.
            items[identity] = new(identity, fileName, fullPath, domain, Math.Max(0, item.ReceivedBytes),
                item.TotalBytes, Math.Max(0, item.CurrentSpeed), Math.Clamp(item.PercentComplete, -1, 100),
                state, previous?.StartedUtc ?? DateTime.UtcNow, isPrivate, isPrivate ? privateScope : string.Empty,
                callbacks.ContainsKey(identity), previous?.ControlFeedback ?? "");
            if (state == DownloadState.Complete && !isPrivate && completedIdentities.Add(identity)) { completion = items[identity]; completionOrder.Enqueue(identity); while (completionOrder.Count > 1024) completedIdentities.Remove(completionOrder.Dequeue()); }
            if (uri?.Scheme is "http" or "https") addresses[identity] = item.OriginalUrl is { Length: > 0 } first ? first : item.Url;
            TrimFinishedItems();
        }
        Changed?.Invoke();
        if (completion is not null) Completed?.Invoke(completion);
    }

    /// <summary>File names of downloads from these sources that are still running or paused.</summary>
    public string[] ActiveFileNames(IReadOnlyCollection<Guid> sources)
    {
        lock (gate) return items.Values.Where(item => item.IsActive && sources.Contains(item.Identity.Source))
            .OrderBy(item => item.StartedUtc).Select(item => item.FileName).ToArray();
    }

    public bool TryGetAddress(DownloadIdentity identity, out string address)
    {
        address = string.Empty;
        lock (gate) return items.ContainsKey(identity) && addresses.TryGetValue(identity, out address!);
    }

    public void CloseSource(Guid source)
    {
        var changed = false;
        lock (gate)
        {
            closedSources.Add(source);
            foreach (var key in callbacks.Keys.Where(key => key.Source == source).ToArray()) ReleaseCallback(key);
            foreach (var pair in items.Where(pair => pair.Key.Source == source && pair.Value.IsActive).ToArray())
            {
                items[pair.Key] = pair.Value with { State = DownloadState.Interrupted, BytesPerSecond = 0,
                    CanControl = false, ControlFeedback = "Source tab closed" };
                changed = true;
            }
            TrimFinishedItems();
        }
        if (changed) Changed?.Invoke();
    }

    public void ForgetPrivateScope(string scope)
    {
        var changed = false;
        lock (gate)
        {
            // Window shutdown can precede its last native download callback.
            // A retired owner scope must never regain private metadata.
            closedPrivateScopes.Add(scope);
            foreach (var key in items.Where(pair => pair.Value.IsPrivate && pair.Value.PrivateScope == scope)
                .Select(pair => pair.Key).ToArray()) { ReleaseCallback(key); addresses.Remove(key); changed |= items.Remove(key); }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Removes one finished entry from the list; the file itself is kept.</summary>
    public void RemoveFinished(DownloadIdentity identity)
    {
        bool removed;
        lock (gate) { removed = items.TryGetValue(identity, out var item) && !item.IsActive && items.Remove(identity); if (removed) addresses.Remove(identity); }
        if (removed) Changed?.Invoke();
    }

    public void ClearFinished(string privateScope, bool privateWindow)
    {
        lock (gate)
            foreach (var key in items.Where(pair => !pair.Value.IsActive &&
                (pair.Value.IsPrivate ? pair.Value.PrivateScope == privateScope : !privateWindow))
                .Select(pair => pair.Key).ToArray()) { items.Remove(key); addresses.Remove(key); }
        Changed?.Invoke();
    }

    public void ClearRecords()
    {
        lock (gate) { ReleaseAllCallbacks(); items.Clear(); addresses.Clear(); }
        Changed?.Invoke();
    }

    public void RemoveSources(IEnumerable<Guid> sources)
    {
        var owned = sources.ToHashSet();
        lock (gate)
        {
            closedSources.UnionWith(owned);
            foreach (var key in items.Keys.Where(key => owned.Contains(key.Source)).ToArray())
            { ReleaseCallback(key); items.Remove(key); addresses.Remove(key); }
        }
        Changed?.Invoke();
    }

    private void TrimFinishedItems()
    {
        foreach (var key in items.Where(pair => !pair.Value.IsActive).OrderByDescending(pair => pair.Value.StartedUtc)
            .Skip(MaximumFinishedItems).Select(pair => pair.Key).ToArray()) items.Remove(key);
        foreach (var key in addresses.Keys.Where(key => !items.ContainsKey(key)).ToArray()) addresses.Remove(key);
    }

    public bool TryControl(DownloadIdentity identity, DownloadControl control, out string feedback)
    {
        lock (gate)
        {
            if (disposed || !items.TryGetValue(identity, out var item) || !item.IsActive ||
                !callbacks.TryGetValue(identity, out var callback) || callback.IsDisposed ||
                control == DownloadControl.Pause && item.State != DownloadState.Downloading ||
                control == DownloadControl.Resume && item.State != DownloadState.Paused)
            { feedback = "This download can no longer be controlled."; return false; }
            try
            {
                switch (control)
                {
                    case DownloadControl.Pause: callback.Pause(); break;
                    case DownloadControl.Resume: callback.Resume(); break;
                    default: callback.Cancel(); break;
                }
                // CefSharp's Cancel disposes its native callback wrapper.
                // Leave the item state pending until Chromium confirms cancellation.
                if (control == DownloadControl.Cancel) ReleaseCallback(identity);
                feedback = control + " requested";
                // The next native update confirms the state; no simulated resume.
                items[identity] = item with { CanControl = control != DownloadControl.Cancel, ControlFeedback = feedback };
            }
            catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException)
            {
                ReleaseCallback(identity);
                feedback = "This download can no longer be controlled.";
                items[identity] = item with { CanControl = false, ControlFeedback = feedback };
            }
        }
        Changed?.Invoke();
        return feedback.EndsWith(" requested", StringComparison.Ordinal);
    }

    private void ReleaseCallback(DownloadIdentity identity)
    {
        if (callbacks.Remove(identity, out var callback)) callback.Dispose();
    }

    private void ReleaseAllCallbacks()
    {
        foreach (var callback in callbacks.Values) callback.Dispose();
        callbacks.Clear();
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; ReleaseAllCallbacks(); items.Clear(); closedPrivateScopes.Clear(); closedSources.Clear(); }
        Changed = null;
    }
}
