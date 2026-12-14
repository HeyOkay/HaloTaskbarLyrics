using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace TaskbarLyrics;

// Optional fallback for songs only. MusicBrainz identifies a release group;
// all artwork requests start at Cover Art Archive and carry only that UUID.
internal static class ArchiveArtwork
{
    static readonly Lazy<HttpClient> Client = new(() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }));
    static readonly SemaphoreSlim Gate = new(1, 1);
    static long nextQuery;

    internal static bool Eligible(TrackInfo t) =>
        !t.Video && t.Duration.TotalSeconds is >= 1 and <= 3600 && Field(t.Artist) && Field(t.Title);

    static bool Field(string s) => s.Length is > 0 and <= 180 && !s.Any(char.IsControl) &&
        !s.Contains("://") && !s.Contains('\\') && !s.StartsWith('/') && s.Any(char.IsLetterOrDigit);

    internal static async Task<(bool Completed, byte[]? Image)> FindAsync(
        TrackInfo track, TrackNormalizer.Normalized song, string agent)
    {
        if (!Eligible(track) || !Field(song.Artist) || !Field(song.Title) || !Gate.Wait(0)) return default;
        try
        {
            // Respect the one request/second limit even during rapid track changes.
            if (Environment.TickCount64 < nextQuery) return default;
            nextQuery = Environment.TickCount64 + 1100;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = timeout.Token;
            long ms = (long)track.Duration.TotalMilliseconds;
            static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
            var query = $"recording:{Quote(song.BareTitle)} AND artist:{Quote(song.MainArtist)} " +
                $"AND status:official AND NOT video:true AND dur:[{Math.Max(1, ms - 5000)} TO {ms + 5000}]";
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://musicbrainz.org/ws/2/recording/?fmt=json&limit=20&query=" + Uri.EscapeDataString(query));
            request.Headers.UserAgent.ParseAdd(agent);
            using var response = await Client.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
            {
                nextQuery = Environment.TickCount64 + 60_000;
                return default;
            }
            if (!response.IsSuccessStatusCode) return default;
            await response.Content.LoadIntoBufferAsync(1024 * 1024, ct).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            if (Pick(json.RootElement, song, track.Album, ms) is not Guid id) return (true, null);
            var url = new Uri($"https://coverartarchive.org/release-group/{id:D}/front-500");
            for (int i = 0; i < 5 && Trusted(url); i++)
            {
                using var imageRequest = new HttpRequestMessage(HttpMethod.Get, url);
                imageRequest.Headers.UserAgent.ParseAdd(agent);
                using var image = await Client.Value.SendAsync(imageRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (image.StatusCode == HttpStatusCode.NotFound) return (true, null);
                if ((int)image.StatusCode is 301 or 302 or 303 or 307 or 308 && image.Headers.Location is { } location)
                {
                    url = new Uri(url, location);
                    continue;
                }
                if (!image.IsSuccessStatusCode || image.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png"))
                    return default;
                await image.Content.LoadIntoBufferAsync(2 * 1024 * 1024, ct).ConfigureAwait(false);
                var bytes = await image.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes is [0xff, 0xd8, 0xff, ..] or [137, 80, 78, 71, 13, 10, 26, 10, ..])
                    return (true, bytes);
                return default;
            }
            return default;
        }
        finally { Gate.Release(); }
    }

    internal static bool Trusted(Uri url) => url.IsAbsoluteUri && url.Scheme == "https" && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && (url.IdnHost is "coverartarchive.org" or "archive.org" ||
            url.IdnHost.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase));

    internal static Guid? Pick(JsonElement root, TrackNormalizer.Normalized song, string album, long durationMs)
    {
        static string Text(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        static string Norm(string text) => TrackNormalizer.Squash(text);
        if (!root.TryGetProperty("recordings", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        string title = Norm(song.BareTitle), artist = Norm(song.MainArtist), release = Norm(album);
        if (title.Length == 0 || artist.Length == 0 || durationMs <= 0) return null;
        Guid? best = null;
        long bestScore = long.MinValue;
        foreach (var row in rows.EnumerateArray())
        {
            if (Norm(Text(row, "title")) != title ||
                row.TryGetProperty("video", out var video) && video.ValueKind == JsonValueKind.True ||
                !row.TryGetProperty("length", out var length) || length.ValueKind != JsonValueKind.Number ||
                !length.TryGetInt32(out int ms) || ms <= 0 || Math.Abs(durationMs - ms) > 5000 ||
                !row.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array ||
                credits.GetArrayLength() == 0 || Norm(Text(credits[0], "name")) != artist ||
                !row.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in releases.EnumerateArray())
            {
                if (Text(item, "status") != "Official" || !item.TryGetProperty("release-group", out var group) ||
                    !Guid.TryParseExact(Text(group, "id"), "D", out var id) || id == Guid.Empty) continue;
                bool exact = release.Length > 0 && Norm(Text(group, "title")) == release;
                if (!exact && group.TryGetProperty("secondary-types", out var secondary) &&
                    secondary.ValueKind == JsonValueKind.Array && secondary.GetArrayLength() > 0) continue;
                long score = (exact ? 20000 : 0) + (Text(group, "primary-type") == "Album" ? 3000 : 0)
                    - Math.Abs(durationMs - ms);
                if (score > bestScore) { bestScore = score; best = id; }
            }
        }
        return best;
    }
}
