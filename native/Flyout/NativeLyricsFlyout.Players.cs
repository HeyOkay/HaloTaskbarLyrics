using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    const int VisiblePlayers = 5;
    const float PlayerStep = 50;
    sealed record Choice(PlayerRow Row, string Name, string Song);
    Choice[] choices = [];
    MediaWatcher.Player[] sessions = [];
    bool choosing, loadingPlayers, chromeOpen;
    double refreshPlayersAt;
    int playerVersion, firstPlayer, focusedPlayer = -1;
    const float TitleY = 26, ArtistY = 43, SourceRight = 328;
    float sourceLeft, topLeft, bottomLeft;
    float SourceHeight => 44 + PlayerStep * (1 + Math.Clamp(choices.Length, 1, VisiblePlayers));

    internal void ShowPlayers()
    {
        if (!choosing) TogglePlayers();
    }

    void HidePlayers()
    {
        ++playerVersion;
        choosing = false;
        choices = [];
        sessions = [];
        focusedPlayer = -1;
        inputUntil = now + .5;
    }

    void TogglePlayers()
    {
        if (choosing) { HidePlayers(); return; }
        expanded = false;
        choosing = chromeOpen = true;
        refreshPlayersAt = 0;
        ++playerVersion;
        firstPlayer = 0;
        focusedPlayer = -1;
        inputUntil = now + .5;
        RefreshPlayers();
    }

    async void RefreshPlayers()
    {
        int request = playerVersion;
        loadingPlayers = true;
        try
        {
            var players = await host.Media.PlayersAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (request != playerVersion || !IsOpen || pressed == Target.Player || sessions.SequenceEqual(players)) return;
            bool initial = sessions.Length == 0;
            LayoutPlayers(players);
            if (initial) firstPlayer = Math.Max(0, Array.FindIndex(choices, c => c.Row.Selected) - VisiblePlayers + 1);
        }
        catch (Exception ex) { Diag.Write("Players: " + ex.GetType().Name); }
        finally
        {
            if (request == playerVersion) { loadingPlayers = false; refreshPlayersAt = now + 1.5; }
        }
    }

    void LayoutPlayers(MediaWatcher.Player[] players)
    {
        var old = focusedPlayer > 0 ? choices[focusedPlayer - 1] : null;
        choices = PlayerRow.Build(players, chromeOpen).Select(row =>
        {
            if (row.Group) return new Choice(row, "Chrome", row.Count.ToString());
            var p = row.Player!;
            var title = p.Title.ReplaceLineEndings(" ");
            if (row.Nested)
            {
                var subtitle = p.Artist.ReplaceLineEndings(" ");
                if (p.Site is string name)
                    subtitle = SiteName(new MediaSite(name)) + (subtitle.Length == 0 ? "" : " · " + subtitle);
                else if (players.Any(s => s.Tab != null))
                    subtitle = "Windows" + (subtitle.Length == 0 ? "" : " · " + subtitle);
                return new Choice(row, TrimLabel(title, titleFace, 13, 240),
                    TrimLabel(subtitle, textFace, 11, 240));
            }
            return new Choice(row, TrimLabel(PlayerName(p.Source), titleFace, 13, 260),
                TrimLabel(title, textFace, 11, 260));
        }).ToArray();
        sessions = players;
        if (old != null)
        {
            int match = Array.FindIndex(choices, c => old.Row.Group ? c.Row.Group :
                c.Row.Player?.SameTarget(old.Row.Player!) == true);
            focusedPlayer = match < 0 ? -1 : match + 1;
        }
        firstPlayer = Math.Min(firstPlayer, Math.Max(0, choices.Length - VisiblePlayers));
        inputUntil = now + .5;
    }

    void ExpandChrome(bool open)
    {
        if (focusedPlayer <= 0 || pressed == Target.Player) return;
        var row = choices[focusedPlayer - 1].Row;
        if (row.Nested && !open)
            focusedPlayer = Array.FindIndex(choices, c => c.Row.Group) + 1;
        else if (row.Group && open != chromeOpen)
        {
            chromeOpen = open;
            LayoutPlayers(sessions);
        }
        else return;
        MovePlayer(0);
        if (open && focusedPlayer - firstPlayer == VisiblePlayers) firstPlayer++;
    }

    void SelectPlayer(int index)
    {
        if (index < 0 || index > choices.Length) return;
        if (index > 0 && choices[index - 1].Row.Group)
        {
            focusedPlayer = index;
            ExpandChrome(!chromeOpen);
            return;
        }
        bool success;
        try { success = host.Media.Select(index == 0 ? null : choices[index - 1].Row.Player); }
        catch { success = false; }
        HidePlayers();
        ResetPending();
        if (!success) { toast = L.S("playerClosed"); toastUntil = now + 2.05; }
        host.RefreshMediaSoon();
    }

    int PlayerAt(float x, float y)
    {
        if (x < Pad || x > Pad + Box || y < -boxHeight || y >= 0) return -1;
        int row = (int)MathF.Floor((y + SourceHeight - 42) / PlayerStep);
        if (row <= 0) return row == 0 ? 0 : -1;
        return row <= VisiblePlayers && row + firstPlayer <= choices.Length ? row + firstPlayer : -1;
    }

    void MovePlayer(int step)
    {
        focusedPlayer = Math.Clamp(focusedPlayer + step, 0, choices.Length);
        if (focusedPlayer > 0) firstPlayer = Math.Clamp(firstPlayer,
            Math.Max(0, focusedPlayer - VisiblePlayers), focusedPlayer - 1);
        inputUntil = now + .3;
    }

    void DrawPlayers(SKCanvas canvas)
    {
        if (!choosing || boxHeight <= 0) return;
        canvas.Save();
        canvas.ClipRect(SKRect.Create(Pad, -boxHeight, Box, boxHeight));
        float y = -SourceHeight;
        Label(canvas, L.S("choosePlayer"), titleFace, 15, Pad + 12, y + 22, foreground);
        int count = Math.Min(VisiblePlayers, choices.Length - firstPlayer);
        for (int row = 0; row <= count; row++)
        {
            int index = row == 0 ? 0 : firstPlayer + row;
            var choice = index == 0 ? null : choices[index - 1];
            bool selected = choice?.Row.Selected ?? !host.Media.Manual;
            bool hot = index == focusedPlayer;
            float center = y + 42 + (row + .5f) * PlayerStep;
            if (hot || selected)
            {
                ink.Color = Alpha(selected ? accent : foreground, selected ? hot ? .19f : .11f : .075f);
                canvas.DrawRoundRect(SKRect.Create(Pad, center - 23, Box - 5, 46), 9, 9, ink);
            }
            bool group = choice?.Row.Group == true;
            bool child = choice?.Row.Nested == true;
            float left = Pad + (child ? 24 : 0);
            if (child)
            {
                bool last = index == choices.Length || !choices[index].Row.Nested;
                ink.Color = Alpha(foreground, .14f);
                canvas.DrawRoundRect(SKRect.Create(Pad + 21, center - 25, 1.5f, last ? 30 : 50), .75f, .75f, ink);
            }
            string glyph = choice == null ? "\uE8AB" : group ? chromeOpen ? "\uE70D" : "\uE76C" :
                choice.Row.Player!.Playing ? Speaker : "\uE769";
            Label(canvas, glyph, icons, group ? 11 : 15, left + 22, center, selected ? accent : muted, true);
            bool subtitle = !group && choice?.Song.Length > 0;
            Label(canvas, choice?.Name ?? L.S("autoPlayer"), titleFace, 13, left + 43,
                center - (subtitle ? 8 : 0), foreground);
            if (subtitle) Label(canvas, choice!.Song, textFace, 11, left + 43, center + 9, muted);
            if (group)
            {
                ink.Color = Alpha(foreground, .08f);
                canvas.DrawRoundRect(SKRect.Create(Pad + Box - 73, center - 10, 28, 20), 10, 10, ink);
                Label(canvas, choice!.Song, textFace, 11, Pad + Box - 59, center, foreground, true);
            }
            if (selected) Label(canvas, "\uE73E", icons, 14, Pad + Box - 25, center, accent, true);
        }
        if (choices.Length == 0)
            Label(canvas, loadingPlayers && refreshPlayersAt == 0 ? "…" : L.S("emptyPlayers"), textFace, 12, PanelWidth / 2, -25, muted, true);
        if (choices.Length > VisiblePlayers)
        {
            float step = VisiblePlayers * PlayerStep / choices.Length;
            ink.Color = muted;
            canvas.DrawRoundRect(SKRect.Create(Pad + Box - 2, y + 92 + firstPlayer * step, 2, step * VisiblePlayers),
                1, 1, ink);
        }
        canvas.Restore();
    }
}
