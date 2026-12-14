namespace TaskbarLyrics;

internal struct SourceCaption
{
    string? playerName, service;
    int selection;
    double until;

    internal readonly bool Expired(double now) => until > 0 && now >= until;

    // SMTC can report the new title a few frames before Chrome identifies
    // the site. Hold only the display text, never an old URL or controller.
    internal (string Top, string Bottom) Resolve(string player, string? site, int version, double now)
    {
        if (site == null && service != null && player == playerName && version == selection)
        {
            if (until == 0) until = now + .4;
            if (now < until) return (service, player);
        }
        playerName = player;
        service = site;
        selection = version;
        until = 0;
        return Rows(player, site);
    }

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
