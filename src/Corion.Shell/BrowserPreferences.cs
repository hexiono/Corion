namespace Corion.Shell;

/// <summary>Immutable settings shared by the shell and its local settings page.</summary>
public sealed record BrowserPreferences
{
    public AppearanceOptions? Appearance { get; init; }
    public ModsCustomizationOptions? Customization { get; init; }
    public string StartupBehavior { get; init; } = "restore"; // UI preview: continue where you left off by default
    /// <summary>Corion interface language: en, bs, de or es (4.30).</summary>
    public string UiLanguage { get; init; } = "en";
    public string SearchEndpoint { get; init; } = NavigationRouter.DefaultSearchTemplate;
    public bool SearchSuggestionsEnabled { get; init; } = true; // UI preview: on by default, like Brave and Corion 5.0
    public string ClockFont { get; init; } = "modern";
    public string QuickbarPosition { get; init; } = "pos-center";
    public double BackgroundDim { get; init; } = 0.4;
    public string ShieldAggressiveness { get; init; } = "standard";
    public int HibernationMinutes { get; init; } = 30;
    public bool ReduceMotion { get; init; }
    /// <summary>Background tabs whose page memory (JS heap) is above this many MB go to sleep after a minute. 0 = off.</summary>
    public int TabMemoryLimitMb { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string PerformanceMode => (HibernationMinutes, ShowTabPreviews, ReduceMotion) switch
    {
        (30, true, false) => "balanced",
        (15, false, true) => "battery",
        (0, false, true) => "performance",
        (5, false, true) => "ultra",
        _ => "custom"
    };
    public BrowserPreferences WithPerformanceMode(string mode) => mode switch
    {
        // Leaving Ultra also drops its tab memory limit (QA COR-028).
        "balanced" => this with { HibernationMinutes = 30, ShowTabPreviews = true, ReduceMotion = false, TabMemoryLimitMb = 0 },
        "battery" => this with { HibernationMinutes = 15, ShowTabPreviews = false, ReduceMotion = true, TabMemoryLimitMb = 0 },
        "performance" => this with { HibernationMinutes = 0, ShowTabPreviews = false, ReduceMotion = true, TabMemoryLimitMb = 0 },
        "ultra" => this with { HibernationMinutes = 5, ShowTabPreviews = false, ReduceMotion = true, TabMemoryLimitMb = TabMemoryLimitMb == 0 ? 400 : TabMemoryLimitMb },
        "custom" => this,
        _ => throw new ArgumentException("Choose Balanced, Battery Saver, Performance or Ultra Optimisation.")
    };
    public bool AskToSaveLogins { get; init; } = true;
    /// <summary>After a purchase, offer to keep the card in the encrypted vault.</summary>
    public bool AskToSaveCards { get; init; } = true;
    public bool ShowTaskbarHistory { get; init; } = true;
    public string ThemePreset { get; init; } = "charcoal";
    public string UiContrast { get; init; } = "normal";
    public string BookmarksBarMode { get; init; } = "new-tab";
    public bool ShowHomeLogo { get; init; } = true;
    public bool ShowHomeClock { get; init; } = true;
    public bool ShowHomeShortcuts { get; init; } = true;
    /// <summary>5.0 The new age: fill the start page's shortcut pages with the sites visited most (your own stay locked).</summary>
    public bool AutoHomeShortcuts { get; init; } = true;
    public bool ShowHomeBlockedCount { get; init; } = true;
    public bool ShowTabPreviews { get; init; } = true;
    /// <summary>Window layout: classic (tabs above the toolbar), dynamic (toolbar above the tabs), compact (one row), vertical (tabs in a side panel on the left), right (the same panel on the right).</summary>
    public string BrowserLayout { get; init; } = "classic";
    public bool CenteredAddressBar { get; init; }
    /// <summary>Show only the site name in the address bar until it is clicked.</summary>
    public bool MinimalUrl { get; init; }
    public bool AddressLoadingProgress { get; init; } = true;
    /// <summary>Hide tabs and toolbar until the pointer touches the top edge of the window.</summary>
    public bool FramelessMode { get; init; }
    public bool RoundedWebFrame { get; init; }
    /// <summary>Slide the tabs over the page from the window's edge: off, fullscreen (full screen and hidden bars) or always.</summary>
    public string SidePeek { get; init; } = "fullscreen";
    /// <summary>Light or dark like Windows; the dark side uses <see cref="DarkTheme"/>.</summary>
    public bool FollowWindowsTheme { get; init; }
    public string DarkTheme { get; init; } = "charcoal";
    /// <summary>A light colour wash over the window frame and Settings: none, river, moss, ochre, clay or dusk.</summary>
    public string ChromeTint { get; init; } = "none";
    public string TabSize { get; init; } = "normal";
    /// <summary>On: tabs scroll when they run out of room. Off: they shrink to their icons.</summary>
    public bool ScrollingTabs { get; init; } = true;
    /// <summary>Ctrl+L opens the address in the middle of the page instead of the toolbar.</summary>
    public bool FloatingAddressBar { get; init; }
    public bool HomeSky { get; init; } = true;
    /// <summary>The light on the start page: auto (the clock), day or night. Only while HomeSky is on.</summary>
    public string DayNight { get; init; } = "auto";
    /// <summary>The caveman friend on the window's edge.</summary>
    public bool Companion { get; init; }
    public bool CompanionVoice { get; init; }
    public string CompanionSize { get; init; } = "normal";
    public string CompanionFurs { get; init; } = "0";
    public bool HomeWeather { get; init; }
    public string WeatherPlace { get; init; } = "";
    public bool AiHunting { get; init; }
    /// <summary>"New" tags already opened, see NewTags.</summary>
    public string[] SeenNew { get; init; } = [];
    public bool DownloadNotifications { get; init; }
    public bool WatchNotifications { get; init; }
    public string DownloadRingColor { get; init; } = "#E53935";
    public string ModBackground { get; init; } = string.Empty;
    public string ModAmbientTrack { get; init; } = string.Empty;
    public bool ModAudioEnabled { get; init; }
    public bool ModAudioMuted { get; init; }
    public bool ModAudioLoop { get; init; } = true;
    public double ModAudioVolume { get; init; } = 0.25;
    public string ModAudioScope { get; init; } = "home";
    public string[] ModAudioHosts { get; init; } = [];
    public string PrivateAmbientTrack { get; init; } = string.Empty;
    public bool PrivateAudioEnabled { get; init; }
    public bool PrivateAudioMuted { get; init; }
    public bool PrivateAudioLoop { get; init; } = true;
    public double PrivateAudioVolume { get; init; } = 0.25;
    public bool MusicWidgetEnabled { get; init; } = true;
    public string MusicPlayerSource { get; init; } = "spotify";
    /// <summary>Where MP4 (H.264/AAC) and DRM video opens, since Corion plays neither: auto (Brave, else Edge), brave, edge, chrome, firefox.</summary>
    public string VideoBrowser { get; init; } = "auto";
    public string MusicPlayerCustomUrl { get; init; } = string.Empty;
    public string UiAccentColor { get; init; } = string.Empty;
    public string[] PinnedExtensions { get; init; } = [];
    public string[] ExtensionOrder { get; init; } = [];
    public string[] ToolbarOrder { get; init; } = ["player", "music", "logins", "dock", "reminders", "calculator", "hunting", "extensions", "downloads", "settings", "menu"];
    // The circled icons from the 25 Nov UI review live in the menu by default; drag them back onto the toolbar if wanted.
    public string[] ToolbarHiddenItems { get; init; } = UiOptions.FewerToolbarIcons
        ? ["logins", "reminders", "calculator", "settings", "player", "music", "dock"]
        : ["logins", "reminders", "calculator", "settings"];
}
