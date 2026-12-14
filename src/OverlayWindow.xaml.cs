using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TaskbarLyrics;

public partial class OverlayWindow : Window
{
    readonly MediaWatcher _media = new();
    readonly Settings _settings = Settings.Load();
    internal string? InitialCommand { get; init; }
    readonly LyricsService _lyrics;

    // Explorer can keep input pending on the shared queue while Start is open.
    // Background-priority work, including the default DispatcherTimer, then waits.
    readonly DispatcherTimer _slow = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(30) }; // первая проверка через 30 с, дальше раз в сутки
    Updater.Release? _update;   // найденная новая версия
    bool _updateBusy;
    readonly Stopwatch _sincePoll = new();

    IntPtr _hwnd;
    MediaSnapshot? _snap;
    TrackInfo? _track;
    string? _trackKey;
    List<LyricLine>? _lines;
    string _source = "";
    int _shownIndex = int.MinValue;
    CancellationTokenSource? _cts;
    bool _polling, _dragging, _hiddenForFullscreen;
    bool _embedded;             // виджет живёт внутри окна панели задач
    string? _lyricsStatusKey;   // почему нет синхронного текста (ключ строки Loc) — для панели с текстом
    bool _ringClick;            // левую кнопку нажали на кольце: при отпускании — открыть/закрыть панель с текстом
    int _clickStartX;
    int _dragStartCursorX, _dragStartWindowX;
    bool _dissolving;           // строка медленно растворяется в паузе
    bool _activeHidden;         // активная строка уже растворена (невидима)

    // Сцена: активная строка и строка, которая сейчас уходит
    TextBlock _active, _idle;
    bool _singing;              // активная строка — строка текста (заливка идёт)
    Color _hi, _dim, _glow;
    Color _sung;                // цвет пропетой части: обычный или акцентный

    // Свечение пропетого текста
    readonly SungGlow _sungGlow = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();

    // Кольцо-визуализатор (видно всегда) и звук для «дыхания»
    readonly AudioLevel _audio = new();
    DateTime _audioRetry;       // когда можно снова попробовать включить захват звука
    double _ringFade;           // плавное появление кольца при запуске
    bool _ringPressed;          // кнопку мыши держат на кольце — оно сжимается в залитую точку
    double _ringPress;          // 0…1, плавно
    readonly SolidColorBrush _ringFill = new(Colors.Transparent) { Opacity = 0 };
    int _embedFails;            // сколько раз подряд не удалось встроиться в панель (пробуем снова каждую секунду)
    bool _embedOff;             // встраивание в панель не удалось или выключено «спасательным кругом» (до перезапуска)
    int _fullscreenHits;        // сколько проверок подряд поверх панели полноэкранное окно
    Native.WinEventProc? _winEvent; // держим ссылку, иначе сборщик мусора удалит обработчик
    IntPtr _winEventHook;
    StartButton? _start;        // своя кнопка «Пуск» (если включена в меню)
    bool _lightBar;

    bool _titleGlow;            // текст не найден — свечение на весь заголовок
    bool _glowOn;               // свечение пропетого текста сейчас видно (тоже «дышит» от музыки)
    double _noteLevel;
    double _glowFast, _glowSlow;  // уровень для свечения: быстрый (вспышки) и медленный (фон)
    internal const double GlowOpacity = SungGlow.Opacity;

    const int NoTimelineIndex = -1000;

    // Значки состояний вместо надписей (подробности — во всплывающей подсказке при наведении)
    const string SymWaiting = "♪";       // ждём музыку
    const string SymSearching = "⋯";     // ищу текст
    const string SymNotFound = "∅";      // текст не найден
    const string SymInstrumental = "♪";  // инструментал / проигрыш
    const string SymUntimed = "≡";       // текст есть, но без таймингов
    const string SymError = "⚠";         // ошибка сети
    const string SymNoTimeline = "◌";    // плеер не сообщает позицию

    // Параметры анимации
    const double BlurMax = 12;       // насколько размыта строка в начале/конце перехода
    const double Travel = 9;         // сдвиг по вертикали, DIP
    const double ScaleFrom = 0.94;
    static readonly TimeSpan InDuration = TimeSpan.FromMilliseconds(420);
    static readonly TimeSpan OutDuration = TimeSpan.FromMilliseconds(300);

    // Растворение в паузах: если после строки тишина дольше MinPause, строка тает в размытии,
    // и чем пауза длиннее, тем медленнее (доля паузы, но в пределах DissolveMin…DissolveMax)
    static readonly TimeSpan MinPause = TimeSpan.FromSeconds(4);
    static readonly TimeSpan DissolveDelay = TimeSpan.FromSeconds(3);
    static readonly TimeSpan DissolveMin = TimeSpan.FromMilliseconds(800);
    static readonly TimeSpan DissolveMax = TimeSpan.FromSeconds(4);
    const double DissolveShare = 0.6;
    const double DissolveBlur = 18;

    public OverlayWindow()
    {
        InitializeComponent();
        if (string.IsNullOrEmpty(_settings.Language))
        {
            // Первый запуск: язык интерфейса — по языку Windows
            _settings.Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";
            _settings.Save();
        }
        L.Set(_settings.Language);
        Diag.SetEnabled(_settings.Diagnostics);
        if (_settings.Locked) Root.Cursor = Cursors.Arrow;
        ApplyOffsetY();
        ApplyAlignment();
        _lyrics = new LyricsService(() => _settings.LyricsFolderResolved);

        ApplyTheme();
        PrepareLine(LineA);
        PrepareLine(LineB);
        PrepareGlow();
        _active = LineA;
        _idle = LineB;
        ApplyFont(_settings.FontFamily);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Native.OwnChildren.Add(_hwnd);
            Native.MakeToolWindow(_hwnd); // не в Alt+Tab и не забирает фокус
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            // Прижаты к трею: пока не узнали его границу, виджет невидим — иначе он на долю секунды
            // появлялся сильно левее и потом перепрыгивал на место (см. Reveal)
            if (_settings.DockToTray || IconsDock || _settings.DockToLeft) Opacity = 0;
            Attach();
            PlaceWindow();
            DiagState("Started");
            // Смена активного окна, сворачивание/разворачивание, Win+D — сразу проверяем, не оказались ли под панелью
            _winEvent = (_, ev, _, _, _, _, _) =>
            {
                EnsureOnTop();
                _start?.OnShellEvent(ev);
                RequestLayout();
            };
            _winEventHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero, _winEvent, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        };

        Loaded += async (_, _) =>
        {
            ShowStatus(SymWaiting, L.S("waiting"));
            try { await _media.StartAsync(); }
            catch (Exception ex) { App.Log(ex.ToString()); ShowStatus(SymError, L.S("noSmtc")); }
            _slow.Start();
            StartTracking();
            _ = RevealLaterAsync();
            if (Updater.Configured && _settings.AutoUpdate) _updateTimer.Start();
            _idleTick.Tick += IdleFrame;
            _motionUntil = Environment.TickCount64 + 1500;
            CompositionTarget.Rendering += OnRender;
            _frameWatch = new System.Threading.Timer(CheckFrameClock, Dispatcher, 250, 16);
            UpdateStartButton();
            await PollAsync();
            if (InitialCommand != null) RunCommand(InitialCommand);
        };
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnRender;
            _idleTick.Stop();
            _idleTick.Tick -= IdleFrame;
            _frameWatch?.Dispose();
            _frameWatch = null;
            _rescueClock?.Dispose();
            HideTip();
            _tipWin?.Dispose();
            LyricsFlyout.DiscardPrepared();
            LyricsFlyout.CloseOpen();
            StopTracking();
            _start?.Dispose();
            MenuWindow.CloseOpen();
            SettingsHost.Shutdown();
            Native.OwnChildren.Remove(_hwnd);
            _slow.Stop();
            _updateTimer.Stop();
            _audio.Dispose();
            if (_winEventHook != IntPtr.Zero) Native.UnhookWinEvent(_winEventHook);
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            Theme.AccentChanged -= OnAccentChanged;
            // Виджет закрылся не по «Выходу» (например, его уничтожил перезапуск Проводника) — перезапускаем программу
            if (!App.Exiting) { Diag.Write("Widget closed (Explorer restarted?)"); App.Restart(); }
        };

        _slow.Tick += async (_, _) => { KeepOnTaskbar(); UpdateStartButton(); await PollAsync(); };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(24);
            await CheckUpdatesAsync(manual: false);
        };

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        // Акцент сменился (в том числе Windows подобрала его под новые обои) — перекрашиваемся сразу
        Theme.AccentChanged += OnAccentChanged;

    }

    // Отписываемся при закрытии: после перезапуска Проводника создаётся новый виджет, а старый не должен
    // оставаться подписанным на системные события
    void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e) => Dispatcher.Invoke(ApplyTheme);
    void OnAccentChanged() => Dispatcher.BeginInvoke(new Action(ApplyTheme));

    /// <summary>Виджет был невидим, пока искали границу трея, — показываем.</summary>
    void Reveal()
    {
        if (Opacity < 1) Opacity = 1;
    }

    /// <summary>Трей так и не нашёлся (или прижатие выключено) — всё равно показываемся через 1,5 с.</summary>
    async Task RevealLaterAsync()
    {
        await Task.Delay(1500);
        Reveal();
    }

    // ---------------- Для панели с текстом (LyricsFlyout) ----------------

    internal TrackInfo? CurrentTrack => _track;
    internal List<LyricLine>? CurrentLines => _lines;
    internal MediaSnapshot? CurrentSnapshot => _snap;
    internal MediaWatcher Media => _media;
    internal Settings Prefs => _settings;
    internal string? LyricsStatusKey => _lyricsStatusKey;
    /// <summary>Позиция для текста (с ручным сдвигом синхронизации).</summary>
    internal TimeSpan PlaybackPosition => _snap == null ? TimeSpan.Zero : CurrentPosition();
    /// <summary>Позиция в треке, как её сообщает плеер (для полосы времени).</summary>
    internal TimeSpan RawPosition => _snap is { } s ? s.Position + (s.Playing ? _sincePoll.Elapsed * s.Rate : TimeSpan.Zero) : TimeSpan.Zero;
    internal double LineFill(int i, TimeSpan pos) => _lines != null && i >= 0 && i < _lines.Count ? Fraction(i, pos) : 0;
    /// <summary>Ручной сдвиг синхронизации текущего трека (меню «Синхронизация»).</summary>
    internal TimeSpan TrackOffset => _trackKey != null ? TimeSpan.FromMilliseconds(_settings.TrackOffsets.GetValueOrDefault(_trackKey)) : TimeSpan.Zero;
    /// <summary>Когда заливка строки i доходит до конца (для панели с текстом).</summary>
    internal TimeSpan LineEndAt(int i) => _lines != null && i >= 0 && i < _lines.Count ? LineEnd(i) : TimeSpan.Zero;
    internal Task RefreshMediaAsync() => PollAsync();

    /// <summary>Центр кольца на экране, физические пиксели.</summary>
    internal Point RingScreenCenter()
    {
        try
        {
            // Центр кольца внутри нашего окна (DIP) + положение окна на экране (физ. пиксели).
            // Так точнее, чем PointToScreen, для окна, встроенного в панель задач
            var c = Ring.TranslatePoint(new Point(Ring.ActualWidth / 2, Ring.ActualHeight / 2), this);
            if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var r))
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                return new Point(r.Left + c.X * dpi.DpiScaleX, r.Top + c.Y * dpi.DpiScaleY);
            }
            return Ring.PointToScreen(new Point(Ring.ActualWidth / 2, Ring.ActualHeight / 2));
        }
        catch
        {
            Native.GetCursorPos(out var p);
            return new Point(p.X, p.Y);
        }
    }

    void ToggleFlyout()
    {
        HideTip();
        if (LyricsFlyout.IsOpen) LyricsFlyout.CloseOpen();
        // Ничего не играет (нет ни одного плеера с треком) — панель не открываем: показывать в ней нечего
        else if (_track == null) Diag.Write("Flyout: not opened, no media source");
        else LyricsFlyout.Open(this);
    }

    bool IsOverRing(MouseEventArgs e)
    {
        double x = e.GetPosition(Stage).X;
        return _settings.DockToLeft ? x <= LeadingColumn.ActualWidth + 2 :
            x >= Stage.ActualWidth - RingColumn.ActualWidth - 2;
    }

    // ---------------- Трек и текст ----------------

    async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var snap = await _media.PollAsync();
            _snap = snap;
            _watchPlaying = snap?.Playing == true;
            if (_watchPlaying || (_track == null) != (snap == null)) WakeForMotion();
            _sincePoll.Restart();

            var t = snap?.Track;
            string? key = t?.Key;
            if (key != _trackKey)
            {
                Diag.Write(t == null ? "Track: none" : $"Track: \"{t.Artist}\" — \"{t.Title}\", album \"{t.Album}\", {t.Duration:m\\:ss}, player {t.Source}");
                _track = t;
                _trackKey = key;
                WakeForMotion();
                OnTrackChanged();
                if (t != null)
                {
                    RememberCover(t);
                    LyricsFlyout.PrepareSoon(this);
                }
            }
        }
        catch (Exception ex) { App.Log(ex.ToString()); }
        finally { _polling = false; }
    }

    /// <summary>
    /// Через 2 с после начала трека запоминаем его обложку — чтобы потом узнать её, если плеер
    /// по ошибке покажет её у другого трека без обложки (см. MediaWatcher.GetCoverAsync).
    /// </summary>
    async void RememberCover(TrackInfo t)
    {
        try
        {
            await Task.Delay(2000);
            if (_track?.Key == t.Key) await _media.GetCoverAsync(t);
        }
        catch (Exception ex) { Diag.Write("Cover: " + ex.Message); }
    }

    void OnTrackChanged(bool force = false)
    {
        _cts?.Cancel();
        _lines = null;
        _shownIndex = int.MinValue;

        var t = _track;
        _lyricsStatusKey = t == null ? null : "searching";
        if (t == null) { ShowStatus("", null); return; }

        // Без значка в самой строке: когда текст загрузится, заголовок уже тот же и не перерисовывается
        ShowStatus(t.DisplayName, $"{t.DisplayName}\n{SymSearching}  {L.S("searching")}");
        var cts = _cts = new CancellationTokenSource();
        _ = LoadAsync(t, force, cts.Token);
    }

    async Task LoadAsync(TrackInfo t, bool force, CancellationToken ct)
    {
        try
        {
            var r = await _lyrics.GetAsync(t, force, ct);
            if (ct.IsCancellationRequested) return;

            Diag.Write(r == null ? "Lyrics: not found"
                : $"Lyrics: source {r.Source}, synced {(!string.IsNullOrWhiteSpace(r.Synced) ? "yes" : "no")}, plain {(!string.IsNullOrWhiteSpace(r.Plain) ? "yes" : "no")}, instrumental {r.Instrumental}");
            if (r == null)
            {
                _lyricsStatusKey = "notFound";
                ShowTrackStatus(t, SymNotFound, L.S("notFound"));
            }
            else if (r.Instrumental)
            {
                _lyricsStatusKey = "instrumental";
                ShowTrackStatus(t, SymInstrumental, L.S("instrumental"));
            }
            else if (!string.IsNullOrWhiteSpace(r.Synced) && LrcParser.Parse(r.Synced) is { Count: > 0 } lines)
            {
                _lyricsStatusKey = null;
                _lines = lines;
                _source = r.Source;
                _shownIndex = int.MinValue; // OnRender сам покажет нужную строку
                WakeForMotion();
            }
            else
            {
                _lyricsStatusKey = "untimed";
                ShowTrackStatus(t, SymUntimed, L.S("untimed"));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log(ex.ToString());
            if (!ct.IsCancellationRequested)
            {
                _lyricsStatusKey = "netError";
                ShowTrackStatus(t, SymError, L.S("netError"));
            }
        }
    }

    TimeSpan CurrentPosition()
    {
        var s = _snap!;
        var p = s.Position;
        if (s.Playing) p += _sincePoll.Elapsed * s.Rate;
        return p + TrackOffset;
    }

    long _lastFrameStamp;
    TimeSpan _lastGcPause;
    double _lastWidgetMs;
    System.Threading.Timer? _frameWatch;
    HaloBattery.Host.Surfaces.NativeAnimationClock? _rescueClock;
    readonly FrameRecovery _recovery = new();
    volatile bool _watchPlaying;
    volatile int _staleMs = 25;
    int _wakeQueued;
    long _rescueStarted;
    int _rescueFrames;
    long _lastRescuePoll;

    // Explorer can suspend WPF's normal render requests after opening Start
    // while the window continues to process messages. The independent timer
    // never touches WPF or queues work during normal rendering.
    void CheckFrameClock(object? state)
    {
        long frame = Volatile.Read(ref _lastFrameStamp);
        if (!_watchPlaying || frame == 0 || Stopwatch.GetElapsedTime(frame).TotalMilliseconds < _staleMs ||
            Interlocked.Exchange(ref _wakeQueued, 1) != 0) return;
        var dispatcher = (Dispatcher)state!;
        long queued = Stopwatch.GetTimestamp();
        dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
        {
            try
            {
                if (!_watchPlaying || _frameWatch == null || _lastFrameStamp != frame ||
                    _hiddenForFullscreen || !IsVisible || App.Exiting) return;
                InvalidateVisual();
                if (_rescueClock?.IsActive == true) return;
                var rate = HaloBattery.Host.Surfaces.NativeAnimationClock.RefreshRateAt(0, 0).UsedHz;
                _staleMs = Math.Max(25, (int)Math.Ceiling(1500 / rate));
                _rescueClock ??= new(action => Dispatcher.BeginInvoke(DispatcherPriority.Render, action), RequestWidgetFrame);
                _rescueStarted = Stopwatch.GetTimestamp();
                _rescueFrames = 0;
                _recovery.Begin(rate);
                _rescueClock.Begin(rate);
                _rescueClock.ScheduleNext();
                if (Diag.Enabled)
                    Diag.Write($"Widget wake: stale={Stopwatch.GetElapsedTime(frame).TotalMilliseconds:F1}ms " +
                        $"dispatch={Stopwatch.GetElapsedTime(queued).TotalMilliseconds:F1}ms start={Native.IsStartMenuForeground()} target={rate:F0}Hz");
            }
            catch (System.ComponentModel.Win32Exception ex) { Diag.Write("Widget clock: " + ex.Message); }
            finally { Volatile.Write(ref _wakeQueued, 0); }
        }));
    }

    void RequestWidgetFrame()
    {
        if (!_watchPlaying || _frameWatch == null || _hiddenForFullscreen || !IsVisible || App.Exiting)
        {
            EndWidgetRecovery();
            return;
        }
        // Request a real composition pass. OnRender is still the only code
        // advancing the visualizer, fill, letter animation and taskbar motion.
        long now = Stopwatch.GetTimestamp();
        var action = _recovery.Tick(Stopwatch.GetElapsedTime(_rescueStarted, now).TotalMilliseconds,
            Stopwatch.GetElapsedTime(_lastFrameStamp, now).TotalMilliseconds, _rescueFrames);
        if (action == FrameRecovery.Action.Stop) { EndWidgetRecovery(); return; }
        if (action == FrameRecovery.Action.Request) InvalidateVisual();
        if (!_polling && _sincePoll.ElapsedMilliseconds > 1200 &&
            Stopwatch.GetElapsedTime(_lastRescuePoll).TotalMilliseconds > 1000)
        {
            _lastRescuePoll = Stopwatch.GetTimestamp();
            _ = PollAsync();
        }
    }

    void EndWidgetRecovery()
    {
        if (_rescueClock?.IsActive != true) return;
        _rescueClock.Stop();
        double elapsed = Stopwatch.GetElapsedTime(_rescueStarted).TotalSeconds;
        if (Diag.Enabled && elapsed >= .2)
            Diag.Write($"Widget recovered: {_rescueFrames} frames in {elapsed:F2}s mean={_rescueFrames/elapsed:F1}Hz " +
                $"pollAge={_sincePoll.ElapsedMilliseconds}ms");
    }

    // CompositionTarget.Rendering itself keeps WPF producing frames, even
    // with an unchanged visual tree. At rest only the slow tint wave and
    // Explorer stacking need a heartbeat. Shell hooks remain live.
    readonly DispatcherTimer _idleTick = new(DispatcherPriority.Render)
        { Interval = TimeSpan.FromMilliseconds(33) };
    long _motionUntil;

    internal void WakeForMotion()
    {
        _motionUntil = Environment.TickCount64 + 1500;
        if (!_idleTick.IsEnabled || _frameWatch == null || App.Exiting) return;
        _idleTick.Stop();
        _lastFrameStamp = 0;
        _frameWatch.Change(250, 16);
        CompositionTarget.Rendering += OnRender;
        InvalidateVisual();
    }

    void IdleFrame(object? sender, EventArgs e)
    {
        if (!_idleTick.IsEnabled) return;
        RenderWidget();
    }

    void OnRender(object? sender, EventArgs e)
    {
        if (!_watchPlaying && _frameWatch != null && Environment.TickCount64 >= _motionUntil &&
            !_ringPressed && !_dragging && !_strip.Active && !_startStrip.Active &&
            !LyricsFlyout.IsOpen && !MenuWindow.IsOpen && _tipWin?.IsShown != true)
        {
            EndWidgetRecovery();
            CompositionTarget.Rendering -= OnRender;
            _frameWatch.Change(Timeout.Infinite, Timeout.Infinite);
            _idleTick.Start();
            return;
        }
        long start = Stopwatch.GetTimestamp();
        long previous = _lastFrameStamp;
        Volatile.Write(ref _lastFrameStamp, start);
        if (_rescueClock?.IsActive == true) _rescueFrames++;
        if (!Diag.Enabled)
        {
            _lastGcPause = default;
            RenderWidget();
            return;
        }
        var pause = GC.GetTotalPauseDuration();
        if (previous != 0)
        {
            double gap = Stopwatch.GetElapsedTime(previous, start).TotalMilliseconds;
            if (gap >= 40)
                Diag.Write($"Widget gap={gap:F1}ms previousDraw={_lastWidgetMs:F1}ms gc={(pause - _lastGcPause).TotalMilliseconds:F1}ms " +
                    $"playing={_snap?.Playing} pollAge={_sincePoll.ElapsedMilliseconds}ms line={_shownIndex} " +
                    $"flyout={LyricsFlyout.IsOpen} menu={MenuWindow.IsOpen} hidden={_hiddenForFullscreen}");
        }
        _lastGcPause = pause;
        RenderWidget();
        _lastWidgetMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>Каждый кадр: смена строки + заливка пропетого.</summary>
    void RenderWidget()
    {
        AdvanceTaskList();
        if (_tipWin is { IsShown: true } nativeTip)
        {
            if (!IsMouseOver || LyricsFlyout.IsOpen || _dragging ||
                !Native.GetCursorPos(out var cursor) || !Native.GetWindowRect(_hwnd, out var r) ||
                cursor.X < r.Left || cursor.X >= r.Right || cursor.Y < r.Top || cursor.Y >= r.Bottom)
                HideTip();
            else nativeTip.Advance();
        }
        using (new Diag.Timing("ring and Start")) AnimateRing();
        UpdateHitZone();
        // Панель с текстом открыта — строка на панели задач плавно прячется (кольцо остаётся)
        double textTarget = LyricsFlyout.IsOpen ? 0 : 1;
        if (Math.Abs(TextArea.Opacity - textTarget) > 0.004) TextArea.Opacity += (textTarget - TextArea.Opacity) * 0.18;
        else if (TextArea.Opacity != textTarget) TextArea.Opacity = textTarget;
        // Каждый кадр: не оказались ли под панелью задач. Проверка стоит микросекунды, зато если Windows
        // опустила нас (сворачивание окон, Win+D, клик по трею), возвращаемся уже в следующем кадре
        EnsureOnTop();
        var fraction = RenderLyrics();
        UpdateGlow(fraction ?? (_titleGlow && _glowOn ? 1d : null));
    }

    double? RenderLyrics()
    {
        if (_lines == null || _snap == null || _track == null) return null;

        if (!_snap.HasTimeline)
        {
            if (_shownIndex != NoTimelineIndex)
            {
                _shownIndex = NoTimelineIndex;
                ShowTrackStatus(_track, SymNoTimeline, L.S("noTimeline"));
            }
            return null;
        }

        var pos = CurrentPosition();
        if (_dissolving && _shownIndex >= 0 && _shownIndex < _lines.Count && !IsBreak(_lines[_shownIndex].Text)
            && pos < LineEnd(_shownIndex) - TimeSpan.FromMilliseconds(500))
            _shownIndex = int.MinValue; // перемотали назад — показать строку снова
        // Следующая строка появляется чуть раньше своего времени — чтобы успеть её прочитать
        int i = LrcParser.IndexAt(_lines, pos + TimeSpan.FromMilliseconds(_settings.LineLeadMs));

        if (i != _shownIndex)
        {
            _shownIndex = i;
            _dissolving = false;
            var tip = $"{_track.DisplayName}\n{L.F("source", _source == LocalLyrics.SourceName ? L.S("localSource") : _source)}";
            if (i < 0)
            {
                // Вступление — визуализатор
                ShowVisualizer(tip);
            }
            else if (IsBreak(_lines[i].Text))
            {
                // Проигрыш (пустая строка или только ноты «♪»). Пропетая строка ещё на экране — она медленно
                // тает, как в долгой паузе, а не уходит за 0,3 с. Уже растаяла или тает — не трогаем
                if (_activeHidden) _singing = false;
                else if (!(_singing && DissolveNow(i, pos))) ShowVisualizer(tip);
            }
            else
            {
                _singing = true;
                Transition(_lines[i].Text, 0, tip);
            }
        }

        if (_singing && i >= 0)
        {
            var fraction = Fraction(i, pos);
            SetFill(_active, fraction);
            TryDissolve(i, pos);
            return fraction;
        }
        return null;
    }

    /// <summary>Строка-проигрыш: пустая или только из нот («♪», «♫»…).</summary>
    static bool IsBreak(string text) =>
        text.All(c => char.IsWhiteSpace(c) || c is '♪' or '♫' or '♬' or '♩' || char.IsSurrogate(c) /* эмодзи нот 🎵🎶 */);

    /// <summary>Время следующей строки со словами после строки i (проигрыши пропускаем).</summary>
    TimeSpan? NextSung(int i)
    {
        for (int k = i + 1; k < _lines!.Count; k++)
            if (!IsBreak(_lines[k].Text)) return _lines[k].Time;
        return null;
    }

    /// <summary>
    /// Начался проигрыш: пропетая строка медленно растворяется (чем длиннее проигрыш, тем медленнее,
    /// 0,8–4 с). false — проигрыш слишком короткий, пусть строка уйдёт обычным образом.
    /// </summary>
    bool DissolveNow(int i, TimeSpan pos)
    {
        var next = (NextSung(i) ?? pos + TimeSpan.FromSeconds(8)) - TimeSpan.FromMilliseconds(_settings.LineLeadMs);
        var remaining = next - pos;
        var dur = remaining * DissolveShare;
        if (dur < DissolveMin) dur = DissolveMin;
        if (dur > DissolveMax) dur = DissolveMax;
        if (dur > remaining * 0.9) dur = remaining * 0.9;
        if (dur <= TimeSpan.FromMilliseconds(300)) return false;

        _dissolving = true;
        _activeHidden = true;
        _singing = false;
        SetFill(_active, 1);
        HideGlow(dur * 0.7);
        Animate(_active, show: false, duration: dur, slow: true);
        return true;
    }

    /// <summary>Строка допета, а до следующей долго — плавно растворяем её, не дожидаясь смены.</summary>
    void TryDissolve(int i, TimeSpan pos)
    {
        if (_dissolving) return;
        var end = LineEnd(i);
        // Проигрыши («♪», пустые строки) не считаем следующей строкой — пауза длится до следующих слов
        var next = NextSung(i) ?? end + TimeSpan.FromSeconds(6);
        next -= TimeSpan.FromMilliseconds(_settings.LineLeadMs); // следующая строка появится чуть раньше
        var pause = next - end;
        if (pause < MinPause || pos < end + DissolveDelay) return;

        var remaining = next - pos;
        var dur = pause * DissolveShare;
        if (dur < DissolveMin) dur = DissolveMin;
        if (dur > DissolveMax) dur = DissolveMax;
        if (dur > remaining * 0.9) dur = remaining * 0.9; // закончить до появления следующей строки
        if (dur <= TimeSpan.FromMilliseconds(100)) return;

        _dissolving = true;
        _activeHidden = true;
        _singing = false;
        SetFill(_active, 1);
        HideGlow(dur * 0.7);
        Animate(_active, show: false, duration: dur, slow: true);
    }

    /// <summary>Когда заливка строки доходит до конца.</summary>
    TimeSpan LineEnd(int i)
    {
        var line = _lines![i];
        var gap = i + 1 < _lines.Count ? _lines[i + 1].Time - line.Time : TimeSpan.FromSeconds(5);
        var dur = TimeSpan.FromSeconds(Math.Max(1.0, line.Text.Length * 0.11));
        if (dur > gap * 0.92) dur = gap * 0.92;
        return line.Time + dur;
    }

    /// <summary>
    /// Доля «пропетой» строки. В LRCLIB обычно только построчные метки,
    /// поэтому заливка идёт равномерно: примерно по темпу пения, но не дольше промежутка до следующей строки.
    /// </summary>
    double Fraction(int i, TimeSpan pos)
    {
        var start = _lines![i].Time;
        var dur = LineEnd(i) - start;
        if (dur <= TimeSpan.Zero) return 1;
        return Math.Clamp((pos - start) / dur, 0, 1);
    }

    /// <summary>
    /// Кольцо-визуализатор видно всегда. Строка текста появляется слева от него, когда поётся строка;
    /// всё остальное — простой, поиск, «текст не найден», нет интернета, вступление, проигрыш — это просто
    /// пустая строка рядом с кольцом, а пояснение остаётся во всплывающей подсказке.
    /// </summary>
    void ShowStatus(string text, string? tooltip) => ShowVisualizer(tooltip);

    void ShowVisualizer(string? tooltip)
    {
        _titleGlow = false;
        _singing = false;
        Transition("", 0, tooltip);
    }

    void ShowTrackStatus(TrackInfo t, string symbol, string meaning) =>
        ShowStatus($"{t.DisplayName}  {symbol}", $"{t.DisplayName}\n{symbol}  {meaning}");

    // ---------------- Анимация ----------------

    void PrepareLine(TextBlock tb)
    {
        tb.SizeChanged += SyncGradientWidth;
        tb.Opacity = 0;
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(1, 1));
        tg.Children.Add(new TranslateTransform(0, 0));
        tb.RenderTransform = tg;

        // Заливка пропетого: [пропето][мягкий край][ещё не пропето]
        tb.Foreground = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(_sung, 0),
                new GradientStop(_sung, 0),
                new GradientStop(_dim, 0),
                new GradientStop(_dim, 1),
            }
        };
    }

    static void SyncGradientWidth(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is TextBlock { Foreground: LinearGradientBrush brush })
            LyricGradient.SetSpan(brush, e.NewSize.Width);
    }

    static void SetFill(TextBlock tb, double p)
    {
        if (tb.Foreground is not LinearGradientBrush b) return;
        const double edge = 0.06;
        // Растягиваем диапазон, чтобы мягкий край полностью выходил за границы на 0 и 1
        double x = -edge + p * (1 + edge);
        var stops = b.GradientStops;
        double lo = Math.Clamp(x, 0, 1), hi = Math.Clamp(x + edge, 0, 1);
        if (stops[1].Offset != lo) stops[1].Offset = lo;
        if (stops[2].Offset != hi) stops[2].Offset = hi;
    }

    // ---------------- Всплывающая подсказка ----------------

    // Стандартная системная подсказка Windows (NativeTip): одна строка «Исполнитель - Название»,
    // по центру над курсором, над панелью задач. Нет трека — нет подсказки
    NativeTip? _tipWin;
    string? _tipText;
    DispatcherTimer? _tipTimer;
    const double TipGap = 13;   // DIP между подсказкой и верхним краем панели задач (как у системных)
    const int TipDelayMs = 600;

    void SetTrackTip()
    {
        _tipText = _track?.DisplayName;
        if (string.IsNullOrWhiteSpace(_tipText)) HideTip();
        else if (_tipWin is { IsShown: true }) ShowTip(); // трек сменился, пока подсказка видна
    }

    void StartTipTimer()
    {
        if (_tipTimer == null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TipDelayMs) };
            timer.Tick += (_, _) => { timer.Stop(); ShowTip(); };
            _tipTimer = timer;
        }
        _tipTimer.Stop();
        _tipTimer.Start();
    }

    void ShowTip()
    {
        if (string.IsNullOrWhiteSpace(_tipText) || LyricsFlyout.IsOpen || _dragging || !IsMouseOver) { HideTip(); return; }
        if (!Native.GetCursorPos(out var c) || Native.GetTaskbarRect() is not { } bar) { HideTip(); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        int bottom = bar.Top - (int)Math.Round(TipGap * dpi.DpiScaleY);
        // По центру над курсором (по горизонтали), по вертикали — всегда на одной высоте над панелью задач
        _tipWin ??= new NativeTip(_hwnd);
        _tipWin.Show(_tipText, c.X, bottom, bar.Left, bar.Right);
    }

    void HideTip()
    {
        _tipTimer?.Stop();
        _tipWin?.Hide();
    }

    void Transition(string text, double fill, string? tooltip)
    {
        SetTrackTip();
        if (_active.Text != text || _activeHidden) HideGlow(TimeSpan.FromMilliseconds(150));

        if (_active.Text == text && !_activeHidden)
        {
            SetFill(_active, fill);
            return;
        }

        var outgoing = _active;
        var incoming = _idle;
        _active = incoming;
        _idle = outgoing;

        _activeHidden = false;
        incoming.Text = text;
        FitText(incoming);
        ResetLineColors(incoming);
        SetFill(incoming, fill);
        bool letters = _singing && fill == 0 && _settings.LetterFx;
        if (letters)
        {
            try { AnimateLetters(incoming); }
            catch (Exception ex) { App.Log("Letters: " + ex.Message); incoming.TextEffects = null; }
        }
        else incoming.TextEffects = null;

        Animate(outgoing, show: false);
        if (!string.IsNullOrEmpty(text)) Animate(incoming, show: true, letters: letters);
    }

    void Animate(TextBlock tb, bool show, TimeSpan? duration = null, bool slow = false, bool letters = false)
    {
        var tg = (TransformGroup)tb.RenderTransform;
        var scale = (ScaleTransform)tg.Children[0];
        var move = (TranslateTransform)tg.Children[1];

        // Входящая строка — всегда с нуля; уходящая — от текущего состояния (переход можно прервать)
        var blur = show || tb.Effect is not BlurEffect current
            ? new BlurEffect { Radius = show ? BlurMax : 0, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
            : current;
        tb.Effect = blur;

        var dur = duration ?? (show ? InDuration : OutDuration);
        // Медленное растворение — мягкая кривая и почти без движения, строка словно тает на месте
        IEasingFunction ease = slow
            ? new SineEase { EasingMode = EasingMode.EaseInOut }
            : show
                ? new CubicEase { EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseIn };
        double blurTo = slow ? DissolveBlur : BlurMax;
        double travel = slow ? Travel * 0.4 : Travel;
        double scaleTo = slow ? 0.97 : ScaleFrom;
        double blurIn = letters ? LetterBlurNow : BlurMax, travelIn = letters ? 0 : Travel, scaleIn = letters ? 1 : ScaleFrom;

        DoubleAnimation A(double? from, double to) => new(to, dur) { From = from, EasingFunction = ease };

        var opacity = show ? A(0, 1) : A(null, 0);
        opacity.Completed += (_, _) =>
        {
            if (tb.Effect != blur) return; // уже идёт другой переход
            tb.Effect = show && _active == tb ? Glow() : null; // после появления — лёгкое свечение для читаемости
            if (show && _active == tb && (_singing || _titleGlow)) ShowGlow(tb);
        };

        tb.BeginAnimation(OpacityProperty, opacity);
        // Со всплывающими буквами размытие сильнее и тает дольше — пока буквы встают на место
        var blurShow = letters
            ? new DoubleAnimation(blurIn, 0, LetterBlurDuration) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } }
            : A(blurIn, 0);
        blur.BeginAnimation(BlurEffect.RadiusProperty, show ? blurShow : A(null, blurTo));
        move.BeginAnimation(TranslateTransform.YProperty, show ? A(travelIn, 0) : A(null, -travel));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, show ? A(scaleIn, 1) : A(null, scaleTo));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, show ? A(scaleIn, 1) : A(null, scaleTo));
    }

    // ---------------- Свечение пропетого текста ----------------

    void PrepareGlow()
    {
        GlowLine.Foreground = GlowFar.Foreground = _sungGlow.Text;
        GlowLine.SizeChanged += SyncGradientWidth;
        GlowLine.Effect = RingWashNear.Effect = _sungGlow.Near;
        GlowFar.Effect = RingWashFar.Effect = _sungGlow.Far;
        RingWashNear.Stroke = RingWashFar.Stroke = _sungGlow.Ring;
        RingOutline.StrokeThickness = RingGlow.StrokeThickness = GlyphGlow.Stroke;
    }

    /// <summary>
    /// Каждый кадр: свечение повторяет заливку, а по нему медленно плывут переливы двух оттенков.
    /// </summary>
    void UpdateGlow(double? p)
    {
        double opacity = _settings.Glow ? SungGlow.RingOpacity * GlyphGlow.HaloOpacity(_noteLevel, .45, _ringPress) : 0;
        if (RingWashNear.Opacity != opacity) RingWashNear.Opacity = RingWashFar.Opacity = opacity;
        if (!_settings.Glow) return;
        // Only the slow hue drift remains when the player is paused.
        // Never throttle lyric fill, pointer feedback or taskbar tracking.
        double time = _clock.Elapsed.TotalSeconds;
        if (_snap?.Playing != true) time = Math.Floor(time * 30) / 30;
        _sungGlow.Update(TextArea.Opacity > 0 ? p : null, time, GlowLevel);
    }

    /// <summary>Кисть для свечения (её раскрашивает PaintGlow). Нужна и строке на панели, и панели с текстом.</summary>
    internal static LinearGradientBrush NewGlowBrush() => SungGlow.NewBrush();

    /// <summary>Уровень музыки для свечения 0…1: быстрая часть даёт вспышки на ударах, медленная — общий уровень.</summary>
    internal double GlowAttack => Math.Clamp((_glowFast - _glowSlow) * 2.5, 0, 1);
    internal double GlowTime => _clock.Elapsed.TotalSeconds;
    internal double GlowLevel => _settings.Visualizer
        ? Math.Clamp(0.15 + 0.55 * _glowFast + 0.6 * GlowAttack, 0, 1) : 0.6;

    /// <summary>Сглаженный уровень музыки 0…1 — им «дышит» кольцо.</summary>
    internal double MusicLevel => _noteLevel;

    /// <summary>Свечение повторяет заливку (доля p), по нему плывут переливы двух оттенков, яркость дышит от музыки.</summary>
    internal void PaintGlow(LinearGradientBrush brush, double p, double lvl) =>
        _sungGlow.Paint(brush, p, _clock.Elapsed.TotalSeconds, lvl);

    void SyncGlowFont(TextBlock tb)
    {
        foreach (var g in new[] { GlowLine, GlowFar })
        {
            g.Text = tb.Text;
            g.FontFamily = tb.FontFamily;
            g.FontSize = tb.FontSize;
            g.FontWeight = tb.FontWeight;
            g.Margin = tb.Margin;
        }
    }

    void ShowGlow(TextBlock tb)
    {
        if (!_settings.Glow) return;
        SyncGlowFont(tb);
        _glowOn = true;
        tb.Effect = null; // тёмная тень лежала бы поверх свечения и гасила его
        foreach (var g in new[] { GlowLine, GlowFar })
            g.BeginAnimation(OpacityProperty, new DoubleAnimation(GlowOpacity, TimeSpan.FromMilliseconds(500))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
            });
    }

    /// <summary>Текста нет — переливающееся дышащее свечение на весь заголовок.</summary>
    void EnableTitleGlow()
    {
        _titleGlow = true;
        // Если заголовок сейчас проявляется, свечение включится по окончании анимации;
        // если он уже на экране (текст не менялся) — включаем сразу
        if (_active.Effect is not BlurEffect) ShowGlow(_active);
    }

    void HideGlow(TimeSpan duration)
    {
        _glowOn = false;
        foreach (var g in new[] { GlowLine, GlowFar })
            g.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
    }

    void ToggleGlow()
    {
        _settings.Glow = !_settings.Glow;
        _settings.Save();
        if (_settings.Glow && _singing) ShowGlow(_active);
        else
        {
            HideGlow(TimeSpan.FromMilliseconds(200));
            if (_active.Effect == null && _active.Opacity > 0) _active.Effect = Glow();
        }
    }

    /// <summary>Сдвиг оттенка по цветовому кругу, градусы.</summary>
    internal static Color ShiftHue(Color c, double degrees)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0, l = (max + min) / 2, s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
        if (d != 0)
            h = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        h = ((h + degrees) % 360 + 360) % 360;

        double cc = (1 - Math.Abs(2 * l - 1)) * s, xx = cc * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - cc / 2;
        (double r1, double g1, double b1) = h switch
        {
            < 60 => (cc, xx, 0.0), < 120 => (xx, cc, 0.0), < 180 => (0.0, cc, xx),
            < 240 => (0.0, xx, cc), < 300 => (xx, 0.0, cc), _ => (cc, 0.0, xx),
        };
        return Color.FromRgb((byte)Math.Round((r1 + m) * 255), (byte)Math.Round((g1 + m) * 255), (byte)Math.Round((b1 + m) * 255));
    }

    // ---------------- Кольцо-визуализатор ----------------

    /// <summary>
    /// Каждый кадр: кольцо чуть светлеет и едва заметно «дышит» от громкости баса.
    /// Звук захватывается, только пока плеер играет и включено «дыхание под музыку».
    /// </summary>
    void AnimateRing()
    {
        bool wantAudio = _settings.Visualizer && _snap?.Playing == true;
        if (wantAudio && !_audio.IsRunning && DateTime.Now >= _audioRetry)
        {
            _audioRetry = DateTime.Now.AddSeconds(3); // если устройство занято — пробуем не чаще раза в 3 с
            Task.Run(_audio.Start);
        }
        else if (!wantAudio && _audio.IsRunning) Task.Run(_audio.Stop);

        // Общий сглаженный уровень музыки: им дышат и кольцо, и свечение текста
        var level = wantAudio ? _audio.Level : 0;
        _noteLevel += (level - _noteLevel) * 0.12;
        _glowFast += (level - _glowFast) * (level > _glowFast ? 0.5 : 0.1);
        _glowSlow += (level - _glowSlow) * 0.03;
        _ringFade += (1 - _ringFade) * 0.06;
        // Stop sub-pixel tails from invalidating the entire WPF layer at idle.
        if (_ringFade > .9999) _ringFade = 1;
        if (level == 0 && _noteLevel < .0001 && _glowFast < .0001)
            _noteLevel = _glowFast = 0;

        double s = _noteLevel;
        // Нажали на кольцо — оно быстро сжимается в залитую «жирную» точку, отпустили — пружинит обратно
        // Пока открыта панель с текстом, кольцо так и остаётся точкой
        bool dot = _ringPressed || LyricsFlyout.IsOpen;
        _ringPress += ((dot ? 1 : 0) - _ringPress) * (dot ? 0.35 : 0.2);
        if (_ringPress < 0.002) _ringPress = 0;
        if (_ringPress > .9999) _ringPress = 1;
        double pr = _ringPress;
        if (Ring.Opacity != _ringFade) Ring.Opacity = _ringFade;
        double ink = GlyphGlow.TaskbarInk(s, _lightBar);
        if (RingOutline.Opacity != ink) RingOutline.Opacity = ink;
        double scale = (1 + 0.12 * s) * (1 - 0.55 * pr);
        if (RingScale.ScaleX != scale) RingScale.ScaleX = RingScale.ScaleY = scale;
        var glow = GlyphGlow.At(s, _settings.Glow, GlowAttack);
        double opacity = glow.Opacity * GlyphGlow.HaloOpacity(s, .45, pr);
        if (RingGlow.Opacity != opacity) RingGlow.Opacity = opacity;
        if (RingBlur.Radius != glow.Radius) RingBlur.Radius = glow.Radius;
        if (Math.Abs(_ringFill.Opacity - pr) > 0.002) _ringFill.Opacity = pr;
        // Keep press feedback and backdrop tracking active even with a static glyph.
        AnimateStart();
    }

    void AnimateStart()
    {
        bool reactive = _settings.StartButtonReactsToSound && _settings.Visualizer;
        _start?.Animate(reactive ? _noteLevel : 0, _settings.Glow, reactive ? GlowAttack : 0,
            reactive ? GlowLevel : .15, reactive && _snap?.Playing == true ? GlowTime : 0);
    }

    void UpdateStartButton()
    {
        bool want = _settings.StartButton && _embedded && !App.Exiting;
        if (want && _start == null)
        {
            _start = new StartButton(Native.GetParent(_hwnd), _sungGlow, WakeForMotion);
            _start.ApplyTheme(_sung, _lightBar);
            RequestLayout();
        }
        else if (!want && _start != null)
        {
            _start.Dispose();
            _start = null;
        }
    }

    void ToggleStartButton()
    {
        _settings.StartButton = !_settings.StartButton;
        _settings.Save();
        UpdateStartButton();
    }

    void ToggleStartButtonSound()
    {
        _settings.StartButtonReactsToSound = !_settings.StartButtonReactsToSound;
        _settings.Save();
        AnimateStart();
    }

    /// <summary>
    /// Меню и перетаскивание работают не по всей ширине: есть строка — в правой половине (ближе к кольцу),
    /// нет строки — только на самом кольце. В остальном месте клики проходят на панель задач.
    /// </summary>
    void UpdateHitZone()
    {
        bool hasText = !_activeHidden && !string.IsNullOrEmpty(_active.Text) && !LyricsFlyout.IsOpen;
        double ringWidth = _settings.DockToLeft ? LeadingColumn.ActualWidth : RingColumn.ActualWidth;
        double w = Math.Max(hasText ? Stage.ActualWidth / 2 : 0, ringWidth);
        if (w > 0 && Math.Abs(HitZone.Width - w) > 0.5) HitZone.Width = w;
    }

    void ResetLineColors(TextBlock tb)
    {
        if (tb.Foreground is not LinearGradientBrush b) return;
        var sung = _singing ? _sung : _hi; // статусы и заголовок — обычным цветом
        b.GradientStops[0].Color = sung;
        b.GradientStops[1].Color = sung;
        b.GradientStops[2].Color = _dim;
        b.GradientStops[3].Color = _dim;
    }

    void SetAlign(string align)
    {
        _settings.Align = align;
        _settings.Save();
        ApplyAlignment();
    }

    /// <summary>Строка и свечение прижимаются к выбранному краю (кольцо всегда справа).</summary>
    void ApplyAlignment()
    {
        var (ha, ta, ox) = _settings.Align switch
        {
            "left" => (HorizontalAlignment.Left, TextAlignment.Left, 0.0),
            "right" => (HorizontalAlignment.Right, TextAlignment.Right, 1.0),
            _ => (HorizontalAlignment.Center, TextAlignment.Center, 0.5),
        };
        foreach (var tb in new[] { LineA, LineB, GlowLine, GlowFar })
        {
            tb.HorizontalAlignment = ha;
            tb.TextAlignment = ta;
            tb.RenderTransformOrigin = new Point(ox, 0.5); // масштаб при появлении — от своего края
        }
    }

    void ToggleVisualizer()
    {
        _settings.Visualizer = !_settings.Visualizer; // звук включит/выключит AnimateRing
        _settings.Save();
    }

    // ---------------- Буквы всплывают ----------------

    void SetLetters(bool on, string? style)
    {
        _settings.LetterFx = on;
        if (style != null) _settings.LetterStyle = style;
        _settings.Save();
    }

    /// <summary>Начальное размытие строки для обоих стилей появления букв.</summary>
    internal double LetterBlurNow => LetterBlur;

    // Параметры: откуда буква выплывает и как быстро идёт волна
    internal const double LetterBlur = 12;        // размытие строки, пока буквы всплывают
    internal static readonly TimeSpan LetterBlurDuration = TimeSpan.FromMilliseconds(560); // и на панели задач, и в панели с текстом
    const double LetterDx = -3, LetterDy = 8;
    static readonly TimeSpan LetterDuration = TimeSpan.FromMilliseconds(460);
    static readonly TimeSpan LetterFade = TimeSpan.FromMilliseconds(280);

    // «Поднимаются волной»: без наклона, прямо снизу вверх, буквы летят внахлёст, с лёгкой пружинкой
    const double RiseDy = 0.6;           // откуда поднимается буква — доля размера шрифта
    const double RiseStep = 0.045;       // пауза между соседними буквами, с
    const double RiseWave = 0.7;         // вся волна — не дольше, с
    static readonly TimeSpan RiseDuration = TimeSpan.FromMilliseconds(420);
    static readonly TimeSpan RiseFade = TimeSpan.FromMilliseconds(220);

    /// <summary>
    /// Буквы выплывают снизу с лёгкой «пружинкой», сохраняя вертикальное положение.
    /// Пока буква летит, у неё свой цвет; когда встала — эффект снимается и работает обычная заливка пропетого.
    /// </summary>
    internal void AnimateLetters(TextBlock tb, Color? letterColor = null, double initialOpacity = 0)
    {
        var text = tb.Text;
        var effects = new TextEffectCollection();
        tb.TextEffects = effects;
        if (string.IsNullOrEmpty(text)) return;
        var color = letterColor ?? _dim;
        var initial = Color.FromArgb((byte)Math.Round(color.A * initialOpacity), color.R, color.G, color.B);
        if (_settings.LetterStyle == "rise") { RiseLetters(tb, text, effects, color, initial); return; }

        int visible = text.Count(c => !char.IsWhiteSpace(c) && !char.IsLowSurrogate(c));
        double step = Math.Min(0.035, 0.5 / Math.Max(1, visible)); // вся волна — не дольше ~0,5 с
        int order = 0;

        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]) || char.IsLowSurrogate(text[i])) continue;
            int count = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var move = new TranslateTransform(LetterDx, LetterDy);
            var brush = new SolidColorBrush(initial);

            var fx = new TextEffect { PositionStart = i, PositionCount = count, Transform = move, Foreground = brush };
            effects.Add(fx);

            var begin = TimeSpan.FromSeconds(0.06 + order++ * step);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.15 };
            DoubleAnimation To0() => new(0, LetterDuration) { BeginTime = begin, EasingFunction = ease };

            var last = To0();
            last.Completed += (_, _) => effects.Remove(fx); // буква на месте — дальше обычная заливка
            move.BeginAnimation(TranslateTransform.XProperty, To0());
            move.BeginAnimation(TranslateTransform.YProperty, last);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, LetterFade) { BeginTime = begin });
        }
    }

    /// <summary>
    /// Буквы строки поднимаются снизу волной, слева направо: каждая проявляется и встаёт на место с лёгкой пружинкой.
    /// Положение букв не нужно — сдвиг одинаковый для всех, поэтому перенос строк тут ни на что не влияет.
    /// </summary>
    void RiseLetters(TextBlock tb, string text, TextEffectCollection effects, Color color, Color initial)
    {
        int visible = text.Count(c => !char.IsWhiteSpace(c) && !char.IsLowSurrogate(c));
        double step = Math.Min(RiseStep, RiseWave / Math.Max(1, visible));
        double dy = Math.Max(6, tb.FontSize * RiseDy);
        int order = 0;

        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]) || char.IsLowSurrogate(text[i])) continue;
            int count = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;

            var move = new TranslateTransform(0, dy);
            var brush = new SolidColorBrush(initial);
            var fx = new TextEffect { PositionStart = i, PositionCount = count, Transform = move, Foreground = brush };
            effects.Add(fx);

            var begin = TimeSpan.FromSeconds(0.04 + order++ * step);
            var up = new DoubleAnimation(0, RiseDuration)
            {
                BeginTime = begin,
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
            };
            up.Completed += (_, _) => effects.Remove(fx); // буква на месте — дальше обычная заливка
            move.BeginAnimation(TranslateTransform.YProperty, up);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, RiseFade) { BeginTime = begin });
        }
    }

    DropShadowEffect Glow() =>
        new() { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.55, Color = _glow, RenderingBias = RenderingBias.Performance };

    // ---------------- Тема и шрифт ----------------

    void ApplyTheme()
    {
        Theme.Apply(_settings.Theme); // меню и окна

        // Цвет строки подбираем под панель задач
        bool light = Theme.TaskbarIsLight(_settings.Theme);
        _hi = light ? Color.FromRgb(0x33, 0x33, 0x33) : Color.FromRgb(0xDC, 0xDC, 0xDC);
        _dim = Color.FromArgb(0x58, _hi.R, _hi.G, _hi.B);
        _glow = light ? Colors.White : Colors.Black;
        // Два соседних оттенка акцентного цвета — между ними и переливается свечение
        var baseGlow = light ? Theme.Accent : SungGlow.Mix(Theme.Accent, Colors.White, 0.45);
        _sung = _settings.AccentSung ? baseGlow : _hi; // тот же цвет, что у свечения и визуализатора
        _sungGlow.Accent = baseGlow;
        _sungGlow.Secondary = ShiftHue(baseGlow, 45);
        RingOutline.Stroke = new SolidColorBrush(_sung);
        RingGlow.Stroke = new SolidColorBrush(_sung);
        _lightBar = light;
        _start?.ApplyTheme(_sung, light);
        _ringFill.Color = _sung;
        RingOutline.Fill = _ringFill;

        foreach (var tb in new[] { LineA, LineB })
        {
            if (tb.Foreground is LinearGradientBrush b)
            {
                var sung = _singing && tb == _active ? _sung : _hi;
                b.GradientStops[0].Color = sung;
                b.GradientStops[1].Color = sung;
                b.GradientStops[2].Color = _dim;
                b.GradientStops[3].Color = _dim;
            }
            if (tb.Effect is DropShadowEffect d) d.Color = _glow;
        }
    }

    /// <summary>
    /// A line that doesn't fit gets a slightly smaller font (down to 65%) instead of "…".
    /// The real font size is used, not scaling, so the text stays crisp.
    /// </summary>
    void FitText(TextBlock tb)
    {
        double max = _settings.FontSize;
        double avail = TextArea.ActualWidth - 2;
        if (avail <= 0 || string.IsNullOrEmpty(tb.Text)) { tb.FontSize = max; CenterText(tb); return; }

        var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double min = Math.Max(9, max * 0.65);
        double size = max;
        while (size > min)
        {
            var ft = new FormattedText(tb.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, size, Brushes.White, null, TextFormattingMode.Ideal, ppd);
            if (ft.WidthIncludingTrailingWhitespace <= avail) break;
            size -= 0.5;
        }
        tb.FontSize = size;
        CenterText(tb);
    }

    /// <summary>
    /// Где у строки «визуальный центр»: 0 — середина строчных букв (высота «x»),
    /// 1 — середина заглавных (высота «H»). 0,5 — ровно между ними.
    /// </summary>
    const double CapWeight = 0.5;

    /// <summary>
    /// Ставим строку по центру панели по самим буквам, а не по «коробке» шрифта. У каждого шрифта
    /// свой невидимый запас сверху и снизу строки (под ударения, хвосты, межстрочный интервал) —
    /// из-за него одни шрифты сидели выше, другие ниже. Теперь меряем настоящие буквы «x» и «H»
    /// выбранного шрифта и по центру панели ставим точку между серединой строчных и заглавных.
    /// TextBlock стоит по центру, поэтому отступ сверху (или снизу) вдвое больше нужного сдвига.
    /// </summary>
    void CenterText(TextBlock tb)
    {
        var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Measure(string ch) => new(ch, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, tb.FontSize, Brushes.White, null, TextFormattingMode.Ideal, ppd);

        var fx = Measure("x");
        var fh = Measure("H");
        double baseline = fx.Baseline;
        var bx = fx.BuildGeometry(new Point(0, 0)).Bounds;
        var bh = fh.BuildGeometry(new Point(0, 0)).Bounds;
        double xHeight = bx.IsEmpty ? baseline * 0.5 : baseline - bx.Top;
        double capHeight = bh.IsEmpty ? baseline * 0.7 : baseline - bh.Top;

        // Визуальный центр от верха строки
        double center = baseline - (xHeight / 2 * (1 - CapWeight) + capHeight / 2 * CapWeight);
        double dy = fx.Height / 2 - center;
        tb.Margin = dy >= 0 ? new Thickness(0, 2 * dy, 0, 0) : new Thickness(0, 0, 0, -2 * dy);
    }

    void ApplyFont(string? fontKey)
    {
        var family = FontManager.Resolve(fontKey);
        var weight = FontManager.BestWeight(family, _settings.Bold);
        foreach (var tb in new[] { LineA, LineB })
        {
            tb.FontFamily = family;
            tb.FontSize = _settings.FontSize;
            tb.FontWeight = weight;
        }
        FitText(_active);
        SyncGlowFont(_active);
    }

    void PickFont()
    {
        var w = new FontPickerWindow(_settings.FontFamily, _settings.Bold, ApplyFont);
        if (w.ShowDialog() == true)
        {
            _settings.FontFamily = string.IsNullOrEmpty(w.SelectedKey) ? null : w.SelectedKey;
            _settings.Save();
        }
        ApplyFont(_settings.FontFamily);
    }

    // ---------------- Окно на панели задач ----------------

    /// <summary>Ставит окно на панель задач. Возвращает фактический X (в физических пикселях).</summary>
    int? PlaceWindow(int? desiredX = null)
    {
        using var timing = new Diag.Timing("place widget");
        if (_hwnd == IntPtr.Zero) return null;
        if (Native.GetTaskbarRect() is not { } tb) return null;

        double scale = (_bar?.Dpi ?? HaloBattery.Host.Surfaces.NativeSurfaceInterop.DpiAt(tb.Left, tb.Top)) / 96d;
        bool horizontal = tb.Width >= tb.Height;

        int w, h, x, y;
        if (horizontal)
        {
            h = tb.Height;
            var anchor = _settings.DockToFirstIcon ? _firstRect : _startRect;
            int? edge = _settings.DockToTray ? _trayLeft : IconsDock ? anchor?.Left : null;
            int slot = _settings.DockToTray ? _trayButton : anchor?.Width ?? 0;
            int? occupied = _settings.DockToTray ? _lastRight :
                _settings.DockToFirstIcon ? _startRect?.Right : null;
            if (_settings.OffsetXDip == null && _settings.X is int legacy)
                _settings.OffsetXDip = (legacy - tb.Left) / scale;
            int? manual = _settings.OffsetXDip is double dip ? tb.Left + (int)Math.Round(dip * scale) : null;
            var layout = _settings.DockToLeft
                ? TaskbarLayout.MeasureLeft(tb.Left, _trayLeft is int tray && tray > tb.Left ? Math.Min(tray, tb.Right) : tb.Right,
                    scale, _settings.Width, LayoutStart is { } start ? new(start.Left, start.Right) : null, _leftSlots)
                : TaskbarLayout.Measure(tb.Left, tb.Right, scale, _settings.Width, edge, occupied, slot, manual, desiredX);
            w = layout.Width;
            x = layout.X;
            if (_settings.DockToLeft) slot = Math.Min(w, TaskbarLayout.LeftSlot(scale));
            ApplyDockPadding(layout.Docked, scale, slot);
            y = tb.Top;
        }
        else
        {
            // Вертикальная панель: просто низ панели, без перетаскивания
            w = tb.Width;
            h = (int)(48 * scale);
            x = tb.Left;
            y = tb.Bottom - h;
        }

        // The one-second health check must not ask Explorer to reposition
        // the embedded HWND when its physical bounds are already correct.
        if (_embedded && Native.GetWindowRect(_hwnd, out var currentBounds) &&
            currentBounds.Left == x && currentBounds.Top == y && currentBounds.Width == w && currentBounds.Height == h)
            return x;
        if (_embedded && Native.GetParent(_hwnd) is var parent && parent != IntPtr.Zero)
        {
            // Внутри панели задач координаты считаются от её левого верхнего угла;
            // IntPtr.Zero (HWND_TOP) — поверх собственного содержимого панели
            var (cx, cy) = Native.ToClient(parent, x, y);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, cx, cy, w, h, Native.SWP_NOACTIVATE);
        }
        else
        {
            // Отдельное окно: порядок окон не трогаем, иначе виджет вылезал поверх своего меню
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }
        if (Diag.Enabled && (x != _dbgX || tb.Left != _dbgTb.Left || tb.Right != _dbgTb.Right || tb.Top != _dbgTb.Top))
        {
            Diag.Write($"Place x={x} w={w} (was {_dbgX}), taskbar {tb.Left},{tb.Top}-{tb.Right},{tb.Bottom}, trayLeft {_trayLeft}, desired {desiredX}, embedded {_embedded}, fg {Native.ForegroundInfo()}");
            _dbgX = x; _dbgTb = tb;
        }
        return x;
    }

    // ---- Журнал диагностики (Diag): запоминаем прошлые значения, чтобы писать только изменения ----
    int _dbgX = int.MinValue;
    Native.RECT _dbgTb;

    /// <summary>Сводка состояния в журнал диагностики: экран, панель, трей, встраивание, настройки.</summary>
    void DiagState(string what)
    {
        if (!Diag.Enabled) return;
        var tb = Native.GetTaskbarRect();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Diag.Write($"{what}: DPI scale {scale:0.##}, taskbar {(tb is { } r ? $"{r.Left},{r.Top}-{r.Right},{r.Bottom}" : "not found")}, " +
                   $"tray {_trayLeft} (button {_trayButton}), embedded {_embedded}, embedOff {_embedOff}, " +
                   $"dock {_settings.DockToTray}, locked {_settings.Locked}, align {_settings.Align}, width {_settings.Width}, " +
                   $"font \"{_settings.FontFamily}\" {_settings.FontSize}{(_settings.Bold ? " bold" : "")}, offsetY {_settings.OffsetY}, " +
                   $"theme {_settings.Theme}, taskbar light {Theme.TaskbarIsLight(_settings.Theme)}, visualizer {_settings.Visualizer}");
    }

    void ToggleDiagnostics()
    {
        _settings.Diagnostics = !_settings.Diagnostics;
        _settings.Save();
        Diag.SetEnabled(_settings.Diagnostics);
        if (_settings.Diagnostics)
        {
            _dbgX = int.MinValue; // записать текущее положение заново
            DiagState("State");
            if (_track is { } t) Diag.Write($"Track: \"{t.Artist}\" — \"{t.Title}\", album \"{t.Album}\", {t.Duration:m\\:ss}, player {t.Source}, lyrics source {(_source == "" ? "none" : _source)}");
        }
    }

    /// <summary>Открывает папку с журналом и выделяет файл, чтобы его было легко прикрепить к сообщению.</summary>
    static void ShowDiagnosticsFile()
    {
        try
        {
            Directory.CreateDirectory(Settings.AppDir);
            var args = File.Exists(Diag.FilePath) ? $"/select,\"{Diag.FilePath}\"" : $"\"{Settings.AppDir}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log(ex.ToString()); }
    }

    void KeepOnTaskbar()
    {
        if (_hwnd == IntPtr.Zero || _dragging) return;

        // Проводник перезапустился: панель задач создана заново, а виджет остался внутри старой, уже
        // несуществующей, — его не видно, и встроиться в новую панель «на ходу» не получается (Embed failed).
        // Как только новая панель появилась — перезапускаем программу целиком
        if (_embedded && Native.TaskbarHandle() is var newTaskbar && newTaskbar != IntPtr.Zero && Native.GetParent(_hwnd) != newTaskbar)
        {
            Diag.Write("Taskbar was recreated (Explorer restarted)");
            App.Restart();
            return;
        }

        // Встроенный виджет прячется вместе с панелью задач сам. Отдельное окно прячется, когда поверх
        // панели полноэкранная игра/видео — только если это держится 2 проверки подряд: иначе короткие
        // всплывающие окна (трей, меню «Пуск», уведомления) заставляли кольцо мигать
        _fullscreenHits = !_embedded && Native.IsForegroundFullscreen(_hwnd) ? _fullscreenHits + 1 : 0;
        bool fs = _fullscreenHits >= 2;
        if (fs != _hiddenForFullscreen)
        {
            _hiddenForFullscreen = fs;
            Diag.Write(fs ? $"Hidden: fullscreen window {Native.ForegroundInfo()}" : "Shown again after fullscreen");
            Native.ShowWindow(_hwnd, fs ? Native.SW_HIDE : Native.SW_SHOWNOACTIVATE);
        }

        // Смена DPI/разрешения, новая панель задач — встаём на место
        if (!fs) { Attach(); PlaceWindow(); }
    }

    /// <summary>
    /// Windows сама опускает нас вниз, когда на миг снимает «поверх всех» с панели задач (Win+D, сворачивание окон),
    /// и виджет моргал. Такие команды перехватываем ещё до выполнения: вместо «вниз» остаёмся наверху.
    /// </summary>
    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is 0x02E0 or 0x02E3 or 0x007E or 0x001A) // DPI, after parent, display, settings
            RequestLayout(reset: true);
        if (msg == 0x007B) // WM_CONTEXTMENU, including accessibility clients
        {
            handled = true;
            ShowMenu();
            return 0;
        }
        if (msg != Native.WM_WINDOWPOSCHANGING || _embedded || _hiddenForFullscreen || lParam == IntPtr.Zero) return IntPtr.Zero;
        var pos = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
        if ((pos.flags & Native.SWP_NOZORDER) != 0) return IntPtr.Zero;

        var after = pos.hwndInsertAfter;
        bool demote = after == Native.HWND_NOTOPMOST || after == Native.HWND_BOTTOM
            || (after != IntPtr.Zero && after != Native.HWND_TOPMOST && !Native.IsTopmost(after));
        if (!demote) return IntPtr.Zero;

        // Меню открыто — просто никуда не двигаемся (иначе вылезли бы поверх меню)
        if (MenuWindow.IsOpen) pos.flags |= Native.SWP_NOZORDER;
        else pos.hwndInsertAfter = Native.HWND_TOPMOST;
        System.Runtime.InteropServices.Marshal.StructureToPtr(pos, lParam, false);
        return IntPtr.Zero;
    }

    /// <summary>
    /// Каждый кадр. Встроенный виджет: панель задач иногда перекладывает своё содержимое поверх нас —
    /// поднимаемся обратно. Отдельное окно: если нас накрыла панель (Win+D, сворачивание окон) — наверх.
    /// </summary>
    void EnsureOnTop()
    {
        if (_hwnd == IntPtr.Zero || _hiddenForFullscreen || _dragging) return;
        if (_embedded)
        {
            var parent = Native.GetParent(_hwnd);
            if (parent != IntPtr.Zero && !Native.IsTopChild(parent, _hwnd)) Native.RaiseChild(_hwnd);
            return;
        }
        if (MenuWindow.IsOpen) return;
        if (Native.NeedsRaise(_hwnd)) Native.BringToTop(_hwnd);
    }

    /// <summary>
    /// Встраиваемся внутрь панели задач (или, если встраивание выключено/не удалось, — отдельное окно,
    /// принадлежащее панели: Windows держит его над панелью, когда та поднимается кликом).
    /// </summary>
    void Attach()
    {
        var taskbar = Native.TaskbarHandle();
        if (_hwnd == IntPtr.Zero || taskbar == IntPtr.Zero) return;

        // Виджет всегда живёт внутри панели задач; отдельное окно — только запасной вариант
        if (!_embedOff)
        {
            if (_embedded && Native.GetParent(_hwnd) == taskbar) return;
            if (Native.Embed(_hwnd, taskbar))
            {
                bool recovered = _embedFails > 0;
                Diag.Write(recovered ? $"Embedded into the taskbar after {_embedFails} failed attempts" : "Embedded into the taskbar");
                _embedFails = 0;
                _embedded = true;
                Native.RaiseChild(_hwnd);
                if (recovered)
                {
                    UpdateStartButton();
                    Dispatcher.BeginInvoke(new Action(() => App.Rebind()));
                }
                return;
            }
            // Не вышло (например, панель задач только что пересоздана) — пока работаем отдельным окном,
            // но не сдаёмся: KeepOnTaskbar раз в секунду пробует встроиться снова. Раньше после первой же
            // неудачи виджет до перезапуска оставался отдельным окном: пропадала своя кнопка «Пуск»,
            // а Win+D иногда прятал виджет
            if (_embedFails++ == 0) App.Log($"Embed into taskbar failed (error {Native.EmbedError}) — using a separate window for now, will keep trying");
        }

        if (_embedded) { Native.Unembed(_hwnd); _embedded = false; }
        if (Native.GetOwner(_hwnd) == taskbar) return;
        Native.SetOwner(_hwnd, taskbar);
        if (!MenuWindow.IsOpen) Native.BringToTop(_hwnd);
    }

    /// <summary>
    /// Программу запустили ещё раз: вдруг встроенный виджет не виден — до перезапуска
    /// работаем обычным окном поверх панели.
    /// </summary>
    public void Rescue()
    {
        if (_embedOff && !_embedded) return;
        Diag.Write("Rescue: second launch — switching to a separate window");
        _embedOff = true;
        Attach();
        PlaceWindow();
    }

    // ---------------- Перетаскивание вдоль панели ----------------

    bool _ringClosesFlyout;
    bool _dragMoved;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        WakeForMotion();
        HideTip();
        MenuWindow.CloseOpen();
        _ringClick = IsOverRing(e);
        // Deactivation can retire the panel while the mouse is still held.
        // Remember this press instead of blocking subsequent clicks for 400 ms.
        _ringClosesFlyout = _ringClick && LyricsFlyout.IsOpen;
        _ringPressed = _ringClick;
        _dragMoved = false;
        if (Native.GetCursorPos(out var c)) _clickStartX = c.X;
        if (_settings.Locked) return;
        if (!Native.GetCursorPos(out var p) || !Native.GetWindowRect(_hwnd, out var r)) return;
        _dragStartCursorX = p.X;
        _dragStartWindowX = r.Left;
        _dragging = true;
        CaptureMouse();
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        WakeForMotion();
        StartTipTimer();
        LyricsFlyout.PrepareSoon(this);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _ringPressed = false;
        HideTip();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !Native.GetCursorPos(out var p)) return;
        if (!_dragMoved && Math.Abs(p.X - _dragStartCursorX) < 4) return;
        _dragMoved = true;
        if (_settings.DockToTray || IconsDock || _settings.DockToLeft)
        {
            if (Math.Abs(p.X - _dragStartCursorX) < 4) return; // просто клик — не отцепляем
            _settings.DockToTray = false; // потащили мышью — отцепляемся от трея и от значков
            _settings.DockToIcons = false;
            _settings.DockToFirstIcon = false;
            _settings.DockToLeft = false;
            _settings.Save();
        }
        var x = PlaceWindow(_dragStartWindowX + (p.X - _dragStartCursorX));
        if (x is int actual && Native.GetTaskbarRect() is { } bar)
        {
            _settings.X = actual;
            _settings.OffsetXDip = (actual - bar.Left) / VisualTreeHelper.GetDpi(this).DpiScaleX;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        // Клик по кольцу (без перетаскивания) — открыть или закрыть панель с текстом
        bool ringClick = _ringClick && (!Native.GetCursorPos(out var p) || Math.Abs(p.X - _clickStartX) < 4);
        _ringClick = false;
        _ringPressed = false;
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            if (_dragMoved) _settings.Save();
        }
        if (ringClick)
        {
            if (_ringClosesFlyout) LyricsFlyout.CloseOpen();
            else ToggleFlyout();
        }
    }

    // ---------------- Меню ----------------

    bool _rightClosesMenu;

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        // The outside-click observer may already have started the exit
        // before WPF receives this press. Its release must not reopen it.
        _rightClosesMenu = MenuWindow.IsPresented;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        HideTip();
        if (_rightClosesMenu || MenuWindow.IsOpen) MenuWindow.CloseOpen();
        else ShowMenu();
        _rightClosesMenu = false;
    }

    internal void RunCommand(string action)
    {
        Diag.Write("Command " + action);
        switch (action)
        {
            case "--settings": ShowSettings(); break;
            case "--menu": if (MenuWindow.IsOpen) MenuWindow.CloseOpen(); else ShowMenu(); break;
            case "--flyout": ToggleFlyout(); break;
            case "--exit": App.Quit(); break;
            case "--rebind": App.Rebind(manual: true); break;
            case "--rescue": Rescue(); break;
        }
    }

    internal void ShowSettings()
    {
        MenuWindow.CloseOpen();
        SettingsHost.Open(BuildSettingsMenu);
    }

    void ShowMenu() => MenuWindow.ShowAtCursor(MenuWindow.QuickActions(
        _track != null, ShowSettings, ReloadLyrics, Shift, App.Quit));

    void ReloadLyrics() => OnTrackChanged(force: true);

    List<MenuEntry> BuildSettingsMenu()
    {
        static MenuEntry Item(string key, Action action, bool check = false) => new() { Header = L.S(key), Action = action, Checked = check };
        static MenuEntry Label(string key) => new() { Header = L.S(key), Enabled = false };

        var ahead = new List<MenuEntry>();
        foreach (var ms in new[] { 0, 150, 300, 500, 800 })
        {
            var header = ms == 0 ? L.S("aheadOff") : L.F("aheadSec", ms / 1000.0);
            ahead.Add(new MenuEntry { Header = header, Checked = _settings.LineLeadMs == ms,
                Action = () => { _settings.LineLeadMs = ms; _settings.Save(); } });
        }

        var sync = MenuWindow.TrackSync(Shift);
        sync.Add(MenuEntry.Separator);
        sync.Add(Label("ahead"));
        sync.AddRange(ahead);

        // Шаг «−/+» прямо в строке меню: меню не закрывается, можно нажимать несколько раз подряд (и крутить колесо)
        static MenuEntry Stepper(string key, Func<string> value, Action dec, Action inc) =>
            new() { Header = L.S(key), Value = value, Decrease = dec, Increase = inc };

        var text = new List<MenuEntry>
        {
            Item("font", () => Dispatcher.BeginInvoke(new Action(PickFont))),
            Item("bold", () => { _settings.Bold = !_settings.Bold; _settings.Save(); ApplyFont(_settings.FontFamily); }, _settings.Bold),
            Stepper("fontSize", () => _settings.FontSize.ToString("0", L.Culture), () => SetFont(-1), () => SetFont(+1)),
            MenuEntry.Separator,
            Label("effects"),
            Item("glow", ToggleGlow, _settings.Glow),
            Item("accentSung", () => { _settings.AccentSung = !_settings.AccentSung; _settings.Save(); ApplyTheme(); }, _settings.AccentSung),
            Item("visualizer", ToggleVisualizer, _settings.Visualizer),
            MenuEntry.Separator,
            // Один выбор на всё приложение: и виджет, и панель с текстом берут его из AnimateLetters
            Label("letterIn"),
            Item("letterOff", () => SetLetters(false, null), !_settings.LetterFx),
            Item("letterFloat", () => SetLetters(true, "float"), _settings.LetterFx && _settings.LetterStyle != "rise"),
            Item("letterRise", () => SetLetters(true, "rise"), _settings.LetterFx && _settings.LetterStyle == "rise"),
        };

        var place = new List<MenuEntry>
        {
            Item("dockTray", () => SetDock("dockTray"), _settings.DockToTray),
            Item("dockLeft", () => SetDock("dockLeft"), _settings.DockToLeft),
            Item("dockManual", () => SetDock("dockManual"), !_settings.DockToTray && !IconsDock && !_settings.DockToLeft),
            Item("lock", ToggleLock, _settings.Locked),
            MenuEntry.Separator,
            Stepper("width", () => _settings.Width.ToString("0", L.Culture), () => Resize(-20), () => Resize(+20)),
            // «+» — выше: в настройках отрицательный сдвиг означает «вверх»
            Stepper("offsetY", () => (-_settings.OffsetY).ToString("+0;−0;0", L.Culture), () => MoveVertical(+1), () => MoveVertical(-1)),
            MenuEntry.Separator,
            Label("align"),
            Item("alignLeft", () => SetAlign("left"), _settings.Align == "left"),
            Item("alignCenter", () => SetAlign("center"), _settings.Align is not ("left" or "right")),
            Item("alignRight", () => SetAlign("right"), _settings.Align == "right"),
        };
        // Windows 10: «Пуск» всегда у левого края — слева от значков места нет, пункт не показываем
        if (Native.WindowsBuild >= 22000)
        {
            place.Insert(1, Item("dockIcons", () => SetDock("dockIcons"), _settings.DockToIcons));
            place.Insert(2, Item("dockFirstIcon", () => SetDock("dockFirstIcon"), _settings.DockToFirstIcon));
        }

        var theme = new List<MenuEntry>
        {
            // Полное имя: в .NET 9+ у Window есть своё свойство ThemeMode, и короткое имя указывает на него
            Item("themeSystem", () => SetTheme(TaskbarLyrics.ThemeMode.System), _settings.Theme == TaskbarLyrics.ThemeMode.System),
            Item("themeLight", () => SetTheme(TaskbarLyrics.ThemeMode.Light), _settings.Theme == TaskbarLyrics.ThemeMode.Light),
            Item("themeDark", () => SetTheme(TaskbarLyrics.ThemeMode.Dark), _settings.Theme == TaskbarLyrics.ThemeMode.Dark),
        };

        var lyrics = new List<MenuEntry>
        {
            Item("reload", ReloadLyrics),
            Item("openLrc", OpenLyricsFolder),
            MenuEntry.Separator,
            Stepper("flyoutReturn", () => L.F("seconds", _settings.FlyoutReturnSec), () => SetFlyoutReturn(-0.5), () => SetFlyoutReturn(+0.5)),
        };

        var updates = new List<MenuEntry>
        {
            Item("updateCheck", () => _ = CheckUpdatesAsync(manual: true)),
            Item("updateAuto", ToggleAutoUpdate, _settings.AutoUpdate),
        };

        var diagnostics = new List<MenuEntry>
        {
            Item("diagLog", ToggleDiagnostics, _settings.Diagnostics),
            Item("diagOpen", ShowDiagnosticsFile),
        };

        var language = new List<MenuEntry>
        {
            new() { Header = "English", Checked = L.Lang == "en", Action = () => SetLanguage("en") },
            new() { Header = "Русский", Checked = L.Lang == "ru", Action = () => SetLanguage("ru") },
        };

        var root = new List<MenuEntry>
        {
            new() { Header = L.S("textStyle"), Children = text },
            new() { Header = L.S("position"), Children = place },
            new() { Header = L.S("theme"), Children = theme },
            MenuEntry.Separator,
            new() { Header = L.S("sync"), Children = sync },
            new() { Header = L.S("lyrics"), Children = lyrics },
            new() { Header = L.S("language"), Children = language },
            new() { Header = L.S("diagnostics"), Children = diagnostics },
            new() { Header = L.S("updates"), Children = updates },
            MenuEntry.Separator,
            Item("startButton", ToggleStartButton, _settings.StartButton),
            Item("startButtonSound", ToggleStartButtonSound, _settings.StartButtonReactsToSound),
            Item("autostart", () => Autostart.Set(!Autostart.IsEnabled), Autostart.IsEnabled),
            MenuEntry.Separator,
            Item("exit", App.Quit),
        };
        if (!Updater.Configured) root.RemoveAll(m => m.Children == updates);
        // Есть новая версия — первым пунктом меню
        if (_update is { } upd)
        {
            root.Insert(0, new MenuEntry { Header = L.F("updateInstall", upd.Version), Action = () => _ = InstallUpdateAsync(upd) });
            root.Insert(1, MenuEntry.Separator);
        }
        return root;
    }

    // ---------------- Обновления ----------------

    async Task CheckUpdatesAsync(bool manual)
    {
        if (_updateBusy || !Updater.Configured) return;
        _updateBusy = true;
        try
        {
            _update = await Updater.CheckAsync();
            if (manual)
            {
                if (_update is { } u) MessageBox.Show(L.F("updateTip", u.Version), "HaloTaskbarLyrics");
                else MessageBox.Show(L.F("updateLatest", Updater.Current), "HaloTaskbarLyrics");
            }
        }
        catch (Exception ex)
        {
            // Нет интернета при фоновой проверке — это не ошибка, в error.log не пишем
            Diag.Write("Update check failed: " + ex.Message);
            if (manual) MessageBox.Show(L.S("updateFailed"), "HaloTaskbarLyrics");
        }
        finally { _updateBusy = false; }
    }

    async Task InstallUpdateAsync(Updater.Release rel)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            if (await Updater.InstallAsync(rel)) App.Quit();
        }
        catch (Exception ex)
        {
            App.Log("Update install: " + ex);
            MessageBox.Show(L.F("updateInstallFailed", ex.Message), "HaloTaskbarLyrics");
        }
        finally { _updateBusy = false; }
    }

    void ToggleAutoUpdate()
    {
        _settings.AutoUpdate = !_settings.AutoUpdate;
        _settings.Save();
        if (_settings.AutoUpdate && Updater.Configured) { _updateTimer.Interval = TimeSpan.FromSeconds(5); _updateTimer.Start(); }
        else _updateTimer.Stop();
    }

    /// <summary>
    /// Кольцо стоит в своей колонке справа. У трея колонка ровно в ширину кнопки трея, а отступ справа нулевой:
    /// кольцо встаёт как ещё один значок — с тем же шагом, что и значки в трее.
    /// </summary>
    void ApplyDockPadding(bool docked, double scale, int slot)
    {
        // Прижаты к трею или к значкам: колонка кольца шириной со значок рядом — кольцо стоит как ещё один значок
        double column = docked && slot > 0 ? slot / scale : 24;
        bool leading = _settings.DockToLeft;
        if (Grid.GetColumn(Ring) != (leading ? 0 : 2))
        {
            Grid.SetColumn(Ring, leading ? 0 : 2);
            // The ring is centred in the left slot. Its two halves already
            // provide equal spacing from the screen edge and the text.
            TextArea.Margin = leading ? new Thickness(0) : new Thickness(0, 0, 6, 0);
            HitZone.HorizontalAlignment = leading ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        if (LeadingColumn.Width.Value != (leading ? column : 0)) LeadingColumn.Width = new(leading ? column : 0);
        if (RingColumn.Width.Value != (leading ? 0 : column)) RingColumn.Width = new(leading ? 0 : column);
        var p = leading ? new Thickness(0, 0, 10, 0) : new Thickness(10, 0, docked ? 0 : 6, 0);
        if (Root.Padding != p) Root.Padding = p;
    }

    void SetDock(string mode)
    {
        _settings.DockToLeft = mode == "dockLeft";
        _settings.DockToTray = mode == "dockTray";
        _settings.DockToIcons = mode == "dockIcons";
        _settings.DockToFirstIcon = mode == "dockFirstIcon";
        _settings.Save();
        _nextSlotRead = _nextTrayRead = 0;
        _strip.Reset();
        _generation++;
        RequestLayout();
        PlaceWindow();
    }

    void ToggleLock()
    {
        _settings.Locked = !_settings.Locked;
        _settings.Save();
        Root.Cursor = _settings.Locked ? Cursors.Arrow : Cursors.SizeWE;
    }

    void SetLanguage(string lang)
    {
        _settings.Language = lang;
        _settings.Save();
        L.Set(lang);
        OnTrackChanged(); // re-show the status in the new language
    }

    void Shift(int deltaMs)
    {
        if (_track == null) return;
        var key = _track.Key;
        int v = deltaMs == 0 ? 0 : _settings.TrackOffsets.GetValueOrDefault(key) + deltaMs;
        if (v == 0) _settings.TrackOffsets.Remove(key);
        else _settings.TrackOffsets[key] = v;
        _settings.Save();

        if (_lines == null) return;
        _shownIndex = int.MinValue; // строка пересчитается с новым сдвигом
    }

    void MoveVertical(double deltaDip)
    {
        _settings.OffsetY = Math.Clamp(_settings.OffsetY + deltaDip, -20, 20);
        _settings.Save();
        ApplyOffsetY();
    }

    void ApplyOffsetY() => Stage.RenderTransform = new TranslateTransform(0, _settings.OffsetY);

    void Resize(int deltaDip)
    {
        _settings.Width = Math.Clamp(_settings.Width + deltaDip, 160, 1400);
        _settings.Save();
        PlaceWindow();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FitText(_active)));
    }

    void SetFont(int delta)
    {
        _settings.FontSize = Math.Clamp(_settings.FontSize + delta, 10, 26);
        ApplyFont(_settings.FontFamily);
        _settings.Save();
    }

    void SetFlyoutReturn(double delta)
    {
        _settings.FlyoutReturnSec = Math.Clamp(_settings.FlyoutReturnSec + delta, 1, 6);
        _settings.Save();
    }

    void SetTheme(ThemeMode mode)
    {
        _settings.Theme = mode;
        _settings.Save();
        ApplyTheme();
    }

    void OpenLyricsFolder()
    {
        try
        {
            var dir = _settings.LyricsFolderResolved;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log(ex.ToString()); }
    }
}
