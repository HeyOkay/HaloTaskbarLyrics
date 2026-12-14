using TaskbarLyrics;

internal static class TaskbarTimelineChecks
{
    internal static void Run()
    {
        var timeline = new TaskbarTimeline();
        double Reveal(double age) => TaskbarTimeline.DissolveAmount(age / TaskbarTimeline.CaptionEntrance);
        if (Reveal(0) != 0 || Math.Abs(Reveal(1.5) - .5) > 1e-6 || Reveal(3) != 1 ||
            Enumerable.Range(1,360).Any(i => Reveal(i/120d) <= Reveal((i-1)/120d)))
            throw new Exception("Continuous three-second caption reveal");
        Console.WriteLine("OK slow taskbar title reveal at 120 Hz");
        void Check(List<LyricLine>? lines, int ms, int expected)
        {
            int actual = timeline.IndexAt(lines, TimeSpan.FromMilliseconds(ms));
            if (actual != expected) throw new Exception($"Taskbar entry at {ms}ms: {actual} vs {expected}");
        }
        Check(null, 0, -1);
        Check([], 123000, -1);
        Check(LrcParser.Parse("[00:00]♪\n[00:04]\n[00:09]♫"), 120000, -1);
        double? Fade(double playback, double offset = 0) =>
            timeline.IntroFade(TimeSpan.FromSeconds(playback),TimeSpan.FromSeconds(playback+offset));
        if (Fade(120) != null) throw new Exception("No sung lyrics: retain title");
        var intro = LrcParser.Parse("[00:00]♪\n[00:04]♫\n[00:19]First");
        Check(intro, 9999, -1);
        if (Fade(5) != null || Fade(9.999,2) != null || Fade(10) != 4 || Fade(10,-1) != 4 ||
            Fade(18.9) is not (>0 and <.1) || Fade(1) != null)
            throw new Exception("Ten seconds then slow fade, short gap, lead and rewind");
        Check(intro, 19000, 2);
        var song = LrcParser.Parse("[00:00]\n[00:01]♪\n[00:03.5]A\n[00:06]♫\n[00:15]B\n[00:17]");
        Check(song, 3499, -1);
        Check(song, 3500, 2);
        Check(song, 7000, 3);
        Check(song, 15000, 4);
        Check(song, 17000, 5);
        Check(song, 500, -1);
        Check(LrcParser.Parse("[00:00]First line"), 0, 0);
        Check(null, 180000, -1);
        if (Fade(180) != null) throw new Exception("Untimed music keeps its caption");
        Console.WriteLine("OK taskbar caption during intro, untimed track, rests and rewind");
    }
}
