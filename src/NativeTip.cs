// Adapted from HeyOkay/HaloBattery 773f808, WidgetTooltip.cs.
// Leave painting to Common Controls. Only fade the completed native window.
using System.Runtime.InteropServices;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace TaskbarLyrics;

internal sealed partial class NativeTip(nint owner, string? fontPath = null, string? family = null) : IDisposable
{
    private const uint AddTool = 0x400 + 50, UpdateText = 0x400 + 57;
    private const uint TrackActivate = 0x400 + 17, TrackPosition = 0x400 + 18, SetMaxWidth = 0x400 + 24;

    [StructLayout(LayoutKind.Sequential)]
    private struct ToolInfo
    {
        internal uint Size, Flags;
        internal nint Window;
        internal nuint Id;
        internal RECT Rect;
        internal nint Instance, Text, Param, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommonControls { internal uint Size, Classes; }

    [DllImport("comctl32", ExactSpelling = true)]
    private static extern bool InitCommonControlsEx(ref CommonControls controls);
    [DllImport("uxtheme", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(nint hwnd, string theme, string? names);

    const uint PrivateFont = 0x10 | 0x20; // FR_PRIVATE | FR_NOT_ENUM
    [DllImport("gdi32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int AddFontResourceExW(string path, uint flags, nint reserved);
    [DllImport("gdi32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool RemoveFontResourceExW(string path, uint flags, nint reserved);
    [DllImport("gdi32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeout, uint charset, uint precision, uint clip,
        uint quality, uint pitch, string face);

    nint window, buffer, font;
    bool privateFontLoaded;
    uint dpi;
    bool lightTheme, pendingReveal;
    string? displayed;
    long started;
    byte alpha;
    internal bool IsShown => displayed != null;

    internal void Show(string text, int center, int bottom, int minX, int maxX)
    {
        bool light = Theme.IsLight;
        uint scale = DpiAt(center, bottom);
        if (window != 0 && (dpi != scale || lightTheme != light)) Release();
        if (displayed == text) return;
        dpi = scale;
        lightTheme = light;
        if (!Present(text, center, bottom, minX, maxX))
        {
            Diag.Write("System tooltip unavailable");
            Release();
            return;
        }
        displayed = text;
        pendingReveal = true;
        started = Environment.TickCount64;
        Advance();
    }

    internal void Advance()
    {
        if (!IsShown || alpha == 255 && !pendingReveal) return;
        byte next = AnimationsEnabled()
            ? (byte)Math.Clamp((Environment.TickCount64 - started) * 255 / 175, 0, 255)
            : (byte)255;
        if (!pendingReveal && next == alpha) return;
        if (!SetLayeredWindowAttributes(window, 0, next, 2) ||
            pendingReveal && next > 0 && !SetCloaked(window, false))
        {
            Release();
            return;
        }
        alpha = next;
        if (next != 0) pendingReveal = false;
    }

    unsafe bool Present(string text, int center, int bottom, int minX, int maxX)
    {
        bool first = window == 0;
        bool activating = !IsShown;
        if (first)
        {
            var controls = new CommonControls { Size = (uint)sizeof(CommonControls), Classes = 4 }; // ICC_BAR_CLASSES
            if (!InitCommonControlsEx(ref controls)) return false;
            // Layered, topmost and non-activating. Disable the control's own effects
            // so that it cannot run a second animation beneath the window fade.
            const uint styles = 0x80000000 | 1 | 2 | 0x10 | 0x20; // POPUP, ALWAYSTIP, NOPREFIX, NOANIMATE, NOFADE
            window = CreateWindowExW(0x08080088, "tooltips_class32", "", styles,
                center, bottom, 0, 0, 0, 0, GetModuleHandleW(null), 0);
            if (window == 0) return false;
            SetWindowTheme(window, lightTheme ? "Explorer" : "DarkMode_Explorer", null);
            // Only flyout button tips opt in. Keep the system font for the
            // taskbar tooltip and if the bundled face is unavailable.
            if (fontPath != null && family != null && AddFontResourceExW(fontPath, PrivateFont, 0) > 0)
            {
                privateFontLoaded = true;
                font = CreateFontW(-(int)Math.Round(12d * dpi / 96), 0, 0, 0, 400,
                    0, 0, 0, 1, 0, 0, 5, 0, family);
                if (font != 0) SendMessageW(window, 0x30, (nuint)font, 0); // WM_SETFONT
            }
            SendMessageW(window, SetMaxWidth, 0, Math.Min(maxX - minX - 20, (int)(720 * dpi / 96)));
        }

        // Common Controls can restore full opacity while activating a tracking
        // tooltip. Keep the entire layout pass out of the compositor.
        if (!SetCloaked(window, true)) return false;

        // Keep the UTF-16 string alive until the control has replaced or released it.
        nint previous = buffer;
        buffer = Marshal.StringToHGlobalUni(text);
        var tool = new ToolInfo
        {
            Size = (uint)sizeof(ToolInfo), Flags = 0x20 | 0x80, // TTF_TRACK | TTF_ABSOLUTE
            Window = owner, Id = 1, Text = buffer
        };
        nint result = SendMessageW(window, first ? AddTool : UpdateText, 0, (nint)(&tool));
        Marshal.FreeHGlobal(previous);
        if (first && result == 0) return false;
        if (activating) SendMessageW(window, TrackActivate, 1, (nint)(&tool));

        // The text has its final size only after activation.
        var actual = Bounds(window);
        if (actual.Width <= 0 || actual.Height <= 0) return false;
        int x = Math.Clamp(center - actual.Width / 2, minX, Math.Max(minX, maxX - actual.Width));
        int y = bottom - actual.Height;
        SendMessageW(window, TrackPosition, 0, (x & 0xffff) | (y << 16));
        return true;
    }

    internal unsafe void Hide()
    {
        if (!IsShown) return;
        displayed = null;
        pendingReveal = false;
        alpha = 0;
        SetCloaked(window, true);
        SetLayeredWindowAttributes(window, 0, 0, 2);
        var tool = new ToolInfo { Size = (uint)sizeof(ToolInfo), Window = owner, Id = 1 };
        SendMessageW(window, TrackActivate, 0, (nint)(&tool));
    }

    private void Release()
    {
        if (window != 0) DestroyWindow(window);
        window = 0;
        if (font != 0) DeleteObject(font);
        font = 0;
        if (privateFontLoaded) RemoveFontResourceExW(fontPath!, PrivateFont, 0);
        privateFontLoaded = false;
        Marshal.FreeHGlobal(buffer);
        buffer = 0;
        displayed = null;
        alpha = 0;
        pendingReveal = false;
    }

    public void Dispose() => Release();
}
