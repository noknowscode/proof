# HANDOFF — Proof (SL24 rigging inspection workbench)

Resume from this file in a Claude Code session **rooted in this folder** (so `.mcp.json` loads `uno` and `uno-app`).
Kickoff: "Resume from HANDOFF.md. Build SPEC.md plan step 5 onward."

## Source of truth
- `SPEC.md`: architecture, design, interaction and graph briefs, plan, quality gates.
- The prototype: the `Workbench` artboard on the "SL24 Part Inspection" design canvas (claude.ai artifact). Every behaviour in SPEC exists there and runs.

## State (2026-12-08, before step 4)
- Scaffold: Uno.Sdk 7.0.22, .NET 10, desktop + WebAssembly, Skia renderer, Material + Toolkit + MVUX + Navigation + ThemeService + Dsp.
- **Domain done** (`Proof.Domain`, no Uno references):
  - the catalogue (8 points, 2 parts, queue, tools);
  - the `Inspection` record and every transition in `InspectionRules`, including the rule that a failed point skips straight to Hold;
  - `AnchorGeometry` (3,158 edges) and `StressModel`, which reproduces the prototype exactly: SF 1.48 with Bolt C loose, 1.73 re-torqued.
- **Tests:** 19 passing (`dotnet test Proof.Tests`).
- **Theme:**
  - `Styles/ColorPaletteOverride.json` holds the dark and light Material roles. Primary is orange (accent), Secondary is neutral (action buttons), Tertiary is amber (caution) and Error is rose (failure). Every pair is at least 4.5:1.
  - Fonts: Archivo (variable file plus `.manifest` → static 400–800) and Space Mono (Regular/Bold manifest). `Themes/Fonts.xaml` is the Material `FontOverrideSource`, and `MonoFontFamily` is for data.
  - `Themes/Motion.xaml` and `Themes/Icons.xaml` hold the prototype's motion tokens and its 15 stroke icons.
- **Shell:**
  - `MainPage` has a header, a vertical `utu:TabBar` rail synced to a Visibility region, and the routes Main → Inspect (default) / Records / Tools.
  - Inspect shows the empty state from the work-order feed.
  - Records shows the point catalogue.
  - Tools shows calibration cards from a real `IListFeed`, with Progress/None/Error templates.
- **Verified:**
  - `dotnet build` is 0 warnings and 0 errors on both heads.
  - `dotnet publish -c Release` succeeds for desktop and WebAssembly.
  - The desktop head was launched on Linux X11: the Archivo and Space Mono fonts render and the region navigation works.
- Default theme is Dark (`App.xaml` `RequestedTheme`). The theme toggle arrives with `IThemeService` in step 4.

## Step 4 done (2026-12-08, commits f3d4c0a, 7894c44, dd83f9e; CI green; repo public on GitHub)
- Shell pieces:
  - `Controls/RailItem.cs` + `Themes/RailItem.xaml`: the inspection-frame rail (brackets, construction marks, anchors, tooltips, badge).
  - Header: palette button, theme button, inspector toggle.
  - `!Palette` (ResultDataViewMap, returns a `PaletteCommand`) and `!Keys` dialogs, both built on `Controls/ShellDialog`.
- Verified on the desktop head through the App MCP:
  - rail select → Records/Tools;
  - QUEUE toggle;
  - palette filter + Enter + Esc;
  - palette → Records/Tools stays inside the shell;
  - keys sheet in both themes;
  - theme toggle;
  - Reset.
- Gates: lint 0 gating hits, 22 tests pass, the Release desktop build has 0 warnings.
- Fixes found at runtime:
  - Shell navigation from MainModel must use `qualifier: Qualifiers.Nested`, because MainModel's navigator is the outer Frame. A bare route replaced the whole shell.
  - A ContentDialog follows the Application theme, so ShellDialog copies the window content's ActualTheme.
  - A style-setter Foreground resolves at app scope, so the sheet title uses a TitleTemplate.
  - Material ContentDialog content is about 512 px wide.

## Next (SPEC Implementation Plan)
5. InspectPage: queue, photo + hotspots, point strip, inspector step templates, action bar, HoldButton (pointer capture), toasts + undo, rework.
6. PartViewport (`SKCanvasElement`): port `draw`/`drawModel`/`frame` from the prototype, drag + inertia, scan transition, loupe.
7. Records/Tools from RecordStore (Uno.Extensions.Storage, add the `Storage` UnoFeature), WASM reload persistence.
8. Tablet (600–1100) and phone (<600) layouts.
9. Motion polish, reduced motion, responsive bands. 10. Gates (see SPEC Quality Gates).

## Notes and decisions
- The test project uses NUnit + FluentAssertions, as scaffolded. The SPEC was updated to match.
- C5-00918's lockwire reads 4.30 (band 2.00–4.00), so its suggested verdict is FAIL. A clean path needs a manual pass.
- `PROOF_NO_STUDIO=1` skips `UseStudio()` for headless runs.
- The rail uses Fluent glyph placeholders until the RailItem template (step 4) draws the authored stroke icons. `PathIcon` would fill these open stroke paths, so it isn't used.

## Unresolved Questions
- Should the icon set stay as the prototype's authored stroke icons, or move to Fluent System Icons? The rule prefers an open set, but the rail's anchor points are tied to the authored vertices.
- Native Android/iOS heads are omitted in v1.
- The Dsp task regenerates `ColorPaletteOverride.xaml` from the JSON at build time. It logged a one-off "uno.themes.winui.markup not in cache" warning on first regeneration; later builds are clean.
- **KeyboardAccelerators (Ctrl K, [, ], ?) are unverified.**
  - `uno_app_key_press` skips the accelerator pipeline.
  - A posted WM_KEYDOWN for `[` didn't toggle either.
  - Next: verify by hand, or by SendInput with the user's OK. If they really fail, look at TabBarItem accelerators and the key codes 219/221/191.
- The theme icon is a Fluent glyph (E706), which mixes icon sets.
- The queue and inspector toggles have no panes until step 5.
- The save indicator is deferred to step 7 (RecordStore).
- Rail motion ignores reduced motion: UISettings.AnimationsEnabled is hardcoded to true on Skia desktop.
- The LockOn overshoot is approximated with BackEase.
- RESET is 64 px tall; the prototype uses 48.
- Every MainPage.xaml edit is a Hot Reload rude edit, so each needs a restart.
- The public repo exposes the commit author email.
- `Updates-12-8/` is untracked and wasn't created in this session. Ask the user what it is.

## 2026-12-09 · branch `refine/gpu-stage`

Done
- GPU part stage (SPEC Addendum A). Captures: `docs/media/gpu-stage-before-after.jpg` (SkiaSharp | GPU, Wireframe then Stress), `docs/media/gpu-stage-lens-and-turn.jpg`.
- Empty-state hint no longer truncates ("or Ctrl K for any command" wraps beside the button).
- Axis triad and caption moved to the frame's bottom-left.
- 47 tests pass (4 new in `AnchorSolidTests`). Desktop and wasm Debug builds: 0 warnings.

Verified on: Linux, Xvfb, wgpu on llvmpipe (Vulkan, CPU). Not verified: Windows, a hardware GPU, frame times, a browser.

Open: startup `Navigation failed for route 'Main'`
- Fault: a default `ImmutableArray<T>` reaches an `ItemsSource` on InspectPage while `View` has no value yet. The app recovers.
- Tried: `IImmutableList<T>` for `InspectView.Parts` and `StageView.Steps/Modes/Spots/Status`. The fault goes away, and the first Photo → Wireframe change then fails to reach the page (Stress → Wireframe still works). Reverted.
- Tried: `StageView.Status` alone. Fault remains.
- `ShellView`'s arrays on MainPage are not involved (changing them alone changes nothing).
- Next: give `InspectModel.View` a synchronous first value, or bind the four lists through a null-for-default converter.

Headless clicks: under Xvfb the first click after a pointer jump can miss; move the pointer onto the control, then click.

## 2026-12-09 · branch `lab-stage` (on top of `refine/gpu-stage`)

Done: Proof Lab's renderer is the Inspect stage (SPEC Addendum B). Captures: `docs/media/lab-stage-lit.png`, `docs/media/lab-stage-views.jpg`.
Verified headless on Linux (software Vulkan): Lit, Raking with lamp drag, Wire with scan, Section with slider, Stress after Re-run, X-ray lens, Trace. 49 tests pass. Desktop and wasm Debug builds: 0 warnings.
Not verified: Windows, a hardware GPU, a browser, keyboard shortcuts for the new views, the no-WebGPU fallback layout.
Not ported from Proof Lab: findings marked on the surface, what-if, the path-traced certificate.
