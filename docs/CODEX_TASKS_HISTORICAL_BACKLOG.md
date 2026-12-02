# Codex Task Backlog (Historical)

> **Historical record — superseded by the current implementation.** This is the original MVP build plan, kept unchanged as
> chronology. Do not treat these tasks as open work: several assumptions changed (folders are indexed in place instead of
> copied, thumbnails come from `ThumbnailService` and `Cache/Thumbnails/v3/` instead of jobs and `Cache/VideoStills/`, Pearl
> Light is the default theme). Current state: [CURRENT_STATUS.md](CURRENT_STATUS.md); agent rules: [CODEX_TASKS.md](CODEX_TASKS.md).

## Task 1: Create Solution And Project Skeleton

Create the .NET solution and required projects:

```text
PearlPhotos.App
PearlPhotos.Core
PearlPhotos.Storage
PearlPhotos.Import
PearlPhotos.Media
PearlPhotos.Workers
PearlPhotos.Indexing
PearlPhotos.Diagnostics
PearlPhotos.Tests
```

Acceptance:

- Solution restores.
- Projects reference only the layers they need.
- Test project can run one passing sanity test.
- No product feature is stubbed as cloud/account/AI.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Run `scripts/smoke.ps1` or document that no app shell exists yet.

Git commit:
- Commit with message `chore: create solution skeleton`.

## Task 2: Implement Library Folder Setup

Build library creation and validation services.

Acceptance:

- Creates required folders exactly:
  - `Originals/`
  - `Database/`
  - `Cache/`
  - `Cache/Thumbnails/`
  - `Cache/VideoStills/`
  - `Staging/`
  - `Logs/`
  - `Sidecars/`
  - `Trash/`
- Validates read/write access.
- Stores selected library path locally.
- Tests cover missing folder repair and invalid path errors.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Create a temporary library and verify folder structure.

Git commit:
- Commit with message `feat: add library folder setup`.

## Task 3: Add SQLite Storage And Migrations

Implement SQLite connection management and first schema migration.

Acceptance:

- Database is created at `Library/Database/library.sqlite`.
- `schema_migrations` tracks applied migrations.
- Initial schema covers assets, files, hashes, import sessions, metadata, cache, worker jobs, trash, diagnostics, and backups.
- Migration tests prove fresh create and repeat startup work.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Create a temporary library and confirm database plus migration row exists.

Git commit:
- Commit with message `feat: add sqlite storage and migrations`.

## Task 4: Implement Folder Import Pipeline

Implement scan, candidates, session, staging copy, verification, SHA-256, user-controlled duplicate skip, final move, asset record, metadata enqueue, thumbnail enqueue, item report.

Acceptance:

- Source files remain unchanged.
- Exact duplicate is skipped by SHA-256 by default, and can be imported as a separate asset when the user disables the skip option.
- Same filename with different bytes imports.
- Unsupported file is reported.
- Per-item failure does not stop the whole import.
- Import session counts match item statuses.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Import a local fixture folder with new files, an exact duplicate, and an unsupported file.

Git commit:
- Commit with message `feat: add folder import pipeline`.

## Task 5: Add Thumbnail And Video Still Workers

Implement durable worker jobs for generated media.

Acceptance:

- Photo thumbnails are written to `Cache/Thumbnails/`.
- Video stills are written to `Cache/VideoStills/` when supported.
- Missing cache can be rebuilt.
- Failed jobs appear in diagnostics.
- Grid query can show pending/ready/failed cache state.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Import fixtures and confirm generated cache files or clear failure states.

Git commit:
- Commit with message `feat: generate media previews`.

## Task 6: Build App Shell And Onboarding

Implement the Windows app shell using Pearl Glass Minimalism.

Acceptance:

- First run asks for library folder.
- Main navigation includes Library, Recent Imports, Trash, Diagnostics, and Settings.
- Default theme uses Graphite Glass tokens.
- No account, cloud, or AI entry points exist.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Launch app, create a library, and reach empty Library screen.

Git commit:
- Commit with message `feat: add app shell and onboarding`.

## Task 7: Build Grid, Viewer, And Metadata Panel

Implement photo grid, photo/video viewer, and basic metadata panel.

Acceptance:

- Grid loads active assets from SQLite.
- Trashed assets are excluded.
- Thumbnails do not shift layout when loaded.
- Photo viewer supports fit and zoom.
- Video viewer supports play, pause, scrub, and mute where platform supports playback.
- Metadata panel shows basic fields.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Import fixtures, browse grid, open photo, open video if fixture exists, and inspect metadata.

Git commit:
- Commit with message `feat: add library grid and viewer`.

## Task 8: Add Recent Imports

Implement import session list and report details.

Acceptance:

- Recent Imports shows sessions newest first.
- Session report shows imported, duplicate, unsupported, failed, and cancelled counts.
- Failed item details include stable error codes.
- Reports survive app restart.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Run an import and open its report from Recent Imports.

Git commit:
- Commit with message `feat: add recent imports`.

## Task 9: Add Trash

Implement move to Trash, restore, and explicit permanent delete.

Acceptance:

- Move to Trash updates database state and keeps original, thumbnail, and sidecar files in place for safe restore.
- Restore clears trash state and returns the asset to normal catalog views.
- Permanent delete requires confirmation.
- Permanent delete removes only library-managed files under the selected library root.
- Normal grid excludes trashed assets.
- Tests cover idempotent move, restore, confirmation refusal, managed-file deletion, and path safety.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Move an imported asset to Trash, restore it, then permanently delete a separate test asset.

Git commit:
- Commit with message `feat: add trash workflow`.

## Task 10: Add Diagnostics And Manual Backup

Implement diagnostics screen, diagnostics export, DB backup, and backup manifest.

Acceptance:

- Diagnostics shows library path, database path, schema version, folder health, cache counts, worker jobs, and recent import errors.
- Diagnostics export excludes originals and thumbnails by default.
- Manual database backup writes database copy and manifest.
- Manifest includes timestamp, schema version, asset count, hash count, and app version.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Export diagnostics and create a manual backup from a temporary library.

Git commit:
- Commit with message `feat: add diagnostics and backup`.

## Task 11: Add iPhone USB Import

Add iPhone USB import after folder import is stable.

Acceptance:

- Device source is read-only.
- Pipeline reuses staging, verification, SHA-256, duplicate detection, final move, metadata, thumbnail, and session report.
- Device access errors are clear.
- No iCloud or Apple account is required by Pearl Photos.

Checks:
- Run `scripts/build.ps1`.
- Run `scripts/test.ps1`.

Smoke test:
- Import from a connected iPhone when available, or run a documented device-source simulator test.

Git commit:
- Commit with message `feat: add iphone usb import`.
