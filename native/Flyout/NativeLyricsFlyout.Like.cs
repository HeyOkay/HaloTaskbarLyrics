namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    RatingTarget? ratingTarget, pressedRating;
    int ratingGeneration;
    bool ratingBusy, readingRatings;
    PlayerRatings? desktopRatings;
    double readRatingsAt, pendingUntil;
    int emptyReads;
    RatingVisual like, dislike;
    double breakAt = double.NegativeInfinity;
    bool NeedsRestore => desktopRatings is { NeedsRestore: true };

    // Keep both outlines visible while the player replaces its controls.
    // Selection belongs to one song and never supplies an action target.
    struct RatingVisual
    {
        internal bool? Selected;
        internal float Fill, Hover;

        internal void Update(bool? value, bool over, float dt)
        {
            Selected = value ?? Selected ?? false;
            Fill = Unit(Fill + (Selected == true ? 1 : -1) * dt / .22);
            Hover = Unit(Hover + (over ? 1 : -1) * dt / .16);
        }
    }

    static bool IsRating(Target button) => button is Target.Like or Target.Dislike;

    void ResetRatings()
    {
        ++ratingGeneration;
        ratingTarget = pressedRating = null;
        if (IsRating(hover)) hover = Target.None;
        if (IsRating(pressed)) ReleasePress();
        ratingBusy = readingRatings = false;
        desktopRatings = null;
        readRatingsAt = pendingUntil = 0;
        emptyReads = 0;
        like = dislike = default;
        breakAt = double.NegativeInfinity;
    }

    void UpdateRatings(float dt)
    {
        if (track == null || !YandexLike.Supports(track))
        {
            if (ratingTarget != null) ResetRatings();
            return;
        }
        if (ratingTarget is not { } target || !target.Matches(track, host.Media.SelectionVersion))
        {
            ResetRatings();
            ratingTarget = new(track, host.Media.SelectionVersion);
            inputUntil = now + .3;
        }
        if (now >= readRatingsAt && !readingRatings && !ratingBusy && !host.Media.WaitingForSource)
            ReadRatings(track, ratingGeneration);

        // A minimized window means "unknown", not "unselected". Keep the
        // latest state until this track changes or a fresh reading replaces it.
        like.Update(desktopRatings?.Like, hover == Target.Like, dt);
        dislike.Update(desktopRatings?.Dislike, hover == Target.Dislike, dt);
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
        if (!ratingBusy)
        {
            if (value is { NeedsRestore: false }) pendingUntil = 0;
            var merged = desktopRatings?.Merge(value, now < pendingUntil) ?? value;
            if (desktopRatings != merged) inputUntil = now + .3;
            desktopRatings = merged;
        }
    }

    async void ToggleRating(Rating kind)
    {
        if (pressedRating is not { } target || target != ratingTarget || ratingBusy ||
            !target.Matches(host.Track, host.Media.SelectionVersion) || host.Media.WaitingForSource) return;
        pressedRating = null;
        ratingBusy = true;
        int generation = ++ratingGeneration;
        readingRatings = false;
        PlayerRatings? result = null;
        bool? selected = null;
        YandexLike.Presentation restored = default;
        bool applied = false;
        bool observed = false;
        void Apply(PlayerRatings values)
        {
            if (!applied && kind == Rating.Like)
            {
                breakAt = selected == true && values.Like == false &&
                    HaloBattery.Host.Surfaces.NativeSurfaceInterop.AnimationsEnabled()
                    ? now : double.NegativeInfinity;
            }
            applied = true;
            desktopRatings = desktopRatings?.Merge(values) ?? values;
            inputUntil = now + .35;
        }
        // Closing the card must not lose a click already submitted for
        // this track. A player change or a new track still cancels it.
        bool Current() => !disposed && !App.Exiting && generation == ratingGeneration &&
            target.Matches(host.Track, host.Media.SelectionVersion) &&
            !host.Media.WaitingForSource;
        try
        {
            var fresh = await YandexLike.ResolveClickAsync(kind, desktopRatings?.RestoreWindow ?? 0,
                Current, () => YandexLike.ReadAsync(target.Song.Title, target.Song.Artist),
                window => restored = YandexLike.ShowForRating(window));
            selected = fresh?[kind];
            if (selected is bool prior && Current())
            {
                desktopRatings = fresh;
                result = await YandexLike.SetAsync(target.Song.Title, target.Song.Artist, kind, !prior);
            }
            if (selected.HasValue && Current())
            {
                if (result is { } accepted) Apply(accepted);
                // Like changes only the accessibility state. Dislike can
                // also advance the media session to a different song.
                if (kind == Rating.Dislike) host.RefreshMediaSoon();
                // A stale check state isn't a rejection. Verify even if
                // Invoke lost its return value when the button was replaced.
                for (int i = 0; i < 5; i++)
                {
                    await Task.Delay(100 + i * 40);
                    if (!Current()) break;
                    var after = await YandexLike.ReadAsync(target.Song.Title, target.Song.Artist);
                    if (after?[kind] == !selected.Value)
                    {
                        result = after;
                        observed = true;
                        break;
                    }
                }
            }
        }
        catch (Exception ex) { Diag.Write("Player rating: " + ex.GetType().Name); }
        finally
        {
            restored.RestoreOrder();
        }
        if (disposed || generation != ratingGeneration) return;
        ratingBusy = false;
        if (!Current()) { readRatingsAt = 0; return; }
        pendingUntil = result != null && !observed ? now + 2.5 : 0;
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
