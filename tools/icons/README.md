# Icons: Phosphor → WPF geometries

Pearl Photos draws every interface icon with one control, `PearlIcon` (`src/PearlPhotos.Desktop/Controls/PearlIcon.cs`),
from geometries converted ahead of time from [Phosphor Icons](https://github.com/phosphor-icons/core) 2.1.1 (MIT).
See `docs/DESIGN_SYSTEM.md` → Icons for the usage rules.

| File | What it is |
| --- | --- |
| `icons.json` | The manifest: the source (version, commit, checksums), the sizes, the stroke weight per size, and every icon Pearl uses (`kind` → Phosphor name, extra variants, extra sizes). |
| `phosphor-2.1.1.sha256` | SHA-256 of every Phosphor source SVG that is converted. The converter refuses a file that does not match. |
| `custom/` | Pearl's own icons in the Phosphor style (256 grid, 16-unit round strokes), read by the converter when `icons.json` names one with `"custom"`. Empty since T190 (D53): every icon is Phosphor's; Live, the compact grid and the list are `record`, `grid-nine` and `list`. |
| `convert_phosphor.py` | The converter (Python 3.10+, standard library only). |

Output (committed, do not edit by hand):

- `src/PearlPhotos.Desktop/Themes/PearlIconGeometries.xaml`: one frozen `Geometry` per `Kind.Variant.Size.Layer`.
- `src/PearlPhotos.Desktop/Controls/PearlIconKind.g.cs`: the `PearlIconKind` enum and the stroke weight per size.

## Why the stroke-based `raw/` SVGs

Phosphor publishes each icon twice: `raw/` (lines drawn with a 16-unit stroke on a 256 grid) and `assets/` (the same
lines already expanded to filled outlines). WPF anti-aliases a stroke and a filled outline the same way, so neither is
sharper by itself. The raw lines are used because:

- the weight can be chosen: 1.5 px at 16, 20 and 24 px (the outlines are fixed at 1/16 of the size: 1 px at 16 and
  1.25 px at 20, which looks grey and thin at 100 % scaling);
- the converter can snap line centres to the pixel grid, which is not possible on outlines without changing the line
  weight;
- the Fill and Duotone variants line up with the same centre lines, and the geometries are several times smaller.

## Converting

1. Get the source of the recorded commit (either works; the per-file hashes decide):

   ```
   curl -L -o core.tar.gz https://codeload.github.com/phosphor-icons/core/tar.gz/fe23e2534cdb7bec24bd8e6bd99b3676bcf0d54f
   ```

   The archive's SHA-256 is recorded in `icons.json` (`archiveSha256`); the npm tarball of `@phosphor-icons/core` 2.1.1
   has the registry integrity recorded there too, and its `assets/` are byte-identical to the archive's.

2. Run the converter from the repository root:

   ```
   python -I tools/icons/convert_phosphor.py --source core.tar.gz
   ```

   It rewrites the two output files. `git diff` should show only the icons you changed.

## Adding an icon

1. Find it on [phosphor-icons.com](https://phosphor-icons.com) (the name is the file name, e.g. `map-pin`). Only icons
   drawn with round caps and joins and without transforms are accepted (the converter says so otherwise).
2. Add an entry to `icons.json`: `{ "kind": "MapPin", "phosphor": "map-pin", "use": "where it is used" }`. Add
   `"variants": ["Fill"]` or `["Duotone"]` only when the app uses them, and `"extraSizes": [40]` only for empty states.
3. Run the converter with `--update-lock`, review the new lines in `phosphor-2.1.1.sha256`, build, and use the icon:
   `<desktop:PearlIcon Kind="MapPin" />`.
4. The icon tests check that every `Kind` used in XAML exists at the variant and size it is used with.

## Pixel snapping

For every size the converter scales the 256 grid to pixels, finds the straight horizontal and vertical lines, and
moves each to a pixel position: the centre of a pixel for the 1.5 px pen (one solid pixel with soft edges), the edge
of a pixel for the 2 px pen and for filled shapes. Points between those lines move proportionally, so curves stay
smooth; nothing moves by more than about half a pixel. `--no-snap` skips this for comparisons.

Symmetry comes first. When the lines of an axis mirror each other (or the whole shape does, within 0.15 px), they
are moved in mirrored pairs around one axis, so the icon stays mirror-symmetric:

- without a centre line the axis is the middle of the box;
- with a centre line (the cross of `grid-four`, the shaft of an arrow, the minus) the axis moves half a pixel up or
  left, because a line exactly in the middle of an even-sized box cannot sit on a pixel centre; the frame around it
  then spans an even number of pixels. At 20 px `grid-four` is 3.5-15.5 with its cross at 9.5: four 6 x 6 cells;
- when both axes are symmetric they share the axis, so a square stays square, and gaps that were equal stay equal
  (the 3 x 3 grid and the three list rows).

Snapping each line on its own instead put `grid-four`'s cross at 10.5 next to a 3.5-16.5 frame (cells of 7 and 6 px).
`PearlIconTests` renders the symmetric icons and compares mirrored pixels at 16, 20 and 24 px.

## The application icon (T115)

`make-app-icon.ps1` makes `src/PearlPhotos.Desktop/Assets/Brand/PearlPhotos.ico` from the brand logo
(`Assets/Brand/logo.png`): the pearl cut out of its grey square, transparent around it, in 16, 20, 24, 32, 40, 48, 64
and 256 px. Up to 48 px it gets a little shade and a thin outline, so it does not vanish on a light taskbar.
Windows PowerShell and WPF only, nothing to install:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\icons\make-app-icon.ps1 [-PreviewFolder <folder for one PNG per size>]
```

Used by: `ApplicationIcon` of PearlPhotos.Desktop and PearlPhotos.App, `Icon` of every window, `SetupIconFile` of
`installer/PearlPhotos.iss`. The tray icon can load it as the WPF resource
`pack://application:,,,/PearlPhotos.Desktop;component/Assets/Brand/PearlPhotos.ico`.
