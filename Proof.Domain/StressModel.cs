using System.Collections.Immutable;

namespace Proof.Domain;

/// <summary>Part groups of the wireframe edges; index into <see cref="StressModel.BaseStress"/>.</summary>
public enum PartGroup { Cable, Ferrule, Housing, Bolt, Wire, Rod, Nut, Eye, Mark }

/// <summary>
/// The SL24 wireframe as line segments in model space (mm), ported from the prototype's piBuildGeo.
/// Each edge is 7 floats: x0, y0, z0, x1, y1, z1, group.
/// </summary>
public sealed class AnchorGeometry
{
    public const float Nut0 = 92, Nut1 = 128, EyeR = 56, EyeTop = 128, EyeBottom = 290, EyeTube = 13;
    public static readonly (float X, float Y)[] Bolts = [(40, -40), (-40, -40), (40, 40), (-40, 40)];

    public float[] Edges { get; }
    public int Count => Edges.Length / 7;

    private AnchorGeometry(float[] edges) => Edges = edges;

    private static readonly Lazy<AnchorGeometry> _shared = new(Build);
    public static AnchorGeometry Shared => _shared.Value;

    public static AnchorGeometry Build()
    {
        var s = new List<float>(3158 * 7);
        const double Tau = Math.PI * 2;
        void Seg(double[] a, double[] b, PartGroup p) { s.Add((float)a[0]); s.Add((float)a[1]); s.Add((float)a[2]); s.Add((float)b[0]); s.Add((float)b[1]); s.Add((float)b[2]); s.Add((int)p); }
        void Line(List<double[]> pts, PartGroup p, bool closed)
        {
            for (var i = 0; i < pts.Count - 1; i++) Seg(pts[i], pts[i + 1], p);
            if (closed) Seg(pts[^1], pts[0], p);
        }
        List<double[]> RingY(double y, double r, int n, double off = 0)
        {
            var o = new List<double[]>(n);
            for (var i = 0; i < n; i++) { var a = ((double)i / n + off) * Tau; o.Add([r * Math.Cos(a), y, r * Math.Sin(a)]); }
            return o;
        }
        List<double[]> RingZ(double z, double r, int n, double cx, double cy, double off = 0)
        {
            var o = new List<double[]>(n);
            for (var i = 0; i < n; i++) { var a = ((double)i / n + off) * Tau; o.Add([cx + r * Math.Cos(a), cy + r * Math.Sin(a), z]); }
            return o;
        }
        void CylY(double y0, double y1, double r, int n, PartGroup p, double[] rings, int every)
        {
            foreach (var y in rings) Line(RingY(y, r, n), p, true);
            for (var i = 0; i < n; i += every)
            {
                var a = (double)i / n * Tau;
                Seg([r * Math.Cos(a), y0, r * Math.Sin(a)], [r * Math.Cos(a), y1, r * Math.Sin(a)], p);
            }
        }
        void Helix(double r, double y0, double y1, double turns, int steps, double phase, PartGroup p)
        {
            var pts = new List<double[]>(steps + 1);
            for (var j = 0; j <= steps; j++)
            {
                var t = (double)j / steps; var a = phase + t * turns * Tau;
                pts.Add([r * Math.Cos(a), y0 + (y1 - y0) * t, r * Math.Sin(a)]);
            }
            Line(pts, p, false);
        }
        List<double[]> RoundRect(double z, double h, double r)
        {
            var o = new List<double[]>();
            double[][] cs = [[h - r, h - r, 0], [-(h - r), h - r, 0.5], [-(h - r), -(h - r), 1], [h - r, -(h - r), 1.5]];
            foreach (var c in cs)
                for (var i = 0; i <= 5; i++) { var a = (c[2] + i / 5.0 * 0.5) * Math.PI; o.Add([c[0] + r * Math.Cos(a), c[1] + r * Math.Sin(a), z]); }
            return o;
        }

        // cable: nine helical strands
        for (var k = 0; k < 9; k++) Helix(23, -460, -160, 2.2, 72, k / 9.0 * Tau, PartGroup.Cable);
        Line(RingY(-160, 26, 24), PartGroup.Cable, true);

        // swaged ferrule
        CylY(-160, -55, 26, 24, PartGroup.Ferrule, [-160, -150, -66, -55], 3);

        // housing: stacked plates
        foreach (var z in new double[] { -30, -12, 6, 28 }) Line(RoundRect(z, 55, 14), PartGroup.Housing, true);
        Line(RoundRect(31, 50, 10), PartGroup.Housing, true);
        foreach (var sg in new[] { (1, 1), (-1, 1), (-1, -1), (1, -1) })
        {
            var c = 41 + 14 * 0.7071; var ci = 40 + 10 * 0.7071;
            Seg([sg.Item1 * c, sg.Item2 * c, -30], [sg.Item1 * c, sg.Item2 * c, 28], PartGroup.Housing);
            Seg([sg.Item1 * c, sg.Item2 * c, 28], [sg.Item1 * ci, sg.Item2 * ci, 31], PartGroup.Housing);
        }

        // engraved barcode
        double[] bars = [0, 1.5, 4, 5, 7.5, 9, 10, 13, 14.5, 17, 18, 20.5, 23, 24, 26.5, 28, 30, 31, 34, 36];
        foreach (var b in bars) Seg([-8 + b * 1.25, 20, 31.2], [-8 + b * 1.25, 34, 31.2], PartGroup.Mark);

        // cap screws
        foreach (var (bx, by) in Bolts)
        {
            Line(RingZ(31, 10, 16, bx, by), PartGroup.Bolt, true);
            Line(RingZ(36, 10, 16, bx, by), PartGroup.Bolt, true);
            Line(RingZ(37.5, 8.5, 16, bx, by), PartGroup.Bolt, true);
            for (var i = 0; i < 16; i += 4)
            {
                var a = i / 16.0 * Tau;
                Seg([bx + 10 * Math.Cos(a), by + 10 * Math.Sin(a), 31], [bx + 10 * Math.Cos(a), by + 10 * Math.Sin(a), 36], PartGroup.Bolt);
            }
            Line(RingZ(37.6, 4.5, 6, bx, by, 1 / 12.0), PartGroup.Bolt, true);
        }

        // safety wire, twisted
        double[][] way = [[40, -50], [58, -5], [50, 40], [10, 58], [-40, 50], [-58, 5], [-50, -40], [-10, -58], [40, -50]];
        var wpts = new List<double[]>();
        for (var w = 0; w < way.Length - 1; w++)
            for (var st = 0; st < 14; st++)
            {
                var t = st / 14.0; var a0 = way[w]; var a1 = way[w + 1];
                var nx = -(a1[1] - a0[1]); var ny = a1[0] - a0[0]; var nl = Math.Sqrt(nx * nx + ny * ny); if (nl == 0) nl = 1;
                var tw = Math.Sin(t * Math.PI * 6) * 1.2;
                wpts.Add([a0[0] + (a1[0] - a0[0]) * t + nx / nl * tw, a0[1] + (a1[1] - a0[1]) * t + ny / nl * tw, 38.5]);
            }
        Line(wpts, PartGroup.Wire, true);

        // boss + threaded rod
        CylY(55, 76, 18, 16, PartGroup.Eye, [55, 76], 4);
        Line(RingY(270, 15, 16), PartGroup.Rod, true);
        for (var q = 0; q < 4; q++) { var qa = q / 4.0 * Tau; Seg([15 * Math.Cos(qa), 76, 15 * Math.Sin(qa)], [15 * Math.Cos(qa), 270, 15 * Math.Sin(qa)], PartGroup.Rod); }
        Helix(15.4, 76, 270, 26, 520, 0, PartGroup.Rod);

        // jam nut
        var h0 = RingY(Nut0, 28, 6, 1 / 12.0); var h1 = RingY(Nut1, 28, 6, 1 / 12.0);
        Line(h0, PartGroup.Nut, true); Line(h1, PartGroup.Nut, true);
        for (var hn = 0; hn < 6; hn++) Seg(h0[hn], h1[hn], PartGroup.Nut);
        Line(RingY(Nut0 - 1, 24, 18), PartGroup.Nut, true); Line(RingY(Nut1 + 1, 24, 18), PartGroup.Nut, true);

        // forged eye: a tube swept along a stadium
        const int N = 120, M = 10;
        double R = EyeR, ct = EyeTop, cb = EyeBottom, half = Math.PI * R, side = cb - ct, total = 2 * half + 2 * side;
        var path = new double[N][];
        for (var e = 0; e < N; e++)
        {
            var d = (double)e / N * total; double px, py, tx, ty;
            if (d < half) { var aa = Math.PI + d / R; px = R * Math.Cos(aa); py = ct + R * Math.Sin(aa); tx = -Math.Sin(aa); ty = Math.Cos(aa); }
            else if (d < half + side) { var dd = d - half; px = R; py = ct + dd; tx = 0; ty = 1; }
            else if (d < 2 * half + side) { var ab = (d - half - side) / R; px = R * Math.Cos(ab); py = cb + R * Math.Sin(ab); tx = -Math.Sin(ab); ty = Math.Cos(ab); }
            else { var de = d - 2 * half - side; px = -R; py = cb - de; tx = 0; ty = -1; }
            path[e] = [px, py, -ty, tx];
        }
        double[] TubePt(double[] p, double th) => [p[0] + EyeTube * Math.Cos(th) * p[2], p[1] + EyeTube * Math.Cos(th) * p[3], EyeTube * Math.Sin(th)];
        for (var r = 0; r < N; r += 4)
        {
            var ring = new List<double[]>(M);
            for (var m = 0; m < M; m++) ring.Add(TubePt(path[r], (double)m / M * Tau));
            Line(ring, PartGroup.Eye, true);
        }
        for (var l = 0; l < 8; l++)
        {
            var th = l / 8.0 * Tau; var lp = new List<double[]>(N);
            for (var u = 0; u < N; u++) lp.Add(TubePt(path[u], th));
            Line(lp, PartGroup.Eye, true);
        }

        return new AnchorGeometry([.. s]);
    }
}

/// <summary>Result of one stress evaluation at the proof load.</summary>
/// <param name="Field">Relative stress per edge (same order as the geometry edges).</param>
public sealed record StressField(float[] Field, double Max, string PeakName, (float X, float Y, float Z) Peak)
{
    /// <summary>Safety factor at the 80 kN proof load: yield over peak stress.</summary>
    public double SafetyFactor => Catalog.YieldMPa / (Max * Catalog.ProofLoadKn);
    public double PeakMPa(double loadKn) => Max * loadKn;
}

/// <summary>
/// A simulated FEA preview: base stress per part plus Gaussian concentrations at known hot spots.
/// Loose bolts raise their own concentration and shift load onto the others. Ported from the prototype's fieldFor.
/// </summary>
public static class StressModel
{
    public static readonly double[] BaseStress = [1.6, 1.1, 0.5, 0.8, 0.2, 2.6, 1.4, 2.0, 0.3];
    private const double Scale = 1.09;

    /// <summary>The stress concentrations for a set of point statuses: five fixed ones and one per cap screw.</summary>
    private static List<(string Name, double X, double Y, double Z, double R, double A)> HotSpots(ImmutableArray<PointStatus> status)
    {
        static double Looseness(PointStatus s) => s == PointStatus.Fail ? 1 : s == PointStatus.Flag ? 0.5 : 0;
        var dB = Enumerable.Range(0, 4).Select(i => Looseness(status[i])).ToArray();
        var dSum = dB.Sum();
        string[] names = ["BOLT A", "BOLT B", "BOLT C", "BOLT D"];
        var c = new List<(string Name, double X, double Y, double Z, double R, double A)>
        {
            ("ROD ROOT", 0, 55, 0, 16, 1.6),
            ("FERRULE NECK", 0, -55, 0, 18, 2.2),
            ("EYE CROWN", 0, AnchorGeometry.EyeBottom + AnchorGeometry.EyeR, 0, 16, 3.8),
            ("EYE BOSS", 0, AnchorGeometry.EyeTop - AnchorGeometry.EyeR, 0, 14, 1.2),
            ("THREAD ROOT", 0, AnchorGeometry.Nut0, 0, 12, 1.6),
        };
        for (var i = 0; i < 4; i++)
            c.Add((names[i], AnchorGeometry.Bolts[i].X, AnchorGeometry.Bolts[i].Y, 33, 14, 2.4 * (1 + 1.2 * dB[i] + 0.4 * (dSum - dB[i]))));
        return c;
    }

    /// <summary>
    /// The same field, sampled at each vertex of the solid: writes relative stress into the vertex data's fourth float.
    /// The surface and the wireframe therefore show one model, never two.
    /// </summary>
    public static void Sample(ImmutableArray<PointStatus> status, AnchorSolid solid, Span<float> vertices)
    {
        var c = HotSpots(status);
        for (var i = 0; i < solid.VertexCount; i++)
        {
            var o = i * AnchorSolid.Stride;
            double x = vertices[o], y = vertices[o + 1], z = vertices[o + 2];
            var v = BaseStress[(int)vertices[o + 7]];
            foreach (var h in c)
            {
                double dx = x - h.X, dy = y - h.Y, dz = z - h.Z;
                v += h.A * Math.Exp(-(dx * dx + dy * dy + dz * dz) / (2 * h.R * h.R));
            }
            vertices[o + 3] = (float)(v * Scale);
        }
    }

    public static StressField Evaluate(ImmutableArray<PointStatus> status, AnchorGeometry? geometry = null)
    {
        var g = geometry ?? AnchorGeometry.Shared;
        var c = HotSpots(status);

        var e = g.Edges; var n = g.Count; var f = new float[n];
        double max = 0; var peak = 0; var peakName = "";
        for (var i = 0; i < n; i++)
        {
            var o = i * 7;
            double x = (e[o] + e[o + 3]) / 2.0, y = (e[o + 1] + e[o + 4]) / 2.0, z = (e[o + 2] + e[o + 5]) / 2.0;
            var v = BaseStress[(int)e[o + 6]]; double top = 0; var topName = "";
            foreach (var h in c)
            {
                double dx = x - h.X, dy = y - h.Y, dz = z - h.Z;
                var gv = h.A * Math.Exp(-(dx * dx + dy * dy + dz * dz) / (2 * h.R * h.R));
                v += gv; if (gv > top) { top = gv; topName = h.Name; }
            }
            v *= Scale;
            f[i] = (float)v;
            if (v > max) { max = v; peak = i; peakName = topName; }
        }
        var po = peak * 7;
        return new StressField(f, max, peakName, ((e[po] + e[po + 3]) / 2, (e[po + 1] + e[po + 4]) / 2, (e[po + 2] + e[po + 5]) / 2));
    }
}
