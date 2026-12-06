# Native adblock bridge: third-party notices

This bundle accompanies `corion_adblock.dll`. It identifies all **79 registry packages** in the exact checked-in `Cargo.lock`, including build dependencies and procedural macros. Some packages execute only during compilation; the full graph is recorded so the notices also cover generated code. Versions and license expressions below come from the published crate manifests used by Cargo. No upstream crate source files were changed.

Corion's original bridge code (`src/lib.rs`, the C header, and its build configuration) follows the repository's **Unlicense**, reproduced in [licenses/corion-adblock-0.1.0/UNLICENSE.txt](licenses/corion-adblock-0.1.0/UNLICENSE.txt). That grant applies to Corion's original sources. Each upstream component retains its own license. The [LICENSE](LICENSE) beside this document is the complete **Mozilla Public License 2.0** text distributed with Brave's `adblock 0.13.3` engine.

The source links below identify the exact published source archives for every dependency, including components covered by MPL-2.0. Package copyright and author information, repository URLs, published VCS revisions, and any supplemental license provenance are retained in each package's `PROVENANCE.txt`. Upstream license, copyright, and notice files are copied verbatim, including the Unicode license embedded in `regex-syntax` and all licenses required by `unicode-ident`. Filename suffixes are adjusted to `.txt` for packaging.

License expressions are reproduced as upstream declares them. Historical `MIT/Apache-2.0` expressions indicate alternative licenses. All license alternatives supplied by the crate are retained; `psl` supplies an MIT text, which is included here. No package in this Cargo graph declares a BSD license. Rust's own library notice below retains its additional third-party terms.

## Exact locked packages

| Crate and version | Declared license expression | Exact published source | Bundled license texts |
| --- | --- | --- | --- |
| `adblock 0.13.3` | `MPL-2.0` | [crate archive](https://crates.io/api/v1/crates/adblock/0.13.3/download) | [LICENSE.txt](licenses/adblock-0.13.3/LICENSE.txt) |
| `addr 0.15.6` | `MIT/Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/addr/0.15.6/download) | [LICENSE.txt](licenses/addr-0.15.6/LICENSE.txt), [LICENSE-APACHE.txt](licenses/addr-0.15.6/LICENSE-APACHE.txt) |
| `aho-corasick 1.1.5` | `Unlicense OR MIT` | [crate archive](https://crates.io/api/v1/crates/aho-corasick/1.1.5/download) | [COPYING.txt](licenses/aho-corasick-1.1.5/COPYING.txt), [LICENSE-MIT.txt](licenses/aho-corasick-1.1.5/LICENSE-MIT.txt) |
| `arrayvec 0.7.8` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/arrayvec/0.7.8/download) | [LICENSE-APACHE.txt](licenses/arrayvec-0.7.8/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/arrayvec-0.7.8/LICENSE-MIT.txt) |
| `base64 0.22.1` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/base64/0.22.1/download) | [LICENSE-APACHE.txt](licenses/base64-0.22.1/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/base64-0.22.1/LICENSE-MIT.txt) |
| `bitflags 2.13.2` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/bitflags/2.13.2/download) | [LICENSE-APACHE.txt](licenses/bitflags-2.13.2/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/bitflags-2.13.2/LICENSE-MIT.txt) |
| `cssparser 0.35.0` | `MPL-2.0` | [crate archive](https://crates.io/api/v1/crates/cssparser/0.35.0/download) | [LICENSE.txt](licenses/cssparser-0.35.0/LICENSE.txt) |
| `cssparser-macros 0.6.1` | `MPL-2.0` | [crate archive](https://crates.io/api/v1/crates/cssparser-macros/0.6.1/download) | [LICENSE.txt](licenses/cssparser-macros-0.6.1/LICENSE.txt) |
| `derive_more 2.1.1` | `MIT` | [crate archive](https://crates.io/api/v1/crates/derive_more/2.1.1/download) | [LICENSE.txt](licenses/derive_more-2.1.1/LICENSE.txt) |
| `derive_more-impl 2.1.1` | `MIT` | [crate archive](https://crates.io/api/v1/crates/derive_more-impl/2.1.1/download) | [LICENSE.txt](licenses/derive_more-impl-2.1.1/LICENSE.txt) |
| `displaydoc 0.2.7` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/displaydoc/0.2.7/download) | [LICENSE-APACHE.txt](licenses/displaydoc-0.2.7/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/displaydoc-0.2.7/LICENSE-MIT.txt) |
| `dtoa 1.0.11` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/dtoa/1.0.11/download) | [LICENSE-APACHE.txt](licenses/dtoa-1.0.11/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/dtoa-1.0.11/LICENSE-MIT.txt) |
| `dtoa-short 0.3.5` | `MPL-2.0` | [crate archive](https://crates.io/api/v1/crates/dtoa-short/0.3.5/download) | [LICENSE.txt](licenses/dtoa-short-0.3.5/LICENSE.txt) |
| `either 1.19.0` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/either/1.19.0/download) | [LICENSE-APACHE.txt](licenses/either-1.19.0/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/either-1.19.0/LICENSE-MIT.txt) |
| `flatbuffers 25.12.19` | `Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/flatbuffers/25.12.19/download) | [LICENSE-APACHE.txt](licenses/flatbuffers-25.12.19/LICENSE-APACHE.txt) |
| `form_urlencoded 1.2.2` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/form_urlencoded/1.2.2/download) | [LICENSE-APACHE.txt](licenses/form_urlencoded-1.2.2/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/form_urlencoded-1.2.2/LICENSE-MIT.txt) |
| `icu_collections 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_collections/2.3.0/download) | [LICENSE.txt](licenses/icu_collections-2.3.0/LICENSE.txt) |
| `icu_locale_core 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_locale_core/2.3.0/download) | [LICENSE.txt](licenses/icu_locale_core-2.3.0/LICENSE.txt) |
| `icu_normalizer 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_normalizer/2.3.0/download) | [LICENSE.txt](licenses/icu_normalizer-2.3.0/LICENSE.txt) |
| `icu_normalizer_data 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_normalizer_data/2.3.0/download) | [LICENSE.txt](licenses/icu_normalizer_data-2.3.0/LICENSE.txt) |
| `icu_properties 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_properties/2.3.0/download) | [LICENSE.txt](licenses/icu_properties-2.3.0/LICENSE.txt) |
| `icu_properties_data 2.3.0` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_properties_data/2.3.0/download) | [LICENSE.txt](licenses/icu_properties_data-2.3.0/LICENSE.txt) |
| `icu_provider 2.3.1` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/icu_provider/2.3.1/download) | [LICENSE.txt](licenses/icu_provider-2.3.1/LICENSE.txt) |
| `idna 1.1.0` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/idna/1.1.0/download) | [LICENSE-APACHE.txt](licenses/idna-1.1.0/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/idna-1.1.0/LICENSE-MIT.txt) |
| `idna_adapter 1.2.2` | `Apache-2.0 OR MIT` | [crate archive](https://crates.io/api/v1/crates/idna_adapter/1.2.2/download) | [LICENSE-APACHE.txt](licenses/idna_adapter-1.2.2/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/idna_adapter-1.2.2/LICENSE-MIT.txt) |
| `itertools 0.14.0` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/itertools/0.14.0/download) | [LICENSE-APACHE.txt](licenses/itertools-0.14.0/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/itertools-0.14.0/LICENSE-MIT.txt) |
| `itoa 1.0.18` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/itoa/1.0.18/download) | [LICENSE-APACHE.txt](licenses/itoa-1.0.18/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/itoa-1.0.18/LICENSE-MIT.txt) |
| `litemap 0.8.3` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/litemap/0.8.3/download) | [LICENSE.txt](licenses/litemap-0.8.3/LICENSE.txt) |
| `log 0.4.34` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/log/0.4.34/download) | [LICENSE-APACHE.txt](licenses/log-0.4.34/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/log-0.4.34/LICENSE-MIT.txt) |
| `memchr 2.8.3` | `Unlicense OR MIT` | [crate archive](https://crates.io/api/v1/crates/memchr/2.8.3/download) | [COPYING.txt](licenses/memchr-2.8.3/COPYING.txt), [LICENSE-MIT.txt](licenses/memchr-2.8.3/LICENSE-MIT.txt) |
| `new_debug_unreachable 1.0.6` | `MIT` | [crate archive](https://crates.io/api/v1/crates/new_debug_unreachable/1.0.6/download) | [LICENSE-MIT.txt](licenses/new_debug_unreachable-1.0.6/LICENSE-MIT.txt) |
| `percent-encoding 2.3.2` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/percent-encoding/2.3.2/download) | [LICENSE-APACHE.txt](licenses/percent-encoding-2.3.2/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/percent-encoding-2.3.2/LICENSE-MIT.txt) |
| `phf 0.11.3` | `MIT` | [crate archive](https://crates.io/api/v1/crates/phf/0.11.3/download) | [LICENSE.txt](licenses/phf-0.11.3/LICENSE.txt) |
| `phf_codegen 0.11.3` | `MIT` | [crate archive](https://crates.io/api/v1/crates/phf_codegen/0.11.3/download) | [LICENSE.txt](licenses/phf_codegen-0.11.3/LICENSE.txt) |
| `phf_generator 0.11.3` | `MIT` | [crate archive](https://crates.io/api/v1/crates/phf_generator/0.11.3/download) | [LICENSE.txt](licenses/phf_generator-0.11.3/LICENSE.txt) |
| `phf_macros 0.11.3` | `MIT` | [crate archive](https://crates.io/api/v1/crates/phf_macros/0.11.3/download) | [LICENSE.txt](licenses/phf_macros-0.11.3/LICENSE.txt) |
| `phf_shared 0.11.3` | `MIT` | [crate archive](https://crates.io/api/v1/crates/phf_shared/0.11.3/download) | [LICENSE.txt](licenses/phf_shared-0.11.3/LICENSE.txt) |
| `potential_utf 0.1.6` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/potential_utf/0.1.6/download) | [LICENSE.txt](licenses/potential_utf-0.1.6/LICENSE.txt) |
| `precomputed-hash 0.1.1` | `MIT` | [crate archive](https://crates.io/api/v1/crates/precomputed-hash/0.1.1/download) | [LICENSE.txt](licenses/precomputed-hash-0.1.1/LICENSE.txt) |
| `proc-macro2 1.0.107` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/proc-macro2/1.0.107/download) | [LICENSE-APACHE.txt](licenses/proc-macro2-1.0.107/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/proc-macro2-1.0.107/LICENSE-MIT.txt) |
| `psl 2.1.241` | `MIT/Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/psl/2.1.241/download) | [LICENSE.txt](licenses/psl-2.1.241/LICENSE.txt) |
| `psl-types 2.0.11` | `MIT/Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/psl-types/2.0.11/download) | [LICENSE.txt](licenses/psl-types-2.0.11/LICENSE.txt), [LICENSE-APACHE.txt](licenses/psl-types-2.0.11/LICENSE-APACHE.txt) |
| `quote 1.0.47` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/quote/1.0.47/download) | [LICENSE-APACHE.txt](licenses/quote-1.0.47/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/quote-1.0.47/LICENSE-MIT.txt) |
| `rand 0.8.8` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/rand/0.8.8/download) | [COPYRIGHT.txt](licenses/rand-0.8.8/COPYRIGHT.txt), [LICENSE-APACHE.txt](licenses/rand-0.8.8/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/rand-0.8.8/LICENSE-MIT.txt) |
| `rand_core 0.6.4` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/rand_core/0.6.4/download) | [COPYRIGHT.txt](licenses/rand_core-0.6.4/COPYRIGHT.txt), [LICENSE-APACHE.txt](licenses/rand_core-0.6.4/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/rand_core-0.6.4/LICENSE-MIT.txt) |
| `regex 1.13.1` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/regex/1.13.1/download) | [LICENSE-APACHE.txt](licenses/regex-1.13.1/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/regex-1.13.1/LICENSE-MIT.txt) |
| `regex-automata 0.4.18` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/regex-automata/0.4.18/download) | [LICENSE-APACHE.txt](licenses/regex-automata-0.4.18/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/regex-automata-0.4.18/LICENSE-MIT.txt) |
| `regex-syntax 0.8.11` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/regex-syntax/0.8.11/download) | [LICENSE-APACHE.txt](licenses/regex-syntax-0.8.11/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/regex-syntax-0.8.11/LICENSE-MIT.txt), [src/unicode_tables/LICENSE-UNICODE.txt](licenses/regex-syntax-0.8.11/src/unicode_tables/LICENSE-UNICODE.txt) |
| `rustc-hash 2.1.3` | `Apache-2.0 OR MIT` | [crate archive](https://crates.io/api/v1/crates/rustc-hash/2.1.3/download) | [LICENSE-APACHE.txt](licenses/rustc-hash-2.1.3/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/rustc-hash-2.1.3/LICENSE-MIT.txt) |
| `rustc_version 0.4.1` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/rustc_version/0.4.1/download) | [LICENSE-APACHE.txt](licenses/rustc_version-0.4.1/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/rustc_version-0.4.1/LICENSE-MIT.txt) |
| `seahash 4.1.0` | `MIT` | [crate archive](https://crates.io/api/v1/crates/seahash/4.1.0/download) | [LICENSE-MIT.txt](licenses/seahash-4.1.0/LICENSE-MIT.txt) |
| `selectors 0.32.0` | `MPL-2.0` | [crate archive](https://crates.io/api/v1/crates/selectors/0.32.0/download) | [LICENSE-MPL-2.0.txt](licenses/selectors-0.32.0/LICENSE-MPL-2.0.txt) |
| `semver 1.0.28` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/semver/1.0.28/download) | [LICENSE-APACHE.txt](licenses/semver-1.0.28/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/semver-1.0.28/LICENSE-MIT.txt) |
| `serde 1.0.229` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/serde/1.0.229/download) | [LICENSE-APACHE.txt](licenses/serde-1.0.229/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/serde-1.0.229/LICENSE-MIT.txt) |
| `serde_core 1.0.229` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/serde_core/1.0.229/download) | [LICENSE-APACHE.txt](licenses/serde_core-1.0.229/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/serde_core-1.0.229/LICENSE-MIT.txt) |
| `serde_derive 1.0.229` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/serde_derive/1.0.229/download) | [LICENSE-APACHE.txt](licenses/serde_derive-1.0.229/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/serde_derive-1.0.229/LICENSE-MIT.txt) |
| `serde_json 1.0.151` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/serde_json/1.0.151/download) | [LICENSE-APACHE.txt](licenses/serde_json-1.0.151/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/serde_json-1.0.151/LICENSE-MIT.txt) |
| `servo_arc 0.4.3` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/servo_arc/0.4.3/download) | [LICENSE-APACHE.txt](licenses/servo_arc-0.4.3/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/servo_arc-0.4.3/LICENSE-MIT.txt) |
| `siphasher 1.0.4` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/siphasher/1.0.4/download) | [COPYING.txt](licenses/siphasher-1.0.4/COPYING.txt), [LICENSE-APACHE.txt](licenses/siphasher-1.0.4/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/siphasher-1.0.4/LICENSE-MIT.txt) |
| `smallvec 1.16.2` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/smallvec/1.16.2/download) | [LICENSE-APACHE.txt](licenses/smallvec-1.16.2/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/smallvec-1.16.2/LICENSE-MIT.txt) |
| `stable_deref_trait 1.2.1` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/stable_deref_trait/1.2.1/download) | [LICENSE-APACHE.txt](licenses/stable_deref_trait-1.2.1/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/stable_deref_trait-1.2.1/LICENSE-MIT.txt) |
| `syn 2.0.119` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/syn/2.0.119/download) | [LICENSE-APACHE.txt](licenses/syn-2.0.119/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/syn-2.0.119/LICENSE-MIT.txt) |
| `syn 3.0.6` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/syn/3.0.6/download) | [LICENSE-APACHE.txt](licenses/syn-3.0.6/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/syn-3.0.6/LICENSE-MIT.txt) |
| `synstructure 0.14.0` | `MIT` | [crate archive](https://crates.io/api/v1/crates/synstructure/0.14.0/download) | [LICENSE.txt](licenses/synstructure-0.14.0/LICENSE.txt) |
| `thiserror 1.0.69` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/thiserror/1.0.69/download) | [LICENSE-APACHE.txt](licenses/thiserror-1.0.69/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/thiserror-1.0.69/LICENSE-MIT.txt) |
| `thiserror-impl 1.0.69` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/thiserror-impl/1.0.69/download) | [LICENSE-APACHE.txt](licenses/thiserror-impl-1.0.69/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/thiserror-impl-1.0.69/LICENSE-MIT.txt) |
| `tinystr 0.8.4` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/tinystr/0.8.4/download) | [LICENSE.txt](licenses/tinystr-0.8.4/LICENSE.txt) |
| `unicode-ident 1.0.26` | `(MIT OR Apache-2.0) AND Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/unicode-ident/1.0.26/download) | [LICENSE-APACHE.txt](licenses/unicode-ident-1.0.26/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/unicode-ident-1.0.26/LICENSE-MIT.txt), [LICENSE-UNICODE.txt](licenses/unicode-ident-1.0.26/LICENSE-UNICODE.txt) |
| `url 2.5.8` | `MIT OR Apache-2.0` | [crate archive](https://crates.io/api/v1/crates/url/2.5.8/download) | [LICENSE-APACHE.txt](licenses/url-2.5.8/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/url-2.5.8/LICENSE-MIT.txt) |
| `utf8_iter 1.0.4` | `Apache-2.0 OR MIT` | [crate archive](https://crates.io/api/v1/crates/utf8_iter/1.0.4/download) | [COPYRIGHT.txt](licenses/utf8_iter-1.0.4/COPYRIGHT.txt), [LICENSE-APACHE.txt](licenses/utf8_iter-1.0.4/LICENSE-APACHE.txt), [LICENSE-MIT.txt](licenses/utf8_iter-1.0.4/LICENSE-MIT.txt) |
| `writeable 0.6.4` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/writeable/0.6.4/download) | [LICENSE.txt](licenses/writeable-0.6.4/LICENSE.txt) |
| `yoke 0.8.3` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/yoke/0.8.3/download) | [LICENSE.txt](licenses/yoke-0.8.3/LICENSE.txt) |
| `yoke-derive 0.8.4` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/yoke-derive/0.8.4/download) | [LICENSE.txt](licenses/yoke-derive-0.8.4/LICENSE.txt) |
| `zerofrom 0.1.8` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/zerofrom/0.1.8/download) | [LICENSE.txt](licenses/zerofrom-0.1.8/LICENSE.txt) |
| `zerofrom-derive 0.1.8` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/zerofrom-derive/0.1.8/download) | [LICENSE.txt](licenses/zerofrom-derive-0.1.8/LICENSE.txt) |
| `zerotrie 0.2.5` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/zerotrie/0.2.5/download) | [LICENSE.txt](licenses/zerotrie-0.2.5/LICENSE.txt) |
| `zerovec 0.11.8` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/zerovec/0.11.8/download) | [LICENSE.txt](licenses/zerovec-0.11.8/LICENSE.txt) |
| `zerovec-derive 0.11.6` | `Unicode-3.0` | [crate archive](https://crates.io/api/v1/crates/zerovec-derive/0.11.6/download) | [LICENSE.txt](licenses/zerovec-derive-0.11.6/LICENSE.txt) |
| `zmij 1.0.23` | `MIT` | [crate archive](https://crates.io/api/v1/crates/zmij/1.0.23/download) | [LICENSE-MIT.txt](licenses/zmij-1.0.23/LICENSE-MIT.txt) |

## Supplemental upstream texts

Three published packages omit standalone license files:

- `flatbuffers 25.12.19`: the Apache-2.0 text is copied from upstream commit `7e163021e59cca4f8e1e35a7c828b5c6b7915953`, the exact VCS revision recorded by the crate. Google copyright notices from the published runtime sources are preserved in its provenance file.
- `seahash 4.1.0`: its manifest declares MIT. The original SeaHash/TFS author's MIT notice is copied from the official historical upstream repository at commit `2699646dbff238825aed517a017a8bc2d4c903aa`. Its provenance file also retains the current crate authors and exact source revision; the historical text is identified separately.
- `selectors 0.32.0`: its manifest and per-file notices specify MPL-2.0. The complete standard MPL-2.0 text is supplied from `adblock 0.13.3` and that supplementation is recorded in its provenance file.

## Rust standard library

The delivered native DLL was compiled with **rustc 1.99.0 (b940084d7 2026-09-28)** for `x86_64-pc-windows-msvc`. Rust's standard library copyright, license, and additional dependency notices are included in [licenses/rust-standard-library-1.99.0/COPYRIGHT-library.txt](licenses/rust-standard-library-1.99.0/COPYRIGHT-library.txt). This text is extracted from the toolchain's `share/doc/rust/COPYRIGHT-library.html`, retaining the notice content.

The build script chooses installed Cargo or the repository's local Rust installation. Cargo dependencies are pinned by `Cargo.lock`; `rust-toolchain.toml` pins the compiler to Rust 1.99.0. When intentionally changing that compiler version, update the standard library notices before distributing the rebuilt DLL.

Microsoft's Visual C++ runtime and the Windows system libraries are dynamically linked system dependencies. This bundle describes the Rust native bridge; Chromium, CefSharp, and filter-list/resource notices accompany their respective assets elsewhere in Corion's distribution.
