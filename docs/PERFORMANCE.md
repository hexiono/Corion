# Corion 5.0 performance

Corion 5.0 starts from Corion 4.35 and goes after every megabyte and millisecond it doesn't need. The rule:
if you'd notice it, it doesn't get cut. Shield and site isolation stay on, extensions keep working.

## Before and after one evening of work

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

## Against four browsers

Our first full run, before that evening's work. Median of 3 runs, 30 seconds after loading.

| Browser | Startup | Reddit | New tab |
|---|---:|---:|---:|
| Corion 5.0 dev build (before) | 2,349 ms | 888 MB | 606 MB |
| Helium 0.22 | 564 ms | 892 MB | 576 MB |
| Brave | 693 ms | 744 MB | 498 MB |
| Chrome 158 | 851 ms | 493 MB | 678 MB |
| Firefox 161 | 1,563 ms | 1,384 MB | 1,105 MB |

Corion was the slowest to start and in the middle on memory, so this is the line we're racing. A new run against
all four with the release build comes next.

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
