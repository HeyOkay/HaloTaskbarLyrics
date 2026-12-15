using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    enum Target { None, Cover, Share, Progress, Shuffle, Previous, Play, Next, Repeat, Dislike, Like, Scroll, Source, Player, ClosePlayers, Lyric }
    readonly (Target Button, float X, float Y)[] Buttons =
    [
        (Target.Share, 352, 34), (Target.Shuffle, 107, 110), (Target.Previous, 145, 110),
        (Target.Play, 190, 110), (Target.Next, 235, 110), (Target.Repeat, 273, 110),
        (Target.Like, 325, 110), (Target.Dislike, 55, 110)
    ];
    const float BarLeft = 54, BarWidth = 272;
    float BarY = 74;
    void ArrangeControls(float scale)
    {
        float Px(float value) => MathF.Round(value * scale);
        // Match the rounded stack margins and fixed grid slots. Render,
        // pointer hit tests and tooltips all use the same physical centres.
        float barTop = Px(12) + Px(44) + Px(10);
        BarY = (barTop + Px(16) / 2) / scale;
        float y = (barTop + Px(16) + Px(8) + Px(40) / 2) / scale;
        float column = Px(38), middle = Px(52);
        float origin = MathF.Round((Px(PanelWidth) - Px(204)) / 2);
        for (int i=1; i<Buttons.Length; i++)
        {
            float left = origin + (i-1)*column + (i>3 ? middle-column : 0);
            if (IsRating(Buttons[i].Button))
            {
                float distance = (Controls.CanShuffle || Controls.CanRepeat ? 2 : 1) * column + Px(14);
                float right = Buttons[4].X + distance / scale;
                Buttons[i] = (Buttons[i].Button, Buttons[i].Button == Target.Like ? right : 2 * Buttons[3].X - right, y);
                continue;
            }
            float size = i==3 ? Px(40) : Px(32);
            float center=left + MathF.Round(((i==3 ? middle : column)-size) / 2) + size/2;
            Buttons[i]=(Buttons[i].Button, center/scale, y);
        }
    }
    Target hover, pressed;
    bool pointerInside;
    readonly float[] pressScale = new float[(int)Target.Lyric + 1];
    readonly float[] pressStart = new float[(int)Target.Lyric + 1];
    readonly double[] pressAt = new double[(int)Target.Lyric + 1];
    readonly bool[] pressDown = new bool[(int)Target.Lyric + 1];
    bool? wantPlaying, wantShuffle;
    RepeatMode? wantRepeat;
    int seekLine = -1, pressLine = -1;
    double fraction, dragFraction;
    float knob;
    double? holdFraction;
    double seekStarted, wantUntil, hoverSince;
    int seekVersion;

    MediaControlsInfo Controls => host.Snapshot?.Controls ?? MediaControlsInfo.None;
    bool Playing => wantPlaying ?? host.Snapshot?.Playing == true;
    bool Shuffle => wantShuffle ?? Controls.Shuffle == true;
    RepeatMode Repeat => wantRepeat ?? Controls.Repeat ?? RepeatMode.None;
    bool Timeline => host.Snapshot is { HasTimeline: true } s && s.Track.Duration > TimeSpan.Zero;
    bool CanSeek => Timeline && Controls.CanSeek;
    bool Dragging => pressed == Target.Progress;
    bool Scrolling => pressed == Target.Scroll;
    bool CanScroll => scroll.Enabled && !expanded && expansion == 0 && boxHeight >= Box - 1 &&
        lines == host.CardLines && (reading || Timeline) && !float.IsNaN(listY);
    static double FractionAt(float x) => Math.Clamp((x - BarLeft) / (double)BarWidth, 0, 1);
    float InkOpacity(bool hot) => hot ? 1 : (float)GlyphGlow.RingInkOpacity(Light);

    bool Enabled(Target t) => t switch
    {
        Target.Share => host.Track != null,
        Target.Shuffle => Controls.CanShuffle,
        Target.Previous => Controls.CanPrevious,
        Target.Play => Controls.CanPlayPause,
        Target.Next => Controls.CanNext,
        Target.Repeat => Controls.CanRepeat,
        Target.Like or Target.Dislike => ratingTarget is { } target && !ratingBusy &&
            !host.Media.WaitingForSource && target.Matches(host.Track, host.Media.SelectionVersion),
        Target.Progress or Target.Lyric => CanSeek,
        Target.Scroll => CanScroll,
        _ => true
    };

    Target Hit(float x, float y, out int index, bool forHover = false)
    {
        index = -1;
        if (!IsOpen) return Target.None;
        float sourceStart = sourceTop.Length == 0 && y < ArtistY - 8 ? iconsLeft : sourceLeft;
        if (sourceBottom.Length > 0 && x >= sourceStart - 5 && x <= SourceRight + 5 &&
            y >= TitleY - 8 && y <= ArtistY + 8)
            return Target.Source;
        if (choosing && y < 0)
        {
            if (pickerAlpha > .25f && CloseBounds.Contains(x, y - pickerTop))
                return Target.ClosePlayers;
            index = PlayerAt(x, y);
            return index >= 0 ? Target.Player : Target.None;
        }
        if (y < 0 && pickerAlpha > .25f) return Target.None;
        if (CoverBounds.Contains(x, y)) return Target.Cover;
        if (CanScroll && x >= Pad + Box - 12 && x < Pad + Box + 3 && y >= -boxHeight && y < 0)
            return Target.Scroll;
        if (y < 0 && y >= -boxHeight && x >= Pad && x < Pad + Box && !expanded && CanSeek &&
            lines == host.Lines && rows.Count != 0)
        {
            index = RowAt(y + boxHeight - listY);
            if (index < rows.Count && y + boxHeight >= listY) return Target.Lyric;
        }
        if (Math.Abs(y - BarY) <= 8 && x >= BarLeft && x <= BarLeft + BarWidth && CanSeek)
            return Target.Progress;
        foreach (var b in Buttons)
        {
            int radius = b.Button == Target.Play ? 20 : 16;
            if (Math.Abs(x - b.X) <= radius && Math.Abs(y - b.Y) <= radius &&
                (Enabled(b.Button) || forHover && IsRating(b.Button) && ratingTarget != null))
                return b.Button;
        }
        return Target.None;
    }

    protected override int CursorAt(float x, float y) =>
        Scrolling || Dragging || Hit(x / fit, y / fit - playerY, out _) is Target.Cover or Target.Progress or Target.Lyric or Target.Scroll or Target.Source or Target.Player or Target.ClosePlayers
            ? 32649 : NativeSurfaceCursor.Arrow;

    protected override void OnMouseMove(float x, float y)
    {
        pointerInside = true;
        x /= fit;
        y = y / fit - playerY;
        if (Scrolling) { DragScroll(y); return; }
        if (Dragging) { dragFraction = FractionAt(x); return; }
        var hit = Hit(x, y, out int row, forHover: true);
        if (choosing && focusedPlayer != row)
        {
            focusedPlayer = hit == Target.Player ? row : -1;
            inputUntil = now + .3;
        }
        thumbHover = hit == Target.Scroll;
        if (hit != hover) { hoverSince = now; inputUntil = now + .3; }
        hover = hit;
    }

    protected override void OnMouseLeave()
    {
        pointerInside = false;
        inputUntil = now + .3;
        thumbHover = false;
        focusedPlayer = -1;
        hover = Target.None;
    }

    // A skip can replace the controls under a stationary pointer. Reconcile
    // hover with the current frame even when Windows coalesces mouse moves.
    void RefreshHover()
    {
        if (!pointerInside || pressed != Target.None || !IsOpen ||
            !NativeSurfaceInterop.GetCursorPos(out var cursor)) return;
        var origin = FramePosition;
        OnMouseMove((cursor.X - origin.X) / Scale, (cursor.Y - origin.Y) / Scale);
    }

    protected override void OnMouseDown(float x, float y)
    {
        pressed = Hit(x / fit, y / fit - playerY, out pressLine);
        pressedRating = IsRating(pressed) ? ratingTarget : null;
        if (pressed == Target.None) return;
        hover = pressed;
        if (Dragging) dragFraction = FractionAt(x / fit);
        if (Scrolling)
        {
            float local = y / fit - playerY;
            thumbGrab = scroll.Grab(local + boxHeight, listY);
            DragScroll(local);
        }
        SetCapture(Handle);
    }

    void ReleasePress()
    {
        pressed = Target.None;
        if (Handle != 0 && GetCapture() == Handle) ReleaseCapture();
    }

    protected override void OnMouseUp(float x, float y)
    {
        inputUntil = now + .6;
        var before = pressed;
        if (before == Target.None || GetCapture() != Handle) { ReleasePress(); return; }
        ReleasePress();
        if (!IsOpen || !Enabled(before)) return;
        if (before is Target.Progress or Target.Scroll)
        {
            if (before == Target.Scroll) DragScroll(y / fit - playerY);
            else Seek(FractionAt(x / fit));
            OnMouseMove(x, y);
            return;
        }
        if (Hit(x / fit, y / fit - playerY, out var index) != before) return;
        switch (before)
        {
            case Target.Source: TogglePlayers(); break;
            case Target.ClosePlayers: HidePlayers(); break;
            case Target.Player when index == pressLine: SelectPlayer(index); break;
            case Target.Cover:
                HidePlayers();
                expanded = !expanded;
                wheelTarget = null;
                break;
            case Target.Lyric when index == pressLine && lines != null:
                var position = lines[index].Time - host.TrackOffset;
                if (position <= host.Snapshot!.Track.Duration)
                    Seek(Math.Max(0, position / host.Snapshot.Track.Duration), index);
                break;
            case Target.Share: Share(); break;
            case Target.Previous: Command(host.Media.PreviousAsync); break;
            case Target.Next: Command(host.Media.NextAsync); break;
            case Target.Like: ToggleRating(Rating.Like); break;
            case Target.Dislike: ToggleRating(Rating.Dislike); break;
            case Target.Play: PlayPause(); break;
            case Target.Shuffle:
                bool shuffle = !Shuffle;
                wantShuffle = shuffle;
                Command(() => host.Media.SetShuffleAsync(shuffle));
                break;
            case Target.Repeat:
                var mode = Repeat switch
                {
                    RepeatMode.None => RepeatMode.List, RepeatMode.List => RepeatMode.Track, _ => RepeatMode.None
                };
                wantRepeat = mode;
                Command(() => host.Media.SetRepeatAsync(mode));
                break;
        }
    }

    protected override void OnKeyDown(uint key)
    {
        if (!IsOpen) return;
        if (key == 0x50) { TogglePlayers(); return; }
        if (choosing)
        {
            if (key == 27) HidePlayers();
            if (key == 37 || key == 39) ExpandChrome(key == 39);
            if (key == 38 || key == 40) MovePlayer(key == 38 ? -1 : 1);
            if (key == 13) SelectPlayer(focusedPlayer);
            return;
        }
        if (key == 27) Close();
        if (key == 32 && Controls.CanPlayPause) PlayPause();
    }

    void Seek(double value, int index = -1)
    {
        var position = host.Snapshot!.Track.Duration * value;
        wheelTarget = null;
        seekLine = index;
        seekStarted = now;
        holdFraction = value;
        Command(() => host.Media.SeekAsync(position), ++seekVersion);
    }

    void PlayPause()
    {
        inputUntil = now + .6;
        bool wasPlaying = Playing;
        wantPlaying = !wasPlaying;
        Command(() => host.Media.PlayPauseAsync(wasPlaying));
    }

    async void Command(Func<Task<bool>> send, int? seek = null)
    {
        int request = coverRequest;
        wantUntil = now + 2;
        try
        {
            bool accepted = await send();
            if (seek.HasValue && seek != seekVersion) return;
            if (!accepted && request == coverRequest) ResetPending();
            if (!seek.HasValue) await Task.Delay(250);
            if (!App.Exiting) host.RefreshMediaSoon();
        }
        catch (Exception ex)
        {
            if (request == coverRequest && (!seek.HasValue || seek == seekVersion)) ResetPending();
            Diag.Write("Flyout command: " + ex.Message);
        }
    }

    void ResetPending()
    {
        wantPlaying = wantShuffle = null;
        wantRepeat = null;
        holdFraction = null;
        seekLine = -1;
    }

    void UpdatePlayer(float dt)
    {
        if (pressed != Target.None && (GetCapture() != Handle || !Enabled(pressed))) ReleasePress();
        foreach (var b in Buttons)
        {
            int i = (int)b.Button;
            bool down = pressed == b.Button && hover == pressed;
            if (pressDown[i] != down)
            {
                pressDown[i] = down;
                pressStart[i] = pressScale[i];
                pressAt[i] = now - dt;
            }
            float t = 1 - Unit((now - pressAt[i]) / (down ? .07 : .24));
            pressScale[i] = down ? 1 - (1 - pressStart[i]) * t * t
                : pressStart[i] * Back(t, .5f);
        }
        if (now > wantUntil)
        {
            wantPlaying = wantShuffle = null;
            wantRepeat = null;
        }
        fraction = Timeline ? Math.Clamp(host.Position / host.Snapshot!.Track.Duration, 0, 1) : 0;
        if (holdFraction is double held && Timeline)
        {
            // Advance the local preview until the media session catches up.
            // A percentage tolerance can swallow short seeks on long tracks.
            double elapsed = now - seekStarted;
            var snapshot = host.Snapshot!;
            double duration = snapshot.Track.Duration.TotalSeconds;
            double preview = Math.Min(1, held + (Playing ? elapsed * snapshot.Rate / duration : 0));
            if (elapsed >= 2.5 || Math.Abs(fraction - preview) * duration < .4)
                holdFraction = null;
            else fraction = preview;
        }
        else holdFraction = null;
        knob = Ease(knob, Dragging ? 1 : 0, dt, .06f);
    }

    [DllImport("user32")] static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();
}
