using System.Globalization;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    readonly SungGlow palette = new();
    readonly SKMaskFilter?[] filters = new SKMaskFilter?[81];
    readonly Dictionary<(SKTypeface Face, float Size), float> baselines = [];
    readonly Dictionary<Part, (string Text, float Left)[]> letters = [];
    readonly SKColor[] ringTints = new SKColor[SungGlow.Stops];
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
        float fade, float opacity, float blur, Row row)
    {
        float x = -part.Width / 2;
        float duration = host.Prefs.LetterFx ? .56f : .42f;
        float glow = current && host.Prefs.Glow
            ? MathF.Sin(Unit((age - duration - .2) / .5) * MathF.PI / 2) * (1 - row.Fade) * opacity : 0;
        if (glow > 0 && progress > 0)
        {
            using var shader = palette.Wash(x, part.Width, progress, glowSeconds, glowLevel);
            ink.Shader = shader;
            ink.Color = Alpha(SKColors.White, glow * (float)SungGlow.Opacity);
            ink.MaskFilter = Blur(SungGlow.FarRadius(glowLevel) / 3);
            NativeSurfaceText.DrawBlob(canvas, part.Text, lyricsFace, TextSize, x, y, ink);
            ink.MaskFilter = Blur(SungGlow.NearRadius(glowLevel) / 3);
            NativeSurfaceText.DrawBlob(canvas, part.Text, lyricsFace, TextSize, x, y, ink);
            ink.Shader = null;
        }
        var color = host.Prefs.AccentSung ? sung : foreground;
        using var fillShader = fade > 0 && fade < 1 && host.Prefs.AccentSung
            ? SKShader.CreateLinearGradient(new(x + (1.35f * fade - .35f) * part.Width, 0),
                new(x + 1.35f * fade * part.Width, 0), [foreground, color], SKShaderTileMode.Clamp)
            : current && fade < 1 ? palette.Fill(x, part.Width, progress, color, foreground.WithAlpha(97)) : null;
        ink.Shader = fillShader;
        ink.Color = Alpha(fillShader != null ? SKColors.White : fade >= 1 ? foreground : color, opacity);
        ink.MaskFilter = Blur(blur);
        if (current && age < 1.2f && (host.Prefs.LetterFx || age < duration + .2f))
            AnimatePart(canvas, part, x, y, age, duration, blur, row, fillShader);
        else smoothInk.Draw(canvas, part.Text, lyricsFace, TextSize, x, y, ink,
            Scale * fit * (current ? 1 : NormalScale));
        ink.MaskFilter = null;
        ink.Shader = null;
    }

    // Keep contextual script shaping intact. For scripts with joining forms
    // use one moving run instead of splitting it into isolated letter forms.
    (string Text, float Left)[] LetterLayout(Part part)
    {
        if (letters.TryGetValue(part, out var layout)) return layout;
        if (part.Text.Any(c => c >= '\u0590' && c <= '\u109f'))
            return letters[part] = [(part.Text, 0)];
        var starts = StringInfo.ParseCombiningCharacters(part.Text);
        layout = new (string, float)[starts.Length];
        for (int i = 0; i < starts.Length; i++)
        {
            int end = i + 1 == starts.Length ? part.Text.Length : starts[i + 1];
            string glyph = part.Text[starts[i]..end];
            float right = end == part.Text.Length ? part.Width : Measure(part.Text[..end], lyricsFace, TextSize);
            layout[i] = (glyph, right - Measure(glyph, lyricsFace, TextSize));
        }
        return letters[part] = layout;
    }

    void AnimatePart(SKCanvas canvas, Part part, float x, float y, float age, float duration, float blur,
        Row row, SKShader? fillShader)
    {
        var original = ink.Color;
        bool rise = host.Prefs.LetterStyle == "rise";
        int order = part.FirstLetter;
        float step = Math.Min(rise ? .045f : .035f, (rise ? .7f : .5f) / row.Letters);
        foreach (var (glyph, position) in LetterLayout(part))
        {
            if (string.IsNullOrWhiteSpace(glyph)) continue;
            float u = Unit(position / Math.Max(1, part.Width));
            float t = Unit((age - .2f * u) / duration);
            float motion = 0;
            if (host.Prefs.LetterFx)
            {
                float elapsed = age - (rise ? .04f : .06f) - order++ * step;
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
        if (Measure(text, face, size) <= width) return text;
        int cut = FitText(text, face, size, width - Measure("…", face, size));
        return text[..cut].TrimEnd() + "…";
    }

    void Label(SKCanvas canvas, string text, SKTypeface face, float size, float x, float y,
        SKColor color, bool centered = false, bool glow = false)
    {
        if (text.Length == 0) return;
        if (centered) x -= Measure(text, face, size) / 2;
        if (!baselines.TryGetValue((face, size), out float offset))
        {
            using var font = new SKFont(face, size);
            var m = font.Metrics;
            baselines[(face, size)] = offset = -(m.Ascent + m.Descent) / 2;
        }
        y += offset;
        if (glow && host.Prefs.Glow)
        {
            var pulse = GlyphGlow.At(level, true, beat);
            ink.Color = Alpha(color, (float)(pulse.Opacity * .55 * GlyphGlow.HaloOpacity(level, .8)));
            ink.MaskFilter = Blur(pulse.Radius / 3);
            NativeSurfaceText.DrawBlob(canvas, text, face, size, x, y, ink);
            ink.MaskFilter = null;
        }
        ink.Color = color;
        smoothInk.Draw(canvas, text, face, size, x, y, ink, Scale * fit);
    }

    void DrawPlayer(SKCanvas canvas)
    {
        float opacity = MathF.Sin(Unit((now - trackSince) / .35) * MathF.PI / 2);
        Label(canvas, title, titleFace, 13, 66, 26, Alpha(foreground, opacity));
        Label(canvas, artist, textFace, 12, 66, 43, Alpha(muted, opacity));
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
            LineShadow(knob);
            canvas.DrawCircle(knobX, BarY, 5, ink);
            ink.MaskFilter = null;
            ink.Color = Alpha(accent, knob);
            canvas.DrawCircle(knobX, BarY, 5, ink);
        }

        foreach (var b in Buttons)
        {
            bool enabled = Enabled(b.Button);
            if (!enabled && b.Button is Target.Shuffle or Target.Repeat) continue;
            bool over = b.Button == hover;
            float press = pressScale[(int)b.Button];
            string glyph = b.Button switch
            {
                Target.Share => "\uE72D", Target.Shuffle => "\uE8B1", Target.Previous => "\uE892",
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
            else if (over)
            {
                ink.Color = Light ? SKColors.Black.WithAlpha(pressed == b.Button ? (byte)31 : (byte)18)
                    : SKColors.White.WithAlpha(pressed == b.Button ? (byte)38 : (byte)20);
                canvas.DrawRoundRect(SKRect.Create(-16, -16, 32, 32), 6, 6, ink);
            }
            Label(canvas, glyph, icons, b.Button == Target.Play ? 13 : 16,
                b.Button == Target.Play && !Playing ? 1 : 0, 0, Alpha(color, alpha), true, illuminated);
            if (active)
            {
                if (host.Prefs.Glow)
                {
                    var pulse = GlyphGlow.At(level, true, beat);
                    ink.Color = Alpha(accent, (float)(pulse.Opacity * .55 * GlyphGlow.HaloOpacity(level, .8)));
                    ink.MaskFilter = Blur(pulse.Radius / 3);
                    canvas.DrawCircle(0, 11.5f, 1.5f, ink);
                    ink.MaskFilter = null;
                }
                ink.Color = accent;
                canvas.DrawCircle(0, 11.5f, 1.5f, ink);
            }
            canvas.Restore();
        }
    }

    static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    void LineShadow(float opacity)
    {
        var pulse = GlyphGlow.At(level, host.Prefs.Glow, beat);
        ink.Color = Alpha(accent, opacity * (float)(pulse.Opacity * GlyphGlow.HaloOpacity(level, .45)));
        ink.MaskFilter = Blur(pulse.Radius / 3);
    }

    void DrawAccent(SKCanvas canvas, float x, float y, float width, float stroke, bool hot, float opacity, bool ring = false)
    {
        void Shape(float weight)
        {
            if (ring)
            {
                ink.Style = SKPaintStyle.Stroke;
                ink.StrokeWidth = weight;
                canvas.DrawCircle(0, 0, (width - stroke) / 2, ink);
                ink.Style = SKPaintStyle.Fill;
            }
            else canvas.DrawRoundRect(SKRect.Create(x, y - weight / 2, width, weight), weight / 2, weight / 2, ink);
        }
        if (host.Prefs.Glow)
        {
            float halo = opacity * (float)GlyphGlow.HaloOpacity(level, ring ? .6 : .45, hot ? 1 : 0);
            for (int i = 0; i < ringTints.Length; i++)
            {
                var c = palette.Tint(i / (double)(ringTints.Length - 1), glowSeconds, glowLevel, true);
                ringTints[i] = new(c.R, c.G, c.B, c.A);
            }
            using (var wash = SKShader.CreateLinearGradient(new(x, 0), new(x + width, 0), ringTints, SKShaderTileMode.Clamp))
            {
                ink.Shader = wash;
                ink.Color = Alpha(SKColors.White, halo * (float)SungGlow.RingOpacity);
                ink.MaskFilter = Blur(SungGlow.FarRadius(glowLevel) / 3);
                Shape(5);
                ink.MaskFilter = Blur(SungGlow.NearRadius(glowLevel) / 3);
                Shape(3);
                ink.Shader = null;
            }
            if (ring)
            {
                var pulse = GlyphGlow.At(level, true, beat);
                ink.Color = Alpha(accent, halo * (float)pulse.Opacity + (hot ? .15f : 0));
                ink.MaskFilter = Blur(pulse.Radius / 3);
            }
            else LineShadow(opacity * InkOpacity(hot));
            Shape(stroke);
            ink.MaskFilter = null;
        }
        ink.Color = Alpha(accent, InkOpacity(hot) * opacity);
        if (ring)
        {
            ink.StrokeWidth=stroke;
            outline.Draw(canvas,ink,(width-stroke)/2);
        }
        else Shape(stroke);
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
        if (hover is < Target.Share or > Target.Repeat or Target.Progress || pressed != Target.None || now - hoverSince < .55)
        {
            tip?.Hide();
            return;
        }
        var b = Buttons.First(b => b.Button == hover);
        var name = hover switch
        {
            Target.Share => "share", Target.Shuffle => "shuffle", Target.Previous => "previous",
            Target.Play => Playing ? "pause" : "play", Target.Next => "next",
            _ => Repeat switch { RepeatMode.List => "repeatAll", RepeatMode.Track => "repeatOne", _ => "repeatOff" }
        };
        var (x, y) = FramePosition;
        tip ??= new(Handle);
        tip.Show(L.S(name), x + (int)(b.X * Scale * fit), y + (int)((playerY + b.Y - 21) * Scale * fit),
            monitor.Work.Left, monitor.Work.Right);
        tip.Advance();
    }
}
