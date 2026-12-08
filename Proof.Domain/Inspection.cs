using System.Collections.Immutable;

namespace Proof.Domain;

public enum PointStatus { Open, Pass, Fail, Flag }
public enum Verdict { Pass, Fail, Flag }
public enum ProofResult { Held, Low }
public enum Decision { Clear, Refer, Hold }

/// <summary>Immutable state of one part's inspection. Every workflow action is a pure function in <see cref="InspectionRules"/>.</summary>
public sealed record Inspection
{
    public int Step { get; init; } = 1;
    public int MaxStep { get; init; } = 1;
    public bool Scanned { get; init; }
    public ImmutableArray<double?> Reads { get; init; } = [.. Enumerable.Repeat<double?>(null, 8)];
    public ImmutableArray<PointStatus> Status { get; init; } = [.. Enumerable.Repeat(PointStatus.Open, 8)];
    public int Selected { get; init; } = Catalog.IdMarkPoint;
    public ProofResult? Proof { get; init; }
    public double? SafetyFactor { get; init; }
    /// <summary>The last test shown was the re-torque what-if (failed bolts treated as passed).</summary>
    public bool WhatIf { get; init; }
    /// <summary>Result of the test on screen (the recorded run, or the what-if); null while none has been shown.</summary>
    public ProofResult? Shown { get; init; }
    public ImmutableHashSet<int> Reworked { get; init; } = [];
    public DateTimeOffset? Signed { get; init; }

    public int OpenCount => Status.Count(s => s == PointStatus.Open);
    public int FailCount => Status.Count(s => s == PointStatus.Fail);
    public int FlagCount => Status.Count(s => s == PointStatus.Flag);
    public bool HasFailure => FailCount > 0;
    public bool IsSigned => Signed is not null;
}

public static class InspectionRules
{
    public static Inspection Fresh() => new();

    /// <summary>The ID mark scan records point 06 as passed and unlocks Inspect.</summary>
    public static Inspection Scan(Inspection i, double grade) => i with
    {
        Scanned = true,
        Reads = i.Reads.SetItem(Catalog.IdMarkPoint, grade),
        Status = i.Status.SetItem(Catalog.IdMarkPoint, PointStatus.Pass),
        MaxStep = Math.Max(i.MaxStep, 2),
    };

    public static Inspection Capture(Inspection i, int point, double reading) =>
        i.Reads[point] is not null ? i : i with { Reads = i.Reads.SetItem(point, reading) };

    /// <summary>
    /// Records a verdict for the selected point and moves to the next open one.
    /// Any change invalidates the proof result. Once every point is recorded, a failure opens
    /// Release directly (a part with a failed point is never proof-loaded); otherwise Load check opens.
    /// </summary>
    public static Inspection Decide(Inspection i, Verdict v)
    {
        if (i.Step != 2 || i.Reads[i.Selected] is null) return i;
        var status = i.Status.SetItem(i.Selected, v switch { Verdict.Pass => PointStatus.Pass, Verdict.Fail => PointStatus.Fail, _ => PointStatus.Flag });
        var allRecorded = !status.Contains(PointStatus.Open);
        var maxStep = allRecorded
            ? Math.Max(i.MaxStep, status.Contains(PointStatus.Fail) ? 4 : 3)
            : Math.Min(i.MaxStep, 2);
        var next = NextOpen(status, i.Selected);
        return i with
        {
            Status = status,
            Selected = next >= 0 ? next : i.Selected,
            MaxStep = maxStep,
            Proof = null, SafetyFactor = null, WhatIf = false, Shown = null,
        };
    }

    public static int NextOpen(ImmutableArray<PointStatus> status, int from)
    {
        for (var k = 1; k <= status.Length; k++)
        {
            var p = ((from + k) % status.Length + status.Length) % status.Length;
            if (status[p] == PointStatus.Open) return p;
        }
        return -1;
    }

    public static Inspection GoStep(Inspection i, int step)
    {
        if (step < 1 || step > i.MaxStep) return i;
        if (step == 2)
        {
            var open = NextOpen(i.Status, -1);
            return i with { Step = 2, Selected = open >= 0 ? open : i.Selected };
        }
        return i with { Step = step };
    }

    public static Inspection Advance(Inspection i, int step) => GoStep(i with { MaxStep = Math.Max(i.MaxStep, step) }, step);

    public static Inspection Select(Inspection i, int point) =>
        i.Step == 1 || point is < 0 or > 7 ? i : i with { Selected = point, Step = 2 };

    /// <summary>Applies a finished proof run. A what-if run is shown but never recorded.</summary>
    public static Inspection ApplyProof(Inspection i, double safetyFactor, bool whatIf)
    {
        var result = safetyFactor >= Catalog.MinSafetyFactor ? ProofResult.Held : ProofResult.Low;
        return whatIf
            ? i with { WhatIf = true, Shown = result }
            : i with { Proof = result, SafetyFactor = safetyFactor, WhatIf = false, Shown = result, MaxStep = Math.Max(i.MaxStep, 4) };
    }

    /// <summary>Statuses the stress model sees: a what-if treats failed bolts as re-torqued.</summary>
    public static ImmutableArray<PointStatus> EffectiveStatus(Inspection i, bool whatIf) =>
        whatIf ? [.. i.Status.Select(s => s == PointStatus.Fail ? PointStatus.Pass : s)] : i.Status;

    /// <summary>Reopens every failed point for re-inspection.</summary>
    public static Inspection Rework(Inspection i)
    {
        var status = i.Status; var reads = i.Reads; var set = i.Reworked;
        for (var p = 0; p < 8; p++)
        {
            if (status[p] != PointStatus.Fail) continue;
            status = status.SetItem(p, PointStatus.Open); reads = reads.SetItem(p, null); set = set.Add(p);
        }
        var open = NextOpen(status, -1);
        return i with
        {
            Status = status, Reads = reads, Reworked = set,
            Proof = null, SafetyFactor = null, WhatIf = false, Shown = null,
            Step = 2, MaxStep = 2, Selected = open >= 0 ? open : 0,
        };
    }

    /// <summary>Back from a what-if to the recorded (as found) result.</summary>
    public static Inspection ShowAsFound(Inspection i) => i with { WhatIf = false, Shown = i.Proof };

    public static Inspection Sign(Inspection i, DateTimeOffset at) => i.IsSigned ? i : i with { Signed = at };

    public static Decision DecisionFor(Inspection i) =>
        i.HasFailure || i.Proof == ProofResult.Low ? Decision.Hold
        : i.FlagCount > 0 ? Decision.Refer
        : Decision.Clear;

    /// <summary>The status line on the part's queue card.</summary>
    public static string StageLabel(Inspection i)
    {
        var d = DecisionFor(i);
        if (i.IsSigned) return d switch { Decision.Hold => "HOLD", Decision.Refer => "REFERRED", _ => "RELEASED" };
        if (!i.Scanned) return "NOT STARTED";
        if (i.OpenCount > 0) return $"INSPECTING {8 - i.OpenCount}/8";
        if (d == Decision.Hold) return "HOLD · TO SIGN";
        if (i.Proof is null) return "LOAD CHECK";
        return "READY TO SIGN";
    }

    public static string SignLabel(Decision d) => d switch
    {
        Decision.Hold => "Sign out of service",
        Decision.Refer => "Sign referral",
        _ => "Sign release",
    };
}
