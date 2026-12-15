using System.IO;
using System.Runtime.InteropServices;

namespace TaskbarLyrics;

internal enum Rating { Like, Dislike }

// Pointer capture belongs to the track and source. A background accessibility
// read can complete between mouse down and up without invalidating the click.
internal readonly record struct RatingTarget(TrackInfo Song, int Selection)
{
    internal bool Matches(TrackInfo? song, int selection) => Selection == selection &&
        song != null && Song.SessionVersion == song.SessionVersion && Song.Identity == song.Identity &&
        Song.Source == song.Source && Song.Artist == song.Artist && Song.Title == song.Title;
}

internal readonly record struct PlayerRatings(bool? Like, bool? Dislike, nint RestoreWindow = 0)
{
    internal bool? this[Rating kind] => kind == Rating.Like ? Like : Dislike;
    internal bool NeedsRestore => RestoreWindow != 0;
    internal bool Unknown => Like == null && Dislike == null;
    // A frozen renderer can still have the pre-click state, but it can
    // also have newer data after an external edit. Protect only a pending
    // local change. Missing fields never mean "unselected".
    internal PlayerRatings Merge(PlayerRatings? reading, bool pending = false)
    {
        if (reading is not { } next) return this;
        if (pending && next.NeedsRestore)
            return new(Like ?? next.Like, Dislike ?? next.Dislike, next.RestoreWindow);
        return new(next.Like ?? (next.Dislike == true ? false : Like),
            next.Dislike ?? (next.Like == true ? false : Dislike), next.RestoreWindow);
    }
    internal PlayerRatings WithRating(Rating kind, bool enabled) => kind == Rating.Like
        ? new(enabled, enabled && Dislike.HasValue ? false : Dislike)
        : new(enabled && Like.HasValue ? false : Like, enabled);
}

// Read the local Electron player's accessibility tree on a worker. The
// main window keeps its MSAA tree even when the child renderer HWND goes away.
internal static class YandexLike
{
    static readonly SemaphoreSlim gate = new(1, 1);

    internal static bool Supports(TrackInfo track) => track.Identity == null &&
        string.Equals(track.Source, "ru.yandex.desktop.music", StringComparison.OrdinalIgnoreCase);

    internal static Task<PlayerRatings?> ReadAsync(string title, string artist) =>
        Task.Run(() => Access(title, artist, null, false));

    // A user click may arrive before the first poll, during a transient
    // empty read or while the minimized player still lists the old track.
    // Only an awake, validated control can supply the state to toggle.
    internal static async Task<PlayerRatings?> ResolveClickAsync(Rating kind, nint cachedWindow,
        Func<bool> current, Func<Task<PlayerRatings?>> read, Action<nint> restore)
    {
        nint requested = 0;
        if (cachedWindow != 0 && current())
        {
            restore(cachedWindow);
            requested = cachedWindow;
        }
        for (int attempt = 0; attempt < 8 && current(); attempt++)
        {
            if (attempt > 0 || requested != 0) await Task.Delay(attempt < 2 ? 85 : 130);
            if (!current()) break;
            var value = await read();
            if (!current()) break;
            if (value is not { } pair) continue;
            if (!pair.NeedsRestore)
            {
                if (pair[kind].HasValue) return pair;
            }
            else if (requested == 0)
            {
                restore(pair.RestoreWindow);
                requested = pair.RestoreWindow;
            }
        }
        return null;
    }

    // Chromium also freezes accessibility updates when the entire window
    // is covered. Probe the client area without activating it or reading pixels.
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { internal int Left, Top, Right, Bottom; }
    static bool Covered(nint window)
    {
        if (!GetWindowRect(window, out var r)) return false;
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        if (width < 64 || height < 64) return false;
        GetWindowThreadProcessId(window, out int pid);
        for (int i = 0; i < 9; i++)
        {
            int x = r.Left + 22 + (width - 44) * (i % 3) / 2;
            int y = r.Top + 22 + (height - 44) * (i / 3) / 2;
            nint top = WindowFromPoint((long)y << 32 | (uint)x);
            if (top == window || GetWindowThreadProcessId(top, out int owner) != 0 && owner == pid) return false;
        }
        return true;
    }

    const uint ReorderOnly = 0x4000 | 0x200 | 0x10 | 0x02 | 0x01; // async, no owner, focus or geometry change
    internal readonly record struct Presentation(nint Window, nint Above = 0)
    {
        internal void RestoreOrder()
        {
            if (Window == 0) return;
            if (Above == 0) { MinimizeAgain(Window); return; }
            if (GetForegroundWindow() == Window || !IsWindowVisible(Window) || IsIconic(Window) ||
                !IsPlayer(Window) || !IsWindowVisible(Above) || (GetWindowLongW(Above, -20) & 8) != 0) return;
            SetWindowPos(Window, Above, 0, 0, 0, 0, ReorderOnly);
        }
    }

    // Only on a deliberate click. Leave a window the user switches to alone.
    internal static Presentation ShowForRating(nint window)
    {
        if (window == 0 || !IsWindowVisible(window) || !IsPlayer(window)) return default;
        bool minimized = IsIconic(window);
        nint above = 0;
        if (minimized)
        {
            if (!Restore(window)) return default;
        }
        else
        {
            if (!Covered(window)) return default;
            above = GetWindow(window, 3); // GW_HWNDPREV
            for (int i = 0; i < 64 && above != 0 && !IsWindowVisible(above); i++)
                above = GetWindow(above, 3);
            if (above == 0 || !IsWindowVisible(above) || (GetWindowLongW(above, -20) & 8) != 0) return default;
            // Reordering a covered renderer alone can leave it on the old
            // song. Queue a real visibility transition on its owning thread.
            if (!ShowWindowAsync(window, 7)) return default;
            ShowWindowAsync(window, 4);
        }
        // HWND_TOP can leave the player behind the foreground window.
        // Queue both operations together, never hold topmost across awaits.
        if ((GetWindowLongW(window, -20) & 8) == 0 &&
            SetWindowPos(window, -1, 0, 0, 0, 0, ReorderOnly))
            SetWindowPos(window, -2, 0, 0, 0, 0, ReorderOnly);
        return new(window, above);
    }

    internal static bool Restore(nint window) =>
        window != 0 && IsIconic(window) && IsWindowVisible(window) && IsPlayer(window) &&
        ShowWindowAsync(window, 4);

    internal static void MinimizeAgain(nint window)
    {
        // If the user switched to the player, leave it in their hands.
        if (window != 0 && !IsIconic(window) && IsWindowVisible(window) &&
            IsPlayer(window) && GetForegroundWindow() != window)
            ShowWindowAsync(window, 7); // SW_SHOWMINNOACTIVE
    }

    internal static async Task<PlayerRatings?> SetAsync(string title, string artist, Rating kind, bool desired)
    {
        var before = await Task.Run(() => Access(title, artist, kind, desired)).ConfigureAwait(false);
        // An accepted action can take several frames to reach Electron's
        // accessibility tree. The flyout verifies it without blocking paint.
        return before?.WithRating(kind, desired);
    }

    static PlayerRatings? Access(string title, string artist, Rating? kind, bool desired)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist) ||
            !gate.Wait(kind == null ? 0 : 150)) return null;
        try
        {
            if (CoInitializeEx(0, 0) < 0) return null;
            try
            {
                nint window = 0, minimized = 0;
                for (int i = 0; i < 128; i++)
                {
                    window = FindWindowExW(0, window, "Chrome_WidgetWin_1", null);
                    if (window == 0) break;
                    if (!IsPlayer(window)) continue;
                    bool asleep = IsWindowVisible(window) && (IsIconic(window) || Covered(window));
                    if (asleep && kind != null) return null;
                    if (asleep) minimized = window;
                    Guid iid = Accessible;
                    if (AccessibleObjectFromWindow(window, -4, ref iid, out nint root) < 0 || root == 0) continue;
                    try
                    {
                        int budget = 80;
                        nint pane = FindPlayer(root, 0, ref budget);
                        if (pane == 0) continue;
                        try
                        {
                            var result = Inspect(pane, title, artist, kind, desired);
                            // Electron may expose the correct song but a frozen
                            // check state after the first toggle. Wake it on
                            // subsequent clicks as well, never while polling.
                            if (asleep && result is { } known) return known with { RestoreWindow = window };
                            if (result != null || kind != null) return result;
                        }
                        finally { Marshal.Release(pane); }
                    }
                    finally { Marshal.Release(root); }
                }
                return minimized == 0 ? null : new PlayerRatings(null, null, minimized);
            }
            finally { CoUninitialize(); }
        }
        finally { gate.Release(); }
    }

    static unsafe bool IsPlayer(nint window)
    {
        GetWindowThreadProcessId(window, out int pid);
        nint process = OpenProcess(0x1000, false, pid);
        if (process == 0) return false;
        try
        {
            int length = 1024;
            char* path = stackalloc char[length];
            if (!QueryFullProcessImageNameW(process, 0, path, ref length)) return false;
            var exe = Path.GetFileName(new ReadOnlySpan<char>(path, length));
            return exe.Equals("Яндекс Музыка.exe", StringComparison.OrdinalIgnoreCase) ||
                exe.Equals("Yandex Music.exe", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(process); }
    }

    const int Document = 15, Pane = 16, Group = 20, Link = 30, Button = 43, Text = 41, MenuButton = 57;
    const int Name = 10, Role = 13, State = 14, Action = 20;

    static bool IsPlayerPane(string name) => name is "Player" or "Плеер";
    static bool IsVibePane(string name) => name is "My Vibe" or "Моя волна" or "Моя Волна";

    // The usual player is a bottom bar. On the home page the artist
    // link and the player are siblings inside the My Vibe pane.
    static nint FindPlayer(nint node, int depth, ref int budget)
    {
        if (depth >= 15) return 0;
        int count = Count(node);
        for (int i = Math.Min(40, count); i > 0 && --budget >= 0; i--)
        {
            nint child = Child(node, i);
            if (child == 0) continue;
            try
            {
                int role = Number(child, Role);
                if (role is not (Group or Pane or Document)) continue;
                if (role == Pane)
                {
                    var name = Label(child);
                    if (IsPlayerPane(name) || IsVibePane(name))
                    {
                        Marshal.AddRef(child);
                        return child;
                    }
                }
                nint match = FindPlayer(child, depth + 1, ref budget);
                if (match != 0) return match;
            }
            finally { Marshal.Release(child); }
        }
        return 0;
    }

    static string Clean(string text) => string.Join(' ', text.Replace('—', '-').Replace('–', '-')
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Both the artist menu and the wide player can split a credit into
    // separate text nodes for each name and the commas between them.
    internal static string ArtistCaption(IEnumerable<string> parts) =>
        string.Join(", ", parts.Select(Clean).Where(part => part is not ("" or ",")));

    internal static bool Matches(string title, string artist, List<string> playerText, List<string>? vibeArtists)
    {
        var track = Clean(title);
        var performer = Clean(artist);
        if (track.Length == 0 || performer.Length == 0 ||
            !playerText.Contains(track, StringComparer.OrdinalIgnoreCase)) return false;
        if (vibeArtists != null)
            return string.Equals(string.Join(", ", vibeArtists), performer, StringComparison.OrdinalIgnoreCase);

        // The wide player exposes "Artist A", ", ", "Artist B" as
        // siblings. Match the entire credit, never one of its members.
        for (int i = 0; i < playerText.Count; i++)
        {
            string credit = playerText[i];
            while (i + 2 < playerText.Count && playerText[i + 1] == ",")
            {
                credit += ", " + playerText[i + 2];
                i += 2;
            }
            if (string.Equals(credit, performer, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static Rating? Identify(string label) => label switch
    {
        "Like" or "Unlike" or "Нравится" or "Убрать лайк" => Rating.Like,
        "I don't like it" or "I don’t like it" or "Dislike" or "Remove dislike" or
        "Не нравится" or "Мне не нравится" or "Убрать дизлайк" => Rating.Dislike,
        _ => null
    };

    internal static bool? ReadState(int state, string action)
    {
        if (state < 0 || (state & 0x8021) != 0 || action.Length == 0) return null;
        bool selected = (state & 0x18) != 0;
        if ((action == "check" && selected) || (action == "uncheck" && !selected)) return null;
        return selected;
    }

    static bool? ReadButton(nint button) => button == 0 ? null : ReadState(Number(button, State), Label(button, Action));

    static PlayerRatings? Inspect(nint pane, string title, string artist, Rating? kind, bool desired)
    {
        int budget = 80;
        var labels = new List<string>();
        bool vibe = IsVibePane(Label(pane));
        List<string>? artistLinks = vibe ? [] : null;
        bool foundPlayer = !vibe;
        nint like = 0, dislike = 0;
        bool previous = false, next = false;
        bool Scan(nint node, int level, bool inPlayer, bool inLink = false, List<string>? parts = null)
        {
            int count = Count(node);
            if (count < 0 || count > 24 || level > 10) return false;
            for (int i = 1; i <= count; i++)
            {
                if (--budget < 0) return false;
                nint child = Child(node, i);
                if (child == 0) return false;
                try
                {
                    switch (Number(child, Role))
                    {
                        case Pane when !inPlayer && IsPlayerPane(Label(child)):
                            if (foundPlayer) return false;
                            foundPlayer = true;
                            if (!Scan(child, level + 1, true)) return false;
                            break;
                        case Group:
                            if (!Scan(child, level + 1, inPlayer, inLink, parts)) return false;
                            break;
                        case Link:
                            if (!Scan(child, level + 1, inPlayer, true, parts)) return false;
                            break;
                        case MenuButton when parts == null && (inPlayer || vibe):
                            string menu = Label(child);
                            if (!menu.Contains("artist", StringComparison.OrdinalIgnoreCase) &&
                                !menu.Contains("исполнител", StringComparison.OrdinalIgnoreCase) &&
                                !menu.Contains("артист", StringComparison.OrdinalIgnoreCase)) break;
                            var names = new List<string>();
                            if (!Scan(child, level + 1, inPlayer, false, names)) return false;
                            string caption = ArtistCaption(names);
                            if (caption.Length > 0) (inPlayer ? labels : artistLinks!).Add(caption);
                            break;
                        case Text:
                            if (parts != null) parts.Add(Label(child));
                            else if (inPlayer) labels.Add(Clean(Label(child)));
                            else if (inLink && artistLinks != null && Clean(Label(child)) is { Length: > 0 } artistName &&
                                !artistLinks.Contains(artistName, StringComparer.OrdinalIgnoreCase))
                                artistLinks.Add(artistName);
                            break;
                        case Button when inPlayer:
                            var label = Label(child);
                            if (label is "Previous song" or "Предыдущий трек") previous = true;
                            else if (label is "Next song" or "Следующий трек") next = true;
                            else if (Identify(label) is { } rating)
                            {
                                ref nint button = ref (rating == Rating.Like ? ref like : ref dislike);
                                if (button != 0) return false;
                                Marshal.AddRef(child);
                                button = child;
                            }
                            break;
                    }
                }
                finally { Marshal.Release(child); }
            }
            return true;
        }
        try
        {
            if (!Scan(pane, 0, !vibe) || !foundPlayer || !previous || !next) return null;
            if (!Matches(title, artist, labels, artistLinks)) return null;

            var pair = new PlayerRatings(ReadButton(like), ReadButton(dislike));
            if (pair == default) return null;
            if (kind == null) return pair;
            if (pair[kind.Value] is not bool selected) return null;
            if (selected == desired) return pair;
            return Invoke(kind == Rating.Like ? like : dislike) ? pair : null;
        }
        finally
        {
            if (like != 0) Marshal.Release(like);
            if (dislike != 0) Marshal.Release(dislike);
        }
    }

    // Native x64 IAccessible ABI (OleAcc.h). Child dispatch interfaces
    // must be queried for IAccessible and released on the same apartment.
    static readonly Guid Accessible = new("618736e0-3c3d-11cf-810c-00aa00389b71");
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal int Number;
    }
    static Variant Self => new() { Type = 3 };
    static unsafe nint Method(nint obj, int slot) => (*(nint**)obj)[slot];
    static unsafe int Count(nint node)
    {
        int count = 0;
        return ((delegate* unmanaged[Stdcall]<nint, int*, int>)Method(node, 8))(node, &count) == 0 ? count : -1;
    }
    static unsafe nint Child(nint node, int index)
    {
        nint dispatch = 0;
        var id = new Variant { Type = 3, Number = index };
        if (((delegate* unmanaged[Stdcall]<nint, Variant, nint*, int>)Method(node, 9))(node, id, &dispatch) != 0 ||
            dispatch == 0) return 0;
        try
        {
            Guid iid = Accessible;
            return Marshal.QueryInterface(dispatch, in iid, out var item) == 0 ? item : 0;
        }
        finally { Marshal.Release(dispatch); }
    }
    static unsafe int Number(nint node, int slot)
    {
        Variant value = default;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, Variant, Variant*, int>)Method(node, slot))(node, Self, &value);
            return hr == 0 && value.Type == 3 ? value.Number : -1;
        }
        finally { VariantClear(&value); }
    }
    static unsafe string Label(nint node, int slot = Name)
    {
        nint text = 0;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, Variant, nint*, int>)Method(node, slot))(node, Self, &text);
            return hr == 0 && text != 0 ? Marshal.PtrToStringBSTR(text) : "";
        }
        finally { if (text != 0) Marshal.FreeBSTR(text); }
    }
    static unsafe bool Invoke(nint node) =>
        ((delegate* unmanaged[Stdcall]<nint, Variant, int>)Method(node, 25))(node, Self) >= 0;

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint FindWindowExW(nint parent, nint after, string cls, string? name);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] static extern bool IsIconic(nint window);
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32")] static extern nint WindowFromPoint(long point);
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", ExactSpelling = true)] static extern unsafe bool QueryFullProcessImageNameW(nint process, int flags, char* buffer, ref int length);
    [DllImport("kernel32")] static extern bool CloseHandle(nint process);
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("oleacc")] static extern int AccessibleObjectFromWindow(nint window, int id, ref Guid iid, out nint root);
    [DllImport("oleaut32")] static extern unsafe int VariantClear(Variant* data);
}
