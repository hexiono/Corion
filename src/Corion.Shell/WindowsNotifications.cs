using System.Diagnostics;
using System.IO;
using System.Collections.Concurrent;
using Microsoft.Toolkit.Uwp.Notifications;

namespace Corion.Shell;

internal sealed record NotificationLaunch(string Receipt, string Action, string? Profile);
internal sealed record NotificationReceipt(string Id, string? Profile, string Kind, string Target, DateTimeOffset Expires);
internal sealed class NotificationReceiptStore
{
    private readonly object gate = new();
    private readonly BoundedProfileStore<NotificationReceipt> store = new("notification-receipts.json", 256, 1024 * 1024,
        r => Guid.TryParseExact(r.Id, "N", out _) && (r.Profile is null || Guid.TryParseExact(r.Profile, "N", out _)) &&
            r.Kind is "download" or "watch" or "downloads" && r.Target.Length is > 0 and <= 8192 && r.Expires != default);
    internal int Generation => store.Generation;
    internal NotificationReceipt Add(string kind, string target, int expectedGeneration)
    {
        lock (gate)
        {
            var generation = store.Generation; var next = new NotificationReceipt(Guid.NewGuid().ToString("N"), ProfilePaths.CurrentId, kind, target, DateTimeOffset.UtcNow.AddHours(24));
            store.Write(store.Read().Where(r => r.Expires > DateTimeOffset.UtcNow).TakeLast(255).Append(next), expectedGeneration); return next;
        }
    }
    internal NotificationReceipt? Consume(NotificationLaunch launch)
    {
        lock (gate)
        {
            if (!ProfilePaths.Matches(launch.Profile)) return null;
            var generation = store.Generation; var all = store.Read(); var receipt = all.SingleOrDefault(r => r.Id == launch.Receipt && r.Profile == launch.Profile && r.Expires > DateTimeOffset.UtcNow);
            if (receipt is null || !AcceptsAction(receipt.Kind, launch.Action)) return null;
            store.Write(all.Where(r => r.Id != receipt.Id && r.Expires > DateTimeOffset.UtcNow), generation); return receipt;
        }
    }
    internal void Clear() => store.Clear();
    /// <summary>A receipt can only be redeemed by the actions of the notice that issued it.</summary>
    internal static bool AcceptsAction(string kind, string action) => kind switch
    {
        "download" => action is "open" or "folder",
        "watch" => action == "watch",
        "downloads" => action == "downloads",
        _ => false
    };
}
internal sealed class WindowsNotificationAdapter : IDisposable
{
    private static readonly ConcurrentQueue<NotificationLaunch> Early = new();
    private static readonly ManualResetEventSlim InitialActivation = new();
    private static readonly object ActivationGate = new();
    private static bool registered;
    internal static event Action<NotificationLaunch>? Activated;
    internal static string? LastError { get; private set; }
    internal static void Register()
    {
        if (registered) return;
        try { ToastNotificationManagerCompat.OnActivated += OnActivated; registered = true; }
        catch (Exception error) { LastError = "Windows notification registration unavailable: " + error.Message; CrashLog.Write("Notification registration", error); }
    }
    private static void OnActivated(ToastNotificationActivatedEventArgsCompat activation)
    {
        try
        {
            if (activation.Argument.Length > 512) return;
            var args = ToastArguments.Parse(activation.Argument);
            if (!args.TryGetValue("receipt", out var id) || !Guid.TryParseExact(id, "N", out _)) return;
            var action = args.TryGetValue("action", out var verb) ? verb : "open";
            var profile = args.TryGetValue("profile", out var owner) && owner != "default" ? owner : null;
            if (action is not ("open" or "folder" or "watch" or "downloads") || profile is not null && !Guid.TryParseExact(profile, "N", out _)) return;
            var launch = new NotificationLaunch(id, action, profile);
            Action<NotificationLaunch>? handler;
            lock (ActivationGate) { handler = Activated; if (handler is null) Early.Enqueue(launch); }
            handler?.Invoke(launch);
            InitialActivation.Set();
        }
        catch (Exception error) { LastError = "Notification activation could not be read."; CrashLog.Write("Notification activation", error); }
    }
    internal static string[] InitialArguments(string[] arguments)
    {
        Register();
        if (ToastNotificationManagerCompat.WasCurrentProcessToastActivated() || arguments.Any(a => a is "-ToastActivated" or "--toast-activated")) InitialActivation.Wait(TimeSpan.FromSeconds(3));
        if (!Early.TryDequeue(out var launch)) return arguments;
        return ["--corion-notice=" + launch.Receipt, "--corion-notice-action=" + launch.Action, .. (launch.Profile is null ? Array.Empty<string>() : new[] { "--corion-profile=" + launch.Profile })];
    }
    internal static void Attach(Action<NotificationLaunch> handler)
    {
        NotificationLaunch[] pending;
        lock (ActivationGate) { Activated += handler; pending = Early.ToArray(); while (Early.TryDequeue(out _)) { } }
        foreach (var request in pending) handler(request);
    }
    internal static void Detach(Action<NotificationLaunch> handler) { lock (ActivationGate) Activated -= handler; }
    internal static void Show(NotificationReceipt receipt, string title, string detail, bool watch)
    {
        try
        {
            if (!registered) throw new InvalidOperationException("Windows notifications are not registered.");
            var builder = new ToastContentBuilder().AddArgument("receipt", receipt.Id).AddArgument("profile", receipt.Profile ?? "default")
                .AddText(title.Length > 200 ? title[..200] : title).AddText(detail.Length > 400 ? detail[..400] : detail);
            if (watch) builder.AddArgument("action", "watch").AddButton(new ToastButton().SetContent("Open Watch").AddArgument("action", "watch"));
            else builder.AddButton(new ToastButton().SetContent("Open file").AddArgument("action", "open"))
                .AddButton(new ToastButton().SetContent("Show in folder").AddArgument("action", "folder"));
            builder.Show(toast => { toast.Tag = receipt.Id[..16]; toast.Group = "Corion"; toast.ExpirationTime = receipt.Expires; }); LastError = null;
        }
        catch (Exception error) { LastError = "Windows notification unavailable: " + error.Message; CrashLog.Write("Windows notice", error); }
    }
    internal static void ShowDownloadSummary(NotificationReceipt receipt, string title, string detail)
    {
        try
        {
            if (!registered) throw new InvalidOperationException("Windows notifications are not registered.");
            new ToastContentBuilder().AddArgument("receipt", receipt.Id).AddArgument("profile", receipt.Profile ?? "default").AddArgument("action", "downloads")
                .AddText(title).AddText(detail).AddButton(new ToastButton().SetContent("Open Downloads").AddArgument("action", "downloads"))
                .Show(toast => { toast.Tag = receipt.Id[..16]; toast.Group = "Corion"; toast.ExpirationTime = receipt.Expires; });
            LastError = null;
        }
        catch (Exception error) { LastError = "Windows notification unavailable: " + error.Message; CrashLog.Write("Windows notice", error); }
    }
    internal static void OpenDownload(NotificationReceipt receipt, string action)
    {
        if (receipt.Kind != "download" || !Path.IsPathFullyQualified(receipt.Target)) throw new InvalidOperationException("Invalid download receipt.");
        ProfilePaths.AssertNoLinks(receipt.Target);
        if (!File.Exists(receipt.Target)) throw new FileNotFoundException("This file has moved or was deleted.");
        if (action == "open") Process.Start(new ProcessStartInfo(receipt.Target) { UseShellExecute = true });
        else if (action == "folder") { var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true }; start.ArgumentList.Add("/select,"); start.ArgumentList.Add(receipt.Target); Process.Start(start); }
    }
    public void Dispose() { if (registered) ToastNotificationManagerCompat.OnActivated -= OnActivated; registered = false; }
}
internal readonly record struct DownloadNoticeDecision(bool ShowIndividually, TimeSpan? FlushAfter);

/// <summary>
/// Avoids completion-notification storms: the first completion keeps its own notice, and further
/// completions within the following window are counted into one summary that the caller shows
/// when the window ends. Every file still appears in Downloads.
/// </summary>
internal sealed class DownloadNoticeCoalescer(TimeSpan window)
{
    internal static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(5);
    private readonly object gate = new();
    private DateTimeOffset windowEnds = DateTimeOffset.MinValue;
    private int pending;

    /// <summary>
    /// Records one completion. <see cref="DownloadNoticeDecision.FlushAfter"/> is set only for the first
    /// coalesced completion of a window: the caller then calls <see cref="Flush"/> after that delay.
    /// </summary>
    internal DownloadNoticeDecision Arrive(DateTimeOffset now)
    {
        lock (gate)
        {
            if (now >= windowEnds) { windowEnds = now + window; pending = 0; return new(true, null); }
            pending++;
            return new(false, pending == 1 ? windowEnds - now : null);
        }
    }

    /// <summary>Returns how many completions were held for the summary, and resets the count.</summary>
    internal int Flush() { lock (gate) { var count = pending; pending = 0; return count; } }
}

internal sealed class DownloadCompletionNotifier : IDisposable
{
    private readonly BrowserServices services;
    private readonly DownloadNoticeCoalescer coalescer = new(DownloadNoticeCoalescer.DefaultWindow);
    private volatile bool disposed;
    internal DownloadCompletionNotifier(BrowserServices services) { this.services = services; services.Downloads.Completed += Complete; services.Watches.Changed += WatchChanged; }
    private void Complete(DownloadSnapshot item)
    {
        if (!services.Settings.Current.DownloadNotifications || item.IsPrivate || item.State != DownloadState.Complete || !Path.IsPathFullyQualified(item.FullPath)) return;
        var decision = coalescer.Arrive(DateTimeOffset.UtcNow);
        if (decision.FlushAfter is { } delay) _ = ShowSummaryAsync(delay);
        if (!decision.ShowIndividually) return;
        var generation = services.NotificationReceipts.Generation;
        _ = Task.Run(() =>
        {
            try { var receipt = services.NotificationReceipts.Add("download", item.FullPath, generation); if (generation == services.NotificationReceipts.Generation && services.Settings.Current.DownloadNotifications) WindowsNotificationAdapter.Show(receipt, "Download complete", item.FileName, false); }
            catch (Exception error) { CrashLog.Write("Download notification receipt", error); }
        });
    }
    private async Task ShowSummaryAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay).ConfigureAwait(false);
            var count = coalescer.Flush();
            if (count == 0 || disposed || !services.Settings.Current.DownloadNotifications) return;
            var generation = services.NotificationReceipts.Generation;
            var receipt = services.NotificationReceipts.Add("downloads", "completed", generation);
            if (generation == services.NotificationReceipts.Generation && services.Settings.Current.DownloadNotifications)
                WindowsNotificationAdapter.ShowDownloadSummary(receipt, count == 1 ? "1 more download complete" : count + " more downloads complete",
                    "Open Downloads to see every finished file.");
        }
        catch (Exception error) { CrashLog.Write("Download summary notification", error); }
    }
    private void WatchChanged(WatchRecord record)
    {
        if (!services.Settings.Current.WatchNotifications) return;
        var generation = services.NotificationReceipts.Generation;
        _ = Task.Run(() => { try { var receipt = services.NotificationReceipts.Add("watch", record.Id, generation); if (generation == services.NotificationReceipts.Generation && services.Settings.Current.WatchNotifications) WindowsNotificationAdapter.Show(receipt, "Watched region changed", record.Source.Title, true); } catch (Exception error) { CrashLog.Write("Watch notice", error); } });
    }
    public void Dispose() { disposed = true; services.Downloads.Completed -= Complete; services.Watches.Changed -= WatchChanged; }
}
