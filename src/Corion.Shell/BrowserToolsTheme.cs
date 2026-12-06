using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Corion.Shell;

internal static class BrowserToolsTheme
{
    /// <summary>True while keyboard focus is in a ComboBox whose list is open (Escape should close just the list).</summary>
    internal static bool InOpenDropDown()
    {
        var focus = System.Windows.Input.Keyboard.FocusedElement as System.Windows.DependencyObject;
        var combo = focus as System.Windows.Controls.ComboBox ?? (focus is System.Windows.Controls.ComboBoxItem item
            ? System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(item) as System.Windows.Controls.ComboBox : null);
        return combo?.IsDropDownOpen == true;
    }

    // Native WPF dropdowns use the same neutral cave-shell resources as the
    // surrounding drawer and manager, including their popup item surfaces.
    internal static Style ComboStyle { get; } = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ComboBox">
          <Setter Property="Foreground" Value="{DynamicResource ChromeText}" />
          <Setter Property="Background" Value="{DynamicResource ChromeInput}" />
          <Setter Property="BorderBrush" Value="{DynamicResource ChromeDivider}" />
          <Setter Property="Padding" Value="6,5" />
          <Setter Property="ItemContainerStyle"><Setter.Value><Style TargetType="ComboBoxItem">
            <Setter Property="Foreground" Value="{DynamicResource ChromeText}" />
            <Setter Property="Padding" Value="8,6" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
              <Border x:Name="Row" Background="Transparent" CornerRadius="8" Padding="{TemplateBinding Padding}"><ContentPresenter /></Border>
              <ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Row" Property="Background" Value="{DynamicResource ChromeHover}" /></Trigger></ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style></Setter.Value></Setter>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
            <Grid>
              <ToggleButton Focusable="False" Foreground="{TemplateBinding Foreground}" IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                  <Border Background="{DynamicResource ChromeInput}" BorderBrush="{DynamicResource ChromeDivider}" BorderThickness="1" CornerRadius="10" Padding="12,9">
                    <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*" /><ColumnDefinition Width="20" /></Grid.ColumnDefinitions>
                      <ContentPresenter TextElement.Foreground="{DynamicResource ChromeText}" Content="{Binding SelectionBoxItem, RelativeSource={RelativeSource AncestorType=ComboBox}}"
                        ContentTemplate="{Binding SelectionBoxItemTemplate, RelativeSource={RelativeSource AncestorType=ComboBox}}"
                        ContentTemplateSelector="{Binding ItemTemplateSelector, RelativeSource={RelativeSource AncestorType=ComboBox}}" VerticalAlignment="Center" />
                      <Path Data="M0,0 L5,5 L10,0" Stroke="{DynamicResource ChromeText}" StrokeThickness="1.4" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="10" Height="6" HorizontalAlignment="Center" VerticalAlignment="Center" Grid.Column="1"/>
                    </Grid>
                  </Border>
                </ControlTemplate></ToggleButton.Template>
              </ToggleButton>
              <Popup x:Name="PART_Popup" Placement="Bottom" VerticalOffset="4" IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True" Focusable="False">
                <Border Background="{DynamicResource ChromeBackground}" BorderBrush="{DynamicResource ChromeDivider}" BorderThickness="1" CornerRadius="14" Padding="6"
                  MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"><ScrollViewer MaxHeight="220"><ItemsPresenter /></ScrollViewer></Border>
              </Popup>
            </Grid>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);
}
