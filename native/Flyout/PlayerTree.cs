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

// Coordinates are relative to the top of the picker. Automatic stays pinned.
// Player indices are one-based, with zero reserved for Automatic.
internal readonly record struct PlayerListLayout(int Count, int Group, int Children,
    bool Open, float Reveal, float Scroll)
{
    internal const int Limit = 5;
    internal const float RowHeight = 44, Gap = 4, Inset = Gap / 2, Step = RowHeight + Gap;
    internal const float AutoTop = 44, AutoCenter = AutoTop + RowHeight / 2;
    internal const float Start = AutoTop + Step - Inset, Foot = 12 - Inset;
    internal int Shown => Count - (Open ? 0 : Children);
    internal int MaxScroll => Math.Max(0, Shown - Limit);
    internal float Extent => Count - Children * (1 - Reveal);
    internal float GroupPad => Group > 0 ? Gap * Reveal : 0;
    // The header moves into the gap before the first tab. Only the
    // bottom inset adds height, and it scrolls with the last tab.
    float PaddingThrough(float rows)
    {
        float bottom = GroupPad * Math.Clamp(rows - Group - Children * Reveal + 1, 0, 1);
        // When the viewport cuts between the header and its first tab,
        // put the clip exactly on their shared edge.
        float header = (GroupPad - Inset) * Math.Max(0, 1 - Math.Abs(rows - Group));
        return Math.Max(bottom, header);
    }
    internal float ViewHeight(float rows) => rows * Step + PaddingThrough(Scroll + rows) - PaddingThrough(Scroll);
    internal float Height => Start + ViewHeight(Math.Clamp(Extent, 1, Limit)) + Foot;
    internal int FullIndex(int row) => !Open && Group > 0 && row > Group ? row + Children : row;
    internal int VisibleIndex(int index) => Open || Group == 0 || index <= Group ? index :
        index <= Group + Children ? -1 : index - Children;
    internal float Top(int index)
    {
        float top = Start + (index - 1 - Scroll) * Step - PaddingThrough(Scroll);
        if (index > Group + Children) return top + GroupPad - Children * (1 - Reveal) * Step;
        return index == Group ? top + GroupPad : top;
    }
    internal float ChildrenEnd => Top(Group) - GroupPad + Step * (1 + Children * Reveal);
    internal float GroupTop => Top(Group) + Inset - GroupPad;
    internal float GroupBottom => ChildrenEnd - Inset + GroupPad;
    internal int Hit(float y, float sideDistance = float.MaxValue)
    {
        if (y >= AutoTop && y < AutoTop + RowHeight) return 0;
        if (y < Start || y >= Height - Foot) return -1;
        // The clipped tail of the folding group must not steal clicks
        // from the player that is sliding up immediately beneath it.
        for (int index = 1; index <= Count; index++)
        {
            if (Group > 0 && index > Group && index <= Group + Children && y >= ChildrenEnd - Inset)
            {
                index = Group + Children;
                continue;
            }
            float local = y - Top(index);
            if (local < Inset) return -1;
            if (local >= Step - Inset) continue;
            if (index >= Group && index <= Group + Children && sideDistance < GroupPad) return -1;
            return VisibleIndex(index);
        }
        return -1;
    }
}
