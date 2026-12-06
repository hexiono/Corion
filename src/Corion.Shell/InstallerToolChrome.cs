using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// The installer's look for the everyday tool windows (calculator, reminders, command palette, library,
/// workspaces, study and page tools…): cave painting behind a dark veil, glass panels, rounded controls,
/// a quiet title bar and Windows 11 rounded corners. Tool windows add <see cref="GlassResources"/> last,
/// so the Chrome* brushes they already use turn into glass, and they lay their content over <see cref="Backdrop"/>.
/// </summary>
internal static class InstallerToolChrome
{
    internal static readonly Brush Ink = CorionStyledWindow.Ink, Muted = CorionStyledWindow.Muted;

    /// <summary>Glass brushes under the Chrome* keys plus implicit control styles. Add after the owner's resources.</summary>
    internal static ResourceDictionary GlassResources() => (ResourceDictionary)XamlReader.Parse(Xaml);

    private const string Xaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="ChromeBackground" Color="#101010"/>
          <SolidColorBrush x:Key="ChromePanel" Color="#B8161616"/>
          <SolidColorBrush x:Key="ChromeInput" Color="#73000000"/>
          <SolidColorBrush x:Key="ChromeRaised" Color="#14FFFFFF"/>
          <SolidColorBrush x:Key="ChromeHover" Color="#1FFFFFFF"/>
          <SolidColorBrush x:Key="ChromePressed" Color="#2BFFFFFF"/>
          <SolidColorBrush x:Key="ChromeDivider" Color="#2EFFFFFF"/>
          <SolidColorBrush x:Key="ChromeSelectedTab" Color="#24FFFFFF"/>
          <SolidColorBrush x:Key="ChromeSelectedEdge" Color="#59FFFFFF"/>
          <SolidColorBrush x:Key="ChromeText" Color="#F5F5F5"/>
          <SolidColorBrush x:Key="ChromeSecondaryText" Color="#A8A8A8"/>
          <SolidColorBrush x:Key="ChromeMutedText" Color="#7A7A7A"/>
          <SolidColorBrush x:Key="ChromeAccent" Color="#F5F5F5"/>
          <SolidColorBrush x:Key="ChromeFocus" Color="#B3FFFFFF"/>

          <ControlTemplate x:Key="GlassButtonTemplate" TargetType="Button">
            <Border x:Name="Surface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="10" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="#1FFFFFFF"/><Setter TargetName="Surface" Property="BorderBrush" Value="#5CFFFFFF"/></Trigger>
              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Surface" Property="Background" Value="#2BFFFFFF"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Surface" Property="BorderBrush" Value="#B3FFFFFF"/></Trigger>
              <Trigger Property="IsDefault" Value="True"><Setter TargetName="Surface" Property="Background" Value="#F5F5F5"/><Setter Property="Foreground" Value="#111111"/><Setter TargetName="Surface" Property="BorderBrush" Value="#F5F5F5"/></Trigger>
              <Trigger Property="Tag" Value="primary"><Setter TargetName="Surface" Property="Background" Value="#F5F5F5"/><Setter Property="Foreground" Value="#111111"/><Setter TargetName="Surface" Property="BorderBrush" Value="#F5F5F5"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <Style TargetType="Button">
            <Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="Background" Value="Transparent"/>
            <Setter Property="BorderBrush" Value="#38FFFFFF"/><Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Padding" Value="14,8"/><Setter Property="Margin" Value="0,0,8,8"/><Setter Property="Cursor" Value="Hand"/>
            <Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="Template" Value="{StaticResource GlassButtonTemplate}"/>
          </Style>
          <Style x:Key="BookmarkDialogButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
            <Setter Property="MinWidth" Value="72"/><Setter Property="MinHeight" Value="36"/>
          </Style>

          <ControlTemplate x:Key="GlassTextTemplate" TargetType="TextBox">
            <Border x:Name="Surface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="10" Padding="{TemplateBinding Padding}">
              <ScrollViewer x:Name="PART_ContentHost" Focusable="False" HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="{TemplateBinding VerticalScrollBarVisibility}"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="BorderBrush" Value="#4DFFFFFF"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
          <Style TargetType="TextBox">
            <Setter Property="Background" Value="#73000000"/><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="CaretBrush" Value="#F5F5F5"/>
            <Setter Property="BorderBrush" Value="#2EFFFFFF"/><Setter Property="BorderThickness" Value="1"/><Setter Property="Padding" Value="12,8"/>
            <Setter Property="SelectionBrush" Value="#66FFFFFF"/><Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Template" Value="{StaticResource GlassTextTemplate}"/>
          </Style>
          <Style x:Key="BookmarkDialogInput" TargetType="TextBox" BasedOn="{StaticResource {x:Type TextBox}}"/>
          <Style TargetType="PasswordBox">
            <Setter Property="Background" Value="#73000000"/><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="CaretBrush" Value="#F5F5F5"/>
            <Setter Property="BorderBrush" Value="#2EFFFFFF"/><Setter Property="BorderThickness" Value="1"/><Setter Property="Padding" Value="12,8"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="PasswordBox">
              <Border x:Name="Surface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="10" Padding="{TemplateBinding Padding}"><ScrollViewer x:Name="PART_ContentHost" Focusable="False"/></Border>
            </ControlTemplate></Setter.Value></Setter>
          </Style>

          <Style TargetType="ListBox">
            <Setter Property="Background" Value="#4D000000"/><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="BorderBrush" Value="#26FFFFFF"/>
            <Setter Property="BorderThickness" Value="1"/><Setter Property="Padding" Value="4"/><Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBox">
              <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="14" Padding="{TemplateBinding Padding}">
                <ScrollViewer Focusable="False" CanContentScroll="{TemplateBinding ScrollViewer.CanContentScroll}" HorizontalScrollBarVisibility="{TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}"><ItemsPresenter/></ScrollViewer>
              </Border>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ListBoxItem">
            <Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="Padding" Value="10,8"/><Setter Property="Margin" Value="0,1"/>
            <Setter Property="Foreground" Value="#F5F5F5"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem">
              <Border x:Name="Row" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="10" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="Background" Value="#14FFFFFF"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Row" Property="Background" Value="#24FFFFFF"/><Setter TargetName="Row" Property="BorderBrush" Value="#33FFFFFF"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style x:Key="BookmarkListItem" TargetType="ListBoxItem" BasedOn="{StaticResource {x:Type ListBoxItem}}"/>
          <Style TargetType="CheckBox"><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="Margin" Value="0,6,0,6"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
              <Grid Background="Transparent"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition/></Grid.ColumnDefinitions>
                <Border x:Name="Box" Width="16" Height="16" CornerRadius="5" BorderThickness="1" BorderBrush="#4DFFFFFF" Background="#33000000" VerticalAlignment="Center">
                  <Path x:Name="Tick" Data="M3,7 L6,10 L11,4" Stroke="#101010" StrokeThickness="1.8" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Visibility="Collapsed"/></Border>
                <ContentPresenter Grid.Column="1" Margin="8,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True"/></Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="#B3FFFFFF"/></Trigger>
                <Trigger Property="IsChecked" Value="True"><Setter TargetName="Box" Property="Background" Value="#F5F5F5"/><Setter TargetName="Box" Property="BorderBrush" Value="#F5F5F5"/><Setter TargetName="Tick" Property="Visibility" Value="Visible"/></Trigger>
                <Trigger Property="IsChecked" Value="{x:Null}"><Setter TargetName="Box" Property="Background" Value="#8A8A8A"/></Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="#FFFFFF"/><Setter TargetName="Box" Property="BorderThickness" Value="2"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger>
              </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style TargetType="RadioButton"><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="Margin" Value="0,0,14,8"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RadioButton">
              <Grid Background="Transparent"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition/></Grid.ColumnDefinitions>
                <Grid Width="16" Height="16" VerticalAlignment="Center"><Ellipse x:Name="Ring" Stroke="#4DFFFFFF" StrokeThickness="1" Fill="#33000000"/><Ellipse x:Name="Dot" Width="8" Height="8" Fill="#F5F5F5" Visibility="Collapsed"/></Grid>
                <ContentPresenter Grid.Column="1" Margin="8,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True"/></Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Ring" Property="Stroke" Value="#B3FFFFFF"/></Trigger>
                <Trigger Property="IsChecked" Value="True"><Setter TargetName="Dot" Property="Visibility" Value="Visible"/><Setter TargetName="Ring" Property="Stroke" Value="#F5F5F5"/></Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Ring" Property="Stroke" Value="#FFFFFF"/><Setter TargetName="Ring" Property="StrokeThickness" Value="2"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger>
              </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="GlassCalendarDayButton" TargetType="CalendarDayButton"><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="MinWidth" Value="30"/><Setter Property="MinHeight" Value="30"/><Setter Property="FontSize" Value="12"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CalendarDayButton">
            <Border x:Name="Cell" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="9" Margin="1"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Cell" Property="Background" Value="#24FFFFFF"/></Trigger>
              <Trigger Property="IsInactive" Value="True"><Setter Property="Foreground" Value="#6E6E6E"/></Trigger>
              <Trigger Property="IsToday" Value="True"><Setter TargetName="Cell" Property="BorderBrush" Value="#6E6E6E"/></Trigger>
              <Trigger Property="IsSelected" Value="True"><Setter TargetName="Cell" Property="Background" Value="#F5F5F5"/><Setter Property="Foreground" Value="#111111"/></Trigger>
              <Trigger Property="IsBlackedOut" Value="True"><Setter Property="Opacity" Value="0.35"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Cell" Property="BorderBrush" Value="#B3FFFFFF"/></Trigger>
            </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="GlassCalendarButton" TargetType="CalendarButton"><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="MinWidth" Value="48"/><Setter Property="MinHeight" Value="48"/><Setter Property="FontSize" Value="12"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CalendarButton">
            <Border x:Name="Cell" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="9" Margin="1"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Cell" Property="Background" Value="#24FFFFFF"/></Trigger>
              <Trigger Property="IsInactive" Value="True"><Setter Property="Foreground" Value="#6E6E6E"/></Trigger>
              <Trigger Property="HasSelectedDays" Value="True"><Setter TargetName="Cell" Property="Background" Value="#F5F5F5"/><Setter Property="Foreground" Value="#111111"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Cell" Property="BorderBrush" Value="#B3FFFFFF"/></Trigger>
            </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="GlassCalendarItem" TargetType="CalendarItem"><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CalendarItem">
            <ControlTemplate.Resources><DataTemplate x:Key="{x:Static CalendarItem.DayTitleTemplateResourceKey}"><TextBlock Text="{Binding}" Foreground="#A8A8A8" FontSize="11" HorizontalAlignment="Center" Margin="0,4,0,4"/></DataTemplate></ControlTemplate.Resources>
            <Grid x:Name="PART_Root"><Border Background="#1A1A1A" BorderBrush="#38FFFFFF" BorderThickness="1" CornerRadius="14" Padding="10">
              <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition/></Grid.RowDefinitions>
                <Grid Margin="0,0,0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                  <Button x:Name="PART_PreviousButton" Width="30" Height="30" Margin="0" Padding="0" BorderThickness="0"><Path Data="M5,0 L0,5 L5,10" Stroke="#F5F5F5" StrokeThickness="1.6" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="6" Height="10"/></Button>
                  <Button x:Name="PART_HeaderButton" Grid.Column="1" Margin="0" Padding="8,5" BorderThickness="0" FontWeight="SemiBold" HorizontalAlignment="Center"/>
                  <Button x:Name="PART_NextButton" Grid.Column="2" Width="30" Height="30" Margin="0" Padding="0" BorderThickness="0"><Path Data="M0,0 L5,5 L0,10" Stroke="#F5F5F5" StrokeThickness="1.6" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="6" Height="10"/></Button></Grid>
                <Grid x:Name="PART_MonthView" Grid.Row="1" HorizontalAlignment="Center">
                  <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                  <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions></Grid>
                <Grid x:Name="PART_YearView" Grid.Row="1" Visibility="Hidden">
                  <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
                  <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions></Grid>
              </Grid></Border></Grid>
            <ControlTemplate.Triggers>
              <DataTrigger Binding="{Binding DisplayMode, RelativeSource={RelativeSource AncestorType=Calendar}}" Value="Year"><Setter TargetName="PART_MonthView" Property="Visibility" Value="Hidden"/><Setter TargetName="PART_YearView" Property="Visibility" Value="Visible"/></DataTrigger>
              <DataTrigger Binding="{Binding DisplayMode, RelativeSource={RelativeSource AncestorType=Calendar}}" Value="Decade"><Setter TargetName="PART_MonthView" Property="Visibility" Value="Hidden"/><Setter TargetName="PART_YearView" Property="Visibility" Value="Visible"/></DataTrigger>
            </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style x:Key="GlassCalendar" TargetType="Calendar"><Setter Property="CalendarDayButtonStyle" Value="{StaticResource GlassCalendarDayButton}"/><Setter Property="CalendarButtonStyle" Value="{StaticResource GlassCalendarButton}"/><Setter Property="CalendarItemStyle" Value="{StaticResource GlassCalendarItem}"/><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Calendar"><StackPanel x:Name="PART_Root" HorizontalAlignment="Center"><CalendarItem x:Name="PART_CalendarItem" Style="{TemplateBinding CalendarItemStyle}"/></StackPanel></ControlTemplate></Setter.Value></Setter></Style>
          <Style TargetType="Expander"><Setter Property="Foreground" Value="#F5F5F5"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Expander">
            <DockPanel>
              <ToggleButton DockPanel.Dock="Top" Foreground="{TemplateBinding Foreground}" Content="{TemplateBinding Header}" IsChecked="{Binding IsExpanded, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}" FocusVisualStyle="{x:Null}">
                <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                  <Border x:Name="Head" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" CornerRadius="10" Padding="6,5"><StackPanel Orientation="Horizontal">
                    <Path x:Name="Arrow" Data="M0,0 L5,5 L0,10" Stroke="#F5F5F5" StrokeThickness="1.6" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="6" Height="10" VerticalAlignment="Center" RenderTransformOrigin="0.5,0.5"/>
                    <ContentPresenter Margin="10,0,0,0" VerticalAlignment="Center"/></StackPanel></Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Head" Property="Background" Value="#14FFFFFF"/></Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Head" Property="BorderBrush" Value="#B3FFFFFF"/></Trigger>
                    <Trigger Property="IsChecked" Value="True"><Setter TargetName="Arrow" Property="RenderTransform"><Setter.Value><RotateTransform Angle="90"/></Setter.Value></Setter></Trigger>
                  </ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter x:Name="Body" Visibility="Collapsed" Margin="0,6,0,0"/>
            </DockPanel>
            <ControlTemplate.Triggers><Trigger Property="IsExpanded" Value="True"><Setter TargetName="Body" Property="Visibility" Value="Visible"/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter></Style>
          <Style TargetType="DatePicker"><Setter Property="CalendarStyle" Value="{StaticResource GlassCalendar}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="DatePicker">
            <Border x:Name="Frame" Background="#73000000" BorderBrush="#2EFFFFFF" BorderThickness="1" CornerRadius="10">
              <Grid x:Name="PART_Root"><Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                <DatePickerTextBox x:Name="PART_TextBox" Foreground="#F5F5F5" VerticalContentAlignment="Center" BorderThickness="0"/>
                <Button x:Name="PART_Button" Grid.Column="1" Width="34" Margin="0" Padding="0" BorderThickness="0" AutomationProperties.Name="Open calendar">
                  <Path Data="M1,3 H15 V15 H1 Z M1,7 H15 M5,1 V5 M11,1 V5" Stroke="#A8A8A8" StrokeThickness="1.2" Width="16" Height="16"/></Button>
                <Popup x:Name="PART_Popup" AllowsTransparency="True" Placement="Bottom" PlacementTarget="{Binding ElementName=PART_TextBox}" StaysOpen="False"/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
            </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="8"/><Setter Property="MinWidth" Value="8"/><Setter Property="Background" Value="Transparent"/>
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
              <Grid Background="Transparent"><Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Focusable="False" Opacity="0"/></Track.DecreaseRepeatButton>
                <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#40FFFFFF" CornerRadius="4" Margin="1,2"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
                <Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Focusable="False" Opacity="0"/></Track.IncreaseRepeatButton>
              </Track></Grid>
            </ControlTemplate></Setter.Value></Setter>
            <Style.Triggers><Trigger Property="Orientation" Value="Horizontal"><Setter Property="Width" Value="Auto"/><Setter Property="Height" Value="8"/><Setter Property="MinHeight" Value="8"/></Trigger></Style.Triggers>
          </Style>
        </ResourceDictionary>
        """;

    /// <summary>Marks a window's content as already framed.</summary>
    internal sealed class Frame : Grid
    {
        /// <summary>
        /// Size comes from the content only. The painting (first child) still fills the frame, but measured with
        /// unlimited height (SizeToContent dialogs) it asked for its full picture height and pushed the window past the screen.
        /// </summary>
        protected override Size MeasureOverride(Size constraint)
        {
            var size = new Size();
            for (var index = 0; index < InternalChildren.Count; index++)
            {
                var child = InternalChildren[index];
                if (index == 0) { child.Measure(new Size()); continue; }
                child.Measure(constraint);
                size.Width = Math.Max(size.Width, child.DesiredSize.Width);
                size.Height = Math.Max(size.Height, child.DesiredSize.Height);
            }
            return size;
        }
    }

    /// <summary>
    /// Gives any tool window the installer frame: glass resources, no system frame, Windows 11 corners, and
    /// its current content (and any content it sets later) laid over the painting under a quiet title bar.
    /// </summary>
    internal static void Adopt(Window window, bool minimize = false)
    {
        window.Resources.MergedDictionaries.Add(GlassResources());
        window.Background = CorionStyledWindow.Shell; window.Foreground = Ink; window.FontFamily = CorionStyledWindow.UiFont;
        window.WindowStyle = WindowStyle.None;
        var resizable = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        System.Windows.Shell.WindowChrome.SetWindowChrome(window, new System.Windows.Shell.WindowChrome
        { CaptionHeight = 0, ResizeBorderThickness = new Thickness(resizable ? 6 : 0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0) });
        window.SourceInitialized += (_, _) => RoundedDarkFrame(window);
        void Wrap()
        {
            if (window.Content is Frame) return;
            var inner = window.Content;
            window.Content = null;
            var shell = new DockPanel();
            var bar = TitleBar(window, CleanTitle(window.Title), minimize);
            DockPanel.SetDock(bar, Dock.Top); shell.Children.Add(bar);
            if (inner is FrameworkElement element)
            {
                if (element.Margin == default) element.Margin = new Thickness(18, 0, 18, 16);
                if (element is Panel { Background: SolidColorBrush } panel) panel.Background = Brushes.Transparent;
                if (element is Control control && control.Background is SolidColorBrush) control.Background = Brushes.Transparent;
                if (element is Border border && border.Background is SolidColorBrush) border.Background = Brushes.Transparent;
                shell.Children.Add(element);
            }
            else if (inner is not null) shell.Children.Add(new ContentPresenter { Content = inner, Margin = new Thickness(18, 0, 18, 16) });
            var frame = new Frame();
            frame.Children.Add(Backdrop()); frame.Children.Add(shell);
            window.Content = frame;
        }
        Wrap();
        var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(Window));
        EventHandler changed = (_, _) => { if (window.Content is not Frame and not null) window.Dispatcher.BeginInvoke(Wrap); };
        descriptor.AddValueChanged(window, changed);
        window.Closed += (_, _) => descriptor.RemoveValueChanged(window, changed);
    }

    private static string CleanTitle(string title)
    {
        foreach (var suffix in new[] { " — Corion", " - Corion", " · Corion" })
            if (title.EndsWith(suffix, StringComparison.Ordinal)) return title[..^suffix.Length];
        return title;
    }

    /// <summary>Painting (slowly drifting when motion is on), dark veil, vignette and a hairline edge.</summary>
    internal static Grid Backdrop(string painting = "bhimbetka-hunt.jpg")
    {
        var root = new Grid { ClipToBounds = true, IsHitTestVisible = false };
        if (Painting(painting) is { } image)
        {
            var scale = new ScaleTransform(1.05, 1.05);
            root.Children.Add(new Image { Source = image, Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale });
            if (SystemParameters.ClientAreaAnimation)
            {
                var drift = new System.Windows.Media.Animation.DoubleAnimation(1.05, 1.1, TimeSpan.FromSeconds(40))
                { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = new System.Windows.Media.Animation.SineEase() };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, drift); scale.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
            }
        }
        root.Children.Add(new System.Windows.Shapes.Rectangle { Fill = new LinearGradientBrush(new GradientStopCollection {
            new(Color.FromArgb(0xF2, 16, 16, 16), 0), new(Color.FromArgb(0xDC, 16, 16, 16), 0.45), new(Color.FromArgb(0xF7, 16, 16, 16), 1) }, 90) });
        root.Children.Add(new System.Windows.Shapes.Rectangle { Fill = new RadialGradientBrush(Color.FromArgb(0, 16, 16, 16), Color.FromArgb(0xCC, 16, 16, 16)) { RadiusX = 0.8, RadiusY = 0.85 } });
        root.Children.Add(new Border { BorderBrush = CorionStyledWindow.Frozen("#26FFFFFF"), BorderThickness = new Thickness(1) });
        return root;
    }

    /// <summary>Quiet title bar: logo, title, optional minimize, close. Dragging it moves the window.</summary>
    internal static Grid TitleBar(Window window, string title, bool minimize)
    {
        var bar = new Grid { Height = 44, Background = Brushes.Transparent };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindButton(source) is not null) return;
            if (e.ClickCount == 2 && window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (e.ButtonState == MouseButtonState.Pressed) { try { window.DragMove(); } catch (InvalidOperationException) { } }
        };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Image { Source = CorionStyledWindow.Logo(), Width = 16, Height = 16 });
        left.Children.Add(new TextBlock { Text = title, FontSize = 12.5, Foreground = Muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        bar.Children.Add(left);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        if (minimize) buttons.Children.Add(Caption("M0,5 L10,5", "Minimize", () => window.WindowState = WindowState.Minimized));
        buttons.Children.Add(Caption("M0,0 L10,10 M10,0 L0,10", "Close", window.Close));
        bar.Children.Add(buttons);
        return bar;
    }

    private static Button? FindButton(DependencyObject? node)
    {
        while (node is not null and not Window) { if (node is Button b) return b; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node); }
        return null;
    }

    private static Button Caption(string glyph, string name, Action action)
    {
        var button = new Button { Width = 38, Height = 30, Margin = new Thickness(2, 0, 0, 0), Padding = new Thickness(0), BorderThickness = new Thickness(0), ToolTip = name, Cursor = Cursors.Arrow,
            Content = new Path { Data = Geometry.Parse(glyph), Stroke = Muted, StrokeThickness = 1.2, Width = 10, Height = 10 } };
        button.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Border x:Name="Body" Background="Transparent" CornerRadius="10"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
              <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Body" Property="Background" Value="#1AFFFFFF"/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private static BitmapSource? Painting(string file)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", file);
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit(); image.UriSource = new Uri(path); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 1200; image.EndInit(); image.Freeze();
            return image;
        }
        catch { return null; }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Windows 11 rounded corners, dark frame and a dark hairline border.</summary>
    internal static void RoundedDarkFrame(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            int on = 1, round = 2, border = 0x00262626;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
            DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
