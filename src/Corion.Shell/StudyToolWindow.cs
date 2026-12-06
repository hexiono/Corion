using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

// Shared native tool geometry; browser HWNDs never become children of these editors.
internal class StudyToolWindow : Window
{
    internal readonly StackPanel Body = new();
    internal readonly TextBlock Status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 28 };
    internal readonly CancellationTokenSource Lifetime = new();
    internal bool Retired { get; private set; }
    private readonly DockPanel footer;
    /// <summary>Puts a main action in the footer beside Close, always in view, instead of at the end of the scrolling card.</summary>
    internal Button FooterAction(Button button)
    {
        button.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(button, Dock.Right);
        footer.Children.Insert(footer.Children.Count - 1, button); // before Status, which fills the rest
        return button;
    }
    internal StudyToolWindow(MainWindow owner, string title, string description)
    {
        Owner = owner; Icon = owner.Icon; Title = title; FontFamily = owner.FontFamily;
        Width = 740; Height = 630; MinWidth = 460; MinHeight = 360; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(owner.Resources);
        // UI preview: installer style (glass over the cave painting, big heading, white primary button).
        Resources.MergedDictionaries.Add(InstallerToolChrome.GlassResources());
        Background = CorionStyledWindow.Shell; Foreground = CorionStyledWindow.Ink; FontFamily = CorionStyledWindow.UiFont;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        SourceInitialized += (_, _) => InstallerToolChrome.RoundedDarkFrame(this);
        var root = new DockPanel { Margin = new Thickness(36, 4, 34, 26) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var heading = Label(title, 28); heading.FontFamily = CorionStyledWindow.Display; heading.FontWeight = FontWeights.SemiBold; heading.Margin = new Thickness(0, 0, 0, 6);
        header.Children.Add(heading);
        var about = Label(description, 13.5); about.Foreground = CorionStyledWindow.Muted; about.LineHeight = 20;
        header.Children.Add(about);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        Status.Foreground = CorionStyledWindow.Muted; Status.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(Status, "Tool status");
        AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
        var close = Button("Close", () => { Close(); return Task.CompletedTask; }); close.Margin = new Thickness(12, 0, 0, 0); close.IsCancel = true;
        DockPanel.SetDock(close, Dock.Right); footer.Children.Add(close); footer.Children.Add(Status);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        // The tool's own content sits on a glass card.
        var card = new Border { Child = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) },
            Padding = new Thickness(20, 18, 14, 10), CornerRadius = new CornerRadius(14), Background = CorionStyledWindow.Card,
            BorderBrush = CorionStyledWindow.Hairline, BorderThickness = new Thickness(1) };
        root.Children.Add(card);
        var shell = new DockPanel();
        var bar = InstallerToolChrome.TitleBar(this, title, minimize: false);
        DockPanel.SetDock(bar, Dock.Top); shell.Children.Add(bar); shell.Children.Add(root);
        var layers = new Grid(); layers.Children.Add(InstallerToolChrome.Backdrop()); layers.Children.Add(shell);
        Content = layers;
        NativeToolAccessibility.Attach(this, root);
        // Escape in an open dropdown closes only the dropdown, not the window.
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !BrowserToolsTheme.InOpenDropDown()) { Close(); e.Handled = true; } };
        Closed += (_, _) => { Retired = true; Lifetime.Cancel(); };
    }
    internal void Guard(Func<bool> current)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => { if (Retired || !current()) { timer.Stop(); if (!Retired) Close(); } };
        Closed += (_, _) => timer.Stop(); timer.Start();
    }
    internal TextBlock Label(string value, double size = 13)
    {
        var label = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        label.SetResourceReference(ForegroundProperty, "ChromeText"); return label;
    }
    internal TextBox Input(string name, string value = "", int max = 512, bool multiline = false)
    {
        Body.Children.Add(Label(name));
        var input = new TextBox { Text = value, MaxLength = max, AcceptsReturn = multiline, MinHeight = multiline ? 100 : 28,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = new Thickness(0, 0, 0, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Style = (Style)FindResource("BookmarkDialogInput") };
        AutomationProperties.SetName(input, name); Body.Children.Add(input); return input;
    }
    // No right margin: tool buttons stack under the text boxes and now end on the same edge.
    internal Button Button(string name, Func<Task> action)
    {
        var button = new Button { Content = name, Style = (Style)FindResource("BookmarkDialogButton"), Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(button, name);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); } catch (OperationCanceledException) { if (!Retired) Status.Text = "Cancelled."; }
            // A plain ArgumentException is a message for the user (bad input), not a crash.
            catch (ArgumentException error) when (error.GetType() == typeof(ArgumentException)) { if (!Retired) Status.Text = error.Message; }
            catch (Exception error) { if (!Retired) Status.Text = error.Message; CrashLog.Write(name + " failed", error); }
            finally { if (!Retired) button.IsEnabled = true; }
        };
        return button;
    }
    internal ComboBox Choice(string name, IEnumerable<string> values, string selected)
    {
        Body.Children.Add(Label(name)); var box = new ComboBox { ItemsSource = values, SelectedItem = selected, Margin = new Thickness(0, 0, 0, 12), Style = BrowserToolsTheme.ComboStyle };
        AutomationProperties.SetName(box, name); Body.Children.Add(box); return box;
    }
    internal ListBox Library(string name, string displayPath)
    {
        Body.Children.Add(Label(name));
        var list = new ListBox { Height = 190, DisplayMemberPath = displayPath, Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.SetResourceReference(BackgroundProperty, "ChromeInput"); list.SetResourceReference(ForegroundProperty, "ChromeText");
        list.SetResourceReference(BorderBrushProperty, "ChromeDivider");
        ScrollViewer.SetCanContentScroll(list, true); ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        AutomationProperties.SetName(list, name); Body.Children.Add(list); return list;
    }
}
