<p align="center">
  <img src="media/banner.png" alt="Corion: a free Windows browser with a caveman at the gate" width="100%">
</p>

<p align="center">
  <b>The lightest full Chromium browser for Windows. Ads and trackers stay outside. Your own AI rides along.</b>
</p>

<p align="center">
  <a href="https://corion.space">corion.space</a> ·
  <a href="docs/FEATURES.md">Features</a> ·
  <a href="docs/PERFORMANCE.md">Performance</a> ·
  <a href="docs/ROADMAP.md">Roadmap</a> ·
  <a href="docs/FAQ.md">FAQ</a> ·
  <a href="https://discord.gg/rkgWMrTamV">Discord</a>
</p>

---

> **Corion 5.0 is coming.** This page is the home of Corion's source code. The code, the installer and the
> release notes land here on release day, all of it under the GPL-3.0. Until then: watch the trailer, read
> what's coming, and hit **Watch → Custom → Releases** to hear the moment it drops.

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

Corion is a free web browser for Windows 10 and 11, made by [Coritex Network](https://coritexnetwork.online),
a small independent team. It runs on Chromium, so every site and every Chrome extension works, but it's built
around three promises:

- **Your privacy first.** Shield blocks ads and trackers on every page and every search engine. No account,
  no usage stats, no calls home to Google when it starts.
- **Light without cuts.** 5.0 goes after every megabyte and millisecond it doesn't need, without switching off
  site isolation, Shield or a single feature.
- **Yours to shape.** Themes, tints, tab positions, a floating address bar, a live mods editor, and a start page
  painted with real 10,000-year-old cave art.

## What's new in 5.0, "The new age"

| Feature | What it does |
|---|---|
| **AI Hunting** | Bring your own AI agent: Ollama or LM Studio on your PC, your own server, or a key from 14 providers. Ask about the page you're on, or let it search, open sites and play videos for you. It asks before it sends, buys or deletes anything. |
| **Lighter and faster** | The window is on screen in 0.11 s. Idle tabs give memory back, background tabs rest, and Shield no longer holds a page up while it gets ready. |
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
  <img src="media/screenshots/c5-start.webp" alt="Corion 5.0 start page with cave art, Shield bar and shortcuts" width="80%">
</p>
<p align="center">
  <img src="media/screenshots/c5-settings.webp" alt="Corion 5.0 Settings with search" width="49%">
  <img src="media/screenshots/c5-setup.webp" alt="Corion setup: pick your engine" width="49%">
</p>

## The numbers

Measured on our test PC on 26 November 2026 with a 5.0 development build, Reddit with one tab.

| | Corion 4.35 | **Corion 5.0** | Chrome |
|---|---:|---:|---:|
| Window on screen after launch | 2.35 s | **0.11 s** | 0.85 s |
| Reddit, memory in Task Manager | 794 MB | **500 MB** | 495 MB |
| Wikipedia, server reply | 6,055 ms | **50 ms** | 39 ms |
| A tab you're reading, sitting idle | ~180 MB | **75 MB** | – |

The 0.11 s is a picture of your last window; the live page takes over at about 1.7 s. Chrome still uses less
memory than Corion for the browser owns itself (216 vs 386 MB), and that's the next thing we're going after. Every number
comes from a benchmark; when we don't know yet, we say so. Details in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

## Open source

Corion 5.0 is released under the **GNU General Public License v3.0**. Read it, build it, change it, share it.
Anything you ship from it has to stay open too. See [LICENSE](LICENSE).

The name **Corion**, the caveman logo and the Coritex Network name are trademarks of Coritex Network and are not
covered by the GPL: a fork is welcome, under its own name.

When the code lands: [how to build Corion](docs/BUILDING.md) · [how to contribute](docs/CONTRIBUTING.md) ·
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
