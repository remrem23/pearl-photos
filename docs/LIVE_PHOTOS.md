# Live Photos

A Live Photo is one item in Pearl: a still image (JPEG/HEIC) plus its motion movie (MOV). The grid shows it once, with a **LIVE** badge and the still's thumbnail. The movie never appears as a separate video tile. The original files stay where they are and are never merged, converted, renamed or changed.

## What the audit of a real library showed

`PearlPhotos.App --live-photo-audit <library> --report file.md` is read-only: it opens the database in read-only mode and only reads the files. Run on the user's library (iPhone XS files from 2021), it found:

- 8 of the 45 `.MOV` files shown as standalone videos were Live Photo movies. Each shared its Apple content identifier with a JPEG, for example `20210109_IMG_9930.JPG` and `.MOV`, both with identifier `D2F7E86B-61B4-4C75-93EE-661E5F1AFA1B`. The other 37 were synthetic test rows whose files are not on disk.
- The Apple metadata actually present in the files:
  - **Stills:** the Apple MakerNote (`Apple iOS`). Tag `0x0011` ContentIdentifier is the link to the movie. Tag `0x0017` LivePhotoVideoIndex and PhotoIdentifier are also present.
  - **Movies:** `com.apple.quicktime.content.identifier`, `creationdate`, `make`, `model` and `software` in `moov/meta`, plus `com.apple.quicktime.still-image-time` in a timed metadata track.

Why the pairs were never formed:

1. The built-in metadata reader (used when ExifTool is not installed) did not read either identifier. For all 8 pairs the catalog held no identifier on either side.
2. Copy imports rename files on disk (`20260927_import_<id>.jpg` / `.mov`), so the still and the movie no longer share a name on disk.
3. The previous scorer compared catalog dates (import or modification time) instead of capture times. The median difference was about 180 million seconds, far beyond its 3-second window.
4. The "No preview for this video format" tiles were thumbnail rows left over from the v1 generator, which marked every video Unsupported without trying. Migration 10 queues those rows again.

### Second audit (October 2026)

Run again on the same library (3,607 catalog rows, 1,184 complete pairs, all by content identifier), the groups the first audit reported turned out to be:

| Audit group | Count | What it was | Verdict |
| --- | --- | --- | --- |
| Still read errors | 451 | Synthetic performance-test rows (`Originals/Synthetic/...`) whose files never existed on disk | Data; the audit now lists files not on disk separately |
| Movie read errors | 72 | 28 synthetic rows not on disk, and 44 `.MOV` files that are really images (43 JPEG, 1 HEIC; most are byte copies of the `.JPG` next to them) | Data |
| Orphan Live Photo motion | 114 | Regular iPhone XS HEVC videos (0.3 s to 145 s; 14 of them 6 s or shorter) without still-image-time or content identifier | Audit bug, and a latent pairing bug (below) |
| Orphan Live Photo stills | 175 | 138 have no `.MOV` with their name in the folder; for 37 the `.MOV` with their name is one of the images above. No movie with their identifier exists on disk | Data; shown as normal photos without the LIVE badge |
| Preview "DecoderUnavailable" | 44 | The same 44 images named `.MOV`; every real movie (136 HEVC, 36 H.264) has a preview | Data; these files are now cataloged as photos by their content, see [LIBRARY_FOLDERS_AND_THUMBNAILS.md](LIBRARY_FOLDERS_AND_THUMBNAILS.md) |

iPhones (iOS 13 and later) write `com.apple.quicktime.live-photo-info` into the timed metadata track of regular videos as well as Live Photo movies. The motion reader counted it as a Live Photo marker, so the 114 regular videos were cached as Live Photo motion. None of them was hidden or badged, but a short regular video next to a photo with the same name and capture time would have passed the fallback rule and been hidden as that photo's movie. Only the still-image-time marker and the content identifier count now.

## Pairing rules (`LivePhotoMatcher`, `LivePhotoLinker`)

Pearl reads the evidence straight from the files with `AppleLivePhotoMetadataReader` (no ExifTool needed) and caches it in `live_photo_evidence`, keyed by each file's size and modification time.

| Level | Condition | Result |
| --- | --- | --- |
| Strong | The still's MakerNote ContentIdentifier equals the movie's QuickTime content identifier | Paired, whatever the file names or folders |
| Rejected | Both files have identifiers and they differ | Never paired |
| Fallback | All of these hold: same folder; same original file name stem; the movie carries Apple Live Photo markers (still-image-time or identifier; `com.apple.quicktime.live-photo-info` does not count, regular iPhone videos carry it too); the movie is at most 6 s long; capture times within 2 s | Paired |
| Not paired | Anything else, including a matching name alone, a regular video without markers, missing capture times, or times further apart | Stays two items |

Protection against false pairs:

- A filename match on its own never pairs two files.
- If several stills qualify for one movie, or several movies for one still, the files stay separate. There is one exception: when the same photo exists twice, for example a copy import and an indexed folder, the copy in the movie's own folder wins, then the one with the movie's name.
- Existing pairs are undone only when both files carry identifiers that disagree. Missing evidence never breaks a pair.
- Every ambiguous case is written to Diagnostics with its reason.

## Catalog model

- The **still asset is the logical Live Photo**. Its id, favorite, albums, Trash state, hidden state, dates and metadata are what the user sees.
- The movie stays a hidden component asset, linked through `live_photos` (status `Complete`). That row is the single source of truth; `LogicalAssetSql` (Storage) turns it into the one visibility rule every user-facing query uses: All Photos, Recently Added, Favorites, albums, search, the date timeline and paging, Home counts, Trash list and count, import totals and the thumbnail backlog. A Live Photo therefore counts once everywhere; only technical diagnostics count files.
- Writes that name the movie are redirected to the Live Photo: a favorite or an album entry for the movie lands on the photo.
- The info panel shows the still's metadata, the type "Live Photo" and "Live Photo · motion 2.8 s". The viewer opens the still with the LIVE badge and knows about the movie. The item's name is the still's file name (for example `20200613_IMG_2807.JPG` even when the movie is `20200613_IMG_2808.MOV`).
- Trash applies to both files: moving the Live Photo to Trash, restoring it and deleting it permanently all act on the still and its movie together. Trash shows the Live Photo once.
- Export saves the pair of originals: the photo and its movie. "Show in Explorer" selects the photo.
- The open grid follows pairing right away: when a background pass links a pair, the movie tile leaves the loaded grid in place (no reload, no scroll jump) and the photo gets its LIVE badge. Before this, a grid loaded before the pass kept showing the movie tile until the user scrolled back to the top, although the catalog had already paired it.

## Migration of existing libraries

- Schema v10 adds `live_photo_evidence` and re-queues the v1 Unsupported/Failed thumbnail rows. As with every migration, a backup of the database is taken first.
- Movie evidence cached by a build that still counted `live-photo-info` as a marker is read again once by the next pass (its fingerprint carries a version); no schema change. Pairs already in the catalog are not undone by this.
- When a library is opened, the desktop app queues a Live Photo pass. It runs in the background: files are read without the library lock, and the lock is held only while each batch of results is written. The CLI equivalent is `--pair-live-photos <library>`.
- When a Photo asset and a Video asset are linked:
  - **Asset id:** the Photo asset keeps its id.
  - **Favorite:** if the movie was a favorite, the Live Photo becomes a favorite.
  - **Albums:** the movie's album entries move to the photo, so an album still contains the Live Photo once.
  - **Trash:** the movie follows the photo. If only the movie was in Trash (it looked like a broken video), it is restored with the photo instead of being lost at the next "empty Trash". If the photo is in Trash, the movie goes there with it.
  - **Hidden state:** the movie follows the photo.
- No file is deleted, moved or rewritten; only catalog rows change. Previously copied originals in `Library/Originals` stay in place.

## Folder changes

The reconciler queues a pass whenever files are added, changed, moved, missing or back.

| Situation | Behaviour |
| --- | --- |
| Still and movie present | One Live Photo |
| Movie appears later | The photo becomes a Live Photo |
| Movie first, still later | Paired when the still arrives |
| Movie removed | The photo stays as a normal photo without the LIVE badge (pair status `IncompleteStillOnly`); re-paired when the movie returns |
| Still removed | The movie is shown as the plain video it is; nothing pretends to be a Live Photo without an image (pair status `IncompleteMotionOnly`); re-paired when the still returns |
| Renamed or moved together | Asset ids are kept, so the pair is kept |
| Root unavailable | Nothing is marked missing, so pairs are untouched |

## iPhone import

When the user selects both resources of a Live Photo, both originals are transferred and kept in the import destination, and the pass links them into one Live Photo by identifier (the import renames nothing it can link by). Selecting only the still transfers only the still; selected-only safety is unchanged.

## Scope and safety

- Stills: `.heic`, `.heif`, `.jpg`, `.jpeg`. Movies: `.mov`.
- Playback is basic. The viewer shows the still and can play the movie through Windows' built-in codecs. When no codec is available, it shows a clear placeholder and keeps both files.
- iPhone files are stored landscape with a rotation flag: the EXIF orientation of the still and the track-header matrix of the movie. Both are applied once, from the files themselves; see [ORIENTATION.md](ORIENTATION.md).
- `IncludeLivePhotoComponents` in catalog queries shows the physical component rows, for diagnostics and details flows.
- Pairing is local only and can be run again at any time with `--pair-live-photos`. It never deletes, modifies or uploads media, never builds thumbnails from the movies, and never treats a filename match alone as proof.
