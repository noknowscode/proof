namespace Proof.Domain;

/// <summary>
/// The part viewport's camera, ported from the prototype (PI_CAM, PI_HOME, pr()): yaw about Y, pitch about X, roll
/// about Z, then a perspective divide. Coordinates come out in the 779 × 1092 photo frame, so the wireframe at the home
/// pose lines up with the photo and the X-ray loupe shows the part's insides where the photo shows its outside.
/// </summary>
public readonly record struct Pose(double Yaw, double Pitch, double Roll)
{
    public static readonly Pose Home = new(0.339, 0.542, -0.598);
    public const double PitchLimit = 1.45;

    /// <summary>Turns by a drag delta in radians; pitch stops short of flipping over.</summary>
    public Pose Rotate(double dYaw, double dPitch) =>
        this with { Yaw = Yaw + dYaw, Pitch = Math.Clamp(Pitch + dPitch, -PitchLimit, PitchLimit) };
}

public readonly struct Camera
{
    public const float F = 600, Scale = 3.416f, Cx = 390.4f, Cy = 520.6f;
    /// <summary>The eight inspection points on the model, in model units (PI_ANCHORS).</summary>
    public static readonly (float X, float Y, float Z)[] Anchors =
        [(40, -40, 37), (-40, -40, 37), (40, 40, 37), (-40, 40, 37), (58, -5, 38), (14, 27, 32), (0, 110, 28), (0, -112, 27)];

    private readonly float _cy, _sy, _cp, _sp, _cr, _sr, _stretch;

    /// <param name="stretch">Stress-mode deformation: parts beyond ±55 along Y move apart by this fraction.</param>
    public Camera(Pose pose, float stretch = 0)
    {
        _cy = (float)Math.Cos(pose.Yaw); _sy = (float)Math.Sin(pose.Yaw);
        _cp = (float)Math.Cos(pose.Pitch); _sp = (float)Math.Sin(pose.Pitch);
        _cr = (float)Math.Cos(pose.Roll); _sr = (float)Math.Sin(pose.Roll);
        _stretch = stretch;
    }

    /// <summary>Projects a model point to the photo frame. Z is depth toward the viewer (larger is nearer).</summary>
    public (float X, float Y, float Z) Project(float x, float y, float z)
    {
        if (_stretch != 0) { var ay = Math.Abs(y); if (ay > 55) y += Math.Sign(y) * (ay - 55) * _stretch; }
        var x1 = x * _cy + z * _sy; var z1 = -x * _sy + z * _cy;
        var y2 = y * _cp - z1 * _sp; var z2 = y * _sp + z1 * _cp;
        var x3 = x1 * _cr - y2 * _sr; var y3 = x1 * _sr + y2 * _cr;
        var k = F / Math.Max(80, F - z2);
        return (Cx + x3 * k * Scale, Cy + y3 * k * Scale, z2);
    }

    /// <summary>A unit axis turned by the pose, without perspective (the axis triad).</summary>
    public (float X, float Y) Axis(float x, float y, float z)
    {
        var x1 = x * _cy + z * _sy; var z1 = -x * _sy + z * _cy;
        var y2 = y * _cp - z1 * _sp;
        return (x1 * _cr - y2 * _sr, x1 * _sr + y2 * _cr);
    }

    /// <summary>Depth band for an edge midpoint: 0 near, 1 middle, 2 far (alpha falls off with depth).</summary>
    public static int Band(float z) => z > 20 ? 0 : z > -25 ? 1 : 2;

    /// <summary>Stress colour bucket 0..12 for a relative stress at a load; 10 and above is past yield over 1.5.</summary>
    public static int Bucket(float stress, double loadKn) =>
        Math.Min(12, (int)Math.Floor(stress * loadKn * 1.5 / Catalog.YieldMPa * 10));
}
