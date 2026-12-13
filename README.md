<p align="center">
  <img src="media/banner.png" alt="Corion: a free Windows browser with a caveman at the gate" width="100%">
</p>

<p align="center">
  <b>The lightest full Chromium browser for Windows. Ads and trackers stay outside. Your own AI rides along.</b>
</p>

<p align="center">
  <a href="https://github.com/hexiono/Corion/releases/latest"><img src="https://img.shields.io/github/v/release/hexiono/Corion?label=Corion&color=1f6feb" alt="Latest release"></a>
  <a href="https://github.com/hexiono/Corion/releases"><img src="https://img.shields.io/github/downloads/hexiono/Corion/total?color=1f6feb" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/hexiono/Corion?color=1f6feb" alt="GPL-3.0"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-1f6feb" alt="Windows 10 and 11">
  <a href="https://discord.gg/coritexnetwork"><img src="https://img.shields.io/badge/Discord-join-1f6feb" alt="Discord"></a>
</p>

<p align="center">
  <a href="https://corion.space">corion.space</a> ·
  <a href="docs/FEATURES.md">Features</a> ·
  <a href="docs/PERFORMANCE.md">Performance</a> ·
  <a href="docs/ROADMAP.md">Roadmap</a> ·
  <a href="docs/FAQ.md">FAQ</a> ·
  <a href="https://archive.corion.space">Documentation</a> ·
  <a href="https://discord.gg/coritexnetwork">Discord</a>
</p>

---

> **Corion 5.0.1 is out.** [Download the installer](https://github.com/hexiono/Corion/releases/latest) (Windows 10 and 11, 64-bit). The source code is right here, under the GPL-3.0. The installer isn't code-signed yet, so Windows SmartScreen may warn you: choose **More info → Run anyway**. [How to check your download is the real file](https://corion.space/code-signing).
>
> If Corion saves you memory, a ⭐ helps other people find it.

## The trailer

<p align="center">
  <a href="media/corion-trailer.mp4"><img src="media/trailer-preview.webp" alt="Corion trailer, The Hunt" width="80%"></a>
</p>

<p align="center">
  <a href="media/corion-trailer.mp4"><b>▶ Watch "The Hunt" (29 s, 16:9)</b></a> ·
  <a href="media/corion-trailer-phone.mp4">Phone cut (9:16)</a>
</p>

They told you it was free. The search engine, the feed, the smart speaker. Watched, logged, packaged, sold.
So we built a gate, and put a caveman on it.

## What Corion is

Corion is a free web browser for Windows 10 and 11, made by [Coritex Network](https://coritexnetwork.com),
a small independent team. It runs on Chromium, so every site and every Chrome extension works, but it's built
around three promises:

- **Your privacy first.** Shield blocks ads and trackers on every page and every search engine. No account,
  no usage stats, no calls home to Google when it starts.
- **Light without cuts.** 5.0 goes after every megabyte and millisecond it doesn't need, without switching off
  site isolation, Shield or a single feature.
- **Yours to shape.** Themes, tints, tab positions, a floating address bar, a live mods editor, and a start page
  painted with real 10,000-year-old cave art.

Corion Browser isn't related to Orion, the browser by Kagi. The names only look alike.

## What's new in 5.0, "The new age"

| Feature | What it does |
|---|---|
| **AI Hunting** | Bring your own AI agent: Ollama or LM Studio on your PC, your own server, or a key from 14 providers. Ask about the page you're on, or let it search, open sites and play videos for you. It asks before it sends, buys or deletes anything. |
| **Lighter and faster** | The least memory of five browsers on our test PC: 112 MB in use where Chrome used 845. Idle tabs give memory back, background tabs rest, and Shield no longer holds a page up while it gets ready. |
| **MP4 plays** | H.264, AAC and HEVC video works on Twitch, Instagram, X, Reddit, Dailymotion, YouTube and plain .mp4 links, with our own [CEF build](https://github.com/hexiono/corion-cef). |
| **A whole new look** | New ≡ menu, Corion's own right-click menus, a searchable Settings page, redrawn dialogs and tab previews. Plain, calm, round corners. |
| **Shield everywhere** | Ad and tracker blocking on Google, Bing, Brave Search, DuckDuckGo and the rest, with totals for today, this week and all time. A Rust engine with 25 filter lists, refreshed daily. |
| **Payment cards** | An encrypted card vault (AES-256) that opens only with the lock you choose, Windows Hello included. The security code is never kept. |
| **Profiles** | Profiles as a list, a start-up picker, and per-profile PINs, limits and blocked sites. |
| **Make it yours** | Light, Dark or System with live preview, six tints, tabs on any side, side peek and a start page that follows day and night. |
| **A caveman friend** | He lives at the bottom of your window. Pick him up by his furs, throw him, hand him a task. Or let him sleep. |
| **New setup** | Brings your bookmarks and logins over from Chrome, Edge and Brave, plus Corion Updater for updates. |

The full list is in [docs/FEATURES.md](docs/FEATURES.md).

## Screenshots

<p align="center">
  <img src="media/screenshots/c5-start-day.webp" alt="Corion 5.0 start page: CORION with the cave horse inside the letters, quick links, search and Shield" width="80%">
</p>
<p align="center">
  <img src="media/screenshots/c5-split.webp" alt="Split view: two Wikipedia pages side by side" width="49%">
  <img src="media/screenshots/c5-settings.webp" alt="Corion 5.0 Settings" width="49%">
</p>
<p align="center">
  <img src="media/screenshots/c5-ai-connect.webp" alt="AI Hunting: connect Ollama, LM Studio or an API key" width="49%">
  <img src="media/screenshots/c5-shield-set.webp" alt="Shield settings: the caveman hunting, blocked counts and filter lists" width="49%">
</p>
<p align="center">
  <img src="media/screenshots/c5-private.webp" alt="A private window" width="49%">
  <img src="media/screenshots/c5-appearance.webp" alt="Appearance: wallpapers and where your tabs live" width="49%">
</p>

## The numbers

Five browsers on the same fixed test page, same PC, one window each. Measured 27 November 2026 with a 5.0 build,
median of 2 runs. Lower is better.

| | **Corion 5.0** | Brave | Chrome | Helium | Firefox |
|---|---:|---:|---:|---:|---:|
| Memory in use (Task Manager) | **112 MB** | 718 MB | 845 MB | 871 MB | 1,211 MB |
| Memory the browser owns | **374 MB** | 508 MB | 468 MB | 554 MB | 881 MB |
| CPU while minimized | **0.18%** | 0.20% | 0.29% | 0.47% | 0.40% |
| Window on screen | 381 ms | 405 ms | 550 ms | 565 ms | **348 ms** |
| Page ready | 2,789 ms | **995 ms** | 1,276 ms | 1,297 ms | 2,619 ms |

Corion used the least memory and the least CPU of all five. Page ready is the one we still lose: two days later
it was down to 1,907 ms (Chrome 1,026), and closing that gap is next. At start-up the BBC now loads in 1,085 ms
in Corion and 2,415 ms in Chrome. Every number comes from a benchmark; when we don't know yet, we say so.
Details in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

## Open source

Corion 5.0 is released under the **GNU General Public License v3.0**. Read it, build it, change it, share it.
Anything you ship from it has to stay open too. See [LICENSE](LICENSE).

The name **Corion**, the caveman logo and the Coritex Network name are trademarks of Coritex Network and are not
covered by the GPL: a fork is welcome, under its own name.

Build it yourself: [how to build Corion](docs/BUILDING.md) · [how to contribute](docs/CONTRIBUTING.md) ·
[reporting a security issue](docs/SECURITY.md)

## Two engines, one Corion

- **5.0-Chromium** (this release): Corion 4.35 rebuilt to be the lightest full Chromium browser. Every site
  works, extensions included.
- **5.0-Rust** (2027): built on Servo, all in Rust. Far less memory and power, fewer features at first.

## Credits

Built by **Coritex Network**: Hexiono, Duck007, Armadillo122 and Venu.
Cave art: Bhimbetka rock shelters, India, photographed by Bernard Gagnon (CC BY-SA 3.0).
Corion stands on [Chromium](https://www.chromium.org), [CEF](https://github.com/chromiumembedded/cef),
[CefSharp](https://github.com/cefsharp/CefSharp) and [Brave's adblock-rust](https://github.com/brave/adblock-rust).

<p align="center"><sub>© 2026 Coritex Network · <a href="https://corion.space">corion.space</a></sub></p>
