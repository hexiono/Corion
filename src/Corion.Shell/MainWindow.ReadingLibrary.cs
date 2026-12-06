using System.IO;
using System.Text.Json;
using System.Windows;
using CefSharp;

namespace Corion.Shell;

public partial class MainWindow
{
    private ReadingLibraryWindow? readingLibraryWindow;
    private TranslationConsentWindow? translationConsentWindow;
    private bool savingReadingArticle;
    private bool translationPending;

    internal void OpenReadingLibrary() => OpenSavedReadingArticle(null);
    internal void OpenSavedReadingArticle(string? id)
    {
        if (closed || clearingBrowsingData) return;
        if (IsPrivateWindow || activeTab?.IsPrivate == true)
        { ReadingNotice("Open Offline reading from a normal tab. Private pages are never saved to the reading library."); return; }
        CloseAllPopups();
        if (readingLibraryWindow is { } existing) { existing.Activate(); return; }
        try
        {
            var dialog = new ReadingLibraryWindow(this, ReadingLibraryStore.Shared, address =>
            {
                if (!closed && !clearingBrowsingData && !IsPrivateWindow && activeTab?.IsPrivate != true && TranslationRequest.IsPublicWebAddress(address)) AddTab(address);
            }, id);
            readingLibraryWindow = dialog;
            try { dialog.ShowDialog(); }
            finally { if (ReferenceEquals(readingLibraryWindow, dialog)) readingLibraryWindow = null; }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { ReadingNotice("Offline reading could not open. Check that this profile's local data folder is available and is not a linked folder."); }
    }

    internal async Task SaveCurrentArticleAsync()
    {
        if (closed || clearingBrowsingData || savingReadingArticle) return;
        if (IsPrivateWindow || activeTab?.IsPrivate == true)
        { ReadingNotice("Private pages cannot be saved. Open the article in a normal tab if you want a local copy."); return; }
        if (activeTab is not { } tab || !CanUsePageTools(tab) || tab.Browser is not TabWebBrowser browser) { ReadingNotice("Open an article page and let it finish loading, then try again."); return; }
        var address = browser.Address;
        var navigation = browser.NativeNavigationVersion;
        bool Current() => !closed && !clearingBrowsingData && activeTab == tab && !tab.IsPrivate && !IsPrivateWindow &&
            IsCurrentBrowser(tab, browser) && !tab.IsBurning && !tab.IsTransferring && browser.NativeNavigationVersion == navigation && browser.Address == address;
        savingReadingArticle = true;
        try
        {
            ReaderArticle? article;
            if (IsReaderPage(address) && tab.ReaderArticle is { } readable) article = readable;
            else
            {
                if (!CanExtractReader() || !TranslationRequest.IsPublicWebAddress(address))
                { ReadingNotice("Save offline works on public article pages after they finish loading. Local and internal pages cannot be saved."); return; }
                var extractor = await ReadabilitySource.Value;
                if (!Current()) return;
                var script = "(() => { if (location.href !== " + JsonSerializer.Serialize(address) + ") return null; const module = undefined;\n" +
                    extractor + "\n" + ReaderExtractScript + "\n})()";
                var response = await browser.CorionEvaluateAsync(script, timeout: TimeSpan.FromSeconds(6));
                if (!Current()) return;
                if (!response.Success || response.Result is not string json || json.Length > 2 * 1024 * 1024) { ReaderUnavailable(); return; }
                article = JsonSerializer.Deserialize<ReaderArticle>(json, BridgeJson);
                if (article is not null) article = article with { SourceUrl = address };
            }
            if (!Current()) return;
            ReadingLibraryStore.ValidateArticle(article);
            // Authorization belongs to this validated normal-page snapshot. Once captured,
            // navigating or opening a private tab cannot change its immutable text/source.
            // Atomic serialization and Flush may finish after navigation without blocking
            // the dispatcher; only a still-current normal source receives a completion notice.
            var captured = article! with { Blocks = article!.Blocks.ToArray() };
            var savedAt = DateTimeOffset.UtcNow;
            await Task.Run(() => ReadingLibraryStore.Shared.Save(captured, savedAt));
            if (Current()) ReadingNotice("Saved for offline reading. Open Offline reading to find, read or delete this local copy.");
        }
        catch (Exception error) when (IsPageScriptFailure(error))
        {
            if (Current()) ReadingNotice(error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException ? error.Message : "This article could not be saved. Let the page finish loading and try again.");
        }
        finally { savingReadingArticle = false; }
    }

    internal Task TranslateCurrentPageAsync() => TranslateAsync(false);
    internal Task TranslateSelectedTextAsync() => TranslateAsync(true);
    private async Task TranslateAsync(bool selection)
    {
        if (translationPending || translationConsentWindow is not null || closed || clearingBrowsingData) return;
        if (activeTab is not { } tab || !CanUsePageTools(tab) || tab.Browser is not TabWebBrowser browser) { ReadingNotice("Open a public website before using online translation."); return; }
        var address = browser.Address; var navigation = browser.NativeNavigationVersion;
        if (!TranslationRequest.IsPublicWebAddress(address))
        { ReadingNotice("Online translation supports public HTTP and HTTPS pages without credentials. Local and internal pages cannot be shared."); return; }
        bool Current() => !closed && !clearingBrowsingData && activeTab == tab && IsCurrentBrowser(tab, browser) &&
            !tab.IsBurning && !tab.IsTransferring && browser.NativeNavigationVersion == navigation && browser.Address == address;
        translationPending = true;
        try
        {
            var source = address;
            if (selection)
            {
                if (!browser.CorionCanRunScripts()) { ReadingNotice("Let the page finish loading, select text, and try again."); return; }
                var response = await browser.CorionEvaluateAsync("(() => { if(location.href !== " + JsonSerializer.Serialize(address) +
                    ") return null; const text = window.getSelection()?.toString() || ''; return text.length > 4000 ? null : text; })()", timeout: TimeSpan.FromSeconds(3));
                if (!Current()) return;
                if (!response.Success || response.Result is not string text || string.IsNullOrWhiteSpace(text) || text.Length > TranslationRequest.MaximumSelectionCharacters)
                { ReadingNotice("Select between 1 and 4,000 characters on the page, then try Translate selected text again."); return; }
                source = text;
            }
            if (!Current()) return;
            CloseAllPopups();
            var dialog = new TranslationConsentWindow(this, source, selection, tab.IsPrivate);
            translationConsentWindow = dialog;
            try
            {
                if (dialog.ShowDialog() != true || dialog.TargetLanguage is not { } language || !Current()) return;
                AddTab(TranslationRequest.Create(source, language, selection), isPrivate: tab.IsPrivate);
            }
            finally { if (ReferenceEquals(translationConsentWindow, dialog)) translationConsentWindow = null; }
        }
        catch (Exception error) when (IsPageScriptFailure(error))
        { if (Current()) ReadingNotice("Translation could not be opened. Let the source page finish loading and try again."); }
        finally { translationPending = false; }
    }
    internal void DisposeReadingLibrary()
    {
        readingLibraryWindow?.Close(); readingLibraryWindow = null;
        translationConsentWindow?.Close(); translationConsentWindow = null;
    }
    private void ReadingNotice(string message) => CorionMessageBox.Show(this, message, "Corion reading and translation", MessageBoxButton.OK, MessageBoxImage.Information);
}
