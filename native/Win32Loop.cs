using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace TaskbarLyrics;

// Media awaits, the native animation timer and the popup surfaces all
// return to the owning STA. A wake is coalesced, never one HWND per task.
internal sealed class Win32Loop : SynchronizationContext
{
    const uint WakeMessage = 0x8000 + 123;
    const uint RemoveInput = 1 | (0x0407u << 16); // PM_REMOVE | PM_QS_INPUT
    readonly uint thread = GetCurrentThreadId();
    readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
    int pending;
    volatile bool stopped;

    internal Win32Loop()
    {
        PeekMessageW(out _,0,0,0,0);
        SetSynchronizationContext(this);
    }

    public override void Post(SendOrPostCallback callback, object? state)
    {
        if (stopped) return;
        queue.Enqueue((callback,state));
        Signal();
    }

    void Signal()
    {
        if (Interlocked.Exchange(ref pending,1)==0 && !PostThreadMessageW(thread,WakeMessage,0,0))
            Interlocked.Exchange(ref pending,0);
    }

    public override SynchronizationContext CreateCopy() => this;

    internal void Run()
    {
        while (!stopped)
        {
            int result = GetMessageW(out var msg,0,0,0);
            if(result == 0) break;
            if(result < 0) throw new Win32Exception();
            if(msg.Window != 0 || msg.Id != WakeMessage)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
                continue;
            }
            // A timer may post its next frame while this one is presenting.
            // Always return to USER between callbacks. Posted wakes otherwise
            // outrank hardware input and can starve it indefinitely at 240 Hz.
            if (queue.TryDequeue(out var item))
            {
                try { item.Callback(item.State); }
                catch(Exception e) { App.Log(e.ToString()); }
            }
            Interlocked.Exchange(ref pending,0);
            if (!queue.IsEmpty) Signal();
            // Bound the input burst too, so continuous motion cannot starve
            // painting. PeekMessage also dispatches pending sent messages.
            for (int i=0; i<16 && !stopped && PeekMessageW(out msg,0,0,0,RemoveInput); i++)
            {
                if (msg.Id == 0x12) { stopped=true; break; }
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        stopped = true;
        SetSynchronizationContext(null);
    }

    internal void Exit() { stopped=true; PostQuitMessage(0); }
    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Window; public uint Id; public nuint WP; public nint LP; public uint Time; public int X,Y; public uint Private; }
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool PeekMessageW(out Message msg,nint h,uint lo,uint hi,uint remove);
    [DllImport("user32",SetLastError=true)] static extern int GetMessageW(out Message msg,nint h,uint lo,uint hi);
    [DllImport("user32")] static extern bool PostThreadMessageW(uint thread,uint msg,nuint wp,nint lp);
    [DllImport("user32")] static extern void PostQuitMessage(int result);
    [DllImport("user32")] static extern bool TranslateMessage(ref Message msg);
    [DllImport("user32")] static extern nint DispatchMessageW(ref Message msg);
}
