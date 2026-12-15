using System.Runtime.InteropServices;
using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    TrackInfo? track;
    readonly CoverDissolve covers = new();
    int coverRequest => covers.Request;
    CancellationTokenSource? videoLoad;
    void CancelVideo()
    {
        videoLoad?.Cancel();
        videoLoad?.Dispose();
        videoLoad = null;
    }
    double toastUntil;
    string sourceBottom = "", sourceTop = "", toast = "";

    void UpdateTrack(bool opening)
    {
        if (track == host.Track)
        {
            if (opening || site != host.VideoPreview?.Site || sourceCaption.Expired(now)) UpdateSource();
            return;
        }
        track = host.Track;
        ResetPending();
        if (pressedRating is not { } target || !target.Matches(track, host.Media.SelectionVersion))
            ReleasePress();
        host.VideoPreview?.Observe();
        UpdateSource();
        int request = covers.Begin(track);
        CancelVideo();
        if (track != null) LoadCover(request, track);
        else covers.Finish(request, now);
    }

    async void LoadCover(int request, TrackInfo song)
    {
        string? own = null;
        bool triedFallback = false;
        Task? fallback = null, preview = null;
        try
        {
            foreach (int delay in new[] { 0, 400, 1100, 2500 })
            {
                if (delay != 0) await Task.Delay(delay);
                if (request != coverRequest) return;
                var art = await host.ReadCoverAsync(song);
                if (request != coverRequest) return;
                if (art != null)
                {
                    bool changed = art.Hash != own;
                    if (changed)
                    {
                        CancelVideo();
                        own = art.Hash;
                        await Decode(art.Bytes, own);
                        if (request != coverRequest) return;
                    }
                    // The address bar can become available after SMTC, even
                    // when the small image hasn't changed between polls.
                    if (art.Rectangular && videoLoad == null && host.VideoPreview is { } video)
                    {
                        videoLoad = new();
                        preview = FindVideo(video, art, videoLoad.Token);
                    }
                    else if (changed && !song.Video && !art.Rectangular && art.Width < DisplaySize())
                        fallback = FindLarger(art);
                }
                else if (song.YouTubeId != null && own == null && videoLoad == null && host.VideoPreview is { } direct)
                {
                    videoLoad = new();
                    preview = FindVideo(direct, null, videoLoad.Token);
                }
                else if (delay != 0 && own == null && !triedFallback && host.ShowCaption)
                {
                    triedFallback = true;
                    fallback = FindLarger(null);
                }
            }
        }
        catch (Exception ex) { Diag.Write("Cover: " + ex.Message); }
        finally
        {
            // The final SMTC miss is not a failure while a web cover is still decoding.
            if (request == coverRequest)
            {
                if (preview != null) await preview;
                if (fallback != null) await fallback;
                covers.Finish(request, now);
            }
        }

        int DisplaySize() => (int)Math.Ceiling(Box * fit * (monitor.Dpi == 0 ? 1 : monitor.Dpi / 96f));

        async Task FindVideo(YouTubePreview video, MediaWatcher.CoverImage? art, CancellationToken token)
        {
            try
            {
                var image = await video.LoadAsync(art, DisplaySize(), token);
                if (image == null)
                {
                    if (!token.IsCancellationRequested && !video.HasId) CancelVideo();
                    return;
                }
                if (token.IsCancellationRequested || request != coverRequest || art?.Hash != own)
                    image.Dispose();
                else covers.Offer(request, image, now);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Diag.Write("Video preview: " + ex.GetType().Name); }
        }

        // A slow cover search must not delay retrying SMTC, or displace a
        // real thumbnail that arrived while the request was in flight.
        async Task FindLarger(MediaWatcher.CoverImage? original)
        {
            try
            {
                var high = await CoverService.FindAsync(song, allowArchive: host.Prefs.ExtraCovers && host.AllowExtraLookup);
                if (high == null || request != coverRequest || own != original?.Hash) return;
                var candidate = await Task.Run(() => MediaWatcher.Inspect(high, song.Source));
                if (candidate == null || request != coverRequest || own != original?.Hash) return;
                if (original != null && (candidate.Width <= original.Width ||
                    original.Look is not ulong a || candidate.Look is not ulong b ||
                    MediaWatcher.Distance(a, b) > 12)) return;
                await Decode(high, original?.Hash);
            }
            catch (Exception ex) { Diag.Write("Cover lookup: " + ex.Message); }
        }

        async Task Decode(byte[] bytes, string? expected)
        {
            int target = DisplaySize();
            var image = await Task.Run(() => CoverArt.Decode(bytes, target));
            if (request != coverRequest || expected != own) { image?.Dispose(); return; }
            if (image != null) covers.Offer(request, image, now);
        }
    }

    SKRect CoverBounds => SKRect.Create(Pad, Pad - (boxHeight + Pad) * expansion,
        44 + (Box - 44) * expansion, 44 + (boxHeight - 44) * expansion);

    void DrawCover(SKCanvas canvas)
    {
        var rect = CoverBounds;
        float radius = 6 + 4 * expansion;
        using var clip = new SKRoundRect(rect, radius, radius);
        canvas.Save();
        canvas.ClipRoundRect(clip, SKClipOperation.Intersect, true);
        float reveal = covers.Progress(now);
        if (covers.Previous is { } from && covers.Current is { } to)
            CoverDissolve.Blend(canvas, rect, expansion == 0, ink, from, to, reveal);
        else
        {
            if (covers.Previous != null) Draw(covers.Previous, 1);
            Draw(covers.Current, reveal);
        }
        canvas.Restore();

        void Draw(CoverArt? image, float opacity)
        {
            ink.Color = Alpha(SKColors.White, opacity);
            if (image == null)
            {
                using var shader = SKShader.CreateLinearGradient(new(rect.Left, rect.Top), new(rect.Right, rect.Bottom),
                    [accent, new(185, 139, 255), new(255, 158, 199)], [0, .55f, 1], SKShaderTileMode.Clamp);
                ink.Shader = shader;
                canvas.DrawRect(rect, ink);
                ink.Shader = null;
                canvas.Save();
                canvas.Translate(rect.MidX, rect.MidY);
                canvas.Scale(rect.Width / 44);
                Label(canvas, "\uE8D6", icons, 18, 0, 0, Alpha(SKColors.White, .85f * opacity), true);
                canvas.Restore();
                return;
            }
            image.Draw(canvas, rect, expansion == 0, ink);
        }
    }

    void Share()
    {
        if (track == null) return;
        bool ok = false;
        try { ok = CopyLink(site?.VideoId is { } id ? $"https://www.youtube.com/watch?v={id}" :
            ShareLink(site == null ? track : track with { Source = site.Name })); }
        catch (Exception ex) { Diag.Write("Share: " + ex.Message); }
        toast = L.S(ok ? "linkCopied" : "copyFailed");
        toastUntil = now + 2.05;
    }

    // CF_UNICODETEXT requires a moveable HGLOBAL. USER assumes ownership
    // only after SetClipboardData succeeds.
    bool CopyLink(string link)
    {
        nint block = GlobalAlloc(2, (nuint)((link.Length + 1) * sizeof(char)));
        if (block == 0) return false;
        try
        {
            nint data = GlobalLock(block);
            if (data == 0) return false;
            try { Marshal.Copy((link + '\0').ToCharArray(), 0, data, link.Length + 1); }
            finally { GlobalUnlock(block); }
            if (!OpenClipboard(Handle)) return false;
            try
            {
                if (!EmptyClipboard() || SetClipboardData(13, block) == 0) return false;
                block = 0;
                return true;
            }
            finally { CloseClipboard(); }
        }
        finally { if (block != 0) GlobalFree(block); }
    }

    [DllImport("kernel32")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32")] static extern nint GlobalLock(nint handle);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32")] static extern nint GlobalFree(nint handle);
    [DllImport("user32")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern nint SetClipboardData(uint format, nint handle);
    [DllImport("user32")] static extern bool CloseClipboard();
    MediaSite? site;
    SourceCaption sourceCaption;
    void UpdateSource()
    {
        site = host.VideoPreview?.Site;
        var name = track == null ? "" : PlayerName(track.Source).Trim();
        if (name.Length == 0)
        {
            sourceCaption = default;
            (sourceTop, sourceBottom) = ("", L.S("choosePlayer"));
        }
        else (sourceTop, sourceBottom) = sourceCaption.Resolve(name, site == null ? null : SiteName(site),
            host.Media.SelectionVersion, now);
        LayoutSource();
        lastPaint = double.NegativeInfinity;
    }

    static string SiteName(MediaSite s) => (L.Lang, s.Name) switch
    {
        ("ru", "Yandex Music") => "Яндекс Музыка",
        ("ru", "VK Music") => "VK Музыка",
        ("ru", "VK Video") => "VK Видео",
        _ => s.Name
    };

    internal static string PlayerName(string id)
    {
        var s = id.ToLowerInvariant();
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("yandexbrowser") || s.Contains("yandex.browser")) return L.Lang == "ru" ? "Яндекс Браузер" : "Yandex Browser";
        if (s.Contains("yandex")) return L.Lang == "ru" ? "Яндекс Музыка" : "Yandex Music";
        if (s.Contains("vkmusic")) return L.Lang == "ru" ? "VK Музыка" : "VK Music";
        if (s.Contains("amazonmusic")) return "Amazon Music";
        if (s.Contains("musicbee")) return "MusicBee";
        if (s.Contains("potplayer")) return "PotPlayer";
        if (s.Contains("mpc-hc")) return "MPC-HC";
        if (s.Contains("mpc-be")) return "MPC-BE";
        if (s.Contains("mpv")) return "mpv";
        if (s.Contains("qobuz")) return "Qobuz";
        if (s.Contains("soundcloud")) return "SoundCloud";
        if (s.Contains("plexamp")) return "Plexamp";
        if (s.Contains("telegram")) return "Telegram";
        if (s.Contains("discord")) return "Discord";
        if (s.Contains("wmpnscfg") || s.Contains("wmplayer")) return "Windows Media Player";
        if (s.Contains("zunemusic") || s.Contains("mediaplayer")) return "Media Player";
        if (s.Contains("applemusic")) return "Apple Music";
        if (s.Contains("msedge")) return "Edge";
        if (s.Contains("chrome")) return "Chrome";
        if (s.Contains("firefox")) return "Firefox";
        if (s.Contains("opera")) return "Opera";
        if (s.Contains("vivaldi")) return "Vivaldi";
        if (s.Contains("brave")) return "Brave";
        if (s.Contains("foobar")) return "foobar2000";
        if (s.Contains("aimp")) return "AIMP";
        if (s.Contains("vlc")) return "VLC";
        if (s.Contains("itunes")) return "iTunes";
        if (s.Contains("tidal")) return "TIDAL";
        if (s.Contains("deezer")) return "Deezer";
        if (s.Contains("youtube")) return "YouTube Music";
        // Иначе — имя без «.exe» и служебных хвостов
        var name = id;
        int bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        int us = name.IndexOf('_');
        if (us > 0) name = name[..us];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name;
    }

    static string ShareLink(TrackInfo t)
    {
        var n = TrackNormalizer.Clean(t.Artist, t.Title);
        var text = string.IsNullOrWhiteSpace(n.Artist) ? n.Title : $"{n.Artist} {n.Title}";
        var q = Uri.EscapeDataString(text.Trim());
        var s = t.Source.ToLowerInvariant();
        if (s.Contains("spotify")) return $"https://open.spotify.com/search/{q}";
        if (s.Contains("yandex")) return $"https://music.yandex.ru/search?text={q}";
        if (s.Contains("applemusic") || s.Contains("apple music") || s.Contains("itunes")) return $"https://music.apple.com/search?term={q}";
        if (s.Contains("soundcloud")) return $"https://soundcloud.com/search/sounds?q={q}";
        if (s.Contains("youtube music")) return $"https://music.youtube.com/search?q={q}";
        if (s.Contains("deezer")) return $"https://www.deezer.com/search/{q}";
        if (s.Contains("tidal")) return $"https://tidal.com/search?q={q}";
        return $"https://www.youtube.com/results?search_query={q}";
    }

}
