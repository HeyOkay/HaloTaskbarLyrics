using System.Runtime.InteropServices;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace HaloBattery.Host.Surfaces;

/// <summary>Read the XAML task list boundary from Explorer. Its legacy
/// MSTaskListWClass proxy can end several buttons before the last pinned app.
/// All provider calls and releases stay on one MTA worker, off the tray pump.</summary>
internal sealed unsafe partial class WidgetTaskButtons : IDisposable
{
    // Native x64 UIAutomationClient.h ABI. No managed UI framework or RCWs.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal nint Text;
    }

    private static nint Method(nint obj, int slot) => (*(nint**)obj)[slot];
    private static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(obj, 2))(obj);
    }

    // Keep UIA references on a single MTA thread. During a taskbar transition
    // CurrentBoundingRectangle is cheap, enumerating Explorer's whole tree isn't.
    readonly System.Collections.Concurrent.BlockingCollection<Action> work = new(1);
    readonly nint[] peers = new nint[3];
    readonly long[] rescanAt = new long[3];
    WidgetTaskbar? location;
    bool initialized;

    internal WidgetTaskButtons()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "Lyrics taskbar measurement" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    void Run()
    {
        initialized = CoInitializeEx(0, 0) >= 0;
        try { foreach (var read in work.GetConsumingEnumerable()) read(); }
        finally
        {
            foreach (var peer in peers) Release(peer);
            if (initialized) CoUninitialize();
            work.Dispose();
        }
    }

    public void Dispose() => work.CompleteAdding();

    internal Task<T> Measure<T>(Func<T> read)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Add(() =>
        {
            try { completion.SetResult(read()); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return completion.Task;
    }

    static RECT? BoundsOf(nint button, WidgetTaskbar bar)
    {
        RECT rect;
        var bounds = (delegate* unmanaged[Stdcall]<nint, RECT*, int>)Method(button, 43);
        if (bounds(button, &rect) >= 0 && rect.Width >= 8 && rect.Height >= 8 &&
            rect.Left >= 0 && rect.Left < bar.Right && rect.Top < bar.Top + bar.Height && rect.Bottom > bar.Top)
            return rect;
        return null;
    }

    internal RECT? Read(WidgetTaskbar bar, bool start, bool last = false)
    {
        if (!initialized) return null;
        if (location != bar)
        {
            Array.Clear(rescanAt);
            location = bar;
        }
        int index = start ? 0 : last ? 2 : 1;
        long now = Environment.TickCount64;
        if (now < rescanAt[index])
        {
            if (peers[index] == 0) return null;
            if (BoundsOf(peers[index], bar) is { } cached) return cached;
        }
        Release(peers[index]);
        peers[index] = 0;
        rescanAt[index] = now + 200;
        nint client = 0, root = 0, condition = 0, matches = 0, button = 0, text = 0;
        try
        {
            Guid cls = new("ff48dba4-60ef-4201-aa87-54103eef594e");
            Guid iid = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
            if (CoCreateInstance(&cls, 0, 1, &iid, &client) < 0 || client == 0) return null;
            var fromHandle = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(client, 6);
            if (fromHandle(client, bar.Shell, &root) < 0 || root == 0) return null;

            text = Marshal.StringToBSTR(start ? "StartButton" : "Taskbar.TaskListButtonAutomationPeer");
            var byProperty = (delegate* unmanaged[Stdcall]<nint, int, Variant, nint*, int>)Method(client, 23);
            if (byProperty(client, start ? 30011 : 30012, new Variant { Type = 8, Text = text }, &condition) < 0 || condition == 0)
                return null;
            var findAll = (delegate* unmanaged[Stdcall]<nint, int, nint, nint*, int>)Method(root, 6);
            if (findAll(root, 4, condition, &matches) < 0 || matches == 0) return null;
            int count;
            var length = (delegate* unmanaged[Stdcall]<nint, int*, int>)Method(matches, 3);
            if (length(matches, &count) < 0 || count is < 1 or > 1024) return null;
            var get = (delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Method(matches, 4);
            // Explorer returns the strip in visual order. Skip overflowed peers
            // that have no on-screen rectangle.
            for (int i = last ? count - 1 : 0; i >= 0 && i < count; i += last ? -1 : 1)
            {
                if (get(matches, i, &button) < 0 || button == 0) return null;
                if (BoundsOf(button, bar) is { } rect)
                {
                    peers[index] = button;
                    button = 0; // transfer this reference to the worker cache
                    rescanAt[index] = now + (start ? 5000 : 1500);
                    return rect;
                }
                Release(button);
                button = 0;
            }
            return null;
        }
        finally
        {
            Release(button);
            Release(matches);
            Release(condition);
            Release(root);
            Release(client);
            if (text != 0) Marshal.FreeBSTR(text);
        }
    }

    [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] private static extern void CoUninitialize();
    [DllImport("ole32")] private static extern int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint* result);
}
