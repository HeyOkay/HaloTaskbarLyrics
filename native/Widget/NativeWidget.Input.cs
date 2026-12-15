using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

internal sealed partial class NativeWidget
{
    [DllImport("user32")] static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();
    NativeTip? _tip;
    TrackInfo? _tipTrack;
    long _tipAt;
    bool _over, _ringPressed, _dragging, _dragMoved, _closeFlyout, _closeMenu;
    int _pressX, _initialX;

    internal bool ContainsRing(int x, int y) => _visible && _hitRect.Contains(x, y) &&
        x >= _bounds.Left + _buttonLeft && x < _bounds.Left + _buttonLeft + _buttonSize;

    void HideTip()
    {
        _tipAt = 0;
        _tipTrack = null;
        _tip?.Hide();
    }

    void UpdateTip(long now)
    {
        if (!_over || _tipAt == 0 || now < _tipAt) return;
        if (_dragging || _host.FlyoutOpen || MenuWindow.IsPresented || !GetCursorPos(out var p) ||
            !_hitRect.Contains(p.X, p.Y))
        {
            HideTip();
            return;
        }
        if (_tip?.IsShown == true && ReferenceEquals(_tipTrack, _host.Track))
        {
            _tip.Advance();
            return;
        }
        _tipTrack = _host.Track;
        if (_tipTrack?.DisplayName is not { Length: > 0 } text || Native.GetTaskbarRect() is not { } bar)
        {
            _tip?.Hide();
            return;
        }
        _tip ??= new(_hit);
        _tip.Show(text, p.X, bar.Top - (int)Math.Round(13 * _scale), bar.Left, bar.Right);
        _tip.Advance();
    }

    // WM_LBUTTON* is relative to the input slot. Sampling GetCursorPos
    // here can turn a quick click into a drag while the UI finishes a frame.
    POINT PressPoint(nint lp) => new(_hitRect.Left + (short)lp, _hitRect.Top + (short)(lp >> 16));

    void BeginPress(nint lp)
    {
        _host.Wake();
        HideTip();
        MenuWindow.CloseOpen();
        var cursor = PressPoint(lp);
        _pressX = cursor.X;
        _initialX = _bounds.Left;
        _ringPressed = ContainsRing(cursor.X, cursor.Y);
        _closeFlyout = _host.FlyoutOpen;
        _dragMoved = false;
        _dragging = !_settings.Locked;
        if (_dragging || _ringPressed) SetCapture(_hit);
    }

    void MovePointer()
    {
        if (!_over)
        {
            _host.Wake();
            _over = true;
            _tipAt = Environment.TickCount64 + 600;
            var track = new TRACKMOUSEEVENT
                { Size = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), Flags = 2, Window = _hit };
            TrackMouseEvent(ref track);
        }
        if (!_dragging || !GetCursorPos(out var p)) return;
        int dx = p.X - _pressX;
        if (!_dragMoved && Math.Abs(dx) < 4) return;
        _dragMoved = true;
        _ringPressed = false;
        _settings.DockToTray = _settings.DockToIcons = _settings.DockToLeft = _settings.DockToFirstIcon = false;
        _dock = Dock;
        _dockFade = default;
        _battery = default;
        if (PlaceWindow(_initialX + dx) is int x && Native.GetTaskbarRect() is { } bar)
        {
            _settings.X = x;
            _settings.OffsetXDip = (x - bar.Left) / (double)_scale;
        }
    }

    void CancelPress()
    {
        bool save = _dragMoved;
        _dragging = _dragMoved = _ringPressed = false;
        if (_hit != 0 && GetCapture() == _hit) ReleaseCapture();
        if (save) _host.Save();
    }

    void EndPress(nint lp)
    {
        var p = PressPoint(lp);
        bool click = _ringPressed && ContainsRing(p.X, p.Y) &&
            (!_dragging || Math.Abs(p.X - _pressX) < 4);
        CancelPress();
        if (click && (!_closeFlyout || _host.FlyoutOpen)) _host.ToggleFlyout();
        _host.Wake();
    }

    static unsafe nint WindowProcedure(nint hwnd, uint msg, nuint wp, nint lp)
    {
        try
        {
            if (instance is { } self && (hwnd == self._hit || hwnd == self._hwnd))
            {
                switch (msg)
                {
                    case 0x0021: return 3;
                    // Shell transitions such as Win+D can temporarily
                    // demote an owned popup in standalone rescue mode.
                    case Native.WM_WINDOWPOSCHANGING when !self._embedded && self._visible && lp != 0:
                        var pos = (Native.WINDOWPOS*)lp;
                        var after = pos->hwndInsertAfter;
                        if ((pos->flags & Native.SWP_NOZORDER) == 0 &&
                            (after == Native.HWND_NOTOPMOST || after == Native.HWND_BOTTOM ||
                             after != 0 && after != Native.HWND_TOPMOST && !Native.IsTopmost(after)))
                        {
                            if (MenuWindow.IsOpen) pos->flags |= Native.SWP_NOZORDER;
                            else pos->hwndInsertAfter = Native.HWND_TOPMOST;
                        }
                        break;
                    case 0x0082:
                        Native.OwnChildren.Remove(hwnd);
                        if (hwnd == self._hit) self._hit = 0;
                        else self._hwnd = 0;
                        break;
                    case 0x02E0: case 0x02E3: case 0x007E: case 0x001A:
                        self.RequestLayout(reset: true);
                        break;
                    case 0x0020 when NativeSurfaceCursor.IsClient(lp):
                        return NativeSurfaceCursor.HandleClient(self._settings.Locked ? NativeSurfaceCursor.Arrow : 32644);
                    case 0x0200: self.MovePointer(); return 0;
                    case 0x02A3:
                        self._over = false;
                        if (GetCapture() != self._hit) self._ringPressed = false;
                        self.HideTip();
                        return 0;
                    case 0x0201: self.BeginPress(lp); return 0;
                    case 0x0202: self.EndPress(lp); return 0;
                    case 0x001F: case 0x0215: self.CancelPress(); break;
                    case 0x0204: self._closeMenu = MenuWindow.IsPresented; return 0;
                    case 0x0205: case 0x007B:
                        self.HideTip();
                        if (self._closeMenu) MenuWindow.CloseOpen();
                        else self._host.ToggleMenu();
                        self._closeMenu = false;
                        return 0;
                }
            }
        }
        catch (Exception ex) { Diag.Write("Widget input: " + ex.Message); }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }
}
