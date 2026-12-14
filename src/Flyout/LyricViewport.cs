using System.Windows;
using System.Windows.Controls;

namespace TaskbarLyrics;

internal static class LyricViewport
{
    internal static void Arrange(StackPanel list, double width)
    {
        list.Measure(new Size(width, double.PositiveInfinity));
        list.Arrange(new Rect(list.DesiredSize));
    }

    // On the first synchronous layout WPF hasn't delivered SizeChanged
    // yet, so ActualHeight may still be zero even for an arranged row.
    internal static double Height(FrameworkElement row) =>
        row.IsArrangeValid && row.RenderSize.Height > 0 ? row.RenderSize.Height : row.DesiredSize.Height;

    // tops contains the start of each row and one extra sentinel at the end.
    // Include the row crossing the top bound even if it wraps to several lines.
    internal static (int First, int End) Range(double[] tops, double offset, double height)
    {
        if (tops.Length < 2) return (0, 0);
        int start = Array.BinarySearch(tops, offset - height);
        int end = Array.BinarySearch(tops, offset + 2 * height);
        return (Math.Max(0, start < 0 ? ~start - 1 : start),
                Math.Min(tops.Length - 1, end < 0 ? ~end : end));
    }
}
