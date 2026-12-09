using System.Collections.Immutable;
using System.Numerics;
using ProofLab.Core.Geometry;
using ProofLab.Core.Mechanics;

namespace ProofLab.Core.Bench;

public enum Stage { Identify = 1, Inspect = 2, Load = 3, Release = 4 }

public enum ViewMode { Lit, Raking, Stress, Section, Wire }

public enum Tool { Orbit, Lamp, Mark, Lens }

public enum FindingKind { Pitting, Crack, Wear, Deformation, Other }

public enum Severity { Note, Minor, Major, Critical }

public enum UnitStatus { NotStarted, InProgress, Released, Hold }

/// <summary>Semantic colour roles. The names match the brushes on the shell's InkPalette.</summary>
public enum Tone { Text, Muted, Dim, Accent, Caution, Bad }

public enum DefectKind { Pitting, Crack, Wear }

/// <summary>Surface condition on a unit, as scanned: where it is, how wide, which way a crack runs, how deep (0–1).</summary>
public sealed record Defect(DefectKind Kind, Vector3 Position, float Radius, Vector3 Direction, float Depth);

/// <summary>One physical part on the work order, with the sample condition data that ships with the app.</summary>
public sealed record PartUnit(string Serial, string Section, string Description, ImmutableArray<Defect> Defects, ImmutableArray<double> TravellerTorque);

public sealed record WorkOrder(string Id, string Title, string Standard, DateOnly Due, ImmutableArray<PartUnit> Units);

/// <summary>Sample work order: two SL24 anchors with different surface condition. Stands in for a scan data set.</summary>
public static class Catalog
{
    public static WorkOrder Order { get; } = new("WO-4471", "Hall B rigging, 12-month check", "ASME B30.26", new DateOnly(2026, 12, 9),
    [
        new PartUnit("C4-00917", "Section C-4", "SL24 kinetic anchor",
        [
            new Defect(DefectKind.Pitting, new Vector3(4, -112, 25.5f), 18, Vector3.UnitY, 0.9f),
            new Defect(DefectKind.Crack, new Vector3(32.1f, 335.9f, 17.5f), 15, new Vector3(0.574f, 0.819f, 0), 1.0f),
            new Defect(DefectKind.Wear, new Vector3(0, 190, 15), 14, Vector3.UnitY, 0.8f),
        ], [121.5, 119.0, 96.0, 122.0]),
        new PartUnit("C5-00918", "Section C-5", "SL24 kinetic anchor",
        [
            new Defect(DefectKind.Pitting, new Vector3(55, 12, 6), 16, Vector3.UnitZ, 0.7f),
            new Defect(DefectKind.Wear, new Vector3(2, -300, 22.5f), 20, Vector3.UnitY, 0.9f),
        ], [120.5, 118.0, 123.5, 121.0]),
    ]);
}

/// <summary>The inspection lamp: where it sits on the hemisphere over the part, how bright and how warm.</summary>
public sealed record Lamp(double AzimuthDeg, double ElevationDeg, double Intensity, double Kelvin)
{
    public static Lamp Default { get; } = new(205, 16, 1.0, 5200);

    /// <summary>Unit vector from the part toward the lamp (Z up).</summary>
    public Vector3 Direction
    {
        get
        {
            double az = AzimuthDeg * Math.PI / 180, el = ElevationDeg * Math.PI / 180;
            return new Vector3((float)(Math.Cos(el) * Math.Cos(az)), (float)(Math.Cos(el) * Math.Sin(az)), (float)Math.Sin(el));
        }
    }
}

public sealed record Finding(int Id, FindingKind Kind, Severity Severity, Vector3 Position, Vector3 Normal, PartGroup Group, string Note);

/// <summary>Everything recorded about one unit while it is on the bench.</summary>
public sealed record UnitInspection(
    Stage Stage, string SerialEntry, bool Identified, string IdentityError, ImmutableArray<double> Torque,
    ImmutableArray<Finding> Findings, int NextFindingId, int SelectedFinding, LoadCase Load, string Inspector,
    UnitStatus Status, string RecordId, DateTimeOffset? SignedAt)
{
    public static UnitInspection Fresh { get; } = new(Stage.Identify, "", false, "", [double.NaN, double.NaN, double.NaN, double.NaN],
        [], 1, -1, LoadCase.Default, "", UnitStatus.NotStarted, "", null);

    public bool Signed => Status is UnitStatus.Released or UnitStatus.Hold;
    public bool TorquesEntered => Torque.All(t => !double.IsNaN(t));
    public Finding? Selected => Findings.FirstOrDefault(f => f.Id == SelectedFinding);

    /// <summary>The load case with this unit's torque readings (nominal where a reading is missing).</summary>
    public LoadCase Case => Load with { TorqueNm = [.. Torque.Select(t => double.IsNaN(t) ? Rig.NominalTorque : t)] };

    /// <summary>The screws whose reading is outside the torque band (unmeasured ones are not counted).</summary>
    public ImmutableArray<int> OffBand => [.. Enumerable.Range(0, Torque.Length).Where(i => !double.IsNaN(Torque[i]) && !Rig.TorqueInBand(Torque[i]))];

    /// <summary>The what-if case: the same lift with every out-of-band screw re-torqued to nominal.</summary>
    public LoadCase ReTorquedCase => Load with { TorqueNm = [.. Torque.Select(t => Rig.TorqueInBand(t) ? t : Rig.NominalTorque)] };
}

public sealed record Toast(long Id, string Text, Tone Tone, bool CanUndo);

/// <summary>The whole bench. Immutable; <see cref="BenchRules"/> holds every transition.</summary>
public sealed record BenchState(
    int Active, ImmutableArray<UnitInspection> Units, ViewMode Mode, Tool Tool, Lamp Lamp, double Ambient,
    double Exaggeration, double SectionCut, bool Trace, ImmutableList<BenchState> History, Toast? Toast, int CameraReset, int FocusRequest, bool WhatIf = false)
{
    /// <summary>
    /// True while the Load stage shows the re-torque what-if. It is a way of looking at the numbers: the gate, the
    /// signature and the record always use the as-found readings.
    /// </summary>
    public bool ShowsWhatIf => WhatIf && Current is { Stage: Stage.Load, Signed: false, OffBand.Length: > 0 };

    public UnitInspection? Current => Active >= 0 && Active < Units.Length ? Units[Active] : null;
    public PartUnit? CurrentUnit => Active >= 0 && Active < Catalog.Order.Units.Length ? Catalog.Order.Units[Active] : null;
}
