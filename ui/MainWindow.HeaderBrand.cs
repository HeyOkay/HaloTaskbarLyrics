using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    // Measurements from the approved SVG: 832-unit icon viewport, 858-unit
    // canvas, Outfit at 658.60382 units and baseline 670.015625. Text remains
    // native/hinted, with its H ink aligned to the original icon baseline.
    private const double HeaderArtworkScale = 22.0 / 832;
    private const double HeaderWordmarkHeight = 858 * HeaderArtworkScale;
    private const double HeaderWordmarkFontSize = 658.6038224327436 * HeaderArtworkScale;
    private const double HeaderWordmarkTextLeft = 939.71534 * HeaderArtworkScale;
    private const double HeaderWordmarkBaseline = 670.015625 * HeaderArtworkScale;
    private readonly BitmapImage headerLogo = new(new Uri("ms-appx:///Assets/HeaderLogo.png"));

    private Canvas BuildNativeHeaderBrand()
    {
        var content = new Canvas { Height = HeaderWordmarkHeight };
        var accent = settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        var icon = new Image { Source = headerLogo,
            Width = 22, Height = 22, Stretch = Stretch.Uniform };
        Canvas.SetLeft(icon, 13 * HeaderArtworkScale);
        Canvas.SetTop(icon, 13 * HeaderArtworkScale);
        content.Children.Add(icon);
        var brand = new TextBlock
        {
            FontSize = HeaderWordmarkFontSize,
            FontFamily = new FontFamily("ms-appx:///Assets/Fonts/Outfit-SemiBold.ttf#Outfit"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TextBrush, CharacterSpacing = -12, TextLineBounds = TextLineBounds.Tight,
            Opacity = 1
        };
        brand.Inlines.Add(new Run { Text = "Halo",
            FontFamily = new FontFamily("ms-appx:///Assets/Fonts/Outfit-Medium.ttf#Outfit"),
            FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = TextBrush });
        brand.Inlines.Add(new Run { Text = "TaskbarLyrics",
            Foreground = new SolidColorBrush(HeaderAccent(accent, .8, dark ? .76 : -1)) });
        Canvas.SetLeft(brand, HeaderWordmarkTextLeft);
        content.Children.Add(brand);
        void PositionText()
        {
            Canvas.SetTop(brand, HeaderWordmarkBaseline - brand.BaselineOffset);
            content.Width = HeaderWordmarkTextLeft + brand.DesiredSize.Width + 24 * HeaderArtworkScale;
        }
        brand.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        PositionText();
        brand.SizeChanged += (_, _) => PositionText();
        brand.Loaded += (_, _) => PositionText();
        AutomationProperties.SetName(content, "HaloTaskbarLyrics");
        return content;
    }

    // Keep the system hue while matching Halo's wordmark saturation and
    // dark-theme lightness. All calculations are in HSL.
    private static Color HeaderAccent(Color color, double factor, double lightness)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, h = 0, s = 0, d = max - min;
        if (d > 0)
        {
            s = l > .5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0)
                : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        s *= factor;
        if (lightness >= 0) l = lightness;
        double q = l < .5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        byte Channel(double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            double v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < .5 ? q
                : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
            return (byte)Math.Round(v * 255);
        }
        return Color.FromArgb(255, Channel(h + 1.0 / 3), Channel(h), Channel(h - 1.0 / 3));
    }
}
