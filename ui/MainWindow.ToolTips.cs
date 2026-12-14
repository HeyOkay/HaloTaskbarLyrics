using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Windowing;
using Windows.Foundation;

namespace TaskbarLyrics.Preferences;

public sealed partial class MainWindow
{
    // Ephemeron keys do not retain retired page controls through their own
    // tooltip callbacks. No window-wide list of page controls or timer is kept.
    private readonly ConditionalWeakTable<FrameworkElement, SettingsToolTip> controlToolTips = new();

    internal void SetControlToolTip(FrameworkElement owner, string? label, string? hint = null)
        => SetSettingsToolTip(owner, SettingsToolTipPolicy.Content(label, hint), null, false);

    private void SetRailToolTip(Button owner, FrameworkElement glyph, string label, bool collapsedOnly)
        => SetSettingsToolTip(owner, label, glyph, collapsedOnly);

    private void SetSettingsToolTip(FrameworkElement owner, string content, FrameworkElement? glyph, bool collapsedOnly)
    {
        EnsureToolTipWindowLifecycle();
        if (!controlToolTips.TryGetValue(owner, out var registration))
        {
            if (content.Length == 0) return;
            registration = new SettingsToolTip(this, owner);
            controlToolTips.Add(owner, registration);
        }
        registration.Update(content, glyph, collapsedOnly);
    }

    private void RefreshRailToolTips()
    {
        foreach (var item in navigationGlyphs.Values)
            if (controlToolTips.TryGetValue(item.Button, out var tip)) tip.Refresh();
        RefreshHamburgerToolTip();
    }

    private void SetActionToolTips(UIElement? action, string title, string hint)
    {
        if (action is ButtonBase or ComboBox or TextBox)
            SetControlToolTip((FrameworkElement)action, title, hint);
        else if (action is Panel panel)
            foreach (var child in panel.Children) SetActionToolTips(child, title, hint);
    }

    internal static string ToolTipText(UIElement? element) => element switch
    {
        TextBlock text => text.Text,
        Panel panel => string.Join(" ", panel.Children.Select(ToolTipText).Where(text => text.Length > 0)),
        ContentControl { Content: UIElement child } => ToolTipText(child),
        _ => ""
    };

    private SettingsToolTip? activeRailToolTip;
    private readonly Grid railToolTipHosts = new()
    {
        Width = 0, Height = 0, Opacity = 0, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private bool toolTipLifecycleAttached;
    private KeyEventHandler? toolTipKeyHandler;
    private PointerEventHandler? toolTipPointerObserver, toolTipPointerDismiss;

    private void EnsureToolTipWindowLifecycle()
    {
        if (toolTipLifecycleAttached) return;
        toolTipLifecycleAttached = true;
        root.Children.Add(railToolTipHosts);
        Activated += OnToolTipWindowActivated;
        AppWindow.Changed += OnToolTipWindowChanged;
        Closed += OnToolTipWindowClosed;
        toolTipKeyHandler = (_, args) =>
        {
            if (args.Key is Windows.System.VirtualKey.Control or Windows.System.VirtualKey.Escape) activeRailToolTip?.CancelHover();
        };
        root.AddHandler(UIElement.KeyDownEvent, toolTipKeyHandler, true);
        // A manually opened tip has no native mouse safe-zone timer. Observe
        // the whole root, including handled/captured input, so a missed owner
        // exit cannot leave a tip stranded over another control.
        toolTipPointerObserver = (_, args) => activeRailToolTip?.ObservePointer(args);
        toolTipPointerDismiss = (_, _) => DismissRailToolTip();
        root.AddHandler(UIElement.PointerMovedEvent, toolTipPointerObserver, true);
        root.AddHandler(UIElement.PointerEnteredEvent, toolTipPointerObserver, true);
        foreach (var routed in ToolTipDismissEvents()) root.AddHandler(routed, toolTipPointerDismiss, true);
        root.Unloaded += OnToolTipRootUnloaded;
    }
    private static RoutedEvent[] ToolTipDismissEvents() =>
        [UIElement.PointerExitedEvent, UIElement.PointerPressedEvent, UIElement.PointerWheelChangedEvent,
         UIElement.PointerCanceledEvent, UIElement.PointerCaptureLostEvent];
    private void DismissRailToolTip() => activeRailToolTip?.CancelHover();
    private void OnToolTipRootUnloaded(object sender, RoutedEventArgs args) => DismissRailToolTip();
    private void OnToolTipWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) DismissRailToolTip();
    }
    private void OnToolTipWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange ||
            args.DidVisibilityChange && !AppWindow.IsVisible) DismissRailToolTip();
    }
    private void OnToolTipWindowClosed(object sender, WindowEventArgs args)
    {
        activeRailToolTip?.CancelHover();
        Activated -= OnToolTipWindowActivated;
        AppWindow.Changed -= OnToolTipWindowChanged;
        Closed -= OnToolTipWindowClosed;
        if (toolTipKeyHandler is not null) root.RemoveHandler(UIElement.KeyDownEvent, toolTipKeyHandler);
        if (toolTipPointerObserver is not null)
        {
            root.RemoveHandler(UIElement.PointerMovedEvent, toolTipPointerObserver);
            root.RemoveHandler(UIElement.PointerEnteredEvent, toolTipPointerObserver);
        }
        if (toolTipPointerDismiss is not null)
            foreach (var routed in ToolTipDismissEvents()) root.RemoveHandler(routed, toolTipPointerDismiss);
        root.Unloaded -= OnToolTipRootUnloaded;
    }
    private void RefreshHamburgerToolTip()
    {
        if (hamburger is { Content: FrameworkElement glyph })
            SetRailToolTip(hamburger, glyph, MenuName, collapsedOnly: false);
    }

    private sealed class SettingsToolTip
    {
        private readonly MainWindow window;
        private readonly FrameworkElement owner;
        private readonly ToolTip tip = new();
        // Register with a nonvisual host so native ToolTip retains its owner/root
        // machinery, but never receives automatic mouse-position placement.
        private readonly Grid host = new() { IsHitTestVisible = false };
        private SettingsToolTipHoverSession? hover;
        private FrameworkElement? glyph, registeredHost;
        private string content = "", suppliedHelp = "";
        private bool collapsedOnly, loaded, watchingLayout, railTipShown;

        internal SettingsToolTip(MainWindow window, FrameworkElement owner)
        {
            this.window = window;
            this.owner = owner;
            tip.CornerRadius = new(15);
            tip.FontFamily = BodyFont;
            owner.PointerEntered += OnPointerEntered;
            owner.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(OnPointerExited), true);
            owner.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
            owner.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);
            owner.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnPointerCanceled), true);
            owner.GotFocus += OnGotFocus;
            owner.LostFocus += OnLostFocus;
            owner.Loaded += OnLoaded;
            owner.Unloaded += OnUnloaded;
            if (owner.IsLoaded) StartWatching();
        }

        internal void Update(string text, FrameworkElement? anchor, bool navigationOnly)
        {
            content = text;
            if (!ReferenceEquals(glyph, anchor))
            {
                CancelHover();
                if (loaded && glyph is not null) glyph.SizeChanged -= OnSizeChanged;
                glyph = anchor;
                if (loaded && glyph is not null) glyph.SizeChanged += OnSizeChanged;
            }
            collapsedOnly = navigationOnly;
            if (!Equals(tip.Content, content)) tip.Content = content;
            if (glyph is not null)
            {
                // Preserve equivalent screen-reader help when the native service
                // is registered on our nonvisual host instead of the real button.
                string help = AutomationProperties.GetHelpText(owner);
                if (help.Length == 0 || help == suppliedHelp)
                {
                    AutomationProperties.SetHelpText(owner, content);
                    suppliedHelp = content;
                }
            }
            Refresh();
        }

        internal void Refresh()
        {
            bool enabled = loaded && SettingsToolTipPolicy.ShouldShow(collapsedOnly, window.expanded, content);
            FrameworkElement desiredHost = glyph is null ? owner : host;
            if (registeredHost is not null && (!enabled || !ReferenceEquals(registeredHost, desiredHost)))
            {
                CancelHover();
                ToolTipService.SetToolTip(registeredHost, null);
                registeredHost.ClearValue(ToolTipService.PlacementTargetProperty);
                registeredHost = null;
                window.railToolTipHosts.Children.Remove(host);
            }
            if (!enabled) { CancelHover(); StopWatchingLayout(); }
            tip.IsEnabled = enabled;
            if (!enabled) return;
            tip.PlacementTarget = owner;
            if (glyph is not null && !window.railToolTipHosts.Children.Contains(host)) window.railToolTipHosts.Children.Add(host);
            host.RequestedTheme = window.root.RequestedTheme;
            ToolTipService.SetPlacementTarget(desiredHost, owner);
            RefreshGeometry();
            if (registeredHost is null)
            {
                ToolTipService.SetToolTip(desiredHost, tip);
                registeredHost = desiredHost;
            }
        }

        private void RefreshGeometry()
        {
            if (owner.ActualWidth <= 0 || owner.ActualHeight <= 0) return;
            Rect rect;
            FrameworkElement target = glyph is null ? owner : host;
            if (glyph is not null)
            {
                SettingsToolTipPolicy.Anchor? actual = null;
                if (glyph.IsLoaded && glyph.ActualWidth > 0 && glyph.ActualHeight > 0)
                {
                    var bounds = glyph.TransformToVisual(owner).TransformBounds(new Rect(0, 0, glyph.ActualWidth, glyph.ActualHeight));
                    actual = new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
                }
                var anchor = SettingsToolTipPolicy.RailAnchor(owner.ActualWidth, owner.ActualHeight, actual);
                double rootY = owner.TransformToVisual(window.root).TransformPoint(new Point()).Y;
                anchor = SettingsToolTipPolicy.SnapRailAnchor(anchor, rootY);
                rect = new(anchor.X, anchor.Y, anchor.Width, anchor.Height);
                tip.Placement = PlacementMode.Right;
                ToolTipService.SetPlacement(target, PlacementMode.Right);
                tip.HorizontalOffset = SettingsToolTipPolicy.RailGap;
                tip.VerticalOffset = 0;
            }
            else
            {
                rect = new(0, 0, owner.ActualWidth, owner.ActualHeight);
                tip.Placement = PlacementMode.Bottom;
                ToolTipService.SetPlacement(target, PlacementMode.Bottom);
                tip.HorizontalOffset = 0;
                tip.VerticalOffset = SettingsToolTipPolicy.ControlGap;
            }
            if (tip.PlacementRect is not Rect current || !current.Equals(rect)) tip.PlacementRect = rect;
        }

        private bool CanShowRailTip() => glyph is not null && loaded && owner.IsLoaded && tip.IsEnabled &&
            registeredHost is not null && window.AppWindow.IsVisible && !window.closing;
        internal Task BeginHoverAsync()
        {
            if (!CanShowRailTip()) return Task.CompletedTask;
            if (!ReferenceEquals(window.activeRailToolTip, this))
            {
                window.activeRailToolTip?.CancelHover();
                window.activeRailToolTip = this;
            }
            hover ??= new(CanShowRailTip, ShowRailTip, HideRailTip);
            return hover.EnterAsync();
        }
        internal void CancelHover() { if (hover is not null) hover.Leave(); else HideRailTip(); }
        internal void ObservePointer(PointerRoutedEventArgs args) => ObservePointer(args.GetCurrentPoint(owner).Position);
        internal void ObservePointer(Point point)
        {
            if (!SettingsToolTipPolicy.ContainsPointer(owner.ActualWidth, owner.ActualHeight, point.X, point.Y)) CancelHover();
        }
        private void ShowRailTip() { RefreshGeometry(); railTipShown = true; tip.IsOpen = true; }
        private void HideRailTip()
        {
            railTipShown = false;
            tip.IsOpen = false;
            StopWatchingLayout();
            if (ReferenceEquals(window.activeRailToolTip, this)) window.activeRailToolTip = null;
        }
        private async void OnPointerEntered(object sender, PointerRoutedEventArgs args)
        {
            if (glyph is null) return;
            await BeginHoverAsync();
        }
        private void OnPointerExited(object sender, PointerRoutedEventArgs args)
        {
            if (glyph is null) return;
            // Exit is authoritative. Its last point may still be inside after a
            // capture/hit-test change; do not turn that into an ignored exit.
            CancelHover();
        }
        private void OnPointerPressed(object sender, PointerRoutedEventArgs args) { if (glyph is not null) CancelHover(); }
        private void OnPointerCanceled(object sender, PointerRoutedEventArgs args) { if (glyph is not null) CancelHover(); }
        private async void OnGotFocus(object sender, RoutedEventArgs args)
        {
            if (glyph is not null && owner is Control { FocusState: FocusState.Keyboard }) await BeginHoverAsync();
        }
        private void OnLostFocus(object sender, RoutedEventArgs args) { if (glyph is not null) CancelHover(); }
        private void OnLoaded(object sender, RoutedEventArgs args) { StartWatching(); Refresh(); }
        private void StartWatching()
        {
            if (loaded) return;
            loaded = true;
            owner.SizeChanged += OnSizeChanged;
            if (glyph is not null) glyph.SizeChanged += OnSizeChanged;
            tip.Opened += OnOpened;
            tip.Closed += OnClosed;
        }
        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            if (!loaded) return;
            loaded = false;
            Refresh();
            owner.SizeChanged -= OnSizeChanged;
            if (glyph is not null) glyph.SizeChanged -= OnSizeChanged;
            tip.Opened -= OnOpened;
            tip.Closed -= OnClosed;
            tip.PlacementTarget = null;
        }
        private void OnSizeChanged(object sender, SizeChangedEventArgs args) => RefreshGeometry();
        private void OnOpened(object sender, RoutedEventArgs args)
        {
            RefreshGeometry();
            if (!watchingLayout)
            {
                watchingLayout = true;
                owner.LayoutUpdated += OnLayoutUpdated;
            }
        }
        private void OnClosed(object sender, RoutedEventArgs args)
        {
            // Native dismissal must also retire our entry session. Otherwise a
            // later entry reuses the completed task and cannot reopen the tip.
            if (tip.IsOpen) return;
            if (railTipShown) CancelHover();
            else StopWatchingLayout(); // An old close animation must not cancel a newer pending entry.
        }
        private void OnLayoutUpdated(object? sender, object args) => RefreshGeometry();
        private void StopWatchingLayout()
        {
            if (!watchingLayout) return;
            watchingLayout = false;
            owner.LayoutUpdated -= OnLayoutUpdated;
        }
    }
}

// DIP-only tooltip policy, shared with the non-XAML tests.
internal static class SettingsToolTipPolicy
{
    internal const double RailGap = 4;
    internal const double ControlGap = 8;
    internal const int HoverDelayMilliseconds = 150;
    internal const double GlyphSize = 20;
    internal readonly record struct Anchor(double X, double Y, double Width, double Height);

    internal static string Content(string? label, string? hint = null)
    {
        label = label?.Trim() ?? "";
        hint = hint?.Trim() ?? "";
        return hint.Length == 0 || hint == label ? label : label.Length == 0 ? hint : label + "\n" + hint;
    }


    internal static bool ShouldShow(bool collapsedOnly, bool expanded, string content)
        => content.Length > 0 && (!collapsedOnly || !expanded);

    internal static bool ContainsPointer(double width, double height, double x, double y)
        => double.IsFinite(width) && double.IsFinite(height) && double.IsFinite(x) && double.IsFinite(y) &&
           width > 0 && height > 0 && x >= 0 && y >= 0 && x < width && y < height;

    internal static Anchor GlyphAnchor(double ownerWidth, double ownerHeight, Anchor? actual)
    {
        if (actual is { } a && double.IsFinite(a.X) && double.IsFinite(a.Y) &&
            double.IsFinite(a.Width) && double.IsFinite(a.Height) && a.Width > 0 && a.Height > 0)
            return a;
        // The rail has no text while its tooltip is enabled. A not-yet-arranged
        // glyph therefore falls back to the same centred 20-DIP icon slot.
        return new((ownerWidth - GlyphSize) / 2, (ownerHeight - GlyphSize) / 2, GlyphSize, GlyphSize);
    }

    internal static Anchor RailAnchor(double ownerWidth, double ownerHeight, Anchor? actual)
    {
        var glyph = GlyphAnchor(ownerWidth, ownerHeight, actual);
        // The highlight spans the entire button, including its side padding.
        // Clear that edge while retaining the actual glyph's vertical centre.
        double centre = glyph.Y + glyph.Height / 2;
        double halfHeight = Math.Max(centre, ownerHeight - centre);
        return new(0, centre - halfHeight, ownerWidth, halfHeight * 2);
    }

    internal static Anchor SnapRailAnchor(Anchor anchor, double ownerRootY)
    {
        // Native ToolTip positioning casts root-relative rect edges to integer
        // DIPs before centring. Snap its centre first, rather than losing two
        // different fractions at the top/bottom edges (notably at125% DPI).
        double centre = Math.Round(ownerRootY + anchor.Y + anchor.Height / 2);
        double half = Math.Ceiling(anchor.Height / 2 + .5);
        // WinRT transforms use float precision. Keep an integer edge from landing
        // infinitesimally below that integer before the native truncation.
        const double transformEpsilon = .001;
        return new(anchor.X, centre - ownerRootY - half + transformEpsilon, anchor.Width, half * 2);
    }
}

// UI-thread session. One cancellable delay per entry, never per pointer move.
internal sealed class SettingsToolTipHoverSession(
    Func<bool> canShow, Action show, Action hide,
    Func<CancellationToken, Task>? wait = null)
{
    private readonly Func<CancellationToken, Task> delay = wait ??
        (token => Task.Delay(SettingsToolTipPolicy.HoverDelayMilliseconds, token));
    private CancellationTokenSource? pending;
    private Task current = Task.CompletedTask;
    private bool entered;

    internal Task EnterAsync()
    {
        if (entered) return current;
        entered = true;
        var ticket = new CancellationTokenSource();
        pending = ticket;
        current = ShowAfterDelayAsync(ticket);
        return current;
    }

    internal void Leave()
    {
        entered = false;
        var ticket = pending;
        pending = null;
        ticket?.Cancel();
        current = Task.CompletedTask;
        hide();
    }

    private async Task ShowAfterDelayAsync(CancellationTokenSource ticket)
    {
        try
        {
            await delay(ticket.Token);
            if (ReferenceEquals(pending, ticket) && entered && canShow()) show();
        }
        catch (OperationCanceledException) when (ticket.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(pending, ticket)) pending = null;
            ticket.Dispose();
        }
    }
}
