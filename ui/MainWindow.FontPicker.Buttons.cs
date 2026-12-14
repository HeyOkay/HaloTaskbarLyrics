#if NATIVE_LYRICS_UI
// Adapted from HeyOkay/HaloBattery, WhatsNewWindow.Chrome and WhatsNewChrome.
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    sealed partial class PickerChrome
    {
        readonly List<Action> detachButtons = [];
        readonly ControlTemplate buttonTemplate = (ControlTemplate)XamlReader.Load("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                <ContentPresenter Background="Transparent" Content="{TemplateBinding Content}"
                    HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch"/>
            </ControlTemplate>
            """);

        Button MakeButton(string key, string id, bool primary = false, bool close = false)
        {
            string caption = close ? Local("Close", "Закрыть") : L.S(key);
            string labelText = key == "addFromFile" ? Local("Add file…", "Из файла…") : caption;
            var content = new Grid { Background = Brush("#00000000") };
            var button = new Button
            {
                Template = buttonTemplate, MinWidth = 0, MinHeight = 0, Padding = new(0), BorderThickness = new(0),
                Height = 32, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Content = content
            };
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, caption);
            var face = new Border();
            var rim = new Border { Child = face, IsHitTestVisible = false };
            content.Children.Add(rim);
            TextBlock Label() => new()
            {
                Text = labelText, FontFamily = new("Segoe UI Variable Text, Segoe UI"),
                FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = key == "cancel" ? ink : link,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new(6, 0, 6, 0)
            };
            FrameworkElement label;
            TextBlock? emboss = null;
            if (close)
            {
                label = new FontIcon
                {
                    Glyph = "\uE8BB", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                button.Width = 32;
                ToolTipService.SetToolTip(button, caption);
            }
            else label = Label();
            if (primary)
            {
                emboss = Label();
                emboss.IsHitTestVisible = false;
                AutomationProperties.SetAccessibilityView(emboss, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                content.Children.Add(emboss);
                ElementCompositionPreview.SetIsTranslationEnabled(emboss, true);
            }
            label.IsHitTestVisible = false;
            content.Children.Add(label);
            ElementCompositionPreview.SetIsTranslationEnabled(rim, true);
            ElementCompositionPreview.SetIsTranslationEnabled(label, true);
            var shift = new TranslateTransform();
            var shadowShift = new TranslateTransform();
            label.RenderTransform = shift;
            if (emboss != null) emboss.RenderTransform = shadowShift;
            bool wasPressed = false;
            double previousInset = 0;
            void Paint()
            {
                bool pressed = button.IsPressed;
                bool hover = button.IsPointerOver || !primary && !close && button.FocusState == FocusState.Keyboard;
                double dpi = Panel.XamlRoot?.RasterizationScale ?? owner.Scale;
                double inset = pressed ? Math.Round(dpi) / dpi : 0;
                double thickness = Math.Max(1, Math.Round(dpi * 4) / 4) / dpi;
                double radius = Math.Round(5 * dpi) / dpi - inset;
                content.Opacity = button.IsEnabled ? 1 : .4;
                rim.Margin = new(inset);
                rim.CornerRadius = new(radius);
                face.Margin = new(thickness);
                face.CornerRadius = new(Math.Max(.25, radius - thickness));
                shift.Y = inset;
                var white = Microsoft.UI.Colors.White;
                var black = Microsoft.UI.Colors.Black;
                if (primary)
                {
                    var color = accent.Color;
                    var fill = pressed ? Mix(color, black, .12) : hover ? Mix(color, white, .12) : color;
                    face.Background = Gradient(Mix(fill, pressed ? black : white, pressed ? .05 : .10),
                        Mix(fill, pressed ? white : black, pressed ? .03 : .06));
                    rim.Background = Gradient(Mix(fill, pressed ? black : white, pressed ? .22 : .38),
                        Mix(fill, pressed ? white : black, pressed ? .10 : .24));
                    ((TextBlock)label).Foreground = new SolidColorBrush(pressed ? white : Contrast(color));
                    emboss!.Foreground = new SolidColorBrush(Mix(pressed ? fill : color, black, .3));
                    shadowShift.Y = inset + Math.Round(dpi) / dpi;
                }
                else
                {
                    bool dark = owner.dark;
                    var edge = dark ? white : black;
                    var fill = Brush(dark ? "#303030" : "#FBFBFB").Color;
                    if (pressed) fill = Mix(fill, black, dark ? .18 : .08);
                    else if (hover) fill = Mix(fill, edge, dark ? .07 : .04);
                    var upper = Mix(fill, edge, hover ? .24 : .18);
                    var lower = Mix(fill, edge, dark ? .10 : .24);
                    face.Background = Gradient(Mix(fill, white, pressed ? 0 : .018), Mix(fill, black, .025));
                    rim.Background = pressed ? Gradient(lower, upper) : Gradient(upper, lower);
                    if (close) ((FontIcon)label).Foreground = hover ? ink : muted;
                }
                double before = previousInset;
                bool changed = pressed != wasPressed;
                wasPressed = pressed;
                previousInset = inset;
                if (!changed || !content.IsLoaded || !owner.settings.AnimationsEnabled) return;
                double width = content.ActualWidth, height = content.ActualHeight;
                if (Math.Min(width, height) <= 2 * Math.Max(before, inset) + 1) return;
                float delta = (float)(before - inset);
                Animate(rim, "Scale", new((float)((width - 2 * before) / (width - 2 * inset)),
                    (float)((height - 2 * before) / (height - 2 * inset)), 1), Vector3.One);
                Animate(rim, "Translation", new(delta, delta, 0), Vector3.Zero);
                Animate(label, "Translation", new(0, delta, 0), Vector3.Zero);
                if (emboss != null) Animate(emboss, "Translation", new(0, delta, 0), Vector3.Zero);
            }
            // Use a real Button so Invoke, keyboard focus and pointer capture stay native.
            void Watch(DependencyProperty property)
            {
                long token = button.RegisterPropertyChangedCallback(property, (_, _) => Paint());
                detachButtons.Add(() => button.UnregisterPropertyChangedCallback(property, token));
            }
            Watch(ButtonBase.IsPressedProperty);
            Watch(Control.IsEnabledProperty);
            Watch(Control.FocusStateProperty);
            button.PointerEntered += (_, _) => Paint();
            button.PointerExited += (_, _) => Paint();
            paintButtons.Add(Paint);
            return button;
        }

        static void Animate(FrameworkElement element, string property, Vector3 rebase, Vector3 target)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            using var easing = visual.Compositor.CreateCubicBezierEasingFunction(new(0, 0), new(0, 1));
            using var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(90);
            animation.SetVector3Parameter("Rebase", rebase);
            animation.InsertExpressionKeyFrame(0, property == "Scale" ? "this.StartingValue * Rebase" : "this.StartingValue + Rebase");
            animation.InsertKeyFrame(1, target, easing);
            visual.StartAnimation(property, animation);
        }

        static LinearGradientBrush Gradient(Color top, Color bottom, Color? middle = null)
        {
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
            brush.GradientStops.Add(new() { Color = top, Offset = 0 });
            if (middle is { } mid)
            {
                brush.GradientStops.Add(new() { Color = mid, Offset = 1d / 12 });
                brush.GradientStops.Add(new() { Color = mid, Offset = 11d / 12 });
            }
            brush.GradientStops.Add(new() { Color = bottom, Offset = 1 });
            return brush;
        }

        static Color Mix(Color a, Color b, double amount) => Color.FromArgb(255,
            (byte)Math.Round(a.R + (b.R - a.R) * amount), (byte)Math.Round(a.G + (b.G - a.G) * amount),
            (byte)Math.Round(a.B + (b.B - a.B) * amount));

        static Color Contrast(Color color)
        {
            static double Linear(byte v)
            {
                double c = v / 255d;
                return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
            }
            double l = .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
            return (l + .05) / .05 >= 1.05 / (l + .05) ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
        }
    }
}
#endif
