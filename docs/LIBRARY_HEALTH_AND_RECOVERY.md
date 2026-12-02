# Library Health and Recovery

The rule behind everything here: **no recovery or repair path changes, moves, renames or deletes a user original
without an explicit user action.** Pearl's catalog, cache, staging and job queue can be repaired or rebuilt; the
photos and videos are the source of truth and are left alone.

## 1. Data ownership

| Class | What | Who may change it automatically |
|---|---|---|
| A. User originals | Files in indexed library folders (anywhere on disk); managed copies in `Library/Originals` (folder and iPhone imports) | Nobody. Only explicit user actions (import, permanent delete of a managed copy from Trash) |
| B. Catalog | `Database/library.sqlite` (assets, albums, favorites, metadata, Live Photo pairs, Trash, folders, import history) | Migrations (backed up first) and restore-from-backup (damaged file preserved first) |
| C. Regenerable data | `Cache/Thumbnails`, `thumbnail_status`, metadata jobs, Live Photo link requests | Health repair and startup recovery |
| D. Temporary data | `Staging/<session>/<item><ext>`, `Database/Backups/.pearl-backup-*.tmp`, `*.restoring`, session marker | Startup recovery and health repair, only when the file is recognisably Pearl's and no longer needed |

## 2. Recovery map (audit)

| Subsystem | Source of truth | Derived | Failure modes | Recovery now |
|---|---|---|---|---|
| Catalog database | `library.sqlite` | manifest `library.json` | crash mid-write (WAL protects), corruption, truncation, missing file, disk full, read-only | Startup header check; quick_check after an abnormal shutdown; "Library needs attention" state; restore of the newest *validated* backup with the damaged file preserved in `Database/Recovery/<stamp>`; a missing catalog is never replaced by an empty one when backups/originals/thumbnails exist |
| Migrations | `schema_migrations` | schema | exception in a migration, backup failure, locked DB | One transaction per migration including its version row; validated pre-migration backup first (no backup → no migration); reached version verified; failed DB kept as is |
| Catalog backups | `Database/Backups/*.sqlite` | – | interrupted copy, invalid file, disk full | temp → validate → rename; an invalid backup is never listed as usable and never deleted; bounded rotation per kind (manual 10, automatic 4, pre-migration 5, pre-recovery 5; newest always kept) |
| Managed import | staged file + import item | asset, hash, thumbnail state, metadata job | crash between copy, move and catalog write; disk full | plan stored on the item → move (never over a file) → single commit transaction; commit failure moves the file back; otherwise startup recovery completes the commit only if the destination file has the planned size and SHA-256; a different file there is a reported conflict and is left untouched |
| Staging | import item states | – | leftovers after a crash, unknown files | classified active / interrupted / safe to clean / unknown; only safe-to-clean regular files at `Staging/<session>/<item><ext>` are removed; links and unknown content are never followed or removed |
| Indexed library folders | the folder on disk | catalog rows | drive disconnected, folder moved, empty folder in its place | unavailable → items kept (albums, favorites, metadata); empty folder where the catalog knows files → unavailable, nothing marked missing; return → present again; relink only after validation |
| Thumbnails | originals | `Cache/Thumbnails`, `thumbnail_status` | missing/corrupt cache file, dead "Running" row, orphan files | requeue and regenerate; orphans removed only inside `Cache/Thumbnails` (*.jpg, not through links) |
| Jobs | `jobs` | – | "Running" forever after a crash | after a crash every Running job returns to Pending; otherwise only those not updated for 10 minutes; attempts kept (bounded); legacy thumbnail jobs retired, never requeued |
| Metadata | originals | `asset_metadata` | unreadable file | job fails after bounded attempts; health repair queues only assets that have no job at all, 500 per run |
| Live Photos | still + motion originals | `live_photos` | a component file missing | reported; never repaired, never faked, no video conversion |
| Trash | `trash_items` + asset flags | – | crash during permanent delete, orphan rows | permanent delete is repeatable; health repair removes only Trash rows that point at no asset (catalog only) |
| Multi-instance | `Database/session.lock` | `session.json` | two windows writing | the second process is refused ("already open in another Pearl Photos window"); the CLI still uses the per-operation write lock |

## 3. Crash detection

`Database/session.json` records `Open` when a session starts and `Closed` on a normal exit. A marker still saying
`Open` at the next start means the previous session ended abnormally (crash, killed process, power loss). That alone
is **not** treated as damage: Pearl adds SQLite `quick_check`, completes or closes interrupted imports, returns
Running thumbnails and jobs to the queue and classifies Staging. A normal Windows shutdown that closes the app goes
through the normal exit and records `Closed`.

## 4. Database checks

| Check | When | Cost |
|---|---|---|
| Header, page size, file size vs page count, required tables, schema version | every open | milliseconds |
| `PRAGMA quick_check` | after an abnormal shutdown; `--recovery-status` | ~80 ms on a 50k synthetic catalog |
| `PRAGMA integrity_check` + `foreign_key_check` | Deep health check only | ~1 s on a 50k synthetic catalog |

## 5. Catalog backups

"Backs up Pearl's catalog, albums and metadata. Your original photos are not copied by this backup."
Kinds (file prefix, kept): Manual (`library_`, 10; Back up catalog now), Automatic (`automatic_`, 4; weekly, when
Pearl closes), Before update (`pre_migration_`, 5), Before recovery (`pre_recovery_`, 5), Before cleanup
(`pre_cleanup_`, 5; before records of missing files are removed), Before restore (`pre_restore_`, 5; the catalog as
it was before the person restored another backup). File names carry UTC; Settings shows local time. Each kind is rotated on its
own, so automatic backups never push out manual ones. A backup is written to a temporary file, validated (opens
read-only, `integrity_check`, core tables, schema version) and only then renamed into place.

**Automatic backup (T28).** `AutomaticCatalogBackup` (Storage): when Pearl closes and Settings → Backups → "Automatic
backup: weekly, when Pearl closes" is on (the default, `automatic_catalog_backup` in the settings file), and the newest
manual or automatic backup is missing or at least 7 days old, a backup of kind Automatic is made through
`LibraryBackupService` (the same path as Back up catalog now, under the library write lock). Closing hides the window
at once; the process stops background work, makes the copy (a catalog of tens of MB takes well under a second) and
exits; it never waits longer than 2 minutes. A failure never blocks closing: it is written as
`CatalogAutomaticBackupFailed`, and the Catalog backups check shows it ("The automatic backup when Pearl last closed did
not finish.", status Attention, `HealthFacts.AutomaticFailed`) until a later backup succeeds. Measured on the developer
build with a new temporary library: window gone after 32 ms, process exited after 97 ms with the backup written.

## 6. Recovery of a damaged catalog

1. The damaged `library.sqlite` and its `-wal`/`-shm`/`-journal` are **copied** to `Database/Recovery/<stamp>/` and
   the copies are verified.
2. The newest valid backup is copied to `library.sqlite.restoring` and validated again.
3. The old companions are removed (their copies are preserved), then the validated copy is renamed over the catalog.
4. `RECOVERY.json` records the reason, the backup and the preserved file.

A failure at any step before the rename leaves the catalog exactly as it was. Nothing outside `Database/` is touched.
Without a valid backup the library stays in "Library needs attention"; nothing is created over it.

Desktop: "Library needs attention" with **Try latest validated backup**, **Open recovery folder**, **Choose another
library**, **View details**. After success: "Recovered from: <date>" and "Original damaged catalog preserved at:
<path>". CLI: `--recovery-status`, `--restore-latest-backup <lib> --confirm`.

## 7. Library Health

**One check.** `LibraryHealthReportService` (Import) is the only Library Health check, quick or deep. The older
check of Preferences (`LibraryHealthService.CheckHealthAsync`, its Errors/Warnings counters) is gone, and so is the
"Check Library Health" button of Settings (T26), which links to Library Health instead; `--library-health` runs the same
quick check. The lifetime Errors/Warnings tiles of
the old Diagnostics page counted log events, not problems; they are gone (T27), and the event log is under For support.

**One place it runs from.** In the app every check goes through the open library's `LibraryHealthMonitor`:

- at most one check at a time (a second request joins the running one; a deep request during a quick one runs
  after it), on its own thread below normal priority, cancelled when the library closes;
- a quick check runs by itself when there is no result yet or the latest is older than 24 hours: in the background
  after the library has opened (after the catalog and the first page of thumbnails, not while the user is
  scrolling: it waits for the grid's visible thumbnails and one second without scrolling, at most 30 s), and when the
  Library Health page opens;
- it never repairs anything. "Fix safe issues" (formerly "Repair safe issues") always shows the plan and asks first.

**The result is kept.** After each check the monitor stores the report in the catalog (`health_checks`, schema v15,
under the write lock; never into a catalog the check found unusable). When the library opens the stored result is
shown at once ("Checked today 14:02" instead of "Never") and decides whether a new check is due. The CLI
(`--library-health-report`, `--library-health`) only reads: it stores nothing, so it stays safe on a real library.

**One status model** (`LibraryHealthSnapshot`, built by `LibraryHealthStatusBuilder`, published by the monitor's
`Changed` event and exposed as `LibraryShellViewModel.LibraryHealth` for the Library Health page, T27):

| Field | What it holds |
| --- | --- |
| `State` | `NotChecked`, `Checking`, `Healthy`, `NeedsAttention`, `Problem` (Problem: the catalog or the drive cannot be used normally) |
| `LastCheckedAtUtc`, `LastDepth`, `LastCheckedText(now)` | When and how deep; "Checked today 14:02", "Checked yesterday 09:15", "Checked 3 Oct 18:40", "Never checked" |
| `Headline` | One sentence for the status hero: "Everything looks good.", "2 things can be fixed safely.", the one area's own sentence when one area needs a look ("49 of 50 checked files are missing.", T46) or "2 areas need a look: Library folders, Catalog backups.", "Checking your library…" |
| `SafeFixes`, `CanFixSafely` | What "Fix safe issues" would do (the existing safe repair plan); it runs only after confirmation |
| `Areas` | Six rows in this order, each with a `State` (`NotChecked`, `Healthy`, `Working`, `NeedsAttention`, `Problem`), one plain `Sentence` and the `Details`: **Catalog database**, **Library folders** ("All 3 folders found." / "1 of 3 folders can't be reached: Drive E. …"), **Unfinished imports** (formerly Staging), **Thumbnails** (missing ones "will be made again", never "damaged"), **Catalog backups** ("Last backup 2 days ago (4 kept)." / "No catalog backup yet. …"), **Background work** |
| `OtherChecks` | The remaining checks (Photos copied into Pearl, Live Photos, Trash, Disk space) for "All checks". A check's line names the problem, not the volume (T46): "49 of 50 checked files are missing." (the details explain, and say how many files there are) |
| `Background` | Live counts: thumbnails ready / waiting / failed, photo details read of total, failed jobs. Read when the library opens and again (at most every 2 s, only published when they changed) as thumbnails and photo details move. Work in progress is `Working`, not a problem |
| `Report`, `LastError` | The underlying report; why the last check could not finish |

The report carries the facts behind each sentence (`HealthCategoryResult.Counts`, `Names`, `LatestAtUtc`), so a
stored result is worded at display time ("2 days ago" stays true). The database area also reports missing library
folders or a missing or invalid `pearl-library.json` (what the old check used to report).

Quick (default): catalog queries, samples of 200 thumbnails and 50 managed originals, folder reachability. Deep
(`--deep`): integrity and foreign keys, every thumbnail (JPEG header), orphan cache files, every managed original;
SHA-256 of managed originals only with `--hash-originals`.

**Fix safe issues** shows the plan first and runs only: requeue thumbnails, remove orphan thumbnail files inside
`Cache/Thumbnails`, requeue stale jobs (and retire legacy thumbnail jobs), queue missing metadata (bounded), remove
Pearl staging leftovers, remove abandoned backup temp files, remove empty Trash rows, re-check library folders.
Never: deleting or changing an original, deleting a catalog asset because its file is missing, merging assets,
deleting a Live Photo component, overwriting user metadata.

**Missing items (T21).** `MissingItemsService` (Storage). A record counts as missing only when its file is not on disk
when the list is made (checked again, never taken from an old mark) and the place it lives in can be read: Pearl
Originals (every record is checked), or an active library folder that is reachable and not empty (records the folder
check marked `Missing`). A folder or drive that can't be reached, or an empty folder in its place (an unmounted
share), is Unavailable and its records are never offered. Library Health marks the Library folders, Photos copied into
Pearl and Trash rows (`LibraryHealthArea.OffersMissingReview`, `LibraryHealthSnapshot.HasMissingItems`) with
"Review missing items…"; it is never in Fix safe issues. Removing: the chosen records still missing now (a file that
came back is kept) go after a catalog backup of kind Before cleanup (no backup, nothing removed), in one transaction
under the write lock: the asset row, its album places, photo details, hashes, thumbnail rows and Pearl's cached
thumbnail files, Trash row and jobs; import history and the event log keep their rows without the link. A Live Photo
loses only the missing half (the pair becomes still-only or motion-only). No file of the person is opened, changed or
deleted. The event log gets `MissingItemsRemoved`. CLI: `--list-missing <lib>` (read only), `--remove-missing <lib> --yes`
(the same service, with the backup).

**Restoring a chosen backup (T50).** `CatalogRecoveryService.RestoreChosenAsync`: only one of the library's own
backups, validated first; the current catalog is saved first as a validated Before restore backup (if that fails,
nothing changes); then the same restore as recovery (temporary copy, validation, switch; the switch waits a few
seconds if Windows still has the file open). The desktop closes the library (session and background work) first and
opens it again afterwards. CLI: `--list-backups <lib>` (read only), `--restore-backup <lib> <file> --yes` (refused while
Pearl has the library open). A catalog Pearl can't open shows "Pearl can't open this library's catalog" with one main
action, Restore latest backup.

## 8. Library folder relink

`--relink-library-folder <lib> <folder-id> <new-path>` compares a spread sample of up to 200 catalogued files by
relative path and size, and up to 5 by SHA-256 where a hash is known. High (≥ 90 % match, hashes equal) → allowed;
Low (≥ 50 %) → needs `--confirm-low-confidence`; otherwise refused. Empty folders, folders inside the library and
folders overlapping another root are refused. Only the folder record changes; asset ids stay, nothing is re-imported.

## 9. Manifest

`--export-manifest` / `--export-catalog-manifest`: manifest version, app and schema version, library id, creation
and export time, counts, library folders (state, counts, salted path fingerprint), SHA-256 of a consistent catalog
snapshot, catalog backups. Folder paths only with `--include-paths`. No file names, GPS, device ids or content.

## 10. Disk full and access denied

Disk full shows "Not enough disk space." and never reports success: a backup is not created, a staged copy is
removed and the item fails with `DISK_FULL`, a failed catalog write moves the file back, a restore leaves the catalog
untouched. Read-only indexed folders work (Pearl only reads them). A read-only catalog or cache location is reported
as "Pearl Photos is not allowed to write to this folder.", not as damage.

## 11. QA and performance

`scripts/qa-library-health.ps1` runs the scenarios on a temporary fixture library (the corruption step damages a
copy). On a real library use only `--recovery-status` and `--library-health-report` (read-only).
Synthetic catalogs (no media files; not a real-library validation), Linux container:

| Assets | Startup check | quick_check after crash | Startup recovery | Quick health | Full health |
|---|---|---|---|---|---|
| 1 000 | 9 ms | 6 ms | 33 ms | 53 ms | 40 ms |
| 10 000 | 10 ms | 22 ms | 33 ms | 79 ms | 204 ms |
| 50 000 | 7 ms | 76 ms | 39 ms | 178 ms | 1 118 ms |

Windows, developer PC (`--health-benchmark` on synthetic catalogs, three runs each, 2026-10-20, T29):

| Assets | Quick health | Background counts | Status model | Full health |
|---|---|---|---|---|
| 10 000 | 70–117 ms | 16–22 ms | 4–5 ms | 263–421 ms |
| 50 000 | 120–134 ms | 44–51 ms | 4–6 ms | 1 630–1 757 ms |

The quick check stays inside the 50–180 ms budget; it runs on a below-normal thread and only when due. The wheel
benchmark (`qa-wheel.ps1`, 2 400 full-size photos) with the automatic check was within the run-to-run spread of
`main`, without frames over 33 ms; with quick checks back to back for the whole run (`PEARL_WHEEL_BENCHMARK_HEALTH=loop`,
1 070 checks) there were still none. `-Perf` writes `HEALTH_BENCHMARK.md` with the same numbers for 1k / 10k / 50k.
