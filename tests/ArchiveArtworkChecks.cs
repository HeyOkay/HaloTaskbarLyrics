using System.Text.Json;
using TaskbarLyrics;

internal static class ArchiveArtworkChecks
{
    internal static void Run()
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new Exception("Archive artwork: " + message);
        }
        var song = new TrackInfo("Artist", "Song", "Studio", TimeSpan.FromMinutes(3), "Test");
        Check(ArchiveArtwork.Eligible(song), "music");
        Check(!ArchiveArtwork.Eligible(song with { Video = true }) &&
            !ArchiveArtwork.Eligible(song with { Duration = TimeSpan.Zero }) &&
            !ArchiveArtwork.Eligible(song with { Title = "https://example.net/video" }) &&
            !ArchiveArtwork.Eligible(song with { Artist = "" }), "invalid metadata");
        foreach (var host in new[] { "https://coverartarchive.org", "https://archive.org", "https://ia801.us.archive.org" })
            Check(ArchiveArtwork.Trusted(new Uri(host)), "trusted redirect");
        foreach (var host in new[] { "http://archive.org", "https://archive.org:444", "https://archive.org.example.net",
            "https://archive.org@evil.test", "https://user@archive.org", "https://evilarchive.org" })
            Check(!ArchiveArtwork.Trusted(new Uri(host)), "foreign redirect");

        const string data = """
            {"recordings":[{"title":"Song","length":179000,"artist-credit":[{"name":"Artist"}],"releases":[
                {"status":"Official","release-group":{"id":"11111111-1111-1111-1111-111111111111","title":"Single","primary-type":"Single"}},
                {"status":"Official","release-group":{"id":"22222222-2222-2222-2222-222222222222","title":"Studio","primary-type":"Album"}}]}]}
            """;
        static Guid? Choose(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return ArchiveArtwork.Pick(doc.RootElement, TrackNormalizer.Clean("Artist", "Song"), "Studio", 180000);
        }
        Check(Choose(data) == Guid.Parse("22222222-2222-2222-2222-222222222222"), "correct release");
        foreach (var malformed in new[] { data.Replace("Song", "Song Two"), data.Replace("Artist", "Other Artist"),
            data.Replace("179000", "231000"), data.Replace("179000", "null"), data.Replace("Official", "Bootleg"),
            data.Replace("179000", "179000,\"video\":true"), data.Replace("\"id\":\"", "\"id\":\"../") })
            Check(Choose(malformed) == null, "wrong or incomplete recording");
        Console.WriteLine("OK archive song, duration, album, redirect and metadata safeguards");
    }
}
