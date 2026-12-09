using SkiaSharp;

namespace ProofLab.Rendering;

/// <summary>
/// Draws the engraved ID plate (model, serial, rating, barcode) as an 8-bit height map. The shaders turn it into
/// engraving on the cover: bare metal where the map is white, with normals from its gradient.
/// </summary>
internal static class MarkPlate
{
    public const uint Width = 512, Height = 256;

    public static byte[] Draw(string serial)
    {
        using var bitmap = new SKBitmap(new SKImageInfo((int)Width, (int)Height, SKColorType.Gray8, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        if (serial.Length == 0) return bitmap.Bytes;

        using var blur = SKImageFilter.CreateBlur(0.9f, 0.9f);
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true, ImageFilter = blur };
        using var stroke = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3, ImageFilter = blur };
        using var bold = Font("Archivo_ExtraBold.ttf", 78);
        using var mono = Font("SpaceMono_Bold.ttf", 62);
        using var small = Font("SpaceMono_Regular.ttf", 22);

        canvas.DrawRoundRect(new SKRect(8, 8, Width - 8, Height - 8), 14, 14, stroke);
        canvas.DrawText("SL24", 30, 92, SKTextAlign.Left, bold, fill);
        canvas.DrawText("KINETIC ANCHOR", 32, 124, SKTextAlign.Left, small, fill);
        canvas.DrawText("WLL 8.0 t", Width - 30, 124, SKTextAlign.Right, small, fill);
        canvas.DrawText(serial, 28, 218, SKTextAlign.Left, mono, fill);

        // Barcode derived from the serial, so each unit's plate differs.
        var x = 262f;
        var hash = 17u;
        foreach (var c in serial) hash = hash * 31 + c;
        for (var i = 0; i < 26 && x < Width - 34; i++)
        {
            var w = 3 + (hash >> (i % 28) & 3) * 2;
            if ((hash >> (i + 3) % 30 & 1) == 0 || i % 5 == 0) canvas.DrawRect(x, 34, w, 62, fill);
            x += w + 4;
        }
        return bitmap.Bytes;
    }

    private static SKFont Font(string file, float size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", file);
        return new SKFont(File.Exists(path) ? SKTypeface.FromFile(path) : SKTypeface.Default, size);
    }
}
