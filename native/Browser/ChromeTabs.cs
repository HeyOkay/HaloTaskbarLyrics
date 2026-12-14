using System.Text.Json;

namespace TaskbarLyrics;

internal sealed partial class ChromeTabs : IBrowserTabs, IDisposable
{
    readonly ChromePipe pipe;
    readonly object gate = new();
    readonly Dictionary<BrowserTabId, (MediaSnapshot Snapshot, long At)> tabs = new();
    readonly Dictionary<(BrowserTabId Tab, int Request), TaskCompletionSource<bool>> pending = new();
    readonly Action changed;
    int request;

    internal ChromeTabs(Action changed)
    {
        this.changed = changed;
        pipe = new ChromePipe(Receive);
    }

    public MediaSnapshot[] Read()
    {
        lock (gate)
        {
            if (tabs.Count == 0) return [];
            var now = Environment.TickCount64;
            var result = new MediaSnapshot[tabs.Count];
            int i = 0;
            foreach (var (snapshot, at) in tabs.Values)
            {
                var value = snapshot;
                if (value.Playing && value.HasTimeline)
                {
                    var pos = value.Position + TimeSpan.FromMilliseconds((now - at) * value.Rate);
                    value = value with { Position = pos > value.Track.Duration ? value.Track.Duration : pos };
                }
                result[i++] = value;
            }
            return result;
        }
    }

    internal static MediaSnapshot? Parse(JsonElement e, BrowserTabId id)
    {
        string Text(string name, int max) => e.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String && v.GetString() is { } s && s.Length <= max ? s.Trim() : "";
        double Number(string name, double fallback = 0) => e.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n) ? n : fallback;
        bool Flag(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        var title = Text("title",512);
        var host = Text("site",253);
        if (title.Length == 0 || Uri.CheckHostName(host) != UriHostNameType.Dns) return null;
        var site = MediaSite.Parse("https://" + host)?.Name ?? host;
        if (site == "VK" && !Flag("video")) site = "VK Music";
        var yt = Text("youtube",11);
        bool hasId = (site is "YouTube" or "YouTube Music") && yt.Length == 11 &&
            yt.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        var seconds = Math.Clamp(Number("duration"), 0, 31536000);
        var song = new TrackInfo(Text("artist",256),title,Text("album",256),TimeSpan.FromSeconds(seconds),"Chrome")
        {
            Tab = id, Site = site, YouTubeId = hasId ? yt : null,
            Video = Flag("video") && site != "YouTube Music"
        };
        var key = Text("likeKey",100);
        BrowserLike? like = key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') &&
            e.TryGetProperty("liked", out var liked) && liked.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? new(id, key, liked.GetBoolean()) : null;
        return new MediaSnapshot(song,TimeSpan.FromSeconds(Math.Clamp(Number("position"),0,seconds)),
            Flag("playing"),Math.Clamp(Number("rate",1),.01,16),seconds > 0)
        {
            Like = like,
            Controls = new(Flag("canPlay"),Flag("canPrevious"),Flag("canNext"),seconds > 0 && Flag("canSeek"),
                false,false,null,null)
        };
    }

    void Receive(long profile, byte[]? data)
    {
        if (data == null)
        {
            lock (gate)
            {
                foreach (var key in tabs.Keys.Where(k => k.Profile == profile).ToArray()) Remove(key);
            }
            changed();
            return;
        }
        using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 4 });
        var e = doc.RootElement;
        if (!e.TryGetProperty("id",out var token) || !token.TryGetGuid(out var guid)) return;
        var id = new BrowserTabId(profile,guid);
        switch (e.GetProperty("type").GetString())
        {
            case "state":
                if (Parse(e,id) is not { } state) return;
                bool first;
                lock (gate)
                {
                    first = !tabs.ContainsKey(id);
                    if (first && tabs.Count >= 128) return;
                    tabs[id] = (state,Environment.TickCount64);
                }
                if (first) _ = pipe.SendAsync(profile,"""{"type":"ready"}"""u8.ToArray());
                break;
            case "remove":
                lock (gate) Remove(id);
                break;
            case "result":
                int number = e.GetProperty("request").GetInt32();
                lock (gate)
                    if (pending.TryGetValue((id,number),out var task)) task.TrySetResult(e.GetProperty("ok").GetBoolean());
                return;
            default: return;
        }
        changed();
    }

    void Remove(BrowserTabId id)
    {
        tabs.Remove(id);
        foreach (var (key,task) in pending)
            if (key.Tab == id) task.TrySetResult(false);
    }

    public async Task<bool> SendAsync(BrowserTabId tab, string action, double position, string? likeKey = null)
    {
        int n = Interlocked.Increment(ref request);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (!tabs.TryGetValue(tab, out var current)) return false;
            if (action is "like" or "unlike" &&
                (likeKey == null || current.Snapshot.Like != new BrowserLike(tab, likeKey, action == "unlike"))) return false;
            pending[(tab,n)] = done;
        }
        try
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("type","command");
                json.WriteString("id",tab.Document);
                json.WriteString("action",action);
                if (likeKey != null) json.WriteString("likeKey",likeKey);
                json.WriteNumber("position",position);
                json.WriteNumber("request",n);
                json.WriteEndObject();
            }
            return await pipe.SendAsync(tab.Profile,stream.ToArray()).ConfigureAwait(false) &&
                await done.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally { lock (gate) pending.Remove((tab,n)); }
    }

    public void Dispose() => pipe.Dispose();
}
