using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using CefSharp;
using CefSharp.Wpf.HwndHost;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private static readonly JsonSerializerOptions ModsJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 16 };
    private ModsEditSession<BrowserPreferences>? modsEdit;
    private BrowserTab? modsEditTab;
    private string? modsEditDocument;
    private string? modsEditToken;
    private CancellationTokenSource? modsEditLifetime;
    private readonly List<IDisposable> modsEditLeases = [];
    private bool modsEditBusy, modsExitPending, modsExitBypass, modsSoundPreview, modsPrivateSoundPreview;
    private long modsClientRevision;
    private ChromiumWebBrowser? modsGuardBrowser;
    private bool FolderInSidebar(HomeShortcutFolder folder) =>
        (DraftPreferences.Customization ?? new()).FolderInSidebar(folder.Id, folder.ShowInSidebar);
    partial void OnMusicWidgetLayoutChanged(MediaWidgetLayout layout)
    {
        if (modsEdit is null || modsEditBusy || modsEdit.IsSaving || modsEditTab is not { } tab || modsEditDocument is not { } documentId) return;
        ExecuteDashboardScript(tab, "window.corionModsEditor?.receiveWidgetLayout(" + JsonSerializer.Serialize(new {
            token=modsEditToken, documentId, layout }, ModsJson) + ");", documentId);
    }
    private object MusicWidgetMinimum()
    {
        var owner=MediaWindowGeometry.ClientBounds(this);var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return new { width=260*dpi.DpiScaleX/Math.Max(1,owner.Width),height=260*dpi.DpiScaleY/Math.Max(1,owner.Height) };
    }
    private object MusicWidgetViewport()
    {
        if (modsEditTab?.Browser is not { IsLoaded:true, ActualWidth: > 0, ActualHeight: > 0 } browser)
            return new { x=0d,y=0d,width=1d,height=1d };
        var owner=MediaWindowGeometry.ClientBounds(this);
        var top=browser.PointToScreen(new Point(0,0));
        var bottom=browser.PointToScreen(new Point(browser.ActualWidth,browser.ActualHeight));
        return owner.Width > 0 && owner.Height > 0
            ? new { x=(top.X-owner.X)/owner.Width,y=(top.Y-owner.Y)/owner.Height,width=(bottom.X-top.X)/owner.Width,height=(bottom.Y-top.Y)/owner.Height }
            : new { x=0d,y=0d,width=1d,height=1d };
    }
    private void ReturnSidebarFolderToHomepage(string folderId, Point screenPoint)
    {
        if (modsEditTab is not { } tab || modsEditToken is not { } token || modsEditDocument is not { } documentId ||
            !ValidModsEditor(tab,tab.Browser,documentId,token) || modsEditBusy || modsEdit!.IsSaving || activeTab!=tab) return;
        var browser=tab.Browser;var point=browser.PointFromScreen(screenPoint);
        if(point.X<0||point.Y<0||point.X>browser.ActualWidth||point.Y>browser.ActualHeight)return;
        var value=JsonSerializer.Serialize(new { id=folderId,token,documentId,x=point.X/browser.ActualWidth,y=point.Y/browser.ActualHeight },ModsJson);
        ExecuteDashboardScript(tab,"window.corionModsEditor?.returnFolder("+value+");",documentId);
    }
    private ShortcutAppearance SidebarFolderAppearance(HomeShortcutFolder folder)
    {
        var visual = DraftPreferences.Customization?.Shortcuts.FirstOrDefault(item => item.Id == folder.Id);
        var appearance = visual is null || visual.Kind == "inherit" ? folder.Appearance :
            new ShortcutAppearance { Kind = visual.Kind, AssetId = visual.AssetId };
        return visual is null ? appearance : appearance with {
            FocalX = visual.FocalX ?? appearance.FocalX, FocalY = visual.FocalY ?? appearance.FocalY,
            Zoom = visual.Zoom ?? appearance.Zoom
        };
    }
    private BrowserPreferences DraftPreferences => modsEdit?.Draft ?? settings.Current;

    private void InitializeModsEditorGeometry()
    {
        void Refresh(object? sender, EventArgs args)
        { if(modsEdit is not null && !closed)PublishModsEditor(); }
        SizeChanged += Refresh;
        VerticalSidebar.SizeChanged += Refresh;
    }
    private void OpenLiveModsEditor()
    {
        if (closed || clearingBrowsingData) return;
        if(IsPrivateWindow){CorionMessageBox.Show(this,"Open Corion Mods in a normal window to edit your profile's canvas and private soundtrack.","Corion Mods");return;}
        if (modsEditTab is not null) { modsExitBypass = true; try { SelectTab(modsEditTab); } finally { modsExitBypass = false; } return; }
        CloseAllPopups();
        var tab = tabs.FirstOrDefault(t => !t.IsPrivate && !t.IsBurning && IsNormalStartPage(t.Address));
        if (tab is null) tab = AddTab(startAddress);
        if (tab is null) return;
        SelectTab(tab);
        modsEditTab = tab; modsEditToken = Guid.NewGuid().ToString("N"); modsEditLifetime = new();
        PublishModsEditor();
    }

    private BrowserPreferences ModsBaseline(HomeShortcutDocument shortcuts)
    {
        var current=settings.Current;
        return current with { Appearance=AppearanceOptions.From(current),
            Customization=(current.Customization ?? new() { DefaultShape=AppearanceOptions.From(current).TileShape })
                .ForExistingShortcuts(shortcuts.Links.Select(l=>l.Id).Concat(shortcuts.Folders.Select(folder=>folder.Id))) };
    }

    private void PublishModsEditor(string? message = null, bool replaceDraft = false)
    {
        var tab = modsEditTab;
        if (closed || tab is null || tab.Browser is not TabWebBrowser { Presentation.IsWaiting: false } view ||
            view.Presentation.DocumentId is not { } documentId || !IsNormalStartPage(tab.Browser.Address)) return;
        var shortcuts = services.HomeShortcuts.Read();
        if (shortcuts is null) return; // Wait for the normal legacy migration/read.
        if (modsEdit is null)
        {
            modsEdit = new(ModsBaseline(shortcuts), settings.AppearanceRevision, shortcuts.Revision);
            modsClientRevision=0;
        }
        modsEditDocument = documentId;
        Volatile.Write(ref modsGuardBrowser, tab.Browser);
        var assets = new List<object>();
        foreach (var id in (modsEdit.Draft.Customization?.Shortcuts ?? []).Select(s => s.AssetId).OfType<string>().Distinct())
            if (services.ShortcutMedia.Resolve(id) is { } asset) assets.Add(services.ShortcutMedia.Describe(asset));
        var icons = (modsEdit.Draft.Customization?.ToolbarIcons ?? []).Select(i => new { i.Slot,
            url = ToolbarIconStore.Resolve(i.Asset)?.AbsoluteUri }).ToArray();
        var skin = modsEdit.Draft.Customization?.TabSkin ?? new();
        var presets = ReadModsPresets(out var presetsError);
        var payload = JsonSerializer.Serialize(new { token = modsEditToken, documentId, preferences = modsEdit.Draft,
            shortcuts, assets, icons, presets, presetsError,
            sidebarOpen = VerticalSidebar.Visibility == Visibility.Visible && VerticalSidebar.ActualWidth > 32,
            musicWidgetViewport=MusicWidgetViewport(),
            musicWidgetMinimum=MusicWidgetMinimum(),
            sidebarWidth = VerticalSidebar.ActualWidth, tabPoster = TabSkinStore.ResolveImage(skin.Image)?.AbsoluteUri,
            tabVideo = TabSkinStore.ResolveVideo(skin.Video)?.AbsoluteUri,
            clockFace = ModsMediaStore.Resolve(modsEdit.Draft.Customization?.Clock.FaceAsset ?? "")?.AbsoluteUri,
            wordmarkPicture = ModsMediaStore.Resolve(modsEdit.Draft.Customization?.WordmarkPicture ?? "")?.AbsoluteUri,
            wallpaper = ModsMediaStore.Resolve(modsEdit.Draft.ModBackground)?.AbsoluteUri,
            logo = ToolbarIconStore.Resolve(modsEdit.Draft.Customization?.ToolbarIcons.FirstOrDefault(i => i.Slot == "logo")?.Asset ?? "")?.AbsoluteUri,
            busy = modsEditBusy, saving=modsEdit.IsSaving, clientRevision=modsClientRevision, replaceDraft,
            dirty = modsEdit.IsDirty, samplePlaying=modsSoundPreview, message }, ModsJson);
        ExecuteDashboardScript(tab, "window.corionModsEditor?.receive(" + payload + ");", documentId);
    }
    private void PublishSavedModsVisuals(BrowserTab tab)
    {
        if(!IsNormalStartPage(tab.Address)||tab.IsPrivate)return;
        var preferences=AppearancePreferences;
        var customization=(preferences.Customization??new()).ForExistingShortcuts(services.HomeShortcuts.Read() is { } document ? document.Links.Select(link=>link.Id).Concat(document.Folders.Select(folder=>folder.Id)) : []);
        var assets=customization.Shortcuts.Select(s=>s.AssetId).OfType<string>().Distinct()
            .Select(id=>services.ShortcutMedia.Resolve(id)).OfType<ShortcutAsset>().Select(services.ShortcutMedia.Describe).ToArray();
        var logo=customization.ToolbarIcons.FirstOrDefault(i=>i.Slot=="logo");
        var payload=JsonSerializer.Serialize(new {configuration=preferences.Customization is null?null:customization,assets,tileSize=AppearanceOptions.From(preferences).TileSize,
            clockFace=ModsMediaStore.Resolve(customization.Clock.FaceAsset)?.AbsoluteUri,
            wordmarkPicture=ModsMediaStore.Resolve(customization.WordmarkPicture)?.AbsoluteUri,
            logo=logo is null?null:ToolbarIconStore.Resolve(logo.Asset)?.AbsoluteUri},ModsJson);
        ExecuteDashboardScript(tab,"window.corionModsEditor?.applySaved("+payload+");");
    }

    private void ReceiveModsEditMessage(BrowserTab tab, ChromiumWebBrowser browser, IDictionary<string, object> message)
    {
        if (!message.TryGetValue("documentId", out var documentValue) || documentValue is not string documentId ||
            !message.TryGetValue("token", out var tokenValue) || tokenValue is not string token ||
            !message.TryGetValue("action", out var actionValue) || actionValue is not string action ||
            action.Length > 40) return;
        var json = message.TryGetValue("json", out var value) && value is string text && text.Length <= 256*1024 ? text : "{}";
        QueueUi(async () =>
        {
            if (!ValidModsEditor(tab, browser, documentId, token)) return;
            try
            {
                if (modsEdit!.IsSaving) { PublishModsEditor("Saving changes. Wait for Save to finish before editing or leaving."); return; }
                if (action == "cancel") { EndModsEditor(); return; }
                if (modsEditBusy) return;
                if (action == "save") { ApplyModsDraft(json); await SaveModsEditorAsync(); return; }
                if (action == "reload")
                {
                    settings.Reload();
                    modsEdit.TryRetire();
                    var shortcuts=services.HomeShortcuts.Read()!;
                    modsEdit = new(ModsBaseline(shortcuts), settings.AppearanceRevision, shortcuts.Revision);
                    modsClientRevision=0;
                    RefreshModsPreview(); PublishModsEditor("Saved design reloaded.",replaceDraft:true); return;
                }
                if (action == "update")
                {
                    if(!message.TryGetValue("clientRevision",out var revisionValue))return;
                    var revision=Convert.ToInt64(revisionValue,System.Globalization.CultureInfo.InvariantCulture);
                    if(revision is < 0 or > 1_000_000_000 || revision<modsClientRevision)return;
                    ApplyModsDraft(json,revision); return;
                }
                if (action.StartsWith("preset.", StringComparison.Ordinal))
                {
                    if (action is "preset.save" or "preset.export" &&
                        (!message.TryGetValue("clientRevision", out var presetRevision) ||
                         Convert.ToInt64(presetRevision, System.Globalization.CultureInfo.InvariantCulture) != modsClientRevision))
                        throw new InvalidOperationException("The current design was not accepted. Correct its invalid values before saving or exporting a preset.");
                    await ManageModsPresetAsync(action, json); return;
                }
                if (action == "sidebar.reset")
                {
                    ResetVerticalSidebar();
                    PublishModsEditor("Sidebar tabs returned to the top row. Websites remain open; this workspace action applies immediately."); return;
                }
                if(action=="cleanup")
                {
                    if(application.BrowserWindows.Any(w=>w.modsEditBusy))throw new InvalidOperationException("Wait for other imports or saves to finish.");
                    var configurations=application.BrowserWindows.Select(w=>w.modsEdit?.Draft.Customization).OfType<ModsCustomizationOptions>()
                        .Append(settings.Current.Customization??new()).ToArray();
                    var icons=configurations.SelectMany(c=>c.ToolbarIcons.Select(i=>i.Asset)).ToHashSet(StringComparer.Ordinal);
                    var skins=configurations.SelectMany(c=>new[]{c.TabSkin.Image,c.TabSkin.Video}).ToHashSet(StringComparer.Ordinal);
                    var removed=ToolbarIconStore.RemoveUnused(ToolbarIconStore.DirectoryPath,icons)+ToolbarIconStore.RemoveUnused(TabSkinStore.DirectoryPath,skins);
                    PublishModsEditor(removed+" unused artwork files removed. Original source files were not changed.");return;
                }
                if (action == "sound")
                {
                    using var input = JsonDocument.Parse(json);
                    var usePrivate = input.RootElement.TryGetProperty("private", out var privateValue) && privateValue.ValueKind == JsonValueKind.True;
                    modsSoundPreview = modsSoundPreview&&modsPrivateSoundPreview!=usePrivate || !modsSoundPreview;
                    modsPrivateSoundPreview=usePrivate; ambientCompleted=false;
                    RefreshModsVisibility(); PublishModsEditor(); return;
                }
                if(action=="clock.export")
                {
                    var picker=new SaveFileDialog{Title="Export clock design",Filter="Corion clock design|*.json",FileName="Corion-clock.json",DefaultExt=".json",AddExtension=true};
                    if(picker.ShowDialog(this)==true) File.WriteAllText(picker.FileName,ClockDesignStore.Export(modsEdit.Draft.Customization?.Clock??new()));
                    return;
                }
                if (action == "import") await ImportModsEditorMediaAsync(json);
            }
            catch (Exception error) { if (modsEdit is not null) PublishModsEditor(error.Message); }
        });
    }

    private bool ValidModsEditor(BrowserTab tab, ChromiumWebBrowser browser, string documentId, string token) =>
        !closed && !clearingBrowsingData && !tab.IsPrivate && tab == modsEditTab && modsEdit is not null &&
        modsEditToken == token && modsEditDocument == documentId && IsCurrentBrowser(tab, browser) &&
        browser is TabWebBrowser { Presentation.DocumentId: var current } && current == documentId &&
        IsNormalStartPage(browser.Address);

    private void ApplyModsDraft(string json, long? clientRevision = null)
    {
        if (modsEdit is null) return;
        var candidate = JsonSerializer.Deserialize<BrowserPreferences>(json, ModsJson) ?? throw new ArgumentException("The draft is empty.");
        SettingsStore.Validate(candidate);
        if (candidate.Appearance is null || candidate.Customization is null) throw new ArgumentException("The draft is missing its appearance.");
        // Only the trusted editor's visual/audio properties enter previews or commit.
        var next = modsEdit.Draft with { Appearance = candidate.Appearance, Customization = candidate.Customization,
            ModBackground = candidate.ModBackground, ModAmbientTrack = candidate.ModAmbientTrack, ModAudioEnabled = candidate.ModAudioEnabled,
            ModAudioMuted = candidate.ModAudioMuted, ModAudioLoop=candidate.ModAudioLoop, ModAudioVolume = candidate.ModAudioVolume, ModAudioScope = candidate.ModAudioScope,
            ModAudioHosts = candidate.ModAudioHosts, PrivateAmbientTrack = candidate.PrivateAmbientTrack,
            PrivateAudioEnabled = candidate.PrivateAudioEnabled, PrivateAudioMuted = candidate.PrivateAudioMuted, PrivateAudioLoop=candidate.PrivateAudioLoop,
            PrivateAudioVolume = candidate.PrivateAudioVolume, MusicWidgetEnabled = candidate.MusicWidgetEnabled, UiAccentColor = candidate.UiAccentColor };
        next = candidate.Appearance.Apply(next);
        modsEdit.Update(next);
        if(clientRevision is { } revision)modsClientRevision=revision;
        RefreshModsPreview();
        // Reply only with status; a pointer drag must never be restarted by a snapshot.
        if (modsEditTab is { } tab && modsEditDocument is { } id)
            ExecuteDashboardScript(tab, "window.corionModsEditor?.status(" + JsonSerializer.Serialize(new { dirty = modsEdit.IsDirty }) + ");", id);
    }

    private void RefreshModsPreview()
    {
        if(closed)return;
        ApplyAppearancePreferences(); ApplyShellPresentation(); ApplyModsPreferences(); ApplyModsVisuals(); ApplyMusicWidgetPreferences(); RefreshShortcutFolders();
        foreach (var tab in tabs.Where(t => IsNormalStartPage(t.Address))) ApplyDashboardAppearance(tab, preview: modsEdit is not null);
    }

    private async Task<bool> SaveModsEditorAsync()
    {
        var edit = modsEdit;
        if (edit is null) return true;
        if (modsEditBusy) { PublishModsEditor("Wait for the current import to finish, or Cancel."); return false; }
        if(!edit.TryBeginSave())return false;
        modsEditBusy = true; PublishModsEditor();
        try
        {
            await Task.Run(() => edit.Commit(settings.AppearanceRevision, services.HomeShortcuts.Read()?.Revision ?? 0, draft =>
            {
                lock (services.HomeShortcuts.Gate)
                {
                    if (services.HomeShortcuts.Read()?.Revision != edit.ShortcutRevision)
                        throw new InvalidOperationException("Shortcuts changed in another window. Reload the saved design.");
                    RequireModsAssets(draft);
                    settings.ApplyMods(draft, edit.SettingsRevision);
                }
            }));
            if (modsEdit != edit) return false;
            edit.FinishSaving();
            EndModsEditor(); return true;
        }
        catch (Exception error) { PublishModsEditor(error.Message); return false; }
        finally { edit.FinishSaving(); modsEditBusy = false; if (modsEdit is not null) PublishModsEditor(); }
    }

    private void RequireModsAssets(BrowserPreferences draft)
    {
        foreach (var name in new[]{draft.ModBackground, draft.ModAmbientTrack, draft.PrivateAmbientTrack,draft.Customization?.Clock.FaceAsset??"",draft.Customization?.WordmarkPicture??""})
            if (name.Length > 0 && ModsMediaStore.Resolve(name) is null) throw new IOException("Selected wallpaper or music is missing. Relink it or reset it.");
        foreach (var icon in draft.Customization?.ToolbarIcons ?? [])
            if (!ModsCustomizationOptions.BuiltinIcon(icon.Asset)&&ToolbarIconStore.Resolve(icon.Asset) is null) throw new IOException("Selected icon artwork is missing.");
        foreach (var shortcut in draft.Customization?.Shortcuts ?? [])
        {
            var shortcuts = services.HomeShortcuts.Read()!;
            if (!shortcuts.Links.Any(l => l.Id == shortcut.Id) && !shortcuts.Folders.Any(folder => folder.Id == shortcut.Id)) throw new IOException("A customized shortcut or folder no longer exists. Reload the saved design.");
            if (shortcut.AssetId is { } asset && services.ShortcutMedia.Resolve(asset)?.Kind != shortcut.Kind)
                throw new IOException("Selected shortcut artwork is missing or damaged.");
        }
        var existingItems = services.HomeShortcuts.Read()!;
        foreach (var id in (draft.Customization?.SidebarFolderIds ?? []).Concat(draft.Customization?.HomepageFolderIds ?? []))
            if (!existingItems.Folders.Any(folder => folder.Id == id))
                throw new IOException("A sidebar folder no longer exists. Reload the saved design.");
        foreach (var size in draft.Customization?.Sizes ?? [])
            if (size.Id is not ("clock" or "logo") && !ModsCustomizationOptions.ElementIds.Contains(size.Id,StringComparer.Ordinal) && !existingItems.Links.Any(link=>link.Id==size.Id) && !existingItems.Folders.Any(folder=>folder.Id==size.Id))
                throw new IOException("A resized shortcut or folder no longer exists. Reload the saved design.");
        var skin = draft.Customization?.TabSkin ?? new();
        if (skin.Image.Length > 0 && TabSkinStore.ResolveImage(skin.Image) is null ||
            skin.Video.Length > 0 && TabSkinStore.ResolveVideo(skin.Video) is null) throw new IOException("Selected tab artwork is missing.");
    }

    private bool EndModsEditor()
    {
        if(modsEdit is { } edit && !edit.TryRetire()) { PublishModsEditor("Saving changes. Wait for Save to finish before leaving."); return false; }
        var tab = modsEditTab; var documentId = modsEditDocument;
        modsEditLifetime?.Cancel(); modsEditLifetime?.Dispose(); modsEditLifetime = null;
        modsEdit = null; modsEditTab = null; modsEditDocument = modsEditToken = null;
        modsEditBusy=false;
        Volatile.Write(ref modsGuardBrowser, null);
        modsSoundPreview = modsPrivateSoundPreview = false;
        foreach (var lease in modsEditLeases) lease.Dispose(); modsEditLeases.Clear();
        if (tab is not null) ExecuteDashboardScript(tab, "window.corionModsEditor?.close();", documentId);
        RefreshModsPreview();
        return true;
    }

    // Return false now and replay the requested action only after the draft
    // has been synchronized and the user has chosen Save or Discard.
    private bool GuardModsIntent(Action continuation, Action? abandoned = null)
    {
        if (modsExitBypass || modsEditTab is null) return true;
        if(modsEdit?.IsSaving==true) { PublishModsEditor("Saving changes. Wait for Save to finish before leaving."); abandoned?.Invoke(); return false; }
        if (modsExitPending) { abandoned?.Invoke(); return false; }
        modsExitPending = true;
        _ = ResolveModsExitAsync(continuation, abandoned); return false;
    }
    private async Task ResolveModsExitAsync(Action continuation, Action? abandoned = null)
    {
        var continued = false;
        string? invalid = null;
        try
        {
            if (modsEdit is not null && modsEditTab is { } tab && tab.Browser.CorionCanRunScripts())
            {
                var snapshot = await tab.Browser.CorionEvaluateAsync("window.corionModsEditor?.snapshot()").WaitObservedAsync(TimeSpan.FromSeconds(2));
                if(modsEdit?.IsSaving==true) { PublishModsEditor("Saving changes. Wait for Save to finish before leaving."); return; }
                // An invalid value (such as a bad host name) must not trap the user: it still counts as an unsaved change,
                // so the Save / Discard question below lets them keep editing or throw the change away.
                if (snapshot.Success && snapshot.Result is string json)
                    try { ApplyModsDraft(json); }
                    catch (Exception error) when (error is ArgumentException or JsonException) { invalid = error.Message; }
            }
            if (modsEdit is not null && (invalid is not null || modsEdit.IsDirty || modsEditBusy))
            {
                var choice = ShowModsExitDialog();
                if (choice == "stay") return;
                if (choice == "save" && invalid is not null) { PublishModsEditor(invalid); return; }
                if (choice == "save" && !await SaveModsEditorAsync()) return;
                if (choice == "discard" && !EndModsEditor()) return;
            }
            else if(!EndModsEditor())return;
            modsExitBypass = true; try { continued = true; continuation(); } finally { modsExitBypass = false; }
        }
        catch (Exception error) { PublishModsEditor("Unable to leave safely: " + error.Message); }
        finally { modsExitPending = false; if (!continued) abandoned?.Invoke(); }
    }
    private string ShowModsExitDialog()
    {
        var dialog = new ModsExitDialog(this); dialog.ShowDialog(); return dialog.Result;
    }

    // Installer style like every other question; Escape and the X keep editing.
    private sealed class ModsExitDialog : CorionStyledWindow
    {
        internal string Result { get; private set; } = "stay";

        internal ModsExitDialog(Window owner) : base(owner, "Save Corion Mods changes?", 540, 260)
        {
            SizeToContent = SizeToContent.Height;
            SetVeil(1);
            var layout = new StackPanel { Margin = new Thickness(40, 4, 36, 28) };
            layout.Children.Add(Heading("Save Corion Mods changes?", 22));
            var body = Body("You have unsaved customization changes.", Muted, 13.5); body.Margin = new Thickness(0, 12, 0, 0);
            layout.Children.Add(body);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
            var keep = Secondary("Keep editing", () => Finish("stay"));
            var discard = Secondary("Discard changes", () => Finish("discard"));
            var save = Primary("Save changes", () => Finish("save"));
            save.IsDefault = true;
            discard.Margin = save.Margin = new Thickness(10, 0, 0, 0);
            actions.Children.Add(keep); actions.Children.Add(discard); actions.Children.Add(save);
            layout.Children.Add(actions);
            Show(layout);
            NativeToolAccessibility.Attach(this, layout);
            Loaded += (_, _) => save.Focus();
        }

        private void Finish(string choice) { Result = choice; Close(); }
    }

    private bool CancelModsNavigation(ChromiumWebBrowser browser, string address)
    {
        if (!ReferenceEquals(Volatile.Read(ref modsGuardBrowser), browser) || IsNormalStartPage(address)) return false;
        QueueUi(() => { if (modsEditTab is { } tab) GuardModsIntent(() => Navigate(tab,address)); });
        return true;
    }

    private async Task ImportModsEditorMediaAsync(string json)
    {
        if (modsEdit is null || modsEditLifetime is null) return;
        using var input = JsonDocument.Parse(json);
        var root = input.RootElement;
        var target = root.GetProperty("target").GetString() ?? "";
        var ids = root.TryGetProperty("ids",out var values) ? values.EnumerateArray().Select(v=>v.GetString()??"").ToArray() : [];
        if (ids.Length > 40 || ids.Any(id=>!ModsCustomizationOptions.Id(id))) throw new ArgumentException("Invalid selection.");
        var slot = root.TryGetProperty("slot",out var slotValue) ? slotValue.GetString() ?? "" : "";
        if (target == "toolbar" && !ModsCustomizationOptions.Slots.Contains(slot)) throw new ArgumentException("Unknown toolbar control.");
        var filter = target is "audio" or "privateAudio" ? "MP3 music|*.mp3" :
            target == "clockDesign" ? "Corion clock design|*.json" : target == "clockFace" ? "Clock picture or GIF|*.png;*.jpg;*.jpeg;*.gif" :
            target == "wordmarkPicture" ? "Picture or GIF|*.png;*.jpg;*.jpeg;*.gif" :
            target == "wallpaper" ? "Wallpaper|*.png;*.jpg;*.jpeg;*.gif;*.mp4;*.webm" :
            target == "shortcutVideo" ? "GIF or video|*.gif;*.mp4;*.webm" : target == "tabVideo" ? "Short MP4|*.mp4" : "PNG or JPG|*.png;*.jpg;*.jpeg";
        if (target is not ("audio" or "privateAudio" or "wallpaper" or "shortcutImage" or "shortcutVideo" or "toolbar" or "tabImage" or "tabVideo" or "clockFace" or "clockDesign" or "wordmarkPicture"))
            throw new ArgumentException("Unsupported import.");
        var picker = new OpenFileDialog { Title = "Corion Mods — choose local artwork or music", Filter = filter, Multiselect = false, CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        var edit = modsEdit; var cancellation = modsEditLifetime.Token;
        modsEditBusy = true; PublishModsEditor("Importing local media…");
        var progress = new Progress<string>(message => { if (modsEdit == edit) PublishModsEditor(message); });
        try
        {
            var draft = edit.Draft; var customization = draft.Customization ?? new();
            if(target=="clockDesign")
            {
                var clock=await Task.Run(()=>ClockDesignStore.Read(picker.FileName),cancellation);
                draft=draft with {Customization=customization with {Clock=clock}};
            }
            else if(target=="clockFace")
            {
                var asset=await Task.Run(()=>ClockFaceStore.Import(picker.FileName,cancellation),cancellation);
                draft=draft with {Customization=customization with {Clock=customization.Clock with {FaceAsset=asset,Style=customization.Clock.Style=="digital"?"watch":customization.Clock.Style}}};
            }
            else if(target=="wordmarkPicture")
            {
                var asset=await Task.Run(()=>WordmarkPictureStore.Import(picker.FileName,cancellation),cancellation);
                draft=draft with {Customization=customization with {WordmarkPicture=asset}};
            }
            else if (target is "audio" or "privateAudio" or "wallpaper")
            {
                var asset = target=="wallpaper" && Path.GetExtension(picker.FileName).Equals(".mp4",StringComparison.OrdinalIgnoreCase)
                    ? await ModsVideoConverter.ImportMp4Async(picker.FileName, progress, cancellation)
                    : await Task.Run(()=>ModsMediaStore.Import(picker.FileName,target!="wallpaper",cancellation),cancellation);
                draft = target=="audio" ? draft with { ModAmbientTrack=asset } : target=="privateAudio" ? draft with {PrivateAmbientTrack=asset} :
                    draft with {ModBackground=asset,Appearance=AppearanceOptions.From(draft) with {BackgroundAsset=asset}};
            }
            else if (target is "shortcutImage" or "shortcutVideo")
            {
                var existing=services.HomeShortcuts.Read()!;
                if(ids.Length==0 || ids.Any(id=>!existing.Links.Any(link=>link.Id==id)&&!existing.Folders.Any(folder=>folder.Id==id))) throw new ArgumentException("Select existing shortcuts or folders first.");
                var imported = await services.ShortcutMedia.ImportAsync(picker.FileName,new(),progress,cancellation);
                if (modsEdit != edit) { imported.Lease.Dispose(); return; }
                modsEditLeases.Add(imported.Lease);
                customization = customization with { Shortcuts=customization.Shortcuts.Where(s=>!ids.Contains(s.Id)).Concat(ids.Select(id=>new ShortcutVisual(id,
                    customization.Shortcuts.FirstOrDefault(s=>s.Id==id)?.Shape ?? "",imported.Asset.Kind,imported.Asset.Id))).ToArray() };
                draft=draft with {Customization=customization};
            }
            else if (target=="toolbar")
            {
                var asset=await Task.Run(()=>ToolbarIconStore.Import(picker.FileName),cancellation);
                draft=draft with {Customization=customization with {ToolbarIcons=customization.ToolbarIcons.Where(i=>i.Slot!=slot).Append(new(slot,asset)).ToArray()}};
            }
            else if (target=="tabImage")
            {
                var asset=await Task.Run(()=>TabSkinStore.ImportImage(picker.FileName),cancellation);
                draft=draft with {Customization=customization with {TabSkin=new(asset)}};
            }
            else if(target=="tabVideo")
            {
                var asset=await TabSkinStore.ImportVideoAsync(picker.FileName,progress,cancellation);
                draft=draft with {Customization=customization with {TabSkin=asset}};
            }
            if (modsEdit != edit || cancellation.IsCancellationRequested) return;
            SettingsStore.Validate(draft); edit.Update(draft); RefreshModsPreview(); PublishModsEditor("Preview ready. Save to keep it.");
        }
        finally { if(modsEdit==edit){modsEditBusy=false;PublishModsEditor();} }
    }
}
