using System.ComponentModel;
using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

/// <summary>One Ring's layered child, with the original Lyrics glyph and a full-slot material mask.</summary>
internal sealed partial class StartButton : IDisposable
{
    const string ClassName = "HaloTaskbarLyrics.Start";
    const uint LayeredToolNoActivate = 0x80000 | 0x80 | 0x08000000;
    static readonly WndProc Procedure = WindowProcedure;
    static StartButton? instance;
    readonly SKPaint ink = new() { IsAntialias = true, StrokeWidth = GlyphGlow.Stroke };
    readonly StartWash wash;
    SKBitmap? glowTile;
    readonly SmoothOutline outline = new();
    readonly Action wake;
    readonly nint parent;
    nint window, cover, pressedWindow;
    WidgetSurface? surface;
    WidgetTaskbar bar;
    RECT bounds;
    bool visible, covered, light, transparent, startOpen, wasOpen, dirty = true;
    long sampleAt;
    readonly NativeAnimationClock tintTimer;
    WidgetSurface? sampler;
    SKColor[]? bands;
    bool reading;
    long fastUntil, checkForegroundAt, movingUntil;
    RECT foregroundBounds;
    int tintReads, tintUpdates, tintVersion;
    long burstStart;
    SKColor accent;
    GlyphGlow glow;
    WidgetHighlight highlight;
    bool wideMask;
    long wideUntil;
    long plateUntil;
    bool maskPlate;
    bool over;
    double press, fade;
    int lastLevel = -1, edgeGap;

    public StartButton(nint shell, SungGlow palette, NativeHost host)
    {
        wake = host.Wake;
        tintTimer = new(host.Post, TintTick);
        parent = shell;
        wash = new StartWash(palette);
        try
        {
            wash.LoadMasks();
            var cls = NativeSurfaceCursor.WindowClass(ClassName, Procedure);
            if (RegisterClassW(ref cls) == 0 && Marshal.GetLastWin32Error() != 1410) throw new Win32Exception();
            window = CreateWindowExW(LayeredToolNoActivate | 4, ClassName, "HaloTaskbarLyrics Start",
                0x44000000, 0, 0, 1, 1, parent, 0, GetModuleHandleW(null), 0);
            if (window == 0) throw new Win32Exception();
            instance = this;
            Native.OwnChildren.Add(window);
        }
        catch { Dispose(); throw; }
    }

    internal void ApplyTheme(SKColor color, bool lightTaskbar)
    {
        tintVersion++;
        bands = null;
        light = lightTaskbar;
        accent = color;
        wash.ResetPalette();
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        transparent = key?.GetValue("EnableTransparency") is not 0;
        sampleAt = 0;
        dirty = true;
    }

    internal bool Animating => visible && (fade < 1 || pressedWindow != 0 || press > 0 || highlight.Moving);
    internal bool Attached => window != 0;

    internal void Hide()
    {
        tintTimer.Stop();
        if (covered) ShowWindow(cover, 0);
        if (visible && window != 0) ShowWindow(window, 0);
        covered = visible = false;
        over = false;
        highlight = default;
        CancelPress();
    }

    internal void Place(WidgetTaskbar location, RECT button, bool moving = false)
    {
        if (window == 0 || location.Shell != parent || button.Width is < 8 or > 512 ||
            button.Left < 0 || button.Right > location.Right || location.Height < 12)
        {
            Hide();
            return;
        }
        // The XAML hit rectangle may be inset vertically. Sample only at the
        // physical taskbar edges, never through the native or custom glyph.
        int gap = button.Left <= 2 ? button.Left : 0;
        var next = new RECT(button.Left - gap, location.Top, button.Right, location.Top + location.Height);
        if (moving && visible && covered && bar == location && gap == edgeGap &&
            next.Width == bounds.Width && next.Height == bounds.Height)
        {
            // Reuse both composed surfaces instead of reading back the screen
            // synchronously and rebuilding the material on each pixel of travel.
            bounds = next;
            tintVersion++;
            var origin = new POINT(next.Left, next.Top);
            MapWindowPoints(0, parent, ref origin, 1);
            const uint moveOnly = 0x0015; // NOSIZE | NOZORDER | NOACTIVATE
            SetWindowPos(cover, 0, next.Left, next.Top, 0, 0, moveOnly);
            SetWindowPos(window, 0, origin.X, origin.Y, 0, 0, moveOnly);
            if (transparent) FollowBackdrop(200);
            return;
        }
        if (visible && gap == edgeGap && bounds.Equals(next) && bar == location && Bounds(window).Equals(bounds) &&
            (cover == 0 || covered && Bounds(cover).Equals(bounds) && IsWindowVisible(cover))) return;
        bar = location;
        tintVersion++;
        bands = null;
        edgeGap = gap;
        bounds = next;
        if (surface?.Width != bounds.Width || surface.Height != bounds.Height)
        {
            var replacement = new WidgetSurface(bounds.Width, bounds.Height);
            surface?.Dispose();
            surface = replacement;
        }
        dirty = true;
        sampleAt = 0;
        // Explorer can reorder the XAML bridge before a foreground event
        // is delivered. Keep an owned popup mapped for the entire life of
        // the visible taskbar. The embedded child stays as a fallback.
        if (cover == 0)
            cover = CreateWindowExW(LayeredToolNoActivate, ClassName, "HaloTaskbarLyrics Start cover",
                0x80000000, 0, 0, 1, 1, parent, 0, GetModuleHandleW(null), 0);
        covered = cover != 0;
        Draw(Math.Max(0, lastLevel) / 255d);
        if (!visible)
        {
            SetWindowPos(window, 0, 0, 0, 0, 0, 0x0053);
            visible = true;
        }
        if (covered) SetWindowPos(cover, -1, 0, 0, 0, 0, 0x0053);
        Stack();
        if (Diag.Enabled)
        {
            var actual = Bounds(window);
            Diag.Write($"Start hwnd={window} cover={cover} x={actual.Left} y={actual.Top} w={actual.Width} h={actual.Height} material={surface.Sampled}");
        }
    }

    internal void Stack()
    {
        if (visible && window != 0 && !Native.IsTopChild(parent, window)) bar.StackChild(window);
    }

    internal void Animate(double motionTime, double level, bool glowEnabled, double attack, double glowLevel, double seconds, bool stripMoving)
    {
        if (!visible || window == 0 || surface == null) return;
        Stack();
        long now = Environment.TickCount64;
        // The proxy announces motion before the first translated XAML frame.
        // Hold the wider mask through the final composited frames as well.
        if (stripMoving) wideUntil = now + 120;
        bool wide = now < wideUntil;
        dirty |= wideMask != wide;
        wideMask = wide;
        // Some borderless apps move without a system move/size notification.
        if (transparent && !tintTimer.IsActive && now >= checkForegroundAt)
        {
            checkForegroundAt = now + 32;
            if (ForegroundMoved()) FollowBackdrop(200);
        }
        if (now >= sampleAt && !tintTimer.IsActive) RefreshBackground();
        startOpen = Native.IsStartMenuForeground();
        var dot = pressedWindow != 0;
        bool hot = over && GetCursorPos(out var p) && bounds.Contains(p.X, p.Y);
        bool active = hot || startOpen;
        dirty |= highlight.Update(motionTime, active, hot && (dot || GetKeyState(2) < 0), light);
        // Cover the native selection through Explorer's exit transition,
        // including the frame between releasing the mouse and Start opening.
        if (active || dot) plateUntil = now + 180;
        bool plate = highlight.Visible || now < plateUntil;
        dirty |= plate != maskPlate;
        maskPlate = plate;
        double previous = press;
        press += ((dot ? 1 : 0) - press) * (dot ? 0.35 : 0.2);
        if (press < .002) press = 0;
        if (press > .998) press = 1;
        int quantized = (int)Math.Round(Math.Clamp(level, 0, 1) * 255);
        var nextGlow = GlyphGlow.At(quantized / 255d, glowEnabled, Math.Round(attack * 255) / 255);
        bool washChanged = glowEnabled && wash.UpdateSmooth(glowLevel, seconds);
        if (dirty || previous != press || quantized != lastLevel || fade < 1 || glow != nextGlow || washChanged)
        {
            glow = nextGlow;
            lastLevel = quantized;
            Draw(quantized / 255d);
        }
    }

    bool OverlapsSlot(RECT r) => r.Bottom >= bounds.Top - 60 && r.Right > bounds.Left - 60 && r.Left < bounds.Right + 60;

    bool ForegroundMoved()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || !GetWindowRect(foreground, out var r) || foregroundBounds.Equals(r)) return false;
        bool near = OverlapsSlot(r) || OverlapsSlot(foregroundBounds);
        foregroundBounds = r;
        return near;
    }

    internal void OnShellEvent(uint ev)
    {
        if (!visible || !transparent) return;
        // EVENT_SYSTEM_MOVESIZESTART/END, FOREGROUND, MINIMIZESTART/END.
        if (ev == 0x000A) { movingUntil = Environment.TickCount64 + 15000; FollowBackdrop(120); }
        else if (ev == 0x000B) { movingUntil = 0; FollowBackdrop(250); }
        else if (ev is 0x0003 or 0x0016 or 0x0017) FollowBackdrop(300);
    }

    void FollowBackdrop(int ms)
    {
        long now = Environment.TickCount64;
        fastUntil = Math.Max(fastUntil, now + ms);
        if (tintTimer.IsActive) return;
        burstStart = now;
        tintReads = tintUpdates = 0;
        try { tintTimer.Begin(60); tintTimer.ScheduleNext(); }
        catch (Win32Exception ex) { tintTimer.Stop(); Diag.Write("Start tint timer: " + ex.Message); }
    }

    void TintTick()
    {
        long now = Environment.TickCount64;
        if (ForegroundMoved()) fastUntil = now + 200;
        if (now >= Math.Max(fastUntil, movingUntil) || !transparent || !visible)
        {
            tintTimer.Stop();
            if (Diag.Enabled && now - burstStart > 450)
                Diag.Write($"Start tint: {tintUpdates} changes in {tintReads} reads over {now - burstStart}ms");
        }
        if (now < fastUntil || now >= sampleAt) RefreshBackground();
    }

    async void RefreshBackground()
    {
        if (reading || !visible || surface is not { } target || instance != this) return;
        int version = tintVersion, gap = edgeGap, margin = target.Margin;
        var area = bounds;
        sampleAt = Environment.TickCount64 + (transparent ? 1000 : 3000);
        reading = true;
        try
        {
            if (sampler != null && (sampler.Width != area.Width || sampler.Height != area.Height))
            {
                sampler.Dispose();
                sampler = null;
            }
            var scratch = sampler ??= new WidgetSurface(area.Width, area.Height);
            var colors = bands ??= new SKColor[area.Width * area.Height];
            tintReads++;
            bool ok = await Task.Run(() => scratch.ReadBands(area, margin, colors));
            if (!ok || instance != this || !visible || tintVersion != version || target != surface) return;
            target.RefreshTint(colors, transparent, gap);
            tintUpdates++;
            Draw(Math.Max(0, lastLevel) / 255d);
        }
        catch (Exception ex) { Diag.Write("Start tint failure: " + ex.Message); }
        finally
        {
            reading = false;
            if (instance != this) { sampler?.Dispose(); sampler = null; }
        }
    }

    void Draw(double level)
    {
        var target = surface!;
        if (!visible || sampleAt == 0)
        {
            using var timing = new Diag.Timing("Start background sample");
            target.Sample(bounds.Left, bar.Top, light, transparent,
                (int)Math.Round(4 * bar.Dpi / 96d), !visible, edgeGap);
            sampleAt = Environment.TickCount64 + (transparent ? 1000 : 3000);
        }
        fade += (1 - fade) * .06;
        if (fade > .998) fade = 1;
        // The popup and the fallback child both mask the Explorer logo.
        // Apply the highlight only once to avoid doubling its opacity at
        // feathered edges. Reuse this frame's glow for the second pass.
        DrawFace(target, level, !covered, false);
        var origin = new POINT(bounds.Left, bounds.Top);
        MapWindowPoints(0, parent, ref origin, 1);
        target.Present(window, origin.X, origin.Y, bounds.Width);
        if (covered)
        {
            if (highlight.Visible) DrawFace(target, level, true, true);
            try { target.Present(cover, bounds.Left, bounds.Top, bounds.Width); }
            catch (Win32Exception error)
            {
                Diag.Write("Start cover: " + error.Message);
                DestroyWindow(cover);
                cover = 0;
                covered = false;
                dirty = true;
                return;
            }
        }
        dirty = false;
    }

    void DrawFace(WidgetSurface target, double level, bool top, bool reuseGlow)
    {
        target.Background(light, edgeGap, wideMask, maskPlate);
        if (top) target.Highlight(highlight, (bounds.Width + edgeGap) / 2f, bounds.Width - edgeGap,
            bar.Dpi / 96f, light, target.Margin);
        var canvas = target.Canvas;
        canvas.Save();
        // Keep Explorer's colour sampling bands free of even the widest blur.
        canvas.ClipRect(new SKRect(edgeGap, target.Margin, target.Width, target.Height - target.Margin));
        canvas.Translate((bounds.Width + edgeGap) / 2f, bounds.Height / 2f);
        canvas.Scale((float)(bar.Dpi / 96d * (1 + .12 * level) * (1 - .55 * press)));
        ink.Style = SKPaintStyle.Stroke;
        if (glow.Opacity > 0)
        {
            double halo = fade * GlyphGlow.HaloOpacity(level, .45, press);
            if (reuseGlow && glowTile != null) wash.DrawCached(canvas, glowTile);
            else wash.DrawSmooth(canvas, ref glowTile, halo, glow, accent);
        }
        ink.Color = accent.WithAlpha((byte)Math.Round(fade * GlyphGlow.InkOpacity * 255));
        outline.Draw(canvas,ink,8,wash.Glyph);
        if (press > 0)
        {
            ink.Style = SKPaintStyle.Fill;
            ink.Color = accent.WithAlpha((byte)Math.Round(fade * press * GlyphGlow.InkOpacity * 255));
            canvas.DrawPath(wash.Glyph, ink);
        }
        canvas.Restore();
    }

    void CancelPress()
    {
        nint old = pressedWindow;
        pressedWindow = 0;
        if (old != 0 && GetCapture() == old) ReleaseCapture();
    }

    static nint WindowProcedure(nint hwnd, uint msg, nuint wp, nint lp)
    {
        try
        {
            if (instance is { } self && (hwnd == self.window || hwnd == self.cover))
            {
                switch (msg)
                {
                    case 0x0021: return 3;
                    case 0x0200:
                        if (!self.over)
                        {
                            var tracking = new TRACKMOUSEEVENT
                                { Size = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), Flags = 2, Window = hwnd };
                            self.over = TrackMouseEvent(ref tracking);
                            self.wake();
                        }
                        return 0;
                    case 0x02A3:
                        self.over = false;
                        self.wake();
                        return 0;
                    case 0x0082:
                        if (hwnd == self.window) { Native.OwnChildren.Remove(hwnd); self.window = 0; }
                        else self.cover = 0;
                        break;
                    case 0x001F: case 0x0215:
                        if (self.pressedWindow == hwnd) self.CancelPress();
                        break;
                    case 0x0201:
                        self.wake();
                        self.startOpen = Native.IsStartMenuForeground();
                        if (Diag.Enabled) Diag.Write($"Start press hwnd={hwnd} cover={self.cover} open={self.startOpen}");
                        MenuWindow.CloseOpen();
                        self.wasOpen = self.startOpen;
                        self.pressedWindow = hwnd;
                        SetCapture(hwnd);
                        return 0;
                    case 0x0202:
                        if (self.pressedWindow != hwnd) return 0;
                        self.wake();
                        self.CancelPress();
                        if (GetCursorPos(out var p) && self.bounds.Contains(p.X, p.Y) &&
                            (!self.wasOpen || Native.IsStartMenuForeground())) Native.PressKeys(Native.VK_LWIN);
                        return 0;
                    case 0x0205:
                        MenuWindow.CloseOpen();
                        Native.PressKeys(Native.VK_LWIN, Native.VK_X);
                        return 0;
                }
            }
        }
        catch (Exception ex) { Diag.Write("Start: " + ex.Message); }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();

    public void Dispose()
    {
        tintTimer.Dispose();
        if (!reading) { sampler?.Dispose(); sampler = null; }
        CancelPress();
        instance = null;
        Native.OwnChildren.Remove(window);
        if (cover != 0) DestroyWindow(cover);
        if (window != 0) DestroyWindow(window);
        cover = window = 0;
        surface?.Dispose();
        wash.Dispose();
        glowTile?.Dispose();
        outline.Dispose();
        ink.Dispose();
    }
}
