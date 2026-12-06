using System.Text.RegularExpressions;

namespace Corion.Shell;

public sealed record CanvasPlacement(string Id, double X, double Y);
public sealed record CanvasSize(string Id, double Width, double Height, bool AspectLocked = true, double? FontSize = null);
public sealed record ShortcutVisual(string Id, string Shape = "", string Kind = "inherit", string? AssetId = null,
    double? FocalX = null, double? FocalY = null, double? Zoom = null);
public sealed record ToolbarIconAssignment(string Slot, string Asset);
public sealed record TabSkinOptions(string Image = "", string Video = "", double Dim = .65);
public sealed record ClockCustomizationOptions
{
    public string Style { get; init; } = "digital";
    public string FaceAsset { get; init; } = "";
    public double Size { get; init; } = 200;
    public bool ShowNumbers { get; init; } = true;
    public bool ShowSeconds { get; init; } = true;
    public bool SmoothHands { get; init; } = true;
    public string FaceColor { get; init; } = "#181818";
    public string HandColor { get; init; } = "#F5F5F5";
    public string AccentColor { get; init; } = "#A77348";
    public double FaceOpacity { get; init; } = 1;
    internal static bool Color(string? value) => value is not null && Regex.IsMatch(value,"^#[0-9a-fA-F]{6}$",RegexOptions.CultureInvariant);
    internal static void Validate(ClockCustomizationOptions o)
    {
        if(o is null || o.Style is not ("digital" or "watch" or "wall") || !ModsCustomizationOptions.Asset(o.FaceAsset,"png","jpg","jpeg","gif") ||
            !double.IsFinite(o.Size) || o.Size is <96 or >360 || !double.IsFinite(o.FaceOpacity) || o.FaceOpacity is <0 or >1 ||
            !Color(o.FaceColor) || !Color(o.HandColor) || !Color(o.AccentColor)) throw new ArgumentException("Choose a supported clock style, local face and readable colors.");
    }
}
public sealed record ChromeCustomizationOptions
{
    public string Font { get; init; } = "modern";
    public string Background { get; init; } = "";
    public string Input { get; init; } = "";
    public string Text { get; init; } = "";
    public double ButtonRadius { get; init; } = 8;
    public double AddressRadius { get; init; } = 16;
    // 4.30 Everything Customizable: the last locked parts of the browser frame.
    public string Hover { get; init; } = "";
    public string Menu { get; init; } = "";
    public string Divider { get; init; } = "";
    public string SelectedTab { get; init; } = "";
    public string Density { get; init; } = "normal";
    public double IconSize { get; init; } = 16;
    public double TextSize { get; init; } = 12;
}
public sealed record CanvasElementStyle(string Id, string Color = "#F5F5F5", double FontSize = 16,
    double Opacity = 1, string Font = "inherit", string Background = "#181818", double BackgroundOpacity = 0,
    double Radius = 12, bool Hidden = false);
public sealed record ModsCustomizationOptions
{
    public int SchemaVersion { get; init; } = 1;
    public ClockCustomizationOptions Clock { get; init; } = new();
    public ChromeCustomizationOptions Chrome { get; init; } = new();
    public CanvasElementStyle[] Elements { get; init; } = [];
    // Picture inside the CORION letters; empty = the built-in Bhimbetka horse.
    public string WordmarkPicture { get; init; } = "";
    internal static readonly string[] ElementIds = ["wordmark","date","search","stats","notice","credit","decks"];
    internal static bool BuiltinPlacement(string id) => id is "clock" or "hero" or "logo" or "add" || ElementIds.Contains(id,StringComparer.Ordinal);
    public CanvasPlacement[] Positions { get; init; } = [];
    public CanvasSize[] Sizes { get; init; } = [];
    public string[] SidebarFolderIds { get; init; } = [];
    public string[] HomepageFolderIds { get; init; } = [];
    public bool FramelessShortcuts { get; init; }
    public bool SolidSearchBar { get; init; }
    public bool ShowVersionInToolbar { get; init; }
    public bool MusicWidgetAspectLocked { get; init; } = true;
    public MediaWidgetLayout? MusicWidgetLayout { get; init; }
    public bool FolderInSidebar(string id, bool legacyPin = false) =>
        !HomepageFolderIds.Contains(id, StringComparer.Ordinal) &&
        (legacyPin || SidebarFolderIds.Contains(id, StringComparer.Ordinal));
    public ShortcutVisual[] Shortcuts { get; init; } = [];
    public ToolbarIconAssignment[] ToolbarIcons { get; init; } = [];
    public string DefaultShape { get; init; } = "soft";
    public bool GridSnap { get; init; } = true;
    // Read legacy designs without writing a second, contradictory visibility preference.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool MusicWidgetHidden { get; init; }
    public TabSkinOptions TabSkin { get; init; } = new();
    public ModsCustomizationOptions WithFolderSidebarPin(string id, bool pinned)
    {
        if (!Id(id)) throw new ArgumentException("The folder identity is invalid.");
        return this with {
            SidebarFolderIds = SidebarFolderIds.Where(value => value != id).Concat(pinned ? [id] : Array.Empty<string>()).ToArray(),
            HomepageFolderIds = HomepageFolderIds.Where(value => value != id).Concat(pinned ? Array.Empty<string>() : [id]).ToArray()
        };
    }
    internal static readonly string[] Shapes = ["soft", "circle", "square", "rectangle", "hexagon", "star"];
    internal static readonly string[] Slots = ["back", "forward", "reload", "split", "vertical", "favourites",
        "zoom", "shield", "profile", "mods", "player", "music", "logins", "dock", "extensions", "downloads", "settings", "menu", "reader", "logo", "reminders", "calculator", "hunting"];
    internal ModsCustomizationOptions ForExistingShortcuts(IEnumerable<string> shortcutIds)
    {
        var ids = shortcutIds.ToHashSet(StringComparer.Ordinal);
        return this with {
            Shortcuts = Shortcuts.Where(s => ids.Contains(s.Id)).ToArray(),
            SidebarFolderIds = SidebarFolderIds.Where(ids.Contains).ToArray(),
            HomepageFolderIds = HomepageFolderIds.Where(ids.Contains).ToArray(),
            Sizes = Sizes.Where(s => s.Id is "clock" or "logo" || ElementIds.Contains(s.Id,StringComparer.Ordinal) || ids.Contains(s.Id)).ToArray(),
            Positions = Positions.Where(p => BuiltinPlacement(p.Id) || ids.Contains(p.Id)).ToArray()
        };
    }
    internal static bool Asset(string? name, params string[] extensions) => name is not null && (name.Length == 0 ||
        extensions.Any(extension => Regex.IsMatch(name, "^[a-f0-9]{64}\\." + extension + "$", RegexOptions.CultureInvariant)));
    internal static bool Id(string? id) => id is not null && Regex.IsMatch(id, "^[A-Za-z0-9-]{1,96}$", RegexOptions.CultureInvariant);
    internal static bool BuiltinIcon(string? name) => name is not null&&name.StartsWith("builtin:",StringComparison.Ordinal)&&Slots.Contains(name[8..],StringComparer.Ordinal);
    internal static void Validate(ModsCustomizationOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        ClockCustomizationOptions.Validate(o.Clock);
        if(!Asset(o.WordmarkPicture,"png","jpg","jpeg","gif"))throw new ArgumentException("Choose a local picture for the CORION letters.");
        if(o.Chrome is null || o.Chrome.Font is not ("modern" or "mono" or "serif") ||
            new[]{o.Chrome.Background,o.Chrome.Input,o.Chrome.Text,o.Chrome.Hover,o.Chrome.Menu,o.Chrome.Divider,o.Chrome.SelectedTab}.Any(c=>c is null||c!=""&&!ClockCustomizationOptions.Color(c)) ||
            o.Chrome.Density is not ("compact" or "normal" or "roomy") || !double.IsFinite(o.Chrome.IconSize) || o.Chrome.IconSize is <12 or >22 ||
            !double.IsFinite(o.Chrome.TextSize) || o.Chrome.TextSize is <11 or >15 ||
            !double.IsFinite(o.Chrome.ButtonRadius) || o.Chrome.ButtonRadius is <0 or >12 || !double.IsFinite(o.Chrome.AddressRadius) || o.Chrome.AddressRadius is <0 or >16)
            throw new ArgumentException("Shell colors, font or corner sizes are invalid.");
        if(o.Elements is null || o.Elements.Length>ElementIds.Length || o.Elements.Select(e=>e?.Id).Distinct(StringComparer.Ordinal).Count()!=o.Elements.Length ||
            o.Elements.Any(e=>e is null || !ElementIds.Contains(e.Id,StringComparer.Ordinal) || !ClockCustomizationOptions.Color(e.Color) || !ClockCustomizationOptions.Color(e.Background) ||
                !double.IsFinite(e.FontSize) || e.FontSize is <10 or >96 || !double.IsFinite(e.Opacity) || e.Opacity is <.25 or >1 ||
                !double.IsFinite(e.BackgroundOpacity) || e.BackgroundOpacity is <0 or >1 || !double.IsFinite(e.Radius) || e.Radius is <0 or >48 ||
                e.Font is not ("inherit" or "modern" or "mono" or "serif"))) throw new ArgumentException("Homepage element styling exceeds its supported limits.");
        if (o.SchemaVersion != 1 || o.SidebarFolderIds is null || o.SidebarFolderIds.Length > 12 || o.SidebarFolderIds.Any(id=>!Id(id)) || o.SidebarFolderIds.Distinct(StringComparer.Ordinal).Count()!=o.SidebarFolderIds.Length || o.Positions is null || o.Sizes is null || o.Shortcuts is null || o.ToolbarIcons is null || o.TabSkin is null ||
            o.Positions.Length > 64 || o.Sizes.Length > 64 || o.Shortcuts.Length > 64 || o.ToolbarIcons.Length > Slots.Length ||
            !Shapes.Contains(o.DefaultShape, StringComparer.Ordinal))
            throw new ArgumentException("The canvas configuration exceeds its supported limits.");
        if (o.HomepageFolderIds is null || o.HomepageFolderIds.Length > 12 || o.HomepageFolderIds.Any(id => !Id(id)) ||
            o.HomepageFolderIds.Distinct(StringComparer.Ordinal).Count() != o.HomepageFolderIds.Length ||
            o.HomepageFolderIds.Intersect(o.SidebarFolderIds, StringComparer.Ordinal).Any())
            throw new ArgumentException("Folder placement must be unique and belong to one surface.");
        if (o.MusicWidgetLayout is { } layout) MediaWidgetLayout.Validate(layout);
        if (o.Positions.Any(p => p is null || !Id(p.Id) || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || p.X is < 0 or > 1 || p.Y is < 0 or > 1) ||
            o.Positions.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != o.Positions.Length)
            throw new ArgumentException("Positions must be unique, finite and inside the homepage.");
        if (o.Sizes.Any(s => s is null || !Id(s.Id) || s.Id is "hero" or "add" || !double.IsFinite(s.Width) || !double.IsFinite(s.Height) ||
                (s.Id == "logo" ? s.Width is < 60 or > 320 || s.Height is < 60 or > 320 || !s.AspectLocked :
                 s.Id == "clock" ? s.Width is < 96 or > 960 || s.Height is < 40 or > 360 || !s.AspectLocked :
                 ElementIds.Contains(s.Id,StringComparer.Ordinal) ? s.Width is < 48 or > 1200 || s.Height is < 24 or > 400 :
                 s.Width is < 48 or > 360 || s.Height is < 48 or > 240) ||
                s.FontSize is { } font && (s.Id != "clock" || !double.IsFinite(font) || font is < 32 or > 160)) ||
            o.Sizes.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != o.Sizes.Length)
            throw new ArgumentException("Sizes must be unique, finite and within the selected element's limits. Clock and logo keep their aspect ratio.");
        if (o.Shortcuts.Any(s => s is null || !Id(s.Id) || s.Shape != "" && !Shapes.Contains(s.Shape, StringComparer.Ordinal) ||
            s.FocalX is { } fx && (!double.IsFinite(fx) || fx is < 0 or > 1) ||
            s.FocalY is { } fy && (!double.IsFinite(fy) || fy is < 0 or > 1) ||
            s.Zoom is { } zoom && (!double.IsFinite(zoom) || zoom is < 1 or > 3) ||
            s.Kind is not ("inherit" or "icon" or "image" or "animation") ||
            (s.Kind is "inherit" or "icon" ? s.AssetId is not null :
            s.AssetId is null || !Regex.IsMatch(s.AssetId, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant))) ||
            o.Shortcuts.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() != o.Shortcuts.Length)
            throw new ArgumentException("Shortcut artwork or shape is invalid.");
        if (o.ToolbarIcons.Any(i => i is null || !Slots.Contains(i.Slot, StringComparer.Ordinal) ||
            (!Asset(i.Asset, "png")&&!BuiltinIcon(i.Asset)) || i.Asset.Length == 0 ||
            i.Slot=="logo"&&BuiltinIcon(i.Asset)&&i.Asset!="builtin:logo") ||
            o.ToolbarIcons.Select(i => i.Slot).Distinct(StringComparer.Ordinal).Count() != o.ToolbarIcons.Length)
            throw new ArgumentException("Choose supported local icon artwork for each toolbar control.");
        if (!Asset(o.TabSkin.Image, "png") || !Asset(o.TabSkin.Video, "mp4") ||
            !double.IsFinite(o.TabSkin.Dim) || o.TabSkin.Dim is < .55 or > .9 ||
            o.TabSkin.Video.Length > 0 && o.TabSkin.Image.Length == 0)
            throw new ArgumentException("Tab backgrounds require a valid poster and a readable dark overlay.");
    }
}
