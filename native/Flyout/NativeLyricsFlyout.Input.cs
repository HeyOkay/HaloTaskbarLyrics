using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    enum Target { None, Cover, Share, Progress, Shuffle, Previous, Play, Next, Repeat, Lyric }
    readonly (Target Button, float X, float Y)[] Buttons =
    [
        (Target.Share, 352, 34), (Target.Shuffle, 107, 110), (Target.Previous, 145, 110),
        (Target.Play, 190, 110), (Target.Next, 235, 110), (Target.Repeat, 273, 110)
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
            float size = i==3 ? Px(40) : Px(32);
            float center=left + MathF.Round(((i==3 ? middle : column)-size) / 2) + size/2;
            Buttons[i]=(Buttons[i].Button, center/scale, y);
        }
    }
    Target hover, pressed;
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
    double seekUntil, wantUntil, hoverSince;

    MediaControlsInfo Controls => host.Snapshot?.Controls ?? MediaControlsInfo.None;
    bool Playing => wantPlaying ?? host.Snapshot?.Playing == true;
    bool Shuffle => wantShuffle ?? Controls.Shuffle == true;
    RepeatMode Repeat => wantRepeat ?? Controls.Repeat ?? RepeatMode.None;
    bool Timeline => host.Snapshot is { HasTimeline: true } s && s.Track.Duration > TimeSpan.Zero;
    bool CanSeek => Timeline && Controls.CanSeek;
    bool Dragging => pressed == Target.Progress;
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
        Target.Progress or Target.Lyric => CanSeek,
        _ => true
    };

    Target Hit(float x, float y, out int index)
    {
        index = -1;
        if (!IsOpen) return Target.None;
        if (CoverBounds.Contains(x, y)) return Target.Cover;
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
            if (Math.Abs(x - b.X) <= radius && Math.Abs(y - b.Y) <= radius && Enabled(b.Button))
                return b.Button;
        }
        return Target.None;
    }

    protected override int CursorAt(float x, float y) =>
        Hit(x / fit, y / fit - playerY, out _) is Target.Cover or Target.Progress or Target.Lyric
            ? 32649 : NativeSurfaceCursor.Arrow;

    protected override void OnMouseMove(float x, float y)
    {
        x /= fit;
        y = y / fit - playerY;
        thumbHover = thumb > .05f && x >= Pad + Box - 16 && y < 0 && y >= -boxHeight;
        if (Dragging) dragFraction = FractionAt(x);
        var hit = Hit(x, y, out _);
        if (hit != hover) { hoverSince = now; inputUntil = now + .3; }
        hover = hit;
    }

    protected override void OnMouseLeave()
    {
        inputUntil = now + .3;
        thumbHover = false;
        hover = Target.None;
    }

    protected override void OnMouseDown(float x, float y)
    {
        pressed = Hit(x / fit, y / fit - playerY, out pressLine);
        if (pressed == Target.None) return;
        hover = pressed;
        if (Dragging) dragFraction = FractionAt(x / fit);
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
        ReleasePress();
        if (!IsOpen || !Enabled(before)) return;
        if (before == Target.Progress) { Seek(FractionAt(x / fit)); return; }
        if (Hit(x / fit, y / fit - playerY, out var index) != before) return;
        switch (before)
        {
            case Target.Cover:
                expanded = !expanded;
                wheelTarget = null;
                break;
            case Target.Lyric when index == pressLine && lines != null:
                var position = lines[index].Time - host.TrackOffset;
                if (position <= host.Snapshot!.Track.Duration)
                {
                    wheelTarget = null;
                    Seek(Math.Max(0, position / host.Snapshot.Track.Duration), index);
                }
                break;
            case Target.Share: Share(); break;
            case Target.Previous: Command(host.Media.PreviousAsync); break;
            case Target.Next: Command(host.Media.NextAsync); break;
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
        if (key == 27) Close();
        if (key == 32 && Controls.CanPlayPause) PlayPause();
    }

    void Seek(double value, int index = -1)
    {
        var position = host.Snapshot!.Track.Duration * value;
        seekLine = index;
        seekUntil = now + 2.5;
        holdFraction = value;
        Command(() => host.Media.SeekAsync(position));
    }

    void PlayPause()
    {
        inputUntil = now + .6;
        bool wasPlaying = Playing;
        wantPlaying = !wasPlaying;
        Command(() => host.Media.PlayPauseAsync(wasPlaying));
    }

    async void Command(Func<Task<bool>> send)
    {
        int request = coverRequest;
        wantUntil = now + 2;
        try
        {
            if (!await send() && request == coverRequest) ResetPending();
            await Task.Delay(250);
            if (!App.Exiting) host.RefreshMediaSoon();
        }
        catch (Exception ex)
        {
            if (request == coverRequest) ResetPending();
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
        if (holdFraction is double held)
        {
            if (now >= seekUntil || Math.Abs(fraction - held) < .01f) holdFraction = null;
            else fraction = held;
        }
        knob = Ease(knob, Dragging ? 1 : 0, dt, .06f);
    }

    [DllImport("user32")] static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();
}
