using System.Collections.Immutable;
using Proof.Domain;
using SkiaSharp;

namespace Proof.Controls;

/// <summary>Theme role colours for one frame, converted from the viewport's brush properties on the UI thread.</summary>
internal sealed record PartInk(SKColor Line, SKColor Ground, SKColor Accent, SKColor OnAccent, SKColor Bad, SKColor Muted,
    SKColor RampLow, SKColor RampMid, SKColor RampHigh);

/// <summary>Everything one frame draws. Built on the UI thread and handed to the render thread whole.</summary>
internal sealed record PartFrame(
    PartInk Ink, Pose Pose, ViewMode Mode, ViewMode DrawMode, float Cut, bool Scanning, double Load,
    ImmutableArray<PointStatus> Status, int Selected, int Hover, StressField Field,
    (float X, float Y)? Lens, float LensR, double Pulse, float Ui);

/// <summary>
/// Draws the part viewport: the wireframe or stress model under a scan line, the X-ray loupe over the photo, the
/// inspection anchors, the peak-stress callout and the axis triad. A port of the prototype's draw() and drawModel().
/// Paints are created once and reused; nothing here allocates Skia objects per frame except paths.
/// </summary>
internal sealed class PartRenderer : IDisposable
{
    public const float W = 779, H = 1092;
    private static readonly AnchorGeometry Geo = AnchorGeometry.Shared;

    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKFont _font;
    // Edge segments per (stress bucket, depth band), as point pairs for DrawPoints(Lines): no path rebuilds per frame.
    private readonly List<SKPoint>[] _lines = Enumerable.Range(0, 13 * 3).Select(_ => new List<SKPoint>()).ToArray();

    public PartRenderer()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "SpaceMono_Regular.ttf");
        _font = new SKFont(File.Exists(file) ? SKTypeface.FromFile(file) : SKTypeface.Default, 10);
    }

    /// <summary>Screen positions of the anchors in the last drawn frame, for picking.</summary>
    public (float X, float Y)[] AnchorPx { get; private set; } = [];

    /// <param name="gpu">The GPU layer underneath has drawn the ground, the grid and the model: draw only the marks that sit on top.</param>
    public void Render(SKCanvas canvas, PartFrame f, bool gpu = false)
    {
        _font.Size = MathF.Round(10 * f.Ui);
        // No Clear: SKCanvasElement draws on the window's own canvas, and clearing would erase the photo beneath.
        if (f.Cut > 0.5f)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(0, 0, W, f.Cut));
            if (!gpu)
            {
                _fill.Color = f.Ink.Ground;
                canvas.DrawRect(0, 0, W, f.Cut, _fill);
                DrawGrid(canvas, new SKRect(0, 0, W, H), 40, f.Ink.Line.WithAlpha(12));
            }
            DrawModel(canvas, f, lite: false, lines: !gpu);
            canvas.Restore();
        }
        if (!f.Scanning && f.Mode == ViewMode.Photo && f.Lens is { } lz) DrawLoupe(canvas, f, lz.X, lz.Y, gpu);
        if (f.Scanning && f.Cut > 0 && f.Cut < H) DrawScanLine(canvas, f);
    }

    private void DrawGrid(SKCanvas canvas, SKRect r, float step, SKColor color)
    {
        _stroke.Color = color; _stroke.StrokeWidth = 1;
        for (var x = MathF.Floor(r.Left / step) * step + 0.5f; x < r.Right; x += step) canvas.DrawLine(x, r.Top, x, r.Bottom, _stroke);
        for (var y = MathF.Floor(r.Top / step) * step + 0.5f; y < r.Bottom; y += step) canvas.DrawLine(r.Left, y, r.Right, y, _stroke);
    }

    private void DrawLoupe(SKCanvas canvas, PartFrame f, float x, float y, bool gpu)
    {
        var r = f.LensR;
        if (!gpu)
        {
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(new SKRect(x - r, y - r, x + r, y + r), r, r), antialias: true);
        _fill.Color = f.Ink.Ground.WithAlpha(240);
        canvas.DrawRect(x - r, y - r, r * 2, r * 2, _fill);
        DrawGrid(canvas, new SKRect(x - r, y - r, x + r, y + r), 20, f.Ink.Line.WithAlpha(15));
        DrawModel(canvas, f, lite: true);
        canvas.Restore();
        }

        var u = f.Ui;
        _stroke.Color = f.Ink.Accent; _stroke.StrokeWidth = 1.5f * u;
        canvas.DrawCircle(x, y, r, _stroke);
        _stroke.StrokeWidth = u;
        for (var k = 0; k < 24; k++)
        {
            var a = k / 24f * MathF.PI * 2; var l = (k % 6 == 0 ? 10 : 5) * u;
            canvas.DrawLine(x + MathF.Cos(a) * r, y + MathF.Sin(a) * r, x + MathF.Cos(a) * (r + l), y + MathF.Sin(a) * (r + l), _stroke);
        }
        canvas.DrawLine(x - 7 * u, y, x + 7 * u, y, _stroke);
        canvas.DrawLine(x, y - 7 * u, x, y + 7 * u, _stroke);
        _fill.Color = f.Ink.Accent;
        Text(canvas, $"X-RAY · {Math.Round(r * 2 / Camera.Scale)} mm", x + r * 0.72f, y + r * 0.92f);
    }

    private void DrawScanLine(SKCanvas canvas, PartFrame f)
    {
        using var glow = SKShader.CreateLinearGradient(new SKPoint(0, f.Cut - 60), new SKPoint(0, f.Cut),
            [f.Ink.Accent.WithAlpha(0), f.Ink.Accent.WithAlpha(71)], SKShaderTileMode.Clamp);
        _fill.Shader = glow;
        canvas.DrawRect(0, f.Cut - 60, W, 60, _fill);
        _fill.Shader = null;
        _fill.Color = f.Ink.Accent;
        canvas.DrawRect(0, f.Cut - 1, W, 2, _fill);
        var label = $"SCAN {Math.Round(f.Cut / H * 100)}% · VECTORIZING";
        Text(canvas, label, W - 24 - _font.MeasureText(label), f.Cut - 8 * f.Ui);
    }

    private SKColor Ramp(PartInk ink, int bucket)
    {
        if (bucket >= 10) return ink.Bad;
        var u = bucket / 10f;
        (float At, SKColor C)[] stops = [(0, ink.RampLow), (0.3f, ink.RampMid), (0.55f, ink.Line), (0.78f, Mix(ink.Line, ink.RampHigh, 0.5f)), (1, ink.RampHigh)];
        var k = 1;
        while (k < stops.Length - 1 && stops[k].At < u) k++;
        var t = (u - stops[k - 1].At) / (stops[k].At - stops[k - 1].At);
        return Mix(stops[k - 1].C, stops[k].C, t);
    }

    private static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t));

    private void DrawModel(SKCanvas canvas, PartFrame f, bool lite, bool lines = true)
    {
        var stress = !lite && f.DrawMode == ViewMode.Stress;
        var cam = new Camera(lite ? Pose.Home : f.Pose, stress ? (float)(f.Load / 140 * 0.1) : 0);
        if (lines)
        {
            foreach (var l in _lines) l.Clear();
            var e = Geo.Edges;
            for (var i = 0; i < Geo.Count; i++)
            {
                var o = i * 7;
                var a = cam.Project(e[o], e[o + 1], e[o + 2]);
                var b = cam.Project(e[o + 3], e[o + 4], e[o + 5]);
                var bucket = stress ? Camera.Bucket(f.Field.Field[i], f.Load) : 0;
                var list = _lines[bucket * 3 + Camera.Band((a.Z + b.Z) / 2)];
                list.Add(new SKPoint(a.X, a.Y)); list.Add(new SKPoint(b.X, b.Y));
            }
            float[] alphas = stress ? [1, 0.72f, 0.42f] : [0.9f, 0.55f, 0.24f];
            for (var key = 0; key < _lines.Length; key++)
            {
                if (_lines[key].Count == 0) continue;
                var pts = _lines[key].ToArray();
                int bucket = key / 3, band = key % 3;
                var color = stress ? Ramp(f.Ink, bucket) : f.Ink.Line;
                var pulse = stress && bucket >= 10 ? f.Pulse : 1;
                if (stress && bucket >= 8)
                {
                    _stroke.Color = color.WithAlpha((byte)(255 * 0.16 * (bucket >= 10 ? f.Pulse : 1))); _stroke.StrokeWidth = 5;
                    canvas.DrawPoints(SKPointMode.Lines, pts, _stroke);
                }
                _stroke.Color = color.WithAlpha((byte)(255 * alphas[band] * pulse));
                _stroke.StrokeWidth = (stress ? 1.3f : 1) * Math.Min(1.6f, f.Ui);
                canvas.DrawPoints(SKPointMode.Lines, pts, _stroke);
            }
        }
        if (lite) return;

        if (!f.Status.IsDefaultOrEmpty) DrawAnchors(canvas, f, cam);
        if (stress) DrawPeak(canvas, f, cam);
        DrawTriad(canvas, f, cam, stress);
    }

    private void DrawAnchors(SKCanvas canvas, PartFrame f, Camera cam)
    {
        var px = new (float X, float Y)[Camera.Anchors.Length];
        for (var i = 0; i < Camera.Anchors.Length; i++)
        {
            var (ax, ay, az) = Camera.Anchors[i];
            var (x, y, _) = cam.Project(ax, ay, az);
            px[i] = (x, y);
            var s = f.Status[i]; var sel = i == f.Selected;
            var u = f.Ui; float R = 14 * u, T = 6 * u;
            _stroke.Color = sel || s == PointStatus.Fail || i == f.Hover ? f.Ink.Accent : f.Ink.Line;
            _stroke.StrokeWidth = (sel ? 2 : 1) * u;
            canvas.DrawCircle(x, y, R, _stroke);
            _stroke.StrokeWidth = u;
            canvas.DrawLine(x, y - R - T, x, y - R, _stroke); canvas.DrawLine(x, y + R, x, y + R + T, _stroke);
            canvas.DrawLine(x - R - T, y, x - R, y, _stroke); canvas.DrawLine(x + R, y, x + R + T, y, _stroke);
            if (s != PointStatus.Open) { _fill.Color = s == PointStatus.Pass ? f.Ink.Line : f.Ink.Bad; canvas.DrawCircle(x, y, 3 * u, _fill); }

            var label = $"{i + 1:00} {s.ToString().ToUpperInvariant()}";
            var tw = _font.MeasureText(label) + 10 * u;
            _fill.Color = sel ? f.Ink.Accent : f.Ink.Ground.WithAlpha(217);
            canvas.DrawRect(x + R + 10 * u, y - 8 * u, tw, 16 * u, _fill);
            _fill.Color = sel ? f.Ink.OnAccent : s == PointStatus.Fail ? f.Ink.Accent : f.Ink.Line;
            Text(canvas, label, x + R + 15 * u, y + 4 * u);
        }
        AnchorPx = px;
    }

    private void DrawPeak(SKCanvas canvas, PartFrame f, Camera cam)
    {
        var (x, y, _) = cam.Project(f.Field.Peak.X, f.Field.Peak.Y, f.Field.Peak.Z);
        _stroke.Color = f.Ink.Accent; _stroke.StrokeWidth = 1;
        canvas.DrawPoints(SKPointMode.Polygon, [new(x, y - 7), new(x + 7, y), new(x, y + 7), new(x - 7, y), new(x, y - 7)], _stroke);
        var u = f.Ui; var lx = x - 190 * Math.Min(1.4f, u);
        canvas.DrawPoints(SKPointMode.Polygon, [new(x - 8, y), new(x - 70, y + 50), new(lx, y + 50)], _stroke);
        _fill.Color = f.Ink.Accent;
        Text(canvas, $"σMAX {Math.Round(f.Field.PeakMPa(f.Load))} MPa", lx, y + 50 - 6 * u);
        _fill.Color = f.Ink.Line;
        Text(canvas, f.Field.PeakName, lx, y + 50 + 14 * u);
    }

    private void DrawTriad(SKCanvas canvas, PartFrame f, Camera cam, bool stress)
    {
        // Bottom-left of the frame: clear of the serial chip (top-left), the mode chip (top-right) and the stress legend (bottom-right).
        var u = f.Ui; float ox = 56 * u, oy = H - 84 * u;
        (float X, float Y, float Z, string L)[] axes = [(1, 0, 0, "X"), (0, 1, 0, "Y"), (0, 0, 1, "Z")];
        for (var i = 0; i < 3; i++)
        {
            var (x, y) = cam.Axis(axes[i].X, axes[i].Y, axes[i].Z);
            var c = i == 1 ? f.Ink.Accent : f.Ink.Muted;
            _stroke.Color = c; _stroke.StrokeWidth = 1;
            canvas.DrawLine(ox, oy, ox + x * 24 * u, oy + y * 24 * u, _stroke);
            _fill.Color = c;
            Text(canvas, axes[i].L, ox + x * 31 * u - 3 * u, oy + y * 31 * u + 4 * u);
        }
        _fill.Color = f.Ink.Muted;
        Text(canvas, $"{(stress ? "FEA PREVIEW" : "WIREFRAME")} · {Geo.Count:N0} EDGES", 24 * u, H - 28 * u);
    }

    private void Text(SKCanvas canvas, string text, float x, float y) => canvas.DrawText(text, x, y, SKTextAlign.Left, _font, _fill);

    public void Dispose()
    {
        _stroke.Dispose(); _fill.Dispose(); _font.Dispose();
    }
}
