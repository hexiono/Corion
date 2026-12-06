using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Corion.Shell;

/// <summary>Shares the visible strip width between tabs while preserving their order.</summary>
public sealed class BrowserTabStripPanel : Panel
{
    public static readonly DependencyProperty MinimumTabWidthProperty = DependencyProperty.Register(
        nameof(MinimumTabWidth), typeof(double), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(36d, FrameworkPropertyMetadataOptions.AffectsMeasure), IsPositiveFinite);

    public static readonly DependencyProperty MaximumTabWidthProperty = DependencyProperty.Register(
        nameof(MaximumTabWidth), typeof(double), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure), IsPositiveFinite);

    public static readonly DependencyProperty CompactTabWidthProperty = DependencyProperty.Register(
        nameof(CompactTabWidth), typeof(double), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(72d, FrameworkPropertyMetadataOptions.AffectsMeasure), IsPositiveFinite);

    public static readonly DependencyProperty ViewportWidthProperty = DependencyProperty.Register(
        nameof(ViewportWidth), typeof(double), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is double width && (double.IsNaN(width) || double.IsFinite(width) && width >= 0));

    // A tab header's Width cannot override this panel's shared-width layout.
    // Animate this value on its generated ContentPresenter to collapse its
    // actual slot; NaN returns the header to the normal shared-width layout.
    public static readonly DependencyProperty AnimatedWidthProperty = DependencyProperty.RegisterAttached(
        "AnimatedWidth", typeof(double), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(double.NaN,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange),
        value => value is double width && (double.IsNaN(width) || double.IsFinite(width) && width >= 0));

    private static readonly DependencyPropertyKey IsCompactPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsCompact", typeof(bool), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty IsCompactProperty = IsCompactPropertyKey.DependencyProperty;

    // Bound on the generated header containers. State changes invalidate only
    // this managed strip, so neighbor dividers follow real order after moves.
    public static readonly DependencyProperty IsSelectedHeaderProperty = RegisterHeaderFlag("IsSelectedHeader");
    public static readonly DependencyProperty IsBurningHeaderProperty = RegisterHeaderFlag("IsBurningHeader");
    public static readonly DependencyProperty IsTransferringHeaderProperty = RegisterHeaderFlag("IsTransferringHeader");
    private static readonly DependencyPropertyKey ShowInactiveDividerPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "ShowInactiveDivider", typeof(bool), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static readonly DependencyProperty ShowInactiveDividerProperty = ShowInactiveDividerPropertyKey.DependencyProperty;
    public static bool GetShowInactiveDivider(DependencyObject element) => (bool)element.GetValue(ShowInactiveDividerProperty);
    public static bool GetIsSelectedHeader(DependencyObject element) => (bool)element.GetValue(IsSelectedHeaderProperty);
    public static void SetIsSelectedHeader(DependencyObject element, bool value) => element.SetValue(IsSelectedHeaderProperty, value);
    public static bool GetIsBurningHeader(DependencyObject element) => (bool)element.GetValue(IsBurningHeaderProperty);
    public static void SetIsBurningHeader(DependencyObject element, bool value) => element.SetValue(IsBurningHeaderProperty, value);
    public static bool GetIsTransferringHeader(DependencyObject element) => (bool)element.GetValue(IsTransferringHeaderProperty);
    public static void SetIsTransferringHeader(DependencyObject element, bool value) => element.SetValue(IsTransferringHeaderProperty, value);

    private static DependencyProperty RegisterHeaderFlag(string name) => DependencyProperty.RegisterAttached(name,
        typeof(bool), typeof(BrowserTabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    private static bool IsInactiveHeader(UIElement child) => child is ContentPresenter { Content: BrowserTab } &&
        !GetIsSelectedHeader(child) && !GetIsBurningHeader(child) && !GetIsTransferringHeader(child);

    public double MinimumTabWidth
    {
        get => (double)GetValue(MinimumTabWidthProperty);
        set => SetValue(MinimumTabWidthProperty, value);
    }

    public double MaximumTabWidth
    {
        get => (double)GetValue(MaximumTabWidthProperty);
        set => SetValue(MaximumTabWidthProperty, value);
    }

    public double CompactTabWidth
    {
        get => (double)GetValue(CompactTabWidthProperty);
        set => SetValue(CompactTabWidthProperty, value);
    }

    // A physical ScrollViewer measures its content with infinite width. Bind this
    // to the viewer's ActualWidth to retain its finite viewport during measurement.
    public double ViewportWidth
    {
        get => (double)GetValue(ViewportWidthProperty);
        set => SetValue(ViewportWidthProperty, value);
    }

    public static bool GetIsCompact(DependencyObject element) => (bool)element.GetValue(IsCompactProperty);

    public static double GetAnimatedWidth(DependencyObject element) => (double)element.GetValue(AnimatedWidthProperty);

    public static void SetAnimatedWidth(DependencyObject element, double value) => element.SetValue(AnimatedWidthProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        if (count == 0)
        {
            ReportTabExtent(0);
            return new Size();
        }

        var widths = GetTabWidths(availableSize.Width);
        var height = 0d;
        var index = 0;
        foreach (UIElement child in InternalChildren)
        {
            var width = widths[index];
            child.SetValue(ShowInactiveDividerPropertyKey, index > 0 && width > 0 && widths[index - 1] > 0 &&
                IsInactiveHeader(child) && IsInactiveHeader(InternalChildren[index - 1]));
            index++;
            child.SetValue(IsCompactPropertyKey, width < CompactTabWidth);
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        // Returning the full extent enables scrolling only after every tab has
        // reached the minimum width. The host clips this extent to the viewport.
        var extent = widths.Sum();
        ReportTabExtent(extent);
        return new Size(extent, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        if (count == 0)
        {
            ReportTabExtent(0);
            return finalSize;
        }

        var widths = GetTabWidths(finalSize.Width);
        var x = 0d;
        var index = 0;
        // UiOptions.TabSlide: when a tab opens, closes or moves, the others slide to their new place instead of jumping.
        // Only when the tabs or their order change (closing first moves the tab, then removes it), not on window
        // resizes, and never mid-burn. Drops settle the same way, so a drag ends where it would have anyway.
        // Keyed by the tab, not its header: moving a tab in the list gives it a new header element.
        static object Key(UIElement child) => child is ContentPresenter { Content: { } item } ? item : child;
        var order = InternalChildren.Cast<UIElement>().Select(Key).ToArray();
        var slide = UiOptions.TabSlide && lastLeft.Count > 0 && !order.SequenceEqual(lastOrder) &&
            !InternalChildren.Cast<UIElement>().Any(child => double.IsFinite(GetAnimatedWidth(child)));
        var left = new Dictionary<object, double>(count);
        foreach (UIElement child in InternalChildren)
        {
            var width = widths[index++];
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            if (slide && child is FrameworkElement header && lastLeft.TryGetValue(Key(child), out var oldLeft) && Math.Abs(oldLeft - x) > .5)
                ShellMotion.SettleHeader(header, oldLeft - x);
            left[Key(child)] = x;
            x += width;
        }
        lastLeft = left;
        lastOrder = order;
        ReportTabExtent(x);
        return finalSize;
    }

    private Dictionary<object, double> lastLeft = [];
    private object[] lastOrder = [];

    private void ReportTabExtent(double width)
    {
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not TabStripHostPanel host) continue;
            host.UpdateTabExtent(width);
            return;
        }
    }

    private double[] GetTabWidths(double availableWidth)
    {
        var pinned = InternalChildren.Cast<UIElement>().Select(child =>
            child is ContentPresenter { Content: BrowserTab tab } && tab.IsPinned).ToArray();
        var pinnedCount = pinned.Count(value => value);
        var groups = InternalChildren.Cast<UIElement>().Select(child =>
            child is ContentPresenter { Content: TabGroup group } ? Math.Clamp(52d + group.Name.Length * 6d, 72, 132) : 0).ToArray();
        var regularCount = Math.Max(1, pinned.Length - pinnedCount - groups.Count(width => width > 0));
        var maximum = Math.Max(MinimumTabWidth, MaximumTabWidth);
        var viewport = double.IsFinite(ViewportWidth) ? ViewportWidth : availableWidth;
        var width = double.IsFinite(viewport)
            ? Math.Clamp(Math.Max(0, viewport - pinnedCount * MinimumTabWidth - groups.Sum()) / regularCount, MinimumTabWidth, maximum)
            : maximum;
        return InternalChildren.Cast<UIElement>().Select((child, index) =>
        {
            var animatedWidth = GetAnimatedWidth(child);
            return double.IsFinite(animatedWidth) ? animatedWidth : groups[index] > 0 ? groups[index] : pinned[index] ? MinimumTabWidth : width;
        }).ToArray();
    }

    private static bool IsPositiveFinite(object value) => value is double width && double.IsFinite(width) && width > 0;
}

/// <summary>Places a tab viewport and its add button within the caption-free strip.</summary>
public sealed class TabStripHostPanel : Panel
{
    private double tabExtentWidth = double.NaN;

    public static readonly DependencyProperty PinnedTabCountProperty = DependencyProperty.Register(
        nameof(PinnedTabCount), typeof(int), typeof(TabStripHostPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public int PinnedTabCount { get => (int)GetValue(PinnedTabCountProperty); set => SetValue(PinnedTabCountProperty, value); }
    public static readonly DependencyProperty TabCountProperty = DependencyProperty.Register(
        nameof(TabCount), typeof(int), typeof(TabStripHostPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure),
        value => value is int count && count >= 0);

    public static readonly DependencyProperty MaximumTabWidthProperty = BrowserTabStripPanel.MaximumTabWidthProperty.AddOwner(
        typeof(TabStripHostPanel), new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public TabStripHostPanel() => ClipToBounds = true;

    public int TabCount
    {
        get => (int)GetValue(TabCountProperty);
        set => SetValue(TabCountProperty, value);
    }

    public double MaximumTabWidth
    {
        get => (double)GetValue(MaximumTabWidthProperty);
        set => SetValue(MaximumTabWidthProperty, value);
    }

    // Children are the ScrollViewer followed by the new-tab button. Keep this
    // host in the finite Grid column to the left of the reserved caption area.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count == 0) return new Size();

        var buttonWidth = 0d;
        var height = 0d;
        if (InternalChildren.Count > 1)
        {
            var button = InternalChildren[1];
            button.Measure(availableSize);
            buttonWidth = button.DesiredSize.Width;
            height = button.DesiredSize.Height;
        }

        var viewportWidth = GetViewportWidth(availableSize.Width, buttonWidth);
        InternalChildren[0].Measure(new Size(viewportWidth, availableSize.Height));
        height = Math.Max(height, InternalChildren[0].DesiredSize.Height);
        return new Size(viewportWidth + buttonWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count == 0) return finalSize;

        var buttonWidth = InternalChildren.Count > 1 ? InternalChildren[1].DesiredSize.Width : 0d;
        buttonWidth = Math.Min(buttonWidth, finalSize.Width);
        var viewportWidth = GetViewportWidth(finalSize.Width, buttonWidth);
        InternalChildren[0].Arrange(new Rect(0, 0, viewportWidth, finalSize.Height));
        if (InternalChildren.Count > 1)
        {
            // Keep the ScrollViewer width stable: its ActualWidth determines
            // the shared widths of unanimated tabs. Only the add button follows
            // the actual extent, occupying empty viewport space during a burn.
            var buttonX = double.IsFinite(tabExtentWidth) ? Math.Min(viewportWidth, tabExtentWidth) : viewportWidth;
            InternalChildren[1].Arrange(new Rect(buttonX, 0, buttonWidth, finalSize.Height));
        }
        return finalSize;
    }

    internal void UpdateTabExtent(double width)
    {
        if (tabExtentWidth == width) return;
        tabExtentWidth = width;
        InvalidateArrange();
    }

    private double GetViewportWidth(double availableWidth, double buttonWidth)
    {
        var desiredWidth = Math.Max(0, TabCount - PinnedTabCount) * MaximumTabWidth + PinnedTabCount * 36;
        return double.IsFinite(availableWidth)
            ? Math.Min(desiredWidth, Math.Max(0, availableWidth - buttonWidth))
            : desiredWidth;
    }
}
