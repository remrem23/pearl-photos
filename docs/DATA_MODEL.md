# Data Model

## Storage Decision

Pearl Photos stores durable library state in SQLite at:

```text
Library/Database/library.sqlite
```

The database tracks originals, registered library folders, hashes, import sessions, metadata, cache state, trash state, diagnostics, background jobs, and backups. Original media bytes remain on disk either under the internal `Library/Originals/` folder or in a user-registered library folder (indexed in place, never copied), and are never stored as BLOBs in SQLite.

This document describes schema version **15** (migrations `001`–`015` in `src/PearlPhotos.Storage/Database/Migrations/`). The code is the source of truth; when this page and a migration disagree, the migration wins.

| Migration | Adds |
| --- | --- |
| 001 | `schema_migrations`, `library_info`, `assets`, `asset_hashes`, `asset_metadata`, `import_sessions`, `import_session_items`, `thumbnail_status`, `trash_items`, `jobs`, `diagnostic_events` |
| 002 | Non-unique SHA-256 lookup (duplicates can be kept intentionally) |
| 003 | `live_photos`, Live Photo identifier columns in `asset_metadata` |
| 004 | Performance indexes |
| 005 | `library_folders`, `assets.storage_folder_id`, `assets.relative_path_within_folder` |
| 006 | iPhone selection and scan state on `import_session_items` / `import_sessions` |
| 007 | `import_sessions.scan_provenance_json` |
| 008 | `albums`, `album_assets`, ISO/aperture/shutter/focal length in `asset_metadata` |
| 009 | Library root availability and reconciliation, source fingerprint and `Present`/`Missing` state on assets, thumbnail attempts/errors/fingerprints/cache version |
| 010 | `live_photo_evidence`; re-queues v1 `Unsupported`/`Failed` thumbnail rows |
| 011 | Retires the per-asset thumbnail jobs: queued, failed and "superseded" `GenerateSmallThumbnail`/`GenerateMediumThumbnail` rows become `Cancelled` (after ensuring a `thumbnail_status` row); other jobs are untouched |
| 012 | Import finalization plan on `import_session_items` (`planned_asset_id`, `planned_library_path`, `planned_storage_folder_id`, `planned_relative_path`, `planned_library_filename`, `staged_sha256`, `staged_size`, `planned_at_utc`) and `idx_import_session_items_planned`; additive columns only |
| 013 | Display-order indexes for the photo grid, date jumps and viewer next/previous: `idx_assets_display_order` and `idx_assets_imported_display_order`; indexes only, no data changes |
| 014 | Duplicate-hash fingerprints: `asset_hashes.source_size` / `source_mtime_ticks`, `idx_assets_file_size`, `idx_asset_hashes_type_value_asset`, empty `duplicate_dismissals` table; additive only |
| 015 | `health_checks`: the latest Library Health result of each depth; additive only |

Manual database backups are file copies of this SQLite database stored under:

```text
Library/Database/Backups/library_YYYYMMDD_HHMMSS.sqlite
```

Backup files are not a separate schema. They are local snapshots of the database and are never written over existing backup files.

## Library Manifest

Before SQLite is created, Pearl Photos writes a portable root-level manifest:

```text
Library/library_manifest.json
```

The manifest records:

- `library_id`
- `app_name`
- `created_at_utc`
- `schema_version`
- `asset_count`
- `originals_path`
- `database_path`
- `cache_path`
- `last_opened_at_utc`
- `last_backup_at_utc`

`LibraryPaths` resolves absolute paths at runtime. The manifest stores library-relative folder names so a library remains understandable and movable.
`LibraryBackupService.RefreshManifestAsync` updates `asset_count`, schema version, and `last_backup_at_utc` after manual backup without changing the library id or created timestamp.

## Core Concepts

- Asset: one physical media file known to the catalog (one `assets` row).
- Logical asset: what the user sees and counts. Usually one asset; a complete Live Photo is one logical asset made of two physical assets (the still is the logical asset, the motion movie a hidden component). See [Logical visibility](#logical-visibility).
- Original file: media bytes under internal `Library/Originals/` (managed copy) or inside a registered library folder (indexed in place).
- Library folder: a registered media root that can be active in or removed from the catalog without deleting files.
- Hash: content identity used for exact duplicate detection.
- Import session: one user import operation.
- Import session item: one scanned candidate and its outcome.
- Cache item: rebuildable small/medium JPEG thumbnail (photos and video frames) under `Cache/Thumbnails/v3/`.
- Trash entry: a reversible move out of the normal library view.
- Live Photo: a logical relationship between preserved still and motion assets.
- Asset file layout: planned final original path, library filename, and sidecar path for one asset.
- Asset sidecar: minimal human-readable JSON beside library metadata, stored under `Library/Sidecars/`.
- Catalog read model: derived views for grid, timeline, recent imports, and import-session asset lists.
- Backup/health read models: derived views for storage paths, backup status, database backup files, and read-only health results.

## Required Tables

### schema_migrations

Tracks applied migrations.

| Column | Type | Rule |
| --- | --- | --- |
| version | INTEGER PRIMARY KEY | Sequential migration version |
| name | TEXT NOT NULL | Human-readable migration name |
| applied_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |

Migrations are applied under an exclusive local library lock, one transaction per migration including its `schema_migrations` row. Existing databases are backed up under `Library/Database/Backups/pre_migration_v*_to_v*_*.sqlite` before pending migrations run; the backup is validated first and a failed backup stops the migration. These backup files are local SQLite snapshots, not new tables.

Pearl Photos also writes transient lock files next to the database:

- `Library/Database/library.lock`
- `Library/Database/library.lock.json`

The lock metadata is for user-readable startup recovery only. It records process id, owner, lock mode, acquisition time, and app version; it is not durable library content and is removed on normal lock release.

### library_info

Stores local database identity and schema metadata.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | Stable row id |
| library_id | TEXT NOT NULL | Mirrors manifest library id |
| schema_version | INTEGER NOT NULL | Current schema version |
| app_version | TEXT NULL | App version when written |
| created_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| last_opened_at_utc | TEXT NULL | Explicitly updated open time |

### assets

Represents imported media.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| media_type | TEXT NOT NULL | `Unknown`, `Photo`, `Video`, `LivePhotoStill`, `LivePhotoMotion`, `Raw`, or `Other` |
| library_path | TEXT NOT NULL | Library-relative original path |
| original_filename | TEXT NOT NULL | Source file name |
| library_filename | TEXT NOT NULL | Stored file name |
| extension | TEXT NOT NULL | Lowercase extension |
| file_size | INTEGER NOT NULL | Original file size |
| taken_at_utc | TEXT NULL | Captured time when known |
| imported_at_utc | TEXT NOT NULL | Import finalization time |
| modified_at_utc | TEXT NULL | Source modified time when known |
| width | INTEGER NULL | Pixels |
| height | INTEGER NULL | Pixels |
| duration_ms | INTEGER NULL | Videos |
| is_favorite | INTEGER NOT NULL DEFAULT 0 | 0 or 1 |
| is_hidden | INTEGER NOT NULL DEFAULT 0 | 0 or 1 |
| is_deleted | INTEGER NOT NULL DEFAULT 0 | Trash/soft delete state |
| deleted_permanently_at_utc | TEXT NULL | Permanent delete timestamp |
| storage_folder_id | TEXT NULL | References `library_folders.id`; null means legacy/internal |
| relative_path_within_folder | TEXT NULL | Path relative to the registered storage folder |
| relative_path_key | TEXT NULL | Upper-cased, `/`-separated relative path; reconciliation key (v9) |
| source_size | INTEGER NULL | Change fingerprint: size at last reconciliation (v9) |
| source_mtime_ticks | INTEGER NULL | Change fingerprint: last-write ticks (v9) |
| source_state | TEXT NOT NULL DEFAULT 'Present' | `Present` or `Missing` (v9) |
| missing_since_utc | TEXT NULL | When the file was last seen missing (v9) |
| removed_by_person | TEXT NULL | How the person removed the file through Pearl, null if they did not: `DuplicateRecycleBin` (v24, T198). Such a record is hidden like any `Missing` one but never counted or offered as missing; cleared when the file is back |

Rules:

- Trashed assets are filtered by `is_deleted`.
- Permanently deleted assets are marked only after explicit user confirmation.
- MVP does not store original bytes in SQLite.
- `Missing` assets are hidden from normal views but kept, with favorites and albums, so they come back when the file returns. An unavailable root never marks its assets missing.
- Assets indexed in place have no SHA-256 row; hashing happens only in Managed Import.

When `storage_folder_id` points to an external active library folder, `assets.library_path` stays library-relative for catalog identity (`LibraryFolders/<folder-id>/<relative>`), while filesystem access resolves through `library_folders.root_path` plus `relative_path_within_folder`.

Indexes:

- `idx_assets_imported_at_utc`
- `idx_assets_taken_at_utc`
- `idx_assets_media_type`
- `idx_assets_is_deleted`

### library_folders

Represents media roots known to the library.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | Stable folder id; internal default is `internal-originals` |
| display_name | TEXT NOT NULL | User-readable label |
| root_path | TEXT NOT NULL | `Originals` for internal, absolute path for external folders |
| kind | TEXT NOT NULL | `InternalOriginals`, `UserMedia`, or `IPhoneImportDestination` |
| is_active | INTEGER NOT NULL | Removed folders become inactive, not deleted from disk |
| is_default_import_destination | INTEGER NOT NULL | Current default destination for iPhone imports |
| created_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| updated_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| root_path_key | TEXT NULL | Upper-cased root without trailing separator; duplicate-root detection (v9) |
| is_recursive | INTEGER NOT NULL DEFAULT 1 | Recursive indexing (v9) |
| availability | TEXT NOT NULL DEFAULT 'Unknown' | `Unknown`, `Available`, `Unavailable` (v9) |
| last_reconciled_at_utc | TEXT NULL | Last completed reconciliation (v9) |
| file_count | INTEGER NOT NULL DEFAULT 0 | Supported files seen in the last pass (v9) |
| last_error | TEXT NULL | Short last reconciliation error (v9) |

Rules:

- Migration v5 creates the internal `Originals` row and backfills existing assets to it.
- `UserMedia` roots are indexed in place (zero copy) and kept in sync by the watcher and reconciliation; see [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md).
- Removing an external library folder only sets `is_active = 0`; files on disk are not deleted.
- Normal catalog queries hide assets from inactive folders.
- Re-adding the same folder reactivates it and makes existing indexed assets visible again.

### asset_hashes

Stores content hashes.

| Column | Type | Rule |
| --- | --- | --- |
| asset_id | TEXT NOT NULL | References `assets.id` |
| hash_type | TEXT NOT NULL | `SHA256` in MVP |
| hash_value | TEXT NOT NULL | Lowercase hash |
| created_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| source_size | INTEGER NULL | v14: size of the file the background hash was read from; NULL for a hash written by a managed import |
| source_mtime_ticks | INTEGER NULL | v14: modification time (UTC ticks) of that file; NULL for import hashes and for files in Pearl Originals |

Primary key:

- `(asset_id, hash_type)`

Foreign key:

- `asset_id -> assets(id)`

Lookup indexes:

- `(hash_type, hash_value)`
- `(hash_type, hash_value, asset_id)` (v14, covering, for grouping duplicates)

Rules:

- SHA-256 is required before final import.
- Multiple assets may intentionally share the same `(hash_type, hash_value)` when the user disables "Skip exact duplicates" for an import.
- Exact duplicate groups are inferred by hash lookup rather than enforced as a global uniqueness constraint.
- BLAKE3 may be added later as another algorithm, not a replacement without migration.
- A hash is **current** (`DuplicateHashSql.IsCurrent`) when it has no fingerprint (written by a managed import from the verified staged copy) or when `source_size` / `source_mtime_ticks` equal the asset's `file_size` / `source_mtime_ticks`. When the reconciler sees a library-folder file change, it pins that asset's import hash to the old size and time (-1 when unknown), so it stops counting; background hashes stop counting by themselves. Stale hashes are recomputed by the background pass.
- Background hashes exist only for duplicate candidates (files whose size matches another file); see [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md#exact-duplicate-hashing-background). The managed-import duplicate check uses import hashes only.

### Duplicate groups and actions

- A group is two or more visible logical assets (a Live Photo counts once, by its photo) with the same current SHA-256: not in Trash, Present, not permanently deleted, not empty, in Pearl Originals or an active library folder. Copies in an unreachable folder stay in their group and are marked offline (`DuplicateGroupStore`, `DuplicateHashSql.IsGroupMember`).
- "Remove from Pearl only" writes the same rows as Pearl Trash: `assets.is_deleted = 1` and a `trash_items` row (reason "Duplicate: another copy was kept"; the Live Photo movie with "Live Photo motion follows its photo").
- Copies that are one physical file reached by two paths (same volume serial and file id) are marked on each other in the group (`SameFileAsAssetId`) and cannot be removed while the other is kept.
- "Remove from Pearl only" on a cloud-only copy writes the Pearl Trash rows without reading the file (D13). A `trash_items` row is not added twice.
- If the catalog transaction fails after files reached the Windows Recycle Bin, those assets are still set Missing and removed by the person (a separate write; a late answer of the Recycle Bin writes the same); if even that fails, the next folder check sets them Missing only.
- "Move to the Windows Recycle Bin" (library-folder copies only) sets `source_state = 'Missing'`, `missing_since_utc` and, since v24 (T198), `removed_by_person = 'DuplicateRecycleBin'`: hidden like a file deleted in Explorer, but not one of the "missing items", nor counted as missing in Library health, on its folder or in reports. It is not a tombstone (`deleted_permanently_at_utc` stays NULL), so when the person restores the file from the Windows Recycle Bin the reconciler finds it at its path and shows the same asset again (Restored, `removed_by_person` cleared), with its own favorites and albums.
- Records in Pearl Trash (`is_deleted = 1`) are never "missing" either, even when their file goes (T198); Library health tells of Trash items without a file under Trash.
- Migration v24 repairs catalogs of Beta 10–11 once: a record still Missing whose copy has a `DuplicateCopyMovedToWindowsRecycleBin` diagnostic event, with its missing date from 10 minutes before to 1 minute after that event, is marked `DuplicateRecycleBin` (and a Live Photo movie Missing since the same instant as its marked photo). Without such an event nothing is changed (`Migration024RemovedByPerson`).
- Favorites (`assets.is_favorite`) and album memberships (`album_assets`) of removed copies are added to the kept copy in the same transaction; the removed copy keeps its own, so restoring it changes nothing else.

### duplicate_dismissals

Created by migration 014. "Keep all" on a duplicate group writes its hash and its number of copies; the group stays hidden while it has that many copies or fewer and comes back when another copy joins it (`DuplicateGroupStore`).

| Column | Type | Rule |
| --- | --- | --- |
| hash_value | TEXT PRIMARY KEY | The group's SHA-256 |
| member_count | INTEGER NOT NULL | Number of copies when the group was dismissed |
| dismissed_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |

### health_checks

Created by migration 015. The latest Library Health result of each depth, written by the app's
`LibraryHealthMonitor` after every check (under the library write lock; never into a catalog the check found
unusable), read when the library opens so the status shows when it was last checked. The CLI only reads.

| Column | Type | Rule |
| --- | --- | --- |
| depth | TEXT PRIMARY KEY | `Quick` or `Deep`; a new result replaces the one of the same depth |
| checked_at_utc | TEXT NOT NULL | ISO-8601 UTC time of the check |
| overall | TEXT NOT NULL | `Healthy`, `NeedsAttention` or `Problem` (the status model's state) |
| elapsed_ms | INTEGER NOT NULL | How long the check took |
| report_json | TEXT NOT NULL | The whole `LibraryHealthReport` (areas, details, safe fixes, the facts behind each sentence). No file names or photo content; folder display names only |

### asset_metadata

Stores optional local metadata written by `AssetMetadataRepository` / `MetadataBatchStore`. The built-in header reader fills it without any external tool; optional ExifTool adds `raw_json`. It must not store OCR text, face data, embeddings, semantic tags, cloud identifiers, or account data. Raw JSON, when stored, is local and sanitized to avoid source path fields such as `SourceFile` and `Directory`.

Capture date, width, height and duration are written to `assets` (`taken_at_utc`, `width`, `height`, `duration_ms`); the remaining fields live here.

| Column | Type | Rule |
| --- | --- | --- |
| asset_id | TEXT PRIMARY KEY | References `assets.id` |
| camera_make | TEXT NULL | From metadata |
| camera_model | TEXT NULL | From metadata |
| lens_model | TEXT NULL | From metadata |
| gps_lat | REAL NULL | Latitude when available |
| gps_lon | REAL NULL | Longitude when available |
| orientation | TEXT NULL | Orientation string |
| format | TEXT NULL | Container or image format |
| metadata_source | TEXT NULL | Extraction source |
| metadata_confidence | TEXT NULL | Confidence label |
| raw_json | TEXT NULL | Reserved local metadata payload |
| content_identifier | TEXT NULL | Apple/QuickTime Live Photo content identifier when available |
| media_group_uuid | TEXT NULL | Alternate media group identifier when available |
| quicktime_content_identifier | TEXT NULL | Alternate QuickTime content identifier when available |
| live_photo_hint | INTEGER NULL | Best-effort metadata hint that an asset may belong to a Live Photo |
| iso | TEXT NULL | v8 |
| aperture | TEXT NULL | v8 |
| shutter_speed | TEXT NULL | v8 |
| focal_length | TEXT NULL | v8 |

Missing optional metadata remains null and is omitted from the Info Panel. Live Photo pairing does not depend on these columns: it reads its evidence from the files into `live_photo_evidence`.

### albums and album_assets

Migration `008` adds local albums. `albums` stores the album id, a unique (case-insensitive) display name, and timestamps. `album_assets` stores a unique `(album_id, asset_id)` membership with an added timestamp and cascades on delete. Adding an asset to an album does not copy, move, rename, or delete its original file. Album entries for a Live Photo movie are redirected to its still.

### live_photos

Stores logical Live Photo pairings while preserving both physical assets as normal `assets` rows.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | Stable Live Photo id |
| still_asset_id | TEXT NULL | References the preserved still asset |
| motion_asset_id | TEXT NULL | References the preserved motion asset |
| content_identifier | TEXT NULL | Matched content/media group id when available |
| pairing_method | TEXT NOT NULL | `ContentIdentifier`, `FilenameAndTimestamp`, `FilenameOnly`, `TimestampOnly`, `Manual`, or `Unknown` |
| pairing_confidence_score | INTEGER NOT NULL | 0-100 confidence score |
| status | TEXT NOT NULL | `Complete`, `IncompleteStillOnly`, `IncompleteMotionOnly`, `Candidate`, `Rejected`, or `Unknown` |
| warning_code | TEXT NULL | Conflict/incomplete warning code |
| warning_message | TEXT NULL | Human-readable local warning |
| created_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| updated_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |

Indexes:

- unique complete-pair index on `still_asset_id` where present
- unique complete-pair index on `motion_asset_id` where present
- `idx_live_photos_content_identifier`
- `idx_live_photos_status`

Rules:

- Pairing never deletes, edits, merges, or rewrites either original file.
- The row is written by `LivePhotoLinker` (`LivePhotoMatcher` rules: identical Apple content identifiers, or the strict same-folder/same-stem/motion-markers/≤ 6 s/≤ 2 s fallback; see [LIVE_PHOTOS.md](LIVE_PHOTOS.md)).
- A `Complete` row makes the still the logical asset and hides the motion asset in every user-facing query (see [Logical visibility](#logical-visibility)). The motion stays in the database and is available to details, playback, export and diagnostics.
- `IncompleteStillOnly` / `IncompleteMotionOnly` rows keep the remaining file visible as the plain photo or video it is.
- Ambiguous candidates stay as separate visible assets.

### live_photo_evidence

Cache of the Live Photo facts read from each file (v10), so pairing does not re-read unchanged files.

| Column | Type | Rule |
| --- | --- | --- |
| asset_id | TEXT PRIMARY KEY | References `assets.id`, cascades on delete |
| source_fingerprint | TEXT NOT NULL | Size + modification time; a changed file is read again |
| role | TEXT NOT NULL | Still or motion |
| content_identifier | TEXT NULL | Apple MakerNote ContentIdentifier (still) or QuickTime content identifier (movie) |
| has_motion_markers | INTEGER NOT NULL DEFAULT 0 | Movie carries Apple Live Photo markers |
| capture_local | TEXT NULL | Local capture time |
| capture_offset_minutes | INTEGER NULL | UTC offset when recorded |
| creation_date | TEXT NULL | QuickTime creation date |
| header_creation_utc | TEXT NULL | Movie header creation time |
| duration_ms | INTEGER NULL | Movie duration |
| make | TEXT NULL | Camera make |
| model | TEXT NULL | Camera model |
| read_error | TEXT NULL | Short read error |
| read_at_utc | TEXT NOT NULL | When the evidence was read |

### import_sessions

Represents one import run.

Planning creates a pending `import_sessions` row before any file copy starts. Folder scan/planning sets counts for supported candidates only; unsupported extension counts are reported by the planner but are not inserted as importable items yet.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| source_type | TEXT NOT NULL | `folder` or `iphone_usb` |
| source_name | TEXT NULL | User-readable source label |
| source_path | TEXT NULL | Source path when available |
| status | TEXT NOT NULL | `Pending`, `Running`, `Completed`, `Failed`, `Cancelled` |
| started_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| finished_at_utc | TEXT NULL | ISO-8601 UTC timestamp |
| total_found | INTEGER NOT NULL DEFAULT 0 | Candidates scanned |
| imported_count | INTEGER NOT NULL DEFAULT 0 | New assets |
| skipped_duplicates | INTEGER NOT NULL DEFAULT 0 | Exact duplicates skipped |
| error_count | INTEGER NOT NULL DEFAULT 0 | Failed items |
| scan_status | TEXT NULL | iPhone scan status, e.g. `Completed`, `Partial` (v6) |
| scan_termination_reason | TEXT NULL | Why the scan ended, e.g. `Exhausted` (v6) |
| scan_backend | TEXT NULL | Enumeration backend, e.g. WPD (v6) |
| is_actionable | INTEGER NOT NULL DEFAULT 0 | Only the current fresh scan session can import (v6) |
| partial_import_acknowledged | INTEGER NOT NULL DEFAULT 0 | User acknowledged a partial scan (v6) |
| scan_provenance_json | TEXT NULL | Redacted scan provenance (v7) |

`Completed / Exhausted` means Pearl exhausted the WPD object graph Windows exposed for that scan; it does not claim parity with Apple Photos or iCloud.

### import_session_items

Represents one scanned candidate.

During planning, one pending `import_session_items` row is created for each supported/importable candidate. Folder and iPhone execution both copy to staging, verify, hash, compare against the per-run exact duplicate policy, then mark items `Imported`, `SkippedDuplicate`, or `Failed`. Imported items receive a new `asset_id`; skipped duplicate items reference the existing duplicate asset when possible.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| session_id | TEXT NOT NULL | References `import_sessions.id` |
| asset_id | TEXT NULL | References `assets.id` |
| source_name | TEXT NOT NULL | Source file name |
| source_path | TEXT NULL | Source path when available |
| status | TEXT NOT NULL | `Pending`, `Imported`, `SkippedDuplicate`, `Failed`, `Unsupported` |
| error_code | TEXT NULL | Stable local error code |
| error_message | TEXT NULL | User-readable local message |
| is_selected | INTEGER NOT NULL DEFAULT 0 | iPhone: explicitly selected for import (v6) |
| selected_at_utc | TEXT NULL | v6 |
| planning_status | TEXT NULL | `New`, `LikelyExisting`, `Unknown`, `Unsupported`, `Inaccessible`, `Error` (v6) |
| media_type | TEXT NULL | Candidate media type (v6) |
| file_size | INTEGER NULL | Candidate size (v6) |
| captured_at_utc | TEXT NULL | Candidate date when known (v6) |
| modified_at_utc | TEXT NULL | v6 |
| access_status | TEXT NULL | Device access state for the item (v6) |
| planned_asset_id | TEXT NULL | Finalization plan (v12): asset id chosen before the file moves |
| planned_library_path | TEXT NULL | v12: planned library path of the original |
| planned_storage_folder_id | TEXT NULL | v12: destination library folder |
| planned_relative_path | TEXT NULL | v12: path inside the destination folder |
| planned_library_filename | TEXT NULL | v12 |
| staged_sha256 | TEXT NULL | v12: SHA-256 of the verified staged copy |
| staged_size | INTEGER NULL | v12: size of the verified staged copy |
| planned_at_utc | TEXT NULL | v12 |

The v12 plan columns make finalization recoverable: startup recovery commits an item whose file reached the planned destination only if that file has `staged_size` and `staged_sha256`; a different file there is left untouched and the item is reported as a conflict. `import_sessions.status` can be `Interrupted` for sessions closed by recovery.

Foreign keys:

- `session_id -> import_sessions(id)`
- `asset_id -> assets(id)`

### thumbnail_status

Tracks rebuildable thumbnail cache state; it is the work list of `ThumbnailService` (not the `jobs` table). Indexing and Managed Import create a pending row for each new asset. Large thumbnails are future-only.

| Column | Type | Rule |
| --- | --- | --- |
| asset_id | TEXT PRIMARY KEY | References `assets.id` |
| small_status | TEXT NOT NULL DEFAULT 'Pending' | `Pending`, `Running`, `Completed`, `Failed`, or `Unsupported` |
| medium_status | TEXT NOT NULL DEFAULT 'Pending' | `Pending`, `Running`, `Completed`, `Failed`, or `Unsupported` |
| large_status | TEXT NOT NULL DEFAULT 'Pending' | Reserved |
| small_path | TEXT NULL | `Cache/Thumbnails/v3/small/<2 chars>/<asset-id>_<fingerprint12>.jpg` |
| medium_path | TEXT NULL | `Cache/Thumbnails/v3/medium/<2 chars>/<asset-id>_<fingerprint12>.jpg` |
| large_path | TEXT NULL | Reserved |
| updated_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| small_attempts / medium_attempts | INTEGER NOT NULL DEFAULT 0 | Transient-failure attempts, max 3 (v9) |
| small_error / medium_error | TEXT NULL | Short category: `SourceMissing`, `SourceLocked`, `DecodeFailed`, `UnsupportedFormat`, `DecoderUnavailable`, `Timeout`, `WriteFailed` (v9) |
| small_attempted_at_utc / medium_attempted_at_utc | TEXT NULL | Last attempt; retries wait 2 minutes (v9) |
| small_fingerprint / medium_fingerprint | TEXT NULL | Source fingerprint (size, last-write ticks, renderer version) the file was made from (v9) |
| cache_version | INTEGER NOT NULL DEFAULT 1 | Renderer version; current is 3. Older completed rows are regenerated by the backlog (v9) |

`Running` rows left by a crash are reset to `Pending` on the next start. Thumbnails without a fingerprint or from an older renderer are not trusted; they stay on screen until the new one is ready. The complete-pair Live Photo motion component gets no thumbnail work.

### trash_items

Tracks reversible app Trash moves. Trash v1 does not move original files into `Library/Trash/`; it marks the asset deleted and stores a local trash row so restore is a database state change.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| asset_id | TEXT NOT NULL | References `assets.id` |
| deleted_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |
| original_location | TEXT NULL | Previous original path |
| reason | TEXT NULL | Optional local reason |

Implemented behavior:

- Moving to Trash sets `assets.is_deleted = 1` and creates one `trash_items` row when missing.
- Moving to Trash does not delete or move originals, thumbnails, sidecars, hashes, import history, metadata, or source files.
- Restore sets `assets.is_deleted = 0` and removes the `trash_items` row.
- Confirmed permanent delete removes only validated library-managed internal originals, small/medium thumbnail, and sidecar files under the library root, then keeps the asset row with `is_deleted = 1` and `deleted_permanently_at_utc` set. Originals in external library folders are never deleted by folder removal and are not removed by app Trash cleanup. For a library-folder file that row is a tombstone: it keeps `relative_path_key`, `source_size` and `source_mtime_ticks`, so reconciliation skips the unchanged file; reconciliation may update only its path columns when the deleted file is renamed or moved inside the folder.
- The trash row is removed after permanent delete so normal Trash views no longer show the item.

### jobs

Durable queue for background work.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| job_type | TEXT NOT NULL | `ExtractMetadata`, `PairLivePhoto`. Retired: `GenerateSmallThumbnail`, `GenerateMediumThumbnail` (old rows only) |
| asset_id | TEXT NULL | Asset target |
| status | TEXT NOT NULL | `Pending`, `Running`, `Completed`, `Failed`, `Retrying`, `Cancelled` |
| priority | INTEGER NOT NULL DEFAULT 0 | Higher first |
| attempt_count | INTEGER NOT NULL DEFAULT 0 | Retry count |
| last_error | TEXT NULL | Last error |
| created_at_utc | TEXT NOT NULL | Record creation time |
| updated_at_utc | TEXT NOT NULL | Record update time |

Implemented behavior:

- Pending and retrying jobs are selected by priority descending, then creation time ascending.
- Duplicate unfinished jobs are not inserted for the same `asset_id` and `job_type`.
- Indexing and Managed Import enqueue `ExtractMetadata` for each new asset; `PairLivePhoto` passes are queued after imports and reconciliation changes.
- `ExtractMetadata` jobs are drained in batches by `MetadataBatchRunner` with the built-in header reader; ExifTool is optional and used first only when configured. Metadata no longer waits for ExifTool.
- Thumbnails are produced by `ThumbnailService` from `thumbnail_status`, never by jobs. The job repository refuses the retired thumbnail job types; migration 011 turned the remaining ones into `Cancelled` rows (`last_error` explains why), so they no longer count as pending or failed work. Diagnostics reports pending thumbnails separately from `thumbnail_status`.
- Failed retryable jobs can be explicitly requeued by the user. The retry command only returns failed jobs to `Pending` when attempts remain and the last failure is not marked permanent.

### diagnostic_events

Stores local operational events for user-facing diagnostics and developer troubleshooting. Events are never uploaded by the app. The table intentionally stores stable event codes and concise messages, not raw EXIF JSON, OCR text, face data, thumbnails, or private derived data.

| Column | Type | Rule |
| --- | --- | --- |
| id | TEXT PRIMARY KEY | GUID or ULID string |
| severity | TEXT NOT NULL | `Info`, `Warning`, `Error` |
| module | TEXT NOT NULL | `Library`, `Import`, `Thumbnail`, `Metadata`, `Jobs`, `Trash`, `Storage` |
| operation_id | TEXT NULL | Related operation id |
| asset_id | TEXT NULL | Related asset id |
| event_code | TEXT NOT NULL | Stable event code |
| message | TEXT NOT NULL | Local message |
| created_at_utc | TEXT NOT NULL | ISO-8601 UTC timestamp |

Current diagnostics read models derive summary counts, recent events, errors, failed jobs, pending jobs, and local report exports from this table plus `jobs`, `thumbnail_status`, `import_sessions`, and `assets`.

Performance diagnostics are local rows in the same table. Slow-operation events store concise operation names, counts, and durations; they do not store thumbnails, originals, raw metadata, online telemetry, or user media bytes.

## Path Rules

- Store library-relative paths in SQLite.
- Normalize path separators to `/` in database rows.
- Resolve paths through a library path service before filesystem access.
- Never store source folder credentials or account tokens.
- Preserve `original_filename` separately from `library_filename`.
- Use deterministic final original paths for internal managed imports:
  - Known captured date: `Originals/YYYY/MM/DD/YYYYMMDD_HHMMSS_<shortid>.<ext>`.
  - Unknown captured date: `Originals/Unknown/YYYYMMDD_import_<shortid>.<ext>`.
- For explicit iPhone import destinations and rescanned external library folders, store the file in the selected registered folder and record `storage_folder_id` plus `relative_path_within_folder`.
- Store minimal sidecar JSON under the matching `Sidecars/` path, for example `Sidecars/YYYY/MM/DD/YYYYMMDD_HHMMSS_<shortid>.<ext>.json`.
- Sidecars must not contain OCR, face, embedding, ML, cloud, account, or other out-of-MVP private data.

## Required Indexes

- `idx_assets_imported_at_utc`
- `idx_assets_taken_at_utc`
- `idx_assets_media_type`
- `idx_assets_is_deleted`
- `idx_asset_hashes_hash_type_value` non-unique lookup index

Migration v4 adds additional performance indexes for MVP large-library browsing and diagnostics:

- `idx_assets_catalog_newest`, `idx_assets_catalog_imported`, `idx_assets_catalog_media`, `idx_assets_catalog_favorite`, and `idx_assets_catalog_filename`
- `idx_asset_metadata_camera`, `idx_asset_metadata_gps`, and `idx_asset_metadata_format`
- `idx_import_session_items_session_status_asset` and `idx_import_session_items_asset_status_session`
- `idx_thumbnail_status_small` and `idx_thumbnail_status_medium`
- `idx_jobs_status_priority_created` and `idx_jobs_asset_type_status`
- `idx_diagnostic_events_code_created` and `idx_diagnostic_events_severity_created`

Migration v8: `ux_albums_name`, `idx_album_assets_asset_id`. Migration v9: `idx_library_folders_root_path_key`, `idx_assets_folder_path_key`, `idx_assets_source_state`, `idx_thumbnail_status_small_attempts`. Migration v10: `idx_live_photo_evidence_content_identifier`. Migration v11 adds no index. Migration v12: `idx_import_session_items_planned`. Migration v14: `idx_assets_file_size` (duplicate candidates by size) and `idx_asset_hashes_type_value_asset`. Migration v13 adds the display-order indexes on the exact sort expression of the grid (`LogicalAssetSql.DisplayDateColumn`):

- `idx_assets_display_order` on `assets(is_deleted, is_hidden, <display date> DESC, imported_at_utc DESC, id DESC)`: date order (All Photos, timeline, viewer).
- `idx_assets_imported_display_order` on `assets(is_deleted, is_hidden, imported_at_utc DESC, <display date> DESC, id DESC)`: import order (Recently Added).

Migration v5 adds library-folder indexes:

- `idx_library_folders_root_path`
- `idx_library_folders_active_default`
- `idx_assets_storage_folder`
- `idx_assets_storage_folder_relative`

## Integrity Rules

- An active asset has one library-relative original path in `assets.library_path`.
- External-folder assets must have an active `library_folders` row to appear in normal catalog queries.
- A managed-import original must have one SHA-256 hash before the import item reaches `Imported`. Assets indexed in place are not hashed.
- `asset_hashes` can contain the same SHA-256 for multiple asset ids when duplicate imports are intentionally allowed.
- A duplicate item must reference the duplicate asset when possible.
- A planned item must not create an `assets` row until its staged copy is verified and its hash is known to be new.
- Cache rows are optional and rebuildable.
- Trash state must be reflected in `assets.is_deleted` and `trash_items`.
- Permanent delete keeps durable asset/hash/import history for audit and diagnostics but removes user-facing Trash rows.
- Import session counts must match item statuses or be recalculated by a repair command (import recovery recounts the sessions it closes).
- Health repair never deletes an asset because its file is missing, never deletes a Live Photo component and never overwrites user metadata.

## Catalog And Details Read Models

Catalog read models are derived from existing tables and do not create new schema.

- `LibraryAssetView` joins `assets` with `library_folders`, `asset_metadata`, and `thumbnail_status` and includes library-relative original paths, registered folder fields, optional absolute paths, media type, metadata summary fields, thumbnail status/path, and display date.
- `display_date_utc` is `LogicalAssetSql.DisplayDate`: `taken_at_utc` when known; otherwise, for files indexed in place, the file's `modified_at_utc`; `imported_at_utc` only as the last resort.
- Normal catalog queries exclude `is_deleted = 1`, `is_hidden = 1`, `source_state = 'Missing'`, assets of inactive folders, and Live Photo motion components, unless explicitly requested.
- Basic media filters map Photos to `Photo` and `LivePhotoStill`, Videos to `Video` and `LivePhotoMotion`, and Raw to `Raw`.
- Basic Search & Filters v1 uses existing columns only: `assets.is_favorite`, display/imported dates, import-session rows, Live Photo rows, and clean `asset_metadata` fields.
- Search is parameterized SQLite `LIKE` over `original_filename`, `library_filename`, `camera_make`, `camera_model`, `lens_model`, and `format`; it is not OCR, semantic search, vector search, object detection, or face search.
- No FTS/search-index migration is added in v1. FTS can be added later as a local-only optimization if measured catalog size warrants it.
- `LibraryTimelineGroup` groups returned asset views by `yyyy-MM-dd` display date.
- `RecentImportView` is derived from `import_sessions`.
- Import-session asset lists use `import_session_items` rows with `status = Imported`; duplicate-only sessions can appear in Recent Imports while returning no newly imported assets.
- Import history (T33) reads `import_sessions` without the iPhone scans that were never imported (`status = 'Pending'`) and without sessions that processed nothing (`imported_count + skipped_duplicates + error_count = 0`); each session's destination is the library folder of its first imported item. A card's pictures are one query from `import_session_items` (index `idx_import_session_items_session_status_asset`) joined to `assets` and `thumbnail_status`; its Details list the session's `Failed` items an import tried (an iPhone scan marks unreadable items `Failed` before any import; their planning status is not importable, so they are left out). No schema change or new index: `import_sessions` is small, and the item queries use existing indexes.
- `AssetDetailsView` joins `assets`, `asset_metadata`, `asset_hashes`, `thumbnail_status`, and import session rows for the Desktop Info Panel and CLI `--asset-details` command.
- Details expose SHA-256, clean metadata fields, thumbnail paths/statuses, import source, and sidecar path. They do not expose `asset_metadata.raw_json` in normal UI or CLI output.

## Logical Visibility

`LogicalAssetSql` (Storage) is the single rule for what the user sees:

- `IsVisible`: an asset is not the motion asset of a `Complete` `live_photos` row. Used by All Photos, Recently Added, Favorites, albums, search, the date timeline and paging, Home counts, the Trash list and count, import totals and the thumbnail backlog, so a Live Photo counts once everywhere.
- `LogicalId`: writes that name a motion asset (favorite, album entry) are redirected to its still.
- `DisplayDate`: the sort and grouping date (above).
- Trash, restore and permanent delete of a Live Photo act on both physical assets.
- `IncludeLivePhotoComponents` in catalog queries shows physical component rows for diagnostics and details.

## Backup And Health Read Models

Backup and health models are derived from files and existing tables; the only schema addition for them is the v12 import plan (above).

- `LibraryStorageSummary` lists library paths, size totals, asset count, Trash count, and pending/failed job counts.
- `CatalogBackupFile` / `DatabaseBackupInfo` describe a catalog backup (kind manual / pre-migration / pre-recovery, time, size, schema version). Backups are validated before they are listed as created.
- `LibraryHealthReport` (Import): categories database, folders, managed, staging, cache, livephotos, background, trash, backups, storage, each with a status (`Healthy`, `Attention`, `Unavailable`, `Repairable`, `Blocked`), details and safe repair actions.
- `LibraryHealthCheckResult` is the older read-only check still shown in Settings.
- `CatalogManifest`: exported JSON (manifest version, versions, counts, folder states with salted path fingerprints, catalog checksum, backups).
- Files beside the catalog (not tables): `Database/session.lock`, `Database/session.json` (session marker), `Database/Recovery/<stamp>/` (preserved damaged catalogs and `RECOVERY.json`), `Database/Backups/*.sqlite`.

See [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md).

## Future Post-MVP Face Entities

These entities are future-only and must not be included in the current MVP migration. See `docs/FACE_RECOGNITION.md` for the full People & Faces plan.

- Person: user-named person record, hidden state, and cover face.
- Face: one detected face linked to an asset, with normalized bounding box and review state.
- FaceEmbedding: local embedding vector or vector reference tied to a model version.
- FaceCluster: generated group of similar faces.
- MLModel: registered local model with name, version, source, license, redistribution rights, commercial-use status, and file hash.
- FaceAction: user correction such as assign, reject, rename, merge, split, hide, or delete face data.

Planned future tables are `people`, `faces`, `face_embeddings`, `face_clusters`, `face_cluster_members`, `ml_models`, and `face_actions`. Do not create these migrations until a post-MVP face recognition task explicitly authorizes implementation.

## Schema 006: iPhone Selection And Scan State

Migration `006` adds persisted `is_selected` and selection/candidate metadata to `import_session_items`, plus scan status, termination reason, backend, actionability, and partial-scan acknowledgement to `import_sessions`. Existing items migrate as unselected and existing iPhone sessions become historical/non-actionable. Selection is validated by session ownership and eligibility; folder-import behavior is unchanged.
