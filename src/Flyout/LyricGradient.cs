using System.Windows;
using System.Windows.Media;

namespace TaskbarLyrics;

internal static class LyricGradient
{
    // WPF can split even a plain TextBlock into multiple glyph runs at a dash.
    // A relative brush repeats on each run. Give every run the same DIP axis.
    internal static void SetSpan(LinearGradientBrush brush, double blockWidth, double lineWidth = 0)
    {
        if (blockWidth <= 0 || !double.IsFinite(blockWidth)) return;
        double width = lineWidth > 0 ? lineWidth : blockWidth;
        double left = (blockWidth - width) * .5;
        brush.MappingMode = BrushMappingMode.Absolute;
        brush.StartPoint = new Point(left, 0);
        brush.EndPoint = new Point(left + width, 0);
    }
}
