using System.Runtime.InteropServices;
using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    TrackInfo? track;
    int coverRequest;
    SKBitmap? cover, formerCover, thumbnail;
    bool coverForTrack;
    double coverSince, trackSince, toastUntil;
    string title = "", artist = "", toast = "";

    void UpdateTrack(bool opening)
    {
        if (track == host.Track) return;
        track = host.Track;
        trackSince = opening ? double.NegativeInfinity : now;
        ResetPending();
        ReleasePress();
        title = TrimLabel(track?.Title ?? "", titleFace, 13, 262);
        string player = track == null ? "" : PlayerName(track.Source);
        string name = track?.Artist ?? "";
        artist = TrimLabel(name.Length > 0 && player.Length > 0 ? $"{name} · {player}" : name + player,
            textFace, 12, 262);
        int request = ++coverRequest;
        coverForTrack = false;
        if (!expanded || track == null) SetCover(null);
        if (track != null) LoadCover(request, track);
    }

    void SetCover(SKBitmap? image, SKBitmap? preview = null)
    {
        thumbnail?.Dispose();
        thumbnail = preview;
        coverForTrack = image != null;
        formerCover?.Dispose();
        formerCover = cover;
        cover = image;
        inputUntil = now + .5;
        coverSince = expansion > 0 ? now : double.NegativeInfinity;
    }

    async void LoadCover(int request, TrackInfo song)
    {
        string? own = null;
        bool web = false, found = false;
        try
        {
            foreach (int delay in new[] { 0, 1500, 2500 })
            {
                if (delay != 0) await Task.Delay(delay);
                if (request != coverRequest) return;
                var art = await host.Media.GetCoverAsync(song);
                if (request != coverRequest) return;
                if (art != null)
                {
                    if (art.Hash == own) continue;
                    own = art.Hash;
                    found |= await Decode(art.Bytes);
                    if (request != coverRequest) return;
                    if (cover is { Width: < 400 })
                    {
                        var high = await CoverService.FindAsync(song);
                        if (request != coverRequest) return;
                        if (high == null) continue;
                        bool same = await Task.Run(() => MediaWatcher.LookOf(art.Bytes).Look is ulong a &&
                            MediaWatcher.LookOf(high).Look is ulong b && MediaWatcher.Distance(a, b) <= 12);
                        if (request != coverRequest) return;
                        if (same) found |= await Decode(high);
                    }
                }
                else if (own == null && !web)
                {
                    web = true;
                    var bytes = await CoverService.FindAsync(song);
                    if (request != coverRequest) return;
                    if (bytes != null) found |= await Decode(bytes);
                }
            }
        }
        catch (Exception ex) { Diag.Write("Cover: " + ex.Message); }
        if (!found && request == coverRequest) SetCover(null);

        async Task<bool> Decode(byte[] bytes)
        {
            var (image, preview) = await Task.Run<(SKBitmap?, SKBitmap?)>(() =>
            {
                using var stream = new SKMemoryStream(bytes);
                using var codec = SKCodec.Create(stream);
                if (codec == null) return default;
                var info = codec.Info;
                int largest = Math.Max(info.Width, info.Height);
                var size = codec.GetScaledDimensions(Math.Min(1, 1024f / Math.Max(1, largest)));
                if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 16_777_216)
                    return default;
                var decoded = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height));
                if (decoded == null) return default;
                // Some codecs (notably PNG) don't support scaled decoding.
                // Limit the retained bitmap and sample the small cover once.
                SKBitmap? Reduce(int width) => decoded.Width <= width ? null :
                    decoded.Resize(new SKImageInfo(width, Math.Max(1, (int)Math.Round(decoded.Height * (double)width / decoded.Width))),
                        new SKSamplingOptions(SKFilterMode.Linear));
                var large = Reduce(1024);
                var small = Reduce(96);
                if (large != null) decoded.Dispose();
                return (large ?? decoded, small);
            });
            if (request != coverRequest) { image?.Dispose(); preview?.Dispose(); return false; }
            if (image == null) return false;
            SetCover(image, preview);
            return true;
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
        float reveal = expansion == 0 ? 1 : Unit((now - coverSince) / .45);
        if (reveal < 1) Draw(formerCover, 1);
        else if (formerCover != null) { formerCover.Dispose(); formerCover = null; }
        Draw(expansion > 0 ? cover : coverForTrack ? thumbnail ?? cover : null, reveal);
        canvas.Restore();

        void Draw(SKBitmap? image, float opacity)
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
            float ratio = Math.Min(image.Width / rect.Width, image.Height / rect.Height);
            float w = rect.Width * ratio, h = rect.Height * ratio;
            var src = SKRect.Create((image.Width - w) / 2, (image.Height - h) / 2, w, h);
            canvas.DrawBitmap(image, src, rect, new SKSamplingOptions(SKFilterMode.Linear), ink);
        }
    }

    void Share()
    {
        if (track == null) return;
        bool ok = false;
        try { ok = CopyLink(ShareLink(track)); }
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
    static string PlayerName(string id)
    {
        var s = id.ToLowerInvariant();
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("yandex")) return L.Lang == "ru" ? "Яндекс Музыка" : "Yandex Music";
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
        if (s.Contains("applemusic") || s.Contains("itunes")) return $"https://music.apple.com/search?term={q}";
        if (s.Contains("deezer")) return $"https://www.deezer.com/search/{q}";
        if (s.Contains("tidal")) return $"https://tidal.com/search?q={q}";
        return $"https://www.youtube.com/results?search_query={q}";
    }

}
