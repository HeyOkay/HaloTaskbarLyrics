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
- **Lyrics** come from local LRC, SRT, WebVTT, TTML or TXT files in `Documents\Lyrics` first,
  then from [LRCLIB](https://lrclib.net).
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

## Native AOT preview 0.5.0-preview.1

The widget, lyrics panel and menus use Win32, SkiaSharp and DirectWrite.
Settings opens on demand in a second process of the same executable using WinUI 3.
[Download the Windows x64 ZIP and checksum](https://github.com/HeyOkay/HaloTaskbarLyrics/releases/tag/v0.5.0-preview.1).

New profiles start in English with a left-aligned line, Google Sans 15 (Segoe UI fallback),
and the sound-reactive Start button. Autostart and diagnostic logging are off.
Your existing preferences are preserved.

Settings remembers the window size, display and position, maximized state,
and navigation rail. It always opens on General. To reset just the window layout, close
Settings and rename `settings-window.json` next to `settings.json`.

If the widget is missing after Explorer recovers, run `HaloTaskbarLyrics.exe --rebind`
to recreate the taskbar window with your current preferences.

Extract the whole ZIP and start `HaloTaskbarLyrics.exe`. Leave the libraries, resources and
licenses beside it. To open Settings, right-click the ring. Existing 0.3.1 and 0.4 profiles
carry over. Create an empty `portable.flag` beside the executable before launch for a
separate profile. Windows startup is shared across profiles for the same user.

Requires 64-bit Windows 10 version 2004 or later or Windows 11 on x64.
The native package includes the runtime.

**"Windows protected your PC"?** The exe isn't code-signed yet, so SmartScreen may warn about an
unknown publisher. Click **More info → Run anyway**. You can compare the file with the
`.sha256` checksum published next to it in the release.

## Use

- **Click** the ring to open or close the lyrics panel. Scroll the lyrics with the mouse wheel;
  after a few seconds they return to the current line.
- Select **Left edge** under **Ring position** in Settings to place the ring in the first
  free taskbar slot with lyrics on its right. The ring moves past Widgets or Start when
  they occupy that slot. Other positions put the ring next to Start or the system tray.
  **Left of first app** requires the Windhawk mod **Start button always on the left**.
  Unlock the widget to drag it manually.
- **Right-click** the ring or the half of the lyrics line nearest it for **Settings**,
  **Reload lyrics**, **Sync** and **Exit**. Choose **Settings → Text** to change the font,
  size and weight. Saved animations and effects still apply with their controls hidden.
- **Lyrics are late or early?** *Sync → Lyrics are late / early* — the offset is remembered per
  track.
- **Player selection.** Click the source next to the speaker or press `P` in the panel.
  Select a player with the mouse or use the arrow keys and Enter. Esc closes the list.
  Expand or collapse Chrome with a click or the right and left arrow keys.
  Without the optional extension, tabs sharing a Windows media session appear together.
  Automatic selection resumes when the session closes or the widget restarts.
  Run `HaloTaskbarLyrics.exe --players` to open the list directly.
- **Local lyrics.** Save `Artist - Title.lrc` in `Documents\Lyrics` or a subfolder.
  You can also use `.srt`, `.vtt`, `.ttml` or `.txt`. TTML uses line timing.
  Scroll plain lyrics in the panel while the taskbar shows the song title.
- **Updates.** The in-app check supports the legacy single-EXE releases.
  To update this preview, quit the application, extract the new ZIP to a fresh folder
  and launch from there. For portable use, copy `portable.flag` and `Profile` to the new
  folder before starting.
- **Something looks wrong?** Enable *Settings → About → Write diagnostic log*, reproduce the problem, then
  *Show the log file* and attach it to an [issue](../../issues). The log contains technical
  details and track names, but no lyrics.

Settings, cache and logs are stored in `%LOCALAPPDATA%\HaloTaskbarLyrics`.

### Likes and dislikes in Yandex Music for Windows

The flyout shows a circled minus for dislike on the left and a heart for like on the right.
The widget checks the title and artist before using the player's
accessible rating buttons. Disliking a song in My Vibe may skip to the next track.
You can click either rating while the song details are updating. If the player is minimized
or completely covered, the widget briefly shows it without taking focus to verify the song
and apply the rating. It then minimizes the player again or returns it behind the other
windows unless you switched to it.
If the buttons are missing, fully quit Yandex Music from the tray, restart it with
`--force-renderer-accessibility`, open the player window and play a track.

## Separate Chrome tabs (optional)

The extension controls playback without reading or changing likes on websites.
After updating, reload the unpacked extension and refresh your media tabs.

1. In PowerShell, from the extracted app folder, run `.\HaloTaskbarLyrics.exe --register-chrome`.
2. Open `chrome://extensions`, turn on **Developer mode**, choose **Load unpacked** and select
   the `chrome` subfolder next to the executable. Keep this folder in place.
3. Reload existing VK and YouTube tabs and start each player once. In the widget press
   `P`, expand **Chrome** and select the track. Press **Automatic** to release the selection.

The extension picks one media player per tab. YouTube videos appear after playback starts
and remain available on pause. Frozen and discarded tabs are hidden. Playback controls
depend on the site and Chrome's autoplay rules. Players in embedded frames are excluded.
For another HTTPS site click the extension and grant access to that site. Incognito is disabled.

The extension sends the hostname, YouTube video ID where applicable, track metadata, position
and available controls to the local widget via [Chrome Native Messaging](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging).
It has no network service. The widget's regular lyrics and artwork lookups still apply to the
displayed track. To remove the integration, remove the extension and run
`.\HaloTaskbarLyrics.exe --unregister-chrome`. Register again if you move the app.

## Sources and privacy

Windows media sessions (SMTC) supply metadata and playback controls. Automatic mode uses
the default audio output mix. On supported Windows versions, manual selection tries to
isolate a single matching player process. Ambiguous matches fall back to the shared mix.
Tabs sharing an audio process also share the visualizer.

The app checks the browser window title against the current track and reads the selected
tab's address locally to identify the service. YouTube preview requests only use the video ID.
If the address is unavailable or the image does not match, the Windows thumbnail stays in place.

The default services are LRCLIB for lyrics and Deezer for artwork. Two optional sources in
**Settings → Lyrics** start disabled. [lyrics.ovh](https://lyrics.ovh) receives artist and
song title to look up plain lyrics. [MusicBrainz](https://musicbrainz.org) receives these fields
and a duration range. [Cover Art Archive](https://coverartarchive.org) gets the release group ID.

## Build from source

Use PowerShell 7, .NET SDK 10.0.404, MSVC x64 and the Windows SDK. The regression tests use the WPF reference renderer.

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

Lyrics by [LRCLIB](https://lrclib.net). Album covers (when the player doesn't provide one) by [Deezer](https://www.deezer.com). Audio capture uses Windows WASAPI.
See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Built with help from [Claude](https://claude.ai) by Anthropic.

## License

HeyOkay's code in this preview includes adaptations from [HaloBattery](https://github.com/HeyOkay/HaloBattery/tree/773f808ff72f32552c2c9fa7e14c672caeacbe8f).
Third-party components retain their own [licenses and notices](THIRD-PARTY-NOTICES.md).

Copyright (c) 2026 HeyOkay. This version is licensed under [GPL-3.0-only](LICENSE)
with the [section 7 additional permission](LICENSE-EXCEPTION.txt) for Windows App SDK
and WebView2. Previous releases retain their original terms.
