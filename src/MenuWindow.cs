using HaloBattery.Host.Surfaces;

namespace TaskbarLyrics;

/// <summary>One menu row (or a separator).</summary>
public sealed class MenuEntry
{
    public string Header { get; init; } = "";
    public bool IsHeader { get; init; }
    public string Detail { get; init; } = "";
    public Action? Action { get; init; }
    public bool Checked { get; init; }
    public bool Enabled { get; init; } = true;
    public bool IsSeparator { get; init; }
    public List<MenuEntry>? Children { get; init; }
    /// <summary>Stepper row: current value shown between "−" and "+" buttons; the menu stays open.</summary>
    public Func<string>? Value { get; init; }
    public Action? Decrease { get; init; }
    public Action? Increase { get; init; }

    public static MenuEntry Separator => new() { IsSeparator = true };
}

/// <summary>Application-facing API for the native taskbar context menu.</summary>
public static class MenuWindow
{
    static NativeSkiaMenu? menu;

    public static bool IsOpen => menu?.IsOpen == true;
    internal static void Tick() => menu?.Tick();
    internal static bool IsPresented => menu?.IsPresented == true;
    public static void CloseOpen() => menu?.Hide();

    internal static List<MenuEntry> TrackSync(Action<int> shift) =>
    [
        new() { Header = L.S("late"), Action = () => shift(+500) },
        new() { Header = L.S("early"), Action = () => shift(-500) },
        new() { Header = L.S("resetOffset"), Action = () => shift(0) }
    ];

    // Keep quick actions independent from the full WinUI settings model.
    internal static List<MenuEntry> QuickActions(bool hasTrack, Action settings, Action reload,
        Action<int> shift, Action exit, string? title = null, string? artist = null, string? version = null) =>
    [
        new() { IsHeader = true, Enabled = false,
            Header = hasTrack && !string.IsNullOrWhiteSpace(title) ? Caption(title) : "HaloTaskbarLyrics",
            Detail = hasTrack && !string.IsNullOrWhiteSpace(artist) ? Caption(artist) : "" },
        new() { Header = L.S("settings"), Action = settings },
        new() { Header = L.S("reload"), Action = reload, Enabled = hasTrack },
        new() { Header = L.S("sync"), Children = TrackSync(shift), Enabled = hasTrack },
        new() { Header = version == null ? L.S("exit") : $"{L.S("exit")} (v{version})", Action = exit }
    ];

    static string Caption(string value)
    {
        // The text comes from the current media session, including browser tabs.
        // Bound the layout work and avoid splitting UTF-16 surrogate pairs.
        if (value.Length > 256) value = value[..(char.IsHighSurrogate(value[255]) ? 255 : 256)] + "…";
        return DisplayText.Hyphens(string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
    }

    public static void ShowAtCursor(List<MenuEntry> entries)
    {
        if (!NativeSurfaceInterop.GetCursorPos(out var anchor)) return;
        ShowAt(anchor.X, anchor.Y, entries);
    }

    internal static void ShowAt(int x, int y, List<MenuEntry> entries, Func<int,int,bool>? contextAnchor = null)
    {
        menu ??= new NativeSkiaMenu();
        menu.Show(new(x,y), entries, contextAnchor);
    }
}
