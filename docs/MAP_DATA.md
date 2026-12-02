# Map data (Places)

Pearl Photos ships a simple world map for "Places" (the map of where photos were taken). It is read only from the
installation folder (`Places\world-z7.pmtiles`); Pearl never downloads map tiles and the map page cannot reach the
internet.

## Data and licenses

- **Map data © OpenStreetMap contributors**, available under the **Open Database License (ODbL) 1.0**:
  https://www.openstreetmap.org/copyright (the licence: https://opendatacommons.org/licenses/odbl/1-0/).
  The map always shows "© OpenStreetMap" in its corner.
- The map file `world-z7.pmtiles` is OpenStreetMap-derived data under ODbL. It is stored unencrypted in the
  installation folder (`Places\`) and may be copied and reused under ODbL.
- Low-zoom data: **Natural Earth** (public domain; "Made with Natural Earth").
- Basemap schema and the build the file was taken from: **Protomaps** basemap 4.15.2 (code BSD-3-Clause, map design
  CC0; https://github.com/protomaps/basemaps). "Protomaps © OpenStreetMap".
- The land-cover layer of the Protomaps basemap (derived from ESA WorldCover, CC BY 4.0) is **not** in this file.

## How the file was made

OpenStreetMap data of **2026-11-17** (replication time 2026-11-17T04:00:00Z), Protomaps basemap 4.15.2, zooms 0 to 7:

1. `pmtiles extract https://build.protomaps.com/20261117.pmtiles world-z7-raw.pmtiles --maxzoom=7` (go-pmtiles 1.31.2);
2. `python tools/map/filter.py world-z7-raw.pmtiles world-z7.pmtiles 7` (keeps land, water without streams, country and
   region borders, highways and major roads, the names of countries, regions, cities and towns in the local language,
   English and Russian; drops buildings, points of interest, land use, minor roads, paths and rail).

`tools/map/build-world-map.ps1` does both steps. Result: 55 546 757 bytes,
SHA-256 `ebfeea269b256dcae35b531f1c335667b9d601f329b24da4f4cce5363f9d55ec` (made again, the tiles and the metadata are
the same; only the order of the metadata keys may differ).

## Detailed country maps (T203)

The person may download the detailed map of any country in the list Pearl ships
(`src/PearlPhotos.Desktop/Places/Catalog/country-maps.json`, beside the exe as `PlacesCatalog\country-maps.json`). Pearl
downloads nothing until they press **Download**; the list, the sizes and the SHA-256 of every file come with Pearl.

- **Made by** `tools/map/build-country-map.ps1 -Country GEO,PRT,JPN` from the same Protomaps build as the world map
  (OSM data of 2026-11-17): the country's border from Natural Earth 1:50m (public domain, `tools/map/data`) widened by
  ~5 km (`country-region.py`), `pmtiles extract --region --maxzoom=15`, then `filter.py` with `PEARL_MAP_MODE=country`:
  the layers and names of the world map plus the streets (medium and minor roads), villages, hamlets, suburbs,
  neighbourhoods and streams. No buildings, POIs, land use, paths or rail.
- **Published** as files of a GitHub release (`maps-20261117` in `remrem23/pearl-photos-releases`); a map over 1.9 GB is
  cut into parts `<ID>.pmtiles.001`, `.002`... (GitHub takes files under 2 GiB). The data is ODbL like the world map.
- **On the computer**: `<library>\Maps\<ID>.pmtiles` (checked), `<ID>.pmtiles.download` while it comes, `<ID>.json` (what
  was asked, how far it is checked, the server's ETags). Each part and the whole map are checked against their SHA-256;
  a download goes on from the byte it reached after a pause, a dropped connection or a closed Pearl (HTTP Range with
  If-Range); a part that does not match is fetched once more, then the download stops as damaged.
- **On the map**: a downloaded country is drawn over the world map from zoom 6 where its file has tiles (its streets from
  zoom 10-12); elsewhere the world map shows. All without the internet.

Pilot (2026-11-20): Georgia 64.9 MB, Portugal 173.7 MB, Japan 886.0 MB (about a third of the full Protomaps data of the
country: 206 MB, 578 MB, 2.6 GB).

### Publishing the maps (PM)

```powershell
# 1. Build (or rebuild) the countries; the parts and country-maps.json go to -OutputDirectory.
powershell -ExecutionPolicy Bypass -File tools\map\build-country-map.ps1 -Country GEO,PRT,JPN -Pmtiles <pmtiles.exe> -PythonPackages <folder with pmtiles 3.8.1> -OutputDirectory <release folder>
# 2. The release of the maps, once (notes: the data licence and the recipe).
gh release create maps-20261117 --repo remrem23/pearl-photos-releases --title "Pearl Photos country maps (OSM 2026-11-17)" --notes-file tools\map\maps-release-notes.md
# 3. Its files (every part; nothing else of the folder).
gh release upload maps-20261117 --repo remrem23/pearl-photos-releases <release folder>\GEO.pmtiles <release folder>\PRT.pmtiles <release folder>\JPN.pmtiles
# 4. Check: a piece of a published file (206, Content-Range), and its size.
curl.exe -sL -r 0-99 -o NUL -w "%{http_code} %{size_download}\n" https://github.com/remrem23/pearl-photos-releases/releases/download/maps-20261117/GEO.pmtiles
# 5. The list Pearl ships, then a new Pearl.
copy <release folder>\country-maps.json src\PearlPhotos.Desktop\Places\Catalog\country-maps.json
```

A country in the list whose files are not published yet is answered 404 by GitHub: Pearl says so and tries later. Publish
first, then ship the list.

## Software of the map page

| Component | Version | License | File |
| --- | --- | --- | --- |
| MapLibre GL JS | 5.24.1 | BSD-3-Clause (with the Mapbox, glfx.js and d3-color notices it carries) | `MAPLIBRE_LICENSE.txt` |
| pmtiles (JavaScript) | 4.5.0 | BSD-3-Clause, © Protomaps LLC | `PMTILES_LICENSE.txt` |
| Noto Sans Regular (map glyphs from protomaps/basemaps-assets) | — | SIL Open Font License 1.1, © 2022 The Noto Project Authors | `NOTO_FONT_LICENSE.txt` |
| Microsoft Edge WebView2 SDK | 1.0.4314.35 | BSD-3-Clause, © Microsoft Corporation | see THIRD_PARTY_NOTICES.md |

The map runs in **Microsoft Edge WebView2**, part of Windows 11. Pearl never installs it; without it the page says so.
