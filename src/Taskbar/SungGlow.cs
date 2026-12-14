using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TaskbarLyrics;

// The text and ring share the two blur layers, palette and animation clock.
internal sealed class SungGlow
{
    internal const int Stops = 8;
    internal const double Opacity = .5;
    internal const double RingOpacity = .30;
    internal static double NearRadius(double level) => 4 + 4 * level;
    internal static double FarRadius(double level) => 11 + 13 * level;
    internal static byte RingAlpha(double level) => (byte)(142.5 * (.5 + .5 * Math.Clamp(level, 0, 1)));
    internal Color Accent, Secondary;
    internal readonly LinearGradientBrush Text = NewBrush(), Ring = NewBrush(ring: true);
    internal readonly BlurEffect Near = Blur(5), Far = Blur(16);
    (double? Fraction, double Time, double Level, Color Accent, Color Secondary)? lastUpdate;

    internal static BlurEffect Blur(double radius) => new()
    {
        Radius = radius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance
    };

    internal static LinearGradientBrush NewBrush(bool ring = false)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        for (int k = 0; k < Stops + 2; k++)
            brush.GradientStops.Add(new GradientStop(Colors.Transparent,
                ring ? Math.Min(1, (double)k / (Stops - 1)) : k < Stops + 1 ? 0 : 1));
        return brush;
    }

    internal void Update(double? fraction, double time, double level)
    {
        var current = (fraction, time, level, Accent, Secondary);
        if (lastUpdate == current) return;
        lastUpdate = current;
        double near = NearRadius(level), far = FarRadius(level);
        if (Near.Radius != near) Near.Radius = near;
        if (Far.Radius != far) Far.Radius = far;
        if (fraction is double p) Paint(Text, p, time, level);
        // Keep the hue moving, but use one alpha around the whole circle.
        // The separate beat glow already provides the brightness peaks.
        Paint(Ring, 1, time, level, ring: true);
    }

    internal static Color Mix(Color a, Color b, double k) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * k), (byte)(a.R + (b.R - a.R) * k),
        (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    internal Color Tint(double position, double time, double level, bool ring)
    {
        double wave = Math.Sin(2 * Math.PI * (position * 1.4 - time / 3.2));
        double w = .5 + (ring ? .18 : .5) * wave;
        var c = Mix(Accent, Secondary, w);
        c.A = ring ? RingAlpha(level) : (byte)Math.Clamp((115 + 55 * w) * (.5 + .5 * level), 0, 255);
        return c;
    }

    internal void Paint(LinearGradientBrush brush, double p, double time, double level, bool ring = false)
    {
        const double edge = .06;
        double x = Math.Clamp(-edge + p * (1 + edge), 0, 1);
        var stops = brush.GradientStops;
        Color last = default;
        for (int k = 0; k < Stops; k++)
        {
            double u = x * k / (Stops - 1);
            var stop = stops[k];
            if (!ring && k > 0) stop.Offset = u;
            last = Tint(u, time, level, ring);
            if (stop.Color != last) stop.Color = last;
        }
        // Do not fade the rightmost pixel of a fully lit circle.
        if (ring)
        {
            if (stops[Stops].Color != last) stops[Stops].Color = last;
            if (stops[Stops + 1].Color != last) stops[Stops + 1].Color = last;
            return;
        }
        double end = Math.Min(1, x + edge);
        if (stops[Stops].Offset != end) stops[Stops].Offset = end;
        var transparent = Color.FromArgb(0, last.R, last.G, last.B);
        if (stops[Stops].Color != transparent) stops[Stops].Color = transparent;
    }
}
