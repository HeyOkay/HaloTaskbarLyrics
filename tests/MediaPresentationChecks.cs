using TaskbarLyrics;
using SkiaSharp;

internal static class MediaPresentationChecks
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    static void CheckLabelScroll()
    {
        var motion = new LabelScroll(66,12,140,230);
        Check(new LabelScroll(66,13,140,140).Offset(4) == 0 && new LabelScroll(18,11,140,58).Offset(12) == 0,
            "Short and exact-fit names stay still");
        for (int i = 0; i < 3; i++)
        {
            double start = i * motion.Cycle;
            Check(motion.Offset(start + .01) == 0 && motion.Offset(start + 1.49) == 0 &&
                motion.Offset(start + 1.65) > 0, "Reading pause on each wrap");
            Check(Math.Abs(motion.Offset(start + 4) - motion.Offset(start + 3) - 18) < .001 &&
                Math.Abs(motion.Offset(start + motion.Cycle - .01) - motion.Period) < .01,
                "Constant speed and soft stop at left edge");
        }
        foreach (float density in new[]{1f, 1.25f, 1.5f, 2f})
        {
            using var raster = new SmoothInk();
            using var paint = new SKPaint { IsAntialias = true };
            using var face = SKTypeface.FromFamilyName("Segoe UI");
            using var frame = new SKBitmap((int)(380*density),(int)(64*density));
            using var canvas = new SKCanvas(frame);
            canvas.Scale(density);
            foreach (float offset in new[]{0f,45f,90f,motion.Period})
            {
                canvas.Clear(SKColors.Transparent);
                motion.Draw(canvas,raster,new string('█',24),face,44,offset,new SKColor(122,155,183,165),paint,density);
                int left=(int)Math.Round(motion.Left*density);
                int right=(int)Math.Round((motion.Left+motion.Width)*density);
                int y=(int)(39*density);
                int MaxAlpha(int begin, int end) => Enumerable.Range(begin,end-begin).Max(x => (int)frame.GetPixel(x,y).Alpha);
                Check(MaxAlpha(0,left-1)==0 && MaxAlpha(right+1,frame.Width)==0 &&
                    MaxAlpha(left+30,left+60) >= 160, "Artist stays inside its own row");
                Check((MaxAlpha(left,left+3) > 110) == (offset == 0 || offset == motion.Period) &&
                    MaxAlpha(right-3,right) < 110, "Left side becomes readable on each pause");
            }
        }
        Console.WriteLine("OK one-way label scroll, speed, wrap and edge fade at 100–200% DPI");
    }

    static void CheckTrackLabel()
    {
        var line = new TrackLabel();
        using var face = SKTypeface.FromFamilyName("Segoe UI");
        using var paint = new SKPaint { IsAntialias = true };
        using var raster = new SmoothInk();
        using var frame = new SKBitmap(300,60);
        using var canvas = new SKCanvas(frame);
        canvas.Scale(1.25f);
        var layout = new LabelScroll(10,13,150,90);
        byte[] At(double now)
        {
            line.Advance(now);
            canvas.Clear(SKColors.Transparent);
            line.Draw(canvas,raster,face,28,SKColors.White,paint,1.25f);
            canvas.Flush();
            Check(paint.BlendMode == SKBlendMode.SrcOver && paint.Shader == null, "Label paint restored");
            return frame.Bytes;
        }
        line.Set("First title",layout,0);
        var first = At(0);
        line.Set("New song",layout,1);
        Check(first.SequenceEqual(At(1)), "Old label still visible on the first frame");
        var half = At(1.16);
        line.Set("New song",layout,1.16);
        Check(half.SequenceEqual(At(1.16)), "Duplicate update does not restart fade");
        var second = At(1.33);
        Check(!first.SequenceEqual(second) && first.Max() > 200 && second.Max() > 200 &&
            half.Select((v,i) => Math.Abs(2*v - first[i] - second[i])).Max() <= 4,
            "Midpoint blends both glyph masks without a black frame");
        line.Set("Third",layout,2);
        var middle = At(2.08);
        line.Set("Fourth",layout,2.08);
        Check(middle.SequenceEqual(At(2.08)), "Rapid change starts at current composite");
        line.Clear();
        line.Set("First title",layout,3);
        Check(first.SequenceEqual(At(3)), "Reopen starts at full opacity");
        Console.WriteLine("OK title dissolve, constant brightness, rapid skips and duplicate metadata");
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
        var song = new TrackInfo("Artist","Track","Album",TimeSpan.FromMinutes(3),"Chrome");
        var full = Art(SKColors.Coral,45);
        var original = full.Large;
        int load = covers.Begin(song);
        covers.Offer(load, full, 8);
        covers.Cancel();
        covers.Suspend(song);
        var late = Art(SKColors.White);
        covers.Offer(load, late, 8.1);
        Check(original.Handle == 0 && late.Large.Handle == 0 && covers.Current == null &&
            full.Large.Width == 64 && full.Large.Height == 36, "Only the compact frame survives close");
        int reopened = covers.Begin(song);
        covers.Finish(reopened, 10);
        Check(covers.Current == full && !covers.Moving && full.Large.GetPixel(2,2) == SKColors.Coral,
            "Immediate preview survives a failed refresh");
        covers.Offer(reopened, Art(SKColors.Green), 11);
        var newest = Art(SKColors.Blue);
        covers.Offer(reopened, newest, 11.1);
        covers.Suspend(song);
        covers.Begin(song);
        Check(covers.Current == newest && newest.Large.ByteCount == 16384 && full.Large.Handle == 0,
            "Reopen during dissolve keeps newest decoded art");
        covers.Suspend(song);
        covers.Begin(song with { Source = "Other" });
        Check(covers.Current == null && newest.Large.Handle == 0, "Never reuse another player's preview");
        covers.Offer(covers.Begin(song), Art(SKColors.Red), 12);
        var different = song with { Title = "Next track" };
        covers.Begin(different);
        covers.Suspend(different);
        covers.Begin(different);
        Check(covers.Current == null, "Closing during a track change never mislabels old art");
        covers.Clear();
        Console.WriteLine("OK compact cover cache, repeated open, late decode and track isolation");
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
        Check(!g.Accept(null,false,700) && !g.Accept(other,false,2100) && g.Accept(other,false,2300) &&
            g.Last == null && g.Accept(other,false,2350) && g.Last == null,
            "Losing a source never promotes a paused one after timeout");
        Check(g.Accept(first,false,2400) && g.Accept(other with { Playing = true },false,2410),
            "A new playing source wins immediately in automatic mode");
        Check(!g.Accept(first,true,2500) && g.Waiting, "Missing manual source gets time to return");
        g.Reset();
        Check(g.Accept(other,false,2501) && !g.Waiting, "Manual selection bypasses transition");
        var tab = new BrowserTabId(2,Guid.NewGuid());
        var pinned = other with { Track = other.Track with { Tab = tab } };
        Check(g.Accept(pinned with { Playing = true },false,2600) && !g.Accept(other,true,2610) &&
            g.Accept(pinned,false,2700), "Pinned tab survives a temporary gap");
        Console.WriteLine("OK media transitions, paused source exclusion, manual selection and recovery");
    }

    static void CheckPlayers()
    {
        foreach (float amount in new[] { 0, .125f, .5f, .9f, 1 })
        {
            var list = new PlayerListLayout(4, 1, 2, amount > 0, amount, 0);
            float autoEnd = PlayerListLayout.AutoCenter + PlayerListLayout.RowHeight / 2;
            float nextTop = list.Top(4) + PlayerListLayout.Inset;
            Check(Math.Abs(list.GroupTop - autoEnd - PlayerListLayout.Gap) < .001f &&
                Math.Abs(nextTop - list.GroupBottom - PlayerListLayout.Gap) < .001f &&
                Math.Abs(list.GroupBottom - list.GroupTop - 2 * amount * PlayerListLayout.Step -
                    list.GroupPad - PlayerListLayout.RowHeight) < .001f, "Uniform card heights and gaps while folding Chrome");
            Check(Math.Abs(list.Top(1) + PlayerListLayout.Inset - list.GroupTop - amount * PlayerListLayout.Gap) < .001f &&
                Math.Abs(nextTop + PlayerListLayout.RowHeight + 12 - list.Height) < .001f,
                "Header and final player retain their margins throughout folding");
            if (amount > 0)
                Check(list.Hit(list.GroupTop + list.GroupPad / 2) == -1 &&
                    list.Hit(list.GroupBottom - list.GroupPad / 2) == -1 &&
                    list.Hit(list.Top(1) + 24, list.GroupPad / 2) == -1, "Group padding is not interactive");
            if (amount == 1)
                Check(list.Top(1) + PlayerListLayout.RowHeight == list.Top(2) &&
                    list.Top(3) + PlayerListLayout.Inset + PlayerListLayout.RowHeight + PlayerListLayout.Gap ==
                    list.GroupBottom && list.Hit(list.Top(2) + PlayerListLayout.Inset) == 2,
                    "Move the header gap below the final tab without shrinking highlights or clipping clicks");
            Check(list.Hit(autoEnd + 1) == -1 && list.Hit(nextTop - 1) == -1 &&
                list.Hit(nextTop + 1) == list.VisibleIndex(4), "Picker gaps do not activate neighbouring players");
        }
        var edge = new PlayerListLayout(10, 5, 2, true, 1, 0);
        Check(edge.Top(5) + PlayerListLayout.Inset + PlayerListLayout.RowHeight == edge.Height - PlayerListLayout.Foot &&
            (edge with { Scroll = 5 }).Top(6) + PlayerListLayout.Inset == PlayerListLayout.Start,
            "Scrolling can clip between Chrome and the first tab without cutting either highlight");
        Console.WriteLine("OK equal picker heights and gaps, including collapsed Chrome");
        foreach (bool expanded in new[] { false, true })
        foreach (float amount in new[] { 0, .1f, .5f, .9f, 1 })
        foreach (float scroll in new[] { 0, .45f, 1 })
        {
            var picker = new PlayerListLayout(7, 2, 3, expanded, amount, scroll);
            Check(picker.Hit(66) == 0 && picker.Hit(36) == -1 && picker.Height <= 356, "Pinned automatic row and header");
            for (int i = 1; i <= 7; i++)
            {
                float y = picker.Top(i) + PlayerListLayout.Step / 2;
                if (y < PlayerListLayout.Start || y >= picker.Height - PlayerListLayout.Foot) continue;
                if (i is >= 3 and <= 5 && y >= picker.ChildrenEnd) continue;
                int hit = picker.Hit(y);
                Check(hit == picker.VisibleIndex(i) && (hit < 1 || picker.FullIndex(hit) == i),
                    "Hit follows moving Chrome children and following players");
            }
        }
        Console.WriteLine("OK animated picker hit tests during collapse, expansion and scrolling");
        var arrow = new TrayChevron();
        Check(!arrow.Advance(false, 0) && arrow.Advance(true, 1) && arrow.Angle == 0 &&
            arrow.Advance(true, 1 + .25 * .33125) && Math.Abs(arrow.Angle - 90) < .01 &&
            arrow.Advance(true, 1.25) && arrow.Angle == 180 && !arrow.Advance(true, 2), "Tray rotation and key spline");
        arrow.Advance(false, 3);
        arrow.Advance(false, 3.08);
        float halfway = arrow.Angle;
        Check(halfway is > 0 and < 180 && arrow.Advance(true, 3.09) && arrow.Angle == halfway &&
            arrow.Advance(true, 3.35) && arrow.Angle == 180, "Quick reversal starts from rendered angle");
        Console.WriteLine("OK tray chevron 250ms spline, both directions, interrupted rotation");
        Check(SourceCaption.Rows("Яндекс Музыка",null) == ("Яндекс","Музыка") &&
            SourceCaption.Rows("Apple Music",null) == ("Apple","Music") &&
            SourceCaption.Rows("Spotify",null) == ("","Spotify") &&
            SourceCaption.Rows("Chrome","VK Music") == ("VK Music","Chrome") &&
            SourceCaption.Rows("Яндекс Браузер","VK Музыка") == ("VK Музыка","Яндекс Браузер"),
            "Right column retains both website and browser, or splits a two-word app");
        SourceCaption caption = new();
        var known = caption.Resolve("Chrome","VK Music",1,1);
        Check(caption.Resolve("Chrome",null,1,2) == known &&
            caption.Resolve("Chrome",null,1,2.062) == known &&
            caption.Resolve("Chrome","VK Music",1,2.1) == known && !caption.Expired(3),
            "The VK row never drops during a 62ms gap");
        Check(caption.Resolve("Chrome",null,1,4) == known &&
            caption.Resolve("Chrome",null,1,4.35) == known && caption.Expired(4.41) &&
            caption.Resolve("Chrome",null,1,4.41) == ("","Chrome"), "Missing site expires without renewal");
        caption.Resolve("Chrome","VK Music",1,5);
        Check(caption.Resolve("Chrome",null,2,5.01) == ("","Chrome"), "Explicit choice bypasses the display hold");
        caption.Resolve("Chrome","VK Music",2,6);
        Check(caption.Resolve("Chrome","YouTube",2,6.01) == ("YouTube","Chrome") &&
            caption.Resolve("Apple Music",null,2,6.02) == ("Apple","Music"), "A known service or player updates immediately");
        Console.WriteLine("OK two-line source captions and transient missing services");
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
        var windows = vk with { Track = vk.Track with { Tab = null, Site = null } };
        var smtcVk = MediaWatcher.WithTabDetails(windows,[vk]);
        var desktop = windows.Track with { Source = "ru.yandex.desktop.music" };
        Check(YandexLike.Supports(desktop) && !YandexLike.Supports(vk.Track) &&
            !YandexLike.Supports(tab2.Track) && !YandexLike.Supports(smtcVk.Track) &&
            !YandexLike.Supports(windows.Track with { Site = "Yandex Music" }) &&
            !YandexLike.Supports(desktop with { Tab = id }) &&
            !YandexLike.Supports(desktop with { MatchedTab = id }),
            "Only the desktop Yandex Music player supports likes");
        Check(YandexLike.Matches("Song", "Artist", ["Song", "Artist"], null) &&
            YandexLike.Matches("Song", "Artist", ["Song", "Song"], ["Artist"]) &&
            YandexLike.Matches("Song", "Artist, Guest", ["Song"], ["Artist", "Guest"]) &&
            !YandexLike.Matches("Song", "Artist", ["Song"], ["Someone else"]) &&
            !YandexLike.Matches("Song", "Artist", ["Other"], ["Artist", "Song"]) &&
            !YandexLike.Matches("Song", "Artist", ["Song", "Artist"], []),
            "My Vibe title must be in the player and artists in the adjacent links");
        string duo = YandexLike.ArtistCaption(["Oliver Tree", ", ", "Robin Schulz"]);
        Check(YandexLike.Matches("Miss You", "Oliver Tree, Robin Schulz", ["Miss You"], [duo]) &&
            YandexLike.Matches("Miss You", "Oliver Tree, Robin Schulz", ["Miss You", duo], null) &&
            !YandexLike.Matches("Miss You", "Oliver Tree", ["Miss You"], [duo]),
            "Artist menu preserves all names and rejects a partial match");
        List<string> wide = ["Player", "She's My Collar", "Gorillaz", ",", "Kali Uchis"];
        Check(YandexLike.Matches("She's My Collar", "Gorillaz, Kali Uchis", wide, null) &&
            !YandexLike.Matches("She's My Collar", "Gorillaz", wide, null) &&
            !YandexLike.Matches("She's My Collar", "Kali Uchis", wide, null) &&
            !YandexLike.Matches("She's My Collar", "Gorillaz, Someone", wide, null) &&
            YandexLike.Matches("Trio", "A, B, C", ["Trio", "A", ",", "B", ",", "C"], null),
            "Wide player joins adjacent artist links without accepting partial credits");
        Check(YandexLike.Identify("I don't like it") == Rating.Dislike &&
            YandexLike.Identify("Не нравится") == Rating.Dislike &&
            YandexLike.Identify("Нравится") == Rating.Like &&
            YandexLike.Identify("Unlike") == Rating.Like &&
            YandexLike.Identify("Like playlist") == null, "Exact player rating controls");
        Check(YandexLike.ReadState(1048576, "check") == false &&
            YandexLike.ReadState(1048584, "uncheck") == true &&
            YandexLike.ReadState(1048584, "check") == null &&
            YandexLike.ReadState(1048577, "check") == null &&
            YandexLike.ReadState(1048576, "") == null, "Reject stale and unavailable rating controls");
        var ratings = new PlayerRatings(null, false);
        Check(ratings[Rating.Like] == null && ratings[Rating.Dislike] == false, "Independent rating states");
        var stale = new PlayerRatings(null, null, 123);
        var cached = new PlayerRatings(true, false, 123);
        var saved = new PlayerRatings(true, false);
        Check(saved.Merge(new(false, false, 123), pending: true) == cached &&
            cached.Merge(new(false, false, 123)) == new PlayerRatings(false, false, 123) &&
            new PlayerRatings(false, false, 123).Merge(cached) == cached &&
            cached.Merge(null) == cached && cached.Merge(new(null, false)) == saved &&
            cached.Merge(new(false, false)) == new PlayerRatings(false, false) &&
            saved.Merge(new(null, true)) == new PlayerRatings(false, true) &&
            stale.Merge(saved) == saved, "Protect pending ratings but accept external changes on reopen");
        Check(cached.NeedsRestore && !cached.Unknown && cached.Like == true &&
            cached.WithRating(Rating.Like, false) == new PlayerRatings(false, false),
            "A minimized player can show its last reading but must wake before every toggle");
        Check(stale.NeedsRestore && stale.Unknown && !ratings.NeedsRestore && !ratings.Unknown,
            "Stale minimized player offers restore without a writable rating");
        var target = new RatingTarget(desktop, 5);
        Check(target.Matches(desktop with { Album = "Updated album" }, 5) && !target.Matches(desktop, 6) &&
            !target.Matches(desktop with { SessionVersion = desktop.SessionVersion + 1 }, 5) &&
            !target.Matches(desktop with { Title = "Next track" }, 5) && !target.Matches(vk.Track, 5),
            "Rating press survives refreshed metadata but not a song or player change");
        Task.Run(async () =>
        {
            foreach (var kind in new[] { Rating.Like, Rating.Dislike })
            {
                var sequence = new Queue<PlayerRatings?>([null, stale, cached, new(false, true)]);
                int restores = 0;
                var actual = await YandexLike.ResolveClickAsync(kind, 0, () => true,
                    () => Task.FromResult(sequence.Dequeue()), window =>
                    {
                        Check(window == 123, "Restore the minimized player");
                        restores++;
                    });
                Check(actual?[kind] == (kind == Rating.Dislike) && restores == 1 && sequence.Count == 0,
                    "One click waits for fresh ratings after switching while minimized");
            }
            bool current = true;
            var cancelled = await YandexLike.ResolveClickAsync(Rating.Like, 0, () => current, () =>
            {
                current = false;
                return Task.FromResult<PlayerRatings?>(cached);
            }, _ => throw new Exception("Stale click restored an unrelated window"));
            Check(cancelled == null, "Discard an in-flight read on track change");
        }).GetAwaiter().GetResult();
        var whole = HeartBreak.At(0);
        var broken = HeartBreak.At(HeartBreak.Flight * .45);
        var endBreak = HeartBreak.At(HeartBreak.Duration);
        Check(whole.Split == 0 && whole.Opacity == 1 && whole.Outline == 0 &&
            broken.Split is > 2.4f and < 2.7f && broken.Angle is > 0 and < 5 && broken.Opacity > .8f && broken.Outline == 0 &&
            HeartBreak.At(.38).Opacity > .15f && HeartBreak.At(.44).Opacity > 0 &&
            HeartBreak.At(.46).Opacity == 0 && HeartBreak.At(.46).Outline < 1 &&
            endBreak.Angle <= 8 && Math.Abs(endBreak.Split - 4.2f) < .001f &&
            endBreak.Opacity == 0 && endBreak.Outline == 1 && endBreak.Drop > broken.Drop,
            "Unlike separates the filled glyph once and resolves to its empty outline");
        for (int step = 0; step <= 100; step++)
        {
            var frame = HeartBreak.At(HeartBreak.Duration * step / 100);
            Check(frame.Opacity * frame.Outline < .02f, "Broken heart and outline do not overlap at high opacity");
        }
        var liked = new PlayerRatings(false, true).WithRating(Rating.Like, true);
        Check(liked == new PlayerRatings(true, false) &&
            liked.WithRating(Rating.Like, false) == new PlayerRatings(false, false) &&
            liked.WithRating(Rating.Dislike, true) == new PlayerRatings(false, true) &&
            ratings.WithRating(Rating.Dislike, true) == new PlayerRatings(null, true),
            "Accepted rating updates both glyphs while preserving missing controls");
        Console.WriteLine("OK desktop-only ratings, player bar and My Vibe identity checks");
        Check(smtcVk.Track is { Site: "VK Music", Tab: null } && smtcVk.Track.Identity == id &&
            MediaWatcher.WithTabDetails(windows,[vk,tab2]).Track.Site == null &&
            MediaWatcher.WithTabDetails(windows with { Track = windows.Track with { Source = "YandexMusic" } },[vk]).Track.Site == null,
            "Automatic source uses the matching website without rerouting controls or guessing between tabs");
        var g = new SourceTransition();
        var pausedVideo = MediaWatcher.WithTabDetails(windows,[tab2]);
        Check(!pausedVideo.Playing && g.Accept(smtcVk,false,0) && !g.Accept(pausedVideo,false,1) &&
            g.Last == smtcVk && g.Accept(vk with { Playing = false }, false, 32) &&
            !g.Accept(pausedVideo,false,100) && g.Accept(pausedVideo,false,2000) && g.Last == null &&
            g.Accept(pausedVideo,false,6000) && g.Last == null && g.Accept(smtcVk,false,7000) &&
            g.Last == smtcVk, "Chrome pause belongs to the tab, even through long skips and recycled SMTC");
        g.Reset();
        Check(g.Accept(windows,false,0) && !g.Accept(windows with { Playing = false,
            Track = windows.Track with { Title = "Video" } },false,10), "Chrome without an extension");
        Console.WriteLine("OK VK skip with paused YouTube, same Chrome session, stale playing flag and no extension");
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
        CheckLabelScroll();
        CheckTrackLabel();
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
        foreach (var invalid in new[] { "", ".", "..", @"C:\Music\Player.exe", "https://example.com", "Chrome\0Other" })
            Check(SourceIcon.ReadBitmap(invalid) == null, "Player icons accept only local application IDs");
        using (var logo = new SKBitmap(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            logo.Erase(SKColors.Transparent);
            using (var canvas = new SKCanvas(logo))
            using (var paint = new SKPaint { Color = SKColors.Red })
                canvas.DrawRect(0, 0, 128, 256, paint);
            using var reduced = SourceIcon.ScalePlayerIcon(logo, 23)!;
            Check(reduced.GetPixel(10, 11) == SKColors.Red && reduced.GetPixel(11, 11) == new SKColor(255, 0, 0, 128) &&
                reduced.GetPixel(12, 11).Alpha == 0, "Fractional icon edge stays red at half coverage");
            logo.Erase(SKColors.Transparent);
            using (var canvas = new SKCanvas(logo))
            using (var paint = new SKPaint { Color = SKColors.Blue })
                for (int i = 0; i < 256; i += 2) canvas.DrawRect(i, 0, 1, 256, paint);
            foreach (int side in new[] { 18, 23, 27, 32, 36 })
            {
                using var small = SourceIcon.ScalePlayerIcon(logo, side)!;
                Check(small.Pixels.All(p => p.Blue == 255 && p.Alpha is >= 109 and <= 146),
                    "Subpixel stripes average without aliasing or dark fringes");
            }
        }
        Console.WriteLine("OK player icon area reduction, fractional coverage and alpha at 100-200% DPI");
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
