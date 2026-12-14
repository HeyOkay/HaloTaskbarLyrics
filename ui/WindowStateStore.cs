// Window persistence adapted from HaloBattery.Settings (773f808).
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarLyrics.Preferences;

// Size in DIP, position in physical virtual-desktop pixels. Keep fractional
// DIP so that a one-pixel resize at 150% also survives a full round trip.
internal sealed record SettingsWindowState(double Width=790.4, double Height=684.8,
    bool RailExpanded=false, int? X=null, int? Y=null, int Dpi=96, string Monitor="",
    bool Maximized=false)
{
    internal bool IsValid => Width is >= 320 and <= 16384 && Height is >= 240 and <= 16384 &&
        X.HasValue == Y.HasValue && X is null or >= -1000000 and <= 1000000 &&
        Y is null or >= -1000000 and <= 1000000 && Dpi is >= 48 and <= 768 &&
        Monitor is { Length: <=128 } && !Monitor.Any(char.IsControl);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SettingsWindowState))]
internal partial class WindowStateJson : JsonSerializerContext { }

internal sealed class WindowStateStore(string directory)
{
    readonly string file = Path.Combine(directory,"settings-window.json");
    readonly SemaphoreSlim writer = new(1,1);
    public static WindowStateStore ForProfile()
    {
#if NATIVE_LYRICS_UI
        string host = AppContext.BaseDirectory;
#else
        string host = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
#endif
        return new(File.Exists(Path.Combine(host,"portable.flag"))
            ? Path.Combine(host,"Profile")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HaloTaskbarLyrics"));
    }

    public SettingsWindowState Load()
    {
        try
        {
            if (new FileInfo(file) is { Exists:true, Length: <= 16384 } &&
                JsonSerializer.Deserialize(File.ReadAllBytes(file), WindowStateJson.Default.SettingsWindowState)
                    is { IsValid:true } saved) return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public async Task SaveAsync(SettingsWindowState next)
    {
        if (!next.IsValid) return;
        await writer.WaitAsync().ConfigureAwait(false);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(next,
                WindowStateJson.Default.SettingsWindowState)).ConfigureAwait(false);
            File.Move(temporary, file, overwrite:true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            writer.Release();
        }
    }
}
