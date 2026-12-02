# Pearl Photos Product Definition

## Product Promise

Pearl Photos is a local-first Windows photo library app. It catalogs the photo folders a user already has, where they are, and safely brings photos and videos in from iPhones or other folders when the user explicitly asks for a copy.

The core promise is simple: never lose or touch originals, index existing folders without copying them, skip exact duplicates by default when copying, keep the library understandable, and make browsing fast enough that the app feels trustworthy as a daily photo home.

Current implementation status: [CURRENT_STATUS.md](CURRENT_STATUS.md).

Pearl Photos is private by default. It does not require an account, cloud storage, online AI, uploads, social sharing, or a network connection for the MVP.

## Target Users

- Windows users with photos scattered across iPhone DCIM folders, downloads, camera cards, backup folders, and old drives.
- Users who want a calm local library instead of a cloud account.
- Users who care more about preserving originals and avoiding duplicate imports than about automatic AI organization.
- Users who need simple diagnostics when an import fails.

## Primary Jobs

1. Set up a local Pearl Photos library folder.
2. Add existing photo folders to the library; Pearl indexes them in place (zero copy) and keeps up with changes.
3. Optionally copy a folder into the library ("Copy into Pearl Library") through Staging, verification and SHA-256.
4. Scan an iPhone over USB, explicitly select eligible items, choose a destination, and import only that selection.
5. Preserve original media bytes; never modify, move, rename or delete them automatically.
6. Detect exact duplicates using SHA-256 during copies and skip them by default while letting the user allow duplicate copies for a specific import.
7. Generate photo and video thumbnails in the background, visible tiles first, and show clear placeholders for media without an available decoder.
8. Show a Live Photo as one item that can play its motion.
9. Browse a responsive photo-first grid ordered by capture date.
10. Open a photo or video viewer.
11. View basic metadata.
12. Review Recent Imports and import sessions.
13. Move assets to Trash without immediately deleting originals.
14. Export diagnostics and create a manual database backup with a manifest.

## Product Principles

- Originals are sacred: files indexed in place are only read; files copied by Managed Import are verified and hashed before they become library assets. Pearl never modifies, moves, renames or deletes an original automatically.
- Local first means local by default: all primary data, thumbnails, metadata, logs, diagnostics, and backups are stored on the user's machine.
- Exact duplicate handling is conservative and user-controlled: skip only byte-identical files confirmed by hash when the import option is enabled.
- No destructive automation in MVP: the app must not auto-delete source files or duplicate-looking assets.
- Stability before intelligence: MVP must be useful and reliable before face recognition, OCR, semantic search, object detection, or any ML features.
- Photo-first UI: the grid and viewer matter more than dashboards, charts, or decorative chrome.
- Diagnostics must help users recover: failed imports need clear reasons and logs.

## Platform Decision

- MVP platform: Windows desktop.
- Runtime direction: C# and .NET desktop application.
- Storage: SQLite database inside the selected Pearl Photos library folder.
- Filesystem ownership: Pearl Photos owns its internal library structure (database, cache, logs, sidecars, Staging, `Originals/` for copied files). User-registered library folders are read only; Pearl never mutates them, source folders or iPhone media. The one exception is an explicit duplicate action: for an extra copy in a library folder, the person may choose "Move to the Windows Recycle Bin" (see Duplicate actions below).

## Library Definition

A Pearl Photos library is a user-selected folder with this required structure:

```text
Library/
  Originals/        files copied by "Copy into Pearl Library"
  Database/         library.sqlite and Backups/
  Cache/Thumbnails/ rebuildable thumbnails (v3)
  Staging/          temporary copies during Managed Import
  Logs/
  Sidecars/
  Trash/
```

The app may create missing subfolders during onboarding or repair (older libraries may also contain an empty `Cache/VideoStills/`, which is no longer used or created). Most media usually lives outside this folder, in registered library folders that are indexed in place; explicit iPhone destinations are registered the same way. Removing a registered folder from the catalog does not delete its files from disk.

## Supported Media

MVP supported inputs:

- JPEG, PNG, HEIC/HEIF, TIFF, WebP, DNG, MOV, MP4 and M4V are recognized and preserved.
- Still thumbnails are decoded by the bundled Magick.NET (HEIC/HEIF through its libheif); failure shows a clear fallback and never alters the original.
- Video thumbnails and playback use Windows Media Foundation and the codecs installed on the machine (HEVC needs the Windows HEVC extension).
- Sidecar files are preserved only when explicitly discovered beside a media file and tied to an imported asset.

MVP behavior for unsupported files:

- The file is not imported as a primary asset.
- The import report records the skip reason.
- The source file is not modified.

## Required MVP Screens

- Onboarding and library folder setup.
- Main app shell with navigation.
- Photo grid.
- Viewer for photos and videos.
- Metadata panel.
- Library Folders management (Settings).
- Folder Import (Add to Library / Copy into Pearl Library) and iPhone Import with progress and report.
- Recent Imports.
- Trash.
- Diagnostics.
- Backup action.

## Explicit MVP Exclusions

The following are out of MVP:

- Cloud sync.
- Accounts or sign-in.
- Mobile apps.
- Face recognition.
- OCR.
- Semantic search.
- Object detection.
- Online AI.
- Map view.
- Photo editor.
- Social sharing.
- Auto-delete duplicates.
- Collaborative albums.
- Remote access.
- Background upload services.

## Forbidden Features

The following must not be implemented unless the product scope is formally changed:

- Uploading user media to cloud services for indexing, AI, backup, diagnostics, or support.
- Sending file names, hashes, EXIF, thumbnails, or diagnostics over the network by default.
- Requiring an account to import, browse, view, trash, or back up the local library.
- Using online AI, hosted recognition APIs, or non-local model calls.
- Bundling dependencies with missing, non-commercial-only, or AGPL licenses without explicit approval.
- Auto-deleting source files after import.
- Auto-deleting duplicates from the library.

## Success Criteria

MVP is successful when a user can:

- Create a library.
- Add a mixed folder of photos and videos and see it indexed in place, then see later changes to that folder appear.
- Copy a folder into the library when they explicitly choose to.
- Scan an iPhone without copying media, then import only explicitly selected eligible items to an explicit destination.
- See exact duplicates skipped with a clear report.
- Browse thumbnails without waiting for every metadata job to finish.
- Open imported photos and videos.
- See basic metadata for an asset.
- Find a recent import session.
- Move an asset to Trash and restore it.
- Create a manual database backup and manifest.
- Export diagnostics without exposing private media content.

## Non-Negotiable Safety Rules

- Source files are read-only inputs.
- Library Folder indexing never copies or moves files and never writes into the folder. To find exact duplicates, Pearl also reads in the background (never changes) the library-folder files whose size matches another file in the library, and stores their SHA-256 locally in the catalog. Other files are not hashed.
- A Managed Import file is considered imported only after staging copy, verification, hashing, final move, database write, and import session item write complete.
- Removing a library folder never deletes its files.
- A duplicate is exact only when the content hash matches.

### Duplicate actions

- Nothing happens to a duplicate unless the person chooses it, copy by copy or "keep one, remove the others"; "Keep all" hides the group until another copy joins it.
- A copy in Pearl Originals only goes to Pearl Trash (space is freed when it is deleted permanently there).
- A copy in the person's library folder: each time, the person chooses "Remove from Pearl only" (the file stays on disk; the copy goes to Pearl Trash) or "Move to the Windows Recycle Bin" (the file moves to the Windows Recycle Bin and can be restored there). This is the only place where Pearl may remove a file from a user's folder, and only into the Windows Recycle Bin: never a permanent delete. Where Windows has no Recycle Bin for the drive (removable, network, `subst` drives, Recycle Bin turned off or too small) the choice is not offered.
- Before anything changes, the copy that stays must be reachable and on this PC, and its SHA-256 and that of every copy to remove are computed again and must match; a Live Photo copy goes with its movie (both in one Windows operation), and movies must be identical. Right before acting, Pearl also checks that no copy to remove is the kept file itself reached by another path (same volume and file id: a `subst` letter, a network share, a link). Otherwise nothing changes.
- A cloud-only copy (OneDrive "files on demand") in the person's library folder can be removed from Pearl only, without being read (owner decision D13); the file is not touched. A cloud-only copy in Pearl Originals is not removed until it is on this PC and can be checked.
- If Windows does not finish within 2 minutes, Pearl stops waiting and says so; until Windows has finished, no other copy goes to the Windows Recycle Bin and the copies involved can be neither kept nor removed, and the outcome is recorded when it arrives.
- If anything fails after a file reached the Windows Recycle Bin, Pearl still records that file as missing and says exactly what was done and what was not. A file that leaves its folder without Windows confirming the Recycle Bin is reported as an incident (Diagnostics, Error).
- Favorites and album memberships of removed copies are added to the kept copy (on by default).
- Deleting from Trash must require an explicit user action and clear warning.
- Logs must avoid full metadata dumps unless a diagnostics setting explicitly enables extra local detail.
- A WPD scan marked `Completed / Exhausted` proves only that Pearl exhausted the graph exposed by Windows for that invocation. It does not prove equality with Apple Photos or iCloud.
