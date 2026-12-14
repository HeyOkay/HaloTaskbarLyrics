using TaskbarLyrics;

internal static class TaskbarTimelineChecks
{
    internal static void Run()
    {
        var timeline = new TaskbarTimeline();
        void Check(List<LyricLine>? lines, int ms, int expected)
        {
            int actual = timeline.IndexAt(lines, TimeSpan.FromMilliseconds(ms));
            if (actual != expected) throw new Exception($"Taskbar entry at {ms}ms: {actual} vs {expected}");
        }
        Check(null, 0, -1);
        Check([], 123000, -1);
        Check(LrcParser.Parse("[00:00]♪\n[00:04]\n[00:09]♫"), 120000, -1);
        var song = LrcParser.Parse("[00:00]\n[00:01]♪\n[00:03.5]A\n[00:06]♫\n[00:15]B\n[00:17]");
        Check(song, 3499, -1);
        Check(song, 3500, 2);
        Check(song, 7000, 3);
        Check(song, 15000, 4);
        Check(song, 17000, 5);
        Check(song, 500, -1);
        Check(LrcParser.Parse("[00:00]First line"), 0, 0);
        Check(null, 180000, -1);
        Console.WriteLine("OK taskbar caption during intro, untimed track, rests and rewind");
    }
}
