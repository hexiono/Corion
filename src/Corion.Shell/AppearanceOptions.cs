using System.Text.RegularExpressions;

namespace Corion.Shell;

// An explicit appearance-only schema. Browsing records and executable settings cannot enter a preset.
public sealed record AppearanceOptions
{
    public string BackgroundAsset { get; init; } = "";
    public int AnimationConcurrency { get; init; } = 28;
    public bool BatterySaver { get; init; } = true;
    public string BatteryPlayback { get; init; } = "still";
    public string Layout { get; init; } = "classic";
    public string ClockZone { get; init; } = "bottom-left";
    public string HeroZone { get; init; } = "center";
    public string QuickbarPosition { get; init; } = "pos-center";
    public string ClockFont { get; init; } = "modern";
    public string ClockFormat { get; init; } = "24";
    public bool ClockSeconds { get; init; }
    public string DateDensity { get; init; } = "full";
    public string ClockSize { get; init; } = "regular";
    public string SearchWidth { get; init; } = "standard";
    public string SearchAlignment { get; init; } = "center";
    public string TabSurface { get; init; } = "detached";
    public string BookmarkDisplay { get; init; } = "full";
    public string VerticalRailMode { get; init; } = "expanded";
    public string Theme { get; init; } = "charcoal";
    public string Contrast { get; init; } = "normal";
    public double BackgroundDim { get; init; } = .4;
    public double WallpaperX { get; init; } = .5;
    public double WallpaperY { get; init; } = .5;
    public string FocusAccent { get; init; } = "#FFFFFF";
    public string TabAccent { get; init; } = "#FFFFFF";
    public string DownloadAccent { get; init; } = "#E53935";
    public string TileSize { get; init; } = "regular";
    public string TileShape { get; init; } = "soft";
    public string TileLabels { get; init; } = "below";
    public string TileSpacing { get; init; } = "regular";
    public string Playback { get; init; } = "automatic";
    public bool ReadabilityBacking { get; init; }
    public bool ShowLogo { get; init; } = true;
    public bool ShowClock { get; init; } = true;
    public bool ShowShortcuts { get; init; } = true;
    public bool ShowBlockedCount { get; init; } = true;
    public bool TabPreviews { get; init; } = true;
    internal static void Validate(AppearanceOptions o)
    {
        static bool Is(string v, params string[] allowed) => allowed.Contains(v, StringComparer.Ordinal);
        if (!Is(o.Layout, "classic", "study", "gallery") || !Is(o.ClockZone, "bottom-left", "top-left", "bottom-right", "top-right") || !Is(o.HeroZone, "center", "upper-center", "left") ||
            !Is(o.QuickbarPosition, "pos-center", "pos-top-left", "pos-bottom-left", "pos-right") || !Is(o.ClockFont, "modern", "mono", "serif") || !Is(o.ClockFormat, "12", "24") ||
            !Is(o.DateDensity, "full", "compact") || !Is(o.ClockSize, "small", "regular", "large") || !Is(o.SearchWidth, "compact", "standard", "wide") || !Is(o.SearchAlignment, "left", "center") ||
            !Is(o.TabSurface, "detached", "square", "soft") || !Is(o.BookmarkDisplay, "icons", "short", "full") || !Is(o.VerticalRailMode, "expanded", "rail", "auto") ||
            !Is(o.Theme, "charcoal", "black", "stone", "light") || !Is(o.Contrast, "normal", "high") || !Is(o.TileSize, "small", "regular", "large") || !Is(o.TileShape, "square", "soft", "circle") ||
            !Is(o.TileLabels, "below", "overlay", "hidden") || !Is(o.TileSpacing, "compact", "regular", "roomy") || !Is(o.Playback, "automatic", "hover", "still") ||
            !double.IsFinite(o.BackgroundDim) || o.BackgroundDim is < 0 or > .85 || !double.IsFinite(o.WallpaperX) || o.WallpaperX is < 0 or > 1 || !double.IsFinite(o.WallpaperY) || o.WallpaperY is < 0 or > 1)
            throw new ArgumentException("Invalid appearance preset values.");
        ModsPreferenceValidation.RequireBackground(o.BackgroundAsset);
        if (o.AnimationConcurrency is not (1 or 2 or 4 or 8 or 28) || !Is(o.BatteryPlayback, "still", "hover")) throw new ArgumentException("Invalid animation budget.");
        ValidateAccent(o.FocusAccent, true); ValidateAccent(o.TabAccent, true); ValidateAccent(o.DownloadAccent, false);
    }
    internal static void ValidateAccent(string color, bool visible)
    {
        if (!Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$")) throw new ArgumentException("Use an RGB color in #RRGGBB format.");
        if (visible)
        {
            static double Channel(string v) { var c = Convert.ToInt32(v, 16) / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            var luminance = .2126 * Channel(color.Substring(1, 2)) + .7152 * Channel(color.Substring(3, 2)) + .0722 * Channel(color.Substring(5, 2));
            if ((luminance + .05) / (.0331 + .05) < 3) throw new ArgumentException("Choose a lighter focus or tab accent: at least 3:1 contrast with dark chrome.");
        }
    }
    internal static AppearanceOptions From(BrowserPreferences p) => p.Appearance ?? new AppearanceOptions { BackgroundAsset = p.ModBackground, ClockFont = p.ClockFont, QuickbarPosition = p.QuickbarPosition, BackgroundDim = p.BackgroundDim,
        Theme = p.ThemePreset, Contrast = p.UiContrast, ShowLogo = p.ShowHomeLogo, ShowClock = p.ShowHomeClock, ShowShortcuts = p.ShowHomeShortcuts, ShowBlockedCount = p.ShowHomeBlockedCount,
        TabPreviews = p.ShowTabPreviews, DownloadAccent = p.DownloadRingColor };
    internal BrowserPreferences Apply(BrowserPreferences p) => p with { Appearance = this, ModBackground = BackgroundAsset, ClockFont = ClockFont, QuickbarPosition = QuickbarPosition, BackgroundDim = BackgroundDim,
        ThemePreset = Theme, UiContrast = Contrast, ShowHomeLogo = ShowLogo, ShowHomeClock = ShowClock, ShowHomeShortcuts = ShowShortcuts, ShowHomeBlockedCount = ShowBlockedCount,
        ShowTabPreviews = TabPreviews, DownloadRingColor = DownloadAccent };
    internal static AppearanceOptions Readability => new() { Layout = "study", ClockSize = "small", TileSize = "large", Contrast = "high", Playback = "still", ReadabilityBacking = true };
}
internal sealed record AppearancePreset(string Id, string Name, AppearanceOptions Options);
internal sealed class AppearancePresetStore
{
    private readonly object gate = new();
    private readonly BoundedProfileStore<AppearancePreset> store = new("appearance-presets.json", 30, 1024 * 1024, Valid);
    internal AppearancePreset[] List() => store.Read();
    internal void Save(AppearancePreset preset) { lock (gate) { var revision = store.Generation; store.Write(List().Where(p => p.Id != preset.Id).Append(preset), revision); } }
    internal void Remove(string id) { lock (gate) { var revision = store.Generation; store.Write(List().Where(p => p.Id != id), revision); } }
    private static bool Valid(AppearancePreset p)
    { if (!Guid.TryParseExact(p.Id, "N", out _) || p.Name is not { Length: > 0 and <= 80 } || p.Name.Any(char.IsControl) || p.Options is null) return false; try { AppearanceOptions.Validate(p.Options); return true; } catch (ArgumentException) { return false; } }
}
