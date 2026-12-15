// Adapted from HaloBattery's WidgetHighlight and WidgetSurface.Pill.
// The rim follows pointer state immediately. Only the fill transitions.
namespace HaloBattery.Host.Surfaces;

internal struct WidgetHighlight
{
    internal const int Duration = 83;
    double start;
    float from, target;
    internal float Fill { readonly get; private set; }
    internal bool Active { readonly get; private set; }
    internal readonly bool Moving => Fill != target;
    internal readonly bool Visible => Active || Fill > 0;

    static int Inset(int height, float scale) =>
        Math.Min((int)Math.Round(4 * scale, MidpointRounding.AwayFromZero), height / 12);

    // Explorer's regular button is 40 DIPs on a 48 DIP taskbar. The tray
    // and manual positioning supply anchors, not the size of the button.
    internal static int ButtonSize(int height, float scale) =>
        Math.Min((int)MathF.Round(40 * scale), height - 2 * Inset(height, scale));

    internal bool Update(double now, bool over, bool pressed, bool light, bool? animate = null)
    {
        bool changed = Active != over;
        Active = over;
        float before = Fill;
        if (Moving)
        {
            float t = Math.Clamp((float)((now - start) / Duration), 0, 1);
            Fill = t == 1 ? target : from + (target - from) * t;
        }
        float next = !over ? 0 : light ? (pressed ? 76 : 128) : (pressed ? 10 : 15);
        if (target != next)
        {
            start = now;
            from = Fill;
            target = next;
            animate ??= NativeSurfaceInterop.AnimationsEnabled();
        }
        if (animate == false) Fill = target;
        return changed || before != Fill;
    }

    private static float CornerCoverage(int x, int y, float radius, float inset)
    {
        float r = radius - inset;
        if (r <= 0) return 0;
        float dx = radius - Math.Max(x, y), dy = radius - Math.Min(x, y);
        const int strips = 8;
        float area = 0;
        for (int i = 0; i < strips; i++)
        {
            float u = Math.Max(0, dx - (i + .5f) / strips);
            float v = MathF.Sqrt(Math.Max(0, r * r - u * u));
            area += Math.Clamp(v - dy + 1, 0, 1);
        }
        return area / strips;
    }

    internal readonly void Paint(Span<uint> pixels, int width, int height, float center,
        int slot, float scale, bool light, int margin = 0)
    {
        if (!Visible) return;
        int four = (int)Math.Round(4 * scale, MidpointRounding.AwayFromZero);
        int inset = Math.Max(margin, Inset(height, scale));
        int w = Math.Min(Math.Min(width, slot), height - 2 * inset);
        if (w < 2) return;
        int h = w;
        int top = (height - h) / 2;
        int left = Math.Clamp((int)MathF.Floor(center - w / 2f + .5f), 0, width - w);
        int corner = Math.Min(four, h / 2);
        // Use the same outer arc at every glyph size. Only DPI and the
        // physical bounds of a compact taskbar can change the radius.
        float radius = Math.Min(corner * 1.2f, Math.Min(w, h) / 2f);
        float gradient = Math.Max(1, corner * .75f);
        int upper = light ? 15 : 26, lower = light ? 5 : 15;
        for (int y = 0; y < h; y++)
        {
            float t = Math.Clamp(((y + .5f) / gradient - .33f) / .67f, 0, 1);
            float rim = Active ? upper + (lower - upper) * t : 0;
            var row = pixels.Slice((y + top) * width + left, w);
            for (int x = 0; x < w; x++)
            {
                int dx = Math.Min(x, w - 1 - x), dy = Math.Min(y, h - 1 - y);
                float outer = 1, inside = dx == 0 || dy == 0 ? 0 : 1;
                if (dx < radius && dy < radius)
                {
                    outer = CornerCoverage(dx, dy, radius, 0);
                    inside = CornerCoverage(dx, dy, radius, 1);
                }
                float border = outer - inside;
                float white = Fill * inside;
                int alpha = (int)MathF.Round(white + rim * border);
                if (alpha == 0) continue;
                // The light theme uses a black rim, the dark theme a white one.
                int ink = light ? (int)MathF.Round(white) : alpha;
                uint background = row[x];
                int Blend(int channel, int source) =>
                    source + (((int)(background >> channel) & 255) * (255 - alpha) + 127) / 255;
                row[x] = (uint)(Blend(24, alpha) << 24 | Blend(16, ink) << 16 | Blend(8, ink) << 8 | Blend(0, ink));
            }
        }
    }
}
