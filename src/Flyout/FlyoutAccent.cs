using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace TaskbarLyrics;

// Each open card owns its WPF resources. Its controls share one gradient
// and beat envelope, without attaching hidden windows to the widget brush.
internal sealed class FlyoutAccent
{
    readonly SungGlow _wash;
    readonly BlurEffect _beat = new() { KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    readonly Ellipse _pulse;
    readonly Ellipse _outline;
    readonly Grid _ringLight = new() { IsHitTestVisible = false };
    readonly SolidColorBrush _accent;
    readonly double _ink;
    internal readonly Grid Ring = new() { Width = 32, Height = 32, IsHitTestVisible = false };
    internal readonly Grid Progress = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Width = 0, Height = 6, IsHitTestVisible = false
    };
    internal readonly DropShadowEffect Icon, Line;

    internal FlyoutAccent(Color accent, Color secondary, bool light)
    {
        _ink = GlyphGlow.RingInkOpacity(light);
        _accent = new SolidColorBrush(accent);
        _accent.Freeze();
        _wash = new SungGlow { Accent = accent, Secondary = secondary };
        Icon = Shadow(accent);
        Line = Shadow(accent);
        AddWash(5, _wash.Far);
        AddWash(3, _wash.Near);
        Ring.Children.Add(_ringLight);
        _pulse = new Ellipse { Stroke = _accent, StrokeThickness = GlyphGlow.Stroke, Effect = _beat };
        _outline = new Ellipse { Stroke = _accent, StrokeThickness = GlyphGlow.Stroke };
        Ring.Children.Add(_pulse);
        Ring.Children.Add(_outline);
    }

    static DropShadowEffect Shadow(Color accent) => new()
    {
        Color = accent, ShadowDepth = 0, RenderingBias = RenderingBias.Performance
    };

    void AddWash(double thickness, BlurEffect blur)
    {
        // Keep the masks concentric with the crisp outline. They never
        // participate in hit testing or extend the layout of the controls.
        _ringLight.Children.Add(new Ellipse
        {
            Margin = new Thickness((GlyphGlow.Stroke - thickness) / 2),
            Stroke = _wash.Ring, StrokeThickness = thickness, Effect = blur,
            Opacity = SungGlow.RingOpacity
        });
        Progress.Children.Add(new Border
        {
            Height = thickness, VerticalAlignment = VerticalAlignment.Center,
            Background = _wash.Ring, CornerRadius = new CornerRadius(thickness / 2), Effect = blur,
            Opacity = SungGlow.RingOpacity
        });
    }

    internal double InkOpacity(bool hot) => hot ? 1 : _ink;

    internal void Update(double seconds, double level, double glowLevel, double attack, bool enabled, bool hover)
    {
        var glow = GlyphGlow.At(level, enabled, attack);
        if (enabled) _wash.Update(null, seconds, glowLevel);
        var visibility = enabled ? Visibility.Visible : Visibility.Hidden;
        if (_ringLight.Visibility != visibility) _ringLight.Visibility = Progress.Visibility = visibility;
        _outline.Opacity = InkOpacity(hover);
        double halo = GlyphGlow.HaloOpacity(level, .60, hover ? 1 : 0);
        _ringLight.Opacity = halo;
        _pulse.Opacity = Math.Min(1, glow.Opacity * halo + (enabled && hover ? .15 : 0));
        _beat.Radius = glow.Radius;
        Icon.BlurRadius = Line.BlurRadius = glow.Radius;
        Icon.Opacity = glow.Opacity * .55 * GlyphGlow.HaloOpacity(level, .80);
        Line.Opacity = glow.Opacity * GlyphGlow.HaloOpacity(level, .45);
    }
}
