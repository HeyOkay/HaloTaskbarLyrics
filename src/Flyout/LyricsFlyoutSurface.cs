using HaloBattery.Core.Presentation;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using RectPx = HaloBattery.Host.Surfaces.NativeSurfaceInterop.RECT;

namespace TaskbarLyrics;

/// <summary>Desktop coordinates stay in physical pixels, including on monitors left of the primary.</summary>
internal readonly record struct FlyoutAnchor(int X, int Y, uint Dpi, TrayTaskbarEdge Edge, RectPx Work)
{
    internal bool Horizontal => Edge is TrayTaskbarEdge.Bottom or TrayTaskbarEdge.Top;
    internal double Scale => Dpi / 96d;

    internal static FlyoutAnchor At(int x, int y)
    {
        var (work, edge, dpi) = NativeSurfaceInterop.PopupAnchor(x, y);
        return new(x, y, dpi, edge, work);
    }

    internal double Fit(double widthDip, double heightDip)
    {
        double gap = Math.Round(TrayPopupPlacement.DefaultGapDip * Scale, MidpointRounding.AwayFromZero);
        double fit = Math.Min((Work.Width - 2 * gap) / (widthDip * Scale),
            (Work.Height - 2 * gap) / (heightDip * Scale));
        return Math.Clamp(fit, 0.1, 1);
    }

    internal RectPx Place(int width, int height)
    {
        var rect = TrayPopupPlacement.AtEdge(X, Y, width, height,
            new(Work.Left, Work.Top, Work.Width, Work.Height), Edge, Dpi);
        return new(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);
    }
}

/// <summary>
/// Halo's native surface owns the material, grain, contour, shadow and motion.
/// The two per-pixel WPF layers join its positioning transaction so resizing
/// the lyrics cannot displace the player relative to the bottom of the card.
/// </summary>
internal sealed class LyricsFlyoutSurface(Action<Action> post, nint lyrics, nint controls)
    : NativeSkiaSurface(post)
{
    int _controlsHeight;
    int _topInset;
    RectPx _lastFrame;
    FlyoutAnchor _lastAnchor;
    protected override int TopInsetPixels => _topInset;
    bool _attached = true;

    protected override bool IsInputTransparent => true;
    internal void WarmUp(bool light) => PrepareHidden(light);
    // The lyrics and controls are separate native-resolution WPF layers.
    // Only the contour and grain need to be painted into the backing DIB.
    protected override int MaxRasterScale => 1;
    protected override bool SlideAsGroup => true;
    // The DWM material already owns the shadow. The optional, fully
    // transparent coordinator adds another moving HWND without pixels.
    protected override bool HasDropShadow => false;
    // Inherit HaloBattery's native day flyout motion unchanged, including
    // partial entry -> exit, edge direction and system animation preferences.
    protected override void OnDismissed()
    {
        if (Diag.Enabled) Diag.Write($"Flyout motion: {MotionSummary}");
    }
    protected override SKColor SurfaceFill => AcrylicEnabled ? SKColors.Transparent
        : Light ? new SKColor(243, 243, 243) : new SKColor(32, 32, 32);

    protected override void Draw(SKCanvas canvas, SKRect bounds, float scale)
    {
        // The base draws the rounded shell. The live text, cover and input
        // visuals stay above it and update independently of this cached raster.
    }

    internal void Present(FlyoutAnchor anchor, RectPx bounds, int controlsHeight, bool light, int topInset)
    {
        bool sameFrame = IsVisible && _lastFrame.Equals(bounds) && _lastAnchor == anchor &&
            _controlsHeight == controlsHeight && Light == light;
        bool changed = _topInset != topInset;
        _topInset = topInset;
        if (sameFrame && changed)
        {
            // Keep the Skia DIB, player and WPF host at their final size.
            // The backdrop follows the visible card in the same HDWP.
            RefreshSilhouette();
            return;
        }
        _lastFrame = bounds;
        _lastAnchor = anchor;
        _controlsHeight = Math.Min(controlsHeight, bounds.Height);
        SetMotionDirection(anchor.Edge);
        SetWorkArea(anchor.Work);
        if (IsVisible)
        {
            RepositionAt(bounds.Left, bounds.Top, bounds.Width, bounds.Height, light);
            if (changed) RefreshSilhouette();
        }
        else ShowAt(bounds.Left, bounds.Top, bounds.Width, bounds.Height, light);
    }

    internal RectPx ControlsBounds(RectPx frame) =>
        new(frame.Left, frame.Bottom - _controlsHeight, frame.Right, frame.Bottom);

    protected override void AppendOverlays(List<NativeSurfaceLayerPosition> layers, RectPx rect)
    {
        if (!_attached) return;
        layers.Add(new(lyrics, rect));
        layers.Add(new(controls, ControlsBounds(rect)));
    }

    public override void Dispose()
    {
        // During application shutdown the owner HWND may already be gone.
        _attached = false;
        base.Dispose();
    }
}
