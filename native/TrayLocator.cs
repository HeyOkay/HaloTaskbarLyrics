using System.Runtime.InteropServices;
using RectPx=HaloBattery.Host.Surfaces.NativeSurfaceInterop.RECT;

namespace TaskbarLyrics;

// Read a single cached snapshot on a worker apartment. These are native
// UIAutomationClient interfaces, separate from the fast Start peer cache.
internal static unsafe class TrayLocator
{
    [StructLayout(LayoutKind.Explicit,Size=24)]
    struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal int Number;
        [FieldOffset(8)] internal nint Data;
    }
    static nint Method(nint obj,int slot) => (*(nint**)obj)[slot];
    static void Release(nint obj) { if(obj!=0)((delegate* unmanaged[Stdcall]<nint,uint>)Method(obj,2))(obj); }
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved,uint flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("ole32")] static extern int CoCreateInstance(Guid* cls,nint outer,uint context,Guid* iid,nint* result);
    [DllImport("oleaut32")] static extern int VariantClear(Variant* data);
    [DllImport("oleaut32")] static extern int SafeArrayGetUBound(nint array,uint dim,out int bound);
    [DllImport("oleaut32")] static extern int SafeArrayAccessData(nint array,out nint data);
    [DllImport("oleaut32")] static extern int SafeArrayUnaccessData(nint array);

    internal static TaskbarLayout.Slot[]? ReadTaskbarSlots(nint shell,int top,int height)
    {
        if(Native.WindowsBuild<22000) return [];
        return Read(shell,top,height,false);
    }

    internal static (int Left,int Button)? FindTray()
    {
        var shell=Native.TaskbarHandle();
        if(shell==0) return null;
        var fallback=Native.GetTrayNotifyLeft(shell);
        if(Native.WindowsBuild>=22000 && Native.GetTaskbarRect() is { } bar &&
            Read(shell,bar.Top,bar.Bottom-bar.Top,true) is { Length: >0 } all)
        {
            int leftEdge=all[0].Left;
            int width=all.TakeWhile(r=>r.Left-leftEdge<1.5).Select(r=>r.Right-r.Left)
                .Where(w=>w>=8).DefaultIfEmpty().Min();
            return (leftEdge,width);
        }
        return fallback is int left ? (left,0) : null;
    }

    static TaskbarLayout.Slot[]? Read(nint shell,int top,int height,bool tray)
    {
        if(CoInitializeEx(0,0)<0) return null;
        nint client=0,root=0,condition=0,cache=0,elements=0,frame=0,filter=0,text=0;
        try
        {
            Guid cls=new("ff48dba4-60ef-4201-aa87-54103eef594e"),iid=new("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
            if(CoCreateInstance(&cls,0,1,&iid,&client)<0) return null;
            if(((delegate* unmanaged[Stdcall]<nint,nint,nint*,int>)Method(client,6))(client,shell,&root)<0 || root==0)return null;
            if(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(client,20))(client,&cache)<0 || cache==0)return null;
            if(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(client,21))(client,&condition)<0 || condition==0)return null;
            foreach(int id in new[]{30001,30003,30011,30012,30022})
                if(((delegate* unmanaged[Stdcall]<nint,int,int>)Method(cache,3))(cache,id)<0)return null;
            // Keep our layered child windows out of the Explorer slot scan.
            if(!tray)
            {
                text=Marshal.StringToBSTR("TaskbarFrame");
                var match=(delegate* unmanaged[Stdcall]<nint,int,Variant,nint*,int>)Method(client,23);
                if(match(client,30011,new Variant {Type=8,Data=text},&filter)<0 || filter==0)return null;
                var first=(delegate* unmanaged[Stdcall]<nint,int,nint,nint*,int>)Method(root,5);
                if(first(root,4,filter,&frame)<0 || frame==0)return null;
            }
            nint parent=tray ? root : frame;
            if(((delegate* unmanaged[Stdcall]<nint,int,nint,nint,nint*,int>)Method(parent,8))(parent,4,condition,cache,&elements)<0 || elements==0)return null;
            int count=0;
            if(((delegate* unmanaged[Stdcall]<nint,int*,int>)Method(elements,3))(elements,&count)<0 || count is <1 or >2048)return null;
            List<TaskbarLayout.Slot> slots=[];
            bool valid=tray;
            for(int i=0;i<count;i++)
            {
                nint item=0;
                if(((delegate* unmanaged[Stdcall]<nint,int,nint*,int>)Method(elements,4))(elements,i,&item)<0 || item==0)continue;
                try
                {
                    if(!tray && Property(item,30022,out _)!=0) continue;
                    if(CachedBounds(item) is not { } r) continue;
                    if(!tray && (r.Width<8 || r.Height<8 || r.Bottom<=top || r.Top>=top+height)) continue;
                    Property(item,30012,out var name);
                    if(tray)
                    {
                        if(!name.StartsWith("SystemTray",StringComparison.OrdinalIgnoreCase) ||
                            r.Width<=0 || r.Height<=0 || r.Top<top-1 || r.Bottom>top+height+1 ||
                            r.Left<0 || r.Right>GetSystemMetrics(0)+1)continue;
                    }
                    else
                    {
                        Property(item,30011,out var id);
                        if(id=="StartButton"){valid=true;continue;}
                        if(Property(item,30003,out _) is not (50000 or 50002 or 50004 or 50031) && !Special(id) && !Special(name)) continue;
                    }
                    slots.Add(new(r.Left,r.Right));
                }
                finally{Release(item);}
            }
            return valid ? slots.OrderBy(s=>s.Left).ThenBy(s=>s.Right).ToArray() : null;
        }
        finally
        {
            Release(elements);Release(frame);Release(filter);Release(condition);Release(cache);Release(root);Release(client);
            if(text!=0)Marshal.FreeBSTR(text);
            CoUninitialize();
        }
    }

    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    static RectPx? CachedBounds(nint item)
    {
        Variant value=default;
        if(((delegate* unmanaged[Stdcall]<nint,int,Variant*,int>)Method(item,12))(item,30001,&value)<0)return null;
        try
        {
            if(value.Type!=0x2005 || value.Data==0 || SafeArrayGetUBound(value.Data,1,out int high)<0 ||
                high!=3 || SafeArrayAccessData(value.Data,out nint data)<0)return null;
            try
            {
                var p=(double*)data;
                return new((int)Math.Floor(p[0]),(int)Math.Floor(p[1]),
                    (int)Math.Ceiling(p[0]+p[2]),(int)Math.Ceiling(p[1]+p[3]));
            }
            finally { SafeArrayUnaccessData(value.Data); }
        }
        finally{VariantClear(&value);}
    }

    static bool Special(string value) => value.Contains("Widget",StringComparison.OrdinalIgnoreCase)
        ||value.Contains("AugmentedEntry",StringComparison.OrdinalIgnoreCase)||value.Contains("NewsAndInterests",StringComparison.OrdinalIgnoreCase);
    static int Property(nint item,int id,out string text)
    {
        text="";
        Variant value=default;
        if(((delegate* unmanaged[Stdcall]<nint,int,Variant*,int>)Method(item,12))(item,id,&value)<0)return 0;
        try
        {
            if(value.Type==8 && value.Data!=0)text=Marshal.PtrToStringBSTR(value.Data);
            return value.Type switch { 3=>value.Number,11=>(short)value.Number,_=>0 };
        }
        finally{VariantClear(&value);}
    }
}
