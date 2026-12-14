using SkiaSharp;

namespace TaskbarLyrics;

internal sealed partial class NativeLyricsFlyout
{
    sealed record Choice(PlayerRow Row, string Name, string Detail = "", string Site = "", float SiteWidth = 0,
        string? IconId = null);
    readonly Dictionary<string, SKBitmap?> playerIcons = new(StringComparer.OrdinalIgnoreCase);
    int playerIconSize;
    int DesiredIconSize => Math.Clamp((int)MathF.Round(18 * Scale * fit, MidpointRounding.AwayFromZero), 1, 256);
    float nameShift, detailShift, countShift, headingShift, closeShift;
    const float TabIndent = 22, NameOffset = 42;
    const float TabRight = PanelWidth - Pad - PlayerListLayout.Gap - 12;
    const float TabWidth = TabRight - (Pad + TabIndent + NameOffset);
    Choice[] choices = [];
    MediaWatcher.Player[] sessions = [];
    bool choosing, loadingPlayers, chromeOpen;
    double refreshPlayersAt, pickerRequested;
    int playerVersion, firstPlayer, focusedPlayer = -1, chromeIndex, chromeCount;
    float pickerTime, foldTime, playerScroll, playerRows, closeHover;
    float pickerAlpha => Smooth(pickerTime);
    float pickerTop => -boxHeight + 10 * (1 - pickerAlpha);
    PlayerListLayout Picker => new(choices.Length, chromeIndex, chromeCount, chromeOpen, Smooth(foldTime), playerScroll);
    const float TitleY = 26, ArtistY = 43, SourceRight = 328;
    float sourceLeft, topLeft, bottomLeft;
    const float PlayerStep = PlayerListLayout.Step;
    const int VisiblePlayers = PlayerListLayout.Limit;
    // The top edge of the material is at -Pad in picker coordinates.
    const float HeaderY = (PlayerListLayout.AutoTop - Pad) / 2;
    const string CloseGlyph = "\uE711";
    static readonly SKRect CloseBounds = SKRect.Create(PanelWidth - Pad - 20 - 14, HeaderY - 14, 28, 28);
    readonly float[] rowHover = new float[VisiblePlayers + 1], rowPress = new float[VisiblePlayers + 1];

    internal void ShowPlayers()
    {
        if (!choosing) TogglePlayers();
    }

    void ClearPlayers()
    {
        choices = [];
        sessions = [];
        chromeIndex = chromeCount = firstPlayer = 0;
        playerScroll = playerRows = pickerTime = foldTime = closeHover = 0;
        Array.Clear(rowHover);
        Array.Clear(rowPress);
    }

    // Measure visible letters rather than centring the font's full line box.
    // Keep a common baseline for names with and without descenders.
    float PickerShift(SKTypeface face, float size, string? sample = null)
    {
        const float em = 1024;
        using var font = new SKFont(face, em) { Hinting = SKFontHinting.None };
        font.MeasureText(sample ?? "H", out var cap);
        if (sample != null) return -cap.MidY * size / em - BaselineOffset(face, size);
        font.MeasureText("x", out var lower);
        return -(cap.MidY + lower.MidY) * size / (2 * em) - BaselineOffset(face, size);
    }

    void RefreshPlayerIcons()
    {
        bool resized = playerIconSize != DesiredIconSize;
        playerIconSize = DesiredIconSize;
        foreach (var key in playerIcons.Keys)
        {
            if (choices.Any(c => string.Equals(c.IconId, key, StringComparison.OrdinalIgnoreCase)))
            {
                if (resized) LoadPlayerIcon(key, playerIconSize);
                continue;
            }
            playerIcons.Remove(key, out var oldIcon);
            oldIcon?.Dispose();
        }
        foreach (var choice in choices)
            if (choice.IconId is { } id && playerIcons.TryAdd(id, null))
                LoadPlayerIcon(id, playerIconSize);
    }

    async void LoadPlayerIcon(string id, int size)
    {
        SKBitmap? bitmap = null;
        try { bitmap = await Task.Run(() => SourceIcon.ReadBitmap(id, size)); }
        catch (Exception ex) { Diag.Write("Player icon: " + ex.GetType().Name); }
        if (bitmap == null) return;
        if (disposed || size != playerIconSize || !playerIcons.TryGetValue(id, out var current))
        {
            bitmap.Dispose();
            return;
        }
        current?.Dispose();
        playerIcons[id] = bitmap;
        if (choosing) inputUntil = now + .25;
    }

    void HidePlayers()
    {
        ++playerVersion;
        choosing = loadingPlayers = false;
        focusedPlayer = -1;
        inputUntil = now + .5;
        // Keep the outgoing rows until the last frame of the transition.
        if (pickerTime == 0) ClearPlayers();
    }

    void TogglePlayers()
    {
        if (choosing) { HidePlayers(); return; }
        expanded = false;
        choosing = true;
        if (pickerTime == 0)
        {
            nameShift = PickerShift(titleFace, 13);
            detailShift = PickerShift(textFace, 11);
            countShift = PickerShift(textFace, 11, "0");
            headingShift = PickerShift(titleFace, 16, L.S("choosePlayer"));
            closeShift = PickerShift(icons, 11, CloseGlyph);
            chromeOpen = true;
            foldTime = 1;
            firstPlayer = 0;
        }
        pickerRequested = now;
        refreshPlayersAt = 0;
        ++playerVersion;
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
            if (initial)
            {
                firstPlayer = Math.Max(0, Array.FindIndex(choices, c => c.Row.Selected) - VisiblePlayers + 1);
                playerScroll = firstPlayer;
            }
        }
        catch (Exception ex) { Diag.Write("Players: " + ex.GetType().Name); }
        finally
        {
            if (request == playerVersion) { loadingPlayers = false; refreshPlayersAt = now + 1.5; }
        }
    }

    void LayoutPlayers(MediaWatcher.Player[] players)
    {
        var old = focusedPlayer > 0 ? choices[Picker.FullIndex(focusedPlayer) - 1] : null;
        bool hasTabs = players.Any(p => p.Tab != null);
        // Keep nested rows available during collapse. Drawing and hit testing
        // use the same reveal extent and the same visible-to-full mapping.
        choices = PlayerRow.Build(players, true).Select(row =>
        {
            if (row.Group) return new Choice(row, "Chrome", row.Count.ToString(), IconId: "Chrome");
            var p = row.Player!;
            if (!row.Nested) return new Choice(row, TrimLabel(PlayerName(p.Source), titleFace, 13, 246), IconId: p.Source);
            var title = p.Title.ReplaceLineEndings(" ");
            var artist = p.Artist.ReplaceLineEndings(" ");
            var site = p.Site is string name ? SiteName(new MediaSite(name)) : hasTabs ? "Windows" : "";
            site = TrimLabel(site, textFace, 11, TabWidth / 2);
            float siteWidth = site.Length > 0 ? Measure(site, textFace, 11) : 0;
            float artistWidth = TabWidth - (siteWidth > 0 ? siteWidth + 12 : 0);
            return new Choice(row, TrimLabel(title, titleFace, 13, 240),
                TrimLabel(artist, textFace, 11, artistWidth), site, siteWidth);
        }).ToArray();
        RefreshPlayerIcons();
        sessions = players;
        chromeIndex = Array.FindIndex(choices, c => c.Row.Group) + 1;
        chromeCount = chromeIndex > 0 ? choices[chromeIndex - 1].Row.Count : 0;
        if (old != null)
        {
            int match = Array.FindIndex(choices, c => old.Row.Group ? c.Row.Group :
                c.Row.Player?.SameTarget(old.Row.Player!) == true);
            focusedPlayer = match < 0 ? -1 : Picker.VisibleIndex(match + 1);
        }
        firstPlayer = Math.Min(firstPlayer, Picker.MaxScroll);
        inputUntil = now + .5;
    }

    void ExpandChrome(bool open)
    {
        if (focusedPlayer <= 0 || pressed == Target.Player) return;
        var row = choices[Picker.FullIndex(focusedPlayer) - 1].Row;
        if (row.Nested && !open) focusedPlayer = chromeIndex;
        else if (row.Group && open != chromeOpen) chromeOpen = open;
        else return;
        firstPlayer = Math.Min(firstPlayer, Picker.MaxScroll);
        MovePlayer(0);
        if (open && focusedPlayer - firstPlayer == VisiblePlayers)
            firstPlayer = Math.Min(firstPlayer + 1, Picker.MaxScroll);
        Array.Clear(rowHover);
        Array.Clear(rowPress);
    }

    void SelectPlayer(int index)
    {
        if (index < 0 || index > Picker.Shown) return;
        var choice = index == 0 ? null : choices[Picker.FullIndex(index) - 1];
        if (choice?.Row.Group == true)
        {
            focusedPlayer = index;
            ExpandChrome(!chromeOpen);
            return;
        }
        bool success;
        try { success = host.Media.Select(choice?.Row.Player); }
        catch { success = false; }
        HidePlayers();
        ResetPending();
        if (!success) { toast = L.S("playerClosed"); toastUntil = now + 2.05; }
        host.RefreshMediaSoon();
    }

    int PlayerAt(float x, float y)
    {
        if (x < Pad || x > Pad + Box || y < -boxHeight || y >= 0 || pickerAlpha < .25f) return -1;
        return Picker.Hit(y - pickerTop, Math.Min(x - Pad, Pad + Box - x));
    }

    void ScrollPlayers(int step)
    {
        firstPlayer = Math.Clamp(firstPlayer + step, 0, Picker.MaxScroll);
        focusedPlayer = -1;
        Array.Clear(rowHover);
        Array.Clear(rowPress);
        inputUntil = now + .4;
    }

    void MovePlayer(int step)
    {
        focusedPlayer = Math.Clamp(focusedPlayer + step, 0, Picker.Shown);
        if (focusedPlayer > 0) firstPlayer = Math.Clamp(firstPlayer,
            Math.Max(0, focusedPlayer - VisiblePlayers), focusedPlayer - 1);
        inputUntil = now + .3;
    }

    bool AdvancePicker(float dt)
    {
        if (!choosing && pickerTime == 0) return false;
        if (choosing && choices.Length > 0 && playerIconSize != DesiredIconSize) RefreshPlayerIcons();
        // Avoid a one-frame empty panel on fast media enumeration.
        if (choosing && choices.Length == 0 && loadingPlayers && now - pickerRequested < .1) return true;
        pickerTime = Unit(pickerTime + (choosing ? 1 : -1) * dt / .26);
        if (!choosing && pickerTime == 0) { ClearPlayers(); return true; }
        foldTime = Unit(foldTime + (chromeOpen ? 1 : -1) * dt / .24);
        playerScroll = Ease(playerScroll, firstPlayer, dt, .055f);
        float extent = Math.Clamp(Picker.Extent, 1, VisiblePlayers);
        playerRows = playerRows == 0 || foldTime is > 0 and < 1 ? extent : Ease(playerRows, extent, dt, .07f);
        closeHover = Ease(closeHover, hover == Target.ClosePlayers ? 1 : 0, dt, .06f);
        for (int i = 0; i <= VisiblePlayers; ++i)
        {
            int index = i == 0 ? 0 : firstPlayer + i;
            rowHover[i] = Ease(rowHover[i], focusedPlayer == index ? 1 : 0, dt, .065f);
            rowPress[i] = Ease(rowPress[i], pressed == Target.Player && pressLine == index ? 1 : 0, dt, .045f);
        }
        return pickerTime < 1 || foldTime is > 0 and < 1 || playerScroll != firstPlayer || playerRows != extent;
    }

    float PickerHeight(float normal)
    {
        if (pickerTime == 0) return normal;
        float height = PlayerListLayout.Start + Picker.ViewHeight(playerRows) + PlayerListLayout.Foot;
        return normal + (height - normal) * pickerAlpha;
    }

    void DrawPlayers(SKCanvas canvas)
    {
        float alpha = Unit((pickerAlpha - .2f) / .8f);
        if (alpha <= 0 || boxHeight <= 0) return;
        var list = Picker;
        canvas.Save();
        canvas.ClipRect(SKRect.Create(0, -boxHeight, PanelWidth, boxHeight));
        canvas.Translate(0, pickerTop);
        Label(canvas, L.S("choosePlayer"), titleFace, 16, Pad + 12, HeaderY + headingShift, Alpha(foreground, alpha));
        if (closeHover > 0)
        {
            ink.Color = Alpha(foreground, alpha * closeHover * (pressed == Target.ClosePlayers ? .13f : .07f));
            canvas.DrawRoundRect(CloseBounds, 8, 8, ink);
        }
        Label(canvas, CloseGlyph, icons, 11, CloseBounds.MidX, HeaderY + closeShift, Alpha(Mix(muted, foreground, closeHover), alpha), true);
        DrawChoice(canvas, null, 0, PlayerListLayout.AutoCenter, alpha);
        float bottom = PlayerListLayout.Start + list.ViewHeight(playerRows);
        canvas.Save();
        canvas.ClipRect(new(Pad, PlayerListLayout.Start, Pad + Box, bottom));
        if (chromeIndex > 0 && list.Reveal > 0)
        {
            var group = new SKRect(Pad, list.GroupTop, Pad + Box, list.GroupBottom);
            float groupAlpha = alpha * list.Reveal;
            ink.Color = Alpha(foreground, groupAlpha * .04f);
            canvas.DrawRoundRect(group, 12, 12, ink);
            PickerBorder(canvas, group, Alpha(foreground, groupAlpha * .08f));
        }

        for (int i = 1; i <= choices.Length; i++)
        {
            var choice = choices[i - 1];
            float top = list.Top(i);
            if (top + PlayerStep <= PlayerListLayout.Start || top >= bottom) continue;
            bool child = choice.Row.Nested;
            float reveal = child ? list.Reveal : 1;
            if (child)
            {
                if (reveal <= 0 || top >= list.ChildrenEnd) continue;
                canvas.Save();
                canvas.ClipRect(new(Pad, list.Top(chromeIndex + 1) + PlayerListLayout.Inset,
                    Pad + Box, list.ChildrenEnd - PlayerListLayout.Inset));
            }
            DrawChoice(canvas, choice, list.VisibleIndex(i), top + PlayerStep / 2, alpha * reveal);
            if (child) canvas.Restore();
        }
        if (choices.Length == 0)
            Label(canvas, loadingPlayers && refreshPlayersAt == 0 ? "…" : L.S("emptyPlayers"),
                textFace, 12, PanelWidth / 2, PlayerListLayout.Start + PlayerStep / 2, Alpha(muted, alpha), true);
        canvas.Restore();
        if (list.Extent > VisiblePlayers)
        {
            float step = (bottom - PlayerListLayout.Start) / list.Extent;
            ink.Color = Alpha(muted, alpha * .8f);
            canvas.DrawRoundRect(SKRect.Create(PanelWidth - Pad / 2 - 1,
                PlayerListLayout.Start + Math.Min(playerScroll, list.Extent - VisiblePlayers) * step,
                2, step * VisiblePlayers), 1, 1, ink);
        }
        ink.Color = Alpha(foreground, alpha * .11f);
        canvas.DrawRect(Pad, -pickerTop - 1, Box, 1 / (Scale * fit), ink);
        canvas.Restore();
    }

    void PickerBorder(SKCanvas canvas, SKRect bounds, SKColor color, float radius = 12)
    {
        ink.Color = color;
        ink.Style = SKPaintStyle.Stroke;
        ink.StrokeWidth = 1 / (Scale * fit);
        bounds.Inflate(-ink.StrokeWidth / 2, -ink.StrokeWidth / 2);
        canvas.DrawRoundRect(bounds, radius, radius, ink);
        ink.Style = SKPaintStyle.Fill;
    }

    void DrawChoice(SKCanvas canvas, Choice? choice, int index, float center, float alpha)
    {
        bool group = choice?.Row.Group == true, child = choice?.Row.Nested == true;
        bool selected = choice?.Row.Selected ?? !host.Media.Manual;
        if (group && !chromeOpen) selected = sessions.Any(p => p.Selected && p.Source.Contains("chrome", StringComparison.OrdinalIgnoreCase));
        int slot = index == 0 ? 0 : index - firstPlayer;
        bool visible = index == 0 || slot is > 0 and <= VisiblePlayers;
        float hot = visible ? rowHover[slot] : 0, down = visible ? rowPress[slot] : 0;
        const float rowHeight = PlayerListLayout.RowHeight;
        var bounds = SKRect.Create(Pad, center - rowHeight / 2, Box, rowHeight);
        // Match the top and bottom padding in PlayerListLayout. Keep
        // the inner corners concentric with the expanding outer frame.
        float reveal = group ? Picker.Reveal : 0;
        float standalone = child ? 0 : 1 - reveal;
        float padding = child || group ? Picker.GroupPad : 0;
        float radius = 12 - padding;
        bounds.Inflate(-padding, 0);
        bounds.Inflate(-2 * down, -down);
        if (selected || hot > 0 || down > 0 || standalone > 0)
        {
            float tint = selected ? .12f : standalone * .04f;
            ink.Color = Alpha(selected ? accent : foreground, alpha * (tint + hot * .06f + down * .045f));
            canvas.DrawRoundRect(bounds, radius, radius, ink);
            if (selected || standalone > 0)
                PickerBorder(canvas, bounds, Alpha(selected ? accent : foreground, alpha * (selected ? .29f : .08f * standalone)), radius);
        }
        float left = Pad + (child ? TabIndent : 0) + down * 1.5f;
        const float right = PanelWidth - Pad - 22;
        bool playing = choice?.Row.Player?.Playing == true;
        var glyphColor = Alpha(selected || playing ? accent : muted, alpha);
        float statusX = left + 22;
        bool branded = false;
        if (choice?.IconId is { } id && playerIcons.TryGetValue(id, out var bitmap) && bitmap != null)
        {
            branded = true;
            ink.Color = Alpha(SKColors.White, alpha);
            float scale = Scale * fit;
            float size = playerIconSize / scale;
            // Snap the resting icon to the physical pixel grid. Preserve
            // subpixel movement during scrolling and opening transitions.
            var origin = canvas.TotalMatrix.MapPoint(statusX - size / 2, center - size / 2);
            float x = statusX - size / 2, y = center - size / 2;
            if (down == 0) x += (MathF.Round(origin.X) - origin.X) / scale;
            if (pickerTime == 1 && foldTime is 0 or 1 && playerScroll == firstPlayer)
                y += (MathF.Round(origin.Y) - origin.Y) / scale;
            canvas.DrawBitmap(bitmap, SKRect.Create(x, y, size, size),
                new SKSamplingOptions(SKFilterMode.Linear), ink);
            statusX = right - (selected ? 26 : 0);
        }
        if (playing)
        {
            // Animated only for the session actually playing. The movement
            // follows the same audio envelope as the taskbar ring.
            for (int bar = -1; bar <= 1; bar++)
            {
                float wave = .5f + .5f * MathF.Sin((float)(now % 100 * 8) + bar * 2.2f);
                float h = 4 + (bar == 0 ? 4 : 0) + (4 + 3 * level) * wave;
                ink.Color = glyphColor;
                canvas.DrawRoundRect(SKRect.Create(statusX - 1 + 4 * bar, center - h / 2, 2, h), 1, 1, ink);
            }
        }
        else if (!group || !branded) Label(canvas, choice == null ? "\uE8AB" : group ? "\uE774" : "\uE769",
            icons, child || branded ? 12 : 15, statusX, center, glyphColor, true);
        bool subtitle = child && (choice!.Detail.Length > 0 || choice.Site.Length > 0);
        float titleY = center - (subtitle ? 8 : 0);
        Label(canvas, choice?.Name ?? L.S("autoPlayer"), titleFace, 13, left + NameOffset, titleY + nameShift, Alpha(foreground, alpha));
        if (subtitle)
        {
            Label(canvas, choice!.Detail, textFace, 11, left + NameOffset, center + 9 + detailShift, Alpha(muted, alpha));
            Label(canvas, choice.Site, textFace, 11, TabRight - choice.SiteWidth, center + 9 + detailShift, Alpha(muted, alpha));
        }
        if (group)
        {
            float badge = left + NameOffset + Measure("Chrome", titleFace, 13) + 22;
            ink.Color = Alpha(foreground, alpha * .08f);
            canvas.DrawRoundRect(SKRect.Create(badge - 12, center - 9, 24, 18), 9, 9, ink);
            Label(canvas, choice!.Detail, textFace, 11, badge, center + countShift, Alpha(muted, alpha), true);
            canvas.Save();
            canvas.Translate(right, center);
            canvas.RotateDegrees(90 + 90 * Smooth(foldTime));
            ink.Color = Alpha(foreground, alpha);
            canvas.DrawPath(arrowPath!, ink);
            canvas.Restore();
        }
        if (selected) Label(canvas, "\uE73E", icons, 13, right - (group ? 26 : 0), titleY, Alpha(accent, alpha), true);
    }
}
