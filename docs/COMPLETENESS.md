# Completeness audit: Proof (2026-12-08, Uno.Sdk 7.0.22, heads: desktop, wasm)

Verdict: **Incomplete**

Safe to show (desktop, proven at runtime this session):
- the shell (rail, queue, palette, keys, theme, reset);
- opening a part, scanning it and capturing readings;
- wireframe view with point pick and the X-ray loupe.

Keep off screen:
- the "Record … saved" and "Both records are saved to WO-4471" lines;
- the Records page presented as inspection history;
- any narrow window;
- the WebAssembly head.

## Inventory

Screens: 9 intended, 6 present, 0 unreachable, 3 missing (source: SPEC.md)
- Present:
  - Main shell
  - Inspect, with 4 step templates
  - Records
  - Tools
  - Palette dialog
  - Keys dialog
- Missing:
  - Records as a store of inspections and audit events (the page exists but shows the point catalogue)
  - Tablet layout (600 to 1100 px)
  - Phone layout (under 600 px)

Routes: 7 registered (`App.xaml.cs:100-116`), 2 dialog triggers (`!Palette`, `!Keys`), 3 rail regions, 0 dead references.

Interactions: 26 `Command=` bindings across 5 pages, plus these:
- HoldButton press-and-hold;
- wheel and key input on the viewport;
- pointer drag;
- the palette's `Ctrl+K`.

Of these, 0 are dead by construction and 1 is simulated: the saved-record confirmation after Sign.

Critical workflows (derived from SPEC; please confirm):
1. Open a part, then scan the ID mark (Identify).
2. Capture readings and decide 8 points (Inspect).
3. Run the load check, including the what-if and rework loop (Load check).
4. Sign with press-and-hold, and the record is saved (Release).
5. Reopen the app and find the signed record in Records (persistence).
6. Switch between Photo, Wireframe and Stress, pick points and use the loupe.

## Completeness by area

| # | Area | Status | Evidence | Blockers | Majors | Minors | Note |
|---|---|---|---|---|---|---|---|
| 1 | Screens | Missing | C | 0 | 2 | 0 | Tablet and phone layouts are SPEC step 8 and not built |
| 2 | Navigation | Complete | R | 0 | 0 | 0 | Rail, regions, `!Palette`, `!Keys` proven at runtime (step 4) |
| 3 | Interactions | Partial | R/X | 0 | 0 | 2 | Drag and arrow keys cannot be driven by the MCP; HoldButton not driven |
| 4 | Logic | Complete | R (tests) | 0 | 0 | 0 | 37 domain tests pass: transitions, decision, SF 1.48 / 1.73, camera |
| 5 | Data | Simulated | C | 1 | 1 | 0 | No persistence; Records lists catalogue points |
| 6 | States | Partial | C | 0 | 1 | 0 | Records and Tools have all four FeedView templates, but the error path was never forced |
| 7 | Forms | N/A | I | 0 | 0 | 0 | No text entry; readings come from the (simulated) tool |
| 8 | Authentication | N/A | I | 0 | 0 | 0 | Single inspector workstation by design (confirm) |
| 9 | Responsive/adaptive UI | Missing | C | 0 | 1 | 0 | 1 Responsive or AdaptiveTrigger use in the whole app; desktop 1440 only |
| 10 | Platform behavior | Partial | R/X | 0 | 1 | 0 | WASM builds and publishes in CI but was never run |
| 11 | Failure handling | Partial | C | 0 | 1 | 0 | Capture failure exists (`FailEvery`, Retry toast), unproven; no storage failure path, because no storage |
| 12 | Accessibility | Partial | R | 0 | 0 | 2 | 8 strip buttons expose no name; hotspots are about 17 px on screen |
| 13 | Performance | Complete (unproven) | C | 0 | 0 | 1 | Viewport timer runs only while moving; no measured frame times |
| 14 | Security/privacy | Complete | C | 0 | 0 | 0 | No secrets, network or credentials |
| 15 | Visual quality | Complete | R | 0 | 0 | 0 | No placeholders or debug UI; layout review items 1 to 5 applied |
| 16 | Testing | Partial | R | 0 | 0 | 1 | Domain is unit-tested; no UI tests; CI builds both heads in Release |

## Critical workflows by head

| Workflow | desktop | wasm |
|---|---|---|
| 1. Open and scan | R (App MCP: "Start C4-00917", "Scan ID mark", then step 2; 2026-12-08) | X (never launched) |
| 2. Capture and decide | R (walkthrough recording `docs/media/proof-walkthrough.mp4`; point 06 reading 3.60 in strip) | X |
| 3. Load check and rework | X (needs all 8 points recorded; not driven) | X |
| 4. Sign and save | **Simulated**: the HoldButton locks the record in memory and the UI says "Record C4-00917 saved", but nothing is written | X |
| 5. Reopen and find the record | **Missing**: no store; Reset and restart lose everything | X |
| 6. View modes, pick and loupe | R (wireframe render and Bolt C pick via App MCP; loupe in the recording). Drag and arrow keys: X | X |

## Findings

### Blockers

- **[Data] The app says a record is saved, but nothing is persisted.**
  - Where: `Proof.Domain/WorkbenchView.cs:389` (`$"Record {serial} saved"`) and `:232` ("Both records are saved to WO-4471").
  - Evidence: C. There is no `Storage` UnoFeature (`Proof/Proof.csproj` UnoFeatures), no `IRecordStore`, and no file or ApplicationData write anywhere in `Proof/`.
  - This is UI impersonating a capability the app lacks.
  - Owner: `uno-extensions-services` (SPEC step 7).

### Majors

- **[Data] Records shows the point catalogue, not inspections.** `Proof/Presentation/Models.cs:37-43` builds the rows from `Catalog.Points` after a 150 ms delay. SPEC wants `IListFeed<RecordRow>` from the RecordStore plus an `Events` audit trail. Evidence C. Owner: `mvux`, `uno-extensions-services`.
- **[Screens / Responsive] There is no tablet or phone layout.** Only one Responsive or AdaptiveTrigger use exists in the XAML. The shell's fixed 300 px queue and 368 px inspector assume a wide window. Evidence C. Owner: `uno-toolkit` (SPEC step 8).
- **[Platform] WebAssembly is never run.** CI publishes `net10.0-browserwasm` in Release (green through 8435e6d). Nothing has run in a browser: not the fonts, the `SKCanvasElement` frame rate, pointer capture, or storage across a reload. Evidence X. Owner: `uno-wasm-pwa`.
- **[States] The Records and Tools Retry buttons are unproven.** They are bound correctly (`ElementName=RowsFeed` / `ToolsFeed`), but neither service can be made to fail, so the error template has never rendered. Evidence C. Owner: `uno-component-states`.
- **[Failure handling] The capture-failure path is unproven.** It exists (`Proof/Services/WorkbenchStore.cs:145-150`, `FailEvery` config, Retry toast) but was not driven at runtime. Evidence C. Owner: `uno-component-states`.

### Minors

- **[Accessibility] The 8 point-strip buttons expose no automation name at step 1.** `uno_app_find_elements` returned refs h to o with empty names, although `InspectPage.xaml:232` binds `Aria`. Evidence R. Owner: `winui-xaml`.
- **[Accessibility] The photo hotspots are about 17 px on screen.** They are 48 px in the 0.36-scaled frame (`InspectPage.xaml:134-143`), below the 40 px minimum target. Evidence C (geometry). Owner: `userinterface-wiki-uno`.
- **[Interactions] Drag, inertia and arrow-key rotation are not proven.** The App MCP cannot drag, and `key_press` does not reach the viewport. Evidence X.
- **[Interactions] HoldButton (scan and sign) was not driven to completion this pass.** Evidence X.
- **[Performance] No frame-time measurement for the wireframe** (3,158 edges), on either head. Evidence X.
- **[Testing] No UI tests.** The App MCP flows exist only as session evidence.

## Not checked (X)

- **Workflows 3 to 6 at runtime.** The app process ended mid-pass, most likely from a screenshot of a minimized window (a known gotcha). It was not relaunched without asking. Check: relaunch and drive all 8 points, the load check and Sign through peer actions.
- **The WASM head.** It was never launched. Check: `uno_app_start` with `net10.0-browserwasm`, then the reload-persistence check once storage exists.
- **The stress view and dark theme on the viewport.** These need a completed point set. Check: decide 8 points, then toggle the theme.
- **Light-palette contrast** (SPEC risk). Check: measure the role pairs in light mode.

## Noted for other skills

- `uno-audit`: two `obj-probe*.log` files sit untracked in the repo root.
- `gold-standard-pass`: these layout review items are still open in `docs/LAYOUT-REVIEW.md`:
  - H1, A1, M1;
  - R1, R2;
  - X1 to X4.

## Unresolved Questions

- **N/A: Authentication.** Is Proof a single-inspector workstation by design, with no sign-in? The signature is a press-and-hold, not an identity.
- **N/A: Forms.** Do readings always come from the tool, so that manual entry is out of scope?
- **Derived workflows 1 to 6.** Do they match what a demo of Proof must show?
- **X on supported heads.** Everything on WASM, plus workflows 3 to 6 on desktop.
- **Simulated by design (SPEC):** the tool readings, the work order and calibration data come from the catalogue with artificial latency. The UI labels the readings as simulated ("SIMULATED · TD-12 SENDS THE READING"). Persistence is not on the simulated list in SPEC, which is why it is a Blocker.
