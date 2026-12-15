using TaskbarLyrics;
using SkiaSharp;

internal static class CoverageChecks
{
    internal static void Run()
    {
        ControlGlowChecks.Run();
        CheckMovingHue();
        CheckLyricEntrance();
        CheckLyricSweep();
        CheckDissolve();
        using var paint=new SKPaint { IsAntialias=true,Color=SKColors.White,StrokeWidth=1.25f };
        using var outline=new SmoothOutline();
        using var ink=new SmoothInk();
        using var face=SKTypeface.FromFamilyName("Segoe UI");
        foreach(float scale in new[] {1f,1.25f,1.5f,1.75f,2f,2.25f,3f})
        {
            CheckLyricGlow(scale, face);
            using var bm=new SKBitmap(128,128);
            using var c=new SKCanvas(bm);
            c.Clear(SKColors.Transparent);
            c.Translate(64,64);
            c.Scale(scale);
            const float radius=6.875f;
            outline.Draw(c,paint,radius);
            c.Flush();
            var pixels=bm.Pixels;
            double area=pixels.Sum(p=>p.Alpha/255.0);
            double expected=Math.Tau*radius*paint.StrokeWidth*scale*scale;
            if (Math.Abs(area-expected)>.05*expected || pixels.Count(p=>p.Alpha is >0 and <255)<30)
                throw new Exception($"Stroke coverage at {scale}: {area} vs {expected}");
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12,4,paint,scale);
            c.Flush();
            var first=bm.Pixels;
            if (first.Count(p=>p.Alpha is >0 and <255)<24) throw new Exception("Missing type coverage");
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12,4,paint,scale);
            c.Flush();
            if(!first.AsSpan().SequenceEqual(bm.Pixels))throw new Exception("Glyph cache changed pixels");
            // Both origins share a raster phase. Fractional layout must not
            // introduce a second filter pass over that cached image.
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12+.1f/scale,4+.1f/scale,paint,scale);
            c.Flush();
            if(!first.AsSpan().SequenceEqual(bm.Pixels))throw new Exception($"Double filtering at {scale}");
            c.Clear(SKColors.Transparent);
            using var gradient=SKShader.CreateLinearGradient(new(-18,0),new(18,0),
                [SKColors.Red,SKColors.Red,SKColors.Blue,SKColors.Blue],[0f,.49f,.51f,1f],SKShaderTileMode.Clamp);
            paint.Shader=gradient;
            ink.Draw(c,"H-Н—H",face,12,-18,4,paint,scale);
            c.Flush();
            int left=0,right=0,wrong=0;
            for(int y=0;y<128;y++) for(int x=0;x<128;x++)
            {
                var p=bm.GetPixel(x,y);
                if(p.Alpha<32 || Math.Abs(x-64)<2)continue;
                if((x<64)!=(p.Red>p.Blue))wrong++;
                else if(x<64)left++;else right++;
            }
            if(left==0 || right==0 || wrong>0)
                throw new Exception($"Fill coordinates at {scale}: {left} red, {right} blue, {wrong} misplaced");
            paint.Shader=null;
            using var mask=new LyricMask("A-Я — Halo",face,15,scale,110*scale,true);
            c.Clear(SKColors.Transparent);
            c.ResetMatrix();
            mask.Draw(c,0,64,paint);
            c.Flush();
            if (bm.Pixels.Count(p=>p.Alpha is >0 and <255)<36) throw new Exception("Missing widget coverage");
            using var active=new LyricMask("A-Я—H",face,12,scale,120*scale,true);
            foreach (bool individual in new[]{false,true})
            {
                c.Clear(SKColors.Transparent);
                c.Translate(64,64);
                paint.Shader=gradient;
                if(individual) active.Letters(c,-18,0,paint,paint,1150,false,1);
                else active.Draw(c,-18,0,paint);
                paint.Shader=null;
                c.ResetMatrix();
                c.Flush();
                int before=0,after=0;
                for(int y=0;y<128;y++) for(int x=0;x<128;x++)
                {
                    var p=bm.GetPixel(x,y);
                    if(p.Alpha<32 || Math.Abs(x-64)<2)continue;
                    if ((x<64)!=(p.Red>p.Blue)) throw new Exception($"Widget fill at {x}, scale {scale}, atlas {individual}");
                    if(x<64)before++;else after++;
                }
                if (before==0 || after==0) throw new Exception("Both sides of the gradient must be visible");
            }
        }
        Console.WriteLine("OK native ring area, grayscale type, cached glyphs, lyric masks and glow falloff at 100–300% DPI");
    }

    static unsafe void CheckDissolve()
    {
        // A four-second rest at 240 Hz must cross small blur radii without
        // snapping a whole stroke from sharp to blurred in one frame.
        const float scale = 1.25f;
        using var mask = SmoothInk.Alpha(44, 24);
        mask.Erase(SKColors.Transparent);
        using (var ink = new SKPaint { Color = SKColors.White })
        using (var c = new SKCanvas(mask))
        {
            c.DrawRect(5, 5, 2, 14, ink);
            c.DrawRect(17, 7, 13, 3, ink);
        }
        using var dissolve = new LyricDissolve(mask, scale);
        using var bitmap = new SKBitmap(96, 60, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        var previous = new byte[bitmap.Width * bitmap.Height];
        int peak = 0;
        for (int i = 0; i <= 960; i++)
        {
            float t = (float)(.5 - .5 * Math.Cos(Math.PI * i / 960));
            canvas.Clear(SKColors.Transparent);
            canvas.Save();
            canvas.Translate(24, 30 - 3.6f * scale * t);
            canvas.Scale(1 - .03f * t);
            dissolve.Draw(canvas, 0, 0, 6 * scale * t, SKColors.White, 1 - t);
            canvas.Restore();
            canvas.Flush();
            byte* pixels = (byte*)bitmap.GetPixels();
            for (int p = 0; p < previous.Length; p++)
            {
                byte alpha = pixels[4 * p + 3];
                if (i > 0) peak = Math.Max(peak, Math.Abs(alpha - previous[p]));
                previous[p] = alpha;
            }
            if (i == 0 && previous[30 * bitmap.Width + 29] != 255)
                throw new Exception("Dissolve changed the initial stroke");
        }
        if (peak > 6 || previous.Any(a => a != 0))
            throw new Exception($"Discontinuous lyric dissolve, peak alpha change {peak}");
        Console.WriteLine($"OK continuous taskbar dissolve at 240 Hz, peak alpha change {peak}");
    }

    static void CheckLyricSweep()
    {
        foreach (var marker in new[] { "♪", "♩ ♬", "♫", "🎵️ 🎶" })
            if (!LyricSweep.IsNote(marker)) throw new Exception("Missed instrumental cue " + marker);
        foreach (var phrase in new[] { "", " ", "♪ la", "la ♪", "💚", "♪ 💚" })
            if (LyricSweep.IsNote(phrase)) throw new Exception("Unexpected instrumental cue " + phrase);
        var colors = new SKColor[4];
        var stops = new float[4];
        using var bitmap = new SKBitmap(400, 4);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint();
        foreach (double duration in new[] { .35, .7, 2, 4, 8, 12 })
        {
            var sweep = LyricSweep.At(.8 * duration, duration);
            var later = LyricSweep.At(.9 * duration, duration);
            if (Math.Abs(sweep.End - 1.06 * .12) > .00001 ||
                Math.Abs(later.End - sweep.End - .106) > .00001 ||
                LyricSweep.At(.67 * duration, duration).End != 0 ||
                LyricSweep.At(.69 * duration, duration).End <= 0 ||
                LyricSweep.At(2 * duration, duration).Start < 1)
                throw new Exception("Fade must follow the same fraction and speed as the fill at every tempo");
            double next = 1.1 * duration;
            foreach (double following in new[] { .35, duration, 12 })
            {
                double tail = Math.Min(.45 * duration, .36 * following);
                var middle = LyricSweep.At(next + .5 * tail, duration, next, following);
                if (LyricSweep.At(next, duration, next, following).Release != 0 ||
                    Math.Abs(middle.Release - .5f) > .0001 ||
                    middle.Part(180, 90, 270, 1).Fade.Release != middle.Release ||
                    LyricSweep.At(next + tail + .001, duration, next, following).Start < 1)
                    throw new Exception("Previous lyric must release smoothly, including across tempo changes");
            }
        }
        if (LyricSweep.At(0, 0).Start < 1 || LyricSweep.At(1, 1, 1, 0).Start < 1)
            throw new Exception("Coincident cues must not leave the previous line colored");
        void Draw(LyricSweep sweep, float progress, int width, int y)
        {
            using var shader = sweep.Shader(0, width, progress, SKColors.White, SKColors.Red,
                SKColors.Blue, colors, stops);
            paint.Shader = shader;
            canvas.DrawRect(0, y, width, 1, paint);
            paint.Shader = null;
        }
        Draw(LyricSweep.At(7.36, 8), .92f, 400, 0);
        Draw(LyricSweep.At(9.6, 8), 1, 400, 3);
        var wrapped = LyricSweep.At(5.3, 4);
        if (wrapped.Softness != .38f)
            throw new Exception("Incorrect fade softness");
        Draw(wrapped.Part(0, 200, 400, 1).Fade, 1, 200, 1);
        Draw(wrapped.Part(200, 200, 400, 1).Fade, 1, 200, 2);
        canvas.Flush();
        if (bitmap.GetPixel(10, 0).Green is < 140 or > 170 || bitmap.GetPixel(10, 3) != SKColors.White ||
            bitmap.GetPixel(205, 0) != SKColors.Red ||
            bitmap.GetPixel(399, 0) != SKColors.Blue ||
            Math.Abs(bitmap.GetPixel(199, 1).Green - bitmap.GetPixel(0, 2).Green) > 6)
            throw new Exception($"Fade colors {bitmap.GetPixel(10, 0)}, {bitmap.GetPixel(205, 0)}, " +
                $"{bitmap.GetPixel(399, 0)}. Wrap {bitmap.GetPixel(199, 1)} -> {bitmap.GetPixel(0, 2)}");
        const float start = 281.2f, width = 91.222f, total = start + width;
        var neutral = new LyricSweep(1, 0);
        foreach (float progress in new[] { 0f, .5f, 1f })
        {
            var part = neutral.Part(start, width, total, progress);
            if (part.Fade.Start < 1 || part.Progress != 1)
                throw new Exception("Neutral wrapped text must never select an accent shader");
        }
        var active = default(LyricSweep);
        if (active.Part(start, width, total, 1).Progress != 1 ||
            active.Part(start, width, total, .5f).Progress != 0 ||
            Math.Abs(active.Part(start, width, total, (start + width / 2) / total).Progress - .5f) > .00001)
            throw new Exception("Wrapped lyric fill must remain continuous at fractional widths");
        Console.WriteLine("OK flyout decay speed, fill overlap, wrapped fade continuity and neutral text");
    }

    static void CheckLyricEntrance()
    {
        foreach (bool rise in new[] { false, true })
        {
            var single = new LyricEntrance(320, 24, false);
            float step = (rise ? .7f : .5f) / 24;
            if (single.Sample(320, 80, 85, 7, rise) != (.25f, 7 * step))
                throw new Exception("Original single-line timing changed");
            var block = new LyricEntrance(320, 24, true);
            foreach (int x in new[] { -30, 0, 30 })
            {
                var upper = block.Sample(320, 155 + x, 160 + x, 11, rise);
                var lower = block.Sample(80, 36 + x, 40 + x, 1, rise);
                if (upper != lower || lower.Delay <= 0 || lower.Delay >= 23 * step)
                    throw new Exception("Wrapped lyric restarted its entrance at the second margin");
            }
        }
        Console.WriteLine("OK original single-line timing and one horizontal wave across centred wraps");
    }

    static void CheckMovingHue()
    {
        // Isolate one lit column. Its colour must travel with the light
        // through a gap, even beyond the moving brush's transparent stop.
        var palette = new SungGlow
        {
            Accent = System.Windows.Media.Colors.Red,
            Secondary = System.Windows.Media.Colors.Blue
        };
        const int width = 80, stroke = 36;
        using var mask = SmoothInk.Alpha(width, 24);
        mask.Erase(SKColors.Transparent);
        using (var c = new SKCanvas(mask))
        using (var white = new SKPaint { Color = SKColors.White })
            c.DrawRect(stroke, 0, 1, mask.Height, white);
        using var glow = new LyricGlow(mask, 1);
        using var bitmap = new SKBitmap(128, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        var brush = SungGlow.NewBrush();
        foreach (double time in new[] { 0, .8, 1.6, 2.4 })
        foreach (double fill in new[] { .46, .55, .81, 1 })
        {
            palette.Paint(brush, fill, time, 1);
            var stops = brush.GradientStops;
            double u = (stroke + .5) / width;
            int k = 1;
            while (stops[k].Offset < u) k++;
            var lo = stops[k - 1];
            var hi = stops[k];
            double t = (u - lo.Offset) / (hi.Offset - lo.Offset);
            double expected = (lo.Color.R + t * (hi.Color.R - lo.Color.R)) / 255;
            canvas.Clear(SKColors.Transparent);
            glow.Draw(canvas, 24, 32, 1, 0, width, palette, fill, time, 1, .5);
            canvas.Flush();
            var bytes = bitmap.Bytes;
            foreach (int side in new[] { -1, 1 })
            {
                int alpha = 0, red = 0;
                for (int y = 18; y < 46; y++)
                for (int dx = 4; dx <= 9; dx++)
                {
                    int p = y * bitmap.RowBytes + (24 + stroke + side * dx) * 4;
                    if (bytes[p] > bytes[p + 3] || bytes[p + 2] > bytes[p + 3])
                        throw new Exception("Invalid premultiplied halo");
                    alpha += bytes[p + 3];
                    red += bytes[p + 2];
                }
                if (alpha == 0 || Math.Abs((double)red / alpha - expected) > .04)
                    throw new Exception($"Moving halo at {fill}/{time}/{side}: {red}/{alpha}, expected {expected}");
            }
        }
        Console.WriteLine("OK moving WPF lyric gradient carried through both sides of the blurred stroke");
    }

    static void CheckLyricGlow(float scale, SKTypeface face)
    {
        int w = (int)(256 * scale), h = (int)(48 * scale);
        using var bitmap = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bitmap);
        var palette = new SungGlow
        {
            Accent = System.Windows.Media.Colors.HotPink,
            Secondary = System.Windows.Media.Colors.Plum
        };
        using var line = new LyricMask("Проверка — Halo", face, 23, scale, w, false);
        foreach (int shift in new[] { -8, 0, 8 })
        {
            SKColor[] Paint(double fill, double level)
            {
                canvas.Clear(SKColors.Transparent);
                line.DrawGlow(canvas, 0, h / 2 + MathF.Round(shift * scale), scale, palette, fill, 1, level, .5);
                canvas.Flush();
                return bitmap.Pixels;
            }
            var partial = Paint(.4, .25);
            var full = Paint(1, 1);
            if (full.Take(w).Concat(full.TakeLast(w)).Any(p => p.Alpha != 0) ||
                full.Where((_, i) => i % w == 0 || i % w == w - 1).Any(p => p.Alpha != 0))
                throw new Exception($"Glow clipped at {scale}, offset {shift}");
            if (!full.Any(p => p.Alpha > 10) || !full.Any(p => p.Alpha == 1))
                throw new Exception("Missing glow core or faint falloff");
            if (!partial.AsSpan().SequenceEqual(Paint(.4, .25)))
                throw new Exception("Glow noise moved or previous beat leaked into a quiet frame");
        }
        // A uniform strip at low opacity must spread fractional coverage
        // across pixels rather than quantizing each entire row as one band.
        using var strip = SmoothInk.Alpha(w, 2);
        strip.Erase(SKColors.White);
        using var glow = new LyricGlow(strip, scale);
        canvas.Clear(SKColors.Transparent);
        glow.Draw(canvas, 0, h / 2, scale, 0, w, palette, 1, 1, 1, .02);
        canvas.Flush();
        var result = bitmap.Pixels;
        if (!Enumerable.Range(0, h).Any(y =>
        {
            int dots = result.Skip(y * w + w / 4).Take(w / 2).Count(p => p.Alpha == 1);
            return dots > w / 16 && dots < w / 3;
        })) throw new Exception($"No sub-byte coverage at {scale}");
        SKColor[] Front(float fresh)
        {
            canvas.Clear(SKColors.Transparent);
            glow.Draw(canvas, 0, h / 2, scale, 0, w, palette, .7, 1, 1, .5, fresh, 60 * scale);
            canvas.Flush();
            return bitmap.Pixels;
        }
        var settled = Front(0);
        // A second line may overwrite all shared scanlines between draws,
        // even at a different width and with a different blur radius.
        using (var other = SmoothInk.Alpha(w + 9, 8))
        {
            other.Erase(SKColors.White);
            using var adjacent = new LyricGlow(other, scale);
            adjacent.Draw(canvas, 0, h / 2, scale, 0, w + 9, palette, 1, 0, .1, 1);
        }
        if (!settled.AsSpan().SequenceEqual(Front(0)))
            throw new Exception($"Previous line leaked into glow rows at {scale}");
        var fresh = Front(1);
        int edge = (int)(.682 * w);
        long baseLight = 0, lit = 0;
        for (int i = 0; i < fresh.Length; i++)
        {
            int x = i % w;
            if (x < edge - 90 * scale && fresh[i] != settled[i])
                throw new Exception($"Fresh glow changed earlier letters at {scale}");
            if (x > edge + 46 * scale && fresh[i].Alpha != 0)
                throw new Exception($"Light leaked ahead of the fill at {scale}");
            if (x > edge - 16 * scale && x <= edge)
            {
                baseLight += settled[i].Alpha;
                lit += fresh[i].Alpha;
            }
        }
        if (lit < 2 * baseLight || baseLight == 0 || !settled.AsSpan().SequenceEqual(Front(0)))
            throw new Exception($"Fresh glow strength or decay at {scale}");

        SKColor[] Caption(double time)
        {
            canvas.Clear(SKColors.Transparent);
            glow.Draw(canvas, 0, h / 2, scale, 0, w, palette, 1, time, 1, .5,
                trail: 60 * scale, captionFocus: LyricGlow.CaptionFocus(.42 + time));
            canvas.Flush();
            return bitmap.Pixels;
        }
        var left = Caption(0);
        var right = Caption(3.2);
        long Weight(SKColor[] frame, bool start) =>
            frame.Where((_, i) => start ? i % w < w / 4 : i % w >= w * 3 / 4).Sum(p => (long)p.Alpha);
        if (Weight(left, true) <= Weight(right, true) || Weight(right, false) <= Weight(left, false) ||
            !left.AsSpan().SequenceEqual(Caption(6.4)) || !Caption(1.6).AsSpan().SequenceEqual(Caption(4.8)) ||
            !settled.AsSpan().SequenceEqual(Front(0)))
            throw new Exception($"Title haze did not reverse cleanly or leaked into the lyric at {scale}");

        // A two-part lyric has one moving highlight. After the wrap the
        // first part releases its last letters while the next part lights up.
        SKColor[] Wrapped(double fill, int part, float boost)
        {
            canvas.Clear(SKColors.Transparent);
            glow.Draw(canvas, 0, h / 2, scale, 0, w, palette, fill, 1, 1, .5,
                boost, LyricGlow.Trail(21 * scale), 2 * w, part * w);
            canvas.Flush();
            return bitmap.Pixels;
        }
        int Extra(double fill, int part) => Wrapped(fill, part, 1).Sum(p => p.Alpha)
            - Wrapped(fill, part, 0).Sum(p => p.Alpha);
        int atWrap = Extra(.5, 0), justPast = Extra(.56, 0);
        if (atWrap <= justPast || justPast <= 0 || Extra(.7, 0) != 0 || Extra(.7, 1) <= 0 ||
            Wrapped(.5, 1, 1).Any(p => p.Alpha != 0))
            throw new Exception($"Glow restarted or hung at a wrap at {scale}");
        if (LyricGlow.Freshness(-1) != 1 || LyricGlow.Freshness(.45) != 0 ||
            Math.Abs(LyricGlow.Freshness(.225) - .5) > .001)
            throw new Exception("Fresh glow did not settle with the playback clock");
    }
}
