namespace TaskbarLyrics;

// All times in seconds. The spread covers the whole lyric, even when
// the flyout wraps it. No spring state to carry across seeks or frame drops.
internal readonly struct LetterWave(int count, bool rise)
{
    const double Delay = .04, Spread = .68, Lift = .24, Return = .20;
    internal const double Window = Delay + Spread + Lift + Return;
    readonly double step = Math.Min(rise ? .054 : .048, Spread / Math.Max(1, count - 1));

    static float Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return (float)(t * t * (3 - 2 * t));
    }

    internal (float Offset, float Reveal, bool Settled) At(double age, int order)
    {
        double t = age - Delay - step * order;
        if (t <= 0) return (1, 0, false);
        if (t >= Lift + Return || age >= Window) return (0, 1, true);
        // Zero velocity both at the crest and on return to the baseline.
        // A single overshoot of half a DIP for the normal 8 DIP lift.
        const float crest = .0625f;
        if (t >= Lift) return (-crest * (1 - Smooth((t - Lift) / Return)), 1, false);
        return (1 - (1 + crest) * Smooth(t / Lift), Smooth(t / .16), false);
    }
}
