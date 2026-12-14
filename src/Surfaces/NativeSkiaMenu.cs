using HaloBattery.Core.Presentation;
using TaskbarLyrics;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace HaloBattery.Host.Surfaces;

/// <summary>HaloBattery's native menu tree, adapted to the lyrics application's
/// commands, non-interactive captions, separators and in-place steppers.</summary>
internal sealed partial class NativeSkiaMenu
{
    readonly SynchronizationContext? dispatcher = SynchronizationContext.Current;
    readonly List<Level> levels = [];
    readonly HashSet<Level> owned = [];
    readonly NativeMenuHoverState hover = new();
    NativeSurfaceDismiss? dismiss;
    POINT anchor;
    RECT work;
    TrayTaskbarEdge edge;
    bool rearranging;
    bool keyboardSelection;
    POINT? previousPointer;

    internal bool IsOpen => levels.Count != 0;
    internal void Tick()
    {
        if (IsOpen) levels[0].TickHeader();
    }
    internal bool IsPresented => IsOpen || owned.Any(level => level.FromWidget && level.IsClosing);
    void Post(Action callback)
    {
        if (dispatcher == null) callback();
        else dispatcher.Post(static state => ((Action)state!).Invoke(), callback);
    }

    internal void Show(POINT anchor, IReadOnlyList<MenuEntry> entries, Func<int,int,bool>? contextAnchor = null)
    {
        if (entries.Count == 0) return;
        this.anchor = anchor;
        previousPointer = null;
        keyboardSelection = false;
        float scale = MeasureMonitor();
        CancelHover();
        dismiss?.Dispose();
        dismiss = null;

        try
        {
            Level root;
            if (IsOpen)
            {
                root = levels[0];
                CloseDescendants(root, false);
                root.Replace(entries, scale);
            }
            else
            {
                // A new request may arrive during the previous exit animation.
                foreach (var old in owned.ToArray()) old.Dispose();
                root = Create(entries, scale);
                root.FromWidget = true;
            }

            root.ShowPanel(Position(0), Theme.IsLight, false);
            dismiss = new NativeSurfaceDismiss(Post, hwnd => owned.Any(level => level.OwnsWindow(hwnd)),
                (x, y) => PointerWindow(x, y) != null, () => Hide(), contextAnchor, independentMouse: true);
            SetForegroundWindow(root.Handle);
            SetFocus(root.Handle);
            NativeSkiaSurface.RestackLiveSurfaces();
        }
        catch
        {
            Hide(false);
            throw;
        }
    }

    float MeasureMonitor()
    {
        var monitor = PopupAnchor(anchor.X, anchor.Y);
        work = monitor.Work;
        edge = monitor.Edge;
        return monitor.Dpi / 96f;
    }

    Level Create(IReadOnlyList<MenuEntry> entries, float scale)
    {
        var level = new Level(this);
        try { level.Replace(entries, scale); }
        catch { level.Dispose(); throw; }
        levels.Add(level);
        owned.Add(level);
        // The panel slides under a stationary cursor. USER need not send a
        // second mouse move when the final row settles under the pointer.
        void CheckSettledPointer()
        {
            if (level.IsEntering) return;
            level.FramePresented -= CheckSettledPointer;
            if (level.IsClosing || !level.IsVisible) return;
            Post(() =>
            {
                if (!keyboardSelection && levels.Contains(level)) PointerActivity();
            });
        }
        level.FramePresented += CheckSettledPointer;
        level.Hidden += () =>
        {
            level.FramePresented -= CheckSettledPointer;
            owned.Remove(level);
            level.Dispose();
        };
        return level;
    }

    internal void Hide(bool animated = true)
    {
        CancelHover();
        dismiss?.Dispose();
        dismiss = null;
        var outgoing = levels.ToArray();
        levels.Clear();
        // Detach first. DestroyWindow on an owner also destroys its popups,
        // even if their individual exit animations are still in flight.
        foreach (var level in outgoing)
            if (level.Handle != 0) SetWindowLongPtrW(level.Handle, -8, 0);
        foreach (var level in outgoing.Reverse())
            if (level.IsVisible) level.Hide(animated);
            else { owned.Remove(level); level.Dispose(); }
    }

    RECT Position(int depth)
    {
        var level = levels[depth];
        if (depth == 0)
        {
            var p = TrayPopupPlacement.AtEdge(anchor.X, anchor.Y, level.Width, level.Height,
                new(work.Left, work.Top, work.Width, work.Height), edge, (uint)Math.Round(level.LayoutScale * 96));
            return new(p.X, p.Y, p.X + p.Width, p.Y + p.Height);
        }
        var parent = levels[depth - 1];
        return NativeMenuGeometry.Child(parent.Target, work, parent.RowTop(parent.ChildRow!.Value),
            level.Width, level.Height, level.LayoutScale);
    }

    void RelayoutForDpi()
    {
        if (rearranging || !IsOpen) return;
        rearranging = true;
        try
        {
            CancelHover();
            float scale = MeasureMonitor();
            for (int i = 0; i < levels.Count; i++)
            {
                levels[i].Relayout(scale);
                levels[i].MovePanel(Position(i));
            }
        }
        finally { rearranging = false; }
    }

    void OpenChild(Level parent, int row, bool keyboard)
    {
        CancelHover();
        int depth = levels.IndexOf(parent);
        if (depth < 0 || parent.Entries[row].Children is not { Count: > 0 } children) return;
        parent.EnsureRowVisible(row);
        if (parent.ChildRow == row && depth + 1 < levels.Count) return;
        CloseDescendants(parent, false);
        var child = Create(children, parent.Scale);
        // The child's footprint can extend under a pinned window even when
        // the root is unobstructed. Apply the same taskbar stacking check.
        child.FromWidget = parent.FromWidget;
        parent.ChildRow = row;
        parent.Refresh();
        try
        {
            child.ShowPanel(Position(depth + 1), parent.Light, true);
            SetWindowLongPtrW(child.Handle, -8, parent.Handle);
            if (keyboard) child.MoveSelection(1);
            NativeSkiaSurface.RestackLiveSurfaces();
            if (Diag.Enabled)
            {
                var rect = Bounds(child.Handle);
                Diag.Write($"Menu child row={row} hwnd={child.Handle} at {rect.Left},{rect.Top} {rect.Width}x{rect.Height}");
            }
        }
        catch (Exception error)
        {
            CloseDescendants(parent, false);
            App.Log(error.ToString());
        }
    }

    void CloseDescendants(Level parent, bool animated)
    {
        int depth = levels.IndexOf(parent);
        if (depth < 0 || depth + 1 == levels.Count) return;
        for (int i = levels.Count - 1; i > depth; i--)
        {
            var child = levels[i];
            levels.RemoveAt(i);
            if (child.Handle != 0)
            {
                if (GetForegroundWindow() == child.Handle) SetFocus(parent.Handle);
                SetWindowLongPtrW(child.Handle, -8, 0);
            }
            if (child.IsVisible) child.Hide(animated);
            else { owned.Remove(child); child.Dispose(); }
        }
        parent.ChildRow = null;
        parent.Refresh();
        NativeSkiaSurface.RestackLiveSurfaces();
    }

    void Activate(Level level, int index, int step = 0, bool keyboard = false)
    {
        if (!levels.Contains(level)) return;
        CancelHover();
        var entry = level.Entries[index];
        if (!entry.Enabled || entry.IsSeparator || entry.IsHeader) return;
        if (entry.Children is { Count: > 0 }) { OpenChild(level, index, keyboard); return; }
        if (entry.Value != null)
        {
            if (step == 0) return;
            try { (step > 0 ? entry.Increase : entry.Decrease)?.Invoke(); }
            catch (Exception error) { App.Log(error.ToString()); }
            level.Refresh(valueChanged: true);
            return;
        }

        Hide();
        // Modal WPF commands and shutdown must run outside the native WndProc.
        if (entry.Action != null) Post(entry.Action);
    }

    void Key(uint key)
    {
        if (!IsOpen) return;
        keyboardSelection = true;
        CancelHover();
        var level = levels[^1];
        if (level.Selected is { } current && level.Entries[current].Value != null)
        {
            switch (key)
            {
                case 0x25: case 0x6D: case 0xBD: Activate(level, current, -1); return;
                case 0x27: case 0x6B: case 0xBB: Activate(level, current, 1); return;
            }
        }
        switch (key)
        {
            case 0x28: level.MoveSelection(1); break;
            case 0x26: level.MoveSelection(-1); break;
            case 0x24: level.SelectBoundary(false); break;
            case 0x23: level.SelectBoundary(true); break;
            case 0x21: level.MovePage(-1); break;
            case 0x22: level.MovePage(1); break;
            case 0x27:
                if (level.Selected is { } row) OpenChild(level, row, true);
                break;
            case 0x25: case 0x1B:
                if (levels.Count > 1)
                {
                    var parent = levels[^2];
                    int? selected = parent.ChildRow;
                    CloseDescendants(parent, true);
                    parent.Select(selected);
                }
                else if (key == 0x1B) Hide();
                break;
            case 0x0D: case 0x20:
                if (level.Selected is { } index) Activate(level, index, keyboard: true);
                break;
        }
    }

    void CancelHover()
    {
        if (hover.Kind == null) return;
        foreach (var level in owned) level.CancelHoverTimer();
        hover.Cancel();
    }

    void Schedule(Level source, int? row, Action action, NativeMenuHoverKind purpose = NativeMenuHoverKind.Open)
    {
        if (hover.Matches(source, row, purpose))
        {
            // A stream of mouse moves can reach the deadline before the tick.
            if (hover.RemainingMs == 0)
            {
                source.CancelHoverTimer();
                FireHover(source);
            }
            return;
        }
        CancelHover();
        hover.Schedule(source, row, action, purpose);
        source.BeginHoverTimer((uint)hover.RemainingMs);
    }

    void FireHover(Level level)
    {
        if (!hover.IsScheduledFor(level)) return;
        int remaining = hover.RemainingMs;
        if (remaining > 0) { level.BeginHoverTimer((uint)remaining); return; }
        var action = hover.Take(level);
        if (IsOpen) action?.Invoke();
    }

    Level? PointerWindow(int x, int y) => levels.LastOrDefault(level => level.ContainsVisualPoint(x, y));

    void PointerActivity()
    {
        if (!IsOpen || !GetCursorPos(out var point)) return;
        keyboardSelection = false;
        var level = PointerWindow(point.X, point.Y);
        int? depth = null, row = null;
        int step = 0;
        if (level != null)
        {
            depth = levels.IndexOf(level);
            var rect = Bounds(level.Handle);
            float x = (point.X - rect.Left) / level.Scale;
            row = level.Hit(x, (point.Y - rect.Top) / level.Scale);
            step = level.StepAt(row, x);
        }

        // As in Halo, switching to a plain command immediately removes the
        // child. Preserve the crossing grace only while heading into Sync.
        bool crossing = false;
        if (previousPointer is { } previous && depth is { } d && d + 1 < levels.Count)
        {
            var child = levels[d + 1].Target;
            bool right = child.Left > levels[d].Target.Left;
            int dx = right ? point.X - previous.X : previous.X - point.X;
            crossing = dx > 0 || dx == 0 && hover.Kind == NativeMenuHoverKind.Close;
        }
        previousPointer = point;
        var plan = NativeMenuPointerPolicy.Evaluate(levels.Count, depth, row, level?.ChildRow,
            row is { } index && level!.Entries[index].Children is { Count: > 0 }, crossing);
        foreach (var other in levels)
            if (other != level) other.Select(null);
        level?.Select(row, step: step);

        if (plan.ImmediateCloseDepth is { } immediate) CloseDescendants(levels[immediate], false);
        switch (plan.Delay)
        {
            case NativeMenuHoverKind.Open:
                int openingRow = row!.Value;
                Schedule(level!, openingRow, () =>
                {
                    if (PointerAt(level!, openingRow)) OpenChild(level!, openingRow, false);
                });
                break;
            case NativeMenuHoverKind.Close:
                Schedule(level!, null, () =>
                {
                    if (PointerAllowsCloseAfter(level!)) CloseDescendants(level!, true);
                }, NativeMenuHoverKind.Close);
                break;
            case NativeMenuHoverKind.DeepClose:
                int opener = row!.Value;
                var child = levels[plan.DelayedCloseDepth!.Value];
                Schedule(level!, opener, () =>
                {
                    if (levels.Contains(child) && PointerAt(level!, opener)) CloseDescendants(child, true);
                }, NativeMenuHoverKind.DeepClose);
                break;
            case NativeMenuHoverKind.Outside:
                var root = levels[0];
                Schedule(root, null, () =>
                {
                    if (GetCursorPos(out var latest) && PointerWindow(latest.X, latest.Y) == null)
                        CloseDescendants(root, true);
                }, NativeMenuHoverKind.Outside);
                break;
            default:
                CancelHover();
                break;
        }
    }

    bool PointerAt(Level level, int row)
    {
        if (!GetCursorPos(out var point) || PointerWindow(point.X, point.Y) != level) return false;
        var rect = Bounds(level.Handle);
        return level.Hit((point.X - rect.Left) / level.Scale, (point.Y - rect.Top) / level.Scale) == row;
    }

    bool PointerAllowsCloseAfter(Level level)
    {
        if (!levels.Contains(level) || !GetCursorPos(out var point)) return false;
        var hit = PointerWindow(point.X, point.Y);
        if (hit == null) return true;
        if (hit != level) return false;
        var rect = Bounds(level.Handle);
        return level.ChildRow == null ||
            level.Hit((point.X - rect.Left) / level.Scale, (point.Y - rect.Top) / level.Scale) != level.ChildRow;
    }
}

internal static class NativeMenuGeometry
{
    internal static RECT Child(RECT parent, RECT work, float rowTop, int width, int height, float scale)
    {
        // Halo's submenu uses a 2 DIP overlap and a 5 DIP rise,
        // starting at the selected row's 1 DIP highlight inset.
        int overlap = (int)Math.Round(2 * scale), rise = (int)Math.Round(5 * scale);
        int x = parent.Right - overlap;
        if (x + width > work.Right) x = parent.Left - width + overlap;
        width = Math.Min(width, Math.Max(1, work.Width));
        height = Math.Min(height, Math.Max(1, work.Height));
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        int y = Math.Clamp(parent.Top + (int)Math.Round((rowTop + 1) * scale) - rise,
            work.Top, Math.Max(work.Top, work.Bottom - height));
        return new(x, y, x + width, y + height);
    }
}
