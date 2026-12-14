namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    readonly record struct LikeTarget(TrackInfo Song, int Selection, BrowserLike? Browser, bool Liked);
    LikeTarget? likeTarget, pressedLike, visibleLike;
    double likeLastSeen;
    TrackInfo? likeSong;
    int likeSelection, likeGeneration;
    bool likeBusy, readingLike;
    bool? desktopLiked;
    double readLikeAt;
    float likeFill;

    void ResetLike()
    {
        ++likeGeneration;
        likeTarget = pressedLike = visibleLike = null;
        likeSong = null;
        likeBusy = readingLike = false;
        desktopLiked = null;
        readLikeAt = likeFill = 0;
    }

    void UpdateLike(float dt)
    {
        if (!ReferenceEquals(likeSong, track) || likeSelection != host.Media.SelectionVersion)
        {
            ResetLike();
            likeSong = track;
            likeSelection = host.Media.SelectionVersion;
        }
        if (track == null) return;
        var browser = host.Snapshot?.Like;
        if (browser == null && track.Source.Equals("ru.yandex.desktop.music", StringComparison.OrdinalIgnoreCase)
            && now >= readLikeAt && !readingLike && !likeBusy && !host.Media.WaitingForSource)
            ReadDesktopLike(track, likeGeneration);

        LikeTarget? next = (browser?.Liked ?? desktopLiked) is bool liked
            ? new(track, likeSelection, browser, liked) : null;
        if (next != likeTarget)
        {
            likeTarget = next;
            inputUntil = now + .3;
            if (pressed == Target.Like) ReleasePress();
        }
        // The player can replace its button between click and confirmation.
        // Retain only the image. Hit testing still requires a live target.
        if (next is { } live)
        {
            if (visibleLike == null || visibleLike?.Browser?.Key != live.Browser?.Key)
                likeFill = live.Liked ? 1 : 0;
            visibleLike = live;
            likeLastSeen = now;
        }
        else if (visibleLike is { } last &&
            ((!likeBusy && now - likeLastSeen > 2.5) ||
             (last.Browser is { } prior && host.Snapshot?.Track.Identity is { } id && prior.Tab != id)))
        {
            visibleLike = null;
            if (hover == Target.Like) hover = Target.None;
        }
        likeFill = Unit(likeFill + (visibleLike?.Liked == true ? 1 : -1) * dt / .22);
    }

    async void ReadDesktopLike(TrackInfo song, int generation)
    {
        readingLike = true;
        bool? value = null;
        try { value = await YandexLike.ReadAsync(song.Title, song.Artist); }
        catch (Exception ex) { Diag.Write("Player like read: " + ex.GetType().Name); }
        if (disposed || generation != likeGeneration) return;
        readingLike = false;
        readLikeAt = now + (value == null ? visibleLike != null ? .35 : 3 : 1.5);
        if (!likeBusy) desktopLiked = value;
    }

    async void ToggleLike()
    {
        // Check the mouse-down identity again at release, even between frames.
        if (pressedLike is not { } target || target != likeTarget || likeBusy ||
            target.Selection != host.Media.SelectionVersion || !ReferenceEquals(target.Song, host.Track) ||
            target.Browser != host.Snapshot?.Like || host.Media.WaitingForSource) return;
        pressedLike = null;
        likeBusy = true;
        int generation = ++likeGeneration;
        readingLike = false;
        bool ok = false;
        try
        {
            ok = target.Browser is { } tab
                ? await host.Media.ToggleBrowserLikeAsync(tab)
                : await YandexLike.SetAsync(target.Song.Title, target.Song.Artist, !target.Liked);
        }
        catch (Exception ex) { Diag.Write("Player like: " + ex.GetType().Name); }
        if (disposed || generation != likeGeneration) return;
        likeBusy = false;
        if (target.Browser == null)
        {
            if (ok) desktopLiked = !target.Liked;
            readLikeAt = now + .35;
        }
        if (!ok && target == likeTarget && ReferenceEquals(target.Song, host.Track))
        {
            toast = L.S("likeFailed");
            toastUntil = now + 2.05;
        }
        inputUntil = now + .35;
        host.RefreshMediaSoon();
    }
}
