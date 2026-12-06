# QRCoder

Corion pins QRCoder **1.8.0**, under the MIT license. The unmodified dependency
generates phone-handoff QR images locally; it does not contact a QR service.

- [Official release](https://github.com/Shane32/QRCoder/releases/tag/v1.8.0)
- [Pinned PNG renderer](https://github.com/Shane32/QRCoder/blob/v1.8.0/QRCoder/PngByteQRCode.cs)
- [License](https://github.com/Shane32/QRCoder/blob/v1.8.0/LICENSE.txt)

The PNG renderer is managed code and uses no extra native graphics runtime for
this feature. Corion uses black/white modules, error correction M and the
library's four-module quiet zone; it never embeds a logo over the QR matrix.
