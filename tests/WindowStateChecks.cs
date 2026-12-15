using TaskbarLyrics.Preferences;

internal static class WindowStateChecks
{
    internal static void Run()
    {
        var defaults = TaskbarLyrics.Settings.FirstRun();
        if (defaults is not { X: 0, OffsetXDip: 0, Width: 420, FontSize: 15, FontFamily: "Google Sans",
            Bold: false, Glow: true, AccentSung: true, LetterFx: true, LetterStyle: "float", Visualizer: true,
            StartButton: true, StartButtonReactsToSound: true, Align: "left", OffsetY: 0, LineLeadMs: 300,
            FlyoutReturnSec: 2.5, Theme: TaskbarLyrics.ThemeMode.System, Language: "en", Locked: true,
            DockToTray: false, DockToIcons: false, DockToFirstIcon: false, DockToLeft: true,
            AutoUpdate: true, Diagnostics: false, LyricsFolder: null, TrackOffsets.Count: 0 })
            throw new Exception("New profile preset");
        var old = System.Text.Json.JsonSerializer.Deserialize<TaskbarLyrics.Settings>(
            """{"DockToTray":true,"Align":"right","Language":"ru","StartButton":false}""");
        if (old is not { DockToTray:true, DockToLeft:false, Align:"right", Language:"ru", StartButton:false })
            throw new Exception("Existing profile overwritten");
        foreach (string manual in new[] { "left", "center", "right" })
        {
            var profile = new TaskbarLyrics.Settings { Align = manual };
            foreach (string mode in new[] { "tray", "left", "icons", "first", "manual" })
            {
                profile.DockToTray = mode == "tray";
                profile.DockToLeft = mode == "left";
                profile.DockToIcons = mode == "icons";
                profile.DockToFirstIcon = mode == "first";
                string expected = mode switch { "left" => "left", "manual" => manual, _ => "right" };
                if (profile.TextAlignment != expected || profile.ManualPosition != (mode == "manual") ||
                    profile.Align != manual)
                    throw new Exception($"Incorrect alignment in {mode} with manual preference {manual}");
            }
        }
        Console.WriteLine("OK automatic alignment for all four docks and preserved manual alignment");
        if (new SettingsWindowState() is not { Width:790.4, Height:684.8, RailExpanded:false,
            Maximized:false, X:null, Y:null }) throw new Exception("New Settings window layout");
        Console.WriteLine("OK new profile preset and legacy settings");
        string path = Path.Combine(AppContext.BaseDirectory, "state-" + Guid.NewGuid().ToString("N"));
        var store = new WindowStateStore(path);
        string file = Path.Combine(path, "settings-window.json");
        try
        {
            if (store.Load() != new SettingsWindowState()) throw new Exception("Default layout");
            var first = new SettingsWindowState(1543/1.5, 951/1.5, false, -1700, 29, 144, "Display", false);
            store.SaveAsync(first).GetAwaiter().GetResult();
            if (new WindowStateStore(path).Load()!=first) throw new Exception("DPI and rail persistence");
            var final = first with { RailExpanded=true, Maximized=true };
            Task.WaitAll(store.SaveAsync(first),store.SaveAsync(final));
            if (store.Load()!=final) throw new Exception("Close during delayed write");
            string json = File.ReadAllText(file);
            if (json.Contains("\"page\"")) throw new Exception("Storing a page is not allowed");
            File.WriteAllText(file, json.Insert(json.LastIndexOf('}'), ",\"page\":\"lyrics\""));
            if (store.Load()!=final) throw new Exception("Legacy page must not affect layout");
            File.WriteAllText(file,"{broken");
            if (store.Load()!=new SettingsWindowState()) throw new Exception("Corrupt state recovery");
            File.WriteAllText(file,"{\"width\":-1,\"height\":700,\"railExpanded\":false}");
            if (store.Load()!=new SettingsWindowState()) throw new Exception("Invalid size accepted");
            Console.WriteLine("OK Settings size, position, DPI, rail, maximize, write order, invalid JSON fallback");
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
            if (Directory.Exists(path)) Directory.Delete(path);
        }
    }
}
