# Design System

## Design Direction

Pearl Photos uses Pearl Glass Minimalism: a photo-first layout, restrained glass surfaces, and pearl accents only where they clarify state or draw attention to important actions.

The UI must feel quiet, precise, and protective. It is a library for personal memories, not a social feed or AI showcase.

## Theme

Current baseline: **Pearl Light / Aurora Pearl Glass** for every page. The accepted page designs are the reference images in the repository's `Pages/` directory (`design.png`, `designFolderImport.png`, `designIphoneImport.png`, `designPhotoViewer.png`, `designPreferences.png`, `designTrash.png`); new UI work matches them and does not redesign accepted pages.

| Theme | Status |
| --- | --- |
| Pearl Light / Aurora | ✅ Implemented, the default |
| Pearl Dark (the same Pearl at night, D14) | ✅ Implemented (T14c) |
| Match Windows (D15) | ✅ Follows Windows' app mode as it changes |

Graphite Glass and Midnight Pearl are cancelled (D14). The choice is in Settings → General → Appearance → Theme (Light,
Dark, Match Windows): saved and drawn at once, in every open window.

**Pearl Dark (T14c).** `Themes/PearlDarkBrushes.xaml`, the same keys as Pearl Light: a deep near-black with a lilac cast
(`#100F17`, never pure black, never grey), glass panels a little lighter than it (`#1D1B28` at 92 %) with a thin light
edge (`#E6DFFF` at 18 %), warm white text (`#F6F3FB`, `#E3DFEC`) and a muted grey-lilac (`#A59FB8`), a lighter lilac
accent (`#A391FF`) that reads on the dark, quieter status colours (mint `#6FCF9E`, amber `#E3B964`, coral `#F27E8B`) on
dim chips of their hue. Accents and selection follow the theme (the selected tile's mat is a deep lilac); photo overlays
do not. The background picture is `Assets/Backgrounds/background-dark.png`, a dark haze with a faint lilac glow along
the light picture's swirl (`scripts/make-dark-background.ps1` makes it from the light one). Small text is at least
4.5:1 in both themes (T14e darkened Pearl Light's secondary greys: `MutedBrush` `#5F6784`, the sidebar counts, the
placeholders); a test checks the main pairs.

**Tokens (T14a).** Every colour, gradient, shadow and the background picture is a named key in the theme's palette
(`Themes/PearlGlassBrushes.xaml` for Pearl Light), named by role (`SurfaceBrush`, `HighTextBrush`, `MutedBrush`,
`AccentBrush`, `DangerBrush`, `PearlSidebarCountTextBrush`, `PearlToolbarButtonHoverBrush`, `PearlPanelShadow`,
`PearlBackgroundImage`…), never by colour. No page, component, dialog or code writes a colour of its own (a test
enforces it; the only exceptions are the scroller's two invisible heartbeat brushes and the design capture's canvas).
Photo overlays (tile badges, durations, the select circle, the heart, the hover scrim, the viewer's LIVE badge and side
buttons, the marquee) are keys of their own in `Themes/PearlPhotoOverlays.xaml`, the same in every theme, which every
palette merges.

**Switching on the fly (T14b).** `ThemeManager` replaces the palette in the application's resources; everything refers
to palette keys with `DynamicResource`, so every open window (main window, viewer, dialogs) follows at once, without a
restart. Photo overlays stay `StaticResource` (the grid's tiles do not pay for a lookup). The title bar goes dark
through `DWMWA_USE_IMMERSIVE_DARK_MODE` with a dark palette. Match Windows listens to Windows' app mode
(`AppsUseLightTheme`, `UserPreferenceChanged`). The choice is saved as `theme`: `Light`, `Dark` or `MatchWindows`
(older files hold `PearlLight`, `GraphiteGlass` or `MidnightPearl`, which read as `Light`; only Pearl Light was ever
drawn). A new palette is a file with the same keys (a test checks the parity). `scripts/capture-design.ps1 -AllThemes`
captures every page in each theme;
`scripts/compare-design-capture.ps1` compares two captures pixel by pixel, outside the capture's own noise.

Current implementation status:

- `PearlPhotos.Desktop` uses Pearl Light resources for the shell, sidebar, hero card, photo grid, Info Panel, and shared page surfaces.
- Every icon comes from one set, Phosphor Icons, drawn by `PearlIcon` (see Icons). The only pictures are the logo, the Import button's pearl, the backgrounds and the Home and Folder Import illustrations.
- The standard Windows titlebar is replaced by a WPF `WindowChrome` top command row containing search, Import, Settings, Help, and window controls.
- The theme is stored locally as `Light`, `Dark` or `MatchWindows`.
- Menus and tooltips share one themed look (`PearlContextMenuStyle`, `PearlMenuItemStyle`, the ToolTip style); a menu
  item's header takes the item's colour, so a removing item (`PearlDangerMenuItemStyle`: Trash, Delete Album) is red.
  Menus, text boxes and drop-down lists have Pearl's own templates (T14c): WPF's own draw a light icon column, a system
  blue frame and a system blue highlight with black text, which do not follow a theme.
- Every window's title bar (main window, viewer, dialogs) follows the theme from the moment it shows and when the theme
  changes (`ThemeManager` keeps the loaded windows). Windows' own message boxes and folder picker stay Windows'.
- The Library Grid uses thumbnail-first tiles and soft light placeholders.
- Heavy blur, animated effects, and noisy decorative gradients remain intentionally absent.

## Color Tokens

| Token | Hex | Use |
| --- | --- | --- |
| Obsidian Graphite | `#111317` | App background, deepest panels |
| Graphite Glass | `#1B1F27` | Main surfaces, navigation, toolbars |
| Midnight Pearl | `#23283A` | Raised surfaces, selected rows, viewer chrome |
| Smoke Silver | `#68707F` | Secondary text, inactive icons, borders |
| Frost Gray | `#D8DEE7` | Primary body text on dark |
| Pearl White | `#F5F4F7` | High-emphasis text and focused icons |
| Iridescent Lilac | `#C8B6FF` | Primary accent, selected import/session state |
| Aqua Pearl | `#AEE7E8` | Secondary accent, info state |
| Rose Shell | `#F2D4DE` | Gentle highlight, empty states |
| Moonlight Blue | `#8FAFD6` | Links, metadata emphasis |
| Success Mint | `#7FE3B1` | Success/imported state |
| Warning Amber | `#F4C76B` | Warning/skipped state |
| Danger Coral | `#FF6B7A` | Error/trash/permanent delete state |

## Pearl Light Dashboard Components

Implemented WPF resource dictionaries:

- `PearlGlassBrushes.xaml`
- `PearlTypography.xaml`
- `PearlComponents.xaml`
- `PearlLightTheme.xaml`

Implemented shell components:

- Glass left sidebar with grouped navigation and the Pearl Photos logo.
- Integrated top command bar bound to filename search and existing Import navigation.
- Hero card with "Your memories, beautifully safe." and local-first trust badges.
- The gallery: the grid of the whole library under the hero, with its sticky toolbar (see Gallery Toolbar), thumbnail
  cache files only.
- Right Info Panel using medium/small thumbnails and read-only metadata.
- Light placeholders for missing or pending thumbnails.

## Color Rules

- Pearl White is the Pearl Light dashboard background.
- Graphite Glass and Midnight Pearl provide text contrast and deep accents without making the interface look heavy.
- Obsidian Graphite remains available for future dark viewer chrome and dark themes.
- Iridescent Lilac is the primary accent but must be used sparingly.
- Success, warning, and danger colors are semantic and must not be reused as decorative accents.
- Avoid screens dominated by one accent color. Photos should supply most of the color.

## Typography

Decision D15. Everything is defined in `Themes/PearlTypography.xaml`; pages use its named styles and never a literal
`FontSize` (a test enforces this).

**Fonts**

- Interface text and section titles (D53, T190): **Inter 4.1**, bundled as static TTFs (`Assets/Fonts`: Regular,
  Medium, SemiBold; OFL-1.1, see `THIRD_PARTY_NOTICES.md`), referenced as
  `/PearlPhotos.Desktop;component/Assets/Fonts/#Inter` with `Segoe UI` as the fallback. The same font on every Windows;
  no Bold is bundled (nothing uses it). Counts and numbers use tabular digits (`Typography.NumeralAlignment`), so a
  number that changes keeps its width.
- Large headings (20 px and up): **Inter Display SemiBold 4.1**, bundled the same way, referenced as
  `/PearlPhotos.Desktop;component/Assets/Fonts/#Inter Display` with Segoe UI as the fallback. No variable TTFs (WPF
  cannot select their axes).

**Scale**

| Style | Font | Size / line height | Weight | Use |
| --- | --- | --- | --- | --- |
| `PearlDisplayTextStyle` | Inter Display | 36 / 44 | SemiBold | Home hero heading |
| `PearlPageTitleStyle` | Inter Display | 24 / 32 | SemiBold | Every page and dialog title (all the same) |
| `PearlStatNumberStyle` | Inter Display | 24 / 28 | SemiBold, tabular digits | Counts and sizes in hero and summary cards |
| `PearlSectionTitleStyle` | Inter | 18 / 24 | SemiBold | Section titles, the day headers of the photo grid, empty-state headings |
| `PearlCardTitleStyle` | Inter | 15 / 20 | SemiBold | Card titles |
| `PearlBodyTextStyle` / `PearlBodyStrongTextStyle` | Inter | 14 / 20 | Regular / SemiBold | Page subtitles, descriptions |
| `PearlUiTextStyle` (the default) / `PearlUiStrongTextStyle` | Inter | 13 / 18 | Regular / SemiBold (emphasis, active) | Lists, navigation, table cells, small headings |
| `PearlCaptionTextStyle` / `PearlCaptionStrongTextStyle` | Inter | 12 / 16 | Regular / SemiBold | Metadata, hints, secondary lines |
| `PearlEyebrowTextStyle` | Inter | 12 / 16 | SemiBold, muted | Group labels, sentence case ("Library", not "LIBRARY") |
| `PearlBadgeTextStyle` | Inter | 12 / 16 | Medium, tabular digits | Counts in the sidebar, badges |
| `PearlTileBadgeTextStyle` | Inter | 11 / 14 | SemiBold | Only the tiny badges on photo tiles and thumbnails (LIVE, VIDEO, durations) |

Controls that are not TextBlocks use the `PearlFontSize*` tokens (`Body`, `Ui`, `Caption`...).

**Rules**

- Nothing under 12 px except tile badges (11 px). No half sizes (10.5, 11.5, 12.5...).
- Weight follows the role, not the page: the styles set it; pages do not mix Medium and SemiBold for the same role.
- Line height is fixed per style (`LineStackingStrategy=BlockLineHeight`), so rows and cards keep their rhythm.
- **One text mode** everywhere (T43): `TextFormattingMode=Ideal`, `TextHintingMode=Auto`, `TextRenderingMode=Auto`
  (ClearType when Windows has it on), set once in the base TextBlock style and on every window; no page, control or
  heading overrides it. `Display` formatting was dropped: its GDI-compatible metrics round every letter's width to a
  whole device pixel, which at 125 and 150 % left uneven gaps between letters ("Conn ect", "charg e") and thin broken
  strokes; the same happened with the static Segoe UI, so it was the mode, not the variable font. The design capture's
  text lab (`capture-design.ps1 -Only text`) shows the modes side by side at 100, 125 and 150 %.
- **Moving text sits on whole device pixels**: the scrubber's capsule and bubble, the sticky day header and the gallery's
  toolbar are moved by render transforms rounded to the device-pixel grid (at 125 % a whole unit is 1.25 px), and no
  text is scaled by a transform.
- No capital-letter eyebrows: WPF has no letter spacing, and tight capitals look cramped.
- Labels must stay readable at 100%, 125%, and 150% Windows scaling.

## Layout

- Main shell uses a left navigation rail or compact top navigation depending on window width.
- Photo grid is the primary surface.
- Viewer should minimize chrome while keeping essential actions discoverable.
- Metadata panel is secondary and may dock to the side.
- Import progress and reports should be calm and factual, not celebratory.
- Diagnostics can be denser because it is an operational screen.

## Page Shell

Every page is built from the same parts, so the app reads as one system (the Home page is the reference):

- **Left edge.** Page content starts at the left edge of the content area, under the search box's left end. No page
  centres its content or limits it with a `MaxWidth` column, and no page adds its own few pixels of left margin.
- **Top.** The page header is the first thing on the page, at the content area's top (the same height on every page).
- **Right-hand panel.** Pages with a side panel (Library: photo details; Trash: the selected item) give it the width
  `PearlSidePanelWidth` (308, `Themes/PearlComponents.xaml`). Never a number of its own. The import pages have none.
- **One scroller per page.** A page scrolls as a whole. The import pages pin their actions in a bar under the card
  (`ImportPageLayout`); a card holding a list that scrolls by itself (iPhone Import's grid) fills the page instead
  (`IsCardFilled`), so the list has a height and virtualizes.
- **Debug text** (load counts, raw status lines) does not appear on pages; Library Health → For support is the place for
  operational detail.

## Page Header

`PageHeader` (`Controls/PageHeader.cs`, style in `Themes/PearlComponents.xaml`) is the one header every page starts
with:

```xml
<desktop:PageHeader Icon="Trash"
                    Title="Trash"
                    Subtitle="Items in Trash stay local and can be restored until you permanently delete them.">
    <desktop:PageHeader.Actions>
        <Button Content="Refresh" Command="{Binding RefreshTrashCommand}" Style="{StaticResource PearlToolbarButtonStyle}" />
    </desktop:PageHeader.Actions>
</desktop:PageHeader>
```

- **Icon tile.** The page's icon (24 px, Regular, the icon grey) in a 40 px tile with 12 px corners
  (`PearlHeaderTileBrush`, `PearlHeaderTileBorderBrush`), as on the Trash reference design.
- **Title.** `PearlPageTitleStyle` (Inter Display 24), 14 px after the tile, trimmed past 720 px. `TitleAccessory`
  shows one element right after it (the open album's "more" button).
- **Actions.** `Actions`, on the right of the title row: pill buttons (`PearlToolbarButtonStyle`) or a toolbar (the
  grid's view toggles, sort and Filters).
- **Subtitle.** One muted Body line under the whole row, starting at the page's left edge; hidden when empty. It says
  what the page is (or counts, such as the open album's items), never a status.
- Below the header, 20 px to the content (10 px on the photo pages, where the filter bar can follow).

Pages using it: All Photos, Recently Added and Favorites (one header bound to the page), the open album, Albums,
Trash, Folder Import, iPhone Import, Import history, Settings, Library Health.

## Empty State

`EmptyState` (`Controls/EmptyState.cs`, style in `Themes/PearlComponents.xaml`) is what any page or panel shows when it
has nothing to show:

```xml
<desktop:EmptyState Style="{StaticResource PearlEmptyStateCardStyle}"
                    Icon="Albums"
                    Title="No albums yet"
                    Text="Select photos and choose Add to Album to create one."
                    ActionText="..." ActionCommand="{Binding ...}" />
```

- A 40 px **Duotone** icon (the icon grey over the accent at 20 %), a short `PearlCardTitleStyle` title, **one** muted
  Body line, and an optional pill button (`PearlPillPrimaryButtonStyle`), centred in its space.
- `PearlEmptyStateCardStyle` puts it on the light content card (page content); without it, it sits on whatever panel
  holds it.
- Short English text: the title says what is missing, the line says what to do. The button only when there is one
  clear next step that works from there (Import from Folder, Clear filters).

Where it is used:

| Place | Title | Action |
| --- | --- | --- |
| All Photos, empty library | No photos yet | Import from Folder |
| Recently Added, nothing imported | Nothing imported yet | Import from Folder |
| Favorites, none | No favorites yet | none |
| Search or filters without results | No results | Clear filters |
| Open album, empty | This album is empty | none |
| Albums, none | No albums yet | none (an album is created from selected photos) |
| Trash, empty | Trash is empty | none |
| Import history, none | No imports yet | Import from Folder |
| Folder Import, no folder chosen | Choose a folder to add | Choose Folder (with "or drop a folder here · Type a path · Which files?") |

## Spacing

Use a 4 px base spacing scale:

- `4`: tight icon/text gaps.
- `8`: control padding and compact row gaps.
- `12`: standard internal spacing.
- `16`: panel spacing.
- `24`: section spacing.
- `32`: major content separation.

## Corners And Surfaces

- Standard radius: 8 px or less.
- Buttons, tiles, panels, and cards should not use exaggerated pill shapes.
- Do not place cards inside cards.
- Use glass effects only for navigation, viewer chrome, and lightweight overlays where depth helps.
- Avoid decorative blur blobs, orbs, and generic gradients.

## Photo Grid

- Grid tiles should maintain stable aspect-ratio containers.
- Desktop tiles size responsively from the available grid width and avoid a large dead gap at the right edge on common RC window sizes.
- Users can choose rounded or square thumbnail corners in local Appearance settings; the selection ring, the mat and the
  focus ring follow that shape.
- Loading placeholders must not shift layout when thumbnails arrive.
- Failed thumbnail state uses a quiet icon and local error affordance.
- Videos need a duration badge and play indicator.
- Trashed assets do not appear in the normal grid.
- Photo tiles are visual-first: do not show filename/date footers under every thumbnail. Use hover tooltips, selection, and the Info Panel for file details.
- Overlay badges are for media state only, such as Video, Raw, Favorite, or future Live Photo support.
- The heart is on every tile, always (see Photo Tile States). A tile never gets effects (shadows, blur) of its own.

## Gallery Toolbar

Home and All Photos are **one page with two anchors** (T41, the owner's mock `artifacts/pm/gallery-toolbar`): the hero
(statistics, import cards) always stands at the top, the grid of the whole library under it. Home is the top of the
page, All Photos the start of the grid. Choosing either in the sidebar glides there (from another page: at once); the
catalog, the filters and the selection stay, nothing is hidden or reloaded. The sidebar's highlight follows the scroll:
Home while the hero is on screen, All Photos once the toolbar sticks to the top, Home again when it comes loose (it
sticks when its place reaches the top and comes loose only 5 px below it, so the highlight never flickers). The window's
title says the active anchor ("Pearl Photos — All Photos").

- **The toolbar** stands under the hero and, once scrolled to the top, sticks there for as long as the grid is on
  screen. One row (T44, the owner's choice "C · floating capsule", `artifacts/pm/header-viewer`): the title
  (`PearlSectionTitleStyle`, 18 px, no icon tile) and the count in `MutedBrush` ("1,284 items", with a filter "59 of
  1,284 items" of the whole library; a page's own choice such as Favorites is not a filter), then on the right the three
  tile sizes on a soft track (`PearlFilterChipBrush`, radius 10; `PearlSegmentToggleStyle`, the chosen one white with a
  `PearlSegmentChosenBorderBrush` hairline and the accent icon), the sort and **Filters** (32 px pills,
  `PearlCapsulePillToggleStyle`: `PearlCardBrush` with the same hairline, radius 10) with a badge of the chosen filters
  (`PearlCountBadgeStyle`: `AccentBrush` with `PearlOnAccentTextBrush`).
- **Stuck** it floats as a glass capsule (`PearlGalleryCapsuleStyle`): 10 px from the top of the grid's area, along the
  tiles' edges, radius 16, `PearlGalleryCapsuleBrush` (the theme's surface at 86 %: the photos show through it, muted;
  WPF has no live blur) with a `PearlGalleryCapsuleBorderBrush` hairline and a soft neutral shadow (three rounded
  `PearlCapsuleShadeStyle` layers under it, black at 2 % each, wider and lower in turn; no effect, no coloured glow); no inner gradients, no frame around the title. In the page
  (under the hero) the same row stands without the capsule; it fades in and out in 150 ms (at once when Windows turns
  animations off), the row itself never moves or changes size.
- **The Filters row** opens in the toolbar (and sticks with it): type chips **All / Photos / Live / Videos** (and Raw
  when the library has raw files) with their counts for the other filters as they are (`PearlFilterChipStyle`: 32 px,
  `PearlFilterChipBrush`; chosen: `PearlFilterChipSelectedBrush` with an `AccentBrush` outline and
  `PearlFilterChipSelectedTextBrush`; the count quieter after the label), **♥ Favorites** (not on Favorites itself),
  a hairline, then **Date**, **Camera** (typed; "Camera" until something is typed), **Source** (an import), **GPS** and
  **Clear** (only when something is chosen). Every choice applies at once (typing a camera after a 350 ms pause); there
  is no Apply or Refresh. Chosen while the toolbar is stuck, the grid shows the start of the filtered photos under it (the
  hero does not come back). Nothing left: the grid's empty state "No photos match these filters" with **Clear filters**.
  The hero's numbers are always the whole library's.
- **Under it**, also stuck: the filter banner (T33) and the selection bar. With the Filters row open the banner only
  names an import (the row shows the rest).
- **Recently Added and Favorites** have the same toolbar without the hero; an **open album** sticks its own header
  (the album's title in the same style, the count, ⋯, a **Back to Albums** pill) the same way.
- The sticky day header goes under the toolbar (pushed up by the next day, it slides behind it); the year scrubber's
  month bubble stays below both. Ctrl+Home goes to the very top of the page.
- Built as one overlay over the scroller (`GalleryToolbarHost`) that keeps its room in the page (`PhotoGridAnchor`, the
  toolbar's height) and moves only by a render transform from the scroll handler, in the same frame as the grid: no
  layout per frame. Stuck, the whole toolbar (capsule, shadow, text) is drawn once into a bitmap (`BitmapCache`, ClearType
  on) instead of again in every scroll frame, made once the capsule's fade has ended; in the page and while it fades it is
  drawn live. A short grid gets room below it, so All Photos can always be scrolled to.

## Sticky Day Header

When a day's header leaves the top of the photo grid (All Photos, Recently Added, Favorites, search, an open album; large
and compact grids and the list), a copy of it sticks to the top as a small glass pill over the photos (T44,
`StickyDayPill`): the date (`PearlUiStrongTextStyle`, `HighTextBrush`) and the day's count ("1 item", "48 items",
`MutedBrush`) inside it, on `PearlDayPillBrush` with a `PearlDayPillBorderBrush` hairline, radius 14, at the left of the
grid. The count is in the pill, so the scrubber's month bubble at the right never meets it. The photos scroll under it. When the next day's header comes within the band's height, it pushes the sticky one up pixel by pixel
(as in Apple Photos and iOS lists) and takes its place; no fade, no flicker. It never takes clicks, has no effect, and
changes its text only when the day changes. It sits under the gallery's stuck toolbar (T41), never over it; hidden while
the toolbar stands in the page.

## Year Scrubber

The right edge of the photo grid (All Photos, Recently Added, Favorites, search results, an open album) is the year
scrubber, `PearlYearScrubber` (T25, concept "Pearl Pill"). It is the grid's only scrollbar and sits in the grid's right
margin (50 px); it never takes the keyboard (the grid keeps arrows, Page Up/Down, Home/End).

- **No track line.** At rest only a small capsule, 4 × 28 px, `PearlScrubberRestBrush` (muted, about 45 %), 7 px from
  the right edge. It never disappears, so the scrubber can be found.
- **Awake** (the grid scrolls, the pointer is in the 24 px at the edge, or the capsule is dragged): the capsule becomes
  6 × 36 px `AccentBrush` with a 1 px white rim (`PearlIconInverseBrush`), the year labels fade in, and the bubble shows.
  1.5 s after the last activity everything fades back to rest. Fades: 160 ms in, 320 ms out (opacity only); with
  Windows animations off, the states switch at once.
- **Year labels**: one element drawn in OnRender (`PearlYearScrubberLabels`), `PearlFontFamily` at
  `PearlFontSizeCaption` (12), Medium, `MutedBrush`, right edge 23 px from the scrubber's edge; a 3 px dot
  (`PearlScrubberDotBrush`) on the capsule's line instead of a tick. The active year is SemiBold `AccentBrush`, its dot
  too. Each year sits where it starts in the catalog (proportional, like the capsule). Labels keep at least 24 px apart;
  the active, first and last year always show (the active one wins when they collide). One year: no labels at all.
- **Bubble**: attached to the capsule's left (10 px gap), 30 px high, radius 15, `PearlScrubberBubbleBrush` glass with
  `GlassBorderBrush`, `PearlUiStrongTextStyle` in `HighTextBrush`, tabular digits, "May 2024" (month and year). It covers
  the active year's label next to it (it says the year). While dragging it is larger by its size of type (15 px text,
  34 px high), never by a scale transform; it moves on whole device pixels. No DropShadowEffect. It never covers what it
  would hide (T43): it keeps below the gallery's toolbar (on Home: below the toolbar under the hero, so never over the
  hero) and the sticky day header, and off every day header on screen (their count is at the right edge, beside it):
  at the free place nearest to beside the capsule, 4 px off a band; with no free place (the hero fills the view) it
  does not show.
- **Honest**: the capsule always shows where the grid really is (proportionally), at every moment: it is moved only by
  the grid's own scroll ticks, in the same frame as the grid, also while it is dragged; it never moves without the grid
  and never runs ahead of it.
- **Dragging** is relative, with finer zones to the left (the owner's choice on the scrubber-feel mock, variant C): when
  the capsule is grabbed, a virtual place v starts where the capsule is; each mouse move adds the vertical movement times
  a gain, v stays on the track, and the grid is asked for v's proportional position. The gain depends on how far the
  pointer is left of the scrubber's left edge (the mouse is captured): within 56 DIP (or over or right of the scrubber)
  ×1, from 56 to 170 DIP ×¼, beyond 170 DIP ×1/12. While the hand stays over the scrubber the capsule ends under it, as
  before; after a fine stretch it may not, and coming back to ×1 goes on from where v is, without a jump. While dragging,
  two bands over the grid show the zones: `PearlScrubberZoneBrush` with a dashed `PearlScrubberZoneLineBrush` line at the
  band's left edge, and a label in the middle ("×¼ finer", "×1/12 finest"; Caption, SemiBold, `AccentBrush`, on
  `PearlScrubberBubbleBrush` with the zone line as border, radius 8); they go when the drag ends. The grid catches up with
  the target exponentially (time constant 95 ms, "very soft"; no overshoot; about 0.3-0.5 s to rest; a target more than
  2.5 screens away lands 1.5 screens short at once and glides the rest); after the release it finishes calmly to the last
  target, the capsule with it, nothing goes back. Clicks on a year or the track work as before (near: a glide, far: at
  once with a short fade); the capsule goes there with the grid.
- **Hidden** when everything fits on screen (the whole catalog loaded and nothing to scroll), on Home, and on pages without
  the grid.
- **Performance**: the catalog's date runs are sorted once (`PhotoYearTimeline`); each scroll tick costs one binary search,
  a new bubble text only when the month changes, the labels redrawn only when the year changes, and one capsule move per
  frame (`CompositionTarget.Rendering`). Animations touch only the scrubber's layers, never the grid.

## Photo Tile States

One tile template serves the grid (large and compact) and Home's recent photos; list rows have the same states. The
photo fills the tile; every state is a layer of its own over or under it, so no state moves the photo, is cut by its
rounded corners, or hides another state. Overlays a state does not need stay Collapsed.

| State | What shows |
| --- | --- |
| Idle | The photo with a 1 px hairline (`PearlTileHairlineBrush`), the heart at 45 % |
| Under the mouse | A light top gradient (`PearlTileHoverScrimBrush`, 56 px) and an empty check circle fade in (120 ms); the heart goes to full opacity. The ring does not change |
| Current (single click, shown in the details panel) | A 2 px accent ring at the tile's edge; no mat, no check |
| Selected (Ctrl+click, check circle, selection mode, marquee, keyboard) | The photo moves in 6 px (compact 4) on a light lilac mat (`PearlSelectionMatBrush`), the 2 px accent ring, a filled check |
| Selected, under the mouse | All of the selected state plus the hover gradient (hover only adds) |
| Keyboard focus | An ink ring (`PearlFocusRingBrush`), 2 px, 3 px outside the tile; the grid keeps an 8 px gutter at the left so the first column's ring is not clipped |
| Keyboard focus on a selected photo | The outer ink ring and the inner accent ring together |
| Favorite | The heart is coral (`PearlFavoriteBrush`), filled and fully opaque |
| Selection mode (at least one photo selected) | Every tile shows its empty check circle; a click selects or deselects |

Geometry comes from one place (`PearlComponents.xaml`): tile radius R = 13 (compact 10), the selected photo's radius
R minus the inset (7, compact 6), the focus ring R + 5 (18, compact 15); square thumbnails use 0 everywhere. The
selection ring is always 2 px and the hairline 1 px. The lift under a tile is a flat shade (`PearlTileShadeBrush`),
never an effect.

Corners of a tile:

| Corner | Element | Notes |
| --- | --- | --- |
| Top left | Media badge (LIVE, Video, RAW) | 8 px in (compact 6); compact tiles show the icon alone (a 20 px chip) |
| Top right | Check circle | 22 px (compact 20) in a 28 px target, 8 px in (compact 6); on the tile, so it stays put when the photo moves in. Empty: white 2 px ring on `PearlCheckIdleFillBrush` (`PearlCheckHoverFillBrush` under the pointer); selected: accent fill with a white check |
| Bottom left | Video duration | 8 px in (compact 6) |
| Bottom right | Heart | A 28 px round glass button (`PearlTileGlassButtonBrush`, `PearlTileGlassButtonBorderBrush`), 6 px in (compact 4), Heart 16 in `PearlIconStrongBrush`; on a favorite filled `PearlFavoriteBrush`. Turning it on pulses it once (120 % and back, 180 ms) |

The media badge, the duration and the heart sit on the photo and move in with it on the mat.

List rows: a 40 px leading column with the check circle (an outline on the row's light surface, hidden until the row
is under the mouse, in selection mode or selected), the mat (`PearlSelectionMatBrush`) and the 2 px ring (R 12) when
selected, the ring alone for the current photo, the ink focus ring outside, and a heart that is always there
(`PearlIconBrush` at 60 %, coral and filled on a favorite). Row surfaces: `PearlListRowBrush`, `PearlListRowHoverBrush`.

## Viewer

- Photo viewer:
  - Fit-to-window by default, with no scrollbars around a fitted photo; they appear only when zoomed in past Fit.
  - The photo area never takes the keyboard (the window handles the viewer's keys): no focus frame around the photo.
  - The filmstrip keeps room for the current thumbnail's ring (3 px outside it): the ring shows whole at the strip's
    edges too.
  - Basic zoom in/out, fit, and 100% controls. The zoom says **Fit** while the photo is fitted, else its real size in %.
  - Layout (T44): the photo in the middle with no frame; the top bar (back, the name over the date, the tools, the
    count); the filmstrip at the bottom, centred; round ‹ › buttons (44 px, `PearlViewerSideButtonStyle`) beside the
    photo, shown while the pointer is over it, hidden where there is no previous or next photo.
  - The details panel on the right is open by default; the ⓘ button (`PearlViewerToolToggleStyle`) or **I** hides and
    shows it, and the choice is remembered (`viewer_info_panel_visible`). No second picture of the photo in it; the Info
    and Details tabs stay (Details has its own content).
  - Mouse wheel zoom is supported in the image viewport.
  - Rotation controls are view-only; they do not modify Originals.
  - Orientation is applied once from the file itself (EXIF for stills, container for HEIF), with manual rotation layered on top. See [ORIENTATION.md](ORIENTATION.md).
  - Background stays Obsidian Graphite / Midnight Pearl for media contrast.
  - Missing or unsupported originals show calm copy and never imply deletion or repair.

- Video viewer:
  - Windows Media Foundation playback through WPF only, turned by the video's track rotation.
  - Play/pause is v1; advanced scrub/mute polish can follow later.
  - Playback failures show a concrete local codec message.

- Live Photo viewer:
  - Opens the logical still with a **LIVE** badge on the photo itself (T44, `PearlLiveBadgeButtonStyle`): the Live icon
    and LIVE on a light pill (`PearlLiveBadgeBrush`), 12 px inside the photo's top left corner, tooltip "Click or press
    Space to play". A click on it or Space plays the motion in the photo's frame; again stops it; at the end the still
    comes back. While it plays the icon's ring turns. No Play card; the details panel has one line ("Live Photo · 2.1 s
    of motion"). A photo without motion has no badge.
  - Motion playback depends on Windows codecs; when unavailable the still stays visible with a clear message.
  - Motion resources remain preserved and traceable.

## Import Experience

- Import is a task flow, not a wizard maze.
- Import pages use one template (`ImportPageLayout`, T32a; Folder Import, and iPhone Import since T32b): the PageHeader with an
  `Import history →` link on the right, **one main card** whose content changes with the page's state, and an **action
  bar** pinned under it. No side summary panel: the few useful facts go in the bar. The card is **as tall as its
  content**: below it is the page's background, never an empty white card. The whole card takes a dropped folder and
  lights up (`PearlDropZoneActiveBrush`, accent border) while one is dragged over the page.
- The action bar: on the left a status line (a summary such as "Includes subfolders.", what is going on, or **why the
  primary button cannot be used**); on the right the secondary buttons, then **one primary button**. A disabled primary
  keeps its real label ("Add 1 329 items"); the reason is the text on the left, never the button's label. The bar shows
  only while a choice is made or work goes on (Ready, Working). The empty page, the result and an error have their
  buttons in the card, next to what they act on: a bar with nothing to report would be one more empty strip.
- The primary button is solid: `PearlAccentButtonStyle` (`PearlAccentSolidBrush` fill, `PearlOnAccentTextBrush` white
  text, 4.9:1; darker on hover and press; disabled `PearlAccentSolidDisabledBrush` with muted text) and
  `PearlDangerSolidButtonStyle` for a destructive action (4.6:1). Give it a string (`Content="Import"`): its text
  follows the button's colour. The app-wide TextBlock style (PearlTypography) sets every TextBlock's Foreground, which
  turned the white label of filled buttons grey (2.1:1 on the iPhone page); content built of its own TextBlocks binds
  their Foreground to the button's.
- Safety is said once, in the subtitle ("Your files are never changed."); the details go in the confirmation before a
  copy (count, source folder, duplicate policy, space needed and free). Options are real: no checkbox that cannot be
  changed. The only option of Folder Import (Skip exact duplicates) sits in the choice it belongs to (Copy).
- Choices between ways of doing something are choice cards (`PearlChoiceCardStyle`): a radio mark, a title, an optional
  "Recommended" chip, one or two lines of consequences.
- The chosen folder is shown by its **name** (card title size) with the path under it, small and muted, shortened in
  the middle ("C:\Users\…\Trips\Summer 2024"; the full path is the tooltip), and Change on the right.
- Folder Import states and texts: Empty (a small hero: the folder illustration `PearlFolderIllustration`, "Add a folder
  of photos", one line, the solid Choose Folder, then "Type a path · Which files?"; under it "Your library folders" with
  each folder added in place, its count and whether it can be reached, and "Manage folders →" to Settings → Library, shown
  only when there are any), Scanning ("Looking for photos and videos… N files so far"), Ready (one counts line, two rows
  of sample pictures (up to 16), the two choice cards and what the chosen way does: "Adds 1 329 items · needs no extra
  space" / "Copies 1 329 items · needs 3.2 GB"; bar "Includes subfolders." · Choose another folder · Add N items / Copy N
  items…),
  Working (Add: "Adding <name> · 640 of 1 329 checked", Show photos; Copy: "Copying 120 of 1 329 · 4 duplicates
  skipped", Stop with "Stops after the current file. Copied items stay."), Done (a result that reads as one: the
  success check, CheckCircle Fill 40 in `PearlIconSuccessBrush`, and a page-title-size line "1 200 photos copied" /
  "40 photos added" / "Stopped · 176 copied"; where they went, "Copied into your Pearl library from <name>" / "Added to
  your library from <name>"; figures as chips (`PearlStatChipStyle`): Copied, Already in library, Not copied after a
  Stop, and Failed (only when any, `PearlWarningStatChipStyle`, with Details and a reason per file); two rows of the
  pictures added with "+N" as the last tile; the solid Show these photos and Add another folder), Error (a compact card:
  the warning icon, one plain sentence, the path, the solid Choose Folder).
- iPhone Import's **showcase** (T32b rework, "a showcase, each thing once"; `ImportPageLayout.Showcase`, above the card on
  every step): `HeroAuroraBrush` with the card border, 18 px corners; on the left the phone (`PearlPhoneIllustrationStyle`,
  the former DeviceHero's phone drawn from `PearlPhoneArt*` tokens; grey and faint while no iPhone is connected); on the
  right the name (`PearlSectionTitleStyle`; "No iPhone connected"), a status chip (green `PearlSuccessChipBrush` /
  `PearlSuccessTextBrush`: Ready, Import finished; amber warning chip: Locked, Not trusted, Scanning, Scan failed,
  Importing; grey `PearlNeutralChipBrush` / `PearlNeutralTextBrush`: Not connected) and a small line (Ready: "Not scanned
  yet"; choosing and copying: "Scan finished today 14:05 · what Windows showed over USB ⓘ" with the honest tooltip; Done:
  "Imported today 14:22"). While choosing and copying, a row of large numbers (`PearlStatNumberStyle` in 104 px boxes):
  Found, New, Already in library, Videos, Can't import are radio buttons that filter the grid (the chosen one has the
  accent frame and `PearlChoiceSelectedBrush`), and Selected · size (the number in the accent) is not clickable. Last, the
  safety line once: Privacy "Your iPhone is only read", Check "Every copy is checked", Lock "Stays on this PC" (16 px
  accent icons, caption text). The page subtitle no longer repeats the promise.
- iPhone Import's steps under the showcase (`IPhoneImportState`): Not connected (three step cards, `PearlStatChipBrush`
  with a solid accent number circle: "Connect with a USB cable" / "Unlock your iPhone" / "Tap Trust"; then "Having
  trouble?" on the left and the solid Check for iPhone on the right), Not ready ("Unlock your iPhone and tap Trust" and a
  sentence; Check again on the right), Ready ("Ready to look at your iPhone", "Pearl lists what's on the iPhone first.
  Nothing is copied until you choose.", "Last import from this iPhone: 14 Oct · 840 items" when known; Scan iPhone on the
  right), Scanning ("Looking at your iPhone… 2:14", an indeterminate `PearlProgress`; the bar: "Nothing is copied while
  Pearl looks." · Stop), Scan failed (the warning icon at 24, one sentence, Scan again, Having trouble?), Reviewed (the
  card fills the page: an amber line with I understand for an incomplete scan; the toolbar "Showing New · 842" and Select
  All new · All · None, Include videos; the grid; the bar: "842 selected · 3.1 GB" or why Import waits, Save to <folder>
  Change or Choose a folder…, Skip exact duplicates, Import 842 items…), Importing ("Copying 120 of 842 · 2 duplicates
  skipped", the progress, the last photos copied, the grid dimmed; the bar: "Keep the iPhone connected and unlocked." ·
  Stop), Done ("840 items imported" with no path; "Saved to D:\Photos\iPhone · from iPhone 15 Pro · your iPhone wasn't
  changed"; the warning banner; Imported / Already in library / Not imported / Failed with Details; the pictures; Show
  imported photos and Import more). Every card is as tall as its content.
- iPhone Import's **grid tile**: a 92 px placeholder (`PearlPlaceholderBrush`, `PearlTileCompactCornerRadius`; Photos or
  Video icon until previews exist), a LIVE or VIDEO badge at the top left (`PearlTileBadgeBrush`; LIVE's tooltip "Photo
  and motion are copied together."), the check circle at the top right (`PearlCheckIdleFillBrush`, accent with a white
  check and an accent frame when ticked), the file name under it, trimmed. The whole tile toggles. An item that can't be
  imported is shown at half strength without a check circle, and its tooltip says why. Rows of as many tiles as fit
  (132 px with 10 px gaps) in a virtualizing list.
- Progress of long work uses `PearlProgress`: a rounded 8 px track (`PearlProgressTrackBrush`), a pearl fill
  (`PearlProgressFillBrush`, lilac to aqua) that glides to each new value (350 ms, ease-out), and a soft shimmer
  (`PearlProgressShimmerBrush`) that sweeps across the filled part, rests 350 ms and sweeps again. An unknown amount
  (counting a folder) is a faint full track with the shimmer. Only render transforms are animated (no layout, no
  effects); the shimmer runs at 30 frames a second and only while the bar is on screen. With Windows animations off
  (reduced motion) there is no shimmer and new values show at once.
- Under the progress a strip of the last 6–8 files processed fades in (pictures decoded small off the UI thread and
  turned upright by their EXIF orientation with the viewer's loader, a neutral placeholder until then or for videos;
  two new pictures at most per update, so each stays a moment). Progress text, bar and strip update at most four times a second
  (`ThrottledProgress`), never once per file, and never query the database per file.
- Progress shows scanned, staged, imported, skipped duplicates, unsupported, and failed counts.
- "Skip exact duplicates" is shown as a checked, recommended import option. Turning it off must look intentional and should explain that duplicate copies will be imported as separate local assets.
- Duplicate skips use Warning Amber only for the count, not the whole screen.
- Successful imported count uses Success Mint.
- Failed count uses Danger Coral and links to details.
- Import reports are persistent through Import history.
- **Import history** (T33) is cards, never a table (no `DataGrid`): month headings ("October 2026", `PearlSectionTitleStyle`)
  and one card per import, newest first, in a virtualizing list (only cards on screen are made; each asks for its
  pictures once, with one indexed query). The card (`PearlCardBrush`, card border, 16 px corners, sized by its content):
  a 46 px tile in `PearlChoiceSelectedBrush` with the source icon (Phone or Folder, 24 px, accent); the name in
  `PearlSectionTitleStyle`; a status chip (dot and word: Completed `PearlSuccessChip*`, Partly done / Stopped /
  Interrupted / Importing the warning chip, Failed `PearlDangerChipBrush` / `PearlDangerTextBrush`, Cancelled
  `PearlNeutralChip*`); "to <folder>" (an iPhone import) or "from <folder>" (a folder copy), shortened in the middle;
  "840 added · 2 duplicates skipped" with " · 3 failed" in `PearlWarningTextBrush` only when something failed; the time
  on the right ("Today 15:33", "13 Oct 15:33", "2 Mar 2025"); up to eight 72 px pictures from the grid's thumbnail cache,
  the last "+N" when there are more; Show photos (`PearlBarSecondaryButtonStyle`, the solid button is kept for one-off
  tasks) and the ⋯ menu (Show in Explorer, Details, Copy session ID). Details opens in the card: the failures in plain
  words and "What you can do". The session ID is never shown.
- **The grid's filter banner** (T33): when the grid is narrowed by something its toolbar doesn't show (an import, or the
  choices of the closed Filters row), a banner under the toolbar says what and how many ("Showing photos from iPhone 15 Pro, 15 Oct
  · 36 items"; `PearlChoiceSelectedBrush` with an accent border, the Filter icon, `PearlUiStrongTextStyle`), with
  **✕ Show all photos** (`PearlBarSecondaryButtonStyle`) on the right, and the page subtitle names the import. Show all
  photos clears those filters in one catalog load.

## Duplicates Experience

The Duplicates page (T13c) follows the approved mock-up: a summary on top, the filters and sort, the result of the last
action, then the groups as cards in a virtualized list (`Views/DuplicatesView.xaml`). Theme resources and PearlIcon only.

- **Summary** (`HeroAuroraBrush` card, like iPhone Import's showcase): two copies of the first group, tilted and
  overlapping (white frames, `PearlPanelShadow`, the Duplicates icon in an accent dot); without groups a lilac circle
  with the icon (the green check of "nothing found" is the card's, once: `CheckCircle` Fill 40 on `PearlSuccessChipBrush`).
  The title says the state once ("63 groups of exact copies", "12 groups found so far", "No exact copies found yet",
  "No exact duplicates"). The numbers (Groups, Extra copies, **Can be freed** in the accent, in Pearl Originals, in your
  folders) are stat boxes (`PearlStatNumberStyle`). Under them either the check line (green `CheckCircle` 16, "Checked
  today 14:05 · …") or the check's progress ("Checking for exact copies · 1 240 of 3 050" with a `PearlProgress`).
- **Toolbar**: the filters as a segment track (`PearlSegmentRadioStyle`, the count in `MutedBrush`), "Sort:" and a
  ComboBox on the right.
- **Result line**: green (`PearlSuccessChipBrush`, `PearlSuccessBorderBrush`, CheckCircle) when done; amber (warning chip,
  Info) when nothing was done or Pearl stopped; red with a 2 px border (`PearlDangerChipBrush`, `PearlDangerChipBorderBrush`,
  Warning) for an incident. A title, a sentence, and ✕.
- **Group card** (`PearlCardBrush`, 16 px corners, accent border when it has the keyboard): "3 copies" in
  `PearlSectionTitleStyle`, tags (size each, ✓ Exact copy, LIVE · motion identical in green / differs in amber), and the
  extra copies in a green tag on the right. Copies are 248 px tiles in a wrap panel: the picture (164 px, the thumbnail
  cache, a placeholder until then), LIVE and favorite badges, the green **Keep** pill; under it the place in bold with
  its tag (Your folder grey, Pearl Originals lilac, Drive offline / Cloud only / File not found amber), the path on one
  line (ellipsis, full path in the tooltip), the date and "In N albums" in the accent, and ⋯. The copy that stays has a
  `PearlSuccessBorderBrush` frame on `PearlSuccessChipBrush`; one that can't be kept is faded with a not-allowed cursor;
  the keyboard's copy has the focus ring. Then "Suggested: …" in green, and the footer: the hint (amber when the main
  action is off, saying why) and **Keep all** (`PearlBarSecondaryButtonStyle`) and **Keep selected, remove N…**
  (`PearlBarPrimaryButtonStyle`, its tooltip says why it is off).
- **Confirmation** (`DuplicateRemovalWindow`): the album dialogs' Pearl window (`SurfaceBrush`, 24 px corners), never a
  message box. Title "Keep 1 copy, remove 2"; the files in a `PearlStatChipBrush` box, each as on a copy card (✓ Keep in
  green / ✕ Remove in red, the place in bold with its tag, where it goes on the right in `MutedBrush`, and the path inside
  the place on one line, shortened in the middle; the full path in the tooltip); "Copies in your folders" with two `PearlChoiceCardStyle` options (a
  disabled one fades and shows Windows' reason in amber); the Pearl Originals note; the transfer checkbox
  (`PearlOptionCheckBoxStyle`, on); the re-check line; **Cancel** (secondary, focused, Esc) and **Remove N copies**
  (`PearlDangerSolidButtonStyle`: white text on red, not the default button).
- **Empty and checking states**: a `PanelBrush` card under the summary that says something the summary doesn't ("Nothing
  to tidy up" with Check again; "Checking…" with what happens meanwhile and two promises) — never the same title twice.

## Trash Experience

- Trash uses Danger Coral only for destructive actions.
- Restore is visually primary inside Trash.
- Permanent delete requires confirmation with exact count.
- Empty Trash is not automatic in MVP.

## Settings

One page (T26), one name everywhere: the sidebar's **Settings**, the title bar's gear (tooltip "Settings") and the
PageHeader (the `Settings` icon, "Settings", "Saved on this computer the moment you change them."). There is no Privacy
Center entry: Privacy is a section.

- **Layout**: the glass panel with the six sections on the left (`PearlNavRadioStyle`, a caption under each name:
  General, Library, Import, Privacy, Backups, Advanced) and the section on the right: its title
  (`PearlSectionTitleStyle`) and one line of what it is for (`SettingsSectionSubtitle`), then groups. The side column
  (300 px, gone under 1 100 px) has the brand card, Quick links (`PearlQuickLinkButtonStyle`: Library folders, Import
  history, Back up catalog, which opens Backups and runs nothing, Library Health) and "Stored locally".
- **Groups and rows**: a group title (`PearlSettingsGroupTitleStyle`) over a card (`PearlSettingsGroupStyle`: `PanelBrush`,
  `SoftBorderBrush`, radius 12); a row (`PearlSettingsRowStyle`, the last one `PearlSettingsLastRowStyle`) is a title
  (`PearlSettingsRowTitleStyle`) and a line of explanation (`PearlSettingsRowCaptionStyle`) on the left, its control on
  the right, a hairline between rows. Choices of two are a segment (`PearlSettingsSegmentTrackStyle` with
  `PearlSegmentRadioStyle`); on or off is `PearlOptionCheckBoxStyle`; actions are `PearlToolbarButtonStyle` pills, the
  one main action of a section `PearlPrimaryButtonStyle`. Theme resources only.
- **Saving**: every setting is written to the settings file the moment it changes, on top of what the file holds, then
  read back: the page shows what is stored. "Saved" (`PearlSavedNoticeStyle`, `PearlSuccessTextBrush`) shows beside it
  for 2.5 s. A change that cannot be written goes back to the stored value and says why in the section's notice
  (`PearlSettingsNoticeStyle`; the window has no status bar). No Save and no Refresh button: the page reads paths,
  storage, folders and backups again whenever it opens.
- **Sections**: General (photo tile corners; About: version, the privacy promise, the local User Guide shipped as
  `Docs/User Guide.md`); Library (location with Show in Explorer; library folders as rows with "Used for imports" as a
  tag, Use for imports, Open in Explorer and Remove, which asks first and never touches the files; storage in four
  numbers: photos and videos, catalog, thumbnail cache, free on the drive); Import (skip exact duplicates by default;
  the iPhone import folder, the same as Use for imports; Import history); Privacy (one card of promises: no account, no
  network, what stays local, the diagnostics log exported only by you); Backups (Back up catalog now, "the catalog, not
  your photos", the last backup, the list, Open backups folder); Advanced (data locations with their names, a line each,
  the path shortened in the middle, Copy path and Open in Explorer; Export manifest; Library Health).
- **Not shown** because nothing works behind them: themes (until T14), the diagnostics switch, a backup schedule
  (T28), Language, Start with Windows, Check for updates, Welcome screen, Date format, Default Home view. Their old
  values in the settings file are still read and kept.
- **First run**: Welcome, Choose Library, Privacy (the same promises, no switches), Start. No theme and no diagnostics
  step.

## Library Health Experience

One page (T27; it replaces Diagnostics, and its Background work card replaces the Jobs page) answering "Is my library
OK?". The sidebar entry **Library Health** (the shield-check icon) sits under Settings; a dot beside it
(`PearlHealthNavDotStyle`) shows only for Needs attention (amber) and Problem (red). Settings → Advanced and Settings'
quick link lead here. The page reads its folders, backups, storage and event log again whenever it opens and follows
the status model (`LibraryShellViewModel.LibraryHealth`, see LIBRARY_HEALTH_AND_RECOVERY.md §7); there is no Refresh.

- **Header**: PageHeader (`Privacy` icon, "Library Health", "Checks your catalog, folders and backups. Your photos are
  never changed.") with **Check now**.
- **Status card** (`PearlHealthStatusCardStyle`): a halo with the state's icon (`PearlHealthStatusHaloStyle`,
  `PearlHealthStatusIconStyle`), the state in a word ("Healthy", "Needs attention", "Problem", "Not checked yet",
  "Checking…" with a quietly turning quarter ring, `PearlHealthSpinnerStyle`), one sentence (for a problem, what to do)
  and "Checked today 14:02". The border takes the state's colour. **Fix safe issues** (primary) shows only when the
  check found safe fixes; it shows the plan and asks before anything runs.
- **Three cards** (`PearlHealthCardStyle`, a title line `PearlHealthCardTitleStyle`, amber when it needs a look):
  Library folders ("3 folders, all found" / "1 unavailable: Drive E", Manage folders → Settings → Library), Catalog
  backups ("Last backup 2 days ago" / "No catalog backup yet", "N backups kept. Originals are not copied.", Back up now,
  Open), Background work ("Working in the background" with a thin progress bar `PearlHealthProgressStyle`, thumbnails and
  photo details "N of M", "2 items could not be processed" with Details and Try again; "All done").
- **Storage**: one line, catalog · thumbnail cache · free on the drive.
- **All checks**: the six areas and the other checks as rows (`PearlHealthCheckRowStyle`): a dot of the state
  (`PearlHealthDotStyle`), the name, one sentence; a click opens the details. The words are the status model's:
  Unfinished imports (never "Staging"), Thumbnails (never "Cache"); a missing thumbnail "will be made again".
- **For support** (`PearlHealthSupportExpanderStyle`, folded): the diagnostic report (Export diagnostic report… opens
  `DiagnosticExportWindow`: what the report holds, what is never in it, "Include folder paths" off by default, every
  path then written as [path]; afterwards "Saved: …" and Open folder), Run deep check, Export manifest, the event log
  (filter and table) and the performance counters.
- **Gone**: the lifetime Errors / Warnings / Assets tiles (they counted log events, not problems), Refresh, the empty
  rows before the first check, and the Jobs page.

## Accessibility

- All text and controls must meet WCAG AA contrast against their actual background.
- Keyboard navigation is required for import, grid selection, viewer close, Trash restore, and diagnostics export.
- Do not rely on color alone to communicate imported, skipped, failed, selected, or trashed states.
- Respect Windows reduced motion settings.
- Controls must remain usable at 125% and 150% scaling.

## Icons

One set, one control. Every interface icon is a [Phosphor Icons](https://github.com/phosphor-icons/core) 2.1.1 icon
(MIT, see `docs/THIRD_PARTY_NOTICES.md`) converted ahead of time to WPF geometries by `tools/icons`, and drawn by
`PearlIcon` (`src/PearlPhotos.Desktop/Controls/PearlIcon.cs`):

```xml
<desktop:PearlIcon Kind="Trash" />                                  <!-- Regular, 20 px, colour from the parent -->
<desktop:PearlIcon Kind="Heart" Size="16"
                   Variant="{Binding IsFavorite, Converter={StaticResource FillWhenTrue}}" />
<desktop:PearlIcon Kind="Albums" Variant="Duotone" Size="40" />     <!-- empty state -->
```

| Size | Where |
| --- | --- |
| 16 | Inside text rows and small chips: details-panel and list rows, tile badges and hearts, selection checks, checkbox marks, dropdown and link arrows, window buttons, Home feature chips |
| 20 (default) | Sidebar, top bar, grid toolbar, viewer toolbar, cards and section lists |
| 24 | Page-header icon tiles (Settings, Trash), the viewer's back arrow, an import page's error or failed-scan mark |
| 32, 40 | Only where a large icon is the point: the sidebar storage card (32), empty states (40, Duotone) and an import's result check (40, Regular/Fill) |

| Variant | Use |
| --- | --- |
| Regular | Everything by default: line icons. |
| Fill | The chosen navigation item (automatic: `PearlNavRadioStyle` turns its icon solid and accent) and the favorite heart (`FillWhenTrue` on `IsFavorite`). |
| Duotone | Large empty-state icons and the storage card: the Regular lines over the same shape in the accent at 20 % (`PearlIconDuotoneBrush`). |

- **Weight.** One pen for every icon: 1.5 px at 16, 20 and 24 px (2 px at 32 and 40), round caps and joins. The
  geometries are scaled to each size beforehand and their straight lines snapped to pixel centres, so they are crisp
  at 100 % and evenly anti-aliased at 125 % and 150 %. `PearlIcon` is always exactly Size x Size and rounds its layout.
- **Colour.** `PearlIcon` draws in its `Foreground`, inherited like text, so the button that holds it decides: icon
  buttons give `PearlIconBrush` (the one icon grey), glass buttons `PearlIconStrongBrush`, the view-mode toggles grey
  and accent when chosen, danger tiles red. Outside a button set `Foreground` to a theme brush: `PearlIconBrush`,
  `PearlIconStrongBrush`, `PearlIconInverseBrush` (white on accent or dark badges), the badge tints
  `PearlIcon{Lilac,Teal,Rose,Indigo,Blue,Sky,Success,Danger}Brush`, `AccentBrush`, `DangerBrush` (the heart). Never a
  hex colour.
- **Never scale an icon**: no `LayoutTransform`, scale `RenderTransform` or `Viewbox`; pick the size instead. Do not
  draw icons as `Path`s, text characters (♥ ✓ ✕ □), emoji or icon-font glyphs (Segoe Fluent Icons is not on Windows
  10).
- **Pictures that are not icons**: `logo.png`, the Import button's `importpearl.png`, `background.png` and the
  illustrations on Home and Folder Import (phone, folder).
- **Live Photo** is Phosphor's `record` (two rings; Fill: a disc inside a ring) since T190 (D53): every icon is
  Phosphor's, none drawn by Pearl. It is not Apple's symbol. The grid's view buttons are `grid-four`, `grid-nine` and
  `list`.
- Icon-only buttons need a tooltip and a hit target of at least 28 px; text buttons are fine for rare or irreversible
  actions such as "Delete Permanently".
- Do not put icons under a parent with `Opacity`, `BlurEffect` or `DropShadowEffect`: WPF then renders them as soft
  bitmaps. Use translucent brushes on the surface instead.

Icons by meaning (the `Kind` names are in `PearlIconKind`):

| Meaning | Kind | Phosphor |
| --- | --- | --- |
| Home, All Photos, Recently Added, Favorites | `Home`, `Photos`, `Recent`, `Heart` | house, images, clock-counter-clockwise, heart |
| People, Places, Albums | `People`, `Places`, `Albums` | users, map-pin, cards-three |
| iPhone Import, Folder Import, Duplicates, Trash | `Phone`, `FolderImport`, `Duplicates`, `Trash` | device-mobile, folder-plus, copy, trash |
| Settings, Privacy, Library Health | `Settings`, `Privacy`, `Privacy` | gear-six, shield-check, shield-check |
| Settings sections Library, Import, Backups, Advanced | `Folder`, `Download`, `Backup`, `Sliders` | folder, download-simple, archive, sliders-horizontal |
| Large grid, compact grid, list | `GridLarge`, `GridCompact`, `List` | grid-four, and Pearl's own 3 x 3 and three-row versions of its square |
| Restore from Trash, rotate | `Undo`, `RotateLeft`, `RotateRight` | arrow-u-up-left, arrow-counter-clockwise, arrow-clockwise |
| Live Photo, video, play | `Live`, `Video`, `Play` | Pearl's own, video-camera, play |

**Adding an icon**: follow `tools/icons/README.md` (add it to `tools/icons/icons.json`, run the converter with
`--update-lock`, use `<desktop:PearlIcon Kind="..." />`). `PearlIconTests` checks that every `Kind`, variant and size
used in XAML exists, and that no scaling, glyph character, hex colour on an icon or old icon style comes back.

## Titlebar And Focus

- The desktop shell uses a custom WPF titlebar; do not reintroduce a duplicate native titlebar above the Pearl Light surface.
- Window drag, resize, minimize, maximize/restore, and close must remain functional.
- The top command bar must expose a non-interactive drag region while marking search, Import, Settings, Help, and window controls hit-test visible in chrome.
- Window control buttons should keep a 40-44 px wide and 36-40 px high hit target, with centered vector icons.
- Topbar buttons must use icons for Settings and Help, with accessible tooltips.
- Topbar Settings/Help buttons use the ghost icon style: transparent by default, no permanent circular outline, soft Pearl hover/pressed fills, and a subtle focus treatment.
- Window controls use a separate compact style with transparent normal state, centered 16 px icons (`Minimize`, `Maximize` / `Restore`, `Close`), soft hover fill, and soft danger fill only for Close hover.
- Search uses a rounded pill with an icon and placeholder text; it must not require a raw adjacent Apply button. Ctrl+F
  focuses it from anywhere in the main window (not while another text field has the keyboard); its tooltip says
  "Search (Ctrl+F)". There is no on-screen shortcut hint.
- Keyboard focus should remain visible through the soft Pearl focus ring for normal controls. Custom window-control buttons may use their own minimal focus treatment as long as keyboard access remains possible.

## Rendering And Scrollbars

- `MainWindow` should keep `UseLayoutRounding`, `SnapsToDevicePixels`, display text formatting, ClearType text rendering, and ClearType hinting enabled.
- Use alpha brushes for glass surfaces instead of reducing opacity on containers that contain text or icons.
- Effects may be used on separate decorative/background layers, but not on text/icon/content containers in the dashboard.
- Pearl scrollbars are slim, rounded, and subtle; avoid default square gray WPF scrollbars in main dashboard, sidebar, and Info Panel scroll areas. The photo grid has no scrollbar of its own: the year scrubber is its scrollbar (see Year Scrubber).
- Scrollable sidebars must keep the storage card reachable at smaller heights instead of clipping it.
- Hero backgrounds, overlays, and foreground layers must share the same rounded clipping boundary; do not let `background.png` bleed square corners outside the card.

## Motion

- Motion is subtle and functional.
- Allowed: thumbnail fade-in, panel open/close, progress updates, a photo tile's hover layer (120 ms) and the heart's
  one pulse when it is turned on (180 ms, skipped when Windows turns client-area animations off). Selection itself is
  not animated. Long work (imports) shows `PearlProgress`: the fill glides to each value and a soft pearl shimmer sweeps
  the filled part (see Import Experience); both stop with reduced motion.
- Avoid: bouncing effects, ornamental parallax, animated backgrounds, and excessive shimmer.

## Empty States

Empty states use `EmptyState` (see Empty State above) and provide the next useful action when there is one:

- No library: choose or create a library (the welcome screen).
- Empty library: import from a folder.
- Empty Import history: start an import.
- Empty Trash: nothing to do; it says what Trash is for.
- Library Health before the first check: "Not checked yet" and that Pearl checks by itself shortly.

No empty state should advertise cloud sync, accounts, AI features, or out-of-MVP features.
