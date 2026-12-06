# Adblock bundle notices and source

This directory contains third party filters, redirect resources, and JavaScript
scriptlets for Brave's `adblock-rust` 0.13.3. Each upstream work retains its own
license. The project's root license does not replace these licenses.

## Attribution

| Work | Authors and license | Preferred source included |
| --- | --- | --- |
| EasyList and EasyPrivacy | The EasyList authors (https://easylist.to/). Used under GPL 3 or later, one of the upstream dual license choices. | `source/originals/easylist.txt`, `source/originals/easyprivacy.txt` |
| uBlock filters | uBlock Origin/uAssets authors and contributors; GPL 3. | `source/originals/ublock-*.txt` |
| uBlock redirect resources and scriptlets | Raymond Hill and uBlock Origin contributors; GPL 3 or later. Brave's fork is used at the commit recorded below. | `source/vendor/brave-ublock/` |
| Brave filters | Brave authors and contributors; MPL 2.0. | `source/originals/brave-*.txt` |
| Brave custom resources and component build reference | Brave authors and contributors; MPL 2.0 except the upstream notices below. | `source/vendor/brave-adblock-resources/`, `source/vendor/brave-core-crx-packager/` |
| URLhaus blocklist | Abuse.ch URLhaus data: CC0 1.0; malware-filter tooling: MIT, copyright Ming Di Leom. | `source/originals/urlhaus-malicious.txt`; notices in `licenses/urlhaus-*` |

License texts are in `licenses/`. The EasyList license choice and attribution
are described at https://easylist.to/pages/licence.html. Original filter comments,
copyright headers, source links, and preferred modification forms are retained.

Brave's resource sources also carry these notices:

- `brave-video-bg-play.js` and `brave-video-bg-play-update.js` are based on
  Mozilla's video-bg-play (copyright 2017 Mozilla Corporation, MIT) through
  gwarser's scriptlets. See `licenses/MozillaVideoBackgroundPlay-MIT.txt` and the
  URLs in the original sources.
- `brave-disable-pageview-api.js` is based on Frank Dreßler's Disable Page
  Visibility API add-on, with the scriptlet adaptation attributed to gwarser.
  The add-on declares BSD 2-Clause; `licenses/BSD-2-Clause.txt` supplies the
  standard terms. The upstream comments, including their historical BSD URL,
  are retained.
- `vaft-ublock-origin.js` and `video-swap-new-ublock-origin.js` incorporate
  TwitchAdSolutions work, copyright 2020-present TwitchAdSolutions Contributors,
  MIT. See `licenses/TwitchAdSolutions-MIT.txt`.
- `async-sugarcoat-*` resources are retained as provided in Brave's MPL 2.0
  adblock-resources repository, with the associated SugarCoat rules and source
  link in its catalog. No new license is assigned to embedded upstream material.

## Exact revisions

| Repository | Commit used |
| --- | --- |
| https://github.com/brave/adblock-resources | `6da9b247c3368baa8b4f24cd02046e18702a6527` |
| https://github.com/brave/brave-core-crx-packager | `79a7865bf77f3c3d08c79ba407961c802b4ec582` |
| https://github.com/brave/uBlock | `4dfbb048607ec4fd19c1c252fd255df6cc653720` |

The uBlock revision is the actual `submodules/uBlock` revision in that Brave
component packager commit. Filter repository revisions, EasyList's published
commit headers, download URLs, original SHA-256 hashes, sizes, and bundle time
are recorded in `source/source-lock.json` and `manifest.json`. URLhaus is a
generated feed; its retained original file and SHA-256 identify the exact
snapshot even though the endpoint does not supply a Git commit.

## Modifications and rebuilding

The original vendored upstream JavaScript is unmodified. Corion's assembler in
`source/build-assets.mjs` serializes redirect bytes and registered scriptlet
functions to base64, retains canonical dependencies, and expresses trusted
permissions as `Resource.permission`. It uses Brave's modern function resource
format. It omits redirect entries with parameters and `google-ima-dai.js`, as
Brave's upstream assembler does. A local `package.json` enables Node's ES module
imports; it installs no packages.

The generated list files apply Brave's Chromium conditional processing and
remove Brave-only scriptlet directives from non-Brave lists. The original files
in `source/originals/` preserve the upstream source before those modifications.
The generation script, original sources, and resulting assets are all included
in this directory, so the exact generated representation can be rebuilt offline.

From the repository root, run
`powershell -NoProfile -ExecutionPolicy Bypass -File tools/update-adblock-assets.ps1`.
Node 20 or newer is required. `-RefreshLists` fetches only already curated list
URLs; `-RestoreSources` restores resource sources at their exact recorded
commits and checks their hashes. Neither switch advances scriptlet source
revisions. See `docs/architecture/BraveFilterSources.md` for the asset contract.

Distributions of this bundle must retain this notice, the license texts, and
the corresponding sources and generation script, or provide equivalent source
availability under the respective upstream license terms.
