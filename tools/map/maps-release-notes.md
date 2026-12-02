Detailed country maps for **Pearl Photos → Places**. Pearl downloads them itself when you press **Download** in
"Detailed maps"; you do not need to download anything from this page.

- Map data © OpenStreetMap contributors, available under the Open Database License (ODbL) 1.0:
  https://www.openstreetmap.org/copyright. These files are OpenStreetMap-derived data under ODbL; you may copy and reuse
  them under ODbL.
- Made from the Protomaps basemap 4.15.2 build of 2026-11-17 (OpenStreetMap data of 2026-11-17) with `pmtiles extract`
  over each country's border (Natural Earth, public domain) to zoom 15, then filtered for Pearl (the land, water,
  borders, roads and streets, and the names of places; no buildings or points of interest). Recipe:
  `tools/map/build-country-map.ps1` in Pearl's sources; also described in the MAP_DATA.md shipped with Pearl.
- A map larger than 1.9 GB is cut into parts (`.001`, `.002`, ...); Pearl joins them and checks every part and the whole
  map against its SHA-256.

---

Подробные карты стран для **Pearl Photos → Места**. Pearl скачивает их сам, когда вы нажимаете **«Скачать»** в окне
«Подробные карты»; скачивать что-то с этой страницы не нужно.

- Данные карты © участники OpenStreetMap, лицензия Open Database License (ODbL) 1.0:
  https://www.openstreetmap.org/copyright. Эти файлы — данные, производные от OpenStreetMap, под ODbL; их можно
  копировать и использовать на условиях ODbL.
- Сделаны из сборки Protomaps basemap 4.15.2 от 17.11.2026 (данные OpenStreetMap на 17.11.2026) командой `pmtiles extract`
  по границе каждой страны (Natural Earth, общественное достояние) до масштаба 15, затем отфильтрованы для Pearl (суша,
  вода, границы, дороги и улицы, названия мест; без домов и точек интереса). Рецепт: `tools/map/build-country-map.ps1`
  в исходниках Pearl; он же описан в MAP_DATA.md, который идёт с Pearl.
- Карта больше 1,9 ГБ разрезана на части (`.001`, `.002`, …); Pearl собирает их сам и проверяет каждую часть и всю карту
  по SHA-256.
