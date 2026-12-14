// Adapted from HeyOkay/HaloBattery at 773f808.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    private int navigationWheelRemainder;
    private readonly WheelNavigationGuard wheelNavigationGuard = new();
    private bool PageEntryBlocksWheel => pendingEntryPage is not null || pageEntry is not null;
    private UIElement? observedContentWheelHost;
    private PointerRoutedEventArgs? observedContentWheel;

    private bool DiscardNavigationWheel()
    {
        if (!wheelNavigationGuard.Consume(Environment.TickCount64, PageEntryBlocksWheel || pendingOverscrollNavigation is not null)) return false;
        navigationWheelRemainder = 0;
        return true;
    }

    private void ArmWheelNavigation(long now) => wheelNavigationGuard.Arm(now);

    private void AttachPageWheelNavigation(UIElement navigation)
    {
        if (navigation is Panel panel) panel.Background = Brush("#00000000");
        navigation.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(NavigationWheelChanged), true);
        overscrollHost.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(ContentWheelChanged), true);
    }

    private bool WheelDelta(PointerRoutedEventArgs args, out int delta)
    {
        var properties = args.GetCurrentPoint(root).Properties;
        delta = properties.MouseWheelDelta;
        return !closing && IsPlainVerticalWheel(delta, properties.IsHorizontalMouseWheel, args.KeyModifiers);
    }

    private static bool IsPlainVerticalWheel(int delta, bool horizontal, VirtualKeyModifiers modifiers) =>
        delta != 0 && !horizontal && modifiers == VirtualKeyModifiers.None;

    private void AttachContentWheelNavigation(UIElement host)
    {
        // Observe boundaries before the ScrollViewer's native wheel handler.
        // Interior input remains unhandled so DirectManipulation owns its
        // distance, accumulation and animation; arrow-key line units do not
        // describe mouse-wheel scrolling.
        // microsoft/microsoft-ui-xaml, ScrollViewer_Partial.cpp:2614-2620.
        host.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(ContentWheelNavigationChanged), true);
        if (host is FrameworkElement element)
            element.Unloaded += (_, _) => { if (ReferenceEquals(observedContentWheelHost, host)) ResetContentWheelObservation(); };
    }

    private void ResetContentWheelObservation()
    {
        observedContentWheelHost = null;
        observedContentWheel = null;
    }

    private static bool ContentWheelBelongsToPage(DependencyObject? source, ScrollViewer pageScroll, DependencyObject stop)
    {
        for (var node = source; node is not null && node != stop; node = VisualTreeHelper.GetParent(node))
            if (node is ComboBox or ComboBoxItem or TextBox or PasswordBox or RichEditBox or Slider or NumberBox or ListViewBase or ScrollBar ||
                node is ScrollViewer nested && !ReferenceEquals(nested, pageScroll)) return false;
        return true;
    }

    private void ContentWheelNavigationChanged(object sender, PointerRoutedEventArgs args)
    {
        if (DiscardNavigationWheel()) { args.Handled = true; return; }
        if (args.Handled || !WheelDelta(args, out var delta)) return;
        if (!ContentWheelBelongsToPage(args.OriginalSource as DependencyObject, scroll, (DependencyObject)sender))
        {
            CancelOverscroll();
            return;
        }
        observedContentWheelHost = (UIElement)sender;
        observedContentWheel = args;
        // Record both consumed and passed-through packets. The outer frame
        // must not feed this original delta into overscroll a second time.
        if (ObserveContentWheelNavigation(scroll, delta)) args.Handled = true;
    }

    private bool ObserveContentWheelNavigation(ScrollViewer scroll, int delta)
    {
        if (DiscardNavigationWheel()) return true;
        if (closing || delta == 0) return false;
        return HandleContentOverscroll(delta, scroll.VerticalOffset, scroll.ScrollableHeight);
    }

    private void NavigationWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (DiscardNavigationWheel()) { args.Handled = true; return; }
        if (!WheelDelta(args, out var delta)) return;
        args.Handled = true;
        AdvanceWheelPage(delta, ref navigationWheelRemainder);
    }

    private void ContentWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (DiscardNavigationWheel()) { args.Handled = true; return; }
        // The inner host already observed this packet before native scrolling,
        // including interior packets it deliberately left unhandled. Empty
        // viewport events still reach this fallback boundary observer.
        if (ReferenceEquals(args, observedContentWheel)) { ResetContentWheelObservation(); return; }
        if (!WheelDelta(args, out var delta)) return;
        // Native editors and pickers keep their own wheel behavior.
        if (!ContentWheelBelongsToPage(args.OriginalSource as DependencyObject, scroll, overscrollHost))
        {
            CancelOverscroll();
            return;
        }
        FeedContentOverscroll(delta, scroll, args);
    }

    private bool AdvanceWheelPage(int delta, ref int remainder)
    {
        if (DiscardNavigationWheel()) { remainder = 0; return false; }
        if (delta == 0 || closing) return false;
        if (Math.Sign(delta) != Math.Sign(remainder)) remainder = 0;
        // Accumulate high-resolution wheel packets without queuing navigation.
        remainder += Math.Clamp(delta, -12000, 12000);
        var steps = remainder / 120;
        remainder %= 120;
        if (steps == 0) return false;
        var pages = Pages().Select(page => page.Id).ToArray();
        if (pages.Length == 0) return false;
        var index = Math.Max(0, Array.IndexOf(pages, current));
        var next = Math.Clamp(index - steps, 0, pages.Length - 1);
        if (next == index) return false;
        ArmWheelNavigation(Environment.TickCount64);
        Navigate(pages[next], true, preserveWheelBurst: true);
        return true;
    }
}
