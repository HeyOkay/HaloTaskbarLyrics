using SkiaSharp;

namespace TaskbarLyrics;

// The native Start mask, ring and lyrics use one palette and beat envelope.
internal sealed partial class SungGlow : IDisposable
{
    internal const int Stops = 8;
    internal const double Opacity = .5, RingOpacity = .30;
    internal static double NearRadius(double level) => 4 + 4 * level;
    internal static double FarRadius(double level) => 11 + 13 * level;
    internal static byte RingAlpha(double level) => (byte)(142.5 * (.5 + .5 * Math.Clamp(level, 0, 1)));
    readonly SKColor[] _ink = new SKColor[4];
    readonly float[] _fill = [0, 0, 0, 1];
    readonly SKPaint _paint = new() { IsAntialias = true };
    readonly SmoothOutline outline = new();
    readonly ControlGlow ringGlow = new();
    SKColor _accent, _secondary;

    internal void Configure(SKColor accent)
    {
        _accent = accent;
        accent.ToHsl(out var h, out var s, out var l);
        _secondary = SKColor.FromHsl((h + 45) % 360, s, l);
    }

    internal (byte R, byte G, byte B, byte A) Tint(double position, double time, double level, bool ring)
    {
        double wave = Math.Sin(2 * Math.PI * (position * 1.4 - time / 3.2));
        double w = .5 + (ring ? .18 : .5) * wave;
        byte Mix(byte a, byte b) => (byte)(a + (b - a) * w);
        return (Mix(_accent.Red, _secondary.Red), Mix(_accent.Green, _secondary.Green),
            Mix(_accent.Blue, _secondary.Blue),
            ring ? RingAlpha(level) : (byte)Math.Clamp((115 + 55 * w) * (.5 + .5 * level), 0, 255));
    }

    internal SKShader Fill(float x, float width, double fraction, SKColor sung, SKColor dim)
    {
        float edge = (float)(-.06 + fraction * 1.06);
        _fill[1] = Math.Clamp(edge, 0, 1);
        _fill[2] = Math.Clamp(edge + .06f, 0, 1);
        _ink[0] = _ink[1] = sung;
        _ink[2] = _ink[3] = dim;
        return SKShader.CreateLinearGradient(new(x, 0), new(x + Math.Max(1, width), 0),
            _ink, _fill, SKShaderTileMode.Clamp);
    }

    static byte Alpha(double opacity) => (byte)Math.Round(255 * Math.Clamp(opacity, 0, 1));

    internal void DrawRing(SKCanvas canvas, float x, float y, float scale, double fade, double press,
        double level, double attack, double envelope, double seconds, SKColor ink, bool enabled, bool light)
    {
        canvas.Save();
        canvas.Translate(x, y);
        canvas.Scale(scale * (float)((1 + .12 * level) * (1 - .55 * press)));
        const float radius = (15 - GlyphGlow.Stroke) / 2;
        _paint.Style = SKPaintStyle.Stroke;
        if (enabled)
        {
            double opacity = fade * GlyphGlow.HaloOpacity(level, .45, press);
            var pulse = GlyphGlow.At(level, true, attack);
            ringGlow.Accent(canvas, this, -7.5f, 0, 15, GlyphGlow.Stroke, true, true,
                seconds, envelope, opacity, ink, pulse.Opacity * opacity, pulse.Radius);
        }
        var alpha = fade * GlyphGlow.TaskbarInk(level, light);
        _paint.Color = ink.WithAlpha(Alpha(alpha));
        _paint.StrokeWidth = GlyphGlow.Stroke;
        outline.Draw(canvas,_paint,radius);
        if (press > 0)
        {
            _paint.Style = SKPaintStyle.Fill;
            _paint.Color = ink.WithAlpha(Alpha(alpha * press));
            canvas.DrawCircle(0, 0, radius, _paint);
        }
        canvas.Restore();
    }

    public void Dispose()
    {
        _paint.Dispose();
        outline.Dispose();
        ringGlow.Dispose();
    }
}
