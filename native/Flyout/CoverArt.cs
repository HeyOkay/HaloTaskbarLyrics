using SkiaSharp;

namespace TaskbarLyrics;

// All filtering is done once on a worker, never on a frame of the animation.
internal sealed partial class CoverArt(SKBitmap large, SKBitmap small, SKBitmap? wash) : IDisposable
{
    internal SKBitmap Large => large;

    internal static CoverArt? Decode(byte[] bytes, int displaySize)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return null;
        var info = codec.Info;
        int side = Math.Max(info.Width, info.Height);
        var size = codec.GetScaledDimensions(Math.Min(1, 1024f / Math.Max(1, side)));
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 16_777_216) return null;
        using var image = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height));
        if (image == null) return null;
        int target = Math.Clamp(displaySize, 64, 1024);
        var full = Resize(image, target);
        if (full == null) return null;
        var preview = Resize(full, Math.Max(64, (int)Math.Ceiling(target * (44d / 356))));
        if (preview == null) { full.Dispose(); return null; }
        // A tiny colour wash extends behind a wide or vertical frame. This
        // avoids black bars and keeps all four edges of the video visible.
        return new(full, preview, full.Width == full.Height ? null : Resize(preview, 8));
    }

    static SKBitmap? Resize(SKBitmap source, int target)
    {
        int side = Math.Max(source.Width, source.Height);
        // Prefilter large reductions in stages to avoid aliasing thin lines.
        if (side > target * 2)
        {
            using var half = source.Resize(new SKImageInfo(Math.Max(1, source.Width / 2),
                Math.Max(1, source.Height / 2)), new SKSamplingOptions(SKFilterMode.Linear));
            return half == null ? null : Resize(half, target);
        }
        int Scale(int n) => Math.Max(1, (int)Math.Round(n * (double)target / side));
        return source.Resize(new SKImageInfo(Scale(source.Width), Scale(source.Height)),
            new SKSamplingOptions(SKCubicResampler.CatmullRom));
    }

    internal static SKRect Fit(SKRect area, int width, int height)
    {
        float scale = Math.Min(area.Width / width, area.Height / height);
        float w = width * scale, h = height * scale;
        return SKRect.Create(area.MidX - w / 2, area.MidY - h / 2, w, h);
    }

    internal void Draw(SKCanvas canvas, SKRect area, bool compact, SKPaint paint)
    {
        var image = compact ? small : large;
        var filter = new SKSamplingOptions(SKFilterMode.Linear);
        if (wash != null)
        {
            var color = paint.Color;
            paint.Color = color.WithAlpha((byte)(color.Alpha * .45f));
            canvas.DrawBitmap(wash, area, filter, paint);
            paint.Color = color;
        }
        canvas.DrawBitmap(image, Fit(area, image.Width, image.Height), filter, paint);
    }

    public void Dispose()
    {
        wash?.Dispose();
        small.Dispose();
        large.Dispose();
    }
}
