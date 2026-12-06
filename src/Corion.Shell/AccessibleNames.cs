using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>
/// Gives every unnamed interactive control a screen-reader name (UI/UX report:
/// "Control has no accessible name" for popup text fields, menu rows and buttons).
/// Explicit AutomationProperties.Name always wins; this only fills gaps, from the
/// control's own visible text, tooltip or the label next to it.
/// </summary>
internal static class AccessibleNames
{
    private static bool installed;

    internal static void Install()
    {
        if (installed) return;
        installed = true;
        foreach (var type in new[] { typeof(TextBox), typeof(PasswordBox), typeof(ButtonBase), typeof(MenuItem), typeof(ComboBox) })
            EventManager.RegisterClassHandler(type, FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
    }

    private static void OnLoaded(object sender, RoutedEventArgs _)
    {
        if (sender is not FrameworkElement element) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(element)) ||
                AutomationProperties.GetLabeledBy(element) is not null) return;
            var name = Describe(element);
            if (!string.IsNullOrWhiteSpace(name)) AutomationProperties.SetName(element, UiText.T(name.Trim()));
        }
        catch (InvalidOperationException) { /* element left the tree while loading */ }
    }

    private static string? Describe(FrameworkElement element)
    {
        // A ToggleButton/CheckBox/Button with plain text content already reads it; only fill the gap otherwise.
        if (element is ContentControl { Content: string { Length: > 0 } text } && element is not MenuItem) return text;
        if (element is HeaderedItemsControl { Header: string { Length: > 0 } header }) return header;
        if (element.ToolTip is string { Length: > 0 } tip) return tip;
        if (element.ToolTip is ToolTip { Content: string { Length: > 0 } tipText }) return tipText;
        if (element is MenuItem { Header: DependencyObject headerVisual } && FirstText(headerVisual) is { } headerText) return headerText;
        if (element is ButtonBase && FirstText(element) is { } buttonText) return buttonText;
        if (element is TextBox or PasswordBox or ComboBox)
        {
            if (element.Tag is string { Length: > 0 } hint) return hint;
            if (FirstText(element) is { } placeholder) return placeholder; // placeholder TextBlock inside the template
            if (NeighbourLabel(element) is { } label) return label;
            return element is ComboBox ? "Choice" : "Text field";
        }
        return null;
    }

    /// <summary>First non-empty TextBlock text inside the element (visual tree, small depth).</summary>
    private static string? FirstText(DependencyObject root)
    {
        var pending = new Queue<(DependencyObject Node, int Depth)>();
        pending.Enqueue((root, 0));
        while (pending.Count > 0)
        {
            var (node, depth) = pending.Dequeue();
            if (node is TextBlock { Text: { Length: > 0 } text } && !string.IsNullOrWhiteSpace(text) && text.Length < 120) return text;
            if (depth >= 8 || node is not Visual) continue;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                pending.Enqueue((VisualTreeHelper.GetChild(node, index), depth + 1));
        }
        return null;
    }

    /// <summary>A TextBlock directly before the field in the same panel (label above or beside it).</summary>
    private static string? NeighbourLabel(FrameworkElement element)
    {
        if (element.Parent is not Panel panel) return null;
        var index = panel.Children.IndexOf(element);
        for (var i = index - 1; i >= 0 && i >= index - 2; i--)
            if (panel.Children[i] is TextBlock { Text: { Length: > 0 } text } && text.Length < 120) return text;
        return null;
    }
}
