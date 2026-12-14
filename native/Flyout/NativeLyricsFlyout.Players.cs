using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    const int VisiblePlayers = 5;
    const float PlayerStep = 50;
    sealed record Choice(MediaWatcher.Player Player, string Name, string Song);
    Choice[] choices = [];
    bool choosing, loadingPlayers;
    int playerVersion, firstPlayer, focusedPlayer = -1;
    float SourceY => artist.Length != 0 ? 50 : 43;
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
        focusedPlayer = -1;
        inputUntil = now + .5;
    }

    async void TogglePlayers()
    {
        if (choosing) { HidePlayers(); return; }
        expanded = false;
        choosing = loadingPlayers = true;
        int request = ++playerVersion;
        firstPlayer = 0;
        focusedPlayer = -1;
        inputUntil = now + .5;
        try
        {
            var players = await host.Media.PlayersAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (request != playerVersion || !IsOpen) return;
            choices = players.Select(p => new Choice(p,
                TrimLabel(PlayerName(p.Source), titleFace, 13, 260),
                TrimLabel(p.Title.ReplaceLineEndings(" "), textFace, 11, 260))).ToArray();
            int selected = Array.FindIndex(choices, c => c.Player.Selected);
            firstPlayer = Math.Max(0, selected - VisiblePlayers + 1);
        }
        catch (Exception ex) { Diag.Write("Players: " + ex.GetType().Name); }
        finally
        {
            if (request == playerVersion) { loadingPlayers = false; inputUntil = now + .5; }
        }
    }

    void SelectPlayer(int index)
    {
        if (index < 0 || index > choices.Length) return;
        bool success;
        try { success = host.Media.Select(index == 0 ? null : choices[index - 1].Player); }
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
            bool selected = choice?.Player.Selected ?? !host.Media.Manual;
            bool hot = index == focusedPlayer;
            float center = y + 42 + (row + .5f) * PlayerStep;
            if (hot || selected)
            {
                ink.Color = Alpha(selected ? accent : foreground, selected ? hot ? .19f : .11f : .075f);
                canvas.DrawRoundRect(SKRect.Create(Pad, center - 23, Box - 5, 46), 9, 9, ink);
            }
            string glyph = choice == null ? "\uE8AB" : choice.Player.Playing ? Speaker : "\uE769";
            Label(canvas, glyph, icons, 15, Pad + 22, center, selected ? accent : muted, true);
            Label(canvas, choice?.Name ?? L.S("autoPlayer"), titleFace, 13, Pad + 43,
                center - (choice == null ? 0 : 8), foreground);
            if (choice != null) Label(canvas, choice.Song, textFace, 11, Pad + 43, center + 9, muted);
            if (selected) Label(canvas, "\uE73E", icons, 14, Pad + Box - 25, center, accent, true);
        }
        if (choices.Length == 0)
            Label(canvas, loadingPlayers ? "…" : L.S("emptyPlayers"), textFace, 12, PanelWidth / 2, -25, muted, true);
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
