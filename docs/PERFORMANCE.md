# Corion 5.0 performance

Corion 5.0 starts from Corion 4.35 and goes after every megabyte and millisecond it doesn't need. The rule:
if you'd notice it, it doesn't get cut. Shield and site isolation stay on, extensions keep working.

## Five browsers, one test page (27 November 2026)

Corion 5.0 against Brave, Chrome, Helium and Firefox on the same fixed test page, same PC, one window each.
Median of 2 runs. Lower is better.

| Measure | **Corion 5.0** | Brave | Chrome | Helium | Firefox |
|---|---:|---:|---:|---:|---:|
| Memory in use | **112 MB** | 718 MB | 845 MB | 871 MB | 1,211 MB |
| Memory the browser owns | **374 MB** | 508 MB | 468 MB | 554 MB | 881 MB |
| CPU while minimized | **0.18%** | 0.20% | 0.29% | 0.47% | 0.40% |
| Window on screen | 381 ms | 405 ms | 550 ms | 565 ms | **348 ms** |
| Page ready | 2,789 ms | **995 ms** | 1,276 ms | 1,297 ms | 2,619 ms |

- **Wins:** least memory in use, least memory owned, least CPU while minimized. Second to show a window.
- **Loses:** page ready. Corion was last on 27 November; that's the next job.

## Pages at start-up (29 November 2026)

Start Corion and open a page straight away. Median of 3, fixed test feed and live pages.

| | **Corion now** | Corion before | Chrome |
|---|---:|---:|---:|
| BBC, first byte | **151 ms** | 2,178 ms | 228 ms |
| BBC, loaded | **1,085 ms** | 2,938 ms | 2,415 ms |
| YouTube, loaded | 2,077 ms | 4,126 ms | **1,737 ms** |
| Test page ready | 1,907 ms | 2,239 ms | **1,026 ms** |

Graph: [bench/corion5-startup-a8c0c42-vs-1129.png](../bench/corion5-startup-a8c0c42-vs-1129.png).

## Earlier: before and after one evening of work

A 5.0 development build at the start of one evening (26 November 2026), after it, and Chrome on the same PC.
Reddit, one tab.

| Measure (lower is better) | Before | **Now** | Chrome |
|---|---:|---:|---:|
| Reddit, memory in Task Manager | 794 MB | **500 MB** | 495 MB |
| Reddit, memory Corion owns | 607 MB | **386 MB** | 216 MB |
| Main process, memory owned | 289 MB | **132 MB** | 47 MB |
| Window on screen after launch | 2.35 s | **0.11 s** | 0.85 s |
| Wikipedia, server reply | 6,055 ms | **50 ms** | 39 ms |
| Reddit tab you're reading | ~180 MB | **75 MB** | – |

- **Window on screen**: about 8 times sooner than Chrome. The first 0.11 s is a picture of your last window;
  the live page takes over at about 1.7 s.
- **Memory Corion owns**: still 170 MB more than Chrome. This is the big one left.
- "In use" is what Task Manager shows; "owned" leaves out shared code that Windows counts in every process,
  so it's the fairer number.

## Earlier: against four browsers

Our first full run, before that evening's work. Median of 3 runs, 30 seconds after loading.

| Browser | Startup | Reddit | New tab |
|---|---:|---:|---:|
| Corion 5.0 dev build (before) | 2,349 ms | 888 MB | 606 MB |
| Helium 0.22 | 564 ms | 892 MB | 576 MB |
| Brave | 693 ms | 744 MB | 498 MB |
| Chrome 158 | 851 ms | 493 MB | 678 MB |
| Firefox 161 | 1,563 ms | 1,384 MB | 1,105 MB |

Corion was the slowest to start and in the middle on memory back then. The 27 November run above is where it
stands now.

## What made the difference

- **Snapshot launch**: the window shows a picture of how you left it while Chromium starts behind it.
- **Idle tabs give memory back**: a tab you've stopped touching is trimmed to a small working set.
- **Background tabs rest**: covered and minimized windows stop drawing.
- **Shield doesn't hold pages up**: the filter engine gets ready alongside the page, not before it.
- **No calls home on start**: no requests to Google or anyone else when Corion opens.
- **No .NET in page processes**: Chromium's page, GPU and utility processes run a small native helper.

## How we measure

Measured on our test PC with Corion's own benchmark scripts (they ship in `bench/` with the source). Medians of
3 runs where noted, otherwise single runs. Idle CPU and many-tab use aren't in these tables yet. Every number
comes from a benchmark; when we don't know yet, we say so.
