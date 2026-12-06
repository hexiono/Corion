using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly Dictionary<BrowserTab, BurnAnimationState> burnAnimations = [];

    // The caller keeps the tab in the collection and its browser alive until
    // this task completes, then begins the storage purge and native teardown.
    private Task BeginBurnAnimationAsync(BrowserTab tab)
    {
        ResetBurnAnimation(tab);
        var headers = tab.IsVertical ? VerticalTabHeaders : TabHeaders;
        headers.UpdateLayout();
        var header = headers.ItemContainerGenerator.ContainerFromItem(tab) as FrameworkElement
            ?? new FrameworkElement();
        var effect = FindBurnEffect(header) ?? new BurnTabEffect();
        effect.ResetVisualState();
        effect.SetCurrentValue(BurnTabEffect.IsBurningProperty, true);
        var width = Math.Max(0, header.ActualWidth);
        BrowserTabStripPanel.SetAnimatedWidth(header, width);
        header.SetCurrentValue(UIElement.OpacityProperty, 1d);
        header.ClipToBounds = true;

        var storyboard = new Storyboard
        {
            Duration = ShellMotion.Burn,
            FillBehavior = FillBehavior.HoldEnd
        };
        var state = new BurnAnimationState(header, effect, storyboard);
        burnAnimations.Add(tab, state);
        if (!AllowsBurnMotion())
        {
            CompleteBurnAnimation(tab, state);
            return state.Completion.Task;
        }

        var emberColor = new ColorAnimation(Color.FromRgb(255, 106, 0), Color.FromRgb(255, 160, 0),
            TimeSpan.FromMilliseconds(320));
        AddBurnAnimation(storyboard, emberColor, effect, BurnTabEffect.EmberColorProperty);

        var emberPulse = new DoubleAnimationUsingKeyFrames();
        emberPulse.KeyFrames.Add(new DiscreteDoubleKeyFrame(.12, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        emberPulse.KeyFrames.Add(new EasingDoubleKeyFrame(.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130)),
            new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        emberPulse.KeyFrames.Add(new EasingDoubleKeyFrame(.6, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(340)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        emberPulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(ShellMotion.Burn),
            new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        AddBurnAnimation(storyboard, emberPulse, effect, BurnTabEffect.EmberIntensityProperty);

        var charBurn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520))
        {
            BeginTime = TimeSpan.FromMilliseconds(110),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        AddBurnAnimation(storyboard, charBurn, effect, BurnTabEffect.CharProgressProperty);

        // Keep ember/char drawing independent of layout. Only the final 140ms
        // closes the slot, after the slower burn has become clearly visible.
        var collapse = new DoubleAnimation(width, 0, TimeSpan.FromMilliseconds(180))
        {
            BeginTime = TimeSpan.FromMilliseconds(640),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        AddBurnAnimation(storyboard, collapse, header, BrowserTabStripPanel.AnimatedWidthProperty);

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(600),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        AddBurnAnimation(storyboard, fade, header, UIElement.OpacityProperty);

        state.CompletedHandler = (_, _) => CompleteBurnAnimation(tab, state);
        state.UnloadedHandler = (_, _) => ResetBurnAnimation(tab);
        state.SystemSettingsChangedHandler = (_, args) =>
        {
            if (args.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast)) ||
                AllowsBurnMotion()) return;
            if (Dispatcher.CheckAccess()) CompleteBurnAnimation(tab, state);
            else Dispatcher.BeginInvoke(new Action(() => CompleteBurnAnimation(tab, state)));
        };
        storyboard.Completed += state.CompletedHandler;
        header.Unloaded += state.UnloadedHandler;
        SystemParameters.StaticPropertyChanged += state.SystemSettingsChangedHandler;
        try
        {
            // Direct targets also give an unrealized/offscreen header a real
            // WPF clock; completion never depends on a matching wall-clock delay.
            storyboard.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
            state.IsStarted = true;
        }
        catch
        {
            ResetBurnAnimation(tab);
            throw;
        }
        return state.Completion.Task;
    }

    private void CompleteBurnAnimation(BrowserTab tab, BurnAnimationState state)
    {
        if (!burnAnimations.TryGetValue(tab, out var current) || current != state || state.Completion.Task.IsCompleted) return;
        DetachBurnAnimation(state);
        if (state.IsStarted) state.Storyboard.Remove(this);
        // Storyboard.Remove is queued by WPF. Detach these clocks directly
        // before releasing the caller, including the no-motion fast path.
        state.Header.BeginAnimation(BrowserTabStripPanel.AnimatedWidthProperty, null);
        state.Header.BeginAnimation(UIElement.OpacityProperty, null);
        state.Effect.ResetVisualState();
        // Store the final values before resolving the task, leaving no animation
        // clocks running while the native browser closes and data is deleted.
        BrowserTabStripPanel.SetAnimatedWidth(state.Header, 0);
        state.Header.SetCurrentValue(UIElement.OpacityProperty, 0d);
        state.Effect.SetCurrentValue(BurnTabEffect.EmberIntensityProperty, 0d);
        state.Effect.SetCurrentValue(BurnTabEffect.CharProgressProperty, 1d);
        state.Completion.TrySetResult();
    }

    private void ResetBurnAnimation(BrowserTab tab)
    {
        if (!burnAnimations.Remove(tab, out var state)) return;
        DetachBurnAnimation(state);
        if (state.IsStarted) state.Storyboard.Remove(this);
        state.Header.BeginAnimation(BrowserTabStripPanel.AnimatedWidthProperty, null);
        state.Header.ClearValue(BrowserTabStripPanel.AnimatedWidthProperty);
        state.Header.BeginAnimation(UIElement.OpacityProperty, null);
        state.Header.SetCurrentValue(UIElement.OpacityProperty, 1d);
        state.Effect.ResetVisualState();
        state.Completion.TrySetCanceled();
    }

    private bool AllowsBurnMotion() => MotionEnabled;

    private static void AddBurnAnimation(Storyboard storyboard, AnimationTimeline animation,
        DependencyObject target, DependencyProperty property)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, new PropertyPath(property));
        storyboard.Children.Add(animation);
    }

    private static void DetachBurnAnimation(BurnAnimationState state)
    {
        if (state.CompletedHandler is not null) state.Storyboard.Completed -= state.CompletedHandler;
        if (state.UnloadedHandler is not null) state.Header.Unloaded -= state.UnloadedHandler;
        if (state.SystemSettingsChangedHandler is not null) SystemParameters.StaticPropertyChanged -= state.SystemSettingsChangedHandler;
    }

    private static BurnTabEffect? FindBurnEffect(DependencyObject parent)
    {
        if (parent is BurnTabEffect effect) return effect;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindBurnEffect(VisualTreeHelper.GetChild(parent, index)) is { } child) return child;
        return null;
    }

    private sealed class BurnAnimationState(FrameworkElement header, BurnTabEffect effect, Storyboard storyboard)
    {
        public FrameworkElement Header { get; } = header;
        public BurnTabEffect Effect { get; } = effect;
        public Storyboard Storyboard { get; } = storyboard;
        public bool IsStarted { get; set; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public EventHandler? CompletedHandler { get; set; }
        public RoutedEventHandler? UnloadedHandler { get; set; }
        public PropertyChangedEventHandler? SystemSettingsChangedHandler { get; set; }
    }
}
