// WinUI shell adapted from HeyOkay/HaloBattery, pre-release 773f808.
// The overlay owns player settings. The WinUI process owns window geometry.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow : Window
{
    readonly UISettings settings = new();
    readonly Grid root = new(), header = new() { Height = 56 };
    readonly StackPanel nav = new() { Spacing = 4, Margin = new(12, 6, 12, 8) };
    readonly List<UIElement> navLabels = [];
    readonly ColumnDefinition rail = new() { Width = new(228) };
    readonly Border card = new() { CornerRadius = new(12), Margin = new(0, 0, 8, 8) };
    readonly ScrollViewer scroll = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    readonly Grid pageHost = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Action<SettingsCommand> send;
    readonly OverlappedPresenter presenter;
    readonly nint hwnd;
    SettingsSnapshot state;
    string current = "general";
    bool dark, expanded = true, closing;
    EventHandler<object>? railTick;
    Button? maximizeButton;
    Button? hamburger;

    static string Local(string english, string russian) => L.Lang == "ru" ? russian : english;
    static SolidColorBrush Brush(string hex)
    {
        var value = Convert.ToUInt32(hex[1..], 16);
        return new(Color.FromArgb(hex.Length == 9 ? (byte)(value >> 24) : (byte)255,
            (byte)(value >> 16), (byte)(value >> 8), (byte)value));
    }

    SolidColorBrush TextBrush => Brush(dark ? "#FFFFFF" : "#1B1B1B");
    SolidColorBrush SubtleBrush => Brush(dark ? "#B5B5B5" : "#646464");
    SolidColorBrush LineBrush => Brush(dark ? "#333333" : "#E3E3E3");
    static readonly FontFamily BodyFont = new("Segoe UI Variable");
    readonly SettingsResizeUnderlay settingsResizeUnderlay;
    double Scale => root.XamlRoot?.RasterizationScale ?? CurrentDpi() / 96d;

    TextBlock Text(string text, double size = 14, bool subtle = false) => new()
    {
        Text = text, FontSize = size, FontFamily = BodyFont, Foreground = subtle ? SubtleBrush : TextBrush,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint hwnd);

    internal MainWindow(SettingsSnapshot initial, Action<SettingsCommand> command)
    {
        state = initial;
        send = command;
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        settingsResizeUnderlay = new(hwnd);
        Controls.ScrollBarAppearance.Install(root.Resources, Application.Current.Resources);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(true, false);
        RestoreWindowState();

        root.RowDefinitions.Add(new() { Height = new(56) });
        root.RowDefinitions.Add(new());
        root.Children.Add(header);
        var body = new Grid();
        body.ColumnDefinitions.Add(rail);
        body.ColumnDefinitions.Add(new());
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        body.Children.Add(BuildNavigationHost());
        AttachPageWheelNavigation(navigationHost);
        AttachContentWheelNavigation(pageHost);
        Grid.SetColumn(card, 1);
        scroll.Content = pageHost;
        pageHost.Background = Brush("#00000000");
        scroll.SizeChanged += (_, e) =>
        {
            LayoutPage(e.NewSize.Width);
            UpdateFooterHeight();
        };
        pageHost.SizeChanged += (_, _) => LayoutPage(scroll.ActualWidth);
        card.Child = BuildOverscrollHost(scroll);
        card.Shadow = new ThemeShadow();
        card.Translation = new(0, 0, 12);
        body.Children.Add(card);
        Content = root;

        root.Loaded += (_, _) => UpdateDragRegion();
        root.SizeChanged += (_, _) => UpdateDragRegion();
        windowButtons.SizeChanged += (_, _) => UpdateDragRegion();
        AppWindow.Closing += (_, _) => settingsResizeUnderlay.Restore();
        AppWindow.Changed += (_, e) =>
        {
            if (closing) return;
            if (e.DidSizeChange || e.DidPositionChange || e.DidPresenterChange) CaptureWindowState();
            if (!e.DidPresenterChange) return;
            UpdateMaximizeButton();
            LayoutPage(scroll.ActualWidth);
        };
        settings.ColorValuesChanged += ColorsChanged;
        Activated += (_, e) =>
        {
#if NATIVE_LYRICS_UI
            // Accept and Cancel already return a fresh settings snapshot.
            if (fontWindow != null) return;
#endif
            if (!closing && e.WindowActivationState != WindowActivationState.Deactivated) send(new());
        };
        Closed += (_, _) =>
        {
            closing = true;
            FlushWindowState();
            ResetPageEntry();
            StopRail();
            settings.ColorValuesChanged -= ColorsChanged;
        };
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        ApplyState(initial, true);
    }

    void ColorsChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!closing) ApplyState(state, true); });

    internal void ApplyState(SettingsSnapshot next, bool force = false)
    {
        if (closing) return;
        bool nextDark = next.Items["themeDark"].Checked ||
            next.Items["themeSystem"].Checked && settings.GetColorValue(UIColorType.Background).R < 128;
        bool rebuild = force || nextDark != dark || next.Language != L.Lang ||
            !next.Items.Keys.SequenceEqual(state.Items.Keys) ||
            next.Items.GetValueOrDefault("updateInstall") != state.Items.GetValueOrDefault("updateInstall");
        state = next;
        if (rebuild)
        {
            L.Set(state.Language);
            dark = nextDark;
            Title = "HaloTaskbarLyrics - " + Local("Settings", "Настройки");
            root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            settingsResizeUnderlay.Apply(dark);
            root.Resources["SystemAccentColor"] = settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            root.Resources["ControlCornerRadius"] = new CornerRadius(15);
            root.Resources["OverlayCornerRadius"] = new CornerRadius(16);
            root.Resources["ContentControlThemeFontFamily"] = BodyFont;
            root.Background = Brush(SystemBackdrop != null ? "#00000000" : dark ? "#202020" : "#F3F3F3");
            card.Background = Brush(dark ? "#181818" : "#FFFFFF");
            BuildHeader();
            Navigate(current, false);
        }
        else RefreshBindings();
    }

    void UpdateDragRegion()
    {
        if (closing || root.XamlRoot is not { } xaml || root.ActualWidth <= 0) return;
        var scale = xaml.RasterizationScale;
        var left = (HeaderEdgeInset + HeaderButtonSize + HeaderButtonGap) * scale;
        var right = (root.ActualWidth - HeaderControlsWidth) * scale;
        if (windowButtons.IsLoaded && windowButtons.ActualWidth > 0)
            right = windowButtons.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).X * scale;
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        source.SetRegionRects(NonClientRegionKind.Caption,
            [new RectInt32((int)left, 0, (int)Math.Max(0, right - left), (int)(56 * scale))]);
    }

    void BuildHeader()
    {
        header.Children.Clear();
        header.Background = Brush("#00000000");
        hamburger = HeaderButton("menu", MenuName);
        hamburger.Margin = new(HeaderEdgeInset, 0, 0, 0);
        hamburger.HorizontalAlignment = HorizontalAlignment.Left;
        hamburger.Click += (_, _) => ToggleRail();
        header.Children.Add(hamburger);
        RefreshHamburgerToolTip();

        pill.Background = Brush("#00000000");
        pill.Child = BuildNativeHeaderBrand();
        header.Children.Add(pill);

        windowButtons.Children.Clear();
        var minimize = HeaderButton("minus", Local("Minimize", "Свернуть"));
        minimize.Click += (_, _) => presenter.Minimize();
        maximizeButton = HeaderButton("maximize-2", Local("Maximize", "Развернуть"));
        displayedMaximized = null;
        maximizeButton.Click += (_, _) =>
        {
            if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
            else presenter.Maximize();
            UpdateMaximizeButton();
        };
        var close = HeaderButton("x", Local("Close", "Закрыть"));
        close.Click += (_, _) => Close();
        windowButtons.Children.Add(minimize);
        windowButtons.Children.Add(maximizeButton);
        windowButtons.Children.Add(close);
        header.Children.Add(windowButtons);
        UpdateMaximizeButton();
    }

    void UpdateMaximizeButton()
    {
        if (maximizeButton == null) return;
        bool max = presenter.State == OverlappedPresenterState.Maximized;
        if (displayedMaximized == max) return;
        displayedMaximized = max;
        // Match the visible bounds of the 12-unit Close glyph with these 18-unit paths.
        var glyph = (FrameworkElement)LucideIcon(max ? "minimize-2" : "maximize-2", HeaderIconSize * 2 / 3, null, 2.25);
        glyph.Tag = max ? "restore" : "maximize";
        glyph.Opacity = ChromeGlyphOpacity(maximizeButton);
        maximizeButton.Content = glyph;
        Label(maximizeButton, max ? Local("Restore", "Восстановить") : Local("Maximize", "Развернуть"));
    }

    void Label(FrameworkElement control, string label)
    {
        AutomationProperties.SetName(control, label);
        SetControlToolTip(control, label);
    }

    Button HeaderButton(string glyph, string title)
    {
        var button = new Button
        {
            Width = HeaderButtonSize, Height = HeaderButtonSize,
            MinWidth = HeaderButtonSize, MinHeight = HeaderButtonSize,
            MaxWidth = HeaderButtonSize, MaxHeight = HeaderButtonSize,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new(10), Background = Brush("#00000000"), Foreground = TextBrush,
            BorderThickness = new(0), Padding = new(0), Content = LucideIcon(glyph, HeaderIconSize)
        };
        bool close = glyph == "x";
        button.Resources["ButtonBackgroundPointerOver"] = Brush(close ? ExitHoverBackground : NavigationHighlightColor);
        button.Resources["ButtonBackgroundPressed"] = Brush(close ? ExitPressedBackground : dark ? DarkChromePressedBackground : "#2C000000");
        if (!dark)
        {
            button.Resources["ButtonForegroundPointerOver"] = TextBrush;
            button.Resources["ButtonForegroundPressed"] = TextBrush;
        }
        if (close) ConfigureCloseCornerTarget(button);
        Label(button, title);
        BindChromeGlyph(button, () => button.Content as FrameworkElement, close: close);
        return button;
    }

    string MenuName => expanded ? Local("Collapse navigation", "Свернуть меню") : Local("Expand navigation", "Развернуть меню");

    void StopRail()
    {
        if (railTick == null) return;
        CompositionTarget.Rendering -= railTick;
        railTick = null;
    }

    void ToggleRail()
    {
        StopRail();
        expanded = !expanded;
        CaptureWindowState();
        if (hamburger != null) AutomationProperties.SetName(hamburger, MenuName);
        RefreshRailToolTips();
        double start = rail.Width.Value, target = expanded ? 228 : 64;
        if (!settings.AnimationsEnabled)
        {
            rail.Width = new(target);
            FinishRail();
            return;
        }

        // Retarget from the current frame when a second click reverses the rail.
        double opacity = navLabels.FirstOrDefault()?.Opacity ?? (expanded ? 0 : 1);
        double end = expanded ? 1 : 0;
        var clock = Stopwatch.StartNew();
        railTick = (_, _) =>
        {
            var t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 250);
            rail.Width = new(start + (target - start) * (1 - Math.Pow(1 - t, 3)));
            foreach (var label in navLabels) label.Opacity = opacity + (end - opacity) * Math.Min(1, t * 1.6);
            if (t >= 1)
            {
                StopRail();
                FinishRail();
            }
        };
        CompositionTarget.Rendering += railTick;
    }

    void FinishRail()
    {
        RefreshNavigation();
        LayoutPage(scroll.ActualWidth);
        UpdateDragRegion();
    }
}
