namespace TaskbarLyrics;

internal static class SourceCaption
{
    internal static (string Top, string Bottom) Rows(string player, string? site)
    {
        if (!string.IsNullOrWhiteSpace(site)) return (site, player);
        var words = player.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 2 ? (words[0], words[1]) : ("", player);
    }
}

internal readonly record struct PlayerRow(MediaWatcher.Player? Player, bool Nested, int Count, bool Selected)
{
    public bool Group => Count > 0;

    // Keep Windows order within Chrome and place the group at its first session.
    // Titles and even source IDs can be identical for distinct controls.
    internal static PlayerRow[] Build(MediaWatcher.Player[] players, bool expanded)
    {
        static bool Chrome(MediaWatcher.Player p) => p.Source.Contains("chrome", StringComparison.OrdinalIgnoreCase);
        var chrome = players.Where(Chrome).ToArray();
        var rows = new List<PlayerRow>(players.Length + 1);
        bool added = false;
        foreach (var p in players)
        {
            if (!Chrome(p)) rows.Add(new(p, false, 0, p.Selected));
            else if (!added)
            {
                added = true;
                rows.Add(new(null, false, chrome.Length, !expanded && chrome.Any(c => c.Selected)));
                if (expanded)
                    foreach (var child in chrome) rows.Add(new(child, true, 0, child.Selected));
            }
        }
        return rows.ToArray();
    }
}
