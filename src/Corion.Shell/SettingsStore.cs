using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Corion.Shell;

/// <summary>
/// Persists validated preferences before publishing an immutable snapshot.
/// An unreadable saved file must be read successfully before it can be replaced.
/// </summary>
internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private readonly object saveLock = new();
    private readonly string filePath;
    private StoreSnapshot snapshot = new(new BrowserPreferences(), false);
    private long appearanceRevision;
    internal long AppearanceRevision => Interlocked.Read(ref appearanceRevision);
    internal void ApplyMods(BrowserPreferences draft, long expectedRevision)
    {
        lock (saveLock)
        {
            if (expectedRevision != AppearanceRevision)
                throw new InvalidOperationException("Settings changed in another window. Reload the saved design.");
            var latest = ReadPreferences().Preferences;
            var next = latest with { Customization = draft.Customization, Appearance = draft.Appearance,
                ModBackground = draft.ModBackground, ModAmbientTrack = draft.ModAmbientTrack,
                ModAudioEnabled = draft.ModAudioEnabled, ModAudioMuted = draft.ModAudioMuted, ModAudioLoop=draft.ModAudioLoop,
                ModAudioVolume = draft.ModAudioVolume, ModAudioScope = draft.ModAudioScope, ModAudioHosts = draft.ModAudioHosts,
                PrivateAmbientTrack = draft.PrivateAmbientTrack, PrivateAudioEnabled = draft.PrivateAudioEnabled,
                PrivateAudioMuted = draft.PrivateAudioMuted, PrivateAudioLoop=draft.PrivateAudioLoop, PrivateAudioVolume = draft.PrivateAudioVolume,
                MusicWidgetEnabled = draft.MusicWidgetEnabled, UiAccentColor = draft.UiAccentColor };
            if (draft.Appearance is { } appearance) next = appearance.Apply(next);
            Validate(next);
            WritePreferences(next);
            Volatile.Write(ref snapshot, new StoreSnapshot(next, true));
            Interlocked.Increment(ref appearanceRevision);
        }
        NotifyChanged();
    }
    internal void ApplyAppearance(AppearanceOptions options, long expectedRevision)
    {
        AppearanceOptions.Validate(options);
        lock (saveLock)
        {
            if (expectedRevision != AppearanceRevision) throw new InvalidOperationException("Settings changed in another window. Reload the editor before applying.");
            var current = ReadPreferences();
            var next = options.Apply(current.Preferences); Validate(next); WritePreferences(next);
            Volatile.Write(ref snapshot, new StoreSnapshot(next, true)); Interlocked.Increment(ref appearanceRevision);
        }
        NotifyChanged();
    }

    public SettingsStore() : this(ProfilePaths.FilePath("settings.json")) { }

    internal SettingsStore(string filePath)
    {
        this.filePath = filePath;
        try
        {
            snapshot = ReadPreferences();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // An unreadable existing profile cannot establish consent to a new
            // automatic policy. Keep sleep off until its settings recover.
            snapshot = new(new BrowserPreferences { HibernationMinutes = 0 }, false, error);
        }
    }

    public BrowserPreferences Current => Volatile.Read(ref snapshot).Preferences;
    public bool HasSavedPreferences => Volatile.Read(ref snapshot).HasSavedPreferences;
    public Exception? LoadError => Volatile.Read(ref snapshot).LoadError;

    /// <summary>Raised after a successful save or recovery of saved preferences.</summary>
    public event Action? Changed;

    public void Reload()
    {
        lock (saveLock)
        {
            try { var read = ReadPreferences(); if (JsonSerializer.Serialize(read.Preferences, JsonOptions) != JsonSerializer.Serialize(Current, JsonOptions)) Interlocked.Increment(ref appearanceRevision); Volatile.Write(ref snapshot, read); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Volatile.Write(ref snapshot, new StoreSnapshot(Current, HasSavedPreferences, error)); }
        }
        NotifyChanged();
    }

    public void Update(string key, object value)
    {
        lock (saveLock)
        {
            var current = Volatile.Read(ref snapshot);
            if (current.LoadError is not null || !current.HasSavedPreferences)
            {
                // A repaired file can recover here. Rechecking a missing file
                // also avoids replacing settings created since construction.
                current = ReadPreferences();
            }

            var next = Apply(current.Preferences, key, value);
            if (next.Appearance is { } appearance) next = next with { Appearance = appearance with { ClockFont = next.ClockFont, QuickbarPosition = next.QuickbarPosition, BackgroundDim = next.BackgroundDim,
                Theme = next.ThemePreset, Contrast = next.UiContrast, BackgroundAsset = next.ModBackground, DownloadAccent = next.DownloadRingColor, ShowLogo = next.ShowHomeLogo, ShowClock = next.ShowHomeClock,
                ShowShortcuts = next.ShowHomeShortcuts, ShowBlockedCount = next.ShowHomeBlockedCount, TabPreviews = next.ShowTabPreviews } };
            Validate(next);
            WritePreferences(next);
            Volatile.Write(ref snapshot, new StoreSnapshot(next, true));
            Interlocked.Increment(ref appearanceRevision);
        }

        NotifyChanged();
    }

    /// <summary>
    /// Migrates the dashboard's old local appearance only before settings have
    /// been saved. The remaining preferences retain their normal defaults.
    /// </summary>
    public void AdoptDashboardAppearance(string clockFont, string quickbarPosition, double? backgroundDim = null)
    {
        lock (saveLock)
        {
            if (Volatile.Read(ref snapshot).HasSavedPreferences)
                return;

            // Reading first protects an unreadable file and catches settings
            // created after the store initially found no saved preferences.
            var saved = ReadPreferences();
            if (saved.HasSavedPreferences)
            {
                Volatile.Write(ref snapshot, saved);
            }
            else
            {
                var next = Apply(new BrowserPreferences(), "clockFont", clockFont);
                next = Apply(next, "quickbarPosition", quickbarPosition);
                if (backgroundDim is double dim)
                    next = Apply(next, "backgroundDim", dim);
                WritePreferences(next);
                Volatile.Write(ref snapshot, new StoreSnapshot(next, true));
            }
        }

        NotifyChanged();
    }

    private void NotifyChanged()
    {
        if (Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList())
        {
            try { handler(); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Settings observer failed: {0}", error); }
        }
    }

    private StoreSnapshot ReadPreferences()
    {
        try
        {
            BrowserPreferences saved;
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using var document = JsonDocument.Parse(stream);
                saved = document.RootElement.Deserialize<BrowserPreferences>(JsonOptions) ??
                    throw new InvalidDataException("Saved browser preferences are empty.");
                // An existing file without this field predates automatic sleep.
                // Only a genuinely new profile receives the new default.
                if (!document.RootElement.TryGetProperty("hibernationMinutes", out _))
                    saved = saved with { HibernationMinutes = 0 };
            }
            Validate(saved);
            // Migrate the former inverse switch once in memory; explicit saves persist one state.
            if (saved.Customization is { MusicWidgetHidden: true } legacy)
                saved = saved with { MusicWidgetEnabled = false, Customization = legacy with { MusicWidgetHidden = false } };
            if (saved.SeenNew is null) saved = saved with { SeenNew = [] };
            // Accept former six/eight-control arrangements without losing saved visibility.
            // Publish the complete arrangement so Settings can hydrate the new tools.
            // This normalization stays in memory until the next explicit save.
            saved = saved with { ToolbarOrder = RequireToolbarItems(saved.ToolbarOrder, complete: true) };
            // UiOptions.FewerToolbarIcons: profiles still on the old untouched default get the shorter toolbar (in memory only).
            if (UiOptions.FewerToolbarIcons && saved.ToolbarHiddenItems.Length == 4 &&
                saved.ToolbarHiddenItems.ToHashSet(StringComparer.Ordinal).SetEquals(["logins", "reminders", "calculator", "settings"]))
                saved = saved with { ToolbarHiddenItems = new BrowserPreferences().ToolbarHiddenItems };
            // 0.1 shipped a search service address that has no DNS record.
            // Replace that exact former default on upgrade; custom providers remain selected.
            if (string.Equals(saved.SearchEndpoint, NavigationRouter.LegacySearchTemplate, StringComparison.Ordinal))
            {
                saved = saved with { SearchEndpoint = NavigationRouter.DefaultSearchTemplate };
                WritePreferences(saved);
            }
            return new(saved, true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(new BrowserPreferences(), false);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Saved browser preferences are invalid.", error);
        }
    }

    private static BrowserPreferences Apply(BrowserPreferences current, string key, object? value) => key switch
    {
        "startupBehavior" => current with { StartupBehavior = RequireChoice(key, value, "start", "restore") },
        "uiLanguage" => current with { UiLanguage = RequireChoice(key, value, "en", "bs", "de", "es") },
        "searchEndpoint" => current with { SearchEndpoint = RequireSearchEndpoint(value) },
        "searchSuggestionsEnabled" => current with { SearchSuggestionsEnabled = RequireBoolean(key, value) },
        "clockFont" => current with { ClockFont = RequireChoice(key, value, "modern", "mono", "serif") },
        "quickbarPosition" => current with { QuickbarPosition = RequireChoice(key, value, "pos-center", "pos-top-left", "pos-bottom-left", "pos-right") },
        "backgroundDim" => current with { BackgroundDim = RequireBackgroundDim(value) },
        "shieldAggressiveness" => current with { ShieldAggressiveness = RequireChoice(key, value, "standard", "strict") },
        "hibernationMinutes" => current with { HibernationMinutes = RequireHibernationMinutes(value) },
        "performanceMode" => current.WithPerformanceMode(RequireChoice(key, value, "custom", "balanced", "battery", "performance", "ultra")),
        "tabMemoryLimitMb" => current with { TabMemoryLimitMb = RequireTabMemoryLimit(value) },
        "reduceMotion" => current with { ReduceMotion = RequireBoolean(key, value) },
        "askToSaveCards" => current with { AskToSaveCards = RequireBoolean(key, value) },
        "askToSaveLogins" => current with { AskToSaveLogins = value is bool enabled ? enabled : throw new ArgumentException("Login saving must be on or off.") },
        "showTaskbarHistory" => current with { ShowTaskbarHistory = value is bool show ? show : throw new ArgumentException("Taskbar history must be on or off.") },
        "themePreset" => WithTheme(current, RequireChoice(key, value, "charcoal", "black", "stone", "light")),
        "windowsTheme" => current.FollowWindowsTheme ? current with { ThemePreset = WindowsTheme.Preset(current.DarkTheme) } : current,
        "uiContrast" => current with { UiContrast = RequireChoice(key, value, "normal", "high") },
        "bookmarksBarMode" => current with { BookmarksBarMode = RequireChoice(key, value, "always", "new-tab", "hidden") },
        "showHomeLogo" => current with { ShowHomeLogo = RequireBoolean(key, value) },
        "showHomeClock" => current with { ShowHomeClock = RequireBoolean(key, value) },
        "showHomeShortcuts" => current with { ShowHomeShortcuts = RequireBoolean(key, value) },
        "autoHomeShortcuts" => current with { AutoHomeShortcuts = RequireBoolean(key, value) },
        "showHomeBlockedCount" => current with { ShowHomeBlockedCount = RequireBoolean(key, value) },
        "showTabPreviews" => current with { ShowTabPreviews = RequireBoolean(key, value) },
        "browserLayout" => current with { BrowserLayout = RequireChoice(key, value, "classic", "dynamic", "compact", "vertical", "right") },
        "centeredAddressBar" => current with { CenteredAddressBar = RequireBoolean(key, value) },
        "minimalUrl" => current with { MinimalUrl = RequireBoolean(key, value) },
        "addressLoadingProgress" => current with { AddressLoadingProgress = RequireBoolean(key, value) },
        "framelessMode" => current with { FramelessMode = RequireBoolean(key, value) },
        "roundedWebFrame" => current with { RoundedWebFrame = RequireBoolean(key, value) },
        "sidePeek" => current with { SidePeek = RequireChoice(key, value, "off", "fullscreen", "always") },
        "followWindowsTheme" => current with { FollowWindowsTheme = RequireBoolean(key, value), DarkTheme = current.ThemePreset == "light" ? current.DarkTheme : current.ThemePreset,
            ThemePreset = value is true ? WindowsTheme.Preset(current.ThemePreset == "light" ? current.DarkTheme : current.ThemePreset) : current.ThemePreset },
        "chromeTint" => current with { ChromeTint = RequireChoice(key, value, ChromeTints.Names) },
        "tabSize" => current with { TabSize = RequireChoice(key, value, "long", "normal", "short") },
        "scrollingTabs" => current with { ScrollingTabs = RequireBoolean(key, value) },
        "homeSky" => current with { HomeSky = RequireBoolean(key, value) },
        "dayNight" => current with { DayNight = RequireChoice(key, value, "auto", "day", "night") },
        "companion" => current with { Companion = RequireBoolean(key, value) },
        "companionVoice" => current with { CompanionVoice = RequireBoolean(key, value) },
        "companionSize" => current with { CompanionSize = RequireChoice(key, value, "small", "normal", "big") },
        "companionFurs" => current with { CompanionFurs = RequireChoice(key, value, "0", "1", "2", "3", "4", "5") },
        "homeWeather" => current with { HomeWeather = RequireBoolean(key, value) },
        "weatherPlace" => current with { WeatherPlace = RequirePlace(value) },
        "floatingAddressBar" => current with { FloatingAddressBar = RequireBoolean(key, value) },
        "aiHunting" => current with { AiHunting = RequireBoolean(key, value) }, // MainWindow refuses "on" while no agent is connected
        "seenNew" => current with { SeenNew = value is string { Length: > 0 and <= 40 } seen ? [.. (current.SeenNew ?? []).Append(seen).Distinct(StringComparer.Ordinal).TakeLast(60)] : throw new ArgumentException("Unknown tag.", nameof(value)) },
        "downloadNotifications" => current with { DownloadNotifications = RequireBoolean(key, value) },
        "watchNotifications" => current with { WatchNotifications = RequireBoolean(key, value) },
        "downloadRingColor" => current with { DownloadRingColor = RequireDownloadRingColor(value) },
        "modBackground" => current with { ModBackground = ModsPreferenceValidation.RequireBackground(value) },
        "modAmbientTrack" => current with { ModAmbientTrack = ModsPreferenceValidation.RequireTrack(value) },
        "modAudioEnabled" => current with { ModAudioEnabled = RequireBoolean(key, value) },
        "modAudioMuted" => current with { ModAudioMuted = RequireBoolean(key, value) },
        "modAudioVolume" => current with { ModAudioVolume = ModsPreferenceValidation.RequireVolume(value) },
        "modAudioScope" => current with { ModAudioScope = ModsPreferenceValidation.RequireScope(value) },
        "modAudioHosts" => current with { ModAudioHosts = ModsPreferenceValidation.RequireHosts(value) },
        "privateAmbientTrack" => current with { PrivateAmbientTrack = ModsPreferenceValidation.RequireTrack(value) },
        "privateAudioEnabled" => current with { PrivateAudioEnabled = RequireBoolean(key, value) },
        "privateAudioMuted" => current with { PrivateAudioMuted = RequireBoolean(key, value) },
        "privateAudioVolume" => current with { PrivateAudioVolume = ModsPreferenceValidation.RequireVolume(value) },
        "uiAccentColor" => current with { UiAccentColor = ModsPreferenceValidation.RequireAccent(value) },
        "musicWidgetEnabled" => current with { MusicWidgetEnabled = RequireBoolean(key, value) },
        "musicPlayerSource" => current with { MusicPlayerSource = RequireChoice(key, value, "spotify", "apple", "custom") },
        "videoBrowser" => current with { VideoBrowser = RequireChoice(key, value, "auto", "brave", "edge", "chrome", "firefox") },
        "musicPlayerCustomUrl" => current with { MusicPlayerCustomUrl = MusicPlaybackPolicy.RequireCustomUrl(value) },
        "pinnedExtensions" => current with { PinnedExtensions = RequireExtensionPins(value) },
        "extensionOrder" => current with { ExtensionOrder = RequireExtensionPins(value, 200) },
        "toolbarOrder" => current with { ToolbarOrder = RequireToolbarItems(value, complete: true) },
        "toolbarHiddenItems" => current with { ToolbarHiddenItems = RequireToolbarItems(value, complete: false) },
        _ => throw new ArgumentException("Unknown browser preference.", nameof(key))
    };

    internal static void Validate(BrowserPreferences preferences)
    {
        if (preferences.Customization is { } customization) ModsCustomizationOptions.Validate(customization);
        if (preferences.Appearance is { } appearance) AppearanceOptions.Validate(appearance);
        RequireChoice("startupBehavior", preferences.StartupBehavior, "start", "restore");
        RequireChoice("uiLanguage", preferences.UiLanguage, "en", "bs", "de", "es");
        RequireSearchEndpoint(preferences.SearchEndpoint);
        RequireChoice("clockFont", preferences.ClockFont, "modern", "mono", "serif");
        RequireChoice("quickbarPosition", preferences.QuickbarPosition, "pos-center", "pos-top-left", "pos-bottom-left", "pos-right");
        RequireBackgroundDim(preferences.BackgroundDim);
        RequireChoice("shieldAggressiveness", preferences.ShieldAggressiveness, "standard", "strict");
        RequireHibernationMinutes(preferences.HibernationMinutes);
        RequireTabMemoryLimit(preferences.TabMemoryLimitMb);
        RequireChoice("themePreset", preferences.ThemePreset, "charcoal", "black", "stone", "light");
        RequireChoice("uiContrast", preferences.UiContrast, "normal", "high");
        RequireChoice("bookmarksBarMode", preferences.BookmarksBarMode, "always", "new-tab", "hidden");
        RequireChoice("browserLayout", preferences.BrowserLayout, "classic", "dynamic", "compact", "vertical", "right");
        RequireChoice("sidePeek", preferences.SidePeek, "off", "fullscreen", "always");
        RequireChoice("darkTheme", preferences.DarkTheme, "charcoal", "black", "stone");
        RequireChoice("chromeTint", preferences.ChromeTint, ChromeTints.Names);
        RequireChoice("tabSize", preferences.TabSize, "long", "normal", "short");
        RequireToolbarItems(preferences.ToolbarOrder, complete: true);
        RequireToolbarItems(preferences.ToolbarHiddenItems, complete: false);
        RequireChoice("dayNight", preferences.DayNight, "auto", "day", "night");
        RequireChoice("companionSize", preferences.CompanionSize, "small", "normal", "big");
        RequireChoice("companionFurs", preferences.CompanionFurs, "0", "1", "2", "3", "4", "5");
        RequirePlace(preferences.WeatherPlace);
        RequireExtensionPins(preferences.PinnedExtensions);
        RequireExtensionPins(preferences.ExtensionOrder, 200);
        RequireDownloadRingColor(preferences.DownloadRingColor);
        ModsPreferenceValidation.RequireBackground(preferences.ModBackground);
        ModsPreferenceValidation.RequireTrack(preferences.ModAmbientTrack);
        ModsPreferenceValidation.RequireVolume(preferences.ModAudioVolume);
        ModsPreferenceValidation.RequireScope(preferences.ModAudioScope);
        ModsPreferenceValidation.RequireHosts(preferences.ModAudioHosts);
        ModsPreferenceValidation.RequireTrack(preferences.PrivateAmbientTrack);
        ModsPreferenceValidation.RequireVolume(preferences.PrivateAudioVolume);
        ModsPreferenceValidation.RequireAccent(preferences.UiAccentColor);
        RequireChoice("musicPlayerSource", preferences.MusicPlayerSource, "spotify", "apple", "custom");
        RequireChoice("videoBrowser", preferences.VideoBrowser, "auto", "brave", "edge", "chrome", "firefox");
        MusicPlaybackPolicy.RequireCustomUrl(preferences.MusicPlayerCustomUrl);
    }

    // Picking a theme by hand stops following Windows; a dark one is also remembered for next time.
    private static BrowserPreferences WithTheme(BrowserPreferences current, string theme) => current with
    { ThemePreset = theme, FollowWindowsTheme = false, DarkTheme = theme != "light" ? theme : current.ThemePreset == "light" ? current.DarkTheme : current.ThemePreset };

    private static string RequireDownloadRingColor(object? value)
    {
        if (value is not string color || color.Length != 7 || color[0] != '#' ||
            !color.Skip(1).All(Uri.IsHexDigit))
            throw new ArgumentException("Download ring color must be an RGB color in #RRGGBB format.", nameof(value));
        return color.ToUpperInvariant();
    }

    private static string RequirePlace(object? value) => value is string text && text.Length <= 80 && !text.Any(char.IsControl) ? text.Trim() :
        throw new ArgumentException("Type a town or city, up to 80 letters.");

    private static string[] RequireExtensionPins(object? value, int most = 6)
    {
        if (value is not IEnumerable<object> items) throw new ArgumentException("Extension pins must be a list.");
        var supplied = items.Take(most + 1).ToArray();
        if (supplied.Length > most || supplied.Any(item => item is not string id || !ExtensionSupport.IsExtensionId(id)))
            throw new ArgumentException("Pin up to six installed extension IDs.");
        return supplied.Cast<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    private static bool RequireBoolean(string key, object? value) => value is bool enabled ? enabled :
        throw new ArgumentException(key + " must be on or off.", nameof(value));

    private static string[] RequireToolbarItems(object? value, bool complete)
    {
        string[] allowed = ["player", "music", "logins", "dock", "reminders", "calculator", "hunting", "extensions", "downloads", "settings", "menu"];
        if (value is not IEnumerable<object> items)
            throw new ArgumentException("Toolbar controls must be a list of recognized IDs.", nameof(value));
        var supplied = items.Take(allowed.Length + 1).ToArray();
        var legacyComplete = !supplied.Contains("hunting") && supplied.Length == 10 || !supplied.Contains("reminders") && !supplied.Contains("calculator") &&
            (supplied.Length == 8 || supplied.Length == 6 && !supplied.Contains("player") && !supplied.Contains("music"));
        if (supplied.Length > allowed.Length || supplied.Any(item => item is not string id || !allowed.Contains(id)) ||
            supplied.Distinct().Count() != supplied.Length ||
            (complete && supplied.Length != allowed.Length && !legacyComplete) || (!complete && supplied.Contains("menu")))
            throw new ArgumentException("Toolbar order must contain each control once; the menu cannot be hidden.", nameof(value));
        return complete ? supplied.Cast<string>().Concat(allowed).Where(id => id != "menu").Distinct(StringComparer.Ordinal).Append("menu").ToArray() : supplied.Cast<string>().ToArray();
    }

    private static string RequireChoice(string key, object? value, params string[] choices)
    {
        if (value is string text && Array.IndexOf(choices, text) >= 0)
            return text;
        throw new ArgumentException("Invalid value for " + key + ".", nameof(value));
    }

    private static string RequireSearchEndpoint(object? value)
    {
        const string placeholder = "{query}";
        if (value is not string template)
            throw new ArgumentException("Search endpoint must be an HTTPS URL template.", nameof(value));

        var tokenIndex = template.IndexOf(placeholder, StringComparison.Ordinal);
        var expanded = template.Replace(placeholder, "corion-search-query", StringComparison.Ordinal);
        if (tokenIndex < 0 || tokenIndex != template.LastIndexOf(placeholder, StringComparison.Ordinal) ||
            expanded.IndexOfAny(new[] { '{', '}' }) >= 0 || template.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) ||
            !template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(expanded, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException("Search endpoint must be a valid HTTPS URL with exactly one {query} placeholder and no credentials.", nameof(value));

        return template;
    }

    private static double RequireNumber(object? value, string key)
    {
        var number = value switch
        {
            int integer => integer,
            long integer => (double)integer,
            double floating => floating,
            _ => throw new ArgumentException("Invalid numeric value for " + key + ".", nameof(value))
        };
        if (!double.IsFinite(number))
            throw new ArgumentOutOfRangeException(nameof(value), "Invalid numeric value for " + key + ".");
        return number;
    }

    private static double RequireBackgroundDim(object? value)
    {
        var dim = RequireNumber(value, "backgroundDim");
        if (dim is < 0 or > 0.85)
            throw new ArgumentOutOfRangeException(nameof(value), "Background dim must be between 0 and 0.85.");
        return dim;
    }

    private static int RequireHibernationMinutes(object? value)
    {
        var minutes = RequireNumber(value, "hibernationMinutes");
        if (minutes is not (0 or 5 or 15 or 30 or 60))
            throw new ArgumentOutOfRangeException(nameof(value), "Hibernation must be 0, 5, 15, 30, or 60 minutes.");
        return (int)minutes;
    }

    private static int RequireTabMemoryLimit(object? value)
    {
        var limit = value is int whole ? whole : RequireNumber(value, "tabMemoryLimitMb");
        if (limit is not (0 or 250 or 400 or 700 or 1000))
            throw new ArgumentOutOfRangeException(nameof(value), "Tab memory limit must be off, 250, 400, 700 or 1000 MB.");
        return (int)limit;
    }

    private void WritePreferences(BrowserPreferences preferences)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, ".settings-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, preferences, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Preserve the save error if temporary-file cleanup also fails.
            }
        }
    }

    private sealed record StoreSnapshot(BrowserPreferences Preferences, bool HasSavedPreferences, Exception? LoadError = null);
}
