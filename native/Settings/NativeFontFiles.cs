using System.Buffers.Binary;
using HaloBattery.Host.Surfaces;
using SkiaSharp;
using TaskbarLyrics.Preferences;

namespace TaskbarLyrics;

// Keep custom font names and the private fonts directory compatible with
// existing profiles. Nothing is registered in the Windows font collection.
internal sealed class NativeFontFiles : IFontCatalog
{
    static string Folder => Path.Combine(Settings.AppDir, "fonts");
    public string DirectoryPath => Folder;
    public IEnumerable<string> SystemFonts() => SKFontManager.Default.FontFamilies;
    public IEnumerable<string> UserFonts() => Families().Select(face => face.Name);

    // WinUI cannot load an arbitrary unpackaged profile font via ms-appx.
    // Use the taskbar's resolver and shaper for both private and system faces.
    public byte[] Preview(string font, bool bold, bool dark, int width, int height, string? label = null)
    {
        var face = NativeFonts.Resolve(font.Length == 0 ? null : font, bold);
        var text = label ?? L.S("preview");
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = dark ? SKColors.White : SKColors.Black, IsAntialias = true };
        float size = label == null ? 40 : 32;
        float advance = NativeSurfaceText.Measure(text, face, size);
        if (advance > width - 8) size *= (width - 8) / advance;
        NativeSurfaceText.DrawBlob(canvas, text, face, size, 4, height * .5f + size * .32f, paint);
        return bitmap.Bytes;
    }

    static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc";

    internal static IEnumerable<(string File, int Index, string Name)> Families()
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(Folder).Where(Supported))
        {
            List<(int Index, string Name)> faces;
            try { faces = ReadFaces(file); }
            catch (Exception ex) { Diag.Write($"Skipping font {file}: {ex.Message}"); continue; }
            foreach (var face in faces) yield return (file, face.Index, face.Name);
        }
    }

    static List<(int Index, string Name)> ReadFaces(string file)
    {
        // A TTC may contain multiple families and multiple weights per family.
        Span<byte> header = stackalloc byte[12];
        using var stream = File.OpenRead(file);
        stream.ReadExactly(header);
        int count = header[..4].SequenceEqual("ttcf"u8) ? BinaryPrimitives.ReadInt32BigEndian(header[8..]) : 1;
        if (count is < 1 or > 1024 || count > stream.Length / 4) throw new InvalidDataException(L.S("errNotFont"));
        var result = new List<(int, string)>();
        for (int index = 0; index < count; index++)
        {
            using var face = SKTypeface.FromFile(file, index);
            if (face?.FamilyName is { Length: > 0 } name) result.Add((index, name));
        }
        return result;
    }

    public string Import(string path)
    {
        if (!Supported(path)) throw new InvalidDataException(L.S("errNotFont"));
        var faces = ReadFaces(path);
        if (faces.Count == 0) throw new InvalidDataException(L.S("errNoFamilies"));
        Directory.CreateDirectory(Folder);
        var destination = Path.Combine(Folder, Path.GetFileName(path));
        if (!Path.GetFullPath(path).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(destination))
            {
                if (ReadFaces(destination).SequenceEqual(faces)) return faces[0].Name;
                destination = Path.Combine(Folder, $"{Guid.NewGuid():N}{Path.GetExtension(path)}");
            }
            File.Copy(path, destination);
        }
        return faces[0].Name;
    }
}
