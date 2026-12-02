# Third Party Notices

This notice summarizes notable dependencies of the current Pearl Photos build. See `docs/LICENSES.md` for the full dependency policy.

## Runtime Dependencies

| Component | Version | License | Use |
| --- | --- | --- | --- |
| .NET runtime libraries | .NET 8 | Microsoft/.NET licensing | Desktop and CLI runtime |
| Microsoft.Data.Sqlite | 10.0.12 | MIT | Local SQLite database access |
| SQLite / SQLitePCLRaw native packages | transitive | Public Domain / Apache-2.0 package wrappers | Local SQLite engine |
| Magick.NET-Q8-AnyCPU | 14.17.2 | Apache-2.0 (bundles native ImageMagick and its delegate libraries, e.g. libheif, libjpeg) | Local still-image thumbnails, header-only photo metadata, orientation reading |
| Magick.NET.Core | 14.17.2 | Apache-2.0 | Transitive Magick.NET API |
| System.Management | 8.0.0 | MIT | Local Windows WMI/PnP iPhone detection |
| Microsoft.ML.OnnxRuntime (with Microsoft.ML.OnnxRuntime.Managed; `onnxruntime.dll` for Windows x64 only) | 1.23.2 | MIT, Copyright (c) Microsoft Corporation | Runs People's face models on the processor (T205); loaded only while People is on |
| Microsoft.Web.WebView2 (SDK, with WebView2Loader.dll) | 1.0.4314.35 | BSD-3-Clause, Copyright (C) Microsoft Corporation; full text in `WEBVIEW2_SDK_LICENSE.txt` | Shows the Places map in Pearl's window (T199); the WebView2 Runtime itself is part of Windows and is not bundled |

## Bundled Fonts

| Font | Version | Source | License | SHA-256 | Use |
| --- | --- | --- | --- | --- | --- |
| Inter Display SemiBold | 4.1 | [rsms/inter v4.1](https://github.com/rsms/inter/releases/tag/v4.1) (`extras/ttf/InterDisplay-SemiBold.ttf`) | SIL Open Font License 1.1, Copyright (c) 2016 The Inter Project Authors; full text in `INTER_FONT_LICENSE.txt` | 0310d7a325896129730c6c8cf9a6e0f81ee258bedf77b1ff059b2a7b75f74e02 | Page titles and large headings |
| Inter Regular | 4.1 | [rsms/inter v4.1](https://github.com/rsms/inter/releases/tag/v4.1) (`extras/ttf/Inter-Regular.ttf`) | SIL Open Font License 1.1, as above | 40d692fce188e4471e2b3cba937be967878f631ad3ebbbdcd587687c7ebe0c82 | Interface text |
| Inter Medium | 4.1 | [rsms/inter v4.1](https://github.com/rsms/inter/releases/tag/v4.1) (`extras/ttf/Inter-Medium.ttf`) | SIL Open Font License 1.1, as above | 97ad806f526e41546d46365bb3a393145f75b7b1568913db74549ad8b8dba872 | Counts and badges |
| Inter SemiBold | 4.1 | [rsms/inter v4.1](https://github.com/rsms/inter/releases/tag/v4.1) (`extras/ttf/Inter-SemiBold.ttf`) | SIL Open Font License 1.1, as above | 78a843fade9d4612a5567302fb595b56976eb5fcebf4fea5a5912d638bafcde3 | Emphasis, card and section titles |

Segoe UI (a Windows system font, not bundled) is only the fallback.

## Bundled Icons

| Icon set | Version | Source | License | SHA-256 | Use |
| --- | --- | --- | --- | --- | --- |
| Phosphor Icons | 2.1.1 | [phosphor-icons/core](https://github.com/phosphor-icons/core) commit `fe23e2534cdb` (npm `@phosphor-icons/core` 2.1.1); 87 icons converted to WPF geometries | MIT License, Copyright (c) 2023 Phosphor Icons; full text in `PHOSPHOR_ICONS_LICENSE.txt` | source archive c3a5eed12517292ba4b95164379c45fd85d171f01011ba5446a22ec876f7962c; npm tarball 313332be6190b724da24107addd781799b48bf76b13963f24501112ffe1baadd | Interface icons |

Every icon is Phosphor's (since T190 the Live Photo, compact-grid and list icons are `record`, `grid-nine` and `list`,
in place of Pearl's own drawings).

## Map (Places, T199)

The map page and its data ship in `Places\` beside Pearl's executable and are read only from there (no internet).
Details, the build recipe of the map and the data licenses: `MAP_DATA.md`.

| Component | Version | License | Use |
| --- | --- | --- | --- |
| MapLibre GL JS | 5.24.1 | BSD-3-Clause (with the Mapbox, glfx.js and d3-color notices); full text in `MAPLIBRE_LICENSE.txt` | Draws the map |
| pmtiles (JavaScript) | 4.5.0 | BSD-3-Clause, Copyright 2021 Protomaps LLC; full text in `PMTILES_LICENSE.txt` | Reads the map file |
| Noto Sans Regular map glyphs (protomaps/basemaps-assets) | — | SIL Open Font License 1.1, Copyright 2022 The Noto Project Authors; full text in `NOTO_FONT_LICENSE.txt` | Place names on the map |
| World map to zoom 7 (`world-z7.pmtiles`, 55.5 MB) | OSM 2026-11-17, Protomaps basemap 4.15.2 | Map data © OpenStreetMap contributors, Open Database License (ODbL) 1.0 (https://www.openstreetmap.org/copyright); Natural Earth (public domain); Protomaps schema (BSD-3 / CC0) | The map itself; "© OpenStreetMap" is always shown in its corner |

## Face Models (People, T205)

The two models ship unchanged in `Models\Faces\` beside Pearl's executable. They run only on this computer, only after
the person turns People on; nothing about faces leaves the computer.

| Model | File | Source | License | SHA-256 | Use |
| --- | --- | --- | --- | --- | --- |
| RetinaFace MobileNetV2 | `retinaface_mv2.onnx` (12.5 MB) | [yakhyo/retinaface-pytorch](https://github.com/yakhyo/retinaface-pytorch), release v0.0.1 | MIT License, Copyright (c) 2024 Yakhyokhuja Valikhujaev; full text in `RETINAFACE_LICENSE.txt` | 3ca44c045651cabeed1193a1fae8946ad1f3a55da8fa74b341feab5a8319f757 | Finds faces and their five points (eyes, nose, mouth corners) |
| SFace | `face_recognition_sface_2021dec.onnx` (38.7 MB) | [OpenCV Zoo](https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface) ("All files in this directory are licensed under Apache 2.0 License"); contributed by Yaoyao Zhong, ONNX conversion by Chengrui Wang | Apache License 2.0; full text in `SFACE_LICENSE.txt` | 0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79 | A face's fingerprint, to tell whether two faces are the same person |

## Windows Platform APIs (not bundled)

| API | Use |
| --- | --- |
| Windows Media Foundation | Video thumbnail frames and video / Live Photo motion playback, using the codecs installed on the machine |
| Windows Portable Devices (WPD) | iPhone scan and transfer over USB |

## Optional External Tool

ExifTool is not bundled and not required: Pearl Photos reads metadata with its built-in reader. If a user or developer provides an ExifTool executable, Pearl Photos calls it locally first and falls back to the built-in reader.

| Tool | Bundled | License note | Use |
| --- | --- | --- | --- |
| ExifTool | No | Perl Artistic License / GPL dual licensing depending on distribution | Optional local metadata extraction |

## Not Included

Pearl Photos does not bundle FFmpeg, VLC, ONNX Runtime, face-recognition models, OCR engines, cloud SDKs, telemetry SDKs, installer tools, or random native binaries.
