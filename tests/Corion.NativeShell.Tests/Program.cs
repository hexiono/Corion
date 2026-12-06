using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using System.Windows.Markup;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

internal static class Program
{
    static readonly BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object Get(object o,string n){for(var t=o.GetType();t!=null;t=t.BaseType){var p=t.GetProperty(n,All);if(p!=null)return p.GetValue(o)!;var f=t.GetField(n,All);if(f!=null)return f.GetValue(o)!;}throw new Exception("Missing "+n);}
    static void Set(object o,string n,object? v){for(var t=o.GetType();t!=null;t=t.BaseType){var p=t.GetProperty(n,All);if(p?.GetSetMethod(true) is {} setter){setter.Invoke(o,[v]);return;}}throw new Exception("Missing "+n);}
    static object? Call(object o,string n,params object?[] args){var m=o.GetType().GetMethods(All).First(x=>x.Name==n&&x.GetParameters().Length>=args.Length&&x.GetParameters().Skip(args.Length).All(p=>p.HasDefaultValue)&&x.GetParameters().Take(args.Length).Select((p,i)=>args[i]==null||p.ParameterType.IsInstanceOfType(args[i])).All(x=>x));return m.Invoke(o,m.GetParameters().Select((p,i)=>i<args.Length?args[i]:p.DefaultValue).ToArray());}
    static void Check(bool value,string message){if(!value)throw new Exception(message);Console.WriteLine("PASS: "+message);}
    static void Snapshot(FrameworkElement view,string name){view.UpdateLayout();var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);image.Render(view);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));Directory.CreateDirectory("obj/profile-ui-checks");using var file=File.Create("obj/profile-ui-checks/"+name+".png");encoder.Save(file);}
    static IEnumerable<string> DescendantText(DependencyObject? node){if(node is System.Windows.Controls.TextBlock text)yield return text.Text;if(node is null)yield break;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)foreach(var value in DescendantText(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return value;}
    static async Task Wait(Func<bool> ready,string name,int ms=20000){var watch=Stopwatch.StartNew();while(!ready()){if(watch.ElapsedMilliseconds>ms)throw new TimeoutException(name);await Task.Delay(40);}}
    static async Task<object?> Js(ChromiumWebBrowser b,string code){var r=await b.EvaluateScriptAsync(code).WaitAsync(TimeSpan.FromSeconds(10));if(!r.Success)throw new Exception(r.Message);return r.Result;}
    static ChromiumWebBrowser Browser(object tab)=>(ChromiumWebBrowser)Get(tab,"Browser");
    static int result;
    [STAThread] static int Main()
    {
        var cold=Stopwatch.StartNew();
        var root=Path.Combine(Path.GetTempPath(),"Corion-native-300-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        Console.WriteLine("Fixture profile: "+root);
        var assembly=typeof(App).Assembly;
        var paths=assembly.GetType("Corion.Shell.ProfilePaths")!;
        paths.GetProperty("DataDirectory",All)!.SetValue(null,root);
        paths.GetProperty("CurrentDisplayName",All)!.SetValue(null,Environment.GetEnvironmentVariable("CORION_MARKETING_DIR") is null?"Integration fixture":"Personal");
        Trace.Listeners.Add(new TextWriterTraceListener(Console.Out));Trace.AutoFlush=true;
        var app=new FixtureApp();
        using(var resources=typeof(Program).Assembly.GetManifestResourceStream("Corion.Test.AppResources")!){var x=XDocument.Load(resources);XNamespace n="http://schemas.microsoft.com/winfx/2006/xaml/presentation";var d=new XElement(n+"ResourceDictionary",new XAttribute("xmlns",n.NamespaceName),new XAttribute(XNamespace.Xmlns+"x","http://schemas.microsoft.com/winfx/2006/xaml"),x.Root!.Element(n+"Application.Resources")!.Elements());app.Resources=(ResourceDictionary)XamlReader.Parse(d.ToString());}
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        CefSharpSettings.ShutdownOnExit=false;Cef.EnableWaitForBrowsersToClose();
        using var cefSettings=new CefSettings{RootCachePath=Path.Combine(root,"CEF"),CachePath=Path.Combine(root,"CEF","Default"),BackgroundColor=Cef.ColorSetARGB(255,26,23,21),LogFile=Path.Combine(root,"cef.log"),LogSeverity=LogSeverity.Warning};
        cefSettings.RegisterScheme(new CefCustomScheme{SchemeName="corion-bg",DomainName="gif",IsStandard=true,IsSecure=true,IsCorsEnabled=true,IsFetchEnabled=true});
        if(!Cef.Initialize(cefSettings,performDependencyCheck:true))throw new Exception("CEF did not initialize");
        typeof(App).GetField("cefInitialized",All)!.SetValue(app,true);
        var services=Activator.CreateInstance(assembly.GetType("Corion.Shell.BrowserServices")!)!;Set(app,"Services",services);
        Call(Get(services,"Recovery"),"BeginBrowserRun");
        Check((bool)Get(Get(services,"Recovery"),"CanSaveSnapshots"),"native fixture begins browser recovery lifecycle before durable tab operations");
        var address=new Uri(Path.Combine(AppContext.BaseDirectory,"Pages","start.html")).AbsoluteUri;
        var window=new MainWindow(address,restoreStartup:false){ShowInTaskbar=false,ShowActivated=false,Left=-6000,Top=0,Width=1100,Height=760,Opacity=0};
        ((IList)Get(app,"browserWindows")).Add(window);app.MainWindow=window;window.Show();
        app.Dispatcher.BeginInvoke(new Action(async()=>{
            try { if(Environment.GetEnvironmentVariable("CORION_BURN_REPRO") == "1") await BurnRepro.Run(window); else if(Environment.GetEnvironmentVariable("CORION_SPEED_BENCHMARK") == "1") await SpeedBenchmark.Run(window,services); else if(Environment.GetEnvironmentVariable("CORION_MARKETING_DIR") is {} marketing) await MarketingCapture.Run(window,marketing); else await Verify(window,services,root,cold); Console.WriteLine("Native shell integration passed. Profile fixture: "+root); }
            catch(Exception e){result=1;Console.Error.WriteLine(e);}
            finally {try{var closing=((IList)Get(window,"tabs")).Cast<object>().Select(t=>(Task)Get(t,"AllBrowsersClosed")).ToArray();var windowClosed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);if((bool)Get(window,"closed"))windowClosed.TrySetResult();else window.Closed+=(_,_)=>windowClosed.TrySetResult();window.Close();await windowClosed.Task.WaitAsync(TimeSpan.FromSeconds(25));await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(25));Console.WriteLine("All native browser closures received.");app.Shutdown(result);}catch(Exception e){result=1;Console.Error.WriteLine(e);Dispatcher.CurrentDispatcher.InvokeShutdown();}}
        }));
        app.Run();return result;
    }
    static async Task Verify(MainWindow window,object services,string root,Stopwatch cold)
    {
        DefaultSpeedIntegration.BeforeFirstDocument(window,services);
        var tabs=(IList)Get(window,"tabs");var first=tabs[0]!;var browser=Browser(first);var watch=Stopwatch.StartNew();
        await Wait(()=>browser.IsBrowserInitialized,"first browser");
        await Wait(()=>browser.CanExecuteJavascriptInMainFrame,"first script");
        for(int i=0;i<100;i++){if(await Js(browser,"window.corionPresentation?.ready===true") is true)break;await Task.Delay(60);}
        Check(await Js(browser,"window.corionPresentation?.ready===true") is true,"real CEF homepage initialized");
        Console.WriteLine("Cold fixture first homepage: "+cold.ElapsedMilliseconds+"ms total; "+watch.ElapsedMilliseconds+"ms after window creation.");
        await DefaultSpeedIntegration.AfterFirstDocument(window,services);
        await StartupRestorationIntegration.Run(window);
        await SleepSafetyIntegration.Run(window);
        await EverydayToolsIntegration.Verify(window);
        await ClockCustomizationIntegration.Verify(window);
        await SettingsCleanupIntegration.Verify(window,services,root);
        await SettingsPresetRegression.Verify(window,services,root);
        await LastingTouchIntegration.Run(window,root);
        Check(await Js(browser,"typeof window.corionHomeFolders?.openAdd==='function' && typeof window.corionModsEditor?.receive==='function'") is true,"folder and Mods modules load together");
        await Js(browser,"window.__retainedTabNonce='preserve-320';document.getElementById('search-input').value='unfinished search';true");
        var cachedTab=Call(window,"AddTab",null,true,false)!;var cachedBrowser=Browser(cachedTab);
        await Wait(()=>cachedBrowser.IsBrowserInitialized&&cachedBrowser.CanExecuteJavascriptInMainFrame,"retained sibling browser");
        window.UpdateLayout();
        Check(((FrameworkElement)Get(first,"Container")).Visibility==Visibility.Visible && !((FrameworkElement)Get(first,"Container")).IsHitTestVisible && browser.ActualWidth>100,"inactive loaded browser retains its measured viewport without collapse");
        var browserIdentity=browser.GetBrowser().Identifier;
        for(int switchIndex=0;switchIndex<12;switchIndex++){Call(window,"SelectTab",first);Call(window,"SelectTab",cachedTab);}
        Call(window,"SelectTab",first);
        Check(browser.GetBrowser().Identifier==browserIdentity && await Js(browser,"window.__retainedTabNonce==='preserve-320' && document.getElementById('search-input').value==='unfinished search'") is true,"rapid tab switches preserve the original browser, document and unfinished form state");
        Call(window,"CloseTab",cachedTab);
        System.Windows.Controls.ContextMenu? loginMenu=null;
        for(int attempt=0;attempt<5&&loginMenu is null;attempt++){Call(window,"CloseAllPopups");Call(window,"OpenLoginMenu",window,new RoutedEventArgs());await Task.Delay(120);loginMenu=Get(window,"activeToolbarMenu") as System.Windows.Controls.ContextMenu;}
        Check(loginMenu is not null,"Saved Logins menu opens");
        Check(ReferenceEquals(loginMenu!.Style,window.FindResource("AppMenuStyle")),"Saved Logins uses Corion's dark menu surface (the ≡ menu look since the 4.35 UI)");
        Check(loginMenu.Items.OfType<System.Windows.Controls.MenuItem>().All(item=>ReferenceEquals(item.Style,window.FindResource("AppMenuItemStyle"))),"every login menu row uses the ≡ menu row style");
        Check(loginMenu.Background is System.Windows.Media.SolidColorBrush loginBackground&&loginBackground.Color.R<100&&loginBackground.Color.G<100&&loginBackground.Color.B<100,"login menu resolves a genuinely dark painted background");
        Snapshot(loginMenu,"login-menu");
        Call(window,"CloseAllPopups");
        Check(Get(window,"ProfileAvatarView").GetType().Name=="ProfileAvatar","toolbar profile uses a complete photo-head person control");
        var profilePictures=Get(window,"profilePictures");
        Call(profilePictures,"Import",null,Path.Combine(AppContext.BaseDirectory,"assets","brand","corion-logo.png"));
        await Wait(()=>Get(window,"ProfileAvatarView").GetType().GetProperty("Picture")!.GetValue(Get(window,"ProfileAvatarView")) is not null,"toolbar profile picture");
        Call(window,"OpenProfileSwitcher");
        await Wait(()=>Get(window,"activeToolbarMenu") is System.Windows.Controls.ContextMenu profileMenu&&profileMenu.Items.OfType<System.Windows.Controls.MenuItem>().Any(item=>item.Header is System.Windows.Controls.StackPanel),"profile menu portraits");
        var actualProfileMenu=(System.Windows.Controls.ContextMenu)Get(window,"activeToolbarMenu");
        Check(actualProfileMenu.Items.OfType<System.Windows.Controls.MenuItem>().Where(item=>item.IsCheckable).All(item=>item.Header is System.Windows.Controls.StackPanel panel&&panel.Children.OfType<ProfileAvatar>().Any()),"profile switcher places a person portrait beside every profile name");
        await Task.Delay(100);Snapshot(actualProfileMenu,"profile-menu");
        Call(window,"CloseAllPopups");Call(profilePictures,"Reset",new object?[]{null});
        Check(await Js(browser,"getComputedStyle(document.querySelector('.wordmark')).fontWeight==='900'") is true,"5.0 homepage wordmark applies");
        browser.ConsoleMessage += (_,e)=>Console.WriteLine("Chromium: "+e.Message);
        var initialStore=Get(services,"Settings");
        var imported=typeof(App).Assembly.GetType("Corion.Shell.ModsMediaStore")!;
        var gifPath=Environment.GetEnvironmentVariable("CORION_TEST_GIF");
        if(gifPath is not null){
            var name=(string)imported.GetMethod("Import",All)!.Invoke(null,[gifPath,false,CancellationToken.None])!;
            Call(initialStore,"Update","modBackground",name);
            Call(window,"ApplyNativePreferences");
            await Js(browser,"(()=>{const image=document.createElement('img'),video=document.createElement('video');image.style.cssText=video.style.cssText='position:fixed;left:-9000px';document.body.append(image,video);window.__testActive=false;window.__ambientTest=CorionAmbientBackground.create({image,video,visible:()=>__testActive,reducedMotion:()=>false});image.previousElementSibling.id='fixture-frame';window.__ambientTest.apply("+JsonSerializer.Serialize(new Uri(Path.Combine(root,"Mods","Media",name)).AbsoluteUri)+",'gif',"+JsonSerializer.Serialize("corion-bg://gif/"+name)+");return true})()");
            bool gifReady=false;for(int i=0;i<120;i++){gifReady=await Js(browser,"window.__ambientTest?.state.ready===true") is true;if(gifReady)break;await Task.Delay(60);}
            if(!gifReady) Console.WriteLine(await Js(browser,"JSON.stringify({decoder:typeof ImageDecoder,url:location.href,media:window.__ambientTest?.state,background:document.getElementById('mod-wallpaper')?.src,errors:window.__ambientError})"));

            Check(gifReady,"actual CEF normal-context GIF scheme and ImageDecoder render");
            Check(await Js(browser,"document.documentElement.hasAttribute('data-custom-background') && !document.getElementById('mod-background-frame').hidden") is true,"saved GIF paints on actual homepage through native preferences");
            await Js(browser,"window.__testActive=true;window.__ambientTest.sync();true");await Task.Delay(400);
            var index=await Js(browser,"window.__ambientTest.state.frameIndex");
            Check(Convert.ToInt32(index)>0,"native GIF advances while homepage active");
            await Js(browser,"window.__testActive=false;window.__ambientTest.sync();true");var frozen=await Js(browser,"window.__ambientTest.state.frameIndex");await Task.Delay(350);
            Check(Equals(frozen,await Js(browser,"window.__ambientTest.state.frameIndex"))&&await Js(browser,"!window.__ambientTest.state.scheduled && window.__ambientTest.state.held") is true,"native inactive GIF holds its frame with no animation timer");
            await Js(browser,"window.__testActive=true;window.__ambientTest.sync();true");await Task.Delay(400);
            Check(!Equals(frozen,await Js(browser,"window.__ambientTest.state.frameIndex")),"native GIF resumes after focus returns");
            await Js(browser,"window.__ambientTest.dispose();true");
            Call(initialStore,"Update","modBackground","");
        }
        var shortcutStore=Get(services,"HomeShortcuts");var original=Call(shortcutStore,"Read")!;
        var media=Get(services,"ShortcutMedia");var importOptions=Activator.CreateInstance(typeof(App).Assembly.GetType("Corion.Shell.ShortcutImportOptions")!,new object[]{0d,10d,0d})!;
        var artTask=(Task)Call(media,"ImportAsync",Path.Combine(AppContext.BaseDirectory,"assets","brand","corion-logo.png"),importOptions,new Progress<string>(),CancellationToken.None)!;await artTask;
        var importedCover=Get(artTask,"Result");var artwork=Get(importedCover,"Asset");var artId=(string)Get(artwork,"Id");
        var fixture=JsonNode.Parse(JsonSerializer.Serialize(original,original.GetType(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}))!.AsObject();
        fixture["folders"]=new JsonArray(new JsonObject{["id"]="native-folder",["name"]="Native folder",["deckId"]="default",["showInSidebar"]=false,["appearance"]=new JsonObject{["kind"]="image",["assetId"]=artId}});
        var updated=JsonSerializer.Deserialize(fixture.ToJsonString(),original.GetType(),new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase})!;Call(shortcutStore,"Save",updated,(long)Get(original,"Revision"));
        ((IDisposable)Get(importedCover,"Lease")).Dispose();
        Call(window,"OpenLiveModsEditor");await Task.Delay(200);var draft=(BrowserPreferences)Get(Get(window,"modsEdit"),"Draft");
        draft=draft with{Customization=draft.Customization! with{SidebarFolderIds=["native-folder"]}};
        Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        var sidebar=(System.Windows.Controls.StackPanel)Get(window,"VerticalShortcutFolders");Check(sidebar.Children.Count==1,"native Mods draft projects folder into sidebar");
        var header=(System.Windows.Controls.Button)((System.Windows.Controls.StackPanel)sidebar.Children[0]).Children[0];
        Check(((System.Windows.Controls.Grid)header.Content).Children[0] is System.Windows.Controls.Image,"native sidebar renders the saved custom folder artwork");
        Call(window,"EndModsEditor");Check(sidebar.Children.Count==0,"Cancel removes temporary sidebar placement");
        Call(window,"OpenLiveModsEditor");Call(window,"ApplyModsDraft",JsonSerializer.Serialize(draft,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"native Mods Save succeeds with sidebar folder placement");
        Check(((BrowserPreferences)Get(initialStore,"Current")).Customization!.SidebarFolderIds.Contains("native-folder")&&sidebar.Children.Count==1,"native sidebar placement persists without changing folder membership or icon");
        Call(window,"OpenLiveModsEditor");
        for(int i=0;i<80;i++){if(await Js(browser,"window.corionModsEditor?.snapshot()!==null") is true)break;await Task.Delay(40);}
        var homeDrop=browser.PointToScreen(new Point(browser.ActualWidth*.35,browser.ActualHeight*.4));
        Call(window,"ReturnSidebarFolderToHomepage","native-folder",homeDrop);
        await Wait(()=>((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).Customization!.HomepageFolderIds.Contains("native-folder"),"sidebar to homepage native bridge");
        Check(sidebar.Children.Count==0,"native sidebar-to-homepage drag updates the shared draft projection");
        await Js(browser,"(()=>{const editor=document.querySelector('.mods-inspector');const format=editor.querySelector('select[aria-label=\"Time format\"]');format.value='12';format.dispatchEvent(new Event('change',{bubbles:true}));for(const text of ['Frameless shortcuts','Solid homepage search bar','Show version beside the tab dropdown']){const label=[...editor.querySelectorAll('label')].find(node=>node.textContent===text);label.querySelector('input').click();}return true})()");
        Call(window,"OnMusicWidgetLayoutChanged",new MediaWidgetLayout(.2,.3,.2,.25));
        await Wait(()=>((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).Appearance!.ClockFormat=="12" && ((BrowserPreferences)Get(Get(window,"modsEdit"),"Draft")).Customization!.MusicWidgetLayout is { X:.2 },"live Mods controls save through CEF");
        Check(((System.Windows.Controls.TextBlock)Get(window,"ToolbarVersion")).Visibility==Visibility.Visible,"native version readout responds immediately to Mods preview");
        Check(await Js(browser,"document.getElementById('build-version')===null && !!document.querySelector('.build-notice') && /AM|PM/.test(document.querySelector('.clock-time').textContent)") is true,"actual homepage keeps warning, removes footer version and previews AM/PM");
        Check(await (Task<bool>)Call(window,"SaveModsEditorAsync")!,"3.1 live Mods draft saves successfully");
        var saved310=((BrowserPreferences)Get(initialStore,"Current"));
        Check(saved310.Customization is { FramelessShortcuts:true,SolidSearchBar:true,ShowVersionInToolbar:true,MusicWidgetLayout:{X:.2} } && saved310.Customization.HomepageFolderIds.Contains("native-folder") && saved310.Appearance!.ClockFormat=="12","folder, clock, surface, toolbar and widget choices persist together");
        Check(((IEnumerable)Get(Call(shortcutStore,"Read")!,"Folders")).Cast<object>().Count()==1,"moving folder preserves the shared folder identity and content");
        Call(window,"SetFolderSidebarPlacement","native-folder",true);
        Check(sidebar.Children.Count==1 && !((BrowserPreferences)Get(initialStore,"Current")).Customization!.HomepageFolderIds.Contains("native-folder"),"ordinary sidebar pin replaces a saved homepage override");
        Call(window,"SetFolderSidebarPlacement","native-folder",false);
        Check(sidebar.Children.Count==0,"ordinary sidebar unpin returns the same shared folder home");
        for(int i=0;i<5;i++)Call(window,"AddTab",null,true,false);
        Check(tabs.Count==6,"six real browser instances open");
        foreach(var tab in tabs.Cast<object>())await Wait(()=>Browser(tab).IsBrowserInitialized,"new browser");
        Call(window,"SelectTab",tabs[0]);Call(window,"SelectTab",tabs[4]);Call(window,"SelectTab",tabs[2]);
        Call(window,"CloseTab",tabs[3]);Call(window,"CloseTab",tabs[1]);Check(tabs.Count==4,"arbitrary tab closes retain remaining views");
        window.Width=860;window.Height=600;await Task.Delay(150);Check(((System.Windows.Controls.TextBox)Get(window,"AddressBar")).ActualWidth>150,"narrow native address field remains usable");window.Width=1100;window.Height=760;
        for(int i=0;i<3;i++){window.WindowState=WindowState.Maximized;await Task.Delay(90);window.WindowState=WindowState.Normal;await Task.Delay(90);}
        Check(window.IsLoaded,"maximize/restore keeps shell alive");
        var settingsTab=Call(window,"AddTab",new Uri(Path.Combine(AppContext.BaseDirectory,"Pages","settings.html")).AbsoluteUri,true,false)!;
        var settingsBrowser=Browser(settingsTab);await Wait(()=>settingsBrowser.IsBrowserInitialized&&settingsBrowser.CanExecuteJavascriptInMainFrame,"settings browser");
        bool editable=false;for(int i=0;i<100;i++){editable=await Js(settingsBrowser,"document.getElementById('musicPlayerSource')?.disabled===false") is true;if(editable)break;await Task.Delay(60);}
        Check(editable,"actual native Settings bridge enables new fields");
        await FinishingReleaseIntegration.Verify(window,settingsBrowser);
        await ProfileExperienceIntegration.Verify(window);
        await SiteControlsIntegration.Verify(window);
        FullscreenMemoryIntegration.Verify(window);
        await Js(settingsBrowser,"(()=>{const f=document.getElementById('musicPlayerSource');f.value='apple';f.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
        var store=Get(services,"Settings");await Wait(()=>(string)Get(Get(store,"Current"),"MusicPlayerSource")=="apple","saved music source");
        Check(File.ReadAllText(Path.Combine(root,"settings.json")).Contains("apple"),"music source persists through native settings");
        await Js(settingsBrowser,"window.corionSettings.showSection('shield');document.querySelector('[data-tool=permissions]').click();true");
        await Wait(()=>window.OwnedWindows.Cast<Window>().Any(w=>w.Title=="Website permission library"),"native permissions from Privacy");
        Check(true,"Privacy permissions action reaches its owned native manager");
        foreach(var tool in window.OwnedWindows.Cast<Window>().Where(w=>w.Title=="Website permission library").ToArray())tool.Close();
        await Js(settingsBrowser,"window.corionSettings.showSection('updates');true");
        // The summary header is built from the installed version ("The 4.10 Update is Here!").
        var displayVersion=(string)window.GetType().Assembly.GetType("Corion.Shell.ReleaseInfo")!.GetProperty("Number",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        bool summaryReady=false;for(int i=0;i<100;i++){summaryReady=await Js(settingsBrowser,"document.getElementById('updates-release-summary').textContent.includes("+System.Text.Json.JsonSerializer.Serialize("The "+displayVersion+" Update is Here!")+")") is true;if(summaryReady)break;await Task.Delay(40);}
        Check(summaryReady && await Js(settingsBrowser,"document.getElementById('updates-release-summary').textContent.includes('Live signed browser update delivery')") is true,"actual Settings update bridge renders the current structured changelog and roadmap fallback");
        var privateTab=Call(window,"AddTab",null,true,true)!;var privateBrowser=Browser(privateTab);
        await Wait(()=>privateBrowser.IsBrowserInitialized&&privateBrowser.CanExecuteJavascriptInMainFrame,"private browser");
        for(int i=0;i<100;i++){if(await Js(privateBrowser,"document.getElementById('private-query')!==null") is true)break;await Task.Delay(50);}
        for(int i=0;i<100;i++){if(await Js(privateBrowser,"window.corionPresentation?.ready===true") is true && !(bool)Get(Get(privateBrowser,"Presentation"),"IsWaiting"))break;await Task.Delay(60);}
        Check((bool)Get(privateTab,"IsPrivate"),"private homepage keeps isolated tab context");
        await FinishingReleaseIntegration.VerifyPrivate(window);
        Check(await Js(privateBrowser,"document.getElementById('private-query')!==null && document.querySelector('.wordmark')!==null && !document.querySelector('.quickbar,.clock')") is true,"private homepage has centered search and private-only composition");
        Call(window,"OpenLoginMenu",window,new RoutedEventArgs());
        var privateLogins=(System.Windows.Controls.ContextMenu)Get(window,"activeToolbarMenu");
        var privateText=string.Join(" ",privateLogins.Items.OfType<System.Windows.Controls.MenuItem>().SelectMany(item=>DescendantText(item.Header as DependencyObject)));
        Check(privateLogins.Items.Count==2 && privateText.Contains("Saved logins don't load in a private session to avoid cookies/loggers stealing your data.") && !privateText.Contains("Manage saved logins"),"private saved-logins flyout contains only its privacy notice and no account/management rows");
        Call(window,"CloseAllPopups");
        Check(await Js(privateBrowser,"document.querySelector('.logo').getBoundingClientRect().width<=160") is true,"private homepage logo uses its smaller bounds");
        var count=((IEnumerable)Get(Get(services,"SearchHistory"),"Entries")).Cast<object>().Count();
        await Js(privateBrowser,"(()=>{document.getElementById('private-query').value='corion native private routing fixture';document.getElementById('private-search').dispatchEvent(new Event('submit',{bubbles:true,cancelable:true}));return true})()");
        await Wait(()=>privateBrowser.Address.StartsWith("https://search.brave.com/",StringComparison.Ordinal),"private native search routing");
        Check(((IEnumerable)Get(Get(services,"SearchHistory"),"Entries")).Cast<object>().Count()==count,"private search leaves normal history unchanged");
        Console.WriteLine("Before private Stop");privateBrowser.Stop();Console.WriteLine("After private Stop");Call(window,"SelectTab",first);
        var burnCount=tabs.Count;var burnWatch=Stopwatch.StartNew();
        Console.WriteLine("Before Burn call");var purgeTask=(Task)Call(window,"BurnTabAsync",privateTab)!;Console.WriteLine("After Burn call: completed="+purgeTask.IsCompleted);await purgeTask.WaitAsync(TimeSpan.FromSeconds(20));
        Console.WriteLine("Burn result: tabs="+tabs.Count+" before="+burnCount+" retained="+tabs.Contains(privateTab)+" controlDisposed="+privateBrowser.IsDisposed+" burnError="+Get(privateTab,"BurnError"));
        Check(tabs.Count==burnCount-1 && !tabs.Contains(privateTab),"real CEF private Burn completes animation and purges only its target tab");
        await Wait(()=>privateBrowser.IsDisposed,"deferred purged control disposal");
        Check(privateBrowser.IsDisposed,"purged native browser control is disposed after pending messages flush");
        Console.WriteLine("Native Burn including purge: "+burnWatch.ElapsedMilliseconds+"ms");
        Call(window,"OpenPerformancePanel");
        await Task.Delay(100); Snapshot((FrameworkElement)Get(window,"performancePanel"),"browser-health");
        var panel=(Window)Get(window,"performancePanel");panel.Opacity=0;await Task.Delay(1400);panel.Hide();await Task.Delay(100);panel.Close();
        Check(true,"actual shell opens and retires Performance panel");
        foreach(var tab in tabs.Cast<object>().Where(t=>!ReferenceEquals(t,first)).ToArray())Call(window,"CloseTab",tab);
        Check(tabs.Count==1,"repeated native disposal leaves the final tab");
    }
}

internal sealed class FixtureApp:App {protected override void OnStartup(StartupEventArgs e) { } }
