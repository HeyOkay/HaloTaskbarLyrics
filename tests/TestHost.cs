namespace TaskbarLyrics;
public sealed record LyricsResult(string? Synced, string? Plain, bool Instrumental, string Source = "LRCLIB");
internal static class Theme { public static bool IsLight => true; }
internal static class Diag { public static bool Enabled => false; public static void Write(string message) { } }
internal static class App { public static void Log(string message) => throw new Exception(message); }
