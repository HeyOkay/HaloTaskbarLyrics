using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

// A retiring lyric is fully sung. Blur its single coverage mask at the
// exact sigma, then apply subpixel movement and opacity before quantizing.
internal sealed partial class LyricDissolve : GlowRaster
{
    static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest);
    readonly float[] fractions;

    internal unsafe LyricDissolve(SKBitmap mask, float scale)
        : base(mask.Width, mask.Height, (int)Math.Ceiling(3.5 * 6 * scale) + 1, dual: false)
    {
        fractions = new float[width];
        first = mask.Height;
        last = -1;
        byte* data = (byte*)mask.GetPixels();
        for (int y = 0; y < mask.Height; y++)
        for (int x = 0; x < mask.Width; x++)
        {
            byte a = data[y * mask.RowBytes + x];
            if (a == 0) continue;
            source[y * mask.Width + x] = a;
            first = Math.Min(first, y);
            last = y;
        }
    }

    internal unsafe void Draw(SKCanvas canvas, float left, float centerY, float sigma,
        SKColor ink, double opacity)
    {
        if (first > last || opacity <= 0) return;
        var m = canvas.TotalMatrix;
        var clip = canvas.DeviceClipBounds;
        // The taskbar uses a physical-pixel canvas with a slight zoom out.
        float x0 = (left - pad) * m.ScaleX + m.TransX;
        float y0 = (centerY - height / 2f) * m.ScaleY + m.TransY;
        int x1 = Math.Max(clip.Left, (int)MathF.Ceiling(x0));
        int y1 = Math.Max(clip.Top, (int)MathF.Ceiling(y0));
        int w = Math.Min(width, Math.Min(clip.Right, (int)MathF.Floor(x0 + width * m.ScaleX)) - x1);
        int h = Math.Min(height, Math.Min(clip.Bottom, (int)MathF.Floor(y0 + height * m.ScaleY)) - y1);
        if (w <= 0 || h <= 0) return;
        Blur(near, sigma, width - 2 * pad);
        var rgb = new Vector3(ink.Blue, ink.Green, ink.Red) / 255f;
        float gain = (float)opacity * ink.Alpha / 255f;
        for (int x = 0; x < w; x++)
            fractions[x] = Math.Clamp((x1 + x + .5f - x0) / m.ScaleX - .5f, 0, width - 1);
        uint* pixels = (uint*)tile.GetPixels();
        for (int y = 0; y < h; y++)
        {
            float v = Math.Clamp((y1 + y + .5f - y0) / m.ScaleY - .5f, 0, height - 1);
            int row = Math.Min((int)v, height - 2);
            float fy = v - row;
            for (int x = 0; x < w; x++)
            {
                float u = fractions[x];
                int col = Math.Min((int)u, width - 2);
                float fx = u - col;
                int p = row * width + col;
                float a = near[p] + (near[p + 1] - near[p]) * fx;
                float b = near[p + width] + (near[p + width + 1] - near[p + width]) * fx;
                float alpha = (a + (b - a) * fy) * gain;
                pixels[y * width + x] = Pack(rgb * alpha, alpha, x1 + x, y1 + y);
            }
        }
        tile.NotifyPixelsChanged();
        canvas.Save();
        canvas.ResetMatrix();
        canvas.DrawBitmap(tile, SKRect.Create(w, h), SKRect.Create(x1, y1, w, h), Nearest);
        canvas.Restore();
    }
}
