using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

// Only the halo is filtered. Keep fractional coverage until the two Gaussian
// layers are composited, then quantize once for the layered Win32 bitmap.
internal sealed partial class LyricGlow : GlowRaster
{
    readonly float[] coverage;
    readonly Vector3[] colors;
    readonly float[] fadeX;
    static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    internal unsafe LyricGlow(SKBitmap mask, float scale)
        : base(mask.Width, mask.Height, (int)Math.Ceiling(3.5 * SungGlow.FarRadius(1) * scale / 3))
    {
        coverage = new float[source.Length];
        colors = new Vector3[width];
        fadeX = new float[width];
        first = mask.Height;
        last = -1;
        byte* data = (byte*)mask.GetPixels();
        for (int y = 0; y < mask.Height; y++)
        for (int x = 0; x < mask.Width; x++)
        {
            byte a = data[y * mask.RowBytes + x];
            if (a == 0) continue;
            coverage[y * mask.Width + x] = a / 255f;
            first = Math.Min(first, y);
            last = y;
        }
    }

    internal unsafe void Draw(SKCanvas canvas, float x, float centerY, float scale,
        int inset, float textWidth, SungGlow palette, double fill, double time, double level, double opacity)
    {
        if (first > last || textWidth <= 0) return;
        float left = x - inset - pad, top = centerY - height / 2f;
        int stride = width - 2 * pad;
        float edge = (float)Math.Clamp(1.06 * fill - .06, 0, 1);
        int count = Math.Min(stride, inset + (int)Math.Ceiling((edge + .06f) * textWidth));
        var m = canvas.TotalMatrix;
        var clip = canvas.DeviceClipBounds;
        // Feather against the actual window, not the glyph atlas. A line
        // can be offset vertically or scaled during its exit transition.
        float span = 8 * scale;
        for (int i = 0; i < width; i++)
        {
            float u = (i + .5f - pad - inset) / textWidth;
            var tint = palette.Tint(Math.Clamp(u, 0, edge), time, level, false);
            float px = (left + i + .5f) * m.ScaleX + m.TransX;
            fadeX[i] = Feather(Math.Min(px - clip.Left, clip.Right - px) - .5f, span);
            colors[i] = new Vector3(tint.B, tint.G, tint.R) / 255f;
            int col = i - pad;
            if ((uint)col >= count) continue;
            float a = tint.A * (float)opacity * Math.Clamp(1 - (u - edge) / .06f, 0, 1);
            for (int j = first * stride + col; j <= last * stride + col; j += stride)
                source[j] = coverage[j] * a;
        }
        Blur(near, (float)SungGlow.NearRadius(level) * scale / 3, count);
        int reach = Blur(far, (float)SungGlow.FarRadius(level) * scale / 3, count);

        uint* pixels = (uint*)tile.GetPixels();
        new Span<uint>(pixels, width * height).Clear();
        for (int j = first + pad - reach; j <= last + pad + reach; j++)
        {
            float py = (top + j + .5f) * m.ScaleY + m.TransY;
            float fy = Feather(Math.Min(py - clip.Top, clip.Bottom - py) - .5f, span);
            if (fy <= 0) continue;
            int offset = j * width;
            for (int i = pad - reach; i < pad + count + reach; i++)
            {
                int p = offset + i;
                float a = (near[p] + far[p] * (1 - near[p] / 255f)) * fy * fadeX[i];
                if (a <= 0) continue;
                pixels[p] = Pack(colors[i] * a, a, i, j);
            }
        }
        tile.NotifyPixelsChanged();
        canvas.DrawBitmap(tile, left, top, Linear);
    }
}
