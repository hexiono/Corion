namespace Corion.Shell;

public enum ShellAction
{
    None,
    ToggleFullscreen,
    Escape,
    NewTab,
    NewPrivateTab,
    NewWindow,
    NewPrivateWindow,
    CloseTab,
    ReopenClosedTab,
    Find,
    FindNext,
    FindPrevious,
    ZoomIn,
    ZoomOut,
    ZoomReset,
    FocusAddress,
    SearchTabs,
    Downloads,
    Performance,
    CommandPalette,
    UnifiedLibrary,
    Reload,
    ReloadIgnoringCache,
    NextTab,
    PreviousTab,
    SelectNumberedTab,
    Screenshot,
    // QA COR-013: standard browser shortcuts that did nothing.
    GoHome,
    OpenMenu,
    FocusToolbar,
    CycleFocus,
    CycleFocusBack,
    Profiles,
    SplitView,
    BookmarkPage,
    BookmarkAllTabs,
    SystemMenu
}

public readonly record struct ShellShortcut(ShellAction Action, int TabNumber = 0)
{
    public bool AllowsRepeat => Action is ShellAction.NextTab or ShellAction.PreviousTab or ShellAction.ZoomIn or ShellAction.ZoomOut;
}

/// <summary>Resolves the same shell command from WPF and native Chromium key events.</summary>
public static class ShellShortcutResolver
{
    public static ShellShortcut Resolve(int virtualKey, bool control = false, bool shift = false,
        bool alt = false, bool windows = false, bool escapeAvailable = false)
    {
        if (windows) return default;
        // Alt shortcuts. Ctrl+Alt is AltGr on many keyboard layouts and must
        // keep typing characters, so it is never a shortcut.
        if (alt && !control)
        {
            if (shift)
                return virtualKey switch
                {
                    0x54 => new(ShellAction.FocusToolbar),   // Shift+Alt+T
                    0x4E => new(ShellAction.SplitView),      // Shift+Alt+N
                    _ => default
                };
            return virtualKey switch
            {
                0x24 => new(ShellAction.GoHome),             // Alt+Home
                0x46 or 0x45 => new(ShellAction.OpenMenu),   // Alt+F, Alt+E
                0x44 => new(ShellAction.FocusAddress),       // Alt+D
                0x20 => new(ShellAction.SystemMenu),         // Alt+Space
                _ => default
            };
        }
        if (alt) return default;
        // Resolve hard reloads as well: native Chromium focus must not bypass
        // the homepage guard, and other pages retain bypass-cache semantics.
        if (virtualKey == 0x74) return new(control || shift ? ShellAction.ReloadIgnoringCache : ShellAction.Reload);
        if (control && virtualKey == 0x52) return new(shift ? ShellAction.ReloadIgnoringCache : ShellAction.Reload);
        if (!control)
        {
            if (shift && virtualKey == 0x1B) return new(ShellAction.Performance);
            if (virtualKey == 0x72) return new(shift ? ShellAction.FindPrevious : ShellAction.FindNext);
            if (virtualKey == 0x75) return new(shift ? ShellAction.CycleFocusBack : ShellAction.CycleFocus); // F6
            if (shift) return default;
            return virtualKey switch
            {
                0x7A => new(ShellAction.ToggleFullscreen),
                0x79 => new(ShellAction.FocusToolbar),       // F10
                0x1B when escapeAvailable => new(ShellAction.Escape),
                _ => default
            };
        }

        if (virtualKey == 0x09)
            return new(shift ? ShellAction.PreviousTab : ShellAction.NextTab);
        // OEM plus requires Shift on many layouts; accept either modifier form.
        if (virtualKey is 0xBB or 0x6B) return new(ShellAction.ZoomIn);
        if (virtualKey is 0xBD or 0x6D) return new(ShellAction.ZoomOut);
        if (virtualKey is 0x30 or 0x60) return new(ShellAction.ZoomReset);
        if (shift)
            return virtualKey switch
            {
                0x50 => new(ShellAction.NewPrivateTab),
                0x4E => new(ShellAction.NewPrivateWindow),
                0x41 => new(ShellAction.SearchTabs),
                0x54 => new(ShellAction.ReopenClosedTab),
                0x4C => new(ShellAction.UnifiedLibrary),
                0x53 => new(ShellAction.Screenshot),
                0x4D => new(ShellAction.Profiles),           // Ctrl+Shift+M
                0x44 => new(ShellAction.BookmarkAllTabs),    // Ctrl+Shift+D
                _ => default
            };
        if (virtualKey is >= 0x31 and <= 0x39)
            return new(ShellAction.SelectNumberedTab, virtualKey - 0x30);
        return virtualKey switch
        {
            0x54 => new(ShellAction.NewTab),
            0x4E => new(ShellAction.NewWindow),
            0x57 or 0x73 => new(ShellAction.CloseTab),       // Ctrl+W, Ctrl+F4
            0x44 => new(ShellAction.BookmarkPage),          // Ctrl+D
            0x45 => new(ShellAction.FocusAddress),          // Ctrl+E
            0x4C => new(ShellAction.FocusAddress),
            0x4A => new(ShellAction.Downloads),
            0x46 => new(ShellAction.Find),
            0x4B => new(ShellAction.CommandPalette),
            0x22 => new(ShellAction.NextTab),
            0x21 => new(ShellAction.PreviousTab),
            _ => default
        };
    }

    /// <summary>
    /// Chromium's own window shortcuts that Corion has no command for. Left alone, the Chromium engine opens its
    /// plain browser window (history, bookmarks, clear data, page source) where Shield and Corion's lists do not apply.
    /// The page still sees these keys first; only Chromium's own action is stopped.
    /// </summary>
    public static bool IsChromiumWindowShortcut(int virtualKey, bool control = false, bool shift = false, bool alt = false)
    {
        if (!control || alt) return false;
        return shift
            ? virtualKey is 0x4F or 0x2E or 0x42  // Ctrl+Shift+O, Ctrl+Shift+Delete, Ctrl+Shift+B
            : virtualKey is 0x48 or 0x55;         // Ctrl+H, Ctrl+U
    }
}
