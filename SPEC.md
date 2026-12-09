# Proof — SL24 rigging inspection workbench (Uno Platform)

Session: Proof Uno build, spec + scaffold
Source of truth: the `Workbench` artboard on the SL24 Part Inspection design canvas (published 2026-12-08, version 1796750011-2252). Every behaviour below exists and runs in that prototype; this spec ports it, it does not redesign it.

Assumptions:
- Targets are Desktop (Skia: Windows, macOS, Linux) and WebAssembly. Phone and tablet are layouts of the same app (web on a phone/tablet browser and narrow desktop windows), modelled on the older console's Tablet and Phone artboards. Native Android/iOS heads are not in v1.
- The app is an Uno Platform showcase sample: demonstrable capability is the deliverable (capability-coverage Step 5).
- Data is simulated in-process, labelled "SIMULATED" in the UI as the prototype does. No backend.

---

## Architecture Brief

**Targets and SDK.** `net10.0-desktop`, `net10.0-browserwasm`. Uno.Sdk pinned in `global.json` to the latest stable at scaffold time (6.7.30 or newer, checked on NuGet). Skia renderer on both heads.

**UnoFeatures.** `Material; Toolkit; Hosting; DependencyInjection; Logging; MVUX; Navigation; ThemeService; Storage; Configuration; SkiaRenderer; Skia`. `Skia` brings `SKCanvasElement` and `ShadowContainer`.

**Presentation: MVUX, with a pure domain reducer.**
- Decision: MVUX models over one immutable `Inspection` record per part; every workflow action is a pure function `Inspection → Inspection` in `Proof.Domain`, called from model commands through `IState.UpdateAsync`.
- Reason: the workflow is a state machine (identify → inspect → load check → release, with rework loops and undo). Pure transitions are unit-testable without launching the app, and MVUX gives the async states (scan, capture, proof test) loading/error handling for free.
- Tradeoff: per-frame visuals (wireframe rotation, loupe position, hold progress) don't fit an immutable state; they live in the `PartViewport` control, which reads state but owns its own frame loop.

**Shell and regions.**
- `Shell` (ExtendedSplashScreen host; no region inside it) → `MainPage`.
- `MainPage`: a three-zone header (brand · breadcrumb · palette/save/inspector toggle) plus a body grid with rail · queue · content region · inspector.
- The rail is a `NavigationView` in `LeftCompact` mode (Queue toggle, Inspect, Records, Tools, then Keys and Reset in the footer). A content `Grid` uses `Region.Attached` and `Region.Navigator="Visibility"` and hosts the `Inspect`, `Records` and `Tools` routes.
- The queue and inspector panes belong to `MainPage`, not to a region. They are shown or collapsed by model state (`QueueOpen`, `InspectorOpen`) through `VisualStateManagerExtensions.States`.

**Routes** (see the route tree). `ViewMap<MainPage, MainModel>`, `ViewMap<InspectPage, InspectModel>`, `ViewMap<RecordsPage, RecordsModel>`, `ViewMap<ToolsPage, ToolsModel>`, `ViewMap<PaletteDialog, PaletteModel>`, `ViewMap<KeysDialog>`.

**Services (DI through `IHostBuilder`).**
- `IWorkOrderService`: the work order, the queue (two SL24 parts plus two scheduled items) and the point catalogue (8 points with nominal, tolerance, unit, tool, last value and procedure).
- `IMeasurementService`: simulated tool readings with latency (`ScanAsync` 1.5 s, `CaptureAsync` 0.95 s; 0.3 s and 0.25 s with reduced motion). It is seeded from the per-part measurement table and returns near-nominal values after rework.
- `IProofTestService`: computes the stress field and safety factor (yield 725 MPa, proof load 80 kN, minimum SF 1.50). It is a pure port of `fieldFor`.
- `IRecordStore`: persists inspections and the audit trail through `Uno.Extensions.Storage`, so "All saved" is true.
- `IToolCalibrationService`: tool list with calibration windows; "due soon" is under 21 days.
- `IClock`, so time stamps are testable.

**Models.**
- `MainModel`: `IState<bool> QueueOpen`, `IState<bool> InspectorOpen`, `IFeed<WorkOrder> WorkOrder`, `IFeed<SaveStatus> Save`, `IState<Toast?> Toast`. Commands: `OpenPalette`, `ShowKeys`, `Reset`.
- `InspectModel`: `IListState<Inspection> Parts`, `IState<int?> Active`, `IFeed<Inspection?> Current` (derived), `IState<ViewMode> Mode` (Photo / Wire / Stress), `IState<bool> Loupe`, `IState<Disclosures> Open`, `IState<UndoSnapshot?> Undo`. Commands: `OpenPart`, `Scan`, `Capture`, `Decide(Verdict)`, `GoStep`, `RunTest(bool whatIf)`, `ShowAsFound`, `Rework`, `Sign`, `NextPart`, `Undo`.
- `RecordsModel`: `IListFeed<RecordRow> Rows`, `IListFeed<AuditEvent> Events`.
- `ToolsModel`: `IListFeed<ToolStatus> Tools`.
- `PaletteModel`: `IState<string> Query`, `IListFeed<Command> Results`. Commands are aggregated from the other models through `IMessenger`.
- Messaging: `EntityMessage<Inspection>` keeps Records, Main (save status, work-order progress) and Inspect in sync.

**Domain rules** (`Proof.Domain`, pure; ported from `wb_logic.js` and `wb_render.js`):
- `Decide`:
  - Sets the point's status.
  - Moves selection to the next open point.
  - Resets the proof result.
  - Raises `MaxStep` to 4 when every point is recorded and any point failed, to 3 when every point is recorded with no failures, and otherwise caps it at 2.
- `Decision(i)`: Hold if any point failed or the proof margin is low; else Refer if any point is flagged; else Clear.
- Queue stage label: one of NOT STARTED, INSPECTING n/8, HOLD · TO SIGN, LOAD CHECK, READY TO SIGN, or the signed outcome.
- `Rework`: failed points reopen, `MaxStep` drops back to 2, and their readings are cleared.
- `Sign`: needs a 1.1 s press-and-hold (0.2 s with reduced motion). It locks the record.

**Platform constraints.**
- The wireframe, stress view and X-ray loupe draw through `SKCanvasElement` on both heads.
- Platform code is limited to `Platforms/` partials, for the reduced-motion query only (`UISettings.AnimationsEnabled`).
- No `Uno0001` members; `WarningsAsErrors` includes `Uno0001`.

**Errors and logging.**
- Each async node (scan, capture, proof test, storage) surfaces failures as a FeedView error template or an error toast with a Retry action.
- `MeasurementService` can be set, through configuration, to fail 1 in N reads, so the error path can be shown.
- Logs go through `ILogger`, with no personal data (the inspector is "Inspector 07").

**Testing.** `Proof.Tests` (NUnit + FluentAssertions, as scaffolded) covers the domain:
- every transition;
- the skip-to-hold rule;
- the undo snapshot;
- the stress/SF calculation (failed bolt C → 1.48; re-torqued → 1.73);
- queue stage labels.

The App MCP proves the UI flow (see Interaction Brief → Runtime verification).

**Capability inventory**

| Capability | Status | Choice |
|---|---|---|
| Photo of the part with point hotspots | implemented | `Image` + positioned `Button` hotspots, % coordinates from the point catalogue |
| Photo → wireframe scan transition | implemented | `SKCanvasElement` pass that sweeps a scan line, then switches the draw mode |
| Rotatable 3D wireframe (drag, arrows, inertia) | implemented | SkiaSharp `DrawPath`/`DrawLine` from the ported `piBuildGeo` + camera fit (`PI_HOME`, `PI_CAM`) |
| Stress (FEA-style) view + colour ramp legend | implemented | per-edge colour from the ported Gaussian field; ramp as `LinearGradientBrush` legend |
| X-ray loupe over the photo (hover, tap, arrows, wheel resize) | implemented | Skia clip-circle pass at the home pose |
| Inspector macro view that pans between points | implemented | `Image` inside a clipped `Border` with an animated `CompositeTransform` |
| Queue thumbnail flies into the stage | implemented | `ConnectedAnimationService` (verify on Skia; see Risks) |
| Command palette (Ctrl/⌘K) | implemented | `ContentDialog` route `!Palette` with `AutoSuggestBox`-style list |
| Keyboard shortcuts sheet (?) | implemented | `ContentDialog` route `!Keys` |
| Global shortcuts (1–8, arrows, Enter, P/F/G, V, L, [ ]) | implemented | `KeyboardAccelerator`s on `MainPage` bound to model commands |
| Press-and-hold to sign, slip-safe | implemented | custom `HoldButton` (pointer capture + keyboard Space/Enter), progress via `ProgressBar` overlay |
| Toasts with Undo, auto-dismiss 4.2 s | implemented | `utu:` card in an overlay layer; in the inspector when open, centred on stage when collapsed |
| Persistence of records and audit trail | implemented | `Uno.Extensions.Storage` (WASM: IndexedDB-backed) |
| Tool calibration windows | implemented | `ProgressBar` per tool; caution role when due within 21 days |
| Dark + light theme | implemented | Material `ColorPaletteOverride` + `IThemeService` toggle in the header |
| Reduced motion | implemented | durations collapse; scan and flip skip; hold shortens |
| Responsive 1100–1680 px+ | implemented | `{utu:Responsive}` on visibility and placement |
| Real instrument connection (torque driver, verifier) | substituted | simulated `IMeasurementService`, labelled SIMULATED in the UI |
| Real FEA solve | substituted | Gaussian stress field, labelled "FEA preview" / SIMULATED |
| Tablet layout (600–1100) | implemented | queue as overlay drawer, inspector as bottom sheet over the stage, from the console's Tablet artboard |
| Phone layout (<600) | implemented | single column: stage, point strip, inspector below; rail becomes a bottom `utu:TabBar`; from the console's Phone artboard |
| Native Android/iOS heads | omitted | web covers phone/tablet in v1 |

---

## Design Brief

**Visual direction.** A dark, machined workbench. Near-black surfaces step up in four tiers. Safety orange is the brand accent, taken from the part's own orange jam nut. Space Mono carries data and measurements, and Archivo carries headings and prose. Mono labels appear only where the value is data or a code, never as decoration. The prototype is the comp, so match it.

**Colour, through Material roles only** (`ColorPaletteOverride`, the only file with colours):

| Role | Dark | Light | Meaning | Second cue |
|---|---|---|---|---|
| Primary | `#E4521B` | `#C2410C` | brand accent, current step, selection, focus | position / underline bar |
| OnPrimary | `#0B0B0B` | `#FFFFFF` | | |
| Secondary (main buttons) | `#ECEBE7` | `#17191A` | primary actions are neutral | filled vs outlined |
| Error (failure) | `#F0476A` | `#C81E45` | fail, out of tolerance, hold, low margin | square / diamond shape, FAIL text |
| Tertiary (caution) | `#E2B93B` | `#8A6A00` | calibration due soon | "DUE IN n DAYS" text |
| Background | `#0B0C0D` | `#F4F3EF` | | |
| Surface / SurfaceContainerLow / High / Highest | `#111314` / `#161919` / `#1D2122` / `#23282A` | light ladder | panels, cards, hover | |
| OnSurface / OnSurfaceVariant | `#ECEBE7` / `#C3C4C0` | `#17191A` / `#45484A` | text | |
| Outline / OutlineVariant | `#30363A` / `#23282A` | `#C9C7C1` / `#DEDCD6` | hairlines | |

- Text-safe variants: Error text uses `ErrorBrush` on Surface, which meets 4.9:1 or better. Primary text uses a lighter on-surface tint, `#F0683A`, mapped to `PrimaryContainer`. Muted labels are never below 4.5:1, so the `.kb` opacity trick is not carried over.
- The stress ramp (grey → white → peach → orange-red) is a data encoding. It lives in `Themes/StressRamp.xaml` as `GradientStop`s aliased from the roles; the Skia pass reads the same ramp and redraws on theme change.

**Type ramp** (Material text styles, retuned with lightweight keys):

| Style | Usage |
|---|---|
| `DisplaySmall` | Archivo 800, 28/1.1: step titles ("Hold for rework") |
| `HeadlineSmall` | 21: page headings |
| `TitleMedium` | 14/600: card titles |
| `BodyMedium` | 13/20: prose |
| `LabelLarge` | Space Mono 12, tracking 0.08em, caps: buttons, step labels |
| `LabelMedium` | Space Mono 12: data labels |
| `LabelSmall` | Space Mono 11: rail labels, keycaps, the floor |
| `Numeral` (`BasedOn` `DisplayMedium`) | Space Mono 700, 60, tabular: readings and SF |

Nothing goes below 11 px.

**Fonts.** `Assets/Fonts/SpaceMono_Regular.ttf`, `SpaceMono_Bold.ttf`, `Archivo_Regular.ttf`, `Archivo_SemiBold.ttf`, `Archivo_ExtraBold.ttf`, all static instances under the OFL. They are referenced as `ms-appx:///Assets/Fonts/SpaceMono_Regular.ttf#Space Mono`.

**Spacing and radius.** Uno.Themes `Space*` tokens map to the prototype's scale (4/8/12/16/24/32/48). The panel inset is 24, or 20 below 1100 px. Radii are 3 (buttons), 4 (chips), 6 (cards) and 12 (pills), using the `Radius*CornerRadius` keys.

**Motion** (resources in `Themes/Motion.xaml`):

| Token | Value | Used for |
|---|---|---|
| `Motion.Ease` | KeySpline 0.2,0.8,0.2,1 | |
| `Motion.Fast` | 160 ms | |
| `Motion.Settle` | 320 ms | toasts, panels |
| `Motion.Pan` | 600 ms | macro pan |
| `Motion.Flip` | 620 ms | queue → stage flight |
| `Motion.Scan` | 950 ms | photo ↔ wireframe |
| `Motion.Hold` | 1100 ms linear | sign progress |

With reduced motion, every one becomes 1 ms except Hold, which becomes 200 ms.

**Dictionary scopes.**
- `App.xaml`: Material and Toolkit themes, `ColorPaletteOverride`, `Fonts.xaml`, `TextStyles.xaml`, `Motion.xaml`, `Icons.xaml` (Fluent System Icons paths: queue, inspect, records, tools, photo, wireframe, stress, loupe, search, panel, help, lock, check).
- `InspectPage.Resources`: `StressRamp.xaml` and the chip, hotspot and step DataTemplates.

**Styles.**
- `ActionButtonStyle` `BasedOn` `FilledButtonStyle`, filled with Secondary.
- `ActionOutlinedButtonStyle` `BasedOn` `OutlinedButtonStyle`.
- `VerdictToggleStyle` `BasedOn` `OutlinedButtonStyle`, with a fail/flag variant carrying the Error stroke.
- `StepSegmentStyle`, `PointChipStyle` and `QueueCardStyle` (on `CardContentControl`).
- `KeycapStyle`: a `Border` inside a `ContentControl` template.

**Navigation rail: inspection frame** (ported from the prototype, 2026-12-08). Every 64×64 cell is a fixed inspection frame, and the space for every mark is reserved, so no state moves a neighbour.

States:
- **Rest:** the icon has a 1.6 stroke and the label is muted.
- **Hover/focus:** the corner brackets converge from 1.28× onto the icon's bounding frame (240 ms, KeySpline 0.2,0.9,0.3,1.06, minimal overshoot). Hairline construction lines draw out from the centre (260 ms). The icon thins to a 1.15 "wire" stroke. Hollow anchor squares appear on the icon's vertices, staggered 35 ms after an 80 ms delay. Everything reverses on leave without delays.
- **Pressed:** the brackets clamp to 0.86 and the icon scales to 0.94 (90 ms).
- **Selected destination:** the brackets hold in Primary and the left bar grows from the centre.
- **Queue toggle:** when the queue is open its brackets are dashed in OnSurfaceVariant, so a panel toggle reads differently from a destination.
- **Keyboard focus:** a 2 px OnSurface rounded frame inset 4 px, plus the same reveal, with the tooltip shown immediately.
- **Tooltip:** after 450 ms on hover it shows the name, the shortcut keycap and status (for example "Tools · MC-25 due in 10 days").
- **Reduced motion:** construction lines and anchors are hidden; the brackets just fade.

Each destination also gets its own variation, drawn from the app's own concepts:

| Destination | Extra mark |
|---|---|
| Queue | an alignment guide on the list's left edge |
| Inspect | the X-ray loupe ring drawing round |
| Records | a dimension line |
| Tools | a calibration scale |
| Keys | the circle's four quadrant anchors |

In Uno this is a `RailItem` control: a templated `ToggleButton` with Normal / PointerOver / Pressed / Checked / Focused visual states, `Path` data from `Icons.xaml`, a per-item `AnchorPoints` property and a variant enum. Its Storyboards use `Motion.*`.

**Layout and adaptive behaviour.** The app has one `ResponsiveLayout` (`Narrow=600`, `Normal=1100`, `Wide=1360`, `Widest=1680`). Below 600 the shell switches with `utu:ResponsiveView` (the phone layout truly differs: bottom TabBar, stacked stage → strip → inspector). 600–1100 keeps the desktop shell with the queue as an overlay drawer and the inspector as a bottom sheet.

| Element | Below 1100 | 1100–1360 | 1360–1680 | 1680 and up |
|---|---|---|---|---|
| Queue pane | overlay flyout | 268 wide | 300 wide | 300 wide |
| Inspector pane | | 360 wide | 392 wide | 392 wide |
| Queue progress segments | hidden | hidden | | |
| Point chips | numbers | names | names | |
| View-toggle labels | icons only | icons only | labels | labels |

- The point chips switch between numbers and names on the stage's own width: an inner `ResponsiveView`, because container width matters there and window width doesn't.
- Columns stay fixed. Each pane's `Visibility` and width come from Responsive values on the pane element.

---

## Interaction Brief

**Flows.**
1. `Main/Inspect` (empty state: "Two anchors due today.") → Start C4-00917 → `Inspect` with Active=0 (thumbnail flight) → Identify: Scan ID mark → Begin inspection.
2. Inspect, for each point: Capture reading → Pass / Fail / Flag (suggested verdict highlighted) → auto-advance to the next open point. Undo is offered in a toast.
3. All 8 recorded:
   - With no failures → Load check: Run proof test (2.4 s ramp) → Release decision.
   - With a failure → Record hold → Release. Load check stays available as an optional simulation ("Held for Bolt C").
4. Release:
   - "When you sign" consequences are listed.
   - The sign button is press-and-hold, labelled Sign out of service, Sign referral or Sign release, depending on the decision.
   - Signing shows a stamp on the stage, then "Next anchor" → the second part.
   - Rework reopens the failed points (back to step 2).
5. Rail → `Records` (point × part table plus the audit trail) and `Tools` (calibration). Leaving `Inspect` clears toasts.

The back stack is flat: regions use the Visibility navigator, so `-` isn't used. Reset clears every inspection and returns to the empty state.

**Input.**
- **Pointer.** Drag rotates the wireframe or stress model, with inertia that decays by 0.93 per frame. Hover moves the loupe. A touch or pen tap pins it. The wheel resizes it from 70 to 220.
- **Keyboard.** All the prototype's shortcuts carry over. Arrow keys rotate the model when the canvas has focus, or move the loupe in photo mode. Space or Enter on the hold button signs.
- **Focus.** Focus follows the step: after each transition it moves to the inspector's primary action.

**Async states.**

| Node | Progress | Error | None |
|---|---|---|---|
| Scan | "Reading the ID mark…" + scan line | toast + Retry | n/a |
| Capture | "Reading TD-12…" pulse | toast + Retry | n/a |
| Proof test | ramp | Error card + Retry | "NOT RUN" |
| Records / Tools / WorkOrder FeedViews | skeleton rows | card + Retry (`ElementName` Refresh) | "No inspections yet" |

**Dialogs.**
- `!Palette`: filter text plus grouped commands (Queue, Points, View, Action, Go to, Layout, Help). Arrow keys move, Enter runs, Esc closes.
- `!Keys`: the shortcut sheet.

**VisualStates.**
- Point chip: Normal, PointerOver, Selected, Fail, Flag, Disabled.
- Step segment: Done, Current, Reachable, Locked.
- Hold button: Idle, Holding (progress), Signed.
- Inspector: Identify, Inspect, LoadCheck, Release, Empty; this is page-level through `VisualStateManagerExtensions.States`.

**Animations.**
- Thumbnail flight: Flip duration, Ease.
- Toast enter: Settle duration, with a 12 px translate.
- Macro pan: Pan duration.
- Step and panel enter: Fast duration.
- Sign stamp: Settle duration, with scale from 1.15 to 1.
- Scan transition: Skia, Scan duration.
- Reduced motion: every animation snaps or crossfades in 1 ms.

**Accessibility.**
- Every hotspot, chip and step gets an `AutomationProperties.Name`, e.g. "Point 03, Bolt C torque, FAIL, 10.90 N·m".
- Toasts are a live region (`AutomationProperties.LiveSetting=Polite`).
- Targets are at least 44 px.
- Focus order: header → rail → queue → stage tools → canvas → point strip → inspector → actions.
- Pass and fail differ by shape as well as colour.

**Runtime verification** (`uno-verify` through the App MCP, desktop head, at 390, 820, 1180, 1440 and 1680):
1. Walk the full happy path on C4-00917 with Bolt C set to fail, and confirm the skip to Hold. Then C5-00918: its lockwire reads 4.30 (out of band), so either fail it (hold) or pass every point to take the clean path through the proof test to Release.
2. Run Undo after a Fail.
3. Run Rework.
4. Collapse the inspector and confirm the toast moves to the stage.
5. Switch to the light theme.
6. Turn on reduced motion.
7. Force a measurement error and Retry.
8. Check that WASM loads, that one point can be captured, and that the record persists across a reload.

---

## Spec Graph Brief

```text
Shell (ExtendedSplashScreen; no regions)
└─ Main            ViewMap<MainPage, MainModel>   IsDefault
   ├─ rail NavigationView [Region.Attached]  items Region.Name = Inspect | Records | Tools
   ├─ content Grid [Region.Attached, Navigator=Visibility]
   │  ├─ Inspect   ViewMap<InspectPage, InspectModel>   IsDefault
   │  ├─ Records   ViewMap<RecordsPage, RecordsModel>
   │  └─ Tools     ViewMap<ToolsPage, ToolsModel>
   ├─ Palette !    dialog · PaletteModel        (Ctrl/⌘K, header search)
   └─ Keys !       dialog                       (?, rail Keys)
```

```text
InspectPage @inspect
├─ QueuePane            ← IListState InspectModel.Parts, IListFeed WorkOrder.Scheduled
│  └─ QueueCard          → OpenPart(i)   stage label ← Domain.StageLabel
├─ Stage
│  ├─ StepBar            ← Current.Step/MaxStep  → GoStep(n)
│  ├─ ViewToggle         ⇒ IState Mode   · LoupeToggle ⇒ IState Loupe
│  ├─ PartViewport (SKCanvasElement)  ← Current, Mode, Loupe   → PickPoint
│  │  └─ Hotspots ×8     ← Current.Points  → PickPoint(i)
│  ├─ Stamp              ← Current.Signed
│  └─ PointStrip ×8      ← Current.Points  → PickPoint(i)   tip on hover/focus
└─ InspectorPane  (VisualState ← Current.Step)
   ├─ Identify / Inspect / LoadCheck / Release templates  ← Current
   ├─ ActionBar          → Scan | Capture | Decide | RunTest | Sign(Hold) | Rework | NextPart
   └─ ToastHost          ← MainModel.Toast  (stage host when InspectorOpen=false)
```

```text
WorkOrderService ─┐
MeasurementService ─→ InspectModel.Parts (IListState<Inspection>)  ⇐ commands only (single writer)
ProofTestService ─┘         ├─ Current = Parts.Combine(Active).Select(...)  (derived)
                            └─ EntityMessage<Inspection> → RecordsModel.Rows, MainModel.WorkOrder
RecordStore ⇐ InspectModel (on each transition)  → RecordsModel.Events (IListFeed)
ToolCalibrationService → ToolsModel.Tools, MainModel (rail badge)
IState MainModel.Toast ⇐ InspectModel via IMessenger (single writer: MainModel.ShowToast)
```

```text
App.xaml @App
├─ ColorPaletteOverride (Dark/Light)  only colours
├─ Error → fail/hold/low margin      cue: square/diamond shape + FAIL/HOLD text
├─ Tertiary → calibration due        cue: "DUE IN n DAYS" text
├─ Primary → current/selected        cue: underline bar / position
├─ TextStyles → DisplaySmall … LabelSmall, Numeral
├─ Motion.* Duration + KeySpline     reduced: 1 ms (Hold 200 ms)
└─ Icons.xaml (Fluent System Icons)
InspectPage.Resources @inspect → StressRamp (aliased stops), chip/hotspot/step templates
```

**Spec gate**

| Check | Result | Nodes | Resolution |
|---|---|---|---|
| Registration | PASS | all routes | |
| Region host | PASS | Inspect/Records/Tools in content Grid; names match | |
| Shell safety | PASS | | |
| Back stack | PASS | flat Visibility regions; dialogs close with Esc | |
| Sources | PASS | | |
| Feed vs state | PASS | Parts is IListState (edited by commands) | |
| Single writer | PASS | Parts ⇐ InspectModel commands; Toast ⇐ MainModel.ShowToast | |
| FeedView states | PASS | Records, Tools, WorkOrder have Progress/None/Error | |
| Failure paths | PASS | Scan/Capture/RunTest/Storage → error toast or card + Retry | |
| Tokens | PASS | colours only in ColorPaletteOverride | |
| Color cue | PASS | every status role names a shape/text cue | |
| Contrast | PASS* | text-safe variants named; *light palette to be measured at build | Risk |
| Motion | PASS | all durations tokenised with reduced fallback | |
| Type assets | PENDING | Archivo/Space Mono static TTFs to be verified on WASM | Risk |
| Capabilities | PASS | substituted rows repeated in Unresolved Questions | |
| Encodings | PASS | stress colour = ramp(σ/σy·1.5), clamp 0–1, computed in ProofTestService | |

---

## Implementation Plan

1. Scaffold `dotnet new unoapp -preset recommended -theme material -presentation mvux -platforms desktop wasm`.
   - Pin the SDK.
   - Add `.mcp.json`, the `Uno0001` policy and `Proof.Domain` + `Proof.Tests` projects.
   - Build both heads with 0 warnings.
   - Commit, push, and set up CI plus a Release publish per head.
2. Domain:
   - Port the records, catalogue, transitions, decision and stage labels, the field/SF math and the geometry builder to C#.
   - Write the unit tests first from the prototype's numbers.
3. Theme:
   - `ColorPaletteOverride` (dark + light), fonts, text styles, motion, icons.
   - Replace the template's `FontSize="20"`.
4. Shell and navigation: `MainPage`, rail, regions, palette and keys dialogs, header.
5. `InspectPage` without the 3D: queue, photo + hotspots, point strip, inspector templates, action bar, hold button, toasts, undo, rework.
6. `PartViewport` (SkiaSharp): photo/wire/stress draw, drag + inertia, scan transition, loupe (hover, tap, arrows, wheel), field colouring.
7. Records and Tools pages with FeedView states, persistence through Storage, then the WASM reload check.
8. Tablet (600–1100) and phone (<600) layouts.
9. Motion polish (flight, toasts, stamp, macro pan), reduced motion, then responsive bands.
10. Gates: `uno-verify` at the three widths, `uno-component-states`, `uno-completeness-audit` → `docs/COMPLETENESS.md`, `uno-break-it`, `handoff`.

## Quality Gates

| Phase | Gate (skill) | Done when |
|---|---|---|
| 1 | build both heads | 0 warnings; Release publish succeeds per head |
| 2 | unit tests (Proof.Tests) | every transition + SF numbers covered; tests fail when a rule breaks |
| 5–7 | `uno-verify` (session rooted in project, App MCP) | flows in Runtime verification exercised on desktop; WASM smoke |
| 7 | `uno-component-states` | Records/Tools/WorkOrder Loading/Empty/Error exist; Retry proven at runtime |
| each milestone | `uno-build-log` | `docs/fleet/BUILD-LOG.md` entry |
| feature-complete | `uno-break-it` → `gold-standard-pass` → `uno-audit` | findings fixed or listed |
| any "done" claim | `uno-completeness-audit` | `docs/COMPLETENESS.md` saved |
| session end | `handoff` | `HANDOFF.md` current |

## Risks

- `ConnectedAnimationService` on Skia heads. 10 min spike; fallback is a Composition translate/scale of a snapshot `Image`.
- `SKCanvasElement` frame loop at 60 fps on WASM with about 3,000 edges. 15 min spike; fallback is to draw only while interacting or animating.
- Pointer capture with `pointerType` (touch/pen tap pins the loupe) on WASM. 5 min.
- `KeyboardAccelerator` scope with a `ContentDialog` open (palette). 5 min.
- `Uno.Extensions.Storage` on WASM across reloads. 5 min.
- Light-palette contrast. Measure at build.
- Static font instances on WASM. Verify at build.

## Unresolved Questions

- Real instrument connection is **substituted** by a simulated measurement service (accepted 2026-12-08).
- Real FEA is **substituted** by the Gaussian stress preview, labelled "FEA preview" (accepted 2026-12-08).
- Native Android/iOS heads are **omitted** for v1 (phone and tablet are served as layouts on the web head). Add the heads later?
- Runtime verification with the App MCP needs a session on your Windows machine rooted in the project. This cloud session can build both heads and run the unit tests, but it can't drive the App MCP.

---

# Addendum A · GPU part stage (2026-12-09, branch `refine/gpu-stage`)

Scope: the Wireframe and Stress views and the X-ray lens. The workbench layout, palette, type, labels, copy, safety factors and `StressModel` are unchanged.

## Architecture Brief

- `UnoFeatures` gains `WebGpu`. Both heads register `WebGpuBackend` first and `SkiaBackend` second.
- `Proof.Domain/AnchorSolid`: the SL24 as a closed surface, generated from the same dimensions as `AnchorGeometry` (8 floats per vertex: position, stress, normal, group).
- `StressModel.Sample`: the existing hot-spot field evaluated per vertex. `Evaluate` and `Sample` share one `HotSpots` list, so the surface and the edges show one model.
- `Proof/Rendering/Gpu.cs` (thin WebGPU helper, from Proof Lab, plus a premultiplied "over" blend) and `StageRenderer` (WGSL + three pipelines: ground and grid, solid, edges).
- `Controls/StageCanvas : WebGpuCanvasElement` sits in `PartViewport` between the photo and the SkiaSharp overlay. Both layers receive the same `PartFrame`.
- Camera: `Camera.Project` written as three rotation rows in the vertex shader, so the GPU model lands on the photo where the SkiaSharp wireframe did.

Decision: add a GPU layer under the existing overlay.
Reason: the solid needs a depth buffer (hidden lines, shaded surface); labels, anchors and the lens ring are already correct in SkiaSharp.
Tradeoff: two layers must agree on pose each frame. They share one `PartFrame`, which holds it.

Fallback: `StageCanvas.Live` is false until a frame renders without a validation error. While false, `PartRenderer` draws the model as lines exactly as before. `PROOF_NO_GPU=1` removes the layer.

## Design Brief

- Wireframe: the same 3,158 edges, now sorted per fragment into visible (alpha .9) and hidden (.2) against the solid's depth; the solid is a dark ghost lit by one key light and a rim, mixed from `Surface` and `OnSurface`.
- Stress: the surface takes `PartRenderer.Ramp`'s stops (`OutlineVariant` → `Outline` → `OnSurface` → `Primary`, `Error` past yield / 1.5). The legend bar already shows this ramp.
- Colours come from the `PartFrame.Ink` theme brushes. The shader holds no colour literals.
- The axis triad and edge-count caption move to the bottom-left of the frame, clear of the serial chip.

## Interaction Brief

- Scan, lens, drag, inertia, arrow keys and pick behave as before; the GPU layer follows the same cut line, lens circle and pose.
- Reduced motion: unchanged (the scan clock and pulse are computed in `PartViewport`).
- Runtime verification: Photo → Wireframe scan, Stress after Re-run, lens on Photo, drag in Wireframe, each with and without `PROOF_NO_GPU=1`.

## Unresolved Questions

- Windows / hardware GPU run is unverified (verified on Linux, Vulkan software rasteriser).
- Browser: the wasm head builds; WebGPU presentation in a browser is unverified.
- Lines and silhouettes are single-sample. 4× MSAA needs an own colour target and a resolve pass.
- Startup `Navigation failed for route 'Main'` remains (see HANDOFF).

---

# Addendum B · Proof Lab's renderer as the stage (2026-12-09, branch `lab-stage`)

Scope: the stage of the Inspect page. The workbench (rail, queue, steps, point strip, inspector), palette, type and copy stay Proof's.

## Architecture Brief

- `ProofLab.Core` joins the solution unchanged apart from the home camera: mesh, BVH, frame solver, scene frame.
- `Proof/Lab/`: Proof Lab's `BenchViewport`, `SceneRenderer`, shaders, path tracer, `ScopeLayer` and `RenderHub`, in their own namespaces.
- `LabScene.From(WorkbenchState)` builds the renderer's frame. Proof's workbench store stays the single writer.
- `SpotLayer` places the eight inspection points by projecting `Camera.Anchors` through the viewport's camera.
- `ViewMode` gains `Raking` and `Section`; the state gains lamp angles, section offset and the trace flag, with three rules (`SetLamp`, `SetSectionCut`, `ToggleTrace`).

Decision: host Proof Lab's renderer in Proof through an adapter.
Reason: Proof keeps its rules, records and tests; the renderer keeps its code.
Tradeoff: two view-mode enums and two catalogues exist side by side, mapped in one file (`LabScene`).

Fallback: when WebGPU cannot start, `InspectModel.Gpu` flips and the page shows the photo with the SkiaSharp drawing.

## Design Brief

- The real-time model replaces the photo as the hero, from the photo's pose: cable to the upper left, eye to the lower right.
- Views: Lit, Raking, Wire, Stress, Section, on their own line under the steps, with TRACE and X-RAY.
- Inspection points use the photo's hotspot mark at screen size.

## Interaction Brief

- Drag turns the part; in Raking, drag moves the lamp. Wheel zooms. Right-drag pans.
- X-RAY brings out the lens in Lit and Raking. TRACE path-traces while the view is still.
- Section shows a slider for the cut plane.

## Unresolved Questions

- Stress shows Proof Lab's frame model; the inspector's numbers and the legend still come from Proof's `StressModel`. One of the two should own both.
- The stress colours (blue to red) differ from the legend bar (grey to orange).
- The plate engraving reads sideways from the hero pose.
- Windows / hardware GPU / browser: unverified.
