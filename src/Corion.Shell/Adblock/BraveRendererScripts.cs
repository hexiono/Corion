using System.Text.Json;

namespace Corion.Shell;

/// <summary>
/// Trusted renderer templates. Filter selectors and procedural arguments remain
/// JSON data, never JavaScript source. Only the native engine's assembled, trusted
/// resource scriptlets are executed as JavaScript in the page world.
/// </summary>
internal static class BraveRendererScripts
{
    internal static string[] BoundedSelectors(IEnumerable<string> selectors)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var length = 0;
        foreach (var selector in selectors)
        {
            if (string.IsNullOrWhiteSpace(selector) || selector.Length > 4096 || !seen.Add(selector)) continue;
            if (result.Count >= 12000 || length + selector.Length > 1024 * 1024) break;
            result.Add(selector);
            length += selector.Length;
        }
        return result.ToArray();
    }

    internal static string Scriptlets(string url, string topUrl, string sentinel, string injectedScript)
    {
        // An exact document URL is essential. A hostname-only/global script would
        // apply the wrong exceptions to another document or to Shield-off reloads.
        return "(() => { const clean = value => String(value).split('#')[0]; if (clean(location.href) !== " +
            JsonSerializer.Serialize(url) + ") return; try { if (clean(top.location.href) !== " +
            JsonSerializer.Serialize(topUrl) + ") return; } catch {} const marker = " +
            JsonSerializer.Serialize(sentinel) + "; if (Object.prototype.hasOwnProperty.call(globalThis, marker)) return; " +
            "Object.defineProperty(globalThis, marker, { value: true }); try {\n" + injectedScript + "\n} catch {} })();";
    }

    internal static string Cosmetics(string url, string topUrl, string binding, string receiver, CosmeticRules rules)
    {
        var configuration = new
        {
            url, topUrl, binding, receiver,
            hide = BoundedSelectors(rules.HideSelectors),
            generichide = rules.Generichide,
            procedures = ParseProcedures(rules.ProceduralActions)
        };
        return CosmeticsTemplate.Replace("__CORION_CONFIGURATION__", JsonSerializer.Serialize(configuration), StringComparison.Ordinal);
    }

    // Brave adblock-rust's ProceduralOrActionFilter JSON consists of a selector
    // array and an optional action, each using {"type": kebab-case, "arg": ...}.
    // Source: brave/adblock-rust src/filters/cosmetic.rs. This deliberately small
    // interpreter supports CSS, literal text/path, minimum text length, upward,
    // and remove/style/remove-attr/remove-class. Regex, XPath, matches-attr and
    // computed-style tasks fail open; no untrusted regex/code evaluator is used.
    private static RendererProcedure[] ParseProcedures(JsonElement[] values)
    {
        var result = new List<RendererProcedure>();
        foreach (var value in values.Take(128))
        {
            if (result.Count >= 64) break;
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("selector", out var selector) ||
                selector.ValueKind != JsonValueKind.Array || selector.GetArrayLength() is 0 or > 12) continue;
            var operators = new List<RendererOperator>();
            var supported = true;
            foreach (var step in selector.EnumerateArray())
            {
                if (!TryOperator(step, out var operation) || operation.type is not
                    ("css-selector" or "has-text" or "matches-path" or "min-text-length" or "upward"))
                { supported = false; break; }
                if (operation.type is "has-text" or "matches-path" && LooksLikeRegex(operation.arg))
                { supported = false; break; }
                if (operation.type == "min-text-length" && (!int.TryParse(operation.arg, out var minimum) || minimum < 0 || minimum > 100000))
                { supported = false; break; }
                if (operation.type == "upward" && int.TryParse(operation.arg, out var distance) && distance is < 1 or > 32)
                { supported = false; break; }
                operators.Add(operation);
            }
            if (!supported || operators.Count == 0 || operators[0].type != "css-selector") continue;
            var action = new RendererOperator("hide", string.Empty);
            if (value.TryGetProperty("action", out var rawAction) && rawAction.ValueKind != JsonValueKind.Null)
            {
                if (!TryOperator(rawAction, out action, allowEmptyArgument: true) || action.type is not
                    ("remove" or "style" or "remove-attr" or "remove-class")) continue;
                if (action.type == "style" && (action.arg.Contains('{') || action.arg.Contains('}') || action.arg.Contains('@') ||
                    action.arg.Contains("url(", StringComparison.OrdinalIgnoreCase) || action.arg.Contains("expression", StringComparison.OrdinalIgnoreCase))) continue;
                if (action.type is "remove-attr" or "remove-class" && (action.arg.Length is 0 or > 256 ||
                    action.arg.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) ||
                    action.arg.StartsWith('/') || action.arg.StartsWith('"') || action.arg.StartsWith('\''))) continue;
            }
            result.Add(new(operators.ToArray(), action));
        }
        return result.ToArray();
    }

    private static bool LooksLikeRegex(string value) => value.StartsWith('/') && value.LastIndexOf('/') > 0;

    private static bool TryOperator(JsonElement value, out RendererOperator operation, bool allowEmptyArgument = false)
    {
        operation = new(string.Empty, string.Empty);
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return false;
        var name = type.GetString();
        if (string.IsNullOrEmpty(name) || name.Length > 40) return false;
        var argument = string.Empty;
        if (value.TryGetProperty("arg", out var arg))
        {
            if (arg.ValueKind != JsonValueKind.String) return false;
            argument = arg.GetString() ?? string.Empty;
        }
        if ((!allowEmptyArgument && argument.Length == 0) || argument.Length > 4096) return false;
        operation = new(name, argument);
        return true;
    }

    // Lowercase property names intentionally match the renderer JSON contract.
    private sealed record RendererOperator(string type, string arg);
    private sealed record RendererProcedure(RendererOperator[] selector, RendererOperator action);

    private const string CosmeticsTemplate = """
        (() => {
          'use strict';
          const c = __CORION_CONFIGURATION__;
          const clean = value => String(value).split('#')[0];
          if (clean(location.href) !== c.url) return;
          try { if (clean(top.location.href) !== c.topUrl) return; } catch {}
          if (Object.prototype.hasOwnProperty.call(globalThis, c.receiver)) return;
          const tokenLimit = 16384, batchLimit = 256, queueLimit = 128;
          const classes = new Set(), ids = new Set(), pendingClasses = new Set(), pendingIds = new Set();
          const seenSelectors = new Set(), scanQueue = [];
          let sheet = null, style = null, timer = 0, alive = true, inFlight = 0, sequence = 0, ackTimer = 0;
          let generic = !c.generichide, initialStylesAdded = false;
          let procedureDirty = true, lastProcedure = -1000;
          const isOwnNode = node => node === style;
          const attachSheet = () => {
            if (sheet) return true;
            try {
              const created = new CSSStyleSheet();
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, created];
              sheet = created;
              return true;
            } catch {}
            if (!document.documentElement) return false;
            try {
              style = document.createElement('style');
              style.dataset.corionShield = 'cosmetic';
              (document.head || document.documentElement).appendChild(style);
              sheet = style.sheet;
              return !!sheet;
            } catch { return false; }
          };
          const addStyle = (selector, declaration) => {
            if (typeof selector !== 'string' || selector.length > 4096 || !selector || !sheet) return;
            const key = selector + '\n' + declaration;
            if (seenSelectors.has(key) || seenSelectors.size >= 16000) return;
            try {
              sheet.insertRule(selector + '{' + declaration + '}', sheet.cssRules.length);
              seenSelectors.add(key);
            } catch {}
          };
          const addHide = selectors => {
            if (!Array.isArray(selectors)) return;
            for (const selector of selectors.slice(0, 12000)) addStyle(selector, 'display:none !important;');
          };
          const addInitialStyles = () => {
            if (initialStylesAdded || !attachSheet()) return;
            initialStylesAdded = true;
            addHide(c.hide);
            for (const procedure of c.procedures)
              if (procedure.selector.length === 1 && procedure.action.type === 'style')
                addStyle(procedure.selector[0].arg, procedure.action.arg);
          };
          const schedule = (delay = 240) => {
            if (!alive || timer) return;
            timer = setTimeout(flush, delay);
          };
          const remember = (token, seen, pending) => {
            if (typeof token !== 'string' || token.length === 0 || token.length > 256 || /\s/.test(token) || seen.size >= tokenLimit || seen.has(token)) return;
            seen.add(token);
            pending.add(token);
          };
          const inspect = node => {
            if (!(node instanceof Element) || isOwnNode(node)) return;
            remember(node.id, ids, pendingIds);
            let count = 0;
            for (const name of node.classList) { remember(name, classes, pendingClasses); if (++count >= 64) break; }
          };
          const queue = (node, selfOnly = false) => {
            if (!generic || scanQueue.length >= queueLimit || !node || isOwnNode(node)) return;
            if (node.nodeType !== 1 && node !== document) return;
            scanQueue.push({ root: node, walker: null, first: true, selfOnly });
          };
          const scan = () => {
            const deadline = performance.now() + 6;
            let examined = 0;
            while (scanQueue.length && examined < 800 && performance.now() < deadline) {
              const entry = scanQueue[0];
              if (entry.root !== document && !entry.root.isConnected) { scanQueue.shift(); continue; }
              if (!entry.walker && !entry.selfOnly) entry.walker = document.createTreeWalker(entry.root, NodeFilter.SHOW_ELEMENT);
              let node;
              if (entry.first) { entry.first = false; node = entry.root; }
              else node = entry.selfOnly ? null : entry.walker.nextNode();
              if (!node) { scanQueue.shift(); continue; }
              inspect(node);
              examined++;
            }
          };
          const take = pending => {
            const batch = [];
            for (const token of pending) { batch.push(token); pending.delete(token); if (batch.length >= batchLimit) break; }
            return batch;
          };
          const send = () => {
            if (!generic || inFlight || (!pendingClasses.size && !pendingIds.size)) return;
            const binding = globalThis[c.binding];
            if (typeof binding !== 'function') {
              generic = false; pendingClasses.clear(); pendingIds.clear(); scanQueue.length = 0;
              return;
            }
            const message = { sequence: ++sequence, classes: take(pendingClasses), ids: take(pendingIds) };
            inFlight = message.sequence;
            try { binding(JSON.stringify(message)); }
            catch { inFlight = 0; return; }
            // A rejected/stale context cannot leave the mutation pipeline locked.
            // No frame polling or animation-frame loop is used while waiting.
            ackTimer = setTimeout(() => { inFlight = 0; ackTimer = 0; if (pendingClasses.size || pendingIds.size) schedule(); }, 4000);
          };
          const receiver = Object.freeze({ accept: (number, selectors) => {
            if (!alive || number !== inFlight || !Array.isArray(selectors)) return;
            clearTimeout(ackTimer); ackTimer = 0; inFlight = 0;
            if (attachSheet()) addHide(selectors);
            if (pendingClasses.size || pendingIds.size || scanQueue.length) schedule();
          } });
          Object.defineProperty(globalThis, c.receiver, { value: receiver });
          const css = (root, selector) => {
            try { return Array.from(root.querySelectorAll(selector)).slice(0, 2000); } catch { return null; }
          };
          const text = node => (node.textContent || '').slice(0, 100000);
          const select = operators => {
            let nodes = [document];
            for (let index = 0; index < operators.length; index++) {
              const op = operators[index], next = [];
              if (op.type === 'css-selector') {
                for (const node of nodes) {
                  const selected = css(node, index === 0 ? op.arg : ':scope ' + op.arg);
                  if (selected === null) return null;
                  next.push(...selected);
                  if (next.length >= 2000) break;
                }
              } else if (op.type === 'has-text') {
                for (const node of nodes) if (text(node).includes(op.arg)) next.push(node);
              } else if (op.type === 'min-text-length') {
                const minimum = Number(op.arg);
                for (const node of nodes) if (text(node).length >= minimum) next.push(node);
              } else if (op.type === 'matches-path') {
                if ((location.pathname + location.search).includes(op.arg)) next.push(...nodes);
              } else if (op.type === 'upward') {
                const number = /^\d+$/.test(op.arg) ? Number(op.arg) : 0;
                for (const node of nodes) {
                  let parent = node.parentElement;
                  if (number) { for (let count = 1; parent && count < number; count++) parent = parent.parentElement; }
                  else { try { parent = parent && parent.closest(op.arg); } catch { return null; } }
                  if (parent) next.push(parent);
                }
              } else return null;
              nodes = [...new Set(next)].slice(0, 2000);
              if (!nodes.length) break;
            }
            return nodes;
          };
          const applyAction = (node, action) => {
            if (!(node instanceof Element) || !node.isConnected) return;
            if (action.type === 'hide') node.style.setProperty('display', 'none', 'important');
            else if (action.type === 'remove') node.remove();
            else if (action.type === 'remove-attr') node.removeAttribute(action.arg);
            else if (action.type === 'remove-class') node.classList.remove(action.arg);
            else if (action.type === 'style') {
              const parsed = document.createElement('span').style;
              parsed.cssText = action.arg;
              for (let index = 0; index < parsed.length; index++) {
                const name = parsed[index];
                node.style.setProperty(name, parsed.getPropertyValue(name), parsed.getPropertyPriority(name) || 'important');
              }
            }
          };
          const applyProcedures = () => {
            if (!procedureDirty || performance.now() - lastProcedure < 1000) return;
            procedureDirty = false; lastProcedure = performance.now();
            const deadline = lastProcedure + 12;
            let affected = 0;
            for (const procedure of c.procedures) {
              if (performance.now() > deadline || affected >= 2000) break;
              if (procedure.selector.length === 1 && procedure.action.type === 'style') {
                addStyle(procedure.selector[0].arg, procedure.action.arg);
                continue;
              }
              const nodes = select(procedure.selector);
              if (!nodes) continue;
              for (const node of nodes) {
                if (affected++ >= 2000 || performance.now() > deadline) break;
                try { applyAction(node, procedure.action); } catch {}
              }
            }
          };
          const flush = () => {
            timer = 0;
            if (!alive) return;
            addInitialStyles();
            scan(); applyProcedures(); send();
            if (scanQueue.length || (!inFlight && (pendingClasses.size || pendingIds.size))) schedule();
            else if (procedureDirty && c.procedures.length) schedule(1000);
          };
          // Text-only changes (live counters, "x min ago" tickers) can't add classes or ids, and only matter to
          // procedures that match text; skipping them keeps a ticking page from re-running every rule each second.
          const textProcedures = c.procedures.some(p => (p.selector || []).some(op => /text|matches/i.test(op.type || '')));
          const observer = new MutationObserver(records => {
            let count = 0, work = false;
            for (const record of records) {
              if (++count > 1000) break;
              if (isOwnNode(record.target)) continue;
              if (record.type === 'attributes') {
                queue(record.target, true); work = true;
                if (c.procedures.length) procedureDirty = true;
              } else if (record.type === 'childList') {
                let added = 0, elements = false;
                for (const node of record.addedNodes) { if (node.nodeType === 1) elements = true; queue(node); if (++added >= queueLimit) break; }
                if (elements) work = true;
                if (c.procedures.length && (elements || textProcedures || record.removedNodes.length && !record.addedNodes.length)) procedureDirty = true;
              } else if (textProcedures) procedureDirty = true;
            }
            if (work || procedureDirty) schedule();
          });
          observer.observe(document, { subtree: true, childList: true, attributes: !c.generichide || c.procedures.length > 0,
            attributeFilter: ['class','id'], characterData: c.procedures.length > 0 });
          const resume = () => { alive = true; queue(document); procedureDirty = true; schedule(0); };
          const suspend = () => { alive = false; clearTimeout(timer); clearTimeout(ackTimer); timer = 0; ackTimer = 0; inFlight = 0; };
          addEventListener('pagehide', suspend, { passive: true });
          addEventListener('pageshow', resume, { passive: true });
          addEventListener('popstate', () => { procedureDirty = true; schedule(); }, { passive: true });
          document.addEventListener('DOMContentLoaded', () => { queue(document); procedureDirty = true; schedule(0); }, { once: true });
          // Constructed stylesheets are installed immediately at document start;
          // a style element fallback waits for the first parser-created root.
          addInitialStyles();
          queue(document); schedule(0);
        })();
        """;
}
