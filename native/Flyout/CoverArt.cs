using SkiaSharp;

namespace TaskbarLyrics;

// All filtering is done once on a worker, never on a frame of the animation.
internal sealed partial class CoverArt(SKBitmap large, SKBitmap small, SKBitmap? wash) : IDisposable
{
    internal SKBitmap Large => large;

    // The compact bitmap is already filtered. Keep it and the tiny wash,
    // with no second decode or bitmap copy on the UI thread.
    internal void KeepPreviewOnly()
    {
        if (ReferenceEquals(large, small)) return;
        large.Dispose();
        large = small;
    }

    internal static CoverArt? Decode(byte[] bytes, int displaySize, bool youtubeWide = false)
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
        using var unboxed = youtubeWide ? RemovePadding(image) : null;
        var full = Resize(unboxed ?? image, target);
        if (full == null) return null;
        var preview = Resize(full, Math.Max(64, (int)Math.Ceiling(target * (44d / 356))));
        if (preview == null) { full.Dispose(); return null; }
        // A tiny colour wash extends behind a wide or vertical frame. This
        // avoids black bars and keeps all four edges of the video visible.
        return new(full, preview, full.Width == full.Height ? null : Resize(preview, 8));
    }

    // hqdefault can be a 16:9 picture inside a 4:3 JPEG. Only discard
    // verified black padding when the player itself supplied a wide image.
    static SKBitmap? RemovePadding(SKBitmap image)
    {
        int w = image.Width, h = image.Height;
        if (w * 3 != h * 4 || h < 90) return null;
        int padding = h / 8;
        for (int y = 0; y < padding - 2; y += 2)
            if (!BlackRow(y) || !BlackRow(h - 1 - y)) return null;
        var frame = new SKBitmap();
        if (image.ExtractSubset(frame, new SKRectI(0, padding, w, h - padding))) return frame;
        frame.Dispose();
        return null;

        bool BlackRow(int y)
        {
            int sum = 0;
            for (int x = 0; x < w; x += 3)
            {
                var p = image.GetPixel(x, y);
                sum += p.Red + 2 * p.Green + p.Blue;
            }
            return sum <= (w + 2) / 3 * 4 * 12;
        }
    }

    // Compare low-frequency colour blocks. The player thumbnail can be
    // blurred, JPEG-compressed and a pixel or two narrower than 16:9.
    internal bool Matches(SKBitmap original)
    {
        if (Math.Abs((double)original.Width / original.Height - (double)large.Width / large.Height) > .08)
            return false;
        using var a = Sample(original);
        using var b = Sample(large);
        if (a == null || b == null) return false;
        long error = 0;
        for (int y = 0; y < 9; y++)
            for (int x = 0; x < 16; x++)
            {
                var p = a.GetPixel(x, y);
                var q = b.GetPixel(x, y);
                error += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue);
            }
        return error <= 16 * 9 * 3 * 20;

        static SKBitmap? Sample(SKBitmap bitmap)
        {
            using var reduced = Resize(bitmap, 32);
            return reduced?.Resize(new SKImageInfo(16, 9), new SKSamplingOptions(SKFilterMode.Linear));
        }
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
        if (!ReferenceEquals(large, small)) large.Dispose();
    }
}
