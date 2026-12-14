using System.Runtime.InteropServices;

namespace TaskbarLyrics;

internal sealed record MediaSite(string Name, bool Music = true, string? VideoId = null)
{
    internal static MediaSite? Parse(string address)
    {
        if (address.Length is < 4 or > 8192) return null;
        if (!address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            u.UserInfo.Length != 0 || !u.IsDefaultPort) return null;
        string host = u.IdnHost.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        return host switch
        {
            "youtube.com" or "m.youtube.com" or "youtu.be" => new("YouTube", false, YouTubeTab.VideoId(address)),
            "music.youtube.com" => new("YouTube Music", true, YouTubeTab.VideoId(address)),
            "music.yandex.ru" or "music.yandex.com" or "music.yandex.kz" or "music.yandex.by" => new("Yandex Music"),
            "music.apple.com" => new("Apple Music"),
            "open.spotify.com" => new("Spotify"),
            "music.vk.com" or "vkmusic.ru" => new("VK Music"),
            "vk.com" or "vk.ru" or "m.vk.com" when u.AbsolutePath.StartsWith("/audio") || u.AbsolutePath.StartsWith("/music") => new("VK Music"),
            "vk.com" or "vk.ru" or "m.vk.com" => new("VK", false),
            "vkvideo.ru" => new("VK Video", false),
            "soundcloud.com" or "m.soundcloud.com" => new("SoundCloud"),
            "tidal.com" or "listen.tidal.com" => new("TIDAL"),
            "deezer.com" => new("Deezer"),
            "music.amazon.com" => new("Amazon Music"),
            "music.mts.ru" or "mts-music.ru" => new("МТС Музыка"),
            "zvuk.com" => new("Звук"),
            "bandcamp.com" => new("Bandcamp"),
            _ when host.EndsWith(".bandcamp.com", StringComparison.Ordinal) => new("Bandcamp"),
            "play.qobuz.com" => new("Qobuz"),
            "twitch.tv" => new("Twitch", false),
            "rutube.ru" => new("RUTUBE", false),
            "vimeo.com" => new("Vimeo", false),
            "music.163.com" => new("NetEase Cloud Music"),
            "music.qq.com" or "y.qq.com" => new("QQ Music"),
            _ => null
        };
    }
}

// Read the address bar of a matching media window without changing focus
// or selecting a tab. No browsing history, page content or browser profile.
internal static unsafe class YouTubeTab
{
    internal static string? VideoId(string address)
    {
        if (address.Length is < 11 or > 8192) return null;
        if (!address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || !url.IsDefaultPort) return null;
        var path = url.AbsolutePath.TrimEnd('/');
        if (url.Host == "youtu.be") return Validate(path.TrimStart('/'));
        if (url.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com"))
            return null;
        if (path == "/watch")
        {
            foreach (var field in url.Query.TrimStart('?').Split('&'))
                if (field.StartsWith("v=", StringComparison.Ordinal)) return Validate(field[2..]);
        }
        else if (path.Split('/') is ["", "live" or "shorts" or "embed", var id]) return Validate(id);
        return null;
    }

    static string? Validate(string id) => id.Length == 11 &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? id : null;

    internal static bool MatchesTitle(string window, string title)
    {
        int end = window.LastIndexOf(" - YouTube", StringComparison.OrdinalIgnoreCase);
        if (end < 1 || string.IsNullOrWhiteSpace(title)) return false;
        // Account for an unread count or a playing indicator before the title.
        return DisplayText.Hyphens(window[..end].TrimEnd()).EndsWith(
            DisplayText.Hyphens(title.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    internal static MediaSite? Find(TrackInfo track)
    {
        if (!MediaPresentation.Browser(track.Source)) return null;
        bool firefox = track.Source.Contains("firefox", StringComparison.OrdinalIgnoreCase);
        string cls = firefox ? "MozillaWindowClass" : "Chrome_WidgetWin_1";
        nint window = 0;
        char* caption = stackalloc char[1024];
        for (int i = 0; i < 128 && (window = FindWindowExW(0, window, cls, null)) != 0; i++)
        {
            if (!IsWindowVisible(window)) continue;
            int length = GetWindowTextW(window, caption, 1024);
            if (length == 0) continue;
            string name = new(caption, 0, length);
            bool youtube = MatchesTitle(name, track.Title);
            if (!youtube && (track.Title.Length < 3 ||
                !DisplayText.Hyphens(name).Contains(DisplayText.Hyphens(track.Title), StringComparison.OrdinalIgnoreCase))) continue;
            if (!SameBrowser(window, track.Source)) continue;
            if (ReadAddress(window, firefox) is not { } site) continue;
            if (site.Name == "YouTube" && !youtube) continue;
            return site;
        }
        return null;
    }

    static bool SameBrowser(nint window, string source)
    {
        GetWindowThreadProcessId(window, out int pid);
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            string exe = process.ProcessName;
            return source.Contains(exe, StringComparison.OrdinalIgnoreCase) ||
                (exe.Equals("browser", StringComparison.OrdinalIgnoreCase) &&
                    source.Contains("yandex", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal nint Data;
    }

    static nint Method(nint obj, int slot) => (*(nint**)obj)[slot];

    // Same x64 UIAutomationClient ABI as TrayLocator. Look up only a known
    // browser address control, never a generic text field in a document.
    static MediaSite? ReadAddress(nint window, bool firefox)
    {
        if (CoInitializeEx(0, 0) < 0) return null;
        nint client = 0, root = 0;
        try
        {
            Guid cls = new("ff48dba4-60ef-4201-aa87-54103eef594e"), iid = new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
            if (CoCreateInstance(&cls, 0, 1, &iid, &client) < 0 || client == 0) return null;
            var fromHandle = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(client, 6);
            if (fromHandle(client, window, &root) < 0 || root == 0) return null;
            return firefox ? ReadValue(client, root, 30011, "urlbar-input") :
                ReadValue(client, root, 30012, "OmniboxViewViews") ??
                ReadValue(client, root, 30011, "addressEditBox");
        }
        finally
        {
            if (root != 0) Marshal.Release(root);
            if (client != 0) Marshal.Release(client);
            CoUninitialize();
        }
    }

    static MediaSite? ReadValue(nint client, nint root, int property, string name)
    {
        nint condition = 0, edit = 0, text = Marshal.StringToBSTR(name);
        Variant value = default;
        try
        {
            var match = (delegate* unmanaged[Stdcall]<nint, int, Variant, nint*, int>)Method(client, 23);
            if (match(client, property, new Variant { Type = 8, Data = text }, &condition) < 0 || condition == 0)
                return null;
            var first = (delegate* unmanaged[Stdcall]<nint, int, nint, nint*, int>)Method(root, 5);
            if (first(root, 4, condition, &edit) < 0 || edit == 0) return null;
            var current = (delegate* unmanaged[Stdcall]<nint, int, Variant*, int>)Method(edit, 10);
            if (current(edit, 30045, &value) < 0 || value.Type != 8 || value.Data == 0) return null;
            return MediaSite.Parse(Marshal.PtrToStringBSTR(value.Data));
        }
        finally
        {
            VariantClear(&value);
            if (edit != 0) Marshal.Release(edit);
            if (condition != 0) Marshal.Release(condition);
            Marshal.FreeBSTR(text);
        }
    }

    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint FindWindowExW(nint parent, nint after, string cls, string? name);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32", ExactSpelling = true)] static extern int GetWindowTextW(nint window, char* text, int length);
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("ole32")] static extern int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint* result);
    [DllImport("oleaut32")] static extern int VariantClear(Variant* data);
}
