using System.Globalization;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    readonly SungGlow palette = new();
    readonly SKColor[] sweepColors = new SKColor[4];
    readonly float[] sweepStops = new float[4];
    readonly SKMaskFilter?[] filters = new SKMaskFilter?[81];
    readonly Dictionary<(SKTypeface Face, float Size), float> baselines = [];
    readonly Dictionary<Part, (string Text, float Left, float Center)[]> letters = [];
    NativeTip? tip;

    SKMaskFilter? Blur(double sigma)
    {
        int i = Math.Clamp((int)Math.Round(sigma * 10), 0, filters.Length - 1);
        return i == 0 ? null : filters[i] ??= SKMaskFilter.CreateBlur(SKBlurStyle.Normal, i / 10f);
    }

    static SKColor Mix(SKColor a, SKColor b, float t) =>
        new((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t),
            (byte)(a.Blue + (b.Blue - a.Blue) * t));

    static float Back(float remaining, float amplitude) =>
        remaining * (remaining * remaining - amplitude * MathF.Sin(MathF.PI * remaining));

    void DrawPart(SKCanvas canvas, Part part, float y, bool current, float age, float progress,
        LyricSweep fade, float opacity, float blur, Row row)
    {
        float x = -part.Width / 2;
        float duration = host.Prefs.LetterFx ? .56f : .42f;
        float glow = current && host.Prefs.Glow && fade.Start < 1
            ? (row.IsNote ? 1 : (float)LyricGlow.FadeIn(age)) * opacity : 0;
        if (glow > 0 && progress > 0) GlowPart(canvas, row, part, x, y, glow, fade);
        var color = host.Prefs.AccentSung ? Mix(sung, foreground, fade.Release) : foreground;
        using var fillShader = fade.End > 0 && fade.Start < 1 && host.Prefs.AccentSung
            ? fade.Shader(x, Math.Max(1, part.Width), progress, foreground, color, foreground.WithAlpha(97), sweepColors, sweepStops)
            : progress < 1 ? palette.Fill(x, part.Width, progress, color, foreground.WithAlpha(97)) : null;
        ink.Shader = fillShader;
        ink.Color = Alpha(fillShader != null ? SKColors.White : fade.Start >= 1 ? foreground : color, opacity);
        ink.MaskFilter = Blur(blur);
        if (current && !row.IsNote && age < 1.2f && (host.Prefs.LetterFx || age < duration + .2f))
            AnimatePart(canvas, part, x, y, age, duration, blur, row, fillShader);
        else smoothInk.Draw(canvas, part.Text, lyricsFace, TextSize, x, y, ink,
            Scale * fit * (current ? 1 : NormalScale));
        ink.MaskFilter = null;
        ink.Shader = null;
    }

    // Keep contextual script shaping intact. For scripts with joining forms
    // use one moving run instead of splitting it into isolated letter forms.
    (string Text, float Left, float Center)[] LetterLayout(Part part)
    {
        if (letters.TryGetValue(part, out var layout)) return layout;
        if (part.Text.Any(c => c >= '\u0590' && c <= '\u109f'))
            return letters[part] = [(part.Text, 0, part.Width / 2)];
        var starts = StringInfo.ParseCombiningCharacters(part.Text);
        layout = new (string, float, float)[starts.Length];
        for (int i = 0; i < starts.Length; i++)
        {
            int end = i + 1 == starts.Length ? part.Text.Length : starts[i + 1];
            string glyph = part.Text[starts[i]..end];
            float right = end == part.Text.Length ? part.Width : Measure(part.Text[..end], lyricsFace, TextSize);
            float width = Measure(glyph, lyricsFace, TextSize);
            layout[i] = (glyph, right - width, right - width / 2);
        }
        return letters[part] = layout;
    }

    void AnimatePart(SKCanvas canvas, Part part, float x, float y, float age, float duration, float blur,
        Row row, SKShader? fillShader)
    {
        var original = ink.Color;
        bool rise = host.Prefs.LetterStyle == "rise";
        int order = 0;
        foreach (var (glyph, position, center) in LetterLayout(part))
        {
            if (string.IsNullOrWhiteSpace(glyph)) continue;
            var (u, delay) = row.Entrance.Sample(part.Width, position, center, order++, rise);
            float t = Unit((age - .2f * u) / duration);
            float motion = 0;
            if (host.Prefs.LetterFx)
            {
                float elapsed = age - (rise ? .04f : .06f) - delay;
                float remaining = 1 - Unit(elapsed / (rise ? .42f : .46f));
                motion = Back(remaining, rise ? .25f : .15f);
                float reveal = Unit(elapsed / (rise ? .22f : .28f));
                ink.Shader = remaining > 0 ? null : fillShader;
                ink.Color = remaining > 0 ? Alpha(foreground.WithAlpha(97), row.Opacity * (.65f + .35f * reveal)) : original;
            }
            float radius = 2 + 4f / 3 * Unit((u - .25) / .75);
            ink.MaskFilter = Blur(Math.Max(blur, radius * (1 - MathF.Sin(MathF.PI * .5f * t))));
            smoothInk.Draw(canvas, glyph, lyricsFace, TextSize, x + position - (rise ? 0 : 3 * motion),
                y + (rise ? .6f * TextSize : 8) * motion, ink, Scale * fit);
        }
        ink.Color = original;
    }

    static string TrimLabel(string text, SKTypeface face, float size, float width)
    {
        text = DisplayText.Hyphens(text);
        if (Measure(text, face, size) <= width) return text;
        int cut = FitText(text, face, size, width - Measure("…", face, size));
        return text[..cut].TrimEnd() + "…";
    }

    float BaselineOffset(SKTypeface face, float size)
    {
        if (!baselines.TryGetValue((face, size), out float offset))
        {
            using var font = new SKFont(face, size);
            var m = font.Metrics;
            baselines[(face, size)] = offset = -(m.Ascent + m.Descent) / 2;
        }
        return offset;
    }

    void Label(SKCanvas canvas, string text, SKTypeface face, float size, float x, float y,
        SKColor color, bool centered = false, bool glow = false, float glowStrength = 1)
    {
        if (text.Length == 0) return;
        if (centered) x -= Measure(text, face, size) / 2;
        y += BaselineOffset(face, size);
        if (glow && host.Prefs.Glow)
        {
            var pulse = GlyphGlow.At(level, true, beat);
            var mask = iconGlow.Begin(canvas, SKRect.Create(x - size, y - size * 1.5f,
                Measure(text, face, size) + 2 * size, 2.5f * size));
            NativeSurfaceText.DrawBlob(mask, text, face, size, x, y, glowMask);
            iconGlow.Shadow(canvas, color, glowStrength * pulse.Opacity * .55 * GlyphGlow.HaloOpacity(level, .8), pulse.Radius);
        }
        ink.Color = color;
        smoothInk.Draw(canvas, text, face, size, x, y, ink, Scale * fit);
    }

    const string Speaker = "\uE993";
    const float PlayerSize = 11, SpeakerSize = 12, ArrowSize = 9, SpeakerGap = 4;
    SKPoint speaker, arrowCenter;
    SKPath? arrowPath;
    TrayChevron chevron;
    float iconsLeft;
    readonly TrackLabel titleLabel = new(), artistLabel = new();

    void LayoutSource()
    {
        if (sourceBottom.Length == 0) return;
        var artist = DisplayText.Hyphens(track?.Artist.Trim().ReplaceLineEndings(" ") ?? "");
        var title = DisplayText.Hyphens(track?.Title.Trim().ReplaceLineEndings(" ") ?? "");
        const float left = 66;

        // Centre the rotating glyph over the speaker, ignoring side bearings.
        const float em = 1024;
        using var font = new SKFont(textFace, em) { Hinting = SKFontHinting.None };
        using var symbol = new SKFont(icons, em) { Hinting = SKFontHinting.None };
        font.MeasureText("x", out var x);
        font.MeasureText("H", out var cap);
        float textCenter = BaselineOffset(textFace, PlayerSize) + (x.Top + cap.Top) * PlayerSize / (4 * em);
        symbol.MeasureText(Speaker, out var speakerBounds);
        iconsLeft = SourceRight - speakerBounds.Width * SpeakerSize / em;
        float iconCenter = (iconsLeft + SourceRight) / 2;
        speaker = new(iconCenter - speakerBounds.MidX * SpeakerSize / em,
            ArtistY + textCenter - BaselineOffset(icons, SpeakerSize) - speakerBounds.MidY * SpeakerSize / em);
        arrowCenter = new(iconCenter, TitleY + textCenter);
        if (arrowPath == null)
        {
            arrowPath = symbol.GetTextPath("\uE70E", SKPoint.Empty);
            var bounds = arrowPath.TightBounds;
            arrowPath.Offset(-bounds.MidX, -bounds.MidY);
            arrowPath.Transform(SKMatrix.CreateScale(ArrowSize / em, ArrowSize / em));
        }

        float right = iconsLeft - SpeakerGap;
        float maxWidth = right - left - 12 - 108;
        sourceBottom = TrimLabel(sourceBottom, textFace, PlayerSize, maxWidth);
        sourceTop = TrimLabel(sourceTop, textFace, PlayerSize, maxWidth);
        topLeft = right - Measure(sourceTop, textFace, PlayerSize);
        bottomLeft = right - Measure(sourceBottom, textFace, PlayerSize);
        sourceLeft = Math.Min(topLeft, bottomLeft);
        float titleRight = sourceTop.Length == 0 ? iconsLeft : sourceLeft;
        titleLabel.Set(title, new(left, 13, titleRight - left - 12, Measure(title, titleFace, 13)), now);
        artistLabel.Set(artist, new(left, 12, sourceLeft - left - 12, Measure(artist, textFace, 12)), now);
    }

    SKPath? heartHalf;
    readonly SKPath dislikeOutline = DislikeIcon(false), dislikeFilled = DislikeIcon(true);

    static SKPath DislikeIcon(bool filled)
    {
        // Even-odd geometry keeps the minus clear against the live backdrop
        // in the selected state, without painting a background-coloured bar.
        using var path = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
        path.AddCircle(0, 0, 7.65f);
        if (!filled) path.AddCircle(0, 0, 6.55f);
        float half = filled ? .85f : .65f;
        path.AddRoundRect(new SKRect(-3.85f, -half, 3.85f, half), half, half);
        return path.Detach();
    }

    void DrawRating(SKCanvas canvas, bool negative, float hot)
    {
        float fill = Smooth(negative ? dislike.Fill : like.Fill);
        float focus = Math.Max(hot, fill);
        var color = Alpha(Mix(foreground, accent, focus), .68f + .32f * focus);
        if (!negative && like.Selected == false && now - breakAt < HeartBreak.Duration)
        {
            DrawBrokenHeart(canvas, HeartBreak.At(now - breakAt), hot, color);
            return;
        }
        canvas.Scale((.875f + .125f * focus) * (1 + .09f * MathF.Sin(fill * MathF.PI)));
        if (!negative)
        {
            if (fill < 1) Label(canvas, "\uEB51", icons, 16, 0, 0, color, true, hot > 0, hot);
            if (fill > 0) Label(canvas, "\uEB52", icons, 16, 0, 0, Alpha(accent, fill), true, true);
            return;
        }

        if (focus > 0 && host.Prefs.Glow)
        {
            var pulse = GlyphGlow.At(level, true, beat);
            var mask = iconGlow.Begin(canvas, new SKRect(-9, -9, 9, 9));
            mask.DrawPath(dislikeOutline, glowMask);
            iconGlow.Shadow(canvas, accent, focus * pulse.Opacity * .55 * GlyphGlow.HaloOpacity(level, .8), pulse.Radius);
        }
        if (fill < 1)
        {
            ink.Color = Alpha(color, 1 - fill);
            canvas.DrawPath(dislikeOutline, ink);
        }
        if (fill > 0)
        {
            ink.Color = Alpha(accent, fill);
            canvas.DrawPath(dislikeFilled, ink);
        }
    }

    void DrawBrokenHeart(SKCanvas canvas, HeartBreak frame, float hot, SKColor color)
    {
        if (heartHalf == null)
        {
            using var half = new SKPathBuilder();
            half.MoveTo(-22, -22);
            half.LineTo(0, -22);
            half.LineTo(0, -4);
            half.LineTo(-1.6f, -.8f);
            half.LineTo(1.25f, .4f);
            half.LineTo(0, 4.2f);
            half.LineTo(0, 22);
            half.LineTo(-22, 22);
            half.Close();
            heartHalf = half.Detach();
        }
        if (frame.Outline > 0)
        {
            canvas.Save();
            canvas.Scale(.875f + .125f * hot);
            Label(canvas, "\uEB51", icons, 16, 0, 0, Alpha(color, frame.Outline), true, hot > 0, hot);
            canvas.Restore();
        }
        for (int side = -1; side <= 1; side += 2)
        {
            canvas.Save();
            canvas.Translate(side * frame.Split, frame.Drop);
            canvas.RotateDegrees(side * frame.Angle, side * 3.5f, 0);
            canvas.ClipPath(heartHalf, side < 0 ? SKClipOperation.Intersect : SKClipOperation.Difference, true);
            Label(canvas, "\uEB52", icons, 16, 0, 0, Alpha(accent, frame.Opacity), true, true);
            canvas.Restore();
        }
    }

    void DrawPlayer(SKCanvas canvas)
    {
        titleLabel.Draw(canvas, smoothInk, titleFace, TitleY + BaselineOffset(titleFace, 13), foreground, ink, Scale * fit);
        artistLabel.Draw(canvas, smoothInk, textFace, ArtistY + BaselineOffset(textFace, 12), muted, ink, Scale * fit);
        if (sourceBottom.Length != 0)
        {
            var sourceColor = hover == Target.Source || host.Media.Manual || choosing ? accent : muted;
            Label(canvas, sourceTop, textFace, PlayerSize, topLeft, TitleY, sourceColor);
            Label(canvas, sourceBottom, textFace, PlayerSize, bottomLeft, ArtistY, sourceColor);
            canvas.Save();
            canvas.Translate(arrowCenter.X, arrowCenter.Y);
            canvas.RotateDegrees(chevron.Angle);
            ink.Color = sourceColor;
            canvas.DrawPath(arrowPath!, ink);
            canvas.Restore();
            Label(canvas, Speaker, icons, SpeakerSize, speaker.X, speaker.Y, sourceColor);
        }
        if (Timeline)
        {
            var duration = host.Snapshot!.Track.Duration;
            Label(canvas, Clock(duration * (Dragging ? dragFraction : fraction)), textFace, 11, 27, BarY, muted, true);
            Label(canvas, Clock(duration), textFace, 11, 353, BarY, muted, true);
        }
        float low = (float)(Dragging ? Math.Min(fraction, dragFraction) : fraction);
        float high = (float)(Dragging ? Math.Max(fraction, dragFraction) : fraction);
        bool hot = hover == Target.Progress || Dragging;
        float thickness = MathF.Max(1,MathF.Round((hot ? 2.5f : GlyphGlow.Stroke) * Scale * fit)) / (Scale * fit);
        ink.Color = foreground.WithAlpha(36);
        canvas.DrawRoundRect(SKRect.Create(BarLeft, BarY - thickness / 2, BarWidth, thickness), 2, 2, ink);
        if (high > low)
        {
            ink.Color = accent.WithAlpha(102);
            canvas.DrawRoundRect(SKRect.Create(BarLeft + low * BarWidth, BarY - thickness / 2,
                (high - low) * BarWidth, thickness), 2, 2, ink);
        }
        if (low > 0) DrawAccent(canvas, BarLeft, BarY, low * BarWidth, thickness, hot, 1);
        if (knob > .005f)
        {
            float knobX = BarLeft + (float)(Dragging ? dragFraction : fraction) * BarWidth;
            GlowDot(canvas, knobX, BarY, 5, knob * GlyphGlow.HaloOpacity(level, .45));
            ink.Color = Alpha(accent, knob);
            canvas.DrawCircle(knobX, BarY, 5, ink);
        }

        foreach (var b in Buttons)
        {
            bool enabled = Enabled(b.Button);
            if (b.Button == Target.Like && like.Selected == null ||
                b.Button == Target.Dislike && dislike.Selected == null) continue;
            if (!enabled && b.Button is Target.Shuffle or Target.Repeat) continue;
            bool over = b.Button == hover;
            float highlight = b.Button switch
            {
                Target.Like => Smooth(like.Hover),
                Target.Dislike => Smooth(dislike.Hover),
                _ => over ? 1 : 0
            };
            float press = pressScale[(int)b.Button];
            string glyph = b.Button switch
            {
                Target.Share => "\uE72D", Target.Shuffle => "\uE8B1", Target.Previous => "\uE892",
                Target.Like or Target.Dislike => "",
                Target.Play => Playing ? "\uE769" : OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "\uF5B0" : "\uE768",
                Target.Next => "\uE893", _ => Repeat == RepeatMode.Track ? "\uE8ED" : "\uE8EE"
            };
            bool active = b.Button == Target.Shuffle && Shuffle || b.Button == Target.Repeat && Repeat != RepeatMode.None;
            bool illuminated = active || b.Button is Target.Previous or Target.Play or Target.Next || b.Button == Target.Share && over;
            SKColor color = illuminated ? accent : b.Button == Target.Share ? muted : foreground;
            float alpha = enabled ? 1 : .35f;
            canvas.Save();
            canvas.Translate(b.X, b.Y);
            canvas.Scale(1 - .14f * press);
            if (b.Button == Target.Play)
            {
                float size = 32 * (1 + .08f * level + (over ? .04f : 0));
                DrawAccent(canvas, -size / 2, 0, size, GlyphGlow.Stroke, over, alpha, ring: true);
            }
            else if (highlight > 0)
            {
                ink.Color = Alpha(Light ? SKColors.Black.WithAlpha(pressed == b.Button ? (byte)31 : (byte)18)
                    : SKColors.White.WithAlpha(pressed == b.Button ? (byte)38 : (byte)20), highlight);
                canvas.DrawRoundRect(SKRect.Create(-16, -16, 32, 32), 6, 6, ink);
            }
            if (IsRating(b.Button)) DrawRating(canvas, b.Button == Target.Dislike, highlight);
            else Label(canvas, glyph, icons, b.Button == Target.Play ? 13 : 16,
                b.Button == Target.Play && !Playing ? 1 : 0, 0, Alpha(color, alpha), true, illuminated);
            if (active)
            {
                GlowDot(canvas, 0, 11.5f, 1.5f, .55 * GlyphGlow.HaloOpacity(level, .8));
                ink.Color = accent;
                canvas.DrawCircle(0, 11.5f, 1.5f, ink);
            }
            canvas.Restore();
        }
    }

    static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    void DrawAccent(SKCanvas canvas, float x, float y, float width, float stroke, bool hot, float opacity, bool ring = false)
    {
        if (host.Prefs.Glow)
        {
            double halo = opacity * GlyphGlow.HaloOpacity(level, ring ? .6 : .45, hot ? 1 : 0);
            var pulse = GlyphGlow.At(level, true, beat);
            double strength = ring ? halo * pulse.Opacity + (hot ? .15 : 0)
                : opacity * InkOpacity(hot) * pulse.Opacity * GlyphGlow.HaloOpacity(level, .45);
            (ring ? ringGlow : barGlow).Accent(canvas, palette, x, y, width, stroke, ring, false,
                glowSeconds, glowLevel, halo, accent, strength, pulse.Radius);
        }
        ink.Color = Alpha(accent, InkOpacity(hot) * opacity);
        if (ring)
        {
            ink.StrokeWidth = stroke;
            outline.Draw(canvas, ink, (width - stroke) / 2);
        }
        else canvas.DrawRoundRect(SKRect.Create(x, y - stroke / 2, width, stroke), stroke / 2, stroke / 2, ink);
    }

    void DrawNotice(SKCanvas canvas)
    {
        if (toastUntil <= now) return;
        float opacity = Math.Min(Unit((toastUntil - now) / .25), Unit((now - toastUntil + 2.05) / .15));
        string message = TrimLabel(toast, textFace, 12, 314);
        float w = Measure(message, textFace, 12) + 26;
        float y = boxHeight >= 45 ? -23 : 34;
        var rect = SKRect.Create(190 - w / 2, y - 15, w, 30);
        ink.Color = Alpha(Light ? new(255, 255, 255, 242) : new(20, 20, 24, 235), opacity);
        canvas.DrawRoundRect(rect, 6, 6, ink);
        ink.Color = Alpha(Light ? SKColors.Black : SKColors.White, opacity * 26 / 255);
        ink.Style = SKPaintStyle.Stroke;
        ink.StrokeWidth = 1;
        rect.Inflate(-.5f, -.5f);
        canvas.DrawRoundRect(rect, 5.5f, 5.5f, ink);
        ink.Style = SKPaintStyle.Fill;
        Label(canvas, message, textFace, 12, 190, y, Alpha(foreground, opacity), true);
    }

    void UpdateTip()
    {
        if ((hover != Target.Source && hover is < Target.Share or > Target.Like or Target.Progress) ||
            (IsRating(hover) && !Enabled(hover)) ||
            pressed != Target.None || now - hoverSince < .55)
        {
            tip?.Hide();
            return;
        }
        var b = hover == Target.Source ? (Button: Target.Source, X: (sourceLeft + SourceRight) / 2, Y: TitleY) :
            Buttons.First(b => b.Button == hover);
        var name = hover switch
        {
            Target.Source => "choosePlayer",
            Target.Share => "share", Target.Shuffle => "shuffle", Target.Previous => "previous",
            Target.Play => Playing ? "pause" : "play", Target.Next => "next",
            Target.Like when NeedsRestore => "restoreLike",
            Target.Dislike when NeedsRestore => "restoreDislike",
            Target.Like => like.Selected == true ? "unlike" : "like",
            Target.Dislike => dislike.Selected == true ? "undislike" : "dislike",
            _ => Repeat switch { RepeatMode.List => "repeatAll", RepeatMode.Track => "repeatOne", _ => "repeatOff" }
        };
        var (x, y) = FramePosition;
        tip ??= new(Handle);
        tip.Show(L.S(name), x + (int)(b.X * Scale * fit), y + (int)((playerY + b.Y - 21) * Scale * fit),
            monitor.Work.Left, monitor.Work.Right);
        tip.Advance();
    }
}
