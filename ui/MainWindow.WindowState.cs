// Adapted from HeyOkay/HaloBattery 773f808, MainWindow.WindowState.cs
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    readonly WindowStateStore windowStore = WindowStateStore.ForProfile();
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    SettingsWindowState normal = new();
    bool tracking;

    void RestoreWindowState()
    {
        var saved = windowStore.Load();
        expanded = saved.RailExpanded;
        rail.Width = new(expanded ? 228 : 64);
        var monitor = FindWindowMonitor(saved);
        var work = monitor.Work;
        RectInt32 Bounds(double scale)
        {
            int width = Math.Min(work.Width, (int)Math.Round(Math.Max(790,saved.Width)*scale));
            int height = Math.Min(work.Height, (int)Math.Round(Math.Max(560,saved.Height)*scale));
            return new(Math.Clamp(saved.X ?? work.X+(work.Width-width)/2, work.X, work.X+work.Width-width),
                Math.Clamp(saved.Y ?? work.Y+(work.Height-height)/2, work.Y, work.Y+work.Height-height), width, height);
        }
        // Select the destination monitor before reading its current DPI.
        AppWindow.MoveAndResize(Bounds(saved.Dpi/96d));
        int dpi = CurrentDpi();
        SetMinimumSize(work,dpi);
        var rect = Bounds(dpi/96d);
        AppWindow.MoveAndResize(rect);
        normal = saved with { Width=rect.Width*96d/dpi, Height=rect.Height*96d/dpi, X=rect.X, Y=rect.Y,
            Dpi=dpi, Monitor=monitor.Name };
        saveTimer.Tick += (_,_) =>
        {
            saveTimer.Stop();
            if (!closing) _ = windowStore.SaveAsync(normal);
        };
        AppWindow.Closing += (_,_) => CaptureWindowState();
    }

    int CurrentDpi()
    {
        int dpi = (int)GetDpiForWindow(hwnd);
        return dpi is >=48 and <=768 ? dpi : 96;
    }

    void SetMinimumSize(RectInt32 work, int dpi)
    {
        presenter.PreferredMinimumWidth = Math.Min(work.Width, (int)Math.Round(790*dpi/96d));
        presenter.PreferredMinimumHeight = Math.Min(work.Height, (int)Math.Round(560*dpi/96d));
    }

    internal void PrepareForShow()
    {
        if (normal.Maximized) presenter.Maximize();
        tracking = true;
        UpdateMaximizeButton();
    }

    void CaptureWindowState()
    {
        if (!tracking || closing) return;
        var next = normal with { RailExpanded=expanded };
        if (presenter.State != OverlappedPresenterState.Minimized && !IsIconic(hwnd))
        {
            var monitor = CurrentWindowMonitor();
            int dpi = CurrentDpi();
            if (normal.Dpi != dpi || normal.Monitor != monitor.Name)
                SetMinimumSize(monitor.Work,dpi);
            next = next with { Monitor=monitor.Name, Dpi=dpi };
            if (presenter.State == OverlappedPresenterState.Maximized || IsZoomed(hwnd))
                next = next with { Maximized=true };
            else if (presenter.State == OverlappedPresenterState.Restored)
            {
                var size = AppWindow.Size;
                var position = AppWindow.Position;
                var bounds = next with { Width=size.Width*96d/dpi, Height=size.Height*96d/dpi,
                    X=position.X, Y=position.Y, Maximized=false };
                if (bounds.IsValid) next = bounds;
            }
        }
        if (normal == next) return;
        normal = next;
        saveTimer.Stop();
        saveTimer.Start();
    }

    void FlushWindowState()
    {
        tracking = false;
        saveTimer.Stop();
        // Closed is the last opportunity before WinUI exits. The store never
        // awaits the dispatcher and serializes behind any pending timer write.
        windowStore.SaveAsync(normal).GetAwaiter().GetResult();
    }

    private sealed record WindowMonitor(string Name,RectInt32 Work);
    private WindowMonitor FindWindowMonitor(SettingsWindowState state)
    {
        WindowMonitor? match=null;
        if(state.Monitor.Length>0)
        {
            MonitorEnumProc callback=(nint monitor,nint device,ref NativeWindowRect rect,nint data)=>
            {
                if(TryWindowMonitor(monitor,out var candidate) && candidate.Name==state.Monitor) match=candidate;
                return match is null;
            };
            EnumDisplayMonitors(0,0,callback,0);
        }
        if(match is not null) return match;
        if(state.X is int x && state.Y is int y)
        {
            var rect=new NativeWindowRect { Left=x,Top=y,Right=x+(int)Math.Round(state.Width*state.Dpi/96.0),Bottom=y+(int)Math.Round(state.Height*state.Dpi/96.0) };
            if(TryWindowMonitor(MonitorFromRect(ref rect,2),out var nearest)) return nearest;
        }
        return CurrentWindowMonitor();
    }

    private WindowMonitor CurrentWindowMonitor()
    {
        if(TryWindowMonitor(MonitorFromWindow(hwnd,2),out var monitor)) return monitor;
        return new("",DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Nearest).WorkArea);
    }

    private static bool TryWindowMonitor(nint monitor,out WindowMonitor value)
    {
        var info=new NativeMonitorInfo { Size=Marshal.SizeOf<NativeMonitorInfo>(),Device="" };
        if(monitor!=0 && GetMonitorInfo(monitor,ref info) && info.Work.Right>info.Work.Left && info.Work.Bottom>info.Work.Top)
        {
            value=new(info.Device,new RectInt32(info.Work.Left,info.Work.Top,info.Work.Right-info.Work.Left,info.Work.Bottom-info.Work.Top));
            return true;
        }
        value=new("",default);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowRect { internal int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct NativeMonitorInfo
    {
        internal int Size;
        internal NativeWindowRect Monitor,Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string Device;
    }
    private delegate bool MonitorEnumProc(nint monitor,nint device,ref NativeWindowRect rect,nint data);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool EnumDisplayMonitors(nint device,nint clip,MonitorEnumProc callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="GetMonitorInfoW")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(nint monitor,ref NativeMonitorInfo info);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref NativeWindowRect rect,uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(nint window);
}
