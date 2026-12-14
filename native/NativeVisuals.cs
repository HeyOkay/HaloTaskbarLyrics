using Microsoft.Win32;
using SkiaSharp;

namespace TaskbarLyrics;

internal static class Theme
{
    internal static bool IsLight { get; private set; }
    internal static bool TaskbarLight { get; private set; }
    internal static SKColor Accent { get; private set; }
    internal static SKColor RawAccent { get; private set; }
    static Windows.UI.ViewManagement.UISettings? colors;
    internal static event Action? AccentChanged;
    static void OnColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args)
        => AccentChanged?.Invoke();

    static SKColor RegistryAccent()
    {
        foreach (var (path, name) in new[] {
            (@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent","AccentColorMenu"),
            (@"Software\Microsoft\Windows\DWM","AccentColor") })
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            if (key?.GetValue(name) is int c) return new((byte)c,(byte)(c>>8),(byte)(c>>16));
        }
        return new(0,120,212);
    }
    internal static bool Refresh(ThemeMode mode)
    {
        bool apps = mode!=ThemeMode.Dark, bar = mode==ThemeMode.Light;
        var accent = new SKColor(0,120,212);
        try
        {
            if(mode==ThemeMode.System)
            {
                using var settings=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                apps=settings?.GetValue("AppsUseLightTheme") is not 0;
                bar=settings?.GetValue("SystemUsesLightTheme") is 1;
            }
            if (colors == null)
            {
                colors = new();
                colors.ColorValuesChanged += OnColorValuesChanged;
            }
            var value=colors.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            accent = value.A!=0 ? new(value.R,value.G,value.B) : RegistryAccent();
        }
        catch(Exception ex)
        {
            Diag.Write("Theme: "+ex.Message);
            try { accent=RegistryAccent(); } catch (UnauthorizedAccessException) { }
        }
        RawAccent=accent;
        if(!bar) accent=new((byte)(accent.Red*.55+255*.45),(byte)(accent.Green*.55+255*.45),(byte)(accent.Blue*.55+255*.45));
        bool changed=IsLight!=apps || TaskbarLight!=bar || Accent!=accent;
        IsLight=apps; TaskbarLight=bar; Accent=accent;
        return changed;
    }
}

internal static class NativeFonts
{
    static readonly Dictionary<(string,bool),SKTypeface> faces=[];
    internal static SKTypeface Resolve(string? fontKey,bool bold)
    {
        string family=string.IsNullOrWhiteSpace(fontKey) ? "Segoe UI Variable Display" : fontKey;
        if(faces.TryGetValue((family,bold),out var cached))return cached;
        SKTypeface? selected=null;
        string? selectedFile=null;
        if(family.StartsWith("user:",StringComparison.Ordinal))
        {
            int best=int.MaxValue;
            foreach(var entry in NativeFontFiles.Families())
            {
                if(!string.Equals(entry.Name,family[5..],StringComparison.OrdinalIgnoreCase))continue;
                var face=SKTypeface.FromFile(entry.File,entry.Index);
                if(face==null) continue;
                int distance=bold && face.FontWeight==600 ? 0 :
                    bold && face.FontWeight==700 ? 1 : 2+Math.Abs(face.FontWeight-400);
                if (face.FontSlant!=SKFontStyleSlant.Upright) distance+=1000;
                if(distance>=best){face.Dispose();continue;}
                selected?.Dispose(); selected=face; best=distance;
                selectedFile=entry.File;
                if(best==0)break;
            }
        }
        if (selected!=null && selectedFile!=null)
            HaloBattery.Host.Surfaces.NativeSurfaceText.RegisterSource(selected,selectedFile);
        selected ??= Match(family,bold) ?? Match("Segoe UI",bold) ?? SKTypeface.Default;
        return faces[(family,bold)]=selected;
    }

    static SKTypeface? Match(string family, bool bold)
    {
        if (bold)
        {
            using var style = new SKFontStyle(SKFontStyleWeight.SemiBold,SKFontStyleWidth.Normal,SKFontStyleSlant.Upright);
            var face=SKFontManager.Default.MatchFamily(family,style);
            if (face?.FontWeight is 600 or 700) return face;
            face?.Dispose();
            face=SKFontManager.Default.MatchFamily(family,SKFontStyle.Bold);
            if (face?.FontWeight is 600 or 700) return face;
            face?.Dispose();
        }
        return SKFontManager.Default.MatchFamily(family,SKFontStyle.Normal);
    }
}
