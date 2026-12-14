using SkiaSharp;

namespace TaskbarLyrics;

// Keep only the text and scroll positions, never a bitmap of the panel.
internal sealed class TrackLabel
{
    readonly record struct Frame(string Text, LabelScroll Layout, float Offset, float Weight);
    readonly List<Frame> retiring = new(3);
    string text = "";
    LabelScroll layout;
    double since;
    float offset, progress = 1;

    internal void Clear()
    {
        retiring.Clear();
        text = "";
        progress = 1;
        offset = 0;
    }

    internal void Set(string value, LabelScroll next, double now)
    {
        // A second metadata packet can correct the player or the album.
        // Only a new visible label starts another transition.
        if (value != text)
        {
            // Freeze the actual mixture on rapid skips, including the
            // outgoing scroll positions. Drop sub-pixel alpha contributions.
            for (int i = retiring.Count - 1; i >= 0; --i)
            {
                var f = retiring[i];
                float weight = f.Weight * (1 - progress);
                if (weight < 1 / 255f) retiring.RemoveAt(i);
                else retiring[i] = f with { Weight = weight };
            }
            if (text.Length != 0 && progress >= 1 / 255f)
                retiring.Add(new(text, layout, offset, progress));
            progress = retiring.Count == 0 ? 1 : 0;
            text = value;
            since = now;
            offset = 0;
        }
        layout = next;
    }

    internal bool Advance(double now)
    {
        float next = layout.Offset(now - since);
        bool changed = next != offset;
        offset = next;
        if (retiring.Count == 0) return changed;
        float t = (float)Math.Clamp((now - since) / CoverDissolve.Duration, 0, 1);
        progress = t * t * (3 - 2 * t);
        if (t >= 1) retiring.Clear();
        return true;
    }

    internal void Draw(SKCanvas canvas, SmoothInk raster, SKTypeface face, float baseline,
        SKColor color, SKPaint paint, float density)
    {
        if (retiring.Count == 0)
        {
            layout.Draw(canvas, raster, text, face, baseline, offset, color, paint, density);
            return;
        }
        // Add premultiplied glyph masks on an isolated row so overlapping
        // strokes keep their brightness and never lighten the acrylic.
        var area = SKRect.Create(layout.Left - 1, baseline - 1.5f * layout.Size, layout.Width + 2, layout.Size * 2);
        canvas.Save();
        canvas.ClipRect(area);
        canvas.SaveLayer(area, null);
        paint.BlendMode = SKBlendMode.Plus;
        try
        {
            foreach (var f in retiring)
                f.Layout.Draw(canvas, raster, f.Text, face, baseline, f.Offset,
                    color.WithAlpha((byte)Math.Round(color.Alpha * f.Weight * (1 - progress))), paint, density);
            if (progress > 0)
                layout.Draw(canvas, raster, text, face, baseline, offset,
                    color.WithAlpha((byte)Math.Round(color.Alpha * progress)), paint, density);
        }
        finally
        {
            paint.BlendMode = SKBlendMode.SrcOver;
            canvas.Restore();
            canvas.Restore();
        }
    }
}
