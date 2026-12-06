using System.Text.Json;
using CefSharp;

namespace Corion.Shell;

internal interface IAnnotationAnchorResolver
{
    Task<bool> RevealAsync(PageIdentity page, QuoteAnchor anchor, CancellationToken cancellationToken);
}

/// <summary>One native browser/document operation. No tab or WPF state is read on workers.</summary>
internal sealed class AnnotationAnchorResolver(IBrowser browser, Func<PageIdentity, bool> nativeCurrent) : IAnnotationAnchorResolver
{
    internal async Task<QuoteAnchor?> CaptureAsync(PageIdentity page, string selection, CancellationToken cancellationToken)
    {
        var result = await ScanAsync(page, new { mode = "capture", selection }, cancellationToken);
        return result is null ? null : JsonSerializer.Deserialize<QuoteAnchor>(result, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
    public async Task<bool> RevealAsync(PageIdentity page, QuoteAnchor anchor, CancellationToken cancellationToken)
    {
        var key = "__corionQuote" + Guid.NewGuid().ToString("N");
        try
        {
            var result = await ScanAsync(page, new { mode = "resolve", anchor, key }, cancellationToken);
            if (result != "ready" || cancellationToken.IsCancellationRequested || !nativeCurrent(page)) return false;
            // Matching and marking are separate: a worker/native fence follows the asynchronous scan.
            var keyJson = JsonSerializer.Serialize(key);
            var response = await Task.Run(async () =>
            {
                if (!nativeCurrent(page) || cancellationToken.IsCancellationRequested) return null;
                return await browser.CorionEvaluatePromiseAsync("return (() => { const job = window[" + keyJson + "]; return job ? job.mark() : false; })();", TimeSpan.FromSeconds(2));
            }, cancellationToken);
            return response?.Success == true && response.Result is true && !cancellationToken.IsCancellationRequested && nativeCurrent(page);
        }
        finally
        {
            // An abandoned scan releases its observer and range even when matching completed after cancellation.
            try { await Task.Run(() => browser.ExecuteScriptAsync("window[" + JsonSerializer.Serialize(key) + "]?.cancel();")); }
            catch (Exception) { /* Native close/navigation can retire the renderer first. */ }
        }
    }
    private async Task<string?> ScanAsync(PageIdentity page, object request, CancellationToken cancellationToken)
    {
        if (!nativeCurrent(page)) return null;
        var options = JsonSerializer.Serialize(new { address = page.Address, request }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var response = await Task.Run(async () =>
        {
            if (!nativeCurrent(page) || cancellationToken.IsCancellationRequested) return null;
            return await browser.CorionEvaluatePromiseAsync("return (" + ScanScript + ")(" + options + ");", TimeSpan.FromSeconds(6));
        }, cancellationToken).WaitObservedAsync(TimeSpan.FromSeconds(7), cancellationToken);
        return !cancellationToken.IsCancellationRequested && nativeCurrent(page) && response?.Success == true ? response.Result as string : null;
    }

    private const string ScanScript = """
    async options => {
      if (window !== window.top || location.href !== options.address || !document.body || document.readyState === 'loading') return null;
      const request = options.request, started = performance.now();
      let changed = false, cancelled = false, observer, timer;
      const cleanup = () => { cancelled = true; observer?.disconnect(); clearTimeout(timer); if (request.key) delete window[request.key]; };
      if (request.key) window[request.key] = { cancel: cleanup };
      observer = new MutationObserver(() => { changed = true; });
      observer.observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true });
      timer = setTimeout(cleanup, 8000);
      const valid = () => !cancelled && !changed && location.href === options.address && performance.now() - started < 4500;
      const forbidden = element => !element || !!element.closest('input,textarea,select,option,button,script,style,noscript,iframe,object,embed,canvas,[contenteditable]:not([contenteditable="false"]),[hidden],[aria-hidden="true"]') || element.isContentEditable;
      const allowed = node => {
        if (forbidden(node.parentElement)) return false;
        const range = document.createRange(); range.selectNodeContents(node);
        if (!range.getClientRects().length) return false;
        const style = getComputedStyle(node.parentElement);
        return style.visibility !== 'hidden' && style.visibility !== 'collapse' && style.display !== 'none';
      };
      const selection = getSelection();
      const selected = request.mode === 'capture' && selection?.rangeCount === 1 ? selection.getRangeAt(0).cloneRange() : null;
      if (request.mode === 'capture' && (!selected || selection.toString() !== request.selection || forbidden(selected.startContainer.nodeType === 1 ? selected.startContainer : selected.startContainer.parentElement) || forbidden(selected.endContainer.nodeType === 1 ? selected.endContainer : selected.endContainer.parentElement))) { cleanup(); return null; }
      const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
      const nodes = [], pieces = []; let total = 0, visited = 0, node, boundary = true;
      try {
        while ((node = walker.nextNode())) {
          if (++visited > 12000 || !valid()) { cleanup(); return null; }
          const eligible = allowed(node);
          if (selected && selected.intersectsNode(node) && !eligible && node.textContent.length) { cleanup(); return null; }
          if (eligible && node.textContent.length) {
            // A sentinel prevents quotes from spanning excluded controls or hidden text.
            if (boundary && pieces.length) { pieces.push('\u0000'); total++; }
            const text = node.textContent;
            if (total + text.length > 2000000) { cleanup(); return null; }
            nodes.push({ node, start: total, length: text.length }); pieces.push(text); total += text.length; boundary = false;
          } else if (node.textContent.length) boundary = true;
          if (visited % 128 === 0) await new Promise(resolve => setTimeout(resolve, 0));
        }
        if (!valid()) { cleanup(); return null; }
        const text = pieces.join('');
        if (request.mode === 'capture') {
          // Position hints are used only after verifying the actual selected endpoints.
          let start = null, end = null;
          for (const item of nodes) {
            if (item.node === selected.startContainer) start = item.start + selected.startOffset;
            if (item.node === selected.endContainer) end = item.start + selected.endOffset;
          }
          if (start === null || end === null || end <= start || text.slice(start, end) !== request.selection || request.selection.length > 4000 || !valid()) { cleanup(); return null; }
          const anchor = { exact: request.selection, prefix: text.slice(Math.max(0, start - 64), start), suffix: text.slice(end, end + 64), startOffset: start };
          cleanup(); return JSON.stringify(anchor);
        }
        const anchor = request.anchor, candidates = [];
        if (!anchor?.exact || anchor.exact.length > 4000) { cleanup(); return null; }
        // Scan bounded chunks, including overlaps. Never choose the nearest repeated quote.
        for (let base = 0; base < text.length; base += 32768) {
          if (!valid()) { cleanup(); return null; }
          const chunk = text.slice(base, base + 32768 + anchor.exact.length - 1);
          let local = -1;
          while ((local = chunk.indexOf(anchor.exact, local + 1)) >= 0 && local < 32768) {
            const at = base + local, end = at + anchor.exact.length;
            if ((!anchor.prefix || text.slice(Math.max(0, at - anchor.prefix.length), at) === anchor.prefix) &&
                (!anchor.suffix || text.slice(end, end + anchor.suffix.length) === anchor.suffix)) candidates.push(at);
            if (candidates.length > 1) { cleanup(); return null; }
          }
          await new Promise(resolve => setTimeout(resolve, 0));
        }
        if (candidates.length !== 1 || !valid()) { cleanup(); return null; }
        const at = candidates[0], end = at + anchor.exact.length;
        const first = nodes.find(item => item.start <= at && item.start + item.length > at);
        const last = nodes.find(item => item.start < end && item.start + item.length >= end);
        if (!first || !last) { cleanup(); return null; }
        const range = document.createRange(); range.setStart(first.node, at - first.start); range.setEnd(last.node, end - last.start);
        // One actual text glyph locates the beginning of a passage even inside a very tall container.
        const readable = anchor.exact.search(/\S/), focusAt = at + Math.max(0, readable);
        const focus = nodes.find(item => item.start <= focusAt && item.start + item.length > focusAt);
        if (!focus) { cleanup(); return null; }
        const focusRange = document.createRange(), focusOffset = focusAt - focus.start;
        focusRange.setStart(focus.node, focusOffset);
        focusRange.setEnd(focus.node, Math.min(focus.length, focusOffset + (anchor.exact.codePointAt(Math.max(0, readable)) > 0xffff ? 2 : 1)));
        const revealRange = () => {
          const target = () => Array.from(focusRange.getClientRects()).find(rect => rect.width > 0 && rect.height > 0);
          const clips = value => /^(auto|scroll|hidden|clip|overlay)$/.test(value);
          const scrolls = value => /^(auto|scroll|hidden|overlay)$/.test(value);
          const bounds = element => {
            const rect = element.getBoundingClientRect();
            const scaleX = element.offsetWidth > 0 ? rect.width / element.offsetWidth : 1;
            const scaleY = element.offsetHeight > 0 ? rect.height / element.offsetHeight : 1;
            if (!(scaleX > 0 && scaleY > 0)) return null;
            const left = rect.left + element.clientLeft * scaleX, top = rect.top + element.clientTop * scaleY;
            return { left, top, right: left + element.clientWidth * scaleX, bottom: top + element.clientHeight * scaleY, scaleX, scaleY };
          };
          const ancestors = [];
          for (let element = focus.node.parentElement; element; element = element.parentElement) {
            if (ancestors.length >= 128 || !valid()) return false;
            if (element === document.scrollingElement) continue;
            const style = getComputedStyle(element);
            ancestors.push({ element, x: style.overflowX, y: style.overflowY });
          }
          // Work from the inner scrollport outwards; recompute range geometry after every scroll.
          for (const item of ancestors) {
            const rect = target(), box = bounds(item.element);
            if (!rect || !box || !valid()) return false;
            const left = scrolls(item.x) && item.element.scrollWidth > item.element.clientWidth
              ? ((rect.left + rect.right) / 2 - (box.left + box.right) / 2) / box.scaleX : 0;
            const top = scrolls(item.y) && item.element.scrollHeight > item.element.clientHeight
              ? ((rect.top + rect.bottom) / 2 - (box.top + box.bottom) / 2) / box.scaleY : 0;
            if (left || top) item.element.scrollBy({ left, top, behavior: 'instant' });
          }
          const viewport = () => {
            const visual = window.visualViewport;
            const left = visual?.offsetLeft ?? 0, top = visual?.offsetTop ?? 0;
            return { left, top, right: left + (visual?.width ?? document.documentElement.clientWidth),
              bottom: top + (visual?.height ?? document.documentElement.clientHeight) };
          };
          let rect = target(), view = viewport();
          if (!rect || !valid()) return false;
          window.scrollBy({ left: (rect.left + rect.right - view.left - view.right) / 2,
            top: (rect.top + rect.bottom - view.top - view.bottom) / 2, behavior: 'instant' });
          if (observer.takeRecords().length) changed = true;
          rect = target(); view = viewport();
          const insideX = box => rect.left >= box.left - 1 && rect.right <= box.right + 1;
          const insideY = box => rect.top >= box.top - 1 && rect.bottom <= box.bottom + 1;
          if (!rect || !valid() || !insideX(view) || !insideY(view)) return false;
          for (const item of ancestors) {
            const box = bounds(item.element);
            if (!box || clips(item.x) && !insideX(box) || clips(item.y) && !insideY(box)) return false;
          }
          return valid();
        };
        window[request.key] = { cancel: cleanup, mark: () => {
          if (!valid() || !first.node.isConnected || !last.node.isConnected || !globalThis.Highlight || !CSS.highlights) { cleanup(); return false; }
          try { if (!revealRange()) { cleanup(); return false; } }
          catch (_) { cleanup(); return false; }
          observer.disconnect();
          const name = 'corion' + request.key.replace(/[^a-z0-9]/gi, '');
          const style = document.createElement('style'); style.textContent = '::highlight(' + name + ') { background-color: #ffe184; color: #18212b; }';
          document.head.appendChild(style); CSS.highlights.set(name, new Highlight(range));
          setTimeout(() => { CSS.highlights.delete(name); style.remove(); }, 2500);
          cleanup(); return true;
        } };
        return 'ready';
      } catch (_) { cleanup(); return null; }
    }
    """;
}
