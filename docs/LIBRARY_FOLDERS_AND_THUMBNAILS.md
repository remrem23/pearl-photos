# Library folders and thumbnails

This document covers how Pearl Photos indexes existing folders in place, how the catalog stays in sync with the disk, and how thumbnails are generated and cached.

## Data safety rules

- Pearl never deletes, moves, renames or overwrites an original automatically.
- Indexing, reconciliation, thumbnail generation and the duplicate check only **read** media files.
- Pearl writes only to its own database, cache and logs, and, for explicit copy imports (the "Copy into Pearl Library" action and iPhone import), to the chosen import destination.
- Removing a library folder removes its catalog records and cached previews. The files in the folder are not touched. The confirmation dialog says this.
- Originals that the old Folder Import had already copied into `Library/Originals` stay where they are. Nothing deletes them.

## Library folders (index in place)

| Action | Result |
| --- | --- |
| Settings → Library Folders → Add | The folder is added as a `UserMedia` root and indexed where it is. |
| Folder Import → Add to Library | Same as above. This is the main workflow. |
| Folder Import → Copy into Pearl Library | The previous copy import through Staging into `Library/Originals`, kept as an explicit, separate option. |

The original path is the source of truth. An asset stores its root (`storage_folder_id`) and a path relative to that root (`relative_path_within_folder`). `AssetOriginalPathResolver` combines them into the absolute path.

### Schema (migration 9, versioned; the database is backed up before it runs)

- `library_folders` gains:
  - `root_path_key`: upper-case root path without a trailing separator, used for duplicate detection on Windows
  - `is_recursive`
  - `availability`: `Unknown`, `Available` or `Unavailable`
  - `last_reconciled_at_utc`
  - `file_count`
  - `last_error`
- `assets` gains:
  - `relative_path_key`
  - `source_size` and `source_mtime_ticks`: the change fingerprint
  - `source_state`: `Present` or `Missing`
  - `missing_since_utc`
- `thumbnail_status` gains, for each size (small and medium):
  - attempts
  - error category
  - last attempt time
  - source fingerprint

  It also gains a `cache_version` column.
- Rows left in `Running` are reset to `Pending`. Queued thumbnail jobs are closed, because the thumbnail service now does that work.

### Adding a folder

A folder is refused if it:

- does not exist
- is the Pearl library, or is inside it
- is inside another active root
- contains another active root

Adding the same folder again, with different letter case or a trailing slash, reactivates the existing root.

### Reconciliation (`LibraryRootReconciler`)

1. If the root cannot be reached, the folder is marked "Library folder unavailable" and nothing else changes. Assets and thumbnails are kept.
2. Pearl enumerates files, skipping hidden, system and temporary files, inaccessible folders and the Pearl library. Unsupported files are counted and skipped.
3. Each file is classified against the catalog by relative path key:
   - **new**: an asset row, a pending thumbnail row and a metadata job are created.
   - **changed**: the size or modification time differs. The fingerprint is updated, the thumbnail is reset and metadata is refreshed.
   - **restored**: the file was missing before and is back.
   - **missing**: the file is gone. The asset is hidden from the catalog but kept, so it can come back with its favorites and albums.
   - **renamed or moved**: a vanished file and a new file with the same size, modification time and extension. The asset keeps its id.
   - **links**: junctions, symbolic links and volume mount points inside a library folder (to folders or files) are not followed, so a file is never indexed twice and Pearl's own folders never appear in a user folder. Cloud-file placeholders (OneDrive) are not links and are indexed. A file indexed by an older build through such a link is now seen as gone: when the same physical file (volume and file id) is in the catalog under its real path, its favorites and albums move to that asset and the old row becomes Missing; otherwise the row becomes Missing like any vanished file, keeping its favorites and albums.
   - **permanently deleted**: "Delete permanently" in Trash removes a library-folder file from the catalog only; the file stays on disk and its row stays as a tombstone. While the file at that path keeps its size and modification time it is skipped. Other content at that path is a new asset. If the deleted file is renamed or moved inside the folder (same size, modification time and extension, old path gone), it stays out and the tombstone remembers the new path. A Live Photo's photo and movie are both tombstones.
   - **media type**: the extension decides, except that a new or changed file with a movie extension (`.mov`, `.mp4`, `.m4v`) whose first 16 bytes say it is an image (JPEG, PNG, HEIC/HEIF, TIFF, WebP) is a photo. Some exports save a JPEG or HEIC as `.MOV`; it keeps its name and is shown, opened and described (real format in the info panel) as a photo. Unchanged files are not opened; Copy into Pearl Library and iPhone import apply the same check. Rows an earlier build cataloged as videos are corrected by the next whole-library pass (the Live Photo pass that runs when the library opens): only videos without a finished preview that are not Live Photo movies are checked, and their preview and details are made again.
4. Changes are written in batches of 400. Each batch is its own transaction, and the desktop holds the library write lock only while a batch is written. New assets appear while the scan is still running.

No SHA-256 is computed during indexing, so a 50,000-file folder is indexed in seconds.

### Exact-duplicate hashing (background)

To find exact duplicates, Pearl also reads in the background (never changes) the library-folder files whose size matches another file in the library, and stores their SHA-256 locally in the catalog. A file whose size is unique in the library cannot have an exact duplicate and is never read for this.

- **Candidates** (`HashBackfillStore`, a query, no job rows): files in Pearl Originals or an active, reachable library folder that are present, not in Trash or deleted, not empty, whose size matches another such file and that have no current hash. Live Photo movies take part.
- **Reading** (`HashBackfillRunner`): without the library lock, 1 MB sequential reads that share read, write and delete with other programs, at most two files at once and one per library folder. Size and modification time are compared before and after; a file that changed meanwhile is not recorded.
- **Skipped**: cloud-only placeholders (OneDrive "files on demand": Offline, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS), because reading would download them; folders that cannot be reached.
- **Yielding**: the pass waits while the user scrolls (`InteractionGovernor`, also every 64 MB of a large file) and while an import runs; it runs in 15-second slices from the desktop's background loop after photo details and before Live Photo pairing, and stops when the library closes.
- **Current hash**: a hash stores the size and time of the file it was read from and counts only while the file still has them; an edited file is hashed again. Hashes from managed imports have no fingerprint and are trusted until the reconciler sees their file change. See [DATA_MODEL.md](DATA_MODEL.md#asset_hashes).
- **QA**: `PearlPhotos.App --hash-duplicates <library>` runs the pass now; `--duplicates-report <library> [--limit n]` lists exact duplicate groups with paths relative to their root and the space extra copies take (Pearl Originals and library folders separately). Nothing is moved or deleted; the Duplicates screen comes later.

### Staying in sync (desktop, `LibraryFolderMonitor`)

- One `FileSystemWatcher` per root (recursive; file name, directory name, last write and size).
- Events are collected per folder and reconciled only for the affected subfolders. Reconciliation starts after 2 s without new events, or after at most 15 s during a steady stream of changes.
- A watcher error or buffer overflow triggers a full pass.
- A full pass runs at startup and every 15 minutes.
- Unavailable roots are checked every 30 s. When a root comes back, a full pass runs.
- Everything runs on a background task. The UI refreshes the grid afterwards, and waits while the user is scrolled down so the grid never jumps.

## Thumbnails

### Root causes in the old pipeline (historical)

1. Thumbnails were generated only when a library was opened or an import finished, in one bounded batch (at most 2,500 jobs). The rest stayed "Generating thumbnail" indefinitely.
2. A job interrupted by a crash or shutdown stayed `Running` forever, because only `Pending` and `Retrying` jobs were picked up.
3. The work effectively ran on the UI thread: SQLite async calls are synchronous and the generator was synchronous. The whole batch also held the library write lock, so favorites and albums could time out.
4. Tiles resolved their thumbnail once and never updated.
5. Each photo was decoded at full resolution, twice: once for the small size and once for the medium size.
6. Videos were always "Unsupported".
7. The cache key was the asset id only, so changed files were never invalidated.
8. A single sequential worker processed jobs in catalog order, regardless of what was on screen.

### New pipeline

`ThumbnailService` (Workers) owns thumbnail work. It reads `thumbnail_status`, not the job table.

- **States:** Pending, Processing (`Running`), Ready (`Completed`), Unsupported and Failed. A request cancelled by shutdown leaves the row `Running`, and the row is reset to `Pending` on the next start.
- **Priority:** Visible > Nearby (one screen away) > Page > Backlog. The grid reports visible and nearby tiles on every scroll, throttled to 120 ms. Tiles that scroll away drop back to Backlog.
- **Concurrency:** `clamp(CPU/2, 2, 4)` workers and at most one video decode at a time. Each Magick decode is single-threaded.
- **Deduplication:** one entry per asset and size. All callers share one task, and a higher priority moves the queued entry forward.
- **Bounded memory:** the backlog is pulled from the database 96 items at a time, and at most 4,000 entries are queued.
- **Retry:**
  - Transient failures (locked file, missing source, timeout) return to `Pending` and are retried after 2 minutes, up to 3 attempts. Then they become `Failed`.
  - Decode errors are `Failed` immediately. Missing decoders are `Unsupported`.
  - "Retry Preview" in the tile menu resets the attempt count.
- **Timeouts:** 45 s for images, 30 s for videos.
- **Errors:** only short categories are stored and shown: `SourceMissing`, `SourceLocked`, `DecodeFailed`, `UnsupportedFormat`, `DecoderUnavailable`, `Timeout` and `WriteFailed`. Stack traces never reach the user.

### Cache

- Location: `<Library>/Cache/Thumbnails/v3/{small|medium}/{first two id chars}/{assetId}_{fingerprint12}.jpg`. The cache is inside the library, never next to originals.
- Key: asset id + source fingerprint (FNV-1a of size, last-write ticks and the renderer version) + size + cache version.
- A changed original gets a new file name. The old file is deleted after the new one is written. Only the changed asset is regenerated.
- Writes go to a temporary file first and are then moved into place, so a crash never leaves a half-written thumbnail.
- Thumbnails made by older renderers are not trusted: rows without a fingerprint, or with `cache_version` below 3, are regenerated by the background backlog (visible tiles first). The old image stays on screen until the new one is ready, and an unreachable original keeps its existing thumbnail. See [ORIENTATION.md](ORIENTATION.md#thumbnail-cache-version).

### Decoders

- **Still images:** Magick.NET 14.17.2 (Q8) handles JPEG, PNG, TIFF, WebP, HEIC/HEIF (through its bundled libheif), GIF, BMP and DNG.
  - Large JPEGs are decoded with shrink-on-load: libjpeg scales by 1/2, 1/4 or 1/8 to about twice the target box. The hint is skipped for small images, because libjpeg would otherwise enlarge them.
  - EXIF orientation is applied (`AutoOrient`).
  - Transparent areas are flattened onto white.
  - Wide-gamut profiles (Display P3, Adobe RGB) are converted to sRGB, and metadata is stripped.
  - Output is JPEG at quality 82: 256 px (small) and 768 px (medium).
- **Video:** Windows Media Foundation Source Reader, through COM interop in `MediaFoundationVideoFrameSource`.
  - It asks for RGB32 output with the video processor enabled.
  - It seeks to 10 %, 25 % and 50 % of the duration and decodes forward to that time. It keeps the first frame whose average brightness is at least 18/255, which skips black intros.
  - It applies the rotation from the QuickTime track header matrix (`QuickTimeVideoRotation`); Media Foundation's `MF_MT_VIDEO_ROTATION` is only a fallback. It records the duration, which the tile shows.
  - Why Media Foundation: it ships with Windows (no FFmpeg binaries to bundle, license or patch), decodes H.264, HEVC (when the HEVC extension is installed), MPEG-4 and the MP4, MOV and M4V containers, and is the same decoder stack Explorer uses.
  - When a codec is not installed (for example ProRes), the source reader cannot be created, and the thumbnail ends as `Unsupported`.
  - On machines without Media Foundation (Windows N editions without the Media Feature Pack), videos are `Unsupported` and show a placeholder. They are never left "generating".
- **Live Photos:** a complete pair is one logical item. The still gets the photo thumbnail that the tile shows with the LIVE badge. The hidden motion file of a complete pair is excluded from the thumbnail backlog. A movie whose still is missing (`IncompleteMotionOnly`) is an ordinary video and gets a video thumbnail. See [LIVE_PHOTOS.md](LIVE_PHOTOS.md).

## Tests

- `LibraryRootIndexingTests`: library folder tests 1–10.
- `ThumbnailPipelineTests`: thumbnail tests 11–24, with real video fixtures in `tests/PearlPhotos.Tests/Fixtures/Video`.
- `LibraryFolderMonitorTests`: the watcher sees files added in Explorer, deletes and renames, and an unavailable folder that comes back. It also covers the Folder Import page's "Add to Library".
- `DuplicateHashBackfillTests`: candidates by size only, fingerprints, changed files, cloud-only and unreachable folders, two files at once and one per folder, pause and cancellation, migration 014, grouping across Originals and folders with Live Photo movies, the CLI report.
- `PermanentDeleteTombstoneTests`: a permanently deleted file does not come back through a full pass, the watcher, a rename or a Live Photo pair; new content at its path is a new asset.

## Measurements and QA

- `PearlPhotos.App --benchmark-thumbnails <empty dir> <count> [--width W --height H]` writes real JPEG files, indexes them in place and measures:
  - time to the first screen
  - scroll jumps while the backlog runs
  - cold and warm throughput
  - peak queue size and memory
  - the old decode path against the new one

  `scripts/run-local-verification.ps1 -Perf` runs it for 1k, 10k and 50k files and keeps `BENCHMARK-<n>.md` in the
  `benchmark/` folder of its run under `artifacts/local-verification/`.
- `scripts/qa-library-folders.ps1` runs the manual QA scenarios through the CLI and writes `QA_EVIDENCE.md`:
  - 100 mixed files
  - 5 new files
  - videos
  - a restart with a warm cache
  - one modified image
  - an unavailable folder
  - removing the folder

## Dates and metadata of indexed files

- Items are sorted and grouped by their capture date. Until the background metadata pass has read it, a file
  indexed in place uses its own file date, so a 2020 photo appears in 2020 right away, not on the day it was
  added. The date it was added to the library is only the last resort (`LogicalAssetSql.DisplayDate`).
- The desktop app reads photo details before the Live Photo pass in every background round, so capture dates,
  camera details and orientation are never held back by pairing. Background failures are recorded in Diagnostics.
- Photo details are read from the file header only (EXIF, size, format; the pixels are not decoded) and movies from
  their QuickTime metadata. `MetadataBatchRunner` reads a batch of files in parallel without the library lock and
  writes the batch in one transaction. Measured on 4032x3024 JPEGs: about 0.3 ms per file instead of about 100 ms
  (full decode), and 200 files in 0.25 s instead of 2.8 s one job at a time.
- While details are being read, the library card at the bottom of the sidebar shows "Reading photo details ·
  N of M" with its bar as progress; afterwards it shows the storage line again.
- `--live-photo-audit` reports how many items still lack metadata, the state of the metadata jobs and the latest
  background warnings.
