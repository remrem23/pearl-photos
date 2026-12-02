# Beta Scope

What the closed Beta of Pearl Photos includes. The file keeps its old name (`MVP_SCOPE.md`) so existing links still
work: the Beta is the former MVP plus three planned features. Current state: [CURRENT_STATUS.md](CURRENT_STATUS.md).
Status per item: [ROADMAP.md](ROADMAP.md).

## Release Plan

Decided by the product owner on 2026-10-10:

1. **Beta** (closed, for a circle of friends): the next goal. The former MVP plus album management, a Duplicates screen
   and the Graphite Glass / Midnight Pearl themes.
2. **1.0 Public**: after the Beta. Installer, code signing and the reliability items listed under 1.0 below.
3. **Next**: after 1.0. Places, People & Faces and the other future items.

The version string stays `0.1.0-rc.1` (and the app labels its channel "MVP Release Candidate") until the owner decides
to change it.

## Beta Goal

A stable, local-first Windows photo library that indexes the user's existing photo folders in place, imports from an
iPhone or a folder safely when the user explicitly asks for a copy, preserves originals, and gives a fast grid, viewer,
metadata, Live Photos, albums, import history, Trash, diagnostics and catalog backups, plus a safe way to review exact
duplicates and a choice of three themes.

The Beta is not a photo intelligence product. It is a trustworthy local library foundation.

## IN — Beta

### Implemented (the former MVP)

#### Library and storage

- Onboarding: choose or create a library folder; local settings store the last library and preferences. No account, no cloud onboarding, no network requirement.
- Library layout: `Originals/`, `Database/` (+ `Backups/`), `Cache/Thumbnails/`, `Staging/`, `Logs/`, `Sidecars/`, `Trash/`. (Older libraries may still contain an empty, unused `Cache/VideoStills/`; it is left alone.)
- SQLite at `Library/Database/library.sqlite`, numbered migrations (currently 001–014), a local pre-migration backup, a library lock with readable busy messages, transactional import writes. See [DATA_MODEL.md](DATA_MODEL.md).

#### Library Folders — index in place (main path)

- **Add Library Folder** registers a root and indexes it recursively **where it is. Nothing is copied.**
- A `FileSystemWatcher` plus periodic reconciliation keep the catalog in sync: new, changed, missing, restored and moved files.
- An unavailable root (unplugged drive) keeps its catalog state; nothing is marked missing and thumbnails stay visible.
- **Remove Library Folder** removes catalog rows and cached previews only; it never deletes media.
- Roots cannot overlap each other or the library.

#### Managed Import — explicit copy

- Folder Import → **Copy into Pearl Library**: scan → candidates → Staging → verify → SHA-256 → exact-duplicate policy → `Library/Originals/`.
- Skip exact duplicates is on by default and can be turned off per import. Duplicates are only exact SHA-256 matches.
- Per-item outcomes and an import report; Recent Imports.
- Not every photo lives in `Library/Originals/`: only explicitly copied files do.

#### iPhone import (MVP level)

- Local USB detection, read-only WPD scan, candidates persisted unselected.
- Selected-only import with an explicit, registered destination folder and final confirmation.
- Staging, verification, SHA-256, duplicate policy; the device is read-only.
- Live Photo resources are transferred as selected and paired afterwards.
- Truthful status: `Completed / Exhausted` means Pearl exhausted the WPD graph Windows exposed for that scan, **not** parity with Apple Photos or iCloud. Partial scans need acknowledgement.
- Process-isolated helper with timeouts; local diagnostics with redacted identifiers.

#### Media

- Thumbnails: persistent cache v3, states, bounded retries and concurrency, viewport priority, fingerprint invalidation, restart reuse, video frames through Windows Media Foundation. See [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md).
- Metadata: built-in header-only reader in parallel batches with visible progress; ExifTool optional. Capture date, dimensions, duration, camera, lens, GPS coordinates, orientation, format, ISO, aperture, shutter, focal length.
- Live Photos: one logical asset (still + hidden motion), identifier-first pairing with a strict fallback, LIVE badge, motion playback, export of both files, Trash of both files. See [LIVE_PHOTOS.md](LIVE_PHOTOS.md).
- Orientation applied exactly once for stills (EXIF 1–8, HEIF container) and videos (track matrix). See [ORIENTATION.md](ORIENTATION.md).
- Supported: `.jpg .jpeg .png .heic .heif .tif .tiff .webp`, `.mov .mp4 .m4v`, `.dng` (preserved original). Original bytes are never transcoded, recompressed, stripped or edited.

#### Browsing

- Grid from SQLite and thumbnail cache only, bounded paging, date timeline, sorting by display date (capture date → file date for indexed files → import date).
- Info Panel with clean metadata (no raw EXIF dump).
- Viewer: photos (fit, zoom, view-only rotate), video and Live Photo motion playback through Windows codecs, navigation, clear fallbacks for missing or unsupported files.
- Basic search (SQLite `LIKE` over file names, camera, lens, format) and structured filters. See [SEARCH.md](SEARCH.md).
- Favorites and albums: create an album, add photos, open it (local flags and memberships only).

### Implemented for the Beta

- **Album management**: rename an album; delete an album (its photos stay in the library and on disk); remove one
  or more photos from an album. Catalog-only: no file is touched and nothing is moved to Trash. See
  [USER_GUIDE.md](USER_GUIDE.md#albums).

#### Safety and operations

- Trash: soft delete, restore, confirmed permanent delete. Permanent delete removes the original only for internal `Originals/` files; files in registered library folders are never deleted. No auto-empty.
- Diagnostics: local events, summary, export that excludes originals, thumbnails, full paths and raw metadata by default.
- Catalog backups (manual, pre-migration, pre-recovery), validated before they are listed; "Library needs attention" restores the newest validated backup and keeps the damaged catalog; Library Health with safe repairs; privacy-safe manifest export. See [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md).
- Portable Windows x64 package (zip) and release smoke (`scripts/package-release.ps1`, `scripts/smoke-release.ps1`).

### Planned For Beta (not implemented yet)

These are part of the Beta scope but **do not exist in the code yet**. Do not describe them as working.

- **Duplicates screen**: exact duplicates only, by SHA-256, across the whole library; the user browses the groups; any
  action on a copy happens only on the user's explicit choice and goes through the existing Trash rules. No automatic
  deletion, no similar-photo detection. The "Later" placeholder in the sidebar becomes this screen.
- **Themes**: Graphite Glass and Midnight Pearl can be switched (today they are stored preferences only) and every
  screen renders correctly in each of the three themes.

### Beta release requirements

- Required: a first run that is clear without help (create or choose a library, add a folder, understand what Pearl
  does and does not do with the files), and honest known limitations shipped with the build
  ([KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md)).
- Required: `scripts/run-local-verification.ps1` passes on the release commit
  ([TESTING.md](TESTING.md#before-merging-local-quality-gate)).
- Not required for the Beta: an installer (the Beta ships as the portable zip) and code signing. Both are 1.0 items.
- People and Places stay disabled "Later" placeholders in the Beta.

## OUT — not in the Beta

### 1.0 Public (preliminary split)

The split between 1.0 and Next is preliminary and can change after the Beta.

- Installer and code signing.
- Resumable / advanced iPhone WPD scan and transfer (resume after disconnect, transfer cache, per-container progress).
- Backup restore wizard: choose any validated catalog backup, not only the newest.
- Desktop dialog for relinking a moved library folder (today: CLI `--relink-library-folder`).
- FTS search index, only if measurements on a realistic 50k library require it.
- Thumbnail cache rebuild tools.

### Next

- Places: offline map, no online geocoding by default.
- People & Faces: local only and opt-in; see [FACE_RECOGNITION.md](FACE_RECOGNITION.md).
- Large (1024+) thumbnails, BLAKE3 secondary hash, scheduled backup.
- PhotoKit companion app, optional libimobiledevice backend.
- Local OCR, semantic search and object detection, after model, license and privacy review.

### Out of scope

- Cloud sync, accounts, mobile apps, online AI, telemetry upload.
- Photo or RAW editing, social sharing, smart albums, plugin system, NAS multi-user coordination, remote backup,
  non-Windows platforms.
- Automatic deletion of duplicates; automatic moving, renaming or rewriting of originals.

## Forbidden in the Beta

All privacy and safety rules of the MVP apply to the Beta unchanged:

- Any upload of media, thumbnails, metadata, hashes or diagnostics.
- Any online model call, face model, face migration, background face job or hidden face indexing.
- Any account requirement or background network sync.
- Any destructive action on source folders or registered library folders.
- Any automatic permanent deletion from the library, including duplicates.
- Any dependency without a known license; any AGPL dependency in core code without explicit approval; any bundled binary
  without source, version, license and checksum.

## Beta Done Means

- A fresh Windows user can unzip the portable package, create a library, add a photo folder (indexed in place) and
  optionally copy a folder or import from an iPhone, without help.
- Thumbnails, metadata and correct orientation appear without manual steps; Live Photos appear once.
- Photos, videos and Live Photos open in the viewer.
- Exact duplicates are skipped by SHA-256 during Managed Import by default, and the Duplicates screen shows exact
  duplicate groups without deleting anything on its own.
- Albums can be created, renamed and deleted, and photos added and removed, without touching the photos themselves.
- All three themes render every screen.
- Recent Imports, Trash (move, restore, confirmed delete), Diagnostics, catalog backups and recovery work.
- Core flows have automated tests and a smoke test; the local quality gate passes.
- No out-of-Beta feature is presented as working; placeholders are clearly disabled; known limitations are honest.
- The hardening blocks in [ROADMAP.md](ROADMAP.md#beta-hardening-open-blocks) are closed.

## History

The H46 iPhone safety gate (unselected candidates, selected-only import, explicit destination, `Completed` only for
`Exhausted`) is still the current contract. The H49 "RC PASS WITH KNOWN LIMITATIONS" status applied to the RC1-era
build, before library roots, thumbnail v3 and Live Photo logical assets. See [ROADMAP.md](ROADMAP.md#history).
