# Roadmap

## Corion 5.0-Chromium: out now

- Done: the source code, under GPL-3.0, in this repository.
- Done: the 5.0 installer and Corion Updater, from [corion.space](https://corion.space) and this repository's Releases.
- Done: MP4 video (H.264, AAC, HEVC) with our own build of the Chromium Embedded Framework,
  [hexiono/corion-cef](https://github.com/hexiono/corion-cef), built in the open on GitHub's runners.
- Next: a signed installer, so Windows stops warning about it.

## Right after

- **Faster first page**: page ready is the one number where Chrome still wins.
- **Lighter still**: the memory Corion owns under 150 MB, down from 374 MB.
- A new benchmark run against Chrome, Brave, Helium and Firefox with the release build.

## 2027: Corion 5.0-Rust

A second Corion built on [Servo](https://servo.org), all in Rust. Far less memory and power, fewer features at
first, and some sites will still break. 5.0-Chromium stays for everyone who needs every site to work.

## Not planned

- An account, a sync cloud or usage stats. Corion runs on your PC.
- Protected video (Netflix, Spotify, Disney+): it needs a Widevine licence from Google. Corion opens those
  sites in the browser you choose instead.
