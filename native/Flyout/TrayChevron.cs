namespace TaskbarLyrics;

// SystemTrayResources.xbf, ContentGrid.Rotation, Checked/Unchecked.
internal struct TrayChevron
{
    const double Duration = .25;
    double started;
    float from, target;
    internal float Angle { get; private set; }

    internal bool Advance(bool open, double now)
    {
        float destination = open ? 180 : 0;
        if (target != destination)
        {
            from = Angle;
            started = now;
            target = destination;
        }
        if (Angle == target) return false;
        double x = (now - started) / Duration;
        Angle = x >= 1 ? target : from + (target - from) * Ease(x);
        return true;
    }

    // KeySpline (0.55,0) (0,1). Invert x(t) to get the progress at
    // elapsed time x, instead of treating time as the curve parameter.
    static float Ease(double x)
    {
        if (x <= 0) return 0;
        double lo = 0, hi = 1;
        for (int i = 0; i < 18; i++)
        {
            double t = (lo + hi) / 2;
            if (t * (1.65 * (1 - t) * (1 - t) + t * t) < x) lo = t;
            else hi = t;
        }
        double p = (lo + hi) / 2;
        return (float)(p * p * (3 - 2 * p));
    }
}
