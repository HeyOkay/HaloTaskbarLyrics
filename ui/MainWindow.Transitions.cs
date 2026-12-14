// Adapted from HeyOkay/HaloBattery at 773f808. Lyrics keeps the scroll host
// alive across page changes and replaces just the settings column and footer.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TaskbarLyrics.Preferences.Controls;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    Button? generalExitButton;
    StackPanel? pendingEntryPage;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? landingTimer;
    EventHandler<ScrollViewerViewChangedEventArgs>? landingChanged;
    Storyboard? pageEntry;
    readonly TranslateTransform entryOffset = new();
    readonly List<UIElement> entryTargets = [];

    void UpdateFooterHeight()
    {
        double height = generalExitButton == null ? 0 : scroll.ViewportHeight;
        if (double.IsFinite(height) && height >= 0 && pageHost.MinHeight != height)
            pageHost.MinHeight = height;
    }

    void ShowSettingsPage(bool motion, bool enterAtEnd)
    {
        pageHost.Children.Clear();
        pageHost.RowDefinitions.Clear();
        pageHost.Children.Add(page);
        generalExitButton = null;
        if (current == "general")
        {
            pageHost.RowDefinitions.Add(new() { Height = GridLength.Auto });
            pageHost.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            generalExitButton = BuildExitButton();
            Grid.SetRow(generalExitButton, 1);
            pageHost.Children.Add(generalExitButton);
        }
        UpdateFooterHeight();
        LayoutPage(scroll.ActualWidth);
        if (!motion || !scroll.IsLoaded) return;
        var entered = pendingEntryPage = page;
        pageHost.RenderTransform = entryOffset;
        ElementCompositionPreview.GetElementVisual(pageHost).IsPixelSnappingEnabled = true;
        root.UpdateLayout();
        double Destination() => enterAtEnd ? scroll.ScrollableHeight : 0;
        bool Active() => !closing && ReferenceEquals(pendingEntryPage, entered);
        void Land()
        {
            if (!Active()) return;
            StopLanding();
            pendingEntryPage = null;
            pageHost.Opacity = 1;
            if (settings.AnimationsEnabled) AnimateEntry(enterAtEnd ? -40 : 40);
        }
        if (Math.Abs(scroll.VerticalOffset - Destination()) <= 1 / Scale) { Land(); return; }

        // Even a nonanimated ChangeView can finish asynchronously. Keep the
        // old offset invisible and discard late notifications after navigation.
        pageHost.Opacity = 0;
        void Check()
        {
            if (!Active()) return;
            if (Math.Abs(scroll.VerticalOffset - Destination()) <= 1 / Scale) Land();
        }
        landingChanged = (_, args) => { if (!args.IsIntermediate) Check(); };
        scroll.ViewChanged += landingChanged;
        landingTimer = DispatcherQueue.CreateTimer();
        landingTimer.Interval = TimeSpan.FromMilliseconds(450);
        landingTimer.IsRepeating = false;
        landingTimer.Tick += (_, _) =>
        {
            if (!Active()) return;
            scroll.ChangeView(null, Destination(), null, true);
            Land();
        };
        landingTimer.Start();
        scroll.ChangeView(null, Destination(), null, true);
        DispatcherQueue.TryEnqueue(Check);
    }

    void StopLanding()
    {
        landingTimer?.Stop();
        landingTimer = null;
        if (landingChanged != null) scroll.ViewChanged -= landingChanged;
        landingChanged = null;
    }

    void ResetPageEntry()
    {
        StopLanding();
        pendingEntryPage = null;
        var running = pageEntry;
        pageEntry = null;
        pageHost.Opacity = 1;
        foreach (var target in entryTargets) target.Opacity = 1;
        entryTargets.Clear();
        entryOffset.Y = 0;
        running?.Stop();
    }

    void AnimateEntry(double from)
    {
        // Leave the card surfaces opaque. Only their contents fade in.
        void Visit(UIElement element)
        {
            switch (element)
            {
                case CardView row: entryTargets.AddRange(row.EntryFadeTargets); break;
                case InfoBar info:
                    info.ApplyTemplate();
                    if (VisualTreeHelper.GetChildrenCount(info) > 0 &&
                        VisualTreeHelper.GetChild(info, 0) is Border { Child: Panel body })
                        entryTargets.AddRange(body.Children);
                    break;
                case Panel panel: foreach (var child in panel.Children) Visit(child); break;
                case Border { Child: UIElement child }: Visit(child); break;
                default: entryTargets.Add(element); break;
            }
        }
        Visit(pageHost);
        var transition = pageEntry = new Storyboard();
        void Track(DependencyObject target, string property, double start, double end)
        {
            var animation = new DoubleAnimation
            {
                From = start, To = end, Duration = new Duration(TimeSpan.FromMilliseconds(300)),
                EasingFunction = property == "Opacity"
                    ? new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    : new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            transition.Children.Add(animation);
        }
        foreach (var target in entryTargets)
        {
            target.Opacity = 0;
            Track(target, "Opacity", 0, 1);
        }
        entryOffset.Y = from;
        Track(entryOffset, "Y", from, 0);
        transition.Completed += (_, _) => { if (ReferenceEquals(pageEntry, transition)) ResetPageEntry(); };
        transition.Begin();
    }
}
