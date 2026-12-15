using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;
using static TaskbarLyrics.GlowRaster;

namespace TaskbarLyrics;

// Only the halo is filtered. Keep fractional coverage until the two Gaussian
// layers are composited, then quantize once for the layered Win32 bitmap.
internal sealed partial class LyricGlow : IDisposable
{
    readonly int pad, width, height, first, last;
    readonly SKBitmap tile;
    readonly byte[] coverage;
    readonly float[] fadeX, narrow, wide;
    readonly Vector4[] tintRow;
    readonly float[] scratch;
    [ThreadStatic] static float[]? sharedRows;
    static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    internal unsafe LyricGlow(SKBitmap mask, float scale)
    {
        pad = (int)Math.Ceiling(3.5 * SungGlow.FarRadius(1) * scale / 3);
        width = mask.Width + 2 * pad;
        height = mask.Height + 2 * pad;
        tile = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        narrow = new float[pad + 1];
        wide = new float[pad + 1];
        tintRow = new Vector4[mask.Width];
        fadeX = new float[width];
        first = mask.Height;
        last = -1;
        byte* data = (byte*)mask.GetPixels();
        for (int y = 0; y < mask.Height; y++)
        for (int x = 0; x < mask.Width; x++)
        {
            byte a = data[y * mask.RowBytes + x];
            if (a == 0) continue;
            first = Math.Min(first, y);
            last = y;
        }
        int rows = Math.Max(0, last - first + 1);
        coverage = new byte[rows * mask.Width];
        for (int y = 0; y < rows; y++)
            new ReadOnlySpan<byte>(data + (first + y) * mask.RowBytes, mask.Width)
                .CopyTo(coverage.AsSpan(y * mask.Width));
        GC.KeepAlive(mask);

        // Draws on the widget thread are sequential. Share horizontal ink
        // rows and two output scanlines, never the contents of a past frame.
        // Oversized fonts own their workspace only for the life of this line.
        int length = checked((rows + 1) * 2 * width * 4);
        const int limit = 128 * 1024;
        scratch = length > limit ? new float[length] : (sharedRows ??= new float[limit]);
    }

    public void Dispose() => tile.Dispose();

    void Horizontal(int output, int radius, int count, float[] weights)
    {
        Array.Clear(scratch, output + (pad - radius) * 4, (count + 2 * radius) * 4);
        for (int k = -radius; k <= radius; k++)
            Add(scratch, 0, scratch, output + (pad + k) * 4, count * 4, weights[Math.Abs(k)]);
    }

    void Vertical(int output, int y, int radius, int count, int reach, float[] weights)
    {
        int start = (pad - radius) * 4, length = (count + 2 * radius) * 4;
        Array.Clear(scratch, output + (pad - reach) * 4, (count + 2 * reach) * 4);
        int end = Math.Min(last, y + radius);
        for (int j = Math.Max(first, y - radius); j <= end; j++)
            Add(scratch, output + (j - first + 1) * width * 8 + start,
                scratch, output + start, length, weights[Math.Abs(y - j)]);
    }

    internal static float Freshness(double secondsAfterEnd) => 1 - Feather((float)secondsAfterEnd, .45f);
    internal static float Trail(float fontPixels) => 4 * fontPixels;
    internal static double FadeIn(double age) => Math.Sin(Math.Clamp((age - .42) * 2, 0, 1) * Math.PI / 2);

    // The title is fully lit. Sweep just the haze, easing into both turns
    // just inside the first and last glyphs so neither end goes dark.
    internal static float CaptionFocus(double age) =>
        (float)(.5 - .45 * Math.Cos(Math.Max(0, age - .42) * Math.PI / 3.2));

    internal unsafe void Draw(SKCanvas canvas, float x, float centerY, float scale,
        int inset, float textWidth, SungGlow palette, double fill, double time, double level, double opacity,
        float fresh = 0, float trail = 0, float lineWidth = 0, float partStart = 0,
        float fadeStart = 0, float fadeWidth = 0, float captionFocus = -1)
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
        bool caption = captionFocus >= 0;
        if (caption)
        {
            // Reverse the palette along with the focus. Use one symmetric
            // lobe instead of the one-sided trail behind a karaoke fill.
            time = (captionFocus * 1.4 - .14) * 3.2;
            trail = Math.Clamp(trail, textWidth * .18f, textWidth * .5f);
            fresh = 1;
        }
        for (int k = 0; k < stops.Length; k++)
        {
            var c = palette.Tint((double)hueEdge * k / (stops.Length - 1), time, level, false);
            stops[k] = new(c.B / 255f, c.G / 255f, c.R / 255f, c.A);
        }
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
            if (fadeWidth > 0) a *= Feather(u - fadeStart, fadeWidth);
            // Colour the glyphs before either Gaussian pass. At a gap or
            // beyond the fill boundary only nearby lit strokes can contribute.
            var rgb = new Vector3(tint.X, tint.Y, tint.Z);
            if (fresh > 0 && trail > 0)
            {
                // Continue the trail across a wrap, including the distance
                // already sung on subsequent parts of this lyric.
                float distance = caption ? Math.Abs(u - captionFocus) * textWidth :
                    past + (edge - u) * textWidth;
                float focus = fresh * (1 - Feather(distance, trail));
                float high = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
                rgb = Vector3.Max(Vector3.Zero, rgb + (rgb - new Vector3(high)) * (.65f * focus));
                a = Math.Min(255, a * (1 + 1.55f * focus));
            }
            tintRow[col] = new Vector4(rgb, 1) * a;
        }
        int inner = Kernel(narrow, (float)SungGlow.NearRadius(level) * scale / 3);
        int reach = Kernel(wide, (float)SungGlow.FarRadius(level) * scale / 3);
        var close = MemoryMarshal.Cast<float, Vector4>(scratch.AsSpan(0, width * 4));
        var outer = MemoryMarshal.Cast<float, Vector4>(scratch.AsSpan(width * 4, width * 4));
        for (int j = 0; j <= last - first; j++)
        {
            for (int i = 0; i < count; i++)
                close[i] = coverage[j * stride + i] / 255f * tintRow[i];
            int row = (j + 1) * width * 8;
            Horizontal(row, inner, count, narrow);
            Horizontal(row + width * 4, reach, count, wide);
        }

        uint* pixels = (uint*)tile.GetPixels();
        new Span<uint>(pixels, width * height).Clear();
        for (int j = first + pad - reach; j <= last + pad + reach; j++)
        {
            float py = (top + j + .5f) * m.ScaleY + m.TransY;
            float fy = Feather(Math.Min(py - clip.Top, clip.Bottom - py) - .5f, span);
            if (fy <= 0) continue;
            Vertical(0, j - pad, inner, count, reach, narrow);
            Vertical(width * 4, j - pad, reach, count, reach, wide);
            int offset = j * width;
            for (int i = pad - reach; i < pad + count + reach; i++)
            {
                int p = offset + i;
                var src = close[i];
                var bgra = (src + outer[i] * (1 - src.W / 255f)) * (fy * fadeX[i]);
                if (bgra.W <= 0) continue;
                pixels[p] = Pack(new(bgra.X, bgra.Y, bgra.Z), bgra.W, i, j);
            }
        }
        tile.NotifyPixelsChanged();
        canvas.DrawBitmap(tile, left, top, Linear);
    }
}
