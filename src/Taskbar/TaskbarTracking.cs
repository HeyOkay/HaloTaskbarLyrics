using System.Windows.Threading;
using HaloBattery.Host.Surfaces;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

public partial class OverlayWindow
{
    readonly WidgetTaskButtons _buttons = new();
    readonly AnchorMotion _startMotion = new(), _firstMotion = new();
    readonly TaskListMotion _strip = new(), _startStrip = new();
    static double MotionTime => System.Diagnostics.Stopwatch.GetTimestamp() * 1000d / System.Diagnostics.Stopwatch.Frequency;
    readonly DispatcherTimer _layoutTimer = new(DispatcherPriority.Render);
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
    bool _queued, _measuring, _tracking;
    bool IconsDock => _settings.DockToIcons || _settings.DockToFirstIcon;
    int? _trayLeft;
    int _trayButton;
    TaskbarLayout.Slot[]? _leftSlots;
    long _nextSlotRead;
    bool _readingSlots;

    // Enumerate the XAML frame independently of the fast Start/strip worker.
    // A slow accessibility provider must never delay the Start cover or WPF.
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
        _layoutTimer.Tick += (_, _) => MeasureBar();
        _shellEvent = (_, _, hwnd, _, _, _, _) =>
        {
            if (hwnd == 0 || !_tracking) return;
            var shell = Native.TaskbarHandle();
            if (hwnd == shell || Native.GetParent(hwnd) == shell) RequestLayout();
        };
        uint pid = Native.ProcessOf(Native.TaskbarHandle());
        if (pid != 0)
        {
            // Explorer moves its Win32 proxies as it changes XAML layout.
            _locationHook = Native.SetWinEventHook(0x800B, 0x800B, 0, _shellEvent, pid, 0, 2);
            _reorderHook = Native.SetWinEventHook(0x8004, 0x8004, 0, _shellEvent, pid, 0, 2);
        }
        RequestLayout();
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
        _layoutTimer.Stop();
        if (_locationHook != 0) Native.UnhookWinEvent(_locationHook);
        if (_reorderHook != 0) Native.UnhookWinEvent(_reorderHook);
    }

    void RequestLayout(bool reset = false)
    {
        if (!_tracking) return;
        if (reset)
        {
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
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _queued = false;
            if (_tracking) MeasureBar();
        }));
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
        if ((_strip.Active || _startStrip.Active) && !_measuring) MeasureBar();
    }

    // One UIA job at a time. Never apply data from a previous shell, DPI,
    // taskbar geometry or docking mode to the next layout.
    async void MeasureBar()
    {
        long now = Environment.TickCount64;
        var interval = TimeSpan.FromMilliseconds(now < _fastUntil ? 16 : 200);
        if (_layoutTimer.Interval != interval) _layoutTimer.Interval = interval;
        if (!_layoutTimer.IsEnabled) _layoutTimer.Start();
        WidgetTaskbar? current = WidgetTaskbar.Locate();
        if (current == null && Native.GetTaskbarRect() is { } raw &&
            raw.Width > raw.Height && raw.Height is >= 12 and <= 512 &&
            Native.GetTrayNotifyLeft(Native.TaskbarHandle()) == null)
        {
            // Alternative shells may expose Start and the tray only via UIA.
            current = new(Native.TaskbarHandle(), raw.Right, raw.Top, raw.Height, DpiAt(raw.Left, raw.Top));
        }
        if (current is not { } bar)
        {
            _strip.Reset();
            _startStrip.Reset();
            _start?.Hide();
            if (_bar != null) { _bar = null; _generation++; }
            return;
        }
        if (bar.Dpi != _lastDpi)
        {
            if (_lastDpi != 0) _dpiUntil = now + 1300;
            _lastDpi = bar.Dpi;
        }
        int edge = _bar == bar && Native.GetTrayNotifyLeft(bar.Shell) == null && _trayLeft.HasValue
            ? _trayLeft.Value : Native.BeforeBattery(bar.Shell, bar.Right, bar.Top);
        if (_bar != bar || _trayLeft != edge)
        {
            bool resized = _bar is not { } old || old.Shell != bar.Shell || old.Dpi != bar.Dpi ||
                           old.Top != bar.Top || old.Height != bar.Height;
            if (resized)
            {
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
            if (!_dragging && (_settings.DockToTray || !IconsDock && !_settings.DockToLeft)) PlaceWindow();
            if (_settings.DockToTray) Reveal();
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
                    r.Left > 2 && System.Windows.SystemParameters.ClientAreaAnimation;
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
                    System.Windows.SystemParameters.ClientAreaAnimation;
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
            // Advance from the layout timer too when WPF is idle (paused audio).
            if (_startStrip.Active || _strip.Active) WakeForMotion();
            if (_startStrip.Active) AdvanceStart(bar);
            else if (_startRect is { } rect) _start?.Place(bar, rect);
            else _start?.Hide();
            if (!previous.Equals((LayoutStart, _firstRect, _lastRight, _trayButton, _trayLeft)))
            {
                if (now >= _fastUntil) RequestLayout();
                _fastUntil = now + 750;
                if (!_dragging) PlaceWindow();
                if (Diag.Enabled)
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (!_tracking || _bar != bar || !Native.GetWindowRect(_hwnd, out var actual)) return;
                        var center = RingScreenCenter();
                        Diag.Write($"Taskbar DPI={bar.Dpi} start={_startRect?.Left} icons={_firstRect?.Left}..{_lastRight} tray={_trayLeft} actual={actual.Left},{actual.Top}-{actual.Right},{actual.Bottom} ring={center.X:0},{center.Y:0}");
                    }));
            }
            if (IconsDock && (_settings.DockToFirstIcon ? _firstRect : _startRect) != null) Reveal();
            if (_settings.DockToLeft && _startRect != null && _leftSlots != null) Reveal();
        }
        catch (Exception ex) { Diag.Write("Taskbar measurement: " + ex.Message); }
        finally { _measuring = false; }
    }
}
