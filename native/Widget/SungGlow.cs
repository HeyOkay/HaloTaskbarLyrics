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
    readonly SKColor[] _colors = new SKColor[Stops + 1], _ink = new SKColor[4], _ring = new SKColor[Stops];
    readonly float[] _stops = new float[Stops + 1], _fill = [0, 0, 0, 1];
    readonly SKPaint _paint = new() { IsAntialias = true };
    readonly SmoothOutline outline = new();
    readonly SKMaskFilter?[] _blur = new SKMaskFilter[97];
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

    internal SKShader Wash(float x, float width, double fraction, double seconds, double level)
    {
        double edge = Math.Clamp(-.06 + fraction * 1.06, 0, 1);
        for (int i = 0; i < Stops; i++)
        {
            _stops[i] = (float)(edge * i / (Stops - 1));
            var c = Tint(_stops[i], seconds, level, false);
            _colors[i] = new(c.R, c.G, c.B, c.A);
        }
        _stops[Stops] = (float)Math.Min(1, edge + .06);
        _colors[Stops] = _colors[Stops - 1].WithAlpha(0);
        return SKShader.CreateLinearGradient(new(x, 0), new(x + Math.Max(1, width), 0),
            _colors, _stops, SKShaderTileMode.Clamp);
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
            for (int i = 0; i < Stops; i++)
            {
                var c = Tint(i / (double)(Stops - 1), seconds, envelope, true);
                _ring[i] = new(c.R, c.G, c.B, c.A);
            }
            double opacity = fade * GlyphGlow.HaloOpacity(level, .45, press);
            using var shader = SKShader.CreateLinearGradient(new(-7.5f, 0), new(7.5f, 0),
                _ring, SKShaderTileMode.Clamp);
            _paint.Shader = shader;
            _paint.Color = SKColors.White.WithAlpha(Alpha(RingOpacity * opacity));
            BlurCircle(8, 5, FarRadius(envelope));
            BlurCircle(7.5f, 3, NearRadius(envelope));
            _paint.Shader = null;
            var pulse = GlyphGlow.At(level, true, attack);
            _paint.Color = ink.WithAlpha(Alpha(pulse.Opacity * opacity));
            BlurCircle(radius, GlyphGlow.Stroke, pulse.Radius);
            _paint.MaskFilter = null;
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

        void BlurCircle(float r, float stroke, double blur)
        {
            int index = Math.Clamp((int)Math.Round(blur * 4), 1, _blur.Length - 1);
            _paint.StrokeWidth = stroke;
            _paint.MaskFilter = _blur[index] ??= SKMaskFilter.CreateBlur(SKBlurStyle.Normal, index / 12f);
            canvas.DrawCircle(0, 0, r, _paint);
        }
    }

    public void Dispose()
    {
        _paint.Dispose();
        outline.Dispose();
        foreach (var filter in _blur) filter?.Dispose();
    }
}
