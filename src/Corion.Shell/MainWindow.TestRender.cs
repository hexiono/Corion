#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Corion.Shell;

/// <summary>
/// Debug builds only: draws the native panels straight to PNG files so they can be checked without a click, a key press or
/// taking focus. Needs CORION_RENDER_TO; nothing is ever opened on screen. Not compiled into release builds.
/// </summary>
public partial class MainWindow
{
    private void StartTestRender()
    {
        if (Environment.GetEnvironmentVariable("CORION_RENDER_TO") is not { Length: > 0 } folder || testRendering) return;
        testRendering = true; // the first window only
        testFrontBefore = TestForeground(); TestProcess(testFrontBefore, out var before); if (before == Environment.ProcessId) testFrontBefore = 0;
        // Input priority, like a real mouse: every await in the checks comes back at this priority. At the default
        // (Background) the friend's flight timer starved them and carrying ran at 4 steps a second (2 Dec 2026).
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var (name, make) in Panels())
                try { SavePicture(make(), Path.Combine(folder, name + ".png")); }
                catch (Exception error) { File.WriteAllText(Path.Combine(folder, name + ".txt"), error.ToString()); }
            TestRealThings(folder);
        };
        timer.Start();
    }

    private async void TestRealThings(string folder)
    {
        var log = new List<string>();
        try
        {
            string State() => string.Join(", ", services.Downloads.GetSnapshot(downloadWindowScope, IsPrivateWindow).Select(item => item.FileName + "=" + item.State + " " + item.ReceivedBytes));
            log.Add("downloads " + State());
            var failed = services.Downloads.GetSnapshot(downloadWindowScope, IsPrivateWindow).FirstOrDefault(item => item.State is DownloadState.Interrupted or DownloadState.Cancelled);
            if (failed is not null) { log.Add("retry " + RetryDownload(failed)); await Task.Delay(4000); log.Add("after " + State()); }
            foreach (var row in downloadRows.Values) downloadRowsHost!.Children.Remove(row.Surface);
            downloadRowsHost!.Children.Clear(); downloadRows.Clear(); RefreshDownloadsPanel();
            SavePicture((Border)downloadsPopup!.Child, Path.Combine(folder, "real-downloads.png"));
            await RunTestChecks(folder, log);
        }
        catch (Exception error) { log.Add(error.ToString()); }
        File.WriteAllLines(Path.Combine(folder, "log.txt"), log); File.WriteAllText(Path.Combine(folder, "done.txt"), "");
    }

    private IEnumerable<(string, Func<FrameworkElement>)> Panels()
    {
        DownloadSnapshot Item(string file, DownloadState state, long got, long all, int minutes) => new(new(Guid.NewGuid(), 1, minutes), file, @"C:\" + file, "example.org", got, all, state == DownloadState.Downloading ? 2_400_000 : 0, 0, state, DateTime.UtcNow.AddMinutes(-minutes), false, "", true);
        Border Downloads(params DownloadSnapshot[] items)
        {
            downloadRowsHost!.Children.Clear();
            foreach (var item in items) { var row = new DownloadPanelRow(this, item); row.Update(item); downloadRowsHost.Children.Add(row.Surface); }
            downloadsEmpty!.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDownloadHunt(items); downloadHunt!.Tick = 5; downloadHunt.Redraw();
            return (Border)downloadsPopup!.Child;
        }
        yield return ("downloads-going", () => Downloads(Item("boar-hunt.mp4", DownloadState.Downloading, 52_000_000, 90_000_000, 0), Item("report.pdf", DownloadState.Interrupted, 1_300_000, 3_000_000, 2), Item("cave-painting.png", DownloadState.Complete, 2_000_000, 2_000_000, 5), Item("song.mp3", DownloadState.Complete, 500_000, 500_000, 9), Item("tools.zip", DownloadState.Paused, 4_000_000, 12_000_000, 20)));
        yield return ("downloads-failed", () => Downloads(Item("report.pdf", DownloadState.Interrupted, 1_300_000, 3_000_000, 2)));
        yield return ("downloads-done", () => { downloadCheerUntil = Environment.TickCount64 + 9000; return Downloads(Item("setup.exe", DownloadState.Complete, 3_000_000, 3_000_000, 1)); });
        yield return ("downloads-empty", () => Downloads());
        yield return ("extensions", () =>
        {
            InstalledExtension Fake(char id, string name, bool off) => new(new string(id, 32), name, "1.4.2", off, 3, "https://x/p.html", "https://x/o.html", "tabs, storage", null);
            var rows = new StackPanel(); var status = FlyoutText("Pin up to six to the toolbar. The arrows change their order.");
            var panel = new StackPanel(); panel.Children.Add(FlyoutText("Extensions", true)); panel.Children.Add(status); panel.Children.Add(rows);
            settings.Update("pinnedExtensions", new object[] { new string('a', 32), new string('b', 32) });
            FillExtensionRows(rows, [Fake('a', "Dark Reader", false), Fake('b', "Password keeper", false), Fake('c', "A very long extension name that has to be cut", false), Fake('d', "Old helper", true)], status);
            settings.Update("pinnedExtensions", Array.Empty<object>()); PinnedExtensionToolstrip.Children.Clear();
            return new Border { Child = panel, Width = 360, Style = (Style)FindResource("FlyoutSurfaceStyle"), Resources = Resources };
        });
        yield return ("shield", () =>
        {
            foreach (var (host, times) in new[] { ("doubleclick.net", 41), ("google-analytics.com", 18), ("ads.example", 9), ("tracker.one", 6), ("pixel.two", 4), ("beacon.three", 2), ("stats.four", 1), ("cdn.ads.five", 1), ("sync.six", 1), ("count.seven", 1), ("tag.eight", 1), ("trail.nine", 1) })
                for (var k = 0; k < times; k++) protection.Stats.Record("render.test", host, "render");
            UpdateProtection();
            shieldWall = new CaveStage(308, 124, 110, DrawShieldWall) { ManScale = .56 }; ShieldWallHost.Background = shieldWall.Background; shieldWall.Background = null; ShieldWallHost.Child = shieldWall;
            FillShieldWall("render.test", "render", true, 86); protection.Stats.ForgetPrivate("render");
            shieldSwing = 6; shieldWall.Redraw();
            return (Border)ShieldPopup.Child;
        });
        yield return ("tabcard", () =>
        {
            var tab = activeTab!; tab.JsHeapBytes = 84_000_000;
            return Card(tab);
        });
        yield return ("tabcard-asleep", () => { var tab = activeTab!; var view = Card(new SleepingTab(tab)); return view; });
        yield return ("burn", () =>
        {
            var panel = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(24, 24, 24)) };
            foreach (var part in new[] { .15, .4, .65, .9 }) panel.Children.Add(new Border { Width = 220, Height = 32, Margin = new Thickness(14, 14, 14, 6), CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromRgb(52, 52, 52)), Child = new BurnTabEffect { Width = 220, Height = 32, IsBurning = true, CharProgress = part, EmberIntensity = .9, EmberColor = Color.FromRgb(255, 130, 0) } });
            panel.Children.Add(new Image { Source = CaveStage.SleepingMark, Width = 112, Height = 72, Margin = new Thickness(14) });
            return panel;
        });
        yield return ("music", () => { var view = new StoneArtworkView { Width = 414, Height = 190 }; ((CaveStage)((Border)view.Child).Child).Tick = 2; view.SetArtwork(FaviconService.CorionIcon); return view; });
        yield return ("music-playing", () => { var view = new StoneArtworkView { Width = 414, Height = 190 }; var stage = (CaveStage)((Border)view.Child).Child; view.SetArtwork(FaviconService.CorionIcon); stage.Moving = true; stage.Tick = 8; stage.Redraw(); return view; });
        foreach (var (at, tick) in Enumerable.Range(0, 16).Select(at => (at, 30)))
            yield return ("log-" + at + "-" + tick, () =>
            {
                var window = new ReleaseAnnouncementWindow(this, ReadCurrentReleaseSummary()); window.ShowForPicture(at, tick);
                void Still(DependencyObject part) { if (part is UIElement element) { element.BeginAnimation(OpacityProperty, null); if (element.Opacity == 0) element.Opacity = 1; if (element.RenderTransform is TranslateTransform { IsFrozen: false } move) move.BeginAnimation(TranslateTransform.YProperty, null); } foreach (var child in LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()) Still(child); }
                Still((DependencyObject)window.Content); return Contents(window, 940, 700);
            });
        yield return ("profiles", () => Contents(new ProfilePickerWindow([new(null, "Default"), new("11111111111111111111111111111111", "School"), new("22222222222222222222222222222224", "Personal"), new("3333333333333333333333333333333a", "Work")], this), 720, 620));
        yield return ("pin", () => Contents(PinWindow.ForPicture(this, false), 430, 432));
        yield return ("pin-choose", () => Contents(PinWindow.ForPicture(this, true), 430, 500));
        yield return ("vault-setup", () => Contents(VaultSetupWindow.ForPicture(this, new CardVault(Path.Combine(Path.GetTempPath(), "corion-vault-picture.bin"))), 480, 650));
        yield return ("card-edit", () => Contents(new CardEditWindow(this, new SavedCard("x", "Holiday card", "Ugh Rockson", "4242424242424242", 4, 2031), "Edit card"), 460, 500));
        yield return ("card-pick", () => Contents(new CardPickWindow(this, [new("a", "Holiday card", "Ugh Rockson", "4242424242424242", 4, 2031), new("b", "Work", "Ugh Rockson", "5555555555554444", 11, 2029)], "shop.example"), 420, 640));
        yield return ("card-offer", () => Contents(new CardOfferWindow(this, new SavedCard("", "", "Ugh Rockson", "378282246310005", 9, 2030), "shop.example"), 420, 420));
        yield return ("task", () => Contents(new CompanionTaskWindow(this, "Ollama"), 480, 336));
        foreach (var (mood, tick) in new[] { ("Stand", 3), ("Jump", 5), ("Sit", 0), ("Sleep", 6), ("Work", 4), ("Work", 8), ("Held", 1), ("Held", 6), ("Fall", 4), ("Dazed", 3), ("Glad", 5), ("Walk", 4), ("Land", 1) })
            yield return ("friend-" + mood + tick, () => new CaveCompanion(this, "normal", 0).ForPicture(mood, tick));
        static Window StillWindow(Window window)
        {
            void Still(DependencyObject part) { if (part is UIElement element) { element.BeginAnimation(OpacityProperty, null); if (element.Opacity == 0) element.Opacity = 1; if (element.RenderTransform is TranslateTransform { IsFrozen: false } move) { move.BeginAnimation(TranslateTransform.YProperty, null); move.BeginAnimation(TranslateTransform.XProperty, null); } } foreach (var child in LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()) Still(child); }
            Still((DependencyObject)window.Content); return window;
        }
        for (var at = 0; at <= 4; at++) { var shown = at; yield return ("welcome-" + shown, () => Contents(StillWindow(new WelcomeSetupWindow(this, settings, () => { }).ForPicture(shown)), 900, 620)); }
        yield return ("permission-ask", () => Contents(StillWindow(new PermissionAskWindow(this, "https://meet.example.com", "https://meet.example.com", [SitePermission.Camera, SitePermission.Microphone])), 540, 380));
        yield return ("permission-review", () => Contents(StillWindow(new PermissionReviewWindow(this, "https://meet.example.com", null, false, [new("https://meet.example.com", "https://meet.example.com", SitePermission.Camera, PermissionDecision.Allow)], (_, _, _) => Task.CompletedTask, () => Task.CompletedTask)), 620, 560));
        yield return ("fireout", () => Contents(new FireOutWindow(this, 4), 420, 330));
        yield return ("palette", () =>
        {
            var icon = FaviconService.GlobeIcon;
            var view = new CommandPaletteWindow(this, "Command palette", "Search tabs, bookmarks, history, settings and actions, or ask a question.", () => true, _ => Task.CompletedTask);
            view.Suggest = text => [new("ask", text, "AI Hunting", "Ask your AI agent", "", DateTimeOffset.MaxValue) { Glyph = PaletteGlyph("hunting") }];
            view.ShowForPicture("why is the sky blue?", [new("a", "why is the sky blue?", "AI Hunting", "Ask your AI agent", "", default) { Glyph = PaletteGlyph("hunting") }, new("t", "Bhimbetka rock shelters", "Open tab", "en.wikipedia.org", "", default) { Icon = icon }, new("n", "New tab", "Command", "Open a fresh tab", "", default) { Glyph = PaletteGlyph("new"), Keys = "Ctrl+T" }, new("s", "Shield settings", "Settings", "Open this part of Settings", "", default) { Glyph = PaletteGlyph("settings") }, new("h", "cave paintings", "History", "Search again", "", default) { Glyph = PaletteGlyph("history") }], 2);
            return Contents(view, 860, 570);
        });
    }

    private sealed class SleepingTab(BrowserTab tab)
    {
        public ImageSource? PreviewImage => null;
        public string PreviewHint => "Sleeping tab";
        public string DisplayTitle => "Bhimbetka rock shelters";
        public string PreviewSite => "en.wikipedia.org";
        public ImageSource Favicon => tab.Favicon;
        public bool IsDormant => true;
        public string MemoryLabel => "Asleep, using no memory";
        public string SoundLabel => "";
    }

    private FrameworkElement Card(object tab) => new Border { Child = new ContentPresenter { Content = tab, ContentTemplate = (DataTemplate)FindResource("TabPreviewContent") }, Background = (Brush)FindResource("ChromeIdleTab"), CornerRadius = new CornerRadius(14), Resources = Resources };

    private static FrameworkElement Contents(Window window, double width, double height)
    {
        var content = (FrameworkElement)window.Content; window.Content = null;
        return new Border { Child = content, Width = width, Height = height, Background = window.Background, Resources = window.Resources };
    }

    private static void SavePicture(FrameworkElement element, string path)
    {
        TextElement_(element);
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); element.Arrange(new Rect(element.DesiredSize)); element.UpdateLayout();
        void Stages(DependencyObject part) { if (part is CaveStage stage) { if (stage.Children.Count == 0) stage.Redraw(); return; } for (var k = 0; k < VisualTreeHelper.GetChildrenCount(part); k++) Stages(VisualTreeHelper.GetChild(part, k)); }
        Stages(element); element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); element.UpdateLayout();
        var picture = new RenderTargetBitmap((int)(element.DesiredSize.Width * 1.5), (int)(element.DesiredSize.Height * 1.5), 144, 144, PixelFormats.Pbgra32);
        picture.Render(element);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(path); png.Save(file);
    }

    private static void TextElement_(FrameworkElement element) { System.Windows.Documents.TextElement.SetFontFamily(element, new FontFamily("Segoe UI")); System.Windows.Documents.TextElement.SetForeground(element, Brushes.WhiteSmoke); }
}
#endif
