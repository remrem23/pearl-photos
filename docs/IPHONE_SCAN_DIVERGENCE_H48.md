# iPhone Scan Divergence H48

## Scope

H48 investigated the P0 difference between historical large-iPhone scans:

| Evidence | Candidates | Objects | Folders | Result |
|---|---:|---:|---:|---|
| H44 packaged scan | 15,405 | 16,779 | 107 | Completed / Exhausted |
| H47 CLI scan | 16,701 | 18,150 | 114 | Completed / Exhausted |
| H47 Desktop scans | 12,884 | 14,148 | 101 | Completed / Exhausted |

The original large iPhone was connected, unlocked, trusted, and kept awake. H48 performed scan/count operations only. It did not import, transfer, delete, rename, or modify device media.

## Root Cause

The historical `16,701` and `12,884` observations were not equivalent simultaneous CLI/Desktop experiments. They were scans at different times against different WPD snapshots exposed by Windows/iPhone.

H48 first ran the same pre-instrumentation CLI binary twice with Desktop closed. Both runs returned `12,884 / 14,148 / 101`. After instrumentation, four sequential runs through the CLI command-line and Desktop request-file paths all returned exactly the same counts and status. The actual Desktop UI then returned the same values.

The privacy-safe candidate-signature diff between the H47 `16,701` session and the H48 `12,884` session found:

- 3,803 signatures present only in H47;
- 0 signatures present only in H48;
- current candidates are therefore a strict subset of the earlier WPD-visible set;
- the 3,817 row difference versus 3,803 unique signatures is explained by repeated filename/size/date signatures.

This rules out a stable CLI-versus-Desktop persistence, paging, hydration, or filtering defect for the H48 snapshot. The external reason why Windows/iPhone stopped exposing those media entries remains **unverified**. Possible causes include device-side media availability, iCloud/local-original state, trust/catalog state, or Windows WPD caching. H48 does not claim which one occurred.

`Completed / Exhausted` now means Pearl exhausted the WPD object graph exposed to that invocation with the recorded options. It is not a claim that every item in the iPhone Photos application is physically available over USB.

## Fixed Layer

H48 removed ambiguity between invocation paths and made future divergence attributable:

- CLI and Desktop use one `IPhoneScanOptions.Default` contract: WPD, timeout 900 seconds, depth 12, no item/candidate cap, fresh scan.
- Desktop sends a versioned request file; it does not build an independent command-line option set.
- helper/desktop commit mismatches are rejected when build identities are available.
- a cross-process single-flight lock prevents concurrent WPD scans.
- migration 007 persists scan provenance with the scan session.
- compact helper stdout is not the candidate source of truth; Desktop hydrates the persisted session.
- provenance records enumerated, persisted, DB, helper JSON, hydrated, and visible counts.
- redacted per-container summaries and `--iphone-scan-session-diff` support privacy-safe comparisons.
- subtree truncation is not labelled Completed in container provenance.

## H48 Comparison

All runs used helper build `0.1.0-rc.1+30eaca9daa234124025ef439f8c684e9ef0759e8`.

| Run | Transport | Candidates | Objects | Folders | DB rows | Status | Elapsed |
|---|---|---:|---:|---:|---:|---|---:|
| CLI A | command line | 12,884 | 14,148 | 101 | 12,884 | Completed / Exhausted | 6,201 ms |
| Desktop-equivalent A | request file | 12,884 | 14,148 | 101 | 12,884 | Completed / Exhausted | 4,078 ms |
| CLI B | command line | 12,884 | 14,148 | 101 | 12,884 | Completed / Exhausted | 4,409 ms |
| Desktop-equivalent B | request file | 12,884 | 14,148 | 101 | 12,884 | Completed / Exhausted | 4,311 ms |
| Actual Desktop | request file | 12,884 | 14,148 | 101 | 12,884 | Completed / Exhausted | about 4 s |

The actual Desktop session was `c7accce1100d475eb722f097b36e4833`. The UI displayed WPD, helper build, request-file invocation, `persisted 12884`, `DB 12884`, `hydrated 12884`, and `visible 12884`. A running scan visibly showed read-only progress and elapsed time before completion.

## Per-Layer Count

| Layer | Count | Notes |
|---|---:|---|
| Enumerator produced | 12,884 | WPD traversal result |
| Repository persisted | 12,884 | planner batch |
| DB rows for session | 12,884 | authoritative candidate transport |
| Helper stdout candidates | 0 | compact by design after persistence |
| Desktop hydrated | 12,884 | unbounded session hydration |
| Desktop visible | 12,884 | no filter applied |

No candidates were lost between enumeration and Desktop display.

## Container And Extension Evidence

Each new H48 run recorded 102 privacy-safe container summaries (device root plus 101 traversed containers). All four runs matched on objects, folders, candidates, and extension totals. The legacy H47 `16,701` session predates container provenance, so an exact folder-hash diff is unavailable for it.

The H47-minus-H48 extension deltas were: HEIC 1,423; MOV 1,515; JPG 356; PNG 391; MP4 83; JPEG 47; AVIF 2. DNG was unchanged. This distribution supports a changed media-exposure snapshot rather than a single-extension filter regression.

## Evidence

Privacy-safe local evidence is under ignored `artifacts/audit-h48-scan-divergence/`, including four compact helper results, redacted run summaries, a comparison table, and the H47-versus-H48 redacted session diff. Raw filenames, media, serials, UDIDs, and raw WPD object IDs are not committed.

## Remaining Uncertainty

- Why Windows/iPhone exposed 3,803 fewer unique media signatures later is unknown.
- H48 proves path convergence and truthful layer counts, not physical completeness against the iPhone Photos app.
- Broader iPhone/iOS/Windows combinations remain unverified.

## RC Decision

**RC PASS WITH KNOWN LIMITATIONS**

Equivalent fresh experiments converge, persisted count equals displayed count, helper/session provenance is explicit, and no hidden stale binary/session or paging loss was found. The remaining uncertainty is an external WPD availability limitation and must remain visible in release notes and troubleshooting.
