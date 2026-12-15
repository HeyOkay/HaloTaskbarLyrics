using System.Globalization;
using HaloBattery.Host.Surfaces;
using SkiaSharp;

namespace TaskbarLyrics;

// Shape and rasterize only when a line or its physical size changes. Every
// animation pass samples the same coverage, including font fallback runs.
internal sealed partial class LyricMask : IDisposable
{
    readonly SKBitmap _mask;
    readonly float _size;
    readonly int _pad;
    readonly List<(SKRect Source, int Left)> _parts = [];
    SKBitmap? _letters;
    LyricGlow? glow;
    LyricDissolve? dissolve;
    internal float Width { get; }

    internal LyricMask(string text, SKTypeface face, float sizeDip, float scale, float available, bool animate)
    {
        float minimum = Math.Max(9, sizeDip * .65f);
        float size = sizeDip * scale;
        float Measure(string s) => NativeSurfaceText.Measure(s, face, size, "Segoe UI");
        float width = Measure(text);
        if (width > available && sizeDip > minimum)
        {
            // The original fit loop decrements by half a DIP, including
            // its last step across the 65% threshold.
            float steps = MathF.Ceiling(2 * Math.Min(sizeDip - minimum, sizeDip * (1 - available / width)));
            size = (sizeDip - steps * .5f) * scale;
            width = Measure(text);
        }
        if (width > available)
        {
            int[] starts = StringInfo.ParseCombiningCharacters(text);
            int lo = 0, hi = starts.Length;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (Measure(text[..starts[mid]] + "…") <= available) lo = mid;
                else hi = mid;
            }
            text = text[..starts[lo]] + "…";
            width = Measure(text);
        }
        _size = size;
        Width = width;
        _pad = (int)Math.Ceiling(size / 2);
        int height = (int)Math.Ceiling(size) * 2;
        _mask = new SKBitmap(new SKImageInfo((int)Math.Ceiling(width) + 2 * _pad, height,
            SKColorType.Alpha8, SKAlphaType.Premul));
        using var font = new SKFont(face, size) { Hinting = SKFontHinting.None, LinearMetrics = true };
        var metrics = font.Metrics;
        // Use the visible tops of x/H, as the preview does. Measure at
        // large em size to avoid rounding these heights to whole pixels.
        using var unit = new SKFont(face, 1024) { Hinting = SKFontHinting.None, LinearMetrics = true };
        unit.MeasureText("x", out var xBounds);
        unit.MeasureText("H", out var hBounds);
        float xHeight = xBounds.Top < 0 ? -xBounds.Top * size / 1024 : metrics.XHeight;
        float capHeight = hBounds.Top < 0 ? -hBounds.Top * size / 1024 : metrics.CapHeight;
        float baseline = height / 2f + (xHeight + capHeight) * .25f;
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        SmoothInk.Rasterize(_mask, canvas =>
        {
            NativeSurfaceText.DrawBlob(canvas, text, face, size, _pad, MathF.Round(baseline), paint);
        });
        _mask.SetImmutable();
        if (animate && !BuildLetters(text, face, baseline)) Partition();
    }

    // At small sizes neighbouring glyphs can touch without forming a
    // ligature. Store individual glyphs once, preserving each fractional
    // origin and kerning, so even these letters rise independently.
    bool BuildLetters(string text, SKTypeface face, float baseline)
    {
        if (text.Length > 128 || text.Any(c => c >= 0x590 && c < 0x2000 || char.IsSurrogate(c))) return false;
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        if (starts.Length < 2) return false;
        int pad = Math.Max(2, _pad / 2);
        int stride = (int)Math.Ceiling(_size * 2) + 2 * pad;
        if ((long)stride * starts.Length * _mask.Height > 1_048_576) return false;
        var bitmap = new SKBitmap(new SKImageInfo(stride * starts.Length, _mask.Height,
            SKColorType.Alpha8, SKAlphaType.Premul));
        try
        {
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            SmoothInk.Rasterize(bitmap, canvas =>
            {
                for (int i = 0; i < starts.Length; i++)
                {
                    int end = i + 1 == starts.Length ? text.Length : starts[i + 1];
                    string element = text[starts[i]..end];
                    if (string.IsNullOrWhiteSpace(element)) continue;
                    float advance = NativeSurfaceText.Measure(element, face, _size, "Segoe UI");
                    float left = NativeSurfaceText.Measure(text[..end], face, _size, "Segoe UI") - advance;
                    int pixel = (int)Math.Floor(left);
                    int origin = i * stride;
                    NativeSurfaceText.DrawBlob(canvas, element, face, _size, origin + pad + left - pixel,
                        MathF.Round(baseline), paint);
                    _parts.Add((SKRect.Create(origin, 0, stride, bitmap.Height), _pad + pixel - pad));
                }
            });
            bitmap.SetImmutable();
            _letters = bitmap;
            return true;
        }
        catch (Exception ex)
        {
            Diag.Write("Letter rendering: " + ex.Message);
            _parts.Clear();
            bitmap.Dispose();
            return false;
        }
    }

    // Keep joined scripts in their original shaped runs.
    unsafe void Partition()
    {
        byte* pixels = (byte*)_mask.GetPixels();
        int left = -1;
        for (int x = 0; x <= _mask.Width; x++)
        {
            bool ink = false;
            if (x < _mask.Width)
                for (int y = 0; y < _mask.Height; y++)
                    if (pixels[y * _mask.RowBytes + x] != 0) { ink = true; break; }
            if (ink && left < 0) left = x;
            if (ink || left < 0) continue;
            _parts.Add((new(left, 0, x, _mask.Height), left));
            left = -1;
        }
    }

    internal void DrawGlow(SKCanvas canvas, float x, float y, float scale, SungGlow palette,
        double fill, double time, double level, double opacity, double fresh = 0, float captionFocus = -1)
    {
        glow ??= new LyricGlow(_mask, scale);
        glow.Draw(canvas, x, y, scale, _pad, Width, palette, fill, time, level, opacity,
            (float)fresh, LyricGlow.Trail(_size), captionFocus: captionFocus);
    }

    internal void Dissolve(SKCanvas canvas, float x, float centerY, float scale, double radius,
        SKColor sung, double opacity)
    {
        dissolve ??= new LyricDissolve(_mask, scale);
        dissolve.Draw(canvas, x - _pad, centerY, (float)(radius * scale / 3), sung, opacity);
    }

    internal void ReleaseDissolve()
    {
        dissolve?.Dispose();
        dissolve = null;
    }

    internal void Draw(SKCanvas canvas, float x, float centerY, SKPaint paint)
    {
        var rect = SKRect.Create(x - _pad, centerY - _mask.Height / 2f, _mask.Width, _mask.Height);
        SmoothInk.Blit(canvas,_mask,SKRect.Create(_mask.Width,_mask.Height),rect,paint);
    }

    internal void Letters(SKCanvas canvas, float x, float y, SKPaint ink, SKPaint dim,
        double ageMs, bool rise, float scale)
    {
        if (_parts.Count == 0) { Draw(canvas, x, y, ink); return; }
        double step = Math.Min(rise ? 45 : 35, (rise ? 700d : 500d) / Math.Max(1, _parts.Count));
        double duration = rise ? 420 : 460;
        var color = dim.Color;
        for (int i = 0; i < _parts.Count; i++)
        {
            double elapsed = ageMs - (rise ? 40 : 60) - i * step;
            if (elapsed < 0) break;
            double t = Math.Clamp(1 - elapsed / duration, 0, 1);
            float motion = (float)(t * t * t - t * Math.Sin(Math.PI * t) * (rise ? .25 : .15));
            float dx = rise ? 0 : -3 * scale * motion;
            float dy = motion * (rise ? Math.Max(6 * scale, _size * .6f) : 8 * scale);
            var (part, left) = _parts[i];
            var dest = SKRect.Create(x - _pad + left + dx, y - _mask.Height / 2f + dy, part.Width, part.Height);
            dim.Color = color.WithAlpha((byte)(color.Alpha * Math.Min(1, elapsed / (rise ? 220 : 280))));
            SmoothInk.Blit(canvas,_letters ?? _mask,part,dest,elapsed >= duration ? ink : dim);
        }
        dim.Color = color;
    }

    public void Dispose()
    {
        glow?.Dispose();
        dissolve?.Dispose();
        _letters?.Dispose();
        _mask.Dispose();
    }
}
