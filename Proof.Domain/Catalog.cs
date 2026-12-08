namespace Proof.Domain;

/// <summary>One inspection point on the SL24 kinetic anchor.</summary>
/// <param name="X">Hotspot position on the reference photo, percent of width.</param>
/// <param name="Y">Hotspot position on the reference photo, percent of height.</param>
public sealed record PointSpec(
    string Code, string Title, string Short, double X, double Y,
    double Nominal, double Tolerance, string Unit, string Tool, double Last, string Procedure)
{
    public double Low => Nominal - Tolerance;
    public double High => Nominal + Tolerance;
    public bool InTolerance(double reading) => Math.Abs(reading - Nominal) <= Tolerance + 1e-9;
}

/// <summary>A physical part on the work order, with the readings the simulated tools return for it.</summary>
public sealed record PartSpec(string Serial, string Location, IReadOnlyList<double> Measured);

public sealed record QueueItem(int Part, string Name, string Serial, string Site, string Due, string? Icon = null)
{
    public bool IsScheduled => Part < 0;
}

public sealed record ToolSpec(string Id, string Name, string Use, DateOnly Calibrated, DateOnly Due, int SpanDays)
{
    public const int DueSoonDays = 21;
    public int DaysLeft(DateOnly today) => Due.DayNumber - today.DayNumber;
    public bool IsDueSoon(DateOnly today) => DaysLeft(today) < DueSoonDays;
}

/// <summary>Work order WO-4471 as drawn in the prototype.</summary>
public static class Catalog
{
    public const string WorkOrder = "WO-4471";
    public const int IdMarkPoint = 5;
    public const double YieldMPa = 725;
    public const double ProofLoadKn = 80;
    public const double MinSafetyFactor = 1.50;
    public static readonly string[] Steps = ["Identify", "Inspect", "Load check", "Release"];

    public static readonly IReadOnlyList<PointSpec> Points =
    [
        new("BOLT_TORQ_A", "Bolt A torque", "Bolt A", 57.0, 27.2, 12.0, 0.8, "N·m", "TD-12", 12.10, "Seat the torque driver on cap screw A and read breakaway torque without advancing the head. The witness mark must stay aligned with the housing."),
        new("BOLT_TORQ_B", "Bolt B torque", "Bolt B", 25.5, 36.5, 12.0, 0.8, "N·m", "TD-12", 12.00, "Seat the torque driver on cap screw B and read breakaway torque without advancing the head. The witness mark must stay aligned with the housing."),
        new("BOLT_TORQ_C", "Bolt C torque", "Bolt C", 75.6, 44.6, 12.0, 0.8, "N·m", "TD-12", 11.60, "Seat the torque driver on cap screw C and read breakaway torque without advancing the head. The witness mark must stay aligned with the housing."),
        new("BOLT_TORQ_D", "Bolt D torque", "Bolt D", 42.4, 55.4, 12.0, 0.8, "N·m", "TD-12", 12.20, "Seat the torque driver on cap screw D and read breakaway torque without advancing the head. The witness mark must stay aligned with the housing."),
        new("LOCKWIRE", "Lockwire slack", "Lockwire", 71.8, 32.2, 3.0, 1.0, "mm", "FG-04", 3.10, "Trace the safety wire through all four heads. Twists must pull each screw in the tightening direction. Deflect mid-span and read the slack."),
        new("ID_MARK", "ID mark grade", "ID mark", 61.9, 45.9, 4.0, 0.5, "grade", "BV-2", 3.80, "Scan the engraved barcode square to the face. The serial must match the work order and the print grade must hold at 3.5 or higher."),
        new("JAM_NUT_GAP", "Jam nut seat", "Jam nut", 76.9, 69.8, 0.0, 0.05, "mm", "FG-04", 0.02, "Feeler-gauge the gap between the jam nut and the eye shoulder. A full seat reads under 0.05 mm, with the paint stripe across nut and thread unbroken."),
        new("FERRULE_DIA", "Ferrule crimp", "Ferrule", 27.8, 19.6, 18.40, 0.10, "mm", "MC-25", 18.41, "Mic the swaged ferrule at three stations along its length and record the largest reading. Check the cable entry for broken strands or birdcaging."),
    ];

    /// <summary>Codes for the point strip, where a cell has about 36 px for text: Bolt A to D, lockwire, ID mark, jam nut, ferrule.</summary>
    public static readonly IReadOnlyList<string> PointCodes = ["A", "B", "C", "D", "LW", "ID", "JN", "FR"];

    public static readonly IReadOnlyList<PartSpec> Parts =
    [
        new("C4-00917", "Section C-4", [12.4, 11.9, 10.9, 12.3, 3.2, 3.6, 0.03, 18.42]),
        new("C5-00918", "Section C-5", [12.1, 12.2, 11.8, 12.0, 4.3, 3.9, 0.02, 18.38]),
    ];

    public static readonly IReadOnlyList<QueueItem> Queue =
    [
        new(0, "SL24 kinetic anchor", "C4-00917", "Hall B truss · Section C-4", "Today"),
        new(1, "SL24 kinetic anchor", "C5-00918", "Hall B truss · Section C-5", "Today"),
        new(-1, "Bow shackle 8.5 t", "SH-2210", "Crane 3 · hook block", "Dec 11"),
        new(-1, "Wire rope sling 16 mm", "WR-0441", "Offshore kit B · basket", "Dec 14"),
    ];

    public static readonly IReadOnlyList<ToolSpec> Tools =
    [
        new("TD-12", "Digital torque driver", "Points 01–04", new(2026, 7, 18), new(2027, 1, 18), 184),
        new("FG-04", "Feeler gauge set", "Points 05, 07", new(2026, 9, 2), new(2027, 3, 2), 181),
        new("BV-2", "Barcode verifier", "Point 06", new(2026, 10, 11), new(2027, 4, 11), 182),
        new("MC-25", "Outside micrometer 0–25 mm", "Point 08", new(2026, 6, 18), new(2026, 12, 18), 183),
    ];

    /// <summary>The reading a reworked point returns: just above nominal, inside the band.</summary>
    public static double ReworkedReading(int point) =>
        Math.Round(Points[point].Nominal + Points[point].Tolerance * 0.12, 2);
}
