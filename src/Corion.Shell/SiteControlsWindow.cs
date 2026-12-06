using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// Site controls in the installer's frame: the site's icon and address on top, then glass cards for
/// permissions, stored data (with an in-window "are you sure" step instead of a second dialog) and reload.
/// With no website open it shows a calm empty state. Closes itself when the page it was opened for changes.
/// </summary>
internal sealed class SiteControlsWindow : CorionStyledWindow
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Muted, MinHeight = 18 };
    private readonly DispatcherTimer guard = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool retired, working;

    /// <summary>Empty state: no HTTP(S) page in the current tab.</summary>
    internal SiteControlsWindow(Window owner) : base(owner, "Site controls", 560, 420)
    {
        SetVeil(1);
        var layout = new Grid { Margin = new Thickness(44, 10, 40, 30) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        empty.Children.Add(Badge(Glyph("M12,3 L20,6 L20,11 C20,16 15.4,19.1 12,21 C8.6,19.1 4,16 4,11 L4,6 Z"), 52));
        empty.Children.Add(Heading("No website open", 26));
        var text = Body("Site controls manage one website's permissions and stored data. Open a website in this tab, then come back here.", Muted, 14);
        text.Margin = new Thickness(0, 8, 0, 0);
        empty.Children.Add(text);
        layout.Children.Add(empty);
        var close = Primary("Close", Close); close.IsDefault = true; close.IsCancel = true; close.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(close, 1); layout.Children.Add(close);
        Show(layout); Stagger(empty, 80, 70);
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => close.Focus();
    }

    /// <summary>Controls for one origin. Every action re-checks <paramref name="current"/> before it runs.</summary>
    internal SiteControlsWindow(Window owner, string origin, ImageSource? icon, bool isPrivate, Func<bool> current,
        Action reviewPermissions, Func<Task> clearSiteData, Action reload) : base(owner, "Site controls", 600, 640)
    {
        SetVeil(1);
        var layout = new Grid { Margin = new Thickness(40, 6, 36, 26) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: site icon in a glass badge, host big, full origin and context small.
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 22) };
        var siteIcon = icon is null ? (FrameworkElement)Glyph("M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 M3,12 L21,12 M12,3 C15,6 15,18 12,21 C9,18 9,6 12,3")
            : new Image { Source = icon, Width = 26, Height = 26, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(siteIcon, BitmapScalingMode.HighQuality);
        var badge = Badge(siteIcon, 56); badge.Margin = new Thickness(0, 0, 16, 0);
        DockPanel.SetDock(badge, Dock.Left); head.Children.Add(badge);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var host = Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ? parsed.Host : origin;
        var title = Heading(host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host, 26);
        title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis;
        names.Children.Add(title);
        var context = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        context.Children.Add(new TextBlock { Text = origin, FontSize = 12.5, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 });
        context.Children.Add(Pill(isPrivate ? "Private window" : ProfilePaths.CurrentDisplayName));
        names.Children.Add(context);
        head.Children.Add(names);
        layout.Children.Add(head);

        var cards = new StackPanel();
        // Permissions
        var permissions = Section("Permissions", "Camera, microphone, location and notifications for this website.",
            "M12,2 L4,5 L4,11 C4,16 7.4,20.2 12,22 C16.6,20.2 20,16 20,11 L20,5 Z M9,12 L11,14 L15,10");
        permissions.Action.Children.Add(Secondary("Review", () => _ = Act(current, () => { Close(); reviewPermissions(); return Task.CompletedTask; })));
        cards.Children.Add(permissions.Card);

        // Cookies and site storage, with a two-step clear.
        var storage = Section("Cookies and site storage",
            "Cookies, local storage, databases, service workers and cached content for this origin. Clearing can sign you out and remove offline work; shared domain cookies can affect related subdomains.",
            "M12,3 C7,3 4,4.5 4,6 L4,18 C4,19.5 7,21 12,21 C17,21 20,19.5 20,18 L20,6 C20,4.5 17,3 12,3 Z M4,6 C4,7.5 7,9 12,9 C17,9 20,7.5 20,6 M4,12 C4,13.5 7,15 12,15 C17,15 20,13.5 20,12");
        Button? confirm = null;
        var clear = Secondary("Clear…", () => { });
        var keep = Secondary("Keep", () => { });
        keep.Visibility = Visibility.Collapsed; keep.Margin = new Thickness(0, 0, 10, 0);
        // When Keep appears the text beside it rewraps and the card grows. The buttons stay at the top of
        // the card and Clear keeps the width of "Clear data", so Clear no longer moves under the cursor.
        storage.Action.VerticalAlignment = VerticalAlignment.Top;
        clear.Loaded += (_, _) => { var label = clear.Content; clear.Content = "Clear data"; clear.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); clear.MinWidth = clear.DesiredSize.Width; clear.Content = label; };
        clear.Click += async (_, _) =>
        {
            if (confirm is null)
            {
                confirm = clear;
                clear.Content = "Clear data";
                clear.Foreground = Frozen("#FF8A80");
                keep.Visibility = Visibility.Visible;
                status.Text = isPrivate ? "Only this private window's data for the site will be cleared. This can't be undone."
                    : "Only this profile's data for the site will be cleared. This can't be undone.";
                status.Foreground = Ink;
                return;
            }
            keep.Visibility = Visibility.Collapsed;
            await Act(current, async () =>
            {
                status.Text = "Clearing…";
                await clearSiteData();
                if (!retired) { status.Text = "Cleared. Reload the page to refresh its signed-in state."; status.Foreground = Muted; }
            });
            confirm = null; clear.Content = "Clear…"; clear.Foreground = Ink;
        };
        keep.Click += (_, _) => { confirm = null; clear.Content = "Clear…"; clear.Foreground = Ink; keep.Visibility = Visibility.Collapsed; status.Text = ""; status.Foreground = Muted; };
        storage.Action.Children.Add(keep); storage.Action.Children.Add(clear);
        cards.Children.Add(storage.Card);

        // Reload
        var reloadCard = Section("Reload", "Load the page again, for example after changing permissions or clearing data.",
            "M20,11 A8,8 0 1 0 17.7,16.7 M20,4 L20,11 L13,11");
        reloadCard.Action.Children.Add(Secondary("Reload", () => _ = Act(current, () => { Close(); reload(); return Task.CompletedTask; })));
        cards.Children.Add(reloadCard.Card);

        var scroll = new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0) };
        Grid.SetRow(scroll, 1); layout.Children.Add(scroll);

        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var done = Primary("Done", Close); done.IsCancel = true;
        DockPanel.SetDock(done, Dock.Right); footer.Children.Add(done);
        status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        Grid.SetRow(footer, 2); layout.Children.Add(footer);

        Show(layout);
        Stagger(cards, 140, 70);
        NativeToolAccessibility.Attach(this, layout);
        guard.Tick += (_, _) => { if (retired || !current()) { guard.Stop(); if (!retired && !working) Close(); } };
        Loaded += (_, _) => { guard.Start(); done.Focus(); };
        Closed += (_, _) => { retired = true; guard.Stop(); };
    }

    private async Task Act(Func<bool> current, Func<Task> action)
    {
        if (working || retired) return;
        if (!current()) { status.Text = "This page changed. Reopen Site controls."; return; }
        working = true;
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException)
        { if (!retired) { status.Text = error.Message; status.Foreground = Ink; } }
        finally { working = false; }
    }

    private sealed record SectionParts(Border Card, StackPanel Action);

    private static SectionParts Section(string title, string description, string glyph)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Badge(Glyph(glyph), 36); icon.Margin = new Thickness(0, 0, 14, 0); icon.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(icon);
        var copy = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        copy.Children.Add(new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 0, 0, 4) });
        copy.Children.Add(Body(description, Muted, 12.5));
        Grid.SetColumn(copy, 1); grid.Children.Add(copy);
        var action = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(action, 2); grid.Children.Add(action);
        var card = new Border { Child = grid, Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, 12),
            CornerRadius = new CornerRadius(14), Background = Card, BorderBrush = Hairline, BorderThickness = new Thickness(1) };
        card.MouseEnter += (_, _) => card.BorderBrush = Frozen("#33FFFFFF");
        card.MouseLeave += (_, _) => card.BorderBrush = Hairline;
        return new SectionParts(card, action);
    }

    private static Grid Badge(FrameworkElement content, double size)
    {
        var badge = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        badge.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = Frozen("#14FFFFFF"), BorderBrush = Frozen("#2EFFFFFF"), BorderThickness = new Thickness(1) });
        content.HorizontalAlignment = HorizontalAlignment.Center; content.VerticalAlignment = VerticalAlignment.Center;
        badge.Children.Add(content);
        return badge;
    }

    private static Path Glyph(string data) => new()
    {
        Data = Geometry.Parse(data), Stroke = Ink, StrokeThickness = 1.6, Width = 18, Height = 18, Stretch = Stretch.Uniform,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    private static Border Pill(string text) => new()
    {
        Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(8, 1, 8, 2), CornerRadius = new CornerRadius(9),
        Background = Frozen("#14FFFFFF"), BorderBrush = Frozen("#26FFFFFF"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = Muted },
    };
}
