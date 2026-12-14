using TaskbarLyrics;
using SkiaSharp;

internal static class MediaPresentationChecks
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    static void CheckDissolve()
    {
        static CoverArt Art(SKColor color, int height = 80)
        {
            using var raw = new SKBitmap(80, height);
            raw.Erase(color);
            using var data = raw.Encode(SKEncodedImageFormat.Png, 100);
            return CoverArt.Decode(data.ToArray(), 445)!;
        }
        var covers = new CoverDissolve();
        var red = Art(SKColors.Red);
        var blue = Art(SKColors.Blue);
        covers.Offer(covers.Begin(), red, 1);
        int next = covers.Begin();
        Check(covers.Current == red && !covers.Moving, "Keep the last cover while loading");
        covers.Offer(next, blue, 5);
        Check(covers.Previous == red && covers.Current == blue && covers.Progress(5) == 0,
            "Dissolve starts only on decode");
        using var paint = new SKPaint { IsAntialias = true };
        using var wide = Art(SKColors.Blue, 36);
        foreach (var size in new[] {55,445})
        {
            using var bitmap = new SKBitmap(size,size);
            using var canvas = new SKCanvas(bitmap);
            var area = SKRect.Create(size,size);
            foreach (var target in new[]{blue,wide})
            {
                canvas.Clear(SKColors.Transparent);
                CoverDissolve.Blend(canvas,area,size==55,paint,red,target,covers.Progress(5.16));
                var middle = bitmap.GetPixel(size/2,size/2);
                Check(middle.Alpha >= 254 && Math.Abs(middle.Red-128) <= 2 && Math.Abs(middle.Blue-128) <= 2 &&
                    middle.Green == 0, "Opaque midpoint with no placeholder");
                if (target == wide)
                    Check(bitmap.GetPixel(3,3).Alpha is > 178 and < 192, "Wide art margins dissolve independently");
            }
        }
        var queued = Art(SKColors.Green);
        covers.Offer(next,queued,5.17);
        int last = covers.Begin();
        var stale = Art(SKColors.White);
        covers.Offer(next,stale,5.18);
        var final = Art(SKColors.Yellow);
        covers.Offer(last,final,5.2);
        covers.Finish(next,5.21);
        Check(queued.Large.Handle == 0 && stale.Large.Handle == 0 &&
            covers.Progress(5.33) == 0 && covers.Previous == blue && covers.Current == final,
            "Superseded and out-of-order results discarded, transition continuous");
        covers.Progress(6);
        covers.Finish(last,6);
        Check(!covers.Moving && covers.Current == final, "Late miss cannot hide a valid result");
        int missing = covers.Begin();
        covers.Finish(missing,7);
        Check(covers.Previous == final && covers.Current == null && covers.Progress(7.5) == 1 &&
            !covers.Moving && final.Large.Handle == 0, "Missing art dissolves to fallback after lookup");
        covers.Clear();
        Console.WriteLine("OK cover dissolve, delayed, rapid and missing art at 55/445px");
    }

    static void CheckTrackChange()
    {
        var g = new SourceTransition();
        MediaSnapshot Song(string source, string title, bool playing) =>
            new(new TrackInfo("", title, "", TimeSpan.FromMinutes(3), source), TimeSpan.Zero, playing, 1, true);
        var first = Song("YandexMusic", "A", true);
        var next = Song("YandexMusic", "B", true);
        var other = Song("Chrome", "Video", false);
        Check(g.Accept(first,false,0) && !g.Accept(other,false,500) && g.Waiting && g.Last == first &&
            g.Accept(next,false,591) && !g.Waiting && g.Last == next, "91 ms Yandex gap never promotes paused Chrome");
        Check(g.Accept(next with { Playing = false },false,600), "Real pause is immediate");
        Check(!g.Accept(null,false,700) && !g.Accept(other,false,2100) && g.Accept(other,false,2300),
            "Empty metadata and fallback share a bounded timeout");
        Check(g.Accept(first,false,2400) && g.Accept(other with { Playing = true },false,2410),
            "A new playing source wins immediately in automatic mode");
        Check(!g.Accept(first,true,2500) && g.Waiting, "Missing manual source gets time to return");
        g.Reset();
        Check(g.Accept(other,false,2501) && !g.Waiting, "Manual selection bypasses transition");
        var tab = new BrowserTabId(2,Guid.NewGuid());
        var pinned = other with { Track = other.Track with { Tab = tab } };
        Check(g.Accept(pinned with { Playing = true },false,2600) && !g.Accept(other,true,2610) &&
            g.Accept(pinned,false,2700), "Pinned tab survives a temporary gap");
        Console.WriteLine("OK media transitions, paused fallback, manual selection and recovery");
    }

    static void CheckPlayers()
    {
        var a = new MediaWatcher.Player(null!, "Chrome", "Same song", false, false, "Artist");
        var b = a with { Selected = true, Playing = true };
        var other = a with { Source = "Spotify.exe" };
        var c = a with { Source = "Google.Chrome.Beta" };
        MediaWatcher.Player[] players = [other, a, other, b, c];
        var open = PlayerRow.Build(players, true);
        Check(open.Length == 6 && open[1] is { Group: true, Count: 3, Selected: false } &&
            open[2].Nested && ReferenceEquals(open[2].Player, a) &&
            open[3].Selected && ReferenceEquals(open[3].Player, b) &&
            open[4].Nested && open[5].Player == other, "Chrome keeps distinct sessions and group order");
        var closed = PlayerRow.Build(players, false);
        Check(closed.Length == 3 && closed[1] is { Count: 3, Selected: true } &&
            closed[2].Player == other, "Collapsed selection");
        Check(PlayerRow.Build([a], true) is [{ Count: 1 }, { Nested: true }] &&
            PlayerRow.Build([other], true) is [{ Group: false, Nested: false }] &&
            PlayerRow.Build([], false).Length == 0, "One Chrome session, standalone and empty lists");
        var id = new BrowserTabId(1, Guid.NewGuid());
        var second = id with { Profile = 2 };
        using var state = System.Text.Json.JsonDocument.Parse("""
            {"site":"vk.com","youtube":"AbCdEFG1234","title":"Same song","artist":"Artist",
             "playing":true,"duration":211,"position":221,"canPlay":true,"canSeek":true}
            """);
        var vk = ChromeTabs.Parse(state.RootElement,id)!;
        Check(vk.Track.Site == "VK Music" && vk.Track.YouTubeId == null && vk.Position == vk.Track.Duration &&
            vk.Controls.CanPlayPause && vk.Controls.CanSeek && !vk.Controls.CanNext, "VK metadata and capabilities");
        var tab2 = vk with { Track = vk.Track with { Tab = second, Site = "YouTube" }, Playing = false };
        var merged = MediaWatcher.MergePlayers([other,a],[vk,tab2],second);
        Check(merged.Length == 3 && merged[0] == other && merged[1].Tab == id && merged[2].Selected &&
            !merged[1].SameTarget(merged[2]), "No SMTC duplicate, same song in multiple tabs remains selectable");
        Check(MediaWatcher.MergePlayers([b],[vk],null).Length == 2 &&
            MediaWatcher.MergePlayers([a],[],null).Single() == a, "Keep pinned Windows controls and extension-free fallback");
        Console.WriteLine("OK Chrome tabs, VK controls, multiple profiles, Windows fallback");
    }

    internal static void Run()
    {
        CheckTrackChange();
        CheckDissolve();
        CheckPlayers();
        CheckYouTube();
        foreach (var (url, name) in new[] {
            ("https://music.yandex.ru/album/1", "Yandex Music"), ("vk.com/audio", "VK Music"),
            ("https://open.spotify.com/track/1", "Spotify"), ("https://soundcloud.com/artist/song", "SoundCloud"),
            ("https://music.youtube.com/watch?v=Abc-01_XyZ9", "YouTube Music"),
            ("https://band.bandcamp.com/track/name", "Bandcamp") })
            Check(MediaSite.Parse(url)?.Name == name, "Web source " + name);
        Check(MediaSite.Parse("https://open.spotify.com.example.com/") == null &&
            MediaSite.Parse("https://soundcloud.com@unrelated.org/") == null &&
            MediaSite.Parse("https://example.net/?redirect=youtube.com") == null, "Unknown site fallback");
        var plain = PlainLyrics.Rows(" one—two\r\n\n three ");
        Check(plain is { Count: 2 } && plain[0].Text == "one-two" && plain[1].Text == "three" &&
            PlainLyrics.Rows(" \n ") == null, "Plain lyrics in the reading view");
        var song = new TrackInfo("A–B", "C—D", "Album", TimeSpan.FromMinutes(3), "Chrome");
        Check(song.DisplayName == "A-B - C-D" && song.Title == "C—D" && song.Key.Contains('–'), "Raw metadata");
        var line = LrcParser.Parse("[00:05.5]Hej‑ho – <00:05.8>hey—hey−")[0];
        Check(line.Text == "Hej-ho - hey-hey-" && line.Time.TotalSeconds == 5.5, "LRC hyphens");
        var menu = MenuWindow.QuickActions(true, () => {}, () => {}, _ => {}, () => {}, song.Title, song.Artist);
        Check(menu[0].Header == "C-D" && menu[0].Detail == "A-B", "Menu hyphens");
        Check(MediaPresentation.ShowCaption(song, false, null), "Music without lyrics");
        var browser = song with { Album = "" };
        Check(!MediaPresentation.ShowCaption(browser, false, null), "No video title before thumbnail");
        Check(!MediaPresentation.ShowCaption(browser, false, true), "Browser video");
        Check(MediaPresentation.ShowCaption(browser, false, false), "Square browser album");
        var video = browser with { Video = true, Source = "VLC" };
        Check(!MediaPresentation.ShowCaption(video, false, false), "Explicit video");
        Check(MediaPresentation.ShowCaption(video, true, true), "Music video with lyrics");
        Check(MediaPresentation.ShowCaption(video with { Artist = "Artist - Topic" }, false, true), "Music channel");
        using var icon = new SKBitmap(256, 256);
        icon.Erase(SKColors.Black);
        Check(SourceIcon.Matches("Chrome", icon, 0x48E27B6DCCBCCC58UL), "Transient Chrome icon");
        Check(!SourceIcon.Matches("other", icon, 0x48E27B6DCCBCCC58UL), "Do not blacklist unrelated albums");
        foreach (var (w,h) in new[] { (160,90), (90,160), (150,150), (1920,1080) })
        {
            using var raw = new SKBitmap(w,h);
            raw.Erase(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            using (var canvas = new SKCanvas(raw)) canvas.DrawRect(w/2, 0, w/2, h, paint);
            using var encoded = raw.Encode(SKEncodedImageFormat.Png, 100);
            var bytes = encoded.ToArray();
            var art = MediaWatcher.Inspect(bytes, "Chrome");
            Check(art?.Rectangular == (w != h), "Thumbnail dimensions");
            using var cover = CoverArt.Decode(bytes, 445)!;
            Check(Math.Max(cover.Large.Width, cover.Large.Height) == 445, "Expanded resolution");
            foreach (int side in new[] { 55, 445 })
            {
                var area = SKRect.Create(side, side);
                var rect = CoverArt.Fit(area, w, h);
                Check(Math.Abs(rect.MidX - area.MidX) < .001 && Math.Abs(rect.MidY - area.MidY) < .001 &&
                    Math.Abs(rect.Width / rect.Height - (float)w/h) < .001 &&
                    Math.Abs(Math.Max(rect.Width,rect.Height) - side) < .001, "Proportional fit");
                using var result = new SKBitmap(side,side);
                using var output = new SKCanvas(result);
                output.Clear(SKColors.Transparent);
                paint.Color = SKColors.White;
                cover.Draw(output, area, side == 55, paint);
                Check(result.GetPixel((int)rect.Left + 2, side/2).Red > 240 &&
                    result.GetPixel((int)rect.Right - 3, side/2).Blue > 240, "Visible frame edges");
                if (w != h) Check(result.GetPixel(1,1).Alpha < 150, "Wash outside the frame");
            }
        }
        Console.WriteLine("OK display hyphens, video classification, source icon and artwork at 55/445px");
    }

    static void CheckYouTube()
    {
        const string id = "Abc-01_XyZ9";
        foreach (var url in new[] { "https://www.youtube.com/watch?list=q&v=" + id + "&t=150",
            "youtube.com/shorts/" + id, "https://m.youtube.com/live/" + id, "youtu.be/" + id + "?t=12" })
            Check(YouTubeTab.VideoId(url) == id, "YouTube ID only");
        foreach (var url in new[] { "https://youtube.com.example.org/watch?v=" + id,
            "https://youtube.com@other.org/watch?v=" + id, "https://youtube.com/watch?v=../" + id,
            "https://youtube.com/search?v=" + id, "https://youtube.com/watch?v=" + id + "x",
            "https://other.org/?next=https://youtube.com/watch?v=" + id, "not a URL" })
            Check(YouTubeTab.VideoId(url) == null, "Reject foreign URL and invalid ID");
        Check(YouTubeTab.MatchesTitle("(2) A — B - YouTube - Google Chrome", "A - B"), "Video title");
        Check(!YouTubeTab.MatchesTitle("A - B - Edge", "A - B") &&
            !YouTubeTab.MatchesTitle("C - YouTube - Google Chrome", "A - B"), "Different tab");

        static byte[] Frame(int width, int height, int inset, SKColor fill)
        {
            using var bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { Color = fill };
            canvas.DrawRect(0, inset, width, height - 2 * inset, paint);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 94);
            return encoded.ToArray();
        }
        var source = MediaWatcher.Inspect(Frame(150, 83, 0, SKColors.Blue), "Chrome")!;
        using var max = YouTubePreview.Verify(Frame(1280,720,0,SKColors.Blue), source, 445);
        using var hq = YouTubePreview.Verify(Frame(480,360,45,SKColors.Blue), source, 445);
        Check(max?.Large.Height == 250 && hq?.Large.Height == 250, "Wide HD and padded HQ preserve the entire frame");
        using var different = YouTubePreview.Verify(Frame(1280,720,0,SKColors.Red), source, 445);
        using var placeholder = YouTubePreview.Verify(Frame(120,90,0,SKColors.Blue), source, 445);
        using var real43 = CoverArt.Decode(Frame(480,360,0,SKColors.Blue), 480, true);
        Check(different == null && placeholder == null && real43?.Large.Height == 360, "Reject unrelated art without cropping real 4:3 video");
        Console.WriteLine("OK local YouTube address filtering, video match, maxres and hq fallback");
    }
}
