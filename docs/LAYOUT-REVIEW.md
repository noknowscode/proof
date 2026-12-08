# Layout and geometry review

2026-12-08 · desktop head at 1440 × 900 · measured from the XAML and the App MCP captures of this date.
Values marked *start* are proposed starting points, to be checked in the running app.
The tablet and phone bands (SPEC step 8) are not built yet, so the responsive findings record what is missing.

## Applied (2026-12-08)

| Item | Change | Verified at 1440 x 900 |
|---|---|---|
| S1 | The tags, stamp and legend moved out of the design frame into a screen-size layer over the photo's bounds. Tags use LabelMedium, 12 px margin and 8 px padding; the legend is 224 wide. | Tags readable in light and dark |
| S2 | Strip cells show the number plus a code (`Catalog.PointCodes`: A to D, LW, ID, JN, FR); the full name moved to the tooltip | "01 A" to "08 FR" in full |
| Q1 | One **16 px** keyline in the queue (header, labels, cards, calibration card). 24 was tried first: it left the cards 252 wide, which wrapped the serial line. Scheduled card content inset 16, so its text lines up with the due cards' thumbnails. | Header, labels and cards at x = 80; scheduled text at 97 vs thumbnail at 96 (card border) |
| Q2 | Label to cards 8, card to card 12, 24 above each section label | 8 / 13 / 24 measured |
| I1 | Disclosure gap Space125, so 14 + 10 = 24, the body indent | Label and body both at x = 1097 |
| extra | Queue card progress dashes 12 to 10 px: "INSPECTING 1/8" was clipped by 2 px | Built, waiting on the next restart to verify |

**Correction to X3:** the hotspots are 48 x 48 in the design frame, which is about 17 px on screen at 0.36. Move them to the screen-size layer, positioned from the photo's rendered size, or give them a 40 px minimum target (to do).

## Spacing system in use

The page already uses Uno.Themes tokens throughout, and the lint is clean. The problem is how the scale is used:

| Role | Used today | Notes |
|---|---|---|
| Detail (label to value, icon to label) | 4, 6, 8, 12 | 12 is also used as an icon gap, which blurs detail and item |
| Item (between siblings) | 8, 12, 20 | 8 between cards is also the label-to-card gap |
| Group / section | 20, 24 | 20 and 24 differ by only 4 px, so they read as one level |
| Pane inset | 16, 24 | the queue mixes both in one column (see Q1) |
| Page / stage margin | 32, 48 | |

Proposed levels (*start*): detail **Space100 (8)**, item **Space150 (12)**, group **Space300 (24)**, section **Space500 (40)**, and pane inset **Space300 (24)** everywhere.

## Findings, in priority order

### P1. Readability and grouping

**S1. Photo overlay labels shrink with the photo** (`InspectPage.xaml:124-206`)
- The serial tag, hint tag, stamp and stress legend sit inside the 779 × 1092 `Viewbox`. At 1440 × 900 the frame renders at about 0.36 scale.
- Result: TitleMedium text renders at about 5.8 px, the legend's 380 px design width becomes 137 px, and the 16 px tag margin becomes 6 px. The serial tag is unreadable in the captures.
- Principle: overlay chrome belongs to the screen's type scale, not the image's scale.
- Fix: move these overlays out of the `Viewbox` into a sibling `Grid` sized to the photo's rendered bounds. Keep Space200 margins and TitleSmall/LabelMedium at screen size.
- The Skia viewport already does this with its ×1.0 to ×1.6 UI scale. The XAML overlays need the same treatment.

**S2. Point strip labels are cut off** (`InspectPage.xaml:215-239`)
- The cells have `MinItemWidth=52`, eight across, with 8 px padding. That leaves about 36 px for text.
- Result: "Bolt A" shows as "Bol", "Lockwire" as "Loc", "ID mark" as "ID r", and so on.
- Principle: a label that is always clipped carries no information and reads as broken.
- Fix (*start*): show the number plus a 1 to 2 character code that fits ("01 A", "05 LW", "06 ID"), with the full name in the tooltip and automation name.
- Alternative: `MinItemWidth` 76 in two rows of four. That costs about 64 px of stage height.

**Q1. The queue pane has two left edges** (`MainPage.xaml:167, 185, 256`)
- The work-order header uses 24 px padding, while the section labels and cards use 16 px.
- Result: "Hall B rigging" starts 8 px to the right of "DUE TODAY" and the card edges. An 8 px miss reads as a mistake, not as hierarchy.
- Fix: put the header and the list on one keyline. Make the list `Space300HorizontalThickness` (cards become 252 wide), or the header Space200.
- *Start*: 24 for both, which matches the inspector's 24 inset.

**Q2. Section labels don't attach to their cards** (`MainPage.xaml:186-231`)
- The label-to-first-card gap is 8, the same as card-to-card (both from `Spacing=Space100`).
- The gaps above the two sections also differ: 20 above DUE TODAY and 24 above SCHEDULED.
- Principle: proximity. A heading sits closer to its content than the items sit to each other, and the gaps between sections should match.
- Fix (*start*):
  - label to cards: 8;
  - card to card: Space150 (12);
  - above each section label: Space300 (24) for both.

**I1. The disclosure body misses the label edge by 2 px** (`MainPage.xaml:451-460, 463-471, 528-537`)
- The chevron is 14 px with a 12 px gap, so the label starts at 26. The body is indented with `Space300LeftThickness` (24).
- A 2 px near-miss is the worst kind of misalignment.
- Fix: change the `StackPanel` gap to Space125 (10), so 14 + 10 = 24 and the body lines up with the label. Every disclosure then shares one keyline.

### P2. Proportions and consistency

**H1. Two control heights in the header row** (`MainPage.xaml:74, 92-109`)
- The palette button is `MinHeight=36` and the icon buttons are 40.
- Fix: 40 (`ControlHeightMedium`) for all three, so their tops and bottoms line up.

**A1. Pass, Fail and Flag have content-driven widths** (`MainPage.xaml:597-620`)
- The keycap labels make the three verdict buttons slightly different widths, and the primary sits wherever its text ends.
- Principle: buttons with the same role and the same weight of choice should be the same width.
- Fix: lay the verdict set out as three equal columns (`Grid` with `*` columns, Space100 gap). Keep "Capture reading" plus "Next" as a 2:1 pair.

**M1. The mode buttons read as separate buttons** (`InspectPage.xaml:82-103`)
- Photo, Wireframe and Stress are three outlined 40 px buttons with 4 px gaps. The X-RAY toggle follows 8 px later at the same height.
- The 4 px gap is too small to read as separation and too large to read as one control.
- Fix (*start*): make the three modes one segmented group (0 gap with shared borders, outer radius 8, inner corners 0), then Space200 (16) before X-RAY so the toggle reads as a separate tool.

**R1. Radius hierarchy**
- Measured today:
  - 2: macro label;
  - 4: keycaps, header icon buttons, step buttons, photo tags, legend;
  - 8: queue cards, action buttons, toast, macro frame, dialogs;
  - inspector cards: the `CardContentControl` default (Material is 12; verify).
- Problems:
  - Cards in the same pane use two radii: queue cards 8, inspector cards 12.
  - Dialogs (8) sit at the same radius as the cards they cover.
- Fix (*start*):
  - controls and buttons: 8;
  - tags and keycaps: 4;
  - cards: 8, set app-wide via the `CardCornerRadius` lightweight key;
  - overlays (dialogs, toast): 12 (Radius300), one step above what they cover.
- Avoid pill shapes: the prototype is square-edged, and nothing here should be a pill.

**R2. Nested corners**
- Queue card: radius 8 with 8 padding and a square thumbnail. Inner radius 8 − 8 = 0 is correct; keep it.
- Macro lens frame: radius 8 holding an image. On Uno Skia a `Border`'s `CornerRadius` does not clip an `Image` child (runtime gotcha), so the photo corners may poke past the frame. Verify; if they do, set an 8 px `RectangleGeometry` clip in `MacroLens.Place()`.
- Macro label: 12 px inset with radius 2 inside the radius-8 frame. A 12 px inset makes the curves independent, so 2 is fine.

### P3. States and the interaction layer

**X1. The X-RAY toggle disappears when checked** (`InspectPage.xaml:97-103`, `HeaderIconToggleStyle`)
- In the captures the button's bounds and label vanish while the loupe is on. The checked fill probably equals the text colour, or checked uses a brush that isn't in this theme.
- Principle: a state change must keep the control's visible bounds.
- Fix: give the checked state a `PrimaryContainer` fill with `OnPrimaryContainer` text and icon, or an outline in `Primary`. Then check both themes.

**X2. Step labels widen when current** (`InspectPage.xaml:61-77`)
- The current step grows from 28 to 96 px. The modes are right-aligned, so nothing moves today.
- Keep it that way: don't centre the header row, or the modes will jump at every step change.

**X3. Hit area versus visible bounds**
- The photo hotspots are 48 × 48 targets with a 12 px mark: good.
- The keycaps are 20 px but not interactive: fine.
- The step buttons are only about 24 px tall (6 px padding around a 3 px bar and a label). As they are clickable, give them `MinHeight` 40 while keeping the visual compact.

**X4. The stage margin (32) and the empty state's padding (48) differ for the same region.** Use Space500 (40) for both (*start*).

### Responsive (absence is a finding)

- Below about 1100 px the fixed 300 px queue and 392 px inspector leave the stage under 300 px. SPEC step 8 (tablet and phone layouts) has not started.
- Until it lands, nothing collapses the queue or inspector by width. `[` and `]` exist, but only as manual toggles.
- When step 8 starts, use `{utu:Responsive}` on the pane visibility and the `Grid.Column` placement, keep the column definitions fixed (Responsive does not switch `ColumnDefinition` on Skia), and recheck S1 and S2 at 600 and 1024 px.

## Not measured (window was minimized during the review)

- Dark theme contrast for the loupe ground and the photo tags.
- Larger text settings, and longer labels in the inspector spec grid.
- The rendered bounds of the macro clip (R2) and the X-RAY checked state (X1).
