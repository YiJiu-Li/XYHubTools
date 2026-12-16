# Bundled image compressor provenance

All tools run as separate processes launched by XY Hub. Executables are unmodified upstream binaries.

## oxipng (lossless PNG)

- Version: **10.2.1**
- Upstream: https://github.com/oxipng/oxipng
- Release page: https://github.com/oxipng/oxipng/releases/tag/v10.2.1
- Downloaded archive: https://github.com/oxipng/oxipng/releases/download/v10.2.1/oxipng-10.2.1-x86_64-pc-windows-msvc.zip
- Archive SHA-256: `7E940F83EE46874B73F53031F96A15834CB70B220AF27391FB06FE7B4DD798E1`
- License: **MIT**. The unmodified upstream `LICENSE.txt` is included as `LICENSE-oxipng.txt`.

## pngquant (lossy PNG)

- Version: **2.17.0 (September 2021)** (official Windows binary)
- Upstream: https://pngquant.org/
- Downloaded archive: https://pngquant.org/pngquant-windows.zip
- Archive SHA-256: `BD0257AEECCFE446A4CD764927E26F8AF6051796F28ABED104307284107B120D`
- License: **GNU General Public License v3** (dual-licensed with a commercial option upstream). The unmodified upstream `COPYRIGHT` and `README.txt` are included as `COPYRIGHT-pngquant.txt` and `README-pngquant.txt`.

## jpegoptim (JPEG)

- Version: **1.5.7 (Win64, built with MozJPEG / libjpeg-turbo)**
- Upstream: https://github.com/tjko/jpegoptim
- Release page: https://github.com/tjko/jpegoptim/releases/tag/v1.5.7
- Downloaded archive: https://github.com/tjko/jpegoptim/releases/download/v1.5.7/jpegoptim-1.5.7-x64-windows.zip
- Archive SHA-256: `9B6828051AF16798A747EBE9F0836E7031492706949E671D988A718EEE875EA0`
- License: **GNU General Public License v3**. The unmodified upstream `LICENSE` and `COPYRIGHT` are included as `LICENSE-jpegoptim.txt` and `COPYRIGHT-jpegoptim.txt`.

## Bundled executables

| File | SHA-256 |
| --- | --- |
| `oxipng.exe` | `35AE3980AB831AF64F4AECC98F69B81BFA146FA750A61D17EBBB12520128CBC8` |
| `pngquant.exe` | `7AADAD6A50AA5C40CFCB20F9478C92F6030360A3424BC262CE383DC1E97FB86A` |
| `jpegoptim.exe` | `899FFC8E10A02937FFC0EEB340000306B976F5E7E5691191D82D6E0ABC97E215` |

The archives were checksum-verified before extraction. This directory sits next to a `~` suffix folder (`TextureCompressor~`), so Unity does not import the executables or documents as assets.
