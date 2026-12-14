using System.Runtime.InteropServices;
using TaskbarLyrics;

internal static class LoopChecks
{
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern bool PostThreadMessageW(uint thread, uint msg, nuint wp, nint lp);

    internal static void Run()
    {
        // A self-rearming frame emulates presentation overrunning the next
        // refresh. A message ahead of that next frame must get its turn.
        int frames = 0;
        var thread = new Thread(() =>
        {
            var loop = new Win32Loop();
            void Frame(object? state)
            {
                if (++frames == 100 && !PostThreadMessageW(GetCurrentThreadId(), 0x12, 0, 0))
                    throw new Exception("Could not enqueue stop marker");
                if (frames < 140) loop.Post(Frame, null);
                else loop.Exit();
            }
            loop.Post(Frame, null);
            loop.Run();
        }) { IsBackground = true };
        thread.Start();
        if (!thread.Join(3000) || frames != 100)
            throw new Exception($"Frame loop did not yield to window messages at frame 100: {frames}");
        Console.WriteLine("OK self-rearming animation yields to Win32 messages between frames");
    }
}
