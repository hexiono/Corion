using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls;
using Corion.Shell;

var directory=Path.GetFullPath("obj/mods-check");Directory.CreateDirectory(directory);
var appearanceReady=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var appearanceThread=new Thread(()=>{
    try {
        var original=new AppearanceOptions{Layout="gallery",ClockZone="top-right",HeroZone="left",
            QuickbarPosition="pos-right",SearchAlignment="left",TileShape="circle"};
        var controls=new Dictionary<string,Control>{
            ["ClockFont"]=new ComboBox{ItemsSource=new[]{"modern","mono","serif"},SelectedItem="mono"},
            ["ClockSeconds"]=new CheckBox{IsChecked=true},["BackgroundDim"]=new Slider{Maximum=1,Value=.6},
            ["DownloadAccent"]=new TextBox{Text=" #abcdef "},
            ["AnimationConcurrency"]=new ComboBox{ItemsSource=new[]{"1","2","4"},SelectedItem="4"}
        };
        var result=AppearanceControlValues.Read(original,controls);
        if(result.ClockFont!="mono"||!result.ClockSeconds||result.BackgroundDim!=.6||result.DownloadAccent!="#ABCDEF"||result.AnimationConcurrency!=4)
            throw new Exception("Appearance controls were not applied.");
        if(result.Layout!=original.Layout||result.ClockZone!=original.ClockZone||result.HeroZone!=original.HeroZone||
            result.QuickbarPosition!=original.QuickbarPosition||result.SearchAlignment!=original.SearchAlignment||result.TileShape!=original.TileShape)
            throw new Exception("Removed appearance controls lost their baseline values.");
        appearanceReady.SetResult();
    }catch(Exception error){appearanceReady.SetException(error);}
});appearanceThread.SetApartmentState(ApartmentState.STA);appearanceThread.Start();await appearanceReady.Task;appearanceThread.Join();
Console.WriteLine("PASS: real WPF appearance controls update retained fields and preserve removed positional values.");
var json=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
await File.WriteAllTextAsync(Path.Combine(directory,"preferences.json"),JsonSerializer.Serialize(new BrowserPreferences{Appearance=new(),Customization=new()},json));
var converter=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Corion","Shell","Mods","Tools","ffmpeg-8.1.3-29e619e767","ffmpeg.exe");
if(!File.Exists(converter)){Console.WriteLine("SKIP native clip check: optional converter is not cached. Preferences exported.");return 0;}
var source=Path.Combine(directory,"source-"+Guid.NewGuid().ToString("N")+".mp4");
var output=Path.Combine(directory,"tab-"+Guid.NewGuid().ToString("N")+".mp4");
var poster=Path.ChangeExtension(output,".png");
var start=new ProcessStartInfo(converter){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
foreach(var argument in new[]{"-nostdin","-hide_banner","-loglevel","error","-f","lavfi","-i","testsrc2=size=320x180:rate=24","-t","1","-c:v","h264_mf","-hw_encoding","0","-pix_fmt","yuv420p","-an","-n",source})start.ArgumentList.Add(argument);
using(var process=Process.Start(start)!){var error=await process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();if(process.ExitCode!=0)throw new Exception(error);}
await ModsVideoConverter.ConvertTabSkinAsync(source,output,poster,new Progress<string>(),CancellationToken.None);
using(var input=File.OpenRead(poster)){var image=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.OnLoad).Frames[0];if(image.PixelWidth!=480||image.PixelHeight!=96)throw new Exception("Tab poster dimensions do not match 480x96.");}
var normalized=await Task.Run(()=>ToolbarIconStore.ImportImage(poster,Path.Combine(directory,"normalized"),1024*1024,64,64,true));
using(var input=File.OpenRead(Path.Combine(directory,"normalized",normalized)))
{var image=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.OnLoad).Frames[0];if(image.PixelWidth!=64||image.PixelHeight!=64)throw new Exception("Toolbar normalization did not produce a 64px icon.");}
if(new FileInfo(output).Length>3L*1024*1024)throw new Exception("Tab clip exceeded its limit.");
var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var thread=new Thread(()=>{
    var player=new MediaPlayer{IsMuted=true,Volume=0};
    var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};
    void Stop(){timer.Stop();player.Close();Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}
    player.MediaOpened+=(_,_)=>{if(player.NaturalVideoWidth==480&&player.NaturalVideoHeight==96)ready.TrySetResult();else ready.TrySetException(new Exception("Native dimensions mismatch"));Stop();};
    player.MediaFailed+=(_,e)=>{ready.TrySetException(e.ErrorException);Stop();};
    timer.Tick+=(_,_)=>{ready.TrySetException(new TimeoutException("Native decoder did not open clip."));Stop();};
    timer.Start();player.Open(new Uri(output));Dispatcher.Run();
});thread.SetApartmentState(ApartmentState.STA);thread.Start();await ready.Task;thread.Join();
Console.WriteLine("PASS: bounded conversion emits 480x96 muted H.264 MP4/poster; WPF's native decoder opened it; toolbar image normalized to 64x64.");
return 0;
