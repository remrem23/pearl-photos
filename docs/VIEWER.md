# Basic Viewer

Basic Viewer v1 is a read-only Desktop surface for opening the selected catalog asset.

## Modes

- `Photo`: JPEG, PNG, TIFF, BMP and GIF originals open through WPF and are turned upright by `OrientedImageLoader` from the file's own EXIF orientation. HEIC and other formats are shown from the medium thumbnail, which is already upright. If decoding fails, the thumbnail fallback and a clear warning are shown.
- `Video`: WPF media playback on the Windows Media Foundation stack, turned by the video's track rotation. No FFmpeg, VLC, or bundled codec runtime is included; missing codecs (for example HEVC without the Windows extension) show a clear message.
- `LivePhoto`: opens the logical still of a complete Live Photo with the `LIVE` badge. Play shows the motion movie (rotated like the still) and hides the still while it plays. Export from the grid saves both files. Playback depends on Windows codecs; without one the still stays and both files are kept.
- `Missing`: shows a missing-original state and writes a local diagnostic.
- `Unsupported`: preserves the file and shows why Basic Viewer cannot preview it.

## Shortcuts

- Double-click or Enter: open the grid's focused (or selected) asset.
- Esc: close the viewer. The grid's focus and selection move to the photo the viewer was on (the grid loads its window
  there when needed) and it is scrolled into sight.
- Left / Right: previous / next logical item in the current catalog query (Live Photo movies are skipped).
- Home / End: first / last item of the query (one id read at offset 0 or total - 1, like next/previous).
- Space: play/pause video or Live Photo motion when supported.
- Plus / Minus (with or without Ctrl), Ctrl+mouse wheel: zoom.
- Ctrl+0: fit.
- R / Shift+R: rotate (view only); F: favorite.

The keys are read in the window's PreviewKeyDown, so a focused filmstrip or info-panel scroller cannot take the arrows
for scrolling; a focused text field, list or menu keeps its own keys.

## RC1 Fit And Favorite Polish

Fit mode constrains still images to the viewer viewport before zoom transforms are applied, so large originals open fully visible instead of starting cropped with scrollbars. The image area shows no scrollbars
at Fit (or smaller); they appear only when the photo is zoomed in past Fit (`IsZoomedBeyondFit`). The favorite action is icon-only in the viewer toolbar; the heart turns red when active.

## Loading and speed

- Where next/previous lead is looked up first (a keyset query on the grid's sort order, a few milliseconds at 100k items), so the arrows work before the picture is decoded.
- If the photo is not decoded yet, the cached medium thumbnail shows at once; the photo follows, decoded off the UI thread at screen resolution (a 48 MP photo on a 4K screen is decoded at 3840 px; it looks the same at fit). Zooming in or "Actual size" loads the full-resolution picture. The original file is only read.
- The previous and next photos are decoded in the background after the current one is shown (only the current photo and two neighbours are kept).
- Pressing next/previous while a photo is still decoding moves on at once: the latest request wins and older ones are dropped.
- Diagnostics rows (viewer opened, missing original, ...) are written in the background.

## Safety

The grid continues to use thumbnail paths only. The viewer may read the selected original for display, but it never modifies originals, creates assets, deletes files, or performs editing.

Rotate buttons are view-only and never change the file. See [ORIENTATION.md](ORIENTATION.md).

HEIC/HEIF originals are valid photo assets and are never converted. The viewer shows them from the medium thumbnail made by Magick.NET (libheif). A decode failure switches to a clear preserved-file fallback instead of crashing. Historical note: the H49 validation machine produced no HEIC thumbnail with the RC1-era runtime; broad real-HEIC validation of the current build is still pending (🟡 in [ROADMAP.md](ROADMAP.md)).
