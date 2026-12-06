using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Windows.UI.ViewManagement;

namespace Corion.Shell;

// Scale owned WPF tool layouts, never a Chromium HwndHost or the compact shell.
internal static class NativeToolAccessibility
{
    private static readonly ConditionalWeakTable<Window, Dictionary<string, object?>> savedPalettes = new();
    internal static double TextScale
    {
        get { try { return Math.Clamp(new UISettings().TextScaleFactor, 1, 2.25); } catch { return 1; } }
    }

    internal static void ApplySystemPalette(Window window, bool highContrast)
    {
        if (!highContrast)
        {
            if (!savedPalettes.TryGetValue(window, out var saved)) return;
            foreach (var item in saved)
            {
                if (item.Value is null) window.Resources.Remove(item.Key);
                else window.Resources[item.Key] = item.Value;
            }
            savedPalettes.Remove(window); return;
        }
        var colors = new Dictionary<string, object>
        {
            ["ChromeBackground"] = SystemColors.WindowBrush, ["ChromePanel"] = SystemColors.WindowBrush, ["ChromeInput"] = SystemColors.WindowBrush,
            ["ChromeText"] = SystemColors.WindowTextBrush, ["ChromeSecondaryText"] = SystemColors.WindowTextBrush,
            ["ChromeDivider"] = SystemColors.WindowTextBrush, ["ChromeSelectedTab"] = SystemColors.WindowBrush,
            ["ChromeSelectedEdge"] = SystemColors.HighlightBrush, ["ChromeRaised"] = SystemColors.WindowBrush,
            ["ChromeHover"] = SystemColors.WindowBrush, ["ChromePressed"] = SystemColors.WindowBrush,
            ["ChromeFocus"] = SystemColors.HighlightBrush, ["ChromeAccent"] = SystemColors.WindowTextBrush
        };
        if (!savedPalettes.TryGetValue(window, out var previous))
        {
            previous = new();
            var localKeys = window.Resources.Keys.Cast<object>().ToHashSet();
            foreach (var key in colors.Keys) previous[key] = localKeys.Contains(key) ? window.Resources[key] : null;
            savedPalettes.Add(window, previous);
        }
        foreach (var item in colors) window.Resources[item.Key] = item.Value;
    }

    internal static void Attach(Window window, FrameworkElement content, FrameworkElement? unscaled = null, Func<bool>? allowWindowResize = null, Func<bool>? allowFocusRestore = null)
    {
        var opener = Keyboard.FocusedElement;
        if (window.Owner is MainWindow owner) window.Closed += (_, _) => { if (allowFocusRestore?.Invoke() != false) owner.RestoreStudyToolFocus(opener); };
        if (string.IsNullOrEmpty(AutomationProperties.GetName(window))) AutomationProperties.SetName(window, window.Title);
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        var retired = false;
        void ContrastChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(SystemParameters.HighContrast) || retired || window.Dispatcher.HasShutdownStarted) return;
            window.Dispatcher.BeginInvoke(new Action(() => { if (!retired) ApplySystemPalette(window, SystemParameters.HighContrast); }));
        }
        SystemParameters.StaticPropertyChanged += ContrastChanged;
        window.Closed += (_, _) => { retired = true; SystemParameters.StaticPropertyChanged -= ContrastChanged; savedPalettes.Remove(window); };
        ApplySystemPalette(window, SystemParameters.HighContrast);
        window.Loaded += (_, _) =>
        {
            if (!window.IsKeyboardFocusWithin) content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        UISettings settings;
        try { settings = new UISettings(); }
        catch (Exception error) { CrashLog.Write("Text scaling unavailable", details: error.GetType().Name); return; }
        var baseWidth = window.Width;
        var baseHeight = window.Height;
        void Apply()
        {
            if (retired) return;
            var scale = Math.Clamp(settings.TextScaleFactor, 1, 2.25);
            content.LayoutTransform = new ScaleTransform(scale, scale);
            if (unscaled is not null) unscaled.LayoutTransform = new ScaleTransform(1 / scale, 1 / scale);
            // Give larger labels space while preserving each library's scroll/virtualization owner.
            var area = SystemParameters.WorkArea;
            if (allowWindowResize?.Invoke() == false) return;
            if (double.IsFinite(baseWidth)) window.Width = Math.Min(area.Width, Math.Max(window.MinWidth, baseWidth * Math.Min(scale, 1.5)));
            if (double.IsFinite(baseHeight)) window.Height = Math.Min(area.Height, Math.Max(window.MinHeight, baseHeight * Math.Min(scale, 1.5)));
        }
        void Changed(UISettings sender, object args)
        {
            if (!retired && !window.Dispatcher.HasShutdownStarted)
                window.Dispatcher.BeginInvoke(new Action(() => { try { Apply(); } catch (Exception error) { CrashLog.Write("Text scaling update", details: error.GetType().Name); } }));
        }
        settings.TextScaleFactorChanged += Changed;
        window.Closed += (_, _) => settings.TextScaleFactorChanged -= Changed;
        window.Loaded += (_, _) => { try { Apply(); } catch (Exception error) { CrashLog.Write("Text scaling update", details: error.GetType().Name); } };
    }
}
