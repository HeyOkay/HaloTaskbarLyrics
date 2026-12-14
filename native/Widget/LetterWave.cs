namespace TaskbarLyrics;

// All times in seconds. The spread covers the whole lyric, even when
// the flyout wraps it. Keep the karaoke colour handoff independent of motion.
internal readonly struct LetterWave(int count, bool rise)
{
    const double Delay = .04, Spread = .68, Lift = .24, ColourAt = .44;
    internal const double Window = Delay + Spread + ColourAt;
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
        if (t >= Lift) return (0, 1, t >= ColourAt || age >= Window);
        return (1 - Smooth(t / Lift), Smooth(t / .16), false);
    }
}
