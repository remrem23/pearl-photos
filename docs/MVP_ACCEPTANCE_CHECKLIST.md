# Acceptance Checklist

Use this checklist before sharing a build with testers (the closed Beta; scope in [MVP_SCOPE.md](MVP_SCOPE.md)). The file keeps its old name so existing links still work.

## Package Checks

- `scripts/run-local-verification.ps1` (Full profile) passes on the commit being packaged; see [TESTING.md](TESTING.md#before-merging-local-quality-gate).
- Portable release folder exists.
- Portable zip exists.
- `RELEASE_MANIFEST.json` exists.
- `checksums.sha256` exists.
- Release docs are included.
- Packaged Desktop launches.
- Packaged CLI runs `--version`.

## Library Checks

- Create a new library.
- Open an existing library.
- Confirm required folders are created.
- Run `--library-lock-status`.
- Run `--library-health`.

## Library Folder Checks

- Add a folder with photos and videos with `Add to Library`; confirm nothing is copied into the library and the folder is unchanged.
- Add, rename and delete a file in that folder in Explorer; confirm the catalog follows.
- Disconnect the folder's drive (or rename the folder); confirm it shows as unavailable and items return when it is back.
- Remove the library folder; confirm its files are still on disk.
- Confirm photo and video thumbnails, capture-date order and upright orientation without manual steps.

## Copy Import Checks

- Copy a folder with at least two images (`Copy into Pearl Library` or `--import-folder`).
- Re-import the same folder with default duplicate skipping ON.
- Import the same folder with `--allow-duplicates`.
- Confirm source files are unchanged.
- Confirm thumbnails appear or failed states are clear (no manual job run is needed in the desktop app).

## Browse And Viewer Checks

- Search by filename.
- Filter by media type.
- Favorite and unfavorite an asset.
- Create an album, add photos to it and open it.
- Open Basic Viewer for a photo.
- Try a video if a supported fixture is available.
- Pair/list a dummy Live Photo still/MOV set.
- Confirm LIVE badge/details for a complete pair, one tile only, and motion playback when a real Live Photo and codec are available.

## Trash Checks

- Move an asset to Trash.
- Restore it.
- Confirm permanent delete refuses without confirmation.
- Confirm permanent delete affects only library-managed files (internal `Originals/`, thumbnails, sidecar), never files in a library folder.

## Backup And Diagnostics Checks

- Back up catalog; confirm the text says original photos are not copied and the backup is listed.
- Export manifest; confirm it contains no folder paths or file names.
- Library Health: Check now shows Healthy, Needs attention or Problem with when it was checked; Fix safe issues shows its plan and asks before changing anything; the Background work card replaces the Jobs page.
- Close the app normally and reopen: no recovery runs. Kill the process and reopen: the library opens normally (a crash alone is not damage).
- Open the same library in a second window: it is refused with "already open in another Pearl Photos window".
- On a COPY of a library, truncate `Database/library.sqlite`: the app shows "Library needs attention"; Try latest validated backup restores it and shows "Recovered from" and where the damaged catalog was preserved.
- Run `scripts/qa-library-health.ps1` (temporary fixture only).
- Export diagnostics.
- Confirm diagnostics exclude originals and thumbnails by default.
- Run `--performance-summary`.

## iPhone Checks

- Without hardware: run detect, scan, and import commands and confirm clean no-device guidance.
- With hardware if available: connect USB, unlock, Trust This Computer, scan, import a small limited set, and verify source media is unchanged.

## Performance Checks

- Create a synthetic 10k library (database rows only; this is not a real-media validation).
- Run search/filter/performance summary.
- Launch Desktop with `--smoke-exit`.
- Scroll the grid from top to bottom: further pages load while scrolling without a click (the Load More button under the grid stays as a fallback), and a timeline jump opens that position.
- Open the viewer and step through 20 photos with the arrow keys: each photo appears without a visible wait.
- On a real library, scroll All Photos and step through the viewer by hand; note anything that feels slow (see [PERFORMANCE.md](PERFORMANCE.md#checking-on-your-own-pc)).

## Scope Checks

- No cloud account.
- No telemetry upload.
- No OCR.
- No face recognition.
- No semantic search.
- No maps/geocoding.
- No photo editor.
- No auto-delete duplicates.
- People and Places are disabled "Later" placeholders.

## Planned For Beta (add these checks when the features land)

Not implemented yet; do not mark them as passed.

- Albums: rename an album; delete an album and confirm its photos stay in the library; remove a photo from an album.
- Duplicates: the screen lists exact SHA-256 duplicate groups across the library; nothing is deleted or moved without an explicit user action.
- Themes: Graphite Glass and Midnight Pearl switch at runtime and every page renders correctly in each.

## RC1 QA Status

> Historical record. The status sections below describe the RC1-era build (before library roots, thumbnail v3, Live Photo logical assets and fast metadata). Current status: see `CURRENT_STATUS.md` in the source repository.

Validated on 2026-06-01 in `docs/QA_RC1_REPORT.md`.

- PASS: package structure, manifest, checksums, zip checksum, and release docs.
- PASS: packaged CLI/Desktop release smoke.
- PASS: fresh temp library folder import, duplicate policy ON/OFF, jobs, search/filter, favorites, viewer, Live Photo pairing, Trash restore/permanent delete on disposable assets, backup, health, diagnostics, performance summary, lock status, and iPhone no-device flow.
- PASS: safe non-destructive `G:\test` packaged checks.
- PASS: synthetic 10k packaged summary/search/filter/performance/Desktop smoke checks.
- NOT PERFORMED: real iPhone hardware validation, because hardware was not available in the QA environment.
- RC status: PASS WITH KNOWN LIMITATIONS.

## H46 Status Correction

- PASS (automated/fake): persisted candidate selection, empty default selection, eligible bulk selection, selected-only execution, destination/confirmation gate, stale-session invalidation, truthful termination mapping, and hardware-neutral script boundaries.
- NOT PERFORMED: any query of the currently connected different iPhone.
- REQUIRED BEFORE RC: repeat full scan and selected import validation on the original large iPhone, including truthful count/status, destination propagation, and source immutability.
- Historical H46 RC status at that time: BLOCKED.

## H47 Large-iPhone Validation

- PASS: actual Desktop fresh scan state, zero default selection, visible progress, enabled Cancel, explicit destination, and final confirmation.
- PASS: cancel-before-import created zero destination files.
- PASS: controlled three-item selected import processed only the selected sample (two imported, one exact duplicate skipped, zero failed).
- PASS: no new internal Originals file, no new orphan Staging file, and unchanged 12,884-candidate post-import Desktop snapshot.
- PASS: 10,000 selected IDs cross the real helper request-file boundary without Windows command-line overflow.
- BLOCKED: scan completeness/count stability. One H47 helper scan returned 16,701 candidates while repeated Desktop scans returned 12,884; the cause is unverified.
- Historical H47 RC status at that time: BLOCKED.

## H48/H49 Final RC Reconciliation

- PASS: H48 equivalent CLI, Desktop-equivalent helper, and actual Desktop scans converged at 12,884 candidates / 14,148 objects / 101 folders for the same current WPD snapshot; persisted, DB, hydrated, and visible counts matched.
- LIMITATION: `Completed / Exhausted` proves exhaustion of the current WPD graph only. It does not prove parity with Apple Photos or iCloud, and WPD visibility can change between scans.
- PASS: H49 verifies HEIC/HEIF classification, byte/extension preservation, non-fatal metadata failure, non-crashing thumbnail `Unsupported`, and Basic Viewer fallback. Real HEIC rendering remains codec-dependent and manually unverified on the H49 machine.
- PASS: folder and iPhone product documentation consistently describes multiple library folders, explicit iPhone destination, empty default selection, selected-only import, and no source mutation.
- H49 build, 321 hardware-neutral tests, smoke, publish smoke, package verification, and release smoke passed. RC status at that time: `RC PASS WITH KNOWN LIMITATIONS`.
