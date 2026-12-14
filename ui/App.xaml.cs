using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Win32.SafeHandles;

namespace TaskbarLyrics.Preferences;

public sealed partial class App : Application
{
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    readonly CancellationTokenSource lifetime = new();
    readonly SemaphoreSlim writer = new(1, 1);
    MainWindow? window;
    int pending;
    bool draining;

#if !NATIVE_LYRICS_UI
    public App() => InitializeComponent();
#endif

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
#if NATIVE_LYRICS_UI
        if (Environment.GetCommandLineArgs() is not [_, "--settings-child", var name, var host] ||
#else
        if (Environment.GetCommandLineArgs() is not [_, var name, var host] ||
#endif
            !name.StartsWith("HaloTaskbarLyrics.Settings.", StringComparison.Ordinal) ||
            !uint.TryParse(host, out uint expected))
        {
            Exit();
            return;
        }

        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var token = lifetime.Token;
        var protocol = SettingsProtocol.Default;

        async void Send(SettingsCommand request)
        {
            if (draining || token.IsCancellationRequested) return;
            pending++;
            try
            {
                await writer.WaitAsync(token);
                try { await SettingsProtocol.WriteAsync(pipe, request, protocol.SettingsCommand, token); }
                finally { writer.Release(); }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                lifetime.Cancel();
            }
        }

        try
        {
            await pipe.ConnectAsync(10000, token);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid != expected) return;
            var initial = await SettingsProtocol.ReadAsync(pipe, protocol.SettingsSnapshot, token);
#if NATIVE_LYRICS_UI
            // With explicit activation, application resources are available here
            // but not inside Application.Start's construction callback.
            Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider.Initialize();
            InitializeComponent();
#endif
            window = new MainWindow(initial, Send);
            // A rapid close after an edit must not tear down the pipe before
            // the overlay has accepted the last queued action.
            window.AppWindow.Closing += (_, e) =>
            {
                if (pending == 0 || token.IsCancellationRequested) return;
                e.Cancel = true;
                draining = true;
                window.Content.IsHitTestVisible = false;
            };
            window.Closed += (_, _) => lifetime.Cancel();
            window.PrepareForShow();
            window.Activate();

            while (!token.IsCancellationRequested)
            {
                var state = await SettingsProtocol.ReadAsync(pipe, protocol.SettingsSnapshot, token);
                // Only reconcile the newest response during rapid stepping or toggling.
                pending--;
                if (draining && pending == 0) break;
                if (pending == 0 || state.Error != null) window.ApplyState(state);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
        {
            // The overlay quit or restarted with Explorer.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                lifetime.Cancel();
                window?.Close();
            }
            Exit();
        }
    }
}
