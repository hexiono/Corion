using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>
/// Corion in your language (4.30). English text is the key; Pages/lang/{code}.json holds the translation.
/// Anything without a translation stays English, so a missing line never breaks a screen.
/// </summary>
internal static class UiText
{
    internal static readonly (string Code, string Name)[] Languages = [("en", "English"), ("bs", "Bosanski"), ("de", "Deutsch"), ("es", "Español")];
    private static readonly object gate = new();
    private static Dictionary<string, Dictionary<string, string>>? dictionaries;
    private static Dictionary<string, string> reverse = new(StringComparer.Ordinal);
    private static string language = "en";
    private static bool hooksInstalled;

    internal static string Language => language;
    internal static bool IsSupported(string? code) => Languages.Any(item => item.Code == code);

    private static void EnsureLoaded()
    {
        if (dictionaries is not null) return;
        lock (gate)
        {
            if (dictionaries is not null) return;
            var loaded = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal) { ["en"] = new(StringComparer.Ordinal) };
            var back = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (code, _) in Languages.Skip(1))
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    var path = Path.Combine(AppContext.BaseDirectory, "Pages", "lang", code + ".json");
                    if (File.Exists(path) && new FileInfo(path).Length < 2 * 1024 * 1024)
                        foreach (var (english, translated) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [])
                            if (!string.IsNullOrWhiteSpace(english) && !string.IsNullOrWhiteSpace(translated))
                            { map[Normalize(english)] = translated.Trim(); back.TryAdd(Normalize(translated), Normalize(english)); }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                { CrashLog.Write("Language file skipped: " + code, error); }
                loaded[code] = map;
            }
            reverse = back;
            dictionaries = loaded;
        }
    }

    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Translates English (or text already shown in another Corion language) into the current language.</summary>
    internal static string T(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        EnsureLoaded();
        var key = Normalize(text);
        var english = reverse.TryGetValue(key, out var original) ? original : key;
        if (language != "en" && dictionaries![language].TryGetValue(english, out var translated)) return translated;
        return reverse.ContainsKey(key) ? english : text;
    }

    internal static bool Set(string? code)
    {
        if (!IsSupported(code)) code = "en";
        EnsureLoaded();
        if (code == language) return false;
        language = code!;
        return true;
    }

    /// <summary>Script for Corion's own pages: translates text, titles and placeholders, and keeps up with new content.</summary>
    internal static string PageScript()
    {
        EnsureLoaded();
        var map = JsonSerializer.Serialize(dictionaries![language]);
        var back = JsonSerializer.Serialize(reverse);
        return "(function(map,reverse,lang){'use strict';" +
            "const norm=s=>String(s).replace(/\\s+/g,' ').trim();" +
            "window.__corionI18n={map,reverse,lang};document.documentElement.lang=lang;" +
            "const tr=s=>{const i=window.__corionI18n,k=norm(s);if(!k)return null;const en=i.reverse[k]||k;const out=i.map[en]||en;return out===k?null:out;};" +
            "const text=n=>{const v=n.nodeValue,r=tr(v);if(r!=null)n.nodeValue=v.match(/^\\s*/)[0]+r+v.match(/\\s*$/)[0];};" +
            "const attrs=e=>{for(const a of ['title','placeholder','aria-label']){if(e.hasAttribute&&e.hasAttribute(a)){const r=tr(e.getAttribute(a));if(r!=null)e.setAttribute(a,r);}}};" +
            "const skip=n=>n&&/^(SCRIPT|STYLE|TEXTAREA)$/.test(n.nodeName);" +
            "const walk=root=>{if(!root)return;if(root.nodeType===3){if(!skip(root.parentNode))text(root);return;}if(root.nodeType===1)attrs(root);if(root.nodeType!==1&&root.nodeType!==9&&root.nodeType!==11)return;" +
            "const w=document.createTreeWalker(root,NodeFilter.SHOW_ELEMENT|NodeFilter.SHOW_TEXT);let n;while((n=w.nextNode())){if(n.nodeType===3){if(!skip(n.parentNode))text(n);}else attrs(n);}};" +
            "walk(document.documentElement);const t=tr(document.title);if(t!=null)document.title=t;" +
            "if(!window.__corionI18nObserver){window.__corionI18nObserver=new MutationObserver(ms=>{for(const m of ms){if(m.type==='characterData'){if(!skip(m.target.parentNode))text(m.target);}" +
            "else if(m.type==='attributes')attrs(m.target);else for(const n of m.addedNodes)walk(n);}});" +
            "window.__corionI18nObserver.observe(document.documentElement,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['title','placeholder','aria-label']});}" +
            "})(" + map + "," + back + "," + JsonSerializer.Serialize(language) + ");";
    }

    // ---- Native WPF windows, menus and tooltips ----

    internal static void InstallHooks()
    {
        if (hooksInstalled) return;
        hooksInstalled = true;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) => TranslateItems((ItemsControl)sender)));
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((sender, _) => TranslateItems((ItemsControl)sender)));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((sender, _) =>
        { if (sender is ToolTip { Content: string content } tip) tip.Content = T(content); }));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => TranslateTree((DependencyObject)sender)));
    }

    private static void TranslateItems(ItemsControl menu)
    {
        foreach (var item in menu.Items)
            if (item is HeaderedItemsControl { Header: string header } entry && !BindingOperations.IsDataBound(entry, HeaderedItemsControl.HeaderProperty))
            {
                entry.Header = T(header);
                if (entry.Items.Count > 0) TranslateItems(entry);
            }
    }

    internal static void TranslateTree(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0 && seen.Count < 20000)
        {
            var node = pending.Pop();
            if (!seen.Add(node)) continue;
            switch (node)
            {
                case TextBlock block when !BindingOperations.IsDataBound(block, TextBlock.TextProperty) && block.Inlines.Count <= 1 && !string.IsNullOrWhiteSpace(block.Text):
                    var translated = T(block.Text); if (translated != block.Text) block.Text = translated; break;
                case HeaderedItemsControl { Header: string header } headered when !BindingOperations.IsDataBound(headered, HeaderedItemsControl.HeaderProperty):
                    headered.Header = T(header); break;
                case ContentControl { Content: string content } control and not Window and not ToolTip when !BindingOperations.IsDataBound(control, ContentControl.ContentProperty):
                    control.Content = T(content); break;
            }
            if (node is FrameworkElement { ToolTip: string tip } element) element.ToolTip = T(tip);
            if (node is FrameworkElement named && AutomationProperties.GetName(named) is { Length: > 0 } name && !BindingOperations.IsDataBound(named, AutomationProperties.NameProperty))
            { var spoken = T(name); if (spoken != name) AutomationProperties.SetName(named, spoken); }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) pending.Push(child);
            if (node is Visual or System.Windows.Media.Media3D.Visual3D)
                for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++) pending.Push(VisualTreeHelper.GetChild(node, index));
        }
    }
}
