#if NATIVE_LYRICS_UI
// Adapted from HeyOkay/HaloBattery, WhatsNewWindow.Layout and SurfaceMaterial.
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    static extern int SetPickerAttribute(nint window, uint attribute, ref int value, int size);

    // Keep the native shadow and let the XAML card draw the one-DIP stroke.
    void ConfigurePickerWindow(Window window, nint handle)
    {
        var app = window.AppWindow;
        app.IsShownInSwitchers = false;
        var presenter = (OverlappedPresenter)app.Presenter;
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsMaximizable = presenter.IsMinimizable = presenter.IsResizable = false;
        // Stay above Settings only. A topmost, unowned window may leave a
        // different application between the picker and its disabled owner.
        const int GWLP_HWNDPARENT = -8;
        if (SetWindowLongPtrW(handle, GWLP_HWNDPARENT, hwnd) == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != 0) throw new System.ComponentModel.Win32Exception(error);
        }
        int round = 2, noBorder = unchecked((int)0xfffffffe);
        SetPickerAttribute(handle, 33, ref round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
        SetPickerAttribute(handle, 34, ref noBorder, sizeof(int)); // DWMWA_BORDER_COLOR
        var work = CurrentWindowMonitor().Work;
        double scale = CurrentDpi() / 96d;
        int width = Math.Min(work.Width, (int)Math.Round(460 * scale));
        // At the default text size the list has room for eight complete rows.
        int height = Math.Min(work.Height, (int)Math.Round(600 * scale));
        app.MoveAndResize(new(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }

    sealed partial class PickerChrome
    {
        readonly MainWindow owner;
        readonly Window window;
        readonly SolidColorBrush ink = new(), muted = new(), link = new();
        readonly SolidColorBrush divider = new(), chip = new(), accent = new();
        readonly List<Action> paintButtons = [];

        readonly Border rule;
        internal readonly Grid Panel = new()
        {
            Padding = new(27), BorderThickness = new(1), CornerRadius = new(8),
            BorderBrush = Brush("#66757575")
        };
        internal readonly Button Close, Add, Folder, Cancel, Select;
        internal readonly TextBox Search = new()
        {
            FontSize = 13, PlaceholderText = L.S("searchFonts"), CornerRadius = new(5),
            FontFamily = new("Segoe UI Variable Text, Segoe UI")
        };
        internal readonly ListView List = new() { SelectionMode = ListViewSelectionMode.Single };
        internal readonly TextBlock Status = new()
        {
            Visibility = Visibility.Collapsed, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 8, 0, 0)
        };

        internal PickerChrome(MainWindow owner, Window window, Image preview)
        {
            this.owner = owner;
            this.window = window;
            Controls.ScrollBarAppearance.Install(Panel.Resources, Application.Current.Resources);
            for (int i = 0; i < 7; i++)
                Panel.RowDefinitions.Add(new() { Height = i == 4 ? new(1, GridUnitType.Star) : GridLength.Auto });
            void Place(FrameworkElement child, int row)
            {
                Grid.SetRow(child, row);
                Panel.Children.Add(child);
            }
            Place(new TextBlock
            {
                Text = L.S("fontCaption"), FontFamily = new("Segoe UI Variable Display, Segoe UI"),
                FontWeight = FontWeights.SemiBold, FontSize = 20, Foreground = ink,
                Margin = new(0, -6, 40, 0), VerticalAlignment = VerticalAlignment.Center
            }, 0);
            rule = new Border { Background = divider, Height = 1, Margin = new(0, 16, 0, 16) };
            Place(rule, 1);
            AutomationProperties.SetAutomationId(Search, "font.search");
            AutomationProperties.SetName(Search, L.S("searchFonts"));
            Place(Search, 2);
            Place(new Border
            {
                Margin = new(0, 12, 0, 12), Padding = new(14, 11, 14, 12), CornerRadius = new(8),
                Background = chip, BorderThickness = new(1), BorderBrush = divider, Child = preview
            }, 3);
            AutomationProperties.SetAutomationId(List, "font.families");
            AutomationProperties.SetName(List, L.S("fontCaption"));
            Place(List, 4);
            Status.Foreground = muted;
            Place(Status, 5);

            var footer = new Grid { Margin = new(0, 20, 0, 0), ColumnSpacing = 8, RowSpacing = 8 };
            Add = MakeButton("addFromFile", "font.add");
            ToolTipService.SetToolTip(Add, L.S("addFromFile"));
            Folder = MakeButton("folder", "font.folder");
            ToolTipService.SetToolTip(Folder, L.S("folderTip"));
            Cancel = MakeButton("cancel", "font.cancel");
            Select = MakeButton("select", "font.select", primary: true);
            Button[] buttons = [Add, Folder, Cancel, Select];
            foreach (var button in buttons) footer.Children.Add(button);
            void LayoutActions(double width)
            {
                // All four actions have an identical footprint. Reflow in pairs
                // for large system text and narrow work areas.
                int columns = width < 4 * 86 * owner.settings.TextScaleFactor + 24 ? 2 : 4;
                if (footer.ColumnDefinitions.Count == columns) return;
                footer.ColumnDefinitions.Clear();
                footer.RowDefinitions.Clear();
                for (int i = 0; i < columns; i++)
                    footer.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                for (int i = 0; i < buttons.Length / columns; i++)
                    footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
                for (int i = 0; i < buttons.Length; i++)
                {
                    Grid.SetColumn(buttons[i], i % columns);
                    Grid.SetRow(buttons[i], i / columns);
                }
            }
            LayoutActions(404);
            footer.SizeChanged += (_, e) => LayoutActions(e.NewSize.Width);
            Place(footer, 6);

            Close = MakeButton("close", "font.close", close: true);
            Close.Margin = new(0, -10, 0, 0);
            Close.HorizontalAlignment = HorizontalAlignment.Right;
            Close.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRowSpan(Close, Panel.RowDefinitions.Count);
            Place(Close, 0);
            ApplyTheme();
            Panel.Loaded += (_, _) =>
            {
                UpdateCaption();
                if (Panel.XamlRoot is { } root) root.Changed += OnRootChanged;
            };
            window.Closed += (_, _) =>
            {
                if (Panel.XamlRoot is { } root) root.Changed -= OnRootChanged;
                foreach (var detach in detachButtons) detach();
            };
        }

        // WhatsNewWindow uses the shell opening and closing curves in fade-only
        // mode. Let the compositor reverse from the current opacity on Escape.
        internal Task Fade(bool opening)
        {
            if (!owner.settings.AnimationsEnabled) return Task.CompletedTask;
            var visual = ElementCompositionPreview.GetElementVisual(Panel);
            if (opening) visual.Opacity = 0;
            var compositor = visual.Compositor;
            using var easing = compositor.CreateCubicBezierEasingFunction(
                opening ? new(0, 0) : new(1, 0), opening ? new(0, 1) : new(1, 1));
            using var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(opening ? 250 : 167);
            animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            animation.InsertKeyFrame(1, opening ? 1f : 0f, easing);
            if (opening)
            {
                visual.StartAnimation("Opacity", animation);
                return Task.CompletedTask;
            }
            return PlayExitAsync(visual, animation);
        }

        static async Task PlayExitAsync(Microsoft.UI.Composition.Visual visual, ScalarKeyFrameAnimation animation)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var batch = visual.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (_, _) => done.TrySetResult();
            visual.StartAnimation("Opacity", animation);
            batch.End();
            // A suspended compositor must never leave the settings owner disabled.
            await Task.WhenAny(done.Task, Task.Delay(450));
        }

        double scale;
        void OnRootChanged(XamlRoot root, XamlRootChangedEventArgs args)
        {
            if (scale != root.RasterizationScale) UpdateCaption();
        }

        void UpdateCaption()
        {
            if (Panel.XamlRoot is not { } root || Panel.ActualWidth <= 0) return;
            scale = root.RasterizationScale;
            var right = Close.TransformToVisual(Panel).TransformPoint(new(0, 0)).X;
            var bottom = rule.TransformToVisual(Panel).TransformPoint(new(0, 0)).Y;
            var source = InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id);
            source.SetRegionRects(NonClientRegionKind.Caption,
                [new RectInt32(0, 0, (int)Math.Floor(right * scale), (int)Math.Floor(bottom * scale))]);
            foreach (var paint in paintButtons) paint();
        }

        internal void ApplyTheme()
        {
            bool dark = owner.dark;
            Panel.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            ink.Color = Brush(dark ? "#F2F2F2" : "#1A1A1A").Color;
            muted.Color = Brush(dark ? "#99F2F2F2" : "#991A1A1A").Color;
            divider.Color = Brush(dark ? "#1FFFFFFF" : "#14000000").Color;
            chip.Color = Brush(dark ? "#14FFFFFF" : "#0F000000").Color;
            accent.Color = owner.settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            link.Color = owner.settings.GetColorValue(dark ? UIColorType.AccentLight3 : UIColorType.AccentDark1);
            Panel.Resources["SystemAccentColor"] = accent.Color;
            if (DesktopAcrylicController.IsSupported())
            {
                if (window.SystemBackdrop is not PickerBackdrop current || current.Dark != dark)
                    window.SystemBackdrop = new PickerBackdrop(dark);
            }
            else Panel.Background = Brush(dark ? "#202020" : "#F3F3F3");
            foreach (var paint in paintButtons) paint();
        }
    }
}

[WinRT.GeneratedWinRTExposedType]
internal sealed partial class PickerBackdrop(bool dark) : SystemBackdrop
{
    internal bool Dark { get; } = dark;
    DesktopAcrylicController? controller;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().EnsureSystemDispatcherQueue();
        byte tint = Dark ? (byte)32 : (byte)243;
        var color = Windows.UI.Color.FromArgb(255, tint, tint, tint);
        controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Base, TintColor = color, FallbackColor = color,
            TintOpacity = Dark ? .55f : .30f, LuminosityOpacity = Dark ? .94f : .90f
        };
        Configure(target, root);
        controller.AddSystemBackdropTarget(target);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnDefaultSystemBackdropConfigurationChanged(target, root);
        Configure(target, root);
    }

    void Configure(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        if (controller == null) return;
        var config = GetDefaultSystemBackdropConfiguration(target, root);
        config.IsInputActive = true;
        config.Theme = Dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        controller.SetSystemBackdropConfiguration(config);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        controller?.RemoveSystemBackdropTarget(target);
        controller?.Dispose();
        controller = null;
        base.OnTargetDisconnected(target);
    }
}
#endif
