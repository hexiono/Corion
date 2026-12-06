# Music fingerprint attribution

`src/fingerprinting/{algorithm,hanning,signature_format}.rs` is adapted from
MIT-licensed [ShazamIO-core](https://github.com/shazamio/shazamio-core), revision
`f544402eda77e806dab085384cc8394388cc32a8`, copyright 2024 dotX12.
Its license is included verbatim as LICENSE. Changes remove Python, file/codec
decoding, resampling and upstream test modules, retaining mono 16 kHz PCM entry.
The C ABI bounds inputs and contains Rust panics; no microphone/network code runs
in this library. No Python or FFmpeg runtime is bundled for recognition.

The request schema is based on [ShazamIO](https://github.com/shazamio/ShazamIO),
revision `9e97ab630a5f72b22c0fed2d16bb405ba149279a`. Its MIT license is retained
under licenses/ShazamIO. Recognition uses an unofficial community protocol,
not Apple ShazamKit or an officially supported Windows Shazam integration.
Service availability and recognition accuracy are not guaranteed.

Rust dependency licenses are bundled under licenses. The unmodified MPL-2.0
`chfft` 0.3.4 source is available to executable recipients from
[crates.io](https://crates.io/crates/chfft/0.3.4) and its
[source archive](https://crates.io/api/v1/crates/chfft/0.3.4/download).
Corion has not modified that dependency's source. Cargo.lock pins the entire
dependency graph. Only an acoustic fingerprint leaves the recognition module;
Corion does not persist the original microphone sample.
