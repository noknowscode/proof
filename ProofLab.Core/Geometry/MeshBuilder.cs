using System.Numerics;
using System.Runtime.InteropServices;

namespace ProofLab.Core.Geometry;

/// <summary>Material and load-path group of a surface. The value is also the material index the shaders read.</summary>
public enum PartGroup { Cable, Ferrule, Housing, Cover, Bolt, Wire, Boss, Rod, Nut, Eye }

/// <summary>GPU vertex, 32 bytes: position + group, normal + padding (two vec4f).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct MeshVertex
{
    public Vector3 Position;
    public float Group;
    public Vector3 Normal;
    public float Pad;
}

/// <param name="Lines">Vertex index pairs for the wireframe: rings and meridians of each primitive, plus internals no triangle covers.</param>
public sealed record PartMesh(MeshVertex[] Vertices, uint[] Indices, uint[] Lines, Vector3 Min, Vector3 Max)
{
    public int TriangleCount => Indices.Length / 3;
    public int EdgeCount => Lines.Length / 2;
}

/// <summary>An orthonormal frame: <c>Axis = U × V</c>. Lathes turn around Axis; lofts extrude along it.</summary>
public readonly record struct Frame(Vector3 Origin, Vector3 Axis, Vector3 U, Vector3 V)
{
    public static Frame AlongZ(float x = 0, float y = 0) => new(new Vector3(x, y, 0), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
    public static Frame AlongY => new(Vector3.Zero, Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX);
}

/// <summary>
/// Builds indexed triangle meshes from parametric parts: lathes, lofted outlines, swept tubes and free surfaces.
/// Triangles are wound counter-clockwise seen from outside; each triangle is checked against its vertex normals.
/// </summary>
public sealed class MeshBuilder
{
    private readonly List<MeshVertex> _vertices = [];
    private readonly List<uint> _indices = [];
    private readonly List<uint> _lines = [];

    /// <summary>One wireframe edge between two vertices.</summary>
    public void Line(uint a, uint b)
    {
        if (Vector3.DistanceSquared(_vertices[(int)a].Position, _vertices[(int)b].Position) < 1e-8f) return;
        _lines.Add(a); _lines.Add(b);
    }

    public uint Add(Vector3 position, Vector3 normal, PartGroup group)
    {
        _vertices.Add(new MeshVertex { Position = position, Normal = Vector3.Normalize(normal), Group = (float)group });
        return (uint)(_vertices.Count - 1);
    }

    public void Triangle(uint a, uint b, uint c)
    {
        var (pa, pb, pc) = (_vertices[(int)a], _vertices[(int)b], _vertices[(int)c]);
        var face = Vector3.Cross(pb.Position - pa.Position, pc.Position - pa.Position);
        if (face.LengthSquared() < 1e-10f) return;
        if (Vector3.Dot(face, pa.Normal + pb.Normal + pc.Normal) < 0) (b, c) = (c, b);
        _indices.Add(a); _indices.Add(b); _indices.Add(c);
    }

    public void Quad(uint a, uint b, uint c, uint d)
    {
        Triangle(a, b, c);
        Triangle(a, c, d);
    }

    /// <summary>
    /// Turns a (radius, height) profile around the frame axis. Each profile segment is its own band with a crisp edge;
    /// a profile that runs from the axis out and back, with height rising, faces outward everywhere.
    /// </summary>
    /// <param name="solid">False adds the wireframe only: an internal feature the outer surface hides.</param>
    public void Lathe(Frame f, ReadOnlySpan<(float R, float H)> profile, int segments, PartGroup group, float phase = 0, bool solid = true)
    {
        var meridian = Math.Max(1, segments / 8);
        var last = profile.Length - 2;
        while (last > 0 && Same(profile[last], profile[last + 1])) last--;
        for (var k = 0; k < profile.Length - 1; k++)
        {
            var (r0, h0) = profile[k];
            var (r1, h1) = profile[k + 1];
            float dr = r1 - r0, dh = h1 - h0;
            if (dr * dr + dh * dh < 1e-10f) continue;
            var first = (uint)_vertices.Count;
            for (var s = 0; s <= segments; s++)
            {
                var a = (phase + (float)s / segments) * MathF.Tau;
                var radial = f.U * MathF.Cos(a) + f.V * MathF.Sin(a);
                var normal = radial * dh - f.Axis * dr;
                Add(f.Origin + f.Axis * h0 + radial * r0, normal, group);
                Add(f.Origin + f.Axis * h1 + radial * r1, normal, group);
            }
            for (var s = 0u; s < segments; s++)
            {
                var i = first + s * 2;
                if (solid) Quad(i, i + 2, i + 3, i + 1);
                // Wire: the ring where this band starts (and where the last band ends), and every few meridians.
                Line(i, i + 2);
                if (k == last) Line(i + 1, i + 3);
                if (s % meridian == 0) Line(i, i + 1);
            }
        }

        static bool Same((float R, float H) a, (float R, float H) b) => MathF.Abs(a.R - b.R) + MathF.Abs(a.H - b.H) < 1e-5f;
    }

    /// <summary>
    /// Extrudes a closed outline (in the frame's U,V plane) through height levels, each with an inward inset.
    /// <paramref name="sharp"/> gives every outline edge its own flat face (a hex nut); otherwise the outline normals are smooth.
    /// </summary>
    public void Loft(Frame f, Vector2[] outline, Vector2[] normals, ReadOnlySpan<(float H, float Inset)> levels, bool sharp, PartGroup group, bool capStart, bool capEnd)
    {
        var n = outline.Length;
        var upright = Math.Max(1, n / 12);
        Vector3 Place(Vector2 p, Vector2 nrm, float h, float inset) =>
            f.Origin + f.Axis * h + f.U * (p.X - nrm.X * inset) + f.V * (p.Y - nrm.Y * inset);
        Vector3 Out(Vector2 nrm) => f.U * nrm.X + f.V * nrm.Y;

        for (var k = 0; k < levels.Length - 1; k++)
        {
            var (h0, i0) = levels[k];
            var (h1, i1) = levels[k + 1];
            float dh = h1 - h0, di = i1 - i0;
            for (var e = 0; e < n; e++)
            {
                var (pa, pb) = (outline[e], outline[(e + 1) % n]);
                Vector2 na, nb;
                if (sharp)
                {
                    var edge = Vector2.Normalize(pb - pa);
                    na = nb = new Vector2(edge.Y, -edge.X);
                    // Outline normals carry the corner inset direction; the face normal comes from the edge.
                    if (Vector2.Dot(na, normals[e] + normals[(e + 1) % n]) < 0) na = nb = -na;
                }
                else
                {
                    (na, nb) = (normals[e], normals[(e + 1) % n]);
                }
                var (ia, ib) = (normals[e], normals[(e + 1) % n]);
                var a = Add(Place(pa, ia, h0, i0), Out(na) * dh + f.Axis * di, group);
                var b = Add(Place(pb, ib, h0, i0), Out(nb) * dh + f.Axis * di, group);
                var c = Add(Place(pb, ib, h1, i1), Out(nb) * dh + f.Axis * di, group);
                var d = Add(Place(pa, ia, h1, i1), Out(na) * dh + f.Axis * di, group);
                Quad(a, b, c, d);
                Line(a, b);
                if (k == levels.Length - 2) Line(d, c);
                if (sharp || e % upright == 0) Line(a, d);
            }
        }
        if (capStart) Cap(levels[0], -f.Axis);
        if (capEnd) Cap(levels[^1], f.Axis);

        void Cap((float H, float Inset) level, Vector3 normal)
        {
            var centre = Add(f.Origin + f.Axis * level.H, normal, group);
            var first = (uint)_vertices.Count;
            for (var e = 0; e < n; e++) Add(Place(outline[e], normals[e], level.H, level.Inset), normal, group);
            for (var e = 0u; e < n; e++) Triangle(centre, first + e, first + (e + 1) % (uint)n);
        }
    }

    /// <summary>Sweeps a circle along a path with parallel-transport frames (no twist on planar paths).</summary>
    /// <param name="wireRings">A wireframe ring every this many path points (0 for none).</param>
    /// <param name="wireSides">How many lengthwise wireframe lines the tube gets.</param>
    public void Tube(IReadOnlyList<Vector3> path, float radius, int sides, bool closed, PartGroup group, Vector3 upHint, bool caps = true, int wireRings = 8, int wireSides = 4)
    {
        var along = Math.Max(1, sides / Math.Max(1, wireSides));
        var count = path.Count;
        var first = (uint)_vertices.Count;
        var normal = upHint;
        for (var i = 0; i < count; i++)
        {
            var prev = path[closed ? (i - 1 + count) % count : Math.Max(i - 1, 0)];
            var next = path[closed ? (i + 1) % count : Math.Min(i + 1, count - 1)];
            var tangent = Vector3.Normalize(next - prev);
            normal -= tangent * Vector3.Dot(normal, tangent);
            normal = normal.LengthSquared() < 1e-8f ? Perpendicular(tangent) : Vector3.Normalize(normal);
            var binormal = Vector3.Cross(tangent, normal);
            for (var s = 0; s < sides; s++)
            {
                var a = (float)s / sides * MathF.Tau;
                var dir = normal * MathF.Cos(a) + binormal * MathF.Sin(a);
                Add(path[i] + dir * radius, dir, group);
            }
        }
        var rings = closed ? count : count - 1;
        for (var i = 0; i < rings; i++)
        {
            var r0 = first + (uint)(i * sides);
            var r1 = first + (uint)((i + 1) % count * sides);
            for (var s = 0u; s < sides; s++)
            {
                var t = (s + 1) % (uint)sides;
                Quad(r0 + s, r0 + t, r1 + t, r1 + s);
                if (s % along == 0) Line(r0 + s, r1 + s);
                if (wireRings > 0 && i % wireRings == 0) Line(r0 + s, r0 + t);
            }
        }
        if (closed || !caps) return;
        EndCap(0, Vector3.Normalize(path[0] - path[1]));
        EndCap(count - 1, Vector3.Normalize(path[^1] - path[^2]));

        void EndCap(int ring, Vector3 outward)
        {
            var centre = Add(path[ring], outward, group);
            var start = (uint)_vertices.Count;
            for (var s = 0; s < sides; s++) Add(_vertices[(int)(first + ring * sides + s)].Position, outward, group);
            for (var s = 0u; s < sides; s++) Triangle(centre, start + s, start + (s + 1) % (uint)sides);
        }
    }

    /// <summary>
    /// A free surface p(u, v), u wrapping around. Normals come from finite differences and are turned to face away
    /// from <paramref name="inside"/>(u, v), the nearest point of the surface's own axis.
    /// </summary>
    /// <param name="wireRows">A wireframe ring every this many rows of v.</param>
    public void Surface(int nu, int nv, Func<float, float, Vector3> point, Func<float, float, Vector3> inside, PartGroup group, int wireRows = 8)
    {
        const float E = 1e-3f;
        var first = (uint)_vertices.Count;
        for (var j = 0; j <= nv; j++)
        {
            for (var i = 0; i < nu; i++)
            {
                float u = (float)i / nu, v = (float)j / nv;
                var p = point(u, v);
                var normal = Vector3.Cross(point(u + E, v) - point(u - E, v), point(u, v + E) - point(u, v - E));
                if (Vector3.Dot(normal, p - inside(u, v)) < 0) normal = -normal;
                Add(p, normal, group);
            }
        }
        for (var j = 0u; j < nv; j++)
        {
            for (var i = 0u; i < nu; i++)
            {
                var t = (i + 1) % (uint)nu;
                Quad(first + j * (uint)nu + i, first + j * (uint)nu + t, first + (j + 1) * (uint)nu + t, first + (j + 1) * (uint)nu + i);
                if (j % wireRows == 0) Line(first + j * (uint)nu + i, first + j * (uint)nu + t);
                if (i % Math.Max(1, nu / 4) == 0) Line(first + j * (uint)nu + i, first + (j + 1) * (uint)nu + i);
            }
        }
    }

    public PartMesh Build()
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in _vertices)
        {
            min = Vector3.Min(min, v.Position);
            max = Vector3.Max(max, v.Position);
        }
        return new PartMesh([.. _vertices], [.. _indices], [.. _lines], min, max);
    }

    /// <summary>A rounded rectangle outline, counter-clockwise, with outward normals.</summary>
    public static (Vector2[] Points, Vector2[] Normals) RoundedRect(float half, float radius, int perCorner)
    {
        var points = new List<Vector2>();
        var normals = new List<Vector2>();
        (float X, float Y, float Start)[] corners = [(1, 1, 0), (-1, 1, 0.25f), (-1, -1, 0.5f), (1, -1, 0.75f)];
        foreach (var (cx, cy, start) in corners)
        {
            for (var i = 0; i <= perCorner; i++)
            {
                var a = (start + (float)i / perCorner * 0.25f) * MathF.Tau;
                var n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                points.Add(new Vector2(cx * (half - radius), cy * (half - radius)) + n * radius);
                normals.Add(n);
            }
        }
        return ([.. points], [.. normals]);
    }

    /// <summary>A regular polygon outline; the normals point at the corners (used as inset directions).</summary>
    public static (Vector2[] Points, Vector2[] Normals) Polygon(int sides, float radius, float phase = 0)
    {
        var points = new Vector2[sides];
        var normals = new Vector2[sides];
        for (var i = 0; i < sides; i++)
        {
            var a = (phase + (float)i / sides) * MathF.Tau;
            normals[i] = new Vector2(MathF.Cos(a), MathF.Sin(a));
            points[i] = normals[i] * radius;
        }
        return (points, normals);
    }

    private static Vector3 Perpendicular(Vector3 v) =>
        Vector3.Normalize(Vector3.Cross(v, MathF.Abs(v.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
}
