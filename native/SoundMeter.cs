using System.Runtime.InteropServices;

namespace TaskbarLyrics;

// Read the shared render mix through the WASAPI loopback interface on a
// dedicated MTA. Only the smoothed bass level crosses to the window thread.
internal sealed unsafe partial class SoundMeter : IDisposable
{
    readonly AutoResetEvent changed = new(false);
    readonly Thread worker;
    volatile bool enabled, closing;
    readonly BassLevel bass = new();
    internal float Level => enabled ? bass.Read(DateTime.UtcNow.Ticks) : 0;

    internal SoundMeter()
    {
        worker=new Thread(Run){ IsBackground=true, Name="Lyrics audio" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    internal void Enable(bool value)
    {
        if(enabled==value || closing) return;
        enabled=value;
        changed.Set();
    }

    void Run()
    {
        int hr=CoInitializeEx(0,0);
        try
        {
            while(!closing)
            {
                if(!enabled) { changed.WaitOne(); continue; }
                try { Capture(); }
                catch(Exception e)
                {
                    Diag.Write("WASAPI: "+e.Message);
                    if(enabled && !closing)changed.WaitOne(1200);
                }
            }
        }
        finally { if(hr>=0)CoUninitialize(); }
    }

    static nint Method(nint obj,int slot) => (*(nint**)obj)[slot];
    static void Check(int hr) { if(hr<0) throw new COMException($"Audio endpoint error 0x{hr:X8}",hr); }
    static void Release(nint obj) { if(obj!=0)((delegate* unmanaged[Stdcall]<nint,uint>)Method(obj,2))(obj); }

    void Capture()
    {
        nint enumerator=0, device=0, client=0, capture=0, format=0;
        bool started=false;
        try
        {
            Guid cls=new("BCDE0395-E52F-467C-8E3D-C4579291692E");
            Guid iid=new("A95664D2-9614-4F35-A746-DE8DB63617E6");
            Check(CoCreateInstance(&cls,0,1,&iid,&enumerator));
            Check(((delegate* unmanaged[Stdcall]<nint,int,int,nint*,int>)Method(enumerator,4))(enumerator,0,1,&device));
            iid=new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,uint,nint,nint*,int>)Method(device,3))(device,&iid,23,0,&client));
            Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(client,8))(client,&format));
            ushort* fmt=(ushort*)format;
            int channels=fmt[1], stride=fmt[6], bits=fmt[7];
            int tag=fmt[0]==0xfffe && fmt[8]>=22 ? fmt[12] : fmt[0];
            int sampleRate = ((int*)format)[1];
            if(sampleRate<1 || channels<1 || stride<channels*(bits/8) || !(tag==3 && bits==32 || tag==1 && bits is 16 or 24 or 32))
                throw new NotSupportedException($"Format {tag} {channels}ch {bits}bit");
            // Shared-mode loopback, 100 ms buffer. No device gain changes.
            Check(((delegate* unmanaged[Stdcall]<nint,int,uint,long,long,nint,nint,int>)Method(client,3))(client,0,0x20000,1000000,0,format,0));
            int bufferFrames = 0;
            Check(((delegate* unmanaged[Stdcall]<nint,int*,int>)Method(client,4))(client,&bufferFrames));
            int waitMs = bass.BeginStream(sampleRate, bufferFrames);
            iid=new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,nint*,int>)Method(client,14))(client,&iid,&capture));
            Check(((delegate* unmanaged[Stdcall]<nint,int>)Method(client,10))(client));
            started=true;
            while(enabled && !closing)
            {
                if (changed.WaitOne(waitMs) || !enabled || closing) continue;
                while (enabled && !closing)
                {
                    int count = 0;
                    uint flags = 0;
                    byte* data = null;
                    Check(((delegate* unmanaged[Stdcall]<nint,byte**,int*,uint*,ulong*,ulong*,int>)Method(capture,3))(capture,&data,&count,&flags,null,null));
                    if (count == 0) break;
                    try
                    {
                        if (bass.PendingFrames + count > bufferFrames) bass.Publish(DateTime.UtcNow.Ticks);
                        bass.Append((flags & 2) != 0 ? null : data, count, channels, stride, bits, tag == 3);
                    }
                    finally
                    {
                        Check(((delegate* unmanaged[Stdcall]<nint,int,int>)Method(capture,4))(capture,count));
                    }
                }
                bass.Publish(DateTime.UtcNow.Ticks);
            }
        }
        finally
        {
            if(started)((delegate* unmanaged[Stdcall]<nint,int>)Method(client,11))(client);
            if(format!=0)Marshal.FreeCoTaskMem(format);
            Release(capture);Release(client);Release(device);Release(enumerator);
        }
    }

    public void Dispose()
    {
        closing=true;
        changed.Set();
        if(worker.Join(1000))changed.Dispose();
    }

    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("ole32")] static extern int CoCreateInstance(Guid* cls,nint outer,uint context,Guid* iid,nint* result);
}
