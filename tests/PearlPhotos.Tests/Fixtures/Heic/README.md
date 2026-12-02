# HEIC test fixtures

| File | Content | Provenance |
| --- | --- | --- |
| `synthetic-irot-exif6.heic` (784 bytes) | 64x32 stored pixels, left half red, right half blue; container rotation `irot` 90° clockwise plus EXIF Orientation 6; EXIF Make `Pearl Test Fixture`, Model `Synthetic HEIC`, DateTimeOriginal `2024:05:06 07:08:09` with offset `+02:00`. Displayed upright it is 32x64 with red on top. | Generated for this repository by `tools/fixtures/generate_heic_fixture.py` (Pillow + pillow-heif / libheif, HEVC encoded). Synthetic image, no personal data, dedicated to the public domain (CC0). SHA-256 `7a70e435bab8d4f27914474ccd77e817f4e8d5f5030367d090ed747dd0cd974b`. |

`../Orientation/iphone-style-irot-exif6.heic` is an older single-colour synthetic HEIC with the same `irot` + EXIF 6 layout (no date or camera fields), used by the orientation tests.

Decoding uses the libheif/libde265 build that ships inside Magick.NET, not a Windows codec, so these tests do not need
the Windows "HEVC Video Extensions".
