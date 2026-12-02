# Known Limitations

## WPD Snapshot Completeness

Equivalent H48 CLI, Desktop-equivalent helper, and actual Desktop scans converged, so the app no longer has an unexplained CLI/Desktop count split. Windows WPD exposure can still change between scans. `Completed / Exhausted` means Pearl exhausted the graph exposed for that invocation; it does not guarantee equality with the iPhone Photos app or iCloud library. The external cause of the historical `16,701` to `12,884` reduction remains unverified.

Pearl Photos 0.1.0-rc.1 is a pre-release build on the way to a closed Beta (the app still labels its channel "MVP Release Candidate"). It is not the 1.0 Public release. See `CURRENT_STATUS.md` in the source repository for the current state.

## Not Implemented In This Build

- No cloud sync.
- No accounts or sign-in.
- No telemetry upload.
- No OCR.
- No face recognition or People indexing.
- No semantic/vector search.
- No maps or geocoding.
- No photo editor.
- No advanced video engine (playback uses Windows' own codecs).
- Duplicates finds exact copies only (same SHA-256), and only among photos and videos whose size matches another file's. "Checked today 14:05" is when this session last looked; Pearl does not keep it between sessions. Files only in the cloud or on a drive that isn't connected aren't compared until they can be read.
- "Move to the Windows Recycle Bin" is not offered for copies on drives where Windows has no Recycle Bin: removable drives (USB sticks, memory cards), network locations, and drives where the Recycle Bin is turned off or smaller than the file (when its size is not set, Pearl assumes 5 % of the drive). Files on a `subst` drive letter go to the Recycle Bin of the drive they really are on. Cloud-only copies (OneDrive "files on demand") in your folders can only be removed from Pearl; their file is not read or touched. A cloud-only copy in Pearl Originals cannot be removed until it is downloaded to this PC. There, a copy can only be removed from Pearl (the file stays on disk). Pearl never deletes such a file permanently instead.
- People and Places are disabled "Later" placeholders.
- No resumable iPhone scan or transfer.
- No wizard for restoring an older catalog backup, and no scheduled backup (the newest validated backup can be restored from "Library needs attention").
- Only the Pearl Light theme is rendered; Graphite Glass and Midnight Pearl are stored preferences only. Theme switching is planned for the Beta.
- Albums can be created, filled and opened, but not yet renamed or deleted, and a photo cannot yet be removed from an album (planned for the Beta).
- No similar-duplicate detection.
- No auto-delete duplicates.
- No auto-updater, MSIX, Store package, installer or code signing: the build is a portable zip. An installer and signing are planned for 1.0 Public.

## iPhone Import Limitations

iPhone USB import is best-effort through Windows Portable Devices (WPD) media streams. Pearl Photos now tries direct WPD object traversal and resource streaming before falling back to older Shell namespace probing. Some Windows/iPhone combinations may:

- detect the phone through PnP but not expose it through WPD
- expose WPD folders but no DCIM/media file objects
- expose media entries but not allow WPD resource streaming
- require unlock/trust prompts
- fail when originals are only available through iCloud optimization

Pearl Photos does not download from iCloud, install Apple components, use libimobiledevice, or ship a Companion app in this build.

RC1 hardware validation has covered one unlocked/trusted Windows-visible iPhone. Direct WPD object traversal exposed a large DCIM/media tree and is the preferred scan backend. Shell/Explorer namespace probing may still fail to expose browseable DCIM in an unpackaged desktop runtime, and the `Windows.Media.Import` PhotoImport projection may be unavailable outside packaged/WinRT-capable contexts. These are diagnostics/fallback limitations, not blockers when direct WPD returns a complete scan.

A low fixed scan count, such as the old 221-candidate result, should not be accepted as complete unless `--iphone-count-compare` proves all available Windows APIs expose only that count. Full scans should run without `--limit`; explicit limits are sample/debug caps and should report `Partial`.

## Media Limitations

- HEIC/HEIF thumbnails are decoded by the bundled Magick.NET (libheif); the viewer shows HEIC from its medium thumbnail. HEIC has not yet been validated on a broad set of real files.
- Video thumbnails and video / Live Photo playback use Windows Media Foundation and depend on installed codecs. HEVC needs the Windows HEVC extension; Windows N editions need the Media Feature Pack. Without a codec the video shows a placeholder and the file is kept.
- RAW/DNG is preserved; the thumbnail is decoder-dependent and RAW editing is not implemented.
- Corrupt media shows fallback states instead of repair.

## Metadata Limitations

The built-in reader reads photo headers (EXIF, dimensions, format) and movie QuickTime metadata without requiring ExifTool. ExifTool is optional and not bundled; when installed locally it is used first and can cover uncommon tags. Files without embedded camera EXIF show file facts and dates without invented camera or location values. Codec/decoder support still limits metadata for formats the built-in reader cannot open.

## Library Folders

- **Add to Library** indexes a folder where it is; nothing is copied. Pearl keeps up with changes through a file watcher and periodic re-checks (a full pass at startup and every 15 minutes), so a change can take a moment to appear.
- A folder on a drive that is not connected is shown as unavailable; its items stay in the library and come back when the drive does.
- Removing a library folder removes it from Pearl only; its files are never deleted.
- "Delete permanently" on a photo from a library folder removes it from Pearl only; the file stays in your folder, and Pearl keeps it out of the library. If that file is later edited (its size or modification time changes), Pearl treats it as a new photo and shows it again. A deleted file that is renamed and copied in the same pass (two identical candidates), or copied elsewhere in the folder while the original stays, is also shown again as a new photo.
- A library folder cannot be inside the Pearl library, and library folders cannot be nested.
- Folders reached through a junction, symbolic link or mount point inside a library folder are not indexed. Add the real folder as a library folder instead. Photos an older build indexed through such a link leave the library; if the same file is also indexed under its real path, its favorites and albums move to it.

## Import Source Safety Notes

Folder Import (T32a): `Stop` ends a copy between files; the files not copied stay planned in that import session (shown
as stopped in the import history) and are not resumed automatically: copy the folder again and the copied ones are
skipped as duplicates. After `Add to Library`, `Show these photos` opens Recently Added (there is no filter for one
library folder yet). The pictures in the progress strip are decoded from the source files for JPEG, PNG, BMP, GIF,
TIFF, WebP and HEIC/HEIF (when Windows has the codec) and turned upright by their orientation; videos and RAW files
show a placeholder. The pictures of a result are the files seen while it ran (after Add, the folder's samples when the
folder was small), at most two rows.

"Copy into Pearl Library" preserves the selected source folder and refuses sources inside the active Pearl Photos library root. If a user intentionally wants to import files that already sit inside a Pearl library folder, they should copy those files to a separate temporary folder first, then import from there. This guard is deliberate: it keeps managed cleanup for `Staging/`, `Originals/`, `Sidecars/`, cache, and Trash separated from user-controlled source folders.

## Live Photo Limitations

A Live Photo appears as one item with a LIVE badge when its photo and movie are paired by Apple's content identifier (or by a strict same-name, same-folder, same-moment rule). The viewer plays the motion through Windows codecs; without a codec it shows the photo and keeps both files. Pairs that cannot be proven stay as two separate items.

- A photo whose movie was not kept (for example, exported without it) is shown as a normal photo, without the LIVE badge.
- Some exports leave a `.MOV` that is really a JPEG or HEIC image, often a byte copy of the photo next to it. Pearl recognizes it by its content and shows it as a photo under its `.MOV` name; it is never taken for a Live Photo movie, and the file is kept unchanged. When it is a copy, the photo appears twice until duplicates can be managed.
- The opposite case, a movie saved with an image extension, is not detected: it is cataloged as a photo by its extension and does not play.

## Backup Limitations

Catalog backups copy Pearl's SQLite catalog only (albums, favorites, metadata, Live Photo pairs, Trash, folders, import history). They do not copy originals, library folders or thumbnails. Every backup is validated before it is listed, and Pearl also makes one before each schema migration and before a recovery. When the catalog is damaged, "Library needs attention" can restore the newest validated backup and keeps the damaged file. There is no wizard for choosing an older backup, and no scheduled, cloud or NAS backup.

## Performance Limitations

The target is a usable 50k-asset library with bounded catalog loading. Grid and viewer speed were checked by hand on a real library of about 3,000 photos. 10k and 50k have been measured only on synthetic libraries; on those, continuous fast scrolling showed input delays of about half a second, which is still being investigated. A real 50k archive is not yet validated. Larger libraries come after the Beta.

## Validation Boundary

Default automated tests and smoke use fake/hardware-neutral iPhone dependencies. Real-device checks require explicit opt-in and are never part of normal build, test, smoke, publish, or release smoke.

H47 validated selected-only import on the original large iPhone and found a historical `16,701` versus `12,884` scan-count divergence. H48 then ran equivalent CLI, Desktop-equivalent helper, and actual Desktop experiments; all current paths converged at `12,884` candidates, `14,148` objects, and `101` folders, with persisted and displayed counts equal. The earlier larger result was a different-time WPD snapshot, not an H48 persistence or hydration loss.

This resolves the app-layer divergence but not Windows/iPhone visibility itself. `Completed / Exhausted` means Pearl traversed every object exposed by WPD for that invocation. It does not mean WPD exposed every item in Apple Photos or iCloud. The H49 media and package checks gave the RC1-era build `RC PASS WITH KNOWN LIMITATIONS`; the current build is in Beta hardening.
