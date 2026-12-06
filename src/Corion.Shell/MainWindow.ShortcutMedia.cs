using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using CefSharp.Wpf.HwndHost;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private sealed class ShortcutMediaEdit(string documentId, string requestId, long revision, string? linkId)
    {
        internal readonly string DocumentId = documentId, RequestId = requestId;
        internal readonly long Revision = revision;
        internal readonly string? LinkId = linkId;
        internal readonly CancellationTokenSource Cancellation = new();
        internal ShortcutMediaImport? Import;
        internal List<ShortcutMediaImport> History = [];
        internal string? PickedSource;
        internal string? SelectedSource;
        internal bool Busy;
        internal void Retire() { Cancellation.Cancel(); Import?.Lease.Dispose(); Import = null; foreach (var item in History) item.Lease.Dispose(); History.Clear(); }
        internal void Retain(ShortcutMediaImport? item) { if (item is null) return; History.Add(item); if (History.Count > 20) { History[0].Lease.Dispose(); History.RemoveAt(0); } }
    }
    private readonly Dictionary<BrowserTab, ShortcutMediaEdit> shortcutMediaEdits = [];
    private sealed class ShortcutRenderLease(string documentId)
    {
        internal string DocumentId { get; } = documentId;
        internal long Revision;
        internal HashSet<string> CurrentAssets = new(StringComparer.Ordinal);
        internal Dictionary<string, ShortcutMediaImport> Assets { get; } = new(StringComparer.Ordinal);
        internal void Dispose() { foreach (var asset in Assets.Values) asset.Lease.Dispose(); Assets.Clear(); }
    }
    private readonly Dictionary<BrowserTab, ShortcutRenderLease> shortcutRenderLeases = [];
    private ShortcutMediaLibraryWindow? shortcutMediaLibrary;
    private bool shortcutMediaInitialized;
    private bool pendingHomepageCustomization;

    private void InitializeShortcutMedia()
    {
        if (shortcutMediaInitialized) return;
        shortcutMediaInitialized = true;
        services.HomeShortcuts.Changed += HomeShortcutsChanged;
        SystemEvents.PowerModeChanged += ShortcutPowerModeChanged;
    }

    private void DisposeShortcutMedia()
    {
        services.HomeShortcuts.Changed -= HomeShortcutsChanged;
        SystemEvents.PowerModeChanged -= ShortcutPowerModeChanged;
        foreach (var tab in shortcutMediaEdits.Keys.ToArray()) CancelShortcutMedia(tab);
        foreach (var lease in shortcutRenderLeases.Values) lease.Dispose();
        shortcutRenderLeases.Clear();
        shortcutMediaLibrary?.Close(); shortcutMediaLibrary = null;
    }

    private bool IsShortcutMediaDocument(BrowserTab tab, ChromiumWebBrowser browser, string documentId) =>
        !closed && !clearingBrowsingData && !tab.IsBurning && IsCurrentBrowser(tab, browser) && IsNormalStartPage(browser.Address) &&
        browser is TabWebBrowser view && !view.Presentation.IsWaiting && view.Presentation.DocumentId == documentId &&
        SamePresentationAddress(browser.Address, view.Presentation.ExpectedAddress);

    private void ReceiveShortcutMediaMessage(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        if (!message.TryGetValue("type", out var typeValue) || typeValue is not string type ||
            !message.TryGetValue("documentId", out var documentValue) || documentValue is not string documentId || documentId.Length is 0 or > 80 ||
            !message.TryGetValue("requestId", out var requestValue) || requestValue is not string requestId || requestId.Length is 0 or > 80) return;
        var json = message.TryGetValue("json", out var jsonValue) && jsonValue is string input && input.Length <= HomeShortcutStore.MaximumBytes ? input : null;
        QueueUi(() =>
        {
            if (!IsShortcutMediaDocument(tab, browser, documentId)) return;
            try
            {
                if (type == "corion.shortcuts.read")
                {
                    var document = services.HomeShortcuts.Read();
                    if (document is null)
                    {
                        if (tab.IsPrivate) document = HomeShortcutStore.Defaults();
                        else
                        {
                            if (json is null) throw new ArgumentException("The legacy shortcut storage could not be read. It has been preserved; choose Reset shortcuts only if you want the default links.");
                            using var legacyMessage = JsonDocument.Parse(json);
                            var root = legacyMessage.RootElement;
                            if (!root.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True) throw new ArgumentException("The legacy shortcut storage is unavailable. Existing links have been preserved.");
                            var legacy = root.TryGetProperty("legacy", out var snapshot) && snapshot.ValueKind == JsonValueKind.String ? snapshot.GetString() : null;
                            document = services.HomeShortcuts.Migrate(legacy);
                        }
                    }
                    SendHomeShortcuts(tab, documentId, requestId, document); return;
                }
                if (type == "corion.shortcuts.rendered")
                {
                    if (json is null || !shortcutRenderLeases.TryGetValue(tab, out var rendered) || rendered.DocumentId != documentId) return;
                    using var acknowledgement = JsonDocument.Parse(json);
                    if (!acknowledgement.RootElement.TryGetProperty("revision", out var renderedRevision) ||
                        !renderedRevision.TryGetInt64(out var acknowledgedRevision) || acknowledgedRevision != rendered.Revision) return;
                    foreach (var id in rendered.Assets.Keys.Where(id => !rendered.CurrentAssets.Contains(id)).ToArray())
                    { rendered.Assets[id].Lease.Dispose(); rendered.Assets.Remove(id); }
                    return;
                }
                if (type == "corion.shortcuts.cancel") { CancelShortcutMedia(tab); return; }
                if (type == "corion.shortcuts.abort") { AbortShortcutMedia(tab); return; }
                if (tab.IsPrivate || activeTab != tab || !IsActive || WindowState == WindowState.Minimized) throw new InvalidOperationException("Homepage customization is read-only in private or inactive pages.");
                if (type == "corion.shortcuts.reset")
                {
                    var replay = new Dictionary<string, object>(message);
                    if (!GuardModsIntent(() => ReceiveShortcutMediaMessage(tab, browser, replay), () => SendShortcutMediaError(tab, documentId, requestId, "Shortcuts were not reset. Keep editing, or retry after closing Corion Mods."))) return;
                    if (CorionMessageBox.Show(this, "Restore the four default shortcuts? Native shortcut files are backed up when present, and imported covers stay in the library. If legacy storage was unavailable or exceeded the migration limit, recover/export it before resetting.", "Reset shortcuts", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                    CancelShortcutMedia(tab); SendHomeShortcuts(tab, documentId, requestId, services.HomeShortcuts.Reset()); return;
                }
                if(type=="corion.shortcuts.folder.pin")
                {
                    if(json is null)throw new ArgumentException("The folder placement is missing.");
                    using var value=JsonDocument.Parse(json);var placement=value.RootElement;
                    if(!placement.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.String||
                        !placement.TryGetProperty("pinned",out var pinned)||pinned.ValueKind is not (JsonValueKind.True or JsonValueKind.False)||
                        !placement.TryGetProperty("revision",out var pinRevision)||!pinRevision.TryGetInt64(out var expected)||services.HomeShortcuts.Read()?.Revision!=expected)
                        throw new InvalidOperationException("Folders changed. Reopen the menu and try again.");
                    var replay=new Dictionary<string,object>(message);
                    if(!GuardModsIntent(()=>ReceiveShortcutMediaMessage(tab,browser,replay),()=>SendShortcutMediaError(tab,documentId,requestId,"Folder placement was not saved. Finish Corion Mods and retry.")))return;
                    SetFolderSidebarPlacement(id.GetString()!,pinned.GetBoolean());
                    SendHomeShortcuts(tab,documentId,requestId,services.HomeShortcuts.Read()!);return;
                }
                if (type is "corion.shortcuts.save" or "corion.shortcuts.folders.save")
                {
                    if (json is null) throw new ArgumentException("Shortcut changes exceed the save limit.");
                    var candidate = JsonSerializer.Deserialize<HomeShortcutDocument>(json, HomeShortcutStore.Json) ?? throw new ArgumentException("The shortcut changes are invalid.");
                    var replay = new Dictionary<string, object>(message);
                    if ((type == "corion.shortcuts.folders.save" || ShortcutStructureChanged(candidate)) &&
                        !GuardModsIntent(() => ReceiveShortcutMediaMessage(tab, browser, replay), () => SendShortcutMediaError(tab, documentId, requestId, "Shortcut or folder changes were not saved. Keep editing, or retry after closing Corion Mods."))) return;
                    var result = services.HomeShortcuts.Save(candidate, candidate.Revision);
                    CancelShortcutMedia(tab); SendHomeShortcuts(tab, documentId, requestId, result); return;
                }
                if (type == "corion.shortcuts.homepage.edit.open") { OpenLiveModsEditor(); return; }
                if (type == "corion.shortcuts.appearance.open") { OpenAppearanceEditor(); return; }
                if (type == "corion.shortcuts.folder.appearance.open")
                {
                    if (json is null) throw new ArgumentException("The folder is missing.");
                    using var folderMessage = JsonDocument.Parse(json);
                    if (folderMessage.RootElement.ValueKind != JsonValueKind.Object ||
                        !folderMessage.RootElement.TryGetProperty("folderId", out var folderValue) ||
                        folderValue.ValueKind != JsonValueKind.String)
                        throw new ArgumentException("The folder is missing.");
                    var folderId = folderValue.GetString();
                    if (services.HomeShortcuts.Read()?.Folders.Any(folder => folder.Id == folderId) != true)
                        throw new ArgumentException("This folder was removed. Reopen its menu.");
                    OpenLiveModsEditor();
                    if (modsEditTab is { } editorTab && modsEditDocument is { } editorDocument)
                        ExecuteDashboardScript(editorTab, "window.corionModsEditor?.selectItem(" + JsonSerializer.Serialize(folderId) + ");", editorDocument);
                    return;
                }
                if (type == "corion.shortcuts.library.manage") { OpenShortcutMediaLibrary(); return; }
                if (type is not ("corion.shortcuts.pick" or "corion.shortcuts.rebuild" or "corion.shortcuts.reuse")) return;
                if (json is null) throw new ArgumentException("The media edit options are missing.");
                using var optionsDocument = JsonDocument.Parse(json);
                var optionsRoot = optionsDocument.RootElement;
                if (!optionsRoot.TryGetProperty("revision", out var revisionValue) || !revisionValue.TryGetInt64(out var revision) ||
                    services.HomeShortcuts.Read() is not { } persisted || persisted.Revision != revision) throw new InvalidOperationException("Shortcuts changed. Close this editor and reopen it to use the latest state.");
                var linkId = optionsRoot.TryGetProperty("linkId", out var linkValue) && linkValue.ValueKind == JsonValueKind.String ? linkValue.GetString() : null;
                if (linkId is not null && !persisted.Links.Any(link => link.Id == linkId) && !persisted.Folders.Any(folder => folder.Id == linkId)) throw new InvalidOperationException("This shortcut or folder was removed.");
                var options = optionsRoot.TryGetProperty("options", out var importValue) ? JsonSerializer.Deserialize<ShortcutImportOptions>(importValue.GetRawText(), HomeShortcutStore.Json) : new();
                if (options is null) throw new ArgumentException("The loop options are invalid.");
                string? source = null;
                shortcutMediaEdits.TryGetValue(tab, out var previous);
                if (previous is not null && (previous.DocumentId != documentId || previous.Busy)) throw new InvalidOperationException("Cancel the current import before choosing another cover.");
                if (type == "corion.shortcuts.rebuild")
                {
                    if (previous?.PickedSource is null)
                        throw new InvalidOperationException("Choose a local GIF or video before changing its segment.");
                    source = previous.PickedSource;
                }
                if (type == "corion.shortcuts.reuse")
                {
                    var library = new ShortcutMediaLibraryWindow(this, services.ShortcutMedia, services.HomeShortcuts, select: true);
                    bool accepted;
                    ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutModal(true);", documentId);
                    try { accepted = library.ShowDialog() == true; }
                    finally { ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutModal(false);", documentId); }
                    if (!IsShortcutMediaDocument(tab, browser, documentId) || services.HomeShortcuts.Read()?.Revision != revision) { library.Selected?.Lease.Dispose(); return; }
                    if (!accepted || library.Selected is null) { SendShortcutMediaReply(tab, documentId, requestId, "canceled", canRebuild: previous?.PickedSource is not null); return; }
                    var history = previous?.History ?? []; if (previous is not null) previous.History = [];
                    var prior = previous?.Import; if (previous is not null) previous.Import = null;
                    CancelShortcutMedia(tab);
                    var reused = new ShortcutMediaEdit(documentId, requestId, revision, linkId) { Import = library.Selected, History = history }; reused.Retain(prior); shortcutMediaEdits[tab] = reused;
                    SendShortcutMediaResult(tab, reused, "imported", asset: services.ShortcutMedia.Describe(reused.Import.Asset)); return;
                }
                if (source is null)
                {
                    var kind = optionsRoot.TryGetProperty("kind", out var kindValue) && kindValue.ValueKind == JsonValueKind.String ? kindValue.GetString() : "image";
                    var picker = new OpenFileDialog { Title = "Choose local shortcut " + (kind == "image" ? "picture" : "animation"),
                        Filter = kind == "image" ? "Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" : "GIF or video (*.gif;*.mp4;*.webm)|*.gif;*.mp4;*.webm", CheckFileExists = true, Multiselect = false };
                    bool picked;
                    ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutModal(true);", documentId);
                    try { picked = picker.ShowDialog(this) == true; }
                    finally { ExecuteDashboardScript(tab, "window.corionDashboard?.setShortcutModal(false);", documentId); }
                    if (!picked) { SendShortcutMediaReply(tab, documentId, requestId, "canceled", canRebuild: previous?.PickedSource is not null); return; }
                    source = picker.FileName;
                }
                if (!IsShortcutMediaDocument(tab, browser, documentId) || services.HomeShortcuts.Read()?.Revision != revision) return;
                // The previous preview's lease survives a replacement conversion.
                // Cancellation/failure cannot expose its still-open crop preview
                // as an unused asset eligible for deletion by another window.
                var retained = previous?.Import;
                if (previous is not null) previous.Import = null;
                var previousHistory = previous?.History ?? []; if (previous is not null) previous.History = [];
                CancelShortcutMedia(tab);
                var edit = new ShortcutMediaEdit(documentId, requestId, revision, linkId) { Import = retained, SelectedSource = previous?.SelectedSource, History = previousHistory };
                shortcutMediaEdits[tab] = edit;
                edit.PickedSource = source; edit.Busy = true;
                _ = ImportShortcutMediaAsync(tab, browser, edit, options);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or NotSupportedException)
            {
                SendShortcutMediaError(tab, documentId, requestId, error.Message);
            }
        });
    }

    private bool IsCurrentShortcutEdit(BrowserTab tab, ChromiumWebBrowser browser, ShortcutMediaEdit edit) =>
        !edit.Cancellation.IsCancellationRequested && IsShortcutMediaDocument(tab, browser, edit.DocumentId) &&
        shortcutMediaEdits.TryGetValue(tab, out var current) && ReferenceEquals(current, edit) &&
        services.HomeShortcuts.Read()?.Revision == edit.Revision;

    private async Task ImportShortcutMediaAsync(BrowserTab tab, ChromiumWebBrowser browser, ShortcutMediaEdit edit, ShortcutImportOptions options)
    {
        var progress = new Progress<string>(value =>
        {
            if (IsCurrentShortcutEdit(tab, browser, edit)) SendShortcutMediaResult(tab, edit, "progress", value);
        });
        ShortcutMediaImport? result = null;
        try
        {
            result = await services.ShortcutMedia.ImportAsync(edit.PickedSource!, options, progress, edit.Cancellation.Token);
            if (!IsCurrentShortcutEdit(tab, browser, edit)) { result.Lease.Dispose(); result = null; return; }
            edit.Retain(edit.Import); edit.Import = result; result = null;
            edit.SelectedSource = edit.PickedSource;
            SendShortcutMediaResult(tab, edit, "imported", asset: services.ShortcutMedia.Describe(edit.Import.Asset));
        }
        catch (OperationCanceledException)
        { if (IsShortcutMediaDocument(tab, browser, edit.DocumentId) && shortcutMediaEdits.TryGetValue(tab, out var current) && ReferenceEquals(current, edit)) SendShortcutMediaResult(tab, edit, "canceled"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or System.ComponentModel.Win32Exception)
        { if (IsCurrentShortcutEdit(tab, browser, edit)) SendShortcutMediaResult(tab, edit, "error", error.Message); }
        finally
        {
            result?.Lease.Dispose(); edit.Busy = false;
            if (edit.Cancellation.IsCancellationRequested) edit.Cancellation.Dispose();
        }
    }

    private void CancelShortcutMedia(BrowserTab tab)
    {
        if (!shortcutMediaEdits.Remove(tab, out var edit)) return;
        edit.Retire(); if (!edit.Busy) edit.Cancellation.Dispose();
    }

    private void CancelShortcutMediaRequests(BrowserTab? tab = null)
    {
        foreach (var target in shortcutMediaEdits.Keys.Where(target => tab is null || target == tab).ToArray()) CancelShortcutMedia(target);
        foreach (var target in shortcutRenderLeases.Keys.Where(target => tab is null || target == tab).ToArray())
        { shortcutRenderLeases[target].Dispose(); shortcutRenderLeases.Remove(target); }
    }

    private void AbortShortcutMedia(BrowserTab tab)
    {
        if (!shortcutMediaEdits.TryGetValue(tab, out var edit)) return;
        var preserved = edit.Import; edit.Import = null;
        var history = edit.History; edit.History = [];
        var idle = new ShortcutMediaEdit(edit.DocumentId, edit.RequestId, edit.Revision, edit.LinkId)
        { Import = preserved, PickedSource = edit.SelectedSource, SelectedSource = edit.SelectedSource, History = history };
        CancelShortcutMedia(tab); shortcutMediaEdits[tab] = idle;
        SendShortcutMediaResult(tab, idle, "canceled");
    }

    private void RetireInactiveShortcutMedia()
    {
        foreach (var entry in shortcutMediaEdits.ToArray())
            if (!IsShortcutMediaDocument(entry.Key, entry.Key.Browser, entry.Value.DocumentId) || entry.Key != activeTab || !IsVisible || WindowState == WindowState.Minimized)
                CancelShortcutMedia(entry.Key);
    }

    private void HomeShortcutsChanged() => QueueUi(() =>
    {
        if (closed || clearingBrowsingData) return;
        RefreshShortcutFolders();
        foreach (var entry in shortcutMediaEdits.ToArray())
            if (services.HomeShortcuts.Read()?.Revision != entry.Value.Revision) CancelShortcutMedia(entry.Key);
        foreach (var tab in tabs)
            if (tab.Browser is TabWebBrowser view && !view.Presentation.IsWaiting && view.Presentation.DocumentId is { } documentId && IsShortcutMediaDocument(tab, tab.Browser, documentId))
                SendHomeShortcuts(tab, documentId, "", services.HomeShortcuts.Read()!);
    });

    private void SendHomeShortcuts(BrowserTab tab, string documentId, string requestId, HomeShortcutDocument document)
    {
        var reader = shortcutRenderLeases.GetValueOrDefault(tab);
        if (reader is not null && reader.DocumentId != documentId)
        { reader.Dispose(); shortcutRenderLeases.Remove(tab); reader = null; }
        if (reader is null) shortcutRenderLeases[tab] = reader = new ShortcutRenderLease(documentId);
        var assets = new List<object>();
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in document.Links.Select(link => link.Appearance.AssetId).Concat(document.Folders.Select(folder => folder.Appearance.AssetId)).OfType<string>().Distinct())
        {
            if (!reader.Assets.TryGetValue(id, out var lease))
            {
                if (services.ShortcutMedia.Resolve(id) is null) continue;
                reader.Assets[id] = lease = services.ShortcutMedia.Acquire(id);
            }
            referenced.Add(id); assets.Add(services.ShortcutMedia.Describe(lease.Asset));
        }
        // Retain old immutable sets until the trusted renderer acknowledges
        // replacement. Library deletion cannot race an in-flight image read.
        reader.Revision = document.Revision; reader.CurrentAssets = referenced;
        var payload = JsonSerializer.Serialize(new { documentId, requestId, status = "snapshot", document, assets, readOnly = tab.IsPrivate }, HomeShortcutStore.Json);
        ExecuteDashboardScript(tab, "window.corionDashboard?.receiveShortcutMedia(" + payload + ");", documentId);
        if(tab==modsEditTab) PublishModsEditor();
        else PublishSavedModsVisuals(tab);
        if (pendingHomepageCustomization && activeTab == tab)
        { pendingHomepageCustomization = false; ExecuteDashboardScript(tab, "window.corionDashboard?.openHomepageCustomization();", documentId); }
    }

    private void SendShortcutMediaError(BrowserTab tab, string documentId, string requestId, string error)
    {
        HomeShortcutDocument? current = null;
        try { current = services.HomeShortcuts.Read(); } catch (Exception readError) when (readError is IOException or JsonException or ArgumentException or UnauthorizedAccessException) { }
        var payload = JsonSerializer.Serialize(new { documentId, requestId, status = "error", message = error[..Math.Min(error.Length, 1200)], document = current }, HomeShortcutStore.Json);
        ExecuteDashboardScript(tab, "window.corionDashboard?.receiveShortcutMedia(" + payload + ");", documentId);
    }

    private void SendShortcutMediaResult(BrowserTab tab, ShortcutMediaEdit edit, string status, string? message = null, object? asset = null)
    {
        SendShortcutMediaReply(tab, edit.DocumentId, edit.RequestId, status, message, asset, edit.PickedSource is not null);
    }

    private void SendShortcutMediaReply(BrowserTab tab, string documentId, string requestId, string status, string? message = null, object? asset = null, bool canRebuild = false)
    {
        var payload = JsonSerializer.Serialize(new { documentId, requestId, status, message, asset, canRebuild }, HomeShortcutStore.Json);
        ExecuteDashboardScript(tab, "window.corionDashboard?.receiveShortcutMedia(" + payload + ");", documentId);
    }

    private void OpenHomepageCustomization() => OpenLiveModsEditor();

    private void OpenShortcutMediaLibrary()
    {
        if (closed || clearingBrowsingData || IsPrivateWindow || activeTab?.IsPrivate == true) return;
        if (shortcutMediaLibrary is not null) { shortcutMediaLibrary.Activate(); return; }
        shortcutMediaLibrary = new ShortcutMediaLibraryWindow(this, services.ShortcutMedia, services.HomeShortcuts, select: false);
        shortcutMediaLibrary.Closed += (_, _) => shortcutMediaLibrary = null;
        shortcutMediaLibrary.Show();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShortcutPowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, Reserved; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll", EntryPoint = "GetSystemPowerStatus")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ReadShortcutPowerStatus(out ShortcutPowerStatus status);
    private static bool ShortcutOnBattery() => ReadShortcutPowerStatus(out var status) && status.AcLineStatus == 0;
    private void ShortcutPowerModeChanged(object sender, PowerModeChangedEventArgs e) => QueueUi(RefreshStartPageVisibility);
}
