# Corion 5.0 features

Everything new in Corion 5.0, "The new age", since 4.35. Short version on the [front page](../README.md).

## New in 5.0

- The new age: History as a timeline, address suggestions in groups (open tabs, bookmarks, !notes), new tabs, a plain find bar, new permission windows, small notices and a darker private window.
- Open source: the whole browser is in this repository, under the GPL-3.0.
- MP4 plays: H.264, AAC and HEVC video on Twitch, Instagram, X, Reddit, Dailymotion, YouTube and plain .mp4 links.
- Shield also removes YouTube ads from videos embedded on other sites (Reddit and the like).
- AI Hunting: ask your own AI agent, let it read or act on a page, with 14 providers and past chats.
- Payment cards: an encrypted vault with password, letter password, computer password or Windows Hello, plus an authenticator code.
- A caveman friend with real throwing physics, and a menu of his own.
- Lighter and faster: idle tabs give memory back, pages start sooner, Shield no longer holds pages up.
- A whole new look with round corners: menus, Settings, start page, dialogs and tool windows.
- Appearance: live preview, Light / Dark / System, tints, side peek, floating address bar, day / night cycle.
- Profiles as a list with PINs and limits; Shield, Mods, Tools, Taskbar and About redone.
- Shield on every search engine, Chrome Web Store installs, Open in Brave for protected video.
- A new setup with bookmark and login import, and Corion Updater.

## Fixed

- Fast pages can go to sleep without a reload first.
- YouTube no longer ends with 'Aw, Snap'.
- Corion no longer uses a core and refuses to close while the 'closed unexpectedly' window is open.
- Right-click menus on the start page and on pages have their background again.
- Pressing Pay on a shop no longer closes the whole browser.
- A page ended with 'Aw, Snap' comes back by itself.
- Full screen video fills the right screen and comes back properly.
- No more blank page after another window covered Corion, or after minimizing it.
- No more grey flash on new tabs, and the side panel no longer tears the page.
- Burning the data of the last tab closes the window properly.
- Corion's own error page with Retry shows again.
- The ≡ menu and the Calculator fit the screen; tool dialogs are no longer taller than it.
- One row keeps its address bar in a narrow window.
- Settings text stays readable in split view; Ctrl+F goes to the Settings search.
- corion://engines and corion://factcheck show their own name.
- The Search History passcode box keeps the cursor after a wrong code; no stuck ring on toolbar buttons.

## Still on Corion from 4.x

- **Shield**: ad, tracker and badware blocking built on Brave's adblock-rust, with 25 filter lists refreshed daily.
- **Split view** and **workspaces**.
- **Reader mode**, **Fact check this** and **Study** tools.
- **Screenshot and annotate** (Ctrl+Shift+S): visible area or full page; draw, blur, crop, copy, save.
- **!notes**: type `!yt cats` or `!w Rome` in the address bar to search a site directly.
- **Corion Mods**: change the look of the browser and its pages live.
- **Private Cave**: private windows that keep nothing.
- **Ultra Optimisation**: tabs sleep after five minutes, with a per-tab memory limit.
- **Languages**: English, Bosanski, Deutsch and Español.

## Known limits in 5.0

We'd rather tell you now than have you find out.

- Windows release: the installer is not signed yet. Corion Updater checks corion.space; live signed automatic delivery and final legal clearance remain deployment gates. Native Chromium logs are separate from the bounded managed log.
- Protected video (Netflix, Spotify, Disney+, Vimeo) needs DRM, which Corion doesn't have; Corion offers to open those sites in Brave or Edge.
- Translation opens Google Translate in a new tab after confirmation; it is online and provider/region dependent. Offline reading saves extracted text, not a complete interactive website. Workspaces omit private, local and authentication pages; notes remain in the profile. Performance modes, including Ultra Optimisation, sleep tabs but do not impose hard CPU limits.
- Shield preparation has a bounded timeout and continues navigation if the renderer is unavailable. Changing third-party ads, including YouTube variants, can still require upstream filter changes; this build does not promise all ads are blocked.
- Reminder alerts run while Corion is open and catch up after restart; this build does not install a background service.
- Music recognition uses an unofficial online endpoint and has not been checked with a live microphone. Streaming controls depend on the original site exposing media or Media Session controls; unavailable actions remain disabled.
- Physical mixed-DPI multi-monitor interaction requires hardware acceptance; layout fixtures cover narrow viewports and 100/150/200 percent scale.
- Page memory on the tab card is the page's JavaScript memory (Chromium performance.memory), not the whole process, so real use is higher than the number shown. Private, pinned, playing and Keep Awake tabs never sleep.
- Languages: Corion's own menus, buttons, tooltips and pages are translated; Chromium's built-in right-click items (Copy, Paste, Back) and some longer help text stay in English.
- Logins saved in Chrome, Edge and Brave are locked to that browser; the setup brings them through the browser's own password export (CSV).
- Payment cards have no recovery on purpose: lose every way in and the cards are gone. The security code is never kept. Windows Hello, the computer password and card forms inside payment frames are not tested yet.
