# Orientation

Cameras and phones often store pixels in the sensor's orientation and record how to turn them for display.
Pearl applies that transform **exactly once**, from one model, in every place an image is shown. Original files are
never rotated or rewritten.

## One model

`DisplayOrientation` (Core) describes how stored pixels become upright: first mirror left-right (optional), then turn
clockwise by 0, 90, 180 or 270 degrees.

| Source | Where the orientation comes from |
| --- | --- |
| JPEG, TIFF, PNG and other stills | EXIF Orientation 1-8 (`FromExif`); stored text such as `6`, `RightTop` or `Rotate 90 CW` is read by `Parse` |
| HEIC / HEIF | The container (`irot`/`imir`), applied by the decoder. An EXIF Orientation inside a HEIF file is informational and is ignored, so an iPhone HEIC (container rotation plus EXIF 6) is turned once, not twice |
| MOV / MP4 / M4V (including Live Photo movies) | The video track header matrix (`QuickTimeVideoRotation`), clockwise. Media Foundation's rotation attribute is only a fallback for containers without a readable matrix |

## Contract per view

| View | What it shows | Who turns it |
| --- | --- | --- |
| Grid tile, filmstrip, details panel preview | Cached thumbnail | The thumbnail renderer, once, when the thumbnail is made. Every thumbnail is upright and carries no orientation |
| Viewer (JPEG, PNG, TIFF, BMP, GIF originals) | The original | `OrientedImageLoader` reads the EXIF Orientation from the file itself (never from catalog metadata, which can be missing or not yet extracted) and returns an upright bitmap |
| Viewer (HEIC and other formats) | The medium thumbnail | Already upright |
| Viewer rotate buttons | On top of the upright image | Only the user's own turns |
| Video playback, Live Photo motion playback | The movie | The viewer turns the player by the track rotation (Windows' player ignores the matrix) |
| Video thumbnail | A decoded frame | The renderer turns the raw frame by the track rotation |

Decoders hand over raw pixels plus an orientation; the transform is applied at one point per path, so nothing is
turned twice. A portrait Live Photo's still (EXIF 6) and its movie (track rotation 90) are both shown portrait.

## Thumbnail cache version

Thumbnails are stored under `Cache/Thumbnails/v{version}`, and the file fingerprint includes the version. Version 3
is the first with this contract. After an upgrade:

- older thumbnails are no longer treated as valid (the fingerprint no longer matches, and rows without a fingerprint
  are not trusted either);
- they stay on screen until the new thumbnail is ready, so the grid does not go blank;
- the background backlog picks up every thumbnail made by an older renderer and makes it again, visible tiles first.
  Nobody has to clear the cache by hand.
- While an original is unreachable (offline drive), its existing thumbnail keeps being shown.

## Checking a library

`PearlPhotos.App --live-photo-audit <library> --report file.md` (read-only) lists the EXIF Orientation of every
still, the track rotation of every movie, and how many turned files still have a thumbnail from an older renderer.
