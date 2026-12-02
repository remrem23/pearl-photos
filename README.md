# Pearl Photos

A free photo app for Windows that does what you usually pay a subscription for: it sorts your photos by faces, puts
them on a map, finds duplicates and keeps a backup. All on your own PC. No account, no cloud, no telemetry.

**Download:** [latest release](https://github.com/remrem23/pearl-photos-releases/releases/latest) (Windows 10/11,
64-bit). The app is in beta.

## What it does

- **Your folders stay as they are.** Pearl shows the photo and video folders you already have, in place. It never
  moves, renames, rewrites or deletes your originals on its own.
- **People.** Finds faces and groups them into people, on your computer (RetinaFace + SFace on ONNX Runtime, CPU
  only). You give names; when it is unsure, it asks. Off until you turn it on.
- **Places.** Photos and videos with a location on a world map or a globe, with a year scale. The map is built in
  and works offline.
- **Duplicates and similar shots.** Exact copies and bursts of near-identical photos. You decide what goes; removed
  items go to Pearl's own trash first.
- **Backups** to another drive, a USB drive or a network folder, kept up to date. The copy is plain folders.
- **iPhone import over a cable** that says why photos are missing (iCloud-only originals, converted copies, a list the
  iPhone showed only in part) and imports only what is new. Live Photos stay one item.
- Albums, favorites, search (file name, camera, people), a viewer for photos, videos and GIFs, DVD folders
  (`VIDEO_TS`) as one movie, English and Russian.

Pearl goes online only to check for a new version, and only if you allow it. See [docs/PRIVACY.md](docs/PRIVACY.md).

## Build from source

Windows 10/11 x64 and the .NET 8 SDK ([global.json](global.json)).

```powershell
.\scripts\build.ps1
.\scripts\test.ps1
```

`scripts\run-local-verification.ps1 -Quick` runs the local quality gate (build, tests, smoke checks). The release
installer is built with Inno Setup; see [installer/README.md](installer/README.md) and
[docs/TESTING.md](docs/TESTING.md).

## Repository layout

```text
src/PearlPhotos.Core         domain types, localization (English and Russian)
src/PearlPhotos.Storage      SQLite catalog, migrations, queries, backups
src/PearlPhotos.Import       library folders, folder and iPhone import, Live Photos
src/PearlPhotos.Media        thumbnails, metadata, video, faces
src/PearlPhotos.Workers      background services: thumbnails, metadata, people, backups
src/PearlPhotos.Indexing     read-model helpers
src/PearlPhotos.Diagnostics  local diagnostics and performance counters
src/PearlPhotos.App          command-line harness for diagnostics and smoke checks
src/PearlPhotos.Desktop      the WPF app
tests/PearlPhotos.Tests      xUnit tests
scripts/                     build, test, verification, packaging (PowerShell)
docs/                        architecture, data model, design system, privacy, licenses
```

Start with [docs/TECHNICAL_ARCHITECTURE.md](docs/TECHNICAL_ARCHITECTURE.md),
[docs/DATA_MODEL.md](docs/DATA_MODEL.md) and [docs/PRODUCT.md](docs/PRODUCT.md). Some documents in `docs/` are
development records and may lag behind the code.

## Problems and ideas

Use "Report a problem" in the app and send the report file to https://t.me/PearlPhotosBot, or open an issue here.

## License

Pearl Photos is free software under the [GNU General Public License v3.0](LICENSE).

Bundled components keep their own licenses (MIT, Apache-2.0, BSD, SIL OFL; the world map is © OpenStreetMap
contributors under the ODbL): see [docs/THIRD_PARTY_NOTICES.md](docs/THIRD_PARTY_NOTICES.md) and
[docs/LICENSES.md](docs/LICENSES.md).
