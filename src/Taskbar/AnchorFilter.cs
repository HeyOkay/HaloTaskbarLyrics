namespace TaskbarLyrics;

/// <summary>Commit the new edge immediately. Reject a short replay from the
/// previous origin, unless it persists or another button actually moves.</summary>
internal sealed class AnchorFilter
{
    int origin;
    long until, reversed;
    public void Reset() => until = reversed = 0;
    internal static bool KeepStart(int left, long ageMs) => left is >= 0 and <= 2 || ageMs <= 800;
    internal static bool ConfirmCenteredStart(int right, int? taskListLeft) =>
        taskListLeft is int edge && Math.Abs(edge - right) <= 2;

    public bool Accept(int current, int next, int slot, long time, bool dpiTransition = false)
    {
        // Explorer briefly publishes the correct new edge multiplied by
        // newDpi/oldDpi, then animates back. Keep the first physical edge.
        if (dpiTransition && Math.Abs(next - current) > slot / 2) return false;
        if (next == current) { reversed = 0; return true; }
        if (time < until && next >= Math.Min(origin, current) && next <= Math.Max(origin, current))
        {
            if (reversed == 0) reversed = time;
            if (time - reversed < 180) return false;
        }
        if (time >= until || Math.Abs(next - current) >= slot / 3)
        {
            origin = current;
            until = time + 900;
        }
        reversed = 0;
        return true;
    }
}
