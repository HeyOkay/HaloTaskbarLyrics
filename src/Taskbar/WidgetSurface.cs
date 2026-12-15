using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace HaloBattery.Host.Surfaces;

/// <summary>One reusable, premultiplied software surface.</summary>
internal sealed partial class WidgetSurface : IDisposable
{
    private readonly nint dc, dib, previous, pixels;
    private readonly SKSurface raster;
    private WidgetMaterial? material;
    private int margin = 3;
    internal int Width { get; }
    internal int Height { get; }
    internal bool Sampled { get; private set; }
    internal SKCanvas Canvas => raster.Canvas;
    internal SKPixmap PeekPixels() => raster.PeekPixels() ?? throw new InvalidOperationException("Widget raster unavailable.");

    internal WidgetSurface(int width, int height)
    {
        Width = width;
        Height = height;
        // Material storage is allocated only if Explorer buttons overlap.
        var info = new BITMAPINFO { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        try
        {
            dc = CreateCompatibleDC(0);
            if (dc == 0) throw new Win32Exception();
            dib = CreateDIBSection(dc, ref info, 0, out pixels, 0, 0);
            if (dib == 0) throw new Win32Exception();
            previous = SelectObject(dc, dib);
            if (previous == 0 || previous == -1) throw new Win32Exception();
            raster = SKSurface.Create(new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), pixels, width * 4)
                ?? throw new InvalidOperationException("Widget raster unavailable.");
        }
        catch { Dispose(); throw; }
    }

    [DllImport("gdi32")] private static extern bool BitBlt(nint dst, int x, int y, int w, int h,
        nint src, int sx, int sy, uint operation);
    [DllImport("gdi32")] private static extern bool GdiFlush();

    bool ReadPixels(int x, int y)
    {
        nint screen = GetDC(0);
        if (screen != 0)
        {
            try
            {
                // One transfer of the small button footprint avoids two
                // desktop readback stalls and keeps both bands in phase.
                return BitBlt(dc, 0, 0, Width, Height, screen, x, y, 0x00CC0020) && GdiFlush();
            }
            finally { ReleaseDC(0, screen); }
        }
        return false;
    }

    internal unsafe void Sample(int x, int y, bool light, bool transparent,
        int inset, bool collapsed, int edgeGap = 0)
    {
        margin = Math.Max(3, Math.Min(inset, Height / 12));
        material ??= new(Width, Height);
        bool learn = collapsed && transparent && !material.Calibrated;
        Sampled = ReadPixels(x, y);
        var buffer = new Span<SKColor>((void*)pixels, Width * Height);
        if (Sampled)
        {
            material.Update(buffer, margin, transparent, learn, edgeGap);
            material.Feather(margin, edgeGap);
        }
        else Array.Fill(material.Colors, light ? new SKColor(249, 249, 249) : new SKColor(44, 44, 44));
        buffer.Clear();
    }

    // The worker never accesses the live window's DC. Only the two clear
    // strips are returned; neither the logo nor a desktop bitmap is retained.
    internal unsafe bool ReadBands(RECT bounds, int inset, SKColor[] bands)
    {
        margin = inset;
        if (!ReadPixels(bounds.Left, bounds.Top)) return false;
        int count = bounds.Width * margin;
        var source = new Span<SKColor>((void*)pixels, bands.Length);
        source[count..^count].Clear();
        if (source[..count].SequenceEqual(bands.AsSpan(0, count)) &&
            source[^count..].SequenceEqual(bands.AsSpan(bands.Length - count))) return false;
        source[..count].CopyTo(bands);
        source[^count..].CopyTo(bands.AsSpan(bands.Length - count));
        return true;
    }

    internal int Margin => margin;
    internal void RefreshTint(SKColor[] bands, bool transparent, int gap)
    {
        material!.Update(bands, margin, transparent, false, gap);
        material.Feather(margin, gap);
        Sampled = true;
    }

    // The entire Start slot is interactive. Leave clean sampling bands above
    // and below the glyph. The centre is fully opaque even before the first
    // animation frame, so the Windows logo never leaks through the stroke.
    internal unsafe void Background(bool light, int edgeGap = 0, bool moving = false, bool highlighted = false)
    {
        var buffer = new Span<uint>((void*)pixels, Width * Height);
        buffer.Fill(light ? 0x01010101u : 0x01000000u);
        if (material == null) return;
        int skip = margin * Width;
        var face = !Sampled ? material.Colors : highlighted ? material.HighlightColors :
            moving ? material.MovingColors : material.Colors;
        MemoryMarshal.Cast<SKColor, uint>(face.AsSpan(skip, buffer.Length - 2 * skip))
            .CopyTo(buffer[skip..]);
        if (edgeGap == 0) return;
        var colors = MemoryMarshal.Cast<SKColor, uint>(material.Colors);
        for (int row = 0; row < margin; row++)
        {
            int upper = row * Width, lower = (Height - row - 1) * Width;
            colors.Slice(upper, edgeGap).CopyTo(buffer[upper..]);
            colors.Slice(lower, edgeGap).CopyTo(buffer[lower..]);
        }
    }

    internal unsafe void Highlight(in WidgetHighlight highlight, float center, int slot,
        float scale, bool light, int band = 0)
    {
        if (highlight.Visible)
            highlight.Paint(new Span<uint>((void*)pixels, Width * Height), Width, Height,
                center, slot, scale, light, band);
    }

    internal void Present(nint hwnd, int left, int y, int width, byte opacity = 255)
    {
        Canvas.Flush();
        var dest = new POINT(left, y);
        var size = new SIZE(width, Height);
        var source = new POINT(Width - width, 0);
        var blend = new BLEND { Alpha = opacity, Format = 1 };
        if (!UpdateLayeredWindow(hwnd, 0, ref dest, ref size, dc, ref source, 0, ref blend, 2))
            throw new Win32Exception();
    }

    public void Dispose()
    {
        raster?.Dispose();
        if (previous != 0 && previous != -1) SelectObject(dc, previous);
        if (dib != 0) DeleteObject(dib);
        if (dc != 0) DeleteDC(dc);
    }
}
