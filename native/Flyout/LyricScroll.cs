namespace TaskbarLyrics;

// Coordinates in the lyric viewport, independent of DPI and player position.
internal readonly record struct LyricScroll(float Height, float Content, float Range)
{
    const float Margin = 6;
    internal bool Enabled => Range > 0;
    internal float ThumbHeight => Enabled ? Math.Clamp(Height * Height / (Content + Height), 28, Height - 2 * Margin) : 0;
    float Travel => Height - 2 * Margin - ThumbHeight;
    internal float Top(float listY) => Margin + (Enabled ? Math.Clamp(-listY / Range, 0, 1) * Travel : 0);
    internal float Grab(float pointer, float listY)
    {
        float offset = pointer - Top(listY);
        return offset >= 0 && offset <= ThumbHeight ? offset : ThumbHeight / 2;
    }
    internal float Drag(float pointer, float grab) =>
        Travel > 0 ? -Range * Math.Clamp((pointer - grab - Margin) / Travel, 0, 1) : 0;
    internal float Wheel(float from, int delta, float step) =>
        Math.Clamp(from + delta / 120f * step, -Range, 0);
}
