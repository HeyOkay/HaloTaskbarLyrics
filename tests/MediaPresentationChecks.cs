using TaskbarLyrics;
using SkiaSharp;

internal static class MediaPresentationChecks
{
    static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    internal static void Run()
    {
        var song = new TrackInfo("A–B", "C—D", "Album", TimeSpan.FromMinutes(3), "Chrome");
        Check(song.DisplayName == "A-B - C-D" && song.Title == "C—D" && song.Key.Contains('–'), "Raw metadata");
        var line = LrcParser.Parse("[00:05.5]Hej‑ho – <00:05.8>hey—hey−")[0];
        Check(line.Text == "Hej-ho - hey-hey-" && line.Time.TotalSeconds == 5.5, "LRC hyphens");
        var menu = MenuWindow.QuickActions(true, () => {}, () => {}, _ => {}, () => {}, song.Title, song.Artist);
        Check(menu[0].Header == "C-D" && menu[0].Detail == "A-B", "Menu hyphens");
        Check(MediaPresentation.ShowCaption(song, false, null), "Music without lyrics");
        var browser = song with { Album = "" };
        Check(!MediaPresentation.ShowCaption(browser, false, null), "No video title before thumbnail");
        Check(!MediaPresentation.ShowCaption(browser, false, true), "Browser video");
        Check(MediaPresentation.ShowCaption(browser, false, false), "Square browser album");
        var video = browser with { Video = true, Source = "VLC" };
        Check(!MediaPresentation.ShowCaption(video, false, false), "Explicit video");
        Check(MediaPresentation.ShowCaption(video, true, true), "Music video with lyrics");
        Check(MediaPresentation.ShowCaption(video with { Artist = "Artist - Topic" }, false, true), "Music channel");
        using var icon = new SKBitmap(256, 256);
        icon.Erase(SKColors.Black);
        Check(SourceIcon.Matches("Chrome", icon, 0x48E27B6DCCBCCC58UL), "Transient Chrome icon");
        Check(!SourceIcon.Matches("other", icon, 0x48E27B6DCCBCCC58UL), "Do not blacklist unrelated albums");
        foreach (var (w,h) in new[] { (160,90), (90,160), (150,150), (1920,1080) })
        {
            using var raw = new SKBitmap(w,h);
            raw.Erase(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            using (var canvas = new SKCanvas(raw)) canvas.DrawRect(w/2, 0, w/2, h, paint);
            using var encoded = raw.Encode(SKEncodedImageFormat.Png, 100);
            var bytes = encoded.ToArray();
            var art = MediaWatcher.Inspect(bytes, "Chrome");
            Check(art?.Rectangular == (w != h), "Thumbnail dimensions");
            using var cover = CoverArt.Decode(bytes, 445)!;
            Check(Math.Max(cover.Large.Width, cover.Large.Height) == 445, "Expanded resolution");
            foreach (int side in new[] { 55, 445 })
            {
                var area = SKRect.Create(side, side);
                var rect = CoverArt.Fit(area, w, h);
                Check(Math.Abs(rect.MidX - area.MidX) < .001 && Math.Abs(rect.MidY - area.MidY) < .001 &&
                    Math.Abs(rect.Width / rect.Height - (float)w/h) < .001 &&
                    Math.Abs(Math.Max(rect.Width,rect.Height) - side) < .001, "Proportional fit");
                using var result = new SKBitmap(side,side);
                using var output = new SKCanvas(result);
                output.Clear(SKColors.Transparent);
                paint.Color = SKColors.White;
                cover.Draw(output, area, side == 55, paint);
                Check(result.GetPixel((int)rect.Left + 2, side/2).Red > 240 &&
                    result.GetPixel((int)rect.Right - 3, side/2).Blue > 240, "Visible frame edges");
                if (w != h) Check(result.GetPixel(1,1).Alpha < 150, "Wash outside the frame");
            }
        }
        Console.WriteLine("OK display hyphens, video classification, source icon and artwork at 55/445px");
    }
}
