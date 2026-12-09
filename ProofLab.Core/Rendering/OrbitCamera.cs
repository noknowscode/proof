using System.Numerics;

namespace ProofLab.Core.Rendering;

/// <summary>
/// An orbit camera over the bench (Z up, millimetres). Immutable: every gesture returns a new camera, so the UI
/// thread can hand one to the render thread without locks.
/// </summary>
public sealed record OrbitCamera(Vector3 Target, float Yaw, float Pitch, float Distance)
{
    public const float FovY = 32f * MathF.PI / 180f, Near = 20f, Far = 8000f;

    /// <summary>
    /// Proof's hero pose, the one its product photo was taken from: looking down across the housing, cable running off
    /// to the upper left and the eye to the lower right, close enough that the cover plate fills the middle of the stage.
    /// </summary>
    public static OrbitCamera Home { get; } = new(new Vector3(0, 20, 8), 58f * MathF.PI / 180f, 50f * MathF.PI / 180f, 560f);

    /// <summary>The home view, pulled back a little on a narrow viewport so the housing keeps its margins.</summary>
    public static OrbitCamera HomeFor(float aspect) => Home with { Distance = Home.Distance * MathF.Max(1f, 0.9f / MathF.Max(aspect, 0.3f)) };

    public Vector3 Position => Target + Distance * new Vector3(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitZ);

    public static Matrix4x4 Projection(float aspect) => Matrix4x4.CreatePerspectiveFieldOfView(FovY, MathF.Max(aspect, 0.01f), Near, Far);

    public OrbitCamera Orbit(float dYaw, float dPitch) =>
        this with { Yaw = Yaw + dYaw, Pitch = Math.Clamp(Pitch + dPitch, 4f * MathF.PI / 180f, 88f * MathF.PI / 180f) };

    public OrbitCamera Zoom(float factor) => this with { Distance = Math.Clamp(Distance * factor, 160f, 2600f) };

    /// <summary>Pans in the view plane by a fraction of the viewport height.</summary>
    public OrbitCamera Pan(float dx, float dy)
    {
        Matrix4x4.Invert(View, out var world);
        var right = new Vector3(world.M11, world.M12, world.M13);
        var up = new Vector3(world.M21, world.M22, world.M23);
        var scale = 2 * Distance * MathF.Tan(FovY / 2);
        var target = Target - right * dx * scale + up * dy * scale;
        return this with { Target = Vector3.Clamp(target, new Vector3(-200, -520, -40), new Vector3(200, 420, 120)) };
    }

    public OrbitCamera Focus(Vector3 point) => this with { Target = point, Distance = MathF.Min(Distance, 520f) };

    public static OrbitCamera Lerp(OrbitCamera a, OrbitCamera b, float t) => new(
        Vector3.Lerp(a.Target, b.Target, t), a.Yaw + (b.Yaw - a.Yaw) * t, a.Pitch + (b.Pitch - a.Pitch) * t, a.Distance + (b.Distance - a.Distance) * t);

    /// <summary>The world ray through a point of the viewport given in [0,1]² (origin top-left).</summary>
    public (Vector3 Origin, Vector3 Direction) Ray(float u, float v, float aspect)
    {
        Matrix4x4.Invert(View * Projection(aspect), out var inverse);
        var near = Vector4.Transform(new Vector4(u * 2 - 1, 1 - v * 2, 0, 1), inverse);
        var far = Vector4.Transform(new Vector4(u * 2 - 1, 1 - v * 2, 1, 1), inverse);
        var a = new Vector3(near.X, near.Y, near.Z) / near.W;
        var b = new Vector3(far.X, far.Y, far.Z) / far.W;
        return (a, Vector3.Normalize(b - a));
    }

    /// <summary>Where a world point lands in the viewport, in [0,1]² (origin top-left); null when it is behind the camera.</summary>
    public Vector2? Project(Vector3 world, float aspect)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), View * Projection(aspect));
        if (clip.W <= 0.001f) return null;
        return new Vector2(clip.X / clip.W * 0.5f + 0.5f, 0.5f - clip.Y / clip.W * 0.5f);
    }
}

public static class Lighting
{
    /// <summary>Black-body colour for a correlated colour temperature (Tanner Helland's fit), linear RGB normalised to max 1.</summary>
    public static Vector3 KelvinToRgb(double kelvin)
    {
        var t = Math.Clamp(kelvin, 1000, 40000) / 100.0;
        double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        static float Linear(double c)
        {
            var s = Math.Clamp(c, 0, 255) / 255.0;
            return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4));
        }
        var rgb = new Vector3(Linear(r), Linear(g), Linear(b));
        return rgb / MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
    }
}
