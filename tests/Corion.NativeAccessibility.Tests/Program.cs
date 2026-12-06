using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Corion.Shell;

internal static class Program
{
    [STAThread] private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window { Title = "Fixture tool", Width = 500, Height = 300, ShowInTaskbar = false, Opacity = 0 };
        var content = new StackPanel(); var action = new Button { Content = "Fixture action" }; content.Children.Add(action); window.Content = content;
        NativeToolAccessibility.Attach(window, content);
        window.Show(); window.UpdateLayout();
        if (AutomationProperties.GetName(window) != window.Title) throw new Exception("Tool lacks accessible window name.");
        if (KeyboardNavigation.GetTabNavigation(content) != KeyboardNavigationMode.Cycle) throw new Exception("Tool keyboard focus does not cycle inside its content.");
        var original = Brushes.Orange; window.Resources["ChromePanel"] = original;
        NativeToolAccessibility.ApplySystemPalette(window, true);
        if (!Equals(window.Resources["ChromePanel"], SystemColors.WindowBrush) || !Equals(window.Resources["ChromeText"], SystemColors.WindowTextBrush)) throw new Exception("High contrast must use actual system colors.");
        NativeToolAccessibility.ApplySystemPalette(window, false);
        if (!ReferenceEquals(window.Resources["ChromePanel"], original) || window.Resources.Contains("ChromeText")) throw new Exception("Disabling high contrast must restore local/inherited resources.");
        window.Close();
        var everyday = new EverydayToolWindow(null, "Everyday fixture", 500, 400);
        if (AutomationProperties.GetName(everyday) != everyday.Title) throw new Exception("Everyday tools do not attach production accessibility.");
        var border = (FrameworkElement)everyday.Content;
        if (KeyboardNavigation.GetTabNavigation(border) != KeyboardNavigationMode.Cycle) throw new Exception("Everyday tool keyboard traversal does not cycle.");
        everyday.Close();
        var defaults = new FocusFixtureTool(false) { ShowInTaskbar = false, Opacity = 0 };
        defaults.Show(); defaults.UpdateLayout();
        if (!ReferenceEquals(FocusManager.GetFocusedElement(defaults), defaults.First)) throw new Exception("Everyday default focus did not reach tool content.");
        defaults.Close();
        var custom = new FocusFixtureTool(true) { ShowInTaskbar = false, Opacity = 0 };
        custom.Show(); custom.UpdateLayout();
        if (!ReferenceEquals(FocusManager.GetFocusedElement(custom), custom.Second)) throw new Exception("Everyday accessibility replaced a derived tool's requested focus.");
        custom.Close(); app.Shutdown();
        Console.WriteLine("PASS: production native accessibility window naming, keyboard cycle, system palette and restoration fixture.");
    }
}
namespace Corion.Shell
{
    internal sealed class FocusFixtureTool : EverydayToolWindow
    {
        internal TextBox First { get; } = new();
        internal TextBox Second { get; } = new();
        internal FocusFixtureTool(bool custom) : base(null, "Focus fixture", 500, 400)
        {
            Body.Children.Add(First); Body.Children.Add(Second);
            if (custom) Loaded += (_, _) => Second.Focus();
        }
    }
    internal sealed class MainWindow : Window { internal void RestoreStudyToolFocus(IInputElement? opener) { } }
    internal static class CrashLog { internal static string? Write(string message, Exception? exception = null, string? details = null) => null; }
}
