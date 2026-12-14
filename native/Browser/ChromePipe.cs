using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TaskbarLyrics;

// Chrome launches the same executable with redirected binary handles. That
// short-lived process only copies framed messages to the resident widget.
internal sealed partial class ChromePipe : IDisposable
{
    const string Origin = "chrome-extension://icdihladhgepjohajheopbdkkdinkfgl/";
    const int MaxFrame = 256 * 1024;
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    static readonly string Name = PipeName();

    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern uint GetFileType(nint handle);

    static string PipeName()
    {
        using var self = Process.GetCurrentProcess();
        var path = Encoding.UTF8.GetBytes(Environment.ProcessPath!.ToUpperInvariant());
        return $"HaloTaskbarLyrics.Chrome.{self.SessionId}.{Convert.ToHexString(SHA256.HashData(path), 0, 12)}";
    }

    static bool IsPeer(int pid)
    {
        using var other = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        return self.SessionId == other.SessionId && Environment.ProcessPath is string path &&
            string.Equals(other.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase);
    }

    static async Task<byte[]> ReadFrameAsync(Stream source, byte[] header, CancellationToken token)
    {
        await source.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MaxFrame) throw new InvalidDataException();
        var body = new byte[size];
        await source.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return body;
    }

    static async Task ForwardAsync(Stream source, Stream destination)
    {
        var header = new byte[4];
        while (true)
        {
            byte[] body = await ReadFrameAsync(source, header, default).ConfigureAwait(false);
            await destination.WriteAsync(header).ConfigureAwait(false);
            await destination.WriteAsync(body).ConfigureAwait(false);
            await destination.FlushAsync().ConfigureAwait(false);
        }
    }

    static FileStream Redirected(int id, FileAccess access)
    {
        nint handle = GetStdHandle(id);
        if (GetFileType(handle) != 3 /* FILE_TYPE_PIPE */) throw new IOException();
        return new FileStream(new SafeFileHandle(handle, ownsHandle: false), access, bufferSize: 1, isAsync: false);
    }

    internal static bool IsRelay(string[] args) => args.Length != 0 && args[0] == Origin;

    internal static int Relay()
    {
        try
        {
            // Read the inherited handles directly. The WinExe has no console
            // and must never perform codepage or newline conversion.
            var input = Redirected(-10, FileAccess.Read);
            var output = Redirected(-11, FileAccess.Write);
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, Options,
                TokenImpersonationLevel.Identification);
            pipe.Connect(1200);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) || !IsPeer(pid)) return 1;
            // Either endpoint can go away first. Waiting for both would keep
            // the executable locked on an idle Chrome stdin after widget exit.
            Task.WhenAny(ForwardAsync(input, pipe), ForwardAsync(pipe, output))
                .GetAwaiter().GetResult().GetAwaiter().GetResult();
            return 0;
        }
        catch (EndOfStreamException) { return 0; }
        catch (Exception) { return 1; }
    }

    sealed class Client(NamedPipeServerStream stream)
    {
        internal readonly NamedPipeServerStream Pipe = stream;
        internal readonly SemaphoreSlim Writer = new(1, 1);
    }

    readonly Action<long, byte[]?> onMessage;
    readonly ConcurrentDictionary<long, Client> clients = new();
    readonly CancellationTokenSource stop = new();
    long sequence;

    internal ChromePipe(Action<long, byte[]?> onMessage)
    {
        this.onMessage = onMessage;
        _ = Task.Run(() => ListenAsync(stop.Token));
    }

    async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? listener = null;
            try
            {
                listener = new NamedPipeServerStream(Name, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, Options);
                await listener.WaitForConnectionAsync(token).ConfigureAwait(false);
                _ = ReceiveAsync(listener, token);
                listener = null; // ReceiveAsync owns the connected instance.
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                await Task.Delay(2000).ConfigureAwait(false);
            }
            finally { listener?.Dispose(); }
        }
    }

    async Task ReceiveAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        long id = ++sequence;
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) || !IsPeer(pid)) return;
            clients[id] = new Client(pipe);
            var header = new byte[4];
            while (!token.IsCancellationRequested)
            {
                var data = await ReadFrameAsync(pipe, header, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested) onMessage(id, data);
            }
        }
        catch (Exception) { /* An interrupted or malformed frame ends just this profile. */ }
        finally
        {
            pipe.Dispose();
            if (clients.TryRemove(id, out _)) onMessage(id, null);
        }
    }

    internal async Task<bool> SendAsync(long connection, byte[] data)
    {
        if (data.Length is <= 0 or > MaxFrame || stop.IsCancellationRequested ||
            !clients.TryGetValue(connection, out var client)) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await client.Writer.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                var frame = new byte[data.Length + 4];
                BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
                data.CopyTo(frame, 4);
                await client.Pipe.WriteAsync(frame, timeout.Token).ConfigureAwait(false);
                return true;
            }
            finally { client.Writer.Release(); }
        }
        catch (Exception)
        {
            // A partial frame cannot be followed by another command.
            client.Pipe.Dispose();
            return false;
        }
    }

    public void Dispose() => stop.Cancel();
}
