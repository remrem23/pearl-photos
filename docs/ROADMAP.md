# Roadmap

This is a status map, not a changelog. For the short current picture read [CURRENT_STATUS.md](CURRENT_STATUS.md) first;
for what the Beta includes see [MVP_SCOPE.md](MVP_SCOPE.md) (Beta scope).

Legend: ✅ Implemented · 🟡 Partial / needs hardening · ⏳ Planned · 🚫 Out of scope

## Principle

Pearl Photos ships reliability before intelligence: safe local library, browsing, Trash, diagnostics and backup come
before ML, cloud or social features.

## Releases

Decided by the product owner on 2026-10-10:

| Release | What | Status |
| --- | --- | --- |
| **Beta** (closed, circle of friends) | The former MVP + album management + Duplicates screen + Graphite Glass / Midnight Pearl themes; portable zip, no installer or signing required | Current goal: Beta hardening and the three new features |
| **1.0 Public** | Installer, code signing, reliability items below (preliminary split) | After the Beta |
| **Next** | Places, People & Faces, other future items | After 1.0 |

## Where we are

**Beta hardening, plus the planned Beta features (album management done).** The former MVP feature set is in place (library roots indexed in
place, managed import, iPhone import, thumbnails, metadata, Live Photos, viewer, search, favorites, albums, Trash,
diagnostics, validated catalog backups, catalog recovery, Library Health, a fast virtualized grid), and album
management is done. The Duplicates screen and theme switching are not implemented yet.

## Beta feature status

| Area | Status | Notes |
| --- | --- | --- |
| Library creation, manifest, SQLite, migrations 001–014, validated pre-migration backups, library lock, one-process session lock | ✅ | |
| Library Folders: add root, index in place (zero copy), watcher + reconciliation, unavailable roots, non-destructive removal | ✅ | [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md) |
| Managed folder import ("Copy into Pearl Library"): Staging, verify, SHA-256, exact-duplicate policy | ✅ | [IMPORT_PIPELINE.md](IMPORT_PIPELINE.md) |
| iPhone import over WPD: detect, scan, selected-only, explicit destination, Staging, SHA-256, dedupe, process-isolated helper | ✅ | MVP level; see limits below |
| Thumbnail pipeline v3: persistent cache, states, bounded retries, viewport priority, fingerprint invalidation, video via Media Foundation | ✅ | |
| Fast metadata: header-only, parallel batches, progress indicator; ExifTool optional | ✅ | |
| Live Photos as one logical asset: identifier pairing, hidden motion, LIVE badge, playback, export of the pair, Trash of the pair | ✅ | [LIVE_PHOTOS.md](LIVE_PHOTOS.md) |
| Orientation: EXIF 1–8, HEIF container, video track matrix, one transform per path, cache v3 invalidation | ✅ | [ORIENTATION.md](ORIENTATION.md) |
| Viewer: photo, video, Live Photo motion, zoom, rotate (view only), navigation | ✅ | Video and motion playback depend on installed Windows codecs |
| Basic search (SQLite `LIKE`) and structured filters, favorites | ✅ | No FTS; `LIKE` search took 7.8 ms on a synthetic 50k catalog |
| Albums: create, add photos, open | ✅ | |
| Trash: soft delete, restore, confirmed permanent delete (internal Originals only) | ✅ | |
| Diagnostics: local events, export without originals/thumbnails | ✅ | |
| Data integrity: validated/rotated catalog backups, crash detection, catalog checks, restore of the newest validated backup (damaged catalog preserved), recoverable import finalization, staging classification, Library Health with safe repairs, privacy-safe catalog manifest | ✅ | [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md); no wizard to pick an older backup; relink is CLI-only |
| Design: Pearl Light / Aurora baseline for all pages | ✅ | Reference: `Pages/*.png` |
| HEIC/HEIF thumbnails and viewer | 🟡 | Decoded through Magick.NET's bundled libheif (no Windows codec needed); synthetic HEIC fixtures cover metadata, dimensions, orientation, thumbnail and cache; broad real-device validation still pending |
| Portable Windows x64 package (zip) and release smoke | 🟡 | Exists (`scripts/package-release.ps1`); needs a clean-Windows pass on the current build |
| Grid and viewer speed | ✅ / 🟡 | Accepted by hand on the owner's real library (about 3,000 photos, 2026-10-10); 10k/50k measured on synthetic libraries only, with an open question on scroll input latency and Gen2 collections; see [PERFORMANCE.md](PERFORMANCE.md) |
| Local quality gate replacing hosted CI (`scripts/run-local-verification.ps1`) | ✅ | [TESTING.md](TESTING.md#before-merging-local-quality-gate) |
| Album management: rename, delete (photos stay), remove photos from an album | ✅ | Catalog-only; see [USER_GUIDE.md](USER_GUIDE.md#albums) |
| Duplicates screen: exact SHA-256 groups across the library, explicit user actions only | 🟡 | The screen exists (T13c); awaiting the owner's manual check — see [USER_GUIDE.md](USER_GUIDE.md#duplicates) |
| Themes Graphite Glass / Midnight Pearl: switching and rendering of every screen | ⏳ | Planned for Beta; today stored preferences only, only Pearl Light renders |
| Clear first run and honest known limitations | 🟡 | Onboarding exists; to be reviewed with a fresh user before the Beta |

## Beta hardening (open blocks)

Done: data integrity and recovery (migration 012, see [LIBRARY_HEALTH_AND_RECOVERY.md](LIBRARY_HEALTH_AND_RECOVERY.md));
grid and viewer performance on the owner's real library; the local quality gate. Still open, in no fixed order:

1. ⏳ **Real Live Photos and metadata** on a broad set of real iPhone and camera files: pairing, motion playback, capture
   dates, GPS, orientation.
2. ⏳ **Real HEIC/HEIF** files: thumbnails and viewer on real iPhone HEIC, not only synthetic fixtures.
3. ⏳ **A realistic 50k library with real media**: indexing, metadata, thumbnails, scrolling, memory, restart with a warm
   cache, `LIKE` search at that size, and the open question on scroll input latency and Gen2 collections seen on
   synthetic libraries ([PERFORMANCE.md](PERFORMANCE.md)).
4. ⏳ **Real iPhone reliability**: more devices and Windows versions, larger selected imports, disconnect and lock during
   transfer.
5. ⏳ **Clean Windows**: the portable zip on a fresh machine without developer tools, Windows N (no Media Foundation), a
   missing HEVC extension, release smoke on the package, and the recovery screen on the packaged build.
6. ⏳ **Implementation discrepancies**: see [CURRENT_STATUS.md](CURRENT_STATUS.md#known-implementation-discrepancies).

## 1.0 Public (planned, preliminary split)

- ⏳ Installer and code signing.
- ⏳ Advanced, resumable iPhone WPD scan and transfer (resume after disconnect, transfer cache, per-container progress).
- ⏳ Backup restore wizard: choose any validated catalog backup.
- ⏳ Desktop dialog for relinking a moved library folder (today CLI only).
- ⏳ Optional FTS index for search, if measurements on a realistic 50k library require it.
- ⏳ Thumbnail cache rebuild tools.

## Next (after 1.0)

- ⏳ Places (offline map, no online geocoding by default).
- ⏳ Opt-in local People & Faces ([FACE_RECOGNITION.md](FACE_RECOGNITION.md)).
- ⏳ Large (1024+) thumbnails, BLAKE3 secondary hash, scheduled backup.
- ⏳ PhotoKit companion app for iPhone (Apple Photos-level parity, iCloud-aware).
- ⏳ Optional libimobiledevice backend.
- ⏳ Local OCR and semantic search, after model, license and privacy review.

The split between 1.0 and Next is preliminary and can change after the Beta.

## Out of scope

- 🚫 Cloud sync, accounts, telemetry upload, online AI.
- 🚫 Mobile apps (other than a possible iPhone companion for import).
- 🚫 Photo editor, social sharing.
- 🚫 Automatic deletion of duplicates.
- 🚫 Automatic moving, renaming or rewriting of originals.

## Re-scope requirements

Any proposal for an out-of-scope feature must document: user problem, privacy impact, data model impact, dependency and
license impact, whether media, metadata, hashes, thumbnails or diagnostics leave the machine, failure modes, how it is
disabled, and why it should come before remaining local reliability work.

## History

The milestone-by-milestone log that used to live here is superseded by this status map. Historical reports:

- H45 project audit: [PROJECT_AUDIT_H45.md](PROJECT_AUDIT_H45.md)
- H46 repository cleanliness and selected iPhone import: [REPOSITORY_CLEANLINESS_H46.md](REPOSITORY_CLEANLINESS_H46.md)
- H47 real-iPhone RC validation: [IPHONE_RC_VALIDATION_H47.md](IPHONE_RC_VALIDATION_H47.md)
- H48 scan divergence (16,701 vs 12,884 was a temporal WPD snapshot difference): [IPHONE_SCAN_DIVERGENCE_H48.md](IPHONE_SCAN_DIVERGENCE_H48.md)
- RC1 QA and release notes: [QA_RC1_REPORT.md](QA_RC1_REPORT.md), [RC1_RELEASE_NOTES.md](RC1_RELEASE_NOTES.md). The H49 RC status was "RC PASS WITH KNOWN LIMITATIONS" for that build; library roots, thumbnail v3, Live Photo logical assets and fast metadata came after it.
