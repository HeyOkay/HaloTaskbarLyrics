// Win32 layered child lifecycle adapted from HaloBattery's TaskbarWidget.
using System.ComponentModel;
using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

internal sealed partial class NativeWidget : IDisposable
{
    // Explorer's weather slots are recognized by "Widget" in the UIA
    // class name. Do not let either of our own windows reserve a slot.
    const string ClassName = "HaloTaskbarLyrics.Overlay";
    static readonly WndProc Procedure = WindowProcedure;
    static NativeWidget? instance;

    readonly NativeHost _host;
    Settings _settings => _host.Prefs;
    readonly SungGlow _palette = new();
    readonly LyricRenderer _lyrics;
    StartButton? _start;
    WidgetSurface? _surface, _hitSurface;
    nint _hwnd, _hit, _parent;
    bool _visible, _embedded, _ready, _rescue;
    long _retry, _retryStart, _revealAt;
    RECT _bounds, _hitRect;
    float _scale, _ringX, _centerY, _textX, _textWidth;
    int _buttonSize, _buttonLeft;
    SKColor _sung, _dim;
    readonly MusicPulse music = new();
    double _press, _fade, _textAlpha = 1;
    WidgetHighlight _highlight;
    DockFade _dockFade;
    POINT _fadeOrigin;
    (bool Left, bool Start, bool First, bool Tray) _dock;
    (bool, bool, bool, bool) Dock => (_settings.DockToLeft, _settings.DockToIcons,
        _settings.DockToFirstIcon, _settings.DockToTray);
    readonly record struct PausedFrame(int X, int Y, int Width, int Height, int ButtonLeft,
        double Hue, double Level, double Envelope, double Fade, double Press, double Text,
        TrackInfo? Track, List<LyricLine>? Lines, TimeSpan Position);
    PausedFrame? _lastPausedFrame;
    internal (double Level, double Attack, double Glow) FlyoutPulse { get; private set; }
    internal static double GlowSeconds => MotionTime / 1000;

    internal (int X, int Y) Center => (_bounds.Left + (int)Math.Round(_ringX,MidpointRounding.AwayFromZero),
        _bounds.Top + (int)Math.Round(_centerY));
    internal bool Animating => _tracking && _bar != null &&
        (_strip.Active || _startStrip.Active || _battery.Moving || _dockFade.Active ||
         _start?.Animating == true || _dragging || _highlight.Moving ||
         _fade < 1 || _press != (_ringPressed || _host.FlyoutOpen ? 1 : 0) ||
         _textAlpha != (_host.FlyoutOpen ? 0 : 1) || _lyrics.Animating);

    internal NativeWidget(NativeHost host)
    {
        _host = host;
        _dock = Dock;
        _lyrics = new(host, _palette);
        var cls = NativeSurfaceCursor.WindowClass(ClassName, Procedure);
        if (RegisterClassW(ref cls) == 0 && Marshal.GetLastWin32Error() != 1410)
            throw new Win32Exception();
        instance = this;
        StartTracking();
        ApplySettings();
        MeasureBar();
    }

    void ApplySettings()
    {
        _lastPausedFrame = null;
        var ink = _host.Light ? new SKColor(51, 51, 51) : new SKColor(220, 220, 220);
        _sung = _settings.AccentSung ? _host.Accent : ink;
        _dim = ink.WithAlpha(88);
        _palette.Configure(_host.Accent);
        _start?.ApplyTheme(_sung, _host.Light);
        _lyrics.Invalidate();
    }

    internal void Refresh()
    {
        if (!_tracking) return;
        if (_dock != Dock)
        {
            _dock = Dock;
            _battery = default;
            if (_visible && _surface != null && !_dragMoved && !_dragging && AnimationsEnabled())
            {
                if (!_dockFade.Leaving) _fadeOrigin = Local(_bounds.Left, _bounds.Top);
                _dockFade.Begin(MotionTime);
                HideTip();
            }
        }
        ApplySettings();
        // Keep the last known anchors while measuring again. Changing an
        // unrelated preference must not briefly send the ring to (0,0).
        _generation++;
        _nextTrayRead = _nextSlotRead = 0;
        if (!_dragging && _bar != null) PlaceWindow();
        RequestLayout();
    }

    internal void Rebind(bool rescue = false)
    {
        if (!_tracking || rescue && _rescue && !_embedded) return;
        _rescue = rescue;
        Diag.Write($"Rebinding widget, standalone={rescue}");
        ReleaseWindows();
        _retry = _retryStart = 0;
        RequestLayout(reset: true);
        MeasureBar();
    }

    void Attach(WidgetTaskbar bar)
    {
        long now = Environment.TickCount64;
        if (_parent != bar.Shell || _hwnd == 0 || _hit == 0 || !_embedded && !_rescue && now >= _retry)
        {
            ReleaseWindows();
            _parent = bar.Shell;
            _embedded = !_rescue;
            if (!CreatePair())
            {
                DestroyPair();
                _embedded = false;
                _retry = now + 2000;
                if (!CreatePair())
                {
                    DestroyPair();
                    Diag.Write("Widget window creation failed");
                    return;
                }
            }
            _ready = false;
            _revealAt = now + 1500;
            _bar = null;
            Diag.Write($"Native widget hwnd={_hwnd} hit={_hit} shell={_parent} embedded={_embedded}");
        }
        if (_start != null && (!_settings.StartButton || !_start.Attached))
        {
            _start.Dispose();
            _start = null;
        }
        if (_start == null && _embedded && _settings.StartButton && now >= _retryStart)
        {
            _retryStart = now + 1000;
            try
            {
                _start = new(_parent, _palette, _host);
                _start.ApplyTheme(_sung, _host.Light);
            }
            catch (Exception ex)
            {
                _start?.Dispose();
                _start = null;
                Diag.Write("Native Start: " + ex.Message);
            }
        }
    }

    // WS_EX_TRANSPARENT applies to the whole visual, including nonzero glow
    // pixels. A separate input slot keeps clicks outside it in Explorer.
    bool CreatePair()
    {
        uint ex = 0x08080080u | (_embedded ? 4u : 0u);
        uint style = _embedded ? 0x44000000u : 0x80000000u;
        _hwnd = CreateWindowExW(ex | 0x20, ClassName, "HaloTaskbarLyrics", style,
            0, 0, 1, 1, _parent, 0, GetModuleHandleW(null), 0);
        if (_hwnd == 0) return false;
        _hit = CreateWindowExW(ex, ClassName, "HaloTaskbarLyrics Input", style,
            0, 0, 1, 1, _parent, 0, GetModuleHandleW(null), 0);
        if (_hit == 0) return false;
        Native.OwnChildren.Add(_hwnd);
        Native.OwnChildren.Add(_hit);
        return true;
    }

    void HideWindows()
    {
        if (!_visible) return;
        _visible = false;
        _dockFade = default;
        _battery = default;
        _highlight = default;
        CancelPress();
        HideTip();
        _over = false;
        if (_hit != 0) ShowWindow(_hit, 0);
        if (_hwnd != 0) ShowWindow(_hwnd, 0);
    }

    void DestroyPair()
    {
        Native.OwnChildren.Remove(_hit);
        Native.OwnChildren.Remove(_hwnd);
        if (_hit != 0) DestroyWindow(_hit);
        if (_hwnd != 0) DestroyWindow(_hwnd);
        _hit = _hwnd = 0;
    }

    void ReleaseWindows()
    {
        HideWindows();
        _start?.Dispose();
        _start = null;
        _tip?.Dispose();
        _tip = null;
        DestroyPair();
        _hitRect = default;
        _parent = 0;
    }

    void Reveal() => _ready = true;

    int? PlaceWindow(int? desiredX = null)
    {
        using var timing = new Diag.Timing("place widget");
        if (_hwnd == IntPtr.Zero) return null;
        if (Native.GetTaskbarRect() is not { } tb) return null;

        double scale = (_bar?.Dpi ?? HaloBattery.Host.Surfaces.NativeSurfaceInterop.DpiAt(tb.Left, tb.Top)) / 96d;
        bool horizontal = tb.Width >= tb.Height;

        int w, h, x, y;
        bool docked = false;
        int column = (int)Math.Round(24 * scale);
        if (horizontal)
        {
            h = tb.Height;
            int button = WidgetHighlight.ButtonSize(h, (float)scale);
            var anchor = _settings.DockToFirstIcon ? _firstRect : _startRect;
            int? edge = _settings.DockToTray ? _trayLeft - _battery.Reserved : IconsDock ? anchor?.Left : null;
            int slot = _settings.DockToTray ? _trayButton : anchor?.Width ?? 0;
            int? occupied = _settings.DockToTray ? _lastRight :
                _settings.DockToFirstIcon ? _startRect?.Right : null;
            if (_settings.OffsetXDip == null && _settings.X is int legacy)
                _settings.OffsetXDip = (legacy - tb.Left) / scale;
            int? manual = _settings.OffsetXDip is double dip ? tb.Left + (int)Math.Round(dip * scale) : null;
            var layout = _settings.DockToLeft
                ? TaskbarLayout.MeasureLeft(tb.Left, _trayLeft is int tray && tray > tb.Left ? Math.Min(tray, tb.Right) : tb.Right,
                    scale, _settings.Width, LayoutStart is { } start ? new(start.Left, start.Right) : null, _leftSlots, button)
                : TaskbarLayout.Measure(tb.Left, tb.Right, scale, _settings.Width, edge, occupied, Math.Max(slot, button), manual, desiredX);
            w = layout.Width;
            x = layout.X;
            if (_settings.DockToTray && layout.Docked) x += _battery.Reserved - _battery.Position;
            if (_settings.DockToLeft) slot = Math.Min(w, TaskbarLayout.LeftSlot(scale));
            docked = layout.Docked;
            if (docked && slot > 0) column = slot;
            y = tb.Top;
        }
        else
        {
            // Вертикальная панель: просто низ панели, без перетаскивания
            w = tb.Width;
            h = (int)(48 * scale);
            x = tb.Left;
            y = tb.Bottom - h;
        }

        if (w <= 0 || h <= 0) return null;
        _bounds = new RECT(x, y, x + w, y + h);
        _scale = (float)scale;
        column = Math.Min(w, column);
        bool leading = _settings.DockToLeft;
        float trailing = docked ? 0 : 6 * _scale;
        float anchorX = leading ? column * .5f : w - trailing - column * .5f;
        _buttonSize = Math.Min(w, WidgetHighlight.ButtonSize(h, _scale));
        _buttonLeft = Math.Clamp((int)MathF.Floor(anchorX - _buttonSize * .5f + .5f), 0, w - _buttonSize);
        _ringX = _buttonLeft + _buttonSize * .5f;
        _centerY = h * .5f + (float)_settings.OffsetY * _scale;
        _textX = leading ? Math.Max(column, _buttonLeft + _buttonSize) : 10 * _scale;
        _textWidth = leading ? w - _textX - 10 * _scale : Math.Min(w - trailing - column, _buttonLeft) - 16 * _scale;
        return x;
    }

    POINT Local(int x, int y)
    {
        var point = new POINT(x, y);
        if (_embedded) MapWindowPoints(0, _parent, ref point, 1);
        return point;
    }

    void PositionHitSlot()
    {
        bool leading = _settings.DockToLeft;
        int end = _buttonLeft + _buttonSize;
        int width = _buttonSize;
        if (_lyrics.Showing && !_host.FlyoutOpen)
            width = Math.Max(width, (int)Math.Round((_bounds.Width - 10 * _scale -
                (leading ? 0 : _bounds.Width - end)) / 2));
        int left = _bounds.Left + (leading ? _buttonLeft : end - width);
        width = Math.Min(width, _bounds.Right - left);
        int height = _bounds.Height;
        var hit = new RECT(left, _bounds.Top, left + width, _bounds.Bottom);
        if (_visible && _hitRect.Equals(hit)) return;
        if (_hitSurface?.Width != width || _hitSurface.Height != height)
        {
            _hitSurface?.Dispose();
            _hitSurface = new(width, height);
            _hitSurface.Canvas.Clear(new SKColor(0, 0, 0, 1));
        }
        var pos = Local(left, _bounds.Top);
        _hitSurface.Present(_hit, pos.X, pos.Y, width);
        _hitRect = hit;
    }

    static double Follow(double value, double target, double speed)
    {
        double next = value + (target - value) * speed;
        return Math.Abs(target - next) < .001 ? target : next;
    }

    internal void Tick()
    {
        if (!_tracking) return;
        long now = Environment.TickCount64;
        if (now >= _nextMeasurement) MeasureBar();
        if (_bar == null || _hwnd == 0 || _hit == 0) return;
        AdvanceTaskList();
        bool playing = _host.Snapshot?.Playing == true;
        double level = playing && _settings.Visualizer ? Math.Clamp(_host.Level, 0, 1) : 0;
        FlyoutPulse = music.Advance(level, _settings.Visualizer);
        var (noteLevel, attack, glow) = FlyoutPulse;
        double motionTime = MotionTime;
        _dockFade.Advance(motionTime);
        FollowBattery(motionTime);
        double seconds = motionTime / 1000;
        // A paused track needs only the slow palette drift. Keep the
        // shell, input and any lyric transitions at the live frame rate.
        double hueTime = playing ? seconds : Math.Floor(seconds * 30) / 30;
        bool react = _settings.Visualizer && _settings.StartButtonReactsToSound;
        _start?.Animate(motionTime, react ? noteLevel : 0, _settings.Glow, react ? attack : 0,
            react ? glow : .15, react && playing ? seconds : 0, _startStrip.Active);
        if (!_ready && now < _revealAt || _bounds.Width <= 0 || _bounds.Height <= 0) return;
        if (_dockFade.Leaving && _surface != null)
        {
            // Fade the last complete frame while the new anchor is measured.
            _surface.Present(_hwnd, _fadeOrigin.X, _fadeOrigin.Y, _surface.Width, _dockFade.Alpha);
            return;
        }
        bool dot = _ringPressed || _host.FlyoutOpen;
        bool over = _over && GetCursorPos(out var cursor) && ContainsRing(cursor.X, cursor.Y);
        bool active = over || (_host.FlyoutOpen && !MenuWindow.IsPresented);
        bool down = over && (_ringPressed || GetKeyState(2) < 0);
        if (_highlight.Update(motionTime, active, down, _host.Light)) _lastPausedFrame = null;
        _press = Follow(_press, dot ? 1 : 0, dot ? .35 : .2);
        _fade = Follow(_fade, 1, .06);
        _textAlpha = Follow(_textAlpha, _host.FlyoutOpen ? 0 : 1, .18);
        PausedFrame? frame = null;
        if (!playing && !_lyrics.Animating && !_dragging && !_dockFade.Active)
        {
            frame = new PausedFrame(_bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, _buttonLeft,
                _settings.Glow ? hueTime : 0, noteLevel, glow, _fade, _press, _textAlpha,
                _host.ShowCaption ? _host.Track : null, _host.Snapshot?.HasTimeline == true ? _host.Lines : null, _host.Position + _host.TrackOffset);
            if (_visible && _lastPausedFrame == frame)
            {
                EnsureOnTop();
                UpdateTip(now);
                return;
            }
        }
        if (_surface?.Width != _bounds.Width || _surface.Height != _bounds.Height)
        {
            _surface?.Dispose();
            _surface = new(_bounds.Width, _bounds.Height);
        }
        var canvas = _surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        _surface.Highlight(_highlight, _ringX, _buttonSize, _scale, _host.Light);
        _lyrics.Render(canvas, _textX, _textWidth, _centerY, _scale, seconds,
            glow, _textAlpha, _sung, _dim);
        // WPF rounded the 15 DIP square and its top-left independently.
        float side = MathF.Round(15 * _scale);
        float cx = MathF.Round(_ringX - side / 2) + side / 2;
        float cy = MathF.Round(_centerY - side / 2) + side / 2;
        _palette.DrawRing(canvas, cx, cy, _scale, _fade, _press, noteLevel,
            attack, glow, hueTime, _sung, _settings.Glow, _host.Light);
        var pos = Local(_bounds.Left, _bounds.Top);
        _surface.Present(_hwnd, pos.X, pos.Y, _bounds.Width, _dockFade.Alpha);
        PositionHitSlot();
        _lastPausedFrame = frame;
        if (!_visible)
        {
            SetWindowPos(_hwnd, _embedded ? 0 : -1, 0, 0, 0, 0, 0x53);
            SetWindowPos(_hit, _embedded ? 0 : -1, 0, 0, 0, 0, 0x53);
            _visible = true;
        }
        EnsureOnTop();
        UpdateTip(now);
    }

    void EnsureOnTop()
    {
        if (!_visible || _hwnd == 0 || _hit == 0 || _dragging) return;
        if (_embedded)
        {
            if (!Native.IsTopChild(_parent, _hwnd)) Native.RaiseChild(_hwnd);
            if (!Native.IsTopChild(_parent, _hit)) Native.RaiseChild(_hit);
        }
        else if (!MenuWindow.IsOpen && Native.NeedsRaise(_hwnd))
        {
            Native.BringToTop(_hwnd);
            Native.BringToTop(_hit);
        }
    }

    public void Dispose()
    {
        if (!_tracking) return;
        StopTracking();
        ReleaseWindows();
        instance = null;
        _surface?.Dispose();
        _hitSurface?.Dispose();
        _palette.Dispose();
        _lyrics.Dispose();
    }
}
