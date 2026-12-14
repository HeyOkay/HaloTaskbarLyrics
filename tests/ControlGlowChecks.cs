using SkiaSharp;

namespace TaskbarLyrics;

internal static class ControlGlowChecks
{
    internal static void Run()
    {
        var palette = new SungGlow
        {
            Accent = System.Windows.Media.Colors.HotPink,
            Secondary = System.Windows.Media.Colors.Plum
        };
        using var wash = new StartWash(palette);
        wash.LoadMasks();
        using var ring = new ControlGlow();
        using var bar = new ControlGlow();
        using var icon = new ControlGlow();
        using var pen = new SKPaint { Color = SKColors.White, IsAntialias = true };
        SKBitmap? tile = null;
        try
        {
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f, 3f, 1f })
            {
                int w = (int)(160 * scale), h = (int)(48 * scale);
                using var bitmap = new SKBitmap(w, h);
                using var canvas = new SKCanvas(bitmap);
                var color = new SKColor(232, 123, 237);
                int margin = (int)(4 * scale);
                SKColor[] Paint(double level)
                {
                    canvas.Clear(SKColors.Transparent);
                    canvas.Save();
                    canvas.Translate(24 * scale, h / 2);
                    canvas.Scale(scale);
                    var pulse = GlyphGlow.At(level, true, level);
                    double halo = GlyphGlow.HaloOpacity(level, .45);
                    ring.Accent(canvas, palette, -7.5f, 0, 15, GlyphGlow.Stroke, true, true, 1, level,
                        halo, color, pulse.Opacity * halo, pulse.Radius);
                    canvas.Translate(48, 0);
                    ring.Accent(canvas, palette, -16, 0, 32, GlyphGlow.Stroke, true, false, 1, level,
                        halo, color, pulse.Opacity * halo, pulse.Radius);
                    bar.Accent(canvas, palette, 30, -10, 52, GlyphGlow.Stroke, false, false, 1, level,
                        halo, color, pulse.Opacity * halo, pulse.Radius);
                    icon.Begin(canvas, new SKRect(35, 3, 45, 13)).DrawCircle(40, 8, 5, pen);
                    icon.Shadow(canvas, color, pulse.Opacity, pulse.Radius);
                    canvas.Restore();
                    canvas.Flush();
                    return bitmap.Pixels;
                }
                var quiet = Paint(.15);
                var loud = Paint(1);
                ring.Clear();
                bar.Clear();
                icon.Clear();
                if (!quiet.AsSpan().SequenceEqual(Paint(.15)) || loud.Sum(c => c.Alpha) <= quiet.Sum(c => c.Alpha))
                    throw new Exception($"Unstable or nonreactive control glow at {scale}");
                if (loud.Take(w).Concat(loud.TakeLast(w)).Any(c => c.Alpha != 0) || !loud.Any(c => c.Alpha == 1))
                    throw new Exception($"Control halo clipped at {scale}");

                void Start(double level)
                {
                    canvas.Clear(SKColors.Black);
                    canvas.Save();
                    canvas.ClipRect(new SKRect(0, margin, h, h - margin));
                    canvas.Translate(h / 2f, h / 2f);
                    canvas.Scale(scale);
                    wash.UpdateSmooth(level, 1);
                    wash.DrawSmooth(canvas, ref tile, 1, GlyphGlow.At(level, true, level), color);
                    canvas.Restore();
                    canvas.Flush();
                }
                Start(.15);
                var idle = bitmap.Pixels;
                Start(1);
                if (bitmap.GetPixel(h / 2, margin).Red != 0 ||
                    bitmap.GetPixel(h / 2, h - margin - 1).Red != 0 ||
                    bitmap.GetPixel(h / 2, h / 2).Red <= idle[h / 2 * w + h / 2].Red)
                    throw new Exception($"Start divider or sampling margin at {scale}");
                Start(.15);
                if (!idle.AsSpan().SequenceEqual(bitmap.Pixels))
                    throw new Exception($"Start glow changed on identical input at {scale}");
            }
        }
        finally { tile?.Dispose(); }
        Console.WriteLine("OK glow clipping, repeatability and pulse on Start, rings, icons and progress at 100–300%");
    }
}
