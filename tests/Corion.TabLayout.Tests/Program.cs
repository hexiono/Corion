using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Corion.Shell;

namespace Corion.TabLayout.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            var tests = new (string Name, Action Run)[]
            {
                ("add button follows regular header collapse without changing neighboring widths", () =>
                {
                    var layout = new LayoutFixture(700, false, false, false);
                    Equal(600, layout.ViewportWidth, "Initial viewport");
                    Equal(600, layout.ButtonX, "Initial add button");
                    layout.SetWidth(1, 100);
                    Equal(500, layout.ButtonX, "Add button after collapse");
                    Equal(600, layout.ViewportWidth, "Stable viewport");
                    Equal(200, layout.HeaderWidth(0), "Leading regular width");
                    Equal(200, layout.HeaderWidth(2), "Trailing regular width");
                    Equal(300, layout.HeaderX(2), "Trailing header shifted left");
                }),
                ("concurrent collapses use aggregate extent and independent reset", () =>
                {
                    var layout = new LayoutFixture(700, false, false, false);
                    layout.SetWidth(0, 100);
                    layout.SetWidth(1, 50);
                    Equal(350, layout.ButtonX, "Combined collapsed extent");
                    Equal(600, layout.ViewportWidth, "Stable viewport during both collapses");
                    layout.SetWidth(0, double.NaN);
                    Equal(450, layout.ButtonX, "Reset keeps other collapse");
                    Equal(50, layout.HeaderWidth(1), "Other animation width retained");
                    layout.SetWidth(1, double.NaN);
                    Equal(600, layout.ButtonX, "Both headers restored");
                }),
                ("pinned and regular header collapses both move the add button", () =>
                {
                    var layout = new LayoutFixture(700, true, true, false, false);
                    Equal(472, layout.ButtonX, "Two pinned and two regular tabs");
                    layout.SetWidth(0, 10);
                    Equal(446, layout.ButtonX, "Pinned collapse extent");
                    Equal(10, layout.HeaderX(1), "Following pinned tab shifted");
                    layout.SetWidth(2, 50);
                    Equal(296, layout.ButtonX, "Combined pinned and regular collapse");
                    Equal(472, layout.ViewportWidth, "Pinned viewport stays stable");
                    Equal(36, layout.HeaderWidth(1), "Other pinned width");
                    Equal(200, layout.HeaderWidth(3), "Other regular width");
                }),
                ("minimum width overflow keeps the add button at the viewport until tabs fit", () =>
                {
                    var layout = new LayoutFixture(132, false, false, false, false);
                    Equal(100, layout.ViewportWidth, "Narrow viewport");
                    Equal(100, layout.ButtonX, "Overflow add button");
                    Equal(36, layout.HeaderWidth(3), "Minimum regular width");
                    layout.SetWidth(0, 0);
                    Equal(100, layout.ButtonX, "Remaining extent still overflows");
                    layout.SetWidth(1, 0);
                    Equal(72, layout.ButtonX, "Add button follows extent once tabs fit");
                    Equal(100, layout.ViewportWidth, "Viewport remains stable below overflow");
                    Equal(36, layout.HeaderWidth(2), "Surviving tab retains minimum width");
                }),
                ("removing a collapsed tab uses the current collection extent", () =>
                {
                    var layout = new LayoutFixture(700, false, false, false);
                    layout.SetWidth(1, 0);
                    Equal(400, layout.ButtonX, "Collapsed tab occupies no extent");
                    layout.RemoveHeader(1);
                    Equal(400, layout.ButtonX, "Removal keeps the button at the remaining tabs");
                    Equal(400, layout.ViewportWidth, "Collection change updates normal viewport");
                    layout.RemoveHeader(1);
                    layout.RemoveHeader(0);
                    Equal(0, layout.ButtonX, "Empty strip button origin");
                    Equal(0, layout.ViewportWidth, "Empty strip viewport");
                }),
                ("a viewport narrower than the add button remains within the host", () =>
                {
                    var layout = new LayoutFixture(20, true, false);
                    Equal(0, layout.ViewportWidth, "No room for a tab viewport");
                    Equal(0, layout.ButtonX, "Button remains at the origin");
                    Equal(20, layout.ButtonSlotWidth, "Button layout slot stays within the host");
                })
            };

            var failures = 0;
            foreach (var (name, run) in tests)
            {
                try
                {
                    run();
                    Console.WriteLine("PASS: " + name);
                }
                catch (Exception failure)
                {
                    failures++;
                    Console.Error.WriteLine("FAIL: " + name + ": " + failure.Message);
                }
            }
            Console.WriteLine($"{tests.Length - failures}/{tests.Length} layout checks passed.");
            return failures == 0 ? 0 : 1;
        }

        private static void Equal(double expected, double actual, string label)
        {
            if (!double.IsFinite(actual) || Math.Abs(expected - actual) > .001)
                throw new InvalidOperationException($"{label}: expected {expected}, got {actual}.");
        }

        // These fixtures run WPF measure/arrange on an STA thread without a
        // Window, HWND-hosted browser, CefSharp dependency or test package.
        private sealed class LayoutFixture
        {
            private readonly Size availableSize;
            private readonly TabStripHostPanel host;
            private readonly ScrollViewer scroll;
            private readonly BrowserTabStripPanel panel;
            private readonly Border addButton = new() { Width = 32, Height = 32 };

            public LayoutFixture(double width, params bool[] pinned)
            {
                availableSize = new Size(width, 32);
                host = new TabStripHostPanel { TabCount = pinned.Length, PinnedTabCount = pinned.Count(value => value) };
                panel = new BrowserTabStripPanel();
                scroll = new ScrollViewer
                {
                    Content = panel,
                    CanContentScroll = false,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                foreach (var isPinned in pinned)
                    panel.Children.Add(new ContentPresenter
                    {
                        Content = new BrowserTab { IsPinned = isPinned },
                        ContentTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(Border)) },
                        ClipToBounds = true
                    });
                panel.SetBinding(BrowserTabStripPanel.ViewportWidthProperty,
                    new Binding(nameof(FrameworkElement.ActualWidth)) { Source = scroll });
                host.Children.Add(scroll);
                host.Children.Add(addButton);
                Layout();
            }

            public double ViewportWidth => scroll.ActualWidth;
            public double ButtonX => VisualTreeHelper.GetOffset(addButton).X;
            public double ButtonSlotWidth => LayoutInformation.GetLayoutSlot(addButton).Width;
            public double HeaderWidth(int index) => panel.Children[index].RenderSize.Width;
            public double HeaderX(int index) => VisualTreeHelper.GetOffset(panel.Children[index]).X;

            public void SetWidth(int index, double width)
            {
                BrowserTabStripPanel.SetAnimatedWidth(panel.Children[index], width);
                host.UpdateLayout();
            }

            public void RemoveHeader(int index)
            {
                panel.Children.RemoveAt(index);
                host.TabCount = panel.Children.Count;
                host.PinnedTabCount = panel.Children.Cast<ContentPresenter>().Count(child => ((BrowserTab)child.Content).IsPinned);
                host.UpdateLayout();
            }

            private void Layout()
            {
                for (var pass = 0; pass < 3; pass++)
                {
                    host.InvalidateMeasure();
                    host.Measure(availableSize);
                    host.Arrange(new Rect(new Point(), availableSize));
                    BindingOperations.GetBindingExpression(panel, BrowserTabStripPanel.ViewportWidthProperty)?.UpdateTarget();
                }
                host.UpdateLayout();
            }
        }
    }
}

namespace Corion.Shell
{
    // The production panel only reads this model member; keeping its contract
    // here lets the layout harness exclude the native browser runtime.
    public sealed class BrowserTab
    {
        public bool IsPinned { get; init; }
    }
}
