using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using Shape = System.Windows.Shapes.Shape;

namespace Corion.Shell;

public partial class MainWindow
{
    private int profileMenuGeneration;
    private readonly ProfilePictureStore profilePictures = new();
    private readonly HashSet<string> pendingProfileLaunches = new(StringComparer.Ordinal);

    private void InitializeProfileSwitcher()
    {
        ProfileName.Text = ProfilePaths.CurrentDisplayName;
        ProfileButton.ToolTip = (IsPrivateWindow ? "Private window in " : "Current profile: ") +
            ProfilePaths.CurrentDisplayName + " · Switch profile";
        AutomationProperties.SetName(ProfileButton,
            (IsPrivateWindow ? "Private window, profile " : "Profile ") + ProfilePaths.CurrentDisplayName);
        ProfilePictureStore.Changed += ProfilePictureChanged;
        Activated += RefreshProfilePictureOnActivation;
        ProfileAvatarView.Picture = profilePictures.Read(ProfilePaths.CurrentId)?.Image;
        RefreshProfileSwitcherLayout();
    }

    private void RefreshProfilePictureOnActivation(object? sender, EventArgs e) => RefreshProfilePicture();
    private void ProfilePictureChanged(string? id)
    {
        if (IsShellClosed) return;
        QueueUi(() => {
            if (IsShellClosed) return;
            if (ProfilePaths.Matches(id)) {
                RefreshProfilePicture();
            }
        });
    }
    private void RefreshProfilePicture()
    {
        if (IsShellClosed) return;
        var image = profilePictures.Read(ProfilePaths.CurrentId)?.Image;
        var changed = !ReferenceEquals(ProfileAvatarView.Picture, image);
        ProfileAvatarView.Picture = image;
        ApplyModsVisuals();
        if (changed) foreach (var tab in tabs.ToArray()) SendSettingsSnapshot(tab);
    }
    internal bool ChooseProfilePicture(string? id, Window owner)
    {
        if (!ProfileCatalog.Read().Any(profile => profile.Id == id)) throw new ArgumentException("This profile no longer exists.");
        var picker = new OpenFileDialog { Title = "Choose profile picture", Filter = "PNG picture (*.png)|*.png",
            CheckFileExists = true, Multiselect = false };
        if (picker.ShowDialog(owner) != true) return false;
        profilePictures.Import(id, picker.FileName); return true;
    }
    internal void ResetProfilePicture(string? id) => profilePictures.Reset(id);

    private void RefreshProfileSwitcherLayout()
    {
        var availableWidth = ActualWidth > 0 ? ActualWidth : Width;
        var compact = availableWidth < 950;
        // Picture only at every width; the name is in the tooltip (it was cut off, "Benchmark (te…"; 29 Nov).
        ProfileName.Visibility = Visibility.Collapsed;
        ProfileButton.Width = 32;
        ProfileButton.MaxWidth = 32;
        ProfileButton.Padding = new Thickness(6, 0, 6, 0);
        // Optional utilities give address entry room on narrower windows.
        // Their app-menu actions and saved visibility preferences stay available.
        foreach (var key in new[] { "logins", "player", "music", "extensions", "dock" })
        {
            var collapseBelow = key is "player" or "music" ? 1080 : key == "dock" ? 780 : 820;
            if (utilityButtons.TryGetValue(key, out var button))
                button.Visibility = availableWidth < collapseBelow || AppearancePreferences.ToolbarHiddenItems.Contains(key, StringComparer.Ordinal)
                    ? Visibility.Collapsed : Visibility.Visible;
        }
        if (activeFlyoutAnchor is { Visibility: Visibility.Collapsed }) CloseAllPopups();
        RefreshUtilityDividers();
    }

    private void OpenProfileSwitcher(object sender, RoutedEventArgs e) => OpenProfileSwitcher();

    private async void OpenProfileSwitcher()
    {
        if (IsShellClosed || clearingBrowsingData) return;
        var generation = ++profileMenuGeneration;
        var menu = new ContextMenu { Style = (Style)FindResource("TabMenuStyle") };
        menu.Items.Add(new MenuItem { Header = "Loading profiles…", IsEnabled = false,
            Style = (Style)FindResource("TabMenuItemStyle") });
        // Ctrl+Shift+M from a web page: the page holds Win32 focus and would keep the keys.
        // Take focus back to the profile button first (as a click on it does), so the menu gets them.
        FocusShellElement(ProfileButton);
        OpenMenu(ProfileButton, menu);
        if (!menu.IsOpen) return;
        try
        {
            var available = await Task.Run(ProfileCatalog.Read);
            if (IsShellClosed || generation != profileMenuGeneration || !menu.IsOpen) return;
            menu.Items.Clear();
            if (IsPrivateWindow)
                menu.Items.Add(new MenuItem { Header = "Profiles open in normal windows", IsEnabled = false,
                    Style = (Style)FindResource("TabMenuItemStyle") });
            var place = 0;
            foreach (var profile in available)
            {
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(ProfileFace(profilePictures.Read(profile.Id)?.Image, place++));
                header.Children.Add(new TextBlock { Text = profile.Name, MaxWidth = 230, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center });
                var item = new MenuItem { Header = header, IsCheckable = true,
                    IsChecked = ProfilePaths.Matches(profile.Id),
                    Style = (Style)FindResource("TabMenuItemStyle") };
                AutomationProperties.SetName(item, profile.Name + (ProfilePaths.Matches(profile.Id) ? ", current profile" : ", open profile"));
                item.Click += (_, _) => OpenProfile(profile.Id);
                menu.Items.Add(item);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            if (IsShellClosed || generation != profileMenuGeneration || !menu.IsOpen) return;
            menu.Items.Clear();
            menu.Items.Add(new MenuItem { Header = "Profiles could not be loaded", ToolTip = error.Message,
                IsEnabled = false, Style = (Style)FindResource("TabMenuItemStyle") });
            CrashLog.Write("Profile switcher could not read catalog", error);
        }
        if (!menu.IsOpen) return;
        menu.Items.Add(new Separator { Style = (Style)FindResource("AppMenuSeparatorStyle") });
        var manage = new MenuItem { Header = "Manage profiles…", Style = (Style)FindResource("TabMenuItemStyle") };
        manage.Click += (_, _) => OpenProfilesManager();
        menu.Items.Add(manage);
    }

    private static readonly Dictionary<int, ImageSource?> caveFaces = new();

    /// <summary>The profile's picture, else its caveman, as in Settings → Profiles (mods-rooms.js face(): furs-0 for the
    /// first profile, then furs-1..5 in turn, cropped to the face).</summary>
    private static FrameworkElement ProfileFace(ImageSource? picture, int place)
    {
        var face = new Ellipse { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0), StrokeThickness = 1, VerticalAlignment = VerticalAlignment.Center };
        face.SetResourceReference(Shape.StrokeProperty, "ChromeDivider");
        if (picture is not null) { face.Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill }; return face; }
        var furs = place == 0 ? 0 : 1 + (place - 1) % 5;
        if (!caveFaces.TryGetValue(furs, out var cave))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "cave", $"furs-{furs}.png"));
                image.EndInit(); image.Freeze(); cave = image;
            }
            catch (Exception error) when (error is IOException or NotSupportedException or UriFormatException) { cave = null; }
            caveFaces[furs] = cave;
        }
        if (cave is not null)
            // Same crop as Settings' .face.cave (156 px wide at -56,-38 in a 46 px circle) on the 168 x 201 picture.
            face.Fill = new DrawingBrush(new DrawingGroup { Children = {
                new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2b, 0x22, 0x1a)), null, new RectangleGeometry(new Rect(0, 0, 1, 1))),
                new ImageDrawing(cave, new Rect(0, 0, 1, 1)) } })
                { Viewbox = new Rect(.359, .2035, .2946, .2463), ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill };
        return face;
    }

    private async void OpenProfile(string? profileId)
    {
        if(!GuardModsIntent(()=>OpenProfile(profileId)))return;
        CloseAllPopups();
        if (IsShellClosed || clearingBrowsingData) return;
        if (ProfilePaths.Matches(profileId)) { ProfileButton.Focus(); return; }
        var key = profileId ?? "default";
        if (!pendingProfileLaunches.Add(key)) return;
        try
        {
            await Task.Run(() =>
            {
                var profile = ProfileCatalog.Read().SingleOrDefault(candidate => candidate.Id == profileId)
                    ?? throw new InvalidOperationException("This profile is no longer registered.");
                ProfileCatalog.Launch(profile, activateExisting: true);
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or Win32Exception)
        {
            CrashLog.Write("Profile launch failed", error);
            if (!IsShellClosed) CorionMessageBox.Show(this, "The profile could not open. " + error.Message,
                "Corion profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { pendingProfileLaunches.Remove(key); }
    }

    private PageIdentity? CurrentPage(string sessionId)
    {
        var page = services.Documents.CurrentPage(sessionId);
        return page is not null && IsCurrent(page) ? page : null;
    }
    private bool IsCurrent(PageIdentity page) => !IsShellClosed &&
        tabs.Any(tab => tab.Session.SessionId == page.SessionId && IsCurrentBrowser(tab, tab.Browser) &&
            !tab.IsBurning && tab.Browser is TabWebBrowser view && services.Documents.IsCurrent(page, view.NativeNavigationVersion) &&
            SamePresentationAddress(tab.Browser.Address, page.Address));

    private void DisposeProfileSwitcher()
    {
        profileMenuGeneration++;
        ProfilePictureStore.Changed -= ProfilePictureChanged;
        Activated -= RefreshProfilePictureOnActivation;
        foreach (var tab in tabs) services.Documents.Invalidate(tab.Session.SessionId);
    }
}
