namespace TaskbarLyrics;

// The native Start glyph and WPF ring share the beat response and stroke width.
// The two outlines have different coverage on a light taskbar.
internal readonly record struct GlyphGlow(double Radius, double Opacity)
{
    // At 125% this covers about 1.6 physical pixels, like a regular 15 DIP
    // text stem. A solid geometric outline otherwise reads darker than type.
    internal const float Stroke = 1.25f;
    internal const double InkOpacity = .95;

    // Grayscale text has more partially covered pixels than the solid circle.
    // Blend only its ink, leaving both coloured washes and beat peaks intact.
    internal static double RingInkOpacity(bool light) => light ? .89 : 1;

    // At rest match Start. With audio, keep the existing text-weight
    // compensation for the active ring. Pressing still fills the centre.
    internal static double TaskbarInk(double level, bool light) =>
        InkOpacity + (RingInkOpacity(light) - InkOpacity) * HaloOpacity(level, 0);

    internal static double HaloOpacity(double level, double rest, double focus = 0)
    {
        double t = Math.Clamp(level / .4, 0, 1);
        double opacity = rest + (1 - rest) * (t * (2 - t));
        return opacity + (1 - opacity) * focus;
    }

    internal static GlyphGlow At(double level, bool enabled, double attack = 0)
    {
        if (!enabled) return default;
        double s = Math.Clamp(level, 0, 1);
        // Keep the quiet shadow light. Emphasize new beats without thickening
        // the outline or increasing the blur radius on a loud sustained note.
        return new(3.5 + 5 * s, .28 + .28 * s + .42 * Math.Clamp(attack, 0, 1));
    }
}
