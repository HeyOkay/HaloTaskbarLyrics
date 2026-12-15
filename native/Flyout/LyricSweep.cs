using System.Text;
using SkiaSharp;

namespace TaskbarLyrics;

// Both edges use playback time and the width of the whole lyric, even
// when the text wraps or the previous row is already moving up.
internal readonly record struct LyricSweep(float End, float Softness, float Release = 0)
{
    // Measure both edges in units of one complete lyric. The fill clock
    // already accounts for the text length and the available cue interval.
    const double HoldFraction = .68;
    const float GradientWidth = .38f;
    internal float Start => End - Softness;

    // Only displayed note cues get sustained haze. A long gap after a
    // sung phrase, a note within a lyric or an unrelated emoji does not.
    internal static bool IsNote(string text)
    {
        bool found = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || rune.Value is 0xFE0E or 0xFE0F) continue;
            if (rune.Value is not ('♪' or '♫' or '♬' or '♩' or 0x1F3B5 or 0x1F3B6)) return false;
            found = true;
        }
        return found;
    }

    internal static LyricSweep At(double elapsed, double duration,
        double next = double.PositiveInfinity, double nextDuration = double.PositiveInfinity)
    {
        if (duration <= 0) return elapsed >= 0 ? new(1, 0) : default;
        // Keep the trailing gradient at the same speed as the fill. As
        // the next phrase starts, gently release any remaining accent.
        // Playback time also makes seeking, pausing and reopening deterministic.
        double tail = Math.Min(duration * .45, nextDuration * .36);
        float u = elapsed < next ? 0 : tail <= 0 ? 1 : (float)Math.Min((elapsed - next) / tail, 1);
        if (u >= 1) return new(1, 0);
        float release = u * u * (3 - 2 * u);
        double distance = elapsed / duration - HoldFraction;
        if (distance <= 0) return new(0, 0, release);
        return new((float)(1.06 * distance), GradientWidth, release);
    }

    internal (LyricSweep Fade, float Progress) Part(float start, float width, float total, float progress)
    {
        // Keep terminal states exact. With fractional glyph widths,
        // (total - start) / width can round below 1 on the final wrap,
        // which would re-enable the karaoke shader on a neutral row.
        if (Start >= 1) return (this, 1);
        float local = progress >= 1 ? 1 : Math.Clamp((progress * total - start) / width, 0, 1);
        var fade = new LyricSweep((End * total - start) / width, Softness * total / width, Release);
        return (fade, local);
    }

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
