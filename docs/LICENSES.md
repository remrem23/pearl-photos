# Dependency And License Policy

## Pearl Photos' own license

Pearl Photos is free software under the GNU General Public License v3.0 ([LICENSE](../LICENSE)), from 2026-12-02.
Every dependency below must be compatible with GPL-3.0 (MIT, Apache-2.0, BSD, OFL and public domain are).

## Policy Goal

Pearl Photos handles private personal media. Dependencies must be boring, inspectable, licensed, and necessary. No package, binary, model, codec, or dataset can enter the project without a known license and a clear reason.

## License Categories

### Green

Allowed by default after normal review:

- MIT.
- Apache-2.0.
- BSD-2-Clause.
- BSD-3-Clause.
- Public Domain.
- CC0 for code or small test fixtures when appropriate.
- OFL-1.1 (SIL Open Font License) for bundled font files only. The font may be embedded and redistributed with the
  app; it may not be sold on its own, its license text ships with the release, and a modified font must not keep a
  Reserved Font Name. Fonts are binaries, so the Binary Policy below applies (provenance, version, checksum).

### Yellow

Requires explicit review and documentation before use:

- LGPL.
- Codec libraries.
- Patent-sensitive media packages.
- Split-license packages.
- Native binaries.
- GPL tools used only outside distributed app artifacts.
- Packages with unclear transitive native components.

Yellow dependencies must have:

- License link.
- Version pin.
- Reason for use.
- Distribution impact.
- Replacement plan if licensing becomes unacceptable.

### Red

Forbidden unless the project owner explicitly approves a scope and license exception:

- AGPL in core app code.
- No license.
- Non-commercial-only models.
- Non-commercial-only datasets.
- Research-only model weights.
- Unknown binary blobs.
- Random binaries downloaded from issue comments, forums, or release mirrors.
- Dependencies that require uploading user media to a service.

## Hard Rules

- No dependency without a license.
- No model without a model license.
- No random binaries.
- No AGPL in core without explicit approval.
- No online AI SDK for MVP product features.
- No package may be added only for convenience if the platform or standard library already does the job safely.

## Dependency Intake Checklist

Every new dependency must record:

- Package name.
- Version.
- Source URL.
- License.
- License category: Green, Yellow, or Red.
- Why it is needed.
- Which project uses it.
- Whether it ships in the app.
- Whether it includes native binaries.
- Whether it touches user media or metadata.
- Whether it makes network calls.

## Approved Initial Dependencies

These are acceptable starting dependencies if the implementation needs them:

| Dependency | License Category | Use |
| --- | --- | --- |
| .NET runtime and SDK libraries | Green | Core runtime and desktop app support |
| SQLite | Green/Public Domain | Local database engine |
| Microsoft.Data.Sqlite | Green/MIT | SQLite access |
| CommunityToolkit.Mvvm | Green/MIT | MVVM helpers |
| MetadataExtractor | Green/Apache-2.0 | Basic metadata extraction if Windows APIs are insufficient |
| BLAKE3 .NET package with Apache/MIT/CC0-compatible license | Green after review | Future secondary hash support |

The project may choose not to use any listed dependency if platform APIs are enough.

## Approved Test Dependencies

These test-only packages are approved for the initial solution skeleton:

| Dependency | Version | Source | License Category | Use |
| --- | --- | --- | --- | --- |
| Microsoft.NET.Test.Sdk | 17.8.0 | NuGet | Green/MIT | Test discovery and execution for `dotnet test` |
| xunit | 2.5.3 | NuGet | Green/Apache-2.0 | Unit test framework |
| xunit.runner.visualstudio | 2.5.3 | NuGet | Green/Apache-2.0 | xUnit adapter for `dotnet test` |

## Approved Runtime Dependencies

These runtime packages are approved for the SQLite foundation:

| Dependency | Version | Source | License | Risk Category | Project | Use |
| --- | --- | --- | --- | --- | --- | --- |
| Microsoft.Data.Sqlite | 10.0.12 | NuGet | MIT | Green | PearlPhotos.Storage | Direct ADO.NET SQLite access for `Library/Database/library.sqlite` |
| Magick.NET-Q8-AnyCPU | 14.17.2 | NuGet | Apache-2.0 | Yellow/native media dependency | PearlPhotos.Media | Still-image thumbnails (small/medium JPEG cache), header-only photo metadata (`Ping`), EXIF orientation reading |
| Magick.NET.Core | 14.17.2 | NuGet transitive | Apache-2.0 | Yellow/native media dependency | PearlPhotos.Media | Core managed API used by `Magick.NET-Q8-AnyCPU` |
| System.Management | 8.0.0 | NuGet | MIT | Green/Windows API wrapper | PearlPhotos.Import | Local Windows PnP/WMI device enumeration for iPhone USB detection status only |

Notes:

- `Microsoft.Data.Sqlite` pulls `Microsoft.Data.Sqlite.Core` 10.0.12 and `SQLitePCLRaw.*` 2.1.12 transitively. (10.0.8 pulled SQLitePCLRaw 2.1.11, which NuGet Audit flags as High, GHSA-2m69-gcr7-jv3q; the bump fixes it.)
- `SQLitePCLRaw.bundle_e_sqlite3` and `SQLitePCLRaw.lib.e_sqlite3` are Apache-2.0 packages that include the native SQLite library used by the provider. This is an accepted Yellow/native-binary detail for the local SQLite database engine only; it is not a codec, media dependency, ML dependency, cloud SDK, or random binary.
- `Magick.NET-Q8-AnyCPU` includes native ImageMagick runtime files (with delegates such as libheif for HEIC/HEIF) from the official NuGet package. In `PearlPhotos.Media` it renders still-image thumbnails, reads photo headers for metadata without decoding pixels, and reads EXIF orientation. It only reads originals, makes no network calls, adds no ML capability and does not upload media. It is not used for video frames, face recognition, OCR, semantic search, or editing.
- `System.Management` is an official Microsoft package used only to query local Windows PnP/WMI device state for connected iPhone detection. It does not scan media, copy files, upload data, require an Apple account, or add cloud/ML functionality.

### NuGet Audit

NuGet Audit runs with the SDK defaults on restore and is not suppressed: no `NuGetAudit` override and no `NoWarn` for `NU19xx` warnings in any project. The latest CI builds report no package vulnerability warnings. Security warnings must never be silenced to make a build green; update or replace the package instead.

## Approved Fonts

| Font | Version | Source | License | Risk Category | Project | Use |
| --- | --- | --- | --- | --- | --- | --- |
| Inter Display SemiBold (`InterDisplay-SemiBold.ttf`, static TTF) | 4.1 | Official release [rsms/inter v4.1](https://github.com/rsms/inter/releases/tag/v4.1), `Inter-4.1.zip` → `extras/ttf/InterDisplay-SemiBold.ttf` | OFL-1.1 | Green (font) | PearlPhotos.Desktop | Page titles, the Home hero heading and large statistics (20 px and up) |
| Inter Regular, Medium, SemiBold (`Inter-Regular.ttf`, `Inter-Medium.ttf`, `Inter-SemiBold.ttf`, static TTFs) | 4.1 | The same official release, `Inter-4.1.zip` → `extras/ttf/` | OFL-1.1 | Green (font) | PearlPhotos.Desktop | All interface text and section titles (D53, T190) |

Intake record for Inter and Inter Display:

- Why: the design decision for large headings (D15) and, since T190, for all interface text (D53: the same font on every
  Windows instead of Segoe UI Variable, which Windows 10 lacks). Only the weights in use are bundled (no Bold); WPF
  cannot use variable fonts, so the files are static.
- Ship in the app as WPF `Resource`s (`Assets/Fonts`): `InterDisplay-SemiBold.ttf` 418,540 bytes, `Inter-Regular.ttf`
  411,640, `Inter-Medium.ttf` 417,300, `Inter-SemiBold.ttf` 419,744. No native code, no network calls, does not touch
  user media or metadata.
- Checksums (SHA-256): release zip `Inter-4.1.zip` 9883fdd4a49d4fb66bd8177ba6625ef9a64aa45899767dde3d36aa425756b11e
  (matches the Homebrew `font-inter` 4.1 cask); `InterDisplay-SemiBold.ttf`
  0310d7a325896129730c6c8cf9a6e0f81ee258bedf77b1ff059b2a7b75f74e02; `Inter-Regular.ttf`
  40d692fce188e4471e2b3cba937be967878f631ad3ebbbdcd587687c7ebe0c82; `Inter-Medium.ttf`
  97ad806f526e41546d46365bb3a393145f75b7b1568913db74549ad8b8dba872; `Inter-SemiBold.ttf`
  78a843fade9d4612a5567302fb595b56976eb5fcebf4fea5a5912d638bafcde3. A test checks the bundled files against these
  checksums.
- License text: `docs/INTER_FONT_LICENSE.txt` (the release's `LICENSE.txt`, unchanged), shipped in the release package
  under `Docs/`.
- Update plan: replace the files from a newer official rsms/inter release, update the version and the checksums here
  and in `THIRD_PARTY_NOTICES.md`.

## Approved Icons

| Icon set | Version | Source | License | Risk Category | Project | Use |
| --- | --- | --- | --- | --- | --- | --- |
| Phosphor Icons core (`raw/` SVGs, converted) | 2.1.1 | [phosphor-icons/core](https://github.com/phosphor-icons/core) at commit `fe23e2534cdb7bec24bd8e6bd99b3676bcf0d54f`, the source of npm `@phosphor-icons/core` 2.1.1 | MIT | Green | PearlPhotos.Desktop | Every interface icon (navigation, toolbars, tiles, details panel, viewer, import, Trash, Preferences) |

Intake record for Phosphor Icons:

- Why: the design decision for one icon set (D15) replacing the hand-drawn and mixed icons. Regular weight for the
  interface, Fill for the active navigation item and the favorite heart, Duotone for large empty-state icons.
- Ships as converted WPF geometries in `Themes/PearlIconGeometries.xaml` (generated by `tools/icons/convert_phosphor.py`
  from the 87 Phosphor icons listed in `tools/icons/icons.json`; no SVG files, no icon font, not the whole set). No
  native code, no network calls, does not touch user media or metadata. Since T190 (D53) every icon is Phosphor's:
  the Live Photo, compact-grid and list icons Pearl used to draw itself are `record`, `grid-nine` and `list`.
- Checksums (SHA-256): GitHub source archive of the commit
  c3a5eed12517292ba4b95164379c45fd85d171f01011ba5446a22ec876f7962c; npm tarball `core-2.1.1.tgz`
  313332be6190b724da24107addd781799b48bf76b13963f24501112ffe1baadd (matches the registry's published integrity
  `sha512-v4ARvrip4qBCImOE5rmPUylOEK4iiED9ZyKjcvzuezqMaiRASCHKcRIuvvxL/twvLpkfnEODCOJp5dM4eZilxQ==`; its `assets/`
  folder is byte-identical to the archive's). Every converted source SVG is listed with its own SHA-256 in
  `tools/icons/phosphor-2.1.1.sha256`, and the converter refuses a file that does not match.
- License text: `docs/PHOSPHOR_ICONS_LICENSE.txt` (the package's `LICENSE`, unchanged), shipped in the release package
  under `Docs/`.
- Update plan: download a newer tagged commit, record its archive checksum in `tools/icons/icons.json`, run the converter
  with `--update-lock`, review the hash and geometry diff, update the version and checksums here and in
  `THIRD_PARTY_NOTICES.md`.

## Windows Platform APIs

These are part of Windows, not bundled binaries:

| API | Project | Use |
| --- | --- | --- |
| Windows Media Foundation (Source Reader, COM interop) | PearlPhotos.Media | Video thumbnail frames; playback in the viewer goes through WPF's media element on the same stack. Codecs are whatever Windows has installed (HEVC needs the Windows HEVC extension; Windows N needs the Media Feature Pack) |
| Windows Portable Devices (COM) | PearlPhotos.Import | iPhone scan and transfer |

## External Tools

| Tool | Version | Source | License | Risk Category | Project | Use |
| --- | --- | --- | --- | --- | --- | --- |
| ExifTool | Not bundled | User-installed external executable | Perl Artistic License / GPL dual license, depending on distribution | Yellow/external GPL-capable tool | PearlPhotos.Media / PearlPhotos.Workers | Optional local metadata extraction through `exiftool -json -n`; used first when configured, with the built-in reader as fallback. Not downloaded, committed, or required |

ExifTool policy:

- Pearl Photos does not bundle ExifTool in the current implementation.
- Users or developers may provide an executable path with `--exiftool <path>` or `PEARL_EXIFTOOL_PATH`.
- Metadata tests use fixture JSON and fake runners instead of requiring the real executable.
- If ExifTool is missing, the built-in header reader (`MagickMetadataExtractor`) extracts metadata. Nothing waits for ExifTool.

## Codec Policy

Media codecs are a licensing risk area.

MVP policy:

- Still images: Magick.NET (bundled, Apache-2.0, see above) for thumbnails and metadata. The viewer opens JPEG, PNG, TIFF, BMP and GIF originals through WPF's built-in decoders (Windows Imaging Component), with the orientation read by Magick.NET; other formats are shown from the medium thumbnail.
- Video frames and playback: Windows Media Foundation, a Windows platform API; no codec is bundled.
- FFmpeg is not used and not bundled.
- If FFmpeg or another codec package is proposed, classify it as Yellow and document license, build, enabled codecs, patent risk, binary provenance, and distribution impact.

## AI Model Policy

MVP must not include AI models.

Future model policy:

- Model license is required.
- Model metadata is required: name, version, source, license, redistribution rights, commercial-use status, file hash, and input/output description.
- Mystery weights are forbidden.
- Random ONNX files from GitHub issues, forums, comments, or mirrors are forbidden.
- Dataset license must be understood when relevant.
- Non-commercial-only models are Red.
- Non-commercial pretrained models must not ship in commercial or public builds without explicit approval.
- AGPL models or AGPL face-recognition code must not enter core without explicit approval.
- Online model APIs are forbidden for private media features unless product scope changes.
- Local models must be optional and isolated from import correctness.
- Any ML or face-recognition proposal must complete the model policy review in `docs/FACE_RECOGNITION.md` before adding packages, model files, or runtime code.

## Binary Policy

No binary is allowed unless it has:

- Source or official release provenance.
- Version.
- License.
- Checksum.
- Reason for inclusion.
- Update plan.

Random binaries are forbidden.

## Transitive Dependencies

Transitive dependencies matter. A Green top-level package can become Yellow or Red if it brings in:

- Native codec binaries.
- AGPL code.
- No-license packages.
- Telemetry or network SDKs.
- Non-commercial model assets.

Dependency review must inspect transitive licenses before merging.

## License Documentation Location

The project must keep dependency license records in one or both places:

- `docs/LICENSES.md` for policy and notable decisions.
- A generated dependency/license report under build artifacts once package restore exists.
- `docs/THIRD_PARTY_NOTICES.md` for the concise runtime notice copied into MVP RC packages.

## Removal Rule

If a dependency's license cannot be verified, remove it before shipping. If removal is not immediate, block release and document the risk in the task and commit.
