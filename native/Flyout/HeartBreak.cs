namespace TaskbarLyrics;

// Two halves of the regular filled glyph. Distances are in DIPs.
internal readonly record struct HeartBreak(float Split, float Drop, float Angle, float Opacity, float Outline)
{
    internal const double Flight = .46;
    const double OutlineStart = .77 * Flight;
    internal const double Duration = OutlineStart + .37 * Flight;

    internal static HeartBreak At(double elapsed)
    {
        static float Ease(float x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }

        float t = (float)Math.Clamp(elapsed / Flight, 0, 1);
        float open = Ease(t / .42f);
        float fall = Math.Max(0, (t - .22f) / .78f);
        // Let the outline finish independently. The halves keep their
        // original 460 ms of travel even when the split is narrower.
        float outline = Ease((float)((elapsed - OutlineStart) / (Duration - OutlineStart)));
        return new(1.85f * open + 2.35f * fall, 4.5f * fall * fall - .65f * open,
            3.5f * open + 4.5f * fall, 1 - Ease((t - .34f) / .66f), outline);
    }
}
