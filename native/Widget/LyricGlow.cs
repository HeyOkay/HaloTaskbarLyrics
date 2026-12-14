using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace TaskbarLyrics;

// Only the halo is filtered. Keep fractional coverage until the two Gaussian
// layers are composited, then quantize once for the layered Win32 bitmap.
internal sealed partial class LyricGlow : GlowRaster
{
    readonly float[] coverage;
    readonly float[] fadeX;
    static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    internal unsafe LyricGlow(SKBitmap mask, float scale)
        : base(mask.Width, mask.Height, (int)Math.Ceiling(3.5 * SungGlow.FarRadius(1) * scale / 3), 4)
    {
        coverage = new float[mask.Width * mask.Height];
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

    internal static float Freshness(double secondsAfterEnd) => 1 - Feather((float)secondsAfterEnd, .45f);
    internal static float Trail(float fontPixels) => 4 * fontPixels;
    internal static double FadeIn(double age) => Math.Sin(Math.Clamp((age - .42) * 2, 0, 1) * Math.PI / 2);

    internal unsafe void Draw(SKCanvas canvas, float x, float centerY, float scale,
        int inset, float textWidth, SungGlow palette, double fill, double time, double level, double opacity,
        float fresh = 0, float trail = 0, float lineWidth = 0, float partStart = 0)
    {
        if (first > last || textWidth <= 0 || fill <= 0 || opacity <= 0) return;
        float left = x - inset - pad, top = centerY - height / 2f;
        int stride = width - 2 * pad;
        // The tint travels along the entire lyric. Use local coordinates
        // only for the soft cutoff that matches the visible text shader.
        bool wrapped = lineWidth > textWidth;
        double progress = wrapped ? (fill * lineWidth - partStart) / textWidth : fill;
        if (progress <= 0) return;
        float past = (float)Math.Max(0, progress - 1) * textWidth;
        float edge = (float)Math.Clamp(1.06 * progress - .06, 0, 1);
        float hueEdge = wrapped ? (float)Math.Clamp(1.06 * fill - .06, 0, 1) : edge;
        float end = Math.Min(1, edge + .06f);
        int count = edge >= 1 ? stride : Math.Min(stride, inset + (int)Math.Ceiling(end * textWidth));
        // WPF's brush places all eight moving stops within the sung span.
        // The last stop keeps its hue as the leading edge goes transparent.
        Span<Vector4> stops = stackalloc Vector4[SungGlow.Stops];
        for (int k = 0; k < stops.Length; k++)
        {
            var c = palette.Tint((double)hueEdge * k / (stops.Length - 1), time, level, false);
            stops[k] = new(c.B / 255f, c.G / 255f, c.R / 255f, c.A);
        }
        var input = MemoryMarshal.Cast<float, Vector4>(source.AsSpan());
        var m = canvas.TotalMatrix;
        var clip = canvas.DeviceClipBounds;
        // Feather against the actual window, not the glyph atlas. A line
        // can be offset vertically or scaled during its exit transition.
        float span = 8 * scale;
        for (int i = 0; i < width; i++)
        {
            float px = (left + i + .5f) * m.ScaleX + m.TransX;
            fadeX[i] = Feather(Math.Min(px - clip.Left, clip.Right - px) - .5f, span);
            int col = i - pad;
            if ((uint)col >= count) continue;
            float u = Math.Clamp((col + .5f - inset) / textWidth, 0, 1);
            float position = wrapped ? (partStart + u * textWidth) / lineWidth : u;
            float t = hueEdge > 0 ? Math.Min(position / hueEdge, 1) * (stops.Length - 1) : 0;
            int k = Math.Min((int)t, stops.Length - 2);
            var tint = Vector4.Lerp(stops[k], stops[k + 1], t - k);
            float tail = u <= edge ? 1 : Math.Max(0, (end - u) / (end - edge));
            float a = tint.W * (float)opacity * tail;
            // Colour the glyphs before either Gaussian pass. At a gap or
            // beyond the fill boundary only nearby lit strokes can contribute.
            var rgb = new Vector3(tint.X, tint.Y, tint.Z);
            if (fresh > 0 && trail > 0)
            {
                // Continue the trail across a wrap, including the distance
                // already sung on subsequent parts of this lyric.
                float focus = fresh * (1 - Feather(past + (edge - u) * textWidth, trail));
                float high = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
                rgb = Vector3.Max(Vector3.Zero, rgb + (rgb - new Vector3(high)) * (.65f * focus));
                a = Math.Min(255, a * (1 + 1.55f * focus));
            }
            var premul = new Vector4(rgb, 1) * a;
            for (int j = first * stride + col; j <= last * stride + col; j += stride)
                input[j] = coverage[j] * premul;
        }
        Blur(near, (float)SungGlow.NearRadius(level) * scale / 3, count);
        int reach = Blur(far, (float)SungGlow.FarRadius(level) * scale / 3, count);

        var close = MemoryMarshal.Cast<float, Vector4>(near);
        var outer = MemoryMarshal.Cast<float, Vector4>(far);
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
                var src = close[p];
                var bgra = (src + outer[p] * (1 - src.W / 255f)) * (fy * fadeX[i]);
                if (bgra.W <= 0) continue;
                pixels[p] = Pack(new(bgra.X, bgra.Y, bgra.Z), bgra.W, i, j);
            }
        }
        tile.NotifyPixelsChanged();
        canvas.DrawBitmap(tile, left, top, Linear);
    }
}
