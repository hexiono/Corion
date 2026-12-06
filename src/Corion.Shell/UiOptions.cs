namespace Corion.Shell;
// UI tries from 29 Nov 2026. Each one can be switched off here (set false), or deleted with the code that checks it.
// The page-side twins live in Pages/mods-ui-options.js; keep both lists in step.
internal static class UiOptions
{
    public static readonly bool WarmChrome = false;         // off 30 Nov ("plain" look);          // 1. Warm brown tab bar and toolbar (default Charcoal theme only).
    public static readonly bool FewerToolbarIcons = true;   // 2. New profiles show fewer toolbar tools; the rest stay in the app menu.
    public static readonly bool PlainBookmarksHint = true;  // 3. Bookmarks hint is plain text, not a grey pill.
    // 4–7 are page-only (Settings, clock/notice, suggestions, tiles): see Pages/mods-ui-options.js.

    // Round 2 (30 Nov 2026). Page-side ones (cave error page, private torch, fewer Settings sections) are in mods-ui-options.js.
    public static readonly bool NewTabSnapshot = true;      // 8. New tabs show a picture of the last start page while the real one loads.
    public static readonly bool TabSlide = true;            // 9. Tabs slide into their new place when one opens, closes or moves.
    public static readonly bool CorionLetterHeaders = true; // 11. Library and Downloads get the CORION letters from the start page.
    public static readonly bool PrivateTorchChrome = false; // off 30 Nov ("plain" look);  // 12. Private windows: darker tab bar with a warm torch edge.
    public static readonly bool NoteChip = true;            // 13. Typing a !note shows the site's chip in the address bar.
    // 30 Nov, plain look: charcoal chrome (WarmChrome off), and in MainWindow.xaml every soft drop
    // shadow removed and corners 14/12/10/9/8 → 6/6/5/4/4 (git history has the old values). Pages: mods-plain.css.
}
