# Import Pipeline

Pearl Photos has **two different ways** for media to enter the catalog. They must not be confused:

| | Library Root Index (index in place) | Managed Import (copy) |
| --- | --- | --- |
| User action | Settings → Library Folders → Add, or Folder Import → **Add to Library** | Folder Import → **Copy into Pearl Library**, or iPhone Import |
| Files copied | **None.** Zero copy | Selected files are copied |
| Where the original lives | Where it already is, in the registered root | Folder copy: `Library/Originals/`. iPhone: the explicit destination folder the user chose |
| Staging / SHA-256 | Not used | Staging → verify → SHA-256 → exact-duplicate policy |
| Stays in sync with disk | Yes: watcher + reconciliation | No: the copy is a snapshot |
| Main path | Yes, the default for folders | Explicit, separate option |

Not every photo lives in `Library/Originals/`. Most libraries mostly consist of registered roots that are indexed in place.

Shared safety rules for both pipelines:

- The source is read-only. Pearl never deletes, moves, renames or rewrites a source file or an original.
- Pearl writes only to its own database, cache, logs and sidecars, and, for Managed Import only, to Staging and the chosen destination.
- Metadata extraction, Live Photo pairing and thumbnail generation only read originals.

## 1. Library Root Index (zero copy)

```mermaid
flowchart LR
    A[Folder chosen by user] --> B[Register library root]
    B --> C[Enumerate files recursively]
    C --> D[Catalog: new / changed / missing / restored / moved]
    D --> E[Metadata pass, header only]
    E --> F[Live Photo pairing]
    F --> G[Thumbnails: persistent cache v3]
    G --> H[Watcher + periodic reconciliation]
    H --> D
```

1. **Register the root.** A `library_folders` row of kind `UserMedia`. It is refused if it does not exist, is the Pearl library or is inside it, or is inside or contains another active root. Re-adding the same path (different case or trailing slash) reactivates the existing root.
2. **Enumerate.** `LibraryRootReconciler` walks the root recursively. It skips hidden, system and temporary files, inaccessible folders and the Pearl library; unsupported extensions are counted and skipped. No file content is hashed.
3. **Catalog.** Each file is classified by its relative path key: new, changed (size or mtime differ), restored, missing, or renamed/moved (same size, mtime and extension). New files get an `assets` row (`library_path = LibraryFolders/{folderId}/{relative}`, `storage_folder_id`, `relative_path_within_folder`), a pending `thumbnail_status` row and an `ExtractMetadata` job. Missing files are hidden (`source_state = Missing`) but kept, so favorites and albums come back with the file. Writes go in batches of 400 transactions.
4. **Metadata.** `MetadataBatchRunner` reads headers in parallel and writes each batch in one transaction (see [Metadata](#metadata)).
5. **Live Photo pairing.** The reconciler queues a `PairLivePhoto` pass whenever files are added, changed, moved, missing or back. See [LIVE_PHOTOS.md](LIVE_PHOTOS.md).
6. **Thumbnails.** `ThumbnailService` works from `thumbnail_status` with viewport priority. See [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md).
7. **Stay in sync.** The desktop `LibraryFolderMonitor` runs one `FileSystemWatcher` per root (2 s debounce, at most 15 s under a steady stream), a full pass at startup and every 15 minutes, and polls unavailable roots every 30 s.

Availability and removal:

- A root that cannot be reached is marked `Unavailable`. Nothing is marked missing and no catalog state is lost; thumbnails stay on screen.
- **Remove Library Folder** removes the root's catalog rows and cached previews only. The media files on disk are never touched.

## 2. Managed Import (copy through Staging)

```mermaid
flowchart LR
    A[Source: folder or iPhone] --> B[Scan: candidates]
    B --> C[User selection and options]
    C --> D[Copy to Staging]
    D --> E[Verify staged file]
    E --> F[SHA-256]
    F --> G{Exact duplicate?}
    G -- skip enabled --> H[Skipped duplicate, staged copy removed]
    G -- new / allowed --> I[Move to final destination]
    I --> J[assets + asset_hashes + sidecar]
    J --> K[Metadata, Live Photo pairing, thumbnails]
    K --> L[Import report]
```

Final destination:

- **Folder copy** ("Copy into Pearl Library", CLI `--import-folder`): internal `Library/Originals/` (`LibraryFolderKind.InternalOriginals`).
- **iPhone import**: an explicit destination folder the user chooses. It is registered as a library folder (`IPhoneImportDestination`); removing it later hides its assets but never deletes files.

### 2.1 Scan and candidates

- `FolderImportScanner` scans recursively without opening file contents. `FastFingerprintService` makes metadata-only planning fingerprints; these are hints, never duplicate decisions.
- `FolderImportPlanner` creates a pending `import_sessions` row and one `import_session_items` row per candidate, so interrupted imports can be diagnosed.
- Folder copy sources must be outside the active library (`ImportSourceSafetyGuard`).
- Candidates are not assets. They become assets only after copy, verification, hash, duplicate check, final move and database write.

Supported extensions (`SupportedMediaTypePolicy`):

- Photos: `.jpg`, `.jpeg`, `.png`, `.heic`, `.heif`, `.tif`, `.tiff`, `.webp`
- Videos: `.mov`, `.mp4`, `.m4v`
- RAW (preserved original): `.dng`

### 2.2 Staging, verification and hash

- Files are copied to `Staging/{importSessionId}/{importSessionItemId}{ext}`. Copy is streamed and cancellable; partial staging files are never treated as imported.
- Verification: the staged file exists, is readable, is non-empty and its size matches the source.
- SHA-256 is streamed from the staged copy and stored as lowercase hex.
- Staging cleanup and staging-to-destination moves are path-guarded: cleanup stays inside `Staging/`, folder-copy destinations stay inside `Originals/`, iPhone destinations stay inside the selected registered folder, and none may resolve to the source path.

### 2.3 Exact duplicate policy

- Lookup by `(SHA256, hash_value)` among hashes written by imports (`source_size` NULL). The index is intentionally non-unique (migration 002). Background hashes of library-folder files (duplicate check, migration 014) are not used for this decision, so "Skip exact duplicates" behaves as before.
- `SkipExactDuplicates` is on by default: a match is recorded as `SkippedDuplicate`, only the staged temporary copy is deleted, and the source and existing asset are untouched.
- When the user turns the option off for an import, the duplicate is imported as a separate asset with its own hash row and sidecar.
- Same name, timestamp, dimensions, EXIF or similar content are never treated as duplicates. Pearl never deletes duplicates automatically.

### 2.4 Final placement and records

Folder copy path layout:

```text
Originals/YYYY/MM/DD/YYYYMMDD_HHMMSS_<shortid>.<ext>
Originals/Unknown/YYYYMMDD_import_<shortid>.<ext>
```

The original file name is kept in the database and sidecar, not on disk. iPhone imports keep the device file names inside the chosen destination and record `LibraryFolders/<folder-id>/<relative-path>`.

In one transaction: `assets`, `asset_hashes`, a JSON sidecar, a pending `thumbnail_status` row, an `ExtractMetadata` job and the item update. A `PairLivePhoto` job is queued after the batch. Metadata or thumbnail failure never fails an import whose original was preserved.

No thumbnail job is queued: `ThumbnailService` picks the pending `thumbnail_status` row up (desktop), and CLI `--run-jobs` drains it with the same service. Migration 011 retired the per-asset thumbnail jobs older builds queued.

### 2.5 Item outcomes and report

Every processed candidate ends as `Imported`, `SkippedDuplicate`, `Unsupported` or `Failed` (`ImportItemStatus`), with hash, asset id, duplicate asset id or error. Per-file failures clean up only that item's staged copy and the import continues. The report shows scanned, imported, duplicates skipped (or imported), unsupported and failed counts, and, for iPhone sessions, access, disconnect and possibly-iCloud counts with recovery actions. Reports survive a restart.

Cancellation stops the import between files. Items already imported stay imported; items not reached stay `Pending` in the session.

Recovery: staging leftovers and interrupted sessions are reported by Diagnostics. Silent deletion of staging artifacts is not allowed.

## 3. iPhone import (Managed Import over WPD)

Status: **MVP implemented**, validated on real hardware with small selected samples (see [IPHONE_USB_MANUAL_TESTING.md](IPHONE_USB_MANUAL_TESTING.md)).

- **Detect**: `WindowsIPhoneDeviceDetector` (PnP / portable devices). No Apple account, no iCloud, no network.
- **Scan**: direct Windows Portable Devices enumeration (`WpdPortableDeviceApi`, `WpdIPhoneMediaEnumerator`). The Shell namespace path is only a fallback. Scans copy nothing and write no Staging/Originals files; they persist candidates, unselected, in a new session (migration 006/007 columns: selection, planning status, scan status, termination reason, backend, provenance).
- **Scan status**: `Completed / Exhausted` means Pearl exhausted the WPD object graph Windows exposed for that invocation. It is **not** a claim of parity with Apple Photos or iCloud. A `--limit` or depth cap yields `Partial`, which needs explicit acknowledgement before import. Failed, timed-out, cancelled or stale sessions cannot import.
- **Selected only**: only explicitly selected eligible items (`New`/`Unknown`) enter Staging. `LikelyExisting` is a planning hint only; the real duplicate decision is the staged SHA-256.
- **Explicit destination** is required before any byte is copied.
- **Process isolation**: the desktop runs WPD work in the CLI helper (`--iphone-wpd-scan-json`, `--scan-iphone-json`, `--import-iphone-json`) with timeouts and kills it if it hangs. Helper failure becomes a warning; the device is never modified.
- **Progress and Stop** (T32b): `IPhoneImportExecutor` takes an optional `IPhoneImportRunControl` (on `IPhoneImportRequest.RunControl`), like Folder Import's copy: progress before the first item and after each one (counts, the file name, the item's status, and for an imported item the file it became in the destination), and a stop token checked **between items** (the item being copied finishes and is kept; the rest stay `Pending` in the session; the session ends `Cancelled` with its counts; the result has `Stopped` and `NotStartedCount`). The helper carries both through two optional fields of its request file (`progress_file_path`, `stop_file_path`; schema version unchanged, absent means as before): it replaces the small JSON progress file after each item (at most a few times a second; first and last always) and stops before the next item once the stop file exists. It refuses either path unless it sits next to the request file. The desktop polls the progress file, creates the stop file on Stop, and deletes all three files afterwards; the helper's report carries `stopped` and `not_started_count`. Cancellation (timeout, closing) still kills the helper as before.
- **Live Photos**: selecting both resources transfers both, and the pairing pass links them by identifier. Selecting only the still transfers only the still. The desktop page selects a Live Photo's still and motion together (same folder, same name); the executor itself still imports exactly the selected items.
- **Errors**: stable codes (`DeviceLocked`, `DeviceNotTrusted`, `DeviceDisconnected`, `FileUnavailable`, `PossiblyInICloud`, `UnsupportedBackend`, `CopyFailed`, `StagedFileEmpty`, `StagedFileSizeMismatch`, `HashCalculationFailed`, ...) with recovery actions (unlock, Trust This Computer, reconnect, Download and Keep Originals, retry, Folder Import fallback). `PossiblyInICloud` is used only when the status can safely indicate it.

Not implemented (⏳ planned for 1.0 Public, preliminary): resumable WPD scans and transfers, a transfer cache, multi-backend selection. Next: a PhotoKit companion app, optional libimobiledevice backend. See [ROADMAP.md](ROADMAP.md).

## Metadata

Metadata is read after an asset exists, by both pipelines, and is never required for an item to appear.

- Built-in path (always available, no external tool): `MagickMetadataExtractor` pings the file header only (no pixel decode) for photos; movies are read by `AppleLivePhotoMetadataReader.ReadMotion` from QuickTime metadata.
- Batching: `MetadataBatchRunner` takes batches of 64 pending `ExtractMetadata` jobs, reads them in parallel (`clamp(CPU/2, 2, 6)`) without the library lock, and writes each batch in one transaction. The desktop runs it before the Live Photo pass and shows "Reading photo details · N of M".
- Optional ExifTool: when found through an explicit path, `PEARL_EXIFTOOL_PATH` or `PATH`, it is used first with the built-in reader as fallback. It is not bundled and not required.
- Fields: capture date (with offset when present), width, height, duration, camera make and model, lens, GPS latitude/longitude, orientation, format, ISO, aperture, shutter speed, focal length, Apple content identifiers.
- Timezone-less camera dates are interpreted in local time, not silently as UTC.
- Until a capture date is known, items sort by the file's modification time (indexed files) or the import time (`LogicalAssetSql.DisplayDate`).

## Error codes (folder copy)

`SOURCE_NOT_FOUND`, `SOURCE_ACCESS_DENIED`, `UNSUPPORTED_EXTENSION`, `STAGING_COPY_FAILED`, `STAGING_VERIFY_FAILED`, `HASH_FAILED`, `DUPLICATE_LOOKUP_FAILED`, `FINAL_MOVE_FAILED`, `DATABASE_WRITE_FAILED`, `METADATA_FAILED`, `THUMBNAIL_JOB_FAILED`, `IMPORT_CANCELLED`.

## Invariants

- Source files and originals are never modified, moved, renamed or deleted automatically.
- Index in place never copies. Managed Import always goes through Staging, verification and SHA-256 before the duplicate decision.
- An exact-duplicate skip never creates an asset; with the skip disabled the duplicate is intentionally a separate asset.
- An asset has one original file, either in `Originals/` or in an active registered library folder.
- A Live Photo is one logical asset; see [LIVE_PHOTOS.md](LIVE_PHOTOS.md).

## History

The H46 selected-import contract and the H47/H48 real-iPhone findings are recorded in [IPHONE_RC_VALIDATION_H47.md](IPHONE_RC_VALIDATION_H47.md) and [IPHONE_SCAN_DIVERGENCE_H48.md](IPHONE_SCAN_DIVERGENCE_H48.md) (historical reports). Before library roots existed, folder import always copied into `Originals/`; that is now the explicit "Copy into Pearl Library" option only.
