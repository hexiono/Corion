// UI tries from 29 Nov 2026 for the built-in pages. Set one to false to switch it off;
// its CSS only applies while <html> carries the matching data-ui-* attribute.
// The native twins (toolbar, bookmarks hint) live in UiOptions.cs.
(() => {
  const options = {
    warmSettings: false,    // 4. Settings cards and sidebar in warm brown and cream.
    boldClock: true,       // 5. Bolder start-page clock and a shorter early-build notice.
    warmSuggestions: false, // 6. Search suggestions in the same warm brown as the search bar.
    tileHover: false,       // 7. Shortcut tiles lift a little on hover, with a painted edge.
    // Round 2 (30 Nov 2026). Native ones (new-tab picture, tab slide, F11, CORION letters, !note chip) are in UiOptions.cs.
    caveError: true,       // Error page: cave-painting stickman with a snapped cable instead of the wifi tile.
    privateTorch: false,    // Private start page: darker cave with a slow torch glow.
    plain: true,           // 30 Nov: solid panels, thin borders, small corners, no glass/glow/pills (mods-plain.css).
    fewerSections: true    // Settings: 9 sections become 6 (Search History joins Shield / Privacy, Updates joins About, Extensions joins Corion Mods).
  };
  for (const [name, on] of Object.entries(options))
    if (on) document.documentElement.setAttribute('data-ui-' + name.replace(/[A-Z]/g, c => '-' + c.toLowerCase()), '');
})();
