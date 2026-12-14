using System.Net.Http;
using System.Text.Json;

namespace TaskbarLyrics;

internal static class PlainLyrics
{
    static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 128 * 1024 });

    internal static async Task<string?> FindAsync(TrackInfo track, CancellationToken token)
    {
        var n = TrackNormalizer.Clean(track.Artist, track.Title);
        static bool Valid(string s) => s.Length is > 0 and <= 200 && s.Any(char.IsLetterOrDigit) &&
            !s.Contains("://") && !s.Contains('\\') && !s.Any(char.IsControl);
        if (track.Video || !Valid(n.MainArtist) || !Valid(n.BaseTitle)) return null;
        var url = $"https://api.lyrics.ovh/v1/{Uri.EscapeDataString(n.MainArtist)}/{Uri.EscapeDataString(n.BaseTitle)}";
        try
        {
            using var json = JsonDocument.Parse(await Client.Value.GetByteArrayAsync(url, token));
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("lyrics", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
            ex is OperationCanceledException && !token.IsCancellationRequested) { return null; }
    }

    // Kept separate from timed lines. These rows have no seek or fill targets.
    internal static List<LyricLine>? Rows(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var rows = new List<LyricLine>();
        using var reader = new StringReader(text);
        int remaining = 24000;
        while (rows.Count < 600 && remaining > 0 && reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 512) line = line[..(char.IsHighSurrogate(line[511]) ? 511 : 512)] + "…";
            rows.Add(new(TimeSpan.Zero, DisplayText.Hyphens(line)));
            remaining -= line.Length;
        }
        return rows.Count == 0 ? null : rows;
    }
}
