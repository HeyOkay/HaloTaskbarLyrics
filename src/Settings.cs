using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace TaskbarLyrics;

public enum ThemeMode { System, Light, Dark }

public sealed class Settings
{
    /// <summary>X окна в физических пикселях; null — у левого края панели.</summary>
    public int? X { get; set; }
    // X is retained for existing 0.3.x profiles. Keep new drag anchors in taskbar-relative DIP.
    public double? OffsetXDip { get; set; }
    /// <summary>Ширина в DIP (масштабируется по DPI).</summary>
    public double Width { get; set; } = 420;
    public double FontSize { get; set; } = 15;
    /// <summary>Шрифт: null — по умолчанию, "user:Имя" — добавленный пользователем, иначе системный.</summary>
    public string? FontFamily { get; set; } // null — шрифт по умолчанию (Segoe UI Variable Display)
    public bool Bold { get; set; } = true;
    /// <summary>Shimmering glow under the sung part of the line.</summary>
    public bool Glow { get; set; } = true;
    /// <summary>Sung words take the same accent color as the glow and the visualizer.</summary>
    public bool AccentSung { get; set; } = true;
    /// <summary>Letters of a new line float in one by one.</summary>
    public bool LetterFx { get; set; } = true;
    /// <summary>
    /// Как появляются буквы (и на панели задач, и в панели с текстом): "float" — выплывают снизу,
    /// "rise" — поднимаются прямо волной (с лёгкой пружинкой). Любое другое значение — как "float".
    /// </summary>
    public string LetterStyle { get; set; } = "float";
    /// <summary>The ring visualizer and the glow breathe with the music (loopback audio capture).</summary>
    public bool Visualizer { get; set; } = true;
    /// <summary>Своя кнопка «Пуск» (квадрат из четырёх клеток в стиле кольца) поверх настоящей.</summary>
    public bool StartButton { get; set; }
    /// <summary>Scale and brighten the custom Start glyph with the existing audio level.</summary>
    public bool StartButtonReactsToSound { get; set; } = true;
    /// <summary>Remember the user's text alignment for manual positioning.</summary>
    public string Align { get; set; } = "right";
    [JsonIgnore]
    internal bool ManualPosition => !DockToLeft && !DockToTray && !DockToIcons && !DockToFirstIcon;
    [JsonIgnore]
    internal string TextAlignment => ManualPosition ? Align : DockToLeft ? "left" : "right";
    /// <summary>Vertical shift of the text inside the taskbar, DIP (negative — up).</summary>
    public double OffsetY { get; set; }
    /// <summary>Насколько раньше показывать следующую строку, мс.</summary>
    public int LineLeadMs { get; set; } = 300;
    /// <summary>Панель с текстом: через сколько секунд после прокрутки колесом вернуться к текущей строке.</summary>
    public double FlyoutReturnSec { get; set; } = 2.5;
    [JsonConverter(typeof(JsonStringEnumConverter<ThemeMode>))]
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    /// <summary>"en" (default) or "ru".</summary>
    /// <summary>
    /// "en" или "ru". null — ещё не выбран: при первом запуске берётся по языку Windows
    /// (русская Windows — русский, любая другая — английский) и запоминается.
    /// </summary>
    public string? Language { get; set; }
    /// <summary>Widget position is locked (can't be dragged).</summary>
    public bool Locked { get; set; } = true;
    /// <summary>Right edge of the widget sticks to the system tray and follows it when icons appear or disappear.</summary>
    public bool DockToTray { get; set; } = true;
    /// <summary>
    /// Правый край виджета — у кнопки «Пуск» Windows 11, то есть слева от значков приложений (панель по центру);
    /// виджет едет вместе со значками. Взаимоисключается с DockToTray.
    /// </summary>
    public bool DockToIcons { get; set; }
    /// <summary>
    /// То же, но правый край — у самого левого значка приложения (не у «Пуска»): для мода Windhawk
    /// «Start button always on the left», где «Пуск» стоит у края панели, а значки — по центру.
    /// Взаимоисключается с DockToTray и DockToIcons.
    /// </summary>
    public bool DockToFirstIcon { get; set; }
    /// <summary>Ring in the leftmost free taskbar slot, with lyrics to its right.</summary>
    public bool DockToLeft { get; set; }
    /// <summary>Раз в сутки проверять, не вышла ли новая версия (GitHub Releases).</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>Журнал диагностики (diagnostics.log) — для разбора проблем, по умолчанию выключен.</summary>
    public bool Diagnostics { get; set; }
    public bool ExtraLyrics { get; set; }
    public bool ExtraCovers { get; set; }
    /// <summary>Папка со своими .lrc-файлами; null — Документы\Lyrics.</summary>
    public string? LyricsFolder { get; set; }
    /// <summary>Ручной сдвиг синхронизации по трекам, мс.</summary>
    public Dictionary<string, int> TrackOffsets { get; set; } = new();

    [JsonIgnore]
    public string LyricsFolderResolved =>
        string.IsNullOrWhiteSpace(LyricsFolder) ? LocalLyrics.DefaultFolder : LyricsFolder;

    public static bool Portable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    public static string AppDir => Portable ? Path.Combine(AppContext.BaseDirectory, "Profile") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HaloTaskbarLyrics");

    /// <summary>Папка от старой версии (когда программа называлась TaskbarLyrics).</summary>
    static string OldAppDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarLyrics");

    static string FilePath => Path.Combine(AppDir, "settings.json");

    /// <summary>
    /// Первый запуск под новым именем: переносим настройки, добавленные шрифты и кэш текстов
    /// из старой папки, чтобы ничего не пришлось настраивать заново.
    /// </summary>
    static void MigrateOldData()
    {
        try
        {
            if (Directory.Exists(AppDir) || !Directory.Exists(OldAppDir)) return;
            foreach (var file in Directory.EnumerateFiles(OldAppDir, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(AppDir, Path.GetRelativePath(OldAppDir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: false);
            }
        }
        catch { /* не страшно: просто начнём с чистыми настройками */ }
    }

    // Apply the preview preset only to a new profile. In particular older
    // JSON may omit DockToLeft while explicitly docking to the tray.
    internal static Settings FirstRun() => new()
    {
        X = 0, OffsetXDip = 0,
        FontFamily = "Google Sans", Bold = false,
        StartButton = true, Align = "left", Language = "en",
        DockToTray = false, DockToLeft = true,
        Diagnostics = false
    };

    public static Settings Load()
    {
        if (!Portable) MigrateOldData();
        if (!File.Exists(FilePath))
        {
            var fresh = FirstRun();
            fresh.Save();
            return fresh;
        }
        try { return JsonSerializer.Deserialize(File.ReadAllText(FilePath), ProfileJson.Default.Settings) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, ProfileJson.Default.Settings));
        }
        catch { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
internal partial class ProfileJson : JsonSerializerContext { }

public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "HaloTaskbarLyrics";
    const string OldName = "TaskbarLyrics";

    /// <summary>Автозапуск был включён у старой версии — переносим его на новое имя и новый exe.</summary>
    public static void Migrate()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue(OldName) == null) return;
            k.DeleteValue(OldName, throwOnMissingValue: false);
            Set(true);
        }
        catch { }
    }

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) != null;
        }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe) k.SetValue(Name, $"\"{exe}\"");
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }
}
