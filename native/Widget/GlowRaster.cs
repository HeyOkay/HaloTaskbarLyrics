using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

// One physical-pixel grid for the mask, floating-point blur and final
// premultiplied tile. Leave enough room for both Gaussian tails.
internal partial class GlowRaster : IDisposable
{
    internal readonly int pad, width, height;
    internal int first, last;
    internal readonly float[] source, near, far;
    readonly float[] row, kernel;
    readonly int channels;
    internal readonly SKBitmap tile;
    static readonly float[] noise = MakeNoise();

    internal GlowRaster(int maskWidth, int maskHeight, int padding, int channels = 1)
    {
        this.channels = channels;
        pad = padding;
        width = maskWidth + 2 * pad;
        height = maskHeight + 2 * pad;
        tile = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        source = new float[maskWidth * maskHeight * channels];
        near = new float[width * height * channels];
        far = new float[width * height * channels];
        row = new float[width * channels];
        kernel = new float[pad + 1];
    }

    internal static uint Pack(Vector3 rgb, float alpha, int x, int y)
    {
        float d = noise[(y & 63) * 64 + (x & 63)];
        var c = rgb + new Vector3(d);
        return (uint)(alpha + d) << 24 | (uint)c.Z << 16 | (uint)c.Y << 8 | (uint)c.X;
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

    internal int Blur(float[] output, float sigma, int count)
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
        // Offsets and widths are in pixels until the interleaved SIMD pass.
        // Controls use coverage only, lyrics carry premultiplied BGRA.
        int stride = (width - 2 * pad) * channels;
        int start = (pad - radius) * channels;
        int span = (count + 2 * radius) * channels;
        for (int y = first; y <= last; y++)
        {
            Array.Clear(row, start, span);
            for (int k = -radius; k <= radius; k++)
                Add(source, y * stride, row, (pad + k) * channels, count * channels, kernel[Math.Abs(k)]);
            for (int k = -radius; k <= radius; k++)
                Add(row, start, output, (pad + y + k) * width * channels + start, span, kernel[Math.Abs(k)]);
        }
        return radius;
    }

    internal static float Feather(float distance, float span)
    {
        float t = Math.Clamp(distance / span, 0, 1);
        return t * t * (3 - 2 * t);
    }

    public void Dispose() => tile.Dispose();
}
