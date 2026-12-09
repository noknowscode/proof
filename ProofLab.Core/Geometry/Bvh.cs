using System.Numerics;
using System.Runtime.InteropServices;

namespace ProofLab.Core.Geometry;

/// <summary>GPU BVH node, 32 bytes. Leaf when Count &gt; 0 (LeftFirst = first triangle); else LeftFirst and LeftFirst + 1 are the children.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct BvhNode
{
    public Vector3 Min;
    public uint LeftFirst;
    public Vector3 Max;
    public uint Count;
}

/// <summary>GPU triangle, 96 bytes: three positions (w of P0 = material group) and three vertex normals.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct BvhTriangle
{
    public Vector4 P0, P1, P2, N0, N1, N2;
}

public readonly record struct RayHit(float Distance, Vector3 Point, Vector3 Normal, PartGroup Group);

/// <summary>
/// A bounding volume hierarchy over the part's triangles, built with binned surface-area splits. The same flat
/// arrays feed the compute path tracer (storage buffers) and CPU picking (<see cref="Raycast"/>).
/// </summary>
public sealed class Bvh
{
    private const int Bins = 12, LeafSize = 4;

    public BvhNode[] Nodes { get; }
    public BvhTriangle[] Triangles { get; }

    private Bvh(BvhNode[] nodes, BvhTriangle[] triangles) => (Nodes, Triangles) = (nodes, triangles);

    public static Bvh Build(PartMesh mesh)
    {
        var count = mesh.TriangleCount;
        var source = new BvhTriangle[count];
        var centroids = new Vector3[count];
        var order = new int[count];
        for (var t = 0; t < count; t++)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Indices[t * 3]], mesh.Vertices[mesh.Indices[t * 3 + 1]], mesh.Vertices[mesh.Indices[t * 3 + 2]]);
            source[t] = new BvhTriangle
            {
                P0 = new Vector4(a.Position, a.Group), P1 = new Vector4(b.Position, 0), P2 = new Vector4(c.Position, 0),
                N0 = new Vector4(a.Normal, 0), N1 = new Vector4(b.Normal, 0), N2 = new Vector4(c.Normal, 0),
            };
            centroids[t] = (a.Position + b.Position + c.Position) / 3;
            order[t] = t;
        }

        var nodes = new List<BvhNode>(count / 2) { default, default }; // node 1 is padding so siblings share a cache line
        nodes[0] = Leaf(0, count);
        Split(0);

        var triangles = new BvhTriangle[count];
        for (var t = 0; t < count; t++) triangles[t] = source[order[t]];
        return new Bvh([.. nodes], triangles);

        BvhNode Leaf(int first, int n)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var i = first; i < first + n; i++)
            {
                var t = source[order[i]];
                foreach (var p in (ReadOnlySpan<Vector4>)[t.P0, t.P1, t.P2])
                {
                    var q = new Vector3(p.X, p.Y, p.Z);
                    min = Vector3.Min(min, q);
                    max = Vector3.Max(max, q);
                }
            }
            return new BvhNode { Min = min, Max = max, LeftFirst = (uint)first, Count = (uint)n };
        }

        void Split(int index)
        {
            var node = nodes[index];
            int first = (int)node.LeftFirst, n = (int)node.Count;
            if (n <= LeafSize) return;

            var cmin = new Vector3(float.MaxValue);
            var cmax = new Vector3(float.MinValue);
            for (var i = first; i < first + n; i++)
            {
                cmin = Vector3.Min(cmin, centroids[order[i]]);
                cmax = Vector3.Max(cmax, centroids[order[i]]);
            }

            var best = (Cost: float.MaxValue, Axis: -1, Position: 0f);
            Span<int> binCount = stackalloc int[Bins];
            Span<Vector3> binMin = stackalloc Vector3[Bins];
            Span<Vector3> binMax = stackalloc Vector3[Bins];
            Span<float> rightArea = stackalloc float[Bins];
            for (var axis = 0; axis < 3; axis++)
            {
                float lo = cmin[axis], extent = cmax[axis] - lo;
                if (extent < 1e-5f) continue;
                binCount.Clear();
                binMin.Fill(new Vector3(float.MaxValue));
                binMax.Fill(new Vector3(float.MinValue));
                for (var i = first; i < first + n; i++)
                {
                    var t = source[order[i]];
                    var bin = Math.Min(Bins - 1, (int)((centroids[order[i]][axis] - lo) / extent * Bins));
                    binCount[bin]++;
                    foreach (var p in (ReadOnlySpan<Vector4>)[t.P0, t.P1, t.P2])
                    {
                        var q = new Vector3(p.X, p.Y, p.Z);
                        binMin[bin] = Vector3.Min(binMin[bin], q);
                        binMax[bin] = Vector3.Max(binMax[bin], q);
                    }
                }
                var (rmin, rmax, rn) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), 0);
                for (var bin = Bins - 1; bin > 0; bin--)
                {
                    if (binCount[bin] > 0) { rmin = Vector3.Min(rmin, binMin[bin]); rmax = Vector3.Max(rmax, binMax[bin]); rn += binCount[bin]; }
                    rightArea[bin] = rn == 0 ? 0 : Area(rmin, rmax) * rn;
                }
                var (lmin, lmax, ln) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), 0);
                for (var bin = 0; bin < Bins - 1; bin++)
                {
                    if (binCount[bin] > 0) { lmin = Vector3.Min(lmin, binMin[bin]); lmax = Vector3.Max(lmax, binMax[bin]); ln += binCount[bin]; }
                    if (ln == 0 || ln == n) continue;
                    var cost = Area(lmin, lmax) * ln + rightArea[bin + 1];
                    if (cost < best.Cost) best = (cost, axis, lo + extent * (bin + 1) / Bins);
                }
            }
            if (best.Axis < 0) return;

            int a = first, b = first + n - 1;
            while (a <= b)
            {
                if (centroids[order[a]][best.Axis] < best.Position) a++;
                else
                {
                    (order[a], order[b]) = (order[b], order[a]);
                    b--;
                }
            }
            var leftCount = a - first;
            if (leftCount == 0 || leftCount == n) return;

            var left = nodes.Count;
            nodes.Add(Leaf(first, leftCount));
            nodes.Add(Leaf(a, n - leftCount));
            node.LeftFirst = (uint)left;
            node.Count = 0;
            nodes[index] = node;
            Split(left);
            Split(left + 1);
        }

        static float Area(Vector3 min, Vector3 max)
        {
            var e = max - min;
            return e.X * e.Y + e.Y * e.Z + e.Z * e.X;
        }
    }

    /// <summary>Nearest hit along a ray, or null. Used for picking: the pointer's ray against the solid part.</summary>
    public RayHit? Raycast(Vector3 origin, Vector3 direction)
    {
        var inverse = new Vector3(1 / direction.X, 1 / direction.Y, 1 / direction.Z);
        Span<int> stack = stackalloc int[64];
        var top = 0;
        stack[top++] = 0;
        var nearest = float.MaxValue;
        var hit = -1;
        float hu = 0, hv = 0;
        while (top > 0)
        {
            var node = Nodes[stack[--top]];
            if (!HitsBox(node, origin, inverse, nearest)) continue;
            if (node.Count == 0)
            {
                stack[top++] = (int)node.LeftFirst;
                stack[top++] = (int)node.LeftFirst + 1;
                continue;
            }
            for (var i = (int)node.LeftFirst; i < node.LeftFirst + node.Count; i++)
            {
                ref readonly var t = ref Triangles[i];
                var p0 = new Vector3(t.P0.X, t.P0.Y, t.P0.Z);
                var e1 = new Vector3(t.P1.X, t.P1.Y, t.P1.Z) - p0;
                var e2 = new Vector3(t.P2.X, t.P2.Y, t.P2.Z) - p0;
                var p = Vector3.Cross(direction, e2);
                var det = Vector3.Dot(e1, p);
                if (MathF.Abs(det) < 1e-9f) continue;
                var s = origin - p0;
                var u = Vector3.Dot(s, p) / det;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(s, e1);
                var v = Vector3.Dot(direction, q) / det;
                if (v < 0 || u + v > 1) continue;
                var distance = Vector3.Dot(e2, q) / det;
                if (distance > 1e-4f && distance < nearest) (nearest, hit, hu, hv) = (distance, i, u, v);
            }
        }
        if (hit < 0) return null;
        var tri = Triangles[hit];
        var n = tri.N0 * (1 - hu - hv) + tri.N1 * hu + tri.N2 * hv;
        return new RayHit(nearest, origin + direction * nearest, Vector3.Normalize(new Vector3(n.X, n.Y, n.Z)), (PartGroup)(int)tri.P0.W);
    }

    private static bool HitsBox(in BvhNode node, Vector3 origin, Vector3 inverse, float nearest)
    {
        var t0 = (node.Min - origin) * inverse;
        var t1 = (node.Max - origin) * inverse;
        var lo = Vector3.Min(t0, t1);
        var hi = Vector3.Max(t0, t1);
        var enter = MathF.Max(MathF.Max(lo.X, lo.Y), MathF.Max(lo.Z, 0));
        var exit = MathF.Min(MathF.Min(hi.X, hi.Y), MathF.Min(hi.Z, nearest));
        return enter <= exit;
    }
}
