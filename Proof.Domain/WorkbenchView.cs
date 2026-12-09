using System.Collections.Immutable;
using System.Globalization;

namespace Proof.Domain;

/// <summary>Semantic ink. The app maps each tone onto a Material role brush; the domain never names a colour.</summary>
public enum Tone { Text, Muted, Dim, Bad, Accent, AccentText, Caution, Pass }

/// <summary>Point status shapes: pass a filled circle, fail a filled square, flag a hollow diamond, open a hollow circle.</summary>
public enum Mark { Open, Pass, Fail, Flag }

public enum Segment { Todo, Current, Done }

/// <summary>Shape flags for a <see cref="Mark"/>, so XAML can show the right glyph without converters.</summary>
public static class MarkShape
{
    public static bool Round(Mark m) => m is Mark.Open or Mark.Pass;
    public static Tone Tone(Mark m) => m switch { Mark.Fail or Mark.Flag => Domain.Tone.Bad, Mark.Pass => Domain.Tone.Text, _ => Domain.Tone.Muted };
}

/// <summary>The part photo's pixel frame; hotspot positions are percentages of it.</summary>
public static class PhotoFrame
{
    public const double Width = 779, Height = 1092;
}

public enum InspectorKind { Empty, Identify, Inspect, LoadCheck, Release }

public enum ActionId
{
    Scan, Begin, Capture, Next, Pass, Fail, Flag, RecordHold, ToLoadCheck,
    Simulate, RunTest, IfRetorqued, ShowAsFound, Rerun, ToRelease, Rework, Sign, NextPart,
}

public sealed record Crumb(string Label, Tone Tone);

public sealed record QueueCard(int Part, string Name, string Serial, string Location, string Stage, Tone StageTone, bool IsCurrent,
    ImmutableArray<Segment> Segments, string Aria)
{
    public Tone Frame => IsCurrent ? Tone.Accent : Tone.Dim;
    public ImmutableArray<Tone> SegmentTones => [.. Segments.Select(g => g switch { Segment.Done => Tone.Accent, Segment.Current => Tone.Text, _ => Tone.Dim })];
}

public sealed record StepSegment(int Step, string Text, double Width, double Fill, bool IsCurrent, bool IsReachable, string Aria)
{
    public double FillWidth => Width * Fill / 100;
    public Tone Tone => IsCurrent ? Tone.Text : IsReachable ? Tone.Muted : Tone.Dim;
}

public sealed record ModeChip(ViewMode Mode, string Label, bool IsOn, bool IsEnabled, string Aria)
{
    public Tone Tone => IsOn ? Tone.Text : IsEnabled ? Tone.Muted : Tone.Dim;
}

public sealed record Spot(int Index, string Number, string Name, double X, double Y, Mark Mark, bool IsSelected, bool IsFail,
    string Value, Tone ValueTone, string Tip, string Aria, bool IsEnabled)
{
    public bool IsRound => MarkShape.Round(Mark);
    public bool IsSquare => Mark == Mark.Fail;
    public bool IsDiamond => Mark == Mark.Flag;
    public bool IsFilled => Mark is Mark.Pass or Mark.Fail;
    public Tone MarkTone => MarkShape.Tone(Mark);
    public Tone Frame => IsSelected ? Tone.Accent : IsFail ? Tone.Bad : Tone.Dim;
    /// <summary>Top-left of the 48 px hotspot in the photo frame.</summary>
    public double Left => X / 100 * PhotoFrame.Width - 24;
    public double Top => Y / 100 * PhotoFrame.Height - 24;
}

public sealed record ActionView(ActionId Id, string Label, string Key, bool IsPrimary, bool IsSelected, bool IsWarn, bool IsEnabled,
    bool Grows, string Aria)
{
    public bool HasKey => Key.Length > 0;
    public bool IsHold => Id == ActionId.Sign;
    public bool ShowFilled => IsPrimary && !IsHold;
    public bool ShowOutlined => !IsPrimary && !IsHold;
    public Tone Frame => IsSelected ? Tone.Accent : Tone.Dim;
}

public sealed record IdRow(string Key, string Value, bool Known)
{
    public Tone Tone => Known ? Tone.Text : Tone.Dim;
}

public sealed record MacroView(double Zoom, double X, double Y, string Label, bool RingBad)
{
    public Tone RingTone => RingBad ? Tone.Bad : Tone.Text;
}

public sealed record PointView(string Eyebrow, string Title, string State, Tone StateTone, Mark Mark, string Nominal, string Tolerance,
    string Tool, string Unit, string Value, Tone ValueTone, string Delta, Tone DeltaTone, double MarkPct, bool HasReading, bool MarkBad,
    string Low, string High, string Procedure, string Last, string Trend)
{
    public bool IsRound => MarkShape.Round(Mark);
    public bool IsSquare => Mark == Mark.Fail;
    public bool IsDiamond => Mark == Mark.Flag;
    public bool IsFilled => Mark is Mark.Pass or Mark.Fail;
    public bool NoReading => !HasReading;
    public Tone MarkerTone => MarkBad ? Tone.Bad : Tone.Text;
}

public sealed record LoadView(string Title, string Body, string Tag, Tone TagTone, string Big, Tone BigTone, double Pct, bool BarBad,
    double Load, int PeakMPa, string PeakAt, Tone HotTone)
{
    public Tone BarTone => BarBad ? Tone.Bad : Tone.Accent;
    public string LoadText => $"{Load:0} kN";
    public string PeakText => $"{PeakMPa} MPa";
}

public sealed record ReleaseView(string Title, bool IsClear, string Body, string Points, Tone PointsTone, string ProofText, Tone ProofTone,
    string SignedText, bool Signing, ImmutableArray<string> SignLines, bool Submitted, string SavedTitle)
{
    public Tone TitleTone => IsClear ? Tone.Text : Tone.Bad;
}

public sealed record InspectorView(InspectorKind Kind, MacroView? Macro, string IdentifyTitle, string IdentifyBody, ImmutableArray<IdRow> IdRows,
    PointView? Point, LoadView? LoadCheck, ReleaseView? Release, ImmutableArray<ActionView> Actions, string Hint, bool Capturing, bool Scanning)
{
    public bool IsEmpty => Kind == InspectorKind.Empty;
    public bool IsIdentify => Kind == InspectorKind.Identify;
    public bool IsInspect => Kind == InspectorKind.Inspect;
    public bool IsLoadCheck => Kind == InspectorKind.LoadCheck;
    public bool IsRelease => Kind == InspectorKind.Release;
    public bool HasMacro => Macro is not null;
    public bool HasActions => !Actions.IsEmpty;
    public bool NotCapturing => !Capturing;
    public bool ShowProcedure { get; init; }
    public bool ShowHistory { get; init; }
    public bool ShowManualLoad { get; init; }
    public double ProcedureAngle => ShowProcedure ? 90 : 0;
    public double HistoryAngle => ShowHistory ? 90 : 0;
    public double ManualAngle => ShowManualLoad ? 90 : 0;
    /// <summary>The action Enter runs: the first enabled primary, never the hold-to-sign button.</summary>
    public ActionId? Primary => Actions.FirstOrDefault(a => a.IsPrimary && a.IsEnabled && !a.IsHold)?.Id;
}

public sealed record StageView(string Serial, string Location, string Hint, ImmutableArray<StepSegment> Steps, ImmutableArray<ModeChip> Modes,
    ViewMode Mode, bool LoupeOn, bool LoupeEnabled, bool ShowScanBox, bool Scanning, bool ShowSpots, ImmutableArray<Spot> Spots, bool StripEnabled,
    bool ShowStamp, string StampWord, string StampSub, bool StampBad, bool ShowLegend, double Load, string Aria)
{
    public Tone StampTone => StampBad ? Tone.Bad : Tone.Text;
    public string LoadText => $"{Load:0} kN";
    public string ModeText => Mode switch { ViewMode.Wire => "WIREFRAME", ViewMode.Stress => "STRESS", ViewMode.Raking => "RAKING", ViewMode.Section => "SECTION", _ => "LIT" };
    public bool IsSection { get; init; }
    public double SectionCut { get; init; }
    public string SectionText => $"CUT {SectionCut:+0;-0;0} mm";
    public bool TraceOn { get; init; }
    /// <summary>Point status for the part viewport's anchors and stress field; empty when no part is open.</summary>
    public ImmutableArray<PointStatus> Status { get; init; } = [];
    /// <summary>The selected point while recording (step 2), else -1.</summary>
    public int Selected { get; init; } = -1;
}

public sealed record EmptyView(string Date, string Title, string Body, string Cta, int CtaPart);

/// <summary>
/// What the Inspect page shows: the empty state when no part is open, else the stage. <see cref="Parts"/> feeds the
/// part switcher that replaces the queue pane below the desktop width (the switcher's visibility is responsive XAML).
/// </summary>
public sealed record InspectView(bool HasPart, EmptyView Empty, StageView Stage, ImmutableArray<QueueCard> Parts)
{
    public bool NoPart => !HasPart;
}

/// <summary>One part's inspection record on the Records page: what was found, what was decided, when it was signed.</summary>
public sealed record RecordRow(int Part, string Serial, string Name, string Location, string Stage, Tone StageTone,
    string Points, Tone PointsTone, string Proof, string Signed, bool IsSigned, string Aria);

public sealed record ShellView(ImmutableArray<Crumb> Crumbs, ImmutableArray<QueueCard> Queue, int Done, double DonePct, string DoneText,
    InspectorView Inspector, Toast? Toast, bool HasUndo, bool HasPart, SaveState Save = SaveState.Saved)
{
    /// <summary>Header save status. Failure carries the error cue and the words, never colour alone.</summary>
    public string SaveText => Save switch { SaveState.Saving => "SAVING", SaveState.Failed => "NOT SAVED", _ => "ALL SAVED" };
    public Tone SaveTone => Save == SaveState.Failed ? Tone.Bad : Tone.Muted;
    public string SaveAria => Save switch
    {
        SaveState.Saving => "Saving the record on this device",
        SaveState.Failed => "Record not saved: storage on this device is unavailable",
        _ => "All changes saved on this device",
    };
    public bool HasToast => Toast is not null;
    public string ToastText => Toast?.Text ?? "";
    public Tone ToastTone => Toast?.Kind switch { ToastKind.Warn => Tone.Bad, ToastKind.Ok => Tone.Accent, _ => Tone.Muted };
    public bool HasRetry => Toast is { CanRetry: true };
}

/// <summary>Projects <see cref="WorkbenchState"/> into what each pane shows. A pure port of the prototype's renderVals.</summary>
public static class WorkbenchView
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Pad(int i) => (i + 1).ToString("00", Inv);
    static string F2(double v) => v.ToString("0.00", Inv);
    static string Label(PointStatus s) => s.ToString().ToUpperInvariant();
    static Mark MarkOf(PointStatus s) => s switch { PointStatus.Pass => Mark.Pass, PointStatus.Fail => Mark.Fail, PointStatus.Flag => Mark.Flag, _ => Mark.Open };

    /// <summary>Peak names read better in sentence case: "EYE CROWN" → "Eye crown", "BOLT C" → "Bolt C".</summary>
    public static string NiceName(string name)
    {
        if (name.Length == 0) return name;
        var w = name.ToLowerInvariant();
        w = char.ToUpperInvariant(w[0]) + w[1..];
        return w.Length >= 2 && w[^2] == ' ' && w[^1] is >= 'a' and <= 'd' ? w[..^1] + char.ToUpperInvariant(w[^1]) : w;
    }

    public static (string Stage, Tone Tone) StageOf(Inspection q)
    {
        var dec = InspectionRules.DecisionFor(q);
        var label = InspectionRules.StageLabel(q);
        var tone = q.IsSigned ? (dec == Decision.Clear ? Tone.Text : Tone.Bad)
            : !q.Scanned ? Tone.Muted
            : q.OpenCount == 0 && dec == Decision.Hold ? Tone.Bad
            : Tone.Text;
        return (label, tone);
    }

    public static ShellView Shell(WorkbenchState s, string section)
    {
        var crumbs = section switch
        {
            "Records" => [new Crumb("Records", Tone.Text)],
            "Tools" => [new Crumb("Tools", Tone.Text)],
            _ when s.Current is { } p => ImmutableArray.Create(new Crumb($"SL24 {Catalog.Parts[s.Active!.Value].Serial}", Tone.Muted), new Crumb(Catalog.Steps[p.Step - 1], Tone.Text)),
            _ => ImmutableArray.Create(new Crumb("Today", Tone.Text)),
        };
        var done = s.SignedCount;
        return new ShellView(crumbs, Queue(s), done, done / 2.0 * 100, $"{done}/2 today",
            section == "Inspect" ? Inspector(s) : EmptyInspector(), s.Toast, s.Toast is { CanUndo: true } && s.Undo is not null, s.Current is not null, s.Save);
    }

    /// <summary>The parts that have an inspection on record (scanned at least), in queue order. Empty means none started.</summary>
    public static ImmutableList<RecordRow> Records(WorkbenchState s) =>
        [.. Enumerable.Range(0, WorkbenchRules.Parts).Where(i => s.Parts[i].Scanned).Select(i =>
        {
            var p = s.Parts[i];
            var part = Catalog.Parts[i];
            var queued = Catalog.Queue.First(q => q.Part == i);
            var (stage, tone) = StageOf(p);
            var recorded = p.Status.Count(x => x != PointStatus.Open);
            var issues = string.Join(" · ", new[] { (p.FailCount, "FAIL"), (p.FlagCount, "FLAG") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
            var points = $"{recorded}/{p.Status.Length} POINTS" + (issues.Length > 0 ? " · " + issues : "");
            var proof = p.Proof switch
            {
                ProofResult.Held => $"PROOF HELD · SF {F2(p.SafetyFactor ?? 0)}",
                ProofResult.Low => $"MARGIN LOW · SF {F2(p.SafetyFactor ?? 0)}",
                _ => p.HasFailure && p.OpenCount == 0 ? "PROOF SKIPPED · POINT FAILED" : "PROOF NOT RUN",
            };
            var signed = p.Signed is { } at ? $"SIGNED {Stamp(at)}" : "NOT SIGNED";
            return new RecordRow(i, part.Serial, queued.Name, part.Location, stage, tone, points, issues.Length > 0 ? Tone.Bad : Tone.Muted,
                proof, signed, p.IsSigned, $"{queued.Name} {part.Serial}, {stage.ToLowerInvariant()}, {points.ToLowerInvariant()}, {signed.ToLowerInvariant()}");
        })];

    public static ImmutableArray<QueueCard> Queue(WorkbenchState s) =>
        [.. Catalog.Queue.Where(q => !q.IsScheduled).Select(q =>
        {
            var qp = s.Parts[q.Part];
            var (stage, tone) = StageOf(qp);
            var on = s.Active == q.Part;
            var segs = Enumerable.Range(1, 4).Select(k =>
            {
                var done = qp.IsSigned || k < qp.Step || (k == qp.Step && (k == 1 ? qp.Scanned : k == 3 && qp.Proof is not null));
                return done ? Segment.Done : k == qp.Step && qp.Scanned ? Segment.Current : Segment.Todo;
            }).ToImmutableArray();
            return new QueueCard(q.Part, q.Name, q.Serial, Catalog.Parts[q.Part].Location, stage, tone, on, segs,
                $"{q.Name} {q.Serial}, {stage.ToLowerInvariant()}{(on ? ", open" : "")}");
        })];

    public static EmptyView Empty(WorkbenchState s, DateOnly today)
    {
        var n = s.SignedCount;
        var next = WorkbenchRules.NextUnsigned(s);
        var date = today.ToString("dddd · MMM dd", Inv).ToUpperInvariant();
        return new EmptyView(date,
            n == 0 ? "Two anchors due today." : n == 1 ? "One anchor left today." : "Today’s anchors are signed.",
            n < 2 ? "Each SL24 is identified, read at eight points, proof-checked at 80 kN and signed before it goes back on the truss."
                  : "Both records are saved on this device under Records. The shackle and the sling open later this week.",
            next < 0 ? "View records" : $"{(s.Parts[next].Scanned ? "Continue" : "Start")} {Catalog.Parts[next].Serial}",
            next);
    }

    static InspectorView EmptyInspector() =>
        new(InspectorKind.Empty, null, "", "", [], null, null, null, [], "", false, false);

    static ActionView A(ActionId id, string label, string key = "", bool primary = false, bool enabled = true, bool grows = true,
        bool selected = false, bool warn = false, string? aria = null) =>
        new(id, label, key, primary, selected, warn, enabled, grows, aria ?? label);

    public static InspectorView Inspector(WorkbenchState s) =>
        Build(s) with { ShowProcedure = s.ShowProcedure, ShowHistory = s.ShowHistory, ShowManualLoad = s.ShowManualLoad };

    static InspectorView Build(WorkbenchState s)
    {
        if (s.Current is not { } p || s.Active is not int a) return EmptyInspector();
        var actions = ImmutableArray<ActionView>.Empty;
        var hint = "";
        switch (p.Step)
        {
            case 1:
            {
                var mc = Catalog.Points[Catalog.IdMarkPoint];
                var scanning = s.Busy == Busy.Scanning;
                var title = p.Scanned ? "Serial matches the work order" : scanning ? "Reading the ID mark…" : "Scan the engraved ID mark";
                var body = p.Scanned
                    ? $"Part record, lot and material certificate are loaded. Print grade {F2(p.Reads[Catalog.IdMarkPoint]!.Value)} clears the 3.50 minimum, so point 06 is already recorded."
                    : "Hold the verifier square to the housing face. The serial pulls up the part record and checks it against WO-4471 before any reading counts.";
                (string K, string V)[] idv = [("Serial", Catalog.Parts[a].Serial), ("Lot", "24-1107"), ("Material cert", "17-4PH · on file"), ("Last service", "Dec 2025 · passed"), ("Work order", "WO-4471 · match")];
                var rows = idv.Select(r => new IdRow(r.K, p.Scanned ? r.V : "——", p.Scanned)).ToImmutableArray();
                if (p.Scanned) { actions = [A(ActionId.Begin, "Begin inspection", "↵", primary: true)]; hint = "NEXT · 7 POINTS TO READ"; }
                else { actions = [A(ActionId.Scan, scanning ? "Scanning…" : "Scan ID mark", scanning ? "" : "↵", primary: true, enabled: !scanning)]; hint = "SIMULATED · BV-2 BARCODE VERIFIER"; }
                return new InspectorView(InspectorKind.Identify, new MacroView(3.0, mc.X, mc.Y, "×3.0 · ID MARK", !p.Scanned), title, body, rows,
                    null, null, null, actions, hint, false, scanning);
            }
            case 2:
            {
                var i = p.Selected; var c = Catalog.Points[i]; var r = p.Reads[i]; var st = p.Status[i];
                var inTol = r is double rv && c.InTolerance(rv);
                var delta = r is double dv ? dv - c.Nominal : 0;
                var bad = st == PointStatus.Fail || (r is not null && !inTol);
                var stateBad = st is PointStatus.Fail or PointStatus.Flag || (st == PointStatus.Open && r is not null && !inTol);
                var point = new PointView(
                    $"POINT {Pad(i)} · {8 - p.OpenCount}/8", c.Title,
                    r is null ? "OPEN" : st == PointStatus.Open ? (inTol ? "IN TOLERANCE" : "OUT OF TOLERANCE") : Label(st),
                    stateBad ? Tone.Bad : r is null ? Tone.Muted : Tone.Text, MarkOf(st),
                    $"{F2(c.Nominal)} {c.Unit}", F2(c.Tolerance), c.Tool, c.Unit.ToUpperInvariant(),
                    r is double v ? F2(v) : "—", r is null ? Tone.Dim : inTol ? Tone.Text : Tone.Bad,
                    r is null ? "no reading yet" : $"{(delta >= 0 ? "+" : "−")}{F2(Math.Abs(delta))} vs nom.", r is not null && !inTol ? Tone.Bad : Tone.Muted,
                    r is null ? 50 : Math.Clamp(50 + delta / c.Tolerance * 25, 2, 98), r is not null, r is not null && !inTol,
                    F2(c.Low), F2(c.High), c.Procedure, $"{F2(c.Last)} {c.Unit}",
                    r is double t ? $"{(t - c.Last >= 0 ? "+" : "−")}{F2(Math.Abs(t - c.Last))} since" : "");
                var capturing = s.Busy == Busy.Capturing;
                if (p.OpenCount == 0)
                {
                    actions = [p.FailCount > 0 ? A(ActionId.RecordHold, "Record hold", "↵", primary: true) : A(ActionId.ToLoadCheck, "Continue to load check", "↵", primary: true)];
                    hint = p.FailCount > 0 ? "A FAILED POINT HOLDS THE PART · PROOF TEST OPTIONAL" : "ALL 8 POINTS RECORDED · P / F / G STILL CHANGE THIS POINT";
                }
                else if (r is null)
                {
                    actions = [A(ActionId.Capture, capturing ? "Reading…" : "Capture reading", capturing ? "" : "↵", primary: true, enabled: !capturing),
                        A(ActionId.Next, "Next", "→", grows: false, aria: "Next point")];
                    hint = $"SIMULATED · {c.Tool} SENDS THE READING";
                }
                else
                {
                    bool Sug(Verdict v) => st == PointStatus.Open && (v == Verdict.Pass ? inTol : v == Verdict.Fail && !inTol);
                    actions = [
                        A(ActionId.Pass, "Pass", "P", primary: Sug(Verdict.Pass), selected: st == PointStatus.Pass, aria: "Mark pass"),
                        A(ActionId.Fail, "Fail", "F", primary: Sug(Verdict.Fail), selected: st == PointStatus.Fail, warn: true, aria: "Mark fail"),
                        A(ActionId.Flag, "Flag", "G", selected: st == PointStatus.Flag, warn: true, aria: "Mark flag"),
                    ];
                    hint = inTol ? "SUGGESTED · PASS, READING IS INSIDE THE BAND" : "SUGGESTED · FAIL, READING IS OUTSIDE THE BAND";
                }
                return new InspectorView(InspectorKind.Inspect, new MacroView(3.6, c.X, c.Y, $"×3.6 · POINT {Pad(i)}", bad), "", "", [],
                    point, null, null, actions, hint, capturing, false);
            }
            case 3:
            {
                var running = s.Busy == Busy.Testing;
                var res = running ? null : p.Shown;
                var wi = p.WhatIf;
                var bolts = Enumerable.Range(0, 4).Where(i => p.Status[i] == PointStatus.Fail).ToList();
                var boltNames = string.Join(", ", bolts.Select(i => Catalog.Points[i].Short));
                var held = p.FailCount > 0;
                var field = StressModel.Evaluate(InspectionRules.EffectiveStatus(p, wi));
                var sf = field.SafetyFactor;
                var title = running ? "Ramping to 80 kN…"
                    : res is null ? (held ? "Optional: simulate the joint" : "Proof the joint at 80 kN")
                    : wi ? "What-if: bolts re-torqued"
                    : held ? $"Held for {boltNames}"
                    : res == ProofResult.Held ? "Proof test held" : "Margin too low";
                var body = running ? "Load climbs while the model shows where stress collects. Watch the hot spot."
                    : res is null
                        ? (held
                            ? (bolts.Count > 0
                                ? $"{Catalog.Points[bolts[0]].Short} read {F2(p.Reads[bolts[0]]!.Value)} N·m, under the band, so the part is held whatever the test shows. A part with a failed point is never proof-loaded; this simulation only shows the rework crew where load collects."
                                : "A failed point already holds the part. A part with a failed point is never proof-loaded; this simulation only shows where load collects.")
                            : "Every bolt is inside its torque band. Prove the part carries the 80 kN proof load with a 1.50 margin.")
                    : wi ? $"With the failed bolts at nominal torque the same joint reaches {F2(sf)}." + (held ? " The part stays on hold until rework is re-inspected." : " Rework fixes it.")
                    : held ? $"Stress collects at {NiceName(field.PeakName)}. The part is already held for {boltNames}; this result goes on the rework ticket."
                    : res == ProofResult.Held ? $"Peak stress sits at the {field.PeakName.ToLowerInvariant()}. The part clears the minimum margin."
                    : $"The under-torqued joint slips and stress collects at {NiceName(field.PeakName)}. The margin falls under 1.50.";
                var show = res is not null;
                var low = show && sf < Catalog.MinSafetyFactor;
                var load = new LoadView(title, body,
                    running ? "TESTING" : !show ? "NOT RUN" : wi ? "WHAT-IF" : "AS FOUND", wi ? Tone.AccentText : Tone.Muted,
                    running ? "…" : show ? F2(sf) : "—", low ? Tone.Bad : show ? Tone.Text : Tone.Dim,
                    show ? Math.Min(100, sf / 2.5 * 100) : running ? Math.Min(100, s.Load / Catalog.ProofLoadKn * 40) : 0, low,
                    s.Load, (int)Math.Round(field.PeakMPa(s.Load)), field.PeakName, low ? Tone.Bad : Tone.Text);
                var goesHold = held || p.Proof == ProofResult.Low;
                if (running) actions = [A(ActionId.RunTest, "Testing…", primary: true, enabled: false)];
                else if (!show)
                    actions = held
                        ? [A(ActionId.Simulate, "Simulate", grows: false), A(ActionId.RecordHold, "Record hold", "↵", primary: true)]
                        : [A(ActionId.RunTest, "Run proof test", "↵", primary: true)];
                else
                    actions = [
                        wi ? A(ActionId.ShowAsFound, "Show as found")
                           : bolts.Count > 0 ? A(ActionId.IfRetorqued, "If re-torqued") : A(ActionId.Rerun, "Re-run", grows: false),
                        A(goesHold ? ActionId.RecordHold : ActionId.ToRelease, goesHold ? "Record hold" : "Release decision", "↵", primary: true, enabled: held || p.Proof is not null),
                    ];
                hint = held ? "OPTIONAL · THE HOLD IS ALREADY SET BY THE FAILED POINT" : "SIMULATED · 17-4PH H1150 · σy 725 MPa";
                return new InspectorView(InspectorKind.LoadCheck, null, "", "", [], null, load, null, actions, hint, false, false);
            }
            default:
            {
                var dc = InspectionRules.DecisionFor(p);
                var fails = Enumerable.Range(0, 8).Where(i => p.Status[i] == PointStatus.Fail).Select(i => Catalog.Points[i].Short).ToList();
                var flags = Enumerable.Range(0, 8).Where(i => p.Status[i] == PointStatus.Flag).Select(i => Catalog.Points[i].Short).ToList();
                var serial = $"SL24-{Catalog.Parts[a].Serial}";
                var passes = p.Status.Count(x => x == PointStatus.Pass);
                var summary = string.Join(" · ", new[] { $"{passes} PASS" }
                    .Concat(fails.Count > 0 ? [$"{fails.Count} FAIL"] : [])
                    .Concat(flags.Count > 0 ? [$"{flags.Count} FLAG"] : []));
                var body = dc switch
                {
                    Decision.Hold => (fails.Count > 0 ? $"{string.Join(", ", fails)} failed. " : "")
                        + (p.Proof == ProofResult.Low ? $"Proof margin {F2(p.SafetyFactor ?? 0)} is under 1.50. " : "")
                        + "Rework and re-inspect now, or sign the part out of service.",
                    Decision.Refer => $"{string.Join(", ", flags)} flagged for review. Sign the record over to engineering.",
                    _ => $"All 8 points pass and the proof test held at {F2(p.SafetyFactor ?? 0)}. Signing releases the anchor.",
                };
                ImmutableArray<string> lines = dc switch
                {
                    Decision.Hold => [$"{serial} is tagged out of service and moves to quarantine.",
                        $"A rework ticket opens{(fails.Count > 0 ? " for " + string.Join(", ", fails) : "")} and the rigging lead is notified."],
                    Decision.Refer => [$"{serial} stays out of service until engineering signs.", "A review request goes to engineering with the flagged points."],
                    _ => [$"{serial} returns to service on the truss.", "The next periodic inspection is due in 6 months."],
                };
                var release = new ReleaseView(
                    dc switch { Decision.Hold => "Hold for rework", Decision.Refer => "Refer to engineering", _ => "Clear for service" },
                    dc == Decision.Clear, body, summary, fails.Count > 0 || flags.Count > 0 ? Tone.Bad : Tone.Text,
                    p.Proof is null ? "SKIPPED · POINT FAILED" : $"{(p.Proof == ProofResult.Held ? "HELD · " : "MARGIN LOW · ")}{F2(p.SafetyFactor ?? 0)}",
                    p.Proof == ProofResult.Held ? Tone.Text : p.Proof is null ? Tone.Muted : Tone.Bad,
                    p.Signed is { } at ? Stamp(at) : "not yet", !p.IsSigned, lines, p.IsSigned, s.Save switch
                    {
                        SaveState.Saved => $"Record {serial} saved",
                        SaveState.Saving => $"Saving record {serial}",
                        _ => $"Record {serial} not saved",
                    });
                if (p.IsSigned)
                {
                    var more = Enumerable.Range(0, WorkbenchRules.Parts).Any(i => i != a && !s.Parts[i].IsSigned);
                    actions = [A(ActionId.NextPart, more ? "Next anchor" : "Back to queue", "↵", primary: true)];
                    hint = "RECORD LOCKED · CHANGES NEED A NEW INSPECTION";
                }
                else
                {
                    var word = InspectionRules.SignLabel(dc);
                    var sign = A(ActionId.Sign, s.Holding ? "Keep pressing…" : word, primary: true, aria: $"{word}. Press and hold for one second to sign the record");
                    actions = dc == Decision.Hold ? [A(ActionId.Rework, "Rework", grows: false), sign] : [sign];
                    hint = "PRESS AND KEEP DOWN FOR 1 S · SPACE ALSO WORKS";
                }
                return new InspectorView(InspectorKind.Release, null, "", "", [], null, null, release, actions, hint, false, false);
            }
        }
    }

    public static string Stamp(DateTimeOffset at) => at.ToString("MMM dd, yyyy · HH:mm", Inv);

    public static StageView Stage(WorkbenchState s)
    {
        var p = s.Current;
        var a = s.Active ?? 0;
        var mode = s.Mode;
        var steps = Catalog.Steps.Select((n, i) =>
        {
            var k = i + 1;
            var cur = p is not null && p.Step == k;
            var reach = p is not null && k <= p.MaxStep;
            var fill = p is null ? 0
                : k < p.Step || p.IsSigned ? 100
                : k == p.Step ? (k == 1 ? (p.Scanned ? 100 : 30) : k == 2 ? (8 - p.OpenCount) / 8.0 * 100 : k == 3 ? (p.Proof is not null ? 100 : 30) : 30)
                : reach ? 100 : 0;
            return new StepSegment(k, cur ? $"{Pad(i)} {n.ToUpperInvariant()}" : Pad(i), cur ? 96 : 28, fill, cur, reach,
                $"Step {k}, {n}{(cur ? ", current" : "")}");
        }).ToImmutableArray();
        var modes = new (ViewMode M, string L)[] { (ViewMode.Photo, "Lit"), (ViewMode.Raking, "Raking"), (ViewMode.Wire, "Wire"), (ViewMode.Stress, "Stress"), (ViewMode.Section, "Section") }
            .Select(m =>
            {
                var dis = m.M == ViewMode.Stress && (p is null || p.MaxStep < 3);
                return new ModeChip(m.M, m.L, mode == m.M, !dis, $"{m.L} view{(dis ? ", available after all points are recorded" : "")}");
            }).ToImmutableArray();
        var spots = Catalog.Points.Select((c, i) =>
        {
            var st = p?.Status[i] ?? PointStatus.Open;
            var r = p?.Reads[i];
            var sel = p is { Step: 2 } && p.Selected == i;
            var reading = r is double v ? $"{F2(v)} {c.Unit} · {Label(st)}" : "No reading yet";
            return new Spot(i, Pad(i), Catalog.PointCodes[i], c.X, c.Y, MarkOf(st), sel, st == PointStatus.Fail,
                r is double rv ? F2(rv) : "—", st == PointStatus.Fail ? Tone.Bad : r is not null ? Tone.Text : Tone.Muted,
                $"{c.Short} · {reading}", $"Point {Pad(i)}, {c.Title}, {Label(st)}{(r is double x ? $", {F2(x)} {c.Unit}" : "")}",
                p is not null && p.Step > 1);
        }).ToImmutableArray();
        var dcs = p is null ? Decision.Clear : InspectionRules.DecisionFor(p);
        var lit = mode is ViewMode.Photo or ViewMode.Raking;
        var hint = s.Loupe && lit ? "X-RAY · HOVER OR TAP\nARROWS · SCROLL TO SIZE"
            : mode switch
            {
                ViewMode.Photo => "LIT · DRAG TO TURN\nCLICK A POINT",
                ViewMode.Raking => "RAKING LIGHT\nDRAG TO MOVE THE LAMP",
                ViewMode.Wire => "WIREFRAME\nDRAG OR ARROW KEYS",
                ViewMode.Section => "SECTION\nSLIDE THE CUT PLANE",
                _ => "STRESS · FRAME MODEL\nDRAG TO TURN",
            };
        return new StageView(
            Catalog.Parts[a].Serial, Catalog.Parts[a].Location.ToUpperInvariant(), hint, steps, modes, mode,
            s.Loupe && lit, lit,
            p is { Step: 1, Scanned: false } && mode == ViewMode.Photo, s.Busy == Busy.Scanning,
            p is { Step: >= 2 } && lit, spots, p is { Step: >= 2 },
            p is { Step: 4, IsSigned: true },
            dcs switch { Decision.Hold => "ON HOLD", Decision.Refer => "REFERRED", _ => "RELEASED" },
            p?.Signed is { } at ? $"SL24-{Catalog.Parts[a].Serial} · {Stamp(at).ToUpperInvariant()}" : "",
            dcs != Decision.Clear, mode == ViewMode.Stress && p is not null, s.Load,
            $"SL24 kinetic anchor, {Catalog.Parts[a].Location}: lock-wired cap screws, engraved barcode, orange jam nut")
        {
            Status = p?.Status ?? [],
            IsSection = mode == ViewMode.Section && p is not null, SectionCut = s.SectionCut, TraceOn = s.Trace,
            Selected = p is { Step: 2 } ? p.Selected : -1,
        };
    }
}
