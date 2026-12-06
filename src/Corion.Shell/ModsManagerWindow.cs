using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Corion.Shell;

internal sealed class ModsManagerWindow : NativeBookmarkWindow
{
    private readonly SettingsStore settings;
    private readonly TextBlock wallpaper, track, privateTrack, status;
    private readonly FrameworkElement privateSoundHeading;
    private readonly TextBox accent, hosts;
    private readonly ComboBox scope;
    private readonly StackPanel fields;
    private readonly Button cancelImport;
    private CancellationTokenSource? importCancellation;
    private bool windowClosed;
    private string? previewBackground;
    private readonly Image wallpaperPreview = new() { Height = 190, Stretch = Stretch.UniformToFill };
    private readonly TextBlock previewHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border accentSwatch = new() { Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 10) };
    private readonly Border shellAccent = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6, 10, 6) };
    private sealed record ScopeChoice(string Label, string Value) { public override string ToString() => Label; }

    internal ModsManagerWindow(MainWindow owner, SettingsStore settings) : base(owner, "Corion Mods")
    {
        this.settings = settings;
        Width = 800; Height = 820; MinWidth = 600; MinHeight = 480;
        var root = new DockPanel { Margin = new Thickness(22) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var heading = Label("Corion Mods"); heading.FontSize = 26; heading.FontWeight = FontWeights.SemiBold; header.Children.Add(heading);
        header.Children.Add(Label("Your canvas, soundtrack and accent · " + ProfilePaths.CurrentDisplayName, true));
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var layout = new StackPanel { Margin = new Thickness(0, 0, 12, 0) }; fields = layout;
        var wallpaperHeading = SectionHeading("Wallpaper", "M1,2 L15,2 L15,14 L1,14 Z M2,12 L6,7 L9,10 L12,6 L14,9"); layout.Children.Add(wallpaperHeading);
        var wallpaperSurface = new Border { Child = wallpaperPreview, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
        wallpaperSurface.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider"); layout.Children.Add(wallpaperSurface);
        previewHint.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); previewHint.FontSize = 12; previewHint.Margin = new Thickness(0, 0, 0, 10); layout.Children.Add(previewHint);
        layout.Children.Add(Label("PNG · JPG · GIF · MP4", true));
        layout.Children.Add(Label("MP4 is converted to muted WebM, up to 1080p / 30 fps / 2 minutes. First MP4 import downloads a 77.0 MB converter; later imports work offline.", true));
        wallpaper = Label(AssetDescription(settings.Current.ModBackground), true); layout.Children.Add(wallpaper);
        var wallpaperActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 15) };
        wallpaperActions.Children.Add(ActionButton("Choose wallpaper…", (_, _) => ChooseMedia(false)));
        wallpaperActions.Children.Add(ActionButton("Use cave wallpaper", (_, _) => Change("modBackground", string.Empty)));
        layout.Children.Add(wallpaperActions);
        var audioHeading = SectionHeading("Ambient audio", "M6,12 L6,3 L14,1 L14,10 M2,12 A2,2 0 1 1 6,12 A2,2 0 1 1 2,12 M10,10 A2,2 0 1 1 14,10 A2,2 0 1 1 10,10"); layout.Children.Add(audioHeading);
        var audioPreview = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var disc = new System.Windows.Shapes.Path { Width = 64, Height = 64, Stretch = Stretch.Uniform, StrokeThickness = 1, Margin = new Thickness(0, 0, 14, 0), Data = Geometry.Parse("M1,32 A31,31 0 1 1 63,32 A31,31 0 1 1 1,32 M12,32 A20,20 0 1 1 52,32 A20,20 0 1 1 12,32 M28,32 A4,4 0 1 1 36,32 A4,4 0 1 1 28,32") };
        disc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeSecondaryText"); DockPanel.SetDock(disc, Dock.Left); audioPreview.Children.Add(disc);
        var audioDetail = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; audioDetail.Children.Add(Label("Your study soundtrack")); audioDetail.Children.Add(Label("One local MP3 · choose where it plays below", true)); audioPreview.Children.Add(audioDetail); layout.Children.Add(audioPreview);
        track = Label(AudioDescription(), true); layout.Children.Add(track);
        var trackActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        trackActions.Children.Add(ActionButton("Choose MP3…", (_, _) => ChooseMedia(true)));
        trackActions.Children.Add(ActionButton("Remove sound", (_, _) => Change("modAmbientTrack", string.Empty)));
        layout.Children.Add(trackActions);
        var enabled = new CheckBox { Content = "Enable ambient sound", IsChecked = settings.Current.ModAudioEnabled, Margin = new Thickness(0, 0, 0, 8) };
        enabled.Click += (_, _) => Change("modAudioEnabled", enabled.IsChecked == true); layout.Children.Add(enabled);
        var muted = new CheckBox { Content = "Mute", IsChecked = settings.Current.ModAudioMuted, Margin = new Thickness(0, 0, 0, 8) };
        muted.Click += (_, _) => Change("modAudioMuted", muted.IsChecked == true); layout.Children.Add(muted);
        var volumeLabel = Label("Volume: " + (int)Math.Round(settings.Current.ModAudioVolume * 100) + "%"); layout.Children.Add(volumeLabel);
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = settings.Current.ModAudioVolume, TickFrequency = 0.01, Margin = new Thickness(0, 0, 0, 12) };
        volume.ValueChanged += (_, _) => volumeLabel.Text = "Volume: " + (int)Math.Round(volume.Value * 100) + "%";
        volume.PreviewMouseLeftButtonUp += (_, _) => Change("modAudioVolume", volume.Value);
        volume.PreviewKeyUp += (_, _) => Change("modAudioVolume", volume.Value);
        layout.Children.Add(volume);
        layout.Children.Add(Label("Play while this active window shows"));
        ScopeChoice[] scopes = [new("Homepage", "home"), new("All sites and homepage", "all"), new("Selected website hosts", "hosts")];
        scope = new ComboBox { ItemsSource = scopes, SelectedItem = scopes.First(choice => choice.Value == settings.Current.ModAudioScope), Margin = new Thickness(0, 0, 0, 10), Style = BrowserToolsTheme.ComboStyle };
        scope.SetResourceReference(Control.BackgroundProperty, "ChromeInput"); scope.SetResourceReference(Control.ForegroundProperty, "ChromeText");
        scope.SelectionChanged += (_, _) => { if (scope.SelectedItem is ScopeChoice choice) Change("modAudioScope", choice.Value); };
        layout.Children.Add(scope);
        layout.Children.Add(Label("Hosts, separated by commas (example.com, music.example.com)", true));
        hosts = Input(string.Join(", ", settings.Current.ModAudioHosts), "Ambient audio hosts", 8192); layout.Children.Add(hosts);
        layout.Children.Add(ActionButton("Save hosts", (_, _) => Change("modAudioHosts", hosts.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))));
        layout.Children.Add(Label("Sound stops when the scope is hidden, the window loses focus, or it is minimized. GIF/video wallpaper pauses off the visible homepage.", true));
        privateSoundHeading = SectionHeading("Private Tab sound", "M2,7 L14,7 L14,15 L2,15 Z M5,7 L5,4 A3,3 0 0 1 11,4 L11,7");
        layout.Children.Add(privateSoundHeading);
        layout.Children.Add(Label("A separate local MP3 for the Private Cave homepage. Off by default. Normal homepage music and custom wallpapers are not used there.", true));
        privateTrack = Label(PrivateAudioDescription(), true); layout.Children.Add(privateTrack);
        var privateActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        privateActions.Children.Add(ActionButton("Choose private MP3…", (_, _) => ChooseMedia(true, privateSound: true)));
        privateActions.Children.Add(ActionButton("Remove private sound", (_, _) => Change("privateAmbientTrack", string.Empty)));
        layout.Children.Add(privateActions);
        var privateEnabled = new CheckBox { Content = "Enable Private Tab sound", IsChecked = settings.Current.PrivateAudioEnabled, Margin = new Thickness(0, 0, 0, 8) };
        privateEnabled.Click += (_, _) => Change("privateAudioEnabled", privateEnabled.IsChecked == true); layout.Children.Add(privateEnabled);
        var privateMuted = new CheckBox { Content = "Mute Private Tab sound", IsChecked = settings.Current.PrivateAudioMuted, Margin = new Thickness(0, 0, 0, 8) };
        privateMuted.Click += (_, _) => Change("privateAudioMuted", privateMuted.IsChecked == true); layout.Children.Add(privateMuted);
        var privateVolumeLabel = Label("Private volume: " + (int)Math.Round(settings.Current.PrivateAudioVolume * 100) + "%"); layout.Children.Add(privateVolumeLabel);
        var privateVolume = new Slider { Minimum = 0, Maximum = 1, Value = settings.Current.PrivateAudioVolume, TickFrequency = .01, Margin = new Thickness(0, 0, 0, 12) };
        privateVolume.ValueChanged += (_, _) => privateVolumeLabel.Text = "Private volume: " + (int)Math.Round(privateVolume.Value * 100) + "%";
        privateVolume.PreviewMouseLeftButtonUp += (_, _) => Change("privateAudioVolume", privateVolume.Value);
        privateVolume.PreviewKeyUp += (_, _) => Change("privateAudioVolume", privateVolume.Value);
        layout.Children.Add(privateVolume);
        layout.Children.Add(Label("Plays only on the visible, focused private homepage. Stops on websites, hidden tabs, minimized windows and when Corion loses focus. Saved sound preferences apply to this profile; private browsing activity is not saved.", true));
        var accentHeading = SectionHeading("Colors", "M8,1 L15,8 L8,15 L1,8 Z M1,8 L15,8"); layout.Children.Add(accentHeading);
        accentSwatch.Child = new TextBlock { Text = "Accent preview", Foreground = Brushes.White, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; layout.Children.Add(accentSwatch);
        var shellPreview = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var sampleTab = Label("New tab · Corion", true); sampleTab.Margin = new Thickness(10, 6, 10, 6); shellPreview.Children.Add(sampleTab);
        shellAccent.SetResourceReference(Border.BackgroundProperty, "ChromeInput"); shellAccent.Child = Label("Search or enter address", true); shellPreview.Children.Add(shellAccent); layout.Children.Add(shellPreview);
        layout.Children.Add(Label("UI accent · RGB hex color (#RRGGBB)"));
        accent = Input(settings.Current.UiAccentColor, "UI accent RGB hex color", 7); layout.Children.Add(accent);
        accent.TextChanged += (_, _) => PreviewAccent();
        var accentActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        accentActions.Children.Add(ActionButton("Apply accent", (_, _) => Change("uiAccentColor", accent.Text.Trim())));
        accentActions.Children.Add(ActionButton("Default accent", (_, _) => { accent.Text = string.Empty; Change("uiAccentColor", string.Empty); }));
        layout.Children.Add(accentActions);
        layout.Children.Add(Label("Limits: images 25 MB, MP4 200 MB, MP3 100 MB; 32 assets and 512 MB total per profile.", true));
        var jumpLinks = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        jumpLinks.Children.Add(ActionButton("Wallpaper", (_, _) => wallpaperHeading.BringIntoView())); jumpLinks.Children.Add(ActionButton("Audio", (_, _) => audioHeading.BringIntoView())); jumpLinks.Children.Add(ActionButton("Private sound", (_, _) => FocusPrivateSound())); jumpLinks.Children.Add(ActionButton("Colors", (_, _) => accentHeading.BringIntoView())); header.Children.Add(jumpLinks);
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var footerActions = new StackPanel { Orientation = Orientation.Horizontal };
        status = Label("Saved only in this profile. Imported files stay on this computer.", true); AutomationProperties.SetName(status, "Corion Mods status");
        cancelImport = ActionButton("Cancel import", (_, _) => importCancellation?.Cancel());
        cancelImport.Visibility = Visibility.Collapsed; footerActions.Children.Add(cancelImport); footerActions.Children.Add(ActionButton("Done", (_, _) => Close()));
        DockPanel.SetDock(footerActions, Dock.Right); footer.Children.Add(footerActions); footer.Children.Add(status); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root; RefreshPreview(); PreviewAccent(); NativeToolAccessibility.Attach(this, root);
        Closed += (_, _) => { windowClosed = true; importCancellation?.Cancel(); wallpaperPreview.Source = null; };
    }
    internal void FocusPrivateSound()
    {
        Dispatcher.BeginInvoke(new Action(() => { if (!windowClosed) privateSoundHeading.BringIntoView(); }),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }
    private FrameworkElement SectionHeading(string text, string path)
    {
        var row = new DockPanel { Margin = new Thickness(0, 18, 0, 12) };
        var icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 1.4, Margin = new Thickness(0, 0, 10, 0) }; icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText"); DockPanel.SetDock(icon, Dock.Left); row.Children.Add(icon);
        var title = Label(text); title.FontSize = 19; title.FontWeight = FontWeights.SemiBold; row.Children.Add(title); return row;
    }
    private void PreviewAccent()
    {
        try { var color = string.IsNullOrWhiteSpace(accent.Text) ? Color.FromRgb(167, 115, 72) : (Color)ColorConverter.ConvertFromString(accent.Text.Trim()); var brush = new SolidColorBrush(color); accentSwatch.Background = brush; shellAccent.BorderBrush = brush; if (accentSwatch.Child is TextBlock text) text.Foreground = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) > 150 ? Brushes.Black : Brushes.White; }
        catch (Exception error) when (error is FormatException or ArgumentException or NotSupportedException) { }
    }
    private void RefreshPreview()
    {
        if (previewBackground == settings.Current.ModBackground) return;
        previewBackground = settings.Current.ModBackground;
        try
        {
            var local = ModsMediaStore.Resolve(settings.Current.ModBackground); var video = Path.GetExtension(settings.Current.ModBackground).ToLowerInvariant() is ".webm" or ".mp4";
            var uri = local is not null && !video ? local : new Uri(Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds", "bhimbetka-hunt.jpg"));
            int width, height;
            using (var stream = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) throw new InvalidDataException("Image has no preview frame.");
                width = decoder.Frames[0].PixelWidth; height = decoder.Frames[0].PixelHeight;
            }
            if (width <= 0 || height <= 0 || width > 65535 || height > 65535) throw new InvalidDataException("Image dimensions exceed the preview limit.");
            var scale = Math.Min(1.0, Math.Min(720.0 / width, 480.0 / height));
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = Math.Max(1, (int)Math.Floor(width * scale)); image.DecodePixelHeight = Math.Max(1, (int)Math.Floor(height * scale));
            image.UriSource = uri; image.EndInit(); image.Freeze(); wallpaperPreview.Source = image;
            previewHint.Text = video ? "Video selected · it plays on your homepage. Cave image shown here." : local is null ? "Bundled cave collection · a new photograph each startup" : "Your selected wallpaper · still preview";
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException) { wallpaperPreview.Source = null; previewHint.Text = "Preview unavailable. Your selected wallpaper is kept."; }
    }
    private static string AssetDescription(string name) => string.IsNullOrEmpty(name) ? "Default / none" : "Imported local " + Path.GetExtension(name).TrimStart('.').ToUpperInvariant() + " asset";
    private string AudioDescription()
    {
        var current = settings.Current;
        if (string.IsNullOrEmpty(current.ModAmbientTrack)) return "No soundtrack selected";
        var location = current.ModAudioScope switch { "home" => "homepage", "hosts" => "selected hosts", _ => "all sites" };
        return "Local MP3 · " + (current.ModAudioEnabled ? "enabled" : "disabled") + " · " + (current.ModAudioMuted ? "muted" : ((int)Math.Round(current.ModAudioVolume * 100)) + "% volume") + " · " + location;
    }
    private string PrivateAudioDescription()
    {
        var current = settings.Current;
        if (string.IsNullOrEmpty(current.PrivateAmbientTrack)) return "No private soundtrack selected";
        return "Local MP3 · " + (current.PrivateAudioEnabled ? "enabled" : "disabled") + " · " +
            (current.PrivateAudioMuted ? "muted" : (int)Math.Round(current.PrivateAudioVolume * 100) + "% volume") + " · private homepage only";
    }
    private async void ChooseMedia(bool audio, bool privateSound = false)
    {
        if (windowClosed || importCancellation is not null) return;
        var picker = new OpenFileDialog { Title = privateSound ? "Choose Private Tab MP3" : audio ? "Choose local ambient MP3" : "Choose local wallpaper",
            Filter = audio ? "MP3 audio (*.mp3)|*.mp3" : "Wallpaper (*.png;*.jpg;*.jpeg;*.gif;*.mp4)|*.png;*.jpg;*.jpeg;*.gif;*.mp4",
            CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog(this) != true) return;
        using var cancellation = new CancellationTokenSource(); importCancellation = cancellation;
        SetImportBusy(true); string? lastProgress = null;
        var progress = new Progress<string>(message =>
        { if (!windowClosed && importCancellation == cancellation && !cancellation.IsCancellationRequested) { lastProgress = message; status.Text = message; } });
        try
        {
            var video = !audio && Path.GetExtension(picker.FileName).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
            status.Text = video ? "Preparing MP4 import…" : "Importing local media…";
            var result = video ? await ModsVideoConverter.ImportMp4Async(picker.FileName, progress, cancellation.Token) :
                await Task.Run(() => ModsMediaStore.Import(picker.FileName, audio, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (windowClosed) return;
            if (Change(privateSound ? "privateAmbientTrack" : audio ? "modAmbientTrack" : "modBackground", result) && video)
                status.Text = lastProgress ?? "MP4 converted to WebM and saved.";
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = "Import canceled."; }
        catch (Exception error) { if (!windowClosed) status.Text = error.Message; }
        finally { importCancellation = null; if (!windowClosed) SetImportBusy(false); }
    }
    private void SetImportBusy(bool busy)
    {
        foreach (UIElement field in fields.Children)
            if (field != status && field != cancelImport) field.IsEnabled = !busy;
        cancelImport.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    private bool Change(string key, object value)
    {
        if (windowClosed) return false;
        try
        {
            settings.Update(key, value);
            wallpaper.Text = AssetDescription(settings.Current.ModBackground); track.Text = AudioDescription(); privateTrack.Text = PrivateAudioDescription();
            RefreshPreview();
            status.Text = "Saved for " + ProfilePaths.CurrentDisplayName + ".";
            return true;
        }
        catch (Exception error) { status.Text = error.Message; return false; }
    }
}
