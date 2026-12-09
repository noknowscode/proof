using System.Collections.Immutable;
using System.Diagnostics;
using System.Numerics;
using ProofLab.Core.Geometry;

namespace ProofLab.Core.Mechanics;

public enum Friction { Dry, Oiled }

public enum Verdict { Pass, Caution, Fail }

/// <summary>The load case the inspector sets on the Load stage. Torques are the four cap-screw readings in N·m.</summary>
public sealed record LoadCase(double WorkingLoadKn, int Legs, double SlingAngleDeg, double SideLoadDeg, Friction Friction, ImmutableArray<double> TorqueNm)
{
    public static LoadCase Default { get; } = new(80, 1, 0, 0, Friction.Dry, [Rig.NominalTorque, Rig.NominalTorque, Rig.NominalTorque, Rig.NominalTorque]);

    /// <summary>Tension in one sling leg: the load shared by the legs, raised by the sling angle from vertical.</summary>
    public double LegTensionKn => WorkingLoadKn / (Math.Max(1, Legs) * Math.Cos(SlingAngleDeg * Math.PI / 180));
}

/// <summary>
/// One line of the check sheet. <see cref="Factor"/> is capacity over demand; the check passes while it is at
/// least <see cref="Required"/>. <see cref="Utilisation"/> is demand × required / capacity, so 1.0 is the limit.
/// </summary>
public sealed record Check(string Id, string Name, double Demand, double Capacity, string Unit, double Required, string Detail)
{
    public double Factor => Demand <= 1e-9 ? double.PositiveInfinity : Capacity / Demand;
    public double Utilisation => Capacity <= 0 ? 0 : Demand * Required / Capacity;
    public Verdict Verdict => Utilisation <= 1 ? Verdict.Pass : Factor >= 1 ? Verdict.Caution : Verdict.Fail;
}

public sealed record LoadReport(
    LoadCase Case, double LegTensionKn, ImmutableArray<Check> Checks, double SafetyFactor, string Governing,
    float[] Utilisation, Vector3[] Displacement, double PeakMPa, Vector3 PeakPoint, string PeakName,
    double SolveMicroseconds, int DegreesOfFreedom)
{
    public Verdict Verdict => Checks.Max(c => c.Verdict);
    public bool MeetsRequired => Checks.All(c => c.Verdict == Verdict.Pass);
}

/// <summary>Ratings and material limits of the SL24 used by the checks (N, mm, MPa, kN).</summary>
public static class Rig
{
    public const double WllKn = 80, CableMblKn = 1400, CableDesignFactor = 5, CableMetalArea = 964;
    public const double YieldAlloy = 690, YieldFerrule = 355, BoltProof = 970, BoltStressArea = 84.3, BoltLoadFactor = 0.25;
    public const double ThreadStressArea = 561, ThreadKt = 2.8, FilletKt = 1.5, NeckKt = 1.6;
    public const double NominalTorque = 120, TorqueTolerance = 8, RequiredSafetyFactor = 1.5, RequiredSeparation = 1.2;
    public const double SideLoadArm = 160;

    public static double NutFactor(Friction friction) => friction == Friction.Oiled ? 0.15 : 0.20;

    /// <summary>Cap-screw preload from tightening torque: F = T / (K·d), in N.</summary>
    public static double Preload(double torqueNm, Friction friction) =>
        double.IsNaN(torqueNm) ? 0 : Math.Max(0, torqueNm) * 1000 / (NutFactor(friction) * Sl24.BoltDiameter);

    public static bool TorqueInBand(double torqueNm) => !double.IsNaN(torqueNm) && Math.Abs(torqueNm - NominalTorque) <= TorqueTolerance;
}

/// <summary>
/// The SL24 load path as a frame: ferrule → housing → rod shank → eye ring → crown (held by the shackle). The leg
/// tension enters at the ferrule mouth, tilted out of the eye's plane by the side-load angle. Bolted-joint
/// separation, bolt stress, thread root and the wire rope are closed-form checks beside the frame.
/// This is an engineering model for demonstration, with stress-concentration factors; it is not a continuum FEA.
/// </summary>
public sealed class AnchorAnalysis
{
    private const int RingNodes = 32, RingStart = 5, Mouth = 0, Hub = RingStart, Crown = RingStart + RingNodes / 2;

    private readonly FrameSolver _frame;
    private readonly PartMesh _mesh;
    private readonly VertexLink[] _links;

    /// <summary>How one mesh vertex reads the frame: an element with a position on it, or a node it follows rigidly.</summary>
    private readonly record struct VertexLink(int Element, float T, float Y, float Z, int Follow, float Kt, float Yield, int Bolt);

    private static readonly Lazy<AnchorAnalysis> Cached = new(() => new AnchorAnalysis(AnchorMesh.Shared));
    public static AnchorAnalysis Shared => Cached.Value;

    public AnchorAnalysis(PartMesh mesh)
    {
        _mesh = mesh;
        var nodes = new List<Vector3>
        {
            new(0, Sl24.FerruleStart, 0), new(0, (Sl24.FerruleStart + Sl24.FerruleEnd) / 2, 0), new(0, Sl24.FerruleEnd, 0),
            Vector3.Zero, new(0, Sl24.HousingHalf, 0),
        };
        nodes.AddRange(Sl24.EyePath(RingNodes));
        var ferrule = Section.Round(Sl24.FerruleRadius * 2);
        var housing = Section.Rectangle(Sl24.HousingHalf * 2, Sl24.HousingTop - Sl24.HousingBottom);
        var elements = new List<FrameElement>
        {
            new(0, 1, ferrule), new(1, 2, ferrule), new(2, 3, housing), new(3, 4, housing),
            new(4, Hub, Section.Round(Sl24.RodRadius * 2)),
        };
        var eye = Section.Round(Sl24.EyeTube * 2);
        for (var i = 0; i < RingNodes; i++) elements.Add(new FrameElement(RingStart + i, RingStart + (i + 1) % RingNodes, eye));
        _frame = new FrameSolver(nodes, elements, [Crown]);
        _links = [.. mesh.Vertices.Select(Link)];
    }

    public int DegreesOfFreedom => _frame.DegreesOfFreedom;

    public LoadReport Run(LoadCase load)
    {
        var clock = Stopwatch.GetTimestamp();
        var tension = load.LegTensionKn * 1000;
        var phi = load.SideLoadDeg * Math.PI / 180;
        var force = new Vector3(0, (float)(-tension * Math.Cos(phi)), (float)(tension * Math.Sin(phi)));
        var result = _frame.Solve([(Mouth, force, Vector3.Zero)]);

        // Bolted joint: the side load pries the cable-side screws (A, B) apart; the eye-side pair is relieved.
        var side = tension * Math.Sin(phi);
        var moment = side * Rig.SideLoadArm;
        Span<double> external = [moment / (2 * Sl24.BoltPitch) + side / 4, 0, 0, 0];
        external[1] = external[0];
        external[2] = external[3] = Math.Max(0, side / 4 - moment / (2 * Sl24.BoltPitch));
        Span<double> boltStress = stackalloc double[4];
        double separation = double.PositiveInfinity, worstExternal = 0, worstPreload = 0;
        var worstBolt = 0;
        for (var i = 0; i < 4; i++)
        {
            var preload = Rig.Preload(load.TorqueNm[i], load.Friction);
            var separated = external[i] >= preload / (1 - Rig.BoltLoadFactor);
            boltStress[i] = (separated ? external[i] : preload + Rig.BoltLoadFactor * external[i]) / Rig.BoltStressArea;
            if (external[i] > 1e-6 && preload / external[i] < separation)
                (separation, worstExternal, worstPreload, worstBolt) = (preload / external[i], external[i], preload, i);
        }

        // Per-vertex utilisation and displacement.
        var count = _mesh.Vertices.Length;
        var utilisation = new float[count];
        var displacement = new Vector3[count];
        Span<double> groupPeak = stackalloc double[Enum.GetValues<PartGroup>().Length];
        var cable = load.LegTensionKn * Rig.CableDesignFactor / Rig.CableMblKn;
        var (peak, peakStress, peakVertex) = (0.0, 0.0, 0);
        for (var v = 0; v < count; v++)
        {
            ref readonly var link = ref _links[v];
            var vertex = _mesh.Vertices[v];
            var group = (int)vertex.Group;
            double stress;
            if (link.Element >= 0)
            {
                var el = _frame.Elements[link.Element];
                stress = result.Forces[link.Element].StressAt(el.Section, link.T, link.Y, link.Z).VonMises * link.Kt;
                var u = Vector3.Lerp(result.Translation(el.I), result.Translation(el.J), link.T);
                var r = Vector3.Lerp(result.Rotation(el.I), result.Rotation(el.J), link.T);
                var axis = Vector3.Lerp(_frame.Nodes[el.I], _frame.Nodes[el.J], link.T);
                displacement[v] = u + Vector3.Cross(r, vertex.Position - axis);
            }
            else
            {
                stress = link.Bolt >= 0 ? boltStress[link.Bolt] : 0;
                displacement[v] = result.Translation(link.Follow) + Vector3.Cross(result.Rotation(link.Follow), vertex.Position - _frame.Nodes[link.Follow]);
            }
            var u01 = group == (int)PartGroup.Cable ? cable : stress * Rig.RequiredSafetyFactor / link.Yield;
            if (link.Bolt >= 0) u01 = stress / Rig.BoltProof;
            utilisation[v] = (float)u01;
            if (stress > groupPeak[group]) groupPeak[group] = stress;
            if (u01 > peak) (peak, peakStress, peakVertex) = (u01, stress, v);
        }

        var thread = tension / Rig.ThreadStressArea * Rig.ThreadKt;
        var maxBolt = Math.Max(Math.Max(boltStress[0], boltStress[1]), Math.Max(boltStress[2], boltStress[3]));
        var checks = ImmutableArray.Create(
            new Check("leg", "Sling leg tension", load.LegTensionKn, Rig.WllKn, "kN", 1,
                $"T = W / (n·cos θ) = {load.WorkingLoadKn:0.#} / ({load.Legs}·cos {load.SlingAngleDeg:0.#}°)"),
            new Check("rope", "Wire rope", load.LegTensionKn, Rig.CableMblKn / Rig.CableDesignFactor, "kN", 1,
                $"Minimum breaking load {Rig.CableMblKn:0} kN over a design factor of {Rig.CableDesignFactor:0}"),
            new Check("ferrule", "Ferrule neck", groupPeak[(int)PartGroup.Ferrule], Rig.YieldFerrule, "MPa", Rig.RequiredSafetyFactor,
                $"Frame stress × K_t {Rig.NeckKt:0.0} at the swage neck"),
            new Check("joint", "Housing joint separation", worstExternal / 1000, worstPreload / 1000, "kN", Rig.RequiredSeparation,
                worstExternal <= 1e-6 ? "No prying load without side load" : $"Screw {Sl24.BoltNames[worstBolt]}: preload against prying load"),
            new Check("bolt", "Cap screw stress", maxBolt, Rig.BoltProof, "MPa", 1,
                $"Preload F = T / (K·d), K = {Rig.NutFactor(load.Friction):0.00} ({load.Friction.ToString().ToLowerInvariant()})"),
            new Check("shank", "Rod shank fillet", groupPeak[(int)PartGroup.Boss], Rig.YieldAlloy, "MPa", Rig.RequiredSafetyFactor,
                $"Axial + bending × K_t {Rig.FilletKt:0.0}"),
            new Check("thread", "Thread root", thread, Rig.YieldAlloy, "MPa", Rig.RequiredSafetyFactor,
                $"T / A_t × K_t {Rig.ThreadKt:0.0}, A_t = {Rig.ThreadStressArea:0} mm²"),
            new Check("eye", "Forged eye", groupPeak[(int)PartGroup.Eye], Rig.YieldAlloy, "MPa", Rig.RequiredSafetyFactor,
                "Ring bending at the crown and hub"));

        var yieldChecks = checks.Where(c => c.Unit == "MPa" && c.Id != "bolt").ToArray();
        var governing = yieldChecks.MinBy(c => c.Factor)!;
        var peakName = thread * Rig.RequiredSafetyFactor / Rig.YieldAlloy > peak ? "Thread root" : PeakLabel((PartGroup)(int)_mesh.Vertices[peakVertex].Group);
        var micro = Stopwatch.GetElapsedTime(clock).TotalMicroseconds;
        return new LoadReport(load, load.LegTensionKn, checks, governing.Factor, governing.Name, utilisation, displacement,
            Math.Max(peakStress, peakName == "Thread root" ? thread : 0), _mesh.Vertices[peakVertex].Position, peakName, micro, _frame.DegreesOfFreedom);
    }

    private static string PeakLabel(PartGroup group) => group switch
    {
        PartGroup.Eye => "Forged eye", PartGroup.Boss => "Rod shank fillet", PartGroup.Ferrule => "Ferrule neck",
        PartGroup.Bolt => "Cap screw", PartGroup.Cable => "Wire rope", _ => group.ToString(),
    };

    private VertexLink Link(MeshVertex vertex)
    {
        var p = vertex.Position;
        var group = (PartGroup)(int)vertex.Group;
        switch (group)
        {
            case PartGroup.Cable:
                return new VertexLink(-1, 0, 0, 0, Mouth, 1, (float)Rig.YieldAlloy, -1);
            case PartGroup.Ferrule:
                // The swage neck sits where the ferrule meets the housing.
                return OnElement(p, 0, 2, 1 + (float)(Rig.NeckKt - 1) * Bump(p.Y - Sl24.FerruleEnd, 14), (float)Rig.YieldFerrule);
            case PartGroup.Housing or PartGroup.Cover or PartGroup.Wire:
                return OnElement(p, 2, 4, 1, (float)Rig.YieldAlloy);
            case PartGroup.Bolt:
                var nearest = 0;
                for (var i = 1; i < 4; i++)
                    if (Vector2.DistanceSquared(new Vector2(p.X, p.Y), Sl24.Bolts[i]) < Vector2.DistanceSquared(new Vector2(p.X, p.Y), Sl24.Bolts[nearest])) nearest = i;
                return new VertexLink(-1, 0, 0, 0, 3, 1, (float)Rig.BoltProof, nearest);
            case PartGroup.Boss:
                return OnElement(p, 4, 5, 1 + (float)(Rig.FilletKt - 1) * Bump(p.Y - 61, 8), (float)Rig.YieldAlloy);
            case PartGroup.Eye:
                return OnElement(p, 5, 5 + RingNodes, 1, (float)Rig.YieldAlloy);
            default: // nut, washer and the threaded tail carry no frame load; they ride on the hub
                return new VertexLink(-1, 0, 0, 0, Hub, 1, (float)Rig.YieldAlloy, -1);
        }
    }

    private static float Bump(float distance, float width) => MathF.Exp(-distance * distance / (2 * width * width));

    /// <summary>Projects a vertex onto the nearest element in [first, last) and expresses it in that element's local axes.</summary>
    private VertexLink OnElement(Vector3 p, int first, int last, float kt, float yield)
    {
        var best = (Distance: float.MaxValue, Element: first, T: 0f);
        for (var e = first; e < last; e++)
        {
            var el = _frame.Elements[e];
            var (a, b) = (_frame.Nodes[el.I], _frame.Nodes[el.J]);
            var t = Math.Clamp(Vector3.Dot(p - a, b - a) / Vector3.DistanceSquared(a, b), 0, 1);
            var d = Vector3.DistanceSquared(p, Vector3.Lerp(a, b, t));
            if (d < best.Distance) best = (d, e, t);
        }
        var element = _frame.Elements[best.Element];
        var axes = _frame.Axes(best.Element);
        var offset = p - Vector3.Lerp(_frame.Nodes[element.I], _frame.Nodes[element.J], best.T);
        // Keep the fibre inside the section the frame assumes, so a chamfer or hub cannot read past the extreme fibre.
        float y = Vector3.Dot(offset, axes[1]), z = Vector3.Dot(offset, axes[2]);
        float cy = (float)element.Section.Cy, cz = (float)element.Section.Cz;
        if (cy == cz)
        {
            var radius = MathF.Sqrt(y * y + z * z);
            if (radius > cy) (y, z) = (y * cy / radius, z * cy / radius);
        }
        else
        {
            (y, z) = (Math.Clamp(y, -cy, cy), Math.Clamp(z, -cz, cz));
        }
        return new VertexLink(best.Element, best.T, y, z, -1, kt, yield, -1);
    }
}
