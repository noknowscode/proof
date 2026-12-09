using System.Collections.Immutable;
using Proof.Domain;

namespace Proof.Tests;

/// <summary>The GPU stage's solid has to coincide with the wireframe and carry the same stress model.</summary>
public class AnchorSolidTests
{
    private static readonly ImmutableArray<PointStatus> AllPass = [.. Enumerable.Repeat(PointStatus.Pass, 8)];

    [Test]
    public void Solid_is_a_valid_indexed_mesh()
    {
        var s = AnchorSolid.Shared;
        s.Vertices.Length.Should().Be(s.VertexCount * AnchorSolid.Stride);
        (s.Indices.Length % 3).Should().Be(0);
        s.Indices.Max().Should().BeLessThan((uint)s.VertexCount);
        for (var i = 0; i < s.VertexCount; i++)
        {
            var o = i * AnchorSolid.Stride;
            var n = Math.Sqrt(s.Vertices[o + 4] * s.Vertices[o + 4] + s.Vertices[o + 5] * s.Vertices[o + 5] + s.Vertices[o + 6] * s.Vertices[o + 6]);
            n.Should().BeApproximately(1, 1e-3);
        }
    }

    [Test]
    public void Solid_occupies_the_same_box_as_the_wireframe()
    {
        var (s, w) = (AnchorSolid.Shared, AnchorGeometry.Shared);
        for (var axis = 0; axis < 3; axis++)
        {
            var solid = Enumerable.Range(0, s.VertexCount).Select(i => s.Vertices[i * AnchorSolid.Stride + axis]).ToArray();
            var wire = Enumerable.Range(0, w.Count).SelectMany(i => new[] { w.Edges[i * 7 + axis], w.Edges[i * 7 + 3 + axis] }).ToArray();
            // The safety wire and barcode are lines only and sit a few millimetres proud of the cover.
            solid.Min().Should().BeApproximately(wire.Min(), 8);
            solid.Max().Should().BeApproximately(wire.Max(), 8);
        }
    }

    [Test]
    public void Surface_stress_peaks_where_the_edge_field_peaks()
    {
        var s = AnchorSolid.Shared;
        var data = (float[])s.Vertices.Clone();
        StressModel.Sample(AllPass, s, data);
        var field = StressModel.Evaluate(AllPass);
        var peak = Enumerable.Range(0, s.VertexCount).Max(i => data[i * AnchorSolid.Stride + 3]);
        ((double)peak).Should().BeApproximately(field.Max, field.Max * 0.1);
    }

    [Test]
    public void A_loose_cap_screw_raises_the_surface_stress_at_that_screw()
    {
        var s = AnchorSolid.Shared;
        float At(ImmutableArray<PointStatus> status)
        {
            var data = (float[])s.Vertices.Clone();
            StressModel.Sample(status, s, data);
            var (bx, by) = AnchorGeometry.Bolts[0];
            return Enumerable.Range(0, s.VertexCount)
                .Where(i => Math.Abs(data[i * AnchorSolid.Stride] - bx) < 11 && Math.Abs(data[i * AnchorSolid.Stride + 1] - by) < 11 && data[i * AnchorSolid.Stride + 2] > 30)
                .Max(i => data[i * AnchorSolid.Stride + 3]);
        }
        At(AllPass.SetItem(0, PointStatus.Fail)).Should().BeGreaterThan(At(AllPass) * 1.5f);
    }
}
