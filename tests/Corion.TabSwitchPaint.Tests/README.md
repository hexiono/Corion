# Retained CEF tab fixture

This standalone WPF executable references the previously built `Corion.dll`; it
has no `ProjectReference` and does not rebuild the application or Rust engines.
Build the application first, then run from the repository root:

```powershell
dotnet build tests/Corion.TabSwitchPaint.Tests -c Release -p:Platform=x64
$env:CORION_TEST_VIDEO = 'C:\absolute\path\to\a\local-video.webm'
& tests/Corion.TabSwitchPaint.Tests/bin/x64/Release/net10.0-windows10.0.19041.0/win-x64/Corion.TabSwitchPaint.Tests.exe
```

`FixtureAppPath` can override the compiled application directory at build time.
The optional video input enables the actual CEF video playhead/node check. The
fixture uses a temporary profile and briefly opens a visible test window.

The checks cover the native child client rectangle, renderer viewport, native
visibility, inactive hit testing, browser IDs, document nonces, unfinished form
values, navigation counts, private tabs, split view, resize and maximize. It also
prints active/inactive visibility, timer and animation-frame observations.

For the paint check, two loaded CEF documents render different solid markers.
Desktop GDI sampling first verifies that the expected native page pixels are
visible, then samples across 40 rapid selections. Unexpected intermediate
colors fail the check. PNGs and timestamped color observations are written to
`obj/update-320/tab-switch-paint`. This records sampled native presentation;
it does not claim to capture every physical display frame. An obscured fixture
or unavailable desktop capture fails its marker validation.

`--paint-baseline` runs only the native paint portion and can demonstrate the
older hidden-host behavior without requiring the new logical visibility API.
