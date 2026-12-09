using System.Text.Json;
using System.Text.Json.Serialization;
using ProofLab.Core.Mechanics;

namespace ProofLab.Core.Bench;

public sealed record FindingEntry(int Id, string Kind, string Severity, string Location, int Group, float X, float Y, float Z, string Note);

public sealed record CheckEntry(string Name, double Demand, double Capacity, string Unit, double Factor, string Verdict);

public sealed record GateEntry(string Text, string Detail, bool Ok);

/// <summary>A signed inspection as it is stored: plain values only, so the file reads without the app.</summary>
public sealed record InspectionRecord(
    string Id, string WorkOrder, string Serial, string Section, string Decision, string Inspector, DateTimeOffset SignedAt,
    double[] TorqueNm, double WorkingLoadKn, int Legs, double SlingAngleDeg, double SideLoadDeg, string Friction,
    double LegTensionKn, double SafetyFactor, string Governing,
    FindingEntry[] Findings, CheckEntry[] Checks, GateEntry[] Gate, string Image)
{
    public static InspectionRecord From(PartUnit part, UnitInspection unit, LoadReport report, string image)
    {
        static double Finite(double v) => double.IsFinite(v) ? Math.Round(v, 3) : 999;
        return new InspectionRecord(unit.RecordId, Catalog.Order.Id, part.Serial, part.Section,
            unit.Status == UnitStatus.Released ? "RELEASED" : "HOLD", unit.Inspector, unit.SignedAt ?? default,
            [.. unit.Torque], unit.Load.WorkingLoadKn, unit.Load.Legs, unit.Load.SlingAngleDeg, unit.Load.SideLoadDeg, unit.Load.Friction.ToString(),
            Finite(report.LegTensionKn), Finite(report.SafetyFactor), report.Governing,
            [.. unit.Findings.Select(f => new FindingEntry(f.Id, f.Kind.ToString(), f.Severity.ToString(), BenchView.GroupName(f.Group), (int)f.Group, f.Position.X, f.Position.Y, f.Position.Z, f.Note))],
            [.. report.Checks.Select(c => new CheckEntry(c.Name, Finite(c.Demand), Finite(c.Capacity), c.Unit, Finite(c.Factor), c.Verdict.ToString()))],
            [.. BenchRules.Gate(unit, part, report).Select(g => new GateEntry(g.Text, g.Detail, g.Ok))], image);
    }

    /// <summary>Rebuilds the bench's view of this signed unit, so a restart shows it as signed with its data.</summary>
    public UnitInspection ToUnit()
    {
        var findings = Findings.Select(f => new Finding(f.Id, Enum.TryParse<FindingKind>(f.Kind, out var k) ? k : FindingKind.Other,
            Enum.TryParse<Severity>(f.Severity, out var v) ? v : Severity.Note, new System.Numerics.Vector3(f.X, f.Y, f.Z), System.Numerics.Vector3.UnitZ,
            (Geometry.PartGroup)Math.Clamp(f.Group, 0, 9), f.Note)).ToImmutableArray();
        var load = new LoadCase(WorkingLoadKn, Legs, SlingAngleDeg, SideLoadDeg, Enum.TryParse<Friction>(Friction, out var fr) ? fr : Mechanics.Friction.Dry, [.. TorqueNm]);
        return new UnitInspection(Stage.Release, Serial, true, "", [.. TorqueNm], findings, findings.Length == 0 ? 1 : findings.Max(f => f.Id) + 1, -1, load,
            Inspector, Decision == "RELEASED" ? UnitStatus.Released : UnitStatus.Hold, Id, SignedAt);
    }

    public string ToJson() => JsonSerializer.Serialize(this, RecordJson.Default.InspectionRecord);

    public static InspectionRecord? FromJson(string json) => JsonSerializer.Deserialize(json, RecordJson.Default.InspectionRecord);
}

public sealed record DraftFinding(int Id, string Kind, string Severity, int Group, float X, float Y, float Z, float Nx, float Ny, float Nz, string Note);

/// <summary>
/// An inspection that is open on the bench, as it is kept between launches: everything the inspector entered and
/// nothing derived. A draft is never a record: it carries no decision, no signature and no load report.
/// </summary>
public sealed record InspectionDraft(
    string Serial, int Stage, string SerialEntry, bool Identified, double[] TorqueNm, DraftFinding[] Findings, int NextFindingId,
    double WorkingLoadKn, int Legs, double SlingAngleDeg, double SideLoadDeg, string Friction, string Inspector)
{
    public static InspectionDraft From(PartUnit part, UnitInspection unit) => new(
        part.Serial, (int)unit.Stage, unit.SerialEntry, unit.Identified, [.. unit.Torque],
        [.. unit.Findings.Select(f => new DraftFinding(f.Id, f.Kind.ToString(), f.Severity.ToString(), (int)f.Group,
            f.Position.X, f.Position.Y, f.Position.Z, f.Normal.X, f.Normal.Y, f.Normal.Z, f.Note))],
        unit.NextFindingId, unit.Load.WorkingLoadKn, unit.Load.Legs, unit.Load.SlingAngleDeg, unit.Load.SideLoadDeg, unit.Load.Friction.ToString(), unit.Inspector);

    /// <summary>The unit as it was left: in progress, on the stage it had reached (never past what its data unlocks).</summary>
    public UnitInspection ToUnit()
    {
        var torque = TorqueNm.Length == 4 ? TorqueNm.ToImmutableArray() : UnitInspection.Fresh.Torque;
        var findings = Findings.Select(f => new Finding(f.Id, Enum.TryParse<FindingKind>(f.Kind, out var k) ? k : FindingKind.Other,
            Enum.TryParse<Severity>(f.Severity, out var v) ? v : Severity.Note, new System.Numerics.Vector3(f.X, f.Y, f.Z),
            new System.Numerics.Vector3(f.Nx, f.Ny, f.Nz), (Geometry.PartGroup)Math.Clamp(f.Group, 0, 9), f.Note)).ToImmutableArray();
        var load = new LoadCase(WorkingLoadKn, Legs is 1 or 2 or 4 ? Legs : 1, SlingAngleDeg, SideLoadDeg,
            Enum.TryParse<Friction>(Friction, out var fr) ? fr : Mechanics.Friction.Dry, LoadCase.Default.TorqueNm);
        var unit = UnitInspection.Fresh with
        {
            SerialEntry = SerialEntry, Identified = Identified, Torque = torque, Findings = findings,
            NextFindingId = Math.Max(NextFindingId, findings.Length == 0 ? 1 : findings.Max(f => f.Id) + 1),
            Load = load, Inspector = Inspector, Status = UnitStatus.InProgress,
        };
        var stage = (Stage)Math.Clamp(Stage, 1, (int)BenchRules.MaxStage(unit));
        return unit with { Stage = stage };
    }

    public string ToJson() => JsonSerializer.Serialize(this, RecordJson.Default.InspectionDraft);

    public static InspectionDraft? FromJson(string json) => JsonSerializer.Deserialize(json, RecordJson.Default.InspectionDraft);
}

[JsonSourceGenerationOptions(WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(InspectionRecord))]
[JsonSerializable(typeof(LabSettings))]
[JsonSerializable(typeof(InspectionDraft))]
public sealed partial class RecordJson : JsonSerializerContext;
