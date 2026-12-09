using System.Numerics;

namespace ProofLab.Core.Geometry;

/// <summary>
/// The SL24 kinetic anchor's dimensions in millimetres. The part's axis is Y (cable at −Y, eye at +Y), the housing
/// plates stack in Z, and the part lies on the bench at <see cref="BenchZ"/>. The mesh, the frame model and the
/// shaders all read these constants.
/// </summary>
public static class Sl24
{
    public const float CableEnd = -460, CableRadius = 23, StrandRadius = 5.86f, StrandHelix = 17.14f;
    public const float FerruleStart = -160, FerruleEnd = -55, FerruleRadius = 26;
    public const float HousingHalf = 55, HousingBottom = -30, HousingTop = 28, CoverHalf = 50, CoverTop = 31;
    public const float BossEnd = 76, HubStart = 60, HubEnd = 90, HubRadius = 24;
    public const float RodRadius = 15, RodEnd = 270, ThreadPitch = 7.1f;
    public const float NutStart = 92, NutEnd = 128, NutRadius = 28;
    public const float EyeR = 56, EyeTop = 128, EyeBottom = 290, EyeTube = 18, EyeHubY = 72, EyeCrownY = EyeBottom + EyeR;
    public const float BoltHead = 10, BoltPitch = 80, BoltDiameter = 12;
    public const float BenchZ = -30.5f;

    /// <summary>Cap screws A, B (cable side) and C, D (eye side).</summary>
    public static readonly Vector2[] Bolts = [new(40, -40), new(-40, -40), new(40, 40), new(-40, 40)];
    public static readonly string[] BoltNames = ["A", "B", "C", "D"];

    /// <summary>The engraved ID plate on the cover: centre, half extent along Y (text direction) and along X.</summary>
    public static readonly Vector4 Plate = new(0, 0, 27, 13);

    /// <summary>The eye's centre line: a stadium in the XY plane, starting at the hub (top) and running counter-clockwise.</summary>
    public static Vector3[] EyePath(int count)
    {
        float half = MathF.PI * EyeR, side = EyeBottom - EyeTop, total = 2 * half + 2 * side;
        var path = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            // Start at the top of the upper arc (0, EyeTop − R), so node 0 is the hub.
            var d = ((float)i / count * total + half / 2) % total;
            if (d < half) { var a = MathF.PI + d / EyeR; path[i] = new Vector3(EyeR * MathF.Cos(a), EyeTop + EyeR * MathF.Sin(a), 0); }
            else if (d < half + side) path[i] = new Vector3(EyeR, EyeTop + (d - half), 0);
            else if (d < 2 * half + side) { var a = (d - half - side) / EyeR; path[i] = new Vector3(EyeR * MathF.Cos(a), EyeBottom + EyeR * MathF.Sin(a), 0); }
            else path[i] = new Vector3(-EyeR, EyeBottom - (d - 2 * half - side), 0);
        }
        return path;
    }
}

/// <summary>Builds the SL24 as one solid triangle mesh, part by part.</summary>
public static class AnchorMesh
{
    private static readonly Lazy<PartMesh> Cached = new(Build);

    public static PartMesh Shared => Cached.Value;

    public static PartMesh Build()
    {
        var b = new MeshBuilder();
        Cable(b);
        Ferrule(b);
        Housing(b);
        Bolts(b);
        LockWire(b);
        RodAndNut(b);
        Eye(b);
        Internals(b);
        return b.Build();
    }

    /// <summary>
    /// What the surface hides, as wireframe only: the screw shanks down through the cover into the body, the rod's
    /// shank from the housing wall through the boss and jam nut, and the rope core swaged inside the ferrule.
    /// The X-ray lens and the Wire view draw them; no solid pass and no ray ever sees them.
    /// </summary>
    private static void Internals(MeshBuilder b)
    {
        foreach (var p in Sl24.Bolts)
            b.Lathe(Frame.AlongZ(p.X, p.Y), [(Sl24.BoltDiameter / 2, Sl24.HousingBottom + 6), (Sl24.BoltDiameter / 2, Sl24.CoverTop)], 12, PartGroup.Bolt, solid: false);
        b.Lathe(Frame.AlongY, [(Sl24.RodRadius, Sl24.HousingHalf), (Sl24.RodRadius, Sl24.NutEnd)], 16, PartGroup.Rod, solid: false);
        b.Lathe(Frame.AlongY, [(11.6f, Sl24.FerruleStart), (11.6f, Sl24.FerruleEnd)], 12, PartGroup.Cable, solid: false);
    }

    private static void Cable(MeshBuilder b)
    {
        const int Steps = 96;
        for (var k = 0; k < 9; k++)
        {
            var path = new Vector3[Steps + 1];
            for (var j = 0; j <= Steps; j++)
            {
                var t = (float)j / Steps;
                var a = (k / 9f + t * 2.2f) * MathF.Tau;
                path[j] = new Vector3(Sl24.StrandHelix * MathF.Cos(a), Sl24.CableEnd + (Sl24.FerruleStart - Sl24.CableEnd) * t, Sl24.StrandHelix * MathF.Sin(a));
            }
            b.Tube(path, Sl24.StrandRadius, 8, closed: false, PartGroup.Cable, new Vector3(path[0].X, 0, path[0].Z), wireRings: 0, wireSides: 2);
        }
        // Independent wire-rope core.
        b.Lathe(Frame.AlongY, [(0, Sl24.CableEnd), (11.6f, Sl24.CableEnd), (11.6f, Sl24.FerruleStart)], 18, PartGroup.Cable);
    }

    private static void Ferrule(MeshBuilder b) => b.Lathe(Frame.AlongY,
    [
        (0, -160), (22, -160), (26, -156), (26, -150), (24.6f, -148.4f), (24.6f, -146), (26, -144.4f),
        (26, -70.4f), (24.6f, -68.8f), (24.6f, -66.4f), (26, -64.8f), (26, Sl24.FerruleEnd),
    ], 48, PartGroup.Ferrule);

    private static void Housing(MeshBuilder b)
    {
        var (body, bodyNormals) = MeshBuilder.RoundedRect(Sl24.HousingHalf, 14, 8);
        b.Loft(Frame.AlongZ(), body, bodyNormals,
            [(-30, 2), (-28, 0), (-12.8f, 0), (-12, 1.2f), (-11.2f, 0), (5.2f, 0), (6, 1.2f), (6.8f, 0), (26, 0), (Sl24.HousingTop, 2)],
            sharp: false, PartGroup.Housing, capStart: true, capEnd: true);
        var (cover, coverNormals) = MeshBuilder.RoundedRect(Sl24.CoverHalf, 10, 8);
        b.Loft(Frame.AlongZ(), cover, coverNormals, [(Sl24.HousingTop, 0), (30, 0), (Sl24.CoverTop, 1)],
            sharp: false, PartGroup.Cover, capStart: false, capEnd: true);
        // Boss on the eye side.
        b.Lathe(Frame.AlongY, [(20, 55), (20, 60), (18, 62), (18, Sl24.BossEnd)], 32, PartGroup.Boss);
    }

    private static void Bolts(MeshBuilder b)
    {
        foreach (var p in Sl24.Bolts)
        {
            var f = Frame.AlongZ(p.X, p.Y);
            b.Lathe(f, [(Sl24.BoltHead, Sl24.CoverTop), (Sl24.BoltHead, 36), (8.5f, 37.5f), (5.8f, 37.5f)], 24, PartGroup.Bolt);
            // Hex socket.
            b.Lathe(f, [(5.8f, 37.5f), (5.0f, 36.9f), (5.0f, 33.5f), (0, 33.5f)], 6, PartGroup.Bolt, phase: 1 / 12f);
        }
    }

    /// <summary>A twisted pair of safety wires on the ledge between the cover and the body.</summary>
    private static void LockWire(MeshBuilder b)
    {
        var (points, normals) = MeshBuilder.RoundedRect(52.5f, 12, 14);
        // Resample the outline evenly so the twist has a constant pitch.
        var loop = new List<(Vector2 P, Vector2 N)>();
        const float Step = 1.6f, Pitch = 10f;
        for (var e = 0; e < points.Length; e++)
        {
            var (a, bb) = (points[e], points[(e + 1) % points.Length]);
            var (na, nb) = (normals[e], normals[(e + 1) % points.Length]);
            var n = Math.Max(1, (int)MathF.Round(Vector2.Distance(a, bb) / Step));
            for (var i = 0; i < n; i++) loop.Add((Vector2.Lerp(a, bb, (float)i / n), Vector2.Normalize(Vector2.Lerp(na, nb, (float)i / n))));
        }
        var turns = MathF.Round(loop.Count * Step / Pitch);
        for (var w = 0; w < 2; w++)
        {
            var path = new Vector3[loop.Count];
            for (var i = 0; i < loop.Count; i++)
            {
                var twist = (float)i / loop.Count * turns * MathF.Tau + w * MathF.PI;
                var (p, n) = loop[i];
                var c = new Vector3(p.X, p.Y, Sl24.HousingTop + 1.7f);
                path[i] = c + new Vector3(n.X, n.Y, 0) * (0.85f * MathF.Cos(twist)) + Vector3.UnitZ * (0.85f * MathF.Sin(twist));
            }
            b.Tube(path, 0.8f, 5, closed: true, PartGroup.Wire, Vector3.UnitZ, wireRings: 0, wireSides: 1);
        }
    }

    private static void RodAndNut(MeshBuilder b)
    {
        // Washer, then the jam nut inside the eye.
        b.Lathe(Frame.AlongY, [(Sl24.RodRadius, 90), (26, 90), (26, Sl24.NutStart), (Sl24.RodRadius, Sl24.NutStart)], 32, PartGroup.Nut);
        var (hex, hexNormals) = MeshBuilder.Polygon(6, Sl24.NutRadius, 1 / 12f);
        b.Loft(Frame.AlongY, hex, hexNormals, [(Sl24.NutStart, 3), (93.5f, 0), (126.5f, 0), (Sl24.NutEnd, 3)],
            sharp: true, PartGroup.Nut, capStart: true, capEnd: true);

        // Threaded tail: a rounded thread as a helical ridge on the surface.
        float y0 = Sl24.NutEnd, length = Sl24.RodEnd - y0, turns = length / Sl24.ThreadPitch;
        b.Surface(28, (int)(turns * 8),
            (u, v) =>
            {
                var a = u * MathF.Tau;
                var r = 14.2f + 0.8f * MathF.Cos(MathF.Tau * (turns * v - u));
                return new Vector3(r * MathF.Sin(a), y0 + length * v, r * MathF.Cos(a));
            },
            (_, v) => new Vector3(0, y0 + length * v, 0), PartGroup.Rod);
        b.Lathe(Frame.AlongY, [(13.4f, Sl24.RodEnd), (0, Sl24.RodEnd)], 28, PartGroup.Rod);
    }

    private static void Eye(MeshBuilder b)
    {
        b.Tube(Sl24.EyePath(128), Sl24.EyeTube, 16, closed: true, PartGroup.Eye, Vector3.UnitZ);
        // Hub where the rod passes through the eye's top bar.
        b.Lathe(Frame.AlongY, [(0, Sl24.HubStart), (22, Sl24.HubStart), (Sl24.HubRadius, 62), (Sl24.HubRadius, 88), (22, Sl24.HubEnd), (0, Sl24.HubEnd)], 32, PartGroup.Eye);
    }
}
