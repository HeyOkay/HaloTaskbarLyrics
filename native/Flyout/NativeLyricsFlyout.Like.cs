namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    readonly record struct RatingTarget(TrackInfo Song, int Selection, PlayerRatings Values);
    RatingTarget? ratingTarget, pressedRating;
    TrackInfo? ratingSong;
    int ratingSelection, ratingGeneration;
    bool ratingBusy, readingRatings;
    PlayerRatings? desktopRatings;
    double readRatingsAt;
    int emptyReads;
    RatingVisual like, dislike;
    double breakAt = double.NegativeInfinity;
    bool NeedsRestore => desktopRatings is { NeedsRestore: true };
    bool PendingRatingInfo => desktopRatings is not { Unknown: false };

    // Keep both outlines visible while the player replaces its controls.
    // Selection belongs to one song and never supplies an action target.
    struct RatingVisual
    {
        internal bool? Selected;
        internal float Fill;

        internal void Update(bool? value, float dt)
        {
            Selected = value ?? Selected ?? false;
            Fill = Unit(Fill + (Selected == true ? 1 : -1) * dt / .22);
        }
    }

    static bool IsRating(Target button) => button is Target.Like or Target.Dislike;

    void ResetRatings()
    {
        ++ratingGeneration;
        ratingTarget = pressedRating = null;
        ratingSong = null;
        if (IsRating(hover)) hover = Target.None;
        if (IsRating(pressed)) ReleasePress();
        ratingBusy = readingRatings = false;
        desktopRatings = null;
        readRatingsAt = 0;
        emptyReads = 0;
        like = dislike = default;
        breakAt = double.NegativeInfinity;
    }

    void UpdateRatings(float dt)
    {
        if (track == null || !YandexLike.Supports(track))
        {
            if (ratingSong != null) ResetRatings();
            return;
        }
        if (!ReferenceEquals(ratingSong, track) || ratingSelection != host.Media.SelectionVersion)
        {
            ResetRatings();
            ratingSong = track;
            ratingSelection = host.Media.SelectionVersion;
        }
        if (now >= readRatingsAt && !readingRatings && !ratingBusy && !host.Media.WaitingForSource)
            ReadRatings(track, ratingGeneration);

        RatingTarget? next = desktopRatings is { } pair ? new(track, ratingSelection, pair) : null;
        if (next != ratingTarget)
        {
            ratingTarget = next;
            inputUntil = now + .3;
            if (IsRating(pressed)) ReleasePress();
        }
        // A minimized window means "unknown", not "unselected". Keep the
        // latest state until this track changes or a fresh reading replaces it.
        like.Update(desktopRatings?.Like, dt);
        dislike.Update(desktopRatings?.Dislike, dt);
        if (IsRating(hover) && !ratingBusy && !Enabled(hover)) hover = Target.None;
    }

    async void ReadRatings(TrackInfo song, int generation)
    {
        readingRatings = true;
        PlayerRatings? value = null;
        try { value = await YandexLike.ReadAsync(song.Title, song.Artist); }
        catch (Exception ex) { Diag.Write("Player ratings: " + ex.GetType().Name); }
        if (disposed || generation != ratingGeneration) return;
        readingRatings = false;
        bool missing = (desktopRatings?.Like != null && value?.Like == null) ||
            (desktopRatings?.Dislike != null && value?.Dislike == null);
        // The Windows session can change before Electron publishes its
        // matching controls. Retry early, back off for unavailable players.
        emptyReads = value == null ? Math.Min(emptyReads + 1, 5) : 0;
        double delay = emptyReads switch { 1 => .15, 2 => .3, 3 => .55, 4 => 1, _ => 3 };
        readRatingsAt = now + (value == null ? delay : missing && !value.Value.NeedsRestore ? .35 : 1.5);
        if (!ratingBusy) desktopRatings = value;
    }

    async void ToggleRating(Rating kind)
    {
        if (pressedRating is not { } target || target != ratingTarget || ratingBusy ||
            target.Selection != host.Media.SelectionVersion ||
            !ReferenceEquals(target.Song, host.Track) || host.Media.WaitingForSource) return;
        pressedRating = null;
        ratingBusy = true;
        int generation = ++ratingGeneration;
        readingRatings = false;
        PlayerRatings? result = null;
        bool? selected = target.Values[kind];
        nint restored = 0;
        bool applied = false;
        void Apply(PlayerRatings values)
        {
            if (!applied && kind == Rating.Like)
            {
                breakAt = selected == true && values.Like == false &&
                    HaloBattery.Host.Surfaces.NativeSurfaceInterop.AnimationsEnabled()
                    ? now : double.NegativeInfinity;
            }
            applied = true;
            desktopRatings = values;
            inputUntil = now + .35;
        }
        bool Current() => !disposed && generation == ratingGeneration && IsOpen &&
            target.Selection == host.Media.SelectionVersion && ReferenceEquals(target.Song, host.Track) &&
            !host.Media.WaitingForSource;
        try
        {
            bool attempted = false;
            if (target.Values.NeedsRestore)
            {
                if (YandexLike.Restore(target.Values.RestoreWindow)) restored = target.Values.RestoreWindow;
                selected = null;
                // Electron can keep the previous song in the accessibility
                // tree while minimized. Retry only reads, never the action.
                for (int attempt = 0; attempt < 6 && Current(); attempt++)
                {
                    await Task.Delay(attempt == 0 ? 85 : 130);
                    if (!Current()) break;
                    var fresh = await YandexLike.ReadAsync(target.Song.Title, target.Song.Artist);
                    if (fresh is not { NeedsRestore: false } awake) continue;
                    selected = awake[kind];
                    if (Current() && selected.HasValue) desktopRatings = awake;
                    if (selected.HasValue) break;
                }
            }
            if (selected.HasValue && Current())
            {
                attempted = true;
                result = await YandexLike.SetAsync(target.Song.Title, target.Song.Artist, kind, !selected.Value);
            }
            if (attempted && selected is bool prior && Current())
            {
                if (result is { } accepted) Apply(accepted);
                host.RefreshMediaSoon();
                // A stale check state isn't a rejection. Verify even if
                // Invoke lost its return value when the button was replaced.
                for (int i = 0; i < 5; i++)
                {
                    await Task.Delay(100 + i * 40);
                    if (!Current()) break;
                    var after = await YandexLike.ReadAsync(target.Song.Title, target.Song.Artist);
                    if (after?[kind] == !prior) { result = after; break; }
                }
            }
        }
        catch (Exception ex) { Diag.Write("Player rating: " + ex.GetType().Name); }
        finally
        {
            if (restored != 0) YandexLike.MinimizeAgain(restored);
        }
        if (disposed || generation != ratingGeneration) return;
        ratingBusy = false;
        if (!Current()) { readRatingsAt = 0; return; }
        if (result is { } confirmed) Apply(confirmed);
        readRatingsAt = now + (result == null ? .35 : 1.5);
        if (result == null)
        {
            toast = L.S("ratingFailed");
            toastUntil = now + 2.05;
        }
        inputUntil = now + .35;
    }
}
