# Third-party notices

HaloTaskbarLyrics uses the following components.

| Component | License | Link |
|---|---|---|
| .NET 10 runtime and WPF (installed separately) | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |
| NAudio.Wasapi 2.2.1 | MIT | https://github.com/naudio/NAudio |

## Halo shell

HeyOkay distributes its own code in this preview, including its adaptations from
[HeyOkay/HaloBattery 2.1.0, pre-release commit 773f808](https://github.com/HeyOkay/HaloBattery/tree/773f808ff72f32552c2c9fa7e14c672caeacbe8f),
under [PolyForm Noncommercial 1.0.0](LICENSE).
The upstream HaloBattery project retains its [GPL-3.0-only license](licenses/HaloBattery-GPL-3.0.txt)
and [Section 7 permission](licenses/LICENSE-EXCEPTION.txt). Third-party licenses remain unchanged.

* `src/Surfaces` adapts HaloBattery.Host/Surfaces, the tray placement and monitor helpers for Lyrics menus and popup rendering.
* `src/Taskbar`, `src/StartButton.cs` and the flyout shell adapt the taskbar measurements, One Ring raster and material, stacking and motion for Lyrics.
* `ui` adapts the HaloBattery.Settings shell. Onest, Outfit and Lucide license files are in the Settings assets.
* Windows App SDK, WinUI, WebView2, .NET, SkiaSharp 4.151.1 and HarfBuzzSharp 14.4.0 notices are included under `licenses`.

## Lyrics

Lyrics are not included in the program. They are downloaded at run time from
[LRCLIB](https://lrclib.net), a free, open, community-maintained lyrics database, or read from
the user's own `.lrc` files. Lyrics belong to their respective rights holders.

## Album covers

When the player doesn't pass a cover to Windows, the lyrics panel looks the track up in the
[Deezer API](https://developers.deezer.com/api) (artist and title only) and shows the album cover.
Covers are not included in the program; they belong to their respective rights holders.
