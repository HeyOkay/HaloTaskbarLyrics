using SkiaSharp;

namespace TaskbarLyrics;

// Only decoded frames can replace the visible cover. Keep at most one
// successor during a fade (for example, a larger copy of the thumbnail).
internal sealed class CoverDissolve
{
    internal const double Duration = .32;
    internal int Request { get; private set; }
    internal CoverArt? Current { get; private set; }
    internal CoverArt? Previous { get; private set; }
    internal bool Moving => Previous != null;
    CoverArt? queued;
    bool pending, received;
    double start;

    internal int Begin()
    {
        queued?.Dispose();
        queued = null;
        pending = received = false;
        return ++Request;
    }

    internal void Offer(int request, CoverArt art, double now)
    {
        if (request != Request) { art.Dispose(); return; }
        received = true;
        Change(art, now);
    }

    internal void Finish(int request, double now)
    {
        if (request == Request && !received) Change(null, now);
    }

    void Change(CoverArt? art, double now)
    {
        if (Moving)
        {
            queued?.Dispose();
            queued = art;
            pending = true;
            return;
        }
        Previous = Current;
        Current = art;
        start = now;
    }

    internal float Progress(double now)
    {
        if (!Moving) return 1;
        float t = (float)Math.Clamp((now - start) / Duration, 0, 1);
        if (t < 1) return t * t * (3 - 2 * t);
        Previous!.Dispose();
        Previous = null;
        if (!pending) return 1;
        pending = false;
        Change(queued, now);
        queued = null;
        return Moving ? 0 : 1;
    }

    internal void Clear()
    {
        Begin();
        Current?.Dispose();
        Previous?.Dispose();
        Current = Previous = null;
    }

    // Add the two premultiplied images on a transparent layer. This also
    // dissolves the translucent margins of a widescreen thumbnail.
    internal static void Blend(SKCanvas canvas, SKRect rect, bool compact, SKPaint paint,
        CoverArt from, CoverArt to, float progress)
    {
        byte alpha = (byte)Math.Round(progress * 255);
        canvas.SaveLayer(rect, null);
        Frame(from, (byte)(255 - alpha), SKBlendMode.SrcOver);
        Frame(to, alpha, SKBlendMode.Plus);
        canvas.Restore();
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.Color = SKColors.White;

        void Frame(CoverArt art, byte opacity, SKBlendMode mode)
        {
            if (opacity == 0) return;
            paint.Color = SKColors.White.WithAlpha(opacity);
            paint.BlendMode = mode;
            bool wide = art.Large.Width != art.Large.Height;
            if (wide)
            {
                // Apply the alpha once to the complete image and wash.
                canvas.SaveLayer(rect, paint);
                paint.Color = SKColors.White;
                paint.BlendMode = SKBlendMode.SrcOver;
            }
            art.Draw(canvas, rect, compact, paint);
            if (wide) canvas.Restore();
        }
    }
}
