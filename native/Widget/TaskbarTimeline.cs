namespace TaskbarLyrics;

// -1 is the track caption. Only leading rests belong to the intro.
// Later rests keep their real index so the previous lyric can fade out.
internal sealed class TaskbarTimeline
{
    List<LyricLine>? source;
    int firstSung;
    internal const double CaptionEntrance = 3;

    internal static double DissolveAmount(double progress) =>
        .5 - .5 * Math.Cos(Math.PI * Math.Clamp(progress, 0, 1));

    internal static bool IsRest(string text) => text.All(c =>
        char.IsWhiteSpace(c) || c is '♪' or '♫' or '♬' or '♩' || char.IsSurrogate(c));

    // The title timeout follows playback. Only the space left before the
    // vocals depends on the user's lyric offset and display lead.
    internal double? IntroFade(TimeSpan playback, TimeSpan lyricPosition)
    {
        if (playback.TotalSeconds < 10 || source == null || firstSung < 0) return null;
        double remaining = (source[firstSung].Time - lyricPosition).TotalSeconds;
        return remaining > 0 ? Dissolve(remaining, remaining) : 0;
    }

    internal static double Dissolve(double pause, double remaining) =>
        Math.Min(Math.Clamp(pause * .6, .8, 4), remaining * .9);

    internal int IndexAt(List<LyricLine>? lines, TimeSpan position)
    {
        if (source != lines)
        {
            source = lines;
            firstSung = lines?.FindIndex(static line => !IsRest(line.Text)) ?? -1;
        }
        if (lines == null || firstSung < 0 || position < lines[firstSung].Time) return -1;
        return LrcParser.IndexAt(lines, position);
    }
}
