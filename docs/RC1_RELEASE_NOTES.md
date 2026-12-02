# Pearl Photos 0.1.0-rc.1 Release Notes

Status: **RC PASS WITH KNOWN LIMITATIONS**

Pearl Photos is a local-first Windows desktop photo library. It requires no account or Pearl cloud service, keeps user media local, and does not upload originals, thumbnails, metadata, hashes, diagnostics, or logs.

## Included RC Workflows

- Create or open a local Pearl Photos library.
- Use the internal managed `Originals/` store and additional registered Library Folders.
- Import supported media from a folder through Staging, verification, and SHA-256 duplicate policy.
- Scan an unlocked/trusted iPhone over Windows USB/WPD without copying media.
- Explicitly select eligible iPhone candidates, choose a destination, review confirmation, and import only the selected items.
- Browse a bounded thumbnail grid, search/filter/favorite, use Basic Viewer, preserve and pair Live Photo resources, use Trash, export local diagnostics, and create a database backup.

## iPhone And WPD Boundary

Pearl imports from the media graph Windows exposes through USB/WPD. `Completed / Exhausted` means Pearl exhausted that exposed graph for the current invocation. It does **not** guarantee equality with Apple Photos or an iCloud library.

If iCloud optimized storage is enabled, some originals may not be local or exposed over USB. A later scan may show fewer or more items when iPhone/Windows visibility changes. Keep the iPhone unlocked, trusted, awake, and connected. For best completeness, make required originals local on the iPhone before scanning.

Pearl does not delete, move, rename, or modify source iPhone media. Scan-only operations copy no originals. Import uses an explicit destination and copies selected items only.

## Media Format Status

- JPEG and PNG: import, metadata fallback, thumbnail generation, and Basic Viewer paths are automated-test covered.
- HEIC/HEIF: recognized as supported photo originals, preserved byte-for-byte with the original extension, and accepted by folder/iPhone classification. Thumbnail and viewer rendering are decoder-dependent and best-effort.
- MOV/MP4: recognized and preserved; playback depends on installed Windows codecs. Video thumbnail generation is not part of the current still-thumbnail engine.
- DNG/TIFF: recognized according to the supported media policy; preview capability remains decoder-dependent.

The H49 validation machine had no HEIC encode/decode delegate in the bundled Magick.NET runtime, so a real HEIC thumbnail/viewer success is **not** claimed. The verified behavior is graceful: the original remains preserved and a decoder failure yields an `Unsupported` thumbnail state or viewer fallback instead of a crash.

## Duplicate And File Safety

Exact duplicate decisions use SHA-256 after staging. Skip exact duplicates is enabled by default and can be disabled for an import. Pearl never auto-deletes duplicates. Removing a registered library folder removes it from the catalog but does not delete files on disk.

## Out Of Scope

Cloud sync, accounts, telemetry upload, OCR, face recognition, semantic/vector search, maps, photo editing, Companion app, libimobiledevice, a duplicate-management screen, and automatic duplicate deletion are not included.

See `KNOWN_LIMITATIONS.md`, `USER_GUIDE.md`, and `TROUBLESHOOTING.md` before using the RC with an important archive.
