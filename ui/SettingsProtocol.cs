using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace TaskbarLyrics;

public record SettingsCommand(string Id = "", int Step = 0, bool? Desired = null, string? Font = null);
public record SettingValue(string Title, bool Checked, string? Value);
public record SettingsSnapshot(string Language, string Version, Dictionary<string, SettingValue> Items, string? Error = null);

[JsonSerializable(typeof(SettingsSnapshot))]
[JsonSerializable(typeof(SettingsCommand))]
public partial class SettingsProtocol : JsonSerializerContext
{
    // One writer per direction. Limit frames before allocating a payload.
    public static async Task<T> ReadAsync<T>(Stream stream, JsonTypeInfo<T> type, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (size is < 1 or > 65536) throw new InvalidDataException();
        var data = new byte[size];
        await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize(data, type) ?? throw new InvalidDataException();
    }

    public static async Task WriteAsync<T>(Stream stream, T value, JsonTypeInfo<T> type, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, type);
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, data.Length);
        await stream.WriteAsync(prefix, token);
        await stream.WriteAsync(data, token);
    }
}
