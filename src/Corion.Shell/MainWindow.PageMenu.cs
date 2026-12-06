using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using CefSharp;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The page right-click menu drawn by Corion instead of Chromium's plain native one, in the app menu's
/// style (rounded panel, shadow, an icon on each row, shortcuts on the right). The items, their order and
/// what they do still come from Chromium's menu model (plus Corion's own additions); picking a row hands
/// the command id back to Chromium through the callback, so every action behaves exactly as before.
/// </summary>
public partial class MainWindow
{
    internal sealed record PageMenuEntry(MenuItemType Type, CefMenuCommand Command, string Label, bool Enabled, bool Checked, IReadOnlyList<PageMenuEntry> Children);

    internal static IReadOnlyList<PageMenuEntry> ReadPageMenu(IMenuModel model, int depth = 0)
    {
        var entries = new List<PageMenuEntry>();
        for (var index = 0; index < model.Count; index++)
        {
            var type = model.GetTypeAt(index);
            var children = type == MenuItemType.SubMenu && depth < 3 && model.GetSubMenuAt(index) is { } sub ? ReadPageMenu(sub, depth + 1) : [];
            entries.Add(new PageMenuEntry(type, model.GetCommandIdAt(index), model.GetLabelAt(index) ?? "", model.IsEnabledAt(index), model.IsCheckedAt(index), children));
        }
        // No leading, trailing or doubled separators.
        var tidy = new List<PageMenuEntry>();
        foreach (var entry in entries)
        {
            if (entry.Type == MenuItemType.Separator && (tidy.Count == 0 || tidy[^1].Type == MenuItemType.Separator)) continue;
            tidy.Add(entry);
        }
        while (tidy.Count > 0 && tidy[^1].Type == MenuItemType.Separator) tidy.RemoveAt(tidy.Count - 1);
        return tidy;
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);

    /// <summary>Shows the menu at the pointer. Exactly one of continueWith / cancel runs.</summary>
    internal void ShowPageMenu(IReadOnlyList<PageMenuEntry> entries, Action<CefMenuCommand> continueWith, Action cancel)
    {
        var settled = false;
        void Finish(CefMenuCommand? command)
        {
            if (settled) return;
            settled = true;
            try { if (command is { } chosen) continueWith(chosen); else cancel(); }
            catch (Exception error) { CrashLog.Write("Page menu callback failed", error); }
        }
        if (closed || entries.Count == 0) { Finish(null); return; }
        try
        {
            var menu = new ContextMenu { Style = (Style)FindResource("AppMenuStyle"), Placement = PlacementMode.AbsolutePoint, PlacementTarget = this };
            CefMenuCommand? picked = null;
            void Fill(ItemsControl parent, IReadOnlyList<PageMenuEntry> list)
            {
                foreach (var entry in list)
                {
                    if (entry.Type == MenuItemType.Separator) { Separate(parent); continue; }
                    var label = PageMenuLabel(entry.Label);
                    if (label.Length == 0) continue;
                    var item = new MenuItem
                    {
                        Header = label, IsEnabled = entry.Enabled, Style = (Style)FindResource("AppMenuItemStyle"),
                        Icon = MenuIcon(PageMenuIcon(entry.Command, entry.Label)),
                        InputGestureText = PageMenuGesture(entry.Command),
                    };
                    if (entry.Checked) item.Icon = CheckMark();
                    if (entry.Type == MenuItemType.SubMenu) Fill(item, entry.Children);
                    else
                    {
                        var command = entry.Command;
                        item.Click += (_, _) => { picked = command; menu.IsOpen = false; };
                    }
                    parent.Items.Add(item);
                }
            }
            Fill(menu, entries);
            menu.Closed += (_, _) => Dispatcher.BeginInvoke(() => Finish(picked));
            if (GetCursorPos(out var cursor) && PresentationSource.FromVisual(this) is { CompositionTarget: { } target })
            {
                var point = target.TransformFromDevice.Transform(new Point(cursor.X, cursor.Y));
                menu.HorizontalOffset = point.X + 2; menu.VerticalOffset = point.Y + 2;
            }
            else menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
        catch (Exception error)
        {
            CrashLog.Write("Page menu could not be shown", error);
            Finish(null);
        }
    }

    private Path CheckMark()
    {
        var path = new Path { Data = Geometry.Parse("M3,8.5 L6.5,12 L13,4.5"), Width = 16, Height = 16, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "ChromeText");
        return path;
    }

    /// <summary>Chromium labels use &amp; for access keys; WPF uses _ (and a literal _ must be doubled).</summary>
    private static string PageMenuLabel(string label)
    {
        var text = label.Replace("_", "__", StringComparison.Ordinal).Replace("&&", "\u0001", StringComparison.Ordinal)
            .Replace("&", "_", StringComparison.Ordinal).Replace("\u0001", "&", StringComparison.Ordinal);
        return text.Trim();
    }

    private static string PageMenuGesture(CefMenuCommand command) => command switch
    {
        CefMenuCommand.Back => "Alt+Left",
        CefMenuCommand.Forward => "Alt+Right",
        CefMenuCommand.Reload => "Ctrl+R",
        CefMenuCommand.ReloadNoCache => "Ctrl+Shift+R",
        CefMenuCommand.Undo => "Ctrl+Z",
        CefMenuCommand.Redo => "Ctrl+Y",
        CefMenuCommand.Cut => "Ctrl+X",
        CefMenuCommand.Copy => "Ctrl+C",
        CefMenuCommand.Paste => "Ctrl+V",
        CefMenuCommand.SelectAll => "Ctrl+A",
        CefMenuCommand.Find => "Ctrl+F",
        CefMenuCommand.Print => "Ctrl+P",
        CefMenuCommand.ViewSource => "Ctrl+U",
        _ => "",
    };

    // Icons for the rows: Chromium's standard commands by id, Corion's own items by their wording.
    private static readonly Dictionary<string, string> PageMenuIcons = new(StringComparer.Ordinal)
    {
        ["back"] = "M10,3 L5,8 L10,13",
        ["forward"] = "M6,3 L11,8 L6,13",
        ["reload"] = "M13,6 A5.5,5.5 0 1 0 13.5,9 M13,2 L13,6 L9,6",
        ["stop"] = "M4,4 L12,12 M12,4 L4,12",
        ["undo"] = "M5,4 L2,7 L5,10 M2,7 L10,7 A4,4 0 0 1 10,15 L7,15",
        ["redo"] = "M11,4 L14,7 L11,10 M14,7 L6,7 A4,4 0 0 0 6,15 L9,15",
        ["cut"] = "M6,4 A2,2 0 1 1 6,4.01 M6,12 A2,2 0 1 1 6,12.01 M7.5,5.5 L14,13 M7.5,10.5 L14,3",
        ["copy"] = "M5,5 L14,5 L14,14 L5,14 Z M2,11 L2,2 L11,2",
        ["paste"] = "M5,3 L3,3 L3,15 L13,15 L13,3 L11,3 M5.5,1.5 L10.5,1.5 L10.5,4.5 L5.5,4.5 Z",
        ["delete"] = "M3,4.5 L13,4.5 M6.5,4.5 L6.5,2.5 L9.5,2.5 L9.5,4.5 M4.5,4.5 L5.3,14 L10.7,14 L11.5,4.5",
        ["selectall"] = "M2,2 L14,2 L14,14 L2,14 Z M5,8 L7,10 L11,6",
        ["print"] = "M4,6 L4,1.5 L12,1.5 L12,6 M4,12 L2,12 L2,6 L14,6 L14,12 L12,12 M4,9.5 L12,9.5 L12,14.5 L4,14.5 Z",
        ["source"] = "M5.5,4 L1.5,8 L5.5,12 M10.5,4 L14.5,8 L10.5,12 M9,2.5 L7,13.5",
        ["inspect"] = "M2,2 L14,2 L14,10 M2,2 L2,14 L9,14 M9,9 L15,11 L12,12 L11,15 Z",
        ["link"] = "M7,9 A3,3 0 0 0 11.5,9.5 L13.5,7.5 A3,3 0 0 0 9,3 L8,4 M9,7 A3,3 0 0 0 4.5,6.5 L2.5,8.5 A3,3 0 0 0 7,13 L8,12",
        ["newtab"] = "M2,3 L14,3 L14,13 L2,13 Z M2,6 L14,6 M8,8 L8,12 M6,10 L10,10",
        ["window"] = "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M1.5,5.5 L14.5,5.5",
        ["save"] = "M8,1.5 L8,10.5 M4.5,7 L8,10.5 L11.5,7 M2,12 L2,14.5 L14,14.5 L14,12",
        ["image"] = "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M1.5,11 L5.5,7 L9,10.5 L11,8.5 L14.5,12 M11,5.5 A1,1 0 1 1 11,5.51",
        ["search"] = "M11,6.5 A4.5,4.5 0 1 1 2,6.5 A4.5,4.5 0 1 1 11,6.5 M10,10 L14.5,14.5",
        ["translate"] = "M1.5,3 L8.5,3 M5,1.5 L5,3 M3,3 C3.5,7 6,9.5 8.5,10.5 M7,3 C6.5,7 4,9.5 1.5,10.5 M9,15 L11.5,8 L14,15 M10,12.5 L13,12.5",
        ["screenshot"] = "M1.5,5 L1.5,2 L4.5,2 M11.5,2 L14.5,2 L14.5,5 M14.5,11 L14.5,14 L11.5,14 M4.5,14 L1.5,14 L1.5,11 M5,8 A3,3 0 1 1 11,8 A3,3 0 1 1 5,8",
        ["clean"] = "M7,9 A3,3 0 0 0 11.5,9.5 L13.5,7.5 A3,3 0 0 0 9,3 L8,4 M9,7 A3,3 0 0 0 4.5,6.5 L2.5,8.5 A3,3 0 0 0 7,13 L8,12 M12,12 L15,15",
        ["panel"] = "M1.5,2.5 L14.5,2.5 L14.5,13.5 L1.5,13.5 Z M10,2.5 L10,13.5",
        ["phone"] = "M4.5,1 L11.5,1 L11.5,15 L4.5,15 Z M7,12.5 L9,12.5",
        ["note"] = "M3,1.5 L10,1.5 L13,4.5 L13,14.5 L3,14.5 Z M10,1.5 L10,4.5 L13,4.5 M5.5,8 L10.5,8 M5.5,11 L9,11",
        ["watch"] = "M1,8 C3,4 13,4 15,8 C13,12 3,12 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8",
        ["fact"] = "M8,1.5 L14,4 L14,8 C14,11.5 11,14 8,14.5 C5,14 2,11.5 2,8 L2,4 Z M5.5,8 L7.3,9.8 L10.5,6.5",
        ["player"] = "M1.5,3 L14.5,3 L14.5,12 L1.5,12 Z M6.5,5.5 L10.5,7.5 L6.5,9.5 Z M4,14.5 L12,14.5",
        ["rescue"] = "M2,3 L14,3 L14,13 L2,13 Z M4.5,6.5 L11.5,6.5 M4.5,9.5 L8.5,9.5",
        ["brush"] = "M14.5,1.5 L7,9 M7,9 C5,8 2.5,9 2.5,11.5 C2.5,13 1.5,14 1,14.5 C4,15 7.5,14 7,9",
        ["dot"] = "M8,7 A1,1 0 1 1 8,7.01",
    };

    private static string PageMenuIcon(CefMenuCommand command, string label)
    {
        var key = command switch
        {
            // Chrome-runtime Back/Forward use Chrome's ids (IDC_BACK / IDC_FORWARD), which showed an empty circle.
            CefMenuCommand.Back or (CefMenuCommand)33000 => "back", CefMenuCommand.Forward or (CefMenuCommand)33001 => "forward",
            CefMenuCommand.Reload or CefMenuCommand.ReloadNoCache => "reload", CefMenuCommand.StopLoad => "stop",
            CefMenuCommand.Undo => "undo", CefMenuCommand.Redo => "redo", CefMenuCommand.Cut => "cut", CefMenuCommand.Copy => "copy",
            CefMenuCommand.Paste => "paste", CefMenuCommand.Delete => "delete", CefMenuCommand.SelectAll => "selectall",
            CefMenuCommand.Find => "search", CefMenuCommand.Print => "print", CefMenuCommand.ViewSource => "source",
            _ => null,
        };
        if (key is null)
        {
            var text = label.Replace("&", "", StringComparison.Ordinal).ToLowerInvariant();
            key = text switch
            {
                _ when text.Contains("clean") => "clean",
                _ when text.Contains("inspect") => "inspect",
                _ when text.Contains("screenshot") => "screenshot",
                _ when text.Contains("panel") || text.Contains("side page") => "panel",
                _ when text.Contains("phone") => "phone",
                _ when text.Contains("note") => "note",
                _ when text.Contains("watch") => "watch",
                _ when text.Contains("fact") => "fact",
                _ when text.Contains("player") || text.Contains("media") => "player",
                _ when text.Contains("rescue") => "rescue",
                _ when text.Contains("customi") => "brush",
                _ when text.Contains("translate") => "translate",
                _ when text.Contains("new tab") => "newtab",
                _ when text.Contains("window") => "window",
                _ when text.Contains("image") || text.Contains("picture") => "image",
                _ when text.Contains("save") || text.Contains("download") => "save",
                _ when text.Contains("search") || text.Contains("look up") => "search",
                _ when text.Contains("link") || text.Contains("address") => "link",
                _ when text.Contains("copy") => "copy",
                _ when text.Contains("print") => "print",
                _ when text.Contains("source") => "source",
                _ when text.Contains("reload") => "reload",
                _ => "dot",
            };
        }
        return "page:" + key;
    }
}
