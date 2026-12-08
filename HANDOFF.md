# HANDOFF — Proof (SL24 rigging inspection workbench)

Resume from this file in a Claude Code session **rooted in this folder** (so `.mcp.json` loads `uno` and `uno-app`).
Kickoff: "Resume from HANDOFF.md. Build SPEC.md plan step 4 onward."

## Source of truth
- `SPEC.md`: architecture, design, interaction and graph briefs, plan, quality gates.
- The prototype: the `Workbench` artboard on the "SL24 Part Inspection" design canvas (claude.ai artifact). Every behaviour in SPEC exists there and runs.

## State (2026-12-08)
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

## Next (SPEC Implementation Plan)
4. Shell: RailItem style (the TabBarItem template is the inspection-frame rail from SPEC Design Brief), header palette/save/inspector toggle, `!Palette` and `!Keys` dialogs, KeyboardAccelerators, theme toggle.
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
- The App MCP runtime verification (`uno-verify`) has not run yet. It needs this rooted Windows session.
- No remote or CI yet. Push to GitHub and add CI before building screen 2 (a scaffolding rule).
