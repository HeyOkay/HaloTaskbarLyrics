using System.Numerics;
using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class StartWash
{
    double envelope;

    internal bool UpdateSmooth(double level, double seconds)
    {
        long next = (long)(seconds * 30);
        if (phase == next && envelope == level) return false;
        phase = next;
        envelope = level;
        return true;
    }

    // Keep the baked pane centres and the cross exactly as authored. Sample
    // adjacent intensity masks in float before applying the three light layers.
    readonly unsafe struct Samples
    {
        readonly byte* lo, hi;
        readonly float mix;

        internal Samples(SKBitmap?[] masks, double strength)
        {
            double index = Math.Clamp(strength, 0, 1) * Steps;
            int k = (int)index;
            mix = (float)(index - k);
            lo = (byte*)masks[k]!.GetPixels();
            hi = (byte*)masks[Math.Min(k + 1, Steps)]!.GetPixels();
        }

        static float At(byte* p, float fx, float fy)
        {
            float a = p[0] + fx * (p[1] - p[0]);
            float b = p[Size] + fx * (p[Size + 1] - p[Size]);
            return a + fy * (b - a);
        }

        internal float Read(int i, float fx, float fy)
        {
            float a = At(lo + i, fx, fy);
            return (a + mix * (At(hi + i, fx, fy) - a)) / 255f;
        }
    }

    internal unsafe void DrawSmooth(SKCanvas canvas, ref SKBitmap? tile, double opacity, GlyphGlow glow, SKColor accent)
    {
        if (phase < 0 || opacity <= 0 || glow.Opacity <= 0) return;
        var m = canvas.TotalMatrix;
        var clip = canvas.DeviceClipBounds;
        if (clip.IsEmpty) return;
        if (tile == null || tile.Width != clip.Width || tile.Height != clip.Height)
        {
            tile?.Dispose();
            tile = new SKBitmap(clip.Width, clip.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        }
        var close = new Samples(near, envelope);
        var outer = new Samples(far, envelope);
        double quiet = GlyphGlow.At(0, true).Radius;
        var impact = new Samples(pulse, (glow.Radius - quiet) / (GlyphGlow.At(1, true).Radius - quiet));
        float washGain = (float)(SungGlow.RingAlpha(envelope) * SungGlow.RingOpacity * opacity);
        float pulseGain = (float)(255 * glow.Opacity * opacity);
        var ink = new Vector3(accent.Blue, accent.Green, accent.Red) / 255f;
        uint* pixels = (uint*)tile.GetPixels();
        for (int x = 0; x < clip.Width; x++)
        {
            float dx = (clip.Left + x + .5f - m.TransX) / m.ScaleX;
            var c = palette.Tint(Math.Clamp(dx / 15 + .5, 0, 1), phase / 30d, envelope, true);
            var tint = new Vector3(c.B, c.G, c.R) / 255f;
            float sx = (dx - Bounds.Left) * Scale - .5f;
            float edge = GlowRaster.Feather(Math.Min(x, clip.Width - x - 1), 6 * m.ScaleX);
            for (int y = 0; y < clip.Height; y++)
            {
                float dy = (clip.Top + y + .5f - m.TransY) / m.ScaleY;
                float sy = (dy - Bounds.Top) * Scale - .5f;
                int p = y * tile.Width + x;
                if (sx < 0 || sy < 0 || sx >= Size - 1 || sy >= Size - 1) { pixels[p] = 0; continue; }
                int i = (int)sy * Size + (int)sx;
                float fx = sx - (int)sx, fy = sy - (int)sy;
                float a = impact.Read(i, fx, fy) * pulseGain;
                float b = close.Read(i, fx, fy) * washGain;
                b = (b + outer.Read(i, fx, fy) * washGain * (1 - b / 255)) * (1 - a / 255);
                float fade = edge * GlowRaster.Feather(Math.Min(y, clip.Height - 1 - y), 6 * m.ScaleY)
                    * GlowRaster.Feather(20 - Math.Max(Math.Abs(dx), Math.Abs(dy)), 4);
                pixels[p] = GlowRaster.Pack((ink * a + tint * b) * fade, (a + b) * fade, clip.Left + x, clip.Top + y);
            }
        }
        tile.NotifyPixelsChanged();
        DrawCached(canvas, tile);
    }

    internal void DrawCached(SKCanvas canvas, SKBitmap tile)
    {
        var clip = canvas.DeviceClipBounds;
        canvas.Save();
        canvas.ResetMatrix();
        beat.Color = SKColors.White;
        canvas.DrawBitmap(tile, clip.Left, clip.Top, new SKSamplingOptions(SKFilterMode.Nearest), beat);
        canvas.Restore();
    }
}
