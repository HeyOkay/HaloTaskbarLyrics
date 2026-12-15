using System.Diagnostics;
using HaloBattery.Core.Presentation;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

/// <summary>One input and rendering surface for the lyrics, album art and player.
/// The shell animates its native backdrop independently of the song clock.</summary>
internal sealed partial class NativeLyricsFlyout : NativeSkiaSurface
{
    const float PanelWidth = 380, Box = 356, Pad = 12, PlayerHeight = 142;
    const float FullHeight = Pad + Box + PlayerHeight;
    readonly NativeHost host;
    readonly SmoothInk smoothInk = new();
    readonly SmoothOutline outline = new();
    readonly SKPaint ink = new() { IsAntialias = true };
    readonly SKTypeface textFace = SKTypeface.FromFamilyName(
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Text" : "Segoe UI");
    readonly SKTypeface titleFace = SKTypeface.FromFamilyName(
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Text" : "Segoe UI",
        SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
    readonly SKTypeface icons = SKTypeface.FromFamilyName(
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");
    NativeSurfaceDismiss? dismissal;
    int anchorX, anchorY, inset;
    (RECT Work, TrayTaskbarEdge Edge, uint Dpi) monitor;
    PopupPlacement frame;
    float fit = 1, playerY, boxHeight, contentHeight, coverProgress, expansion;
    float level;
    double beat, glowLevel, glowSeconds;
    double now, nextMonitorCheck, holdUntil, inputUntil, lastPaint;
    bool resizing, expanded, disposed;
    SKColor foreground, muted, accent, sung;

    internal NativeLyricsFlyout(NativeHost host) : base(host.Post)
    {
        this.host = host;
        FromWidget = true;
        Hidden += ResetContent;
    }

    internal bool IsOpen => IsVisible && !IsClosing;
    protected override int MaxRasterScale => 1;
    protected override bool SlideAsGroup => true;
    protected override bool HasDropShadow => false;
    protected override bool FixedOverlayGeometry => !resizing;
    protected override int TopInsetPixels => inset;
    // Keep transparent gaps in a layered HWND hit-testable for the seek bar.
    protected override SKColor SurfaceFill => AcrylicEnabled ? new SKColor(0, 0, 0, 1)
        : Light ? new SKColor(243, 243, 243) : new SKColor(32, 32, 32);

    internal void Toggle(int x, int y)
    {
        if (IsOpen) { Close(); return; }
        if (IsClosing) Hide(false);
        anchorX = x;
        anchorY = y;
        nextMonitorCheck = 0;
        try
        {
            Advance(true);
            dismissal = new NativeSurfaceDismiss(host.Post, OwnsWindow,
                (sx, sy) => ContainsVisualPoint(sx, sy) || host.ContainsRing(sx, sy),
                Close, independentMouse: true);
            SetForegroundWindow(Handle);
            FocusForInput();
            RestackLiveSurfaces();
        }
        catch
        {
            if (IsVisible) Hide(false);
            else ResetContent();
            throw;
        }
    }

    internal void Close()
    {
        if (!IsOpen) return;
        StopInput();
        Hide();
    }

    protected override void OnCloseRequested() => Close();
    protected override void OnDpiChanged() => nextMonitorCheck = 0;
    protected override void OnDismissed()
    {
        if (Diag.Enabled) Diag.Write($"Flyout motion: {MotionSummary}");
    }

    void StopInput()
    {
        HidePlayers();
        dismissal?.Dispose();
        dismissal = null;
        tip?.Dispose();
        tip = null;
        ReleasePress();
        pointerInside = false;
        hover = default;
        covers.Cancel();
        CancelVideo();
    }

    void ResetContent()
    {
        StopInput();
        ResetPending();
        rows.Clear();
        ClearGlows();
        ringGlow.Clear();
        barGlow.Clear();
        iconGlow.Clear();
        thumbGlow.Clear();
        smoothInk.Clear();
        letters.Clear();
        lines = null;
        covers.Suspend(track);
        titleLabel.Clear();
        artistLabel.Clear();
        chevron = default;
        sourceCaption = default;
        // Keep the last rating and any in-flight verification across a
        // quick close/reopen. UpdateRatings validates the song on entry.
        pressedRating = null;
        like.Hover = dislike.Hover = 0;
        readRatingsAt = 0;
        breakAt = double.NegativeInfinity;
        ClearPlayers();
        track = null;
        coverProgress = expansion = boxHeight = contentHeight = thumb = knob = lyricAlpha = 0;
        holdUntil = toastUntil = inputUntil = 0;
        thumbHover = expanded = false;
        playingLine = -1;
        wheelTarget = null;
        listY = float.NaN;
        Array.Clear(pressScale);
        Array.Clear(pressStart);
        Array.Clear(pressAt);
        Array.Clear(pressDown);
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!IsVisible) ResetContent();
        base.Dispose();
        covers.Clear();
        foreach (var icon in playerIcons.Values) icon?.Dispose();
        playerIcons.Clear();
        textFace.Dispose();
        titleFace.Dispose();
        icons.Dispose();
        arrowPath?.Dispose();
        dislikeOutline.Dispose();
        dislikeFilled.Dispose();
        heartHalf?.Dispose();
        ink.Dispose();
        smoothInk.Dispose();
        outline.Dispose();
        palette.Dispose();
        ringGlow.Dispose();
        barGlow.Dispose();
        iconGlow.Dispose();
        thumbGlow.Dispose();
        glowMask.Dispose();
        foreach (var f in filters) f?.Dispose();
    }

    internal void Tick()
    {
        if (!IsOpen) return;
        // Update the player during entry, including async artwork. Keep the
        // slide on its own refresh clock without a second HWND submission.
        if (IsEntering && Stopwatch.GetElapsedTime(0).TotalSeconds - lastPaint < 1d/60) return;
        try { Advance(false); }
        catch (Exception ex)
        {
            Diag.Write("Flyout: " + ex);
            Close();
        }
    }

    static float Unit(double t) => (float)Math.Clamp(t, 0, 1);
    static float Smooth(float t) => t * t * (3 - 2 * t);
    static float Ease(float a, float b, float dt, float tau) =>
        Math.Abs(b - a) < .001f ? b : b + (a - b) * MathF.Exp(-dt / tau);
    static SKColor Alpha(SKColor c, float alpha) => c.WithAlpha((byte)Math.Round(c.Alpha * Unit(alpha)));

    void Advance(bool opening)
    {
        var time = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        float dt = opening ? 0 : (float)Math.Clamp(time - now, 0, .1);
        now = time;
        var pulse = host.FlyoutPulse;
        level = (float)pulse.Level;
        beat = pulse.Attack;
        glowLevel = pulse.Glow;
        glowSeconds = NativeWidget.GlowSeconds;
        UpdateTrack(opening);
        UpdateRatings(dt);
        bool labelsMoving = titleLabel.Advance(now) | artistLabel.Advance(now);
        bool arrowMoving = chevron.Advance(choosing, now);
        if (choosing && !loadingPlayers && now >= refreshPlayersAt) RefreshPlayers();
        bool pickerMoving = AdvancePicker(dt);
        UpdatePlayer(dt);
        coverProgress = Unit(coverProgress + (expanded ? 1 : -1) * dt / .42);
        expansion = coverProgress < .5f ? 4 * MathF.Pow(coverProgress, 3) : 1 - 4 * MathF.Pow(1 - coverProgress, 3);
        bool showLyrics = UpdateLyrics(dt, opening);
        // Keep the old height during short gaps between browser sessions.
        bool waiting = host.Track == null || host.LyricStatus == "searching" || host.Snapshot?.HasTimeline != true;
        if (showLyrics || opening && waiting) holdUntil = now + 3;
        else if (!waiting) holdUntil = 0;
        float target = showLyrics || expanded || expansion > 0 || holdUntil > now ? Box : 0;
        contentHeight = opening ? target : Ease(contentHeight, target, dt, .12f);
        boxHeight = PickerHeight(contentHeight);
        // Track the ring at the widget cadence even when paused lyrics only
        // repaint a few times per second. Hit testing needs the new origin.
        bool needsPlacement = !opening && !IsEntering && !FollowRing();
        RefreshHover();
        UpdateTip();
        // A paused song only needs the slow colour wash. Never reduce
        // cadence during a transition, scrub, hover or scroll return.
        bool moving = opening || labelsMoving || arrowMoving || pickerMoving || now - breakAt < HeartBreak.Duration ||
            host.Snapshot?.Playing == true || level > .001f ||
            pressed != Target.None || now < inputUntil || now < toastUntil + .1 ||
            covers.Moving || now < lineChanged + 1.3 ||
            now < wheelUntil + 1 || contentHeight != target || coverProgress != (expanded ? 1 : 0) ||
            lyricAlpha is > 0 and < 1;
        if (needsPlacement || moving || now - lastPaint >= (host.Prefs.Glow ? .05 : .25))
        {
            if (!opening && IsEntering) InvalidateOnMotionFrame();
            else Present(opening);
            lastPaint = now;
        }
    }

    bool FollowRing()
    {
        var anchor = host.FlyoutAnchor;
        if (anchor == (anchorX, anchorY)) return true;
        var (work, edge, dpi) = monitor;
        if (nextMonitorCheck == 0 || Scale != dpi / 96f || anchor.Y != anchorY ||
            edge is not (TrayTaskbarEdge.Bottom or TrayTaskbarEdge.Top) ||
            anchor.X < work.Left || anchor.X >= work.Right) return false;
        var target = Place(anchor.X, anchor.Y, frame.Width, frame.Height);
        if (!TryTranslateTo(target.X, target.Y)) return false;
        frame = target;
        (anchorX, anchorY) = anchor;
        return true;
    }

    PopupPlacement Place(int x, int y, int width, int height)
    {
        var (work, edge, dpi) = monitor;
        return TrayPopupPlacement.AtEdge(x, y, width, height,
            new(work.Left, work.Top, work.Width, work.Height), edge, dpi);
    }

    void Present(bool opening)
    {
        bool changed = opening;
        var anchor = host.FlyoutAnchor;
        if (!opening && anchor != (anchorX, anchorY))
        {
            (anchorX, anchorY) = anchor;
            nextMonitorCheck = 0;
        }
        if (now >= nextMonitorCheck)
        {
            var next = PopupAnchor(anchorX, anchorY);
            changed |= !monitor.Equals(next) || nextMonitorCheck == 0;
            monitor = next;
            nextMonitorCheck = now + .4;
        }
        var (work, edge, dpi) = monitor;
        float scale = dpi / 96f;
        if (changed)
        {
            SetMotionDirection(edge);
            SetWorkArea(work);
            float gap = MathF.Round((float)TrayPopupPlacement.DefaultGapDip * scale, MidpointRounding.AwayFromZero);
            fit = Math.Clamp(Math.Min((work.Width - 2 * gap) / (PanelWidth * scale),
                (work.Height - 2 * gap) / (FullHeight * scale)), .1f, 1);
        }

        // Preserve the full backing DIB for a bottom taskbar. Only the glass
        // and silhouette move while the player stays on identical pixels.
        int width = (int)Math.Round(PanelWidth * scale * fit);
        int height = (int)Math.Ceiling((PlayerHeight + boxHeight + Math.Min(Pad, boxHeight)) * scale * fit);
        int full = edge == TrayTaskbarEdge.Bottom ? (int)Math.Ceiling(FullHeight * scale * fit) : height;
        var target = Place(anchorX, anchorY, width, full);
        int nextInset = Math.Max(0, target.Height - height);
        resizing = inset != nextInset;
        inset = nextInset;
        playerY = (target.Height - MathF.Round(PlayerHeight * scale * fit)) / (scale * fit);
        ArrangeControls(scale * fit);
        changed |= frame != target || Light != Theme.IsLight;
        frame = target;
        try
        {
            if (opening) ShowAt(frame.X, frame.Y, frame.Width, frame.Height, Theme.IsLight);
            else
            {
                if (changed) RepositionAt(frame.X, frame.Y, frame.Width, frame.Height, Theme.IsLight);
                if (resizing) RefreshSilhouette();
                else if (!changed) Invalidate();
            }
        }
        finally { resizing = false; }
    }

    protected override void Draw(SKCanvas canvas, SKRect bounds, float scale)
    {
        foreground = Light ? new(26, 26, 26) : new(242, 242, 244);
        muted = Light ? new(26, 26, 26, 153) : new(169, 169, 176);
        accent = Light ? Theme.RawAccent : Mix(Theme.RawAccent, SKColors.White, .45f);
        sung = Light ? accent : Mix(Theme.RawAccent, SKColors.White, .58f);
        palette.Configure(accent);
        canvas.Save();
        canvas.Scale(fit);
        canvas.Translate(0, playerY);
        if (pickerTime < 1) DrawLyrics(canvas);
        if (pickerTime > 0) DrawPlayers(canvas);
        DrawPlayer(canvas);
        DrawCover(canvas);
        DrawNotice(canvas);
        canvas.Restore();
    }
}
