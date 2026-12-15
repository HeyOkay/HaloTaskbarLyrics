using System.Diagnostics;
using System.Reflection;

namespace TaskbarLyrics;

internal sealed partial class NativeSettings
{
    internal static readonly string Version = typeof(NativeSettings).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? Updater.Current.ToString();

    SettingsSnapshot Apply(SettingsCommand request)
    {
        string? error = null;
        try { Execute(request); }
        catch (Exception ex)
        {
            App.Log($"Settings action {request.Id}: {ex}");
            error = L.Lang == "ru" ? "Не удалось применить изменение." : "Could not apply this change.";
        }

        var s = host.Prefs;
        var items = new Dictionary<string, SettingValue>();
        void Add(string id, bool check = false, string? value = null, string? title = null) =>
            items.Add(id, new(title ?? L.S(id), check, value));
        Add("en", L.Lang == "en", title: "English");
        Add("ru", L.Lang == "ru", title: "Русский");
        Add("themeSystem", s.Theme == ThemeMode.System);
        Add("themeLight", s.Theme == ThemeMode.Light);
        Add("themeDark", s.Theme == ThemeMode.Dark);
        Add("autostart", Autostart.IsEnabled);
        Add("startButton", s.StartButton);
        Add("startButtonSound", s.StartButtonReactsToSound);
        if (Updater.Configured)
        {
            Add("updateAuto", s.AutoUpdate);
            Add("updateCheck");
            if (update != null) Add("updateInstall", title: L.F("updateInstall", update.Version));
        }
        Add("font", value: s.FontFamily);
        Add("fontSize", value: s.FontSize.ToString("0", L.Culture));
        Add("bold", s.Bold);
        // The published host also exposes these commands to the protocol.
        // Their cards intentionally remain hidden on the Text page.
        Add("glow", s.Glow);
        Add("accentSung", s.AccentSung);
        Add("visualizer", s.Visualizer);
        Add("letterOff", !s.LetterFx);
        Add("letterFloat", s.LetterFx && s.LetterStyle != "rise");
        Add("letterRise", s.LetterFx && s.LetterStyle == "rise");
        Add("dockLeft", s.DockToLeft);
        if (Native.WindowsBuild >= 22000)
        {
            Add("dockIcons", s.DockToIcons);
            Add("dockFirstIcon", s.DockToFirstIcon);
        }
        Add("dockTray", s.DockToTray);
        Add("dockManual", s.ManualPosition);
        Add("lock", s.Locked);
        Add("width", value: s.Width.ToString("0", L.Culture));
        Add("offsetY", value: (-s.OffsetY).ToString("+0;-0;0", L.Culture));
        var alignment = s.TextAlignment;
        Add("alignLeft", alignment == "left");
        Add("alignCenter", alignment is not ("left" or "right"));
        Add("alignRight", alignment == "right");
        Add("reload");
        Add("openLrc");
        Add("extraLyrics", s.ExtraLyrics);
        Add("extraCovers", s.ExtraCovers);
        Add("flyoutReturn", value: L.F("seconds", s.FlyoutReturnSec));
        Add("late");
        Add("early");
        Add("resetOffset");
        foreach (int ms in new[] { 0, 150, 300, 500, 800 })
            Add($"lead{ms}", s.LineLeadMs == ms, title: ms == 0 ? L.S("aheadOff") : L.F("aheadSec", ms / 1000d));
        Add("diagLog", s.Diagnostics);
        Add("diagOpen");
        Add("exit");
        return new(L.Lang, Version, items, error);
    }

    void Execute(SettingsCommand request)
    {
        var s = host.Prefs;
        if (request.Step is not (0 or -1 or 1)) return;
        switch (request.Id)
        {
            case "en" or "ru":
                s.Language = request.Id;
                break;
            case "themeSystem": s.Theme = ThemeMode.System; break;
            case "themeLight": s.Theme = ThemeMode.Light; break;
            case "themeDark": s.Theme = ThemeMode.Dark; break;
            case "autostart" when request.Desired is bool start: Autostart.Set(start); return;
            case "startButton" when request.Desired is bool button: s.StartButton = button; break;
            case "startButtonSound" when request.Desired is bool sound: s.StartButtonReactsToSound = sound; break;
            case "updateAuto" when request.Desired is bool auto:
                s.AutoUpdate = auto;
                ScheduleCheck(5);
                break;
            case "updateCheck": StartUpdate(true); return;
            case "updateInstall" when update != null: StartUpdate(true, update); return;
            case "fontPreview" when request.Font is { Length: <= 512 } preview && !preview.Any(char.IsControl):
                PreviewFont(preview);
                return;
            case "fontCancel": PreviewFont(null); return;
            case "font" when request.Font is { Length: <= 512 } font && !font.Any(char.IsControl):
                previewFont = null;
                s.FontFamily = string.IsNullOrWhiteSpace(font) ? null : font;
                break;
            case "fontSize": s.FontSize = Math.Clamp(s.FontSize + request.Step, 10, 26); break;
            case "bold" when request.Desired is bool bold: s.Bold = bold; break;
            case "glow" when request.Desired is bool glow: s.Glow = glow; break;
            case "accentSung" when request.Desired is bool accent: s.AccentSung = accent; break;
            case "visualizer" when request.Desired is bool visualizer: s.Visualizer = visualizer; break;
            case "letterOff": s.LetterFx = false; break;
            case "letterFloat" or "letterRise":
                s.LetterFx = true;
                s.LetterStyle = request.Id == "letterRise" ? "rise" : "float";
                break;
            case "dockIcons" or "dockFirstIcon" when Native.WindowsBuild < 22000: return;
            case "dockLeft" or "dockIcons" or "dockFirstIcon" or "dockTray" or "dockManual":
                s.DockToLeft = request.Id == "dockLeft";
                s.DockToTray = request.Id == "dockTray";
                s.DockToIcons = request.Id == "dockIcons";
                s.DockToFirstIcon = request.Id == "dockFirstIcon";
                break;
            case "lock" when request.Desired is bool locked: s.Locked = locked; break;
            case "width": s.Width = Math.Clamp(s.Width + request.Step * 20, 160, 1400); break;
            case "offsetY": s.OffsetY = Math.Clamp(s.OffsetY - request.Step, -20, 20); break;
            case "alignLeft" or "alignCenter" or "alignRight" when !s.ManualPosition: return;
            case "alignLeft": s.Align = "left"; break;
            case "alignCenter": s.Align = "center"; break;
            case "alignRight": s.Align = "right"; break;
            case "reload": host.ReloadLyrics(); return;
            case "openLrc": ShowFolder(s.LyricsFolderResolved); return;
            case "extraLyrics" when request.Desired is bool lyrics:
                s.ExtraLyrics = lyrics;
                host.ReloadLyrics();
                break;
            case "extraCovers" when request.Desired is bool covers: s.ExtraCovers = covers; break;
            case "flyoutReturn": s.FlyoutReturnSec = Math.Clamp(s.FlyoutReturnSec + request.Step * .5, 1, 6); break;
            case "late": host.AdjustSync(+500); return;
            case "early": host.AdjustSync(-500); return;
            case "resetOffset": host.AdjustSync(0); return;
            case "lead0" or "lead150" or "lead300" or "lead500" or "lead800":
                s.LineLeadMs = int.Parse(request.Id.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture);
                break;
            case "diagLog" when request.Desired is bool log:
                if (s.Diagnostics == log) return;
                Diag.SetEnabled(s.Diagnostics = log);
                if (log) LogState(s);
                break;
            case "diagOpen": ShowFolder(Settings.AppDir, Diag.FilePath); return;
            case "exit": host.Quit(); return;
            default: return;
        }
        host.Save();
    }

    void LogState(Settings s)
    {
        var bar = Native.GetTaskbarRect();
        string position = bar is { } r ? $"{r.Left},{r.Top}-{r.Right},{r.Bottom}" : "not found";
        string dock = s.DockToTray ? "tray" : s.DockToIcons ? "icons" :
            s.DockToFirstIcon ? "first icon" : s.DockToLeft ? "left" : "manual";
        Diag.Write($"State: taskbar {position}, dock {dock}, locked {s.Locked}, align {s.TextAlignment}, width {s.Width}, " +
            $"font \"{s.FontFamily}\" {s.FontSize}{(s.Bold ? " bold" : "")}, offsetY {s.OffsetY}, " +
            $"theme {s.Theme}, taskbar light {host.Light}, visualizer {s.Visualizer}");
        if (host.Track is { } t)
            Diag.Write($"Track: \"{t.Artist}\" — \"{t.Title}\", album \"{t.Album}\", {t.Duration:m\\:ss}, " +
                $"player {t.Source}, lyrics {host.LyricStatus ?? "synced"}");
    }

    static void ShowFolder(string path, string? select = null)
    {
        Directory.CreateDirectory(path);
        string argument = File.Exists(select) ? $"/select,\"{select}\"" : $"\"{path}\"";
        using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", argument) { UseShellExecute = true });
    }

    bool updating;
    Updater.Release? update;

    void ScheduleCheck(int seconds) => updateTimer.Change(
        host.Prefs.AutoUpdate && Updater.Configured ? TimeSpan.FromSeconds(seconds) : Timeout.InfiniteTimeSpan,
        TimeSpan.FromDays(1));

    void StartUpdate(bool manual, Updater.Release? install = null)
    {
        if (updating || lifetime.IsCancellationRequested || !Updater.Configured) return;
        updating = true;
        _ = CheckOrInstallAsync(manual, install, lifetime.Token);
    }

    async Task CheckOrInstallAsync(bool manual, Updater.Release? install, CancellationToken token)
    {
        Updater.Release? found = null;
        string? error = null;
        bool installed = false;
        try
        {
            if (install == null) found = await Updater.CheckAsync(token).ConfigureAwait(false);
            else installed = await Updater.InstallAsync(install, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Diag.Write($"Update: {ex.Message}");
            error = install == null ? L.S("updateFailed") : L.F("updateInstallFailed", ex.Message);
        }
        if (token.IsCancellationRequested) return;
        host.Post(() =>
        {
            updating = false;
            if (installed) { host.Quit(); return; }
            if (error == null && install == null) update = found;
            if (!manual) return;
            nint owner;
            lock (gate) owner = child is { HasExited: false } process ? process.MainWindowHandle : 0;
            if (owner == 0) return;
            string message = error ?? (found == null ? L.F("updateLatest", Updater.Current) : L.F("updateInstall", found.Version));
            _ = Task.Run(() => MessageBox(owner, message, "HaloTaskbarLyrics", error == null ? 0x40u : 0x30u));
        });
    }
}
