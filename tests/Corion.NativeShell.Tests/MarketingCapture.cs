using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;
using CefSharp.DevTools.Input;
using CefSharp.Wpf.HwndHost;
using Corion.Shell;

// Filming harness: owns a temporary-profile browser only; never reads a user's open browser.
internal static class MarketingCapture
{
    private const BindingFlags All=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static object Get(object o,string n)=>o.GetType().GetProperty(n,All)?.GetValue(o)??o.GetType().GetField(n,All)!.GetValue(o)!;
    private static object? Call(object o,string n,params object?[] a){var m=o.GetType().GetMethods(All).First(x=>x.Name==n&&x.GetParameters().Length>=a.Length&&x.GetParameters().Skip(a.Length).All(p=>p.HasDefaultValue)&&x.GetParameters().Take(a.Length).Select((p,i)=>a[i]==null||p.ParameterType.IsInstanceOfType(a[i])).All(x=>x));return m.Invoke(o,m.GetParameters().Select((p,i)=>i<a.Length?a[i]:p.DefaultValue).ToArray());}
    private static ChromiumWebBrowser Browser(object t)=>(ChromiumWebBrowser)Get(t,"Browser");
    private static async Task<object?> Js(ChromiumWebBrowser b,string code){var r=await b.EvaluateScriptAsync(code).WaitAsync(TimeSpan.FromSeconds(15));if(!r.Success)throw new Exception(r.Message);return r.Result;}
    private static async Task Ready(object tab){var b=Browser(tab);for(int i=0;i<400;i++){if(b.IsBrowserInitialized&&b.CanExecuteJavascriptInMainFrame&&!b.IsLoading)return;await Task.Delay(40);}throw new TimeoutException("Capture page initialization");}
    internal static async Task Run(MainWindow window,string output)
    {
        Directory.CreateDirectory(output);var tabs=(IList)Get(window,"tabs");var home=tabs[0]!;await Ready(home);
        window.WindowState=WindowState.Normal;window.Width=1280;window.Height=720;window.Left=20;window.Top=20;window.Opacity=1;window.Topmost=true;window.Activate();window.UpdateLayout();await Task.Delay(1600);
        // Exact native window rectangle only; taskbar, other apps and microphone are excluded.
        using var surface=new Surface(window);
        surface.Save(Path.Combine(output,"homepage.png"));
        if(Environment.GetEnvironmentVariable("CORION_CAPTURE_PROBE")=="1"){Console.WriteLine("Owned-window probe saved.");return;}
        await surface.Record(output,"homepage",7);
        await Js(Browser(home),"window.corionDashboard.openHomepageCustomization();true");await Task.Delay(1300);
        surface.Save(Path.Combine(output,"mods-editor.png"));
        using(var client=Browser(home).GetDevToolsClient())
        {
            var point=JsonDocument.Parse((string)(await Js(Browser(home),"(()=>{const r=document.querySelector('[data-mods-id=clock]')?.getBoundingClientRect();return JSON.stringify({x:(r?.left||100)+35,y:(r?.top||350)+35});})()"))!).RootElement.Clone();
            var x=point.GetProperty("x").GetDouble();var y=point.GetProperty("y").GetDouble();
            await surface.Record(output,"mods",9,async frame=>{
                if(frame==35)await client.Input.DispatchMouseEventAsync(DispatchMouseEventType.MousePressed,x,y,button:MouseButton.Left,buttons:1,clickCount:1);
                if(frame>35&&frame<=90)await client.Input.DispatchMouseEventAsync(DispatchMouseEventType.MouseMoved,x+(frame-35)*2.2,y-(frame-35)*1.2,button:MouseButton.Left,buttons:1);
                if(frame==91)await client.Input.DispatchMouseEventAsync(DispatchMouseEventType.MouseReleased,x+121,y-66,button:MouseButton.Left,buttons:0,clickCount:1);
            });
        }
        // Cancel leaves all actual user settings untouched; this is an isolated profile anyway.
        await Js(Browser(home),"document.querySelector('.mods-actions button:last-child')?.click();true");await Task.Delay(500);
        var first=Call(window,"AddTab","https://en.wikipedia.org/wiki/Lunar_phase",true,false)!;await Ready(first);
        var second=Call(window,"AddTab","https://en.wikipedia.org/wiki/Solar_System",true,false)!;await Ready(second);
        Call(window,"StartSplitView",first);await Task.Delay(1400);surface.Save(Path.Combine(output,"split-view.png"));await surface.Record(output,"split",8);
        Call(window,"EndSplitView");
        var privateTab=Call(window,"AddTab",null,true,true)!;await Ready(privateTab);await Task.Delay(1200);
        surface.Save(Path.Combine(output,"private-tab.png"));await surface.Record(output,"private",7);
        Call(window,"SelectTab",home);await Task.Delay(700);await surface.Record(output,"closing",5);
        File.WriteAllText(Path.Combine(output,"PROVENANCE.json"),JsonSerializer.Serialize(new{kind="actual Corion WPF/CEF application screen recording",version="3.23",profile="isolated temporary fixture",microphone=false,desktopOutsideApp=false,generatedFootage=false,captureMethod="PrintWindow(PW_RENDERFULLCONTENT), owned HWND only",sources=new[]{"https://en.wikipedia.org/wiki/Lunar_phase","https://en.wikipedia.org/wiki/Solar_System"},cavePhoto="Bernard Gagnon / CC BY-SA 3.0",width=surface.Width,height=surface.Height,fps=30},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("CAPTURE PASS: real Corion homepage, native Mods drag, split view, private homepage and closing footage.");
    }
    private sealed class Surface:IDisposable
    {
        private readonly nint screen,target,bitmap,previous,pixels,windowHandle;
                private readonly byte[] data;
        internal int Width{get;}internal int Height{get;}
        internal Surface(Window window){windowHandle=new WindowInteropHelper(window).Handle;if(!GetWindowRect(windowHandle,out var b))throw new Exception("Capture window rectangle unavailable");Width=b.Right-b.Left;Height=b.Bottom-b.Top;screen=GetDC(0);target=CreateCompatibleDC(screen);var h=new BitmapHeader{Size=(uint)Marshal.SizeOf<BitmapHeader>(),Width=Width,Height=-Height,Planes=1,Bits=32};bitmap=CreateDIBSection(screen,ref h,0,out pixels,0,0);previous=SelectObject(target,bitmap);data=new byte[Width*Height*4];}
        private void Capture(){if(!PrintWindow(windowHandle,target,2))throw new Exception("Owned-window capture failed");Marshal.Copy(pixels,data,0,data.Length);for(int i=3;i<data.Length;i+=4)data[i]=255;}
        internal void Save(string path){Capture();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,data,Width*4)));using var file=File.Create(path);encoder.Save(file);}
        internal async Task Record(string output,string name,int seconds,Func<int,Task>? step=null)
        {
            var ffmpeg=Environment.GetEnvironmentVariable("CORION_FFMPEG")??throw new Exception("CORION_FFMPEG is required");
            var start=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true};
            foreach(var a in new[]{"-hide_banner","-loglevel","error","-y","-f","rawvideo","-pixel_format","bgra","-video_size",$"{Width}x{Height}","-framerate","30","-i","pipe:0","-an","-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-c:v","libx264","-preset","veryfast","-crf","18","-pix_fmt","yuv420p",Path.Combine(output,name+".mp4")})start.ArgumentList.Add(a);
            using var process=Process.Start(start)!;var errors=process.StandardError.ReadToEndAsync();var timer=Stopwatch.StartNew();
            for(int i=0;i<seconds*30;i++){if(step is not null)await step(i);Capture();await process.StandardInput.BaseStream.WriteAsync(data);var wait=(i+1)*1000/30-timer.ElapsedMilliseconds;if(wait>0)await Task.Delay((int)wait);}
            process.StandardInput.Close();await process.WaitForExitAsync();if(process.ExitCode!=0)throw new Exception(await errors);Console.WriteLine("Recorded "+name+": "+seconds+"s");
        }
        public void Dispose(){SelectObject(target,previous);DeleteObject(bitmap);DeleteDC(target);ReleaseDC(0,screen);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct Bounds{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct BitmapHeader{public uint Size;public int Width,Height;public ushort Planes,Bits;public uint Compression,ImageSize;public int XPixels,YPixels;public uint ColorsUsed,ColorsImportant;}
    [DllImport("user32.dll")]private static extern bool PrintWindow(nint window,nint dc,uint flags);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(nint h,out Bounds bounds);
    [DllImport("user32.dll")]private static extern nint GetDC(nint h);
    [DllImport("user32.dll")]private static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")]private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]private static extern nint CreateDIBSection(nint dc,ref BitmapHeader h,uint usage,out nint pixels,nint section,uint offset);
    [DllImport("gdi32.dll")]private static extern nint SelectObject(nint dc,nint value);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(nint h);
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(nint h);
}
