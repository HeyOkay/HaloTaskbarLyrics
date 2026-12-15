namespace TaskbarLyrics;

// HaloBattery.OneRing expands its HWND in one step, before animating
// the glyphs. The expanded bitmap starts with a transparent mask ramp.
internal struct BatterySlide
{
    double origin, started, duration;
    internal int Target { get; private set; }
    internal int Position { get; private set; }
    internal int Reserved { get; private set; }
    internal bool Moving => duration > 0;

    internal static int Occupied(int width, uint dpi)
    {
        int Pixels(int dip) => (int)Math.Round(dip * dpi / 96d, MidpointRounding.AwayFromZero);
        // A single cell is at most 44 DIP. Two cells plus the ramp
        // take at least 84 DIP on the standard taskbar.
        return width > Pixels(44) ? width - Pixels(20) : width;
    }

    internal bool Advance(int target, double now, bool animate)
    {
        int old = Position, reserved = Reserved;
        if (!animate)
        {
            duration = 0;
            Position = Target = Reserved = target;
        }
        else if (target != Target)
        {
            origin = Position;
            started = now;
            Target = target;
            // Hold one lyric mask through a slide even on a crowded strip.
            Reserved = Math.Max(Position, target);
            duration = Position == target ? 0 : target > Position ? 165 : 150;
        }
        if (Moving)
        {
            double t = Math.Clamp((now - started) / duration, 0, 1);
            double eased = Target > origin ? 1 - Math.Pow(1 - t, 3) : t * t * (3 - 2 * t);
            Position = (int)Math.Round(origin + (Target - origin) * eased);
            if (t >= 1)
            {
                Reserved = Position = Target;
                duration = 0;
            }
        }
        return old != Position || reserved != Reserved;
    }
}

internal struct DockFade
{
    const double OutMs = 100, InMs = 160;
    double start, outDuration;
    byte from;
    internal bool Active { get; private set; }
    internal bool Leaving { get; private set; }
    internal byte Alpha => Active ? alpha : byte.MaxValue;
    byte alpha;

    internal void Begin(double now)
    {
        from = alpha = Alpha;
        start = now;
        outDuration = OutMs * from / 255;
        Active = Leaving = true;
    }

    internal void Advance(double now)
    {
        if (!Active) return;
        double elapsed = now - start;
        Leaving = elapsed < outDuration;
        double t = Math.Clamp(Leaving ? elapsed / outDuration : (elapsed - outDuration) / InMs, 0, 1);
        double eased = t * t * (3 - 2 * t);
        alpha = (byte)Math.Round(Leaving ? from * (1 - eased) : 255 * eased);
        Active = Leaving || t < 1;
    }
}
