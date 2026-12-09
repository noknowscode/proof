using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using ProofLab.Core.Geometry;
using ProofLab.Core.Mechanics;

namespace ProofLab.Core.Bench;

public enum Quality { Low, Medium, High, Ultra }

/// <summary>User settings. Quality sets the shadow map size and SSAO sample count; the toggles switch whole passes.</summary>
public sealed record LabSettings(
    Quality Quality, bool Shadows, bool Ssao, bool Bloom, bool Fxaa, double RenderScale, int TraceBounces,
    int CertificateSamples, bool ReducedMotion, bool PerfHud)
{
    public static LabSettings Default { get; } = new(Quality.High, true, true, true, true, 1.0, 4, 128, false, true);

    [System.Text.Json.Serialization.JsonIgnore]
    public int ShadowSize => Quality switch { Quality.Low => 1024, Quality.Ultra => 4096, _ => 2048 };
    [System.Text.Json.Serialization.JsonIgnore]
    public int SsaoSamples => Quality switch { Quality.Low => 6, Quality.Medium => 10, Quality.High => 16, _ => 24 };

    /// <summary>The same settings with every number inside its allowed range.</summary>
    public LabSettings Clamp() => this with
    {
        RenderScale = Math.Clamp(Math.Round(RenderScale * 20) / 20, 0.5, 1), TraceBounces = Math.Clamp(TraceBounces, 1, 8),
        CertificateSamples = Math.Clamp(CertificateSamples, 8, 2048),
    };
}

/// <summary>What the renderer reports back, a few times a second.</summary>
public sealed record RenderStats(bool Available, string Adapter, double FrameMs, int Width, int Height, int Samples, int Triangles, string Error)
{
    public static RenderStats Starting { get; } = new(true, "", 0, 0, 0, 0, 0, "");
}

/// <param name="Report">The load check on the as-found readings: what the gate and the record use.</param>
/// <param name="WhatIf">The load check with out-of-band screws at nominal torque, while the what-if is on screen.</param>
public sealed record BenchSnapshot(BenchState State, LoadReport? Report, RenderStats Stats, LabSettings Settings, LoadReport? WhatIf = null)
{
    /// <summary>The report the Load stage and the stress view show.</summary>
    public LoadReport? Shown => WhatIf ?? Report;
}

public sealed record UnitCard(int Index, string Serial, string Section, string Description, string Status, Tone StatusTone, Tone Frame, string Aria);

public sealed record FindingRow(int Id, string Badge, string Title, string Severity, Tone Tone, Tone Frame, string Where, string Aria);

public sealed record LeftView(
    string OrderId, string Title, string Meta, string Progress, IImmutableList<UnitCard> Units, bool HasUnit,
    string FindingsHeader, IImmutableList<FindingRow> Findings, bool NoFindings);

public sealed record StepItem(int Stage, string Label, bool IsEnabled, Tone Tone, Tone Rule, string Aria);

public sealed record ChoiceItem(string Value, string Label, bool IsEnabled, Tone Tone, Tone Frame, string Aria);

public sealed record StageView(
    bool HasUnit, bool NoUnit, IImmutableList<StepItem> Steps, IImmutableList<ChoiceItem> Modes, IImmutableList<ChoiceItem> Tools,
    Tone TraceTone, Tone TraceFrame, string TraceLabel, string Hint, bool ShowCut, bool ShowScale, bool ShowPeak, string Peak, string FirstUnit);

/// <summary>The stage's status line and GPU state. Separate from <see cref="StageView"/> because frame statistics change several times a second.</summary>
public sealed record StatusView(string Status, string Gpu, bool NoGpu, string GpuMessage);

public sealed record TorqueCell(string Status, Tone Tone);

public sealed record CheckRow(string Name, string Demand, string Capacity, string Factor, string Verdict, Tone Tone, double Bar, string Detail, string Aria);

public sealed record GateRow(string Text, string Detail, string Mark, Tone Tone);

public sealed record InspectorView(
    bool HasUnit, bool NoUnit, bool IsIdentify, bool IsInspect, bool IsLoad, bool IsRelease, string Eyebrow, string Title, string Body,
    bool Locked, bool CanEdit, string LockedText,
    bool Identified, string IdentityError, bool HasIdentityError,
    TorqueCell TorqueA, TorqueCell TorqueB, TorqueCell TorqueC, TorqueCell TorqueD, string Traveller, string Band, string LampText,
    bool HasFinding, bool NoFinding, string FindingTitle, string FindingWhere, IImmutableList<ChoiceItem> Kinds, IImmutableList<ChoiceItem> Severities,
    string LegTension, string LegFormula, IImmutableList<ChoiceItem> Legs, IImmutableList<ChoiceItem> Frictions,
    IImmutableList<CheckRow> Checks, string Sf, Tone SfTone, string Governing, string Solve,
    IImmutableList<GateRow> Gates, string Decision, Tone DecisionTone, string SignedText,
    string Primary, bool PrimaryEnabled, string PrimaryHint, bool HasSecondary, string Secondary,
    double HoldMs, bool CanWhatIf, string WhatIfLabel, Tone WhatIfFrame, string WhatIfNote, bool HasWhatIfNote);

public sealed record ShellView(
    string Order, string Unit, string StageName, bool HasUnit, string Backend, Tone BackendTone, bool CanUndo,
    bool HasToast, string ToastText, Tone ToastTone, bool ToastUndo);

/// <summary>
/// What the viewport draws. A class, not a record: MVUX exposes it as one opaque value, and the render thread reads
/// it without locks because nothing in it changes after construction.
/// </summary>
public sealed class SceneFrame(BenchSnapshot snapshot)
{
    public bool HasUnit { get; } = snapshot.State.Current is not null;
    public int Unit { get; } = snapshot.State.Active;
    public string Serial { get; } = snapshot.State.CurrentUnit?.Serial ?? "";
    public ViewMode Mode { get; } = snapshot.State.Mode;
    public Tool Tool { get; } = snapshot.State.Tool;
    public Lamp Lamp { get; } = snapshot.State.Lamp;
    public double Ambient { get; } = snapshot.State.Ambient;
    public double Exaggeration { get; } = snapshot.State.Exaggeration;
    public double SectionCut { get; } = snapshot.State.SectionCut;
    public bool Trace { get; } = snapshot.State.Trace;
    public int CameraReset { get; } = snapshot.State.CameraReset;
    public ImmutableArray<Defect> Defects { get; } = snapshot.State.CurrentUnit?.Defects ?? [];
    public ImmutableArray<Finding> Findings { get; } = snapshot.State.Current?.Findings ?? [];
    public int SelectedFinding { get; } = snapshot.State.Current?.SelectedFinding ?? -1;
    public LoadReport? Report { get; } = snapshot.Shown;
    public LabSettings Settings { get; } = snapshot.Settings;
    public int FocusRequest { get; } = snapshot.State.FocusRequest;
    public Vector3? FocusPoint { get; } = snapshot.State.Current?.Selected?.Position;
}

/// <summary>Projects the bench into what each pane shows. Formatting only: no rule lives here.</summary>
public static class BenchView
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const double BarWidth = 148;

    private static string F(double v, string format = "0.0") => v.ToString(format, Inv);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Lists = new();

    /// <summary>
    /// Returns the previous list instance when the new one has the same items, so a pane's ItemsControl is rebuilt
    /// only when its rows really change (records compare lists by reference).
    /// </summary>
    private static IImmutableList<T> Keep<T>(string key, IEnumerable<T> fresh)
    {
        var list = fresh.ToImmutableList();
        if (Lists.TryGetValue(key, out var old) && old is ImmutableList<T> previous && previous.SequenceEqual(list)) return previous;
        Lists[key] = list;
        return list;
    }

    private static Tone ToneOf(Verdict v) => v switch { Verdict.Pass => Tone.Text, Verdict.Caution => Tone.Caution, _ => Tone.Bad };

    private static string Label(Verdict v) => v switch { Verdict.Pass => "PASS", Verdict.Caution => "CAUTION", _ => "FAIL" };

    public static string GroupName(PartGroup g) => g switch
    {
        PartGroup.Cable => "Wire rope", PartGroup.Ferrule => "Ferrule", PartGroup.Housing => "Housing", PartGroup.Cover => "Cover plate",
        PartGroup.Bolt => "Cap screw", PartGroup.Wire => "Safety wire", PartGroup.Boss => "Rod shank", PartGroup.Rod => "Threaded rod",
        PartGroup.Nut => "Jam nut", _ => "Forged eye",
    };

    private static (string Text, Tone Tone) StatusOf(UnitInspection u) => u.Status switch
    {
        UnitStatus.Released => ("RELEASED", Tone.Text),
        UnitStatus.Hold => ("ON HOLD", Tone.Caution),
        UnitStatus.InProgress => ($"IN PROGRESS · {(int)u.Stage}/4", Tone.Accent),
        _ => ("NOT STARTED", Tone.Muted),
    };

    public static ShellView Shell(BenchSnapshot snap)
    {
        var s = snap.State;
        var stats = snap.Stats;
        var backend = !stats.Available ? "SKIA FALLBACK · NO WEBGPU" : stats.Adapter.Length == 0 ? "WEBGPU" : $"WEBGPU · {stats.Adapter.ToUpperInvariant()}";
        return new ShellView(Catalog.Order.Id, s.CurrentUnit?.Serial ?? "", s.Current is { } u ? u.Stage.ToString() : "", s.Current is not null,
            backend, stats.Available ? Tone.Muted : Tone.Caution, s.History.Count > 0,
            s.Toast is not null, s.Toast?.Text ?? "", s.Toast?.Tone ?? Tone.Text, s.Toast?.CanUndo ?? false);
    }

    public static LeftView Left(BenchSnapshot snap)
    {
        var s = snap.State;
        var order = Catalog.Order;
        var cards = order.Units.Select((part, i) =>
        {
            var (status, tone) = StatusOf(s.Units[i]);
            return new UnitCard(i, part.Serial, part.Section, part.Description, status, tone, i == s.Active ? Tone.Accent : Tone.Dim,
                $"{part.Description} {part.Serial}, {status.ToLowerInvariant()}{(i == s.Active ? ", open" : "")}");
        }).ToImmutableArray();
        var findings = (s.Current?.Findings ?? []).Select(f => new FindingRow(f.Id, f.Id.ToString("00", Inv), $"{f.Kind} · {GroupName(f.Group)}",
            f.Severity.ToString().ToUpperInvariant(),
            f.Severity switch { Severity.Critical or Severity.Major => Tone.Bad, Severity.Minor => Tone.Caution, _ => Tone.Muted },
            f.Id == s.Current!.SelectedFinding ? Tone.Accent : Tone.Dim,
            f.Note.Length > 0 ? f.Note : Where(f.Position),
            $"Finding {f.Id}, {f.Kind}, {f.Severity}, {GroupName(f.Group)}")).ToImmutableArray();
        var done = s.Units.Count(u => u.Signed);
        return new LeftView(order.Id, order.Title, $"Due {order.Due.ToString("MMM dd", Inv)} · {order.Standard} · {order.Units.Length} units",
            $"{done}/{order.Units.Length} signed", Keep("units", cards), s.Current is not null, $"FINDINGS · {findings.Length}", Keep("findings", findings), findings.Length == 0);
    }

    private static string Where(Vector3 p) => $"x {F(p.X, "0")} · y {F(p.Y, "0")} · z {F(p.Z, "0")} mm";

    public static StageView Stage(BenchSnapshot snap)
    {
        var s = snap.State;
        if (s.Current is not { } unit)
            return new StageView(false, true, Keep<StepItem>("steps", []), Keep<ChoiceItem>("modes", []), Keep<ChoiceItem>("tools", []), Tone.Muted, Tone.Dim, "TRACE", "",
                false, false, false, "", $"Open {Catalog.Order.Units[0].Serial}");
        var max = BenchRules.MaxStage(unit);
        string[] names = ["IDENTIFY", "INSPECT", "LOAD", "RELEASE"];
        var steps = Enumerable.Range(1, 4).Select(i => new StepItem(i, $"0{i} {names[i - 1]}", i <= (int)max,
            i == (int)unit.Stage ? Tone.Text : Tone.Muted,
            i == (int)unit.Stage ? Tone.Accent : i < (int)unit.Stage ? Tone.Muted : Tone.Dim,
            $"Stage {i}, {names[i - 1].ToLowerInvariant()}{(i == (int)unit.Stage ? ", current" : i <= (int)max ? "" : ", locked")}")).ToImmutableArray();
        var modes = Enum.GetValues<ViewMode>().Select(m => Choice(m.ToString(), m.ToString(), m == s.Mode, true, $"{m} view")).ToImmutableArray();
        var canMark = unit.Stage == Bench.Stage.Inspect && !unit.Signed;
        var tools = ImmutableArray.Create(
            Choice("Orbit", "ORBIT  O", s.Tool == Tool.Orbit, true, "Orbit tool"),
            Choice("Lamp", "LAMP  L", s.Tool == Tool.Lamp, true, "Lamp tool"),
            Choice("Mark", "MARK  M", s.Tool == Tool.Mark, canMark, "Mark finding tool"),
            Choice("Lens", "X-RAY  X", s.Tool == Tool.Lens, true, "X-ray lens tool"));
        var hint = s.Tool switch
        {
            Tool.Lamp => "Drag to move the lamp across the part",
            Tool.Mark => "Click the part to mark a finding",
            Tool.Lens => s.Mode == ViewMode.Wire ? "Move over the part to see the surface · Shift+wheel or [ ] sizes the lens"
                : "Move over the part to see inside it · Shift+wheel or [ ] sizes the lens",
            _ => "Drag to orbit · right-drag to pan · wheel to zoom",
        };
        var peak = snap.Shown is { } r ? $"σ max {F(r.PeakMPa, "0")} MPa · {r.PeakName} · SF {F(r.SafetyFactor, "0.00")}" : "";
        return new StageView(true, false, Keep("steps", steps), Keep("modes", modes), Keep("tools", tools), s.Trace ? Tone.Accent : Tone.Muted, s.Trace ? Tone.Accent : Tone.Dim,
            s.Trace ? "TRACE ON  T" : "TRACE  T", hint, s.Mode == ViewMode.Section, s.Mode == ViewMode.Stress,
            s.Mode == ViewMode.Stress && snap.Shown is not null, snap.WhatIf is null ? peak : $"WHAT IF · {peak}", "");
    }

    /// <summary>The status line under the viewport: view and renderer on the left, frame statistics on the right.</summary>
    public static StatusView Status(BenchSnapshot snap)
    {
        var s = snap.State;
        if (s.Current is null) return new StatusView("NO UNIT ON THE BENCH", Gpu(snap), NoGpu(snap), GpuMessage(snap));
        var traced = s.Trace && s.Mode is ViewMode.Lit or ViewMode.Raking;
        return new StatusView($"{s.Mode.ToString().ToUpperInvariant()} · {(traced ? $"PATH TRACED · {snap.Stats.Samples} SPP" : s.Mode == ViewMode.Wire ? "HIDDEN LINE" : "RASTER")}{(s.Tool == Tool.Lens ? " · X-RAY LENS" : "")}", Gpu(snap), NoGpu(snap), GpuMessage(snap));
    }

    private static string GpuMessage(BenchSnapshot snap) => !snap.Stats.Available
        ? "WebGPU could not be initialised on this device, so the app is drawing with the Skia fallback."
        : snap.Stats.Error.Length > 0 ? $"The renderer stopped on a GPU error: {snap.Stats.Error}" : "";

    private static bool NoGpu(BenchSnapshot snap) => !snap.Stats.Available || snap.Stats.Error.Length > 0;

    private static string Gpu(BenchSnapshot snap)
    {
        var st = snap.Stats;
        if (!st.Available) return "WebGPU is not available: the 3D bench is off";
        if (st.Error.Length > 0) return $"GPU error: {st.Error}";
        if (!snap.Settings.PerfHud || st.Width == 0) return "";
        return $"{F(st.FrameMs)} ms · {st.Width}×{st.Height} · {st.Triangles / 1000.0:0.0}k tris";
    }

    private static ChoiceItem Choice(string value, string label, bool isChecked, bool enabled, string aria) =>
        new(value, label, enabled, isChecked ? Tone.Accent : enabled ? Tone.Muted : Tone.Dim, isChecked ? Tone.Accent : Tone.Dim,
            aria + (isChecked ? ", selected" : ""));

    public static InspectorView Inspector(BenchSnapshot snap)
    {
        var s = snap.State;
        var empty = new TorqueCell("", Tone.Muted);
        if (s.Current is not { } unit || s.CurrentUnit is not { } part)
        {
            return new InspectorView(false, true, false, false, false, false, "", "", "", false, false, "", false, "", false,
                empty, empty, empty, empty, "", "", "", false, true, "", "", Keep<ChoiceItem>("kinds", []), Keep<ChoiceItem>("severities", []), "", "",
                Keep<ChoiceItem>("legs", []), Keep<ChoiceItem>("frictions", []), Keep<CheckRow>("checks", []), "", Tone.Muted, "", "",
                Keep<GateRow>("gates", []), "", Tone.Muted, "", "", false, "", false, "", 0, false, "", Tone.Dim, "", false);
        }

        // The Load stage shows the what-if while it is on; the gate below always reads the as-found report.
        var report = snap.Shown;
        var stage = unit.Stage;
        var (eyebrow, title, body) = stage switch
        {
            Bench.Stage.Identify => ("STAGE 01", "Confirm identity", "Orbit to the cover plate and read the engraved serial. Type it exactly; the bench checks it against the work order."),
            Bench.Stage.Inspect => ("STAGE 02", "Inspect", "Enter the four cap-screw torque readings, then rake the lamp across the part. Low light angles lift pits, cracks and wear out of the surface."),
            Bench.Stage.Load => ("STAGE 03", "Load check", "Set the lift. The frame model re-solves on every change and paints utilisation on the part."),
            _ => ("STAGE 04", "Release", "The gate below is computed from this unit's record. Sign to write the record and render its certificate."),
        };

        TorqueCell Cell(int i)
        {
            var t = unit.Torque[i];
            if (double.IsNaN(t)) return new TorqueCell("NOT MEASURED", Tone.Muted);
            return Rig.TorqueInBand(t) ? new TorqueCell("IN BAND", Tone.Text)
                : new TorqueCell(t < Rig.NominalTorque ? $"LOW  {F(t - Rig.NominalTorque, "+0.0;-0.0")}" : $"HIGH  {F(t - Rig.NominalTorque, "+0.0;-0.0")}", Tone.Bad);
        }

        var selected = unit.Selected;
        var kinds = Enum.GetValues<FindingKind>().Select(k => Choice(k.ToString(), k.ToString(), selected?.Kind == k, !unit.Signed, $"Kind {k}")).ToImmutableArray();
        var severities = Enum.GetValues<Severity>().Select(v => Choice(v.ToString(), v.ToString(), selected?.Severity == v, !unit.Signed, $"Severity {v}")).ToImmutableArray();

        var load = unit.Load;
        var legs = new[] { 1, 2, 4 }.Select(n => Choice(n.ToString(Inv), n == 1 ? "1 leg" : $"{n} legs", load.Legs == n, !unit.Signed, $"{n} sling legs")).ToImmutableArray();
        var frictions = Enum.GetValues<Friction>().Select(f => Choice(f.ToString(), f == Friction.Dry ? "Dry threads" : "Oiled threads", load.Friction == f, !unit.Signed, $"{f} threads")).ToImmutableArray();
        var checks = report?.Checks.Select(c => new CheckRow(c.Name, $"{F(c.Demand, c.Unit == "kN" ? "0.0" : "0")} {c.Unit}", $"{F(c.Capacity, "0")} {c.Unit}",
            double.IsInfinity(c.Factor) ? "—" : $"×{F(Math.Min(c.Factor, 99), "0.00")}", Label(c.Verdict), ToneOf(c.Verdict),
            Math.Clamp(c.Utilisation / 1.25, 0, 1) * BarWidth, c.Detail,
            $"{c.Name}: {Label(c.Verdict).ToLowerInvariant()}, demand {F(c.Demand, "0.0")} of {F(c.Capacity, "0")} {c.Unit}")).ToImmutableArray() ?? [];

        var gate = BenchRules.Gate(unit, part, snap.Report);
        var off = unit.OffBand;
        var whatIf = snap.WhatIf is not null;
        var screws = string.Join(", ", off.Select(i => Sl24.BoltNames[i]));
        var whatIfNote = snap.WhatIf is { } tried && snap.Report is { } found
            ? $"What if: screw {screws} at {F(Rig.NominalTorque, "0")} N·m. Safety factor {F(Math.Min(tried.SafetyFactor, 99), "0.00")}, against {F(Math.Min(found.SafetyFactor, 99), "0.00")} as found. Not recorded: the gate and the record use the as-found result."
            : "";
        var releasable = gate.All(g => g.Ok);
        var gates = gate.Select(g => new GateRow(g.Text, g.Detail, g.Ok ? "PASS" : "OPEN", g.Ok ? Tone.Text : Tone.Bad)).ToImmutableArray();
        var signedText = unit.SignedAt is { } at
            ? $"{(unit.Status == UnitStatus.Released ? "Released" : "Held")} by {unit.Inspector} · {at.ToString("MMM dd HH:mm", Inv)} · {unit.RecordId}" : "";

        var (primary, enabled, hint) = (unit.Signed, stage) switch
        {
            (true, _) => ("Next unit", true, "Opens the next unsigned unit"),
            (_, Bench.Stage.Identify) => ("Confirm identity", unit.SerialEntry.Trim().Length > 0, "Enter"),
            (_, Bench.Stage.Inspect) => ("Continue to load check", unit.TorquesEntered, unit.TorquesEntered ? "Enter" : "Needs four torque readings"),
            (_, Bench.Stage.Load) => ("Continue to release", true, "Enter"),
            _ => (releasable ? "Hold to sign and release" : "Hold to record the hold", unit.Inspector.Trim().Length > 0,
                unit.Inspector.Trim().Length > 0 ? "Press and hold · writes the record" : "Needs the inspector's name"),
        };
        var holdMs = !unit.Signed && stage == Bench.Stage.Release ? BenchRules.SignHoldMs : 0;

        return new InspectorView(true, false, stage == Bench.Stage.Identify, stage == Bench.Stage.Inspect, stage == Bench.Stage.Load, stage == Bench.Stage.Release,
            eyebrow, title, body, unit.Signed, !unit.Signed, signedText,
            unit.Identified, unit.IdentityError, unit.IdentityError.Length > 0,
            Cell(0), Cell(1), Cell(2), Cell(3),
            $"Traveller (as found): {string.Join(" · ", part.TravellerTorque.Select((t, i) => $"{Sl24.BoltNames[i]} {F(t)}"))}",
            $"Band {F(Rig.NominalTorque - Rig.TorqueTolerance, "0")}–{F(Rig.NominalTorque + Rig.TorqueTolerance, "0")} N·m",
            $"Az {F(s.Lamp.AzimuthDeg, "0")}° · El {F(s.Lamp.ElevationDeg, "0")}° · {F(s.Lamp.Kelvin, "0")} K · ×{F(s.Lamp.Intensity, "0.0")}",
            selected is not null, selected is null, selected is null ? "" : $"Finding {selected.Id:00}", selected is null ? "" : $"{GroupName(selected.Group)} · {Where(selected.Position)}",
            Keep("kinds", kinds), Keep("severities", severities),
            $"{F(load.LegTensionKn)} kN", $"T = W / (n·cos θ) = {F(load.WorkingLoadKn, "0.#")} / ({load.Legs} × cos {F(load.SlingAngleDeg, "0.#")}°)",
            Keep("legs", legs), Keep("frictions", frictions), Keep("checks", checks),
            report is null ? "—" : F(Math.Min(report.SafetyFactor, 99), "0.00"),
            report is null ? Tone.Muted : report.SafetyFactor >= Rig.RequiredSafetyFactor ? Tone.Text : report.SafetyFactor >= 1 ? Tone.Caution : Tone.Bad,
            report is null ? "" : $"Governed by {report.Governing.ToLowerInvariant()} · required {F(Rig.RequiredSafetyFactor, "0.00")}",
            report is null ? "" : $"Frame model · {report.DegreesOfFreedom} DOF · solved in {F(report.SolveMicroseconds, "0")} µs",
            Keep("gates", gates), unit.Signed ? (unit.Status == UnitStatus.Released ? "RELEASED" : "ON HOLD") : releasable ? "READY TO RELEASE" : "HOLD",
            unit.Signed ? (unit.Status == UnitStatus.Released ? Tone.Text : Tone.Caution) : releasable ? Tone.Text : Tone.Caution, signedText,
            primary, enabled, hint, unit.Signed, "Reopen for rework",
            holdMs, stage == Bench.Stage.Load && !unit.Signed && off.Length > 0, whatIf ? "Back to as found" : $"What if screw {screws} were re-torqued",
            whatIf ? Tone.Accent : Tone.Dim, whatIfNote, whatIfNote.Length > 0);
    }
}
