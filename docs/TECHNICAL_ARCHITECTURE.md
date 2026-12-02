# Technical Architecture

## Architecture Decision

Pearl Photos is a local-first Windows desktop application built as a multi-project .NET solution. The MVP favors boring, inspectable components over hidden services or cloud dependencies.

Primary implementation decisions:

- Language: C#.
- Runtime: .NET 8 LTS or newer LTS once adopted deliberately.
- App type: Windows desktop app.
- UI pattern: MVVM with clear separation between UI, commands, application services, storage, and workers.
- Database: SQLite stored inside the selected library folder at `Library/Database/library.sqlite`.
- Media decode: Magick.NET (bundled, Apache-2.0) for still images and header metadata; Windows Media Foundation (a Windows platform API, nothing bundled) for video frames. No FFmpeg.
- Library model: registered library roots indexed in place (zero copy) plus an explicit Managed Import (copy through Staging). See [IMPORT_PIPELINE.md](IMPORT_PIPELINE.md).
- Background work: in-process services (`ThumbnailService`, `MetadataBatchRunner`, `LivePhotoLinker`, `LibraryRootReconciler`) plus durable job records in SQLite.
- Network: no required network access in MVP.

## Project Layout

The solution must use these projects:

```text
PearlPhotos.App
PearlPhotos.Desktop
PearlPhotos.Core
PearlPhotos.Storage
PearlPhotos.Import
PearlPhotos.Media
PearlPhotos.Workers
PearlPhotos.Indexing
PearlPhotos.Diagnostics
PearlPhotos.Tests
```

## Project Responsibilities

### PearlPhotos.App

- CLI/dev harness for smoke checks and local pipeline commands.
- Must keep existing commands working while the desktop UI matures.
- Published into the developer test package under `artifacts/PearlPhotos-dev-win-x64/Cli/` for local debugging commands.
- Does not own product UI, import hashing logic, migration SQL, or direct thumbnail generation.

### PearlPhotos.Desktop

- First Windows desktop shell, currently implemented as WPF on .NET 8 to avoid MSIX/WinUI packaging risk during the foundation stage.
- Views, view models, commands, navigation, and theme resources.
- Startup argument `--library <path>` opens or creates a local library, manifest, and SQLite database.
- Startup argument `--smoke-exit` loads summary/catalog data and exits for scriptable desktop smoke checks.
- No-argument startup shows onboarding when local settings say onboarding is incomplete, otherwise it safely tries the last opened local library path.
- Onboarding v1 covers welcome, local library selection, privacy defaults, theme preference, and start destination. iPhone import is implemented on the separate Import surface; onboarding still does not add cloud, account, telemetry upload, OCR, faces, or semantic search.
- Read-only Library Grid v1 uses `LibraryCatalogService` and thumbnail cache paths; it does not load original files into grid tiles.
- Read-only Info Panel v1 uses `AssetDetailsView`, prefers medium thumbnails, and shows clean metadata fields without raw EXIF JSON or original image decoding.
- Current functional pages: Library (All Photos, Recently Added, Favorites, Albums), Folder Import, iPhone Import, Recent Imports, Jobs, Duplicates, Trash, Diagnostics, and Settings (including Library Folders). People and Places are disabled sidebar placeholders labelled "Later".
- `LibraryFolderMonitor` (Desktop) keeps registered roots in sync: one `FileSystemWatcher` per root, debounced reconciliation (2 s, at most 15 s), a full pass at startup and every 15 minutes, 30 s polling of unavailable roots.
- `OrientedImageLoader` (Desktop) opens viewer originals upright from the file's own EXIF orientation; see [ORIENTATION.md](ORIENTATION.md).
- The grid updates tiles in place when thumbnails finish and when Live Photo pairs are linked (no reload, no scroll jump). A thumbnail update raises one change notification on its tile and never touches the row list.
- The desktop shell now uses Pearl Light / Aurora Pearl Glass WPF resources for the main dashboard: logo sidebar, top command bar, hero card, the gallery (the grid of the whole library with a sticky toolbar, T41), and right Info Panel.
- Photo grid (see [PERFORMANCE.md](PERFORMANCE.md#how-the-grid-stays-fast)): the loaded date groups are flattened into rows (`PhotoGridRows`: date header, row of N tiles, or list row) shown by `PhotoRowsPanel`, a recycling `VirtualizingPanel` inside the page scroller that realizes only the rows within one screen of the view. Rows are rebuilt with unchanged rows reused and applied as minimal inserts/removes. The loaded window slides over the catalog (pages load ahead of and behind the view, the photo at the top stays in place, at most 3,000 photos loaded); a timeline jump loads a window at that position. Visible and nearby tiles (read from realized rows only) are reported to `ThumbnailService` for priority.
- Tiles never read files on the UI thread: `ThumbnailImageCache` decodes small thumbnails on two background threads (newest request first, stale requests dropped) into a byte-budgeted LRU (160 MB) of frozen bitmaps and tells waiting tiles in one batch per dispatcher pass.
- `InteractionGovernor` (Core): scrolling, timeline drags and viewer navigation mark input; thumbnail backlog, metadata batches and folder checks wait until input has been quiet for 400 ms (capped, never skipped).
- Published into the developer test package under `artifacts/PearlPhotos-dev-win-x64/Desktop/` for local double-click `.exe` testing.
- Must not contain import hashing logic, migration SQL, or direct thumbnail generation.

### PearlPhotos.Core

- Domain types and invariants.
- Asset identity, media type, import session models, trash state, library paths, errors, and result types.
- Performance budget/read-model contracts such as `PerformanceBudget`, `PerformanceSummaryView`, and `IPerformanceMonitor`.
- Pure logic that can be tested without Windows UI or SQLite.
- No UI dependencies.

### PearlPhotos.Storage

- SQLite connection management.
- Migrations.
- Repositories and transactions.
- Database backup and manifest writing.
- Local app settings JSON for onboarding state, last library path, privacy defaults, and theme preference. Settings live outside the library in user app data or a test override path, never in cloud storage.
- Manual local SQLite backup, manifest refresh/export, and read-only library health checks.
- Library lock coordination for write and migration operations through `Library/Database/library.lock` plus local lock metadata.
- Performance migration v4 adds targeted indexes for catalog paging/search filters, thumbnail status lookups, job retry queues, diagnostics summaries, and import-session reads.
- `SyntheticLibraryBuilder` is a dev/test helper for creating large SQLite-only libraries without generating huge media files.
- `ILibraryFolderRepository` / `LibraryFolderRepository` and `ILibraryFolderService` / `LibraryFolderService` manage multiple registered media roots, including the internal `Originals` folder and explicit iPhone import destinations.
- Query models for grid, recent imports, metadata, trash, and diagnostics.
- Owns schema versioning.

### PearlPhotos.Import

- Source scanning.
- Import candidate creation.
- Import session orchestration.
- Copy-to-staging and verification.
- SHA-256 hashing.
- Exact duplicate decisions.
- Final move to the validated destination.
- Import session item writes.
- Does not generate UI.

Implemented scan/plan foundation:

- `SupportedMediaTypePolicy` maps MVP extensions to basic media guesses.
- `FolderImportScanner` recursively finds supported files and preserves source path, original filename, size, and timestamps without reading content.
- `FastFingerprintService` creates metadata-only planning fingerprints; exact dedupe still requires staged SHA-256.
- `FolderImportPlanner` initializes storage as needed, creates a pending import session, and writes pending import session items without copying files or creating assets.
- `FolderImportExecutor` executes planned folder sessions through staging copy, staged verification, streamed SHA-256, exact duplicate lookup, final move to `Originals/`, asset/hash writes, sidecar writes, and import session status/count updates.
- `ImportOptions` controls per-run duplicate behavior. The default skips staged SHA-256 exact duplicates, but users can allow duplicate copies as separate assets.
- `IIPhoneDeviceDetector` / `WindowsIPhoneDeviceDetector` provide local iPhone USB detection: direct WPD discovery plus PnP fallback, redacted stable device hashes, duplicate Apple support-component filtering, and conservative access-status messages.
- `IIPhoneMediaScanner` / `WindowsIPhoneMediaScanner` provide the read-only iPhone media scan foundation.
- A scan is `Completed` only for `Exhausted`; this describes the current WPD graph for that invocation and does not assert parity with Apple Photos or iCloud.
- `WindowsIPhoneMediaEnumerator` is WPD-first. It delegates to `WpdIPhoneMediaEnumerator`, which uses `IWpdPortableDeviceApi` and Windows Portable Devices COM object-id traversal (`IPortableDeviceContent.EnumObjects`) to collect filename/virtual path/object id/size/date/dimensions/duration when available. The older Shell namespace traversal remains only as fallback for unsupported WPD setups.
- `WpdIPhoneMediaTransferService` opens WPD resources through `IPortableDeviceResources.GetStream` and copies one object to `Staging/`. It verifies byte counts reported by the stream layer where available and returns controlled source/access/backend failures if Windows cannot open the media stream.
- iPhone Import's thumbnails (T34) go through the isolated helper like the scan and the import:
  `--iphone-thumbnails-json <library> --request-file <file>`. The request (next to a stop file, in
  `%TEMP%\PearlPhotos\IPhoneHelperRequests`) names a scan session and a batch of its item ids;
  `IPhonePreviewThumbnailFetcher` looks up each item's WPD object in the session, reads the object's
  `WPD_RESOURCE_THUMBNAIL` stream (`WpdIPhoneThumbnailReader`, read only, at most 1 MB) and writes it to
  `%TEMP%\PearlPhotos\IPhoneThumbnails\session-<id>\<item>.thumb` (temporary name, then renamed). It stops before the next
  item when the stop file appears, gives way to a running scan (`Busy`, through the scan lock), and returns one JSON result.
  The desktop (`IPhoneWpdHelperProcessService.ThumbnailsAsync`) ends the helper when it outlives its time (10 s plus 2 s an
  item, at most 60 s) or doesn't stop within 2 s of the stop file. `IPhonePreviewThumbnailLoader` asks only for the tiles
  the view reports on screen (newest first, 12 a batch, one batch at a time), stops a batch whose tiles all scrolled
  away, pauses while the page isn't in the choosing state (scanning, copying, another page) and waits for a running
  batch before an import or scan starts, keeps the session folder under 64 MB, decodes off the UI thread with
  `OrientedImageLoader` (the thumbnail's own EXIF orientation, applied once) and removes the folder with a new scan and
  when Pearl closes. Existing helper commands and their files are unchanged.
- `--iphone-wpd-dump` and `--iphone-wpd-scan` provide local no-hardware-safe diagnostics for WPD device/object visibility with raw identifiers redacted.
- `IIPhoneImportPlanner` compares scan candidates against local library metadata using pre-transfer heuristics and writes a pending import session/items for later execution. It does not copy files, calculate content hashes, create assets, create sidecars, or touch `Originals/`/`Staging/`.
- `IIPhoneMediaTransferService` copies one planned iPhone candidate to `Staging/` and reports staged byte counts or controlled source/access/backend failures. The production Windows implementation is best-effort and never creates assets directly.
- `IIPhoneImportExecutor` executes planned iPhone sessions through staging verification, streamed SHA-256, user-controlled exact duplicate policy, final move to the chosen registered destination folder, asset/hash/sidecar writes, thumbnail and metadata job enqueue, and import session/item updates.
- iPhone import execution now requires an explicit destination folder. The executor resolves `ImportOptions.DestinationFolderId` or `DestinationFolderPath`, registers/reactivates that folder when needed, moves verified staged files into that folder, and records the folder id plus relative path on the asset.
- `LibraryRootReconciler` (with `LibraryFolderIndexer` as the entry point) indexes a registered root in place: it enumerates files, classifies them as new, changed, missing, restored or moved by relative path key and size/mtime fingerprint, and writes changes in batches of 400. It never copies, moves, hashes or deletes originals. An unavailable root is marked `Unavailable` and nothing else changes.
- `IPhoneImportErrorCodes`, `IPhoneImportErrorAdvisor`, and item-level import results harden iPhone reporting with stable failure categories, local recovery guidance, conservative possible-iCloud warnings, and no raw device identifiers.
- `LivePhotoLinker` pairs Live Photos across the whole library: it reads evidence from the files (`AppleLivePhotoMetadataReader`, cached in `live_photo_evidence`), applies `LivePhotoMatcher` (identical Apple content identifiers; otherwise a strict same-folder, same-stem, motion-marker, ≤ 6 s, ≤ 2 s fallback; differing identifiers are never paired) and writes `live_photos` rows, moving favorites, albums and Trash state onto the still. Files are read without the library lock; only result batches take it. It never deletes, merges or rewrites originals. It is the only pairing implementation: `PairLivePhotoJobHandler` (CLI job runs) and the desktop both call it; the earlier filename/timestamp pairing service was removed.

### PearlPhotos.Media

- Media type detection.
- Metadata extraction.
- Thumbnail rendering for photos and videos.
- Live Photo evidence reading.
- Orientation handling.
- All generated media goes to Cache, never next to or over originals.

Thumbnail renderer (v3):

- `ThumbnailRenderer` decodes stills with Magick.NET 14.17.2 (JPEG with shrink-on-load, PNG, TIFF, WebP, HEIC/HEIF via the bundled libheif, GIF, BMP, DNG), applies orientation once, converts wide-gamut profiles to sRGB, flattens transparency and writes JPEG q82 at 256 px (small) and 768 px (medium).
- `MediaFoundationVideoFrameSource` decodes video frames through the Windows Media Foundation Source Reader (COM interop). It seeks to 10 %, 25 % and 50 % and skips dark frames. Rotation comes from the QuickTime track matrix (`QuickTimeVideoRotation`); `MF_MT_VIDEO_ROTATION` is only a fallback. Missing codecs yield `Unsupported`, never an endless "generating".
- Cache path: `Cache/Thumbnails/v3/{small|medium}/{2 chars}/{assetId}_{fingerprint12}.jpg`, written through a temporary file. The fingerprint covers size, last-write ticks and renderer version 3.
- Thumbnails are rebuildable cache files and never modify originals.

Metadata extraction:

- `MetadataExtractorFactory.CreateDefault` returns the built-in `MagickMetadataExtractor` (header-only `Ping` for photos; `AppleLivePhotoMetadataReader.ReadMotion` for movies), or, when ExifTool is found through an explicit path, `PEARL_EXIFTOOL_PATH` or `PATH`, `ExifToolMetadataExtractor` first with the built-in reader as fallback.
- ExifTool is optional. It is never bundled, downloaded or required; metadata no longer waits for it.
- Fields: capture date, width, height, duration, camera make/model, lens, GPS, orientation, format, ISO, aperture, shutter speed, focal length, Apple content identifiers.
- `AppleLivePhotoMetadataReader` reads the Apple MakerNote ContentIdentifier from stills and the QuickTime content identifier, creation date, make, model, duration and still-image-time marker from movies, without ExifTool.

### PearlPhotos.Workers

- `ThumbnailService`: the thumbnail pipeline. It works from `thumbnail_status` with priority Visible > Nearby > Page > Backlog, `clamp(CPU/2, 2, 4)` workers and at most one video decode at a time, one shared task per asset and size, a bounded backlog (96 rows per pull, at most 4,000 queued), 3 attempts with a 2-minute delay for transient failures, and 45 s / 30 s timeouts for images / videos. Completed rows with an older cache version are regenerated by the backlog; complete-pair Live Photo motion files get no thumbnail work. See [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md).
- `MetadataBatchRunner`: drains `ExtractMetadata` jobs in batches of 64, reading in parallel (`clamp(CPU/2, 2, 6)`) without the library lock and writing each batch in one transaction (`MetadataBatchStore`).
- Duplicates (`PearlPhotos.Workers/Duplicates`, catalog side in `PearlPhotos.Storage/Duplicates`):
  - `DuplicateGroupService` over `DuplicateGroupStore`: pages of groups (sort by space, copies or date; filter all / with a Pearl Originals copy / folders only; about 19 ms for a page of 100 of 2,000 groups in 50,000 assets), each copy's state on disk (present, cloud-only, Windows Recycle Bin possible), the suggested copy to keep (reachable, with a Live Photo movie, in the user's folder, favorite or in albums, oldest) and how Live Photo movies compare.
  - `FileSystemLinks` (Core): physical identity (volume serial and 128-bit file id; `FileIdentity.SameFile` also matches the short form some file systems and network servers give: 32-bit serial, 64-bit index), final path, and whether an entry is a junction / symbolic link / mount point. The reconciler does not follow links; the action service refuses to remove a copy that is the kept file through another path.
  - `DuplicateActionService`: remove one copy, keep one and remove the others, keep all. A move to the Windows Recycle Bin that outlives its time limit stays registered in `PendingRecycleOperations` (per library): until the Shell finishes, other moves to the Recycle Bin and actions on its copies are refused (`RecycleBinBusy`); its late outcome is then written to the catalog (Missing) and Diagnostics. Before any change it hashes the kept copy and every copy to remove again (and Live Photo movies); under the write lock it checks file size and time and the catalog rows again, moves library-folder copies to the Windows Recycle Bin if chosen, and writes one catalog transaction (`DuplicateActionStore`: Pearl Trash rows shared with `TrashService`, Missing for recycled files, favorites and albums added to the kept copy). Any mismatch refuses the whole action.
  - `WindowsRecycleBin` (`IRecycleBin`): the Shell's `IFileOperation` with FOFX_RECYCLEONDELETE, silent, on its own STA thread with a 2-minute limit; the photo and its Live Photo movie in one operation, by their real paths. A volume check first on the file's real volume (final path, `GetVolumePathNameW`, a known volume GUID, fixed drive, `SHQueryRecycleBin`, NoRecycleFiles / NukeOnDelete off, file smaller than RecycleBinSize policy / MaxCapacity / 5 % of the volume; anything unknown means unavailable), a progress sink that aborts any delete the Shell does not mark as recycle (`TSF_DELETE_RECYCLE_IF_POSSIBLE`), and success only when the Shell reports the item in the Recycle Bin. It never deletes permanently. The only code allowed to remove a file from a user's library folder.
- `HashBackfillRunner`: SHA-256 of duplicate candidates only (files whose size matches another file; queue is a query in `HashBackfillStore`). Reads without the library lock, at most two files at once and one per library folder, 1 MB sequential reads sharing read/write/delete; size and time checked before and after; cloud-only placeholders and unreachable folders skipped; batches of 64 written under the write lock; yields to input and pauses during imports. The desktop runs it in 15-second slices from the background loop, after metadata and before Live Photo pairing. See [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md#exact-duplicate-hashing-background).
- Durable job polling (`JobRunner`) with retry policy for the remaining job types.
- Cancellation and app shutdown coordination.
- `PairLivePhotoJobHandler` runs `LivePhotoLinker` after imports. Pairing failure is diagnostic-only and does not roll back imported assets.

### PearlPhotos.Indexing

- Read models for grid and search-by-basic-fields.
- Maintains lightweight indexes needed for browsing.
- MVP indexing is not semantic search, object detection, OCR, or AI.

Implemented catalog read foundation:

- `LibraryAssetView`, `LibraryTimelineGroup`, `RecentImportView`, and `LibraryCatalogQuery` provide typed read models for Library Grid, Basic Search & Filters v1, favorites, and Recent Imports UI.
- `AssetDetailsView` provides a selected-asset read model with metadata, SHA-256, thumbnail status/path, import source, sidecar path, and Live Photo relationship fields while intentionally excluding raw metadata JSON.
- `ViewerAssetView`, `ViewerMode`, and `ViewerNavigationContext` provide Basic Viewer v1 state for photo, video, Live Photo, missing, and unsupported modes.
- `PearlPhotos.Desktop` includes `ViewerWindow`, `ViewerViewModel`, and `IViewerWindowService`. The grid remains thumbnail-only; the viewer may resolve the selected asset original for read-only display.
- `ILibraryCatalogService` / `LibraryCatalogService` currently live in `PearlPhotos.Storage`, query SQLite read-only, join `assets` with `asset_metadata`, `asset_hashes`, `thumbnail_status`, import session tables, and complete `live_photos` pairs where needed, expose session-based asset lists, and keep raw SQL out of UI callers.
- Catalog queries exclude deleted, hidden and missing assets and assets of inactive folders by default, suppress complete Live Photo motion components through `LogicalAssetSql.IsVisible` (the same rule for lists, counts, albums, favorites, Trash, import totals and the thumbnail backlog), and support local structured filters for media, display date, imported date, camera make/model, GPS-present, favorite, Live Photo, import session, a page (limit/offset) and sort modes. A page reads its ids from the display-order index first and then only those rows; viewer next/previous uses keyset lookups around the current item instead of an offset.
- Search v1 uses parameterized SQLite `LIKE` over original/library filenames and clean metadata fields (`camera_make`, `camera_model`, `lens_model`, `format`). It intentionally does not index OCR, faces, semantic tags, raw EXIF JSON, or online data. A dedicated FTS table/rebuild service is deferred until the LIKE implementation becomes a measured bottleneck.
- Normal catalog queries suppress complete Live Photo motion components by default and expose `IncludeLivePhotoComponents` for details/debug views.
- Timeline grouping and sorting use `LogicalAssetSql.DisplayDate`: `taken_at_utc` when known, otherwise the file's modification time for files indexed in place, otherwise `imported_at_utc`.
- `ITrashRepository` / `TrashRepository` read and write `trash_items` and expose `TrashItemView` rows for CLI and Desktop Trash.
- `ITrashService` / `TrashService` implement safe local Trash v1: move-to-trash marks `assets.is_deleted`, restore clears it, and confirmed permanent delete removes thumbnails and the sidecar, and the original file only when it is a library-managed file in internal `Originals/`. Files in registered library folders (user folders, iPhone destinations) are never deleted. A Live Photo is trashed, restored and deleted together with its motion component.
- Trash v1 never deletes source-folder files, never auto-deletes duplicates, and never auto-empties.

### Post-MVP People And Faces

People/Faces is planned after MVP and is specified in `docs/FACE_RECOGNITION.md`.

- Future ML work must live behind an isolated `PearlPhotos.ML` boundary or equivalent separate module.
- ML must not be required for import, storage, duplicate detection, thumbnail generation, viewer, or diagnostics correctness.
- No ML runtime, ONNX Runtime dependency, face model, face repository, face migration, People UI, or background face job should be added until a task explicitly approves that scope and the model/license review.

### PearlPhotos.Diagnostics

- Structured local event writing through `DiagnosticEventWriter`.
- Stable error code catalog shared by CLI, Desktop, tests, and local reports.
- Diagnostics read model through `DiagnosticService`.
- `PerformanceMonitor` records local operation timings, writes slow-operation diagnostics only when budgets are exceeded, and never uploads samples.
- Performance summary reads local asset/database/cache/job/slow-operation counters for CLI and Diagnostics views.
- Folder health checks.
- Database health checks.
- Local diagnostic report export under `Library/Logs/`.
- Backup and health diagnostics for backup success/failure, manifest export, health completion, and health warnings.
- iPhone USB detection diagnostics for started/not-detected/detected/unknown-access/locked/not-trusted/accessible/failure states.
- iPhone media scan/planning diagnostics for scan start/completion/failure, unavailable media access, unsupported counts, likely-existing counts, unknown counts, and planning completion. These remain local and avoid raw serial/UDID logging.
- iPhone import execution diagnostics for transfer start/completion/failure, staged verification failure, duplicate skipped/allowed outcomes, asset creation, item failure categories, local report creation, recovery action suggestions, and session completion. These remain local and avoid raw serial/UDID logging.
- Live Photo pairing diagnostics for start/completion, created pairs, rejected candidates, conflicts, incomplete resources, and pairing failures. These remain local and avoid raw private paths by default.
- Viewer diagnostics record missing originals, decode failures, unsupported codecs, video playback failures, and unavailable Live Photo motion resources. Viewer diagnostics are local and never modify media.
- Library hardening diagnostics record lock failures, migration start/completion/failure, migration backup creation/failure, and SQLite busy/locked retry exhaustion. These are local-only and avoid raw private media metadata.

## Backup And Health

Full description: [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md).

- `CatalogBackupService` (Storage) writes catalog backups under `Library/Database/Backups/` through a temporary file that is validated (read-only open, `integrity_check`, core tables, schema version) before it is renamed into place; bounded rotation per kind (manual, automatic, pre-migration, pre-recovery). `LibraryBackupService` uses it for the manual and the automatic backup and also lists backups of every kind, reports backup status and exports the privacy-safe catalog manifest (`CatalogManifestExporter`). Backups never copy originals, cache, source folders or logs.
- `DatabaseHealthChecker` (Storage): header/size/schema check on every open, `quick_check` after an abnormal shutdown, `integrity_check` + `foreign_key_check` in the deep check.
- `LibrarySessionService` / `LibrarySessionRegistry` (Storage): `Database/session.lock` held for the session (one Pearl Photos process per library) and `Database/session.json` for crash detection.
- `CatalogRecoveryService` (Storage): assesses the catalog before it is opened and restores the newest validated backup (damaged catalog preserved under `Database/Recovery/<stamp>`).
- `ImportRecoveryService`, `StagingRecoveryService`, `LibraryStartupRecoveryService` (Import): startup recovery of interrupted imports, Running thumbnails and jobs, and staging classification.
- `LibraryHealthReportService` + `SafeRepairService` (Import): the one quick/deep Library Health check and the repairs that only touch Pearl's own derived or temporary data. `LibraryRootRelinkValidator`: validated relink of a moved library folder.
- `LibraryHealthMonitor` (Import): the only place the app runs Library Health from, one per open library. One check at a time, below normal priority, cancelled with the library, never repairs; runs a quick check by itself when the last one is missing or older than 24 h (after the library opened and its first thumbnails were shown, and when the Library Health page opens); stores the result through `LibraryHealthCheckStore` (Storage, table `health_checks`, schema v15) and publishes `LibraryHealthSnapshot` (`LibraryHealthStatusBuilder`: state, last check, safe fixes, six areas with one plain sentence each, other checks, live background counts from `CatalogHealthQueries.CountBackgroundWorkAsync`) through `Changed`. The desktop exposes it as `LibraryShellViewModel.LibraryHealth`; see [LIBRARY_HEALTH_AND_RECOVERY.md §7](LIBRARY_HEALTH_AND_RECOVERY.md#7-library-health) for the fields.
- `LibraryStorageSummaryService` (Storage): paths, folder sizes and counts for Settings; it checks nothing (it is what remained of the old `LibraryHealthService`, whose check was removed).
- Desktop: the coordinator takes the session, assesses the catalog and runs startup recovery when a library opens; a damaged catalog shows the "Library needs attention" state. Diagnostics shows the Library Health card, fed by the status model; `CreateLibraryHealthMonitor` wires the monitor's write to the library write lock. Settings → Library switches library (T47): `LibraryLocationPolicy.Check` decides what the chosen folder is (a Pearl library, an empty or new folder, or refused: other files, inside another library, inside one of the library's photo folders); then the open library is closed (background work and the health monitor stopped, `CloseLibrarySession` releases its session lock) and the other one opened through the first start's path (`OpenLibraryCoreAsync` → `OpenOrCreateLibraryAsync`), with the previous library opened again if that fails. Closing the window runs `LibraryShellViewModel.ExitAsync` (the weekly automatic catalog backup, T28) before the process exits. Not implemented: a wizard to pick an older backup, cloud/NAS backup, sync.
- Staging cleanup reports.
- Must avoid exporting originals, thumbnails, full paths, raw EXIF JSON, OCR text, face data, and private ML data by default.

### PearlPhotos.Tests

- Unit tests.
- Storage migration tests.
- Import pipeline tests with fixture files.
- Media tests with small known fixtures.
- Smoke tests for library creation and folder import where possible.

## Developer Publish Package

Developer packaging is local test infrastructure, not a release system.

- `scripts/publish-dev.ps1` publishes `PearlPhotos.Desktop` and `PearlPhotos.App` as self-contained Windows x64 outputs.
- Output is written to `artifacts/PearlPhotos-dev-win-x64/` and is ignored by git.
- The package keeps Desktop and CLI separate so the WPF app can be double-clicked while CLI commands remain available for diagnostics and smoke checks.
- `PublishSingleFile` and trimming are intentionally disabled because native dependencies such as SQLite and Magick.NET are easier to inspect and test as normal publish output.
- This flow does not create an installer, MSIX, signing pipeline, auto-updater, or public release artifact.

## MVP Release Candidate Package

Release Candidate packaging is portable-first and is produced by `scripts/package-release.ps1`.

Output:

```text
artifacts/PearlPhotos-mvp-rc-win-x64/
  Desktop/
    PearlPhotos.Desktop.exe
  Cli/
    PearlPhotos.App.exe
  Docs/
    USER_GUIDE.md
    KNOWN_LIMITATIONS.md
    PRIVACY_SUMMARY.md
    TROUBLESHOOTING.md
    THIRD_PARTY_NOTICES.md
    MVP_ACCEPTANCE_CHECKLIST.md
  README_FIRST.md
  RELEASE_MANIFEST.json
  checksums.sha256

artifacts/PearlPhotos-mvp-rc-win-x64.zip
artifacts/PearlPhotos-mvp-rc-win-x64.zip.sha256
```

The package is self-contained Windows x64, not single-file, not trimmed, and keeps native dependencies inspectable. It does not add signing, MSIX, Store packaging, auto-update, telemetry, or installer requirements. `scripts/smoke-release.ps1` rebuilds this package and runs acceptance checks against the packaged executables only.

## Runtime Boundaries

The UI asks application services to do work. Application services coordinate storage, import, media, workers, and diagnostics. Storage owns durable truth. Cache files are derived and rebuildable.

```mermaid
flowchart LR
  App["PearlPhotos.App"] --> Core["PearlPhotos.Core"]
  Desktop["PearlPhotos.Desktop"] --> Core
  Desktop --> Storage
  Desktop --> Import
  Desktop --> Workers
  App --> Storage["PearlPhotos.Storage"]
  App --> Import["PearlPhotos.Import"]
  App --> Workers["PearlPhotos.Workers"]
  App --> Diagnostics["PearlPhotos.Diagnostics"]
  Import --> Core
  Import --> Storage
  Import --> Media["PearlPhotos.Media"]
  Workers --> Storage
  Workers --> Media
  Indexing["PearlPhotos.Indexing"] --> Storage
  Diagnostics --> Storage
```

## Library Folder Contract

Pearl Photos creates and owns this structure under the user-selected library root:

```text
Library/
  Originals/
  Database/
  Database/Backups/
  Cache/
  Cache/Thumbnails/        (thumbnails live in Cache/Thumbnails/v3/)
  Staging/
  Logs/
  Sidecars/
  Trash/
```

The app may read source folders and devices during import. It must not mutate source folders.

Older libraries may still contain an empty `Cache/VideoStills/` folder; it is no longer created or required, and it is never deleted automatically.

The internal `Originals/` folder holds only files copied by Managed Import ("Copy into Pearl Library"). Most media usually lives in registered library folders that are indexed in place; they are stored in `library_folders` and can be removed from the catalog without deleting files from disk. A registered root must not be inside the library, and the library must not be inside a root.

Implemented foundation services:

- `ILibraryLayoutService` / `LibraryLayoutService` resolve paths, create the required folder layout idempotently, and validate missing folders.
- `ILibraryManifestService` / `LibraryManifestService` create, read, write, and validate `library_manifest.json` without creating a database or importing media.
- `LibraryPaths` keeps absolute resolved paths in memory; the manifest stores portable library-relative paths for `Originals`, `Database`, and `Cache`.

## Database Contract

- Main database path: `Library/Database/library.sqlite`.
- SQLite write mode: WAL after validation on Windows.
- SQLite connections enable foreign keys and a bounded busy timeout so transient writer contention retries briefly instead of surfacing raw `SQLITE_BUSY` immediately.
- All import finalization writes are transactional: the plan is stored on the import item, the file is moved (never over an existing file), then asset, hash, thumbnail state, metadata job and item status are committed in one transaction (migration 012).
- A missing catalog is never recreated empty when the library shows it had one (backups, managed originals, thumbnails or sidecars exist).
- Every schema change has a numbered migration.
- Migrations are append-only after release.
- Storage APIs return typed results rather than leaking raw SQLite exceptions to the UI.

Implemented SQLite foundation:

- `IDatabaseConnectionFactory` / `SqliteConnectionFactory` resolve `library.sqlite` under the selected library root, set a default connection timeout, and enable foreign keys per connection.
- `ILibraryLockService` / `LibraryLockService` acquire local OS-backed lock files for write operations and exclusive migrations. Lock metadata records process id, owner, mode, acquisition time, and app version for user-readable recovery; it never force-unlocks another process.
- `ILibraryDatabaseService` / `LibraryDatabaseService` create the database, acquire a migration-exclusive lock, create a validated pre-migration backup for existing databases before pending migrations (no backup → no migration), apply migrations, verify the reached schema version, update manifest schema version, report schema version, and validate required tables.
- `DatabaseMigrationRunner` applies migrations in order inside transactions, records applied versions in `schema_migrations`, re-checks whether a migration was already applied inside each transaction, and exposes current/pending migration read models for startup and tests.
- Initial repository implementations cover assets, asset hashes, import sessions, and diagnostic events.

Implemented asset file foundation:

- `AssetId` creates stable filesystem-safe asset ids.
- `IAssetFileLayoutService` / `AssetFileLayoutService` plan final `Originals/` paths and matching `Sidecars/` JSON paths without copying files.
- `AssetOriginalPathResolver` resolves original files from either internal library-relative paths or registered folder roots, and guards path traversal before filesystem access.
- `AssetFileLayoutService.PlanOriginalPathInFolder` plans iPhone destination paths under a selected registered folder while keeping sidecars under the library root.
- `IStagingPathService` / `StagingPathService` plan per-session staging paths without copying or deleting files.
- `IAssetSidecarService` / `AssetSidecarService` write and read minimal local JSON sidecars.
- `IFileHashService` / `FileHashService` computes streamed lowercase SHA-256 using built-in .NET cryptography.

## File Identity

- Assets have stable database ids.
- Originals have stable library-relative paths.
- Planned final names use captured UTC time when known: `Originals/YYYY/MM/DD/YYYYMMDD_HHMMSS_<shortid>.<ext>`.
- Unknown captured dates use import UTC date: `Originals/Unknown/YYYYMMDD_import_<shortid>.<ext>`.
- Original filenames are preserved in database and sidecar metadata but are not used as asset ids or final library filenames.
- Exact duplicate detection uses content hash, not name, timestamp, or EXIF.
- MVP hash algorithm: SHA-256.
- Future hash algorithm: BLAKE3 can be added as a second hash column after migration and backfill tooling exists.

## Import Reliability

Import must be resumable enough to diagnose interrupted work:

- Session is created before file copies.
- Each candidate has an item record.
- Planning can create pending session and item rows before execution begins.
- Staging copy is verified before hashing.
- Final move to the destination happens only for verified non-duplicates.
- Failures are recorded per item.
- Session counts are derived from item statuses.
- Folder import execution now imports unique files and, by default, skips exact duplicates by `SHA256`; when the user disables the skip option, duplicate hashes are imported as separate assets.
- iPhone import execution follows the same duplicate policy after staged SHA-256. Failed or interrupted transfers do not create assets and do not reach the selected destination folder.

## Background Work

Workers are in-process for MVP. Jobs are stored durably so the app can resume after restart.

Job types:

- `ExtractMetadata` (drained by `MetadataBatchRunner` in the desktop).
- `PairLivePhoto`.
- `GenerateSmallThumbnail` / `GenerateMediumThumbnail`: retired. Thumbnails are not jobs: `ThumbnailService` works from `thumbnail_status`, and `ThumbnailDrain` runs the same service for callers without a grid (CLI `--run-jobs`, tests). The job repository refuses these types and migration 011 retired existing rows.

Implemented job queue foundation:

- `IJobRepository` / `JobRepository` persist jobs in SQLite and prevent duplicate unfinished jobs for the same asset and job type.
- `IJobQueue` / `JobQueue` validate and enqueue pending jobs.
- `IJobRunner` / `JobRunner` runs pending or retrying jobs manually, marks status transitions, increments attempts, and stores failure text.
- There are no thumbnail job handlers; CLI `--run-jobs` runs the metadata and Live Photo jobs, then drains pending thumbnails with `ThumbnailDrain`.
- `ExtractMetadataJobHandler` stores metadata one job at a time (built-in reader, or ExifTool when configured) and updates asset date/dimension fields; the desktop uses the batched `MetadataBatchRunner` instead.
- `PermanentJobException` marks deterministic unsupported/missing-source failures as failed without retry churn.
- Failed jobs can be retried explicitly through repository, CLI, and Desktop commands when they are retryable and have attempts remaining. Permanent failures remain failed until a future repair flow decides otherwise.
- Indexing and Managed Import create pending `thumbnail_status` rows and `ExtractMetadata` jobs for new assets.

Worker rules:

- Workers must be cancellable.
- Workers must throttle disk-heavy operations.
- Worker failure must not corrupt the asset record.
- Repeated failure moves the job to a failed state visible in Diagnostics.

## Error Handling

- User-facing errors must name the operation and next step.
- Technical details go to local logs.
- Import item errors must include a stable error code.
- The app must continue importing other candidates when one file fails.

## Dependency Decisions

Allowed by default:

- .NET platform libraries.
- SQLite libraries with MIT, Public Domain, Apache, or BSD-compatible licenses.
- MVVM helpers with MIT license.
- Metadata libraries with Apache, MIT, or BSD-compatible licenses.

Needs review:

- Codec packages.
- Native binaries.
- LGPL libraries.
- Split-license packages.
- Patent-sensitive media packages.

Forbidden without explicit approval:

- AGPL packages in core code.
- No-license packages.
- Non-commercial-only models or datasets.
- Online AI SDKs for MVP product features.
- ML runtimes, face models, or face-recognition packages before post-MVP approval and license review.

## Configuration

Local app settings may store:

- Last opened library path.
- Theme preference.
- Grid density preference.
- Import recursion default.
- Diagnostics verbosity.

Local app settings must not store account tokens in MVP because accounts are out of scope.

## Performance Targets

- Startup opens an existing library without scanning all originals.
- Grid uses catalog read models, paged SQLite queries, and cached thumbnails.
- The Beta target is a usable 50k-asset local library; see [PERFORMANCE.md](PERFORMANCE.md) for how the grid stays fast, what is measured (synthetic) versus confirmed on a real library, and the budgets.
- Grid pages hold 200 assets. A page's ids come from the display-order index (`LIMIT`/`OFFSET` over the index only), then only that page's rows are read; the loaded window keeps at most 3,000 photos.
- Import hashing streams files and does not load entire large videos into memory.
- Thumbnail generation runs in the background with viewport priority and does not block indexing or import reporting.
- Metadata is read header-only in parallel batches. Files indexed in place are not hashed during indexing; only duplicate candidates (same size as another file) are hashed later in the background.
- Database queries used by the grid must be indexed: the display order uses `idx_assets_display_order` / `idx_assets_imported_display_order` (migration 013), pages read ids from the index first and then only that page's rows, and viewer next/previous uses keyset lookups on the same order.
- No database or file I/O on the UI thread: coordinator calls run on the thread pool; binding getters never touch the file system.

## Security And Privacy Constraints

- No default network calls.
- No online AI.
- No cloud requirement.
- Diagnostics packages exclude originals and thumbnails by default.
- Logs avoid private media content and raw metadata dumps by default.
- Future People/Faces data must be opt-in, local-only, deletable, and excluded from normal logs.
