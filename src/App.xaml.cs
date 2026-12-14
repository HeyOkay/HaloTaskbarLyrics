using System.Windows;

namespace TaskbarLyrics;

public partial class App : Application
{
    Mutex? _mutex;
    static readonly string[] Actions = ["--rescue", "--settings", "--flyout", "--menu", "--exit", "--rebind"];
    const string ReboundArg = "--taskbar-rebound";
    static bool rebound;
    static string EventName(int i) => "HaloTaskbarLyrics." + (i == 0 ? "Rescue" : Actions[i][2..]);

    /// <summary>Пользователь выбрал «Выход» (а не окно закрылось само — например, при перезапуске Проводника).</summary>
    public static bool Exiting { get; private set; }

    public static void Quit()
    {
        Exiting = true;
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Diag.Finish();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Только один экземпляр
        _mutex = new Mutex(true, "HaloTaskbarLyrics.SingleInstance", out bool created);
        // Запуск после обновления: старая версия ещё закрывается — ждём, пока она отпустит мьютекс
        bool restarted = e.Args.Contains(RestartArg);
        rebound = e.Args.Contains(ReboundArg);
        int command = Array.FindIndex(Actions, arg => e.Args.Contains(arg));
        if (!created && (e.Args.Contains(Updater.AfterUpdateArg) || restarted || rebound))
        {
            try { created = _mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { created = true; }
        }
        // Перезапуск после перезапуска Проводника: даём новой панели задач пару секунд «устояться» —
        // сразу после появления встроиться в неё не получалось
        if (created && restarted) Thread.Sleep(2000);
        if (!created)
        {
            if (rebound) { Shutdown(); return; }
            // Программа уже запущена. Повторный запуск — «спасательный круг»: если встроенный виджет
            // почему-то не виден, запущенная копия выключит встраивание и станет обычным окном
            try { using var signal = EventWaitHandle.OpenExisting(EventName(Math.Max(0, command))); signal.Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }
        if (command == 4) { Shutdown(); return; }
        var signals = Enumerable.Range(0, Actions.Length)
            .Select(i => new EventWaitHandle(false, EventResetMode.AutoReset, EventName(i))).ToArray();
        new Thread(() =>
        {
            while (true)
            {
                var action = Actions[WaitHandle.WaitAny(signals)];
                Dispatcher.BeginInvoke(new Action(() => (MainWindow as OverlayWindow)?.RunCommand(action)));
            }
        }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, a) =>
        {
            Log(a.Exception.ToString());
            a.Handled = true;
        };

        if (!Settings.Portable) Autostart.Migrate();
        Updater.CleanupOld();
        base.OnStartup(e);
        ShowOverlay(command >= 0 && Actions[command] != "--rebind" ? Actions[command] : null);
    }

    // An HWND created in standalone mode can stay transparent after a
    // successful late SetParent. Create WPF in the correct context once.
    // The replacement never restarts itself on another delayed attachment.
    internal static void Rebind(bool manual = false)
    {
        if (Exiting || (rebound && !manual) || Environment.ProcessPath is not { } exe) return;
        try
        {
            using var next = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, ReboundArg)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!
            });
            if (next == null) return;
            Diag.Write($"Rebinding widget after {(manual ? "manual request" : "late attachment")}, next PID {next.Id}");
            Quit();
        }
        catch (Exception ex) { Log("Rebind: " + ex.Message); }
    }

    static void ShowOverlay(string? command)
    {
        var w = new OverlayWindow { InitialCommand = command };
        Current.MainWindow = w;
        w.Show();
    }

    /// <summary>Аргумент запуска: программа перезапустила сама себя (после перезапуска Проводника).</summary>
    public const string RestartArg = "--restart";

    /// <summary>
    /// Проводник перезапустился — виджет остался внутри старой панели задач, и его не видно.
    /// Проще всего перезапустить программу целиком: новая копия встроится в новую панель, как при обычном запуске.
    /// </summary>
    public static void Restart()
    {
        if (Exiting) return;
        Exiting = true;
        Diag.Write("Restarting the program (Explorer restarted)");
        try
        {
            if (Environment.ProcessPath is { } exe)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, RestartArg)
                    { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
        }
        catch (Exception ex) { Log(ex.ToString()); }
        // Не Shutdown: закрыть «осиротевший» виджет Windows не даёт, и программа могла зависнуть.
        // Настройки сохраняются сразу при изменении, терять нечего; новая копия ждёт, пока эта завершится
        Diag.Finish();
        Environment.Exit(0);
    }

    public static void Log(string text)
    {
        Diag.Write("ERROR: " + text);
        try
        {
            Directory.CreateDirectory(Settings.AppDir);
            File.AppendAllText(Path.Combine(Settings.AppDir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }
}
