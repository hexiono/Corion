using System.IO;
using System.Reflection;
using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly Dictionary<BrowserTab, UpdateViewState> updateViews = [];
    private sealed class UpdateViewState(PageIdentity page, string documentId)
    {
        internal readonly PageIdentity Page = page;
        internal readonly string DocumentId = documentId;
        internal string RequestId = string.Empty;
        internal CancellationTokenSource? Check;
        internal string? DisplayedRevision;
        internal UpdateCheckResult? DisplayedResult;
    }

    private bool CurrentUpdateView(BrowserTab tab, ChromiumWebBrowser browser, UpdateViewState state) =>
        !closed && !tab.IsBurning && !clearingBrowsingData && IsCurrentBrowser(tab, browser) &&
        updateViews.TryGetValue(tab, out var current) && ReferenceEquals(current, state) &&
        IsSettingsPage(browser.Address) && tab.SettingsDocumentId == state.DocumentId && IsCurrent(state.Page);

    private void ReceiveUpdatesMessage(BrowserTab tab, ChromiumWebBrowser browser, string type, IDictionary<string, object> message)
    {
        if (type is not ("corion.settings.updates.get" or "corion.settings.updates.check" or "corion.settings.updates.cancel" or "corion.settings.updates.artifact") ||
            !message.TryGetValue("documentId", out var doc) || doc is not string documentId || documentId.Length is < 1 or > 80 ||
            !message.TryGetValue("requestId", out var request) || request is not string requestId || requestId.Length is < 1 or > 64) return;
        var observed = services.Documents.CurrentPage(tab.Session.SessionId);
        var artifactIndex = message.TryGetValue("index", out var index) ? ReadHistoryEpoch(index) : null;
        var displayedRevision = message.TryGetValue("revision", out var revision) && revision is string value && value.Length is > 0 and <= 80 ? value : null;
        QueueUi(async () =>
        {
            if (observed is null || !IsCurrent(observed) || !IsCurrentBrowser(tab, browser) ||
                !IsSettingsPage(browser.Address) || tab.SettingsDocumentId != documentId || tab.IsBurning || clearingBrowsingData) return;
            if (!updateViews.TryGetValue(tab, out var state) || state.Page != observed || state.DocumentId != documentId)
            {
                if (type is "corion.settings.updates.artifact" or "corion.settings.updates.cancel") return;
                RetireUpdatesView(tab);
                updateViews[tab] = state = new UpdateViewState(observed, documentId);
            }
            if (type == "corion.settings.updates.artifact")
            {
                var artifacts = state.DisplayedResult?.Release?.Artifacts;
                if (displayedRevision is not null && displayedRevision == state.DisplayedRevision && state.Check is null &&
                    artifacts is not null && artifactIndex is >= 0 && artifactIndex < artifacts.Length && CurrentUpdateView(tab, browser, state))
                {
                    var artifact = artifacts[checked((int)artifactIndex.Value)];
                    ReleaseFeedClient.RequirePublicHttps(new Uri(artifact.Url));
                    AddTab(artifact.Url, isPrivate: tab.IsPrivate);
                }
                return;
            }
            state.Check?.Cancel(); state.Check = null;
            services.ReleaseUpdates.RetireDocument(observed.SessionId);
            state.DisplayedRevision = null; state.DisplayedResult = null;
            state.RequestId = requestId;
            if (type == "corion.settings.updates.cancel") return;
            if (browser is not TabWebBrowser documentBrowser) return;
            var navigationVersion = documentBrowser.NativeNavigationVersion;
            var cancellation = new CancellationTokenSource(); state.Check = cancellation;
            try
            {
                var endpoint = ReleaseFeedClient.ConfiguredEndpoint;
                var result = type == "corion.settings.updates.check" && endpoint is not null ?
                    await services.ReleaseUpdates.CheckAsync(endpoint, persistCache: !tab.IsPrivate, cancellation.Token,
                        observed.SessionId, () => documentBrowser.NativeNavigationVersion == navigationVersion &&
                            services.Documents.IsCurrent(observed, navigationVersion)) :
                    await Task.Run(() => services.ReleaseUpdates.ReadCached(endpoint), cancellation.Token);
                if (!CurrentUpdateView(tab, browser, state) || requestId != state.RequestId || cancellation.IsCancellationRequested) return;
                var local = await Task.Run(ReadBundledReleaseNotes, cancellation.Token);
                if (!CurrentUpdateView(tab, browser, state) || requestId != state.RequestId || cancellation.IsCancellationRequested) return;
                var assembly = typeof(App).Assembly;
                var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
                var source = informational.Contains('+') ? informational[(informational.IndexOf('+') + 1)..] : "Source identifier not embedded";
                var resultRevision = Guid.NewGuid().ToString("N");
                var payload = JsonSerializer.Serialize(new
                {
                    documentId, requestId, revision = resultRevision, installed = ReleaseInfo.DisplayVersion, informationalVersion = informational,
                    source, configured = endpoint is not null, feedEndpoint = endpoint?.AbsoluteUri,
                    status = result.State.ToString(), result.Message, result.LastSuccessUtc, result.IsCached, result.CacheError,
                    release = result.Release, bundled = local, summary = NormalizeReleaseSummary(local),
                    installer = "Installer packages are managed separately. This page does not download or install updates automatically."
                }, BridgeJson);
                state.DisplayedResult = result; state.DisplayedRevision = resultRevision;
                browser.ExecuteScriptAsync("window.corionSettings?.receiveUpdates(" + payload + ");");
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (CurrentUpdateView(tab, browser, state) && requestId == state.RequestId && !cancellation.IsCancellationRequested)
                {
                    state.DisplayedRevision = null; state.DisplayedResult = null;
                    browser.ExecuteScriptAsync("window.corionSettings?.receiveUpdates(" + JsonSerializer.Serialize(new
                    { documentId, requestId, status = "Invalid", message = "Update information unavailable. " + error.Message }, BridgeJson) + ");");
                }
            }
            finally
            {
                if (ReferenceEquals(state.Check, cancellation)) state.Check = null;
                cancellation.Dispose();
            }
        });
    }

    private static object ReadBundledReleaseNotes()
    {
        try
        {
            using var stream = new FileStream(Path.Combine(AppContext.BaseDirectory, "Pages", "release-notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 64 * 1024) throw new InvalidDataException("Bundled notes exceed their limit.");
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 8 });
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return new { error = "Bundled release notes could not be read. " + error.Message }; }
    }

    internal static ReleaseSummary ReadCurrentReleaseSummary() => NormalizeReleaseSummary(ReadBundledReleaseNotes());

    private static ReleaseSummary NormalizeReleaseSummary(object bundled) => ReleaseSummary.FromBundled(
        bundled is JsonElement element ? element : JsonSerializer.SerializeToElement(bundled, BridgeJson),
        ReleaseInfo.Number, ReleaseInfo.Name);

    private void RetireUpdatesView(BrowserTab tab)
    {
        if (!updateViews.Remove(tab, out var state)) return;
        services.ReleaseUpdates.RetireDocument(state.Page.SessionId);
        state.Check?.Cancel(); state.Check = null;
        state.DisplayedRevision = null; state.DisplayedResult = null;
    }
    private void DisposeUpdatesViews()
    { foreach (var tab in updateViews.Keys.ToArray()) RetireUpdatesView(tab); }
}
