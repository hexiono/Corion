using System.IO;
using System.Text.Json;
using System.Windows;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

public partial class MainWindow
{
    private static string ReaderPageAddress => new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "reader.html")).AbsoluteUri;
    private static readonly Lazy<Task<string>> ReadabilitySource = new(() => Task.Run(() =>
    {
        using var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("Corion.Reader.Readability.js") ??
            throw new FileNotFoundException("The bundled article extractor is missing.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }));
    private bool IsReaderPage(string? address) => SameLocalPage(address, ReaderPageAddress);
    private bool CanExtractReader() => CanUsePageTools(activeTab) && activeTab is { ReaderExtractionPending: false } tab &&
        !tab.Browser.IsLoading && tab.Browser.CorionCanRunScripts() && SiteZoomStore.SiteKey(tab.Browser.Address) is not null;

    private void RefreshReaderAvailability()
    {
        var show = activeTab is { } tab && SiteZoomStore.SiteKey(tab.Address) is not null;
        ReaderButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ReaderButton.IsEnabled = CanExtractReader();
        ReaderButton.ToolTip = activeTab?.ReaderExtractionPending == true ? "Preparing readable article…" : "Read article in Reader Mode";
    }
    private async void OpenReaderMode(object sender, RoutedEventArgs e) => await OpenReaderModeAsync();

    /// <summary>
    /// Expected failures of an optional page-script command. CefSharp reports a script timeout as
    /// <see cref="TaskCanceledException"/> and a missing V8 context or uninitialized browser as a plain
    /// <see cref="Exception"/>; letting either escape a menu command's async void handler would close
    /// the whole browser through the fatal dispatcher handler.
    /// </summary>
    internal static bool IsPageScriptFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException or
            JsonException or TimeoutException or ArgumentException or OperationCanceledException ||
        error.GetType() == typeof(Exception);

    private async Task OpenReaderModeAsync()
    {
        if (!CanExtractReader() || activeTab is not { } tab || tab.Browser is not TabWebBrowser browser) return;
        CloseAllPopups();
        var address = browser.Address;
        var navigation = browser.NativeNavigationVersion;
        var requestEpoch = ++tab.ReaderRequestEpoch;
        tab.ReaderExtractionPending = true;
        RefreshReaderAvailability();
        try
        {
            var extractor = await ReadabilitySource.Value;
            if (!IsCurrentBrowser(tab, browser) || browser.NativeNavigationVersion != navigation ||
                tab.IsBurning || tab.IsTransferring || clearingBrowsingData || browser.Address != address) return;
            var script = "(() => { if (location.href !== " + JsonSerializer.Serialize(address) + ") return null; const module = undefined;\n" +
                extractor + "\n" + ReaderExtractScript + "\n})()";
            var response = await browser.CorionEvaluateAsync(script, timeout: TimeSpan.FromSeconds(6));
            if (!IsCurrentBrowser(tab, browser) || activeTab != tab || browser.NativeNavigationVersion != navigation ||
                tab.IsBurning || tab.IsTransferring || clearingBrowsingData || browser.Address != address) return;
            if (!response.Success || response.Result is not string json || json.Length > 2 * 1024 * 1024)
            { ReaderUnavailable(); return; }
            var article = JsonSerializer.Deserialize<ReaderArticle>(json, BridgeJson);
            if (article is null || article.Blocks is null || article.Blocks.Length is 0 or > 800 ||
                article.Title is null || article.Byline is null || article.SiteName is null ||
                article.Title.Length > 512 || article.Byline.Length > 512 || article.SiteName.Length > 256 ||
                article.Blocks.Any(block => block is null || block.Text is null || block.Text.Length is 0 or > 20000 ||
                    block.Kind is not ("heading" or "paragraph" or "list" or "quote" or "code")) ||
                article.Blocks.Sum(block => block.Text.Length) > 300000)
            { ReaderUnavailable(); return; }
            var token = Guid.NewGuid().ToString("N");
            var readingTab = AddTab(ReaderPageAddress + "#" + token, isPrivate: tab.IsPrivate);
            if (readingTab is null) return;
            readingTab.ReaderArticle = article with { SourceUrl = address };
            readingTab.ReaderToken = token;
            readingTab.Title = article.Title + " — Reader";
            SaveSessionSnapshot();
        }
        catch (Exception error) when (IsPageScriptFailure(error))
        {
            // No source text/URL or renderer error payload enters the crash log.
            CrashLog.Write("Reader extraction unavailable", details: error.GetType().Name);
            if (!closed && activeTab == tab && !tab.IsBurning && browser.NativeNavigationVersion == navigation) ReaderUnavailable();
        }
        finally
        {
            if (tab.ReaderRequestEpoch == requestEpoch) tab.ReaderExtractionPending = false;
            if (!closed) RefreshReaderAvailability();
        }
    }

    private void ReaderUnavailable() => CorionMessageBox.Show(this,
        "This page does not contain a readable article yet. Let it finish loading, or try an article page with a main body of text.",
        "Corion Reader Mode", MessageBoxButton.OK, MessageBoxImage.Information);

    private void ReceiveReaderMessage(BrowserTab tab, ChromiumWebBrowser browser, string address, string type,
        IDictionary<string, object> message)
    {
        if (!IsReaderPage(address) || !message.TryGetValue("token", out var value) || value is not string token ||
            token.Length != 32 || !message.TryGetValue("documentId", out var id) || id is not string documentId ||
            documentId.Length is 0 or > 80) return;
        QueueUi(() =>
        {
            if (!IsCurrentBrowser(tab, browser) || tab.IsBurning || tab.IsTransferring || clearingBrowsingData ||
                !IsReaderPage(browser.Address) || new Uri(browser.Address).Fragment != "#" + token ||
                tab.ReaderToken != token || tab.ReaderArticle is not { } article || !browser.CorionCanRunScripts()) return;
            if (type == "corion.reader.original")
            {
                if (activeTab == tab) AddTab(article.SourceUrl, isPrivate: tab.IsPrivate);
                return;
            }
            var payload = JsonSerializer.Serialize(article, BridgeJson);
            browser.ExecuteScriptAsync("(() => { if (location.href === " + JsonSerializer.Serialize(browser.Address) +
                " && window.corionReader?.documentId === " + JsonSerializer.Serialize(documentId) +
                ") window.corionReader.render(" + payload + "); })();");
        });
    }

    private const string ReaderExtractScript = """
        if (document.getElementsByTagName('*').length > 20000) return null;
        const article = new Readability(document.cloneNode(true), { maxElemsToParse: 20000, charThreshold: 200 }).parse();
        if (!article || !article.textContent || article.textContent.length < 200) return null;
        // Template content is inert and never appended. Only text nodes cross to
        // the Reader page; no source markup, attributes, images or scripts do.
        const template = document.createElement('template');
        template.innerHTML = article.content;
        const blocks = []; let length = 0;
        const append = (kind, text) => {
          text = text.trim().slice(0, 20000);
          if (!text || blocks.length >= 800 || length + text.length > 300000) return;
          length += text.length; blocks.push({kind, text});
        };
        const walk = node => {
          if (blocks.length >= 800 || length >= 300000 || node.nodeType !== 1) return;
          const tag = node.tagName;
          if (/^(SCRIPT|STYLE|IFRAME|FORM|INPUT|BUTTON|NOSCRIPT)$/.test(tag)) return;
          if (/^H[1-6]$/.test(tag)) { append('heading', node.textContent); return; }
          if (/^(P|LI|PRE|BLOCKQUOTE)$/.test(tag)) {
            append(tag === 'LI' ? 'list' : tag === 'PRE' ? 'code' : tag === 'BLOCKQUOTE' ? 'quote' : 'paragraph', node.textContent);
            return;
          }
          if (tag === 'TABLE') {
            append('code', Array.from(node.querySelectorAll('tr'), row => Array.from(row.cells, cell => cell.textContent.trim()).join(' | ')).join('\n'));
            return;
          }
          for (const child of node.children) walk(child);
        };
        for (const node of template.content.children) walk(node);
        if (!blocks.length) append('paragraph', article.textContent);
        if (!blocks.length) return null;
        return JSON.stringify({sourceUrl: '', title: (article.title || document.title || 'Article').slice(0,512),
          byline: (article.byline || '').slice(0,512), siteName: (article.siteName || '').slice(0,256), blocks});
        """;
}
