# Privacy Summary

Pearl Photos MVP is local-first.

## What Pearl Photos Does Not Do

- No account required.
- No cloud sync.
- No telemetry upload.
- No online AI.
- No OCR.
- No face recognition.
- No semantic search.
- No map/geocoding service.
- No upload of originals, thumbnails, metadata, hashes, diagnostics, or logs.

Detailed country maps for Places ("Detailed maps") are downloaded from GitHub only when you press Download, and the request carries nothing about you or your photos (only Pearl's version as its User-Agent). The map and the countries already downloaded work without the internet.

## Where Data Lives

Your Pearl Photos library has a local root you choose. Your photos live either where they already are, in folders you added to the library (Pearl only reads them and copies nothing), or, for files you explicitly copied, in:

```text
Originals/
```

or in the destination folder you chose for an iPhone import. Removing a library folder from Pearl Photos does not delete its files from disk.

The SQLite database, thumbnails, sidecars, diagnostics, backups, staging files, and Trash state live under the main selected library root, never inside your photo folders.

Local app settings may store the last opened library path and theme preference in the normal Windows user settings area.

## iPhone Privacy

iPhone detection, scan, and import are local USB operations. Pearl Photos does not require an Apple account and does not contact Apple services. Device identifiers are redacted or hashed where possible.

## Diagnostics Privacy

Diagnostics are local. Export happens only when you ask for it. Default exports exclude originals, thumbnails, raw EXIF JSON, OCR text, face data, and private ML data.

Performance counters are local-only and are not uploaded.
