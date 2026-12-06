using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// Drop-in replacement for <see cref="MessageBox"/>.Show in the installer's style (painting, glass, white primary
/// button). Same overloads and results. With no visible Corion window to sit on (startup failures, shutdown)
/// it falls back to the system message box so nothing is ever lost.
/// </summary>
internal static class CorionMessageBox
{
    internal static MessageBoxResult Show(string? text) => Show(null, text, "Corion", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(string? text, string? caption) => Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(string? text, string? caption, MessageBoxButton button) => Show(null, text, caption, button, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(string? text, string? caption, MessageBoxButton button, MessageBoxImage icon) => Show(null, text, caption, button, icon, MessageBoxResult.None);
    internal static MessageBoxResult Show(string? text, string? caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult) => Show(null, text, caption, button, icon, defaultResult);
    internal static MessageBoxResult Show(string? text, string? caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult, MessageBoxOptions options) => Show(null, text, caption, button, icon, defaultResult, options);
    internal static MessageBoxResult Show(Window? owner, string? text) => Show(owner, text, "Corion", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(Window? owner, string? text, string? caption) => Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(Window? owner, string? text, string? caption, MessageBoxButton button) => Show(owner, text, caption, button, MessageBoxImage.None, MessageBoxResult.None);
    internal static MessageBoxResult Show(Window? owner, string? text, string? caption, MessageBoxButton button, MessageBoxImage icon) => Show(owner, text, caption, button, icon, MessageBoxResult.None);

    internal static MessageBoxResult Show(Window? owner, string? text, string? caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult, MessageBoxOptions options = MessageBoxOptions.None)
    {
        var message = text ?? ""; var title = caption ?? "Corion";
        var host = owner is { IsLoaded: true, IsVisible: true } ? owner : ActiveCorionWindow();
        if (host is null || !host.Dispatcher.CheckAccess() || options != MessageBoxOptions.None)
            return owner is null ? MessageBox.Show(message, title, button, icon, defaultResult, options) : MessageBox.Show(owner, message, title, button, icon, defaultResult, options);
        try
        {
            var dialog = new CorionDialogWindow(host, message, title, button, icon, defaultResult);
            dialog.ShowDialog();
            return dialog.Result;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            CrashLog.Write("Styled message could not be shown", error);
            return MessageBox.Show(host, message, title, button, icon, defaultResult, options);
        }
    }

    private static Window? ActiveCorionWindow()
    {
        if (Application.Current is not { } app || !app.Dispatcher.CheckAccess()) return null;
        Window? best = null;
        foreach (Window window in app.Windows)
        {
            if (!window.IsLoaded || !window.IsVisible || window is CorionDialogWindow) continue;
            if (window.IsActive) return window;
            best ??= window;
        }
        return best;
    }
}

internal sealed class CorionDialogWindow : CorionStyledWindow
{
    internal MessageBoxResult Result { get; private set; }

    internal CorionDialogWindow(Window owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage icon, MessageBoxResult defaultResult)
        : base(owner, CleanCaption(caption, icon), 500, 320)
    {
        SizeToContent = SizeToContent.Height; MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        SetVeil(1);
        var (choices, cancel) = buttons switch
        {
            MessageBoxButton.OKCancel => (new[] { (MessageBoxResult.Cancel, "Cancel"), (MessageBoxResult.OK, "OK") }, MessageBoxResult.Cancel),
            MessageBoxButton.YesNo => (new[] { (MessageBoxResult.No, "No"), (MessageBoxResult.Yes, "Yes") }, MessageBoxResult.No),
            MessageBoxButton.YesNoCancel => (new[] { (MessageBoxResult.Cancel, "Cancel"), (MessageBoxResult.No, "No"), (MessageBoxResult.Yes, "Yes") }, MessageBoxResult.Cancel),
            _ => (new[] { (MessageBoxResult.OK, "OK") }, MessageBoxResult.OK),
        };
        Result = cancel;
        var primary = defaultResult != MessageBoxResult.None && choices.Any(c => c.Item1 == defaultResult) ? defaultResult : choices[^1].Item1;

        var layout = new StackPanel { Margin = new Thickness(40, 4, 36, 28) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var badge = Badge(icon); DockPanel.SetDock(badge, Dock.Left); head.Children.Add(badge);
        var title = Heading(CleanCaption(caption, icon), 22); title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);
        layout.Children.Add(head);
        var body = Body(text, Muted, 13.5);
        layout.Children.Add(new ScrollViewer { Content = body, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 320), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        Button? focus = null;
        foreach (var (result, label) in choices)
        {
            var chosen = result;
            var button = chosen == primary ? Primary(label, () => Finish(chosen)) : Secondary(label, () => Finish(chosen));
            button.MinWidth = 96; button.Margin = new Thickness(10, 0, 0, 0);
            if (chosen == primary) { button.IsDefault = true; focus = button; }
            actions.Children.Add(button);
        }
        layout.Children.Add(actions);
        Show(layout);
        Stagger(layout, 40, 50);
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => focus?.Focus();
    }

    private void Finish(MessageBoxResult result) { Result = result; Close(); }

    protected override bool CanEscape => true;

    private static string CleanCaption(string caption, MessageBoxImage icon)
    {
        var text = (caption ?? "").Trim();
        foreach (var prefix in new[] { "Corion · ", "Corion - ", "Corion — ", "Corion: " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text[prefix.Length..];
        if (text.Length == 0 || text == "Corion")
            text = icon switch
            {
                MessageBoxImage.Question => "Please confirm",
                MessageBoxImage.Warning => "Heads up",
                MessageBoxImage.Error => "Something went wrong",
                _ => "Corion",
            };
        return text;
    }

    private static FrameworkElement Badge(MessageBoxImage icon)
    {
        var glyph = icon switch
        {
            MessageBoxImage.Question => "M9,9 A3,3 0 1 1 13,11.8 C12.3,12.2 12,12.7 12,13.5 L12,14 M12,17.5 L12,17.6 M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3",
            MessageBoxImage.Warning => "M12,3 L22,20 L2,20 Z M12,9 L12,14 M12,17 L12,17.1",
            MessageBoxImage.Error => "M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 M9,9 L15,15 M15,9 L9,15",
            _ => "M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 M12,11 L12,16 M12,7.5 L12,7.6",
        };
        var badge = new Grid { Width = 40, Height = 40, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = Frozen("#14FFFFFF"), BorderBrush = Frozen("#2EFFFFFF"), BorderThickness = new Thickness(1) });
        badge.Children.Add(new Path { Data = Geometry.Parse(glyph), Stroke = icon == MessageBoxImage.Error ? Frozen("#FF8A80") : icon == MessageBoxImage.Warning ? Frozen("#E0A774") : Ink,
            StrokeThickness = 1.7, Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
        return badge;
    }
}
