using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class LyricRenderer(NativeHost host, SungGlow palette) : IDisposable
{
    sealed partial class Line(string text, double entered) : IDisposable
    {
        internal readonly string Text = text;
        internal readonly double Entered = entered;
        internal double Fill, Left, Duration, Fresh;
        internal bool Slow, Caption;
        internal LyricMask? Mask;
        internal float Width, Scale;
        public void Dispose() { Mask?.Dispose(); Mask = null; Width = Scale = 0; }
    }

    readonly SKPaint ink = new(), dimInk = new(), layer = new();
    readonly TaskbarTimeline timeline = new();
    TrackInfo? track;
    List<LyricLine>? source;
    int index = -1;
    TimeSpan? nextSung;
    Line? current, outgoing;
    internal bool Showing => current != null;
    internal bool Animating { get; private set; }

    internal void Invalidate()
    {
        current?.Dispose();
        outgoing?.Dispose();
    }

    void Retire(double now, double duration = .3, bool slow = false)
    {
        if (current == null) return;
        outgoing?.Dispose();
        outgoing = current;
        current = null;
        outgoing.Left = now;
        outgoing.Duration = duration;
        outgoing.Slow = slow;
        if (slow) outgoing.Fill = 1;
    }

    void SelectLine(double now)
    {
        var lines = host.Snapshot?.HasTimeline == true ? host.Lines : null;
        var playback = host.Position;
        var pos = playback + host.TrackOffset;
        var lead = TimeSpan.FromMilliseconds(host.Prefs.LineLeadMs);
        int i = timeline.IndexAt(lines, pos + lead);
        if (i < 0 || lines == null)
        {
            // Track is stable between polls. Keep the same mask through the
            // lookup, an empty result, and any leading instrumental markers.
            double? introFade = timeline.IntroFade(playback, pos + lead);
            var captionTrack = host.ShowCaption && introFade == null ? host.Track : null;
            if (index >= 0 || !ReferenceEquals(track, captionTrack))
            {
                bool fadeIntro = index < 0 && introFade != null && ReferenceEquals(track, host.Track);
                track = captionTrack;
                string? caption = track?.DisplayName;
                if (index >= 0 || caption != current?.Text)
                {
                    if (fadeIntro) Retire(now, Math.Max(.01, introFade.GetValueOrDefault()), true);
                    else Retire(now);
                    if (caption != null && outgoing?.Slow == true && outgoing.Text == caption)
                    {
                        outgoing.Dispose();
                        outgoing = null;
                    }
                    if (!string.IsNullOrEmpty(caption)) current = new(caption, now) { Fill = 1, Caption = true };
                }
            }
            source = lines;
            index = -1;
            nextSung = null;
            return;
        }
        if (source != lines || i != index || current == null &&
            pos < host.LineEndAt(i) - TimeSpan.FromSeconds(.5) && !TaskbarTimeline.IsRest(lines[i].Text))
        {
            bool wasCaption = index < 0;
            track = host.Track;
            source = lines;
            index = i;
            nextSung = null;
            for (int j = i + 1; j < lines.Count; j++)
            {
                if (TaskbarTimeline.IsRest(lines[j].Text)) continue;
                nextSung = lines[j].Time;
                break;
            }
            string text = lines[i].Text;
            if (TaskbarTimeline.IsRest(text))
            {
                double remaining = ((nextSung ?? pos + TimeSpan.FromSeconds(8)) - pos - lead).TotalSeconds;
                double fade = TaskbarTimeline.Dissolve(remaining, remaining);
                if (fade > .3) Retire(now, fade, true);
                else Retire(now);
                return;
            }
            if (wasCaption || current?.Text != text)
            {
                // Cached lyrics can arrive before the first title glyph has
                // appeared. Don't animate an unseen title over the vocals.
                if (wasCaption && current == null && outgoing?.Slow == true)
                {
                    // A seek can jump over the rest of the intro fade.
                    outgoing.Dispose();
                    outgoing = null;
                }
                else if (wasCaption && current != null && now - current.Entered < .1)
                    current.Dispose();
                else Retire(now);
                current = new(text, now);
            }
        }
        if (current == null) return;
        current.Fill = host.LineFill(i, pos);
        TimeSpan end = host.LineEndAt(i);
        // Let the last few letters settle back to the normal wash when
        // the fill stops, including long instrumental gaps and seeks.
        current.Fresh = LyricGlow.Freshness((pos - end).TotalSeconds);
        if ((pos - end).TotalSeconds < 3) return;
        var next = (nextSung ?? end + TimeSpan.FromSeconds(6)) - lead;
        double pause = (next - end).TotalSeconds;
        if (pause < 4) return;
        double duration = TaskbarTimeline.Dissolve(pause, (next - pos).TotalSeconds);
        if (duration > .1) Retire(now, duration, true);
    }

    internal void Render(SKCanvas canvas, float left, float available, float centerY, float scale,
        double seconds, double glow, double opacity, SKColor sung, SKColor dim)
    {
        SelectLine(seconds);
        if (outgoing != null && seconds >= outgoing.Left + outgoing.Duration)
        {
            outgoing.Dispose();
            outgoing = null;
        }
        Animating = outgoing != null || current != null &&
            seconds - current.Entered < (current.Caption ? TaskbarTimeline.CaptionEntrance : 1.16);
        if (opacity <= 0 || available < 12 * scale || current == null && outgoing == null) return;
        if (outgoing != null) Draw(outgoing, true);
        if (current != null) Draw(current, false);

        void Draw(Line line, bool exit)
        {
            var prefs = host.Prefs;
            if (line.Width != available || line.Scale != scale)
            {
                line.Dispose();
                line.Width = available;
                line.Scale = scale;
                try
                {
                    line.Mask = new(line.Text, NativeFonts.Resolve(NativeSettings.DisplayFont(prefs), prefs.Bold),
                        (float)Math.Clamp(prefs.FontSize, 8, 96), scale, available - 2 * scale,
                        !line.Caption && prefs.LetterFx && seconds - line.Entered < 1.16);
                }
                catch (Exception ex)
                {
                    // A font file may have changed since selection. Let the
                    // ring and Start continue, and retry on the next line.
                    Diag.Write("Widget text: " + ex.Message);
                }
            }
            if (line.Mask is not { } mask) return;
            float anchor = prefs.TextAlignment switch { "left" => 0, "right" => 1, _ => .5f };
            float x = MathF.Round(left + (available - mask.Width) * anchor);
            float y = MathF.Round(centerY);
            bool letters = !line.Caption && prefs.LetterFx;
            double age = seconds - line.Entered;
            // Stop sharpening immediately when early vocals take over.
            double introAge = (exit ? line.Left : seconds) - line.Entered;
            double entering = line.Caption
                ? 1 - TaskbarTimeline.DissolveAmount(introAge / TaskbarTimeline.CaptionEntrance)
                : Math.Pow(1 - Math.Clamp(age / .42, 0, 1), 3);
            double progress = exit ? Math.Clamp((seconds - line.Left) / line.Duration, 0, 1) : 0;
            double leaving = line.Slow ? TaskbarTimeline.DissolveAmount(progress) : Math.Pow(progress, 3);
            double alpha = opacity * (1 - entering) * (1 - leaving);
            if (alpha < .003) return;
            double blurIn = letters ? 1 - Math.Sin(Math.Min(1, age / .56) * Math.PI / 2) : entering;
            double blur = Math.Max((line.Caption ? 18 : 12) * blurIn, (line.Slow ? 18 : 12) * leaving);
            float zoom = (float)(1 - (letters ? 0 : line.Caption ? .03 : .06) * entering - (line.Slow ? .03 : .06) * leaving);
            float dy = (float)(((letters ? 0 : line.Caption ? 3.6 : 9) * entering - (line.Slow ? 3.6 : 9) * leaving) * scale);
            canvas.Save();
            float pivot = x + mask.Width * anchor;
            canvas.Translate(pivot, y + dy);
            canvas.Scale(zoom);
            canvas.Translate(-pivot, -y);
            try
            {
                if (age >= .42 && prefs.Glow && line.Fill > 0)
                {
                    double fade = LyricGlow.FadeIn(age);
                    if (exit) fade *= Math.Max(0, 1 - progress / (line.Slow ? .7 : .5));
                    double phase = host.Snapshot?.Playing == true ? seconds : Math.Floor(seconds * 30) / 30;
                    mask.DrawGlow(canvas, x, y, scale, palette, line.Fill, phase, glow,
                        SungGlow.Opacity * fade * alpha, line.Fresh,
                        line.Caption ? LyricGlow.CaptionFocus(phase - line.Entered) : -1);
                }
                else if (!prefs.Glow && age >= .42 && (!exit || line.Slow))
                {
                    ink.Color = (host.Light ? SKColors.White : SKColors.Black).WithAlpha(Alpha(.55 * alpha));
                    using var shadow = Blur(8 * scale);
                    ink.ImageFilter = shadow;
                    try { mask.Draw(canvas, x, y, ink); }
                    finally { ink.ImageFilter = null; }
                }
                if ((line.Caption && (entering > 0 || exit)) || (line.Slow && (!letters || age >= 1.16)))
                {
                    mask.Dissolve(canvas, x, y, scale, blur, sung, alpha);
                    return;
                }
                if (line.Caption) mask.ReleaseDissolve();
                using var gradient = palette.Fill(x, mask.Width, line.Fill, sung, dim);
                ink.Shader = gradient;
                ink.Color = SKColors.White.WithAlpha(Alpha(alpha));
                // Skia retains intermediate bitmaps by image filter ID. Even a
                // fixed number of filters can pin a whole history of frames.
                // Release the filter and both paint references on this draw.
                using var soft = Blur(blur * scale);
                if (letters && age < 1.16)
                {
                    dimInk.Color = dim.WithAlpha(Alpha(alpha * dim.Alpha / 255));
                    layer.ImageFilter = soft;
                    if (soft != null) canvas.SaveLayer(layer);
                    try { mask.Letters(canvas, x, y, ink, dimInk, age * 1000, prefs.LetterStyle == "rise", scale); }
                    finally { if (soft != null) canvas.Restore(); }
                }
                else
                {
                    ink.ImageFilter = soft;
                    mask.Draw(canvas, x, y, ink);
                }
            }
            finally
            {
                layer.ImageFilter = null;
                ink.ImageFilter = null;
                ink.Shader = null;
                canvas.Restore();
            }
        }
    }

    static byte Alpha(double opacity) => (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
    static SKImageFilter? Blur(double radius)
    {
        int i = Math.Clamp((int)Math.Round(radius * 2), 0, 128);
        return i == 0 ? null : SKImageFilter.CreateBlur(i / 6f, i / 6f);
    }

    public void Dispose()
    {
        Invalidate();
        ink.Dispose();
        dimInk.Dispose();
        layer.Dispose();
    }
}
