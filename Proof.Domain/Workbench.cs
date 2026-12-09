using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Proof.Domain;

/// <summary>
/// How the stage shows the part. <see cref="Photo"/> is the part as it looks: lit in real time on the GPU stage, the
/// product photo where WebGPU is unavailable. Raking and Section were added for the GPU stage; values are appended so
/// stored state keeps its meaning.
/// </summary>
public enum ViewMode { Photo, Wire, Stress, Raking, Section }
public enum ToastKind { Info, Ok, Warn }
/// <summary>What is running for the active part. Only one simulated tool works at a time.</summary>
public enum Busy { None, Scanning, Capturing, Testing }
/// <summary>Whether the durable record (parts and audit trail) matches what is on disk.</summary>
public enum SaveState { Saved, Saving, Failed }

/// <summary>The durable part of <see cref="WorkbenchState"/>: what survives a restart. Everything else is session UI.</summary>
public sealed record RecordSnapshot(ImmutableArray<Inspection> Parts, ImmutableList<AuditEvent> Events);

public sealed record Toast(int Id, string Text, ToastKind Kind, bool CanUndo, bool CanRetry = false)
{
    public bool IsWarn => Kind == ToastKind.Warn;
}

public sealed partial record AuditEvent(DateTimeOffset At, string Who, string Text)
{
    public string Time => At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    /// <summary>Events about a failure, hold, low margin, flag, referral or rework carry the error cue.</summary>
    public bool IsAlert => AlertWords().IsMatch(Text);
    /// <summary>Alert events read in the error role; the words (fail, hold, rework...) carry the cue too.</summary>
    public Tone Tone => IsAlert ? Tone.Bad : Tone.Text;

    [GeneratedRegex("fail|hold|low|flag|refer|rework", RegexOptions.IgnoreCase)]
    private static partial Regex AlertWords();
}

/// <summary>The decision before the last one, so Undo can put it back.</summary>
public sealed record UndoSnapshot(int Part, Inspection Before);

/// <summary>Everything the workbench shows. Immutable; <see cref="WorkbenchRules"/> holds every transition.</summary>
public sealed record WorkbenchState
{
    public ImmutableArray<Inspection> Parts { get; init; } = [InspectionRules.Fresh(), InspectionRules.Fresh()];
    public int? Active { get; init; }
    public ViewMode Mode { get; init; } = ViewMode.Photo;
    public bool Loupe { get; init; }
    /// <summary>The raking lamp: degrees around the part and above the bench.</summary>
    public double LampAzimuth { get; init; } = 205;
    public double LampElevation { get; init; } = 16;
    /// <summary>The section plane's offset from the part's centre plane, mm.</summary>
    public double SectionCut { get; init; }
    /// <summary>The progressive path tracer is running on the stage.</summary>
    public bool Trace { get; init; }
    public Busy Busy { get; init; }
    /// <summary>The proof load on screen, kN: ramps during a test, set by hand from the manual slider.</summary>
    public double Load { get; init; }
    public Toast? Toast { get; init; }
    public int ToastSeq { get; init; }
    public UndoSnapshot? Undo { get; init; }
    /// <summary>Audit trail, newest first, capped at 60 like the prototype.</summary>
    public ImmutableList<AuditEvent> Events { get; init; } = [];
    public bool ShowProcedure { get; init; }
    public bool ShowHistory { get; init; }
    public bool ShowManualLoad { get; init; }
    /// <summary>The sign button is being pressed and held.</summary>
    public bool Holding { get; init; }
    public SaveState Save { get; init; }

    public Inspection? Current => Active is int a ? Parts[a] : null;
    public int SignedCount => Parts.Count(p => p.IsSigned);
}

public static class WorkbenchRules
{
    public const int Parts = 2;

    public static WorkbenchState Fresh() => new();

    public static RecordSnapshot Snapshot(WorkbenchState s) => new(s.Parts, s.Events);

    /// <summary>True when the durable part changed, so it needs writing.</summary>
    public static bool RecordChanged(WorkbenchState before, WorkbenchState after) =>
        before.Parts != after.Parts || before.Events != after.Events;

    /// <summary>
    /// Puts a stored record back. Only onto a state nothing has happened in yet (no events), so a slow load never
    /// overwrites work started meanwhile; a snapshot of the wrong shape is ignored.
    /// </summary>
    public static WorkbenchState Restore(WorkbenchState s, RecordSnapshot r) =>
        !s.Events.IsEmpty || r.Parts.Length != Parts || r.Parts.Any(p => p.Reads.Length != Catalog.Points.Count)
            ? s
            : s with { Parts = r.Parts, Events = r.Events ?? [] };

    public static WorkbenchState SetSave(WorkbenchState s, SaveState save) => s.Save == save ? s : s with { Save = save };

    static WorkbenchState SetCurrent(WorkbenchState s, Func<Inspection, Inspection> f) =>
        s.Active is int a ? s with { Parts = s.Parts.SetItem(a, f(s.Parts[a])) } : s;

    static WorkbenchState Log(WorkbenchState s, DateTimeOffset at, string text)
    {
        var who = s.Active is int a ? Catalog.Parts[a].Serial : "WO";
        var events = s.Events.Insert(0, new AuditEvent(at, who, text));
        return s with { Events = events.Count > 60 ? events.RemoveRange(60, events.Count - 60) : events };
    }

    public static WorkbenchState WithToast(WorkbenchState s, string text, ToastKind kind, bool undo = false, bool retry = false) =>
        s with { Toast = new Toast(s.ToastSeq + 1, text, kind, undo, retry), ToastSeq = s.ToastSeq + 1 };

    public static WorkbenchState DismissToast(WorkbenchState s, int id) => s.Toast?.Id == id ? s with { Toast = null } : s;

    // ---------- navigation ----------

    /// <summary>Leaving Inspect drops the stress/wire view and any toast.</summary>
    public static WorkbenchState LeaveInspect(WorkbenchState s) => s with { Mode = ViewMode.Photo, Toast = null };

    public static WorkbenchState OpenPart(WorkbenchState s, int part)
    {
        if (part is < 0 or >= Parts || s.Active == part) return s;
        return s with
        {
            Active = part, Mode = ViewMode.Photo, Load = 0, Busy = Busy.None, Holding = false,
            ShowProcedure = false, ShowHistory = false, ShowManualLoad = false,
        };
    }

    public static WorkbenchState GoStep(WorkbenchState s, int step)
    {
        var p = s.Current;
        if (p is null || step < 1 || step > p.MaxStep) return s;
        var mode = step == 3 ? ViewMode.Stress : s.Mode == ViewMode.Stress ? ViewMode.Photo : s.Mode;
        var next = SetCurrent(s, i => InspectionRules.GoStep(i, step)) with { Mode = mode };
        return step == p.Step ? next : next with { Toast = null };
    }

    public static WorkbenchState Advance(WorkbenchState s, int step) =>
        s.Current is null ? s : GoStep(SetCurrent(s, i => i with { MaxStep = Math.Max(i.MaxStep, step) }), step);

    public static WorkbenchState PickPoint(WorkbenchState s, int point)
    {
        var p = s.Current;
        if (p is null || p.Step == 1 || point is < 0 or > 7) return s;
        if (p.Step != 2)
            return SetCurrent(s, i => i with { Selected = point, Step = 2 }) with { Mode = s.Mode == ViewMode.Stress ? ViewMode.Photo : s.Mode };
        return SetCurrent(s, i => i with { Selected = point }) with { Busy = s.Busy == Busy.Capturing ? Busy.None : s.Busy };
    }

    public static WorkbenchState StepPoint(WorkbenchState s, int delta) =>
        s.Current is { } p ? PickPoint(s, ((p.Selected + delta) % 8 + 8) % 8) : s;

    public static WorkbenchState SetMode(WorkbenchState s, ViewMode m) =>
        m == ViewMode.Stress && (s.Current?.MaxStep ?? 0) < 3 ? s : s with { Mode = m };

    public static WorkbenchState SetLamp(WorkbenchState s, double azimuth, double elevation) =>
        s with { LampAzimuth = ((azimuth % 360) + 360) % 360, LampElevation = Math.Clamp(elevation, 3, 88) };

    public static WorkbenchState SetSectionCut(WorkbenchState s, double mm) => s with { SectionCut = Math.Clamp(mm, -60, 60) };

    public static WorkbenchState ToggleTrace(WorkbenchState s) => s.Current is null ? s : s with { Trace = !s.Trace };

    public static WorkbenchState CycleMode(WorkbenchState s)
    {
        if (s.Current is not { } p) return s;
        ViewMode[] order = p.MaxStep >= 3
            ? [ViewMode.Photo, ViewMode.Raking, ViewMode.Wire, ViewMode.Stress, ViewMode.Section]
            : [ViewMode.Photo, ViewMode.Raking, ViewMode.Wire, ViewMode.Section];
        var at = Array.IndexOf(order, s.Mode);
        return s with { Mode = order[(at + 1) % order.Length] };
    }

    public static WorkbenchState ToggleLoupe(WorkbenchState s) => s with { Loupe = !s.Loupe };

    // ---------- identify ----------

    public static WorkbenchState BeginScan(WorkbenchState s) =>
        s.Current is { Scanned: false } && s.Busy == Busy.None
            ? SetCurrent(s, i => i with { Selected = Catalog.IdMarkPoint }) with { Busy = Busy.Scanning }
            : s;

    public static WorkbenchState CompleteScan(WorkbenchState s, int part, DateTimeOffset at)
    {
        if (s.Active != part || s.Busy != Busy.Scanning) return s;
        var grade = Catalog.Parts[part].Measured[Catalog.IdMarkPoint];
        var serial = Catalog.Parts[part].Serial;
        var next = SetCurrent(s, i => InspectionRules.Scan(i, grade)) with { Busy = Busy.None };
        next = Log(next, at, $"Scanned serial {serial} · grade {grade:0.00}");
        return WithToast(next, $"Serial {serial} matches {Catalog.WorkOrder}", ToastKind.Ok);
    }

    // ---------- inspect ----------

    public static WorkbenchState BeginCapture(WorkbenchState s) =>
        s.Current is { Step: 2 } p && p.Reads[p.Selected] is null && s.Busy == Busy.None ? s with { Busy = Busy.Capturing } : s;

    /// <summary>The simulated tool answered for <paramref name="point"/>. A reworked point reads just above nominal.</summary>
    public static WorkbenchState CompleteCapture(WorkbenchState s, int part, int point, DateTimeOffset at)
    {
        if (s.Busy != Busy.Capturing) return s;
        if (s.Active != part || s.Current!.Selected != point) return s with { Busy = Busy.None };
        var p = s.Current;
        var reading = p.Reworked.Contains(point) ? Catalog.ReworkedReading(point) : Catalog.Parts[part].Measured[point];
        var c = Catalog.Points[point];
        var next = SetCurrent(s, i => InspectionRules.Capture(i, point, reading)) with { Busy = Busy.None };
        return Log(next, at, $"Read {c.Code} {reading:0.00} {c.Unit} · {c.Tool}");
    }

    /// <summary>The simulated tool did not answer. Nothing is recorded; the toast offers Retry.</summary>
    public static WorkbenchState CaptureFailed(WorkbenchState s, int part, int point, DateTimeOffset at)
    {
        if (s.Busy != Busy.Capturing) return s;
        var next = s with { Busy = Busy.None };
        if (s.Active != part) return next;
        var tool = Catalog.Points[point].Tool;
        next = Log(next, at, $"Read failed · {tool} did not answer");
        return WithToast(next, $"{tool} did not answer · nothing recorded", ToastKind.Warn, retry: true);
    }

    public static WorkbenchState Decide(WorkbenchState s, Verdict v, DateTimeOffset at)
    {
        if (s.Current is not { Step: 2 } p || s.Active is not int a || p.Reads[p.Selected] is null) return s;
        var point = p.Selected;
        var next = SetCurrent(s, i => InspectionRules.Decide(i, v)) with { Undo = new UndoSnapshot(a, p) };
        var word = v.ToString().ToLowerInvariant();
        next = Log(next, at, $"{Catalog.Points[point].Code} marked {word}");
        var left = next.Current!.OpenCount;
        var text = $"{Catalog.Points[point].Short} marked {word.ToUpperInvariant()}" + (left > 0 ? $" · {left} open" : " · all points recorded");
        return WithToast(next, text, v == Verdict.Pass ? ToastKind.Ok : ToastKind.Warn, undo: true);
    }

    public static WorkbenchState Undo(WorkbenchState s, DateTimeOffset at)
    {
        if (s.Undo is not { } u || u.Part != s.Active) return s;
        var next = s with { Parts = s.Parts.SetItem(u.Part, u.Before), Undo = null, Toast = null };
        return Log(next, at, "Undid last decision");
    }

    // ---------- load check ----------

    public static WorkbenchState BeginTest(WorkbenchState s, bool whatIf) =>
        s.Current is null || s.Busy == Busy.Testing ? s
        : SetCurrent(s, i => i with { WhatIf = whatIf, Shown = null }) with { Mode = ViewMode.Stress, Busy = Busy.Testing, Load = 0 };

    public static WorkbenchState TickLoad(WorkbenchState s, double kn) => s.Busy == Busy.Testing ? s with { Load = kn } : s;

    /// <summary>The ramp reached 80 kN. The safety factor comes from the stress model on the statuses under test.</summary>
    public static WorkbenchState CompleteTest(WorkbenchState s, int part, DateTimeOffset at)
    {
        if (s.Busy != Busy.Testing) return s;
        var done = s with { Busy = Busy.None, Load = Catalog.ProofLoadKn };
        if (s.Active != part) return done with { Load = 0 };
        var p = s.Current!;
        var whatIf = p.WhatIf;
        var sf = StressModel.Evaluate(InspectionRules.EffectiveStatus(p, whatIf)).SafetyFactor;
        var held = sf >= Catalog.MinSafetyFactor;
        var next = SetCurrent(done, i => InspectionRules.ApplyProof(i, sf, whatIf));
        if (whatIf) return WithToast(next, $"What-if · re-torqued joint reaches SF {sf:0.00}", ToastKind.Info);
        next = Log(next, at, $"Proof 80 kN {(held ? "held" : "margin low")} · SF {sf:0.00}");
        return WithToast(next, held ? $"Proof test held · SF {sf:0.00}" : $"Margin low · SF {sf:0.00} under 1.50", held ? ToastKind.Ok : ToastKind.Warn);
    }

    public static WorkbenchState ShowAsFound(WorkbenchState s) =>
        s.Current is null ? s : SetCurrent(s, InspectionRules.ShowAsFound) with { Load = Catalog.ProofLoadKn };

    /// <summary>The manual load slider stops a running ramp and shows the field at the chosen load.</summary>
    public static WorkbenchState SetLoad(WorkbenchState s, double kn) =>
        s with { Load = Math.Clamp(Math.Round(kn), 0, 140), Busy = s.Busy == Busy.Testing ? Busy.None : s.Busy };

    // ---------- release ----------

    public static WorkbenchState Rework(WorkbenchState s, DateTimeOffset at)
    {
        if (s.Current is not { } p || p.IsSigned) return s;
        var names = Enumerable.Range(0, 8).Where(i => p.Status[i] == PointStatus.Fail).Select(i => Catalog.Points[i].Short).ToList();
        if (names.Count == 0) return s;
        var list = string.Join(", ", names);
        var next = SetCurrent(s, InspectionRules.Rework) with { Mode = ViewMode.Photo, Load = 0 };
        next = Log(next, at, $"Rework issued · {list}");
        return WithToast(next, $"Rework issued · re-inspect {list}", ToastKind.Info);
    }

    public static string DecisionWord(Decision d) => d switch
    {
        Decision.Hold => "Hold for rework",
        Decision.Refer => "Referred to engineering",
        _ => "Released for service",
    };

    public static WorkbenchState Sign(WorkbenchState s, DateTimeOffset at)
    {
        if (s.Current is not { Step: 4, IsSigned: false } p) return s;
        var d = InspectionRules.DecisionFor(p);
        var next = SetCurrent(s, i => InspectionRules.Sign(i, at)) with { Holding = false };
        next = Log(next, at, $"Signed · {DecisionWord(d)}");
        return WithToast(next, $"{DecisionWord(d)} · record signed", d == Decision.Clear ? ToastKind.Ok : ToastKind.Warn);
    }

    public static WorkbenchState SetHolding(WorkbenchState s, bool on) =>
        on && s.Current is not { Step: 4, IsSigned: false } ? s : s with { Holding = on };

    /// <summary>Opens the next unsigned part, or closes the stage when both are signed.</summary>
    public static WorkbenchState NextPart(WorkbenchState s)
    {
        var from = s.Active ?? -1;
        for (var k = 1; k <= Parts; k++)
        {
            var i = (from + k) % Parts;
            if (!s.Parts[i].IsSigned) return OpenPart(s, i);
        }
        return s with { Active = null, Mode = ViewMode.Photo, Busy = Busy.None };
    }

    /// <summary>The part the empty state's call to action opens: the first unsigned one, or -1 when the day is done.</summary>
    public static int NextUnsigned(WorkbenchState s) => s.Parts[0].IsSigned ? (s.Parts[1].IsSigned ? -1 : 1) : 0;

    public static WorkbenchState ToggleProcedure(WorkbenchState s) => s with { ShowProcedure = !s.ShowProcedure };
    public static WorkbenchState ToggleHistory(WorkbenchState s) => s with { ShowHistory = !s.ShowHistory };
    public static WorkbenchState ToggleManualLoad(WorkbenchState s) => s with { ShowManualLoad = !s.ShowManualLoad };
}
