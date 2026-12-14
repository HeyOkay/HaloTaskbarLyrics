using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TaskbarLyrics;

// Import timed files at line granularity. The existing LRC timeline is
// shared by the taskbar, the flyout, seeking and per-track offsets.
internal static class TimedLyrics
{
    readonly record struct Cue(int Start, int? End, string Text);
    const int Limit = 1000 * 60 * 1000; // LrcParser accepts up to 999 minutes.
    static readonly Regex Markup = new(@"</?[a-zA-Z0-9][^<>]*>|{\\[^}]*}", RegexOptions.NonBacktracking);
    static readonly Regex Space = new(@"\s+");
    static readonly Regex Clock = new(@"^(?:(?<h>[0-9]{1,2}):)?(?<m>[0-9]{1,3}):(?<s>[0-5]?[0-9])(?:[.,](?<f>[0-9]{1,9}))?$");

    internal static string? ToLrc(string text, string extension)
    {
        var cues = extension.Equals(".ttml", StringComparison.OrdinalIgnoreCase)
            ? Ttml(text) : Subtitles(text);
        var ordered = cues.Where(c => c.Text.Length != 0 && (c.End is null || c.End > c.Start))
            .GroupBy(c => c.Start).OrderBy(g => g.Key).ToArray();
        if (ordered.Length == 0) return null;
        var result = new StringBuilder();
        for (int i = 0; i < ordered.Length; i++)
        {
            var group = ordered[i];
            Stamp(group.Key);
            result.AppendLine(DisplayText.Hyphens(string.Join(" ", group.Select(c => c.Text).Distinct())));
            // Avoid an extra music-note row for every short subtitle gap.
            if (group.Max(c => c.End) is int end && (i + 1 == ordered.Length || ordered[i + 1].Key - end >= 2000))
            {
                Stamp(end);
                result.AppendLine();
            }
        }
        return result.ToString();

        void Stamp(int ms) => result.Append(CultureInfo.InvariantCulture,
            $"[{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}]");
    }

    static IEnumerable<Cue> Subtitles(string input)
    {
        using var reader = new StringReader(input);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line is "STYLE" or "REGION" or "NOTE" || line.StartsWith("NOTE ", StringComparison.Ordinal))
            {
                while (!string.IsNullOrWhiteSpace(reader.ReadLine())) { }
                continue;
            }
            int arrow = line.IndexOf("-->", StringComparison.Ordinal);
            if (arrow < 0 || Time(line[..arrow]) is not int begin) continue;
            string tail = line[(arrow + 3)..].Trim();
            int settings = tail.AsSpan().IndexOfAny(' ', '\t');
            if (Time(settings < 0 ? tail : tail[..settings]) is not int end) continue;
            var body = new StringBuilder();
            while (reader.ReadLine() is { } part && !string.IsNullOrWhiteSpace(part))
                body.Append(part).Append(' ');
            string plain = WebUtility.HtmlDecode(Markup.Replace(body.ToString(), ""));
            yield return new Cue(begin, end, Space.Replace(plain, " ").Trim());
        }
    }

    static IEnumerable<Cue> Ttml(string input)
    {
        using var reader = XmlReader.Create(new StringReader(input), new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 4 * 1024 * 1024
        });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        foreach (var p in document.Descendants().Where(e => e.Name.LocalName == "p"))
        {
            int? begin = Time((string?)p.Attribute("begin"));
            int? end = Time((string?)p.Attribute("end"));
            int? lastSpan = null;
            // Apple Music syllable spans can carry the only timing data.
            var body = new StringBuilder();
            foreach (var node in p.DescendantNodes())
            {
                if (node is XText value) body.Append(value.Value);
                else if (node is XElement e)
                {
                    if (e.Name.LocalName == "br") body.Append(' ');
                    if (e.Name.LocalName != "span") continue;
                    begin ??= Time((string?)e.Attribute("begin"));
                    if (end == null && Time((string?)e.Attribute("end")) is int stop)
                        lastSpan = Math.Max(lastSpan ?? 0, stop);
                }
            }
            if (begin is not int start) continue;
            if (end == null)
                end = Time((string?)p.Attribute("dur")) is int dur && start + dur < Limit ? start + dur : lastSpan;
            yield return new Cue(start, end, Space.Replace(body.ToString(), " ").Trim());
        }
    }

    static int? Time(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.EndsWith('s'))
        {
            bool ms = value.EndsWith("ms", StringComparison.Ordinal);
            var number = value.AsSpan(0, value.Length - (ms ? 2 : 1));
            if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var offset)) return null;
            double result = Math.Round(ms ? offset : offset * 1000);
            return result is >= 0 and < Limit ? (int)result : null;
        }
        var m = Clock.Match(value);
        if (!m.Success) return null;
        int Part(string name) => m.Groups[name].Success
            ? int.Parse(m.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
        int minutes = Part("m");
        if (m.Groups["h"].Success && minutes >= 60) return null;
        int fraction = int.Parse(m.Groups["f"].Value.PadRight(3, '0').AsSpan(0, 3), CultureInfo.InvariantCulture);
        int total = ((Part("h") * 60 + minutes) * 60 + Part("s")) * 1000 + fraction;
        return total < Limit ? total : null;
    }
}
