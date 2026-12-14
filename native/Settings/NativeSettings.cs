using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TaskbarLyrics;

/// <summary>One lazy WinUI process. Only the taskbar owner mutates preferences.</summary>
internal sealed partial class NativeSettings : IDisposable
{
    readonly NativeHost host;
    readonly CancellationTokenSource lifetime = new();
    readonly System.Threading.Timer updateTimer;
    Process? child;
    readonly object gate = new();
    // Widget rendering and command dispatch share the owner's STA. An empty
    // key previews the default face, while null means no preview at all.
    static string? previewFont;
    internal static string? DisplayFont(Settings prefs) => previewFont ?? prefs.FontFamily;

    void PreviewFont(string? key)
    {
        var previous = DisplayFont(host.Prefs);
        previewFont = key;
        if (previous != DisplayFont(host.Prefs)) host.RefreshWidget();
    }

    internal NativeSettings(NativeHost host)
    {
        this.host = host;
        updateTimer = new(_ => host.Post(() => { if (host.Prefs.AutoUpdate) StartUpdate(false); }));
        ScheduleCheck(30);
    }

    [DllImport("Microsoft.WindowsAppRuntime.dll", ExactSpelling = true)]
    static extern int WindowsAppRuntime_EnsureIsLoaded();

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(nint hwnd, int command);

    [DllImport("user32.dll")]
    static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(nint hwnd, string message, string title, uint flags);

    // Keep platform activation completely outside the resident widget path.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int RunChild(string[] args)
    {
        if (args is not ["--settings-child", var name, var hostId] ||
            !name.StartsWith("HaloTaskbarLyrics.Settings.", StringComparison.Ordinal) ||
            !uint.TryParse(hostId, out _)) return 2;
        try
        {
            Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
            Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY_PID",
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            Marshal.ThrowExceptionForHR(WindowsAppRuntime_EnsureIsLoaded());
            return Preferences.App.Run(new NativeFontFiles(), App.Log);
        }
        catch (Exception ex) { App.Log($"Settings startup: {ex}"); return 2; }
    }

    internal void Open()
    {
        MenuWindow.CloseOpen();
        lock (gate)
        {
            if (lifetime.IsCancellationRequested) return;
            if (child is { HasExited: false } existing)
            {
                existing.Refresh();
                if (existing.MainWindowHandle is var hwnd && hwnd != 0)
                {
                    if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);
                    Native.SetForegroundWindow(hwnd);
                }
                return;
            }
            _ = RunSessionAsync(lifetime.Token);
        }
    }

    async Task RunSessionAsync(CancellationToken token)
    {
        Process? process = null;
        bool connected = false;
        try
        {
            string name = $"HaloTaskbarLyrics.Settings.{Guid.NewGuid():N}";
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance);
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                ArgumentList = { "--settings-child", name, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) }
            };
            child = process = Process.Start(start) ?? throw new InvalidOperationException();
            using (var startup = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                startup.CancelAfter(TimeSpan.FromSeconds(30));
                var connection = pipe.WaitForConnectionAsync(startup.Token);
                if (await Task.WhenAny(connection, process.WaitForExitAsync(startup.Token)).ConfigureAwait(false) != connection)
                    throw new IOException("Settings exited before connecting.");
                await connection.ConfigureAwait(false);
                startup.Cancel();
            }
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != process.Id)
                throw new UnauthorizedAccessException();
            connected = true;
            var protocol = SettingsProtocol.Default;
            SettingsCommand request = new();
            while (!token.IsCancellationRequested)
            {
                // Serialize edits on the native message loop. Never run pipe I/O
                // or child lifetime waits on the taskbar's rendering thread.
                var response = await DispatchAsync(request, token).ConfigureAwait(false);
                await SettingsProtocol.WriteAsync(pipe, response, protocol.SettingsSnapshot, token).ConfigureAwait(false);
                request = await SettingsProtocol.ReadAsync(pipe, protocol.SettingsCommand, token).ConfigureAwait(false);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (IOException) when (connected) { }
        catch (Exception ex)
        {
            App.Log($"Settings session: {ex}");
            _ = Task.Run(() => MessageBox(0, L.Lang == "ru"
                ? "Не удалось открыть настройки. Проверьте файлы приложения."
                : "Could not open settings. Check the application files.", "HaloTaskbarLyrics", 0x30));
        }
        finally
        {
            lock (gate)
            {
                if (child == process)
                {
                    child = null;
                    // Closing a picker or losing its process never commits the
                    // preview, even if a different preference was saved.
                    if (!token.IsCancellationRequested) host.Post(() => PreviewFont(null));
                }
            }
            process?.Dispose();
        }
    }

    Task<SettingsSnapshot> DispatchAsync(SettingsCommand request, CancellationToken token)
    {
        var result = new TaskCompletionSource<SettingsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Post(() =>
        {
            if (token.IsCancellationRequested) return;
            try { result.TrySetResult(Apply(request)); }
            catch (Exception error) { result.TrySetException(error); }
        });
        return result.Task.WaitAsync(token);
    }

    public void Dispose()
    {
        updateTimer.Dispose();
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
