using System.Diagnostics;
using System.Threading.Channels;

namespace TaskbarLyrics;

/// <summary>
/// Журнал диагностики для пользователей: включается в меню «Диагностика», по умолчанию выключен.
/// Пишет только технические события: версии, панель задач и трей, положение виджета, встраивание,
/// какой плеер и трек играет и откуда взят текст. Сами тексты песен в журнал не попадают.
/// Файл — diagnostics.log рядом с настройками; больше ~1 МБ — старый переименовывается в diagnostics.old.log.
/// </summary>
public static class Diag
{
    const long MaxBytes = 1_000_000;
    // Neither the WPF frame clock nor the taskbar callbacks should ever
    // wait on a file, even when the log rotates or the disk is unavailable.
    static readonly Channel<string> Messages = Channel.CreateBounded<string>(
        new BoundedChannelOptions(2048) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    static readonly Lazy<Task> Writer = new(() => Task.Run(DrainAsync));

    public static bool Enabled { get; private set; }

    public static string FilePath => Path.Combine(Settings.AppDir, "diagnostics.log");
    static string OldPath => Path.Combine(Settings.AppDir, "diagnostics.old.log");

    public static void SetEnabled(bool on)
    {
        if (on == Enabled) return;
        if (on)
        {
            Enabled = true;
            var v = typeof(Diag).Assembly.GetName().Version;
            Write($"==== Diagnostics on. HaloTaskbarLyrics {v}, Windows {Environment.OSVersion.Version} (build {Native.WindowsBuild}), " +
                  $"{(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}, .NET {Environment.Version}, language {System.Globalization.CultureInfo.CurrentUICulture.Name}");
        }
        else
        {
            Write("==== Diagnostics off");
            Enabled = false;
        }
    }

    public static void Write(string text)
    {
        if (!Enabled) return;
        _ = Writer.Value;
        Messages.Writer.TryWrite($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {text}");
    }

    static async Task DrainAsync()
    {
        var batch = new List<string>(64);
        while (await Messages.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            batch.Clear();
            while (batch.Count < 64 && Messages.Reader.TryRead(out var entry)) batch.Add(entry);
            try
            {
                Directory.CreateDirectory(Settings.AppDir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > MaxBytes) File.Move(FilePath, OldPath, true);
                File.AppendAllLines(FilePath, batch);
            }
            catch { /* журнал не должен ронять программу */ }
        }
    }

    internal static void Finish()
    {
        if (!Writer.IsValueCreated) return;
        Messages.Writer.TryComplete();
        Writer.Value.Wait(500);
    }

    internal readonly struct Timing(string operation) : IDisposable
    {
        readonly long started = Enabled ? Stopwatch.GetTimestamp() : 0;
        public void Dispose()
        {
            if (started == 0) return;
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms >= 16) Write($"UI work: {operation} {ms:F1}ms");
        }
    }
}
