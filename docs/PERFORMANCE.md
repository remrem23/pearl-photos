# Pearl Photos Performance

Pearl Photos performance work is local-only. No performance data is uploaded.

This page separates what is **tested**, **measured on synthetic libraries**, **confirmed on a real library** and only a
**target**. Do not quote a target or a synthetic number as a real-library result.

## Library Size Classes

- Small: 0-10k logical items
- Medium: 10k-50k logical items
- Large: 50k-200k logical items
- Huge: 200k+ logical items

A Live Photo counts as one logical item (two files).

## Beta Target

A usable library of **50k logical items**: bounded loading, no UI freezes, thumbnails and metadata in the background.
50k is measured only on synthetic libraries so far; a realistic 50k library with real media is an open hardening
block ([ROADMAP.md](ROADMAP.md#beta-hardening-open-blocks)). Larger libraries come after the Beta.

## How The Grid Stays Fast

Memory, element count and query cost depend on the screen and the loaded window, not on the library size.

- **Virtualized rows.** The loaded date groups are flattened into rows (`PhotoGridRows`: a date header, a row of N
  tiles, or a list row). `PhotoRowsPanel`, a recycling `VirtualizingPanel`, realizes only the rows on screen plus one
  screen above and below; rows that leave that range hand their elements back for reuse. Row heights are fixed per kind,
  so offsets are exact without measuring. A finished thumbnail raises one change notification on its tile and never
  touches the row list.
- **Pixel scrolling (T37).** The grid scrolls by pixels and can stop anywhere in a row. `PhotoGridGeometry` (built by
  the panel once per row or height change, never per scroll tick) maps a pixel of the grid to a fractional catalog
  position and back: inside a row of tiles the position runs linearly over the row and, for a day's first row, its
  header. The year scrubber uses it, so the grid can stop at any pixel (no steps of a row), and the capsule moves
  continuously while the grid scrolls. Realizing rows, recycling and the sliding window work as before on that pixel
  range.
- **Smooth motion on the display's frame clock (`SmoothScrollViewer`, `ScrollMotion`).** The view follows its target
  through two lags in series (a lead 12 ms behind the target, the view 70 ms behind the lead): the speed rises within a
  frame or two of a wheel notch and never jumps, quick notches add up to one even glide, and the last pixels go at a
  minimum speed (120 px/s) instead of a tail of steps too small to show; a notch (Windows' lines per notch × 33 px, about
  100 px) is half way in ~60 ms and at rest in ~260 ms. The motion is advanced by each frame's own time
  (`RenderingEventArgs.RenderingTime`, the refresh it is meant for), in closed form, so a frame that WPF shows a refresh
  or two late (it often does on 120-180 Hz displays) shows where the view should be then; offsets are fractional while
  moving and at rest on the device-pixel grid (see below). Measured (`scripts/qa-wheel.ps1`, 2,400 full-size photos, 179 Hz):
  the speed's frame-to-frame unevenness went from p50 8-16 % / p95 52-62 % to 1-2 % / 8-17 %. Precision wheels and
  touchpads (deltas that are not whole notches) move by pixels at once. Keyboard moves and bringing the focused photo into
  view glide the same way, a little quicker; a move of more than 2.5 screens (Home/End, a year far away) lands at once and
  the grid fades in from 35 % over 180 ms instead of rushing past thousands of rows. The scroll handlers do per tick only
  binary searches (the scrubber's position and month, the sticky day header) and realize rows only when rows cross the
  realized range. Nothing runs when nothing moves. With Windows animations off, every move lands at once.
- **The gallery's sticky toolbar** (T41) is drawn over the scroller and moved only by a render transform from the same
  scroll handler (one transform per tick, no layout); stuck, it does not move at all. The grid's visible top is under it:
  the scrubber's position, the sticky day header and the keyboard's "least move" use that top, a constant while the
  toolbar's content stays.
- **Why frames that show nothing matter.** WPF renders the next frame on the display's beat only after a frame that
  changed something; after a frame without a visible change (a step of a fraction of a device pixel under layout
  rounding) it waits on a dispatcher timer (at least 10 ms). At the slow end of a glide that left the last steps bunched
  (1, 1, 0, 1, 3 px with frames 11-30 ms apart): the content seemed to stop and then landed with a jump of a few pixels.
  So while a motion runs, every frame changes a 1 px fully transparent drawing of the scroller (one transparent colour for
  another) and is presented on the display's beat, and every offset is on the device-pixel grid (targets snapped to it
  when they are set, at 125 % a step of 0.8 units): the last frame of a motion is its target, and coming to rest moves
  nothing. `scripts/qa-wheel.ps1` measures it: where a tile is on screen, frame by frame and 400 ms after each motion.
- **The wheel at the end of a loaded page.** The next page is asked for three screens before the end of what is loaded.
  The wheel's glide stays within what is loaded: it never waits at the end and goes on when the page arrives (that was a
  move after the motion seemed over). Pushing past the end asks for the next page at once (`EdgeReached`); the next
  notch goes on into it. After each page
  the window looks again (the view may still be at the edge with nothing scrolling), and a page it could not load while
  the library was busy is tried again 200 ms later; before, the wheel could stick at the end of a page until something
  else scrolled.
- **One row element for every kind of row (`PhotoGridRowPresenter`).** The grid recycles row elements, and an element
  often comes back for a row of another kind (a day header's element as a row of tiles). With a template per kind that
  built a whole row of tiles (dozens of elements, their bindings and triggers) in one frame: 16-22 ms. The presenter keeps
  one part per kind it has shown and shows the one the row needs; per-frame allocations while scrolling went from about
  50 to 25-30 KB and the garbage collections of a 20 s scroll from 15 to about 10.
- **The year scrubber's drag** is relative, ×1 over the scrubber and ×¼ / ×1/12 further left; the grid catches up with
  its target exponentially (95 ms, no overshoot) instead of jumping from one mouse move to the next, and the capsule moves
  with the grid in the same frame (it shows the grid, never the pointer). See DESIGN_SYSTEM.md, Year Scrubber.
- **Kept in place to the pixel.** When a page is added or dropped, the photo at the top and how far the view is into it
  are noted right before the rows change (the view may have scrolled while the page loaded), the view is put back on
  that pixel, and a smooth scroll in progress moves along with it.
- **Sliding catalog window.** At most 3,000 photos are loaded at once (`MaxCatalogWindowSize` in
  `LibraryShellViewModel.Grid.cs`). Pages of 200 load ahead of the scroll position and pages far behind are dropped,
  keeping the photo at the top in place; a timeline jump loads a window at that position. The Load More button under the
  grid remains as a fallback.
- **Index-ordered pages.** The grid's sort expression (`LogicalAssetSql.DisplayDate`) has its own indexes since
  migration 013 (`idx_assets_display_order`, `idx_assets_imported_display_order`). A page first reads its ids from the
  index (`LIMIT`/`OFFSET` over the index only), then reads the full rows for those ids alone.
- **An open album is the same grid.** Opening an album shows the library grid with the album as its catalog filter
  (`AlbumId`): the same rows, sliding window, pages and timeline as All Photos, so an album of any size shows all its
  photos (it used to load only its first 200 into a plain list). An album page reads its ids through the display-order
  index with an `EXISTS` lookup on `album_assets`' primary key; no extra index is needed (measurements below).
  Remove from Album takes the tiles out of the loaded window in place, and Undo puts the same tiles back.
- **Keyset viewer navigation.** Viewer next/previous reads the neighbours from the sort index around the current item
  instead of an offset, so it costs the same at position 10 and at position 50,000. The total count for "n of total" is
  cached for a few seconds.
- **Decoded thumbnails (`ThumbnailImageCache`).** Tiles never read files on the UI thread. Small thumbnails are decoded
  on 2 background threads, newest request first, into an LRU of frozen bitmaps with a 160 MB budget; at most 400 decode
  requests wait, and the oldest (tiles that scrolled away) are dropped. Ready tiles are told in one batch per dispatcher
  pass.
- **Thumbnail generation (`ThumbnailService`).** `clamp(CPU/2, 2, 4)` workers, one video decode at a time, priorities
  Visible → Nearby → Page → Backlog, backlog pulled 96 rows at a time, at most 4,000 queued.
- **Input first (`InteractionGovernor`).** Scrolling, timeline drags and viewer navigation mark input. Page and backlog
  thumbnails, metadata batches, folder checks and viewer prefetch wait until input has been quiet for 400 ms. They are
  delayed, never dropped, and never longer than their cap (10 s by default; folder checks 5 s, viewer prefetch 2 s).
  Visible thumbnails and the photo being shown never wait.
- **Background reads.** Metadata is read header-only in batches of 64 with `clamp(CPU/2, 2, 6)` parallel reads; the
  library lock is held only for each batch write. Folder reconciliation writes in batches of 400, each its own
  transaction.
- **No I/O on the UI thread.** Coordinator calls run on the thread pool; binding getters never touch the file system.
  List queries do not include raw EXIF JSON, and the grid uses thumbnail paths only, never originals.

## What Is Confirmed

| Kind | What | Result / where |
| --- | --- | --- |
| Tested (automated) | Grid page query walks `idx_assets_display_order` without a temporary sort; deep pages equal the full ordered list; viewer keyset neighbours follow the grid order exactly, ties included | `CatalogPerformanceTests` |
| Tested (automated, Windows) | Rows show every loaded photo in order for every width; loading a page adds rows without a reset; a thumbnail update never touches the row list; the window stays within 3,000 photos and never skips or repeats photos; the decoded-thumbnail cache stays within its budget | `PhotoGridVirtualizationTests` |
| Tested (automated, Windows) | Rapid clicks leave the details of the last clicked photo; fast viewer navigation ends on the last requested photo | `ResponsivenessRegressionTests` |
| Tested (automated) | An album of 1,000 shows every photo in catalog order while the window slides; selection, Remove from Album and Undo work far past the first 200 and when the selection reaches outside the window; a Live Photo is one album item; a deep page of a 5,000-photo album spread over 20,000 stays fast | `LargeAlbumGridTests` |
| Tested (automated) | Background work waits for quiet input and never longer than its cap | `InteractionGovernorTests` |
| Tested (automated) | Thumbnail priority, bounded queue, retries, dedupe, restart reuse; batched parallel metadata | `ThumbnailPipelineTests`, `MetadataBatchRunnerTests` |
| Confirmed by hand (real library) | The owner's own library, about 3,000 photos: grid scrolling and viewer speed accepted on 2026-10-10 | Manual check on the owner's PC |
| Live-validated (real library, earlier) | One real library: 2,423 logical items / 3,607 files (iPhone photos, videos, Live Photos) | Indexing, pairing, orientation and thumbnails correct; full metadata pass about 15-20 s |
| Measured (synthetic) | 10k and 50k catalogs and the real Desktop app driven by `--performance-run` | Table below |
| Not yet validated | A realistic 50k library with real media; low-end hardware; network drives | [ROADMAP.md](ROADMAP.md#beta-hardening-open-blocks) |

### Synthetic measurements

From the `-Perf` run of the local gate on 2026-10-09 (`artifacts/local-verification/20261009-041124/`): one developer PC
with 16 logical CPUs, Windows 10.0.26100, WPF render tier 2. Synthetic libraries have generated catalog rows and small
generated thumbnails, no originals. They are a regression signal, not a verdict on smoothness.

| Measurement | 10k | 50k |
| --- | --- | --- |
| Process start → first viewport thumbnails | 2,083 ms | 3,229 ms |
| Input latency p95, steady scroll (~1,800 px/s, 10 s) | 1,037 ms | 519 ms |
| Input latency p95, fast scroll (~9,000 px/s, 5 s) | 619 ms | 363 ms |
| UI stalls > 50 ms, whole scenario | 42 | 56 |
| Gen2 collections, whole scenario / 10-minute session | 178 / 2,394 | 178 / 3,955 |
| Open viewer until the image is shown | 153 ms | 163 ms |
| Viewer next, per photo (median / max of 20) | 50 / 59 ms | 49 / 67 ms |
| Working set after the scenario / after a 10-minute session | 472 / 488 MB | 478 / 532 MB |

Catalog benchmark on 50k rows (median of 5): first page 7.6 ms, page at 99 % 49 ms, viewer next/previous context
2.9 ms, search `IMG_01` 7.8 ms, Home counts 32 ms, date timeline 65 ms.

Large albums (2026-10-10, same PC, 50k synthetic library, album photos spread evenly over the whole library, the slow
case for the album filter). Catalog benchmark, median of 5:

| Album | Album date timeline | First page | Page at 50 % | Page at 99 % |
| --- | --- | --- | --- | --- |
| 5,000 photos | 48 ms | 8 ms | 33 ms | 60 ms |
| 20,000 photos | 78 ms | 7 ms | 45 ms | 80 ms |

The Desktop run on the same libraries (`--performance-run --performance-album-edits`): opening the 20,000-photo album
took 103 ms (5,000: 70 ms); a continuous fast scroll (~9,000 px/s) from its first to its last photo took 32 s (5,000:
8.7 s) with no frame over 50 ms, input latency p95 546 ms (5,000: 530 ms, the same as All Photos above), the window
staying at 3,000 photos; removing photos from the album took 118 ms and Undo 104 ms (5,000: 81 / 86 ms).

Thumbnail benchmark on 50,000 generated 800x600 JPEG files: indexed in place in 26.6 s; cold cache 62.6 thumbnails/s,
first screen of 40 tiles in 590 ms, peak working set 128 MB; warm cache after restart, first screen in 46 ms.

The same scenario on the same commit gave a steady-scroll p95 of 526-529 ms in two Full runs and 1,037 ms in the `-Perf`
run: one p95 per run is noisy.

**Open question.** On synthetic libraries, input latency p95 during continuous scrolling is about 0.5 s (up to 1 s in
one run), with many Gen2 collections. The owner did not notice this on a real library of about 3,000 photos. It will be
investigated on a realistic 50k library with real media before it is accepted or fixed.

## Places map (T199, measured)

`PearlPhotos.Desktop.exe --places-benchmark <folder>` (developer only; PEARL_PHOTOS_SETTINGS_PATH must point to a
settings file of its own, the library is synthetic under %TEMP%) opens Pearl's window (1600 × 1000, DPI 125%), then the
hidden "Places" page three times with 100 000 trial points, moves the map as a mouse would, and leaves the page each
time. Release build, Ryzen 7 9700X, RTX 5070 Ti, 180 Hz, 2026-11-20:

| What | Measured |
| --- | --- |
| Choosing the page → map drawn with its 100 000 points | 0.89–0.92 s (first open of a Pearl session 0.91–1.33 s); WebView2 ready after 0.15–0.17 s, points ready 0.20–0.24 s, page loaded 0.30 s |
| Frames while moving (flat: zoom, drag, wheel; globe: rotate, wheel) | 180 fps, worst frame 5.7–6.8 ms, none over 33 ms |
| Flat → globe | 0.9 s until the transition settles |
| Memory before the map (Pearl) | 242–248 MB |
| Memory with the map | 970 MB: Pearl 300 MB + WebView2 670 MB (renderer 410, browser 122, GPU 78, utility 59) |
| After leaving the page | WebView2's processes end within 0.2 s; Pearl 263–292 MB (managed 26 MB) |
| The page's requests | 14 a load, all given by Pearl; 0 refused; WebView2's own network log lists no host but `pearl-map.example` |

## Design Budgets (targets)

Targets, not results. Measured values above are synthetic.

| Target | Synthetic measurement |
| --- | --- |
| Cold start on a medium library: under 3 s | 2.1 s at 10k; 3.2 s at 50k (over target) |
| First catalog page query: under 500 ms, warning after 1,000 ms | 7.6 ms at 50k |
| First UI render after the database load: under 1 s where practical | Not measured separately |
| Basic filename/metadata search: under 500 ms, warning after 1,000 ms | 7.8 ms at 50k |
| Viewer open for supported local media: under 300 ms | 153-163 ms |
| Indexing a folder: no SHA-256, batched writes, items appear while the scan runs | 50,000 files in 26.6 s |

## Checking On Your Own PC

Synthetic numbers do not replace a real library on a real PC.

1. Open your library in the developer package (`update-dev.cmd`) and scroll All Photos from top to bottom, jump through
   the timeline, and step through 20 photos in the viewer. Note anything that feels slow and where.
2. Diagnostics → Performance shows live counters: frames per second and input latency of the page, the loaded grid
   window, the decoded-thumbnail cache and queue, the last viewer image time, database queries, memory, and how often
   background work stepped aside for input.
3. For numbers, run the measured scenario on your library:
   `PearlPhotos.Desktop.exe --performance-run --library <path> --performance-report <file.md>` (add
   `--performance-minutes 10` for a long session). The run only navigates: it scrolls, selects, opens the viewer,
   searches, visits Favorites, Albums and Trash, and opens your largest album, scrolls it to the end and selects photos
   in it; it does not change photos or albums. (Removing photos from that album and Undo run only with
   `--performance-album-edits`, which `qa-performance.ps1` passes for its synthetic libraries.) It writes the report and
   a `.json` next to it.

## Commands

- `scripts/qa-wheel.ps1 [-Photos 2400] [-Window 1920x1200] [-Video] [-Keep] [-WorkFolder <kept folder>] [-PrepareOnly]`: the wheel
  animation on a temporary library of real full-size photos (4032 × 3024 JPEGs made from the design-capture samples,
  thumbnails generated first). It sends real wheel notches (routed wheel events, timed off the UI thread): single notches,
  a slow series (150 ms apart) and a fast one (40 ms), down and up, cold (no thumbnail decoded in memory yet) and warm,
  and a 20 s scroll without pauses; then drags the year scrubber slowly, at a medium speed and fast. Every frame is
  recorded with what ran in it (rows realized, thumbnails set, layout and render, other dispatcher work, the scroll
  handlers, GC with its reason and pause, allocations) into `wheel.md` (frame times p50/p95/p99/max, frames over 16.7, 25
  and 33 ms, missed refreshes, the speed's unevenness, notch-to-first-frame, where a tile is on screen in device pixels:
  how far it moved after each motion ended (must be 0), the landing step, frames that went back or jumped; the most
  expensive frames, sampled allocations; for the scrubber drags how far the drawn capsule ever was from the grid's place,
  frames where it moved without the grid, and how long the grid took to rest after the mouse stopped) and `wheel.json`. `-Video` also records the window at real speed with ffmpeg
  (`wheel-and-scrubber.mp4`).

- `scripts/qa-performance.ps1 [-CatalogSizes ...] [-DesktopSizes ...] [-LongSessionMinutes n] [-AlbumSize n]`: synthetic
  catalogs (each with an album of up to `AlbumSize` photos, default 5,000, spread over the library) plus the real Desktop
  app driven by `--performance-run`; writes `PERFORMANCE.md`, `catalog-<n>.md` and `desktop-<n>.md/.json`.
- `scripts/run-local-verification.ps1`: the Full profile runs `qa-performance.ps1` (catalog 10k + 50k, desktop 10k) and
  compares startup, scroll input latency, UI stalls, Gen2 and memory with the previous run; `-Perf` adds catalog
  1k-100k, desktop 50k, 10-minute sessions, and the thumbnail and library health benchmarks. See
  [TESTING.md](TESTING.md#before-merging-local-quality-gate).
- `PearlPhotos.App --create-synthetic-library <path> <n> [--realistic] [--album-size n] [--album-spread]` and
  `--benchmark-catalog <path> [--report file]` (it reads the largest album like the grid: timeline, pages at 50 % and 99 %).
- `PearlPhotos.App --benchmark-thumbnails <empty dir> <count> [--width W --height H]`.
- `PearlPhotos.App --performance-summary <library-path>`, `--retry-failed-jobs <library-path> [limit]`.
- `scripts/smoke-performance.ps1 [-AssetCount 50000]` (optional, synthetic).

## Release Checks

`scripts/smoke-release.ps1` includes a packaged `--performance-summary` check. The heavier `scripts/smoke-performance.ps1`
remains optional.
