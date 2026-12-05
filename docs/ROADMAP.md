# Roadmap

## Corion 5.0-Chromium: release

- The source code, under GPL-3.0, in this repository.
- The 5.0 installer and Corion Updater, from [corion.space](https://corion.space) and this repository's Releases.
- A signed installer, so Windows stops warning about it.

## Right after

- **Lighter still**: less memory for every tab (memory Corion owns is the number still behind Chrome) and a
  faster first page.
- **MP4 video**: H.264/AAC playback with our own build of the Chromium Embedded Framework, built in the open on
  GitHub's runners. In testing.
- A new benchmark run against Chrome, Brave, Helium and Firefox with the release build.

## 2027: Corion 5.0-Rust

A second Corion built on [Servo](https://servo.org), all in Rust. Far less memory and power, fewer features at
first, and some sites will still break. 5.0-Chromium stays for everyone who needs every site to work.

## Not planned

- An account, a sync cloud or usage stats. Corion runs on your PC.
- Protected video (Netflix, Spotify, Disney+): it needs a Widevine licence from Google. Corion opens those
  sites in the browser you choose instead.
