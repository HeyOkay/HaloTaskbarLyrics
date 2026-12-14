using System.Reflection;
using System.Runtime.InteropServices;
using HaloBattery.Core.Presentation;
using TaskbarLyrics;
using SkiaSharp;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace HaloBattery.Host.Surfaces;
internal sealed partial class NativeSkiaMenu
{
    [StructLayout(LayoutKind.Sequential)]
    struct QueuedMessage
    {
        internal nint Hwnd;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal POINT Point;
        internal uint Private;
    }

    [DllImport("user32", ExactSpelling = true)]
    static extern bool PeekMessageW(out QueuedMessage msg, nint hwnd, uint first, uint last, uint flags);
    [DllImport("user32", ExactSpelling = true)]
    static extern nint DispatchMessageW(ref QueuedMessage msg);

    static void CheckHiddenBackdrop()
    {
        using var layer = new NativeSurfaceBackdropLayer();
        layer.Prepare(false, NativeBackdropBackend.CanonicalTintSwca, false);
        const uint paint = 0x0F, remove = 1;
        int count = 0;
        while (PeekMessageW(out var msg, layer.Handle, paint, paint, remove))
        {
            Check(++count <= 8, "Hidden backdrop keeps invalidating WM_PAINT");
            DispatchMessageW(ref msg);
        }
        Console.WriteLine($"OK hidden backdrop paint queue drained in {count} messages");
    }

    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
    }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--bake-start", var maskPath])
        {
            using var output = File.Create(maskPath);
            using var writer = new System.IO.Compression.BrotliStream(output, System.IO.Compression.CompressionLevel.SmallestSize);
            StartWash.BakeMasks(writer);
            return;
        }
        AudioResponseChecks.Run();
        MediaPresentationChecks.Run();
        TimedLyricsChecks.Run();
        ArchiveArtworkChecks.Run();
        LoopChecks.Run();
        LyricScrollChecks.Run();
        StartWash.CheckMasks();
        CheckHiddenBackdrop();
        foreach (string language in new[] { "ru", "en" })
        {
            L.Set(language);
            List<int> shifts = [];
            var entries = MenuWindow.QuickActions(true, () => {}, () => {}, shifts.Add, () => {},
                "  Song\nName  ", "The Artist", "1.2.3-preview.1");
            Check(entries.Select(e => e.Header).SequenceEqual(new[] {
                "Song Name", L.S("settings"), L.S("reload"), L.S("sync"), L.S("exit")+" (v1.2.3-preview.1)" }),
                "Only basic quick actions in " + language);
            Check(entries[0].IsHeader && !entries[0].Enabled && entries[0].Detail == "The Artist",
                "Track title and secondary text");
            var sync = entries.Single(row => row.Children != null).Children!;
            foreach (var item in sync) item.Action!();
            Check(shifts.SequenceEqual(new[] { 500, -500, 0 }), "Track sync steps and reset");
            var idle = MenuWindow.QuickActions(false, () => {}, () => {}, shifts.Add, () => {});
            Check(!idle[2].Enabled && !idle[3].Enabled && idle[1].Enabled && idle[^1].Enabled &&
                idle[0].Header == "HaloTaskbarLyrics" && idle[0].Detail.Length == 0,
                "No track available");
            foreach (float dpi in new[] {1f, 1.25f, 1.5f, 1.75f, 2f, 3f})
            {
                var test = new NativeSkiaMenu {work = new(0,0,1920,1080)};
                using var root = test.Create(entries,dpi);
                using var title = SKTypeface.FromFamilyName("Segoe UI Variable Text",
                    SKFontStyleWeight.SemiBold,SKFontStyleWidth.Normal,SKFontStyleSlant.Upright);
                using var detail = SKTypeface.FromFamilyName("Segoe UI Variable Small");
                float header = 4+8+NativeMenuTextLayout.LineHeight(title,13)+8+
                    NativeMenuTextLayout.LineHeight(detail,11)+16+1/dpi;
                Check(Math.Abs(root.RowTop(1)-header)<.01, "Halo header and physical divider");
                root.MoveSelection(1);
                Check(root.Selected == 1, "Keyboard skips header");
                Check(!root.AdvanceHeader(4), "No refresh for short labels");
                root.Replace(idle,dpi);
                int commandWidth = root.Width;
                var longTitle = new string('W', 150);
                root.Replace(MenuWindow.QuickActions(true,()=>{},()=>{},shifts.Add,()=>{},longTitle,
                    "Группа 👩‍🎤"),dpi);
                Check(root.Width == commandWidth && Math.Abs(root.RowTop(1)-header)<.01,
                    "Long titles keep a single row and never widen the menu");
                Check(!root.AdvanceHeader(1) && root.AdvanceHeader(2) && !root.AdvanceHeader(2),
                    "Long title moves only after initial hold");
                root.Replace(MenuWindow.QuickActions(true,()=>{},()=>{},shifts.Add,()=>{},"Song",longTitle),dpi);
                Check(root.Width == commandWidth && !root.AdvanceHeader(1) && root.AdvanceHeader(3) &&
                    Math.Abs(root.RowTop(1)-header)<.01, "Long artist scrolls independently in the same bounds");
                root.Replace(MenuWindow.QuickActions(true,()=>{},()=>{},shifts.Add,()=>{},
                    "Long title: " + longTitle, "Исполнитель: " + longTitle), dpi);
                Check(root.Width == commandWidth, "Two overflowing labels preserve command width");
                var render = typeof(Level).GetMethod("Draw", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var frame = new SKBitmap(root.Width, root.Height);
                using var canvas = new SKCanvas(frame);
                canvas.Scale(dpi);
                byte[] Snapshot(double age)
                {
                    root.AdvanceHeader(age);
                    canvas.Clear(SKColors.Transparent);
                    render.Invoke(root, [canvas, SKRect.Create(root.Width/dpi, root.Height/dpi), dpi]);
                    canvas.Flush();
                    return frame.Bytes;
                }
                var still = Snapshot(0);
                Check(still.SequenceEqual(Snapshot(1.45)), "Initial menu reading pause");
                var later = Snapshot(4);
                int split = (int)(dpi * (16 + NativeMenuTextLayout.LineHeight(title,13))) * frame.RowBytes;
                int commands = (int)(dpi * header) * frame.RowBytes;
                Check(!still.AsSpan(0,split).SequenceEqual(later.AsSpan(0,split)) &&
                    !still.AsSpan(split,commands-split).SequenceEqual(later.AsSpan(split,commands-split)) &&
                    still.AsSpan(commands).SequenceEqual(later.AsSpan(commands)),
                    "Both labels move while command pixels stay unchanged");
                using var sub = test.Create([new(){Header="A"}],dpi);
                Check(sub.Width == Math.Ceiling(96*dpi), "Halo child minimum");
            }
        }
        Console.WriteLine("OK compact menu and track sync in RU and EN");
        LayoutChecks.Run();
        WindowStateChecks.Run();
        TaskbarTimelineChecks.Run();
        CoverageChecks.Run();
        var monitor = PopupAnchor(0,0);
        Check(monitor.Dpi >= 48 && monitor.Work.Width > 0 && monitor.Work.Height > 0, "primary monitor popup area");
        Console.WriteLine($"OK shared taskbar anchor {monitor.Edge}, {monitor.Dpi} DPI, popup area {monitor.Work.Width}x{monitor.Work.Height}");
        foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var menu = new NativeSkiaMenu();
            menu.work = new(-1920, 0, 0, 1040);
            menu.anchor = new(-15, 1050);
            menu.edge = TrayTaskbarEdge.Bottom;
            int value = 5, reads = 0;
            using var level = menu.Create([
                new() { Header = "Настройки" },
                MenuEntry.Separator, new() { Header = "Эффекты", Enabled = false },
                new() { Header = "Размер текста", Value = () => { reads++; return $"{value} с"; }, Decrease = () => --value, Increase = () => ++value },
                new() { Header = "Шрифт", Checked = true },
                new() { Header = "Exit", Children = [new() { Header = "Command" }] }
            ], scale);
            var position = menu.Position(0);
            using var shell = new LyricsFlyoutSurface(a=>a(),0,0);
            Check(level.AnimationDurationMs==shell.AnimationDurationMs && level.EntryTranslationDip==shell.EntryTranslationDip,
                "flyout and menu share Halo motion");
            foreach (var name in new[] {"OpenDurationMs","CloseDurationMs"})
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var a = level.GetType().GetProperty(name,flags)!.GetValue(level);
                var b = shell.GetType().GetProperty(name,flags)!.GetValue(shell);
                Check(Equals(a,b), $"menu/flyout {name}");
            }
            Check(position.Bottom == 1040 - (int)Math.Round(12 * scale), "gap");
            Check(position.Right <= 0, "root workarea");
            var child = NativeMenuGeometry.Child(position, menu.work, level.RowTop(3), level.Width, level.Height, scale);
            Check(child.Left < position.Left && child.Bottom <= 1040 && child.Bottom > 0, "child flip");
            var draw = level.GetType().GetMethod("Draw", BindingFlags.Instance | BindingFlags.NonPublic)!;
            int w = level.Width, h = level.Height;
            using var input = SKSurface.Create(new SKImageInfo(4*w,4*h,SKColorType.Bgra8888, SKAlphaType.Premul));
            using var output = SKSurface.Create(new SKImageInfo(w,h,SKColorType.Bgra8888, SKAlphaType.Premul));
            input.Canvas.Clear(SKColors.Transparent);
            input.Canvas.Scale(4*scale);
            using (NativeSurfaceText.BeginPhysicalPass(4))
                draw.Invoke(level, [input.Canvas, new SKRect(0,0,w/scale,h/scale), scale]);
            NativeSurfaceRaster.DownsampleBox(input, output, 4);
            var evidence = NativeSurfaceRasterEvidence.Capture(output);
            Check(evidence.HighCoveragePixels > 200 && evidence.MaximumAlpha > 225, "glyph raster");
            output.Canvas.Scale(scale);
            void DrawNative()
            {
                output.Canvas.Clear(SKColors.Transparent);
                draw.Invoke(level, [output.Canvas, new SKRect(0,0,w/scale,h/scale), scale]);
            }
            DrawNative();
            int before = reads;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int n=0; n<120; n++)
            {
                level.Select(n%2 == 0 ? 0 : 3);
                DrawNative();
            }
            watch.Stop();
            Check(reads==before, "hover must reuse text");
            Console.WriteLine($"OK {scale:P0} cached highlight {watch.Elapsed.TotalMilliseconds/120:F3} ms/draw");
            level.Select(null);
            Check(level.Hit(10, level.RowTop(1)+2)==null, "separator hit");
            Check(level.Hit(20, level.RowTop(2)+8)==null, "caption hit");
            Check(level.Hit(20, level.RowTop(3)+8)==3, "step hit");
            Check(level.StepAt(3,w/scale-12)==1, "plus hit");
            Check(level.StepAt(3,w/scale-88)==-1, "minus hit");
            menu.Key(0x28); menu.Key(0x28);
            Check(level.Selected==3,"skip labels");
            menu.Key(0x27);
            Check(menu.IsOpen && value==6,"step plus");
            DrawNative();
            Check(reads==before+1, "stepper must refresh cached value");
            menu.Key(0x25);
            Check(menu.IsOpen && value==5,"step minus");
            menu.Key(0x23);
            Check(level.Selected==5,"end");
            menu.Key(0x28);
            Check(level.Selected==0,"wrap");
            menu.Key(0x1b);
            Check(!menu.IsOpen,"escape");
            NativeSurfaceText.ClearCache();
            Console.WriteLine($"OK {scale:P0} {w}x{h} native text/icon pixels={evidence.HighCoveragePixels}, geometry, hit tests, keyboard, steppers");
        }
        Check(NativeMenuScroll.EnsureVisible(0, 200, 500, 300, 330)==134, "scroll");
        Check(NativeMenuPointerPolicy.Evaluate(2, 0, 3, 5, true).Delay == NativeMenuHoverKind.Open, "hover");
        var adjacent = NativeMenuPointerPolicy.Evaluate(2, 0, 2, 3, false);
        Check(adjacent.ImmediateCloseDepth == 0 && adjacent.Delay == null, "plain command closes child");
        var crossing = NativeMenuPointerPolicy.Evaluate(2, 0, 2, 3, false, crossingToChild: true);
        Check(crossing.ImmediateCloseDepth == null && crossing.Delay == NativeMenuHoverKind.Close,
            "crossing Reload on the way to Sync commands must keep the child open");
        Check(NativeMenuPointerPolicy.Evaluate(2, 1, 0, null, false) == default,
            "entering the child cancels the pending close");
        Check(NativeMenuPointerPolicy.Evaluate(2, 0, 3, 3, true) == default,
            "returning to Sync cancels the pending close");
        long clock=0;
        var hover = new NativeMenuHoverState(()=>clock);
        hover.Schedule(hover, 1, ()=>{});
        clock=70;
        hover.Schedule(hover, 2, ()=>{});
        clock=81;
        Check(hover.Take(hover)==null, "stale hover");
        clock=269;
        Check(hover.Take(hover)==null, "wait the full 200ms after the last row change");
        clock=270;
        Check(hover.Take(hover)!=null, "new submenu deadline");
        hover.Schedule(hover, null, ()=>{}, NativeMenuHoverKind.Close);
        clock=469;
        Check(hover.Take(hover)==null, "allow a diagonal crossing for 200 ms");
        clock=470;
        Check(hover.Take(hover)!=null, "close the child when still on an adjacent command");
        var path = Path.Combine(AppContext.BaseDirectory, "Microsoft.UI.Xaml", "Assets", "NoiseAsset_256x256_PNG.png");
        using var img = NativeSurfaceNoiseAsset.Load(path, out string status);
        Check(img != null, status);
        Console.WriteLine($"OK {status}, scroll, hover");
    }
}
