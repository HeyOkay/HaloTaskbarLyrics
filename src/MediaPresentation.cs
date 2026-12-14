namespace TaskbarLyrics;

internal static class DisplayText
{
    // Keep metadata and LRC files intact. Each replacement occupies one UTF-16
    // unit so measured spans, lyric timings and highlight offsets stay aligned.
    static readonly System.Buffers.SearchValues<char> Dashes =
        System.Buffers.SearchValues.Create("‐‑‒–—―−⸺⸻︱︲﹘﹣－");

    internal static string Hyphens(string text) => text.AsSpan().IndexOfAny(Dashes) < 0
        ? text : string.Create(text.Length, text, static (dst, src) =>
        {
            for (int i = 0; i < src.Length; i++)
                dst[i] = Dashes.Contains(src[i]) ? '-' : src[i];
        });
}

internal static class MediaPresentation
{
    static readonly string[] Browsers = ["chrome", "msedge", "firefox", "opera", "vivaldi", "brave", "yandexbrowser", "yandex.browser"];
    static readonly string[] MusicTags = ["official music video", "official audio", "lyric video", "official visualizer", "видеоклип"];

    internal static bool Browser(string source) =>
        Browsers.Any(id => source.Contains(id, StringComparison.OrdinalIgnoreCase));

    // A browser may publish every tab as Music. Wait for its picture when
    // there's no album, but let actual lyrics or a music channel override it.
    internal static bool ShowCaption(TrackInfo track, bool lyricsFound, bool? rectangular)
    {
        if (lyricsFound || track.Artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase) ||
            track.Artist.EndsWith("VEVO", StringComparison.OrdinalIgnoreCase) ||
            MusicTags.Any(tag => track.Title.Contains(tag, StringComparison.OrdinalIgnoreCase))) return true;
        if (track.Video) return false;
        if (!Browser(track.Source)) return true;
        if (rectangular == true) return false;
        return !string.IsNullOrWhiteSpace(track.Album) ||
            rectangular == false && !string.IsNullOrWhiteSpace(track.Artist);
    }
}
