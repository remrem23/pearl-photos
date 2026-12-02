# iPhone USB Manual Testing

## H48 Scan Provenance

For large-device validation, use `scripts/compare-iphone-scan-paths.ps1` with both explicit real-device acknowledgements. Compare enumerated, persisted, DB, hydrated, and visible counts; compact helper stdout may intentionally contain zero candidate records. `Completed / Exhausted` means the currently exposed WPD graph was exhausted, not that iCloud or the iPhone Photos app exposed every original to Windows.

Use `--iphone-scan-session-diff <library> <sessionA> <sessionB>` for privacy-safe comparisons. Never commit raw object IDs, filenames, serials, or UDIDs.

This checklist validates the local read-only iPhone USB path. It is optional and requires real hardware; automated tests and smoke must continue to pass without an iPhone.

## Scope

The current implementation can detect an iPhone, enumerate media through direct Windows Portable Devices (WPD) object traversal where Windows exposes it, and execute an MVP import for planned New/Unknown items when WPD exposes a readable stream. Import requires an explicit destination folder, copies to `Staging/`, verifies the staged file, computes SHA-256, applies the user duplicate policy, moves accepted files to the chosen registered folder, writes asset/hash/sidecar rows, and queues thumbnail/metadata/Live Photo pairing jobs. Live Photos are paired after import into one logical item and can be played in the viewer. It does not implement resumable scans or transfers, a Companion app, libimobiledevice, or cloud behavior.

## Checklist

1. Connect the iPhone by USB.
2. Unlock the iPhone.
3. Tap `Trust This Computer` if iOS asks.
4. Confirm Windows can see the device under This PC if possible.
5. Run:

```powershell
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --detect-iphones "G:\test"
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-count-compare "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-photoimport-count "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-shell-dcim-count "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-dump "G:\test" --max-depth 5 --limit 100 --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-scan "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-scan-json "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --scan-iphone "G:\test" --verbose --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --scan-iphone-json "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --import-iphone "G:\test" --destination-folder "G:\PearlIPhoneImport" --limit 5 --timeout-seconds 30
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --import-iphone-json "G:\test" --destination-folder "G:\PearlIPhoneImport" --limit 5 --timeout-seconds 30
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --import-iphone "G:\test" --destination-folder "G:\PearlIPhoneImport" --limit 5 --allow-duplicates --timeout-seconds 30
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --pair-live-photos "G:\test"
.\artifacts\PearlPhotos-dev-win-x64\Cli\PearlPhotos.App.exe --list-live-photos "G:\test" 20
```

For the portable RC package, use the same commands from:

```powershell
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --detect-iphones "G:\test"
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-count-compare "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-photoimport-count "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-shell-dcim-count "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-dump "G:\test" --max-depth 5 --limit 100 --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-scan "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-wpd-scan-json "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --scan-iphone "G:\test" --verbose --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --scan-iphone-json "G:\test" --timeout-seconds 180
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-scan-items "G:\test" <scan-session-id> --limit 20
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-select-items "G:\test" <scan-session-id> --items <item-id-1,item-id-2>
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --iphone-selected-count "G:\test" <scan-session-id>
.\artifacts\PearlPhotos-mvp-rc-win-x64\Cli\PearlPhotos.App.exe --import-iphone "G:\test" --destination-folder "G:\PearlIPhoneImport" --session <scan-session-id> --limit 5 --timeout-seconds 30
```

6. Open Desktop:

```powershell
.\artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe --library "G:\test"
```

7. In the iPhone Import page (T32b), walk the steps; each shows one main button:
   1. With the iPhone unplugged: the showcase shows a grey phone, "No iPhone connected" and a grey `Not connected`
      chip; under it three step cards and `Check for iPhone`. The safety line (only read · every copy checked · stays
      on this PC) is shown once, in the showcase.
   2. Plug it in while it is locked, `Check for iPhone`: the phone turns colour, the name appears with an amber
      `Locked` (or Not trusted) chip, and the card says "Unlock your iPhone and tap Trust" with `Check again`.
   3. Unlock and trust it, `Check again`: a green `Ready` chip, "Ready to look at your iPhone" and `Scan iPhone`. If
      you imported from this iPhone before, check "Last import from this iPhone: <date> · N items" (with another
      iPhone it says "Last iPhone import: …").
   4. `Scan iPhone`: "Looking at your iPhone… m:ss" with a moving bar and `Stop` in the bar. Try `Stop` once: the page
      returns to Ready with "Scan stopped. Nothing was copied." Then scan to the end.
   5. After the scan: nothing is ticked; the bar says `Select items to import`. The showcase line reads
      `Scan finished today HH:mm · what Windows showed over USB`; hover ⓘ and check the tooltip (Windows over USB;
      iCloud-only photos may be missing). Compare `Found` with the Photos app and note the difference, if any, in the
      H47/H48 tables below.
   6. Click the numbers (`Found`, `New`, `Already in library`, `Videos`, `Can't import`): the chosen one is outlined and
      the grid's "Showing … · N" follows; `Selected · size` is not clickable. Try `All new` / `All` / `None`. Find a Live Photo:
      both its photo and its `.MOV` show `LIVE`; ticking one ticks both. Turn `Include videos` off and use `All new`:
      plain videos are left out, Live Photo motion is not. Hover a `Can't import` tile: it can't be ticked and says why.
   7. Without a folder the bar says `Choose where to save`; choose one with `Choose a folder…`. If the scan was
      incomplete (`Scan stopped early`), the amber line's `I understand` must be confirmed first (`Confirm the
      incomplete scan`).
   8. `Import N items…`: check the confirmation (count and size, Save to, library folder, duplicates, the
      incomplete-scan note when there is one, "Your iPhone is only read, never changed."). Cancel once: nothing is
      copied. Then confirm.
   9. While importing: the chip says `Importing`, "Copying X of N", the bar moving, recent photos appearing (upright),
      the grid dimmed. Press
      `Stop` part way: the item being copied finishes, then the result says `Stopped · K items imported`, with where
      to and how many were not imported (they are still on the iPhone) on the line under it.
   10. `Import more`: the same scan, nothing ticked, the imported items under `In library` and not tickable. Import the
       rest. On the result: the chip says `Import finished`, the title "N items imported" (no path), the line "Saved
       to … · from … · your iPhone wasn't changed", the figures, the warning line when something failed, `Details`
       (each item's reason, "What you can do"), the pictures, and `Show imported photos` (All Photos filtered to this
       import).
8. Confirm WPD provenance and helper diagnostics remain available only behind `Having trouble?` (the start and a failed
   scan); they should not dominate the normal workflow.
9. Verify there is no `Delete after import` option and that the promises (only read, every copy checked, stays on this
   PC) are said once, in the showcase's line.

## Expected Results

- If Windows exposes media, the CLI and Desktop show candidate counts and a preview list.
- If Windows blocks access, the app shows unlock/trust or backend-unavailable guidance.
- If no media is exposed, the app reports that no media was found or Windows did not expose DCIM media.
- `--iphone-wpd-dump` shows WPD device/object/DCIM/media counts and sample media with raw object ids redacted.
- `--iphone-wpd-scan` bypasses the Shell fallback and confirms whether direct WPD object traversal can plan media candidates.
- Full iPhone scan commands should be run without `--limit` for completeness checks. A positive `--limit` is a sample/debug cap and should report `Partial`, not `Completed`.
- WPD diagnostic, scan, and import commands accept `--timeout-seconds N`; timeout output includes the last redacted WPD stage/object hash and returns control without copying scan-only files.
- `--iphone-count-compare` prints PnP/WMI, direct WPD, Shell/Explorer namespace, PhotoImport availability, and normal scan counts. Use it whenever Pearl counts disagree with Windows Explorer-visible DCIM files.
- Desktop iPhone scan/import is process-isolated. The Desktop app launches the packaged CLI helper JSON commands and kills that helper if it hangs; a helper crash/timeout must not close the Desktop process.
- Helper JSON modes write JSON to stdout only. Human diagnostics go to stderr or local helper logs.
- `Originals/`, `Staging/`, and `Sidecars/` are unchanged by the scan.
- The output includes: `No files were copied. Exact duplicates are checked during import after staged SHA-256.`
- During import, accepted files appear in the chosen destination folder, sidecars appear under `Sidecars/`, Asset/AssetHash records are created, and thumbnail/metadata jobs are queued.
- The chosen destination is listed by `--list-library-folders`. Removing it with `--remove-library-folder <library> <folder> --confirm` should hide those assets from normal catalog views but must not delete files from the destination folder.
- Re-running import with skip exact duplicates on should skip SHA-256 duplicates. Re-running with `--allow-duplicates` should create separate duplicate assets.
- If the imported set contains Live Photos, the desktop pairs them automatically (CLI: `--pair-live-photos`) when both files carry the same Apple content identifier, or under the strict same-folder / same-name / same-moment fallback.
- The Desktop Library should show one tile with a `LIVE` badge for each complete pair; the movie has no separate tile. The Info Panel shows "Live Photo · motion N s".
- The MOV motion file should remain in the chosen destination folder and in the database. It should not be deleted or rewritten.
- Source iPhone media must remain unchanged.

## WPD Diagnosis Matrix

| Result | Meaning | Next action |
| --- | --- | --- |
| `--detect-iphones` shows no device | Windows did not expose an iPhone device to Pearl. | Reconnect USB, unlock, tap Trust, and check Windows Device Manager / This PC. |
| `--detect-iphones` shows device but `--iphone-wpd-dump` device count is 0 | PnP can see Apple hardware, but WPD did not expose a portable media device. | Unlock/trust again, reconnect, update Apple/Windows device support if needed. |
| WPD dump shows objects but `DCIM objects: 0` | Some iPhones expose virtual WPD paths that do not include a literal `DCIM` segment. | Use media candidate count, folder count, and extension counts before treating this as a failure. |
| WPD dump shows DCIM but `Media objects: 0` | Folders are visible, but file-like media entries were not readable or were outside current supported extensions. | Run `--iphone-wpd-scan`, check unsupported counts, and export diagnostics. |
| WPD scan shows candidates but import fails with stream/backend error | Enumeration works, but WPD resource streaming failed. | Keep the phone unlocked, retry, then use Folder Import as fallback if needed. |
| WPD scan/import works | The real backend path is validated on that hardware. | Repeat skip-on and `--allow-duplicates` checks with a small disposable set. |
| Possible iCloud/unavailable warning | Pearl could not prove the original is locally readable. | On iPhone, enable Download and Keep Originals, wait for download, and retry. |
| Device disconnected/interrupted | Transfer did not finish and no failed item should reach `Originals/`. | Reconnect and retry; verify no partial files remained in `Originals/`. |

## Troubleshooting

- Device not detected: reconnect USB, unlock the iPhone, and confirm Windows can see it under This PC / Apple iPhone.
- Device locked: unlock the iPhone and keep it unlocked during scan/import.
- Trust prompt not shown: unplug/reconnect USB, unlock the iPhone, and check whether iOS asks to Trust This Computer.
- Device disconnected mid-import: reconnect the cable and retry. Failed/interrupted items must not appear in the chosen destination folder.
- Windows shows iPhone but media is unavailable: run `--iphone-wpd-dump` and `--iphone-wpd-scan`; retry after unlock/trust; if the original may only be in iCloud, enable Download and Keep Originals on the iPhone before retrying.
- Backend cannot open a stream: record diagnostics and use Folder Import as a fallback for exported files.
- Desktop closes or crashes after Scan: this is a P0 regression. Re-run `--scan-iphone-json`, export diagnostics, and check `Logs/DesktopCrashes` plus `Logs/IPhoneHelper`. The fixed Desktop path should show a helper crash/timeout warning instead of closing.
- Duplicate policy validation: default import should skip staged SHA-256 duplicates; `--allow-duplicates` should preserve duplicate copies as separate local assets.
- Diagnostics: run `--export-diagnostics "G:\test"` after failures. Reports are local and should not include raw serials/UDIDs.

## Live Photo Checks

Use a small test set that contains known Live Photos.

1. Import the set through iPhone import with an explicit destination folder, or export the files to a folder and use Folder Import.
2. Open the library in the desktop app (pairing runs automatically), or run `--pair-live-photos` from the CLI. ExifTool is not needed.
3. Run `--list-live-photos "G:\test" 20`.
4. Verify complete pairs are shown only when evidence is strong.
5. Verify uncertain still/MOV resources remain separate and visible.
6. Verify the Desktop grid shows one still tile with a `LIVE` badge for complete pairs and no separate movie tile.
7. Verify the Info Panel shows the Live Photo type and motion duration.
8. Open a Live Photo, press play, and verify the motion plays upright (HEVC movies need the Windows HEVC extension).

## Thumbnails and Live Photo Tiles (T34)

Pearl reads the iPhone's own thumbnails (WPD's thumbnail resource) for the tiles on screen, through the isolated helper,
into `%TEMP%\PearlPhotos\IPhoneThumbnails\session-…` (removed with the next scan and when Pearl closes). Check on a
real iPhone, unlocked and trusted:

1. Scan, then wait a second on the grid: the tiles on screen fill with pictures; scroll down and the new tiles fill in.
   Placeholders that stay are items the iPhone keeps no thumbnail for (videos often) or that couldn't be read.
2. Portrait photos and photos taken with the iPhone turned are upright, not on their side (and not turned twice).
3. HEIC photos have pictures too (the iPhone gives JPEG thumbnails of them).
4. A Live Photo is one tile with `LIVE`; ticking it, the confirmation counts one item and names two files
   ("Items: 1 item (2 files, …)"); after the import the library shows one Live Photo.
5. The numbers (Found, New, Videos, Selected) count a Live Photo once and not as a video.
6. Start an import: no thumbnail is read while it copies (tiles that come on screen keep their placeholders until the
   import ends); the copy is not slower than without thumbnails.
7. Scan and immediately go to another page: no helper keeps running (Task Manager shows no `PearlPhotos.App.exe` after a
   few seconds).
8. Close Pearl: `%TEMP%\PearlPhotos\IPhoneThumbnails` holds no `session-…` folder.
9. Stop a scan: the status line says `Last scan stopped · nothing was copied`, with no second note under the button.

Record what you saw (thumbnail sizes, whether any were on their side, how long the first screen took) in the run notes.

## Notes

Do not test with the only copy of a personal archive. If the Windows backend can enumerate but cannot open a readable stream, record the diagnostic as a backend limitation rather than a crash.

## Isolated Helper Validation

Use this wrapper for real hardware checks after packaging:

```powershell
.\scripts\test-iphone-wpd-real.ps1 -LibraryPath "G:\test" -TimeoutSeconds 180
```

Pass `-RunImportLimit` only when you intentionally want to copy up to three iPhone items through the import pipeline. Use `-DestinationFolder <path>` to choose the import destination; otherwise the helper creates a `ManualIPhoneImport` folder under the test library path.

## H46 Real-device Gate

Normal test, smoke, publish, package, and release checks must not query connected hardware. The wrapper above now requires `-AllowRealDevice` before it performs detection or WPD work.

For the later original-large-iPhone validation, verify that a fresh scan creates a new session, starts with zero selected items, reports backend/status/termination reason, and never reactivates an older session after failure. Select a small known subset, confirm the exact destination and duplicate policy, import only that subset, and verify the iPhone source is unchanged. The historical 15,405-candidate run is not a substitute for this repeat.

## H47 Large-device Result

H47 performed the gated validation on the original large iPhone. A controlled three-item selection was confirmed to an empty `G:` destination: two files imported, one exact duplicate was skipped, zero failed, no new file reached the internal Originals folder, and the post-import read-only scan returned the same 12,884-candidate Desktop snapshot.

The Desktop now shows an indeterminate progress bar, elapsed scan time, read-only text, and an enabled Cancel action while WPD enumeration is active.

Historical H47 RC decision: RC was blocked because one CLI fresh scan returned 16,701 candidates while repeated Desktop fresh scans returned 12,884, despite each reporting `Completed / Exhausted`. H48 superseded this application-path divergence; see the current interpretation below and `docs/IPHONE_SCAN_DIVERGENCE_H48.md`.

## H48/H49 Current Interpretation

The H47 blocked statement above is historical. H48 repeated equivalent CLI, Desktop-equivalent helper, and actual Desktop scans; all paths converged at 12,884 persisted/displayed candidates for that WPD snapshot. The application-layer divergence is resolved.

This is not a guarantee that WPD equals Apple Photos or iCloud. `Completed / Exhausted` means only that Pearl exhausted the graph exposed by Windows for that invocation. Keep the iPhone unlocked, trusted, awake, and connected, and make required originals local on the device when completeness matters. H49 performs no new iPhone scan or import.
