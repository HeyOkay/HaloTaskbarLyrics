using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace TaskbarLyrics;

// Use the test process's own pipe, never the running widget or an account.
internal sealed partial class ChromePipe
{
    internal static async Task CheckLikesAsync()
    {
        using var limit = new CancellationTokenSource(6000);
        using var changes = new SemaphoreSlim(0);
        using var tabs = new ChromeTabs(() => changes.Release());
        using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut, Options);
        await client.ConnectAsync(limit.Token);
        var id = Guid.NewGuid();

        async Task Write(string data)
        {
            byte[] body = Encoding.UTF8.GetBytes(data);
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
            await client.WriteAsync(header, limit.Token);
            await client.WriteAsync(body, limit.Token);
        }
        async Task State(bool liked, string key)
        {
            await Write(JsonSerializer.Serialize(new { type = "state", id, title = "Song", site = "vk.com", liked, likeKey = key }));
            await changes.WaitAsync(limit.Token);
        }
        async Task Change(string action, bool liked)
        {
            var tab = tabs.Read().Single().Track.Tab!.Value;
            var sending = tabs.SendAsync(tab, action, 0, "test-1");
            using var frame = JsonDocument.Parse(await ReadFrameAsync(client, new byte[4], limit.Token));
            var cmd = frame.RootElement;
            if (cmd.GetProperty("action").GetString() != action || cmd.GetProperty("likeKey").GetString() != "test-1" ||
                cmd.GetProperty("id").GetGuid() != id) throw new Exception("Wrong like target");
            await State(liked, "test-1");
            await Write(JsonSerializer.Serialize(new { type = "result", id, request = cmd.GetProperty("request").GetInt32(), ok = true }));
            if (!await sending || tabs.Read().Single().Like?.Liked != liked ||
                await tabs.SendAsync(tab, action, 0, "test-1")) throw new Exception("Like confirmation or duplicate request");
        }
        await State(false, "test-1");
        using var ready = JsonDocument.Parse(await ReadFrameAsync(client, new byte[4], limit.Token));
        if (ready.RootElement.GetProperty("type").GetString() != "ready") throw new Exception("Chrome handshake");
        await Change("like", true);
        await Change("unlike", false);
        await State(false, "test-2");
        if (await tabs.SendAsync(tabs.Read().Single().Track.Tab!.Value, "like", 0, "test-1"))
            throw new Exception("Previous track accepted");
        Console.WriteLine("OK Chrome pipe like/unlike, live state, duplicate and stale command rejection");
    }
}
