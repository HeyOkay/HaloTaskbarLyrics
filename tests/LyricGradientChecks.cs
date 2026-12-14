using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarLyrics;

internal static class LyricGradientChecks
{
    // Sample the rendered pixels, including glyph runs split by punctuation,
    // font fallback and TextEffects. A second red region would mean a restart.
    internal static void Run()
    {
        var list = new StackPanel { Width = 356, UseLayoutRounding = true };
        for (int i = 0; i < 42; i++)
            list.Children.Add(new Border
            {
                MinHeight = 46, Padding = new Thickness(0, 5, 0, 5),
                Child = new TextBlock { Text = i % 3 == 0 ? "First\nSecond\nThird" : "One", FontSize = 21 }
            });
        LyricViewport.Arrange(list, 356);
        double beforeLayout = list.Children.Cast<Border>().Take(35).Sum(LyricViewport.Height);
        list.UpdateLayout();
        double afterLayout = list.Children.Cast<Border>().Take(35).Sum(row => row.ActualHeight);
        if (beforeLayout <= 35 * 46 || Math.Abs(beforeLayout - afterLayout) > .01)
            throw new Exception($"First wrapped anchor {beforeLayout} changed to {afterLayout}");
        Console.WriteLine("OK wrapped flyout anchor before first SizeChanged");
        int checks = 0;
        foreach (var font in new[] { "Google Sans", "Segoe UI" })
        foreach (var text in new[] { "Ты — это я — это ты", "Долго-долго - долго", "Вот – ещё – строка", "Раз-два — three-four", "Тик‑так ‒ тик‐так" })
        foreach (var align in new[] { TextAlignment.Left, TextAlignment.Center, TextAlignment.Right })
        foreach (var fraction in new[] { .27, .53, .78 })
        {
            var brush = new LinearGradientBrush(Colors.Red, Colors.Blue, 0);
            brush.GradientStops[0].Offset = fraction;
            brush.GradientStops[1].Offset = fraction;
            var tb = new TextBlock
            {
                FontFamily = new FontFamily(font), FontSize = 21, Text = text,
                Foreground = brush, TextAlignment = align
            };
            TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
            tb.Measure(new Size(500, 60));
            double width = tb.DesiredSize.Width;
            double block = align == TextAlignment.Center ? width + 60 : width;
            tb.Arrange(new Rect(0, 0, block, 60));
            double left = (block - width) / 2;
            LyricGradient.SetSpan(brush, block, width);
            var bitmap = new RenderTargetBitmap(500, 60, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(tb);
            byte[] pixels = new byte[500 * 60 * 4];
            bitmap.CopyPixels(pixels, 500 * 4, 0);
            int before = 0, after = 0, wrong = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < 80) continue;
                double dx = (i / 4 % 500) + .5 - (left + width * fraction);
                if (Math.Abs(dx) < 1.5) continue;
                if (dx < 0) before++; else after++;
                if ((pixels[i + 2] > pixels[i]) != (dx < 0)) wrong++;
            }
            if (wrong > 0 || before == 0 || after == 0)
                throw new Exception($"Fill broke at {fraction}, {font}, {text}, {align}: {wrong} misplaced pixels, {before}/{after}");
            checks++;
        }
        Console.WriteLine($"OK {checks} rendered single-front lyric gradients");
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2d })
        {
            CheckTwoLines(scale, .35, 0);
            CheckTwoLines(scale, 1, .6);
        }
        Console.WriteLine("OK sequential wrapped lyric gradients at 100–200% DPI");
    }

    static void CheckTwoLines(double scale, double first, double second)
    {
        const string a = "Небо — море — облака", b = "Да-да - нет";
        const double block = 320, lineHeight = 32;
        var tb = new TextBlock
        {
            FontFamily = new FontFamily("Google Sans"), FontSize = 21, Text = a + "\n" + b,
            Foreground = Brushes.Transparent, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, LineHeight = lineHeight, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextEffects = new TextEffectCollection()
        };
        TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
        double Axis(string text, int start, double progress)
        {
            var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                tb.FontSize, Brushes.White, null, TextFormattingMode.Ideal, scale);
            var brush = new LinearGradientBrush(Colors.Red, Colors.Blue, 0);
            brush.GradientStops[0].Offset = brush.GradientStops[1].Offset = progress;
            LyricGradient.SetSpan(brush, block, ft.Width);
            tb.TextEffects.Add(new TextEffect { PositionStart = start, PositionCount = text.Length, Foreground = brush });
            return (block - ft.Width) / 2 + ft.Width * progress;
        }
        double x1 = Axis(a, 0, first), x2 = Axis(b, a.Length + 1, second);
        tb.Measure(new Size(block, 80));
        tb.Arrange(new Rect(0, 0, block, 80));
        int width = (int)(block * scale), height = (int)(80 * scale);
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(tb);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        int row1 = 0, row2 = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 80) continue;
            bool top = i / 4 / width < lineHeight * scale;
            if (top) row1++; else row2++;
            double dx = (i / 4 % width + .5) / scale - (top ? x1 : x2);
            if (Math.Abs(dx) > 1.5 && (pixels[i + 2] > pixels[i]) != (dx < 0))
                throw new Exception($"Wrapped fill broke at {scale}x: row {(top ? 1 : 2)}, dx={dx}");
        }
        if (row1 == 0 || row2 == 0) throw new Exception("Missing rendered lyrics");
    }
}
