using System.Net.Http;
using SkiaSharp;

namespace TaskbarLyrics;

// One media session, one verified poster. Keep only the compressed JPEG
// between openings. Never send the page URL, title or channel to a search API.
internal sealed class YouTubePreview(TrackInfo track)
{
    static readonly Lazy<HttpClient> Client = new(() => new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 2 * 1024 * 1024 });

    Task<MediaSite?>? tab;
    long nextRead;
    byte[]? cached;
    string? verifiedHash;
    internal MediaSite? Site => tab is { IsCompletedSuccessfully: true } ? tab.Result : null;
    internal bool HasId => Site?.VideoId != null;

    internal static bool Eligible(TrackInfo song, MediaWatcher.CoverImage art) =>
        art.Rectangular && art.Width is > 0 and < 1024 && art.Height is > 0 and < 1024 &&
        MediaPresentation.Browser(song.Source);

    // Capture the ID while the video is selected. If the user switches tabs
    // before opening the player, this session still has the matching ID.
    internal void Observe()
    {
        if (tab is { IsCompleted: false } || Site != null || Environment.TickCount64 < nextRead) return;
        if (track.Site is { } name)
        {
            tab = Task.FromResult<MediaSite?>(new(name, !track.Video, track.YouTubeId));
            return;
        }
        nextRead = Environment.TickCount64 + 1000;
        tab = Task.Run(() => YouTubeTab.Find(track));
    }

    internal async Task<CoverArt?> LoadAsync(MediaWatcher.CoverImage? art, int target, CancellationToken token)
    {
        // A pinned background tab can have a verified URL but no Windows thumbnail.
        if (art == null ? track.Tab == null || track.YouTubeId == null : !Eligible(track, art)) return null;
        Observe();
        if (tab == null || (await tab.WaitAsync(token))?.VideoId is not string id) return null;
        if (cached is { } hit && verifiedHash == art?.Hash)
            return await Task.Run(() => CoverArt.Decode(hit, target, art == null || art.Width > 1.7 * art.Height), token);

        foreach (var size in new[] { "maxresdefault", "hqdefault" })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var bytes = await Client.Value.GetByteArrayAsync($"https://img.youtube.com/vi/{id}/{size}.jpg", token);
                var image = await Task.Run(() => art == null ? CoverArt.Decode(bytes, target, true) : Verify(bytes, art, target), token);
                if (image == null) continue;
                if (bytes.Length <= 512 * 1024) { cached = bytes; verifiedHash = art?.Hash; }
                Diag.Write($"Video preview: YouTube {size}, matched");
                return image;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        return null;
    }

    internal static CoverArt? Verify(byte[] bytes, MediaWatcher.CoverImage original, int target)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.Info.Width is < 480 or > 4096 || codec.Info.Height is < 240 or > 4096 ||
            codec.Info.Width <= original.Width) return null;
        using var low = SKBitmap.Decode(original.Bytes);
        if (low == null) return null;
        var image = CoverArt.Decode(bytes, target, original.Width > 1.7 * original.Height);
        if (image == null || image.Matches(low)) return image;
        image.Dispose();
        return null;
    }
}
