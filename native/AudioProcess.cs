using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace TaskbarLyrics;

[GeneratedComInterface, Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
internal partial interface IAudioActivationHandler
{
    [PreserveSig] int ActivateCompleted(nint operation);
}

// The completion may arrive on any MTA thread. MMDevice checks for agility.
[GeneratedComInterface, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
internal partial interface IAudioAgile { }

[GeneratedComClass]
internal sealed partial class AudioActivationHandler : IAudioActivationHandler, IAudioAgile
{
    internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int ActivateCompleted(nint operation)
    {
        Ready.TrySetResult();
        return 0;
    }
}

internal sealed unsafe partial class SoundMeter
{
    // SMTC exposes the app ID but not the process. Only accept a unique
    // matching active render process. An audio process can serve multiple
    // tabs; Windows process loopback cannot split those tabs apart.
    static int FindAudioProcess(nint device, string app, out nint session)
    {
        session = 0;
        nint manager = 0, sessions = 0, match = 0;
        try
        {
            Guid iid = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"); // IAudioSessionManager2
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,uint,nint,nint*,int>)Method(device,3))(device,&iid,23,0,&manager));
            Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(manager,5))(manager,&sessions));
            int count = 0, found = 0;
            Check(((delegate* unmanaged[Stdcall]<nint,int*,int>)Method(sessions,3))(sessions,&count));
            Guid control = new("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"); // IAudioSessionControl2
            for (int i = 0; i < count; i++)
            {
                nint item = 0, details = 0;
                try
                {
                    if (((delegate* unmanaged[Stdcall]<nint,int,nint*,int>)Method(sessions,4))(sessions,i,&item)<0 ||
                        item == 0 || !Active(item)) continue;
                    if (((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Method(item,0))(item,&control,&details)<0) continue;
                    int pid = 0;
                    if (((delegate* unmanaged[Stdcall]<nint,int*,int>)Method(details,14))(details,&pid)<0 ||
                        pid <= 0 || pid == found || !MatchesProcess(pid, app)) continue;
                    if (found != 0) return 0;
                    found = pid;
                    match = item;
                    item = 0;
                }
                finally { Release(details); Release(item); }
            }
            session = match;
            match = 0;
            return found;
        }
        finally { Release(match); Release(sessions); Release(manager); }
    }

    static bool Active(nint session)
    {
        int state = 0;
        return ((delegate* unmanaged[Stdcall]<nint,int*,int>)Method(session,3))(session,&state) >= 0 && state == 1;
    }

    static bool MatchesProcess(int pid, string app)
    {
        nint process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return false;
        try
        {
            char* buffer = stackalloc char[1024];
            int length = 1024;
            if (GetApplicationUserModelId(process, ref length, buffer) == 0 &&
                app.Equals(new string(buffer), StringComparison.OrdinalIgnoreCase)) return true;
            length = 1024;
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref length)) return false;
            var exe = Path.GetFileNameWithoutExtension(new ReadOnlySpan<char>(buffer, length));
            var id = app.AsSpan();
            if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
            return id.Equals(exe, StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseHandle(process); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal int Rate, BytesPerSecond;
        internal ushort BlockAlign, BitsPerSample, Extra;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct ActivationBlob
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal int Length;
        [FieldOffset(16)] internal nint Data;
    }

    static nint ActivateProcess(int pid)
    {
        var handler = new AudioActivationHandler();
        var callback = ComInterfaceMarshaller<IAudioActivationHandler>.ConvertToUnmanaged(handler);
        nint operation = 0, unknown = 0, client = 0;
        try
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS: process loopback, target PID, include children.
            int* parameters = stackalloc int[] { 1, pid, 0 };
            var blob = new ActivationBlob { Type = 65, Length = 3 * sizeof(int), Data = (nint)parameters };
            Guid iid = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", &iid, &blob, (nint)callback, &operation));
            if (!handler.Ready.Task.Wait(750)) throw new TimeoutException();
            int hr = 0;
            Check(((delegate* unmanaged[Stdcall]<nint,int*,nint*,int>)Method(operation,3))(operation,&hr,&unknown));
            Check(hr);
            if (unknown == 0) throw new InvalidOperationException("No audio client");
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Method(unknown,0))(unknown,&iid,&client));
            return client;
        }
        finally
        {
            Release(unknown); Release(operation);
            ComInterfaceMarshaller<IAudioActivationHandler>.Free(callback);
        }
    }

    [DllImport("mmdevapi", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string path, Guid* iid, ActivationBlob* parameters, nint callback, nint* operation);
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(nint process);
    [DllImport("kernel32")] static extern int GetApplicationUserModelId(nint process, ref int length, char* buffer);
    [DllImport("kernel32", ExactSpelling = true)] static extern bool QueryFullProcessImageNameW(nint process, int flags, char* buffer, ref int length);
}
