using TaskbarLyrics;

internal static class LyricScrollChecks
{
    internal static void Run()
    {
        if (default(LyricScroll).Enabled || new LyricScroll(356, 138, 0).Enabled)
            throw new Exception("Scrollbar without scrollable lyrics");
        foreach (float extent in new[] { 46f, 230.5f, 4800, 18000 })
        {
            var scroll = new LyricScroll(356, extent + 138, extent);
            foreach (float position in new[] { 0, -.35f * extent, -extent })
            foreach (float grip in new[] { .1f, .5f, .9f })
            {
                float pointer = scroll.Top(position) + scroll.ThumbHeight * grip;
                float grab = scroll.Grab(pointer, position);
                if (Math.Abs(scroll.Drag(pointer, grab) - position) > .005 ||
                    scroll.Drag(-20, grab) != 0 || scroll.Drag(400, grab) != -extent)
                    throw new Exception($"Thumb jump or unclamped drag at {extent}/{grip}");
            }
            if (scroll.Wheel(0, -30, 46) != -11.5f ||
                scroll.Wheel(0, -240, 46) != -Math.Min(92, extent) ||
                scroll.Wheel(0, 120, 46) != 0 || scroll.Wheel(-extent, -120, 46) != -extent)
                throw new Exception("High resolution wheel or boundary mismatch");
        }
        Console.WriteLine("OK lyric scrollbar grip, bounds, fractional and multi-notch wheel input");
    }
}
