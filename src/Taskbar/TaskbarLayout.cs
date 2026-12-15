namespace TaskbarLyrics;

internal readonly record struct TaskbarLayout(int X, int Width, bool Docked)
{
    internal readonly record struct Slot(int Left, int Right);

    // Explorer's left-aligned Start occupies roughly 55 DIPs including the edge inset.
    internal static int LeftSlot(double scale) => (int)Math.Ceiling(55 * scale);

    internal static TaskbarLayout MeasureLeft(int left, int end, double scale, double widthDip,
        Slot? start, ReadOnlySpan<Slot> controls, int buttonSize = 0)
    {
        int slot = LeftSlot(scale);
        int minimum = (int)Math.Ceiling(24 * scale);
        int preferred = Math.Max(buttonSize, minimum);
        TaskbarLayout fallback = default;
        int wanted = Math.Max(slot, (int)Math.Round(widthDip * scale));
        int x = left;
        // The live Start rectangle updates more often than the remaining sorted
        // UIA controls. Merge it here without allocating a list on every frame.
        int i = 0;
        while (i < controls.Length || start.HasValue)
        {
            Slot item;
            if (start is { } button && (i == controls.Length || button.Left <= controls[i].Left))
            {
                item = button;
                start = null;
            }
            else item = controls[i++];
            if (item.Right <= x || item.Right <= item.Left) continue;
            if (item.Left >= end) break;
            int gap = item.Left - x;
            if (gap >= preferred) return new(x, Math.Min(wanted, gap), true);
            if (gap >= minimum && gap > fallback.Width) fallback = new(x, gap, true);
            x = Math.Max(x, item.Right);
        }
        // Prefer a complete button but never cover a neighbour to enlarge it.
        if (fallback.Width > end - x && fallback.Width > 0) return fallback;
        // No space for lyrics on a full strip. Keep the ring reachable at the tray.
        if (end - x < minimum) return new(Math.Max(left, end - minimum), Math.Min(minimum, end - left), true);
        return new(x, Math.Min(wanted, end - x), true);
    }

    internal static TaskbarLayout Measure(int left, int right, double scale, double widthDip,
        int? edge, int? occupiedTo, int slot, int? manual, int? drag)
    {
        int wanted = Math.Clamp((int)Math.Round(widthDip * scale), 1, right - left);
        int minimum = Math.Max(slot, (int)Math.Ceiling(24 * scale));
        if (drag == null && edge is int end && end <= right && end - left >= minimum)
        {
            // Compress only the text. Leave an entire ring slot if the task
            // strip grows all the way to the tray, as One Ring does.
            int available = end - Math.Clamp(occupiedTo ?? left, left, end);
            int width = Math.Min(wanted, Math.Max(minimum, available));
            return new(end - width, width, true);
        }
        int x = drag ?? manual ?? left + (int)Math.Round(12 * scale);
        return new(Math.Clamp(x, left, right - wanted), wanted, false);
    }
}
