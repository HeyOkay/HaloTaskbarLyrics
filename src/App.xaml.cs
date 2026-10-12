using System.Windows;

namespace TaskbarLyrics;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _rescue;

    /// <summary>Пользователь выбрал «Выход» (а не окно закрылось само — например, при перезапуске Проводника).</summary>
    public static bool Exiting { get; private set; }

    public static void Quit()
    {
        Exiting = true;
        Current.Shutdown();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Только один экземпляр
        _mutex = new Mutex(true, "HaloTaskbarLyrics.SingleInstance", out bool created);
        // Запуск после обновления: старая версия ещё закрывается — ждём, пока она отпустит мьютекс
        bool restarted = e.Args.Contains(RestartArg);
        if (!created && (e.Args.Contains(Updater.AfterUpdateArg) || restarted))
        {
            try { created = _mutex.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { created = true; }
        }
        // Перезапуск после перезапуска Проводника: даём новой панели задач пару секунд «устояться» —
        // сразу после появления встроиться в неё не получалось
        if (created && restarted) Thread.Sleep(2000);
        if (!created)
        {
            // Программа уже запущена. Повторный запуск — «спасательный круг»: если встроенный виджет
            // почему-то не виден, запущенная копия выключит встраивание и станет обычным окном
            try { EventWaitHandle.OpenExisting("HaloTaskbarLyrics.Rescue").Set(); } catch { }
            Shutdown();
            return;
        }
        _rescue = new EventWaitHandle(false, EventResetMode.AutoReset, "HaloTaskbarLyrics.Rescue");
        var rescue = _rescue;
        new Thread(() =>
        {
            while (rescue.WaitOne())
                Dispatcher.BeginInvoke(new Action(() => (MainWindow as OverlayWindow)?.Rescue()));
        }) { IsBackground = true }.Start();

        DispatcherUnhandledException += (_, a) =>
        {
            Log(a.Exception.ToString());
            a.Handled = true;
        };

        Autostart.Migrate();
        Updater.CleanupOld();
        base.OnStartup(e);
        ShowOverlay();
    }

    static void ShowOverlay()
    {
        var w = new OverlayWindow();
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
