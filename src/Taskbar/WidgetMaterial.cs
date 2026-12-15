using System.Numerics;
using SkiaSharp;

namespace HaloBattery.Host.Surfaces;

// Estimate the tint independently of the fine, screen-anchored acrylic texture.
// No taskbar image is retained. The only learned detail is bounded grey noise.
internal sealed class WidgetMaterial(int width, int height)
{
    private const int Period = 256;
    private const sbyte Missing = sbyte.MinValue;
    private readonly Vector3[] top = new Vector3[width], bottom = new Vector3[width];
    private readonly sbyte[] grain = new sbyte[width * height];
    internal readonly SKColor[] Colors = new SKColor[width * height];
    internal bool Calibrated { get; private set; }

    internal void Update(Span<SKColor> pixels, int margin, bool transparent, bool learn, int edgeGap = 0)
    {
        // Explorer can round the leftmost XAML slot up by one physical
        // pixel. Exclude that wallpaper strip from tint and grain estimation.
        if (edgeGap > 0)
        {
            for (int row = 0; row < height; row++)
            {
                int offset = row * width;
                var adjacent = pixels[offset + edgeGap].WithAlpha(255);
                pixels.Slice(offset, edgeGap).Fill(adjacent);
                if (row < margin || row >= height - margin)
                    Colors.AsSpan(offset, edgeGap).Fill(adjacent);
            }
        }
        // Keep subpixel precision: rounding each column before interpolation
        // turns random variation in one scanline into visible vertical bands.
        int rows = margin - 2;
        var upper = pixels.Slice(2 * width, rows * width);
        var lower = pixels.Slice((height - margin) * width, rows * width);
        int radius = 2 * margin;
        for (int x = 0; x < width; x++)
        {
            top[x] = Average(upper, x, radius);
            bottom[x] = transparent ? Average(lower, x, radius) : top[x];
        }

        if (!transparent) Calibrated = false;
        if (transparent && !Calibrated)
        {
            Array.Fill(grain, Missing);
            if (learn)
            {
                // A clean repeat can supply the grain behind an icon. Reject
                // coloured or high contrast pixels, including button highlights.
                for (int y = margin; y < height - margin; y++)
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    var delta = Rgb(pixels[y * width + x]) - Tint(x, y, margin);
                    float min = Math.Min(delta.X, Math.Min(delta.Y, delta.Z));
                    float max = Math.Max(delta.X, Math.Max(delta.Y, delta.Z));
                    if (min >= -3.5f && max <= 3.5f && max - min <= 1.5f)
                        grain[index] = (sbyte)MathF.Round((delta.X + delta.Y + delta.Z) * (16f / 3));
                }
                Calibrated = true;
            }

            // Where every repeat is occluded, redistribute measured texture
            // from the clear band with a stable phase, never from an icon.
            for (int y = margin; y < height - margin; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (grain[i] != Missing) continue;
                for (int source = x % Period; source < width; source += Period)
                {
                    if (grain[y * width + source] == Missing) continue;
                    grain[i] = grain[y * width + source];
                    break;
                }
                if (grain[i] != Missing) continue;
                uint hash = unchecked((uint)i * 2654435761u);
                int p = (int)((hash ^ (hash >> 16)) % (uint)upper.Length);
                float noise = upper[p].Green - top[p % width].Y;
                grain[i] = (sbyte)Math.Clamp(MathF.Round(16 * noise), -56, 56);
            }
        }

        for (int y = margin; y < height - margin; y++)
        for (int x = 0; x < width; x++)
        {
            var color = Tint(x, y, margin);
            if (transparent) color += new Vector3(grain[y * width + x] / 16f);
            Colors[y * width + x] = new(Channel(color.X), Channel(color.Y), Channel(color.Z));
        }
    }

    // Both the child and the persistent cover draw this premultiplied BGRA
    // mask. Fade only the outside of the slot into the actual Explorer
    // material. Keep a solid square over the entire native logo.
    // Explorer's XAML logo can lead the moving cover by several frames.
    // Prepare both profiles from the same tint, never from faded pixels.
    internal readonly SKColor[] MovingColors = new SKColor[width * height];
    internal readonly SKColor[] HighlightColors = new SKColor[width * height];
    byte[]? mask, travelMask;
    int maskMargin, maskGap;
    internal void Feather(int margin, int edgeGap)
    {
        if (mask == null || travelMask == null || maskMargin != margin || maskGap != edgeGap)
        {
            mask = new byte[width * height];
            travelMask = new byte[width * height];
            maskMargin = margin;
            maskGap = edgeGap;
            float cx = (width + edgeGap) * .5f, cy = height * .5f;
            float half = cx - edgeGap;
            // A stock 24 DIP logo in a 44 DIP slot needs more coverage
            // than the compact glyph. Leave room for DPI rounding.
            float core = MathF.Ceiling(MathF.Min(height, width - edgeGap) * .32f);
            float blendY = MathF.Max(1, cy - margin - core);
            float blendX = MathF.Max(1, half - core);
            float travel = MathF.Max(1, half * .10f);
            for (int y = margin; y < height - margin; y++)
            for (int x = 0; x < width; x++)
            {
                float edge = half - MathF.Abs(x + .5f - cx);
                float dy = MathF.Max(0, MathF.Abs(y + .5f - cy) - core) / blendY;
                mask[y * width + x] = x < edgeGap ? (byte)255 : Opacity(edge, blendX, dy);
                travelMask[y * width + x] = x < edgeGap ? (byte)255 : Opacity(edge, travel, dy);
            }
        }
        for (int i = margin * width; i < (height - margin) * width; i++)
        {
            var c = Colors[i];
            // Windows paints its own selected plate behind Start. Even the
            // outermost row of our rim needs a clean, opaque background.
            HighlightColors[i] = c;
            MovingColors[i] = Premultiply(c, travelMask[i]);
            Colors[i] = Premultiply(c, mask[i]);
        }

        static byte Opacity(float edge, float blend, float dy)
        {
            float dx = MathF.Max(0, 1 - edge / blend);
            float t = Math.Clamp(1 - MathF.Sqrt(dx * dx + dy * dy), 0, 1);
            // Two overlapping masks combine to 1 - (1 - alpha)^2.
            float a = 1 - MathF.Sqrt(MathF.Max(0, 1 - t * t * (3 - 2 * t)));
            return (byte)Math.Max(1, (int)MathF.Round(a * 255));
        }

        static SKColor Premultiply(SKColor c, byte a) => a == 255 ? c :
            new((byte)((c.Red * a + 127) / 255), (byte)((c.Green * a + 127) / 255),
                (byte)((c.Blue * a + 127) / 255), a);
    }

    private Vector3 Tint(int x, int y, int margin) =>
        Vector3.Lerp(top[x], bottom[x], (y - (margin + 1) * .5f) / (height - margin - 2));

    private static byte Channel(float value) => (byte)Math.Clamp((int)(value + .5f), 0, 255);
    private static Vector3 Rgb(SKColor c) => new(c.Red, c.Green, c.Blue);

    private Vector3 Average(ReadOnlySpan<SKColor> band, int x, int radius)
    {
        Vector3 sum = default;
        int weight = 0;
        for (int i = Math.Max(0, x - radius); i <= Math.Min(width - 1, x + radius); i++)
        {
            int w = radius + 1 - Math.Abs(i - x);
            for (int p = i; p < band.Length; p += width)
            {
                sum += Rgb(band[p]) * w;
                weight += w;
            }
        }
        return sum / weight;
    }
}
