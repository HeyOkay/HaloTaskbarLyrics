namespace TaskbarLyrics;

// Wrapped parts are centred in one block. Their motion and blur use
// the same horizontal coordinate, while karaoke follows reading order.
internal readonly record struct LyricEntrance(float Width, int Letters, bool Wrapped)
{
    internal (float Phase, float Delay) Sample(float partWidth, float left, float center, int index, bool rise)
    {
        float step = Math.Min(rise ? .045f : .035f, (rise ? .7f : .5f) / Letters);
        if (!Wrapped) return (Math.Clamp(left / Width, 0, 1), index * step);
        float phase = Math.Clamp(.5f + (center - partWidth / 2) / Width, 0, 1);
        return (phase, phase * (Letters - 1) * step);
    }
}
