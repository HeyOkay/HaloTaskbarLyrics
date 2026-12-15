using TaskbarLyrics;
using HaloBattery.Core.Presentation;
using HaloBattery.Host.Surfaces;
using RectPx = HaloBattery.Host.Surfaces.NativeSurfaceInterop.RECT;
internal static class LayoutChecks
{
    sealed class FrameTimer(Action callback) : NativeAnimationClock.IOneShot
    {
        internal bool Armed;
        public void Arm(TimeSpan delay) => Armed = true;
        internal void Fire() { Armed = false; callback(); }
        public void Dispose() => Armed = false;
    }

    static void CheckBatteryFollow()
    {
        foreach (uint dpi in new uint[] { 96, 120, 144, 192 })
        foreach (int hz in new[] { 60, 120, 144, 240 })
        {
            int Px(int dip) => (int)Math.Round(dip * dpi / 96d);
            var work = new PopupWorkArea(-Px(1920), 0, Px(1920), Px(1032));
            var slide = new BatterySlide();
            slide.Advance(Px(37), 0, false);
            NativeSurfaceLayerPosition[] Layers(int center)
            {
                var p = TrayPopupPlacement.AtEdge(center, Px(1056), Px(380), Px(510),
                    work, TrayTaskbarEdge.Bottom, dpi);
                int expected = Math.Min(center, -Px(12) - (p.Width + 1) / 2);
                if (p.X + p.Width / 2 != expected) throw new Exception("Card lost the ring or tray inset");
                return [new(1, new(p.X, p.Y + Px(12), p.X + p.Width, p.Y + p.Height)),
                        new(2, new(p.X, p.Y, p.X + p.Width, p.Y + p.Height))];
            }
            int Center() => -Px(150) - slide.Position;
            var prior = Layers(Center());
            for (int i = 0; i <= hz / 2; i++)
            {
                double ms = 1000d * i / hz;
                slide.Advance(Px(ms < 200 ? 74 : 37), ms, true);
                var current = Layers(Center());
                if (!NativeSurfaceWindowBatch.IsTranslation(prior, current))
                    throw new Exception("Battery motion must preserve glass and content geometry");
                prior = current;
            }
        }
        Console.WriteLine("OK HaloBattery flyout layers follow the ring through edge clamping at 60-240 Hz");
    }

    static void CheckSlide()
    {
        CheckBatteryFollow();
        NativeSurfaceLayerPosition[] layers = [new(1,new(15,727,490,1365)),new(2,new(15,1188,490,1365))];
        NativeSurfaceLayerPosition[] moved = [new(1,new(15,737,490,1375)),new(2,new(15,1198,490,1375))];
        if (!NativeSurfaceWindowBatch.IsTranslation(layers,moved) ||
            NativeSurfaceWindowBatch.IsTranslation(layers,[new(1,new(15,1137,490,1375)),moved[1]]) ||
            NativeSurfaceWindowBatch.IsTranslation(layers,[moved[0],layers[1]]) ||
            NativeSurfaceWindowBatch.IsTranslation(layers,[moved[0],new(3,moved[1].Bounds)]))
            throw new Exception("Invalid move-only batch");

        FrameTimer? timer = null;
        Queue<Action> queue = new();
        int frames = 0;
        using var clock = new NativeAnimationClock(queue.Enqueue, () =>
        {
            if (timer?.Armed != true) throw new Exception("Next wake must overlap presentation");
            frames++;
            timer.Fire();
        }, cb => timer = new FrameTimer(cb)) { OverlapPresentation = true };
        clock.Begin(240);
        clock.ScheduleNext();
        timer!.Fire();
        queue.Dequeue()();
        if (queue.Count != 1 || clock.PendingFrames != 1) throw new Exception("Expected exactly one queued wake");
        clock.Stop();
        queue.Dequeue()();
        if (frames != 1 || clock.PendingFrames != 0) throw new Exception("Retired frame after close");
        Console.WriteLine("OK flyout slide, resize fallback and cancellation with a pending wake");
    }

    static int[] RingLight(double level, double visibility, GlyphGlow response)
    {
        var root = new System.Windows.Media.DrawingVisual();
        double wash = visibility * SungGlow.RingOpacity * SungGlow.RingAlpha(level) / 255;
        void Layer(double radius, double thickness, double blur, double alpha)
        {
            var visual = new System.Windows.Media.DrawingVisual { Effect = SungGlow.Blur(blur), Opacity = alpha };
            using (var dc = visual.RenderOpen())
                dc.DrawEllipse(null, new System.Windows.Media.Pen(System.Windows.Media.Brushes.Green, thickness),
                    new System.Windows.Point(32, 32), radius, radius);
            root.Children.Add(visual);
        }
        Layer(8, 5, SungGlow.FarRadius(level), wash);
        Layer(7.5, 3, SungGlow.NearRadius(level), wash);
        Layer((15 - GlyphGlow.Stroke) / 2, GlyphGlow.Stroke, response.Radius, visibility * response.Opacity);
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        image.Render(root);
        int[] pixels = new int[64 * 64];
        image.CopyPixels(pixels, 64 * 4, 0);
        return pixels.Select(p => (p >> 8) & 255).ToArray();
    }

    public static void Run()
    {
        static void Assert(bool condition, string message) { if(!condition) throw new Exception(message); }
        int count=0;
        CheckSlide();
        LyricGradientChecks.Run();
        double strokePixels = GlyphGlow.Stroke * 1.25;
        double coverage = strokePixels * GlyphGlow.InkOpacity;
        Assert(GlyphGlow.RingInkOpacity(true) < GlyphGlow.InkOpacity && GlyphGlow.RingInkOpacity(false) == 1,
            "Compensate light-bar ring ink without dimming a dark theme");
        foreach (bool light in new[] { true, false })
        {
            Assert(GlyphGlow.TaskbarInk(0, light) == GlyphGlow.InkOpacity, "Idle ring matches Start");
            Assert(GlyphGlow.TaskbarInk(.6, light) == GlyphGlow.RingInkOpacity(light), "Keep active ink");
        }
        Assert(strokePixels is > 1.5 and < 1.7 && coverage > strokePixels * .9 && coverage < strokePixels &&
            GlyphGlow.At(1, false) == default, "Regular text weight at 125%, optional light");
        var quiet = GlyphGlow.At(0, true);
        var steady = GlyphGlow.At(.5, true);
        var peak = GlyphGlow.At(.5, true, 1);
        Assert(quiet.Opacity == .28 && steady.Opacity < .5 && peak.Opacity >= .8 &&
            peak.Radius == steady.Radius && GlyphGlow.At(1, true, 1).Opacity <= 1 &&
            GlyphGlow.At(1, false, 1) == default, "Boost only the enabled glow on an attack");
        Assert(GlyphGlow.At(0, true, 1).Opacity > steady.Opacity && GlyphGlow.At(1, true, 1).Radius == 8.5,
            "Ring reacts to a beat without waiting for a lyric or sustained level");
        Console.WriteLine("OK ring and Start stroke, quiet baseline and stronger beat response");
        var sung = new SungGlow { Accent = System.Windows.Media.Colors.Green, Secondary = System.Windows.Media.Colors.Teal };
        var panelBrush = SungGlow.NewBrush();
        foreach (double progress in new[] { 0d, .06, .25, .75, 1d })
        foreach (double level in new[] { 0d, .15, .6, 1d })
        {
            sung.Update(progress, 2.4, level);
            var stops = sung.Text.GradientStops;
            var edgeColor = stops[^3].Color;
            Assert(edgeColor.A > 0 && stops[^2].Color.A == 0, "Sung lyric feather");
            var ring = sung.Ring.GradientStops;
            Assert(ring[^3].Offset == 1 && ring[0].Color != ring[3].Color, "Moving full-width ring gradient");
            Assert(ring.All(stop => stop.Color.A == ring[0].Color.A) && SungGlow.RingOpacity < SungGlow.Opacity,
                "Even, softer ring wash including the right edge");
            Assert(ring.Max(stop => stop.Color.B) - ring.Min(stop => stop.Color.B) <= 47,
                "Limit hue differences around the ring");
            Assert(sung.Near.Radius == 4 + 4 * level && sung.Far.Radius == 11 + 13 * level, "Lyric light layers");
            sung.Paint(panelBrush, 1 - progress, 3.6, level);
            Assert(edgeColor == stops[^3].Color, "Flyout cannot override lyric tint");
        }
        var oldRing = sung.Ring.GradientStops[0].Color;
        var oldText = sung.Text.GradientStops[0].Color;
        sung.Update(null, 3.2, 1);
        Assert(sung.Ring.GradientStops[0].Color != oldRing && sung.Text.GradientStops[0].Color == oldText,
            "Ring colour keeps moving between lines without changing outgoing text");
        Console.WriteLine("OK moving ring and lyric gradients, both blur layers and independent flyout");
        using (var wash = new StartWash(sung))
        using (var bitmap = new SkiaSharp.SKBitmap(64, 64))
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            var black = SkiaSharp.SKColors.Black;
            wash.LoadMasks();
            var green = SkiaSharp.SKColors.Green;
            canvas.Save();
            canvas.Translate(32, 32);
            canvas.Scale(1.25f);
            canvas.Clear(black);
            Assert(wash.Update(.15, 0) && !wash.Update(.15, 0), "No repeated idle redraw");
            wash.Draw(canvas, .45, quiet, green);
            var idle = bitmap.GetPixel(41, 32);
            foreach (byte a in new byte[] { 255, 170, 80, 16 })
            {
                canvas.Clear(new SkiaSharp.SKColor(40, 30, 40, a));
                var pre = bitmap.GetPixel(54, 32);
                wash.Draw(canvas, .45, quiet, green);
                Assert(bitmap.GetPixel(54, 32) == pre && bitmap.GetPixel(50, 45) == pre &&
                    bitmap.GetPixel(48, 48) == pre, "No rectangular tint on the feathered taskbar");
            }
            canvas.Clear(black);
            wash.Update(1, .7);
            wash.Draw(canvas, 1, peak, green);
            var lit = bitmap.GetPixel(41, 32);
            Assert(idle.Green > 0 && lit.Green > idle.Green && lit.Green > lit.Red &&
                bitmap.GetPixel(47, 32).Green > 0, "Start outer light reacts to beats");
            canvas.Restore();
            canvas.Save();
            canvas.Translate(32, 32);
            for (int i = 0; i <= 16; i++)
            {
                double level = i / 16d;
                canvas.Clear(black);
                var response = GlyphGlow.At(level, true, level);
                wash.Update(level, i);
                double visibility = GlyphGlow.HaloOpacity(level, .45);
                wash.Draw(canvas, visibility, response, green);
                var button = bitmap.Pixels.Select(p => (int)p.Green).ToArray();
                var ring = RingLight(level, visibility, response);
                static int[] Outer(int[] values) => Enumerable.Range(8, 12).Select(x => values[32 * 64 + 32 + x]).ToArray();
                var edge = Outer(button);
                var reference = Outer(ring);
                Assert(edge.Sum() <= reference.Sum() && edge.Sum() >= reference.Sum() / 2 &&
                    edge.Zip(reference).All(pair => pair.First <= pair.Second + 1),
                    $"Outer light compared to WPF ring at level {i}");
            }
            Console.WriteLine("OK external Start halo compared with WPF ring at 17 audio levels");
            canvas.Restore();
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
            {
                canvas.Save();
                canvas.Translate(32, 32);
                canvas.Scale(scale);
                canvas.Clear(black);
                wash.Draw(canvas, 1, GlyphGlow.At(1, true, 1), green);
                int gap = (int)(3.375 * scale);
                byte center = bitmap.GetPixel(32, 32).Green;
                byte vertical = bitmap.GetPixel(32, 32 + gap).Green;
                byte horizontal = bitmap.GetPixel(32 + gap, 32).Green;
                Assert(vertical > 0 && horizontal > 0 && Math.Abs(center - vertical) < 3 &&
                    Math.Abs(center - horizontal) < 3, "Both dividers glow without brightening the crossing");
                foreach (int y in new[] { -gap - 1, gap })
                foreach (int x in new[] { -gap - 1, gap })
                {
                    int pane = bitmap.GetPixel(32+x, 32+y).Green;
                    Assert(pane * 2 > vertical && pane < vertical * .85, "Bright pane centres retain divider contrast");
                }
                if (scale == 1.25f)
                {
                    // Across the visible part of a pane, the falloff starts at
                    // the divider. There must be no second edge near the centre.
                    int LightAt(int x) => bitmap.GetPixel(32 + x, 32 + gap).Green;
                    Assert(LightAt(1) > LightAt(2) && LightAt(2) >= LightAt(3) &&
                        LightAt(2) - LightAt(3) <= LightAt(1) - LightAt(2) + 1 &&
                        LightAt(3) - LightAt(4) <= 3, "No inset square at 125%");
                }
                Assert(bitmap.GetPixel(32 + (int)(6 * scale), 32 + (int)(6 * scale)).Green > 0,
                    "Light follows rounded corners");
                canvas.Clear();
                wash.Draw(canvas, 1, peak, green);
                Assert(bitmap.GetPixel(32 + (int)(8 * scale), 32).Alpha == 0, "Preserve material mask");
                canvas.Restore();
            }
            wash.ResetPalette();
            Assert(wash.Update(1, .7), "Refresh palette on theme change");
        }
        Console.WriteLine("OK Start wash rendering, idle ink and cached colours");
        foreach (bool light in new[] { true, false })
        {
            var controls = new FlyoutAccent(sung.Accent, sung.Secondary, light);
            controls.Progress.Width = 127.5;
            controls.Update(1, .5, .6, 1, true, false);
            var bounds = new System.Windows.Size(380, 40);
            controls.Ring.Measure(bounds);
            controls.Progress.Measure(bounds);
            Assert(controls.Ring.DesiredSize == new System.Windows.Size(32, 32) &&
                controls.Progress.DesiredSize.Width == 127.5 && !controls.Progress.IsHitTestVisible &&
                !controls.Ring.IsHitTestVisible, "Glow stays outside hit testing and sizing");
            Assert(controls.Line.Opacity == peak.Opacity && controls.Icon.Opacity < peak.Opacity &&
                controls.Line.BlurRadius == peak.Radius, "Control beats follow widget");
            Assert(controls.Ring.Opacity == 1 && GlyphGlow.HaloOpacity(.5, .45) == 1,
                "Keep playback brightness");
            controls.Update(2, 1, 1, 1, false, true);
            Assert(controls.Line.Opacity == 0 && controls.Icon.Opacity == 0 &&
                controls.Progress.Visibility == System.Windows.Visibility.Hidden, "No glow when disabled");
            controls.Update(3, 0, 0, 0, true, false);
            Assert(controls.Line.Opacity == quiet.Opacity * .45 && controls.Progress.Visibility == System.Windows.Visibility.Visible,
                "Restore control light on playback");
            double ink = GlyphGlow.RingInkOpacity(light);
            Assert(controls.Ring.Opacity == 1 && controls.Ring.Children[2].Opacity == ink &&
                controls.InkOpacity(false) == ink && controls.Ring.Children[0].Opacity == .60,
                "Resting ink stays at lyric contrast while only the glow softens");
            controls.Update(4, 0, 0, 0, true, true);
            Assert(controls.Ring.Opacity == 1 && controls.InkOpacity(true) == 1 &&
                GlyphGlow.HaloOpacity(0, .45, 1) == 1, "Hover and pressed dot stay bright on pause");
            double previous = 0;
            for (int step = 0; step <= 100; step++)
            {
                double current = GlyphGlow.HaloOpacity(step / 100d, .45);
                Assert(current >= previous && current <= 1, "Smooth ring ramp");
                previous = current;
            }
        }
        Console.WriteLine("OK light and dark flyout controls, layout, beat response and disabled glow");
        var recovery = new FrameRecovery();
        foreach (var hz in new[] { 30, 60, 120, 144, 240, 360 })
        {
            double step = 1000d / hz;
            recovery.Begin(hz);
            Assert(recovery.Tick(40, step * .4, 1) == FrameRecovery.Action.Observe, "No double request after a WPF frame");
            Assert(recovery.Tick(50, step, 1) == FrameRecovery.Action.Request, "Keep clock through startup");
            Assert(recovery.Tick(250, step, 20) == FrameRecovery.Action.Observe, "Probe WPF");
            Assert(recovery.Tick(250 + step, step * 2, 20) == FrameRecovery.Action.Request, "Resume when WPF stalls");
            Assert(recovery.Tick(500, step, 35) == FrameRecovery.Action.Request, "No rapid timer restarts");
            for (int i = 0; i <= 4; i++)
                Assert(recovery.Tick(1300 + step*i, step, 40+i) ==
                    (i == 4 ? FrameRecovery.Action.Stop : FrameRecovery.Action.Observe), "Require independent WPF frames");
        }
        Console.WriteLine("OK frame recovery at 30-360 Hz, stalled and restored WPF");
        using (var panel = new LyricsFlyoutSurface(a=>a(),0,0))
        {
            Assert(panel.AnimationDurationMs == 167 && panel.EntryTranslationDip == 36, "Halo flyout exit and distance");
            Assert(NativeSurfaceMotion.EntryMs == 250, "Halo flyout entry");
            var start = NativeSurfaceMotion.Evaluate(true,false,0);
            var middle = NativeSurfaceMotion.Evaluate(true,false,0.125);
            var exit = NativeSurfaceMotion.Evaluate(false,false,0,middle.Opacity,middle.TranslationDip);
            Assert(start==new NativeSurfaceFrame(0,36) && middle==new NativeSurfaceFrame(.5,18) && middle==exit,"Halo motion and reversal");
        }
        var tops = new double[1001];
        for (int i=1;i<tops.Length;i++) tops[i] = tops[i-1] + (i%13==0 ? 138 : 46);
        for (double offset=0; offset<tops[^1]; offset+=31.75)
        {
            var (first,end) = LyricViewport.Range(tops,offset,356);
            Assert(first>=0 && end<=1000 && end>first && end-first<=25, "bounded lyric work");
            Assert(tops[first]<=offset && tops[end]>=Math.Min(tops[^1],offset+356), "wrapped lyric coverage");
        }
        Console.WriteLine("OK 1000-row lyric viewport and wrapped lines");
        foreach(var work in new RectPx[] { new(0,0,1920,1032), new(-2560,-128,0,1252), new(-1280,-1024,-256,-464), new(0,-1536,2560,-72), new(1920,0,2760,560), new(-450,200,-50,1200) })
        foreach(var edge in Enum.GetValues<TrayTaskbarEdge>())
        foreach(uint dpi in new uint[]{96,120,144,168,192,216,240,288,384})
        foreach(double pos in new[]{0.0,0.12,0.5,0.81,1.0})
        foreach(int hDip in new[]{152,256,388,520})
        {
            int x = (int)Math.Round(work.Left + pos * work.Width), y = (int)Math.Round(work.Top + pos * work.Height);
            var a = new FlyoutAnchor(x,y,dpi,edge,work);
            int gap=(int)Math.Round(12*a.Scale,MidpointRounding.AwayFromZero);
            double fit=a.Fit(380,520);
            Assert(fit>0 && fit<=1, "Fit outside range");
            int w=(int)Math.Round(380*fit*a.Scale), h=(int)Math.Round(hDip*fit*a.Scale);
            var p=a.Place(w,h);
            Assert(p.Width==w&&p.Height==h,"Card clipped");
            Assert(p.Left>=work.Left+gap && p.Top>=work.Top+gap && p.Right<=work.Right-gap && p.Bottom<=work.Bottom-gap,"Escaped monitor or gap");
            Assert(edge switch{TrayTaskbarEdge.Left=>p.Left==work.Left+gap,TrayTaskbarEdge.Top=>p.Top==work.Top+gap,TrayTaskbarEdge.Right=>p.Right==work.Right-gap,_=>p.Bottom==work.Bottom-gap},"Incorrect edge");
            if (pos==0.5) Assert(a.Horizontal? Math.Abs((p.Left+p.Right)/2d-x)<=1 : Math.Abs((p.Top+p.Bottom)/2d-y)<=1, "Off center");
            var initial=NativeSurfaceViewport.Motion(edge,NativeSurfaceMotion.EntryDip,(float)a.Scale);
            var clip=NativeSurfaceViewport.Clip(new RectPx(p.Left+initial.X,p.Top+initial.Y,p.Right+initial.X,p.Bottom+initial.Y),work);
            Assert(clip.Width<=w&&clip.Height<=h&&clip.Width>0&&clip.Height>0,"Invalid motion clip");
            count++;
        }
        Console.WriteLine($"{count} placement, sizing and clipping cases passed.");

        foreach(double scale in new[] {1d, 1.25, 1.5, 1.75, 2, 1.25})
        {
            int slot = (int)Math.Round(44 * scale);
            int leading = TaskbarLayout.LeftSlot(scale);
            int button = WidgetHighlight.ButtonSize((int)(48 * scale), (float)scale);
            Assert(button == (int)(40 * scale), "Standard taskbar button at current DPI");
            var tight = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(button - 1, button + slot), [], button);
            Assert(tight.X == button + slot && tight.Width >= button, "Skip narrow gap for full ring button");
            var only = TaskbarLayout.MeasureLeft(0, button + slot, scale, 420, new(button - 1, button + slot), [], button);
            Assert(only.X == 0 && only.Width == button - 1, "Use a narrower slot only if the strip is full");
            var left = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(900, 900 + slot), []);
            Assert(left.X == 0 && left.Width == (int)Math.Round(420 * scale) && left.Docked, "Former Start slot");
            foreach (int weather in new[] { slot, 3 * slot, 5 * slot })
            {
                var widgets = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(500, 500 + slot),
                    [new(4, weather), new(16, 29), new(500 + slot, 500 + slot*2)]);
                Assert(widgets.X == weather && widgets.X + widgets.Width <= 500, "Avoid Widgets and centered Start");
            }
            var windhawk = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(0, leading), [new(510, 510 + slot)]);
            Assert(windhawk.X == leading && windhawk.X + windhawk.Width <= 510, "Start already on left");
            var crowded = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(100, 100 + slot),
                [new(0, 90), new(100 + slot, 100 + 2 * slot)]);
            Assert(crowded.X == 100 + 2 * slot, "Fall through to next free area");
            var narrow = TaskbarLayout.MeasureLeft(0, 2000, scale, 420, new(leading, leading+slot), []);
            Assert(narrow.X == 0 && narrow.Width == leading, "Keep just the ring in a single free slot");
            int end = (int)Math.Round(880 * scale);
            var normal = TaskbarLayout.Measure(0, 2560, scale, 420, end, 69, slot, 123, null);
            Assert(normal.X + normal.Width == end && normal.Docked && normal.Width == (int)Math.Round(420 * scale), "Dock to icon");
            var full = TaskbarLayout.Measure(0, 2560, scale, 420, end, end - 5, slot, 123, null);
            Assert(full.X + full.Width == end && full.Width == slot, "Crowded strip");
            var manual = TaskbarLayout.Measure(-1920, 0, scale, 420, null, null, slot, -2500, null);
            Assert(manual.X == -1920 && !manual.Docked, "Manual clamp");
            var drag = TaskbarLayout.Measure(0, 2560, scale, 420, end, null, slot, null, 2500);
            Assert(drag.X + drag.Width == 2560 && !drag.Docked, "Drag clamp");
        }
        Console.WriteLine("OK left ring, weather widths, Start alignment and constrained layouts");
        foreach (uint dpi in new uint[] { 96, 120, 144, 168, 192, 288 })
        {
            int Px(int dip) => (int)Math.Round(dip * dpi / 96d, MidpointRounding.AwayFromZero);
            foreach (int pitch in new[] { Px(32), Px(37), Px(44) })
            {
                Assert(BatterySlide.Occupied(pitch, dpi) == pitch, "Single battery has no mask ramp");
                foreach (int devices in new[] { 2, 3, 5 })
                    Assert(BatterySlide.Occupied(devices * pitch + Px(20), dpi) == devices * pitch,
                        "Exclude only HaloBattery's transparent ramp");
            }
        }
        var slide = new BatterySlide();
        slide.Advance(46, 0, false);
        slide.Advance(92, 1, true);
        Assert(slide.Position == 46 && slide.Reserved == 92, "Preserve initial position on expansion");
        for (int i = 1; i <= 21; i++)
        {
            int last = slide.Position;
            slide.Advance(92, 1 + 8 * i, true);
            Assert(slide.Position >= last && slide.Position <= last + 7 && slide.Reserved == 92,
                "Smooth expansion without repeated mask resizes");
        }
        Assert(slide.Position == 92 && !slide.Moving, "Expanded endpoint");
        slide.Advance(46, 200, true);
        slide.Advance(46, 275, true);
        Assert(slide.Position == 69 && slide.Reserved == 92, "Collapse halfway");
        slide.Advance(92, 275, true);
        Assert(slide.Position == 69, "Reverse slide without teleporting");
        slide.Advance(0, 300, false);
        Assert(slide.Position == 0 && slide.Reserved == 0 && !slide.Moving, "Battery exit without animations");
        var fade = new DockFade();
        Assert(fade.Alpha == 255, "Default widget opacity");
        fade.Begin(0);
        fade.Advance(50);
        Assert(fade.Leaving && fade.Alpha == 128, "Fade old position");
        fade.Advance(100);
        Assert(!fade.Leaving && fade.Alpha == 0, "Change anchors at zero opacity");
        fade.Advance(180);
        Assert(fade.Alpha == 128, "Fade new position");
        fade.Begin(180);
        Assert(fade.Alpha == 128 && fade.Leaving, "Rapid position switch preserves opacity");
        fade.Advance(450);
        Assert(!fade.Active && fade.Alpha == 255, "Restore full opacity");
        Console.WriteLine("OK HaloBattery visible cells, reversible slide and dock fade");
        var filter = new AnchorFilter();
        Assert(AnchorFilter.KeepStart(1, 1500), "Keep leftmost Start when Explorer briefly drops its peer");
        Assert(!AnchorFilter.KeepStart(720, 1500), "Do not retain a stale moving click target");
        Assert(AnchorFilter.ConfirmCenteredStart(753, 752), "Keep centered Start when native strip confirms its edge");
        Assert(!AnchorFilter.ConfirmCenteredStart(753, 719) && !AnchorFilter.ConfirmCenteredStart(753, null),
            "Release centered Start when proxy moved or disappeared");
        Assert(!filter.Accept(906, 479, 44, 500, true), "Reject stale DPI transform");
        Assert(filter.Accept(906, 479, 44, 1900), "Allow real relayout outside DPI transition");
        filter.Reset();
        Assert(filter.Accept(785, 813, 55, 1000), "Accept target immediately");
        Assert(!filter.Accept(813, 785, 55, 1400), "Reject stale origin");
        Assert(!filter.Accept(813, 805, 55, 1500), "Reject intermediate");
        Assert(filter.Accept(813, 813, 55, 1570), "Settle");
        Assert(filter.Accept(813, 785, 55, 2000), "Allow new target");
        // Samples from Explorer at 150%: first UIA reports the destination,
        // then the original position (with a transient 65px slot), then motion.
        var strip = new TaskListMotion();
        Assert(!strip.Observe(719, null, 719, 66, 0), "Initial layout");
        int sampleX = 719;
        void Replay(int target, (int ms, int raw, int width)[] samples)
        {
            int previous = sampleX, direction = Math.Sign(target - sampleX), index = 0;
            int safeEdge = Math.Min(target, sampleX);
            for (int time = samples[0].ms; time <= samples[^1].ms + 270; time += 8)
            {
                while (index < samples.Length && samples[index].ms <= time)
                {
                    var (ms, raw, width) = samples[index++];
                    if (!strip.Observe(target, sampleX, raw, width, ms)) sampleX = raw;
                }
                sampleX = strip.Position(time);
                Assert(strip.LeftmostEdge == (strip.Active ? safeEdge : (int?)null), "Stable room for the left widget");
                if (time < samples[2].ms) Assert(sampleX == previous, "Moved before Explorer");
                Assert((sampleX - previous) * direction is >= 0 and <= 5, "Jump or backtracking");
                previous = sampleX;
            }
            Assert(!strip.Active && sampleX == target, "Land exactly on task list");
        }
        Replay(686, [(751,686,66),(782,718,65),(812,718,66),(844,716,66),(875,707,66),
            (891,700,66),(921,693,66),(969,689,66),(1032,686,66)]);
        Replay(719, [(2779,719,66),(3217,686,66),(3264,687,66),(3311,697,66),
            (3327,703,66),(3358,711,66),(3420,716,65),(3497,718,66),(3560,719,66)]);
        Assert(!strip.Observe(null,719,720,66,4000), "No proxy fallback");
        // Start right edge in the live 150% taskbar trace. On close the proxy
        // arrived 462 ms before the first sample back at the old coordinate.
        sampleX = 720;
        strip.Observe(720, null, 720, 68, 0);
        Replay(687, [(734,687,68),(744,719,68),(790,718,68),(805,717,68),(836,710,68),
            (851,702,68),(881,695,68),(942,689,68),(1004,687,68)]);
        Replay(720, [(2774,720,68),(3236,687,68),(3283,688,68),(3314,691,68),(3346,704,68),
            (3378,711,68),(3425,716,68),(3456,718,68),(3632,720,68)]);
        // 125%: a 55px UIA slot ends a pixel short of the Win32 proxy.
        // This destination is visible to accessibility for nearly 400 ms
        // while the actual Start glyph stays at its old screen coordinate.
        sampleX = 895;
        strip.Reset();
        strip.Observe(895, null, 895, 56, 0);
        Replay(923, [(7643,922,55),(7785,922,55),(8038,895,56),(8054,894,55),
            (8086,896,56),(8101,897,56),(8116,898,55),(8132,903,56),(8148,909,56),
            (8164,914,56),(8195,917,56),(8300,922,55)]);
        sampleX = 1005;
        strip.Reset();
        strip.Observe(1005, null, 1005, 56, 0);
        Replay(978, [(827,977,55),(835,1004,56),(882,1003,55),(913,1001,56),
            (928,998,56),(944,992,56),(959,986,55),(975,984,55),(1080,977,55)]);
        Console.WriteLine("OK centered Start on add/remove with delayed XAML animation");
        var material = new WidgetMaterial(69, 60);
        var pixels = Enumerable.Repeat(new SkiaSharp.SKColor(48, 48, 48), 69*60).ToArray();
        for(int y=16; y<44; y++)
            for(int x=20; x<49; x++) pixels[y*69+x] = new(0, 100, 255);
        material.Update(pixels, 5, true, true);
        Assert(material.Calibrated, "Acrylic calibration");
        for(int y=5; y<55; y++)
            for(int x=0; x<69; x++)
            {
                var c = material.Colors[y*69+x];
                Assert(c.Alpha == 255 && c.Blue == 48 && c.Red == 48 && c.Green == 48, "Icon bleed");
            }
        for(int y=0; y<60; y++) pixels[y*69] = new(0,255,0);
        pixels[1] = new(80,80,80,0);
        material.Update(pixels,5,true,false,1);
        for(int y=0; y<60; y++)
        {
            var c=material.Colors[y*69];
            Assert(c.Alpha==255 && c.Green==(y==0 ? 80 : 48), "Start edge strip");
        }
        Console.WriteLine("OK taskbar docking, DPI, reversal, opaque Start material and edge");
        foreach (var (w,h) in new[] { (44,48), (45,48), (55,60), (56,60), (68,72), (83,72), (90,96), (68,54), (132,144) })
        {
            int margin = h / 12;
            var background = new WidgetMaterial(w,h);
            var sample = Enumerable.Repeat(new SkiaSharp.SKColor(208,236,191), w*h).ToArray();
            foreach (var tint in new[] { true, false })
            {
                background.Update(sample,margin,tint,tint);
                background.Feather(margin,0);
                int core = (int)Math.Ceiling(Math.Min(w,h) * .29);
                for (int y = margin; y < h-margin; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = background.Colors[y*w+x];
                    var moving = background.MovingColors[y*w+x];
                    var plate = background.HighlightColors[y*w+x];
                    Assert(plate.Alpha == 255 && plate.Red == 208 && plate.Green == 236 && plate.Blue == 191,
                        "No native Start selection can bleed through the highlighted plate");
                    Assert(moving.Alpha >= c.Alpha, "Start motion must not uncover the idle mask");
                    // A 125% recording shows the two blue bars up to 24px
                    // away from the custom glyph centre in a 55px slot.
                    if (Math.Abs(x+.5-w*.5) <= w * 24d/55 && Math.Abs(y+.5-h*.5) <= core)
                        Assert(moving.Alpha == 255, "Opaque leading and trailing edges during taskbar motion");
                    Assert(c.Alpha > 0 && c.Red <= c.Alpha && c.Green <= c.Alpha && c.Blue <= c.Alpha, "Premultiplied clickable Start mask");
                    if (Math.Abs(x+.5-w*.5) <= core && Math.Abs(y+.5-h*.5) <= core)
                        Assert(c.Alpha == 255, "Opaque native Start logo area");
                    if (x==0 || x==w-1) Assert(c.Alpha <= 4, "Soft edge at adjacent icon");
                }
            }
        }
        Console.WriteLine("OK Start mask, logo coverage, soft edges and premultiplied alpha");
        foreach (bool light in new[] { true, false })
        {
            var highlight = new WidgetHighlight();
            float hoverAlpha = light ? 128 : 15;
            Assert(highlight.Update(0, true, false, light, true) && highlight.Active && highlight.Fill == 0,
                "Immediate rim, animated fill");
            highlight.Update(41.5, false, false, light, true);
            Assert(!highlight.Active && highlight.Fill == hoverAlpha / 2 && highlight.Moving, "Continuous reversal");
            highlight.Update(124.5, false, false, light, true);
            Assert(!highlight.Visible && !highlight.Moving, "Highlight release");
            highlight.Update(200, true, true, light, false);
            Assert(highlight.Fill == (light ? 76 : 10) && !highlight.Moving, "Instant pressed feedback");
            highlight.Update(215, true, false, light, true);
            highlight.Update(298, true, false, light, true);
            Assert(highlight.Fill == hoverAlpha && !highlight.Moving, "83 ms press release");
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f, 3f })
            {
                int side = (int)(48 * scale), margin = (int)(4 * scale), mid = side / 2;
                var frame = new uint[side * side];
                highlight.Paint(frame, side, side, mid, (int)(44 * scale), scale, light, margin);
                var ringFrame = new uint[frame.Length];
                highlight.Paint(ringFrame, side, side, mid, WidgetHighlight.ButtonSize(side, scale), scale, light);
                Assert(frame.AsSpan().SequenceEqual(ringFrame), "Ring and regular button pixel parity");
                Assert(WidgetHighlight.ButtonSize(36, scale) <= 30, "Compact taskbar insets");
                Assert(frame[mid * side + mid] >> 24 == hoverAlpha, "Highlight centre");
                Assert(frame[margin * side + mid] >> 24 == (light ? 15 : 26), "Upper rim");
                for (int i = 0; i < side; i++)
                {
                    bool inside = i >= margin && i < side - margin;
                    Assert((frame[mid * side + i] != 0) == inside && (frame[i * side + mid] != 0) == inside,
                        "Square highlight must preserve backdrop sampling bands");
                }
            }
        }
        Console.WriteLine("OK Halo highlights, pressed fill, transition reversal and DPI");
    }
}
