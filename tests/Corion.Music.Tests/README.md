# Isolated music checks

Run from the worktree root:

```powershell
dotnet run --project tests/Corion.Music.Tests/Corion.Music.Tests.csproj --verbosity quiet
node tests/Corion.Music.Tests/playback-fixtures.cjs tests/Corion.Music.Tests/obj/fixtures/scripts.json
dotnet run --project tests/Corion.Music.Tests/Corion.Music.Tests.csproj --verbosity quiet -- --live-video-fixture
```

The standalone project compiles the delivered media and finder partials against
CefSharp with a small surrounding shell fixture. It does not build the browser,
open a physical microphone, use personal streaming accounts or call Shazam.

Checks cover provider origins, credential rejection, independent private scopes,
recognition response parsing, anonymous bounded artwork, redirect and cancellation
handling, shared sleeve/record covers, WPF rendering and cleanup. The delivered
finder search method is invoked to check that private results open a private tab
and are cleared when changing to a normal scope.

Node fixtures execute the delivered scripts against original media elements,
provider controls and Media Session callbacks. They verify play/pause/stop/repeat,
previous/next, disabled controls, rejected unrelated navigation controls, document
lease retirement and automatic source-video handling without video PiP.

Rendered fixture PNGs and emitted playback scripts are in `obj/fixtures`.
These checks do not establish live Spotify/Apple compatibility. Actions are
enabled only when the current original source exposes a usable media element,
DOM button or captured Media Session callback. Unavailable actions remain disabled.

## 3.10 floating media verification

The optional live command starts an isolated CEF/WPF process and records two short
synthetic local WebM clips before playback. It uses no streaming account, network
video, microphone or personal browser profile. Both original native browser views
are hidden while the two floating windows must each produce at least three
different decoded frame hashes. The same check exercises the real Chromium
compositor crop after hidden-page DOM changes, actual native volume, mute,
play/pause and Next controls, disabled unavailable Next, widget draft geometry,
native move/resize notification, viewport restoration, source navigation,
scope changes and independent close/minimize/resume behavior.

`live-hidden-video-1.png` and `live-hidden-video-2.png` contain rendered synthetic
floating windows from that check. The regular command also verifies normalized
owner client pixel geometry and bounded portrait-frame decoding.

Corion uses one source-element GUID lease per video and creates WPF image windows,
without another browser, media source or audio stream. There is no fixed popout
count limit. Frames stay in memory, are limited to 960 by 540 pixels, and run at
most ten captures per second per window with one capture in flight per source
browser. Hidden or minimized presentation windows stop their capture timers.
Canvas frames are used when permitted; cross-origin canvas restrictions fall back
to CDP compositor cropping. When hiding a native source collapses its CSS viewport,
Corion temporarily preserves its last actual viewport metrics and restores them
when the source is shown or its last popout retires. No focus emulation or native
window reparenting is used.

Protected/DRM video and website-hidden players report that capture is unavailable.
Players inside inaccessible embedded documents may not expose a discoverable
source. Compositor crops can include a website overlay over its video. These
checks establish local CEF behavior, rather than compatibility with every live
provider or a guaranteed frame rate on every computer.
