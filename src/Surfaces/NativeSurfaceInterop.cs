using System.Runtime.InteropServices;
using HaloBattery.Core.Presentation;

namespace HaloBattery.Host.Surfaces;

/// <summary>Software-only USER/GDI/DWM ABI. No composition device is created.</summary>
internal static class NativeSurfaceInterop
{
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { internal int X,Y; internal POINT(int x,int y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] internal struct SIZE { internal int Width,Height; internal SIZE(int w,int h){Width=w;Height=h;} }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT
    {
        internal int Left,Top,Right,Bottom;
        internal RECT(int l,int t,int r,int b){Left=l;Top=t;Right=r;Bottom=b;}
        internal readonly int Width=>Right-Left; internal readonly int Height=>Bottom-Top;
        internal readonly bool Contains(int x,int y)=>x>=Left&&x<Right&&y>=Top&&y<Bottom;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct MONITORINFO { internal uint Size;internal RECT Monitor,Work;internal uint Flags; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] internal struct WNDCLASS
    {internal uint Style;internal WndProc Procedure;internal int ClassExtra,WindowExtra;internal nint Instance,Icon,Cursor,Background;internal string? MenuName;internal string ClassName;}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate nint WndProc(nint hwnd,uint message,nuint wparam,nint lparam);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate nint MouseProc(int code,nint message,nint data);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void EventProc(nint hook,uint evt,nint hwnd,int obj,int child,uint thread,uint time);
    [StructLayout(LayoutKind.Sequential)] internal struct BITMAPINFO { internal uint Size;internal int Width,Height;internal ushort Planes,BitCount;internal uint Compression,ImageSize;internal int XPels,YPels;internal uint Colors,Important; }
    [StructLayout(LayoutKind.Sequential,Pack=1)] internal struct BLEND {internal byte Op,Flags,Alpha,Format;}
    [StructLayout(LayoutKind.Sequential)] private struct ACCENT {internal int State,Flags;internal uint Color;internal int Animation;}
    [StructLayout(LayoutKind.Sequential)] private struct COMPOSITION {internal int Attribute;internal nint Data;internal int Size;}
    [StructLayout(LayoutKind.Sequential)] internal struct MARGINS {internal int Left,Right,Top,Bottom;}
    internal static RECT WorkArea(int x,int y){var info=new MONITORINFO{Size=(uint)Marshal.SizeOf<MONITORINFO>()};GetMonitorInfoW(MonitorFromPoint(new(x,y),2),ref info);return info.Work;}
    internal static TrayTaskbarEdge TaskbarEdge(int x,int y)
    {
        var info=new MONITORINFO{Size=(uint)Marshal.SizeOf<MONITORINFO>()};GetMonitorInfoW(MonitorFromPoint(new(x,y),2),ref info);
        var m=info.Monitor;var w=info.Work;
        var margins=new[]{(TrayTaskbarEdge.Left,(long)w.Left-m.Left),(TrayTaskbarEdge.Top,(long)w.Top-m.Top),(TrayTaskbarEdge.Right,(long)m.Right-w.Right),(TrayTaskbarEdge.Bottom,(long)m.Bottom-w.Bottom)};
        var largest=margins.MaxBy(item=>item.Item2);if(largest.Item2>0)return largest.Item1;
        return new[]{(TrayTaskbarEdge.Left,Math.Abs((long)x-m.Left)),(TrayTaskbarEdge.Top,Math.Abs((long)y-m.Top)),(TrayTaskbarEdge.Right,Math.Abs((long)m.Right-x)),(TrayTaskbarEdge.Bottom,Math.Abs((long)m.Bottom-y))}.MinBy(item=>item.Item2).Item1;
    }
    // WorkArea alone may include the revealed strip of an auto-hidden bar.
    // Prefer the actual shell on this monitor when its geometry is usable.
    internal static (RECT Work, TrayTaskbarEdge Edge, uint Dpi) PopupAnchor(int x, int y)
    {
        var work = WorkArea(x, y);
        if (work.Width <= 0 || work.Height <= 0)
            throw new InvalidOperationException("Cannot locate the taskbar monitor.");
        var edge = TaskbarEdge(x, y);
        nint shell = TaskbarInsertAfterAt(x, y);
        if (shell != -1 && GetWindowRect(shell, out var bar) && bar.Width > 0 && bar.Height > 0)
        {
            if (bar.Width >= bar.Height)
            {
                bool bottom = bar.Top + bar.Height / 2 > work.Top + work.Height / 2;
                edge = bottom ? TrayTaskbarEdge.Bottom : TrayTaskbarEdge.Top;
                if (bottom) work.Bottom = Math.Min(work.Bottom, bar.Top);
                else work.Top = Math.Max(work.Top, bar.Bottom);
            }
            else
            {
                bool right = bar.Left + bar.Width / 2 > work.Left + work.Width / 2;
                edge = right ? TrayTaskbarEdge.Right : TrayTaskbarEdge.Left;
                if (right) work.Right = Math.Min(work.Right, bar.Left);
                else work.Left = Math.Max(work.Left, bar.Right);
            }
        }
        return (work, edge, DpiAt(x, y));
    }
    internal static uint DpiAt(int x,int y){try {return GetDpiForMonitor(MonitorFromPoint(new(x,y),2),0,out uint dx,out _)==0?dx:96;}catch(EntryPointNotFoundException){return 96;}}
    internal static RECT Bounds(nint hwnd){GetWindowRect(hwnd,out var rect);return rect;}
    internal static bool SetCloaked(nint hwnd, bool hidden)
    {
        int value = hidden ? 1 : 0;
        return DwmSetWindowAttribute(hwnd, 13, ref value, sizeof(int)) >= 0; // DWMWA_CLOAK
    }
    internal static void ConfigureChrome(nint hwnd,bool light,bool nativeShadow)
    {
        int dark=light?0:1,corner=nativeShadow?2:1;DwmSetWindowAttribute(hwnd,20,ref dark,4);DwmSetWindowAttribute(hwnd,33,ref corner,4);
        if(!nativeShadow){int nonClient=1,noBorder=-2;DwmSetWindowAttribute(hwnd,2,ref nonClient,4);DwmSetWindowAttribute(hwnd,34,ref noBorder,4);}
        int margin=nativeShadow?1:0;var margins=new MARGINS{Left=margin,Right=margin,Top=margin,Bottom=margin};DwmExtendFrameIntoClientArea(hwnd,ref margins);
    }
    internal readonly record struct BackdropApiState(bool MaterialSucceeded,int CornerResult,int FrameResult,int BorderResult,int MarginResult,int? SystemResult);
    internal static unsafe void DisableAcrylic(nint hwnd)
    {
        var accent=new ACCENT{State=0};var data=new COMPOSITION{Attribute=19,Data=(nint)(&accent),Size=sizeof(ACCENT)};
        SetWindowCompositionAttribute(hwnd,ref data);
    }
    internal static unsafe BackdropApiState ConfigureBackdropWindow(nint hwnd,bool light,NativeBackdropBackend backend,bool nativeFrameHint)
    {
        int dark=light?0:1,corner=2,noBorder=-2,policy=nativeFrameHint?2:1;
        DwmSetWindowAttribute(hwnd,20,ref dark,4);
        int frameResult=DwmSetWindowAttribute(hwnd,2,ref policy,4);
        int cornerResult=DwmSetWindowAttribute(hwnd,33,ref corner,4);
        int borderResult=DwmSetWindowAttribute(hwnd,34,ref noBorder,4);
        int? systemResult=null;
        if(NativeBackdropMaterial.SystemBackdropType(backend) is {} system)
            systemResult=DwmSetWindowAttribute(hwnd,38,ref system,4);
        // Full glass keeps the client redirection transparent instead of
        // painting a second opaque rectangle over the system material.
        var margins=new MARGINS{Left=-1,Right=-1,Top=-1,Bottom=-1};int marginResult=DwmExtendFrameIntoClientArea(hwnd,ref margins);
        bool material;
        if(backend==NativeBackdropBackend.CanonicalTintSwca)
        {
            var accent=new ACCENT{State=4,Flags=2,Color=NativeBackdropMaterial.TintAbgr(light)};
            var data=new COMPOSITION{Attribute=19,Data=(nint)(&accent),Size=sizeof(ACCENT)};
            material=SetWindowCompositionAttribute(hwnd,ref data);
        }
        else{DisableAcrylic(hwnd);material=systemResult is >=0;}
        return new(material,cornerResult,frameResult,borderResult,marginResult,systemResult);
    }
    internal static int? ReadDwmInt(nint hwnd,int attribute)=>DwmGetWindowAttribute(hwnd,attribute,out int value,4)>=0?value:null;
    internal static RECT? ReadDwmRect(nint hwnd,int attribute)=>DwmGetWindowRectAttribute(hwnd,attribute,out var value,16)>=0?value:null;
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out int value,int size);
    [DllImport("dwmapi",EntryPoint="DwmGetWindowAttribute",ExactSpelling=true)] private static extern int DwmGetWindowRectAttribute(nint hwnd,int attribute,out RECT value,int size);
    [DllImport("user32",SetLastError=true)] internal static extern bool SetLayeredWindowAttributes(nint hwnd,uint key,byte alpha,uint flags);
    [DllImport("user32")] internal static extern bool GetClientRect(nint hwnd,out RECT rect);
    [DllImport("user32",SetLastError=true)] internal static extern int MapWindowPoints(nint source,nint destination,ref POINT point,uint count);
    internal static bool AnimationsEnabled()
    {int enabled=0;return SystemParametersInfoW(0x1042,0,ref enabled,0)&&enabled!=0;}
    internal static int MouseHoverDelay()
    {
        int ms = 0;
        return SystemParametersInfoW(0x0066, 0, ref ms, 0) && ms >= 0 ? ms : 400; // SPI_GETMOUSEHOVERTIME
    }
    [DllImport("user32",ExactSpelling=true)] private static extern bool SystemParametersInfoW(uint action,uint parameter,ref int value,uint flags);
    [DllImport("gdi32",SetLastError=true)] internal static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("user32",SetLastError=true)] internal static extern int SetWindowRgn(nint hwnd,nint region,bool redraw);
    // wingdi.h RGNDATAHEADER (32bytes), RDH_RECTANGLES=1, followed by RECTs.
    [StructLayout(LayoutKind.Sequential)] internal struct REGIONHEADER {internal uint Size,Type,Count,Bytes;internal RECT Bounds;}
    [DllImport("gdi32",SetLastError=true)] private static extern nint ExtCreateRegion(nint transform,uint bytes,nint data);
    internal static unsafe nint CreateWindowRegion(IReadOnlyList<RECT> rectangles)
    {
        if(rectangles.Count==0)return CreateRectRgn(0,0,0,0);
        if(rectangles.Count>8192)throw new ArgumentOutOfRangeException(nameof(rectangles));
        int length=checked(sizeof(REGIONHEADER)+rectangles.Count*sizeof(RECT));
        Span<byte> storage=length<=4096?stackalloc byte[length]:new byte[length];
        fixed(byte* first=storage)
        {
            var bounds=rectangles[0];var values=(RECT*)(first+sizeof(REGIONHEADER));
            for(int i=0;i<rectangles.Count;i++)
            {
                var rect=rectangles[i];values[i]=rect;
                bounds.Left=Math.Min(bounds.Left,rect.Left);bounds.Top=Math.Min(bounds.Top,rect.Top);
                bounds.Right=Math.Max(bounds.Right,rect.Right);bounds.Bottom=Math.Max(bounds.Bottom,rect.Bottom);
            }
            *(REGIONHEADER*)first=new(){Size=(uint)sizeof(REGIONHEADER),Type=1,Count=(uint)rectangles.Count,Bytes=(uint)(rectangles.Count*sizeof(RECT)),Bounds=bounds};
            return ExtCreateRegion(0,(uint)length,(nint)first);
        }
    }
    [DllImport("user32",ExactSpelling=true,SetLastError=true)] internal static extern nint LoadCursorW(nint instance,nint name);
    [DllImport("user32",ExactSpelling=true)] internal static extern nint SetCursor(nint cursor);
    [DllImport("user32",ExactSpelling=true)] internal static extern nint GetCursor();
    [DllImport("user32",ExactSpelling=true)] internal static extern nint GetClassLongPtrW(nint hwnd,int index);
    [DllImport("user32",ExactSpelling=true)] internal static extern nint SendMessageW(nint hwnd,uint message,nuint wp,nint lp);
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern ushort RegisterClassW(ref WNDCLASS value);
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern nint CreateWindowExW(uint ex,string cls,string name,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32")] internal static extern nint DefWindowProcW(nint h,uint m,nuint w,nint l);
    [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd,int cmd);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    [DllImport("user32",ExactSpelling=true,SetLastError=true)] internal static extern nint BeginDeferWindowPos(int count);
    [DllImport("user32",ExactSpelling=true,SetLastError=true)] internal static extern nint DeferWindowPos(nint batch,nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool EndDeferWindowPos(nint batch);
    [DllImport("user32")] internal static extern nint SetFocus(nint hwnd);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32",EntryPoint="SetWindowLongPtrW")] internal static extern nint SetWindowLongPtrW(nint hwnd,int index,nint value);
    [DllImport("user32")] internal static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tracking);
    [StructLayout(LayoutKind.Sequential)] internal struct TRACKMOUSEEVENT {internal uint Size,Flags;internal nint Window;internal uint HoverTime;}
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32",ExactSpelling=true)] internal static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd,out RECT rect);
    [DllImport("user32")] internal static extern bool ValidateRect(nint hwnd,nint rect);
    [DllImport("user32")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32")] internal static extern short GetKeyState(int key);
    [DllImport("user32")] internal static extern nint MonitorFromPoint(POINT point,uint flags);
    [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern bool GetMonitorInfoW(nint monitor,ref MONITORINFO info);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32")] internal static extern nuint SetTimer(nint hwnd,nuint id,uint ms,nint callback);
    [DllImport("user32")] internal static extern bool KillTimer(nint hwnd,nuint id);
    [DllImport("user32")] internal static extern nint GetDC(nint hwnd);
    [DllImport("user32")] internal static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] internal static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] internal static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32")] internal static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] internal static extern nint CreateDIBSection(nint dc,ref BITMAPINFO info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("user32",SetLastError=true)] internal static extern bool UpdateLayeredWindow(nint hwnd,nint screen,ref POINT dest,ref SIZE size,nint source,ref POINT origin,uint key,ref BLEND blend,uint flags);
    // Geometry has already been committed for all sibling layers by HDWP.
    // NULL pptDst preserves its position. Supply the actual bitmap SIZE even
    // on initial allocation: the measured NULL-size path accepted calls but
    // left the complete CPU overlay absent on the target Windows build.
    // https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-updatelayeredwindow
    [DllImport("user32",EntryPoint="UpdateLayeredWindow",ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool UpdateLayeredWindowPixels(nint hwnd,nint screen,nint destination,ref SIZE size,nint source,ref POINT origin,uint key,ref BLEND blend,uint flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
    [DllImport("user32")] private static extern bool SetWindowCompositionAttribute(nint hwnd,ref COMPOSITION data);
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
    [DllImport("dwmapi")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd,ref MARGINS margins);
    [DllImport("user32",SetLastError=true)] internal static extern nint SetWindowsHookExW(int id,MouseProc proc,nint module,uint thread);
    [DllImport("user32")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] internal static extern nint CallNextHookEx(nint hook,int code,nint message,nint data);
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint min,uint max,nint module,EventProc proc,uint process,uint thread,uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern nint FindWindowW(string cls,string? title);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern nint FindWindowExW(nint parent,nint after,string cls,string? title);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32",EntryPoint="GetWindowLongPtrW")] internal static extern nint GetWindowLongPtrW(nint hwnd,int index);
    internal static nint TaskbarInsertAfter(nint window)=>TaskbarInsertAfterMonitor(MonitorFromWindow(window,2));
    internal static nint TaskbarInsertAfterAt(int x,int y)=>TaskbarInsertAfterMonitor(MonitorFromPoint(new(x,y),2));
    private static nint TaskbarInsertAfterMonitor(nint monitor)
    {
        nint shell=FindWindowW("Shell_TrayWnd",null);
        for(nint next=FindWindowExW(0,0,"Shell_SecondaryTrayWnd",null);next!=0;next=FindWindowExW(0,next,"Shell_SecondaryTrayWnd",null))if(IsWindowVisible(next)&&MonitorFromWindow(next,2)==monitor){shell=next;break;}
        if(shell!=0&&(!IsWindowVisible(shell)||MonitorFromWindow(shell,2)!=monitor||(GetWindowLongPtrW(shell,-20).ToInt64()&8)==0))shell=0;
        return shell!=0?shell:-1;
    }
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    internal static bool ObstructsPopup(RECT popup, RECT other, bool sameProcess) =>
        !sameProcess && other.Width > 0 && other.Height > 0 &&
        other.Left < popup.Right && other.Right > popup.Left &&
        other.Top < popup.Bottom && other.Bottom > popup.Top;

    internal static void PrepareWidgetPopup(RECT popup)
    {
        nint shell = TaskbarInsertAfterAt(popup.Left + popup.Width / 2, popup.Top + popup.Height / 2);
        if (shell == -1) return; // No visible topmost taskbar on this monitor.

        // A no-activate child click can leave Explorer behind a pinned window.
        // Only in that case, request the normal taskbar stacking order once,
        // before rasterization. HWND_TOP preserves its existing topmost state.
        nint above = shell;
        for (int i = 0; i < 128; i++)
        {
            above = GetWindow(above, 3); // GW_HWNDPREV
            if (above == 0) return;
            if (!IsWindowVisible(above) || !GetWindowRect(above, out var rect)) continue;
            GetWindowThreadProcessId(above, out uint pid);
            if (!ObstructsPopup(popup, rect, pid == Environment.ProcessId) || ReadDwmInt(above, 14) > 0) continue;
            const uint asyncPosition = 0x4000;
            SetWindowPos(shell, 0, 0, 0, 0, 0, asyncPosition | NativeSurfaceWindowBatch.NoMoveOrSize |
                NativeSurfaceWindowBatch.NoActivate | NativeSurfaceWindowBatch.NoOwnerZOrder);
            return;
        }
    }

    internal static void StackBelowTaskbar(IReadOnlyList<nint> bottomToTop)
    {
        if(bottomToTop.Count==0)return;
        var layers=bottomToTop.Select(hwnd=>new NativeSurfaceLayerPosition(hwnd,default)).ToArray();
        NativeSurfaceWindowBatch.Commit(NativeSurfaceWindowBatch.Plan(layers,TaskbarInsertAfter(bottomToTop[0]),NativeSurfaceWindowBatch.NoMoveOrSize));
    }
}
