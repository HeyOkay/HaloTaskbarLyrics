using System.IO;
using System.Runtime.InteropServices;

namespace TaskbarLyrics;

// Read the local Electron player's accessibility tree on a worker. The
// main window keeps its MSAA tree even when the child renderer HWND goes away.
internal static class YandexLike
{
    static readonly SemaphoreSlim gate = new(1, 1);

    internal static bool Supports(TrackInfo track) => track.Identity == null &&
        string.Equals(track.Source, "ru.yandex.desktop.music", StringComparison.OrdinalIgnoreCase);

    internal static Task<bool?> ReadAsync(string title, string artist) =>
        Task.Run(() => Access(title, artist, null));

    internal static async Task<bool> SetAsync(string title, string artist, bool liked)
    {
        if (await Task.Run(() => Access(title, artist, liked)).ConfigureAwait(false) != liked) return false;
        // Never repeat a toggle. Wait for the player to report the new state.
        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(180).ConfigureAwait(false);
            if (await ReadAsync(title, artist).ConfigureAwait(false) == liked) return true;
        }
        return false;
    }

    static bool? Access(string title, string artist, bool? desired)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist) ||
            !gate.Wait(desired == null ? 0 : 150)) return null;
        try
        {
            if (CoInitializeEx(0, 0) < 0) return null;
            try
            {
                nint window = 0;
                for (int i = 0; i < 128; i++)
                {
                    window = FindWindowExW(0, window, "Chrome_WidgetWin_1", null);
                    if (window == 0) break;
                    if (!IsPlayer(window)) continue;
                    Guid iid = Accessible;
                    if (AccessibleObjectFromWindow(window, -4, ref iid, out nint root) < 0 || root == 0) continue;
                    try
                    {
                        int budget = 80;
                        nint pane = FindPlayer(root, 0, ref budget);
                        if (pane == 0) continue;
                        try { return Inspect(pane, title, artist, desired); }
                        finally { Marshal.Release(pane); }
                    }
                    finally { Marshal.Release(root); }
                }
                return null;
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

    const int Document = 15, Pane = 16, Group = 20, Link = 30, Button = 43, Text = 41;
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

    internal static bool Matches(string title, string artist, List<string> playerText, List<string>? vibeArtists)
    {
        var track = Clean(title);
        var performer = Clean(artist);
        if (track.Length == 0 || performer.Length == 0 ||
            !playerText.Contains(track, StringComparer.OrdinalIgnoreCase)) return false;
        if (vibeArtists == null) return playerText.Contains(performer, StringComparer.OrdinalIgnoreCase);
        return string.Equals(string.Join(", ", vibeArtists), performer, StringComparison.OrdinalIgnoreCase);
    }

    static bool? Inspect(nint pane, string title, string artist, bool? desired)
    {
        int budget = 80;
        var labels = new List<string>();
        bool vibe = IsVibePane(Label(pane));
        List<string>? artistLinks = vibe ? [] : null;
        bool foundPlayer = !vibe;
        nint like = 0;
        bool previous = false, next = false;
        bool Scan(nint node, int level, bool inPlayer, bool inLink = false)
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
                            if (!Scan(child, level + 1, inPlayer, inLink)) return false;
                            break;
                        case Link:
                            if (!Scan(child, level + 1, inPlayer, true)) return false;
                            break;
                        case Text:
                            if (inPlayer) labels.Add(Clean(Label(child)));
                            else if (inLink && artistLinks != null && Clean(Label(child)) is { Length: > 0 } artistName &&
                                !artistLinks.Contains(artistName, StringComparer.OrdinalIgnoreCase))
                                artistLinks.Add(artistName);
                            break;
                        case Button when inPlayer:
                            switch (Label(child))
                            {
                                case "Previous song" or "Предыдущий трек": previous = true; break;
                                case "Next song" or "Следующий трек": next = true; break;
                                case "Like" or "Unlike" or "Нравится" or "Убрать лайк":
                                    if (like != 0) return false;
                                    Marshal.AddRef(child);
                                    like = child;
                                    break;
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
            if (!Scan(pane, 0, !vibe) || !foundPlayer || !previous || !next || like == 0) return null;
            if (!Matches(title, artist, labels, artistLinks)) return null;

            int state = Number(like, State);
            if (state < 0 || (state & 0x8021) != 0) return null; // invisible, mixed, disabled
            bool liked = (state & 0x18) != 0; // pressed/checked
            if (Label(like, Action) is not { Length: > 0 } action ||
                (action == "check" && liked) || (action == "uncheck" && !liked)) return null;
            if (desired == null || desired == liked) return liked;
            return Invoke(like) ? desired : null;
        }
        finally { if (like != 0) Marshal.Release(like); }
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
        ((delegate* unmanaged[Stdcall]<nint, Variant, int>)Method(node, 25))(node, Self) == 0;

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint FindWindowExW(nint parent, nint after, string cls, string? name);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", ExactSpelling = true)] static extern unsafe bool QueryFullProcessImageNameW(nint process, int flags, char* buffer, ref int length);
    [DllImport("kernel32")] static extern bool CloseHandle(nint process);
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("oleacc")] static extern int AccessibleObjectFromWindow(nint window, int id, ref Guid iid, out nint root);
    [DllImport("oleaut32")] static extern unsafe int VariantClear(Variant* data);
}
