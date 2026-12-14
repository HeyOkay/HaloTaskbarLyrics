using SkiaSharp;
using System.IO.Compression;

namespace TaskbarLyrics;

// The ring's palette and three light layers, all following the exact ink path.
internal sealed partial class StartWash(SungGlow palette) : IDisposable
{
    const int Steps = 16;
    readonly SKBitmap?[] near = new SKBitmap[Steps + 1], far = new SKBitmap[Steps + 1], pulse = new SKBitmap[Steps + 1];
    readonly SKColor[] colors = new SKColor[SungGlow.Stops];
    const float Half = 6.75f, Corner = 1.5f;
    static readonly SKRect Outline = new(-Half, -Half, Half, Half);
    static readonly SKRect Bounds = new(-20, -20, 20, 20);
    readonly SKPaint paint = new() { BlendMode = SKBlendMode.SrcATop };
    readonly SKPaint beat = new() { BlendMode = SKBlendMode.SrcATop };
    internal readonly SKPath Glyph = CreateGlyph();

    static SKPath CreateGlyph()
    {
        using var path = new SKPathBuilder();
        path.AddRoundRect(Outline, Corner, Corner);
        path.MoveTo(0, -Half);
        path.LineTo(0, Half);
        path.MoveTo(-Half, 0);
        path.LineTo(Half, 0);
        return path.Detach();
    }

    int step;
    byte alpha;
    long phase = -1;

    internal void ResetPalette() => phase = -1;

    internal bool Update(double level, double seconds)
    {
        int nextStep = (int)Math.Round(Math.Clamp(level, 0, 1) * Steps);
        byte nextAlpha = SungGlow.RingAlpha(level);
        // A colour wave takes 3.2 seconds. Don't rebuild a native shader
        // on every display refresh, or at all while the button is static.
        long nextPhase = (long)(seconds * 30);
        if (phase == nextPhase && nextStep == step && alpha == nextAlpha) return false;
        if (phase != nextPhase)
        {
            for (int i = 0; i < colors.Length; i++)
            {
                var c = palette.Tint((double)i / (colors.Length - 1), seconds, level, ring: true);
                colors[i] = new SKColor(c.R, c.G, c.B);
            }
            using var shader = SKShader.CreateLinearGradient(new SKPoint(-7.5f, 0), new SKPoint(7.5f, 0),
                colors, SKShaderTileMode.Clamp);
            paint.Shader = shader;
            phase = nextPhase;
        }
        step = nextStep;
        alpha = nextAlpha;
        return true;
    }

    internal void Draw(SKCanvas canvas, double opacity, GlyphGlow glow, SKColor accent)
    {
        if (phase < 0 || opacity <= 0 || glow.Opacity <= 0) return;
        paint.Color = SKColors.White.WithAlpha((byte)Math.Round(alpha * SungGlow.RingOpacity * opacity));
        var sampling = new SKSamplingOptions(SKFilterMode.Linear);
        canvas.DrawBitmap(far[step]!, Bounds, sampling, paint);
        canvas.DrawBitmap(near[step]!, Bounds, sampling, paint);
        double quiet = GlyphGlow.At(0, true).Radius;
        double range = GlyphGlow.At(1, true).Radius - quiet;
        int index = (int)Math.Round(Math.Clamp((glow.Radius - quiet) / range, 0, 1) * Steps);
        beat.Color = accent.WithAlpha((byte)Math.Round(255 * glow.Opacity * opacity));
        canvas.DrawBitmap(pulse[index]!, Bounds, sampling, beat);
    }

    // Only the alpha masks are invariant. Colour, sound and scale stay live.
    const int Scale = 4, Size = 40 * Scale;
    internal void LoadMasks()
    {
        using var resource = typeof(StartWash).Assembly.GetManifestResourceStream("StartMasks.br")
            ?? throw new InvalidDataException("Missing Start masks");
        using var reader = new BrotliStream(resource, CompressionMode.Decompress);
        for (int i = 0; i <= Steps; i++)
        {
            far[i] = Read();
            near[i] = Read();
            pulse[i] = Read();
        }

        unsafe SKBitmap Read()
        {
            var mask = new SKBitmap(new SKImageInfo(Size, Size, SKColorType.Alpha8, SKAlphaType.Premul));
            reader.ReadExactly(new Span<byte>((void*)mask.GetPixels(), Size * Size));
            mask.SetImmutable();
            return mask;
        }
    }

    public void Dispose()
    {
        paint.Dispose();
        beat.Dispose();
        Glyph.Dispose();
        foreach (var filter in near) filter?.Dispose();
        foreach (var filter in far) filter?.Dispose();
        foreach (var filter in pulse) filter?.Dispose();
    }
}
