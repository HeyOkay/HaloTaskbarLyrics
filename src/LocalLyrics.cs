using System.Text.RegularExpressions;
using System.Xml;

namespace TaskbarLyrics;

/// <summary>Search the configured lyrics directory, most specific names first.</summary>
public static class LocalLyrics
{
    public const string SourceName = "local";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Lyrics");

    static readonly EnumerationOptions Opts = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    static readonly Regex ArTag = new(@"^[ \t]*\[ar:([^\r\n\]]*)\]", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    static readonly string[] Formats = [".lrc", ".ttml", ".vtt", ".srt", ".txt"];

    static string Key(string value)
    {
        var key = TrackNormalizer.Squash(value);
        // Keep symbol-only titles distinct. Never match an artist-only file.
        return key.Length == 0 ? value.Replace("\uFE0F", "").Trim() : key;
    }

    public static LyricsResult? Find(string folder, TrackNormalizer.Normalized n)
    {
        if (!Directory.Exists(folder) || string.IsNullOrWhiteSpace(n.Title)) return null;
        var artist = Key(n.Artist);
        var main = Key(n.MainArtist);
        var titles = new[] { n.Title, n.BareTitle, n.BaseTitle }.Concat(n.Aliases)
            .Select(Key).Where(t => t.Length != 0).Distinct().ToArray();
        if (titles.Length == 0) return null;
        var names = new Dictionary<string, int>();
        for (int i = 0; i < titles.Length; i++)
        {
            foreach (var performer in new[] { artist, main })
            {
                if (performer.Length == 0) continue;
                int score = i * 2 + (performer == artist ? 0 : 1);
                names.TryAdd(performer + titles[i], score);
                names.TryAdd(titles[i] + performer, score);
            }
        }

        var candidates = new List<(string File, int Rank, int Format)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", Opts))
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                int format = Array.IndexOf(Formats, ext);
                if (format < 0) continue;
                string stem = DisplayText.Hyphens(Path.GetFileNameWithoutExtension(path));
                if (ext == ".txt")
                {
                    if (artist.Length != 0 && Pair(stem, artist, titles[0]))
                        candidates.Add((path, int.MaxValue, format));
                    continue;
                }
                string id = Key(stem);
                int rank = names.GetValueOrDefault(id, -1);
                if (rank < 0 && id == artist && artist.Length != 0 && Pair(stem, artist, titles[0]))
                    rank = 0;
                if (rank >= 0 && (!stem.Contains(" - ", StringComparison.Ordinal) ||
                     Pair(stem, rank % 2 == 0 ? artist : main, titles[rank / 2])))
                {
                    candidates.Add((path, rank, format));
                    continue;
                }
                int index = Array.IndexOf(titles, id);
                if (index >= 0) candidates.Add((path, titles.Length * 2 + index, format));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diag.Write("Lyrics directory: " + ex.Message); }

        // A bare filename may occur under several artist folders. Give a
        // matching artist tag or directory priority over unverified matches.
        LyricsResult? fallback = null;
        (int Rank, int Format)? fallbackKey = null;
        foreach (var candidate in candidates.OrderBy(c => c.Rank).ThenBy(c => c.Format)
            .ThenBy(c => c.File, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (new FileInfo(candidate.File).Length is 0 or > 4 * 1024 * 1024) continue;
                string raw = File.ReadAllText(candidate.File);
                if (string.IsNullOrWhiteSpace(raw) || raw.Contains('\0')) continue;
                string ext = Formats[candidate.Format];
                if (ext == ".txt")
                    return fallback ?? new(null, DisplayText.Hyphens(raw.Trim()), false, SourceName);
                bool verified = candidate.Rank < titles.Length * 2;
                if (ext == ".lrc" && artist.Length != 0 && ArTag.Match(raw) is { Success: true } tag)
                {
                    string tagged = Key(tag.Groups[1].Value);
                    if (tagged.Length != 0 && tagged != artist && tagged != main) continue;
                    verified |= tagged.Length != 0;
                }
                string? synced = ext == ".lrc" ? raw : TimedLyrics.ToLrc(raw, ext);
                if (synced == null || !LrcParser.Parse(synced).Any(l => !string.IsNullOrWhiteSpace(l.Text))) continue;
                var match = new LyricsResult(synced, null, false, SourceName);
                if (!verified && artist.Length != 0)
                {
                    var directory = Key(Path.GetFileName(Path.GetDirectoryName(candidate.File)) ?? "");
                    verified = directory == artist || directory == main;
                }
                if (verified) return match;
                var key = (candidate.Rank, candidate.Format);
                if (fallbackKey == null)
                {
                    fallbackKey = key;
                    fallback = match;
                }
                else if (fallbackKey == key && fallback != match) fallback = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or FormatException or OverflowException)
            {
                Diag.Write("Local lyrics: " + ex.Message);
            }
        }
        return fallback;
    }

    static bool Pair(string stem, string artist, string title)
    {
        for (int i = 0; i < stem.Length; i++)
        {
            if (stem[i] != '-') continue;
            var left = Key(stem[..i]);
            var right = Key(stem[(i + 1)..]);
            if (left == artist && right == title || left == title && right == artist) return true;
        }
        return false;
    }
}
