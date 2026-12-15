using HaloBattery.Host.Surfaces;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

internal sealed partial class NativeWidget
{
    readonly WidgetTaskButtons _buttons = new();
    readonly AnchorMotion _startMotion = new(), _firstMotion = new();
    readonly TaskListMotion _strip = new(), _startStrip = new();
    static double MotionTime => System.Diagnostics.Stopwatch.GetTimestamp() * 1000d / System.Diagnostics.Stopwatch.Frequency;
    long _nextMeasurement;
    uint _shellPid;
    Native.WinEventProc? _shellEvent;
    nint _locationHook, _reorderHook;
    WidgetTaskbar? _bar;
    RECT? _startRect, _firstRect;
    RECT? LayoutStart
    {
        get
        {
            if (!_settings.DockToLeft || _startRect is not { } r ||
                _startStrip.LeftmostEdge is not int right) return _startRect;
            return new RECT(right - r.Width, r.Top, right, r.Bottom);
        }
    }
    int? _lastRight;
    long _fastUntil, _nextTrayRead, _lastStartSeen, _lastFirstSeen;
    long _dpiUntil;
    uint _lastDpi;
    int _generation;
    bool _measuring, _tracking;
    bool IconsDock => _settings.DockToIcons || _settings.DockToFirstIcon;
    int? _trayLeft;
    int _trayButton;
    nint _batteryWindow;
    BatterySlide _battery;
    TaskbarLayout.Slot[]? _leftSlots;
    long _nextSlotRead;
    bool _readingSlots;

    // Enumerate the XAML frame independently of the fast Start/strip worker.
    // A slow accessibility provider must never delay the Start cover or rendering.
    async void ReadLeftSpace(WidgetTaskbar bar, long now)
    {
        if (_readingSlots || now < _nextSlotRead) return;
        _readingSlots = true;
        int generation = _generation;
        _nextSlotRead = now + (now < _fastUntil ? 150 : 600);
        try
        {
            var slots = await Task.Run(() => TrayLocator.ReadTaskbarSlots(bar.Shell, bar.Top, bar.Height));
            if (!_tracking || generation != _generation || _bar != bar || !_settings.DockToLeft ||
                slots == null || (_leftSlots != null && slots.AsSpan().SequenceEqual(_leftSlots))) return;
            _leftSlots = slots;
            if (!_dragging) PlaceWindow();
            if (_startRect != null) Reveal();
        }
        catch (Exception ex) { Diag.Write("Left taskbar slots: " + ex.Message); }
        finally { _readingSlots = false; }
    }

    void StartTracking()
    {
        _tracking = true;
        _fastUntil = Environment.TickCount64 + 750;
        _systemEvent = (_, ev, _, _, _, _, _) =>
        {
            if (!_tracking) return;
            _start?.OnShellEvent(ev);
            if (ev is Native.EVENT_SYSTEM_FOREGROUND or 0x0016 or Native.EVENT_SYSTEM_MINIMIZEEND)
            {
                EnsureOnTop();
                RequestLayout();
            }
        };
        _systemHook = Native.SetWinEventHook(3, 0x17, 0, _systemEvent, 0, 0, 2);
        _shellEvent = (_, _, hwnd, _, _, _, _) =>
        {
            if (hwnd == 0 || !_tracking) return;
            var shell = Native.TaskbarHandle();
            if (hwnd == shell || Native.GetParent(hwnd) == shell) RequestLayout();
        };
    }

    Native.WinEventProc? _systemEvent;
    nint _systemHook;

    void WatchShell(nint shell)
    {
        uint pid = Native.ProcessOf(shell);
        if (pid == _shellPid) return;
        if (_locationHook != 0) Native.UnhookWinEvent(_locationHook);
        if (_reorderHook != 0) Native.UnhookWinEvent(_reorderHook);
        _shellPid = pid;
        _locationHook = _reorderHook = 0;
        if (pid != 0)
        {
            // Explorer moves its Win32 proxies as it changes XAML layout.
            _locationHook = Native.SetWinEventHook(0x800B, 0x800B, 0, _shellEvent!, pid, 0, 2);
            _reorderHook = Native.SetWinEventHook(0x8004, 0x8004, 0, _shellEvent!, pid, 0, 2);
        }
    }

    // After UIA has reported the target, Explorer may replay an animation
    // beginning at its old position. Ignore just that reverse excursion.
    sealed class AnchorMotion
    {
        readonly AnchorFilter filter = new();
        internal RECT Accept(RECT? old, RECT next, long now, bool dpiTransition)
        {
            if (old is not { } prev || prev.Width != next.Width || prev.Top != next.Top)
            {
                filter.Reset();
                return next;
            }
            return filter.Accept(prev.Left, next.Left, next.Width, now, dpiTransition) ? next : prev;
        }
    }

    void StopTracking()
    {
        _tracking = false;
        _buttons.Dispose();
        if (_systemHook != 0) Native.UnhookWinEvent(_systemHook);
        if (_locationHook != 0) Native.UnhookWinEvent(_locationHook);
        if (_reorderHook != 0) Native.UnhookWinEvent(_reorderHook);
    }

    void RequestLayout(bool reset = false)
    {
        if (!_tracking) return;
        if (reset)
        {
            _lastPausedFrame = null;
            _generation++;
            _nextTrayRead = 0;
            _nextSlotRead = 0;
            _bar = null;
            _strip.Reset();
            _startStrip.Reset();
            _startRect = _firstRect = null;
            _lastRight = _trayLeft = null;
            _trayButton = 0;
            HideTip();
        }
        _fastUntil = Environment.TickCount64 + 750;
        _nextMeasurement = 0;
        _host.Wake();
    }

    // Start and the first app share Explorer's animated strip on a centered
    // taskbar. Left-aligned Start can be independent (e.g. Windhawk).
    void AdvanceStart(WidgetTaskbar bar)
    {
        if (!_startStrip.Active || _startRect is not { } rect) return;
        int right = _startStrip.Position(MotionTime);
        if (right == rect.Right) return;
        var moved = new RECT(right - rect.Width, rect.Top, right, rect.Bottom);
        _startRect = moved;
        _start?.Place(bar, moved, moving: true);
    }

    void AdvanceTaskList()
    {
        if (!_tracking || (!_strip.Active && !_startStrip.Active)) return;
        var oldStart = LayoutStart;
        if (_bar is { } bar) AdvanceStart(bar);
        bool moved = !Nullable.Equals(oldStart, LayoutStart);
        if (_strip.Active && _firstRect is { } rect && !_dragging)
        {
            int left = _strip.Position(MotionTime);
            if (rect.Left != left)
            {
                _firstRect = new(left, rect.Top, left + rect.Width, rect.Bottom);
                moved = true;
            }
        }
        if (moved && !_dragging && (IconsDock || _settings.DockToLeft)) PlaceWindow();
    }

    void FollowBattery(double now)
    {
        if (!_settings.DockToTray || _bar is not { } bar || _trayLeft is not int edge) return;
        // Only sample the cached neighbour. Don't trigger a taskbar UIA
        // rescan or invalidate the in-flight Explorer measurement per frame.
        int width = Native.BatteryWidth(_batteryWindow, edge, bar.Top);
        int target = BatterySlide.Occupied(width, bar.Dpi);
        bool animate = _visible && !_dockFade.Active &&
            (target == _battery.Target || AnimationsEnabled());
        if (_battery.Advance(target, now, animate) && !_dragging) PlaceWindow();
    }

    // One UIA job at a time. Never apply data from a previous shell, DPI,
    // taskbar geometry or docking mode to the next layout.
    async void MeasureBar()
    {
        try { await MeasureBarAsync(); }
        catch (Exception ex) { Diag.Write("Taskbar tracking: " + ex.Message); }
    }

    async Task MeasureBarAsync()
    {
        long now = Environment.TickCount64;
        _nextMeasurement = now + (now < _fastUntil ? 16 : 200);
        WidgetTaskbar? current = WidgetTaskbar.Locate();
        if (current == null && Native.GetTaskbarRect() is { } raw &&
            raw.Width > raw.Height && raw.Height is >= 12 and <= 512 &&
            Native.GetTrayNotifyLeft(Native.TaskbarHandle()) == null)
        {
            // Alternative shells may expose Start and the tray only via UIA.
            current = new(Native.TaskbarHandle(), raw.Right, raw.Top, raw.Height, DpiAt(raw.Left, raw.Top));
        }
        if (current == null && Native.GetTaskbarRect() is { } vertical && vertical.Width < vertical.Height &&
            vertical.Width is >= 12 and <= 512 && !Native.IsForegroundFullscreen(_hwnd))
        {
            var side = new WidgetTaskbar(Native.TaskbarHandle(), vertical.Right, vertical.Top, vertical.Height,
                DpiAt(vertical.Left, vertical.Top));
            WatchShell(side.Shell);
            Attach(side);
            _start?.Hide();
            if (_bar != side)
            {
                _generation++;
                _bar = side;
                PlaceWindow();
                Reveal();
            }
            return;
        }
        if (current is not { } bar)
        {
            _strip.Reset();
            _startStrip.Reset();
            HideWindows();
            _start?.Hide();
            if (_bar != null) { _bar = null; _generation++; }
            return;
        }
        WatchShell(bar.Shell);
        Attach(bar);
        if (bar.Dpi != _lastDpi)
        {
            if (_lastDpi != 0) _dpiUntil = now + 1300;
            _lastDpi = bar.Dpi;
        }
        _batteryWindow = _settings.DockToTray ? Native.BatteryWindow(bar.Shell) : 0;
        int edge = _bar == bar && Native.GetTrayNotifyLeft(bar.Shell) == null && _trayLeft.HasValue
            ? _trayLeft.Value : bar.Right;
        if (_bar != bar || _trayLeft != edge)
        {
            bool resized = _bar is not { } old || old.Shell != bar.Shell || old.Dpi != bar.Dpi ||
                           old.Top != bar.Top || old.Height != bar.Height;
            if (resized)
            {
                _battery = default;
                _leftSlots = null;
                _nextSlotRead = 0;
                _strip.Reset();
                _startStrip.Reset();
                _startRect = _firstRect = null;
                _lastRight = null;
                _trayButton = 0;
            }
            _bar = bar;
            _generation++;
            _trayLeft = edge;
            _nextTrayRead = 0;
            if (!_dragging) PlaceWindow();
            if (_settings.DockToTray || !IconsDock && !_settings.DockToLeft) Reveal();
        }
        bool tray = _settings.DockToTray;
        bool first = _settings.DockToFirstIcon;
        if (_settings.DockToLeft) ReadLeftSpace(bar, now);
        bool start = _start != null || IconsDock || _settings.DockToLeft;
        if (_measuring || !(start || first || tray)) return;
        _measuring = true;
        int generation = _generation;
        bool readTray = tray && now >= _nextTrayRead;
        try
        {
            var result = await _buttons.Measure(() =>
            {
                RECT? button = null;
                if (start)
                {
                    if (Native.WindowsBuild >= 22000) button = _buttons.Read(bar, true);
                    else if (Native.GetStartWindowRect(bar.Shell) is { } b)
                        button = new(b.Left, b.Top, b.Right, b.Bottom);
                }
                var icon = first ? _buttons.Read(bar, false) : null;
                var last = tray ? _buttons.Read(bar, false, true) : null;
                var notify = readTray ? TrayLocator.FindTray() : null;
                return (button, icon, last, notify);
            });
            if (!_tracking || generation != _generation || _bar != bar) return;
            now = Environment.TickCount64;
            var previous = (LayoutStart, _firstRect, _lastRight, _trayButton, _trayLeft);
            // Start/Search can remove the accessibility peer while open.
            // A left-aligned slot cannot move with the task list. Preserve
            // it until a new reading or a shell/geometry/DPI invalidation.
            if (result.button is { } r)
            {
                _lastStartSeen = now;
                bool animate = Native.WindowsBuild >= 22000 && now >= _dpiUntil &&
                    r.Left > 2 && AnimationsEnabled();
                // The native proxy publishes its destination before the XAML
                // visual starts moving. Compare its left edge to Start's right.
                int? proxy = animate ? Native.TaskListLeft(bar.Shell) : null;
                if (!_startStrip.Observe(proxy, _startRect?.Right, r.Right, r.Width, MotionTime))
                    _startRect = _startMotion.Accept(_startRect, r, now, now < _dpiUntil);
                else _fastUntil = now + 750;
            }
            else if (_startRect is { } oldStart && !AnchorFilter.KeepStart(oldStart.Left, now - _lastStartSeen) &&
                     !_startStrip.Active &&
                     !AnchorFilter.ConfirmCenteredStart(oldStart.Right, Native.TaskListLeft(bar.Shell)))
                _startRect = null;
            if (result.icon is { } i)
            {
                _lastFirstSeen = now;
                bool animate = Native.WindowsBuild >= 22000 && now >= _dpiUntil && !_dragging &&
                    AnimationsEnabled();
                int? proxy = animate ? Native.TaskListLeft(bar.Shell) : null;
                if (!_strip.Observe(proxy, _firstRect?.Left, i.Left, i.Width, MotionTime))
                    _firstRect = _firstMotion.Accept(_firstRect, i, now, now < _dpiUntil);
                else _fastUntil = now + 750;
            }
            else if (now - _lastFirstSeen > 800) { _firstRect = null; _strip.Reset(); }
            _lastRight = result.last?.Right;
            if (readTray)
            {
                _nextTrayRead = now + 5000;
                if (result.notify is { } n)
                {
                    if (n.Button is > 0 and <= 256) _trayButton = n.Button;
                    if (Native.GetTrayNotifyLeft(bar.Shell) == null) _trayLeft = n.Left;
                }
            }
            if (_startStrip.Active || _strip.Active) _host.Wake();
            if (_startStrip.Active) AdvanceStart(bar);
            else if (_startRect is { } rect) _start?.Place(bar, rect);
            else _start?.Hide();
            if (!previous.Equals((LayoutStart, _firstRect, _lastRight, _trayButton, _trayLeft)))
            {
                if (now >= _fastUntil) RequestLayout();
                _fastUntil = now + 750;
                if (!_dragging) PlaceWindow();
                if (Diag.Enabled)
                    Diag.Write($"Taskbar DPI={bar.Dpi} start={_startRect?.Left} icons={_firstRect?.Left}..{_lastRight} tray={_trayLeft} ring={Center.X},{Center.Y}");
            }
            if (IconsDock && (_settings.DockToFirstIcon ? _firstRect : _startRect) != null) Reveal();
            if (_settings.DockToLeft && _startRect != null && _leftSlots != null) Reveal();
        }
        catch (Exception ex) { Diag.Write("Taskbar measurement: " + ex.Message); }
        finally { _measuring = false; }
    }
}
