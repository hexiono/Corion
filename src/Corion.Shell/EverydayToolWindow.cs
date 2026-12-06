using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;

namespace Corion.Shell;

internal class EverydayToolWindow : Window
{
    protected readonly DockPanel Body = new() { Margin = new Thickness(22,12,22,22) };
    internal static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(182,182,182));
    internal static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(167,115,72));
    // Command palettes already apply their guarded, owner-change-aware focus policy.
    protected virtual bool RestoreOwnerFocusOnClose => true;
    internal EverydayToolWindow(Window? owner, string title, double width, double height)
    {
        NameScope.SetNameScope(this,new NameScope());
        Title = title + " — Corion"; Width = width; Height = height;
        MinWidth = Math.Min(width,560); MinHeight = Math.Min(height,500);
        MaxHeight = Math.Max(500,SystemParameters.WorkArea.Height);
        FontFamily = owner?.FontFamily ?? new FontFamily("Segoe UI"); FontSize = 13;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            ["ChromeBackground"] = new SolidColorBrush(Color.FromRgb(16,16,16)),
            ["ChromePanel"] = new SolidColorBrush(Color.FromRgb(24,24,24)),
            ["ChromeInput"] = new SolidColorBrush(Color.FromRgb(32,32,32)),
            ["ChromeRaised"] = new SolidColorBrush(Color.FromRgb(40,37,34)),
            ["ChromeText"] = Brushes.White,
            ["ChromeSecondaryText"] = Muted,
            ["ChromeDivider"] = new SolidColorBrush(Color.FromRgb(68,68,68)),
            ["ChromeHover"] = new SolidColorBrush(Color.FromRgb(52,52,52)),
            ["ChromeAccent"] = new SolidColorBrush(Color.FromRgb(180,180,180))
        });
        if (owner is not null) Resources.MergedDictionaries.Add(owner.Resources);
        SetResourceReference(BackgroundProperty, "ChromePanel"); SetResourceReference(ForegroundProperty, "ChromeText");
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this,new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        if (owner is not null) { Owner = owner; Icon = owner.Icon; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:p="clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework">
              <Style TargetType="ScrollBar"><Setter Property="Width" Value="10"/><Setter Property="Background" Value="{DynamicResource ChromePanel}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar"><Grid Background="{TemplateBinding Background}"><Track x:Name="PART_Track" IsDirectionReversed="True"><Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Focusable="False"><RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="{DynamicResource ChromeDivider}" CornerRadius="4" Margin="2,0"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Focusable="False"><RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton></Track></Grid></ControlTemplate></Setter.Value></Setter></Style>
              <Style TargetType="Button"><Setter Property="Background" Value="{DynamicResource ChromeRaised}"/><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="BorderBrush" Value="{DynamicResource ChromeDivider}"/><Setter Property="BorderThickness" Value="1"/><Setter Property="Padding" Value="12,8"/><Setter Property="Margin" Value="0,0,6,6"/><Setter Property="Cursor" Value="Hand"/>
                <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="Surface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="10" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="{DynamicResource ChromeHover}"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Surface" Property="BorderBrush" Value="{DynamicResource ChromeAccent}"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="Surface" Property="Background" Value="{DynamicResource ChromeHover}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
              </Style>
              <Style TargetType="TextBox"><Setter Property="Background" Value="{DynamicResource ChromeInput}"/><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="CaretBrush" Value="{DynamicResource ChromeText}"/><Setter Property="BorderBrush" Value="{DynamicResource ChromeDivider}"/><Setter Property="BorderThickness" Value="1"/><Setter Property="Padding" Value="10,8"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="SelectionBrush" Value="{DynamicResource ChromeHover}"/></Style>
              <Style TargetType="p:DatePickerTextBox"><Setter Property="Background" Value="{DynamicResource ChromeInput}"/><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="CaretBrush" Value="{DynamicResource ChromeText}"/><Setter Property="Padding" Value="8,6"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="p:DatePickerTextBox"><Border Background="Transparent" Padding="{TemplateBinding Padding}"><ScrollViewer x:Name="PART_ContentHost" VerticalAlignment="Center"/></Border></ControlTemplate></Setter.Value></Setter></Style>
              <Style TargetType="ListBox"><Setter Property="Background" Value="{DynamicResource ChromeInput}"/><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="BorderBrush" Value="{DynamicResource ChromeHover}"/><Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/></Style>
              <Style TargetType="ListBoxItem"><Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="Padding" Value="10"/><Setter Property="Margin" Value="2"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><Border x:Name="Selection" Background="Transparent" CornerRadius="10" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="Selection" Property="Background" Value="{DynamicResource ChromeHover}"/></Trigger><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Selection" Property="BorderBrush" Value="{DynamicResource ChromeAccent}"/><Setter TargetName="Selection" Property="BorderThickness" Value="1"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
              <Style TargetType="CheckBox"><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="Margin" Value="0,8,0,8"/></Style>
              <Style TargetType="RadioButton"><Setter Property="Foreground" Value="{DynamicResource ChromeText}"/><Setter Property="Margin" Value="0,0,14,8"/></Style>
            </ResourceDictionary>
            """));
        // UI preview: installer style. Glass brushes/controls win over the owner's theme, then the window is
        // the cave painting under a dark veil with a quiet title bar, Windows 11 corners and the tool on top.
        Resources.MergedDictionaries.Add(InstallerToolChrome.GlassResources());
        Background = CorionStyledWindow.Shell; Foreground = CorionStyledWindow.Ink;
        FontFamily = CorionStyledWindow.UiFont;
        SourceInitialized += (_, _) => InstallerToolChrome.RoundedDarkFrame(this);
        var shell = new DockPanel();
        var caption = InstallerToolChrome.TitleBar(this, title, minimize: true);
        DockPanel.SetDock(caption,Dock.Top); shell.Children.Add(caption);
        Body.Margin = new Thickness(26,4,26,24);
        shell.Children.Add(Body);
        var content = new Grid();
        content.Children.Add(InstallerToolChrome.Backdrop());
        content.Children.Add(shell);
        Content = content;
        NativeToolAccessibility.Attach(this, content, allowFocusRestore: () => RestoreOwnerFocusOnClose);
        // Prefer the first actual tool field/action over caption buttons; derived Loaded handlers can select their own field.
        Loaded += (_, _) => { if (IsKeyboardFocusWithin) Body.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); };
        // Escape in an open dropdown closes only the dropdown, not the window.
        PreviewKeyDown += (_,e)=> { if (e.Key == Key.Escape && !BrowserToolsTheme.InOpenDropDown()) { Close(); e.Handled = true; } };
    }
    protected static TextBlock Label(string text, bool heading = false)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = heading ? 1 : .85,
            FontSize = heading ? 28 : 12.5, FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0,0,0,heading ? 12 : 8),
            FontFamily = heading ? CorionStyledWindow.Display : CorionStyledWindow.UiFont };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); return label;
    }
    protected static Button ActionButton(string text, Action action)
    {
        var button = new Button { Content = text, MinHeight = 34 }; AutomationProperties.SetName(button,text); button.Click += (_,_)=>action(); return button;
    }
    protected TextBox Input(string name, int maximum)
    {
        var input = new TextBox { MaxLength = maximum }; AutomationProperties.SetName(input,name); return input;
    }
    protected T Named<T>(T element,string name) where T : FrameworkElement { element.Name=name; RegisterName(name,element); AutomationProperties.SetAutomationId(element,name); return element; }
}
