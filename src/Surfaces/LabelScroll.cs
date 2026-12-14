using SkiaSharp;

namespace TaskbarLyrics;

internal readonly struct LabelScroll(float left, float size, float width, float textWidth)
{
    internal readonly float Left = left;
    internal readonly float Size = size;
    internal readonly float Width = width;
    internal readonly float Period = textWidth > width ? textWidth + 32 : 0;
    const double Hold = 1.5, Speed = 18, Ramp = .45;
    internal double Cycle => Hold + Period / Speed + Ramp;

    // The following copy slows to a stop exactly at the label's origin.
    internal float Offset(double age)
    {
        if (Period == 0 || age <= Hold) return 0;
        double t = age % Cycle - Hold;
        if (t <= 0) return 0;
        double remaining = Cycle - Hold - t;
        if (remaining < Ramp) return Period - (float)(Speed * remaining * remaining / (2 * Ramp));
        return (float)(Speed * (t < Ramp ? t * t / (2 * Ramp) : t - Ramp / 2));
    }

    internal void Draw(SKCanvas canvas, SmoothInk raster, string text, SKTypeface face, float baseline,
        float offset, SKColor color, SKPaint paint, float density)
    {
        if (Period == 0)
        {
            paint.Color = color;
            raster.Draw(canvas, text, face, Size, Left, baseline, paint, density);
            return;
        }
        // A fixed mask across both copies keeps the wrap invisible.
        const float fade = 10;
        float edge = Math.Min(.45f, fade / Width);
        var solid = color.WithAlpha(255);
        // Keep the first letter legible while the line is still at rest.
        byte leftAlpha = (byte)Math.Round(255 * Math.Clamp(1 - Math.Min(offset, Period - offset) / 5, 0, 1));
        using var mask = SKShader.CreateLinearGradient(new(Left, 0), new(Left + Width, 0),
            [solid.WithAlpha(leftAlpha), solid, solid, solid.WithAlpha(0)],
            [0, edge, 1 - edge, 1], SKShaderTileMode.Clamp);
        canvas.Save();
        canvas.ClipRect(SKRect.Create(Left, baseline - Size * 1.5f, Width, 2 * Size));
        paint.Color = SKColors.White.WithAlpha(color.Alpha);
        paint.Shader = mask;
        try
        {
            raster.Draw(canvas, text, face, Size, Left - offset, baseline, paint, density);
            if (Period - offset < Width + 1)
                raster.Draw(canvas, text, face, Size, Left + Period - offset, baseline, paint, density);
        }
        finally { paint.Shader = null; canvas.Restore(); }
    }
}
