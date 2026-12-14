# Third-party notices

HaloTaskbarLyrics uses the following components.

Required Notice: Copyright (c) 2026 HeyOkay (https://github.com/HeyOkay/HaloTaskbarLyrics)

## Halo shell

This Native AOT version is licensed under [GPL-3.0-only](LICENSE) with the
[section 7 additional permission](LICENSE-EXCEPTION.txt). It includes adaptations from
[HeyOkay/HaloBattery 2.1.0, pre-release commit 773f808](https://github.com/HeyOkay/HaloBattery/tree/773f808ff72f32552c2c9fa7e14c672caeacbe8f).
The original [GPL license](licenses/HaloBattery-GPL-3.0.txt) and
[additional permission](licenses/LICENSE-EXCEPTION.txt) are included.

* The native widget and flyout use Win32, WASAPI and the HaloBattery surface and taskbar code.
* WinUI settings use Onest, Outfit and Lucide. Their licenses are included under Assets.
* The source tree includes Google Sans Regular and Bold from the
  [HaloBattery UI subsets](https://github.com/HeyOkay/HaloBattery/tree/773f808ff72f32552c2c9fa7e14c672caeacbe8f/assets/day-flyout-fonts).
  Copyright 2025 The Google Sans Project Authors. The SIL Open Font License 1.1,
  trademark notice and source metadata are included in native/Assets/GoogleSans.
  The player uses the system Segoe UI family. These font files are omitted from the Windows package.
* The .NET 10 runtime, Windows App SDK, WinUI, WebView2, SkiaSharp 4.151.1 and HarfBuzzSharp 14.4.0 retain their own licenses and notices under [licenses](licenses).
* The WPF reference and tests are separate from the native package. The legacy host uses [NAudio.Wasapi 2.2.1](https://github.com/naudio/NAudio) under MIT.

## Lyrics

Lyrics are not included in the program. They are downloaded at run time from
[LRCLIB](https://lrclib.net), a free, open, community-maintained lyrics database, or read from
the user's own `.lrc` files. Lyrics belong to their respective rights holders.

## Album covers

When the player doesn't pass a cover to Windows, the lyrics panel looks the track up in the
[Deezer API](https://developers.deezer.com/api) (artist and title only) and shows the album cover.
Covers are not included in the program; they belong to their respective rights holders.
