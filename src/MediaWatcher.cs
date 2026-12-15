using Windows.Foundation;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace TaskbarLyrics;

public sealed record TrackInfo(string Artist, string Title, string Album, TimeSpan Duration, string Source)
{
    public string Key => (Artist + "\u001f" + Title).ToLowerInvariant();
    public bool Video { get; init; }
    internal int SessionVersion { get; init; }
    internal BrowserTabId? Tab { get; init; }
    // SMTC can reuse the same Chrome session for different tabs. This
    // identity is for matching only; Tab still owns the transport route.
    internal BrowserTabId? MatchedTab { get; init; }
    internal BrowserTabId? Identity => Tab ?? MatchedTab;
    internal string? Site { get; init; }
    internal string? YouTubeId { get; init; }
    public string DisplayName => DisplayText.Hyphens(string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}");
}

internal readonly record struct BrowserTabId(long Profile, Guid Document);
internal interface IBrowserTabs
{
    MediaSnapshot[] Read();
    Task<bool> SendAsync(BrowserTabId tab, string action, double position);
}

// SMTC can remove a player for a single poll between tracks. Only commit
// the candidate once it is safe to switch both presentation and controls.
internal sealed class SourceTransition
{
    const int GraceMs = 1600;
    internal MediaSnapshot? Last { get; private set; }
    TrackInfo? lastSource;
    long? since;
    internal bool Waiting => since.HasValue;

    internal void Reset()
    {
        Last = null;
        lastSource = null;
        since = null;
    }

    internal static bool SamePlayer(TrackInfo a, TrackInfo b)
    {
        if (a.Identity != null && b.Identity != null) return a.Identity == b.Identity;
        if (a.Source != b.Source) return false;
        if (!MediaPresentation.Browser(a.Source)) return true;
        if (a.Site != null && b.Site != null && a.Site != b.Site) return false;
        if (a.YouTubeId != null && b.YouTubeId != null && a.YouTubeId != b.YouTubeId) return false;
        return a.Key == b.Key;
    }

    internal bool Accept(MediaSnapshot? candidate, bool missingPin, long now)
    {
        bool inactiveOther = candidate is { Playing: false } && lastSource != null &&
            !SamePlayer(lastSource, candidate.Track);
        if (Last != null && (missingPin || candidate == null || inactiveOther))
        {
            since ??= now;
            if (now - since.Value < GraceMs) return false;
        }
        since = null;
        // Expiring the grace period can clear a lost source, but must
        // never promote a paused bystander, even on the following poll.
        Last = inactiveOther ? null : candidate;
        if (Last != null) lastSource = Last.Track;
        return true;
    }
}

public sealed record MediaSnapshot(TrackInfo Track, TimeSpan Position, bool Playing, double Rate, bool HasTimeline)
{
    /// <summary>Что плеер разрешает делать через Windows (кнопки в панели с текстом).</summary>
    public MediaControlsInfo Controls { get; init; } = MediaControlsInfo.None;
}

/// <summary>
/// Возможности плеера, как он сам их сообщает Windows (SMTC). Shuffle и Repeat есть не у всех плееров —
/// их кнопки показываются, только если плеер их поддерживает. Shuffle/Repeat — текущее состояние (null — неизвестно).
/// </summary>
public sealed record MediaControlsInfo(bool CanPlayPause, bool CanPrevious, bool CanNext, bool CanSeek,
    bool CanShuffle, bool CanRepeat, bool? Shuffle, global::Windows.Media.MediaPlaybackAutoRepeatMode? Repeat)
{
    public static MediaControlsInfo None { get; } = new(false, false, false, false, false, false, null, null);
}

/// <summary>
/// Читает, что сейчас играет, через System Media Transport Controls (SMTC) —
/// тот же механизм, что показывает трек в оверлее громкости Windows.
/// Работает с любым плеером, который публикует себя в SMTC:
/// Spotify, Яндекс Музыка, браузеры (YouTube, VK, SoundCloud…), Apple Music, WMP и др.
/// </summary>
public sealed class MediaWatcher
{
    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session; // сессия, которую показываем (для кнопок панели)
    string? _lastSource;
    string? _lastTitle;   // название трека последнего плеера — чтобы на паузе найти именно его вкладку
    Session? _pinned;
    string? pinnedSource;
    readonly SourceTransition transition = new();
    internal bool WaitingForSource => transition.Waiting;
    internal IBrowserTabs? BrowserTabs { get; set; }
    BrowserTabId? pinnedTab, activeTab;
    int _sessionVersion;
    internal int SelectionVersion { get; private set; }
    internal bool Manual => _pinned != null || pinnedTab != null;

    internal sealed record Player(Session? Session, string Source, string Title, bool Playing, bool Selected, string Artist,
        BrowserTabId? Tab = null, string? Site = null)
    {
        internal bool SameTarget(Player other) => Tab != null ? Tab == other.Tab : Session?.Equals(other.Session) == true;
    }

    static bool Chrome(string id) => id.Contains("chrome", StringComparison.OrdinalIgnoreCase);

    // SMTC knows which app is playing, but the service may be in a background
    // tab. Only borrow its display metadata when the match is unambiguous.
    static MediaSnapshot? MatchingTab(TrackInfo track, MediaSnapshot[] tabs)
    {
        if (tabs.Length == 0 || !Chrome(track.Source) || track.Tab != null) return null;
        MediaSnapshot? match = null;
        foreach (var tab in tabs)
        {
            var candidate = tab.Track;
            if (!string.Equals(track.Title, candidate.Title, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(track.Artist, candidate.Artist, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = tab;
        }
        return match;
    }

    internal static MediaSnapshot WithTabDetails(MediaSnapshot windows, MediaSnapshot[] tabs)
    {
        var tab = MatchingTab(windows.Track, tabs);
        if (tab == null) return windows;
        var match = tab.Track;
        return windows with
        {
            Track = windows.Track with { Site = match.Site, YouTubeId = match.YouTubeId,
                Video = match.Video, MatchedTab = match.Tab },
            // During a skip, SMTC can publish another tab's old title with
            // the outgoing song's Playing flag. Respect an explicit pause.
            Playing = windows.Playing && tab.Playing
        };
    }

    internal static Player[] MergePlayers(Player[] windows, MediaSnapshot[] tabs, BrowserTabId? pinned)
    {
        if (tabs.Length == 0) return windows;
        var result = new List<Player>(windows);
        foreach (var t in tabs)
        {
            var song = t.Track;
            string title = DisplayText.Hyphens(song.Title);
            int match = result.FindIndex(p => p.Tab == null && !p.Selected && Chrome(p.Source) &&
                string.Equals(p.Title, title, StringComparison.OrdinalIgnoreCase));
            var entry = new Player(null, "Chrome", title, t.Playing, song.Tab == pinned,
                DisplayText.Hyphens(song.Artist), song.Tab, song.Site);
            if (match >= 0) result[match] = entry;
            else result.Add(entry);
        }
        return result.ToArray();
    }

    internal async Task<Player[]> PlayersAsync()
    {
        if (_mgr == null) return [];
        var players = await Task.WhenAll(_mgr.GetSessions().Select(async s =>
        {
            try
            {
                var p = await s.TryGetMediaPropertiesAsync();
                if (string.IsNullOrWhiteSpace(p?.Title)) return null;
                bool playing = s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                string artist = string.IsNullOrWhiteSpace(p.Artist) ? p.AlbumArtist ?? "" : p.Artist;
                return new Player(s, s.SourceAppUserModelId, DisplayText.Hyphens(p.Title.Trim()), playing,
                    s.Equals(_pinned), DisplayText.Hyphens(artist.Trim()));
            }
            catch { return null; } // Closed between enumeration and lookup.
        }));
        return MergePlayers(players.OfType<Player>().ToArray(), BrowserTabs?.Read() ?? [], pinnedTab);
    }

    internal bool Select(Player? player)
    {
        var session = player?.Session;
        if (player?.Tab is { } tab && BrowserTabs?.Read().Any(s => s.Track.Tab == tab) != true) return false;
        if (player != null && session == null && player.Tab == null) return false;
        if (session != null && _mgr?.GetSessions().Contains(session) != true) return false;
        SelectionVersion++;
        transition.Reset();
        _pinned = session;
        pinnedSource = session == null ? null : player!.Source;
        pinnedTab = player?.Tab;
        return true;
    }

    public async Task StartAsync() =>
        _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

    public async Task<MediaSnapshot?> PollAsync()
    {
        if (_mgr == null) return null;
        int selection = SelectionVersion;
        var tabs = BrowserTabs?.Read() ?? [];
        if (pinnedTab is { } pin)
        {
            var picked = Array.Find(tabs, t => t.Track.Tab == pin);
            if (picked != null) return Commit(picked, null);
        }
        // SMTC's apparently cheap getters can cross process boundaries during
        // a skip. Only publish a complete result back on the owning thread.
        var request = new PollRequest(_mgr, _session, _pinned, pinnedSource, _lastSource, _lastTitle,
            _sessionVersion, transition.Last?.Track.Identity, Manual);
        var result = await Task.Run(() => ReadSessionAsync(request, tabs));
        if (selection != SelectionVersion) return null;
        _pinned = request.Pinned;
        return Commit(result.Snapshot, result.Session);
    }

    sealed record PollRequest(GlobalSystemMediaTransportControlsSessionManager Manager, Session? Current,
        Session? OriginalPin, string? PinnedSource, string? LastSource, string? LastTitle,
        int Version, BrowserTabId? PreviousTab, bool Manual)
    {
        internal Session? Pinned = OriginalPin;
    }

    static async Task<(MediaSnapshot? Snapshot, Session? Session)> ReadSessionAsync(PollRequest request, MediaSnapshot[] tabs)
    {
        var s = await PickSessionAsync(request);
        if ((request.Pinned == null || !request.Pinned.Equals(s)) && tabs.Length > 0 &&
            (s == null || s.GetPlaybackInfo()?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing))
        {
            var previousTab = request.PreviousTab;
            var active = Array.Find(tabs, t => t.Playing) ??
                (previousTab != null ? Array.Find(tabs, t => t.Track.Tab == previousTab) : null);
            if (active != null || s == null) return (active ?? tabs[0], null);
        }
        if (s == null) return (null, null);

        var props = await s.TryGetMediaPropertiesAsync();
        if (props == null || string.IsNullOrWhiteSpace(props.Title)) return (null, s);

        var tl = s.GetTimelineProperties();
        var pb = s.GetPlaybackInfo();
        bool playing = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double rate = pb?.PlaybackRate ?? 1.0;
        if (rate <= 0) rate = 1.0;

        var dur = tl.EndTime - tl.StartTime;
        var pos = tl.Position - tl.StartTime;
        bool hasTimeline = dur > TimeSpan.Zero;

        // Плееры обновляют позицию редко — досчитываем от момента последнего обновления
        if (playing && hasTimeline)
        {
            var elapsed = DateTimeOffset.Now - tl.LastUpdatedTime;
            if (elapsed > TimeSpan.Zero && elapsed < dur) pos += elapsed * rate;
        }
        if (hasTimeline && pos > dur) pos = dur;
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;

        var artist = string.IsNullOrWhiteSpace(props.Artist) ? props.AlbumArtist ?? "" : props.Artist;
        var track = new TrackInfo(artist.Trim(), props.Title.Trim(), props.AlbumTitle ?? "", dur, s.SourceAppUserModelId)
        {
            SessionVersion = request.Version + (s.Equals(request.Current) ? 0 : 1),
            Video = (props.PlaybackType ?? pb?.PlaybackType) == global::Windows.Media.MediaPlaybackType.Video
        };
        var c = pb?.Controls;
        var controls = c == null ? MediaControlsInfo.None : new MediaControlsInfo(
            c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled,
            c.IsPreviousEnabled, c.IsNextEnabled, c.IsPlaybackPositionEnabled && hasTimeline,
            c.IsShuffleEnabled, c.IsRepeatEnabled, pb!.IsShuffleActive, pb.AutoRepeatMode);
        var snapshot = WithTabDetails(new MediaSnapshot(track, pos, playing, rate, hasTimeline) { Controls = controls }, tabs);
        if (!request.Manual && !snapshot.Playing && Array.Find(tabs, t => t.Playing) is { } live)
            return (live, null);
        return (snapshot, s);
    }

    MediaSnapshot? Commit(MediaSnapshot? snapshot, Session? session)
    {
        var tab = snapshot?.Track.Tab;
        bool missingPin = pinnedTab != null && tab != pinnedTab || _pinned != null && !_pinned.Equals(session);
        if (snapshot != null && tab != null)
        {
            int version = _sessionVersion + (activeTab != tab ? 1 : 0);
            snapshot = snapshot with { Track = snapshot.Track with { SessionVersion = version } };
        }
        if (!transition.Accept(snapshot, missingPin, Environment.TickCount64)) return transition.Last;
        snapshot = transition.Last;
        tab = snapshot?.Track.Tab;
        if (missingPin)
        {
            _pinned = null;
            pinnedSource = null;
            pinnedTab = null;
        }
        activeTab = tab;
        _session = snapshot == null ? null : session;
        if (snapshot != null)
        {
            _sessionVersion = snapshot.Track.SessionVersion;
            _lastSource = snapshot.Track.Source;
            _lastTitle = snapshot.Track.Title;
        }
        return snapshot;
    }

    // ---------------- Управление плеером (кнопки панели с текстом) ----------------

    /// <summary>Выполняет команду для текущего плеера. false — плеер отказался или его уже нет.</summary>
    async Task<bool> Command(string name, Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> command,
        double position = 0)
    {
        if (WaitingForSource || pinnedTab != null && activeTab != pinnedTab || _pinned != null && !_pinned.Equals(_session)) return false;
        if (activeTab is { } tab)
            return BrowserTabs != null && (name is "play" or "pause" or "next" or "previous" or "seek") &&
                await BrowserTabs.SendAsync(tab, name, position);
        var s = _session;
        if (s == null) { Diag.Write($"Command {name}: no player"); return false; }
        try
        {
            bool ok = await command(s);
            // В журнал: кому ушла команда и что в этот момент было с остальными плеерами
            if (Diag.Enabled)
            {
                var others = string.Join("; ", _mgr!.GetSessions().Select(x =>
                    $"{x.SourceAppUserModelId}{(ReferenceEquals(x, s) ? " [target]" : "")} {x.GetPlaybackInfo()?.PlaybackStatus}"));
                Diag.Write($"Command {name} → {s.SourceAppUserModelId} \"{_lastTitle}\": {(ok ? "accepted" : "refused")}. Sessions: {others}");
            }
            return ok;
        }
        catch (Exception ex) { App.Log($"Media command {name}: {ex.Message}"); return false; }
    }

    public Task<bool> PlayPauseAsync(bool playing) => Command(playing ? "pause" : "play", s =>
        s.GetPlaybackInfo()?.Controls?.IsPlayPauseToggleEnabled == true ? s.TryTogglePlayPauseAsync()
        : playing ? s.TryPauseAsync() : s.TryPlayAsync());

    public Task<bool> NextAsync() => Command("next", s => s.TrySkipNextAsync());
    public Task<bool> PreviousAsync() => Command("previous", s => s.TrySkipPreviousAsync());
    public Task<bool> SetShuffleAsync(bool on) => Command("shuffle " + on, s => s.TryChangeShuffleActiveAsync(on));
    public Task<bool> SetRepeatAsync(global::Windows.Media.MediaPlaybackAutoRepeatMode mode) =>
        Command("repeat " + mode, s => s.TryChangeAutoRepeatModeAsync(mode));

    /// <summary>Перемотка на позицию от начала трека.</summary>
    public Task<bool> SeekAsync(TimeSpan position) => Command("seek", s =>
        s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + position).Ticks), position.TotalSeconds);

    /// <summary>Картинка обложки и её отпечаток (SHA-256).</summary>
    public sealed record CoverImage(byte[] Bytes, string Hash, int Width, int Height, ulong? Look)
    {
        public bool Rectangular => Math.Abs(Width - Height) > Math.Max(Width, Height) * .05;
    }

    // Чьи это обложки: «отпечаток на глаз» картинки → трек, у которого она появилась впервые (и его альбом)
    readonly List<(ulong Look, string Track, string Album, string Artist)> _coverOwners = new();
    const int SameLookBits = 6; // из 64: отличие не больше — это та же картинка (пересжатая, чуть другого размера)

    /// <summary>
    /// Обложка трека t. Некоторые плееры (особенно браузеры), когда у нового трека обложки нет, продолжают
    /// отдавать картинку прошлого трека — иногда заново пересжатую, то есть байты другие, а картинка та же.
    /// Поэтому картинки сравниваются «на глаз»: уменьшаем до 9×8 в оттенках серого и сравниваем, где светлее,
    /// где темнее. Запоминаем, у какого трека картинка появилась впервые; чужую (у другого трека и не из того же
    /// альбома) не отдаём — будет заглушка. Всё записывается в журнал диагностики.
    /// </summary>
    public async Task<CoverImage?> GetCoverAsync(TrackInfo t)
    {
        if (_sessionVersion != t.SessionVersion || t.Tab != null && activeTab != t.Tab) return null;
        // Keep stream access and decoding together off the animation thread.
        // Only the owner of the media session may update the cover history.
        var manager = _mgr;
        var session = _session;
        var art = await Task.Run(async () =>
        {
            byte[]? data = null;
            if (t.Tab != null)
            {
                if (manager == null) return null;
                foreach (var s in manager.GetSessions())
                {
                    if (!Chrome(s.SourceAppUserModelId)) continue;
                    data = await ThumbnailAsync(s, t.Title, t.Artist);
                    if (data != null) break;
                }
            }
            else if (session?.SourceAppUserModelId == t.Source) data = await ThumbnailAsync(session, t.Title, null);
            return data == null ? null : Inspect(data, t.Source);
        });
        if (art == null || _sessionVersion != t.SessionVersion) return null;
        var bytes = art.Bytes;
        var size = $"{art.Width}x{art.Height}";
        string who = $"\"{t.Artist}\" — \"{t.Title}\"";
        if (art.Look is not ulong h)
        {
            Diag.Write($"Cover {who}: {bytes.Length} bytes, {size}, can't read the picture — shown as is");
            return art;
        }

        int mine = _coverOwners.FindIndex(o => o.Track == t.Key && Distance(o.Look, h) <= SameLookBits);
        if (mine >= 0)
        {
            Diag.Write($"Cover {who}: {bytes.Length} bytes, {size}, look {h:X16} — this track's cover, shown");
            return art;
        }
        int other = _coverOwners.FindIndex(o => o.Track != t.Key && Distance(o.Look, h) <= SameLookBits);
        if (other >= 0)
        {
            var o = _coverOwners[other];
            // Тот же альбом — только если совпадает и исполнитель: сайты часто пишут в «альбом» название
            // плейлиста («Треки», «Мне нравится»), и тогда у разных исполнителей «один альбом»
            bool sameAlbum = t.Album.Length > 0 && string.Equals(o.Album, t.Album, StringComparison.OrdinalIgnoreCase)
                && SameArtist(o.Artist, t.Artist);
            Diag.Write($"Cover {who}: {bytes.Length} bytes, {size}, look {h:X16} — like the cover of another track " +
                       $"(differs by {Distance(o.Look, h)} of 64, album \"{o.Album}\") — {(sameAlbum ? "same album, shown" : "stale, NOT shown")}");
            if (!sameAlbum) return null;
        }
        else Diag.Write($"Cover {who}: {bytes.Length} bytes, {size}, look {h:X16} — new picture, shown");

        if (_coverOwners.Count > 2000) _coverOwners.RemoveRange(0, 1000);
        _coverOwners.Add((h, t.Key, t.Album, t.Artist));
        return art;
    }

    internal static int Distance(ulong a, ulong b) => System.Numerics.BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Тот же исполнитель, с допуском на опечатки сайтов: «Tears For Fear» = «Tears For Fears».
    /// Сравниваем только буквы и цифры; разница до 2 букв (у коротких имён — только точное совпадение).
    /// </summary>
    static bool SameArtist(string a, string b)
    {
        static string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        var x = Norm(a);
        var y = Norm(b);
        if (x == y) return true;
        if (Math.Min(x.Length, y.Length) < 6) return false;
        return EditDistance(x, y) <= 2;
    }

    /// <summary>Сколько букв надо вставить, удалить или заменить, чтобы из a получить b.</summary>
    static int EditDistance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>
    /// Validate artwork and reject source icons before recording ownership.
    /// </summary>
    internal static CoverImage? Inspect(byte[] bytes, string source)
    {
        using var stream = new SkiaSharp.SKMemoryStream(bytes);
        using var codec = SkiaSharp.SKCodec.Create(stream);
        if (codec == null) return null;
        var info = codec.Info;
        var size = codec.GetScaledDimensions(Math.Min(1, 512f / Math.Max(info.Width, info.Height)));
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 16_777_216) return null;
        using var frame = SkiaSharp.SKBitmap.Decode(codec, new SkiaSharp.SKImageInfo(size.Width, size.Height));
        if (frame == null) return null;
        var look = Fingerprint(frame);
        if (SourceIcon.Matches(source, frame, look))
        {
            Diag.Write("Cover: ignored player icon");
            return null;
        }
        return new(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), info.Width, info.Height, look);
    }

    internal static (ulong? Look, string Size) LookOf(byte[] bytes)
    {
        var art = Inspect(bytes, "");
        return art == null ? (null, "?") : (art.Look, $"{art.Width}x{art.Height}");
    }

    // dHash: compare neighbours on a 9x8 greyscale grid.
    static ulong? Fingerprint(SkiaSharp.SKBitmap frame)
    {
        using var small = frame.Resize(new SkiaSharp.SKImageInfo(9,8), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear));
        if (small == null) return null;
        var px = new byte[9 * 8];
        for(int i=0;i<px.Length;i++)
        {
            var c=small.GetPixel(i%9,i/9);
            px[i]=(byte)((77*c.Red+150*c.Green+29*c.Blue)>>8);
        }
        ulong look = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                look <<= 1;
                if (px[y * 9 + x] < px[y * 9 + x + 1]) look |= 1;
            }
        return look;
    }

    /// <summary>
    /// Обложка текущего трека (байты картинки) или null, если плеер её не отдаёт.
    /// title — название трека, для которого нужна обложка: если плеер уже переключился на другой трек, — null.
    /// </summary>
    public Task<byte[]?> GetThumbnailAsync(string? title = null) => ThumbnailAsync(_session, title, null);

    static async Task<byte[]?> ThumbnailAsync(Session? s, string? title, string? artist)
    {
        if (s == null) return null;
        try
        {
            var props = await s.TryGetMediaPropertiesAsync();
            if (artist != null && (!string.Equals(title, props?.Title?.Trim(), StringComparison.Ordinal) ||
                !string.Equals(artist, props?.Artist?.Trim() ?? "", StringComparison.OrdinalIgnoreCase))) return null;
            if (title != null && !string.Equals(props?.Title?.Trim(), title, StringComparison.Ordinal))
            {
                Diag.Write($"Cover \"{title}\": the player already shows another track (\"{props?.Title}\") — skipped");
                return null;
            }
            if (props?.Thumbnail is not { } reference)
            {
                Diag.Write($"Cover \"{title}\": the player gives no picture — placeholder");
                return null;
            }
            using var ras = await reference.OpenReadAsync();
            if (ras.Size is 0 or > 16 * 1024 * 1024) return null;
            using var input = ras.AsStreamForRead();
            var data = new byte[(int)ras.Size];
            await input.ReadExactlyAsync(data);
            return data;
        }
        catch (Exception ex) { Diag.Write("Cover: " + ex.Message); return null; }
    }

    static async Task<Session?> PickSessionAsync(PollRequest request)
    {
        var sessions = request.Manager.GetSessions();
        if (request.Pinned != null)
        {
            if (sessions.Contains(request.Pinned)) return request.Pinned;
            // Some desktop players recreate the session for every song. A
            // browser app ID alone can never identify a particular tab.
            if (request.PinnedSource is { } source && !MediaPresentation.Browser(source))
            {
                var matching = sessions.Where(x => x.SourceAppUserModelId == source).Take(2).ToArray();
                if (matching.Length == 1) return request.Pinned = matching[0];
            }
        }
        static bool Playing(GlobalSystemMediaTransportControlsSession x) =>
            x.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        // 0) та же сессия, что и в прошлый раз, если всё ещё играет. Иначе, когда играют две вкладки браузера
        //    (музыка и, например, беззвучное видео на другом сайте), Windows то и дело переключает «текущую»,
        //    и трек с текстом прыгал туда-обратно каждые несколько секунд.
        // 1) текущая сессия Windows, если играет; 2) прошлый источник, если играет;
        // 3) любая играющая; 4) прошлый источник на паузе; 5) текущая
        var same = request.Current == null ? null : sessions.FirstOrDefault(x => x.Equals(request.Current));
        if (same != null && Playing(same)) return same;
        var cur = request.Manager.GetCurrentSession();
        if (cur != null && Playing(cur)) return cur;
        var last = sessions.FirstOrDefault(x => x.SourceAppUserModelId == request.LastSource && Playing(x));
        if (last != null) return last;
        var any = sessions.FirstOrDefault(Playing);
        if (any != null) return any;

        // Ничего не играет (пауза). Держимся за ТОТ ЖЕ плеер, что был: иначе у нескольких вкладок одного
        // браузера (Яндекс Музыка и ВКонтакте — обе «Chrome») бралась первая попавшаяся, и кнопка play
        // запускала музыку не там. Та же сессия — по ссылке, а если Windows её пересоздала — по названию трека
        if (same != null) return same;
        var sameApp = sessions.Where(x => x.SourceAppUserModelId == request.LastSource).ToList();
        if (sameApp.Count > 1 && request.LastTitle != null)
        {
            foreach (var x in sameApp)
            {
                try
                {
                    var p = await x.TryGetMediaPropertiesAsync();
                    if (string.Equals(p?.Title?.Trim(), request.LastTitle, StringComparison.Ordinal)) return x;
                }
                catch { }
            }
        }
        return sameApp.FirstOrDefault() ?? cur;
    }
}
