using SkiaSharp;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarLyrics;

// Only the development tests link this partial. Rebuild the resource after
// changes to glyph geometry, blur radii or light balance using:
// dotnet run --project tests -c Release -- --bake-start src/Taskbar/StartMasks.br
internal sealed partial class StartWash
{
    internal static void BakeMasks(Stream output)
    {
        using var wash = new StartWash(new SungGlow());
        for (int step = 0; step <= Steps; step++)
        {
            double level = (double)step / Steps;
            Write(5, 8, SungGlow.FarRadius(level));
            Write(3, 7.5, SungGlow.NearRadius(level));
            Write(GlyphGlow.Stroke, (15 - GlyphGlow.Stroke) / 2, GlyphGlow.At(level, true).Radius);
        }

        unsafe void Write(double width, double ringRadius, double blur)
        {
            using var mask = wash.Mask(width, ringRadius, blur);
            output.Write(new ReadOnlySpan<byte>((void*)mask.GetPixels(), Size * Size));
        }
    }

    internal static void CheckMasks()
    {
        using var expected = new MemoryStream();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        BakeMasks(expected);
        double bake = timer.Elapsed.TotalMilliseconds;
        using var wash = new StartWash(new SungGlow());
        timer.Restart();
        wash.LoadMasks();
        double load = timer.Elapsed.TotalMilliseconds;
        int offset = 0;
        for (int i = 0; i <= Steps; i++)
        {
            Check(wash.far[i]!);
            Check(wash.near[i]!);
            Check(wash.pulse[i]!);
        }
        Console.WriteLine($"OK {offset} alpha pixels, generate {bake:F2}ms vs load {load:F2}ms");

        unsafe void Check(SKBitmap mask)
        {
            var data = new ReadOnlySpan<byte>((void*)mask.GetPixels(), Size * Size);
            if (!data.SequenceEqual(expected.GetBuffer().AsSpan(offset, data.Length)))
                throw new Exception("Stale Start masks. Regenerate with --bake-start.");
            offset += data.Length;
        }
    }

    readonly int[] pixels = new int[Size * Size];
    void RenderAlpha(DrawingVisual visual)
    {
        var image = new RenderTargetBitmap(Size, Size, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        image.Render(visual);
        image.CopyPixels(pixels, 4 * Size, 0);
    }

    // Distribute more of the inner light across the pane, keeping the
    // same peak on the stroke and the same independent WPF halo outside.
    void DrawInterior(SKBitmap mask, double width, double radius)
    {
        using var canvas = new SKCanvas(mask);
        canvas.Scale(Scale);
        canvas.Translate(-Bounds.Left, -Bounds.Top);
        using var outline = new SKRoundRect(Outline, Corner, Corner);
        canvas.ClipRoundRect(outline);
        using var stroke = new SKPaint
        {
            Style = SKPaintStyle.Stroke, BlendMode = SKBlendMode.Src, StrokeJoin = SKStrokeJoin.Round
        };
        double variance = radius * radius / 9 + width * width / 12;
        double peak = width / Math.Sqrt(2 * Math.PI * variance);
        double spread = Math.Min(variance, 1.2 * 1.2);
        for (int n = (int)Math.Ceiling(Half * Scale / 2); n > 0; n--)
        {
            double d = (n - .5) / Scale;
            double a = peak * (.38 + .18 * Math.Exp(-d * d / (2 * spread)));
            stroke.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * a));
            stroke.StrokeWidth = 2f * n / Scale;
            canvas.DrawPath(Glyph, stroke);
        }
    }

    unsafe SKBitmap Mask(double width, double ringRadius, double blur)
    {
        var center = new Point(-Bounds.Left, -Bounds.Top);
        var pen = new Pen(Brushes.White, width);
        var icon = new DrawingVisual { Effect = SungGlow.Blur(blur) };
        using (var dc = icon.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(center.X, center.Y));
            dc.DrawRoundedRectangle(null, pen, new Rect(-Half, -Half, 2 * Half, 2 * Half), Corner, Corner);
            dc.DrawLine(pen, new Point(-Half, 0), new Point(Half, 0));
            dc.DrawLine(pen, new Point(0, -Half), new Point(0, Half));
            dc.Pop();
        }
        RenderAlpha(icon);
        // Share the ring's light budget across the longer frame and dividers.
        double total = 0;
        foreach (int pixel in pixels) total += pixel >>> 24;
        double ring = 2 * Math.PI * ringRadius * width * Scale * Scale * 255;
        double factor = Math.Min(1, ring / Math.Max(1, total));
        var mask = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Alpha8, SKAlphaType.Premul));
        byte* dst = (byte*)mask.GetPixels();
        for (int i = 0; i < pixels.Length; i++)
            dst[i] = (byte)Math.Round((pixels[i] >>> 24) * factor);
        DrawInterior(mask, width, blur);
        return mask;
    }
}
