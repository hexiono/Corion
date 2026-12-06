using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Input;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class LiveVideoFixture
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static Task RunAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Startup += async (_, _) =>
            {
                try { await VerifyAsync(); completion.SetResult(); }
                catch (Exception error) { completion.SetException(error); }
                finally { application.Shutdown(); }
            };
            application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }

    private static async Task VerifyAsync()
    {
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(Console.Out));
        var native = AppContext.BaseDirectory;
        using var settings = new CefSettings
        {
            BrowserSubprocessPath = Path.Combine(native, "CefSharp.BrowserSubprocess.exe"),
            ResourcesDirPath = native, LocalesDirPath = Path.Combine(native, "locales"),
            LogSeverity = LogSeverity.Warning, LogFile = Path.Combine(AppContext.BaseDirectory, "live-video-cef.log")
        };
        CefSharpSettings.ShutdownOnExit = false;
        if (!Cef.Initialize(settings, performDependencyCheck: true)) throw new Exception("Live media fixture CEF initialization failed.");
        var owner = new MainWindow { Width = 1200, Height = 830, Left = 10, Top = 10, Title = "Corion media fixture · isolated local videos" };
        owner.Resources["ChromeText"] = Brushes.WhiteSmoke; owner.Resources["ChromeSecondaryText"] = Brushes.LightGray;
        var buttonStyle = new Style(typeof(Button)); buttonStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.DimGray));
        buttonStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White)); buttonStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
        owner.Resources["BookmarkDialogButton"] = buttonStyle;
        var grid = new Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new()); owner.Content = grid;
        var first = new TabWebBrowser { Address = "data:text/html,<html><head><title>First local fixture</title></head><body style='margin:0;background:black'><div class='html5-video-container' style='position:relative;width:100%;height:100vh;overflow:hidden'><video style='width:100%;height:100vh;object-fit:contain' loop muted playsinline></video></div></body></html>" };
        var second = new TabWebBrowser { Address = "data:text/html,<html><head><title>Second local fixture</title></head><body style='margin:0;background:black'><div class='html5-video-container' style='position:relative;width:100%;height:100vh;overflow:hidden'><video style='width:100%;height:100vh;object-fit:contain' loop muted playsinline></video></div></body></html>" };
        grid.Children.Add(first); Grid.SetColumn(second, 1); grid.Children.Add(second);
        var tabs = new[] { new BrowserTab { Browser = first }, new BrowserTab { Browser = second } };
        foreach (var tab in tabs) owner.tabs.Add(tab); owner.activeTab = tabs[0];
        void Invoke(string name, params object[] values) => typeof(MainWindow).GetMethod(name, Private, null, values.Select(v => v.GetType()).ToArray(), null)!.Invoke(owner, values);
        IDictionary Sources() => (IDictionary)typeof(MainWindow).GetField("floatingVideos", Private)!.GetValue(owner)!;
        static FloatingVideoWindow Window(object source) => (FloatingVideoWindow)source.GetType().GetField("Window", Private)!.GetValue(source)!;
        static string Lease(object source) => (string)source.GetType().GetField("Lease", Private)!.GetValue(source)!;
        object[] Active() => Sources().Values.Cast<object>().ToArray();
        try
        {
            var reviewProblems=new List<string>();
            void Review(bool pass,string text){if(!pass){reviewProblems.Add(text);Console.WriteLine("FAIL REVIEW: "+text);}else Console.WriteLine("PASS REVIEW: "+text);}
            owner.Show();
            await UntilAsync(() => first.IsBrowserInitialized && second.IsBrowserInitialized && first.CanExecuteJavascriptInMainFrame && second.CanExecuteJavascriptInMainFrame, "Two CEF source documents did not initialize.");
            var capabilities = await EvaluateAsync(first, """
                (async()=>{const a=document.createElement('audio');let widevine='unavailable';
                  try{await navigator.requestMediaKeySystemAccess('com.widevine.alpha',[{initDataTypes:['cenc'],audioCapabilities:[{contentType:'audio/mp4; codecs="mp4a.40.2"'}]}]);widevine='available';}catch(e){widevine=e.name;}
                  return JSON.stringify({mp3:a.canPlayType('audio/mpeg'),aac:a.canPlayType('audio/mp4; codecs="mp4a.40.2"'),opus:a.canPlayType('audio/webm; codecs="opus"'),widevine});})()
                """);
            Console.WriteLine("LIVE CEF media capability probe: " + capabilities);
            await Task.WhenAll(EvaluateAsync(first, Recording), EvaluateAsync(second, Recording));
            Invoke("OpenManualFloatingMedia", tabs[0]); Invoke("OpenManualFloatingMedia", tabs[1]);
            await UntilAsync(() => Sources().Count == 2 && Active().All(s => Window(s).HasFrame), "Two native video popouts did not acquire frames.");
            first.Visibility = second.Visibility = Visibility.Hidden;
            var notice = new TextBlock { Text = "Both original source HWNDs are hidden. Popouts continue without selecting or focusing source tabs.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30), FontSize = 24 };
            Grid.SetColumnSpan(notice, 2); grid.Children.Add(notice);
            await Task.Delay(1000);
            foreach (var source in Active())
            {
                var hashes = new HashSet<string>();
                for (var i = 0; i < 7; i++) { hashes.Add(Hash(Window(source))); await Task.Delay(260); }
                Check(hashes.Count >= 3, "A hidden CEF source stopped animating in its native video popout (distinct frames=" + hashes.Count + ").");
            }
            var evidence = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../obj/fixtures")); Directory.CreateDirectory(evidence);
            for (var index = 0; index < Active().Length; index++) SaveWindow(Window(Active()[index]), Path.Combine(evidence, "live-hidden-video-" + (index + 1) + ".png"));
            Console.WriteLine("PASS LIVE: two actual CEF HWND source tabs remain hidden while both independent WPF popouts display changing original video frames.");
            var sourceOne = Active().Single(s => ReferenceEquals(s.GetType().GetField("Browser", Private)!.GetValue(s), first));
            var lease = Lease(sourceOne);
            var controls = Window(sourceOne);
            T Field<T>(string name) => (T)typeof(FloatingVideoWindow).GetField(name, Private)!.GetValue(controls)!;
            Check(!Field<Button>("next").IsEnabled, "Unavailable Next was enabled.");
            Check(Field<Image>("picture").Stretch==Stretch.UniformToFill,"Video does not fill the floating viewport.");
            var originalBounds=MediaWindowGeometry.WindowBounds(controls);
            Field<Button>("expand").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            controls.UpdateLayout();await Task.Delay(80);
            var fullBounds=MediaWindowGeometry.WindowBounds(controls);
            var monitorBounds=NativeWindowBounds.GetMonitorBounds(new WindowInteropHelper(controls).Handle);
            Review(Math.Abs(fullBounds.Left-monitorBounds.Left)<2 && Math.Abs(fullBounds.Top-monitorBounds.Top)<2 &&
                Math.Abs(fullBounds.Width-(monitorBounds.Right-monitorBounds.Left))<2 && Math.Abs(fullBounds.Height-(monitorBounds.Bottom-monitorBounds.Top))<2,
                "Video-only view fills the native monitor bounds.");
            controls.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            controls.UpdateLayout();await Task.Delay(80);
            Review(MediaWindowGeometry.WindowBounds(controls)==fullBounds,"Accessibility reapplication must preserve fullscreen monitor bounds.");
            Check((bool)typeof(FloatingVideoWindow).GetProperty("IsVideoOnly",Private)!.GetValue(controls)! && Field<FrameworkElement>("playbackControls").Visibility==Visibility.Collapsed,"Video-only button did not hide controls.");
            Field<Button>("restore").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!(bool)typeof(FloatingVideoWindow).GetProperty("IsVideoOnly",Private)!.GetValue(controls)! && Field<FrameworkElement>("playbackControls").Visibility==Visibility.Visible,"Video-only view did not restore controls.");

            controls.UpdateLayout();await Task.Delay(100);
            var restoredBounds=MediaWindowGeometry.WindowBounds(controls);
            Review(Math.Abs(restoredBounds.Left-originalBounds.Left)<2 && Math.Abs(restoredBounds.Top-originalBounds.Top)<2 &&
                Math.Abs(restoredBounds.Width-originalBounds.Width)<2 && Math.Abs(restoredBounds.Height-originalBounds.Height)<2,
                "Exiting video-only view restores the original native window rectangle.");
            void Press(Key key) => controls.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(controls), Environment.TickCount, key) { RoutedEvent=Keyboard.PreviewKeyDownEvent });
            Press(Key.F11);Check(controls.IsVideoOnly,"F11 did not enter fullscreen.");
            Press(Key.Escape);Check(!controls.IsVideoOnly&&controls.IsVisible,"Escape did not leave fullscreen while preserving the popout.");
            Field<Slider>("volume").Value = .25;
            await WaitStateAsync(first, lease, state => Math.Abs(state.GetProperty("volume").GetDouble() - .25) < .001);
            Field<Button>("speaker").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitStateAsync(first, lease, state => state.GetProperty("muted").GetBoolean());
            var state = await EvaluateAsync(first, MusicPlaybackScripts.Poll(lease));
            Check(state.GetProperty("volume").GetDouble() == .25 && state.GetProperty("muted").GetBoolean(), "Popout volume/mute did not control the original CEF element.");
            Field<Button>("toggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitStateAsync(first, lease, state => state.GetProperty("paused").GetBoolean());
            Check((await EvaluateAsync(first, MusicPlaybackScripts.Poll(lease))).GetProperty("paused").GetBoolean(), "Original media did not pause.");
            Field<Button>("toggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitStateAsync(first, lease, state => !state.GetProperty("paused").GetBoolean());
            await EvaluateAsync(first, "(()=>{const b=document.createElement('button');b.setAttribute('aria-label','Next video');b.onclick=()=>window.fixtureNextCalls=(window.fixtureNextCalls||0)+1;document.body.append(b);return '{}';})()");
            await UntilAsync(() => Field<Button>("next").IsEnabled, "Available website Next did not enable.");
            Field<Button>("next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(250);
            Check((await EvaluateAsync(first, "JSON.stringify({calls:window.fixtureNextCalls||0})")).GetProperty("calls").GetInt32() == 1, "Native Next did not invoke its original website action once.");
            first.Visibility=Visibility.Visible;
            await EvaluateAsync(first,"(()=>{const control=document.createElement('button');control.id='source-ui-control';control.style.cssText='position:fixed;left:12px;top:12px;width:64px;height:32px;border:0;background:#00ff00;z-index:20;';document.body.append(control);return '{}';})()");
            await EvaluateAsync(first,"(()=>{document.querySelector('video').style.setProperty('opacity','.83','important');window.__corionFloatingPlayers.leases["+JsonSerializer.Serialize(lease)+"].provider='youtube';return '{}';})()");
            await EvaluateAsync(first,MusicPlaybackScripts.Frame(lease));
            var masked=await EvaluateAsync(first,"JSON.stringify({nested:document.querySelector('[data-corion-source-placeholder]')?.parentElement.classList.contains('html5-video-container'),opacity:document.querySelector('video').style.opacity,mask:!!document.querySelector('[data-corion-source-placeholder]'),paused:document.querySelector('video').paused,time:document.querySelector('video').currentTime})");
            Check(masked.GetProperty("nested").GetBoolean(),"Source placeholder left the original nested media layer.");
            Check(masked.GetProperty("opacity").GetString()=="0"&&masked.GetProperty("mask").GetBoolean()&&!masked.GetProperty("paused").GetBoolean(),"YouTube source picture was not replaced while original playback continues.");
            using(var client=first.GetDevToolsClient())
            {
                var capture=await client.Page.CaptureScreenshotAsync(CefSharp.DevTools.Page.CaptureScreenshotFormat.Png,fromSurface:true);
                using var imageStream=new MemoryStream(capture.Data);
                var bitmap=BitmapDecoder.Create(imageStream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
                var bgra=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);var pixel=new byte[4];bgra.CopyPixels(new Int32Rect(20,20,1,1),pixel,4,0);
                Review(pixel[1]>200&&pixel[0]<40&&pixel[2]<40,"Source placeholder must leave original player controls and page overlays visible.");
            }
            var maskedHashes=new HashSet<string>();for(var i=0;i<5;i++){maskedHashes.Add(Hash(controls));await Task.Delay(180);}
            Check(maskedHashes.Count>=3,"Black source placeholder interrupted pop-out frame capture.");
            first.Visibility=Visibility.Hidden;
            // Exercise actual Chromium compositor cropping too, without changing source focus or visibility.
            var hiddenViewport = await EvaluateAsync(first, "JSON.stringify({width:innerWidth,height:innerHeight})");
            await EvaluateAsync(first, "(()=>{window.__corionFloatingPlayers.leases[" + JsonSerializer.Serialize(lease) + "].surfaceCapture=true;return '{}';})()");
            await Task.Delay(700);
            var surfaceHashes = new HashSet<string>();
            for (var i = 0; i < 7; i++) { if (Window(sourceOne).HasFrame) surfaceHashes.Add(Hash(Window(sourceOne))); await Task.Delay(260); }
            Check(surfaceHashes.Count >= 3, "Hidden source CDP crop did not continue animating (distinct frames=" + surfaceHashes.Count + ").");
            Console.WriteLine("PASS LIVE: hidden-source CDP compositor crop updates, source-only volume/mute/play/pause and no duplicate browser/stream are used.");
            owner.settings.Current = owner.settings.Current with { MusicPlayerSource = "custom", MusicPlayerCustomUrl = "https://player.example/", Customization = new() { MusicWidgetLayout = new(.2, .15, .32, .46) } };
            Invoke("OpenFloatingAudio", tabs[0], true);
            await UntilAsync(() => typeof(MainWindow).GetField("floatingAudioWindow", Private)!.GetValue(owner) is FloatingAudioWindow { IsLoaded: true }, "Live music widget did not open beside video sources.");
            var widget = (FloatingAudioWindow)typeof(MainWindow).GetField("floatingAudioWindow", Private)!.GetValue(owner)!;
            MediaWidgetLayout CurrentLayout() => MediaWidgetLayout.Capture(MediaWindowGeometry.ClientBounds(owner), MediaWindowGeometry.WindowBounds(widget));
            var initialLayout = CurrentLayout(); Check(Math.Abs(initialLayout.X - .2) < .01 && Math.Abs(initialLayout.Width - .32) < .01, "Music widget did not apply normalized client layout.");
            owner.settings.Current = owner.settings.Current with { Customization = new() { MusicWidgetLayout = new(.35, .25, .4, .5) } };
            Invoke("ApplyMusicWidgetPreferences");
            var previewLayout = CurrentLayout(); Check(Math.Abs(previewLayout.X - .35) < .01 && Math.Abs(previewLayout.Width - .4) < .01, "Music widget did not reflect live draft geometry.");
            SendMessage(new WindowInteropHelper(widget).Handle, 0x0232, 0, 0);
            Check(owner.LastEditedMusicLayout is { } edited && Math.Abs(edited.X - previewLayout.X) < .001 && Math.Abs(edited.Height - previewLayout.Height) < .001, "Native move/resize did not notify the draft layout contract.");
            widget.Close(); Check(Sources().Count == 2, "Closing the music widget closed independent video popouts.");
            Console.WriteLine("PASS LIVE: real native music widget applies normalized owner client geometry, reflects live draft resize and reports native edits without disrupting video leases.");
            await EvaluateAsync(first,"(()=>{window.__corionFloatingPlayers.leases["+JsonSerializer.Serialize(lease)+"].surfaceCapture=false;return '{}';})()");
            await EvaluateAsync(first,MusicPlaybackScripts.Frame(lease));
            var windowOne = Window(sourceOne); windowOne.Close();
            await UntilAsync(() => Sources().Count == 1, "Closing one popout retired another source.");
            for (var attempt = 0; attempt < 40; attempt++)
            {
                var restored = await EvaluateAsync(first, "JSON.stringify({width:innerWidth,height:innerHeight})");
                if (restored.GetProperty("width").GetDouble() == hiddenViewport.GetProperty("width").GetDouble() && restored.GetProperty("height").GetDouble() == hiddenViewport.GetProperty("height").GetDouble()) break;
                if (attempt == 39) throw new Exception("Closing the last video for its source did not restore original viewport metrics.");
                await Task.Delay(100);
            }
            var restoredPicture=await EvaluateAsync(first,"JSON.stringify({opacity:document.querySelector('video').style.opacity,priority:document.querySelector('video').style.getPropertyPriority('opacity'),masks:document.querySelectorAll('[data-corion-source-placeholder]').length})");
            Check(restoredPicture.GetProperty("opacity").GetString()=="0.83"&&restoredPicture.GetProperty("priority").GetString()=="important"&&restoredPicture.GetProperty("masks").GetInt32()==0,"Closing pop-out did not restore the exact source presentation.");
            Check(Active().All(s => Window(s).HasFrame), "The second source was lost when the first closed.");
            owner.WindowState = WindowState.Minimized;
            Invoke("RefreshFloatingVideoVisibility");
            Check(Active().All(s => !((DispatcherTimer)s.GetType().GetField("FrameTimer", Private)!.GetValue(s)!).IsEnabled), "Minimized owner left continuous video capture running.");
            owner.WindowState = WindowState.Normal; Invoke("RefreshFloatingVideoVisibility");
            Check(Active().All(s => ((DispatcherTimer)s.GetType().GetField("FrameTimer", Private)!.GetValue(s)!).IsEnabled), "Capture did not resume after restoring owner.");
            Invoke("CloseFloatingPlayerForTab", tabs[1]);
            Check(Sources().Count == 0 && tabs.All(t => !t.IsFloatingMedia), "Source closure left a floating lease or keepalive flag.");
            Console.WriteLine("PASS LIVE: close-one preserves other and restores its source viewport, minimized capture stops/resumes, tab closure clears native windows and keepalive flags.");
            Invoke("OpenManualFloatingMedia", tabs[0]);
            await UntilAsync(() => Sources().Count == 1 && Active().All(s => Window(s).HasFrame), "Original source could not reopen after closing its previous popout.");
            first.Address = "data:text/html,<html><title>Navigated fixture</title><body>Original source retired</body></html>";
            await UntilAsync(() => Sources().Count == 0 && !tabs[0].IsFloatingMedia, "Navigation did not retire the original source lease.");
            Invoke("OpenManualFloatingMedia", tabs[1]);
            await UntilAsync(() => Sources().Count == 1, "Second source could not reopen after its previous popout closed.");
            owner.activeTab = new BrowserTab { IsPrivate = true, Session = new() { SessionId = "private-fixture" } };
            Invoke("RefreshMusicPlaybackScope");
            Check(Sources().Count == 0 && tabs.All(t => !t.IsFloatingMedia), "Normal playback windows or frames survived a private scope transition.");
            Console.WriteLine("PASS LIVE: immediate reopen, actual CEF document navigation and normal-to-private scope transition retire only the appropriate source leases.");
            Check(reviewProblems.Count==0,string.Join("; ",reviewProblems));
        }
        finally
        {
            Invoke("DisposeMusicPlaybackWidget"); first.Dispose(); second.Dispose(); owner.Close();
            await Task.Delay(300); Cef.Shutdown();
        }
    }

    private static async Task<JsonElement> EvaluateAsync(ChromiumWebBrowser browser, string script)
    {
        using var client = browser.GetDevToolsClient();
        var result = await client.Runtime.EvaluateAsync(script, returnByValue: true, userGesture: true, awaitPromise: true, timeout: 15000).WaitAsync(TimeSpan.FromSeconds(18));
        if (result.ExceptionDetails is not null) throw new Exception("CEF fixture script failed: " + result.ExceptionDetails.Text + " " + result.ExceptionDetails.Exception?.Description);
        using var json = JsonDocument.Parse(result.Result.Value?.ToString() ?? "{}"); return json.RootElement.Clone();
    }

    private static string Hash(FloatingVideoWindow window)
    {
        var image = (Image)typeof(FloatingVideoWindow).GetField("picture", Private)!.GetValue(window)!;
        var frame = (BitmapSource)image.Source; var pixels = new byte[frame.PixelHeight * frame.PixelWidth * 4];
        frame.CopyPixels(pixels, frame.PixelWidth * 4, 0); return Convert.ToHexString(SHA256.HashData(pixels));
    }

    private static void SaveWindow(FloatingVideoWindow window, string path)
    {
        var content = (FrameworkElement)window.Content; var width = Math.Max(1, (int)content.ActualWidth); var height = Math.Max(1, (int)content.ActualHeight);
        var visual = new DrawingVisual(); using (var context = visual.RenderOpen()) context.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var output = File.Create(path); encoder.Save(output);
    }

    private static async Task WaitStateAsync(ChromiumWebBrowser browser, string lease, Func<JsonElement, bool> predicate)
    { for (var i = 0; i < 40; i++) { if (predicate(await EvaluateAsync(browser, MusicPlaybackScripts.Poll(lease)))) return; await Task.Delay(100); } throw new Exception("Native source playback control did not apply."); }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    private static async Task UntilAsync(Func<bool> predicate, string failure)
    { for (var i = 0; i < 240; i++) { if (predicate()) return; await Task.Delay(100); } throw new Exception(failure); }
    private static void Check(bool condition, string failure) { if (!condition) throw new Exception(failure); }

    private const string Recording = """
        (async()=>{
          while(!document.querySelector('video'))await new Promise(r=>setTimeout(r,25));
          const canvas=document.createElement('canvas');canvas.width=640;canvas.height=360;
          const ctx=canvas.getContext('2d');let frame=0;
          const paint=()=>{ctx.fillStyle=`hsl(${(frame*19)%360} 90% 45%)`;ctx.fillRect(0,0,640,360);ctx.fillStyle='white';ctx.fillRect((frame*27)%580,40,60,280);ctx.font='40px sans-serif';ctx.fillText(String(frame++),80,100);};paint();
          const stream=canvas.captureStream(25),audio=new AudioContext();await audio.resume();
          const oscillator=audio.createOscillator(),gain=audio.createGain(),destination=audio.createMediaStreamDestination();
          gain.gain.value=0;oscillator.connect(gain).connect(destination);oscillator.start();stream.addTrack(destination.stream.getAudioTracks()[0]);
          const chunks=[],recorder=new MediaRecorder(stream,{mimeType:'video/webm;codecs=vp8,opus'});
          recorder.ondataavailable=e=>{if(e.data.size)chunks.push(e.data);};const done=new Promise(resolve=>recorder.onstop=resolve);
          const timer=setInterval(paint,40);recorder.start();await new Promise(r=>setTimeout(r,2200));recorder.stop();await done;clearInterval(timer);
          stream.getTracks().forEach(track=>track.stop());await audio.close();
          const video=document.querySelector('video');video.src=URL.createObjectURL(new Blob(chunks,{type:'video/webm'}));
          await new Promise((resolve,reject)=>{video.onloadeddata=resolve;video.onerror=()=>reject(new Error('Recorded fixture did not decode'));});
          await video.play();return JSON.stringify({ready:true});
        })()
        """;
}
