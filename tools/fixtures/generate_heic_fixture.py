"""Generates tests/PearlPhotos.Tests/Fixtures/Heic/synthetic-irot-exif6.heic.

Synthetic test image only: two flat colour blocks and made-up EXIF (no camera, no person, no location).
Dev-time tool, not an app dependency. Requires: pip install pillow pillow-heif (tested with pillow-heif 1.8.0,
libheif 1.23.4). pillow-heif passes the EXIF Orientation to libheif, which writes a matching container
rotation (irot), so the file looks like an iPhone HEIC: pixels stored landscape, irot + EXIF Orientation 6.

Usage: python generate_heic_fixture.py <output.heic>
"""
import sys
from PIL import Image
import pillow_heif
pillow_heif.register_heif_opener()
out = sys.argv[1]
img = Image.new("RGB", (64, 32), (220, 30, 30))
img.paste((30, 60, 220), (32, 0, 64, 32))
exif = Image.Exif()
exif[0x010F] = "Pearl Test Fixture"   # Make
exif[0x0110] = "Synthetic HEIC"       # Model
exif[0x0112] = 6                      # Orientation: rotate 90 CW to display
ifd = exif.get_ifd(0x8769)
ifd[0x9003] = "2024:05:06 07:08:09"   # DateTimeOriginal
ifd[0x9011] = "+02:00"                # OffsetTimeOriginal
img.save(out, format="HEIF", exif=exif.tobytes(), quality=90)
