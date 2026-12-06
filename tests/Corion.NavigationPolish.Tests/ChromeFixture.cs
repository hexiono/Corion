using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Corion.Shell;

internal static class ChromeFixture
{
    internal static IEnumerable<(string Name, Action Run)> Tests()
    {
        yield return ("tab search template shows its actual result title and favicon", () =>
        {
            var template = LoadTemplate(tabSearch: true);
            var image = new DrawingImage();
            var row = new MainWindow().DescribeSearchResult(new BrowserTab { Favicon = image });
            var host = new ContentControl { Content = row, ContentTemplate = template, Width = 360, Height = 52 };
            Layout(host, 360, 52);
            Check(FindChildren<TextBlock>(host).Any(text => text.Text == "Course Notes"), "The real Title must be displayed.");
            Check(FindChildren<Image>(host).Any(icon => ReferenceEquals(icon.Source, image)), "The result must show its local icon.");
        });
        yield return ("inactive headers are transparent while the selected tab has a rounded surface", () =>
        {
            var tabs = new ObservableCollection<object> { new BrowserTab(), new BrowserTab { IsSelected = true } };
            var host = CreateStrip(tabs);
            var first = Surface(host, 0); var selected = Surface(host, 1);
            Check(first.Background is SolidColorBrush { Color.A: 0 }, "Inactive tab background must be transparent.");
            Check(first.BorderThickness == new Thickness(0), "Inactive tabs must not carry a heavy border.");
            Check(selected.CornerRadius.TopLeft >= 6, "Selected tab must retain its rounded pill.");
            Check(selected.Background is SolidColorBrush { Color.A: > 0 }, "Selected tab must remain visible.");
        });
        yield return ("dividers appear only between adjacent inactive tabs and react to selection", () =>
        {
            var first = new BrowserTab(); var middle = new BrowserTab(); var last = new BrowserTab();
            var tabs = new ObservableCollection<object> { first, middle, last };
            var host = CreateStrip(tabs);
            Check(!Divider(host, 0), "The first tab has no preceding divider.");
            Check(Divider(host, 1) && Divider(host, 2), "Both inactive neighbors need a subtle divider.");
            middle.IsSelected = true; Pump();
            Check(!Divider(host, 1) && !Divider(host, 2), "Neither side of an active tab has a divider.");
            middle.IsSelected = false; Pump();
            Check(Divider(host, 1) && Divider(host, 2), "Deselecting restores both dividers.");
            first.IsBurning = true; Pump();
            Check(!Divider(host, 1), "A burning neighbor does not leave a stray divider.");
            tabs.Insert(1, new TabGroup(Guid.NewGuid().ToString(), "Study", false)); Layout(host, 660, 32);
            Check(!Divider(host, 2), "A group heading interrupts adjacent tabs.");
            tabs.RemoveAt(1); tabs.Move(2, 0); Layout(host, 660, 32);
            Check(!Divider(host, 0), "Reordering never adds a leading divider.");
        });
        yield return ("burn keeps its layout slot during the deliberate ember phase", () =>
        {
            var shell = new MainWindow();
            var burn = shell.StartBurnFixture();
            if (!ShellMotion.Enabled) { Check(burn.Task.IsCompletedSuccessfully, "Motion-disabled burn finishes immediately."); return; }
            shell.SeekBurnFixture(burn.Tab, 300);
            Check(Math.Abs(BrowserTabStripPanel.GetAnimatedWidth(burn.Header) - burn.Width) < .01,
                "Burn must preserve width through 300ms instead of laying out every ember frame.");
            shell.ResetBurnFixture(burn.Tab);
        });
        yield return ("burn completion waits for its finite slower animation before teardown can continue", () =>
        {
            var shell = new MainWindow(); var timer = Stopwatch.StartNew();
            var burn = shell.StartBurnFixture();
            if (ShellMotion.Enabled)
            {
                Wait(burn.Task);
                Check(timer.ElapsedMilliseconds >= 500, "Completion must follow the slower burn, not the former 450ms clock.");
                Check(timer.ElapsedMilliseconds < 2000, "Burn must complete without an indefinite clock.");
                Console.WriteLine($"  Burn clock: {ShellMotion.Burn.TotalMilliseconds:0}ms configured; {timer.ElapsedMilliseconds}ms observed.");
            }
            Check(burn.Task.IsCompletedSuccessfully, "A completed burn releases its caller.");
            Check(BrowserTabStripPanel.GetAnimatedWidth(burn.Header) == 0 && burn.Header.Opacity == 0,
                "Final managed visuals must be stored before completion releases purge/disposal.");
            Check(!burn.Header.HasAnimatedProperties, "Completion removes animation clocks.");
            shell.ResetBurnFixture(burn.Tab);
        });
        yield return ("an early burn completion clears clocks and releases its caller immediately", () =>
        {
            var shell = new MainWindow(); var burn = shell.StartBurnFixture();
            shell.CompleteBurnFixture(burn.Tab);
            Check(burn.Task.IsCompletedSuccessfully && !burn.Header.HasAnimatedProperties,
                "The fast completion path must release its caller with no header clocks.");
            Check(BrowserTabStripPanel.GetAnimatedWidth(burn.Header) == 0 && burn.Header.Opacity == 0,
                "The fast completion path stores the collapsed state.");
            shell.ResetBurnFixture(burn.Tab);
        });
        yield return ("cached burn vectors render char progress and reset without bitmap work", () =>
        {
            var effect = new BurnTabEffect { IsBurning = true, EmberIntensity = .8, CharProgress = .5 };
            Layout(effect, 220, 32);
            var frame = Snapshot(effect, 220, 32, 1);
            var pixels = new byte[220 * 32 * 4]; frame.CopyPixels(pixels, 220 * 4, 0);
            Check(pixels[(16 * 220 + 10) * 4 + 2] == 0 && pixels[(16 * 220 + 10) * 4 + 3] == 255,
                "The consumed half must be opaque char.");
            Check(pixels[(16 * 220 + 200) * 4 + 2] > 0, "The remaining half must retain its ember glow.");
            effect.IsBurning = false; Layout(effect, 220, 32);
            Snapshot(effect, 220, 32, 1).CopyPixels(pixels, 220 * 4, 0);
            Check(pixels[(16 * 220 + 10) * 4 + 3] == 0, "Reset must remove the burn overlay.");
        });
        yield return ("tab and dropdown templates render at common display scales", () =>
        {
            var output = Path.Combine("obj", "navigation-polish-validation"); Directory.CreateDirectory(output);
            var tabs = new ObservableCollection<object>
            {
                new BrowserTab { Title = "YouTube", Favicon = SuggestionIcons.BundledWebsiteIcon("https://www.youtube.com/")! },
                new BrowserTab { Title = "GitHub", Favicon = SuggestionIcons.BundledWebsiteIcon("https://github.com/")! },
                new BrowserTab { Title = "Reading notes", IsSelected = true, Favicon = SuggestionIcons.BundledWebsiteIcon("https://www.reddit.com/")! }
            };
            var strip = CreateStrip(tabs);
            var border = new Border { Background = (Brush)strip.Resources["ChromeBackground"], Padding = new Thickness(8, 4, 8, 4), Child = strip };
            Layout(border, 676, 44);
            var row = new MainWindow().DescribeSearchResult((BrowserTab)tabs[0]);
            var search = new ContentControl { Content = row, ContentTemplate = LoadTemplate(true), Resources = Resources(),
                Background = Brushes.Transparent, Foreground = (Brush)strip.Resources["ChromeText"], Padding = new Thickness(8, 6, 8, 6) };
            var searchBorder = new Border { Background = (Brush)strip.Resources["ChromePanel"], Child = search };
            Layout(searchBorder, 360, 54);
            foreach (var scale in new[] { 1d, 1.5, 2d })
            {
                Save(Snapshot(border, 676, 44, scale), Path.Combine(output, $"tab-strip-{scale * 100:0}.png"));
                Save(Snapshot(searchBorder, 360, 54, scale), Path.Combine(output, $"tab-dropdown-{scale * 100:0}.png"));
            }
        });
    }

    private static ResourceDictionary Resources()
    {
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine("src", "Corion.Shell", "MainWindow.xaml"));
        var dictionary = new XElement(ns + "ResourceDictionary", document.Root!.Element(ns + "Window.Resources")!.Elements());
        dictionary.SetAttributeValue("xmlns", ns.NamespaceName);
        dictionary.SetAttributeValue(XNamespace.Xmlns + "x", x.NamespaceName);
        dictionary.SetAttributeValue(XNamespace.Xmlns + "local", "clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests");
        foreach (var setter in dictionary.Descendants(ns + "Setter").Where(element =>
            element.Attribute("Property")?.Value == "local:ShellMotion.Feedback").ToArray()) setter.Remove();
        var result = (ResourceDictionary)XamlReader.Parse(dictionary.ToString());
        result["TabSurfaceMargin"] = new Thickness(2, 3, 2, 3);
        result["TabSurfaceRadius"] = new CornerRadius(8);
        result["TabMarkerBrush"] = Brushes.White;
        return result;
    }
    private static DataTemplate LoadTemplate(bool tabSearch)
    {
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine("src", "Corion.Shell", "MainWindow.xaml"));
        var original = tabSearch
            ? document.Descendants(ns + "ListBox").Single(element => element.Attribute(x + "Name")?.Value == "TabSearchResults")
                .Element(ns + "ListBox.ItemTemplate")!.Element(ns + "DataTemplate")!
            : document.Descendants(ns + "DataTemplate").First(element => element.Attribute("DataType")?.Value.Contains("local:BrowserTab", StringComparison.Ordinal) == true);
        var copy = new XElement(original);
        foreach (var element in copy.DescendantsAndSelf().Where(element => element.Name.NamespaceName == "clr-namespace:Corion.Shell"))
            element.Name = XName.Get(element.Name.LocalName, "clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests");
        copy.SetAttributeValue(XNamespace.Xmlns + "local", "clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests");
        copy.SetAttributeValue(XNamespace.Xmlns + "chrome", "clr-namespace:System.Windows.Shell;assembly=PresentationFramework");
        copy.SetAttributeValue(XNamespace.Xmlns + "x", x.NamespaceName);
        foreach (var tooltip in copy.Descendants(ns + "Border.ToolTip").ToArray()) tooltip.Remove();
        var events = new HashSet<string> { "Click", "Opened", "PreviewMouseLeftButtonDown", "PreviewMouseMove", "PreviewMouseLeftButtonUp", "LostMouseCapture", "PreviewMouseRightButtonUp" };
        foreach (var attribute in copy.DescendantsAndSelf().Attributes().Where(attribute => events.Contains(attribute.Name.LocalName)).ToArray()) attribute.Remove();
        copy.SetAttributeValue(x + "Key", "FixtureTemplate");
        var wrapper = new XElement(ns + "ResourceDictionary", document.Root!.Element(ns + "Window.Resources")!.Elements(), copy);
        wrapper.SetAttributeValue("xmlns", ns.NamespaceName);
        wrapper.SetAttributeValue(XNamespace.Xmlns + "x", x.NamespaceName);
        wrapper.SetAttributeValue(XNamespace.Xmlns + "local", "clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests");
        foreach (var setter in wrapper.Descendants(ns + "Setter").Where(element =>
            element.Attribute("Property")?.Value == "local:ShellMotion.Feedback").ToArray()) setter.Remove();
        var parsed = (ResourceDictionary)XamlReader.Parse(wrapper.ToString());
        return (DataTemplate)parsed["FixtureTemplate"];
    }
    private static ItemsControl CreateStrip(ObservableCollection<object> tabs)
    {
        var host = new ItemsControl { ItemsSource = tabs, ItemTemplate = LoadTemplate(false), Resources = Resources() };
        host.Template = (ControlTemplate)XamlReader.Parse("<ControlTemplate TargetType='ItemsControl' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsPresenter/></ControlTemplate>");
        host.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:local='clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests'><local:BrowserTabStripPanel MaximumTabWidth='220'/></ItemsPanelTemplate>");
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine("src", "Corion.Shell", "MainWindow.xaml"));
        var style = new XElement(document.Descendants(ns + "ItemsControl").Single(element => element.Attribute(x + "Name")?.Value == "TabHeaders")
            .Element(ns + "ItemsControl.ItemContainerStyle")!.Element(ns + "Style")!);
        style.SetAttributeValue("xmlns", ns.NamespaceName);
        style.SetAttributeValue(XNamespace.Xmlns + "local", "clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests");
        host.ItemContainerStyle = (Style)XamlReader.Parse(style.ToString());
        Layout(host, 660, 32); return host;
    }
    private static Border Surface(ItemsControl host, int index) =>
        FindChildren<Border>((DependencyObject)host.ItemContainerGenerator.ContainerFromIndex(index))
            .Single(border => border.Name == "TabSurface");
    private static bool Divider(ItemsControl host, int index) =>
        FindChildren<Border>(Surface(host, index)).FirstOrDefault(border => border.Name == "InactiveTabDivider")?.Visibility == Visibility.Visible;
    private static IEnumerable<T> FindChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var nested in FindChildren<T>(child)) yield return nested;
        }
    }
    private static void Layout(FrameworkElement element, double width, double height)
    { element.Measure(new Size(width, height)); element.Arrange(new Rect(0, 0, width, height)); element.UpdateLayout(); Pump(); }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Wait(Task completion)
    {
        var frame = new DispatcherFrame(); var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Normal,
            (_, _) => { if (completion.IsCompleted || watch.ElapsedMilliseconds > 2500) frame.Continue = false; }, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame); timer.Stop();
    }
    private static void Check(bool value, string description) { if (!value) throw new InvalidOperationException(description); }
    private static RenderTargetBitmap Snapshot(Visual visual, int width, int height, double scale)
    {
        var frame = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        frame.Render(visual); return frame;
    }
    private static void Save(BitmapSource frame, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(frame));
        using var file = File.Create(path); encoder.Save(file);
    }
}

namespace Corion.Shell
{
    public partial class MainWindow
    {
        internal (BrowserTab Tab, FrameworkElement Header, double Width, Task Task) StartBurnFixture()
        {
            var tab = new BrowserTab();
            TabHeaders.Template = (ControlTemplate)XamlReader.Parse("<ControlTemplate TargetType='ItemsControl' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsPresenter/></ControlTemplate>");
            TabHeaders.ItemTemplate = (DataTemplate)XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:local='clr-namespace:Corion.Shell;assembly=Corion.NavigationPolish.Tests'><local:BurnTabEffect Width='220' Height='32'/></DataTemplate>");
            TabHeaders.ItemsSource = new[] { tab };
            TabHeaders.Measure(new Size(220, 32)); TabHeaders.Arrange(new Rect(0, 0, 220, 32)); TabHeaders.UpdateLayout();
            var task = BeginBurnAnimationAsync(tab);
            var header = burnAnimations[tab].Header;
            return (tab, header, header.ActualWidth, task);
        }
        internal void SeekBurnFixture(BrowserTab tab, double milliseconds) => burnAnimations[tab].Storyboard.SeekAlignedToLastTick(
            this, TimeSpan.FromMilliseconds(milliseconds), TimeSeekOrigin.BeginTime);
        internal void ResetBurnFixture(BrowserTab tab) => ResetBurnAnimation(tab);
        internal void CompleteBurnFixture(BrowserTab tab) => CompleteBurnAnimation(tab, burnAnimations[tab]);
    }
}
