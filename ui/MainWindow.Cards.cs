// Adapted from HeyOkay/HaloBattery at 773f808.
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TaskbarLyrics.Preferences.Controls;
using Windows.UI.ViewManagement;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    readonly List<CardView> cards = [];
    bool cardSpotlightsInitialized;

    internal bool Dark => dark;
    internal SolidColorBrush CardColor(string hex) => Brush(hex);
    internal SolidColorBrush CardLineBrush => LineBrush;
    internal string AccentHex
    {
        get
        {
            var color = settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PopupPointerPoint { public int X, Y; }

    [DllImport("user32.dll", EntryPoint = "GetCursorPos", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetPopupCursorPosition(out PopupPointerPoint point);

    internal SolidColorBrush CardBrush => Brush(dark ? "#242424" : "#FFFFFF");
    internal SolidColorBrush CardHoverBrush => Brush(dark ? "#2D2D2D" : "#F6F6F6");
    internal SolidColorBrush CardPressedBrush => Brush(dark ? "#282828" : "#F0F0F0");

    internal Microsoft.UI.Xaml.Media.Brush ElevationBorderBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1)
        };
        (string, double)[] stops = dark
            ? [("#4A4A4A", 0), ("#383838", .12), ("#383838", .88), ("#141414", 1)]
            : [("#ECECEC", 0), ("#E3E3E3", .12), ("#E3E3E3", .88), ("#C2C2C2", 1)];
        foreach (var (hex, offset) in stops)
            brush.GradientStops.Add(new GradientStop { Color = Brush(hex).Color, Offset = offset });
        return brush;
    }

    ComboBox PillComboBox()
    {
        var fill = Brush(dark ? "#303030" : "#ECECEC");
        var hover = Brush(dark ? "#3A3A3A" : "#E0E0E0");
        var box = new ComboBox
        {
            Height = 30, MinHeight = 30, MinWidth = 0, FontSize = 13, FontFamily = BodyFont,
            CornerRadius = new(15), BorderThickness = new(0), Padding = new(14, 0, 8, 0),
            Background = fill, Foreground = TextBrush,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var key in new[] { "ComboBoxBackground", "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundFocused" })
            box.Resources[key] = fill;
        foreach (var key in new[] { "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed" })
            box.Resources[key] = hover;
        box.Resources["ComboBoxDropDownBackground"] = Brush(dark ? "#FF2C2C2C" : "#FFFCFCFC");
        box.Resources["ComboBoxDropDownBorderBrush"] = LineBrush;
        var item = new Style(typeof(ComboBoxItem));
        item.Setters.Add(new Setter(ComboBoxItem.CornerRadiusProperty, new CornerRadius(15)));
        item.Setters.Add(new Setter(ComboBoxItem.MinHeightProperty, 30.0));
        item.Setters.Add(new Setter(ComboBoxItem.FontSizeProperty, 13.0));
        item.Setters.Add(new Setter(ComboBoxItem.PaddingProperty, new Thickness(12, 0, 12, 0)));
        item.Setters.Add(new Setter(ComboBoxItem.MarginProperty, new Thickness(4, 0, 4, 4)));
        box.ItemContainerStyle = item;
        box.Resources["ComboBoxDropdownContentMargin"] = new Thickness(0, 4, 0, 0);
        ConfigureComboSelection(box);
        EnableControlSpotlight(box);
        return box;
    }

    static void FitComboBox(ComboBox box)
    {
        double widest = 0;
        foreach (var item in box.Items)
        {
            var probe = new TextBlock { Text = item?.ToString() ?? "", FontSize = 13, FontFamily = BodyFont };
            probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            widest = Math.Max(widest, probe.DesiredSize.Width);
        }
        // Item padding, horizontal margins and the native dropdown arrow.
        box.Width = Math.Ceiling(widest + 12 + 12 + 4 + 4 + 36);
    }
}
