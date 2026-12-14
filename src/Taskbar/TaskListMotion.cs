namespace TaskbarLyrics;

/// <summary>
/// Explorer exposes two timelines. MSTaskListWClass moves straight to the
/// destination. UIA reports that destination, then replays the visual motion
/// from the origin. On removal the two phases can be nearly half a second apart.
/// </summary>
internal sealed class TaskListMotion
{
    // Fraction of a slot displacement at 20 ms intervals after visible motion
    // starts. Interpolate between UIA observations, including high refresh rates.
    static ReadOnlySpan<double> Curve =>
        [0, .03, .08, .20, .43, .65, .79, .87, .92, .95, .97, .99, 1];
    const int Step = 20;
    int? previousProxy;
    int from, to, position;
    double starts, settledUntil, lastFrame;
    bool following;
    public bool Active { get; private set; }
    // A widget pinned to the desktop edge needs only the space that stays
    // free throughout the transition, not one resize per animated pixel.
    public int? LeftmostEdge => Active ? Math.Min(from, to) : null;

    public void Reset()
    {
        previousProxy = null;
        following = Active = false;
        settledUntil = 0;
    }

    // True means the render clock owns placement, including the waiting phase.
    public bool Observe(int? proxy, int? current, int observed, int slot, double now)
    {
        if (proxy is not int end || current is not int left || slot < 8)
        {
            Reset();
            previousProxy = proxy;
            return false;
        }
        if (previousProxy != end)
        {
            int? old = previousProxy;
            previousProxy = end;
            // Trust the proxy only if it actually agreed with our anchor.
            // Alternate shells, changed DPI and alignment switches snap normally.
            if (old is null || (!Active && Math.Abs(old.Value - left) > 1) ||
                Math.Abs(end - left) > slot * 2 || Math.Abs(end - left) <= 1)
            {
                Active = following = false;
                settledUntil = 0;
                return false;
            }
            from = position = left;
            lastFrame = now;
            to = end;
            following = false;
            Active = true;
            // Only a fallback for providers that omit intermediate bounds.
            // Normally the first moving sample establishes the actual phase.
            starts = now + (end < left ? 60 : 500);
        }
        if (!Active) return now < settledUntil && left == end && Math.Abs(observed - end) <= 2;

        double progress = (observed - from) / (double)(to - from);
        // Explorer rounds the slot origin and width independently. At 125%
        // a 55/56 px slot can report the destination one pixel short for
        // 400 ms before the animation. Neither endpoint is a motion sample.
        if (progress is > 0 and < 1 && Math.Abs(observed - from) > 2 && Math.Abs(observed - to) > 2)
        {
            var curve = Curve;
            int k = 1;
            while (curve[k] < progress) k++;
            double phase = (k - 1 + (progress - curve[k - 1]) / (curve[k] - curve[k - 1])) * Step;
            double estimate = now - phase;
            if (!following)
            {
                starts = Math.Max(estimate, now - 80);
                following = true;
            }
            else if (progress is > .08 and < .92)
                starts += Math.Clamp(estimate - starts, -8, 8) * .35;
        }
        return true;
    }

    public int Position(double now)
    {
        if (!Active) return position;
        double elapsed = Math.Clamp(now - lastFrame, 0, 34);
        lastFrame = now;
        if (now <= starts) return position;
        var curve = Curve;
        double index = (now - starts) / Step;
        index = Math.Min(index, curve.Length - 1);
        int i = Math.Min((int)index, curve.Length - 2);
        double t = curve[i] + (curve[i + 1] - curve[i]) * (index - i);
        int next = from + (int)Math.Round((to - from) * t);
        // A delayed first UIA sample can arrive mid-animation. Catch up at
        // a bounded speed without undoing an already displayed frame.
        int limit = (int)Math.Ceiling(Math.Abs(to - from) * elapsed / 72);
        int forward = Math.Clamp(next, Math.Min(position, to), Math.Max(position, to));
        position += Math.Clamp(forward - position, -limit, limit);
        if (position == to)
        {
            Active = false;
            settledUntil = now + 150;
        }
        return position;
    }
}
