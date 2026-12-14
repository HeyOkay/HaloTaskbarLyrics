namespace TaskbarLyrics;

// -1 is the track caption. Only leading rests belong to the intro.
// Later rests keep their real index so the previous lyric can fade out.
internal sealed class TaskbarTimeline
{
    List<LyricLine>? source;
    int firstSung;

    internal static bool IsRest(string text) => text.All(c =>
        char.IsWhiteSpace(c) || c is '♪' or '♫' or '♬' or '♩' || char.IsSurrogate(c));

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
