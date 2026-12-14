# HaloTaskbarLyrics

![HaloTaskbarLyrics](docs/banner.png)

![HaloTaskbarLyrics in action](docs/preview.gif)

![The lyrics panel — click the ring](docs/panel.gif)

<sub>The track, lyrics and cover in the panel preview are original demo material made for this README.</sub>

![Any font, any accent color, light or dark taskbar](docs/fonts.png)

Synced lyrics of the song that's playing right now — as a single line on the Windows taskbar,
next to a small ring that breathes with the music.

[Русская версия](README.ru.md)

## Features

- **Works with any player** that shows up in the Windows media controls: Spotify, Yandex Music,
  Apple Music, browsers (YouTube, SoundCloud, VK…), Windows Media Player and others.
- **Lyrics** come from your own `.lrc` files in `Documents\Lyrics` first, then from
  [LRCLIB](https://lrclib.net) — free, no account or API key.
- **Lives inside the taskbar**: starts at the left edge and adapts when icons appear or
  disappear, doesn't blink when you minimize windows, hides together with the taskbar in
  fullscreen games and videos.
- Sung words fill in as the song plays, letters float in, a soft glow in your Windows accent color, light and dark
  taskbar support, any system font or your own `.ttf`/`.otf`.
- **Lyrics panel:** click the ring to open the whole song above the taskbar — the current line
  in the middle with the same fill and glow, lines you can click to jump there, the album cover
  (click it to see it full size), a seek bar and player buttons (play/pause, previous/next, and
  shuffle/repeat when the player supports them).
- English and Russian interface.

## Preview 0.4.0-preview.1

[Download the Windows x64 ZIP](https://github.com/HeyOkay/HaloTaskbarLyrics/releases/tag/v0.4.0-preview.1).
This preview uses a WPF host, Win32 and SkiaSharp for the popup surfaces, and WinUI 3 for Settings.

New profiles start in English with a left-aligned line, Google Sans 15 (Segoe UI fallback),
and the sound-reactive Start button. Autostart and diagnostic logging are off.
Your existing preferences are preserved.

Settings remembers the window size, display and position, maximized state,
and navigation rail. It always opens on General. To reset just the window layout, close
Settings and rename `settings-window.json` next to `settings.json`.

If the widget is missing after Explorer recovers, run `HaloTaskbarLyrics.exe --rebind`
to recreate the taskbar window with your current preferences. The app does this
automatically once after delayed attachment.

Extract the entire archive and launch `HaloTaskbarLyrics.exe`. Keep `Settings`,
`Microsoft.UI.Xaml`, `licenses` and both native DLLs next to the executable. Right-click
the ring and choose **Settings** to start the on-demand WinUI 3 window.
The overlay reads 0.3.1 preferences automatically. To isolate
the profile, create an empty `portable.flag` beside the EXE before startup. The
Windows startup entry remains shared across profiles for the same user.

**Requirements:**
- Windows 10 version 2004 or newer, or Windows 11 (64-bit).
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) — or any newer
  .NET. If it's missing, Windows shows a message on the first start; click **Yes** and it opens the
  Microsoft download page. On that page pick **.NET Desktop Runtime → Windows → x64**, install it and
  run HaloTaskbarLyrics again.

**"Windows protected your PC"?** The exe isn't code-signed yet, so SmartScreen may warn about an
unknown publisher. Click **More info → Run anyway**. You can compare the file with the
`.sha256` checksum published next to it in the release.

## Use

- **Click** the ring to open or close the lyrics panel. Scroll the lyrics with the mouse wheel;
  after a few seconds they return to the current line.
- Select **Left edge** under **Ring position** in Settings to place the ring in the first
  free taskbar slot with lyrics on its right. The ring moves past Widgets or Start when
  they occupy that slot. Unlock the widget to drag it manually.
- **Right-click** the ring or the half of the lyrics line nearest it for **Settings**,
  **Reload lyrics**, **Sync** and **Exit**. Choose **Settings → Text** to change the font,
  size and weight. Saved animations and effects still apply with their controls hidden.
- **Lyrics are late or early?** *Sync → Lyrics are late / early* — the offset is remembered per
  track.
- **Your own lyrics:** put `Artist - Title.lrc` into `Documents\Lyrics` (subfolders are fine).
- **Updates.** The in-app check supports the legacy single-EXE releases.
  To update this preview, quit the application, extract the new ZIP to a fresh folder
  and launch from there. For portable use, copy `portable.flag` and `Profile` to the new
  folder before starting.
- **Something looks wrong?** Enable *Settings → About → Write diagnostic log*, reproduce the problem, then
  *Show the log file* and attach it to an [issue](../../issues). The log contains technical
  details and track names, but no lyrics.

Settings, cache and logs are stored in `%LOCALAPPDATA%\HaloTaskbarLyrics`.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
./Build.ps1 -Destination ./publish
dotnet run --project tests -c Release
```

Use an empty output directory on Windows x64. For a running instance, `--settings`
opens preferences, `--menu` and `--flyout` toggle the two popups, and `--exit` quits.
The lyrics panel requires a track.

## Limitations

- LRCLIB mostly has line-level timing, so the fill moves evenly through a line rather than
  word by word.
- The player has to report the playback position. Most do; some websites don't.
- Primary monitor only.

## Credits

Lyrics by [LRCLIB](https://lrclib.net). Album covers (when the player doesn't provide one) by [Deezer](https://www.deezer.com). Audio capture by [NAudio](https://github.com/naudio/NAudio).
See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Built with help from [Claude](https://claude.ai) by Anthropic.

## License

HeyOkay's code in this preview includes adaptations from [HaloBattery](https://github.com/HeyOkay/HaloBattery/tree/773f808ff72f32552c2c9fa7e14c672caeacbe8f).
Third-party components retain their own [licenses and notices](THIRD-PARTY-NOTICES.md).

[PolyForm Noncommercial 1.0.0](LICENSE) — free for personal and other noncommercial use: download, use, study and change it.
**Commercial use (including in commercial products or services) is allowed only with the author's permission.**
To ask for permission, write to a.meynert1@gmail.com or Telegram [@overzu](https://t.me/overzu).

Version 0.1.0 was released under the MIT license; that release stays under MIT.
