using System.Collections.Immutable;
using System.Numerics;
using ProofLab.Core.Geometry;
using ProofLab.Core.Mechanics;

namespace ProofLab.Core.Bench;

/// <summary>One line of the release gate.</summary>
public sealed record GateItem(string Text, string Detail, bool Ok);

/// <summary>
/// Every state transition of the bench, as pure functions: state in, next state out. A rejected action returns the
/// same state with a toast that says why. The store is the only caller.
/// </summary>
public static class BenchRules
{
    private const int HistoryDepth = 24;
    private static long _toast;

    public static BenchState Fresh() => new(-1, [.. Catalog.Order.Units.Select(_ => UnitInspection.Fresh)],
        ViewMode.Lit, Tool.Orbit, Lamp.Default, 0.18, 20, 0, false, [], null, 0, 0);

    // ---------- helpers ----------

    public static BenchState Say(BenchState s, string text, Tone tone = Tone.Text, bool canUndo = false) =>
        s with { Toast = new Toast(Interlocked.Increment(ref _toast), text, tone, canUndo) };

    public static BenchState DismissToast(BenchState s, long id) => s.Toast?.Id == id ? s with { Toast = null } : s;

    private static BenchState Remember(BenchState s)
    {
        var history = s.History.Add(s with { History = [], Toast = null });
        return s with { History = history.Count > HistoryDepth ? history.RemoveAt(0) : history };
    }

    private static BenchState Edit(BenchState s, Func<UnitInspection, UnitInspection> change, bool remember = false)
    {
        if (s.Current is not { } unit) return s;
        if (unit.Signed) return Say(s, "This record is signed. Reopen it to change it.", Tone.Caution);
        var next = remember ? Remember(s) : s;
        return next with { Units = next.Units.SetItem(s.Active, change(unit)) };
    }

    /// <summary>How long the sign button must be held, in milliseconds. Releasing sooner cancels.</summary>
    public const double SignHoldMs = 900;

    public static Stage MaxStage(UnitInspection unit) =>
        !unit.Identified ? Stage.Identify : !unit.TorquesEntered ? Stage.Inspect : Stage.Release;

    private static ViewMode ModeFor(Stage stage) => stage switch
    {
        Stage.Inspect => ViewMode.Raking, Stage.Load => ViewMode.Stress, _ => ViewMode.Lit,
    };

    private static string Normalise(string serial) => new([.. serial.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)]);

    // ---------- units and stages ----------

    public static BenchState OpenUnit(BenchState s, int index)
    {
        if (index < 0 || index >= s.Units.Length) return s;
        var unit = s.Units[index];
        if (unit.Status == UnitStatus.NotStarted) unit = unit with { Status = UnitStatus.InProgress };
        return s with
        {
            Active = index, Units = s.Units.SetItem(index, unit), Mode = ModeFor(unit.Stage), Tool = Tool.Orbit,
            Trace = false, CameraReset = s.CameraReset + 1, Toast = null, WhatIf = false,
        };
    }

    public static BenchState NextUnit(BenchState s)
    {
        for (var step = 1; step <= s.Units.Length; step++)
        {
            var i = (Math.Max(s.Active, 0) + step) % s.Units.Length;
            if (!s.Units[i].Signed) return OpenUnit(s, i);
        }
        return Say(s, "Every unit on this work order is signed.");
    }

    public static BenchState GoStage(BenchState s, Stage stage)
    {
        if (s.Current is not { } unit) return s;
        if (stage > MaxStage(unit))
            return Say(s, stage == Stage.Inspect ? "Confirm the unit's identity first." : "Enter all four torque readings first.", Tone.Caution);
        return s with
        {
            Units = s.Units.SetItem(s.Active, unit with { Stage = stage }), Mode = ModeFor(stage),
            Tool = stage == Stage.Inspect ? s.Tool : Tool.Orbit, Trace = false, WhatIf = false,
        };
    }

    public static BenchState SetSerial(BenchState s, string text) =>
        s.Current is { Signed: false } unit && unit.SerialEntry != text ? Edit(s, u => u with { SerialEntry = text, IdentityError = "" }) : s;

    public static BenchState ConfirmIdentity(BenchState s)
    {
        if (s.Current is not { } unit || s.CurrentUnit is not { } part) return s;
        if (string.IsNullOrWhiteSpace(unit.SerialEntry))
            return Edit(s, u => u with { IdentityError = "Type the serial engraved on the cover plate." });
        if (Normalise(unit.SerialEntry) != Normalise(part.Serial))
            return Edit(s, u => u with { IdentityError = "That is not the serial on this unit. Read the cover plate again." });
        var next = Edit(s, u => u with { Identified = true, IdentityError = "", SerialEntry = part.Serial, Stage = Stage.Inspect });
        return Say(next with { Mode = ModeFor(Stage.Inspect) }, $"{part.Serial} confirmed");
    }

    // ---------- inspect ----------

    public static BenchState SetTorque(BenchState s, int bolt, double value)
    {
        if (s.Current is not { } unit || bolt is < 0 or > 3) return s;
        if (unit.Torque[bolt].Equals(value)) return s;
        if (!double.IsNaN(value) && value is < 0 or > 400) return Say(s, "A torque reading is between 0 and 400 N·m.", Tone.Bad);
        return Edit(s, u => u with { Torque = u.Torque.SetItem(bolt, value) });
    }

    public static BenchState UseTraveller(BenchState s) =>
        s.CurrentUnit is { } part ? Edit(s, u => u with { Torque = part.TravellerTorque }, remember: true) : s;

    public static BenchState AddFinding(BenchState s, Vector3 position, Vector3 normal, PartGroup group)
    {
        if (s.Current is not { } unit) return s;
        if (unit.Stage != Stage.Inspect) return Say(s, "Findings are marked on the Inspect stage.", Tone.Caution);
        var id = unit.NextFindingId;
        var next = Edit(s, u => u with
        {
            Findings = u.Findings.Add(new Finding(id, FindingKind.Pitting, Severity.Minor, position, normal, group, "")),
            NextFindingId = id + 1, SelectedFinding = id,
        }, remember: true);
        return ReferenceEquals(next, s) || next.Toast?.Tone == Tone.Caution ? next : Say(next, $"Finding {id:00} marked", canUndo: true);
    }

    public static BenchState SelectFinding(BenchState s, int id)
    {
        if (s.Current is not { } unit) return s;
        var found = unit.Findings.Any(f => f.Id == id);
        // Selecting from the list or a marker also asks the viewport to bring the point into view.
        return s with { Units = s.Units.SetItem(s.Active, unit with { SelectedFinding = found ? id : -1 }), FocusRequest = s.FocusRequest + (found ? 1 : 0) };
    }

    public static BenchState DeleteFinding(BenchState s, int id)
    {
        if (s.Current is not { } unit || unit.Findings.All(f => f.Id != id)) return s;
        var next = Edit(s, u => u with { Findings = u.Findings.RemoveAll(f => f.Id == id), SelectedFinding = -1 }, remember: true);
        return next.Toast?.Tone == Tone.Caution ? next : Say(next, $"Finding {id:00} deleted", canUndo: true);
    }

    public static BenchState EditFinding(BenchState s, Func<Finding, Finding> change)
    {
        if (s.Current?.Selected is not { } selected) return s;
        var changed = change(selected);
        return changed == selected ? s : Edit(s, u => u with { Findings = u.Findings.Replace(selected, changed) });
    }

    // ---------- view ----------

    public static BenchState SetMode(BenchState s, ViewMode mode) =>
        s.Current is null || s.Mode == mode ? s : s with { Mode = mode, Trace = s.Trace && mode is ViewMode.Lit or ViewMode.Raking };

    public static BenchState SetTool(BenchState s, Tool tool)
    {
        if (s.Current is not { } unit || s.Tool == tool) return s;
        if (tool == Tool.Mark && (unit.Stage != Stage.Inspect || unit.Signed))
            return Say(s, unit.Signed ? "This record is signed. Reopen it to mark findings." : "Findings are marked on the Inspect stage.", Tone.Caution);
        return s with { Tool = tool };
    }

    public static BenchState SetLamp(BenchState s, Lamp lamp)
    {
        var clamped = new Lamp(((lamp.AzimuthDeg % 360) + 360) % 360, Math.Clamp(lamp.ElevationDeg, 3, 88),
            Math.Clamp(lamp.Intensity, 0, 3), Math.Clamp(lamp.Kelvin, 2500, 9000));
        return clamped == s.Lamp ? s : s with { Lamp = clamped };
    }

    public static BenchState SetAmbient(BenchState s, double value) => s with { Ambient = Math.Clamp(value, 0, 1) };

    public static BenchState SetExaggeration(BenchState s, double value) => s with { Exaggeration = Math.Clamp(value, 0, 100) };

    public static BenchState SetSectionCut(BenchState s, double value) => s with { SectionCut = Math.Clamp(value, -60, 60) };

    public static BenchState ToggleTrace(BenchState s) =>
        s.Current is null ? s
        : s.Mode is not (ViewMode.Lit or ViewMode.Raking) ? Say(s, "The path tracer runs in Lit and Raking views.", Tone.Caution)
        : s with { Trace = !s.Trace };

    public static BenchState ResetCamera(BenchState s) => s with { CameraReset = s.CameraReset + 1 };

    // ---------- load ----------

    public static BenchState SetLoad(BenchState s, Func<LoadCase, LoadCase> change)
    {
        if (s.Current is not { } unit) return s;
        var c = change(unit.Load);
        c = c with
        {
            WorkingLoadKn = Math.Clamp(c.WorkingLoadKn, 0, 200), Legs = c.Legs is 1 or 2 or 4 ? c.Legs : 1,
            SlingAngleDeg = Math.Clamp(c.SlingAngleDeg, 0, 60), SideLoadDeg = Math.Clamp(c.SideLoadDeg, 0, 6),
        };
        return c == unit.Load ? s : Edit(s, u => u with { Load = c });
    }

    /// <summary>
    /// Shows the load check as it would be with the out-of-band screws re-torqued to nominal, or goes back to as found.
    /// Nothing is recorded: the unit's readings do not change.
    /// </summary>
    public static BenchState ToggleWhatIf(BenchState s)
    {
        if (s.Current is not { } unit) return s;
        if (s.WhatIf) return s with { WhatIf = false };
        if (unit.Stage != Stage.Load) return Say(s, "The re-torque what-if runs on the Load stage.", Tone.Caution);
        if (unit.Signed) return Say(s, "This record is signed. Reopen it to try a what-if.", Tone.Caution);
        if (unit.OffBand.Length == 0) return Say(s, "All four screws are in band. There is nothing to re-torque.");
        return s with { WhatIf = true };
    }

    // ---------- release ----------

    public static BenchState SetInspector(BenchState s, string name) =>
        s.Current is { Signed: false } unit && unit.Inspector != name ? Edit(s, u => u with { Inspector = name }) : s;

    public static ImmutableArray<GateItem> Gate(UnitInspection unit, PartUnit part, LoadReport? report)
    {
        var off = Enumerable.Range(0, 4).Where(i => !Rig.TorqueInBand(unit.Torque[i])).Select(i => Sl24.BoltNames[i]).ToArray();
        var open = unit.Findings.Count(f => f.Severity >= Severity.Major);
        var failing = report?.Checks.Where(c => c.Verdict != Verdict.Pass).Select(c => c.Name).ToArray() ?? [];
        return
        [
            new GateItem("Identity confirmed", unit.Identified ? part.Serial : "Serial not confirmed", unit.Identified),
            new GateItem("Torque readings in band",
                off.Length == 0 ? $"All four within {Rig.NominalTorque:0} ± {Rig.TorqueTolerance:0} N·m" : $"Out of band: screw {string.Join(", ", off)}", off.Length == 0),
            new GateItem("No major or critical finding", open == 0 ? $"{unit.Findings.Length} finding(s), none major" : $"{open} major or critical", open == 0),
            new GateItem("Load check at required factors",
                report is null ? "Not run" : failing.Length == 0 ? $"Safety factor {report.SafetyFactor:0.00} ({report.Governing})" : $"Below required: {string.Join(", ", failing)}",
                report is not null && failing.Length == 0),
        ];
    }

    public static bool Releasable(UnitInspection unit, PartUnit part, LoadReport? report) => Gate(unit, part, report).All(g => g.Ok);

    public static BenchState Sign(BenchState s, LoadReport? report, DateTimeOffset now, string recordId)
    {
        if (s.Current is not { } unit || s.CurrentUnit is not { } part) return s;
        if (unit.Signed) return Say(s, "This record is already signed.", Tone.Caution);
        if (unit.Stage != Stage.Release) return Say(s, "Sign on the Release stage.", Tone.Caution);
        if (string.IsNullOrWhiteSpace(unit.Inspector)) return Say(s, "Enter the inspector's name to sign.", Tone.Bad);
        var release = Releasable(unit, part, report);
        var next = s with
        {
            Units = s.Units.SetItem(s.Active, unit with
            {
                Status = release ? UnitStatus.Released : UnitStatus.Hold, RecordId = recordId, SignedAt = now, Inspector = unit.Inspector.Trim(),
            }),
            Tool = Tool.Orbit, History = [],
        };
        return Say(next, release ? $"{part.Serial} released" : $"{part.Serial} on hold", release ? Tone.Text : Tone.Caution);
    }

    public static BenchState Reopen(BenchState s)
    {
        if (s.Current is not { Signed: true } unit) return s;
        var next = s with { Units = s.Units.SetItem(s.Active, unit with { Status = UnitStatus.InProgress, RecordId = "", SignedAt = null, Stage = Stage.Inspect }), Mode = ModeFor(Stage.Inspect) };
        return Say(next, "Record reopened for rework. Sign again when done.");
    }

    /// <summary>Puts a stored, signed inspection back on the bench at launch.</summary>
    public static BenchState Restore(BenchState s, int unit, UnitInspection inspection) =>
        unit < 0 || unit >= s.Units.Length ? s : s with { Units = s.Units.SetItem(unit, inspection) };

    /// <summary>A deleted record returns its unit to work in progress.</summary>
    public static BenchState ForgetRecord(BenchState s, string recordId)
    {
        var index = -1;
        for (var i = 0; i < s.Units.Length; i++)
            if (s.Units[i].Signed && s.Units[i].RecordId == recordId) index = i;
        if (index < 0) return s;
        var unit = s.Units[index] with { Status = UnitStatus.InProgress, RecordId = "", SignedAt = null };
        return s with { Units = s.Units.SetItem(index, unit) };
    }

    public static BenchState Undo(BenchState s)
    {
        if (s.History.Count == 0) return Say(s, "Nothing to undo.");
        var previous = s.History[^1];
        return Say(previous with { History = s.History.RemoveAt(s.History.Count - 1), CameraReset = s.CameraReset, FocusRequest = s.FocusRequest }, "Undone");
    }
}
