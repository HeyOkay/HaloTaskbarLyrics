namespace TaskbarLyrics;

// An idle Dispatcher is not proof that CompositionTarget is ticking again.
// Periodically leave WPF in charge, and require several independent frames
// before releasing the backup clock. Times are monotonic milliseconds.
internal sealed class FrameRecovery
{
    internal enum Action { Request, Observe, Stop }
    double probeAt, maxGap, minGap;
    int? baseline;

    internal void Begin(double hz)
    {
        maxGap = 1.75 * 1000 / hz;
        // The native clock can run out of phase with composition. Leave
        // recently presented WPF frames alone, allowing for timer jitter.
        minGap = .75 * 1000 / hz;
        probeAt = 250;
        baseline = null;
    }

    internal Action Tick(double elapsed, double frameAge, int frames)
    {
        if (elapsed < probeAt) return frameAge < minGap ? Action.Observe : Action.Request;
        if (frameAge >= maxGap)
        {
            baseline = null;
            probeAt = elapsed + 1000;
            return Action.Request;
        }
        baseline ??= frames;
        return frames - baseline.Value >= 4 ? Action.Stop : Action.Observe;
    }
}
