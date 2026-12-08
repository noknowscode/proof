# Build log — Proof

## 2026-12-08 · Scaffold + domain (cloud session)
- Brief: port the Workbench prototype (design canvas) to Uno Platform, desktop + web, from SPEC.md.
- Scaffold:
  - Command: `dotnet new unoapp -preset recommended -tfm net10.0 -theme material -presentation mvux -platforms desktop wasm -tests unit -renderer skia -toolkit -di -config -log default -theme-service -loc -vscode`.
  - Versions: Uno.Templates 7.0.22, Uno.Sdk 7.0.22.
  - Built clean in about 15 s on desktop. WASM needed `dotnet workload install wasm-tools`; after that it built clean in about 70 s.
- Domain port:
  - About 400 lines of C# came from `wb_logic.js` / `wb_render.js` / `eng_geo.js` / `fieldFor`.
  - The stress model matches the prototype to 4 decimals: 1.4800, 1.7324 and 1.2770, with 3,158 edges.
- Surprise: C5-00918 is not a clean part (lockwire 4.30 is out of band). The SPEC's "clean pass" wording was corrected.
- Fonts:
  - Archivo ships only as a variable font, so 5 static instances were cut with fontTools `varLib.instancer` and a `.ttf.manifest` was added for Skia.
  - Rendered correctly on the desktop head (Linux X11).
- Release: `dotnet publish -c Release` succeeded for both heads.
- Tests: 19 passing.
