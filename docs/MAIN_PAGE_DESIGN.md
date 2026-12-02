# MAIN_PAGE_DESIGN.md - Pearl Light Aurora Dashboard

> **T41 (current): Home and All Photos are one page with two anchors.** The hero stays at the top; the grid of the whole
> library is under it, with the gallery toolbar (title and count, the three tile sizes, sort, Filters with the Filters
> row) that sticks to the top. The Recent Photos section and View All are gone. The sidebar highlight follows the scroll.
> See DESIGN_SYSTEM.md, Gallery Toolbar. The notes below are the history of the page.

## Implementation Status

Pearl Photos now has a Pearl Light / Aurora Pearl Glass desktop dashboard in `PearlPhotos.Desktop`.

The implemented main shell uses:

- A light pearlescent app background.
- A glass left sidebar with the provided Pearl Photos logo asset.
- Grouped navigation for Library, Import, Manage, and Settings.
- A custom integrated WPF titlebar with filename search, Import, Settings, Help, and window controls on one row.
- A hero dashboard card with the provided aurora background asset and local-first privacy messaging.
- Recent Photos tiles using thumbnail cache paths only.
- A right Info Panel using medium thumbnails first, then small thumbnails, never Originals.
- Light placeholders for pending, missing, or failed thumbnails.
- The full dashboard for an opened empty library; onboarding/welcome is only for no-library or first-run state.

## Visual Tokens

Key color tokens are implemented in WPF resource dictionaries:

- Pearl White `#F5F4F7`
- Frost Gray `#D8DEE7`
- Smoke Silver `#68707F`
- Graphite Glass `#1B1F27`
- Midnight Pearl `#23283A`
- Iridescent Lilac `#C8B6FF`
- Aqua Pearl `#AEE7E8`
- Rose Shell `#F2D4DE`
- Moonlight Blue `#8FAFD6`
- Danger Red `#FF6B7A`
- Warning Amber `#F4C76B`
- Success Mint `#7FE3B1`

## WPF Resource Files

Desktop visual resources are split into:

- `src/PearlPhotos.Desktop/Themes/PearlGlassBrushes.xaml`
- `src/PearlPhotos.Desktop/Themes/PearlTypography.xaml`
- `src/PearlPhotos.Desktop/Themes/PearlComponents.xaml`
- `src/PearlPhotos.Desktop/Themes/PearlLightTheme.xaml`

## Provided Asset Mapping

The dashboard uses the provided local `ForDesign` assets as WPF resources under `src/PearlPhotos.Desktop/Assets/`.

| Source asset | Desktop resource | Usage |
| --- | --- | --- |
| `logo.png` | `Assets/Brand/logo.png` | App/sidebar logo only |
| `background.png` | `Assets/Backgrounds/background.png` | Hero aurora background and soft app backdrop |
| `importpearl.png` | `Assets/Icons/importpearl.png` | Top Import button pearl icon only |

Icons are not pictures: every icon is a Phosphor icon drawn by `PearlIcon` (see `docs/DESIGN_SYSTEM.md`, Icons).
The PNG icons of the reference designs were removed with that change; only `logo.png`, `background.png` and
`importpearl.png` are rendered. Do not use icon-font glyphs such as Segoe Fluent Icons: Windows 10 does not ship that
font.

The reference screens live in `Pages/`. `ForDesign/` and `Design/` hold the original source assets.

## Reference Design Captures

`scripts/capture-design.ps1` builds a throwaway library from `tools/design-capture/samples` (crops of the
reference images, with EXIF) and `tools/design-capture/trash-samples`, then starts the Desktop app with
`--design-capture <dir>`. That developer-only mode renders Home, All Photos, Folder Import, iPhone Import,
Preferences, Trash, Albums, Diagnostics and the Viewer as 1672x941 PNGs, the same canvas as `Pages/*.png`
(a 1642x908 window placed 16 px from the top-left). It also renders close-ups at 100 % and 150 %: the Home
heading with the sidebar, the photo grid's toolbar, four grid tiles (a favorite, a Live Photo, a video and a
selected photo, made from copies of loaded photos) and a sheet of every icon at every size and variant. Then the
empty states: a search without results and an empty album in the capture library, and empty All Photos, Favorites,
Albums and Trash in a new, empty library next to it (Folder Import before a folder is chosen and iPhone Import without
an iPhone are the regular page captures). It uses an isolated settings file, so it never changes the developer's own
last-library or theme settings.

The local quality gate (`scripts/run-local-verification.ps1`, Full and Perf profiles) runs this capture as an
informational step and keeps the PNGs in the `design-capture/` folder of its run under
`artifacts/local-verification/`, next to `TEST_FAILURES.md` when a test failed.

## Custom Titlebar

`MainWindow` uses WPF `WindowChrome` with `WindowStyle=None` so the standard Windows titlebar is not duplicated above the Pearl Light shell. The app top row owns search, Import, Settings, Help, and minimize/maximize/close controls. Drag-to-move and double-click maximize are handled in code-behind while interactive controls remain clickable.

## Hod 22 Crispness And Layout Pass

The dashboard correction pass tightened WPF rendering and layout rules:

- `MainWindow` enables layout rounding, device-pixel snapping, display text formatting, and ClearType rendering.
- Text and icon parents avoid container opacity/effects; translucent brushes and separate image/background layers are used instead.
- Pearl scrollbars replace the default square gray WPF scrollbars in dashboard scroll regions.
- The sidebar navigation scrolls independently from the header and storage card so smaller window heights stay usable.
- Window controls use larger centered hit targets and the top command bar has a transparent drag surface.
- Recent Photos uses a compact primary toolbar: View All, large grid, compact grid, list, sort, and a secondary Filters entry point. Advanced filters stay collapsed until requested.
- Hero content stays on a sharp foreground layer over `background.png` with a translucent readability overlay.

Do not add `Effect`, `Opacity`, `LayoutTransform`, or scale transforms to containers that include dashboard text or icons without checking for blur at 100%, 125%, and 150% Windows scaling.

## Hod 23 Micro-Polish Pass

The dashboard now separates page visibility from sidebar selection state:

- `Home` selects the full dashboard with the hero card and Recent Photos.
- `All Photos` selects the photo-grid anchor/state without sharing the Home highlight.
- Home does not show a navigation count because its dashboard mixes photos and videos. All Photos shows the photo count; the hero reports photos and videos separately.
- `Settings` is one sidebar entry (T26); Privacy Center is gone, Privacy is a section of Settings.

Topbar icon buttons use a ghost style: no permanent circular border, a soft hover fill, and tooltips for icon-only controls. Window controls use a dedicated compact style so hover/focus states do not draw a large outlined pill.

The hero card clips `background.png`, the translucent readability overlay, and the foreground content to the same rounded container. Import action cards use the provided iPhone/folder icons inside soft pastel tiles, and the import-history action uses a vector arrow instead of ASCII text.

Recent Photos uses visual-first photo tiles. Filenames and dates are available through selection, tooltips, and the Info Panel, but the default dashboard gallery does not show permanent filename/date footers under every thumbnail. Overlay badges remain reserved for media states such as Video, Raw, or future Live Photo indicators.

## Hod 37 RC1 UI Sweep

The RC1 bug sweep tightened practical layout and interaction issues:

- Recent Photos controls wrap instead of clipping on narrower windows.
- Home and All Photos are separate active anchors, but both keep the hero/dashboard visible.
- Sidebar iPhone Import and Folder Import now open separate import destinations.
- Supported still thumbnails are processed by a bounded local job pass after Desktop imports.
- Photo tiles have hover/focus feedback and an inline favorite heart overlay.
- Basic Viewer Fit mode constrains photos to the viewport, with a heart-only favorite control.
- Trash uses Pearl cards instead of the raw tabular layout.
- Desktop dates use `dd.MM.yyyy` / `dd.MM.yyyy HH:mm`.

## Component Direction

Current components:

- `SidebarNavigation`: grouped local navigation with disabled post-MVP placeholders.
- `TopCommandBar`: filename search, Import action, Settings, Help, and integrated window controls.
- `PearlHeroCard`: local-first promise, trust badges, import action cards, stats.
- `PhotoGrid`: recent thumbnail tiles and light placeholder states.
- `InfoPanel`: selected preview, filename/date/media badge, available human metadata first, working local file/export/album actions, collapsed technical details, and safe Trash action.
- `StorageCard`: local library size/status summary.

## Safety Rules

- Grid tiles load only thumbnail paths.
- The Info Panel loads only medium/small thumbnails.
- Originals are not decoded for the grid or dashboard preview.
- Albums and Duplicates (exact copies, T13c) are implemented. People and Places are disabled sidebar placeholders labelled "Later"; cloud, OCR, semantic search and faces are off / post-MVP.
- The Move to Trash action continues to use the existing safe local Trash service and confirmation flow.

## Limitations

- True acrylic blur is not used; WPF simulates glass with light surfaces, gradients, borders, and restrained shadows.
- Graphite Glass and Midnight Pearl are stored preferences only; Pearl Light is the only rendered theme. The reference images for accepted pages are in `Pages/`.
- Perfect responsive collapse behavior and grid virtualization remain future polish.
- Advanced video playback, alternate iPhone backends, Companion app, libimobiledevice, and the duplicate-management screen are not in the MVP (see [ROADMAP.md](ROADMAP.md)).
