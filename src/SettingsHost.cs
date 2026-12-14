using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace TaskbarLyrics;

/// <summary>One lazy, current-user WinUI client. Only the overlay executes actions and writes settings.</summary>
internal static class SettingsHost
{
    static Process? child;
    static CancellationTokenSource? lifetime;

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(nint hwnd, int command);

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint hwnd);

    public static void Open(Func<List<MenuEntry>> buildMenu)
    {
        if (child is { HasExited: false } existing)
        {
            existing.Refresh();
            if (existing.MainWindowHandle is var hwnd && hwnd != 0)
            {
                if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);
                SetForegroundWindow(hwnd);
            }
            return;
        }

        _ = RunAsync(buildMenu);
    }

    public static void Shutdown() => lifetime?.Cancel();

    static async Task RunAsync(Func<List<MenuEntry>> buildMenu)
    {
        using var session = new CancellationTokenSource();
        lifetime = session;
        var token = session.Token;
        bool connected = false;
        try
        {
            string name = $"HaloTaskbarLyrics.Settings.{Guid.NewGuid():N}";
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance);
            string folder = Path.Combine(AppContext.BaseDirectory, "Settings");
            var start = new ProcessStartInfo(Path.Combine(folder, "HaloTaskbarLyrics.Settings.exe"))
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                ArgumentList = { name, Environment.ProcessId.ToString() }
            };

            using var process = Process.Start(start) ?? throw new InvalidOperationException();
            child = process;
            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                startup.CancelAfter(TimeSpan.FromSeconds(30));
                var connection = pipe.WaitForConnectionAsync(startup.Token);
                if (await Task.WhenAny(connection, process.WaitForExitAsync(startup.Token)) != connection)
                    throw new IOException("Settings exited before connecting.");
                await connection;
                startup.Cancel();
            }

            // Authenticate against the exact child process, not a shared password in the command line.
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != process.Id)
                throw new UnauthorizedAccessException();
            connected = true;

            var protocol = SettingsProtocol.Default;
            SettingsCommand request = new();
            while (!token.IsCancellationRequested)
            {
                var response = await Application.Current.Dispatcher.InvokeAsync(() => Apply(buildMenu, request));
                await SettingsProtocol.WriteAsync(pipe, response, protocol.SettingsSnapshot, token);
                request = await SettingsProtocol.ReadAsync(pipe, protocol.SettingsCommand, token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (IOException) when (connected) { } // Settings closed.
        catch (Exception e)
        {
            App.Log($"Settings: {e}");
            MessageBox.Show(L.Lang == "ru"
                ? "Не удалось открыть настройки. Проверьте папку Settings рядом с программой."
                : "Could not open settings. Check the Settings folder next to the app.",
                "HaloTaskbarLyrics", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (lifetime == session) { lifetime = null; child = null; }
        }
    }

    // Resolve fresh handlers on every request. Menu order changes across Windows versions
    // and when a release becomes available, so no client-supplied array index is used.
    static Dictionary<string, MenuEntry> Commands(List<MenuEntry> menu)
    {
        string[] keys =
        [
            "autostart", "startButton", "startButtonSound", "exit", "font", "bold", "fontSize", "glow", "accentSung", "visualizer",
            "letterOff", "letterFloat", "letterRise", "dockTray", "dockIcons", "dockFirstIcon", "dockLeft", "dockManual", "lock", "width",
            "offsetY", "alignLeft", "alignCenter", "alignRight", "themeSystem", "themeLight", "themeDark",
            "late", "early", "resetOffset", "reload", "openLrc", "flyoutReturn", "updateCheck", "updateAuto",
            "diagLog", "diagOpen"
        ];
        var ids = keys.ToDictionary(L.S, key => key);
        ids.Add("English", "en");
        ids.Add("Русский", "ru");
        ids.Add(L.S("aheadOff"), "lead0");
        foreach (int ms in new[] { 150, 300, 500, 800 })
            ids.Add(L.F("aheadSec", ms / 1000.0), $"lead{ms}");

        var result = new Dictionary<string, MenuEntry>();
        foreach (var item in menu.SelectMany(row => row.Children ?? [row]))
        {
            if (!item.Enabled || item.IsSeparator) continue;
            if (ids.TryGetValue(item.Header, out var key)) result[key] = item;
            else if (item.Header.StartsWith(L.F("updateInstall", ""), StringComparison.Ordinal))
                result["updateInstall"] = item;
        }
        return result;
    }

    internal static SettingsSnapshot Apply(Func<List<MenuEntry>> buildMenu, SettingsCommand request)
    {
        var items = Commands(buildMenu());
        string? error = null;
        if (!string.IsNullOrEmpty(request.Id) && items.TryGetValue(request.Id, out var item))
        {
            try
            {
                if (request.Desired != item.Checked)
                {
                    var action = request.Step switch { -1 => item.Decrease, 1 => item.Increase, 0 => item.Action, _ => null };
                    action?.Invoke();
                }
            }
            catch (Exception ex)
            {
                App.Log($"Settings action {request.Id}: {ex}");
                error = L.Lang == "ru" ? "Не удалось применить изменение." : "Could not apply this change.";
            }
            items = Commands(buildMenu());
        }

        var version = typeof(SettingsHost).Assembly.GetCustomAttributes(false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()
            ?.InformationalVersion.Split('+')[0] ?? Updater.Current.ToString();
        return new(L.Lang, version,
            items.ToDictionary(pair => pair.Key,
                pair => new SettingValue(pair.Value.Header, pair.Value.Checked, pair.Value.Value?.Invoke())), error);
    }
}
