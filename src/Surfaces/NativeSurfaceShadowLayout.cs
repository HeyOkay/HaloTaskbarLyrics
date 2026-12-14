namespace HaloBattery.Host.Surfaces;

internal readonly record struct NativeSurfaceShadowLayout(int Width, int Height, int Padding, int ContentWidth, int ContentHeight, float Scale)
{
    internal long Bytes => (long)Width * Height * 4;
    internal static NativeSurfaceShadowLayout Create(int width, int height, float scale)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || !float.IsFinite(scale) || scale is < .5f or > 8)
            throw new ArgumentOutOfRangeException(nameof(width), "Invalid native shadow dimensions or DPI.");
        int padding = (int)Math.Round(80 * scale);
        int fullWidth = checked(width + 2 * padding), fullHeight = checked(height + 2 * padding);
        if ((long)fullWidth * fullHeight > 16_777_216)
            throw new ArgumentOutOfRangeException(nameof(width), "Native shadow exceeds its bounded 1x raster budget.");
        return new(fullWidth, fullHeight, padding, width, height, scale);
    }
}
