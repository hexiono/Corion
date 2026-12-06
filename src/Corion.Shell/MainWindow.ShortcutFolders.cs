using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using WpfPath = System.Windows.Shapes.Path;

namespace Corion.Shell;

public partial class MainWindow
{
    // Pinning belongs to the shared document; expansion belongs to this window.
    private readonly HashSet<string> expandedShortcutFolders = new(StringComparer.Ordinal);
    private long sidebarFolderRevision = -1;
    private string sidebarPlacementSignature=string.Empty;

    private bool ShortcutStructureChanged(HomeShortcutDocument next)
    {
        if (next.Links is null || next.Folders is null || next.Decks is null) throw new ArgumentException("Shortcut structural data is missing.");
        var current = services.HomeShortcuts.Read();
        if (current is null) return true;
        // Icon completion/artwork-only updates do not open a structural exit
        // dialog. IDs, names, destinations, membership and pins do.
        return !next.Links.Select(link => link is null ? null : new { link.Id, link.Name, link.Url, link.DeckId, link.FolderId })
                    .SequenceEqual(current.Links.Select(link => new { link.Id, link.Name, link.Url, link.DeckId, link.FolderId })) ||
               !next.Folders.Select(folder => folder is null ? null : new { folder.Id, folder.Name, folder.DeckId, folder.ShowInSidebar })
                    .SequenceEqual(current.Folders.Select(folder => new { folder.Id, folder.Name, folder.DeckId, folder.ShowInSidebar })) ||
               !next.Decks.SequenceEqual(current.Decks);
    }

    private void RefreshShortcutFolders()
    {
        if (closed || clearingBrowsingData || FindName("VerticalShortcutFolders") is not StackPanel host) return;
        HomeShortcutDocument? document;
        try { document = services.HomeShortcuts.Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            host.Children.Clear(); sidebarFolderRevision = -1;
            var warning = new TextBlock { Text = "Saved folders could not be read. Your file is preserved.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 10) };
            warning.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); host.Children.Add(warning); return;
        }
        if(document is null)return;
        var placement=JsonSerializer.Serialize(new { customization=DraftPreferences.Customization,art=document.Folders.Select(SidebarFolderAppearance) });
        if(document.Revision==sidebarFolderRevision&&placement==sidebarPlacementSignature)return;
        sidebarPlacementSignature=placement;
        sidebarFolderRevision = document.Revision;
        var pinned = document.Folders.Where(folder => FolderInSidebar(folder)).ToArray();
        expandedShortcutFolders.IntersectWith(pinned.Select(folder => folder.Id));
        host.Children.Clear();
        foreach (var folder in pinned)
        {
            var section = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
            var header = new FolderExpansionButton { HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6), ToolTip = folder.Name };
            header.SetResourceReference(StyleProperty, "HistoryRowButton");
            var title = new Grid(); title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); title.ColumnDefinitions.Add(new ColumnDefinition()); title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            var glyph = new WpfPath { Data = Geometry.Parse("M1,4 L7,4 L9,6 L18,6 L18,16 L1,16 Z"), Width = 15, Height = 13, Stretch = Stretch.Uniform, StrokeThickness = 1.3, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(WpfPath.StrokeProperty, "ChromeText");
            if(SavedFolderIcon(folder) is {} icon)title.Children.Add(new Image{Source=icon,Width=16,Height=16,VerticalAlignment=VerticalAlignment.Center});else title.Children.Add(glyph);
            var label = new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); label.SetResourceReference(VisibilityProperty, "VerticalLabelsVisibility"); Grid.SetColumn(label, 1); title.Children.Add(label);
            var indicator = new TextBlock { FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            indicator.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); Grid.SetColumn(indicator, 2); title.Children.Add(indicator); header.Content = title;
            var children = new StackPanel { Margin = new Thickness(8, 0, 4, 0) };
            foreach (var link in document.Links.Where(link => link.FolderId == folder.Id))
            {
                var row = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 6, 8, 6), ToolTip = link.Name + " — " + link.Url };
                row.SetResourceReference(StyleProperty, "HistoryRowButton"); AutomationProperties.SetName(row, "Open " + link.Name);
                var content = new Grid(); content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) }); content.ColumnDefinitions.Add(new ColumnDefinition());
                content.Children.Add(new Image { Source = SavedShortcutIcon(link), Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
                var text = new TextBlock { Text = link.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                text.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); text.SetResourceReference(VisibilityProperty, "VerticalLabelsVisibility"); Grid.SetColumn(text, 1); content.Children.Add(text); row.Content = content;
                row.Click += (_, _) => OpenFolderWebsite(link); children.Children.Add(row);
            }
            if (children.Children.Count == 0)
            {
                var empty = new TextBlock { Text = "No websites yet", Margin = new Thickness(12, 6, 6, 8), FontSize = 11 };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); children.Children.Add(empty);
            }
            var viewport = new Border { Child = children, ClipToBounds = true };
            var expanded = expandedShortcutFolders.Contains(folder.Id);
            void SetExpanded(bool value, bool animate)
            {
                var previousHeight = viewport.ActualHeight; viewport.BeginAnimation(HeightProperty, null);
                if (value) expandedShortcutFolders.Add(folder.Id); else expandedShortcutFolders.Remove(folder.Id);
                indicator.Text = value ? "−" : "+"; header.SetExpanded(value); AutomationProperties.SetName(header, folder.Name); AutomationProperties.SetHelpText(header, value ? "Expanded saved folder" : "Collapsed saved folder");
                children.Measure(new Size(220, double.PositiveInfinity)); var target = value ? children.DesiredSize.Height : 0;
                viewport.Visibility = Visibility.Visible; viewport.Height = target;
                if (animate && MotionEnabled)
                {
                    var animation = new DoubleAnimation(previousHeight, target, TimeSpan.FromMilliseconds(165)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                    animation.Completed += (_, _) => { if (!header.Expanded) viewport.Visibility = Visibility.Collapsed; };
                    viewport.BeginAnimation(HeightProperty, animation);
                }
                else if (!value) viewport.Visibility = Visibility.Collapsed;
            }
            header.CanDrag = () => modsEdit is not null && !modsEditBusy && modsEdit.IsSaving==false;
            header.DropOnHomepage = point => ReturnSidebarFolderToHomepage(folder.Id, point);
            if(modsEdit is not null) header.ToolTip = "Drag " + folder.Name + " onto the homepage, or click to expand";
            header.Toggle = value => SetExpanded(value, true); SetExpanded(expanded, false);
            section.Children.Add(header); section.Children.Add(viewport); host.Children.Add(section);
        }
    }

    private void SetFolderSidebarPlacement(string id, bool pinned)
    {
        if (services.HomeShortcuts.Read()?.Folders.Any(folder=>folder.Id==id)!=true)
            throw new ArgumentException("This folder was removed. Reopen its menu.");
        var current=settings.Current;
        var next=current with { Customization=(current.Customization??new()).WithFolderSidebarPin(id,pinned) };
        settings.ApplyMods(next,settings.AppearanceRevision);
    }
    private void OpenFolderWebsite(HomeShortcut link)
    {
        if (closed || clearingBrowsingData) return;
        // Capturing privacy before AddTab preserves the selected tab's mode
        // even when the Mods save/discard guard replays this action later.
        var privateMode = IsPrivateWindow || activeTab?.IsPrivate == true;
        AddTab(link.Url, isPrivate: privateMode);
    }

    private ImageSource? SavedFolderIcon(HomeShortcutFolder folder)
    {
        var appearance=SidebarFolderAppearance(folder);
        if(appearance.AssetId is not {} id || services.ShortcutMedia.Resolve(id) is not {} asset)return null;
        try { var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=32;image.UriSource=new Uri(ProfilePaths.FilePath("Mods","ShortcutMedia",asset.CoverFile));image.EndInit();image.Freeze();return image; }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException){return null;}
    }

    private ImageSource SavedShortcutIcon(HomeShortcut link)
    {
        // This path only reads stored bytes/cached icons; expansion never
        // navigates a site or starts an icon discovery/network request.
        if (link.IconData is { } data)
        {
            try
            {
                using var stream = new MemoryStream(Convert.FromBase64String(data["data:image/png;base64,".Length..]));
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
            }
            catch (Exception error) when (error is FormatException or IOException or NotSupportedException or ArgumentException) { }
        }
        return SuggestionIcons.BundledWebsiteIcon(link.Url) ?? services.Favicons.GetCached(link.Url);
    }

    private sealed class FolderExpansionButton : Button
    {
        internal bool Expanded { get; private set; }
        internal Func<bool>? CanDrag { get; set; }
        internal Action<Point>? DropOnHomepage { get; set; }
        private Point? folderDragOrigin;
        private bool folderDragging;
        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            folderDragOrigin=CanDrag?.Invoke()==true?e.GetPosition(this):null;
            base.OnPreviewMouseLeftButtonDown(e);
        }
        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            if(folderDragOrigin is { } origin && e.LeftButton==MouseButtonState.Pressed && CanDrag?.Invoke()==true)
            {
                var delta=e.GetPosition(this)-origin;
                if(!folderDragging && (Math.Abs(delta.X)>SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y)>SystemParameters.MinimumVerticalDragDistance))
                { folderDragging=true;CaptureMouse();Cursor=Cursors.SizeAll; }
                if(folderDragging)e.Handled=true;
            }
            base.OnPreviewMouseMove(e);
        }
        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            var dragging=folderDragging;var point=PointToScreen(e.GetPosition(this));
            folderDragOrigin=null;folderDragging=false;Cursor=null;
            if(dragging){e.Handled=true;ReleaseMouseCapture();DropOnHomepage?.Invoke(point);return;}
            base.OnPreviewMouseLeftButtonUp(e);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        { folderDragOrigin=null;folderDragging=false;Cursor=null;base.OnLostMouseCapture(e); }
        internal Action<bool>? Toggle { get; set; }
        protected override void OnClick() { base.OnClick(); Toggle?.Invoke(!Expanded); }
        internal void SetExpanded(bool value)
        {
            var previous = Expanded; Expanded = value;
            if (UIElementAutomationPeer.FromElement(this) is FolderExpansionPeer peer && previous != value)
                peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    previous ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed, value ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new FolderExpansionPeer(this);
    }
    private sealed class FolderExpansionPeer(FolderExpansionButton owner) : ButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public override object? GetPattern(PatternInterface patternInterface) => patternInterface == PatternInterface.ExpandCollapse ? this : base.GetPattern(patternInterface);
        public ExpandCollapseState ExpandCollapseState => owner.Expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public void Expand() => owner.Toggle?.Invoke(true);
        public void Collapse() => owner.Toggle?.Invoke(false);
    }
}
