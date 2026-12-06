using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

internal sealed class UnifiedLibraryNoteWindow : EverydayToolWindow
{
    internal UnifiedLibraryNoteWindow(MainWindow owner, PageAnnotation annotation, Action openSource, Action manage)
        : base(owner, "Saved page note", 720, 590)
    {
        SetResourceReference(BackgroundProperty, "ChromePanel"); SetResourceReference(ForegroundProperty, "ChromeText");
        var heading = Label(annotation.Source.Title, true); heading.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); DockPanel.SetDock(heading, Dock.Top); Body.Children.Add(heading);
        var source = Label(annotation.Source.Address + " · " + annotation.ModifiedAt.LocalDateTime.ToString("g"));
        source.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText");
        DockPanel.SetDock(source, Dock.Top); Body.Children.Add(source);
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(ActionButton("Open source", () => { Close(); openSource(); }));
        actions.Children.Add(ActionButton("Manage page notes", () => { Close(); manage(); }));
        DockPanel.SetDock(actions, Dock.Bottom); Body.Children.Add(actions);
        var text = new TextBox { Text = "QUOTE\n" + annotation.Anchor.Exact + "\n\nNOTE\n" + annotation.Note,
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        text.SetResourceReference(BackgroundProperty, "ChromeInput"); text.SetResourceReference(ForegroundProperty, "ChromeText");
        System.Windows.Automation.AutomationProperties.SetName(text, "Saved quote and note"); Body.Children.Add(text);
    }
}

