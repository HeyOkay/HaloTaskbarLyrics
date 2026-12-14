using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

// Reuse a small alpha canvas per control. Transforms are baked into the mask
// so the blur, edge fade and dither all stay on the physical pixel grid.
internal sealed partial class ControlGlow : IDisposable
{
    readonly SKPaint white = new() { Color = SKColors.White, IsAntialias = true };
    SKBitmap? mask;
    SKCanvas? raster;
    GlowRaster buffer = null!;
    float[]? pulse;
    Vector3[] tint = [];
    int left, top, columns, rows;
    float scale;
    static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest);

    internal SKCanvas Begin(SKCanvas canvas, SKRect bounds, bool layered = false)
    {
        var m = canvas.TotalMatrix;
        scale = m.ScaleX;
        int pad = (int)Math.Ceiling((layered ? 28 : 10) * scale);
        int x = (int)MathF.Floor(bounds.Left * scale + m.TransX) - 1;
        int y = (int)MathF.Floor(bounds.Top * scale + m.TransY) - 1;
        columns = (int)MathF.Ceiling(bounds.Right * scale + m.TransX) - x + 1;
        rows = (int)MathF.Ceiling(bounds.Bottom * scale + m.TransY) - y + 1;
        if (mask == null || mask.Width < columns || mask.Height < rows || buffer.pad < pad)
        {
            int w = (Math.Max(columns, mask?.Width ?? 0) + 15) & ~15;
            int h = (Math.Max(rows, mask?.Height ?? 0) + 15) & ~15;
            int margin = (Math.Max(pad, buffer?.pad ?? 0) + 7) & ~7;
            Clear();
            mask = SmoothInk.Alpha(w, h);
            raster = new SKCanvas(mask);
            buffer = new GlowRaster(w, h, margin);
            tint = new Vector3[buffer.width];
        }
        left = x - buffer.pad;
        top = y - buffer.pad;
        raster!.Clear(SKColors.Transparent);
        raster.ResetMatrix();
        raster.Translate(m.TransX - x, m.TransY - y);
        raster.Scale(scale);
        return raster;
    }

    unsafe void Filter(float[] output, double radius)
    {
        raster!.Flush();
        byte* data = (byte*)mask!.GetPixels();
        buffer.first = rows;
        buffer.last = -1;
        for (int y = 0; y < rows; y++)
        {
            int any = 0;
            for (int x = 0; x < columns; x++)
            {
                byte a = data[y * mask.RowBytes + x];
                any |= a;
                buffer.source[y * mask.Width + x] = a / 255f;
            }
            if (any == 0) continue;
            buffer.first = Math.Min(buffer.first, y);
            buffer.last = y;
        }
        buffer.Blur(output, (float)radius * scale / 3, columns);
    }

    internal void Shadow(SKCanvas canvas, SKColor color, double opacity, double radius)
    {
        if (opacity <= 0 || radius <= 0) return;
        Filter(buffer.near, radius);
        Composite(canvas, color, (float)opacity, 0);
    }

    internal void Accent(SKCanvas canvas, SungGlow palette, float x, float y, float width, float stroke,
        bool ring, bool taskbar, double time, double envelope, double halo, SKColor color,
        double pulseOpacity, double pulseRadius)
    {
        float radius = (width - stroke) / 2;
        var bounds = ring ? SKRect.Create(x - 3, y - width / 2 - 3, width + 6, width + 6)
                          : SKRect.Create(x, y - 3, width, 6);
        var target = Begin(canvas, bounds, true);
        pulse ??= new float[buffer.near.Length];
        void Layer(float weight, float r, float[] dst, double blur)
        {
            target.Clear(SKColors.Transparent);
            if (ring)
            {
                white.Style = SKPaintStyle.Stroke;
                white.StrokeWidth = weight;
                target.DrawCircle(x + width / 2, y, r, white);
            }
            else
            {
                white.Style = SKPaintStyle.Fill;
                target.DrawRoundRect(SKRect.Create(x, y - weight / 2, width, weight), weight / 2, weight / 2, white);
            }
            Filter(dst, blur);
        }
        Layer(5, taskbar ? 8 : radius, buffer.far, SungGlow.FarRadius(envelope));
        Layer(3, taskbar ? 7.5f : radius, buffer.near, SungGlow.NearRadius(envelope));
        Layer(stroke, radius, pulse, pulseRadius);
        float start = x * scale + canvas.TotalMatrix.TransX - left;
        for (int i = 0; i < columns + 2 * buffer.pad; i++)
        {
            var c = palette.Tint(Math.Clamp((i + .5f - start) / (width * scale), 0, 1), time, envelope, true);
            tint[i] = new Vector3(c.B, c.G, c.R) / 255f;
        }
        Composite(canvas, color, (float)pulseOpacity,
            (float)(SungGlow.RingAlpha(envelope) * halo * SungGlow.RingOpacity));
    }

    unsafe void Composite(SKCanvas canvas, SKColor color, float opacity, float wash)
    {
        var clip = canvas.DeviceClipBounds;
        var ink = new Vector3(color.Blue, color.Green, color.Red) / 255f;
        float gain = Math.Clamp(opacity, 0, 1) * color.Alpha;
        var beat = wash > 0 ? pulse! : buffer.near;
        int w = columns + 2 * buffer.pad, h = rows + 2 * buffer.pad;
        uint* pixels = (uint*)buffer.tile.GetPixels();
        for (int y = 0; y < h; y++)
        {
            int py = top + y;
            float fy = GlowRaster.Feather(Math.Min(py - clip.Top, clip.Bottom - 1 - py), 8 * scale);
            for (int x = 0; x < w; x++)
            {
                int p = y * buffer.width + x, px = left + x;
                float a = beat[p] * gain;
                float b = 0;
                if (wash > 0)
                {
                    float close = buffer.near[p] * wash;
                    b = (close + buffer.far[p] * wash * (1 - close / 255)) * (1 - a / 255);
                }
                if (a + b <= 0) { pixels[p] = 0; continue; }
                float fade = fy * GlowRaster.Feather(Math.Min(px - clip.Left, clip.Right - 1 - px), 8 * scale);
                pixels[p] = GlowRaster.Pack((ink * a + tint[x] * b) * fade, (a + b) * fade, px, py);
            }
        }
        buffer.tile.NotifyPixelsChanged();
        canvas.Save();
        canvas.ResetMatrix();
        canvas.DrawBitmap(buffer.tile, SKRect.Create(w, h), SKRect.Create(left, top, w, h), Nearest);
        canvas.Restore();
    }

    internal void Clear()
    {
        raster?.Dispose();
        mask?.Dispose();
        buffer?.Dispose();
        raster = null;
        mask = null;
        buffer = null!;
        tint = [];
        pulse = null;
    }

    public void Dispose() { Clear(); white.Dispose(); }
}
