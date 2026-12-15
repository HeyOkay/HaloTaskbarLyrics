using HaloBattery.Host.Surfaces;
using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    readonly ControlGlow ringGlow = new(), barGlow = new(), iconGlow = new(), thumbGlow = new();
    readonly SKPaint glowMask = new() { Color = SKColors.White, IsAntialias = true };
    readonly Dictionary<Part, LyricGlow> activeGlows = [];
    Row? glowRow;
    float glowDensity;

    void ClearGlows()
    {
        foreach (var glow in activeGlows.Values) glow.Dispose();
        activeGlows.Clear();
        glowRow = null;
    }

    // Only the active row glows. Keep the shaped coverage through scroll,
    // playback and wrapping, but never retain masks for the whole song.
    void GlowPart(SKCanvas canvas, Row row, Part part, float x, float y, float opacity, LyricSweep fade)
    {
        float density = Scale * fit;
        if (glowRow != row || glowDensity != density)
        {
            ClearGlows();
            glowRow = row;
            glowDensity = density;
        }
        int inset = (int)Math.Ceiling(TextSize * density);
        if (!activeGlows.TryGetValue(part, out var glow))
        {
            using var mask = SmoothInk.Alpha((int)Math.Ceiling(part.Width * density) + 2 * inset, 3 * inset + (inset & 1));
            SmoothInk.Rasterize(mask, c =>
            {
                c.Translate(inset, mask.Height / 2f);
                c.Scale(density);
                NativeSurfaceText.DrawBlob(c, part.Text, lyricsFace, TextSize, 0, 0, glowMask);
            });
            glow = new LyricGlow(mask, density);
            activeGlows.Add(part, glow);
        }
        canvas.Save();
        canvas.Translate(x, y);
        canvas.Scale(1 / density);
        glow.Draw(canvas, 0, 0, density, inset, part.Width * density, palette,
            fill, glowSeconds, glowLevel, opacity * SungGlow.Opacity,
            fresh, LyricGlow.Trail(TextSize * density), row.Width * density, part.Start * density,
            fade.Start, fade.Softness, noteFocus);
        canvas.Restore();
    }

    void GlowDot(SKCanvas canvas, float x, float y, float radius, double opacity)
    {
        if (!host.Prefs.Glow) return;
        var pulse = GlyphGlow.At(level, true, beat);
        var target = iconGlow.Begin(canvas, SKRect.Create(x - radius, y - radius, radius * 2, radius * 2));
        target.DrawCircle(x, y, radius, glowMask);
        iconGlow.Shadow(canvas, accent, opacity * pulse.Opacity, pulse.Radius);
    }
}
