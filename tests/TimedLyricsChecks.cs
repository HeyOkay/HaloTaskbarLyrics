using TaskbarLyrics;

internal static class TimedLyricsChecks
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    internal static void Run()
    {
        var srt = LrcParser.Parse(TimedLyrics.ToLrc("""
            1
            00:00:02,070 --> 00:00:04,500
            <i>Hello —</i>
            world &amp; me

            2
            01:02:03,405 --> 01:02:04,080
            Later
            """, ".srt")!);
        Check(srt.Count == 4 && srt[0] == new LyricLine(TimeSpan.FromMilliseconds(2070), "Hello - world & me") &&
            srt[1] == new LyricLine(TimeSpan.FromMilliseconds(4500), "") && srt[2].Time.TotalMilliseconds == 3723405,
            "SRT cue text, pause, hour and millisecond conversion");

        var vtt = LrcParser.Parse(TimedLyrics.ToLrc("""
            WEBVTT

            NOTE comment
            00:01.000 --> 00:02.000
            ignored

            intro
            00:03.250 --> 00:05.300 align:start position:45%
            <v Lead>A <00:04.010><c.red>line</c>

            00:05.450 --> 00:07.000
            Next
            """, ".VTT")!);
        Check(vtt.Count == 3 && vtt[0].Text == "A line" && vtt[1].Text == "Next" &&
            vtt[1].Time.TotalMilliseconds == 5450, "WebVTT cue IDs, tags, comments and settings");

        var ttml = LrcParser.Parse(TimedLyrics.ToLrc("""
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:itunes="http://music.apple.com/lyric-ttml-internal"
                itunes:timing="Word"><body><div>
              <p begin="00:02.045" end="00:04.2"><span begin="2.1s">Прив</span><span begin="2.5s">ет!</span><br/>Мир</p>
              <p><span begin="4500ms" end="5.20s">One</span> <span begin="5.2s" end="6.250s">two</span></p>
              <p begin="10s" dur="1.5s">Outro</p>
            </div></body></tt>
            """, ".ttml")!);
        Check(ttml.Count == 5 && ttml[0].Text == "Привет! Мир" && ttml[1].Text == "One two" &&
            ttml[1].Time.TotalMilliseconds == 4500 && ttml[2].Time.TotalMilliseconds == 6250 &&
            ttml[4].Time.TotalMilliseconds == 11500, "TTML paragraphs, timed spans and final duration");

        var folder = Directory.CreateTempSubdirectory("HaloTimedLyrics-");
        try
        {
            void Save(string file, string value) => File.WriteAllText(Path.Combine(folder.FullName, file), value);
            LyricsResult? Find(string title) => LocalLyrics.Find(folder.FullName, TrackNormalizer.Clean("Artist", title));
            Save("Artist.txt", "Not the requested song");
            Save("Song.txt", "No artist");
            Save("Song.lrc", "[ar:Art]\n[00:02]Wrong artist");
            Check(Find("Song") == null && Find("∞") == null, "Reject substring artist match and title-only TXT");
            Save("Artist – Song.txt", "Plain — text");
            Check(Find("Song")?.Plain == "Plain - text", "Explicit unsynced text");
            Save("Artist - Song.ttml", "<!DOCTYPE tt [<!ENTITY x 'test'>]><tt><p begin='1s'>&x;</p></tt>");
            Save("Song - Artist.srt", "1\n00:00:05,000 --> 00:00:07,000\nSRT");
            Save("Artist - Song.lrc", "No timestamps");
            Check(Find("Song")?.Synced?.Contains("SRT") == true, "Skip broken LRC and reject DTD");
            folder.CreateSubdirectory("custom");
            Save("custom/Artist - Song.lrc", "[00:05]Selected");
            Check(Find("Song")?.Synced == "[00:05]Selected", "Valid artist LRC wins across subdirectories");
            Save("Shared.lrc", "[00:02]Unverified");
            Save("custom/Shared.lrc", "[00:02]Different artist");
            Check(Find("Shared") == null, "Reject ambiguous title-only files");
            Save("custom/Shared.lrc", "[ar:artist]\n[00:02]Verified");
            Check(Find("Shared")?.Synced?.Contains("Verified") == true, "Prefer artist tag to ambiguous filename");
        }
        finally { folder.Delete(true); }
        Console.WriteLine("OK local LRC, SRT, WebVTT, TTML, TXT and artist matching");
    }
}
