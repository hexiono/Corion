using System.Windows;
using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

internal interface IPageNotesController
{
    Task<PageAnnotation> SaveAsync(PageAnnotation annotation, PageIdentity? capturedPage, bool temporary, int clearGeneration, CancellationToken cancellationToken);
    Task<bool> RevealAsync(PageAnnotation annotation, bool openSource, CancellationToken cancellationToken);
}

public partial class MainWindow : IPageNotesController
{
    private PageNotesWindow? pageNotesWindow;
    private readonly List<PageAnnotation> temporaryPageNotes = [];
    private CancellationTokenSource? annotationCapture;

    internal void OpenPageNotes()
    {
        if (closed || clearingBrowsingData) return;
        CloseAllPopups();
        var temporary = IsPrivateWindow || activeTab?.IsPrivate == true;
        if (pageNotesWindow is not null && pageNotesWindow.Temporary != temporary) pageNotesWindow.Close();
        if (pageNotesWindow is not null && pageNotesWindow.Temporary != temporary) return;
        if (pageNotesWindow is null)
        {
            pageNotesWindow = new PageNotesWindow(this, services.PageAnnotations, temporary);
            pageNotesWindow.Closed += (_, _) => pageNotesWindow = null;
        }
        pageNotesWindow.Show(); pageNotesWindow.Activate();
    }
    private async void AddSelectedPageNote(BrowserTab tab, PageIdentity page, string selection)
    {
        if (activeTab != tab || !CanAnnotate(tab, page) || selection.Length is < 1 or > PageAnnotationStore.MaximumQuote) return;
        annotationCapture?.Cancel(); annotationCapture?.Dispose();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        annotationCapture = cancellation;
        var generation = services.PageAnnotations.ClearGeneration;
        var title = ResearchTrailStore.CleanTitle(tab.Title, page.Address);
        try
        {
            var resolver = CreateAnnotationResolver(tab, page, generation, cancellation.Token);
            var anchor = await resolver.CaptureAsync(page, selection, cancellation.Token);
            if (activeTab != tab || !CanAnnotate(tab, page) || generation != services.PageAnnotations.ClearGeneration || annotationCapture != cancellation) return;
            if (anchor is null || anchor.Exact != selection || anchor.Prefix is null || anchor.Prefix.Length > 64 ||
                anchor.Suffix is null || anchor.Suffix.Length > 64 || anchor.StartOffset is < 0 or > 2000000)
            {
                CorionMessageBox.Show(this, "This selection cannot be anchored safely. Select rendered article text in the main page, outside editable controls. The page may also have changed.",
                    "Page notes", MessageBoxButton.OK, MessageBoxImage.Information); return;
            }
            if (!PageAnnotationStore.TryAddress(page.Address, out var address)) return;
            // A private capture owns a separate native editor and never reads the persistent library.
            if (pageNotesWindow is not null && pageNotesWindow.Temporary != tab.IsPrivate) pageNotesWindow.Close();
            if (pageNotesWindow is not null && pageNotesWindow.Temporary != tab.IsPrivate) return;
            OpenPageNotes();
            var annotation = new PageAnnotation(Guid.NewGuid().ToString("N"),
                new SourceReference(Guid.NewGuid().ToString("N"), address, title, DateTimeOffset.UtcNow), anchor, "", DateTimeOffset.UtcNow);
            pageNotesWindow?.BeginDraft(annotation, page, generation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (CanAnnotate(tab, page)) CorionMessageBox.Show(this, "The selection could not be captured. " + error.Message, "Page notes", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { if (annotationCapture == cancellation) annotationCapture = null; }
    }
    private bool CanAnnotate(BrowserTab tab, PageIdentity page) => !closed && !clearingBrowsingData &&
        !tab.IsBurning && !tab.IsTransferring && IsCurrentBrowser(tab, tab.Browser) && IsCurrent(page) && PageAnnotationStore.TryAddress(page.Address, out _);

    private AnnotationAnchorResolver CreateAnnotationResolver(BrowserTab tab, PageIdentity page, int generation, CancellationToken token)
    {
        Dispatcher.VerifyAccess();
        var browser = (TabWebBrowser)tab.Browser;
        var version = browser.NativeNavigationVersion;
        var native = browser.GetBrowser();
        return new AnnotationAnchorResolver(native, observed => !token.IsCancellationRequested &&
            services.PageAnnotations.ClearGeneration == generation && browser.NativeNavigationVersion == version && services.Documents.IsCurrent(observed, version));
    }
    async Task<PageAnnotation> IPageNotesController.SaveAsync(PageAnnotation annotation, PageIdentity? capturedPage, bool temporary,
        int generation, CancellationToken cancellationToken)
    {
        Dispatcher.VerifyAccess();
        if (closed || clearingBrowsingData || generation != services.PageAnnotations.ClearGeneration) throw new InvalidOperationException("The notes library changed. Your draft has been kept.");
        var sourceTab = capturedPage is null ? null : tabs.FirstOrDefault(tab => tab.Session.SessionId == capturedPage.SessionId);
        if (capturedPage is not null && (sourceTab is null || !CanAnnotate(sourceTab, capturedPage) || sourceTab.IsPrivate != temporary))
            throw new InvalidOperationException("The source page changed. Your draft has been kept. Copy it before closing.");
        if (temporary)
        {
            if (temporaryPageNotes.Count >= PageAnnotationStore.MaximumRecords && temporaryPageNotes.All(item => item.Id != annotation.Id)) throw new InvalidOperationException("Temporary notes are full. Delete a note first.");
            var saved = annotation with { ModifiedAt = DateTimeOffset.UtcNow };
            var candidate = temporaryPageNotes.Where(item => item.Id != saved.Id).Append(saved).ToArray();
            await Task.Run(() =>
            {
                PageAnnotationStore.Validate(saved);
                if (JsonSerializer.SerializeToUtf8Bytes(candidate).Length > PageAnnotationStore.MaximumBytes) throw new InvalidOperationException("Temporary page notes would exceed 16 MiB. Shorten or delete notes first.");
            }, cancellationToken);
            if (closed || clearingBrowsingData || generation != services.PageAnnotations.ClearGeneration || cancellationToken.IsCancellationRequested ||
                capturedPage is not null && !IsCurrent(capturedPage)) throw new InvalidOperationException("The source page changed. Your draft has been kept.");
            temporaryPageNotes.RemoveAll(item => item.Id == saved.Id); temporaryPageNotes.Add(saved); return saved;
        }
        if (IsPrivateWindow || sourceTab?.IsPrivate == true) throw new InvalidOperationException("Private pages cannot save persistent page notes.");
        var sourceBrowser = sourceTab?.Browser as TabWebBrowser;
        var version = sourceBrowser?.NativeNavigationVersion;
        var savedNote = await Task.Run(() => services.PageAnnotations.Save(annotation, generation,
            () => !cancellationToken.IsCancellationRequested && (capturedPage is null || version is { } nativeVersion && sourceBrowser?.NativeNavigationVersion == nativeVersion &&
                services.Documents.IsCurrent(capturedPage, nativeVersion)), requireExisting: capturedPage is null), cancellationToken);
        // Durability and presentation have separate outcomes; stale UI must not report Saved.
        if (closed || clearingBrowsingData || cancellationToken.IsCancellationRequested || generation != services.PageAnnotations.ClearGeneration ||
            capturedPage is not null && !IsCurrent(capturedPage)) throw new InvalidOperationException("The page changed while saving. The library may contain the saved note; your draft has been kept.");
        return savedNote;
    }
    internal Task<IReadOnlyList<PageAnnotation>> ReadPageNotesAsync(bool temporary, int generation) => temporary
        ? Task.FromResult<IReadOnlyList<PageAnnotation>>(temporaryPageNotes.OrderByDescending(item => item.ModifiedAt).ToArray())
        : Task.Run(() => { if (generation != services.PageAnnotations.ClearGeneration) throw new InvalidOperationException("Page notes were cleared."); return services.PageAnnotations.List(); });
    internal async Task DeletePageNoteAsync(string id, bool temporary, int generation)
    {
        if (closed || clearingBrowsingData || generation != services.PageAnnotations.ClearGeneration) throw new InvalidOperationException("The notes library changed.");
        if (temporary) temporaryPageNotes.RemoveAll(item => item.Id == id);
        else if (IsPrivateWindow) throw new InvalidOperationException("Open normal page notes to delete saved notes.");
        else await Task.Run(() => services.PageAnnotations.Delete(id, generation));
    }
    /// <summary>Undo for a saved (profile) note only; temporary private notes are not retained after deletion.</summary>
    internal async Task RestorePageNoteAsync(PageAnnotation note, int generation)
    {
        if (closed || clearingBrowsingData || generation != services.PageAnnotations.ClearGeneration)
            throw new InvalidOperationException("Page notes were cleared, so this deletion can no longer be undone.");
        if (IsPrivateWindow) throw new InvalidOperationException("Open normal page notes to restore saved notes.");
        await Task.Run(() => services.PageAnnotations.Restore(note, generation));
    }
    internal bool CopyPageNoteText(string text) => CopyBrowserToolText(text);
    internal void OpenPageNoteSource(PageAnnotation annotation, bool temporary)
    { if (!closed && !clearingBrowsingData && PageAnnotationStore.TryAddress(annotation.Source.Address, out var address)) AddTab(address, isPrivate: temporary); }
    async Task<bool> IPageNotesController.RevealAsync(PageAnnotation annotation, bool openSource, CancellationToken cancellationToken)
    {
        Dispatcher.VerifyAccess();
        var generation = services.PageAnnotations.ClearGeneration;
        if (closed || clearingBrowsingData || !PageAnnotationStore.TryAddress(annotation.Source.Address, out var address)) return false;
        var tab = activeTab;
        using var navigationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        EventHandler<FrameLoadStartEventArgs>? observer = null;
        TabWebBrowser? observedBrowser = null;
        PageIdentity? ownedPage = null;
        try
        {
            if (openSource)
            {
                tab = AddTab(address, isPrivate: pageNotesWindow?.Temporary == true);
                if (tab is null || tab.Browser is not TabWebBrowser created) return false;
                observedBrowser = created;
                var sessionId = tab.Session.SessionId;
                ownedPage = CurrentPage(sessionId);
                observer = (_, e) =>
                {
                    // Native callback copies only managed data; no WPF/tab reads or retained frame wrappers.
                    if (!e.Frame.IsMain || e.Url == "about:blank") return;
                    var observed = services.Documents.CurrentPage(sessionId);
                    if (!PageAnnotationStore.TryAddress(e.Url, out var destination) || destination != address ||
                        observed is null || Interlocked.CompareExchange(ref ownedPage, observed, null) is { } previous && previous != observed)
                    {
                        try { navigationCancellation.Cancel(); }
                        catch (ObjectDisposedException) { /* A native callback can already be in flight during retirement. */ }
                    }
                };
                created.FrameLoadStart += observer;
                for (var attempt = 0; attempt < 60; attempt++)
                {
                    navigationCancellation.Token.ThrowIfCancellationRequested();
                    if (closed || clearingBrowsingData || generation != services.PageAnnotations.ClearGeneration || !tabs.Contains(tab) || tab.IsBurning || tab != activeTab ||
                        Volatile.Read(ref ownedPage) is { } expectedPage && !services.Documents.IsCurrent(expectedPage, created.NativeNavigationVersion)) return false;
                    if (tab.Browser.CorionCanRunScripts() && !tab.Browser.IsLoading && CurrentPage(sessionId) is { } ready)
                    {
                        var expected = Interlocked.CompareExchange(ref ownedPage, ready, null);
                        if (expected is not null && expected != ready) return false;
                        break;
                    }
                    if (tab.Address != address && !tab.Browser.IsLoading) return false;
                    await Task.Delay(250, navigationCancellation.Token);
                }
            }
            var page = tab is null ? null : CurrentPage(tab.Session.SessionId);
            if (tab is null || page is null || !CanAnnotate(tab, page) || !PageAnnotationStore.TryAddress(page.Address, out var current) || current != address ||
                tab.Browser.IsLoading || !tab.Browser.CorionCanRunScripts() || generation != services.PageAnnotations.ClearGeneration ||
                openSource && Volatile.Read(ref ownedPage) != page) return false;
            var result = await CreateAnnotationResolver(tab, page, generation, navigationCancellation.Token).RevealAsync(page, annotation.Anchor, navigationCancellation.Token);
            return result && CanAnnotate(tab, page) && generation == services.PageAnnotations.ClearGeneration;
        }
        finally { if (observedBrowser is not null && observer is not null) observedBrowser.FrameLoadStart -= observer; }
    }
    private void DisposePageNotes()
    { annotationCapture?.Cancel(); pageNotesWindow?.CloseForOwner(); temporaryPageNotes.Clear(); }
}
