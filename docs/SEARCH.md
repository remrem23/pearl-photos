# Basic Search & Filters

Status: ✅ implemented (basic). Basic Search & Filters v1 is a local SQLite catalog query layer. It does not read originals, upload data, call online services, or add OCR, faces, semantic vectors, or map/geocoding data.

## Searchable Fields

- Original filename.
- Library filename.
- Camera make and model when metadata extraction has populated them.
- Lens model when available.
- Format when available.

How a search reads the catalog (T08):

- 3 characters or more: the FTS5 trigram index `asset_search_fts` (Migration019SearchIndex) over one text per asset
  (file names, camera, lens, format), case-insensitive in every alphabet, ё as е, the search as one quoted phrase so
  no character is an operator.
- 1 or 2 characters (too short for a trigram): the narrow `asset_search` table, compared with `pearl_contains` (Pearl's
  own case folding), or, when the text is ASCII only, with SQLite's own `LIKE ... ESCAPE ''` (the same answer without a
  call into .NET for each row; `%`, `_` and `\` are escaped and stay ordinary characters).
- The camera filter: the same comparison over the metadata's make and model, read as a set of matching ids (T08 at
  100k: joined row by row to every asset it cost the timeline ~650 ms on 100k items, as a set ~200 ms).

## Filters

- Media type: all, photos, videos, RAW, Live Photos.
- Display date range, using `LogicalAssetSql.DisplayDate`: capture date when known, else the file date for files indexed in place, else the import date.
- Imported date range.
- Import session id.
- Camera make/model text.
- GPS-present.
- Favorites.
- Live Photo relationship.
- Deleted/hidden inclusion for service callers only.

## Logical items

Search and filters return logical items: a complete Live Photo is returned once (its still), never its movie separately. Missing files, inactive library folders, deleted and hidden items are excluded by default.

## Favorites

Favorites use the local `assets.is_favorite` field (a favorite set on a Live Photo movie is stored on its still). Desktop can toggle favorite state from the Info Panel and Viewer, the grid shows a favorite badge, and CLI commands can favorite, unfavorite, and list favorite assets.

## Limitations

- No OCR text search.
- No face/person search.
- No semantic or vector search.
- No online geocoding or map-place search.
- No raw EXIF JSON search.
- People and Places sidebar items are disabled placeholders, not search features.

## Measured at 100k (T08, 2026-11-12)

`SearchAt100kT08Tests` (Slow, in the full check): a synthetic catalog of 100,000 items written straight into the
database (1 name in 50 "Дача …", 7 photos in 10 from iPhones, 2 from a Canon), then what the window runs for a search:
its first page of 200 and the date timeline. One warm-up, the median of 5 runs, the dev PC, main and this change run
one after the other in the same conditions:

| Search | First page | Page + timeline, before | Page + timeline, after |
| --- | --- | --- | --- |
| (no search: All photos) | 11 ms | 156 ms | 156 ms |
| "дача" (2,000 found) | 27 ms | 86 ms | 88 ms |
| "IMG_" (≈99,000 found) | 46 ms | 419 ms | 382 ms |
| "a" (1 letter, nearly all) | 71 ms | 499 ms | 447 ms |
| camera "iPhone" (70,000) | 58 ms | 844 ms | 263 ms |
| nothing found ("zqxj") | 17 ms | 43 ms | 41 ms |
| "%" (1 character) | 34 ms | 105 ms | 74 ms |
| "_0" (2 characters) | 38 ms | 476 ms | 352 ms |

Every first page answers in under 100 ms, and so does a search that finds few things (a word, a name, nothing).

### A search that finds most of the library (T159)

Such a search used to cost its date timeline ~2.5-3 times All photos: the condition listed every id it found (~99,000
text ids for "IMG_"). When a search finds more than half of the library and every asset has its search row, the
condition now names what it does NOT find (a few thousand ids). The search table holds exactly one row per asset
(triggers keep it so; its asset id is unique), so equal counts prove none is missing; the "more than half" answer is
kept 10 s per catalog and search, for the page, the timeline and the filter chips' counts of one search. Both
conditions give the same answer (`SearchLikeT08Tests`).

| Search | Page + timeline, before | after (two runs) | All photos in the same runs |
| --- | --- | --- | --- |
| "IMG_" | 358 ms | 225 / 261 ms | 124 → 127 / 170 ms |
| "a" | 388 ms | 218 / 230 ms | |
| "_0" | 337 ms | 292 / 225 ms | |
| "дача" | 61 ms | 74 / 79 ms | |
| nothing found | 38 ms | 64 / 57 ms | |

A search that finds few things pays the check (a few counts, then cached): +10-20 ms. Making the timeline itself
cheaper (a month kept per item) is still a separate change.
