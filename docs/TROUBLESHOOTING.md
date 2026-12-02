# Troubleshooting

## Large iPhone Counts Change Between Scans

First compare scan provenance, not only the candidate headline. Confirm helper build/path, timeout, depth, item limit, termination, objects/folders, persisted rows, hydrated rows, and visible rows. Use `--iphone-scan-session-diff` for redacted comparisons.

If all application layers agree but a later WPD snapshot contains fewer candidates, Windows/iPhone exposed a different USB-visible media set. Keep the iPhone unlocked and awake, verify trust and Explorer DCIM visibility, and check whether originals are locally available. Pearl cannot prove that iCloud-only or otherwise unavailable Photos items are present when WPD does not expose them.

## App Will Not Open A Library

- Confirm the folder exists and is writable.
- Confirm another Pearl Photos instance is not using the same library.
- Run:

```powershell
Cli\PearlPhotos.App.exe --library-lock-status "G:\test"
Cli\PearlPhotos.App.exe --recovery-status "G:\test"
Cli\PearlPhotos.App.exe --library-health-report "G:\test"
```

## Library Needs Attention (Damaged Or Missing Catalog)

Pearl found the catalog (`Database/library.sqlite`) damaged, truncated or missing. Nothing has been changed. Use
**Try latest validated backup** in the app, or from the CLI:

```powershell
Cli\PearlPhotos.App.exe --recovery-status "G:\test"
Cli\PearlPhotos.App.exe --restore-latest-backup "G:\test" --confirm
```

The damaged catalog is preserved in `Database/Recovery/<date>/` together with `RECOVERY.json`. If no valid backup
exists, keep the library folder as it is and copy the whole `Database` folder somewhere safe before trying anything
else; do not delete it.

## "This Library Is Already Open In Another Pearl Photos Window"

Only one Pearl Photos process can open a library. Switch to the other window or close it. If no other window is open,
the process may still be exiting; wait a moment and try again.

## Library Busy Or Upgrading

Pearl Photos uses a local lock file during migrations and write operations. Close other Pearl Photos windows or CLI commands and try again. Do not manually delete lock files while another process may be running.

Before pending migrations, Pearl Photos creates a local pre-migration SQLite backup under:

```text
Database/Backups/
```

## iPhone Not Detected

- Reconnect the USB cable.
- Unlock the iPhone.
- Tap `Trust This Computer` if prompted.
- Confirm Windows can see the iPhone under This PC.
- Run:

```powershell
Cli\PearlPhotos.App.exe --detect-iphones "G:\test"
```

## iPhone Detected But Import Cannot Stream

Windows may expose the device entry without exposing readable media streams. Keep the phone unlocked, retry Trust This Computer, and run scan/import again. If streaming remains unavailable, export the files to a folder and use Folder Import.

Run direct WPD diagnostics before treating the result as an import bug:

```powershell
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-dump "G:\test" --max-depth 5 --limit 100 --timeout-seconds 15
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-scan "G:\test" --limit 50 --timeout-seconds 15
```

If WPD dump sees the device but shows zero DCIM/media objects, Windows is not exposing camera-roll media to Pearl. If WPD scan lists candidates but import fails, enumeration works and the failure is in WPD resource streaming. The old Shell namespace fallback may still report unavailable browseable media views, but the primary backend now uses WPD object ids and streams rather than Shell folder guesses.

## iPhone Scan Appears Hung

WPD COM calls can block inside Windows while a device is locked, disconnected, or slow to enumerate. Pearl runs WPD work on a background worker and the CLI/Desktop scan paths use a bounded timeout so the app can recover instead of freezing the UI.

The Desktop app does not run iPhone WPD scan/import COM work directly in the WPF process. It launches the packaged CLI helper in JSON mode, captures stdout/stderr, and kills the helper process on timeout. If the helper crashes, Desktop should stay open and show a warning that no files were copied.

Use the timeout flags when validating hardware:

```powershell
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --scan-iphone "G:\test" --verbose --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --scan-iphone-json "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --import-iphone "G:\test" --destination-folder "G:\PearlIPhoneImport" --limit 5 --timeout-seconds 30
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --import-iphone-json "G:\test" --destination-folder "G:\PearlIPhoneImport" --limit 5 --timeout-seconds 30
```

## iPhone Scan Count Looks Too Low

If Pearl reports a small fixed-looking count, such as about 221 candidates, while the iPhone Photos app or Windows Explorer appears to show many more files, first compare against the Windows Explorer-visible DCIM tree, not only the iPhone Photos app total.

Run:

```powershell
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-count-compare "G:\test" --timeout-seconds 180
```

The comparison prints PnP/WMI, direct WPD, Shell/Explorer namespace, PhotoImport availability, and the current normal scan count. Normal scan should report the backend, `Completed` or `Partial`, object/folder counts, and whether a traversal limit was used.

Important rules:

- Full validation scan should not pass `--limit`.
- A positive `--limit` is a sample/debug cap. It should be reported as `Partial`.
- If WPD or Shell times out, the output must say `TimedOut` or `Partial`; Pearl must not present a truncated count as complete.
- If Windows Explorer sees thousands of DCIM files but Pearl still reports a completed low count, treat it as a release blocker and export diagnostics.

If a timeout occurs, the output includes the last WPD stage, a redacted object hash, and the object count reached before timeout. Scan-only timeouts copy no files. Import timeouts must not create assets for interrupted items unless a staged file was fully verified and hashed before the timeout.

If Desktop still closes unexpectedly, check:

```text
Library/Logs/DesktopCrashes/
Library/Logs/IPhoneHelper/
```

When no library is open, crash logs are written under the local user app data Pearl Photos log folder.

## Possibly iCloud Originals Unavailable

If files appear on the phone but cannot be read, originals may not be local on the device. On iPhone, check Photos settings and use Download and Keep Originals before retrying. Pearl Photos does not download from iCloud.

## Thumbnails Failed Or Missing

The desktop app makes thumbnails in the background, the tiles on screen first. Nothing needs to be started by hand, and finished thumbnails are kept between sessions.

- A transient failure (file locked, drive briefly unavailable, timeout) is retried automatically after about 2 minutes, up to 3 times.
- A file that cannot be decoded shows a failed or unsupported placeholder. Use **Retry Preview** in the tile's menu after fixing the cause (for example after installing a codec).
- A photo in a library folder whose drive is disconnected keeps its existing thumbnail.

From the CLI you can drain thumbnails with the same service the desktop uses and inspect their state:

```powershell
Cli\PearlPhotos.App.exe --generate-thumbnails "G:\test"
Cli\PearlPhotos.App.exe --list-thumbnails "G:\test"
```

Unsupported or corrupt files may remain failed. Originals are preserved.

## HEIC Or HEIF Preview Is Unavailable

Pearl recognizes HEIC/HEIF as supported photo originals and preserves the file without conversion. Thumbnails are decoded by the bundled Magick.NET (libheif), and the viewer shows HEIC from its medium thumbnail. If a file cannot be decoded, the thumbnail is recorded as failed or `Unsupported` and the viewer shows a preserved-file fallback instead of crashing.

This does not mean the original was lost or changed. Keep the file and use Retry Preview later if needed.

## Video Thumbnails Show A Placeholder

Video thumbnails are made from a frame decoded by Windows Media Foundation. A video shows a placeholder when Windows has no codec for it: HEVC (most iPhone videos) needs the Windows "HEVC Video Extensions"; ProRes is usually not available; Windows N editions need the Media Feature Pack. After installing a codec, use Retry Preview. The file is not changed.

A Live Photo's movie never gets its own tile: the Live Photo is shown once, with the photo's thumbnail and a LIVE badge.

## Photo Details Missing Or Dates Look Wrong

After a folder is added, photo details are read in the background; the sidebar card shows "Reading photo details · N of M". Until then a photo is placed by its file date. When the pass finishes, items move to their capture date. `--live-photo-audit <library> --report file.md` (read-only) reports how many items still lack metadata and recent background warnings.

ExifTool is optional. If it is not installed, Pearl uses its built-in local EXIF reader for decodable images, including dimensions and common camera, exposure, capture-date, and GPS tags. Diagnostics records that optional ExifTool is not configured; metadata jobs no longer remain pending merely because ExifTool is absent.

For uncommon tags, some video metadata, or formats the built-in decoder cannot read, configure ExifTool through `PEARL_EXIFTOOL_PATH` or `PATH`, then use the compact Refresh control beside Metadata. A missing/offline original or an unreadable file is reported as a metadata failure without changing the original.

## Folder Picker Shows Folders Only

The Windows folder picker is expected to show folders, not individual photos. After choosing a folder, Pearl Photos scans it and shows one line of counts (photos, videos, RAW, other files that will be skipped) and a few sample pictures.

The main button appears once that preview belongs to the chosen folder and contains supported media; a folder that cannot be used (inside the library, missing, unreadable, without photos) is explained on the page instead. `Add to Library` indexes the folder in place and copies nothing. For `Copy into Pearl Library`, the final confirmation is the boundary that starts copying; cancelling it leaves Staging, Originals, and the asset catalog unchanged.

To type a path instead, use `Type a path` under Choose Folder on the Folder Import page.

## A Library Folder Shows As Unavailable

The folder's drive is disconnected, the path cannot be reached, or the folder is empty although Pearl knows files in it (an empty folder is treated as disconnected, never as "everything deleted"). Pearl keeps all its items, favorites and albums, keeps showing existing thumbnails, and checks again every 30 seconds. Reconnect the drive; a full re-check runs when it comes back. Nothing is deleted.

## Files Changed In A Library Folder Do Not Appear

Changes are picked up by a file watcher within a few seconds, and a full re-check runs at startup and every 15 minutes. To force one from the CLI:

```powershell
Cli\PearlPhotos.App.exe --rescan-library-folder "G:\test" <folder-id-or-path>
```

(`--list-library-folders "G:\test"` shows the folder ids.)

## Source Files Seem Missing After A Copy Import

`Add to Library` never copies or moves files. `Copy into Pearl Library` copies:

1. source file stays in the selected source folder
2. bytes copy into `Staging/`
3. the staged copy is verified and hashed
4. only the staged copy moves into `Originals/`

The app refuses to import from a folder inside the active Pearl Photos library, and staging cleanup is guarded so it cannot delete outside `Staging/`.

To locate the imported library copy for a source filename without changing files:

```powershell
Cli\PearlPhotos.App.exe --locate-imported-source-files "G:\test" "IMG_0001"
```

If you suspect source mutation, stop importing from that source folder, compare the source folder against backup/Explorer history, then export diagnostics. The helper above is read-only and does not copy, move, delete, or overwrite files.

## Video Playback Unsupported

The viewer plays videos and Live Photo movies through Windows' own media stack. Install the appropriate Windows codec (for example HEVC Video Extensions) or use an external player from File Explorer. Pearl Photos does not bundle FFmpeg or a custom video engine.

## Create A Catalog Backup

```powershell
Cli\PearlPhotos.App.exe --backup-database "G:\test"
Cli\PearlPhotos.App.exe --backup-status "G:\test"
```

The backup covers Pearl's catalog, albums and metadata; original photos and library folders are not copied. Restore
the newest validated backup with **Try latest validated backup** or `--restore-latest-backup <library> --confirm`
(the current catalog is preserved in `Database/Recovery/`). Choosing an older backup is not available in the app yet.

## Not Enough Disk Space

Imports, backups and restores stop with "Not enough disk space." and never report success: a file that could not be
copied is not added, a backup that could not be written is not listed, a restore leaves the catalog as it was. Free
space and try again.

## Library Folder Moved Or Drive Letter Changed

The folder shows as unavailable; its items stay in the catalog. Put it back at the old path, or relink it:

```powershell
Cli\PearlPhotos.App.exe --list-library-folders "G:\test"
Cli\PearlPhotos.App.exe --relink-library-folder "G:\test" <folder-id> "E:\Photos"
Cli\PearlPhotos.App.exe --relink-library-folder "G:\test" <folder-id> "E:\Photos" --confirm
```

Pearl compares file names, sizes and (where known) SHA-256 first; an empty or different folder is refused, a partial
match needs `--confirm-low-confidence`.

## Export Diagnostics

```powershell
Cli\PearlPhotos.App.exe --export-diagnostics "G:\test"
```

Diagnostics are local and exclude originals and thumbnails by default.

## iPhone Scan And Selection State

Starting a fresh scan immediately clears the prior actionable session. If the new attempt fails, times out, is cancelled, crashes, or returns invalid output, the old candidate list cannot be imported as if it were current. Run a new scan rather than trying to reuse stale actionable state.

`Completed` means the backend exhausted enumeration. A partial result shows its termination reason and requires explicit acknowledgement before selected import. Failed, timed-out, cancelled, access-denied, disconnected, and enumeration-error results are not importable. After a successful scan, candidates begin unselected and `Import N items…` also requires an explicit writable destination.

During a Desktop scan, Pearl shows an indeterminate progress bar, elapsed time, and read-only/no-copy text. Scan is disabled and Cancel is enabled until the helper completes.

If two fresh `Completed / Exhausted` scans return materially different object/folder/candidate totals, do not assume the larger or smaller value is authoritative. Record both session IDs and totals, compare against one unchanged Explorer-visible DCIM snapshot, and keep RC validation blocked until the path difference is explained.
