using System.Numerics;

namespace Proof.Domain;

/// <summary>
/// The SL24 as a closed surface, built from the same dimensions as <see cref="AnchorGeometry"/>'s wireframe, so the two
/// coincide edge for edge. The GPU stage draws it under the wireframe: it gives the lines a body, hides the edges that
/// are behind it, and carries the stress colours. Each vertex is 8 floats: x, y, z, stress, nx, ny, nz, group.
/// Stress is zero here; <see cref="StressModel.Sample"/> fills it for a set of point statuses.
/// </summary>
public sealed class AnchorSolid
{
    public const int Stride = 8;

    public float[] Vertices { get; }
    public uint[] Indices { get; }
    public int VertexCount => Vertices.Length / Stride;
    public int TriangleCount => Indices.Length / 3;

    private AnchorSolid(float[] vertices, uint[] indices) => (Vertices, Indices) = (vertices, indices);

    private static readonly Lazy<AnchorSolid> _shared = new(Build);
    public static AnchorSolid Shared => _shared.Value;

    public static AnchorSolid Build()
    {
        var v = new List<float>(40_000 * Stride);
        var ix = new List<uint>(120_000);
        const float Tau = MathF.PI * 2;

        uint Add(Vector3 p, Vector3 n, PartGroup g)
        {
            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ;
            v.Add(p.X); v.Add(p.Y); v.Add(p.Z); v.Add(0); v.Add(n.X); v.Add(n.Y); v.Add(n.Z); v.Add((float)g);
            return (uint)(v.Count / Stride - 1);
        }

        // Joins consecutive rings of equal length into a skin. Rings close on themselves; the stack closes when asked.
        void Skin(IReadOnlyList<(Vector3 P, Vector3 N)[]> rings, PartGroup g, bool closeStack = false)
        {
            var n = rings[0].Length;
            var first = (uint)(v.Count / Stride);
            foreach (var ring in rings)
                foreach (var (p, nrm) in ring) Add(p, nrm, g);
            var count = closeStack ? rings.Count : rings.Count - 1;
            for (var r = 0; r < count; r++)
            {
                var a = first + (uint)(r * n);
                var b = first + (uint)((r + 1) % rings.Count * n);
                for (var i = 0u; i < n; i++)
                {
                    var j = (i + 1) % (uint)n;
                    ix.Add(a + i); ix.Add(a + j); ix.Add(b + j);
                    ix.Add(a + i); ix.Add(b + j); ix.Add(b + i);
                }
            }
        }

        void Cap((Vector3 P, Vector3 N)[] ring, Vector3 normal, PartGroup g)
        {
            var centre = Vector3.Zero;
            foreach (var (p, _) in ring) centre += p;
            var c = Add(centre / ring.Length, normal, g);
            var first = (uint)(v.Count / Stride);
            foreach (var (p, _) in ring) Add(p, normal, g);
            for (var i = 0u; i < ring.Length; i++) { ix.Add(c); ix.Add(first + i); ix.Add(first + (i + 1) % (uint)ring.Length); }
        }

        (Vector3 P, Vector3 N)[] RingY(float y, float r, int n, float off = 0)
        {
            var o = new (Vector3, Vector3)[n];
            for (var i = 0; i < n; i++) { var a = ((float)i / n + off) * Tau; var d = new Vector3(MathF.Cos(a), 0, MathF.Sin(a)); o[i] = (new Vector3(0, y, 0) + d * r, d); }
            return o;
        }

        (Vector3 P, Vector3 N)[] RingZ(float z, float r, int n, float cx, float cy, Vector3? normal = null)
        {
            var o = new (Vector3, Vector3)[n];
            for (var i = 0; i < n; i++)
            {
                var a = (float)i / n * Tau; var d = new Vector3(MathF.Cos(a), MathF.Sin(a), 0);
                o[i] = (new Vector3(cx, cy, z) + d * r, normal is { } t ? new Vector3(d.X * t.X, d.Y * t.X, t.Z) : d);
            }
            return o;
        }

        void CylY(float y0, float y1, float r, int n, PartGroup g)
        {
            var (a, b) = (RingY(y0, r, n), RingY(y1, r, n));
            Skin([a, b], g);
            Cap(a, -Vector3.UnitY, g); Cap(b, Vector3.UnitY, g);
        }

        // The housing outline: the wireframe's RoundRect, with the outward normal of each point.
        (Vector3 P, Vector3 N)[] RoundRect(float z, float h, float r, Vector3? normal = null)
        {
            var o = new List<(Vector3, Vector3)>();
            (float X, float Y, float A)[] cs = [(h - r, h - r, 0), (-(h - r), h - r, 0.5f), (-(h - r), -(h - r), 1), (h - r, -(h - r), 1.5f)];
            foreach (var c in cs)
                for (var i = 0; i <= 5; i++)
                {
                    var a = (c.A + i / 5f * 0.5f) * MathF.PI; var d = new Vector3(MathF.Cos(a), MathF.Sin(a), 0);
                    o.Add((new Vector3(c.X, c.Y, z) + d * r, normal is { } t ? new Vector3(d.X * t.X, d.Y * t.X, t.Z) : d));
                }
            return [.. o];
        }

        // A tube of the given radius swept along a path; frame gives the two unit vectors that span each cross-section.
        void Tube(int steps, int sides, float radius, Func<int, (Vector3 C, Vector3 U, Vector3 W)> frame, PartGroup g, bool closed)
        {
            var rings = new List<(Vector3, Vector3)[]>(steps);
            for (var s = 0; s < steps; s++)
            {
                var (c, u, w) = frame(s);
                var ring = new (Vector3, Vector3)[sides];
                for (var m = 0; m < sides; m++) { var t = (float)m / sides * Tau; var d = u * MathF.Cos(t) + w * MathF.Sin(t); ring[m] = (c + d * radius, d); }
                rings.Add(ring);
            }
            Skin(rings, g, closed);
        }

        // cable: nine strands that fill the wireframe's 23 mm helix
        for (var k = 0; k < 9; k++)
        {
            var phase = k / 9f * Tau;
            Tube(73, 6, 7.2f, j =>
            {
                var t = j / 72f; var a = phase + t * 2.2f * Tau;
                var radial = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
                var tangent = Vector3.Normalize(new Vector3(-MathF.Sin(a) * 16.4f * 2.2f * Tau, 300, MathF.Cos(a) * 16.4f * 2.2f * Tau));
                return (radial * 16.4f + new Vector3(0, -460 + 300 * t, 0), radial, Vector3.Cross(tangent, radial));
            }, PartGroup.Cable, closed: false);
        }

        // swaged ferrule
        CylY(-160, -55, 26, 24, PartGroup.Ferrule);

        // housing: body, the chamfer up to the cover face, both faces
        var chamfer = new Vector3(0.55f, 0, 0.83f);
        Skin([RoundRect(-30, 55, 14), RoundRect(28, 55, 14)], PartGroup.Housing);
        Skin([RoundRect(28, 55, 14, chamfer), RoundRect(31, 50, 10, chamfer)], PartGroup.Housing);
        Cap(RoundRect(31, 50, 10), Vector3.UnitZ, PartGroup.Housing);
        var under = RoundRect(-30, 55, 14); Array.Reverse(under);
        Cap(under, -Vector3.UnitZ, PartGroup.Housing);

        // cap screws
        foreach (var (bx, by) in AnchorGeometry.Bolts)
        {
            Skin([RingZ(31, 10, 16, bx, by), RingZ(36, 10, 16, bx, by)], PartGroup.Bolt);
            var edge = new Vector3(0.7f, 0, 0.7f);
            Skin([RingZ(36, 10, 16, bx, by, edge), RingZ(37.5f, 8.5f, 16, bx, by, edge)], PartGroup.Bolt);
            Cap(RingZ(37.5f, 8.5f, 16, bx, by), Vector3.UnitZ, PartGroup.Bolt);
        }

        // boss and rod
        CylY(55, 76, 18, 16, PartGroup.Eye);
        CylY(76, 270, 15, 16, PartGroup.Rod);

        // jam nut: six flat faces
        var (h0, h1) = (RingY(AnchorGeometry.Nut0, 28, 6, 1 / 12f), RingY(AnchorGeometry.Nut1, 28, 6, 1 / 12f));
        for (var i = 0; i < 6; i++)
        {
            var j = (i + 1) % 6; var n = h0[i].N + h0[j].N;
            Skin([[(h0[i].P, n), (h0[j].P, n)], [(h1[i].P, n), (h1[j].P, n)]], PartGroup.Nut);
        }
        Cap(h0, -Vector3.UnitY, PartGroup.Nut); Cap(h1, Vector3.UnitY, PartGroup.Nut);

        // forged eye: the wireframe's stadium path, swept with the same tube radius
        const int N = 120;
        float R = AnchorGeometry.EyeR, ct = AnchorGeometry.EyeTop, cb = AnchorGeometry.EyeBottom, half = MathF.PI * R, side = cb - ct, total = 2 * half + 2 * side;
        Tube(N, 12, AnchorGeometry.EyeTube, e =>
        {
            var d = (float)e / N * total; float px, py, tx, ty;
            if (d < half) { var a = MathF.PI + d / R; px = R * MathF.Cos(a); py = ct + R * MathF.Sin(a); tx = -MathF.Sin(a); ty = MathF.Cos(a); }
            else if (d < half + side) { px = R; py = ct + (d - half); tx = 0; ty = 1; }
            else if (d < 2 * half + side) { var a = (d - half - side) / R; px = R * MathF.Cos(a); py = cb + R * MathF.Sin(a); tx = -MathF.Sin(a); ty = MathF.Cos(a); }
            else { px = -R; py = cb - (d - 2 * half - side); tx = 0; ty = -1; }
            return (new Vector3(px, py, 0), new Vector3(-ty, tx, 0), Vector3.UnitZ);
        }, PartGroup.Eye, closed: true);

        return new AnchorSolid([.. v], [.. ix]);
    }
}
