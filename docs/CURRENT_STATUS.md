# Current Status

**Read this first.** A short, current picture of Pearl Photos for people and agents. Details live in the linked docs; history lives in the historical reports listed at the end. Last reconciled with the code at schema version 14 (migrations 001–014), 2026-10-10.

## Current release stage

- Version string: `0.1.0-rc.1`; the app labels its channel "MVP Release Candidate". The version is not changed until the owner decides.
- Release plan (owner decision, 2026-10-10): **Beta** (closed, for a circle of friends) → **1.0 Public** → **Next**. See [MVP_SCOPE.md](MVP_SCOPE.md) and [ROADMAP.md](ROADMAP.md).
- **Stage: Beta hardening, plus the planned Beta features.** The former MVP feature set and album management are implemented; the Duplicates screen and the Graphite Glass / Midnight Pearl themes are not yet.
- The earlier H49 status "RC PASS WITH KNOWN LIMITATIONS" applied to the RC1-era build. Library roots, thumbnail pipeline v3, Live Photo logical assets, fast metadata, recovery and the fast grid came after it and have not had a full packaged pass yet.

## Implemented

- **Library Folders, index in place (zero copy)**: register a root, recursive indexing, `FileSystemWatcher` + periodic reconciliation, `Present`/`Missing` files, unavailable roots keep their catalog state, removal never deletes media. [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md)
- **Managed Import** ("Copy into Pearl Library", iPhone): Staging → verify → SHA-256 → exact-duplicate policy → final destination. [IMPORT_PIPELINE.md](IMPORT_PIPELINE.md)
- **iPhone import (MVP level)**: WPD detect and scan, selected-only, explicit destination, process-isolated helper, truthful scan status.
- **Thumbnails v3**: persistent cache with fingerprints, states, bounded retries and concurrency, viewport priority, restart reuse, video frames through Windows Media Foundation.
- **Metadata**: built-in header-only reader in parallel batches with a progress indicator; ExifTool optional.
- **Live Photos** as one logical asset: identifier-first pairing, hidden motion, LIVE badge, playback, export of both files, Trash of both files. [LIVE_PHOTOS.md](LIVE_PHOTOS.md)
- **Orientation** applied once: EXIF 1–8, HEIF container, video track matrix. [ORIENTATION.md](ORIENTATION.md)
- **Browsing**: grid by display date (capture date → file date → import date), Info Panel, viewer (photo, video, Live Photo), basic `LIKE` search and filters, favorites, albums (create, add photos, open).
- **Fast grid and viewer**: virtualized rows, a sliding window of at most 3,000 loaded photos, index-ordered pages (migration 013), keyset viewer navigation, a bounded decoded-thumbnail cache, background work that yields to input. Accepted by hand on the owner's real library of about 3,000 photos (2026-10-10). [PERFORMANCE.md](PERFORMANCE.md)
- **Local quality gate** instead of hosted CI: `scripts/run-local-verification.ps1` (Quick / Full / Perf). [TESTING.md](TESTING.md#before-merging-local-quality-gate)
- **Safety**: Trash (soft delete, restore, confirmed delete; originals deleted only from internal `Originals/`), diagnostics with privacy-safe export, library lock, one-window session lock.
- **Data integrity and recovery** (migration 012): validated and rotated catalog backups (manual, pre-migration, pre-recovery), crash detection, catalog health checks (quick / after-crash / deep), "Library needs attention" recovery from the newest validated backup with the damaged catalog preserved, recoverable import finalization, staging classification, startup recovery of thumbnails and jobs, Library Health on Diagnostics with safe repairs, validated library folder relink (CLI), privacy-safe catalog manifest. [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md)
- **Album management** (Beta feature): rename an album, delete an album (its photos stay in the library and on disk), remove one or more items from an album (Live Photo aware, with Undo; 20 or more items ask first). Catalog-only: no file is touched and nothing goes to Trash. [USER_GUIDE.md](USER_GUIDE.md#albums)
- **Design**: Pearl Light / Aurora baseline on all pages, matching `Pages/*.png`.

## Partial / requires hardening

- HEIC/HEIF rendering: decoded by Magick.NET's bundled libheif (no Windows codec needed) and covered by synthetic HEIC fixtures; no broad validation on real iPhone HEIC files yet.
- Live Photos and metadata: correct on one real library; not yet validated on a broad set of real files.
- Scale: 10k and 50k measured on synthetic libraries only; on them, input latency p95 during continuous scrolling is about 0.5 s with many Gen2 collections (open question for a realistic 50k library). [PERFORMANCE.md](PERFORMANCE.md)
- iPhone: validated on real hardware with small selected samples only; WPD visibility can differ from Apple Photos/iCloud.
- Backup: catalog-only (photos are not copied); validated and rotated; restore of the newest validated backup from the recovery state or CLI. No wizard for choosing an older backup, no scheduled/cloud/NAS backup.
- Library folder relink: CLI only (`--relink-library-folder`); no desktop dialog yet.
- Search: `LIKE` only, no FTS; 7.8 ms on a synthetic 50k catalog, not measured on a real 50k library.
- First run: onboarding exists; not yet reviewed with a fresh user for the Beta.
- Packaging: the portable package exists but has not been re-validated on a clean Windows machine with the current build.

## Planned for Beta (not implemented)

- **Duplicates screen**: exact SHA-256 duplicate groups across the library, explicit user actions only, no automatic deletion. Today: the screen is in the sidebar (summary, filters, group cards, keep one / keep all, the confirmation with the Windows Recycle Bin or Pearl-only choice for folder copies); it awaits the owner's manual check before it counts as done.
- **Themes**: switching to Graphite Glass and Midnight Pearl with every screen rendered. Today: stored preferences only; only Pearl Light renders.

## After the Beta

- **1.0 Public** (preliminary): installer and code signing · resumable iPhone WPD scan/transfer · backup restore wizard (choose any backup) · desktop relink dialog · optional FTS · thumbnail cache rebuild tools.
- **Next**: Places (offline map) · opt-in local People & Faces · large thumbnails, BLAKE3, scheduled backup · PhotoKit companion app · optional libimobiledevice backend · local OCR and semantic search. People and Places stay disabled "Later" placeholders in the Beta.

## Known architectural rules

1. **Local-first.** No cloud, no account, no telemetry upload, no online AI, no required network.
2. **Library Folder = zero copy.** Adding a folder indexes it in place; Pearl only reads it and never writes into it.
3. **Managed Import uses Staging.** Copies go through Staging, verification and SHA-256 before the duplicate decision and final placement.
4. **Originals are never modified automatically.** No automatic delete, move, rename or rewrite. Pearl writes only to its database, cache, logs, sidecars and, for Managed Import, Staging and the chosen destination.
5. **A Live Photo is one logical asset.** The still is the logical item; the motion file is a hidden component in every user-facing query and count (`LogicalAssetSql`).
6. **No automatic duplicate deletion.** Duplicates are exact SHA-256 matches, skipped only during copies and only when the user leaves the option on. The planned Duplicates screen only shows groups; any action is the user's explicit choice.
7. Removing a library folder never deletes media; an unavailable root never loses catalog state.
8. Security warnings (NuGet Audit) are never suppressed.
9. Recovery never touches originals: repairs change only Pearl's catalog, cache, staging and job state; a damaged catalog is preserved, never deleted or overwritten by an empty one; unknown staging content is never removed.

## Known implementation discrepancies

Fixed in the pre-recovery cleanup: legacy thumbnail jobs (retired by migration 011), the unused legacy Live Photo pairing service (removed), the "iPhone import comes later" and "Live Photo playback is not available" texts, the new-library `Cache/VideoStills/` folder, and ignored positive EXIF time offsets. Still open:

- The theme preference accepts three values but there is no theme-switching code; the UI labels Graphite Glass and Midnight Pearl as "coming later". Theme switching is planned for the Beta.
- The app still names its channel "MVP Release Candidate" (`--version`, packaged docs) while the docs call the next release the Beta; the version string and labels are unchanged on purpose until the owner decides.

## Documentation map

| Topic | Doc |
| --- | --- |
| Product | [PRODUCT.md](PRODUCT.md) |
| Beta scope and release plan | [MVP_SCOPE.md](MVP_SCOPE.md) |
| Status per area | [ROADMAP.md](ROADMAP.md) |
| Architecture | [TECHNICAL_ARCHITECTURE.md](TECHNICAL_ARCHITECTURE.md) |
| Schema | [DATA_MODEL.md](DATA_MODEL.md) |
| Import pipelines | [IMPORT_PIPELINE.md](IMPORT_PIPELINE.md) |
| Library folders and thumbnails | [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md) |
| Library health, backups, recovery | [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md) |
| Live Photos / orientation | [LIVE_PHOTOS.md](LIVE_PHOTOS.md), [ORIENTATION.md](ORIENTATION.md) |
| Search / viewer | [SEARCH.md](SEARCH.md), [VIEWER.md](VIEWER.md) |
| Performance | [PERFORMANCE.md](PERFORMANCE.md) |
| Testing | [TESTING.md](TESTING.md), [IPHONE_USB_MANUAL_TESTING.md](IPHONE_USB_MANUAL_TESTING.md) |
| Privacy | [PRIVACY.md](PRIVACY.md), [PRIVACY_SUMMARY.md](PRIVACY_SUMMARY.md) |
| Licenses | [LICENSES.md](LICENSES.md), [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) |
| Design | [DESIGN_SYSTEM.md](DESIGN_SYSTEM.md), [MAIN_PAGE_DESIGN.md](MAIN_PAGE_DESIGN.md), `Pages/*.png` |
| User-facing (packaged) | [USER_GUIDE.md](USER_GUIDE.md), [KNOWN_LIMITATIONS.md](KNOWN_LIMITATIONS.md), [TROUBLESHOOTING.md](TROUBLESHOOTING.md) |
| Agent rules | [CODEX_TASKS.md](CODEX_TASKS.md) |
| Acceptance before sharing a build | [MVP_ACCEPTANCE_CHECKLIST.md](MVP_ACCEPTANCE_CHECKLIST.md) |
| People & Faces plan (Next) | [FACE_RECOGNITION.md](FACE_RECOGNITION.md) |

## Historical reports

Historical report — superseded by current implementation. Kept unchanged as evidence; do not treat them as current behaviour:

- [PROJECT_AUDIT_H45.md](PROJECT_AUDIT_H45.md)
- [REPOSITORY_CLEANLINESS_H46.md](REPOSITORY_CLEANLINESS_H46.md)
- [IPHONE_RC_VALIDATION_H47.md](IPHONE_RC_VALIDATION_H47.md)
- [IPHONE_SCAN_DIVERGENCE_H48.md](IPHONE_SCAN_DIVERGENCE_H48.md)
- [QA_RC1_REPORT.md](QA_RC1_REPORT.md)
- [RC1_RELEASE_NOTES.md](RC1_RELEASE_NOTES.md)
- [CODEX_TASKS_HISTORICAL_BACKLOG.md](CODEX_TASKS_HISTORICAL_BACKLOG.md) (the original MVP build plan)
- [`design-qa.md`](../design-qa.md) (design QA of the redesign pass)
