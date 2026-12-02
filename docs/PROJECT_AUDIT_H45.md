# Pearl Photos Project Audit - H45

Audit date: 2026-06-19  
Baseline branch: `master`  
Baseline commit: `fc0ea1df0828a9f57f438a056adaf75fed198755`  
Audit type: static repository, documentation, architecture, UI-code, and QA audit  
Hardware boundary: the currently connected iPhone was not queried, scanned, counted, or imported from.

## 1. Executive Summary

Pearl Photos is a substantial local-first Windows photo-library application rather than a prototype shell. The repository contains working SQLite storage and migrations, folder import through staging and SHA-256, a WPF Desktop application, CLI tooling, background jobs, thumbnails, metadata extraction, search/filtering, Trash, backup/health checks, iPhone WPD detection/scan/transfer foundations, Live Photo pairing, packaging, and a broad automated test suite.

The product direction is only partially coherent across code and documentation. The implementation has moved from an internal `Originals`-only model toward multiple library folders and an explicit iPhone destination folder, but several documents still describe the old model. The iPhone user guide omits the destination and selection requirements. More critically, the current Desktop iPhone flow does not implement per-item selection: the `Import New/Unknown` action executes every pending New/Unknown session item. This contradicts the current product rule that only user-selected items are imported.

The historical 221-candidate result has a confirmed code-level explanation. Before commit `fc0ea1d`, both WPD enumerator layers used a default traversal budget of 250 objects. That budget counted folders and non-media objects, leaving approximately 221 media candidates. Commit `fc0ea1d` changed the default to unlimited (`0`) and the Desktop path now launches the corrected `--scan-iphone-json` helper with an unlimited item budget. Historical documentation records a later run of 15,405 normal-scan candidates. That is useful historical evidence, not a new verification performed in this audit, and no raw tracked command log was found.

The scan-completeness fix is not sufficient for release confidence. WPD and Shell traversal still have maximum-depth guards that can truncate traversal without forcing `Partial`, and unexpected WPD enumeration HRESULTs can end enumeration without a propagated incomplete status. Desktop starts a fresh helper process for Scan, but it does not invalidate the prior actionable scan session at scan start or after timeout/failure; a previous result can therefore remain importable after a failed fresh scan.

Build passed and 233 device-independent tests passed. The full test script and smoke script were deliberately not run because they contain real Windows iPhone detection/scan commands and could access the currently connected, unrelated iPhone. The WPD 10k-tree and transfer tests are valuable but fake-only. They do not prove full traversal, Desktop behavior, or safe import on the original large iPhone.

**Current status: RC BLOCKED.** The blockers are selection semantics, stale actionable scan state, incomplete-status honesty, and insufficient reproducible evidence for the core real-device workflow.

## 2. Repository and Filesystem Map

### Root map

| Path | Purpose and subsystem | State / audit notes |
|---|---|---|
| `.git/` | Git metadata | Active; never edit manually. |
| `.gitignore` | Ignore policy | Active. `artifacts`, `bin`, `obj`, design source folders, and generated packages are excluded. |
| `PearlPhotos.sln` | Main .NET solution | Active; contains nine production projects and one test project. |
| `Directory.Build.props` | Shared .NET build settings | Active; edit only as a deliberate cross-project change. |
| `global.json` | SDK selection | Active; controls reproducible .NET SDK choice. |
| `src/` | Production source | Active. Approximately 1.3 GB on disk mainly because ignored `bin/obj/runtimes` are present. |
| `tests/` | xUnit tests | Active. Approximately 270 MB on disk mainly because of ignored build outputs. |
| `docs/` | Product, architecture, QA, testing, and user documentation | Active but internally inconsistent and partly historical. |
| `scripts/` | Build, test, smoke, publish, package, release, and device validation scripts | Active. Several smoke scripts query attached iPhones and are not hardware-neutral. |
| `installer/` | Installer definition and notes | Active but installer remains secondary to portable packaging. |
| `Design/` | Design references | Local design input; ignored and not runtime source. |
| `ForDesign/` | Original supplied design assets | Local source assets; ignored. Runtime copies live in the Desktop project. |
| `artifacts/` | Generated publish/package/log/screenshot output | Ignored, approximately 712 MB, stale across runs. Must not be treated as source of truth or edited manually. |
| `.agents/`, `.codex/` | Local agent/tool state | Empty or local-only; not application source. |

### Production projects

| Project | Responsibility | State |
|---|---|---|
| `PearlPhotos.Core` | Domain models, enums, paths, settings, catalog/query contracts | Active shared domain layer. |
| `PearlPhotos.Storage` | SQLite schema/migrations, repositories, library folders, catalog, Trash, backup/health, locks | Active persistence layer. |
| `PearlPhotos.Import` | Folder and iPhone scan/planning/execution, WPD/Shell/PhotoImport adapters, Live Photo pairing | Active; highest current risk concentration. |
| `PearlPhotos.Media` | Hashing, thumbnails, metadata and viewer media support | Active. Codec availability remains environment-dependent. |
| `PearlPhotos.Workers` | Persisted jobs, handlers, runner and retry | Active background-processing layer. |
| `PearlPhotos.Diagnostics` | Local diagnostics and performance summaries | Active, local-only. |
| `PearlPhotos.Indexing` | Index/search support | Active but small. |
| `PearlPhotos.App` | CLI composition root and commands | Active; `Program.cs` is a large command hub. |
| `PearlPhotos.Desktop` | WPF shell, views, view models and helper-process coordination | Active user application. |

### Tests, migrations, assets, and generated areas

- `tests/PearlPhotos.Tests` is the single xUnit project. It combines repository, import, WPD fake-tree, Desktop view-model, CLI, media, and safety tests.
- Storage migrations are sequential and active: `001` initial schema, `002` duplicate hash support, `003` Live Photos, `004` performance indexes, and `005` Library Folders/media roots.
- Desktop runtime assets are tracked under `src/PearlPhotos.Desktop/Assets`. The largest tracked files found were the Desktop logo (about 1.44 MB) and background (about 1.19 MB); neither is suspicious for the application.
- `bin/`, `obj/`, `runtimes/`, publish trees, package zips, checksums, logs, screenshots, SQLite test libraries, and `artifacts/` are generated. They should not be manually edited or used as durable QA evidence unless deliberately captured into a tracked report.
- Old `artifacts/audit-h45-*` output exists from earlier work. It concerns the currently connected smaller iPhone and is not valid evidence for the historical 221/15,405 issue.
- No duplicate active source tree was found. The main duplication risk is conceptual: old internal-`Originals` assumptions remain beside newer Library Folders behavior.

## 3. Complete Markdown Inventory

All 26 Markdown files found in the repository were read:

1. `docs/CODEX_TASKS.md`
2. `docs/DATA_MODEL.md`
3. `docs/DESIGN_SYSTEM.md`
4. `docs/FACE_RECOGNITION.md`
5. `docs/IMPORT_PIPELINE.md`
6. `docs/IPHONE_USB_MANUAL_TESTING.md`
7. `docs/KNOWN_LIMITATIONS.md`
8. `docs/LICENSES.md`
9. `docs/LIVE_PHOTOS.md`
10. `docs/MAIN_PAGE_DESIGN.md`
11. `docs/MVP_ACCEPTANCE_CHECKLIST.md`
12. `docs/MVP_SCOPE.md`
13. `docs/PERFORMANCE.md`
14. `docs/PRIVACY.md`
15. `docs/PRIVACY_SUMMARY.md`
16. `docs/PRODUCT.md`
17. `docs/QA_RC1_REPORT.md`
18. `docs/ROADMAP.md`
19. `docs/SEARCH.md`
20. `docs/TECHNICAL_ARCHITECTURE.md`
21. `docs/TESTING.md`
22. `docs/THIRD_PARTY_NOTICES.md`
23. `docs/TROUBLESHOOTING.md`
24. `docs/USER_GUIDE.md`
25. `docs/VIEWER.md`
26. `installer/README.md`

There is no root `README.md`.

## 4. Documentation Audit

| Document | Purpose | Status | Main audit finding |
|---|---|---|---|
| `CODEX_TASKS.md` | Historical implementation plan | Stale/history | Useful chronology, but completed and superseded tasks make it unsafe as current truth. Archive or label as historical later. |
| `DATA_MODEL.md` | Schema and data semantics | Partly current | Covers Library Folders and Live Photos, but needs a post-audit check against migration 005, path resolution, and external deletion semantics. |
| `DESIGN_SYSTEM.md` | Pearl visual rules | Mostly historical-current | Useful design reference, not evidence that runtime UI matches it. Should be separated from verified UI behavior. |
| `FACE_RECOGNITION.md` | Future face-recognition design | Current as future-only | Correctly outside MVP; must remain clearly non-runtime. |
| `IMPORT_PIPELINE.md` | Folder/iPhone import architecture | Partly current | Strong pipeline detail, but must state selection gap, stale-session risk, and non-atomic final move/DB boundary. |
| `IPHONE_USB_MANUAL_TESTING.md` | Hardware validation checklist | Current but evidence-sensitive | Correctly requires hardware. Historical results should be distinguished from repeatable current evidence. |
| `KNOWN_LIMITATIONS.md` | Release limitations | Mostly current | Honestly limits real-device coverage to one historical iPhone, but does not list missing per-item selection or stale actionable scan state. |
| `LICENSES.md` | Dependency/license inventory | Current | No major product contradiction found. |
| `LIVE_PHOTOS.md` | Pairing model and limitations | Current | Correctly describes pairing/preservation rather than full playback. |
| `MAIN_PAGE_DESIGN.md` | Dashboard design history/specification | Historical-current | Records prior design passes. It does not prove the actual current WPF UI and should be labeled as design intent. |
| `MVP_ACCEPTANCE_CHECKLIST.md` | MVP/RC checklist | Stale and contradictory | Says real-iPhone validation was not performed and reports an older RC status, conflicting with later H44 QA claims. |
| `MVP_SCOPE.md` | MVP boundary | Mostly current | Best product-boundary document; correctly covers explicit destination and multi-folder library. Some shell text still says iPhone is “coming later.” |
| `PERFORMANCE.md` | Performance budgets | Current as target | Targets are aspirational/best-effort, not proof of 50k usability. |
| `PRIVACY.md` | Full privacy/safety policy | Mostly current | Local-only/no telemetry direction is coherent. Must stay aligned with external-folder Trash behavior. |
| `PRIVACY_SUMMARY.md` | Short user-facing privacy summary | Stale | States imported originals live under internal `Originals`, contradicting explicit external iPhone destinations. |
| `PRODUCT.md` | Product definition | Stale in key areas | Defines only the internal library layout and says iPhone import is later in MVP; success criteria omit the current core iPhone flow. |
| `QA_RC1_REPORT.md` | Accumulated RC evidence | Mixed chronology; overclaims | Contains the key H44 15,405 historical evidence, but append-only sections and mojibake make current status ambiguous. A PASS statement is not justified by the unresolved blockers in this audit. |
| `ROADMAP.md` | Delivery chronology | Mostly current/history | Records H44 as fixed and validated. It should scope that claim to one historical device/run and point to raw evidence if retained. |
| `SEARCH.md` | Search/filter behavior | Current | Basic local search only; no semantic search claim. |
| `TECHNICAL_ARCHITECTURE.md` | System architecture | Partly current | Broadly maps implementation, but old internal-layout assumptions coexist with newer media roots and some implementation claims are stronger than verified runtime evidence. |
| `TESTING.md` | Test strategy and commands | Mostly honest/current | Correctly identifies fake WPD coverage and manual hardware checks. Normal scripts are not hardware-neutral when a phone is attached. |
| `THIRD_PARTY_NOTICES.md` | Third-party notices | Current | No major contradiction found. |
| `TROUBLESHOOTING.md` | User/operator recovery | Mostly current | H44 guidance exists; should add stale-session and selection limitations until fixed. |
| `USER_GUIDE.md` | End-user workflows | P0 stale | iPhone flow omits destination selection and per-item selection; wording can imply internal storage only. |
| `VIEWER.md` | Basic viewer scope | Current | Correctly limited; not an advanced playback/editor claim. |
| `installer/README.md` | Installer/package notes | Current as future/secondary | Portable package remains primary; installer/signing limitations are not hidden. |

### Documents to clean later

- Update first: `USER_GUIDE.md`, `QA_RC1_REPORT.md`, `MVP_ACCEPTANCE_CHECKLIST.md`, `KNOWN_LIMITATIONS.md`, `IMPORT_PIPELINE.md`.
- Then reconcile: `PRODUCT.md`, `MVP_SCOPE.md`, `TECHNICAL_ARCHITECTURE.md`, `DATA_MODEL.md`, `PRIVACY_SUMMARY.md`.
- Label/archive as history: `CODEX_TASKS.md` and dated sections of `ROADMAP.md`/`MAIN_PAGE_DESIGN.md`.
- Do not merge `PRIVACY.md` with `PRIVACY_SUMMARY.md`; instead make the summary accurately link to the full policy.
- Split `QA_RC1_REPORT.md` later into immutable run evidence and a single current RC status page. Its current append-only form obscures which conclusion is authoritative.

## 5. Product Direction Consistency

### Where product direction is coherent

- The code and privacy documents are local-first and do not require an account, cloud, or telemetry upload.
- Scan and count paths are read-only with respect to iPhone media. Transfer opens a WPD source stream for reading and writes a staging file; no source delete operation was found.
- Folder import stages, hashes, and preserves source files.
- Duplicate skipping is user-controlled and defaults to the recommended safe behavior; disabling it creates another asset rather than deleting anything.
- Library Folders are persisted, can be made default, and can be deactivated without deleting the external directory.
- The UI requires an existing iPhone destination before import becomes enabled and explains that the destination is added to Pearl Photos.
- External-folder originals are protected from permanent deletion by the Trash service; permanent delete removes a managed original only for internal storage.
- Faces, OCR, semantic search, cloud sync, editor, companion app, and libimobiledevice remain future-only or absent.

### Where product direction is contradicted

- The Desktop iPhone UI has no candidate selection state. `Import New/Unknown` imports all pending New/Unknown session items, contradicting “only selected items.”
- `USER_GUIDE.md` does not instruct users to choose an explicit destination before iPhone import.
- `PRODUCT.md` and `PRIVACY_SUMMARY.md` still imply one internal `Originals` location.
- Adding a Library Folder in Desktop registers it but does not index existing files through the same UI; the product meaning of “add to library” is therefore incomplete.
- Desktop starts import directly without a final confirmation summarizing selection, destination, and duplicate policy.
- The “Recently Added” navigation item routes to a Recent Imports view, which is related but not semantically identical.

### Unresolved product decisions

1. Whether Library Folders represent managed import destinations, indexed external source folders, or both. Current implementation supports both concepts unevenly.
2. Whether permanent delete should ever delete a file in a user-selected external destination. Current code protects external files, which is safest, but docs must make this explicit.
3. How candidate selection persists between scan, restart, and import.
4. Whether a failed fresh scan must invalidate the previous session immediately. For user trust, it should.
5. Whether imported media in external destinations are “managed originals” or references to user-owned files; backup, Trash, and missing-folder behavior depend on this distinction.

## 6. Architecture and Code Map

| Area | Main implementation | Actual behavior and assumptions | Risks / evidence gap |
|---|---|---|---|
| Core domain | `PearlPhotos.Core` models for assets, imports, iPhone, catalog, settings, Live Photos | Shared contracts; no platform APIs | Some models carry both old relative-path and new library-folder semantics. |
| SQLite/migrations | `SqliteMigrationRunner`, migrations `001`-`005` | WAL/busy timeout, sequential migration, pre-migration safety in app startup | Migration 005 backfills existing assets to internal originals; unofficial external historical data could be misclassified. |
| Library layout | `LibraryPaths`, `AssetFileLayoutService` | Internal DB, staging, thumbnails, sidecars, diagnostics and internal originals | Internal layout remains a strong default assumption in older code/docs. |
| Library Folders | `LibraryFolderService`, repository, migration 005 | Register/default/deactivate folders; external absolute roots supported | Desktop add does not automatically index; offline/missing folder UX is limited. |
| Path resolution | `AssetOriginalPathResolver` | Resolves internal or registered external roots and checks containment | Correctness depends on accurate migrated `library_folder_id` and storage kind. |
| Folder import | scanner/planner/executor in `PearlPhotos.Import` | Copies source to staging, SHA-256, duplicate policy, final internal original, DB/sidecar/jobs | Import destination remains internal; external folder registration is a separate indexing concept. |
| External indexing | `LibraryFolderIndexer` | Indexes registered folder files without copying originals | UI does not expose the full rescan/index workflow. |
| iPhone detection | `IIPhoneDeviceDetector`, `WindowsIPhoneDeviceDetector` | WMI/PnP best-effort detection, redacted IDs | Tests include a real detector path; hardware behavior remains environment-specific. |
| iPhone scan | `WindowsIPhoneMediaScanner`, WPD enumerators, planner | Fresh helper process, candidate mapping, session/item persistence, no media copy | Depth/HRESULT truncation can be reported Completed; stale prior session remains actionable after failure. |
| WPD enumeration | `WpdIPhoneMediaEnumerator`, `WpdPortableDeviceApi` | Iterative recursive traversal; `Next(1)` loop; extension fallback; unlimited item default | Max depth 12; nonzero `Next` HRESULT silently ends enumeration; completeness not always propagated. |
| Shell diagnostics | Shell media enumerator/backend | Explorer namespace fallback/counting where available | Max depth 10 can truncate without explicit Partial; COM/Shell behavior is environment-sensitive. |
| PhotoImport diagnostics | Windows PhotoImport probe/backend | Capability spike/diagnostic fallback | Not proven as a reliable primary unpackaged WPF backend. |
| Scan process isolation | `IPhoneWpdHelperProcessService`, JSON CLI commands | Device work occurs in child CLI with timeout and JSON result | Process timeout is safer than UI lockup, but scan/import state cleanup is incomplete. |
| Scan sessions/cache | import session repositories and Desktop coordinator/view model | Each fresh scan creates a new planned session | Old session stays in memory/actionable on failed scan; historical sessions remain listed. |
| iPhone selection | candidate rows and import session items | All New/Unknown planned items execute | No per-item UI/model selection; product requirement is not implemented. |
| iPhone destination | Desktop chooser, `LibraryFolderService`, import options | Required existing folder; registered and propagated into helper/executor/layout | Static path looks correct, but needs real selected-import proof; no final confirmation. |
| Staging/hash/dedupe | `IPhoneImportExecutor`, transfer service, hash repository | Read stream to staging, size verification, SHA-256, skip/allow exact duplicate | Heuristic LikelyExisting is not exact dedupe, correctly. Final move occurs before all DB/sidecar/job writes. |
| Final asset commit | `AssetFileLayoutService`, repositories, sidecar/jobs | Moves staged file to destination, then creates records and jobs | DB failure after move can leave an orphan destination file while item fails. |
| Thumbnails/jobs | Media services, Worker job queue/handlers | Background small/medium thumbnails and retry handling | Codec/platform failures are expected; large import backlog and UI delay remain performance risks. |
| Metadata | ExifTool optional parser plus built-in paths | Local extraction, tolerant missing external tool | Behavior differs by installed ExifTool/codecs; docs must avoid instant/full metadata claims. |
| Live Photos | repository, pairing service/job, catalog projection | Confidence-based still+motion logical pair; physical assets preserved | Pairing is heuristic without identifiers; playback remains placeholder. |
| Catalog | SQLite catalog/read models | Bounded `limit/offset`; Desktop page size 200 and Load More | Search with leading wildcard may not use filename indexes efficiently at scale. |
| Viewer | `ViewerWindow`, media/view models | Basic supported preview/navigation | Not an advanced video/live-photo engine. |
| Search/favorites | catalog query/filter and mutations | Local filename/metadata filters and favorite state | No OCR, face, or semantic search. |
| Trash/restore | Trash service/repositories | Soft-delete and restore; internal managed originals can be permanently deleted | External-file policy is safer than some docs imply; must be explicitly communicated. |
| Backup/health | backup and library health services | DB backup and structural checks | External media roots cannot be fully backed up by a DB-only backup. |
| Diagnostics | local diagnostic repository/export and summaries | Local logs, redacted identifiers | QA claims still rely on prose summaries rather than tracked raw evidence. |
| Desktop | `MainWindow.xaml`, `LibraryShellViewModel`, coordinator, viewer | Single WPF shell with navigation and helper-process operations | View-model tests do not prove pixel/UI interaction or hardware flows. |
| CLI | `PearlPhotos.App/Program.cs` | Large command surface for library/import/device/QA operations | Composition root is large; CLI and Desktop share core services but differ in orchestration/timeouts. |
| Build/release | PowerShell scripts, portable publish, package/verify/smoke | Repeatable local packaging | Release smoke can pass without proving the large-iPhone workflow. |

## 7. iPhone Scan and Import Static Audit

### Confirmed cause of the old 221 result

The confirmed cause is a hidden 250-object traversal budget, not a 221-media cap. Before commit `fc0ea1d`, both:

- `src/PearlPhotos.Import/IPhone/Wpd/WpdIPhoneMediaEnumerator.cs`
- `src/PearlPhotos.Import/IPhone/WindowsIPhoneMediaEnumerator.cs`

defined `DefaultMaxItems = 250` and clamped the constructor value with `Math.Max(1, maxItems)`. The object budget included storage objects, folders, and non-media objects. After those objects were consumed and media filtering was applied, the observed candidate result was around 221.

Commit `fc0ea1d` changed the default to `0` (unlimited), changed clamping to permit zero, and applies the stop condition only when the configured limit is positive. No remaining literal 221 limit was found.

### Corrected path and Desktop relationship

Desktop does use the corrected normal path:

`LibraryShellViewModel` -> `DesktopLibraryCoordinator.ScanIPhoneMediaAsync` -> `IPhoneWpdHelperProcessService.ScanAsync` -> CLI `--scan-iphone-json` -> production scanner/WPD enumerator.

The Desktop coordinator passes an unlimited object limit by default and a 180-second scan timeout. Therefore the removed 250-object default is not reintroduced by the Desktop call path.

### Remaining completeness and status defects

- Direct WPD traversal still has `DefaultMaxDepth = 12`. Items below that depth are not visited, but this does not force a `Partial` status.
- Shell traversal uses a depth guard of 10 with the same status-honesty concern.
- `WpdPortableDeviceApi` repeatedly calls `IEnumPortableDeviceObjectIDs.Next(1)` until it is exhausted, so pagination itself is implemented. However, any nonzero HRESULT ends the loop without distinguishing expected exhaustion from an unexpected enumeration failure and without propagating an incomplete reason.
- Property-read failures are contained and traversal continues, which is good. Missing content metadata can still be classified by case-insensitive extension.
- Supported extension fallback covers JPG/JPEG, PNG, HEIC/HEIF, TIF/TIFF, MOV, MP4, and DNG.
- Explicit positive object-limit exhaustion is reported as `Partial`. Helper timeout is reported as timed out. Depth truncation and unexpected enumeration termination can still be mislabeled `Completed`.

### Stale scan-session behavior

The Scan action starts a fresh helper process and creates a new session when successful; it does not intentionally load a cached session as the new result. Nevertheless, the view model does not clear the previous candidate collection, session ID, and counts at the beginning of a new scan. Timeout, cancellation, and exception branches also do not fully invalidate them. Once busy state clears, import eligibility can become true again from the previous successful session if a destination still exists. Thus a failed fresh scan can leave a stale prior session actionable while the visible summary reports failure/timeout.

### Import selection, destination, and safety

- **Selected items only:** not implemented. Candidate rows have no selection property/control. The executor loads all pending New/Unknown items in the scan session.
- **Destination required:** yes in Desktop and executor. The destination must exist, is registered as a Library Folder, and is propagated through the helper options to final layout.
- **Scan copies zero media files:** yes by static code inspection. It writes database planning/session data only.
- **Staging first:** yes. Transfer streams into the session staging area, verifies non-empty/expected size, and hashes staged bytes before final placement.
- **iPhone source modification:** no source write/delete path was found. WPD transfer requests a read stream.
- **Destination ignored:** no direct path was found in the normal Desktop helper flow. The selected folder reaches `AssetFileLayoutService`. This remains unverified on the original large device.
- **Failure boundary:** moving the staged file precedes all database, sidecar, and job writes. A later failure can leave an orphan file in the destination. It does not alter the source iPhone, but it weakens transactional/report guarantees.

### Explicit answers

1. **Why 221?** A 250-object WPD traversal budget counted folders/non-media before candidate filtering, leaving about 221 media candidates.
2. **Where was the limit?** In the two enumerator classes named above, as `DefaultMaxItems = 250` plus constructor clamping.
3. **Removed from all paths?** The low default is removed from the production WPD/normal Desktop path. Explicit diagnostic limits remain by design. Independent depth guards remain and can still limit completeness.
4. **Does Desktop use the fixed path?** Yes, through the JSON helper and normal scanner with an unlimited item budget.
5. **Can Desktop show/use stale results?** Yes. It performs a fresh attempt, but a failed attempt does not reliably invalidate the old actionable session/candidates.
6. **Can Partial/TimedOut appear Completed?** Explicit timeout/positive item limit is handled, but depth truncation or unexpected WPD enumeration termination can still produce an apparently completed result.
7. **What is fake-test confirmed?** Multi-page `Next` traversal, fake 10k tree, multiple DCIM folders, extension mapping, explicit limit partial status, property failures, fake stream transfer, staging/hash/duplicate paths, and view-model states.
8. **What is historical real-run confirmed?** `QA_RC1_REPORT.md` records WPD enumeration of 15,402 candidates and a normal scan of 15,405 candidates on the original large iPhone after H44.
9. **Where is that evidence?** In tracked prose in `docs/QA_RC1_REPORT.md`, with summaries in `ROADMAP.md`/`KNOWN_LIMITATIONS.md`. No tracked raw command output/log was found.
10. **What remains unverified?** Repeatability, Explorer-count parity, deep-tree completeness, disconnect/timeout honesty, Desktop stale-state safety, selected-only import, destination propagation under real transfer, and post-import source immutability on the original device.
11. **What must be checked later on the original large iPhone?** Fresh CLI and Desktop counts/status/backend; Explorer-visible comparison; no stale session after failure; explicit selection; explicit destination; a small disposable import; destination files/hash/assets/jobs; and unchanged source files.
12. **RC-ready?** No. Scan has useful historical evidence, but status honesty and stale state remain; import violates selected-only product semantics and lacks sufficient reproducible hardware evidence.

No iPhone/WPD/Shell/PhotoImport command was run during this audit. The currently connected different iPhone was not used as evidence.

## 8. Desktop UI Static Audit

This section is based on XAML, view-model, command, and coordinator inspection only. The app was not navigated interactively in this audit because the requested scope prioritized static safety and prohibited any device interaction.

| Screen | Static finding |
|---|---|
| Home | Exists, has distinct active navigation, hero and recent grid; bounded catalog loading is used. |
| All Photos | Exists and is distinct from Home; anchors/loads catalog rather than selecting Home. |
| Recently Added | Navigation exists, but routes to a Recent Imports-oriented view; wording is potentially misleading. |
| iPhone Import | Shows detection/scan summary, backend, fresh/status data, destination chooser, counts, candidates, duplicate option, and import report. It has no per-item selection and no final confirmation. |
| Folder Import | Exists and invokes the staged folder import pipeline with duplicate option. |
| Settings/Preferences | Exists with local settings and library-related controls. Some older product copy remains. |
| Library Folders | Lists roots, default state, add/remove actions. Remove confirmation says disk files remain. Adding a folder does not expose the full index/rescan action in the same flow. |
| Trash | Exists with restore/permanent-delete controls and confirmation. Copy states that external/source files are protected; storage code supports that claim. |
| Diagnostics/Health | Exists with diagnostics, jobs, health/backup/performance summaries. |
| Viewer | Separate `ViewerWindow` exists for basic viewing; it is not a full video/Live Photo editor/player. |

The UI exposes disabled placeholders for People, Places, Albums, and Duplicates. That is acceptable only if clearly presented as unavailable. The strongest trust issue is not visual polish: the iPhone page presents candidates but does not let the user choose them, while current product direction requires selected-only import. The destination is visible and required, but the import action does not present a final “items + destination + duplicate policy” confirmation.

## 9. Test and QA Audit

### Commands and counts

- `scripts/build.ps1`: passed; all ten projects built with 0 warnings and 0 errors.
- `dotnet test ... --list-tests`: 298 tests discovered.
- Safe filtered test run excluding test names/classes containing `IPhone` or `Wpd`: 233 passed, 0 failed, 0 skipped in 43.6 seconds.
- Full `scripts/test.ps1`: skipped because the suite includes the production Windows iPhone detector and CLI detect/scan/count-compare paths that could query the attached unrelated iPhone.
- `scripts/smoke.ps1`: skipped because it directly invokes iPhone detect, WPD dump/scan, normal scan, and conditional import commands.
- Publish/package/release/performance scripts: skipped as outside this audit and unnecessary after build/safe tests; some release smoke paths also include device commands.

### What tests cover well

- Schema migrations, repositories, duplicate-hash behavior, Trash, backup/health and library locking.
- Folder staging/hash/deduplication and source preservation.
- Fake iPhone scan/planning/transfer/import error modes.
- WPD fake 10k traversal, multiple DCIM folders, repeated `Next`, property failures, explicit object-limit partial behavior, and fake resource streams.
- Catalog paging, search/filter/favorite state, Live Photo pairing and background job behavior.
- Desktop view-model states and command eligibility through fakes.

### What remains fake-only or unproven

- 10k WPD tree traversal is fake-only and does not exercise real COM/device behavior.
- The safe test run does not prove real detection, Shell namespace behavior, PhotoImport behavior, WPD transfer, cable disconnects, or iCloud placeholders.
- View-model tests do not prove actual WPF navigation, binding, focus, or user comprehension.
- No automated test proves user-selected-only iPhone import because that capability does not exist.
- No automated test proves a failed fresh scan invalidates old import state; static inspection shows it does not.
- Release smoke can pass with no device or a small device while the large-device workflow is incomplete.

### Missing tests

**P0:** depth/error truncation must force Partial; failed/timeout fresh scan must clear import eligibility; only explicitly selected items are persisted/executed; destination must survive helper serialization; final commit failure must reconcile or report an orphan destination file.

**P1:** offline Library Folder behavior; migration 005 with mixed legacy roots; real UI navigation/bindings; large candidate-list responsiveness; long video transfer beyond helper timeout; codec-specific thumbnail backlog behavior.

`QA_RC1_REPORT.md` is useful as a historical run log, but its final readiness claims are not currently honest enough because they do not account for the blockers identified above and are not backed by tracked raw hardware output.

## 10. Stale / Wrong / Risky Documentation Statements

| Priority | File / section | Problematic claim | Why risky; current direction and evidence |
|---|---|---|---|
| P0 | `USER_GUIDE.md` / iPhone import | Describes refresh/scan/import without explicit destination or item selection | Destination is required in code; selection is absent. Guide masks both a requirement and a blocker. |
| P0 | `QA_RC1_REPORT.md` / RC status | Presents RC pass/readiness after historical H44 run | One historical device run does not cover stale session, incomplete status, or selected-only import. Current status is blocked. |
| P0 | `MVP_ACCEPTANCE_CHECKLIST.md` / hardware status | Says real-iPhone validation was not performed and carries an older RC conclusion | Contradicts later H44 report; two authoritative-looking docs disagree. |
| P0 | `ROADMAP.md` / H44 | “Fixed/validated” can be read as universal scan completeness | Evidence is one historical device/run and fake tests; no tracked raw output. Scope the claim. |
| P1 | `PRODUCT.md` / primary jobs | Says iPhone import is later in MVP | iPhone pipeline exists and is core now; current blockers should replace future wording. |
| P1 | `PRODUCT.md` / library definition | Describes one internal `Originals` location | Current product supports registered external destinations/media roots. |
| P1 | `PRIVACY_SUMMARY.md` | Says imported originals are under internal `Originals` | Explicit iPhone destinations can be external Library Folders. |
| P1 | `IMPORT_PIPELINE.md` / iPhone execution | Implies planned candidates are ready for import | The UI imports all New/Unknown; selected-only semantics are not implemented. |
| P1 | `KNOWN_LIMITATIONS.md` | Omits stale actionable scan state and missing selection | These are release-blocking trust/behavior limitations, not cosmetic gaps. |
| P1 | `TECHNICAL_ARCHITECTURE.md` / WPD completion | Architecture can be read as complete traversal | Max-depth and unexpected HRESULT termination are not always reflected as Partial. |
| P1 | `DATA_MODEL.md` / media roots | Does not fully communicate migration/backfill assumptions | Migration 005 maps old assets to internal originals; mixed legacy states need explicit caution. |
| P1 | `TROUBLESHOOTING.md` | Low-count guidance focuses on device/backend | A failed fresh scan can also leave old actionable session state; users need that warning until fixed. |
| P1 | `USER_GUIDE.md` / Library Folders | Adding a folder implies library inclusion | Desktop registers it but existing media indexing still needs a separate CLI rescan. |
| P2 | `CODEX_TASKS.md` | Historical task checklist looks current | Label/archive as historical to avoid future agents treating it as product truth. |
| P2 | `MAIN_PAGE_DESIGN.md` | Design decisions can be read as verified UI state | It records intent/history, not runtime inspection. |
| P2 | `QA_RC1_REPORT.md` formatting | Append-only mixed chronology and mojibake headings | Makes current conclusions hard to identify and undermines auditability. |

## 11. Risk Register

| Severity | Risk | Evidence | Impact / probability | Next action | RC blocker |
|---|---|---|---|---|---|
| P0 | iPhone scan can report incomplete traversal as Completed | Depth guards and unpropagated unexpected enumeration termination | High trust impact; medium probability on unusual trees/device failures | Propagate termination reasons and require exhaustive completion for `Completed` | Yes |
| P0 | Stale scan remains actionable after failed fresh scan | View model retains old session/candidates on timeout/error | Wrong files/session may be imported; medium probability | Clear/invalidate session and disable import before every fresh scan | Yes |
| P0 | iPhone import is not selected-only | No selection model/control; executor loads all pending New/Unknown | Direct contradiction of product model; certain | Implement explicit selection persisted into execution plan | Yes |
| P0 | RC evidence/claims are not reproducible enough | H44 result is tracked prose only; QA docs conflict | False readiness and future-task drift; high probability | Capture raw sanitized evidence on original large phone and reconcile QA docs | Yes |
| P1 | Destination file can become orphaned after final move | File move precedes all DB/sidecar/job writes | Library/file mismatch; low-medium probability, high impact | Add recoverable commit protocol/reconciliation diagnostic | Potentially |
| P1 | CLI/Desktop orchestration mismatch | Different process/timeouts and state handling | Bugs may reproduce in one surface only | Contract tests for helper payload/result and equivalent behavior | No, after P0 fixed |
| P1 | Library Folders migration misclassifies legacy paths | Migration 005 backfill assumes internal originals | Missing/broken assets in edge-case upgraded libraries | Migration fixture with mixed legacy paths and explicit repair plan | Potentially |
| P1 | External permanent-delete policy unclear | Code protects external originals; docs are inconsistent | User surprise or unsafe future change | Freeze policy and document/test it end-to-end | Potentially |
| P1 | Destination propagation lacks hardware proof | Static code path is correct; original-device transfer not reverified here | Files may land unexpectedly if serialization/runtime differs | Limited selected import on original device into disposable explicit folder | Yes until core flow proven |
| P1 | Missing/offline Library Folders | Path resolver depends on available root; limited UX | Broken thumbnails/viewer and confusing status | Add read-only health/status UX and tests later | No |
| P1 | Fake tests create false confidence | 10k WPD and transfer suites use fakes | Real COM/device failures escape CI; high probability | Keep fake tests, add controlled manual evidence gate | Yes for RC proof |
| P1 | Performance with 10k+ candidates | Large fake DB exists; real WPD/UI list not fully measured | Long scan/render and timeouts | Measure original large phone and candidate UI with sanitized timings | Potentially |
| P1 | Thumbnail backlog/codecs | Background jobs and optional codecs | Delayed/failed previews; medium probability | Measure queue and document supported fallbacks | No |
| P1 | UI trust and confirmation | Import starts without final selection/destination summary | User cannot confidently predict action | Add confirmation after selection semantics are fixed | Yes as part of import trust |
| P1 | Source-folder safety semantics | Folder registration/index/import concepts overlap | Future code may copy/delete unexpectedly | Define managed destination vs indexed source in product docs/models | Potentially |
| P2 | Search scale | Leading wildcard may bypass indexes | Slow 50k+ search; medium probability | Query-plan benchmark and FTS decision after RC blockers | No |
| P2 | Navigation wording | Recently Added routes to Recent Imports | Confusion, low safety impact | Rename or split after core workflow | No |

## 12. Recommended Next Steps

### Recommended H46: iPhone Import Selection and Scan Truthfulness Gate

1. Add explicit candidate selection in model, Desktop UI, persisted session items, helper payload, and executor.
2. Import only selected New/Unknown items; no implicit bulk import.
3. Clear and invalidate previous scan state before a fresh scan and on timeout/cancel/failure.
4. Propagate WPD/Shell termination reasons: exhausted, timeout, cancellation, depth limit, item limit, device error, enumeration HRESULT.
5. Permit `Completed` only when enumeration is demonstrably exhausted.
6. Keep explicit destination mandatory and add a final confirmation showing selected count, destination, and duplicate policy.
7. Add P0 tests without touching hardware.

### Recommended H47: Original Large-iPhone Evidence and Documentation Reconciliation

1. Reconnect the original large iPhone only when the user chooses.
2. Capture sanitized raw outputs for Explorer-visible count, count comparison, direct WPD, normal CLI, and Desktop fresh scan.
3. Exercise timeout/disconnect and prove stale state cannot be imported.
4. Import a very small, explicitly selected disposable set to an explicit destination.
5. Verify destination files, staged SHA-256, DB/assets/jobs, duplicate policy, and unchanged source media.
6. Commit a dated evidence report, then reconcile `QA_RC1_REPORT`, acceptance checklist, known limitations, user guide, product, architecture, and pipeline docs in that order.

### Parallel work allowed

- Write migration/path-resolution fixtures and offline-folder tests.
- Improve evidence capture tooling without invoking hardware.
- Clarify the managed-destination versus indexed-source product decision with the user.
- Prepare documentation diffs, but do not publish RC claims before H47 evidence.

### Work to block

- No new post-MVP feature work, UI redesign, cloud, OCR, faces, semantic search, editor, or new iPhone backend before P0 import trust issues are resolved.
- Do not treat the currently connected smaller iPhone as validation of the historical large-device issue.
- Do not mark RC pass from fake-tree tests or no-device smoke.

## 13. Commands Run and Results

| Command / inspection | Result |
|---|---|
| `git status --short` | Clean at audit start. |
| `git branch --show-current` | `master`. |
| `git rev-parse HEAD` | `fc0ea1df0828a9f57f438a056adaf75fed198755`. |
| Git log/diff inspection around H44 and recent commits | Located WPD limit fix, Library Folders, destination, UI, and packaging history. |
| Repository/file-size/source inventory with PowerShell and `rg --files` | Mapped projects, docs, scripts, generated folders and large tracked files. |
| `rg --files -g '*.md'` plus complete reads | 26 Markdown files found and read. |
| Targeted `rg`/source reads across Core, Storage, Import, Desktop, CLI, scripts and tests | Produced architecture, iPhone, UI, and QA findings above. |
| `scripts/build.ps1` | PASS: 10 projects, 0 warnings, 0 errors, about 3.19 seconds. |
| `dotnet test ... --list-tests` | 298 tests discovered. |
| Safe filtered `dotnet test` excluding `IPhone` and `Wpd` test names/classes | PASS: 233 passed, 0 failed, 0 skipped, 43.6 seconds. |

### Commands deliberately skipped

- `scripts/test.ps1`: includes production iPhone detector and CLI device scan/count tests; could access the unrelated connected iPhone.
- `scripts/smoke.ps1`: directly calls iPhone detection, WPD dump/scan, normal scan, and conditional import.
- All `--detect-iphones`, `--iphone-count-compare`, `--iphone-wpd-*`, `--iphone-shell-*`, `--iphone-photoimport-*`, `--scan-iphone`, and `--import-iphone` commands: explicitly prohibited for the connected device.
- Desktop interactive device validation: not performed; no Scan or Import action was clicked.
- Publish/package/release/performance scripts: not needed for a static audit, potentially include device smoke, and were explicitly excluded from the requested short safe command set.

No user media was imported, copied, moved, or deleted during this audit.

## 14. Current RC Status

**RC BLOCKED**

Blocking reasons:

1. iPhone import does not implement user-selected-only items.
2. A failed fresh Desktop scan can leave an older session actionable.
3. WPD/Shell depth or enumeration-error truncation can be reported as Completed.
4. The core real-device workflow is supported by one historical prose record rather than current reproducible tracked evidence, while QA documents disagree.
5. Destination propagation and source immutability are statically well designed but not sufficiently proven in the required end-to-end original large-iPhone workflow.

## 15. What Must Not Be Done Next

- Do not add post-MVP features before the P0 scan/import trust issues are fixed.
- Do not claim that 15,405 is newly verified; it is historical evidence from `QA_RC1_REPORT.md`.
- Do not use the currently connected different iPhone to prove or disprove the old 221 issue.
- Do not paper over stale scan state with documentation or UI copy.
- Do not broaden to a new iPhone backend until the current WPD completion contract is honest.
- Do not permit import without explicit item selection, explicit destination, and a truthful fresh-scan state.
- Do not change external-folder deletion semantics without a confirmed product decision and safety tests.
- Do not update RC status to PASS until H46 is complete and H47 captures reproducible original-device evidence.

## H46 Follow-up Status

H46 addresses the audit's code-level P0 findings with persisted explicit selection, selected-only import, final confirmation, stale-session invalidation, truthful termination reasons, partial-scan acknowledgement, and hardware-neutral default automation. These claims are covered by fake/integration tests only in H46. No connected iPhone was queried. The historical 15,405-candidate result remains historical evidence, and RC remains blocked until the original large iPhone is revalidated in a dedicated later step.
