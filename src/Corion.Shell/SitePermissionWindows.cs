using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// 5.0 "The new age": the camera / microphone / location / notification question and the per-site
/// permission review in Corion's own frame (they were plain tool windows with "Save Camera" buttons).
/// </summary>
internal static class PermissionArt
{
    internal static string Glyph(SitePermission permission) => permission switch
    {
        SitePermission.Camera => "M3,7 L15,7 L15,17 L3,17 Z M15,10.5 L21,7.5 L21,16.5 L15,13.5",
        SitePermission.Microphone => "M12,3 C10.3,3 9,4.3 9,6 L9,12 C9,13.7 10.3,15 12,15 C13.7,15 15,13.7 15,12 L15,6 C15,4.3 13.7,3 12,3 Z M5.5,11 C5.5,15 8.4,18 12,18 C15.6,18 18.5,15 18.5,11 M12,18 L12,21",
        SitePermission.Location => "M12,21 C12,21 5,14.5 5,9 A7,7 0 0 1 19,9 C19,14.5 12,21 12,21 Z M12,6.8 A2.2,2.2 0 1 1 12,11.2 A2.2,2.2 0 1 1 12,6.8",
        _ => "M6,16 L6,10.5 A6,6 0 0 1 18,10.5 L18,16 L19.5,18 L4.5,18 Z M10,20.5 L14,20.5",
    };

    internal static string Words(SitePermission permission) => permission switch
    {
        SitePermission.Camera => "your camera",
        SitePermission.Microphone => "your microphone",
        SitePermission.Location => "your location",
        _ => "notifications",
    };

    internal static string Name(SitePermission permission) => permission switch
    {
        SitePermission.Camera => "Camera",
        SitePermission.Microphone => "Microphone",
        SitePermission.Location => "Location",
        _ => "Notifications",
    };

    internal static Path Icon(string data, double size = 18) => new()
    {
        Data = Geometry.Parse(data), Stroke = CorionStyledWindow.Ink, StrokeThickness = 1.6, Width = size, Height = size, Stretch = Stretch.Uniform,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    internal static Grid Badge(FrameworkElement content, double size)
    {
        var badge = new Grid { Width = size, Height = size };
        badge.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = CorionStyledWindow.Frozen("#14FFFFFF"), BorderBrush = CorionStyledWindow.Frozen("#2EFFFFFF"), BorderThickness = new Thickness(1) });
        content.HorizontalAlignment = HorizontalAlignment.Center; content.VerticalAlignment = VerticalAlignment.Center;
        badge.Children.Add(content);
        return badge;
    }

    internal static string Host(string origin)
    {
        var host = Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ? parsed.IdnHost : origin;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    internal static Button Small(Button button)
    {
        button.Height = 32; button.MinWidth = 76; button.FontSize = 12.5; button.Padding = new Thickness(14, 0, 14, 0);
        return button;
    }
}

/// <summary>"example.com wants to use your camera": Allow, Block, or never on this site.</summary>
internal sealed class PermissionAskWindow : CorionStyledWindow
{
    internal PermissionPromptAnswer Answer { get; private set; } = PermissionPromptAnswer.BlockOnce;
    internal bool Retired { get; private set; }

    internal PermissionAskWindow(Window owner, string top, string requester, SitePermission[] permissions) : base(owner, "Website permission", 540, 380)
    {
        SetVeil(1);
        Closed += (_, _) => Retired = true;
        var layout = new Grid { Margin = new Thickness(40, 8, 36, 28) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        foreach (var permission in permissions.Distinct())
        {
            var badge = PermissionArt.Badge(PermissionArt.Icon(PermissionArt.Glyph(permission), 22), 52);
            badge.Margin = new Thickness(0, 0, 10, 0);
            icons.Children.Add(badge);
        }
        body.Children.Add(icons);
        var words = permissions.Distinct().Select(PermissionArt.Words).ToArray();
        var asked = words.Length switch { 1 => words[0], 2 => words[0] + " and " + words[1], _ => string.Join(", ", words[..^1]) + " and " + words[^1] };
        var heading = Heading(PermissionArt.Host(top) + " wants to use " + asked, 22);
        body.Children.Add(heading);
        var embedded = !string.Equals(SitePermissionStore.Origin(requester), SitePermissionStore.Origin(top), StringComparison.OrdinalIgnoreCase);
        var note = Body((embedded ? "Asked by " + PermissionArt.Host(requester) + ", a part of this page. " : "") +
            "Allow and Block answer only this time. Windows' own privacy settings still apply.", Muted, 13);
        note.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(note);
        layout.Children.Add(body);

        var footer = new DockPanel { LastChildFill = false };
        var never = Link("Never on this site", () => { Answer = PermissionPromptAnswer.NeverAllow; Close(); });
        never.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(never, Dock.Left); footer.Children.Add(never);
        var allow = Primary("Allow", () => { Answer = PermissionPromptAnswer.AllowOnce; Close(); });
        var block = Secondary("Block", () => { Answer = PermissionPromptAnswer.BlockOnce; Close(); });
        block.IsCancel = true; block.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(allow, Dock.Right); DockPanel.SetDock(block, Dock.Right);
        footer.Children.Add(allow); footer.Children.Add(block);
        Grid.SetRow(footer, 1); layout.Children.Add(footer);

        Show(layout); Stagger(body, 80, 60);
        NativeToolAccessibility.Attach(this, layout);
        // Block has the keyboard first: a stray Enter never allows the camera.
        Loaded += (_, _) => block.Focus();
    }
}

/// <summary>Site permissions for one website: a card per permission with Ask / Allow / Block, saved on click.</summary>
internal sealed class PermissionReviewWindow : CorionStyledWindow
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Muted, MinHeight = 18 };
    internal bool Retired { get; private set; }

    internal PermissionReviewWindow(Window owner, string origin, ImageSource? icon, bool isPrivate,
        IReadOnlyList<SitePermissionRule> rules, Func<string, SitePermission, PermissionDecision, Task> save, Func<Task> reset)
        : base(owner, "Site permissions", 620, 560)
    {
        SetVeil(1);
        Closed += (_, _) => Retired = true;
        var layout = new Grid { Margin = new Thickness(40, 6, 36, 26) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        FrameworkElement mark = icon is null ? PermissionArt.Icon("M12,3 A9,9 0 1 1 12,21 A9,9 0 1 1 12,3 M3,12 L21,12 M12,3 C15,6 15,18 12,21 C9,18 9,6 12,3", 22)
            : new Image { Source = icon, Width = 26, Height = 26, Stretch = Stretch.Uniform };
        var badge = PermissionArt.Badge(mark, 52); badge.Margin = new Thickness(0, 0, 16, 0);
        DockPanel.SetDock(badge, Dock.Left); head.Children.Add(badge);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Heading(PermissionArt.Host(origin), 24); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis;
        names.Children.Add(title);
        names.Children.Add(new TextBlock { Text = isPrivate ? "Private window: forgotten when it closes" : "Saved in " + ProfilePaths.CurrentDisplayName, FontSize = 12.5, Foreground = Muted, Margin = new Thickness(0, 4, 0, 0) });
        head.Children.Add(names);
        layout.Children.Add(head);

        var cards = new StackPanel();
        var requesters = rules.Where(rule => rule.TopOrigin == origin).Select(rule => rule.RequestingOrigin).Prepend(origin).Distinct().ToArray();
        foreach (var requesting in requesters)
        {
            if (requesters.Length > 1)
                cards.Children.Add(new TextBlock { Text = requesting == origin ? "This site" : "Part of this page: " + PermissionArt.Host(requesting), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Muted, Margin = new Thickness(2, 6, 0, 8) });
            foreach (var permission in Enum.GetValues<SitePermission>())
            {
                var current = rules.LastOrDefault(rule => rule.TopOrigin == origin && rule.RequestingOrigin == requesting && rule.Capability == permission)?.Decision ?? PermissionDecision.Ask;
                cards.Children.Add(Row(requesting, permission, current, save));
            }
        }
        var scroll = new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetRow(scroll, 1); layout.Children.Add(scroll);

        var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 14, 0, 0) };
        var done = Primary("Done", Close); done.IsDefault = true; done.IsCancel = true;
        var resetButton = Secondary("Reset to Ask", async () =>
        {
            try { await reset(); if (!Retired) { status.Text = "Reset. Reload the page to apply it."; Close(); } }
            catch (Exception error) { if (!Retired) status.Text = error.Message; } // async void: nothing may escape
        });
        resetButton.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(done, Dock.Right); DockPanel.SetDock(resetButton, Dock.Right);
        footer.Children.Add(done); footer.Children.Add(resetButton);
        status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        footer.Children.Add(status);
        Grid.SetRow(footer, 2); layout.Children.Add(footer);

        Show(layout); Stagger(cards, 120, 50);
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => done.Focus();
    }

    private Border Row(string requesting, SitePermission permission, PermissionDecision current, Func<string, SitePermission, PermissionDecision, Task> save)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = PermissionArt.Badge(PermissionArt.Icon(PermissionArt.Glyph(permission)), 36); icon.Margin = new Thickness(0, 0, 14, 0);
        grid.Children.Add(icon);
        var label = new TextBlock { Text = PermissionArt.Name(permission), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1); grid.Children.Add(label);
        var choices = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(choices, 2); grid.Children.Add(choices);
        void Fill(PermissionDecision selected)
        {
            choices.Children.Clear();
            foreach (var decision in Enum.GetValues<PermissionDecision>())
            {
                var pick = decision;
                var button = PermissionArt.Small(decision == selected ? Primary(decision.ToString(), () => { }) : Secondary(decision.ToString(), async () =>
                {
                    try
                    {
                        await save(requesting, permission, pick);
                        if (Retired) return;
                        Fill(pick);
                        status.Text = PermissionArt.Name(permission) + ": " + pick + ". Reload the page to apply it to a camera or microphone already in use.";
                    }
                    catch (Exception error) { if (!Retired) status.Text = error.Message; } // async void: nothing may escape
                }));
                button.Margin = new Thickness(6, 0, 0, 0);
                AutomationProperties.SetName(button, PermissionArt.Name(permission) + ": " + decision);
                choices.Children.Add(button);
            }
        }
        Fill(current);
        return new Border { Child = grid, Padding = new Thickness(16, 12, 14, 12), Margin = new Thickness(0, 0, 0, 10),
            CornerRadius = new CornerRadius(14), Background = Card, BorderBrush = Hairline, BorderThickness = new Thickness(1) };
    }
}
