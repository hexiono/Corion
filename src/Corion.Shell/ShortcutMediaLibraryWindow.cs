using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Corion.Shell;

internal sealed class ShortcutMediaLibraryWindow : NativeBookmarkWindow
{
    private readonly ShortcutMediaStore media;
    private readonly HomeShortcutStore shortcuts;
    private readonly ListBox list;
    private readonly TextBlock status;
    private readonly bool selecting;
    private readonly Dictionary<ListBoxItem, ShortcutAsset> items = [];
    private readonly WrapPanel actions;
    private readonly Button cancelImport;
    private CancellationTokenSource? importCancellation;
    internal ShortcutMediaImport? Selected { get; private set; }

    internal ShortcutMediaLibraryWindow(MainWindow owner, ShortcutMediaStore media, HomeShortcutStore shortcuts, bool select)
        : base(owner, "Shortcut media library")
    {
        this.media = media; this.shortcuts = shortcuts; selecting = select;
        Width = 580; Height = 550; MinWidth = 420; MinHeight = 380;
        var layout = new Grid { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(Label("Local picture and muted animation covers · 64 sets / 128 MB maximum", true));
        list = ThemedList("Imported shortcut covers"); list.Margin = new Thickness(0, 10, 0, 12); Grid.SetRow(list, 1); layout.Children.Add(list);
        var footer = new StackPanel(); status = Label("", true); footer.Children.Add(status);
        actions = new WrapPanel();
        if (select) actions.Children.Add(ActionButton("Use selected cover", (_, _) => Choose()));
        actions.Children.Add(ActionButton("Replace cover uses…", (_, _) => Replace()));
        actions.Children.Add(ActionButton("Remove unused cover", (_, _) => Remove()));
        actions.Children.Add(ActionButton("Refresh", (_, _) => Refresh()));
        actions.Children.Add(ActionButton(select ? "Cancel" : "Done", (_, _) => Close()));
        footer.Children.Add(actions); Grid.SetRow(footer, 2); layout.Children.Add(footer); Content = layout;
        cancelImport = ActionButton("Cancel import", (_, _) => importCancellation?.Cancel()); cancelImport.Visibility = Visibility.Collapsed; footer.Children.Add(cancelImport);
        Closed += (_, _) => importCancellation?.Cancel();
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            list.Items.Clear(); items.Clear();
            var assets = media.List();
            foreach (var asset in assets)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
                var image = new Image { Width = 64, Height = 64, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 14, 0) };
                // Only a bounded still thumbnail is decoded here, never a video.
                var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = Math.Min(96, asset.Width);
                bitmap.UriSource = new Uri(ProfilePaths.FilePath("Mods", "ShortcutMedia", asset.CoverFile)); bitmap.EndInit(); bitmap.Freeze(); image.Source = bitmap;
                row.Children.Add(image);
                var detail = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                detail.Children.Add(Label((asset.Kind == "image" ? "Picture" : $"Animation · {asset.Duration:F2}s") + $" · {asset.Width}×{asset.Height}"));
                detail.Children.Add(Label($"{asset.Bytes / (1024d * 1024):F2} MB · {(shortcuts.UseCount(asset.Id) is var used && used == 1 ? "1 shortcut use" : $"{used} shortcut uses")} · {asset.Id[..12]}", true));
                row.Children.Add(detail);
                var item = new ListBoxItem { Content = row }; items[item] = asset; list.Items.Add(item);
            }
            status.Text = assets.Count == 0 ? "Choose Picture, GIF or Video in a shortcut's appearance editor to import a cover." : $"{assets.Count} {(assets.Count == 1 ? "set" : "sets")} · {assets.Sum(asset => asset.Bytes) / (1024d * 1024):F2} MB. Covers used by shortcuts or open editors cannot be removed.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException or JsonException)
        { status.Text = error.Message; }
    }

    private void Choose()
    {
        if (!selecting || list.SelectedItem is not ListBoxItem item || !items.TryGetValue(item, out var asset)) { status.Text = "Select a cover first."; return; }
        try { Selected = media.Acquire(asset.Id); DialogResult = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { status.Text = error.Message; }
    }
    private void Remove()
    {
        if (list.SelectedItem is not ListBoxItem item || !items.TryGetValue(item, out var asset)) { status.Text = "Select a cover first."; return; }
        try { media.RemoveUnused(asset.Id); Refresh(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { status.Text = error.Message; }
    }

    private async void Replace()
    {
        if (importCancellation is not null || list.SelectedItem is not ListBoxItem item || !items.TryGetValue(item, out var asset)) { status.Text = "Select a cover first."; return; }
        HomeShortcutDocument? baseline;
        try { baseline = shortcuts.Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { status.Text = error.Message; return; }
        var uses = baseline?.Links.Count(link => link.Appearance.AssetId == asset.Id) ?? 0;
        var picker = new OpenFileDialog { Title = $"Replace cover in {uses} shortcut(s)", CheckFileExists = true, Multiselect = false,
            Filter = asset.Kind == "image" ? "Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" : "GIF or video (*.gif;*.mp4;*.webm)|*.gif;*.mp4;*.webm" };
        if (picker.ShowDialog(this) != true) return;
        using var cancellation = new CancellationTokenSource(); importCancellation = cancellation;
        actions.IsEnabled = list.IsEnabled = false; cancelImport.Visibility = Visibility.Visible;
        status.Text = asset.Kind == "image" ? "Importing the replacement picture. Every shortcut using this cover will be updated." :
            "Importing a muted replacement (first 10 seconds, first-frame poster, 256px/24fps). First conversion may download the existing 77 MB converter. Every shortcut using this cover will be updated.";
        var progress = new Progress<string>(message => { if (importCancellation == cancellation && !cancellation.IsCancellationRequested) status.Text = message; });
        ShortcutMediaImport? imported = null;
        try
        {
            imported = await media.ImportAsync(picker.FileName, new ShortcutImportOptions(), progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var replacement = imported.Asset;
            if (baseline is not null && uses > 0)
            {
                shortcuts.Save(baseline with { Links = baseline.Links.Select(link => link.Appearance.AssetId == asset.Id ?
                    link with { Appearance = link.Appearance with { Kind = replacement.Kind, AssetId = replacement.Id } } : link).ToArray() }, baseline.Revision);
            }
            Refresh(); status.Text = uses > 0 ? $"Replaced the cover in {uses} {(uses == 1 ? "shortcut" : "shortcuts")}. The previous set remains available until you remove it while unused." :
                "Replacement imported. Reuse it in a shortcut editor; the old unused set can be removed explicitly.";
        }
        catch (OperationCanceledException) { status.Text = "Replacement canceled. Existing shortcuts keep their covers."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException or System.ComponentModel.Win32Exception)
        { status.Text = error.Message; }
        finally { imported?.Lease.Dispose(); importCancellation = null; actions.IsEnabled = list.IsEnabled = true; cancelImport.Visibility = Visibility.Collapsed; }
    }
}
