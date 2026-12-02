# Testing Strategy

## Before Merging (local quality gate)

The repository is local only: there is no hosted CI. The merge gate is one command, run from the repository root on
the commit you are about to merge:

```powershell
.\scripts\run-local-verification.ps1
```

**Green** means all of the following:

- the script ends with `VERDICT: PASS` and exit code 0;
- `artifacts/local-verification/<time>/SUMMARY.md` of that run says `PASS`, names the commit you merge and reports
  the working tree as `clean` (commit first, then run the gate: with a dirty tree the verdict covers the files on
  disk, not the commit).

Any `FAIL` or `skipped` required step means "do not merge". Informational steps never change the verdict, but a
`WORSE` mark in the performance comparison needs an explanation in the change's report.

### Which check when (T154)

- **While working on a task:** only your own tests and the ones your change touches,
  `dotnet test tests/PearlPhotos.Tests/PearlPhotos.Tests.csproj --filter "FullyQualifiedName~YourTests"`.
- **Before the report:** `run-local-verification.ps1 -Quick`, at most about 2 minutes. It leaves out the tests marked
  `[Trait("Category", "Slow")]` and the smoke.
- **Full:** `run-local-verification.ps1`, every test (Slow ones too), the smoke, QA, publish. Only the PM runs it, once
  before a beta.

A test is **Slow** when it opens WPF windows (walkthroughs, the viewer, the grid in a window), waits on the pretend
iPhone's delays, packages or installs, runs the smoke, works on large volumes, or holds the catalog on purpose to
check a wait. Mark the class (or, in an otherwise quick class, the test) with `[Trait("Category", "Slow")]`; never
delete a slow test or weaken it to make it quick. A test that waits on timing under load (many agents at once) is
Slow as well: in Quick it would fail for no reason.

### Timing tests (T182)

A test that **measures time against a limit in ms** (a frame under 100 ms, a page of search under 200 ms, a list on
screen within a second) is marked `[Trait("Category", "Timing")]` as well (and Slow, if it is slow). The gate runs these
in a step of their own, **after** all the other tests, in a fresh test host: in the same run as hundreds of other tests
their measures caught what the tests before them left running (before Beta 9 the scrubber test failed once in -Full
with a frame of 1 097 ms and a catalog wait of 3.6 s, and passed alone and in the next -Full). Their limits are not
loosened for this. In Quick the step runs the Timing tests that are not Slow.

Such a test starts `MachineLoad.Start()` before its measure and puts `load.Describe()` into its failure message: the
computer's CPU in use meanwhile, this test process's part and the other programs' part (the three busiest by name), and
the full garbage collections. "The computer was busy with other programs" (others at 40% of the CPU or more) means the
measure may not be Pearl's; "not busy" means Pearl itself was most likely slow. To run them alone:
`dotnet test tests/PearlPhotos.Tests/PearlPhotos.Tests.csproj --filter "Category=Timing"`.

| Profile | Command | Time on the dev PC | Use it |
| --- | --- | --- | --- |
| Quick | `run-local-verification.ps1 -Quick` | about 2 minutes | before the report of a task |
| Full (default) | `run-local-verification.ps1` | about 25-35 minutes | the PM, once before a beta |
| Perf | `run-local-verification.ps1 -Perf` | about 45-60 minutes, about 10 GB of temporary disk space | changes to the grid, thumbnails, catalog queries, startup or memory; before a release |

| Step | Quick | Full | Perf | Kind |
| --- | --- | --- | --- | --- |
| Working tree is clean (`git status --porcelain`) | x | x | x | informational (warning) |
| `git diff --check` (uncommitted changes and `main...HEAD`) | x | x | x | required |
| Restore, Debug build | x | x | x | required |
| Tests not marked `Slow` nor `Timing` (nor `Hardware`, `RealIPhone`, `DeviceIntegration`, `RealRecycleBin`) | x | | | required |
| Tests (all except `Timing`, `Hardware`, `RealIPhone`, `DeviceIntegration`, `RealRecycleBin`) | | x | x | required |
| Timing tests (`Category=Timing`; Quick: not `Slow`), alone after the others (T182) | x | x | x | required |
| Smoke (`scripts/smoke.ps1 -NoBuild`: CLI and Desktop `--smoke-exit`) | | x | x | required |
| QA library folders (`scripts/qa-library-folders.ps1`) | | x | x | required |
| QA library health (`scripts/qa-library-health.ps1`) | | x | x | required |
| NuGet audit (`dotnet list package --vulnerable --include-transitive`, nothing suppressed) | | x | x | required |
| Performance QA (`scripts/qa-performance.ps1`: catalog 10k + 50k, desktop 10k) | | x | | informational |
| Performance QA (catalog 1k-100k, desktop 10k + 50k, 10-minute sessions) | | | x | informational |
| Design capture (`scripts/capture-design.ps1`) | | x | x | informational |
| Library health benchmark, thumbnail benchmark 1k / 10k / 50k | | | x | informational |
| Publish (`scripts/publish-dev.ps1`) | | x | x | required |
| Publish smoke (`scripts/smoke-publish.ps1 -NoPublish`) and the published build's thumbnail cache | | x | x | required |
| The run did not change tracked or unignored files | x | x | x | required (reported only on failure) |

Each run writes `artifacts/local-verification/<time>/`: `SUMMARY.md` (verdict, profile, commit, branch, clean/dirty,
test counts, time and result of every step), one log per step, `test-results/*.trx`, `TEST_FAILURES.md` when a test
fails, `qa/`, `performance/`, `design-capture/`, `benchmark/`, plus a zip of the folder next to it. `artifacts/` is
git-ignored. When the run includes performance QA, `SUMMARY.md` compares startup, input latency p95 while scrolling,
UI stalls, Gen2 collections and memory with the latest earlier run that has the same report.

The gate builds into its own folder, `artifacts/gate-build` (it sets `PEARL_BUILD_ROOT`; `Directory.Build.props`
then moves every project's `bin` and `obj` there), and publishes into `artifacts/gate-build/publish`. So
`update-dev.cmd`, which builds `src/*/bin` and `obj` and the package in `artifacts/PearlPhotos-dev-win-x64`, can run
while the gate runs: it no longer deletes the executables a gate step is using (before T38 the Smoke step then
failed with "exe not found"). A lock file lets one gate at a time use that folder. Scripts find the executables
through `scripts/build-output.ps1`, so they also run against the gate's build. The Full profile still publishes last
because `scripts/publish-dev.ps1` deletes the Desktop project's own `bin` and `obj` (the gate's, in that run).

Data safety: every library the gate creates lives under the temp directory, and `PEARL_PHOTOS_SETTINGS_PATH` points
at a throwaway settings file for the whole run, so your own settings and photo libraries are never opened.

A git hook is not required. If you want a reminder, a local `.git/hooks/pre-merge-commit` containing
`pwsh -NoProfile -File scripts/run-local-verification.ps1 -Quick` runs the quick profile before merge commits; it
is not part of the repository.

## Real Windows Recycle Bin Tests (manual)

`WindowsRecycleBinTests` (category `RealRecycleBin`) put synthetic files into the current user's real Windows Recycle
Bin. They never run in normal runs: `scripts/test.ps1`, `scripts/smoke.ps1` and `scripts/run-local-verification.ps1`
exclude the category, and each test is skipped unless `PEARL_TEST_REAL_RECYCLE_BIN=1`. Every other duplicate test
uses a fake Recycle Bin.

What they do: create files only under `%TEMP%\PearlPhotos.Tests\`, send them to the Recycle Bin, find them by their
`$I` record in `C:\$Recycle.Bin\<your SID>` and restore them (or remove them from the Recycle Bin if a test fails
half-way). `RecycleBinTestHelper` refuses to restore or remove any record whose original path is not under
`%TEMP%\PearlPhotos.Tests\`, so nothing else in the Recycle Bin is touched.

Run them by hand (PowerShell):

```powershell
$env:PEARL_TEST_REAL_RECYCLE_BIN = "1"
dotnet test tests\PearlPhotos.Tests\PearlPhotos.Tests.csproj --filter "Category=RealRecycleBin"
```

Optionally also check a drive letter without a Recycle Bin: map a folder under `%TEMP%\PearlPhotos.Tests` with
`subst Q: <folder>`, set `PEARL_TEST_NO_RECYCLE_BIN_FOLDER=Q:\`, run the command above, then `subst Q: /D`. The test
proves that the Shell, handed the `subst` path, is stopped before it deletes permanently, and that Pearl itself moves
the file by its real path into the real drive's Recycle Bin.

## H48 Large-iPhone Path Comparison

`scripts/compare-iphone-scan-paths.ps1` is opt-in hardware validation and refuses to run without `-AllowRealDevice`, `-OriginalLargeIPhoneConnected`, and `-LibraryPath`. It runs CLI and Desktop-equivalent request-file scans against the same helper and saves privacy-safe evidence under ignored `artifacts/audit-h48-scan-divergence/`.

Normal tests cover shared scan options, request-file round trips, helper build mismatch detection, cross-process single-flight exclusion, and enumerated/persisted/DB provenance counts. Hardware scans remain excluded from normal test/smoke commands.

## Library Health And Recovery (failure injection)

`LibraryHealthRecoveryTests` and `LibraryHealthCliTests` (48 tests) inject failures on temporary libraries: corrupted
and truncated catalogs, restore with the damaged file preserved, restore interrupted at every step, no-backup refusal,
missing catalog never recreated empty, invalid backups rejected, backup failure at every stage (disk full), rotation,
migration exception before changes / halfway / before the version row, migration backup failure, locked database,
crash marker vs normal close, interrupted staging copy, commit-after-move recovery (idempotent, no duplicates),
conflicting destination file left untouched, unavailable / empty / returning root, read-only indexed folder,
missing/corrupt/dead thumbnails, bounded malformed media and metadata retries, Live Photo component missing, Trash
consistency and crash during permanent delete, disk full while staging and during the catalog write, read-only catalog,
a second process refused (real child process), staging safety (unknown files, links to user folders), orphan cache
files, legacy thumbnail jobs, relink validation, manifest privacy, and originals byte-for-byte unchanged after every
automatic repair.

`scripts/qa-library-health.ps1 [-NoBuild]` runs the same scenarios end to end through the CLI on a temporary fixture
library (the corruption step damages a copy) and writes `artifacts/qa/LIBRARY_HEALTH_QA.md`. The local gate runs
it as a required step (Full and Perf profiles); `-Perf` also writes `benchmark/HEALTH_BENCHMARK.md` (synthetic
1k/10k/50k catalogs). On a real library use only the read-only `--recovery-status` and `--library-health-report`.

## Performance (measure first, regressions in the local gate)

Automated regression tests (they fail on the root causes that made the grid slow):

- `CatalogPerformanceTests`: the grid page query walks `idx_assets_display_order` with no temporary sort; deep pages
  equal the full ordered list; viewer next/previous (keyset) follows the grid order exactly, ties included; month
  starts of the date timeline; one-pass library counts.
- `PhotoGridVirtualizationTests` (Windows): grid rows show every loaded photo in order for every width and list mode;
  loading a page adds rows without a Reset; a thumbnail update never touches the row list (one tile notification);
  the sliding window stays within 3,000 photos and never skips or repeats photos forwards and backwards; column and
  tile size equal the old `ResponsivePhotoWrapPanel`; the decoded-thumbnail cache stays within its byte budget.
- `ResponsivenessRegressionTests` (Windows): rapid clicks leave the details of the last clicked photo; fast viewer
  navigation ends on the last requested photo with the right neighbours; Home and All Photos share the loaded grid.
- `InteractionGovernorTests`: background work waits for quiet input and never longer than its cap.

Measurement tools (local only, nothing is sent anywhere):

- `PearlPhotos.App --create-synthetic-library <path> <n> --realistic` and `--benchmark-catalog <path> [--report file]`.
- `PearlPhotos.Desktop.exe --performance-run [--library <path>] [--performance-report file] [--performance-minutes n]`
  drives the real window and records frame pacing, UI-thread input latency and stalls, realized tiles, memory and GC.
- `scripts/qa-performance.ps1 [-CatalogSizes ...] [-DesktopSizes ...] [-LongSessionMinutes n]` runs both on synthetic
  libraries and writes `artifacts/performance/PERFORMANCE.md`. The local gate runs it (informational step) into its
  run folder and compares the key metrics with the previous run.

Numbers from synthetic libraries are a regression signal, not a smoothness verdict.
Acceptance is a `--performance-run` and a manual pass on a real PC with a real library (see
[PERFORMANCE.md](PERFORMANCE.md#checking-on-your-own-pc)).

## Developer Build For Manual Checks

To try the current work of any local branch as a double-clickable app, run `update-dev.cmd` from the repository root
(or `.\scripts\update-dev.ps1 [-Branch <name>]`). It refuses to run with uncommitted changes to tracked files or an
unknown branch name, switches to the branch when one is given, then runs `scripts/publish-dev.ps1` on the local
commit. Nothing is fetched or pulled: the repository is local only. Open
`artifacts\PearlPhotos-dev-win-x64\Desktop\PearlPhotos.Desktop.exe` afterwards. The local gate does not touch this
package (it publishes into `artifacts/gate-build/publish`), and the two can run at the same time.

## Testing Goal

Testing for Pearl Photos protects the user's originals, the database, and the import pipeline. The MVP should catch data loss risks, duplicate detection mistakes, migration failures, and broken browsing basics before release.

## Test Projects

Automated tests live in:

```text
PearlPhotos.Tests
```

The test project should cover:

- `PearlPhotos.Core`
- `PearlPhotos.Storage`
- `PearlPhotos.Import`
- `PearlPhotos.Media`
- `PearlPhotos.Workers`
- `PearlPhotos.Indexing`
- `PearlPhotos.Diagnostics`

UI automation can be added later, but core safety tests come first.

## Test Categories

### Unit Tests

Required for:

- Path normalization.
- Library folder validation.
- Media type detection.
- Import candidate filtering.
- Duplicate decision logic.
- Error code mapping.
- Trash state transitions.
- Backup manifest creation.

### Storage Tests

Required for:

- Fresh database creation.
- Applying migrations in order.
- Re-applying migrations safely.
- Library lock acquisition, busy status, and readable startup failure while another process holds the lock.
- Pre-migration backup creation and failed-migration rollback behavior for existing databases.
- Concurrent migration attempts without duplicate `schema_migrations` rows.
- Import transaction success.
- Import transaction failure behavior.
- Hash uniqueness constraints.
- Grid query excludes trashed assets.
- Recent Imports query ordering.
- Backup manifest row creation.

Storage tests use temporary directories and disposable SQLite databases.

Current migration hardening tests cover the OS-backed library lock, CLI `--library-lock-status`, locked startup recovery messages, pre-migration backup creation, migration failure rollback, idempotent/pending migration checks, and bounded SQLite busy/lock handling. These tests do not force-unlock files or delete user data.

Current catalog storage tests also cover read-only Library Grid foundations: `LibraryCatalogService` list queries, timeline grouping, Recent Imports ordering, import-session asset lookup, metadata summary fields, structured search/filter options, favorites, and selected-asset details with hashes, thumbnails, and import source.

Current library folder tests cover adding/reactivating external media roots, setting default import destinations, rescanning a registered folder in place, hiding assets when a folder is removed from the catalog, refusing to remove internal `Originals`, and proving folder removal does not delete media files.

Current performance hardening tests cover the v4 performance indexes, synthetic SQLite-only library generation, bounded catalog limit/offset queries, local slow-operation diagnostics, performance summaries, and retryable versus permanent failed job requeue behavior.

Current Trash tests cover repository reads/writes, soft delete, idempotent move-to-trash, restore, confirmed permanent delete, missing cache files, and path safety so managed deletes cannot escape the selected library root.

Backup and health tests cover manual SQLite backup creation, non-overwriting backup names, backup list/status, manifest refresh/export, manifest `last_backup_at_utc`, healthy imported libraries, missing database/manifest/original/thumbnail reporting, diagnostics integration, CLI backup/health commands, and Desktop Settings view model actions.

Onboarding/settings tests cover local app settings defaults, corrupted settings fallback, last-library persistence, no-args Desktop onboarding state, startup with a saved last library, safe fallback for a broken saved library, privacy defaults, theme persistence, and CLI settings helpers.

### Import Pipeline Tests

Required for:

- Import one new photo fixture.
- Import one new video fixture when a video fixture is available.
- Skip exact duplicate by SHA-256.
- Allow exact duplicate copies when the per-import skip option is disabled.
- Import same filename with different content.
- Continue after unsupported file.
- Continue after copy failure when simulated.
- Record failed item with stable error code.
- Preserve source file bytes and timestamps.
- Leave report counts consistent with item statuses.

Current automated and smoke coverage includes:

- Folder scan/planning without copying media.
- Folder execution through staging, SHA-256 hashing, exact duplicate skip, final move, asset/hash rows, and sidecars.
- Source preservation regression coverage records source SHA-256 hashes across normal import, duplicate-skip import, allow-duplicates import, and Trash permanent delete of the imported library copy.
- Folder import now rejects sources inside the active library root, and guard tests prove staging cleanup cannot target a non-staging path.
- Smoke verifies source hashes before/after import and exercises the read-only `--locate-imported-source-files` helper.
- Re-importing the same fixture folder to prove no additional Originals or sidecars are created and duplicates are reported.
- Importing the same fixture with `SkipExactDuplicates = false` to prove duplicate hashes can create separate assets, hash rows, sidecars, and jobs without deleting source files.
- Enqueuing two persisted thumbnail jobs per newly imported asset.
- Real small and medium still-image thumbnail generation through persisted jobs.
- Duplicate re-import smoke coverage proving no extra thumbnail jobs or cache files are created.
- Catalog read models for assets, thumbnail status/path, hidden/deleted filtering, media/date/imported-date/camera/GPS/Live Photo/favorite/import-session filters, filename/camera/format search, sort modes, timeline grouping, Recent Imports, and assets-by-import-session.
- iPhone USB detection foundation tests use fake detectors/enumerators for no-device, connected, locked/not-trusted, and diagnostics behavior. Smoke runs `--detect-iphones` and must pass whether or not a real iPhone is connected.
- iPhone media scan/planning tests use fake scanners/enumerators for candidate classification, no-device behavior, WPD access-denied/disconnected/no-media warnings, import session planning, diagnostics, and Desktop scan preview behavior. WPD backend tests use a fake `IWpdPortableDeviceApi` to cover DCIM object trees, flattened media, partial property reads, access denied, direct stream transfer to Staging, duplicate skip/allow behavior after WPD transfer, and Apple support-component de-duplication.
- P0 scan-completeness tests include a fake 10k WPD tree to prove default WPD enumeration has no hidden 250-object cap, explicit `--limit` scans are reported as `Partial`, property failures do not stop traversal, and `--iphone-count-compare` reports PnP/WMI, WPD, Shell, PhotoImport, and normal scan sections without copying files.
- Smoke runs `--iphone-wpd-dump`, `--iphone-wpd-scan`, and `--scan-iphone`; all must exit cleanly without a real iPhone and must not write to `Originals/` or `Staging/`.
- WPD timeout hardening tests cover redacted progress tracking, WPD object-tree diagnostic samples, CLI `--timeout-seconds` parsing, hardware-tolerant `--scan-iphone --timeout-seconds`, and Desktop scan timeout/cancel recovery so blocked Windows WPD calls do not freeze the shell.
- Desktop iPhone process-isolation tests cover parsing helper JSON, helper timeout/crash/invalid JSON recovery, and the production Desktop scan path using an isolated helper service instead of directly calling `WindowsIPhoneMediaScanner`.
- CLI JSON tests cover `--scan-iphone-json` output, redacted identifiers, invalid-argument JSON, and no scan-time writes to `Originals/` or `Staging/`.
- iPhone import execution tests use a fake transfer service that writes real staged bytes in temp libraries, then exercises explicit destination selection, staged verification, SHA-256, skip-on/skip-off duplicate behavior, final move into the chosen registered folder, Asset/AssetHash rows, sidecars, thumbnail/metadata jobs, import session item updates, and failure safety without real hardware.
- iPhone import tests also verify that pending iPhone items fail clearly when no destination folder is supplied.
- iPhone error/report tests cover recovery-action mapping, access denied, not trusted, disconnects, unavailable files, possible iCloud-only originals, unsupported backend, empty staged files, size mismatch, report counts, item statuses, and no asset/original creation for failed items.
- Smoke runs the no-device `--import-iphone --destination-folder <path> --limit 1` path when no iPhone is connected and verifies it does not write to `Originals/` or `Staging/`. When a real iPhone is connected, normal/published/release smoke skips the import execution step so automated smoke does not copy user media unexpectedly; explicit hardware validation uses a manual bounded `--import-iphone --destination-folder <path> --limit N --timeout-seconds N` command.
- Live Photo pairing tests use generated/dummy still and MOV-like files plus metadata fixtures. They cover the v3 `live_photos` migration/repository, metadata content identifiers, content-id pairing, filename/timestamp pairing, ambiguity/conflict handling, catalog suppression of complete motion components, Info Panel fields, `PairLivePhoto` job behavior, CLI `--pair-live-photos`/`--list-live-photos`, and safety checks proving originals and motion resources are not deleted.
- Basic Viewer tests cover `ViewerAssetView` modes, missing-original and unsupported states, Live Photo logical stills, navigation that skips complete motion components by default, Desktop viewer command wiring, zoom state, and CLI `--viewer-check`. Automated tests do not require real video codec playback.
- RC UI view-model/design tests cover the native folder picker seam, thumbnail corner preference persistence, Home/Grid scroll targets, viewer wheel zoom/rotate wiring, and visual-first responsive tile sizing.
- Manual real-iPhone validation is documented separately in `docs/IPHONE_USB_MANUAL_TESTING.md`; hardware is never required for automated smoke.

### Media Tests

Required for:

- Extract dimensions from known photo fixture.
- Respect EXIF orientation when available.
- Generate photo and video thumbnails under `Cache/Thumbnails/v3/`.
- Fail gracefully for unsupported media.

Current thumbnail tests generate tiny license-safe PNG/JPEG files at test time, verify small and medium JPEG cache output dimensions, confirm originals are unchanged, and cover missing/corrupt/unsupported inputs. `ThumbnailPipelineTests` cover the v3 service: states, priority, deduplication, bounded retries, fingerprint invalidation, restart reuse, cache-version regeneration and real video fixtures in `tests/PearlPhotos.Tests/Fixtures/Video` (Media Foundation cases run on Windows only).

Current metadata tests use fake ExifTool runners and fixture JSON for the optional ExifTool path, and real generated files for the built-in header reader. `MetadataBatchRunnerTests` cover batched parallel extraction and single-transaction writes. `CatalogDisplayDateTests` cover the display-date fallback.

Orientation and Live Photo tests: `OrientationTests` and `VideoRotationTests` (EXIF 1–8, HEIF rule, QuickTime track matrix), `LivePhotoLinkingTests`, `LogicalLivePhotoTests` and `LivePhotoDesktopTests` (identifier pairing, strict fallback, rejection on differing identifiers, hidden motion in every query and count, favorite/album/Trash migration, grid sync) with fixtures under `tests/PearlPhotos.Tests/Fixtures/LivePhoto` and `Fixtures/Orientation`.

Library root tests: `LibraryRootIndexingTests` (zero-copy indexing, new/changed/missing/restored/moved, unavailable roots, overlap refusal, non-destructive removal) and `LibraryFolderMonitorTests` (watcher-driven reconciliation).

### Worker Tests

Required for:

- Queue thumbnail job after import.
- Mark job succeeded.
- Mark job failed after retry limit.
- Resume queued jobs after app restart.
- Cancel cleanly on shutdown.

Current worker foundation tests cover:

- `JobRepository` add/get/list/update/count behavior.
- Pending job ordering by priority and creation time.
- Duplicate unfinished job prevention for the same asset and job type.
- `JobQueue` normalization and validation.
- `JobRunner` success, missing handler failure, retry, attempt count, and last error behavior.
- Permanent thumbnail failures without retry churn for unsupported or missing-source assets.
- Explicit failed-job retry only for retryable failures with attempts remaining.
- Retired thumbnail job types: the queue and repository refuse them, migration 011 retires old rows, and managed imports queue none (`ObsoleteMediaPathsTests`).
- Metadata jobs storing parsed metadata when a fake extractor succeeds; with no ExifTool the built-in reader is used.

### Catalog Smoke

Current smoke coverage imports generated images, runs thumbnail jobs, then checks:

- `--library-summary`
- `--list-assets`
- `--timeline`
- `--recent-imports`
- `--list-import-assets`

These commands verify backend browsing data and CLI details independently from desktop UI automation.

Catalog smoke also checks `--asset-details` for an imported asset and verifies the original filename, media type, SHA-256, and completed thumbnail statuses without requiring ExifTool.

Trash smoke imports generated images, runs thumbnail jobs, moves one asset to Trash, verifies normal catalog hiding and Trash listing, restores it, verifies permanent delete refuses to run without `--confirm`, then confirms permanent delete removes only library-managed files while source fixtures remain.

Backup/health smoke imports generated images, runs thumbnail jobs, prints library paths, checks backup status, creates a manual database backup, lists backups, exports the manifest, runs library health, verifies the backup and manifest export files exist, and confirms Originals file count/timestamps did not change.

Library hardening smoke also runs `--library-lock-status` for temporary and published libraries, verifies the unlocked state is reported clearly, and keeps no-device/no-media smoke paths independent from real hardware.

Library folder smoke lists folders, adds a temporary external destination, sets it as the default import folder, rescans it without copying/moving/deleting files, removes it from the catalog with `--confirm`, and verifies the media file remains on disk while disappearing from normal `--list-assets` output.

Live Photo smoke imports a generated JPEG plus a tiny MOV-like dummy resource with the same base name, runs `--pair-live-photos`, verifies `--list-live-photos` reports a complete pair, and confirms both physical originals and source files remain present. It does not require real HEIC decoding, real MOV playback, ExifTool, or iPhone hardware.

Viewer smoke uses `--viewer-check` against an imported generated image after thumbnail jobs complete. It verifies photo mode, original existence, and thumbnail fallback availability without launching GUI playback or depending on codecs.

Performance smoke stays lightweight in the normal script: it creates a small synthetic library, runs `--performance-summary`, checks bounded search output, retries failed jobs with no failures present, and confirms no synthetic media files were created under `Originals/`.

The optional `scripts/smoke-performance.ps1` creates a larger synthetic library, times summary/catalog/search/filter/performance commands, and can be run with `-AssetCount 50000` for manual 50k checks. It reports timings without requiring real user media or hardware.

### Desktop Smoke

The WPF desktop shell supports a test-friendly startup path:

```text
PearlPhotos.Desktop --library <path> --smoke-exit
PearlPhotos.Desktop --smoke-exit
```

With `--library`, this initializes desktop services, opens the local library, loads summary/catalog timeline data, resolves first-asset details and viewer mode, prints asset and timeline counts, and exits without showing a window. With no library, it loads local app settings and reports the onboarding/welcome state so XAML and startup wiring are smoke-tested. GUI click automation is still deferred; view-model tests cover filters, filename search, Recent Imports, Jobs, selected-asset Info Panel details, onboarding, settings, viewer command state, and minimal folder import behavior.

Current desktop smoke also verifies the Pearl Light dashboard can load catalog data and selected-asset details through the smoke runner:

- MainWindow XAML and resource dictionaries load without missing resources.
- Dashboard load marker is printed for a library.
- An opened empty library reports the dashboard state with zero assets instead of falling back to onboarding.
- Asset and timeline counts are printed.
- First asset details can be read for the Info Panel path.

Dashboard design regression tests also check that the provided Pearl assets are copied as Desktop resources, the custom `WindowChrome` titlebar is present, Settings/Help are icon buttons, the Import button uses `importpearl.png`, chevrons are vector icons instead of text, the old mashed footer status is absent, and grid/panel image bindings use thumbnail paths rather than Originals.

Current large-library view-model tests verify that the Desktop dashboard loads only a bounded first page of assets, appends with Load More, and resets paging when search/filter state changes.

Current dashboard polish tests additionally protect the Hod 22 chrome and layout fixes:

- MainWindow keeps WPF crisp rendering flags enabled.
- The custom topbar exposes a transparent drag region and larger unclipped window-control hit targets.
- Pearl ComboBox and ScrollBar styles replace raw native controls on the dashboard.
- Sidebar navigation is scrollable and the Local Library card is not docked into a clipped fixed-height layout.
- Hero and photo tile content do not use direct shadow effects that can blur text and icons.
- Hod 23 dashboard tests protect distinct Home/All Photos and Preferences/Privacy navigation anchors, rounded hero clipping, ghost topbar/window button styles, the vector import-history arrow, and the visual-first photo tile template without permanent filename/date footers.
- Hod 39 blocker tests protect the responsive photo grid panel, actual rounded clipping of thumbnail images, compact window button chrome, read-only folder preview scanning after folder selection, human-first Info Panel technical expander, and thumbnail job processing that is not blocked by optional metadata jobs.
- H52 tests protect the three distinct Home display modes, reference-like toolbar wiring, available-only metadata rows, Explorer `/select` invocation, collision-safe export copies, album creation/membership, schema v8, and removal of the misleading Home total beside the All Photos photo count.

### Developer Publish Smoke

The developer publish package is validated separately from the normal smoke script:

```text
scripts/publish-dev.ps1
scripts/smoke-publish.ps1
scripts/package-release.ps1
scripts/smoke-release.ps1
```

`scripts/publish-dev.ps1` creates a local Windows x64 developer package at:

```text
artifacts/PearlPhotos-dev-win-x64/
  Desktop/
    PearlPhotos.Desktop.exe
  Cli/
    PearlPhotos.App.exe
  README_RUN.md
```

`scripts/smoke-publish.ps1` rebuilds that package, creates a temporary library and generated image source, runs the published CLI import/jobs/summary commands, then runs the published Desktop app with `--smoke-exit`. The published smoke must not require ExifTool, personal media, admin rights, an installer, MSIX packaging, signing, or network access.

Published smoke also exercises the Basic Search & Filters CLI commands (`--search-assets`, `--filter-assets`, `--favorite`, `--unfavorite`, and `--list-favorites`), Live Photo CLI commands (`--pair-live-photos` and `--list-live-photos`), and `--viewer-check` so the packaged CLI includes catalog filtering, favorites, pairing, and viewer read models.

Published smoke also runs `--performance-summary` to prove packaged diagnostics can report asset count, database size, cache size, pending/failed jobs, and local-only performance status.

### Diagnostics Tests

Required for:

- Detect missing required library folders.
- Detect missing database file.
- Detect pending and failed jobs.
- Export diagnostics without originals or thumbnails by default.
- Report abandoned staging files.
- Verify diagnostics summary, recent-event, error-list, and export CLI commands.
- Verify exported reports omit absolute paths unless `--include-paths` is explicit.
- Verify reports do not include raw EXIF JSON, OCR text, face data, or private ML data markers.
- Verify the Library Health page (T27): its five states, the cards, For support (event log filter, the report with or without folder paths).

## Fixture Policy

Fixtures must be small and license-safe.

Allowed:

- Tiny generated images created by the project.
- Public domain or CC0 files with recorded provenance.
- Synthetic files used to test unsupported formats.

Forbidden:

- Personal user photos.
- Downloaded media without license.
- Large binary fixtures when a small file covers the behavior.
- Non-commercial-only media.

## Manual Smoke Test

Minimum MVP smoke test:

1. Start app.
2. Create a new temporary library.
3. Import a folder with at least two images, one video if available, one exact duplicate, and one unsupported file.
4. Confirm import report counts.
5. Confirm grid shows imported assets.
6. Open a photo.
7. Open a video if available.
8. Confirm metadata panel has basic fields.
9. Confirm Recent Imports shows the session.
10. Move one asset to Trash.
11. Restore it.
12. Create manual database backup and manifest.
13. Export diagnostics and confirm it excludes originals and thumbnails.

## Script Contract

The repository includes:

```text
scripts/build.ps1
scripts/test.ps1
scripts/smoke.ps1
scripts/publish-dev.ps1
scripts/smoke-publish.ps1
scripts/run-local-verification.ps1
```

When a solution exists:

- `scripts/build.ps1` runs `dotnet restore` and `dotnet build`.
- `scripts/test.ps1` runs `dotnet restore` and `dotnet test`.
- `scripts/smoke.ps1` runs restore, build, and the available smoke-level tests (`-NoBuild` skips restore, build and tests and uses the existing Debug build).
- `scripts/publish-dev.ps1` publishes Desktop and CLI developer `.exe` outputs to the ignored `artifacts/` folder.
- `scripts/smoke-publish.ps1` verifies the published `.exe` outputs can import, run jobs, summarize the library, and load Desktop smoke (`-NoPublish` tests the package already in `artifacts/` instead of publishing first).
- `scripts/run-local-verification.ps1 [-Quick | -Full | -Perf]` is the merge gate: it runs the steps above plus QA, audit and performance checks and exits non-zero when a required step fails (see [Before Merging](#before-merging-local-quality-gate)).
- `scripts/smoke-performance.ps1` is optional and creates synthetic libraries for timing catalog/search/filter paths without real media.
- `scripts/package-release.ps1` creates the ignored portable MVP RC package and zip.
- `scripts/smoke-release.ps1` runs the release acceptance gate against packaged Desktop and CLI executables.
- `scripts/verify-release.ps1` verifies the portable package structure, manifest feature flags, packaged file checksums, and zip checksum.
- Publish smoke also verifies published CLI backup and health commands.
- Smoke also verifies settings commands and local privacy defaults, including diagnostics/cloud/telemetry/faces/OCR/semantic all off by default.
- Smoke also verifies iPhone detection, WPD diagnostics, WPD-only scan, and read-only scan without requiring a real iPhone. No-device import output is verified when no phone is connected; with a phone connected, import execution is skipped in automated smoke.
- Smoke also verifies library folder add/default/rescan/remove commands and the explicit iPhone import destination argument.
- Smoke also verifies the iPhone helper JSON commands for WPD dump, WPD scan, normal scan, and no-device import. These JSON modes are the Desktop process boundary and must remain machine-parseable.
- Smoke also verifies the default exact duplicate skip policy and a small explicit `--allow-duplicates` import.
- Smoke also verifies performance-summary, retry-failed-jobs, and synthetic-library CLI paths with a small fixture.

### Release Smoke

`scripts/smoke-release.ps1` is stronger than normal smoke and validates the portable MVP RC package:

- release folder, zip, manifest, checksums, and docs exist
- release checksums and zip checksum verify through `scripts/verify-release.ps1`
- packaged CLI `--version` runs
- packaged folder import, jobs, library summary, search/filter/favorite, Live Photo pairing, diagnostics, backup, health, performance, and lock commands run
- packaged iPhone detect/WPD-dump/WPD-scan/scan commands show clean no-device guidance when no real iPhone is attached and real-device summaries when a phone is attached; packaged import execution is skipped by smoke when a real phone is connected
- packaged iPhone JSON helper commands run for WPD dump, WPD scan, normal scan, and no-device import when safe
- packaged Desktop runs `--smoke-exit`

Release smoke does not require a real iPhone, ExifTool, installer tool, admin rights, signing, network access, or user media.

### RC Acceptance QA

`docs/QA_RC1_REPORT.md` records the MVP RC1 acceptance pass. That pass uses packaged executables rather than `dotnet run`, checks release integrity, validates a fresh temporary library, runs safe checks against `G:\test` when available, validates a synthetic 10k library, verifies iPhone no-device guidance, and records the hardware-dependent real iPhone WPD validation separately when hardware is available.

### RC1 Bug Sweep Coverage

Ход 37 adds/updates tests for:

- separate iPhone Import and Folder Import navigation targets
- automatic bounded preview/job processing after Desktop imports
- European Desktop date formatting through the shared formatter
- iPhone detector collapsing Apple USB support components
- dashboard XAML checks for responsive import pages, tile favorite overlay, and viewer viewport-fit binding

The iPhone no-device path remains automated; real iPhone validation remains manual and hardware-dependent. Ход 41A records one real connected iPhone validation where WPD dump/scan returned media and a limited import copied through Staging, but broader Windows/iPhone matrix coverage is still manual.

When no solution exists, each script fails gracefully with a clear message.

## Quality Gate Expectations

The required checks are the ones in [Before Merging](#before-merging-local-quality-gate): restore, build, tests,
smoke, QA scenarios, NuGet audit (the dependency report), publish and publish smoke. The gate runs only on the
developer's PC and keeps every result under the ignored `artifacts/` folder; it never uploads media fixtures,
diagnostics or results anywhere.

## Definition Of Done For Risky Changes

Changes touching import, storage, trash, backup or recovery require:

- Automated tests for the changed behavior.
- Migration tests when schema changes.
- A manual smoke note.
- Confirmation that source files are not modified.
- Confirmation that originals are not rewritten.
- A failure-injection test when the change adds a write path (crash before/after each step, disk full).
- A git commit after checks.

## H46 Hardware Boundary And Selection Coverage

- `scripts/test.ps1` and all default smoke/publish/release scripts exclude only tests marked `Hardware`, `RealIPhone`, or `DeviceIntegration`; fake iPhone and fake WPD tests remain in the normal suite.
- `scripts/test-iphone-wpd-real.ps1` refuses to query a device unless `-AllowRealDevice` is supplied explicitly.
- H46 tests cover schema-006 defaults, selection eligibility/persistence/batch updates, selected-only execution, foreign-session rejection, destination and confirmation gates, stale-session invalidation, partial acknowledgement, truthful WPD/Shell limit/error mapping, and a fake 10k selection batch.
- Automated success is not evidence of real-device completeness. Original-large-iPhone validation remains a separate RC gate.

## H47 Real-device And Helper-boundary Coverage

- A transport integration test invokes the helper request boundary with 10,000 selected item IDs. Desktop uses a bounded versioned JSON request file instead of placing IDs on the Windows command line, and cleans the request file after success/failure.
- Desktop scan tests cover compact helper responses whose candidate arrays are omitted: the UI reloads the persisted session rows and does not display a false zero count.
- Desktop scan-state tests cover visible elapsed progress and cancellation state. The published UI was also observed during a real WPD scan.
- H47 real hardware used a three-item selected sample only. It proved cancel-before-import, explicit destination propagation, selected-only processing, staged duplicate handling, and no source-count change for the accepted Desktop snapshot.
- Historical H47 finding: a helper scan returned 16,701 candidates while repeated Desktop scans returned 12,884. H48 resolved the application-path divergence, while automated fake coverage still cannot prove Apple Photos/iCloud completeness.

## H48/H49 RC Coverage

- H48 resolved the application-layer scan divergence: equivalent CLI, Desktop-equivalent helper, and actual Desktop paths converged, and enumerated/persisted/DB/hydrated/visible counts matched for the current WPD snapshot.
- This does not turn automated or real-device WPD results into proof of Apple Photos/iCloud completeness. Hardware tests remain explicit opt-in.
- H49 media tests use generated JPEG/PNG plus tiny privacy-safe container-like HEIC/MOV/MP4 bytes. They verify supported classification, extension and byte preservation, graceful metadata failure, thumbnail `Unsupported`, Viewer fallback, and unchanged Live Photo behavior.
- Historical H49 note: that runtime lacked an HEIC delegate. The current Magick.NET build decodes HEIC with its own libheif; `HeicFixtureTests` and `OrientationTests` use synthetic decodable HEIC fixtures (`Fixtures/Heic`, `Fixtures/Orientation`) for metadata, dimensions, orientation, thumbnail and cache, and fail if the decoder goes missing.

Manual HEIC codec check, using only a disposable/privacy-safe local file:

1. Import one known-valid HEIC into a temporary library and confirm the destination keeps the `.heic` extension and original bytes.
2. Open the library in the desktop app (thumbnails are made automatically) or run `--generate-thumbnails`, and record whether the thumbnail is `Completed` or clearly `Unsupported`.
3. Open Basic Viewer and confirm either a real preview/thumbnail or the preserved-file fallback appears without a crash.
4. Confirm metadata failure, if any, does not remove the asset or original.
5. Do not commit the sample or claim decoder support on machines where this manual check was not run.
