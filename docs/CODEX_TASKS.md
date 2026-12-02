# Codex Task Rules

Start with [CURRENT_STATUS.md](CURRENT_STATUS.md). These operating rules apply to any agent working on Pearl Photos. The original numbered MVP build plan is kept as history in [CODEX_TASKS_HISTORICAL_BACKLOG.md](CODEX_TASKS_HISTORICAL_BACKLOG.md); it is not a list of open tasks. Work is assigned per task; current status lives in [ROADMAP.md](ROADMAP.md).

## Operating Rules

Future Codex work on Pearl Photos must protect the product boundaries in these docs.

Codex must:

- Read [CURRENT_STATUS.md](CURRENT_STATUS.md) and the relevant docs before changing product, architecture, import, storage, privacy, license, design, or testing behavior.
- Never delete, move, rename or overwrite originals automatically; indexing, metadata and thumbnails only read media.
- Keep the Beta focused on a safe local library, import and browsing ([MVP_SCOPE.md](MVP_SCOPE.md)).
- Avoid adding out-of-scope features as hidden scaffolding.
- Preserve originals and source files.
- Perform a license and model-policy check before any ML or faces task.
- Prefer small, reviewable commits.
- Run the available checks before committing, and `scripts/run-local-verification.ps1` (Full profile) before a merge; see [TESTING.md](TESTING.md#before-merging-local-quality-gate).
- Report blockers clearly.

Codex must not:

- Add cloud sync, accounts, online AI, face recognition, OCR, semantic search, object detection, map, photo editor, social sharing, or auto-delete duplicates in the Beta.
- Add a dependency without license review.
- Add a model without model license review.
- Add ML models, ONNX Runtime, face recognition code, face database migrations, People UI, or background face jobs unless the task explicitly allows that implementation.
- Add random binaries.
- Upload user media, hashes, thumbnails, metadata, diagnostics, or logs.

## Required Task Ending

Every future Codex task must end with all three items:

```text
Checks:
- <commands run and results>

Smoke test:
- <manual or automated smoke result>

Git commit:
- <commit hash and message, or explicit blocker>
```

If a task cannot run checks, cannot smoke test, or cannot commit, the ending must still include the item with a concrete blocker.
