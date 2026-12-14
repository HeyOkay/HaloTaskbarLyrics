using SkiaSharp;

namespace TaskbarLyrics;

// Both edges use playback time and the width of the whole lyric, even
// when the text wraps or the previous row is already moving up.
internal readonly record struct LyricSweep(float End, float Softness)
{
    // Measure the full lyric in layout units at the card's nominal font
    // size. Neither the DPI nor the current zoom of a row changes its lag.
    internal static double Delay(float width) =>
        2.1 + .55 * Math.Clamp((260 - width) / 200d, -1, 1);
    internal float Start => End - Softness;
    internal static LyricSweep At(double elapsed, double duration, float width)
    {
        if (duration <= 0) return elapsed >= 0 ? new(1, 0) : default;
        double delay = Delay(width);
        if (elapsed <= delay) return default;
        float soft = (float)Math.Min(.7, 1.45 / duration);
        return new((float)(1.06 * (elapsed - delay) / duration), soft);
    }

    internal LyricSweep Part(float start, float width, float total) =>
        new((End * total - start) / width, Softness * total / width);

    // Keep both transitions in one shader. Clipping a gradient stop at
    // a line break would prematurely turn the last letters neutral.
    internal SKShader Shader(float x, float width, float progress, SKColor normal,
        SKColor accent, SKColor dim, SKColor[] colors, float[] stops)
    {
        // Once the first part is fully sung, the fade may straddle its
        // right edge. Keep the leading stop beyond the entire fade.
        float front = progress >= 1 ? Math.Max(1.06f, End + .06f) : 1.06f * progress;
        float back = Math.Min(End, front - .06f);
        float origin = back - Softness;
        float span = front - origin;
        colors[0] = normal;
        colors[1] = colors[2] = accent;
        colors[3] = dim;
        stops[0] = 0;
        stops[1] = Softness / span;
        stops[2] = Math.Max(stops[1], 1 - .06f / span);
        stops[3] = 1;
        return SKShader.CreateLinearGradient(new(x + origin * width, 0), new(x + front * width, 0),
            colors, stops, SKShaderTileMode.Clamp);
    }
}
