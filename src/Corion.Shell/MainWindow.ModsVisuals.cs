using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

public partial class MainWindow
{
    private sealed record IconSlot(FrameworkElement Original, Image Artwork);
    private readonly Dictionary<string, IconSlot> modsIconSlots = [];
    private readonly Dictionary<string, ImageSource> modsIconCache = [];
    private MediaPlayer? tabSkinPlayer;
    private string? tabSkinVideoName;
    private Brush? tabSkinPoster, tabSkinAnimated;
    private bool tabSkinReady, tabSkinFailed, tabSkinPlaying;
    private string? tabSkinSignature;

    private void RegisterModsIcon(string id, Button button)
    {
        if(modsIconSlots.ContainsKey(id)) return;
        FrameworkElement? original = button.Content as FrameworkElement;
        Panel? parent = null;
        if(original is Grid grid)
        {
            original = grid.Children.OfType<ProfileAvatar>().FirstOrDefault() as FrameworkElement ?? grid.Children.OfType<Path>().FirstOrDefault();
            parent = grid;
        }
        if(original is null) return;
        var host = new Grid { Width=original is ProfileAvatar?20:16, Height=original is ProfileAvatar?20:16, HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center };
        Grid.SetColumn(host,Grid.GetColumn(original)); Grid.SetRow(host,Grid.GetRow(original));
        if(parent is null) button.Content=null;
        else { var index=parent.Children.IndexOf(original); parent.Children.RemoveAt(index); parent.Children.Insert(index,host); }
        var image=new Image {Width=16,Height=16,Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        host.Children.Add(original);host.Children.Add(image);
        if(id is "shield" or "favourites")
        {
            var marker=new Ellipse {Width=5,Height=5,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
                Stroke=Brushes.White,StrokeThickness=.7,IsHitTestVisible=false};
            marker.SetBinding(Shape.FillProperty,new Binding("Fill"){Source=id=="shield"?ProtectionGlyph:BookmarkGlyph});
            marker.SetBinding(VisibilityProperty,new Binding("Visibility"){Source=image});
            host.Children.Add(marker);
        }
        if(parent is null) button.Content=host;
        modsIconSlots[id]=new(original,image);
    }
    private void ApplyModsVisuals()
    {
        if(closed)return;
        foreach(var pair in new (string,Button)[]{("back",BackButton),("forward",ForwardButton),("reload",ReloadButton),
            ("split",SplitViewButton),("vertical",VerticalSidebarButton),("favourites",BookmarkButton),("zoom",ZoomButton),
            ("shield",ProtectionButton),("profile",ProfileButton),("mods",ModsButton),("player",MediaPlayerButton),
            ("music",MusicFinderButton),("logins",PasswordsButton),("dock",DockButton),("reminders",RemindersButton),("calculator",CalculatorButton),("hunting",HuntingButton),("extensions",ExtensionsButton),
            ("downloads",DownloadsButton),("settings",SettingsButton),("menu",MenuButton),("reader",ReaderButton)})
            RegisterModsIcon(pair.Item1,pair.Item2);
        var options=AppearancePreferences.Customization??new();
        ToolbarVersion.Text=ReleaseInfo.Short;
        ToolbarVersion.Visibility=options.ShowVersionInToolbar?Visibility.Visible:Visibility.Collapsed;
        var high=SystemParameters.HighContrast||AppearancePreferences.UiContrast=="high";
        foreach(var pair in modsIconSlots)
        {
            var name=options.ToolbarIcons.FirstOrDefault(i=>i.Slot==pair.Key)?.Asset??"";
            if (pair.Key == "profile" && ProfileAvatarView.Picture is not null) name = "";
            ImageSource? artwork=null;
            if(!high&&name.Length>0)
            {
                if(ModsCustomizationOptions.BuiltinIcon(name))artwork=BuiltinModsGlyph(name[8..]);
                else
                {
                if(!modsIconCache.TryGetValue(name,out artwork))
                {
                    artwork=ToolbarIconStore.Load(ToolbarIconStore.Resolve(name));
                    if(artwork is not null){if(modsIconCache.Count>=32)modsIconCache.Clear();modsIconCache[name]=artwork;}
                }
                }
            }
            pair.Value.Artwork.Source=artwork;
            pair.Value.Artwork.Visibility=artwork is null?Visibility.Collapsed:Visibility.Visible;
            pair.Value.Original.Visibility=artwork is null?Visibility.Visible:Visibility.Hidden;
        }
        var signature=options.TabSkin.Image+options.TabSkin.Video+options.TabSkin.Dim+high;
        if(signature==tabSkinSignature){RefreshTabSkinPlayback();return;}
        tabSkinSignature=signature;
        var image=ToolbarIconStore.Load(TabSkinStore.ResolveImage(options.TabSkin.Image),512);
        tabSkinPoster=image is null?null:SkinBrush(new ImageDrawing(image,new Rect(0,0,image.Width,image.Height)),options.TabSkin.Dim);
        var video=high?"":options.TabSkin.Video;
        if(tabSkinVideoName!=video)
        {
            tabSkinPlayer?.Close();tabSkinPlayer=null;tabSkinReady=tabSkinFailed=tabSkinPlaying=false;tabSkinVideoName=video;tabSkinAnimated=null;
            if(TabSkinStore.ResolveVideo(video) is { } uri)
            {
                var player=tabSkinPlayer=new MediaPlayer {IsMuted=true,Volume=0};
                tabSkinAnimated=SkinBrush(new VideoDrawing {Player=player,Rect=new Rect(0,0,480,96)},options.TabSkin.Dim);
                player.MediaOpened+=(_,_)=>{if(tabSkinPlayer==player){tabSkinReady=true;RefreshTabSkinPlayback();}};
                player.MediaEnded+=(_,_)=>{if(tabSkinPlayer==player&&tabSkinPlaying){player.Position=TimeSpan.Zero;player.Play();}};
                player.MediaFailed+=(_,e)=>{if(tabSkinPlayer==player){tabSkinFailed=true;player.Pause();tabSkinPlaying=false;
                    RefreshTabSkinPlayback();PublishModsEditor("Windows could not decode this tab video. Its poster is shown. "+e.ErrorException.Message);}};
                try{player.Open(uri);}catch(Exception e){tabSkinFailed=true;CrashLog.Write("Tab skin playback unavailable",e);}
            }
        }
        else if(tabSkinPlayer is not null) tabSkinAnimated=SkinBrush(new VideoDrawing{Player=tabSkinPlayer,Rect=new Rect(0,0,480,96)},options.TabSkin.Dim);
        RefreshTabSkinPlayback();
    }
    private ImageSource BuiltinModsGlyph(string slot)
    {
        if(slot=="logo")return FaviconService.CorionIcon;
        var keys=new Dictionary<string,string>{["back"]="BackGlyph",["forward"]="ForwardGlyph",["reload"]="ReloadGlyph",["split"]="SplitViewGlyph",
            ["vertical"]="VerticalTabsGlyph",["favourites"]="StarGlyph",["zoom"]="ZoomGlyph",["shield"]="ClubGlyph",["mods"]="ModsGlyph",
            ["player"]="MediaPlayerGlyph",["music"]="MusicGlyph",["logins"]="KeyGlyph",["dock"]="DockGlyph",["extensions"]="ExtensionsGlyph",
            ["downloads"]="DownloadGlyph",["settings"]="SettingsGlyph",["menu"]="MenuGlyph",["reader"]="ReaderGlyph"};
        var geometry=slot=="profile"?Geometry.Parse("M8,1 A3,3 0 1 1 8,7 A3,3 0 1 1 8,1 Z M2,15 L2,12 C2,9 14,9 14,12 L14,15"):
            (Geometry)FindResource(keys.GetValueOrDefault(slot,"MenuGlyph"));
        var image=new DrawingImage(new GeometryDrawing(null,new Pen((Brush)Resources["ChromeText"],1.5),geometry));image.Freeze();return image;
    }
    private static Brush SkinBrush(Drawing content,double dim)
    {
        var bounds=content is VideoDrawing video?video.Rect:((ImageDrawing)content).Rect;
        var group=new DrawingGroup();group.Children.Add(content);
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb((byte)(dim*255),16,16,16)),null,new RectangleGeometry(bounds)));
        return new DrawingBrush(group){Stretch=Stretch.UniformToFill};
    }
    private void RefreshTabSkinPlayback()
    {
        var current=AppearancePreferences;
        var appearance=AppearanceOptions.From(current);
        var play=!closed&&IsVisible&&IsActive&&WindowState!=WindowState.Minimized&&!isFullscreen&&activeTab is {IsPrivate:false}&&
            MotionEnabled&&!SystemParameters.HighContrast&&current.UiContrast!="high"&&appearance.Playback!="still"&&
            !(appearance.BatterySaver&&ShortcutOnBattery())&&tabSkinReady&&!tabSkinFailed;
        if(play!=tabSkinPlaying)
        {tabSkinPlaying=play;if(play)tabSkinPlayer?.Play();else tabSkinPlayer?.Pause();}
        foreach(var tab in tabs)
            tab.TabArtwork=tab.IsPrivate||current.UiContrast=="high"||SystemParameters.HighContrast?null:
                play&&tab==activeTab?tabSkinAnimated:tabSkinPoster;
    }
    private void DisposeModsVisuals()
    {tabSkinPlayer?.Close();tabSkinPlayer=null;modsIconCache.Clear();}
}
