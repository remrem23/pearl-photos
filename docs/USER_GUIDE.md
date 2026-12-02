# Pearl Photos User Guide

This guide is for the current Pearl Photos build (MVP Release Candidate line). Pearl Photos is a local Windows photo library. It catalogs your photo folders where they are, and copies files only when you explicitly ask it to. It does not require an account, cloud service, telemetry upload, OCR, face recognition, semantic search, or maps.

## First Launch

1. Open `Desktop\PearlPhotos.Desktop.exe`.
2. Choose an existing Pearl Photos library or create a new folder for one.
3. Pearl Photos creates the required local folders:

```text
Originals/
Database/
Cache/
Staging/
Sidecars/
Logs/
Trash/
```

The library folder holds Pearl's database, thumbnails and logs. Your photos usually stay where they are. Keep your photo folders and the Pearl Photos library folder separate: a photo folder cannot be inside the library.

## Adding Your Photo Folders

There are two ways to bring a folder in. Pick the one you mean:

| | Add to Library (recommended) | Copy into Pearl Library |
| --- | --- | --- |
| What happens | Pearl indexes the folder **where it is**. Nothing is copied, moved or changed. | Pearl copies the files into the library's `Originals/` folder. |
| Later changes in the folder | Appear automatically | Not tracked; the copy is a snapshot |
| Disk space | None extra | A second copy of every file |
| Duplicates | Not checked | Exact duplicates (same SHA-256) are skipped by default |

Import from folder works in steps on one card, with the one button you need at the bottom:

1. **Choose a folder.** Click `Choose Folder`, drop a folder anywhere on the page, or use `Type a path`. `Which files?`
   lists the formats Pearl takes (subfolders are included; other files are left out). Under it, `Your library folders`
   lists the folders already in your library (with how many items each has and whether it can be reached);
   `Manage folders` opens them in Settings → Library.
2. **Pearl counts it.** "Looking for photos and videos… N files so far" while it looks. A folder inside your Pearl
   library, a folder that is gone, or a folder without photos is explained on the card, with `Choose Folder` to try
   another one.
3. **Review and choose.** One line says what is there ("1 240 photos · 86 videos · 3 RAW · 12 other files will be
   skipped"), with two rows of the pictures. Choose `Add to Library` (recommended) or `Copy into Pearl Library`; a line
   under the choice says what it does ("Copies 1 329 items · needs 3.2 GB"), and the button at the bottom says what will
   happen (`Add 1 329 items` / `Copy 1 329 items…`). `Choose another folder` and
   `Change` start over with another folder.
4. **Watch it work.** A progress bar, the count so far and the last pictures Pearl took in show that it is working.
5. **Done.** The result: what happened ("1 200 photos copied"), where they went, the figures (Copied, Already in
   library, Failed when some failed) and the photos added. `Show these photos` opens them; `Add another folder` starts
   again.
   `Import history` at the top right lists earlier imports.

Add to Library (also Settings → Library → Library folders → Add folder…):

Photos appear while the folder is indexed: "Adding Summer 2024 · 640 of 1 329 checked". You can keep using Pearl
meanwhile (`Show photos` opens Recently added). When it ends, `Show these photos` opens Recently added, where the new
photos come first. Photo details (dates, camera, orientation) are read in the background; the sidebar card shows "Reading photo details · N of M" meanwhile. If the folder is on a drive that is disconnected, it is shown as unavailable and its photos come back when the drive does. Removing a library folder (Settings → Library → Library folders → Remove) removes it from Pearl only: its photos and videos leave the library, with their previews, their places in albums and Favorites and their background work (Pearl says how many first, and backs up the catalog). Adding the folder again later reads it anew. Pearl asks
first, and the files stay on disk.

Copy into Pearl Library:

1. Choose the folder, then the `Copy into Pearl Library` card. It says how much space the copy needs.
2. Leave `Skip exact duplicates` (in that card) checked unless you intentionally want duplicate copies.
3. Choose `Copy N items…` and confirm. The question names the folder, says the original folder is not changed, how
   duplicates are handled and how much space is needed and free. Cancelling the confirmation copies nothing.
4. While it copies: "Copying 120 of 1 329 · 4 duplicates skipped". `Stop` stops after the current file; what is
   copied stays in your library and the rest is not copied (the import history shows it as stopped).
5. When it ends: "1 200 photos copied", with the figures (1 200 Copied · 129 Already in library) and the photos. If
   some files could not be copied, a Failed figure appears; its `Details` lists each one with the reason in plain
   words. `Show these photos` opens All photos filtered to this copy.

Pearl Photos copies each accepted file to `Staging/`, verifies it, computes SHA-256, applies the duplicate policy, then moves accepted media into `Originals/`. Source files are not modified or deleted.

## iPhone USB Import

Import from iPhone (Import › Import from iPhone) copies photos and videos from an iPhone over USB. At the top of the page is the
iPhone itself: its picture (grey until one is connected), its name, a coloured status (Ready in green; Locked, Not
trusted, Scanning, Importing or Scan failed in amber; Not connected in grey), and one line of promises: *Your iPhone is
only read · Every copy is checked · Stays on this PC*. Under it, one step at a time, each with one main button:

1. **Connect your iPhone.** Three cards: connect it with a USB cable, unlock it, tap `Trust` if the iPhone asks. Then
   `Check for iPhone`. A locked or untrusted iPhone shows its status and "Unlock your iPhone and tap Trust", with
   `Check again`. `Having trouble?` opens connection advice and the WPD diagnostics.
2. **Scan iPhone.** "Ready to look at your iPhone": Pearl lists what's on the iPhone first; nothing is copied until you
   choose. When you imported from an iPhone before, the card says when ("Last import from this iPhone: 14 Oct · 840
   items"). While Pearl looks, the page shows the time so far and `Stop` (stopping a scan copies nothing; the iPhone's
   status line then says `Last scan stopped · nothing was copied`).
3. **Choose.** The iPhone's numbers appear: `Found`, `New`, `Already in library`, `Videos`, `Can't import`, and
   `Selected` with its size. Click a number to show those items in the grid (the chosen number is outlined; the grid
   says what it shows, for example "Showing New · 842"). Items the scan couldn't place show under `Found` only. Each
   tile shows the small picture the iPhone keeps of the item (its thumbnail, not the original), read only for the tiles
   on screen and turned upright; until it arrives, or when the iPhone has none (often for videos), the tile shows a
   photo or video placeholder. Nothing is selected for you: use `All new`, `All` or `None`, or tick tiles. `Include
   videos` leaves plain videos out of `All new` and `All` when it is off. A Live Photo is one tile with `LIVE`: its
   photo and its motion file are selected, and copied, together. Items that can't be imported (unreadable, possibly
   only in iCloud, unsupported) can't be ticked; their tooltip says why.

   The numbers count items as your library does: a Live Photo is one item (and not a video), although it is two files
   on the iPhone. The confirmation names the files too ("Items: 840 items (912 files, 4.2 GB)").
4. **Choose where to save.** The bar shows `Save to <folder>` with `Change`, or `Choose a folder…`. The folder becomes
   (or stays) one of your library folders. `Skip exact duplicates` is on by default.
5. **Import.** `Import 842 items…` asks first, with every detail: how many items and their size, the folder, whether it
   becomes a library folder, the duplicate rule, and a note when the scan was incomplete. While it copies, the status
   says `Importing`, the page shows `Copying 120 of 842 · 2 duplicates skipped`, a progress bar and the last photos
   copied. Keep the iPhone connected and unlocked. `Stop` finishes the item being copied, keeps what was copied, and
   stops.
6. **Done.** The status says `Import finished`. The result says how many items were imported ("840 items imported"),
   and under it where to and from what ("Saved to D:\Photos\iPhone · from iPhone 15 Pro · your iPhone wasn't changed"),
   with the figures (Imported, Already in library, Not imported after Stop, Failed), counted as items like the
   confirmation. When some items weren't imported, the green check carries an amber mark. `Details` lists each failed file
   with a plain reason (for example "May be stored only in iCloud") and what to do (for example "On the iPhone: Settings
   › Photos › Download and Keep Originals"). `Show imported photos` opens All photos filtered to this import; `Import
   more` goes back to the same scan with nothing selected, where what was just imported counts as already in your
   library. If `Stop` came between a Live Photo's photo and its motion, the photo counts as imported and its tile
   offers the motion that wasn't copied yet.

When the main button is unavailable, the bar says why: `Select items to import`, `Choose where to save`, or
`Confirm the incomplete scan`.

**The scan's count.** Next to the status, a line says when the scan finished and what it is: `Scan finished today 14:05
· what Windows showed over USB`. Its tooltip says more: it is everything Windows showed Pearl from this iPhone over USB;
photos kept only in iCloud may be missing, so `Found` can differ from the count in the Photos app. An incomplete scan
(`Scan stopped early`) shows an amber line with the reason; import waits until you choose `I understand` (and confirm),
and then only the items listed can be imported.

**Last import.** Pearl recognises "this iPhone" by how Windows identifies the connected device (the same key its scans
record). If no earlier import has that key (another iPhone, or Windows identified it differently), the card shows the
last iPhone import of any device instead, worded "Last iPhone import: …".

iPhone import depends on what Windows exposes through the USB/WPD device layer. Some systems can detect the phone but cannot open readable media streams. When that happens, Pearl Photos reports recovery actions and does not create assets from failed transfers.

`Completed / Exhausted` means Pearl exhausted the media graph Windows WPD exposed for that scan. It does not guarantee that the count equals Apple Photos or iCloud. A later scan can show a different count if iPhone/Windows visibility changes.

Pearl Photos does not contact Apple services, download from iCloud, or require an Apple account. If originals may only be in iCloud, enable Download and Keep Originals on the iPhone before trying again.

## Duplicate Policy

The duplicate policy applies to copies (Copy into Pearl Library and iPhone import). `Skip exact duplicates` is ON by default.

- ON: if the staged file's SHA-256 already exists in the library, the import item is skipped.
- OFF: byte-identical files can be imported as separate assets.

Pearl Photos never auto-deletes duplicate source files or duplicate library assets. Similar-looking photos are not detected in this MVP.

## Duplicates

**Duplicates** (under Manage in the sidebar) shows exact copies of the same file — byte for byte, by SHA-256 — wherever
they are: in Pearl Originals and in your library folders. Similar-looking photos aren't checked. The number next to
Duplicates is how many groups there are to look at (no number: none).

Pearl finds them in the background. It compares only photos and videos whose size matches another file's (only these
can be exact copies); it reads them and never changes them, and it waits while you scroll or import. While it works, the
top of the page says "Checking for exact copies · 1 240 of 3 050" with a progress bar, and the groups it has found so far
are already listed. When it is done it says when ("Checked today 14:05") and how many files it compared. Files it can't
read now (only in the cloud, or on a drive that isn't connected) are counted there too.

The top of the page has the numbers: **Groups**, **Extra copies** (all copies but one per group), **Can be freed** (the
space the extra copies take), and how much of it is **in Pearl Originals** and **in your folders**. Space is really freed
only when copies in Pearl Originals are deleted from Pearl Trash, or copies in your folders go to the Windows Recycle
Bin and it is emptied. Under the numbers: **All**, **Has a Pearl copy** and **Only your folders** (with their counts),
and **Sort**: Most space, Most copies, Newest. The list shows 100 groups at a time and loads more as you scroll.

Each group is a card: how many copies, their size, **Exact copy**, and for a Live Photo **LIVE · motion identical** or
**LIVE · motion differs**; on the right, what is extra ("2 extra · 8.4 MB"). Each copy shows its picture, where it is
(**Pearl Originals**, **Your folder**, **Drive offline**, **Cloud only**), its path (the whole path when you point at it),
its date and the albums it is in. Pearl suggests a copy to keep ("Suggested: in your folder, favorite"); **click the copy
you want to keep** instead. A copy on a drive that isn't connected, only in the cloud, or missing can't be the one you keep;
pointing at it says why. Two copies that are really one file reached by two paths (a `subst` letter, a network share, a
link) are marked **Same file as …** and can't be removed: removing one would remove the other. A copy that Windows is
still moving to the Recycle Bin is locked until Windows finishes.

What you can do with a group:

- **Keep all**: the group goes away and comes back only if another copy of the file appears. Nothing changes on disk.
- **Keep selected, remove N…**: keeps the copy you chose and removes the others, after a confirmation. It is off (and
  says why) when the Live Photo movies of the copies differ, when two copies are one file, or when a copy to remove is on
  a drive that isn't connected; remove copies one at a time then.
- **⋯** on a copy: **Open** (the viewer), **Show in Explorer**, **Remove this copy…** (the same confirmation).

**The confirmation** lists the copy you keep and each copy that goes, and where:

- A copy in **Pearl Originals** goes to **Pearl Trash**. You can restore it there; its file is deleted only if you delete it
  from Pearl Trash.
- For copies in **your folders** you choose, each time: **Move to the Windows Recycle Bin** (frees disk space; you can
  restore the files from the Windows Recycle Bin) or **Remove from Pearl only** (the files stay on disk; Pearl stops
  showing them, and you can bring them back from Pearl Trash). Where Windows has no Recycle Bin for the drive (USB sticks,
  memory cards, network locations, a Recycle Bin turned off or too small), the first choice is off with the reason, and
  Remove from Pearl only is chosen. This is the only place where Pearl removes a file from one of your folders, and only
  into the Windows Recycle Bin — never a permanent delete.
- **Move favorite and album membership to the copy you keep** is on: the copy that stays becomes a favorite and joins the
  albums of the copies that go.
- Right before anything changes, Pearl checks the copies byte for byte again. If one changed, moved or became
  unreachable, nothing is removed.

Cancel (or Esc) removes nothing; Cancel is the default.

**After an action**, a line above the list says what happened, honestly: "Removed 2 copies · 8.4 MB", which copies are in
Pearl Trash, which files are in the Windows Recycle Bin, and which files stayed in your folders. If nothing was done, it
says why in one sentence ("A file changed after Pearl checked it…"). If a file left its folder without Windows confirming
it reached the Recycle Bin, a red line says so; look for it in the Windows Recycle Bin (Library health → For support → Event log has the details). The
group updates or leaves the list, and the numbers follow.

**No exact duplicates**: when the check is done and found nothing, the page says so and how many files it compared;
**Check again** looks again (for example after you plug a drive back in).

## Browsing, Search, And Favorites

**Home and All photos are one page.** At the top is your library's overview (the numbers, the import cards); under it,
all your photos. Scroll down from Home and you are in All photos (the sidebar says so as the photos' toolbar reaches the
top); scroll back up and you are Home again. Choosing **Home** in the sidebar glides to the top, **All photos** to the
start of the photos; nothing reloads and your filters stay.

**The photos' toolbar** stays at the top while you scroll: the page's name and how many photos it shows ("1,284 items";
with a filter "59 of 1,284 items"), the three tile sizes, the sort, and **Filters**. Recently added and Favorites have
the same toolbar; an open album keeps its title and Back to Albums at the top the same way.

**Filters** opens a row of filters under it (the button shows how many are chosen); every choice applies at once:

- the type: **All**, **Photos**, **Live**, **Videos** (and **Raw** when you have raw files), each with how many there are
- **♥ Favorites**
- **Date** (today, this week, this month, this year), **Camera** (type a make or model), **Source** (one import), **GPS**
  (only photos with a location)
- **Clear** takes all of them off.

If nothing matches, the page says "No photos match these filters" with **Clear filters**. The numbers at the top of Home
always count your whole library.

The grid loads a bounded page of thumbnails first and more as you scroll. It uses thumbnail cache paths, not originals.
Thumbnails are made in the background, the ones on screen first, and are kept between sessions. A Live Photo is shown
once, with a LIVE badge.

Favorites are stored locally in the library database.

Press **Ctrl+F** anywhere in the main window to jump to the search box (its text is selected, so you can type a new
search at once), then press Enter. From a page without the photo grid, such as Trash or Settings, or from an open
album, the results appear in All photos.

Clicking a tile opens that photo's details and marks it with a thin accent ring; it does not select it. To select
photos, click the circle at a photo's top right (it appears when you point at the photo), Ctrl-click, Shift-click for a
range, or drag over empty grid space. Selected photos sit on a light lilac mat with a filled check. While at least one
photo is selected, every photo shows its circle and a plain click selects or unselects a photo, so you can pick several
without holding Ctrl. Escape clears the selection. The selection bar offers Favorite, Album, Export, and Trash actions.
The grid can also be used entirely from the keyboard: see [Keyboard](#keyboard).

Right-click an asset for Open, Show in Explorer, Favorite, Album, Export, Copy File, Copy Path, Select, Select All, and Trash. `Show in Explorer` opens Explorer with the exact local file selected. The heart at a photo's bottom right toggles Favorites without opening the photo; it is always there, faint until you
point at the photo, and coral on a favorite. In the list view the heart is at the end of each row. Press **F** to do the
same from the keyboard.

Photos are ordered by capture date. Until a photo's details have been read, a photo from a library folder uses its file date, and a copied photo uses its import date.

**Scrolling** is smooth and stops wherever you leave it, also in the middle of a row. A mouse wheel notch glides about
100 px in about a quarter of a second; quick notches add up into one even glide (it doesn't speed up and slow down at
every notch). At the end of the photos loaded so far, the wheel waits a moment for the next ones and glides on. A touchpad or a precision wheel moves the photos directly under your
fingers. Page Up / Page Down and the arrow keys glide the least needed to show the focused photo; Home / End and a click
on a far year land at once with a short fade instead of rushing past thousands of photos. With Windows animations
turned off (Settings › Accessibility › Visual effects), every move lands at once.

**The day you are in** stays at the top of the photos, under the toolbar: when a day's header scrolls away, it sticks
there until the next day's header comes up and pushes it off.

**The year scrubber** is the small capsule at the right edge of the photo grid (All photos, Recently added, Favorites,
search results and an open album). While you scroll, or when you point at the right edge, it lights up: the years of your
library appear down the edge, the current year in purple, and a bubble next to the capsule says where you are ("May
2024"). A moment after you stop it goes quiet again.

- **Click a year** to jump to where that year starts, or **click the edge** anywhere to jump to that point of the library.
- **Drag the capsule** to scroll through the library: the photos glide after it, and the capsule moves with them, so it
  always shows where you really are. **For finer steps, move the mouse to the left while you drag**: a little left of
  the scrubber the photos move a quarter as fast, further left a twelfth (two bands over the photos show where). Coming
  back to the scrubber goes on from where you are. When you let go, the photos settle where you left them. Far parts of
  a large library load where you let go.
- The mouse wheel works over it as over the photos. The keyboard stays with the grid (arrows, Page Up/Down, Home/End).
- A library of one year shows no year labels, only the capsule and the month. When all your photos fit on the screen,
  there is nothing to scroll and the scrubber doesn't show.

**When the grid shows only some photos**, a banner under the toolbar says so: "Showing photos from iPhone 15 Pro, 15 Oct ·
36 items" after **Show photos** of an import, or "Showing: Videos · with location" for choices made under **Filters**
while the row is closed. **✕ Show all photos** turns these off in one step. The import filter belongs to the photos you
asked for: coming to Home, All photos, Recently added or Favorites from another page shows that page whole again;
choosing Home or All photos while you are on them only scrolls; opening a photo or changing the sort keeps it.

## Import history

**Import history** lists every copy into this library, newest first, grouped by month. Open it from **Import history →**
at the top right of Import from folder and Import from iPhone, or **View import history** on Home. It refreshes when it opens and
after each import, so a new import is at the top.

Each import is a card: an iPhone or folder icon, the device's or folder's name, a status (Completed in green; Partly done,
Stopped or Interrupted in amber; Failed in red; Cancelled in grey), where the items went ("to D:\Photos\iPhone") or where
they came from ("from D:\Photos\Summer 2024"), the counts ("840 added · 2 duplicates skipped · 3 failed"; skipped and failed only when there were some), when, and the
first pictures it added with "+N" for the rest. **Show photos** opens All photos with just that import's photos (see the
banner above). The **⋯** menu has **Show in Explorer** (the folder the items went to, with the first one selected),
**Details** (each item that couldn't be imported, why in plain words, and what you can do) and **Copy session ID** (for
support; the ID isn't shown otherwise).

Scans of an iPhone that you didn't import from aren't listed, and neither are imports that ended before any item. Adding a
folder to the library (indexing it where it is) isn't a copy, so it doesn't appear here either.

## Albums

An album is a private list in Pearl's catalog. Nothing you do with an album touches your photo files on disk or moves anything to Trash. A Live Photo is one item in an album.

- **Create and add**: select one or more photos and choose **Add to album** (selection bar, right-click menu or the details panel). Pick an existing album or create a new one.
- **Open**: choose **Albums** in the sidebar and click an album. It opens in the photo grid, like All photos: all its photos, however many, with the same fast scrolling, the year timeline on the right and the details panel. Sort and filters belong to the library and are hidden in an album; pressing Enter in the search box goes to All photos with that search. **Back to Albums** (or any other page in the sidebar) closes the album.
- **Rename**: right-click an album card, or use its **…** button, or the **…** button next to an open album's title, and choose **Rename…**. Type the new name and press Enter to save or Esc to cancel. Two albums cannot share a name, ignoring case ("Summer" and "summer" are the same name); Pearl says so under the name field.
- **Delete an album**: same menu, **Delete Album…**. Pearl asks first, for example: *Album "Summer" will be deleted. 12 items will stay in your library.* Only the album goes away; its photos stay in the library. Deleting the album you have open takes you back to the album list.
- **Remove photos from an album**: in an open album, click a photo (Ctrl-click, Shift-click or drag over empty space for several), then choose **Remove from Album** in the right-click menu or in the selection bar above the photos. The photos leave this album only; they stay in the library and in other albums. They disappear where you are, without the album jumping back to the top, and a note at the bottom of the photos says what was removed and offers **Undo** (✕ hides it). Removing 20 or more items at once asks first.
- **Remove from Album is not Trash.** **Move to trash** (the red item at the bottom of the right-click menu) moves the photo itself to Pearl's Trash, out of every album and the library grid; Trash can be restored. The selection bar of an open album has no Trash button.
- The **Delete** key does nothing in an album (and nowhere else in the main window), so a key press can never remove or trash photos by accident. Escape clears the selection.

## Photo Metadata

Pearl's built-in local reader reads the file header only (it does not decode the picture), in parallel batches, and extracts dimensions, captured date, camera make/model, lens, ISO, aperture, shutter speed, focal length, and GPS from supported image files when those tags are embedded. File type, file size, and imported date remain available when camera EXIF is absent. Missing optional fields are omitted from the primary panel.

ExifTool is optional. When discovered through `PEARL_EXIFTOOL_PATH`, an explicit executable path, or `PATH`, it is preferred for wider format/tag coverage; Pearl falls back to the built-in reader if it fails. Use the compact Refresh button beside Metadata to re-run extraction for the focused asset. Metadata extraction is local and never uploads media.

## Keyboard

In the photo grid (Home and All photos, Recently added, Favorites, search results and an open album):

| Keys | What happens |
| --- | --- |
| ← → | Previous / next photo, across rows and days |
| ↑ ↓ | The photo above / below (the nearest one when a row is shorter) |
| Page Up / Page Down | A screen up / down |
| Home / End | The first / last photo of the whole list (even far outside what is on screen) |
| Ctrl+Home | The very top of the page (on Home and All photos: the overview); the focus goes to the first photo |
| Shift + any of the above | Select from where the selection started to the new photo |
| Ctrl + any of the above | Move only the focus ring; the selection stays |
| Ctrl+Space | Select or unselect the photo with the focus ring |
| Ctrl+A | Select all (the loaded photos, as Select All in the menu) |
| F | Make the photo with the focus a favorite, or no longer one; when that photo is selected, the whole selection |
| Enter | Open the photo in the viewer |
| Esc | Clear the selection |
| Ctrl+F | Go to the search box |

The photo you move to is selected, shown in the details panel and scrolled into sight. While you use the keyboard a
thin ring marks the focused photo; a click moves the focus too. The grid keys do nothing while you type in the search
box or another field, or while a list or menu is open. On a very large library, Shift+Home and Shift+End select up to
the photos Pearl has loaded around that end (up to 3,000).

On the Duplicates page:

| Keys | What happens |
| --- | --- |
| ↑ ↓ | Previous / next group |
| ← → | Previous / next copy in the group |
| Space | Keep this copy |
| Enter | Open the copy in the viewer |
| Delete | Remove this copy… (asks first) |
| Esc | Close the confirmation without removing anything |

In the viewer:

| Keys | What happens |
| --- | --- |
| ← → | Previous / next photo |
| Home / End | First / last photo |
| Space | Play or pause a video; play or stop a Live Photo's motion |
| I | Show or hide the details panel |
| + / − (or Ctrl + / −, Ctrl+mouse wheel) | Zoom in / out |
| Ctrl+0 | Fit to the window |
| R / Shift+R | Rotate right / left (view only) |
| F | Favorite |
| Esc | Close the viewer; the grid comes back on the photo you were looking at |

## Viewer

Double-click a tile or press Enter to open Basic Viewer.

- Photos: shown upright (EXIF orientation), fit, zoom, view-only rotate, and fallback to the thumbnail if the original cannot be decoded.
- Videos: playback through Windows codecs, turned the right way up.
- Live Photos: the photo with a **LIVE** badge in its top left corner; click it or press Space to play the motion (through Windows codecs), again to stop it. Export saves both the photo and its movie.
- The details panel on the right is open at first; the ⓘ button (or I) hides it and Pearl remembers your choice. The zoom reads **Fit** while the photo fits the window. Move the pointer over the photo for the ‹ › buttons.

The viewer is read-only and does not edit originals.

HEIC/HEIF files are recognized and preserved without conversion. Their thumbnails are made by the bundled decoder, and the viewer shows them from the large thumbnail. If decoding fails, Pearl keeps the original and shows a clear fallback instead of crashing.

## Trash

Move to trash hides an asset from normal Library views; no file is moved or deleted.

- Restore returns the asset to normal views.
- Permanent Delete requires explicit confirmation.
- Permanent Delete removes Pearl's thumbnails and sidecar for the item, and deletes the original only if it was copied into the library's `Originals/` folder. Photos in your library folders and iPhone destination folders are never deleted from disk.
- A Live Photo goes to Trash, is restored and is deleted together with its movie.

Pearl Photos does not auto-empty Trash.

## Backups

**Back up now** (Settings → Backups, or Library health → Catalog backups → Back up now) backs up Pearl's catalog, albums and
metadata. Your original photos are not copied by this backup. Backups are stored under:

```text
Database/Backups/
```

Each backup is checked before it counts as created. **Automatic backup: weekly, when Pearl closes** (Settings →
Backups, on unless you turn it off): when your newest backup is more than a week old, Pearl makes one as it closes.
The window goes away at once and Pearl finishes the copy by itself; if the copy does not work, Library health says so
the next time you open Pearl, and Pearl tries again the next time it closes. Pearl keeps the newest 10 manual and the
newest 4 automatic backups (automatic ones never push out yours), and also makes one before a database upgrade. The
list shows each backup's kind: Manual, Automatic, Before update or Before recovery. Use your own external backup for
your photo folders and the library folder if you need a complete media backup.

## Settings

Open Settings from the sidebar or the gear at the top right. There is no Save button: each setting is saved the moment
you change it ("Saved" shows beside it for a moment), and the page shows what is saved. It reads the library again each
time it opens.

- **General**: photo tile corners (Rounded or Square); the version, the privacy promise, and **Open guide** (this guide,
  from your computer).
- **Library**: where the library is (**Show in Explorer**); **Open another library…** (a folder that holds a Pearl
  library) and **Create new library…** (an empty folder, or a new one you make in the dialog). Pearl asks first, closes
  the library that is open and opens the other one; the closed library is not changed, and you can come back to it the
  same way. A folder with other files in it, a folder inside another library, or a folder inside one of the library's
  photo folders is refused with the reason. A new library opens empty, with **Add folder…**. Then your library folders (**Add folder…**, **Use for imports**,
  **Remove**; removing asks first and never touches the files); how much space photos, the catalog and the thumbnail
  cache take, and how much is free on the drive.
- **Import**: skip exact duplicates by default; the folder iPhone imports copy into (**Choose folder…**, or Use for
  imports in Library); a link to Import history.
- **Privacy**: no account, no network, nothing sent anywhere; the diagnostics log stays on your computer unless you
  export it yourself.
- **Backups**: **Back up now** (it copies Pearl's catalog, not your photos), **Automatic backup: weekly, when
  Pearl closes**, the last backup, the list of backups (when, in your local time, the kind and the size; the file name
  is in the tooltip), **Open backups folder**. **Restore…** on a backup brings the catalog back to that moment: Pearl
  says first what happens (changes made in Pearl since then — albums, favorites, imports — are lost; your files do not
  change), saves the catalog as it is now as a backup (Before restore) so you can change your mind, then closes the
  library and opens it again. When Library health finds a problem with the catalog, **Restore latest backup…** does
  the same with the newest backup that passes its check.
- **Advanced**: every folder Pearl keeps (library, catalog, catalog backups, Pearl Originals, thumbnails, cache,
  sidecars, logs) with **Copy path** and **Show in Explorer**; **Export manifest**; a link to Library health.

## If Pearl Says "Library needs attention"

Pearl checks its catalog every time a library opens. If the catalog is damaged or missing, Pearl does not open it and
does not create an empty one over it. You can:

- **Try latest validated backup**: restores the newest backup that passes the check. The damaged catalog is kept,
  unchanged, in `Database/Recovery/<date>/`. Afterwards Pearl shows "Recovered from: <date>" and where the damaged
  catalog was preserved. Changes made after that backup (new albums, favorites) are not in it; photos in your
  library folders are found again by the next folder check.
- **Open recovery folder**, **Choose another library** or **View details**.

Your photos are never changed, moved or deleted by recovery.

If Pearl Photos did not close normally last time (crash, power loss), it checks the catalog and finishes or closes
interrupted imports at the next start. That alone does not mean anything is damaged.

## Library health

**Library health** (in the sidebar, under Settings) answers one question: is my library OK? A check never changes your
photos. Pearl checks by itself shortly after a library opens when the last check is more than a day old; **Check now**
checks at once.

- **The status** at the top: **Healthy**, **Needs attention**, **Problem** (with what to do), **Not checked yet**, or
  **Checking…**, and when it was last checked. When something can be fixed safely, **Fix safe issues** first shows what it
  will do (for example "make 3 thumbnails again") and asks you to confirm. It only works on Pearl's own data:
  thumbnails, background tasks, leftover copies from unfinished imports and empty Trash records. It never changes or
  deletes a photo.
- **Library folders**: how many, and any that can't be reached (their photos come back when the folder does);
  **Manage folders** opens Settings → Library.
- **Review missing items…** (beside Fix safe issues, and on the Library folders, Photos copied into Pearl or Trash row)
  appears when files were deleted or moved outside Pearl. It is not part of Fix safe issues. Pearl looks at every file
  again and lists the ones that are gone while their folder is there (items of a folder or drive that can't be reached
  are never listed: they come back with it): the thumbnail Pearl still has, the name, where it was, since when, and
  what goes with it (favorite, albums, photo details). Choose all or some, then **Remove N items from Pearl**. Only
  Pearl's records are removed; no file on your disk is touched. A catalog backup (Before cleanup) is made first, so
  this can be undone from Backups. A Live Photo that lost its movie keeps its photo.
- **Catalog backups**: the last backup and how many are kept; **Back up now** and **Open** (the backups folder).
- **Background work**: thumbnails made and photo details read, "N of M", and anything that could not be processed
  (**Details**, **Try again**). It says **All done** when there is nothing left.
- **Storage**: the catalog, the thumbnail cache and the free space on the drive.
- **All checks**: one row per check with a coloured dot; click a row for its details. Missing thumbnails are made again.
- **For support** (folded): **Export diagnostic report…** shows what goes into the report before it is saved (folder
  paths only if you tick them; otherwise they are written as [path]) and then **Open folder**; **Run deep check** (slower:
  the catalog's integrity and every thumbnail); **Export manifest**; the event log; performance counters.

A dot beside Library health in the sidebar means something needs a look (amber) or there is a problem (red).

Only one Pearl Photos window can have a library open; a second window is told the library is already open.

## Diagnostics (for support)

The diagnostics log stays on your computer; Library health → For support shows it and exports a report when support
asks. The report never includes your photos, thumbnails, photo details such as places, face data or OCR text, and
leaves folder paths out unless you tick them.

CLI helpers:

```powershell
Cli\PearlPhotos.App.exe --diagnostics-summary "G:\test"
Cli\PearlPhotos.App.exe --export-diagnostics "G:\test"
Cli\PearlPhotos.App.exe --performance-summary "G:\test"
Cli\PearlPhotos.App.exe --library-health-report "G:\test" [--deep]
Cli\PearlPhotos.App.exe --recovery-status "G:\test"
```

## Selecting iPhone Items For Import

After a fresh iPhone scan, no item is selected automatically. Select explicitly:

- `All new` selects importable items the scan classified as new (and, for a Live Photo, both its photo and motion).
- `All` selects every importable item, including items that are probably already in your library.
- `None` clears the selection; ticking a tile adds or removes it (a Live Photo's two halves go together).

`Unsupported`, unreadable, possibly-iCloud-only and error items cannot be selected, and neither can items this scan
already imported or tried. Exact-duplicate skipping remains a verified, post-staging SHA-256 policy; it never deletes
either copy.

Choose an explicit destination folder before importing. The chosen folder becomes or remains a Pearl Photos Library
Folder. Import stays unavailable until the current scan is actionable, at least one importable item is selected, the
destination exists and, for an incomplete scan, `I understand` was confirmed. The confirmation shows the count and
size, the destination and whether it becomes a library folder, the duplicate policy and the incomplete-scan note.
Cancelling starts no helper and creates no Staging or destination files. Failed, timed-out, cancelled and stale
sessions cannot import. Each item is copied to `Staging/`, verified, hashed (SHA-256) and only then saved in the
folder, through the isolated helper process.

Scan-only actions are read-only and copy no media. Pearl never offers `Delete after import`: selected source objects on the iPhone are not moved, renamed, or deleted.
