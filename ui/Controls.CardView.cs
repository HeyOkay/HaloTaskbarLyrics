// Native WinUI card extracted from Chrome Mica Patcher Controls/CardView.cs.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace TaskbarLyrics.Preferences.Controls;

// Adapted from HeyOkay/HaloBattery at 773f808. Lyrics settings have no expander rows.
internal sealed partial class CardView : UserControl
{
    private readonly Border frame = new();
    // Подсветка рамки под курсором (как Reveal в Windows 10): отдельный слой поверх рамки, ничего не меняет в раскладке
    // и не мешает эффекту наведения - это прозрачная рамка той же формы с радиальным градиентом вокруг курсора.
    internal const double SpotlightRadius = 93;
    internal Windows.Foundation.Point? SpotlightPosition { get; private set; }
    private readonly RadialGradientBrush spot = new() { MappingMode = BrushMappingMode.Absolute, RadiusX = SpotlightRadius, RadiusY = SpotlightRadius, Center = new Windows.Foundation.Point(-1000, -1000), GradientOrigin = new Windows.Foundation.Point(-1000, -1000) };
    private readonly Border glow = new() { CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly MainWindow ui;
    private readonly Grid head = new() { Padding = new Thickness(24, 16, 24, 16), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly ContentControl iconHost = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), IsTabStop = false };
    private readonly StackPanel texts = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl titleHost = new() { IsTabStop = false };
    private readonly ContentControl descriptionHost = new() { IsTabStop = false };
    private readonly ContentControl actionHost = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsTabStop = false };
    internal IEnumerable<UIElement> EntryFadeTargets => head.Children.Cast<UIElement>();

    public CardView(MainWindow ui, UIElement? icon, UIElement title, UIElement? description, UIElement? action)
    {
        this.ui = ui;
        frame.CornerRadius = new CornerRadius(20);
        frame.BorderThickness = new Thickness(1);
        frame.BorderBrush = ui.CardLineBrush;
        frame.Background = ui.CardBrush;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTabStop = false;

        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        iconHost.Content = icon;
        if (icon is null) iconHost.Margin = new Thickness(0);
        head.Children.Add(iconHost);
        titleHost.Content = title;
        descriptionHost.Content = description;
        texts.Children.Add(titleHost);
        texts.Children.Add(descriptionHost);
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);
        actionHost.Content = action;
        if (action is null) actionHost.Margin = new Thickness(0);
        // Keep a useful label column when the window is narrow, including
        // ComboBoxes whose preferred width follows their longest localized option.
        head.SizeChanged += (_, _) =>
        {
            if (action is FrameworkElement control)
            {
                var available = head.ActualWidth - head.Padding.Left - head.Padding.Right
                    - (icon is null ? 0 : 36) - 12 - 120;
                control.MaxWidth = Math.Max(0, available);
            }
        };
        Grid.SetColumn(actionHost, 2);
        head.Children.Add(actionHost);

        head.CornerRadius = new CornerRadius(19);
        // Как у SettingsCard из WinUI: при наведении светлее фон и «приподнятая» обводка (низ темнее - эффект тени),
        // при нажатии фон на тон глуше.
        head.PointerEntered += (_, _) => SetState(hover: true, pressed: false);
        head.PointerExited += (_, _) => SetState(hover: false, pressed: false);
        head.PointerCanceled += (_, _) => SetState(hover: false, pressed: false);
        head.PointerCaptureLost += (_, _) => SetState(hover: false, pressed: false);
        head.PointerPressed += (_, _) => SetState(hover: true, pressed: true);
        head.PointerReleased += (_, _) => SetState(hover: true, pressed: false);

        SizeChanged += (_, _) => ui.InvalidateCardSpotlightGeometry();
        frame.Child = head;
        spot.GradientStops.Add(new GradientStop { Color = ui.Dark ? Windows.UI.Color.FromArgb(0x4B, 255, 255, 255) : Windows.UI.Color.FromArgb(0x30, 0, 0, 0), Offset = 0 });
        spot.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, ui.Dark ? (byte)255 : (byte)0, ui.Dark ? (byte)255 : (byte)0, ui.Dark ? (byte)255 : (byte)0), Offset = 1 });
        glow.BorderBrush = spot;
        var layers = new Grid();
        layers.Children.Add(frame);
        layers.Children.Add(glow);
        Content = layers;
    }

    private void SetState(bool hover, bool pressed)
    {
        head.Background = pressed ? ui.CardPressedBrush : hover ? ui.CardHoverBrush : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var border = hover ? ui.ElevationBorderBrush() : ui.CardLineBrush;
        frame.BorderBrush = border;
    }

    // Позиция курсора относительно карточки; null - курсор ушёл из окна.
    public bool SetSpotlight(Windows.Foundation.Point? at)
    {
        if (SpotlightPosition == at) return false;
        SpotlightPosition = at;
        var p = at ?? new Windows.Foundation.Point(-1000, -1000);
        spot.Center = p;
        spot.GradientOrigin = p;
        return true;
    }
}
