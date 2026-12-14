using System.Runtime.InteropServices;
using SkiaSharp;

namespace TaskbarLyrics;

// SMTC may send the player's own icon while the real artwork is loading.
// Compare colours, not just the luminance hash used for stale album art.
internal static class SourceIcon
{
    const int Side = 24;
    sealed record Reference(string Source, SKColor[]? Pixels);
    static volatile Reference? last;

    internal static bool Matches(string source, SKBitmap image, ulong? look)
    {
        if (image.Width != image.Height || source.Length == 0) return false;
        // Chrome's transient Windows 256px thumbnail. Also handle installations
        // whose AppsFolder entry is missing or uses another profile's ID.
        if (source.Contains("chrome", StringComparison.OrdinalIgnoreCase) &&
            (image.Width == 256 && look == 0x48E27B6DCCBCCC58UL || ChromeColours(image))) return true;
        var icon = last;
        if (icon?.Source != source) last = icon = new(source, ReadIcon(source));
        if (icon.Pixels == null) return false;
        using var sample = image.Resize(new SKImageInfo(Side, Side), new SKSamplingOptions(SKFilterMode.Linear));
        if (sample == null) return false;
        int count = 0, error = 0;
        for (int i = 0; i < icon.Pixels.Length; i++)
        {
            var a = icon.Pixels[i];
            if (a.Alpha < 200) continue;
            var b = sample.GetPixel(i % Side, i / Side);
            error += Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue)
                + 255 - b.Alpha;
            count++;
        }
        return count >= 64 && error <= count * 30;
    }

    static bool ChromeColours(SKBitmap image)
    {
        SKColor At(float x, float y) => image.GetPixel((int)(image.Width * x), (int)(image.Height * y));
        var center = At(.5f, .5f);
        if (center.Blue < 160 || center.Blue < center.Red + 80) return false;
        ReadOnlySpan<float> radii = [.32f, .25f, .18f];
        foreach (float d in radii)
        {
            var red = At(.5f, .5f - d);
            var yellow = At(.5f + d * .86f, .5f + d * .5f);
            var green = At(.5f - d * .86f, .5f + d * .5f);
            if (red.Red > 180 && red.Green < 125 && red.Blue < 120 &&
                yellow.Red > 195 && yellow.Green > 135 && yellow.Blue < 110 &&
                green.Green > 110 && green.Red < 105 && green.Blue < 145) return true;
        }
        return false;
    }

    static SKColor[]? ReadIcon(string source)
    {
        using var bitmap = ReadBitmap(source);
        return bitmap?.Pixels;
    }

    // IShellItemImageFactory::GetImage(SIIGBF_ICONONLY). Only resolve local
    // application IDs, never paths or URLs from a media session. Call on a
    // worker and transfer only the resized pixels, never the shell handles.
    internal static unsafe SKBitmap? ReadBitmap(string source, int playerSize = 0)
    {
        if (source.Length is 0 or > 128 || source.AsSpan().ContainsAny("\\/:\0") || source is "." or "..") return null;
        Guid iid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
        if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + source, 0, in iid, out var factory) < 0) return null;
        nint bitmap = 0;
        try
        {
            var table = *(nint**)factory;
            var getImage = (delegate* unmanaged[Stdcall]<nint, long, uint, nint*, int>)table[3];
            // Preserve the artwork signature path; request the largest shell
            // resource for display so thin details survive the final filter.
            long side = playerSize > 0 ? 256 : 64;
            if (getImage(factory, (side << 32) | side, 4, &bitmap) < 0 || bitmap == 0) return null;
            int* info = stackalloc int[10 + 256];
            new Span<int>(info, 266).Clear();
            info[0] = 40;
            nint dc = CreateCompatibleDC(0);
            if (dc == 0) return null;
            try
            {
                if (GetDIBits(dc, bitmap, 0, 0, 0, info, 0) == 0 || info[1] is < 1 or > 256 ||
                    info[2] is < 1 or > 256) return null;
                using var icon = new SKBitmap(info[1], info[2], SKColorType.Bgra8888, SKAlphaType.Premul);
                info[2] = -icon.Height;
                info[3] = 0x200001;
                info[4] = 0;
                if (GetDIBits(dc, bitmap, 0, icon.Height, icon.GetPixels(), info, 0) != icon.Height) return null;
                if (playerSize > 0) return ScalePlayerIcon(icon, playerSize);
                return icon.Resize(new SKImageInfo(Side, Side), new SKSamplingOptions(SKFilterMode.Linear));
            }
            finally { DeleteDC(dc); }
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            Marshal.Release(factory);
        }
    }

    // Integrate each destination pixel over the original premultiplied BGRA.
    // Coordinates in 1/size units give exact fractional weights even at 125%.
    internal static unsafe SKBitmap? ScalePlayerIcon(SKBitmap icon, int size)
    {
        int w = icon.Width, h = icon.Height;
        if (w is < 1 or > 256 || h is < 1 or > 256 || size is < 1 or > 256 ||
            icon.ColorType != SKColorType.Bgra8888 || icon.AlphaType != SKAlphaType.Premul) return null;
        var target = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (size >= Math.Min(w, h)) return icon.Resize(target, new SKSamplingOptions(SKCubicResampler.Mitchell));
        var result = new SKBitmap(target);
        byte* src = (byte*)icon.GetPixels(), dst = (byte*)result.GetPixels();
        int area = w * h;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int left = x * w, top = y * h, right = left + w, bottom = top + h;
            int b = 0, g = 0, r = 0, a = 0;
            for (int j = top / size; j * size < bottom; j++)
            {
                int dy = Math.Min(bottom, (j + 1) * size) - Math.Max(top, j * size);
                for (int i = left / size; i * size < right; i++)
                {
                    int dx = Math.Min(right, (i + 1) * size) - Math.Max(left, i * size);
                    int weight = dx * dy;
                    byte* pixel = src + j * icon.RowBytes + i * 4;
                    b += pixel[0] * weight; g += pixel[1] * weight;
                    r += pixel[2] * weight; a += pixel[3] * weight;
                }
            }
            byte* output = dst + y * result.RowBytes + x * 4;
            output[0] = (byte)((b + area / 2) / area);
            output[1] = (byte)((g + area / 2) / area);
            output[2] = (byte)((r + area / 2) / area);
            output[3] = (byte)((a + area / 2) / area);
        }
        return result;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern bool DeleteObject(nint bitmap);
    [DllImport("gdi32")] static extern unsafe int GetDIBits(nint dc, nint bitmap, int start, int count, nint data, int* info, int usage);
}
