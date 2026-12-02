# Privacy

## Privacy Promise

Pearl Photos is private by default. The MVP stores and processes the user's photos and videos locally on their Windows machine. It does not require an account, cloud storage, online AI, remote diagnostics, uploads, or network connectivity.

## Default Data Location

The database, generated state, and default managed media root live under the user-selected main library folder:

```text
Library/
  Originals/
  Database/
  Database/Backups/
  Cache/
  Cache/Thumbnails/
  Staging/
  Logs/
  Sidecars/
  Trash/
```

Local app settings may store the last opened library path and UI preferences outside the library in the normal Windows app settings location.

Most original media usually lives in registered library folders that Pearl indexes in place (read only, nothing copied), and in explicit iPhone import destinations. Those folders remain on the user's disk under their chosen path; Pearl never writes into them during indexing, and thumbnails and sidecars for them are kept inside the library, never next to the originals. Removing a registered folder from Pearl Photos removes it from the catalog only; Pearl Photos does not delete the folder or its media files.

## Privacy Defaults

Onboarding & Privacy Defaults v1 starts from the safest local state:

- Local-first mode is enabled.
- No account is required.
- Cloud features are off and not implemented.
- Telemetry upload is off and not implemented.
- Diagnostics opt-in is false by default.
- Face recognition, OCR, and semantic search are off and remain post-MVP.
- Theme and last-library path are stored only in local app settings.

Opening a library through `--library <path>` or onboarding may save the last library path locally for convenience. It must not enable uploads, accounts, telemetry, cloud sync, ML, OCR, or People/Faces features.

## Data Pearl Photos Stores

MVP stores:

- Original media files copied by Managed Import (`Originals/`, or the chosen iPhone destination).
- SQLite records for registered folders, assets, files, hashes, import sessions, metadata, Live Photo evidence and pairs, favorites, albums, trash, jobs, diagnostics, and backups.
- Thumbnails of photos and video frames generated locally.
- Logs and diagnostics events.
- Manual database backups and manifests.

MVP does not store:

- Account credentials.
- Cloud tokens.
- Remote service identifiers.
- Online AI request history.
- Social sharing data.

## Network Policy

MVP network policy:

- No network access is required for core functionality.
- No uploads of originals.
- No uploads of thumbnails.
- No uploads of metadata.
- No uploads of file hashes.
- No remote telemetry by default.
- No online AI calls.
- No cloud sync.

Any future network feature must be explicit, opt-in, documented, and reviewed as a product scope change.

## AI And ML Policy

Forbidden in MVP:

- Online AI.
- Face recognition.
- OCR.
- Semantic search.
- Object detection.
- Hosted model APIs.
- Uploading media for classification, search, captions, or support.

Future local ML, if ever approved, must:

- Run fully on-device.
- Have a clear model license.
- Be optional.
- Be isolated from the MVP import and preservation path.
- Never block safe import or browsing.

Future face recognition, described in `docs/FACE_RECOGNITION.md`, must be opt-in, local-only, and deletable. It must not upload photos, face crops, embeddings, names, or face actions. It must not detect sensitive attributes such as age, gender, race, ethnicity, health, emotion, political attributes, or religious attributes.

## Diagnostics Privacy

Diagnostics are local by default.

Diagnostics v1 writes structured events to the local SQLite database and exports reports only when the user runs an explicit CLI/Desktop action. Pearl Photos does not upload diagnostic reports, logs, hashes, filenames, thumbnails, EXIF metadata, or media to a cloud service.

Diagnostics package export must exclude by default:

- Original media files.
- Thumbnails (including video frames).
- Full raw EXIF dumps.
- Full source folder listings outside imported candidates.
- OCR text, face data, face embeddings, and private ML-derived data.
- Absolute library and database paths unless the user explicitly includes paths.

Diagnostics may include:

- App version.
- Database schema version.
- Library folder health.
- Library lock owner labels, lock mode, process id, and acquisition time when needed to explain a busy or upgrading library.
- Sanitized error codes.
- Import session counts.
- Missing folder names inside the Pearl Photos library.
- Worker job statuses.
- Local performance counters such as operation duration warnings, asset count, database size, thumbnail cache size, and pending/failed job counts.

Full paths can reveal private names. Diagnostics UI must clearly state what is included before export.

Export with paths is an explicit troubleshooting option. The default export should use ids, counts, event codes, and concise messages rather than personal folder paths.

Future face diagnostics may log technical failures by asset id and error code only. Diagnostics must not include person names, face embeddings, face crops, or private face data.

## Import Privacy

- Registered library folders, source folders and iPhone USB sources are read locally. Indexing in place, metadata reading, Live Photo pairing and thumbnail generation only read files.
- Source files are not modified.
- Import reports are stored locally.
- Hashes (SHA-256) are computed for Managed Import copies and, in the background, for library-folder files whose size matches another file in the library. They are used only for local exact duplicate detection and stay in the local catalog.
- Hashes must not be treated as anonymous enough to upload.
- "Skip exact duplicates" is enabled by default and uses staged SHA-256. If the user turns it off for an import, duplicate copies are preserved as separate local assets. Pearl Photos still does not auto-delete source files or duplicate library assets.
- iPhone USB detection and media scan planning are local-only. The scan foundation is read-only, reports user-facing status/instructions, and does not upload anything, require an Apple account, or copy media.
- Windows WPD enumeration only reads exposed device item properties such as filename, virtual path, object id, size, and dates. It does not read full file contents or calculate media hashes during scan. The older Shell namespace path is fallback-only.
- WPD diagnostics commands redact raw object/device identifiers and copy no files.
- iPhone scan planning may create local import session rows for later review, but it does not create assets, content hashes, sidecars, thumbnails, metadata rows, `Originals/` files, or `Staging/` files.
- iPhone import execution is local USB transfer only. It requires the user to choose a destination folder, copies readable planned items to `Staging/`, verifies staged bytes, computes local SHA-256, applies the user's exact duplicate policy, and only then writes accepted files into that chosen registered folder.
- Failed or interrupted iPhone transfers do not create assets and do not reach the chosen destination folder. Source iPhone media is never modified or deleted.
- iPhone import reports are local-only and use stable error codes plus recovery actions. They may say an original is `PossiblyInICloud` only when local scan/transfer evidence indicates unavailable/offline content; Pearl Photos does not download from iCloud or contact Apple services.
- Raw iPhone serials, UDIDs, and registry connection ids should not be shown or logged; stable device identifiers are hashed/redacted when surfaced for diagnostics.
- Live Photo pairing is local-only. It reads Apple content identifiers, capture times and motion markers from the local files, caches them in `live_photo_evidence`, writes local `live_photos` relationship rows, and never uploads media, metadata, hashes, or pairing results.
- Basic Search & Filters v1 is local-only. It queries SQLite fields already stored in the selected library: filenames, dates, media type, import session ids, favorite state, GPS-present flags, Live Photo rows, and clean camera/lens/format metadata. It does not add OCR, face recognition, semantic embeddings, vector indexes, online geocoding, or cloud search.
- Pairing never deletes or rewrites the still or motion originals. Ambiguous resources remain preserved as separate assets.

## Trash Privacy

- Moving to Trash is local and moves no files.
- Trash v1 hides assets from normal views through database state; it does not delete originals, thumbnails, or sidecars.
- Trash does not upload or sync deleted assets.
- Permanent deletion is local and explicit, requires confirmation, removes the item's thumbnails and sidecar, and deletes the original only when it is a copied file in the library's internal `Originals/` folder. Files in registered library folders and iPhone destinations are never deleted.
- Trash never deletes source-folder files.
- Removing a library folder never deletes media files from that folder.
- Empty Trash is not automatic in MVP.

## Backup Privacy

MVP manual backup covers:

- SQLite database copy under `Library/Database/Backups/`.
- Refreshed/exported `library_manifest.json`.
- Backup status and local health results shown in CLI/Desktop.

MVP manual backup does not copy:

- Originals, whether in `Originals/` or in registered library folders.
- Cache files.
- Logs unless explicitly included in a diagnostics export.
- Source folders.

Backups are local, user-controlled, and never uploaded by Pearl Photos. Backup v1 does not implement restore, backup verification, cloud backup, sync, scheduling, or automatic overwrite of existing backups.

Before applying pending schema migrations to an existing database, Pearl Photos creates a local pre-migration SQLite backup under `Library/Database/Backups/`. This is a safety snapshot only; it does not copy Originals, thumbnails, source folders, or cloud data, and it is never uploaded.

Library Health v1 is read-only. It checks local paths and records counts/warnings; it must not modify originals, caches, sidecars, source folders, or Trash state.

## Logging Rules

Logs may include:

- Error codes.
- Operation names.
- Import session ids.
- Asset ids.
- Library-relative paths when needed.
- Counts and durations.

Logs should avoid:

- Raw EXIF dumps.
- Large metadata payloads.
- Source path lists unrelated to an active import.
- Original file contents.
- Image previews.
- Person names, face embeddings, face crops, or sensitive-attribute guesses.

Performance hardening uses only local SQLite diagnostics and CLI summaries. It does not send timings, hardware data, filenames, hashes, thumbnails, or media content to Pearl Photos, Apple, Microsoft, OpenAI, or any cloud service.

Release Candidate packaging does not add telemetry, crash upload, account sign-in, cloud sync, remote diagnostics, or network reporting. Release manifests and checksums describe local package files only.

## Security Rules

- Resolve all library-relative paths through a path service to prevent path traversal.
- Do not execute files from the library.
- Do not load random native binaries from the library.
- Validate backup and diagnostics output paths before writing.
- Avoid storing secrets because MVP has no account system.

## User Control

The user must be able to:

- Choose the library location.
- See the library path.
- Export diagnostics locally.
- Create a manual database backup.
- Move assets to Trash.
- Restore from Trash.
- Permanently delete from Trash with confirmation.
- Delete all future face recognition data without deleting original photos if face recognition is ever added.

The user must not be forced to:

- Create an account.
- Connect to cloud storage.
- Enable telemetry.
- Upload media.
- Use online AI.
