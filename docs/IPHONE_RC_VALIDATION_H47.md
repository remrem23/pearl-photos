# iPhone RC Validation H47

> Superseded for scan-count divergence by `IPHONE_SCAN_DIVERGENCE_H48.md`. H47 remains the historical selected-import safety record; its `16,701` versus `12,884` comparison was not a simultaneous same-snapshot experiment.

## Scope And Evidence Boundary

H47 validated the selected-import flow on the original large iPhone referenced by the earlier H44/H45 work. The device was connected, unlocked, trusted, and visible to Windows. Validation used a small, explicitly selected sample; it did not bulk-import the device. Personal filenames, media, and raw device identifiers are excluded from this document and from version control.

This report distinguishes three evidence classes:

- **Historical H44 evidence:** one packaged scan reported 15,405 candidates after removal of the old traversal cap.
- **H46 fake evidence:** hardware-neutral tests proved persisted selection, selected-only execution, stale-session invalidation, truthful termination mapping, and batch behavior.
- **New H47 hardware evidence:** fresh WPD enumeration, actual Desktop state, cancel-before-import, and a controlled three-item selected import to an empty external destination.

Privacy-safe raw summaries are stored under ignored `artifacts/audit-h47-iphone/`. They are local evidence and are not committed.

## Defects Found During Validation

H47 found and corrected four concrete defects before the real selected import was accepted:

1. **Large selected-ID transport used the Windows command line.** About 1,000 IDs already exceeded the 32,767-character Windows command-line limit. Desktop now writes a bounded versioned JSON request file, passes only its path to the helper, and deletes it in `finally`.
2. **WPD functional objects were not traversed.** The iPhone exposed `Internal Storage` as a WPD functional object, not a folder content type. Child traversal now treats functional objects as containers.
3. **Desktop trusted compact helper stdout as the candidate payload.** The helper intentionally omits large candidate arrays after persistence, so Desktop displayed zero candidates while the session contained 12,884 rows. Desktop now hydrates candidates from the persisted scan session.
4. **A running scan lacked reliable visible progress.** The iPhone Import page now shows an indeterminate progress bar, elapsed read-only scan text, disabled Scan, and enabled Cancel while the helper is running.

## Selected-ID Transport Measurements

| Selected IDs | Old command-line characters | Request JSON bytes | New command line | Result |
|---:|---:|---:|---:|---|
| 100 | 3,307 | 3,830 | about 128 | Old path fits |
| 1,000 | 33,007 | 35,330 | about 128 | Old path overflows |
| 10,000 | 330,007 | 350,330 | about 128 | Old path impossible |
| 15,405 | 508,372 | 539,505 | about 128 | Old path impossible |

An integration test invokes the helper summary boundary with 10,000 selected IDs through the request-file contract. Logs do not print the ID array.

## Fresh Scan Results

### CLI fresh scan

After the WPD functional-object fix, a fresh helper scan completed with:

- backend: WPD
- status: Completed
- termination: Exhausted
- candidates: 16,701
- objects visited: 18,150
- folders visited: 114
- selected: 0
- elapsed: about 3.8 seconds on the warm pass

### Desktop fresh scans

The corrected Desktop path repeatedly completed with:

- backend: WPD
- status: Completed
- termination: Exhausted
- candidates: 12,884
- objects visited: 14,148
- folders visited: 101
- selected: 0
- elapsed: about 4-5 seconds on warm passes

The first accepted selected-import session was `02c4511f5162427884e7208970fcad29`. Post-import read-only scans created new sessions and returned the same 12,884 candidates. The latest validation session was `5533409030114cb69f23aed4c31a6b76`.

## Count Difference And Completeness Assessment

The new counts do not match each other or the historical H44 count:

| Evidence | Candidate count | Objects | Folders | Status |
|---|---:|---:|---:|---|
| Historical H44 packaged scan | 15,405 | 16,779 | 107 | Completed / Exhausted |
| H47 CLI fresh scan | 16,701 | 18,150 | 114 | Completed / Exhausted |
| H47 Desktop fresh scans | 12,884 | 14,148 | 101 | Completed / Exhausted |

All three results claim exhaustive traversal of the WPD snapshot they received, but the snapshots differ materially. The exact cause is **unverified**. Plausible causes include changing Windows/WPD exposure, device-side catalog availability, or a remaining path difference between helper invocations. H47 does not treat any one count as proof of complete physical-device media coverage.

This discrepancy is the remaining P0 RC blocker.

## Desktop Truthfulness And Progress

The actual published Desktop application was inspected during a real scan:

- a fresh scan immediately cleared the actionable session and selected count;
- the running state showed an indeterminate progress bar and elapsed text;
- the text explicitly said the scan was read-only and no files were copied;
- Scan was disabled and Cancel was enabled while running;
- the resulting session ID, backend, status, termination reason, count, and zero selection were visible;
- the candidate list was hydrated from the persisted session instead of helper stdout;
- bulk and row selection remained explicit; no candidate was selected automatically.

## Controlled Selected-Only Import

Destination: a new empty folder on drive `G:` dedicated to H47. The system drive was not used for the large-device test.

The sample contained exactly three explicitly selected eligible candidates. The confirmation dialog showed:

- selected items: 3
- explicit destination path
- destination registered: yes
- duplicate policy: Skip exact duplicates
- estimated size: 11.9 MB
- selected files will be copied
- the iPhone source will not be modified
- the destination remains part of the Pearl Photos library

The first confirmation was cancelled. Result: zero destination files and no import execution.

The same three-item sample was then confirmed. Result:

- processed selected items: 3
- imported: 2
- skipped exact duplicate: 1
- failed: 0
- destination files created: 2
- destination bytes: 2,285,532
- library asset count: 341 before, 343 after
- internal `G:\test\Originals` files written during validation: 0
- new orphan staging files: 0
- source candidate count before and after import: 12,884

The unselected device population was not transferred. No WPD delete, move, or rename operation exists in the import path; source resources are opened read-only.

## Automated Verification

The H47 tests cover:

- bounded request-file helper transport with 10,000 selected IDs;
- cleanup after helper success and failure;
- compact helper-result hydration from persisted scan rows;
- explicit selection and selected-only execution;
- destination and duplicate-policy propagation;
- live scan progress/cancel state;
- functional-object WPD traversal;
- fake partial, timeout, cancellation, crash, invalid JSON, depth-limit, and unexpected-enumeration-error behavior.

Normal tests and smoke remain hardware-neutral. Real-device behavior is still explicitly manual/opt-in.

## What Was Directly Verified

- real WPD enumeration on the large iPhone;
- truthful Completed/Exhausted display for each observed snapshot;
- current Desktop session/count/backend/status display;
- zero initial selection;
- visible scan progress and cancellation affordance;
- cancel-before-import causes no copy;
- selected-only three-item processing;
- explicit external destination propagation;
- staged SHA-256 duplicate policy;
- no new internal Originals or orphan Staging files;
- unchanged post-import candidate count for the accepted Desktop snapshot.

## What Remains Unverified

- why the same device exposed 16,701 candidates to one H47 helper scan but 12,884 to repeated Desktop scans;
- which count most closely matches the complete Explorer-visible DCIM set at those exact times;
- broader Windows/iPhone model and iOS-version compatibility;
- behavior when thousands of actual files, rather than IDs only, are imported in one operation;
- long-running transfer recovery beyond the current item-level safety model.

## Commands Run And Results

Hardware-neutral verification after the H47 changes:

- `scripts/build.ps1`: PASS, 0 warnings, 0 errors.
- `scripts/test.ps1`: PASS, 314 passed, 0 failed, 0 skipped.
- Test-result audit: 81 iPhone/WPD-named fake or integration-boundary results ran; no `Hardware`, `RealIPhone`, or `DeviceIntegration` test was included.
- `scripts/smoke.ps1`: PASS; its embedded suite also reported 314 passed and explicitly excluded physical-iPhone checks.
- `scripts/publish-dev.ps1`: PASS.
- `scripts/smoke-publish.ps1`: PASS; published Desktop and CLI smoke remained hardware-neutral.

The release packaging commands were intentionally not run. H47 permits `package-release.ps1`, `verify-release.ps1`, and `smoke-release.ps1` only after all real-device acceptance criteria pass. The unexplained 16,701-versus-12,884 scan-count discrepancy fails that gate, so producing another RC package would overstate readiness.

## RC Decision

**RC BLOCKED**

Selected import safety and UI truthfulness passed for a controlled sample, but scan completeness is not yet release-grade because exhaustive fresh scans of the same large device produced materially different object/folder/candidate counts. The next step must isolate the invocation-path difference and compare both paths against the same Explorer-visible snapshot before RC can advance.
