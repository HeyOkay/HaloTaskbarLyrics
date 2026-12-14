using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HaloBattery.Host.Surfaces;
using SkiaSharp;

namespace TaskbarLyrics;

internal static class App
{
    internal static bool Exiting { get; set; }
    internal static void Log(string text)
    {
        try
        {
            Directory.CreateDirectory(Settings.AppDir);
            File.AppendAllText(Path.Combine(Settings.AppDir,"error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed partial class NativeHost : IDisposable
{
    static readonly string[] Commands = ["--rescue","--settings","--flyout","--menu","--exit","--rebind","--players"];
    static string SignalName(int index) => "HaloTaskbarLyrics." + (index == 0 ? "Rescue" : Commands[index][2..]);
    readonly Win32Loop loop;
    readonly NativeAnimationClock clock;
    readonly NativeWidget widget;
    readonly NativeLyricsFlyout flyout;
    readonly NativeSettings preferences;
    readonly LyricsService lyrics;
    readonly SoundMeter meter = new();
    readonly ChromeTabs chrome;
    readonly Stopwatch sincePoll = new();
    CancellationTokenSource? fetch;
    long nextMedia, nextTheme, awakeThrough;
    bool polling, started;
    double rate, currentRate;
    string? key;
    internal Settings Prefs { get; } = Settings.Load();
    internal MediaWatcher Media { get; } = new();
    internal MediaSnapshot? Snapshot { get; private set; }
    internal TrackInfo? Track { get; private set; }
    internal bool ShowCaption { get; private set; }
    internal YouTubePreview? VideoPreview { get; private set; }
    internal bool AllowExtraLookup => Track is { Video: false } song && rectangularArt != true &&
        !string.IsNullOrWhiteSpace(song.Artist) && (!MediaPresentation.Browser(song.Source) ||
            (VideoPreview?.Site?.Music ?? (rectangularArt == false && !string.IsNullOrWhiteSpace(song.Album))));
    bool? rectangularArt;
    bool lyricsFound;
    internal List<LyricLine>? Lines { get; private set; }
    internal List<LyricLine>? ReadingLines { get; private set; }
    internal List<LyricLine>? CardLines => Lines ?? ReadingLines;
    internal string? LyricStatus { get; private set; }
    internal TimeSpan Position => Snapshot is { } s ? s.Position + (s.Playing ? sincePoll.Elapsed * s.Rate : TimeSpan.Zero) : TimeSpan.Zero;
    internal TimeSpan TrackOffset => key == null ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Prefs.TrackOffsets.GetValueOrDefault(key));
    internal bool FlyoutOpen => flyout?.IsOpen == true;
    internal (int X,int Y) FlyoutAnchor => widget.Center;
    internal bool ContainsRing(int x,int y) => widget.ContainsRing(x,y);
    internal bool Light => Theme.TaskbarLight;
    internal SKColor Accent => Theme.Accent;
    internal float Level => Prefs.Visualizer ? meter.Level : 0;
    internal (double Level,double Attack,double Glow) FlyoutPulse => widget.FlyoutPulse;
    internal void RefreshMediaSoon() { nextMedia=0; Wake(); }
    internal void RefreshWidget() { widget.Refresh(); Wake(); }
    int openAfterPoll;

    NativeHost(Win32Loop loop)
    {
        this.loop=loop;
        chrome = new ChromeTabs(() => { if (!App.Exiting) Post(RefreshMediaSoon); });
        Media.BrowserTabs = chrome;
        Prefs.Language ??= System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru" ? "ru":"en";
        L.Set(Prefs.Language);
        Diag.SetEnabled(Prefs.Diagnostics);
        Theme.Refresh(Prefs.Theme);
        lyrics = new(() => Prefs.LyricsFolderResolved);
        clock = new(Post, Tick) { OverlapPresentation = true };
        rate = NativeAnimationClock.RefreshRateAt(0,0).UsedHz;
        widget = new(this);
        flyout = new(this);
        preferences = new(this);
        Theme.AccentChanged+=OnAccentChanged;
        Wake();
        Tick();
        SetRate(rate);
    }

    void OnAccentChanged() => Post(() => { nextTheme=0; Wake(); });
    internal void Post(Action callback) => loop.Post(static state => ((Action)state!).Invoke(),callback);
    void SetRate(double fps)
    {
        if (fps == currentRate) return;
        currentRate=fps;
        clock.Begin(fps);
        clock.ScheduleNext();
    }

    internal void Wake()
    {
        awakeThrough=Environment.TickCount64+800;
        if (currentRate>0 && !App.Exiting) SetRate(rate);
    }

    void Tick()
    {
        if(App.Exiting) return;
        try
        {
            long now=Environment.TickCount64;
            if(now>=nextTheme)
            {
                nextTheme=now+2000;
                rate=NativeAnimationClock.RefreshRateAt(0,0).UsedHz;
                if(Theme.Refresh(Prefs.Theme)) widget.Refresh();
            }
            if(now>=nextMedia && !polling)
            {
                nextMedia=now+750;
                _=PollAsync();
            }
            meter.Enable(Prefs.Visualizer && Snapshot?.Playing == true);
            widget.Tick();
            if(flyout.IsOpen) flyout.Tick();
            if(MenuWindow.IsOpen) MenuWindow.Tick();
            SetRate(Snapshot?.Playing == true || now<awakeThrough || widget.Animating || flyout.IsOpen || MenuWindow.IsPresented ? rate : 30);
        }
        catch(Exception ex) { App.Log("Frame: "+ex); }
    }

    async Task PollAsync()
    {
        polling=true;
        try
        {
            if(!started) { await Media.StartAsync(); started=true; }
            int selection = Media.SelectionVersion;
            var next=await Media.PollAsync();
            if(App.Exiting || selection != Media.SelectionVersion) return;
            if (Media.WaitingForSource)
            {
                // Preserve the clock, lyrics and artwork until the next track arrives.
                nextMedia = Environment.TickCount64 + 100;
                return;
            }
            meter.SelectSource(next?.Track.Source, Media.Manual);
            if (VideoPreview?.Site != null && !ShowCaption) UpdateCaption();
            if (next?.Playing != Snapshot?.Playing) Wake();
            Snapshot=next;
            sincePoll.Restart();
            if(next?.Track.Key != key)
            {
                Track=next?.Track;
                ObserveBrowser();
                key=Track?.Key;
                rectangularArt = null;
                lyricsFound = false;
                UpdateCaption();
                Wake();
                BeginFetch(false);
                if (Track!=null) _=RememberCoverAsync(Track);
            }
            else if (next != null && (Track?.Source != next.Track.Source || Track?.Video != next.Track.Video ||
                Track?.Album != next.Track.Album || Track?.SessionVersion != next.Track.SessionVersion ||
                Track?.YouTubeId != next.Track.YouTubeId || Track?.Site != next.Track.Site ||
                (next.Track.Tab != null && Track?.Duration != next.Track.Duration)))
            {
                // The same song can move between players without changing
                // the lyric key. Refresh its source without losing sync.
                Track = next.Track;
                ObserveBrowser();
                rectangularArt = null;
                UpdateCaption();
                Wake();
                _ = RememberCoverAsync(Track);
            }
            if (openAfterPoll != 0) { int command = openAfterPoll; openAfterPoll = 0; Command(command); }
        }
        catch(Exception ex) { Diag.Write("Media: "+ex.Message); }
        finally { polling=false; }
    }

    void ObserveBrowser()
    {
        VideoPreview = Track != null && MediaPresentation.Browser(Track.Source) ? new(Track) : null;
        VideoPreview?.Observe();
    }

    void UpdateCaption()
    {
        bool show = Track != null && (VideoPreview?.Site?.Music == true ||
            MediaPresentation.ShowCaption(Track, lyricsFound, rectangularArt));
        if (ShowCaption == show) return;
        ShowCaption = show;
        Wake();
    }

    internal async Task<MediaWatcher.CoverImage?> ReadCoverAsync(TrackInfo track)
    {
        var image = await Media.GetCoverAsync(track);
        if (!ReferenceEquals(track, Track) || App.Exiting) return null;
        if (image != null)
        {
            VideoPreview?.Observe();
            rectangularArt = image.Rectangular;
            UpdateCaption();
        }
        return image;
    }

    // Remember thumbnail ownership even if the user never opens the panel.
    // Browsers sometimes keep publishing the last song's thumbnail.
    async Task RememberCoverAsync(TrackInfo track)
    {
        try
        {
            if (!ShowCaption && !track.Video && MediaPresentation.Browser(track.Source))
            {
                await Task.Delay(180);
                if (App.Exiting || !ReferenceEquals(track, Track)) return;
                if (await ReadCoverAsync(track) is { Rectangular: true }) return;
            }
            await Task.Delay(2000);
            if (!App.Exiting && ReferenceEquals(track,Track)) await ReadCoverAsync(track);
        }
        catch(Exception ex) { Diag.Write("Cover: "+ex.Message); }
    }

    void BeginFetch(bool force)
    {
        fetch?.Cancel();
        fetch?.Dispose();
        fetch=null;
        Lines=null;
        ReadingLines=null;
        LyricStatus=Track == null ? null : "searching";
        if(Track==null) return;
        fetch=new();
        _=FetchAsync(Track,force,fetch.Token);
    }

    async Task FetchAsync(TrackInfo track,bool force,CancellationToken cancel)
    {
        try
        {
            LyricsResult? value;
            try { value=await lyrics.GetAsync(track,force,cancel); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException &&
                !cancel.IsCancellationRequested && Prefs.ExtraLyrics && AllowExtraLookup) { value = null; }
            if(cancel.IsCancellationRequested || App.Exiting) return;
            if (value == null && Prefs.ExtraLyrics && AllowExtraLookup &&
                await PlainLyrics.FindAsync(track, cancel) is { Length: > 0 } text)
                value = new(null, text, false, "lyrics.ovh");
            if(cancel.IsCancellationRequested || App.Exiting) return;
            lyricsFound = value != null;
            UpdateCaption();
            if(value is { Instrumental:false, Synced:{ Length: >0 } timed } && LrcParser.Parse(timed) is { Count: >0 } lines)
                Lines=lines;
            if (Lines == null && value is { Instrumental: false })
                ReadingLines = PlainLyrics.Rows(value.Plain);
            LyricStatus=Lines!=null ? null : value==null ? "notFound" : value.Instrumental ? "instrumental" : "untimed";
            Diag.Write($"Native lyrics: {Lines?.Count??0} timed rows");
            Wake();
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        catch(Exception ex) { if(!cancel.IsCancellationRequested) { LyricStatus="netError"; Diag.Write(ex.Message); } }
    }

    internal TimeSpan LineEndAt(int i)
    {
        if (Lines==null || (uint)i>=Lines.Count) return TimeSpan.Zero;
        var line=Lines[i];
        var gap=i+1<Lines.Count ? Lines[i+1].Time-line.Time : TimeSpan.FromSeconds(5);
        var duration=TimeSpan.FromSeconds(Math.Max(1,line.Text.Length*.11));
        return line.Time+(duration > gap*.92 ? gap*.92 : duration);
    }

    internal double LineFill(int i, TimeSpan position)
    {
        if (Lines==null || (uint)i>=Lines.Count) return 0;
        var start=Lines[i].Time;
        var duration=LineEndAt(i)-start;
        return duration<=TimeSpan.Zero ? 1 : Math.Clamp((position-start)/duration,0,1);
    }

    internal void ReloadLyrics() => BeginFetch(true);
    internal void AdjustSync(int deltaMs)
    {
        if(key==null) return;
        int offset=deltaMs==0 ? 0 : Prefs.TrackOffsets.GetValueOrDefault(key)+deltaMs;
        if(offset==0) Prefs.TrackOffsets.Remove(key);
        else Prefs.TrackOffsets[key]=offset;
        Prefs.Save();
        Wake();
    }

    internal void Save()
    {
        Prefs.Save();
        Diag.SetEnabled(Prefs.Diagnostics);
        L.Set(Prefs.Language);
        Theme.Refresh(Prefs.Theme);
        widget.Refresh();
        Wake();
    }

    internal void ToggleFlyout()
    {
        Wake();
        MenuWindow.CloseOpen();
        if (flyout.IsOpen) { flyout.Close(); return; }
        if (Track == null) return;
        var (x,y)=widget.Center;
        flyout.Toggle(x,y);
    }

    internal void ToggleMenu()
    {
        Wake();
        if(MenuWindow.IsOpen) { MenuWindow.CloseOpen(); return; }
        flyout.Close();
        var (x,y) = widget.Center;
        MenuWindow.ShowAt(x, y, MenuWindow.QuickActions(Track!=null, preferences.Open, ReloadLyrics,
            AdjustSync, Quit, Track?.Title, Track?.Artist, NativeSettings.Version), widget.ContainsRing);
    }

    internal void Rebind() { widget.Rebind(); Wake(); }
    internal void Quit() { App.Exiting=true; loop.Exit(); }
    void Command(int index)
    {
        switch(index)
        {
            case 0: widget.Rebind(rescue:true); Wake(); break;
            case 1: MenuWindow.CloseOpen(); preferences.Open(); break;
            case 2: ToggleFlyout(); break;
            case 3: ToggleMenu(); break;
            case 4: Quit(); break;
            case 5: Rebind(); break;
            case 6:
                if (!flyout.IsOpen) ToggleFlyout();
                if (flyout.IsOpen) flyout.ShowPlayers();
                break;
        }
    }

    public void Dispose()
    {
        App.Exiting=true;
        Theme.AccentChanged-=OnAccentChanged;
        chrome.Dispose();
        clock.Dispose();
        fetch?.Cancel(); fetch?.Dispose();
        MenuWindow.CloseOpen();
        preferences.Dispose();
        flyout.Dispose();
        widget.Dispose();
        meter.Dispose();
        Diag.Finish();
    }

    [DllImport("combase")] static extern int RoInitialize(uint type);
    [DllImport("combase")] static extern void RoUninitialize();
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (ChromePipe.IsRelay(args)) return ChromePipe.Relay();
            if (args is ["--register-chrome"] or ["--unregister-chrome"])
                return RegisterChrome(args[0] == "--register-chrome");
            if(args.FirstOrDefault()=="--settings-child") return Child(args);
            int command=Array.FindIndex(Commands,args.Contains);
            using var mutex=new Mutex(true,"HaloTaskbarLyrics.SingleInstance",out var first);
            if(!first)
            {
                using var signal=EventWaitHandle.OpenExisting(SignalName(Math.Max(0,command)));
                signal.Set();
                return 0;
            }
            if(command==4) return 0;
            int apartment=RoInitialize(0);
            try
            {
                if(!Settings.Portable) Autostart.Migrate();
                Updater.CleanupOld();
                SKGraphics.SetFontCacheLimit(512 * 1024);
                var loop=new Win32Loop();
                using var host=new NativeHost(loop);
                var signals=Enumerable.Range(0,Commands.Length).Select(i=>new EventWaitHandle(false,EventResetMode.AutoReset,SignalName(i))).ToArray();
                var listeners=signals.Select((s,i)=>ThreadPool.RegisterWaitForSingleObject(s,(_,_)=>host.Post(()=>host.Command(i)),null,Timeout.Infinite,false)).ToArray();
                try
                {
                    if(command is 2 or 6 && host.polling) host.openAfterPoll=command;
                    else if(command>=0 && command!=5) host.Command(command);
                    loop.Run();
                }
                finally
                {
                    foreach(var listener in listeners) listener.Unregister(null);
                    foreach(var signal in signals) signal.Dispose();
                }
                return 0;
            }
            finally { if(apartment>=0) RoUninitialize(); }
        }
        catch(Exception ex) { App.Log("Native entry: "+ex); return 1; }
    }

    static int RegisterChrome(bool enable)
    {
        const string key = @"Software\Google\Chrome\NativeMessagingHosts\com.heyokay.halotaskbarlyrics";
        string file = Path.Combine(AppContext.BaseDirectory, "com.heyokay.halotaskbarlyrics.json");
        if (enable)
        {
            if (!File.Exists(file) || !File.Exists(Path.Combine(AppContext.BaseDirectory,"chrome","manifest.json"))) return 1;
            using var registration = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key);
            registration.SetValue("",file);
        }
        else
        {
            using var registration = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key,true);
            if (registration?.GetValue("") is string current && string.Equals(current,file,StringComparison.OrdinalIgnoreCase))
                registration.DeleteValue("",false);
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Child(string[] args) => NativeSettings.RunChild(args);
}
