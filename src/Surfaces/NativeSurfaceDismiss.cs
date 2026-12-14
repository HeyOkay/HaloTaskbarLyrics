using System.Runtime.InteropServices;

namespace HaloBattery.Host.Surfaces;

/// <summary>Event-driven outside-click/foreground observation. Never captures,
/// injects or suppresses input; every mouse callback continues the hook chain.</summary>
internal sealed partial class NativeSurfaceDismiss : IDisposable
{
    private readonly Action<Action> post;private readonly Func<nint,bool> ownWindow;private readonly Func<int,int,bool> contains;private readonly Action dismiss;
    private readonly NativeSurfaceInterop.MouseProc mouse;private readonly NativeSurfaceInterop.EventProc foreground;
    private nint mouseHook,eventHook;private readonly nint initialForeground;private bool hadFocus;
    private volatile bool disposed;
    private readonly uint observer;
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool PostThreadMessageW(uint thread, uint msg, nuint wp, nint lp);
    [DllImport("user32")] static extern unsafe int GetMessageW(void* message, nint hwnd, uint first, uint last);
    [DllImport("user32")] static extern unsafe bool PeekMessageW(void* message, nint hwnd, uint first, uint last, uint flags);
    private readonly Func<int,int,bool>? contextAnchor;
    internal NativeSurfaceDismiss(Action<Action> post,Func<nint,bool> ownWindow,Func<int,int,bool> contains,Action dismiss,
        Func<int,int,bool>? contextAnchor = null, bool independentMouse = false)
    {
        this.contextAnchor=contextAnchor;
        this.post=post;this.ownWindow=ownWindow;this.contains=contains;this.dismiss=dismiss;initialForeground=NativeSurfaceInterop.GetForegroundWindow();
        mouse=OnMouse;foreground=OnForeground;
        // A low-level hook receives *every* mouse move synchronously. A busy
        // menu dispatcher must never stall cursor delivery to the desktop.
        if(independentMouse)
        {
            var ready = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                unsafe
                {
                    // Set up the queue before exposing its thread ID to Dispose.
                    byte* msg = stackalloc byte[48];
                    PeekMessageW(msg,0,0,0,0);
                    mouseHook=NativeSurfaceInterop.SetWindowsHookExW(14,mouse,NativeSurfaceInterop.GetModuleHandleW(null),0);
                    ready.SetResult(mouseHook==0 ? 0u : GetCurrentThreadId());
                    if(mouseHook==0)return;
                    try { while(GetMessageW(msg,0,0,0)>0) { } }
                    finally { NativeSurfaceInterop.UnhookWindowsHookEx(mouseHook); GC.KeepAlive(mouse); }
                }
            }) { IsBackground = true, Name = "Menu outside click" };
            thread.Start();
            observer=ready.Task.GetAwaiter().GetResult();
        }
        else mouseHook=NativeSurfaceInterop.SetWindowsHookExW(14,mouse,NativeSurfaceInterop.GetModuleHandleW(null),0);
        eventHook=NativeSurfaceInterop.SetWinEventHook(3,3,0,foreground,0,0,0);
        if(mouseHook==0||eventHook==0){Dispose();throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
    }
    internal static bool ShouldDismiss(nint message, int x, int y, Func<int,int,bool> contains,
        Func<int,int,bool>? contextAnchor) =>
        !contains(x, y) && !(message == 0x204 && contextAnchor?.Invoke(x, y) == true);

    private nint OnMouse(int code,nint message,nint data)
    {
        if(code>=0&&!disposed&&(uint)message is 0x201 or 0x204 or 0x207 or 0x20b)
        {
            var point=Marshal.PtrToStructure<NativeSurfaceInterop.POINT>(data);
            // Right-clicking another glyph replaces the live menu on release.
            // Retiring it on down would activate an unrelated window in between.
            post(() =>
            {
                if (!disposed && ShouldDismiss(message, point.X, point.Y, contains, contextAnchor)) dismiss();
            });
        }
        return NativeSurfaceInterop.CallNextHookEx(mouseHook,code,message,data);
    }
    private void OnForeground(nint hook,uint evt,nint hwnd,int obj,int child,uint thread,uint time)
    {
        if(disposed||hwnd==0)return;
        post(()=>{if(disposed)return;if(ownWindow(hwnd)){hadFocus=true;return;}if(hadFocus||hwnd!=initialForeground)dismiss();});
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(observer!=0)PostThreadMessageW(observer,0x12,0,0);
        else if(mouseHook!=0)NativeSurfaceInterop.UnhookWindowsHookEx(mouseHook);
        if(eventHook!=0)NativeSurfaceInterop.UnhookWinEvent(eventHook);
        GC.KeepAlive(mouse);GC.KeepAlive(foreground);
    }
}
