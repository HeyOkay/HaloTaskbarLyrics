using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

// Only the halo is filtered. Keep fractional coverage until the two Gaussian
// layers are composited, then quantize once for the layered Win32 bitmap.
internal sealed partial class LyricGlow : IDisposable
{
    readonly int pad, width, height, first, last;
    readonly float[] coverage, source, row, near, far, kernel;
    readonly Vector3[] colors;
    readonly float[] fadeX;
    readonly SKBitmap tile;
    static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);
    static readonly float[] noise = MakeNoise();

    internal unsafe LyricGlow(SKBitmap mask, float scale)
    {
        // Leave space for 3.5 sigma at the strongest beat, on every side.
        pad = (int)Math.Ceiling(3.5 * SungGlow.FarRadius(1) * scale / 3);
        width = mask.Width + 2 * pad;
        height = mask.Height + 2 * pad;
        tile = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        coverage = new float[mask.Width * mask.Height];
        source = new float[coverage.Length];
        near = new float[width * height];
        far = new float[width * height];
        row = new float[width];
        kernel = new float[pad + 1];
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

    // Static interleaved gradient noise. All channels use the same threshold
    // so premultiplied RGB stays <= alpha, even on the faintest outer pixels.
    static float[] MakeNoise()
    {
        var table = new float[64 * 64];
        for (int i = 0; i < table.Length; i++)
            table[i] = (float)(52.9829189 * ((.06711056 * (i % 64) + .00583715 * (i / 64)) % 1) % 1);
        return table;
    }

    static void Add(float[] src, int from, float[] dst, int to, int n, float weight)
    {
        var factor = new Vector<float>(weight);
        var source = src.AsSpan(from, n);
        var target = dst.AsSpan(to, n);
        int i = 0;
        for (; i <= n - Vector<float>.Count; i += Vector<float>.Count)
        {
            var v = Vector.LoadUnsafe(ref target[i]) + Vector.LoadUnsafe(ref source[i]) * factor;
            v.StoreUnsafe(ref target[i]);
        }
        for (; i < n; i++) target[i] += source[i] * weight;
    }

    int Blur(float[] output, float sigma, int count)
    {
        int radius = Math.Min(pad, (int)Math.Ceiling(3.5f * sigma));
        float sum = 1;
        kernel[0] = 1;
        for (int i = 1; i <= radius; i++)
        {
            kernel[i] = MathF.Exp(-.5f * i * i / (sigma * sigma));
            sum += 2 * kernel[i];
        }
        for (int i = 0; i <= radius; i++) kernel[i] /= sum;
        Array.Clear(output);
        int stride = width - 2 * pad;
        for (int y = first; y <= last; y++)
        {
            Array.Clear(row);
            for (int k = -radius; k <= radius; k++)
                Add(source, y * stride, row, pad + k, count, kernel[Math.Abs(k)]);
            for (int k = -radius; k <= radius; k++)
                Add(row, pad - radius, output, (pad + y + k) * width + pad - radius,
                    count + 2 * radius, kernel[Math.Abs(k)]);
        }
        return radius;
    }

    static float Feather(float distance, float span)
    {
        float t = Math.Clamp(distance / span, 0, 1);
        return t * t * (3 - 2 * t);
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
                float d = noise[(j & 63) * 64 + (i & 63)];
                Vector3 c = colors[i] * a + new Vector3(d);
                pixels[p] = (uint)(a + d) << 24 | (uint)c.Z << 16 | (uint)c.Y << 8 | (uint)c.X;
            }
        }
        tile.NotifyPixelsChanged();
        canvas.DrawBitmap(tile, left, top, Linear);
    }

    public void Dispose() => tile.Dispose();
}
