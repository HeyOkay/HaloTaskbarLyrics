using System.Globalization;
using HaloBattery.Host.Surfaces;
using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    const float TextSize = 21, NormalScale = 18f / TextSize, TextWidth = 332, Step = 46;
    readonly record struct Part(string Text, float Start, float Width, int Letters);
    sealed class Row(float top, float height, float width, Part[] parts, bool isNote)
    {
        internal readonly bool IsNote = isNote;
        internal readonly Part[] Parts = parts;
        internal readonly LyricEntrance Entrance = new(Math.Max(1, parts.Max(p => p.Width)),
            Math.Max(1, parts.Max(p => p.Letters)), parts.Length > 1);
        internal readonly float Width = Math.Max(1, width), Center = top + height / 2, Bottom = top + height;
        internal float Opacity = .3f;
        internal double LeftAt = double.NegativeInfinity;
        internal LyricSweep Fade;
        internal float Progress;
    }

    readonly List<Row> rows = [];
    List<LyricLine>? lines;
    bool reading;
    SKTypeface lyricsFace = null!;
    (string? Name, bool Bold) font;
    float leading, baseline, lyricAlpha, listY = float.NaN, followY, thumb, thumbGrab, fill;
    LyricScroll scroll;
    float fresh, noteFocus = -1;
    float? wheelTarget;
    bool thumbHover;
    int playingLine = -1;
    double lineChanged, wheelUntil;

    static float Measure(string text, SKTypeface face, float size) =>
        NativeSurfaceText.Measure(text, face, size, "Segoe UI");

    static int VisibleCount(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i += StringInfo.GetNextTextElementLength(text, i))
            if (!char.IsWhiteSpace(text[i])) count++;
        return count;
    }

    // Break only at grapheme boundaries. The same shaped widths determine
    // wrap, centering, glow and the sung fraction over successive lines.
    static int FitText(string text, SKTypeface face, float size, float width)
    {
        if (text.Length < 100 && Measure(text, face, size) <= width) return text.Length;
        int n = 0;
        while (n < text.Length && n < 128) n += StringInfo.GetNextTextElementLength(text.AsSpan(n));
        int[] offsets = StringInfo.ParseCombiningCharacters(text[..n]);
        int left = 0, right = offsets.Length;
        while (left < right)
        {
            int mid = (left + right + 1) / 2;
            int end = mid == offsets.Length ? n : offsets[mid];
            if (Measure(text[..end], face, size) <= width) left = mid;
            else right = mid - 1;
        }
        return left == offsets.Length ? n : offsets[left];
    }

    void BuildRows()
    {
        if (Scrolling) ReleasePress();
        scroll = default;
        thumbHover = false;
        font = (host.Prefs.FontFamily, host.Prefs.Bold);
        lyricsFace = NativeFonts.Resolve(font.Name, font.Bold);
        using var metrics = new SKFont(lyricsFace, TextSize);
        leading = Math.Max(TextSize, metrics.Spacing);
        baseline = -(metrics.Metrics.Ascent + metrics.Metrics.Descent + metrics.Metrics.Leading) / 2;
        lines = host.CardLines;
        reading = lines != null && lines == host.ReadingLines;
        rows.Clear();
        playingLine = seekLine = -1;
        wheelTarget = null;
        listY = float.NaN;
        thumb = 0;
        if (lines == null) return;
        float top = 0;
        foreach (var line in lines)
        {
            string text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text.Trim();
            bool isNote = !reading && LyricSweep.IsNote(text);
            List<Part> parts = [];
            float width = 0;
            while (text.Length > 0)
            {
                int end = FitText(text, lyricsFace, TextSize, TextWidth);
                if (end == 0) end = StringInfo.GetNextTextElementLength(text);
                if (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    int space = text.LastIndexOf(' ', end - 1);
                    if (space > 0) end = space;
                }
                string run = text[..end].TrimEnd();
                float w = Measure(run, lyricsFace, TextSize);
                parts.Add(new(run, width, w, VisibleCount(run)));
                width += w;
                text = text[end..].TrimStart();
            }
            float height = Math.Max(Step, leading * parts.Count + 10);
            rows.Add(new Row(top, height, width, [.. parts], isNote));
            top += height;
        }
        if (rows.Count > 0)
            scroll = new(Box, top, reading ? Math.Max(0, top - Box + 12) :
                rows[^1].Center - rows[Math.Min(2, rows.Count - 1)].Center);
    }

    int RowAt(float y)
    {
        int lo = 0, hi = rows.Count;
        while (lo < hi)
        {
            int middle = (lo + hi) / 2;
            if (rows[middle].Bottom <= y) lo = middle + 1;
            else hi = middle;
        }
        return lo;
    }

    bool UpdateLyrics(float dt, bool opening)
    {
        bool swap = !ReferenceEquals(lines, host.CardLines);
        if (opening || font != (host.Prefs.FontFamily, host.Prefs.Bold) ||
            swap && (rows.Count == 0 || lyricAlpha < .02f))
        {
            BuildRows();
            swap = false;
        }
        bool has = rows.Count > 0 && (reading || host.Snapshot?.HasTimeline == true);
        float targetAlpha = has && !swap ? 1 : 0;
        lyricAlpha = opening ? targetAlpha : Ease(lyricAlpha, targetAlpha, dt, .09f);
        if (!has || swap) return swap;

        if (reading)
        {
            followY = 0;
            listY = float.IsNaN(listY) ? 0 : Ease(listY, wheelTarget ?? 0, dt, .06f);
            bool show = scroll.Enabled && expansion == 0 && (Scrolling || thumbHover || now < wheelUntil);
            thumb = Ease(thumb, show ? InkOpacity(Scrolling || thumbHover) : 0, dt, .1f);
            return true;
        }

        // The text and the player use the same optimistic seek position,
        // including clicks on the timeline while browsing a different verse.
        var pos = (holdFraction.HasValue ? host.Snapshot!.Track.Duration * fraction : host.Position)
            + host.TrackOffset;
        int index = LrcParser.IndexAt(lines!, pos + TimeSpan.FromMilliseconds(host.Prefs.LineLeadMs));
        if (index == seekLine || !holdFraction.HasValue || seekLine >= rows.Count) seekLine = -1;
        if (seekLine >= 0) index = seekLine;
        bool first = float.IsNaN(listY);
        if (index != playingLine || first)
        {
            letters.Clear();
            if (playingLine >= 0) rows[playingLine].LeftAt = now;
            playingLine = index;
            lineChanged = first ? double.NegativeInfinity : now;
            if (index >= 0) rows[index].Opacity = Math.Max(.78f, rows[index].Opacity);
        }
        noteFocus = -1;
        if (index >= 0 && rows[index].IsNote)
        {
            // The marker spans the entire cue, including time beyond the
            // estimated singing duration. Keep its phase across reopen/seek.
            fill = fresh = 1;
            noteFocus = LyricGlow.CaptionFocus((pos - lines![index].Time).TotalSeconds);
        }
        else if (index >= 0)
        {
            fill = seekLine >= 0 ? 0 : (float)host.LineFill(index, pos);
            double afterEnd = (pos - host.LineEndAt(index)).TotalSeconds;
            fresh = seekLine >= 0 ? 0 : LyricGlow.Freshness(afterEnd);
        }

        // Hold the absolute scroll target when the player advances underneath it.
        float focus = rows[Math.Max(0, index)].Center;
        float slot = rows[Math.Min(2, rows.Count - 1)].Center;
        followY = Math.Min(0, slot - focus);
        if ((Scrolling || thumbHover) && wheelTarget.HasValue) HoldScroll();
        if (now >= wheelUntil) wheelTarget = null;
        float target = wheelTarget ?? followY;
        listY = first ? target : Ease(listY, target, dt, wheelTarget.HasValue ? .06f : .12f);
        float view = focus - (target - followY);
        for (int i = RowAt(-listY - Box); i < rows.Count && rows[i].Center < 2 * Box - listY; i++)
        {
            var row = rows[i];
            if (row.IsNote)
            {
                row.Progress = 1;
                row.Fade = i == index ? default : new(1, 0);
            }
            else if (i <= index && seekLine < 0)
            {
                var start = lines![i].Time;
                var elapsed = (pos - start).TotalSeconds;
                var duration = (host.LineEndAt(i) - start).TotalSeconds;
                // Lead time moves the viewport before the next cue. Let
                // the outgoing line finish filling instead of snapping to 100%.
                row.Progress = i == index ? fill : duration > 0 ? Unit(elapsed / duration) : 1;
                if (i + 1 < lines.Count)
                {
                    var next = lines[i + 1].Time;
                    row.Fade = LyricSweep.At(elapsed, duration,
                        (next - start).TotalSeconds, (host.LineEndAt(i + 1) - next).TotalSeconds);
                }
                else row.Fade = LyricSweep.At(elapsed, duration);
            }
            else
            {
                row.Progress = i == index ? 0 : 1;
                row.Fade = i == index ? default : new(1, 0);
            }
            float distance = Math.Abs(row.Center - view) / Step;
            float alpha = index == i ? 1 : Math.Max(.16f, .62f - .14f * distance) * (i < index ? .85f : 1);
            row.Opacity = first ? alpha : Ease(row.Opacity, alpha, dt, .12f);
        }
        bool showThumb = scroll.Enabled && expansion == 0 && (Scrolling || thumbHover || wheelTarget.HasValue);
        thumb = Ease(thumb, showThumb ? InkOpacity(Scrolling || thumbHover) : 0, dt, .1f);
        return true;
    }

    void HoldScroll() => wheelUntil = now + Math.Clamp(host.Prefs.FlyoutReturnSec, .5, 30);

    void DragScroll(float y)
    {
        // The pointer owns the viewport during capture. Resume automatic
        // following only after release and the configured return delay.
        listY = scroll.Drag(y + boxHeight, thumbGrab);
        wheelTarget = listY;
        HoldScroll();
    }

    protected override void OnMouseWheel(int delta)
    {
        if (choosing)
        {
            if (pressed == Target.Player) return;
            ScrollPlayers(-Math.Sign(delta));
            return;
        }
        if (!IsOpen || delta == 0 || !CanScroll || Scrolling || Dragging) return;
        if (!NativeSurfaceInterop.GetCursorPos(out var p)) return;
        var origin = FramePosition;
        float x = (p.X - origin.X) / (Scale * fit);
        float y = (p.Y - origin.Y) / (Scale * fit) - playerY;
        if (x < 0 || x >= PanelWidth || y < -boxHeight || y >= 0) return;
        float target = scroll.Wheel(wheelTarget ?? listY, delta, Step);
        wheelTarget = target == followY ? null : target;
        HoldScroll();
    }

    void DrawLyrics(SKCanvas canvas)
    {
        float alpha = lyricAlpha * (1 - expansion) * Unit(1 - 1.65f * pickerAlpha);
        if (rows.Count == 0 || boxHeight < 1 || alpha < .001f || float.IsNaN(listY)) return;
        canvas.Save();
        canvas.Translate(Pad, -boxHeight);
        var bounds = SKRect.Create(0, 0, Box, boxHeight);
        canvas.ClipRect(bounds);
        canvas.SaveLayer();
        float top = Unit(-listY / 64f);
        float bottom = reading ? Unit((scroll.Range + listY) / 64f) : 1;
        for (int i = RowAt(-listY - 12); i < rows.Count; i++)
        {
            Row row = rows[i];
            float y = row.Center + listY;
            if (y - (row.Bottom - row.Center) > boxHeight + 12) break;
            bool current = i == playingLine;
            float age = (float)(now - (current ? lineChanged : row.LeftAt));
            float t = Unit(age / .3);
            float shrink = t < .5f ? 4 * t * t * t : 1 - 4 * MathF.Pow(1 - t, 3);
            float size = current ? 1 - (1 - NormalScale) * MathF.Pow(1 - Unit(age / .42), 3)
                : 1 - (1 - NormalScale) * shrink;
            float blur = Math.Max(Unit(1 - y / 56) * top, Unit(1 - (boxHeight - y) / 56) * bottom) * 8 / 3;
            blur = Math.Max(blur, 10 * expansion / 3);
            if (!current && age < .3f) blur = Math.Max(blur, 5f / 3 * MathF.Pow(MathF.Sin(MathF.PI * t), 2));
            canvas.Save();
            canvas.Translate(Box / 2, y);
            canvas.Scale(size);
            float lineY = baseline - (row.Parts.Length - 1) * leading / 2;
            foreach (var part in row.Parts)
            {
                if (y + (lineY - baseline) * size < -leading || y + (lineY - baseline) * size > boxHeight + leading)
                {
                    lineY += leading;
                    continue;
                }
                float progress = reading ? 1 : Unit((row.Progress * row.Width - part.Start) / Math.Max(1, part.Width));
                var fade = reading || i > playingLine ? new LyricSweep(1, 0)
                    : row.Fade.Part(part.Start, Math.Max(1, part.Width), row.Width);
                DrawPart(canvas, part, lineY, current, age, progress, fade, reading ? .88f : row.Opacity, blur, row);
                lineY += leading;
            }
            canvas.Restore();
        }

        // Apply the fade to the assembled viewport, including the halo.
        float edge = Math.Min(.5f, 64 / boxHeight);
        using var mask = SKShader.CreateLinearGradient(new(0, 0), new(0, boxHeight),
            [Alpha(SKColors.Black, 1 - top), SKColors.Black, SKColors.Black, Alpha(SKColors.Black, 1 - bottom)],
            [0, edge, 1 - edge, 1], SKShaderTileMode.Clamp);
        ink.Shader = mask;
        ink.Color = Alpha(SKColors.White, alpha);
        ink.BlendMode = SKBlendMode.DstIn;
        canvas.DrawRect(bounds, ink);
        ink.BlendMode = SKBlendMode.SrcOver;
        ink.Shader = null;
        canvas.Restore();
        if (thumb > .005f && pickerTime == 0)
        {
            float w = thumbHover || Scrolling ? 2.5f : GlyphGlow.Stroke;
            var rect = SKRect.Create(Box - 2 - w, scroll.Top(listY), w, scroll.ThumbHeight);
            if (host.Prefs.Glow)
            {
                var pulse = GlyphGlow.At(level, true, beat);
                thumbGlow.Begin(canvas, rect).DrawRoundRect(rect, w / 2, w / 2, glowMask);
                thumbGlow.Shadow(canvas, accent, thumb * pulse.Opacity * GlyphGlow.HaloOpacity(level, .45), pulse.Radius);
            }
            ink.Color = Alpha(accent, thumb);
            canvas.DrawRoundRect(rect, w / 2, w / 2, ink);
        }
        canvas.Restore();
    }
}
