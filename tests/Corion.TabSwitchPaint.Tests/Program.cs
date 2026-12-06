using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class Program
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static int result;
    private static string evidence = "";
    private static object Get(object owner, string name)
    {
        for (var type = owner.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, All) is { } property) return property.GetValue(owner)!;
            if (type.GetField(name, All) is { } field) return field.GetValue(owner)!;
        }
        throw new InvalidOperationException("Missing " + name);
    }
    private static object? Call(object owner, string name, params object?[] arguments)
    {
        var method = owner.GetType().GetMethods(All).First(candidate => candidate.Name == name &&
            candidate.GetParameters().Length >= arguments.Length && candidate.GetParameters().Skip(arguments.Length).All(parameter => parameter.HasDefaultValue) &&
            candidate.GetParameters().Take(arguments.Length).Select((parameter, index) => arguments[index] is null || parameter.ParameterType.IsInstanceOfType(arguments[index])).All(match => match));
        return method.Invoke(owner, method.GetParameters().Select((parameter, index) => index < arguments.Length ? arguments[index] : parameter.DefaultValue).ToArray());
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
    private static ChromiumWebBrowser Browser(object tab) => (ChromiumWebBrowser)Get(tab, "Browser");
    private static async Task Wait(Func<bool> predicate, string description, int milliseconds = 20000)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate())
        {
            if (watch.ElapsedMilliseconds > milliseconds) throw new TimeoutException(description);
            await Task.Delay(30);
        }
    }
    private static async Task<object?> Js(ChromiumWebBrowser browser, string script)
    {
        var response = await browser.EvaluateScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(10));
        if (!response.Success) throw new InvalidOperationException(response.Message);
        return response.Result;
    }
    private static async Task Ready(object tab)
    {
        var browser = Browser(tab);
        await Wait(() => browser.IsBrowserInitialized && browser.CanExecuteJavascriptInMainFrame, "Browser initialization");
        await Wait(() => !(bool)Get(Get(browser, "Presentation"), "IsWaiting"), "Page reveal");
    }
    private static Rect NativeRect(ChromiumWebBrowser browser)
    {
        if (!GetClientRect(browser.GetBrowserHost().GetWindowHandle(), out var bounds)) throw new InvalidOperationException("Native bounds unavailable.");
        return new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }
    [STAThread]
    private static int Main()
    {
        var profile = Path.Combine(Path.GetTempPath(), "Corion-retained-320-" + Guid.NewGuid().ToString("N"));
        evidence = Path.GetFullPath("obj/update-320/tab-switch-paint");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(evidence);
        Console.WriteLine("Isolated profile: " + profile);
        Console.WriteLine("Corion assembly: " + typeof(App).Assembly.Location);
        var paths = typeof(App).Assembly.GetType("Corion.Shell.ProfilePaths")!;
        paths.GetProperty("DataDirectory", All)!.SetValue(null, profile);
        paths.GetProperty("CurrentDisplayName", All)!.SetValue(null, "Tab switch fixture");
        var app = new FixtureApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using (var source = typeof(Program).Assembly.GetManifestResourceStream("Corion.Test.AppResources")!)
        {
            var doc = XDocument.Load(source); XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            app.Resources = (ResourceDictionary)XamlReader.Parse(new XElement(ns + "ResourceDictionary", new XAttribute("xmlns", ns.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"), doc.Root!.Element(ns + "Application.Resources")!.Elements()).ToString());
        }
        CefSharpSettings.ShutdownOnExit = false; Cef.EnableWaitForBrowsersToClose();
        using var settings = new CefSettings { RootCachePath = Path.Combine(profile, "CEF"), CachePath = Path.Combine(profile, "CEF", "Default"),
            BackgroundColor = Cef.ColorSetARGB(255, 26, 23, 21), LogFile = Path.Combine(profile, "cef.log"), LogSeverity = LogSeverity.Warning };
        settings.RegisterScheme(new CefCustomScheme { SchemeName = "corion-bg", DomainName = "gif", IsStandard = true, IsSecure = true, IsCorsEnabled = true, IsFetchEnabled = true });
        if (!Cef.Initialize(settings, performDependencyCheck: true)) throw new InvalidOperationException("CEF initialization failed.");
        typeof(App).GetField("cefInitialized", All)!.SetValue(app, true);
        var services = Activator.CreateInstance(typeof(App).Assembly.GetType("Corion.Shell.BrowserServices")!)!;
        typeof(App).GetProperty("Services", All)!.SetValue(app, services);
        if (Environment.GetEnvironmentVariable("CORION_TEST_NO_PREVIEWS") == "1")
        {
            Call(Get(services, "Settings"), "Update", "showTabPreviews", false);
            Console.WriteLine("Diagnostic run: tab preview capture disabled in this isolated profile.");
        }
        Call(Get(services, "Recovery"), "BeginBrowserRun");
        var address = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
        var window = new MainWindow(address, restoreStartup: false) { ShowInTaskbar = false, Width = 1100, Height = 760,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 2000, Top = 60, Topmost = true }; // monitor 2: test windows never cover the main screen
        ((IList)Get(app, "browserWindows")).Add(window); app.MainWindow = window;
        window.Show();
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await Verify(window); }
            catch (Exception failure) { result = 1; Console.Error.WriteLine(failure); }
            finally
            {
                try
                {
                    var closing = ((IList)Get(window, "tabs")).Cast<object>().Select(tab => (Task)Get(tab, "AllBrowsersClosed")).ToArray();
                    Call(window, "EndModsEditor"); window.Close();
                    await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(15));
                    app.Shutdown(result);
                }
                catch (Exception failure) { result = 1; Console.Error.WriteLine(failure); app.Shutdown(result); }
            }
        }));
        app.Run(); return result;
    }
    private static async Task Verify(MainWindow window)
    {
        var tabs = (IList)Get(window, "tabs"); var home = tabs[0]!; await Ready(home);
        var browser = Browser(home); var identity = browser.GetBrowser().Identifier;
        var nativeHost = browser.Handle; var nativeChild = browser.GetBrowserHost().GetWindowHandle();
        var nativeHostParent = GetParent(nativeHost); var nativeChildParent = GetParent(nativeChild);
        var documentId = Get(Get(browser, "Presentation"), "DocumentId");
        var nativeActive = NativeRect(browser);
        await Js(browser, "window.__retainedNonce=crypto.randomUUID();const field=document.getElementById('search-input');field.value='unfinished 320';field.focus();field.setSelectionRange(3,8);true");
        var nonce = await Js(browser, "window.__retainedNonce");
        var sibling = Call(window, "AddTab", null, true, false)!; await Ready(sibling);
        window.UpdateLayout(); await Task.Delay(50);
        var nativeInactive = NativeRect(browser);
        var viewport = await Js(browser, "JSON.stringify({width:innerWidth,height:innerHeight,nonce:__retainedNonce})");
        Console.WriteLine($"Native active={nativeActive}, inactive={nativeInactive}, WPF={browser.ActualWidth}x{browser.ActualHeight}, renderer={viewport}");
        if (Environment.GetCommandLineArgs().Contains("--paint-baseline", StringComparer.Ordinal))
        {
            await VerifyNativePaint(window, home, sibling);
            return;
        }
        Check(nativeInactive.Width > 100 && nativeInactive.Height > 100, "inactive loaded CEF child retains a nonzero native viewport");
        Console.WriteLine($"Visibility firstLogical={Call(window, "IsTabPresented", home)}, secondLogical={Call(window, "IsTabPresented", sibling)}, firstNative={IsWindowVisible(browser.Handle)}, secondNative={IsWindowVisible(Browser(sibling).Handle)}, firstHit={((UIElement)Get(home, "Container")).IsHitTestVisible}");
        Check(!(bool)Call(window, "IsTabPresented", home)! && (bool)Call(window, "IsTabPresented", sibling)! &&
            !IsWindowVisible(browser.Handle) && IsWindowVisible(Browser(sibling).Handle) && !((UIElement)Get(home, "Container")).IsHitTestVisible,
            "native host visibility and hit testing follow logical tab presentation");
        var starts = 0; browser.FrameLoadStart += (_, args) => { if (args.Frame.IsMain) Interlocked.Increment(ref starts); };
        for (var index = 0; index < 24; index++) { Call(window, "SelectTab", home); Call(window, "SelectTab", sibling); }
        Call(window, "SelectTab", home); window.UpdateLayout();
        Check(browser.Handle == nativeHost && browser.GetBrowserHost().GetWindowHandle() == nativeChild &&
            GetParent(nativeHost) == nativeHostParent && GetParent(nativeChild) == nativeChildParent,
            "rapid tab switching retains both native HWND identities and their original native parents");
        Check(browser.GetBrowser().Identifier == identity && Equals(nonce, await Js(browser, "__retainedNonce")) &&
            Equals(documentId, Get(Get(browser, "Presentation"), "DocumentId")) &&
            await Js(browser, "(()=>{const field=document.getElementById('search-input');return field.value==='unfinished 320'&&field.selectionStart===3&&field.selectionEnd===8})()") is true && starts == 0,
            "24 rapid switches preserve browser ID, document nonce, unfinished form/caret state and main-frame navigation count");
        var privateTab = Call(window, "AddTab", null, true, true)!; await Ready(privateTab);
        var privateBrowser = Browser(privateTab); var privateId = privateBrowser.GetBrowser().Identifier;
        await Js(privateBrowser, "window.__retainedPrivate='private 320';document.getElementById('private-query').value='unfinished private';true");
        Call(window, "SelectTab", home); Call(window, "SelectTab", privateTab);
        Check(privateBrowser.GetBrowser().Identifier == privateId && await Js(privateBrowser,
            "__retainedPrivate==='private 320' && document.getElementById('private-query').value==='unfinished private'") is true,
            "private tab document and unfinished form survive normal/private switches");
        Call(window, "SelectTab", home);
        await Js(browser, "window.__fixtureTicks=0;window.__fixtureRaf=0;window.__fixtureInterval=setInterval(()=>__fixtureTicks++,10);window.__fixtureAnimate=()=>{__fixtureRaf++;requestAnimationFrame(__fixtureAnimate)};requestAnimationFrame(__fixtureAnimate);true");
        await Task.Delay(250);
        var activeActivity = await Js(browser, "JSON.stringify({visibility:document.visibilityState,ticks:__fixtureTicks,raf:__fixtureRaf})");
        await Js(browser, "__fixtureTicks=0;__fixtureRaf=0;true");
        Call(window, "SelectTab", sibling); await Task.Delay(250);
        var hiddenActivity = await Js(browser, "JSON.stringify({visibility:document.visibilityState,ticks:__fixtureTicks,raf:__fixtureRaf})");
        Console.WriteLine($"Activity active={activeActivity}; inactive={hiddenActivity}");
        await Js(browser, "clearInterval(__fixtureInterval);true");
        await VerifyNativePaint(window, home, sibling);
        Call(window, "SelectTab", home); Call(window, "StartSplitView", home); window.UpdateLayout(); await Task.Delay(50);
        Check(NativeRect(browser).Width > 100 && browser.GetBrowser().Identifier == identity && Equals(nonce, await Js(browser, "__retainedNonce")),
            "split view resizes the retained document without replacing it");
        Call(window, "EndSplitView"); window.Width = 1180; window.Height = 820; window.UpdateLayout();
        window.WindowState = WindowState.Maximized; await Task.Delay(80); window.WindowState = WindowState.Normal; window.UpdateLayout();
        Check(browser.GetBrowser().Identifier == identity && Equals(nonce, await Js(browser, "__retainedNonce")) && starts == 0,
            "split, resize and maximize retain browser identity and avoid main-frame navigation");
        await VerifyVideo(window, home);
        Call(window, "SelectTab", home); window.Activate(); Call(window, "RefreshStartPageVisibility");
        await Js(browser, "window.corionDashboard.openHomepageCustomization();true");
        await Wait(() => ReferenceEquals(Get(window, "modsEditTab"), home), "Shortcut homepage action opens live Mods");
        var editorReady = false;
        for (var index = 0; index < 100; index++)
        {
            editorReady = await Js(browser, "window.corionModsEditor?.snapshot()!==null") is true;
            if (editorReady) break;
            await Task.Delay(30);
        }
        Check(editorReady && !window.OwnedWindows.Cast<Window>().Any(view => view.Title == "Customize Corion"),
            "homepage shortcut customization bridge opens live Corion Mods without a legacy editor window");
        Call(window, "EndModsEditor");
        Console.WriteLine("Retained tab native checks passed. Evidence directory: " + evidence);
    }

    private static async Task VerifyVideo(MainWindow window, object home)
    {
        var videoPath = Environment.GetEnvironmentVariable("CORION_TEST_VIDEO");
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
        {
            Console.WriteLine("SKIP: local video state check needs CORION_TEST_VIDEO pointing to a local WebM fixture.");
            return;
        }
        var page = Path.Combine(evidence, "video-fixture.html");
        File.WriteAllText(page, "<!doctype html><html><body style='margin:0;background:#221144'><video id='video' muted autoplay loop playsinline style='width:80vw;height:70vh' src='" +
            new Uri(Path.GetFullPath(videoPath)).AbsoluteUri + "'></video><textarea id='draft'>unfinished video notes</textarea><script>window.fixtureNonce=crypto.randomUUID();window.fixtureVideo=document.getElementById('video');</script></body></html>");
        var tab = Call(window, "AddTab", new Uri(page).AbsoluteUri, true, false)!; await Ready(tab);
        var browser = Browser(tab); var identity = browser.GetBrowser().Identifier;
        for (var index = 0; index < 100; index++)
        {
            if (await Js(browser, "typeof window.fixtureNonce==='string' && window.fixtureVideo?.readyState>=2") is true) break;
            await Task.Delay(30);
        }
        for (var index = 0; index < 100 && Convert.ToDouble(await Js(browser, "fixtureVideo.currentTime")) < .2; index++) await Task.Delay(30);
        var before = Convert.ToDouble(await Js(browser, "fixtureVideo.currentTime"));
        Check(before >= .2 && await Js(browser, "!fixtureVideo.paused && fixtureVideo.readyState>=2") is true, "local WebM is actually playing in real CEF");
        var nonce = await Js(browser, "fixtureNonce"); var starts = 0;
        browser.FrameLoadStart += (_, args) => { if (args.Frame.IsMain) Interlocked.Increment(ref starts); };
        for (var index = 0; index < 16; index++) { Call(window, "SelectTab", home); await Task.Delay(20); Call(window, "SelectTab", tab); await Task.Delay(20); }
        var after = Convert.ToDouble(await Js(browser, "fixtureVideo.currentTime"));
        Check(identity == browser.GetBrowser().Identifier && Equals(nonce, await Js(browser, "fixtureNonce")) && starts == 0 && after >= before &&
            await Js(browser, "fixtureVideo===document.getElementById('video') && !fixtureVideo.paused && document.getElementById('draft').value==='unfinished video notes'") is true,
            $"16 video/home switches retain browser, video node, document, notes and playhead ({before:F3}s to {after:F3}s)");
        Call(window, "SelectTab", home); Call(window, "CloseTab", tab);
    }

    private static async Task VerifyNativePaint(MainWindow window, object first, object second)
    {
        const string marker = "(()=>{let el=document.getElementById('__nativePaintMarker');if(!el){el=document.createElement('div');el.id='__nativePaintMarker';document.body.append(el)}el.style.cssText='position:fixed;inset:0;z-index:2147483647;pointer-events:none;background:COLOR';return true})()";
        await Js(Browser(first), marker.Replace("COLOR", "#c83030", StringComparison.Ordinal));
        await Js(Browser(second), marker.Replace("COLOR", "#30b050", StringComparison.Ordinal));
        Call(window, "SelectTab", first); window.Activate(); window.UpdateLayout();
        var browser = Browser(first); var location = browser.PointToScreen(new Point(browser.ActualWidth / 2, browser.ActualHeight / 2));
        var x = (int)location.X; var y = (int)location.Y;
        Console.WriteLine($"Paint fixture window visible={window.IsVisible}, active={window.IsActive}, topmost={window.Topmost}, sample={x},{y}, nativeVisible={IsWindowVisible(browser.Handle)}");
        await Wait(() => Near(Pixel(x, y), 0x003030c8), "First loaded native marker paint", 3000);
        var firstPixel = Pixel(x, y);
        CaptureNativeRegion(x - 160, y - 100, 320, 200, "retained-red.png");
        Call(window, "SelectTab", second);
        await Wait(() => Near(Pixel(x, y), 0x0050b030), "Second loaded native marker paint", 3000);
        var secondPixel = Pixel(x, y);
        CaptureNativeRegion(x - 160, y - 100, 320, 200, "retained-green.png");
        Check(Near(firstPixel, 0x003030c8) && Near(secondPixel, 0x0050b030),
            $"desktop capture sees actual CEF marker pixels (first={firstPixel:x6}, second={secondPixel:x6})");
        var samples = new List<(long Time, uint Color)>(); using var stop = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var sampleTask = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                samples.Add((watch.ElapsedTicks, Pixel(x, y)));
                Thread.Sleep(2);
            }
        });
        for (var index = 0; index < 40; index++)
        {
            Call(window, "SelectTab", index % 2 == 0 ? first : second);
            await Task.Delay(24);
        }
        stop.Cancel(); await sampleTask;
        var blank = samples.Where(sample => !Near(sample.Color, 0x003030c8) && !Near(sample.Color, 0x0050b030)).ToArray();
        File.WriteAllText(Path.Combine(evidence, "native-pixel-samples.json"), JsonSerializer.Serialize(new
        {
            method = "user32.GetPixel on desktop DC inside native CEF content; requested 2ms poll spacing, 40 tab switches with requested 24ms spacing; actual sample cadence depends on GDI/composition",
            elapsedMilliseconds = watch.Elapsed.TotalMilliseconds, samples = samples.Count, unexpected = blank.Length,
            colors = samples.GroupBy(sample => sample.Color).Select(group => new { color = group.Key.ToString("x6"), count = group.Count() }),
            allSamples = samples.Select(sample => new { milliseconds = sample.Time * 1000d / Stopwatch.Frequency, color = sample.Color.ToString("x6") }),
            unexpectedSamples = blank.Select(sample => new { milliseconds = sample.Time * 1000d / Stopwatch.Frequency, color = sample.Color.ToString("x6") })
        }, new JsonSerializerOptions { WriteIndented = true }));
        Check(samples.Count > 20 && blank.Length == 0, $"{samples.Count} native desktop pixel samples across 40 loaded-tab switches contain only the two page surfaces, with no blank/warm intermediate sample");
        if ((bool)Get(Get(Get(window, "settings"), "Current"), "ShowTabPreviews"))
        {
            Call(window, "ScheduleTabPreview", first); Call(window, "ScheduleTabPreview", second);
            await Wait(() => PreviewMatches(first, 0x003030c8) && PreviewMatches(second, 0x0050b030), "Unscaled native thumbnail capture", 5000);
            Check(true, "tab previews remain live page images bounded to 320 by 180 pixels after capture scaling is removed");
        }
        await Js(Browser(first), "document.getElementById('__nativePaintMarker')?.remove();true");
        await Js(Browser(second), "document.getElementById('__nativePaintMarker')?.remove();true");
    }

    private static bool PreviewMatches(object tab, uint color)
    {
        if (Get(tab, "PreviewImage") is not BitmapSource image || image.PixelWidth < 1 || image.PixelHeight < 1 || image.PixelWidth > 320 || image.PixelHeight > 180) return false;
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0); var pixel = new byte[4];
        converted.CopyPixels(new Int32Rect(converted.PixelWidth / 2, converted.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return Near((uint)(pixel[2] | pixel[1] << 8 | pixel[0] << 16), color);
    }

    private static bool Near(uint actual, uint expected) => actual != uint.MaxValue &&
        Math.Abs((int)(actual & 255) - (int)(expected & 255)) <= 3 &&
        Math.Abs((int)((actual >> 8) & 255) - (int)((expected >> 8) & 255)) <= 3 &&
        Math.Abs((int)((actual >> 16) & 255) - (int)((expected >> 16) & 255)) <= 3;

    private static uint Pixel(int x, int y)
    {
        var dc = GetDC(0);
        try { return GetPixel(dc, x, y); }
        finally { ReleaseDC(0, dc); }
    }

    private static void CaptureNativeRegion(int x, int y, int width, int height, string filename)
    {
        var screen = GetDC(0); var target = CreateCompatibleDC(screen);
        var info = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        var bitmap = CreateDIBSection(screen, ref info, 0, out var pixels, 0, 0);
        var previous = SelectObject(target, bitmap);
        try
        {
            if (!BitBlt(target, 0, 0, width, height, screen, x, y, 0x00cc0020)) throw new InvalidOperationException("Native paint capture failed.");
            var data = new byte[width * height * 4]; Marshal.Copy(pixels, data, 0, data.Length);
            for (var index = 3; index < data.Length; index += 4) data[index] = 255;
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, data, width * 4)));
            using var file = File.Create(Path.Combine(evidence, filename)); encoder.Save(file);
        }
        finally { SelectObject(target, previous); DeleteObject(bitmap); DeleteDC(target); ReleaseDC(0, screen); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, ImageSize; public int XPixels, YPixels; public uint ColorsUsed, ColorsImportant; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint window, out Bounds rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
}
internal sealed class FixtureApp : App { protected override void OnStartup(StartupEventArgs args) { } }
