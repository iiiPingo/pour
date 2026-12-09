<p align="center"><img src="docs/logo.png" width="96" alt="Pour logo"></p>
<h1 align="center">Pour</h1>
<p align="center">A video and audio downloader for the Windows tray, powered by yt-dlp.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## Features
- MP4 or MP3 in Best / 2K / 1080p / 720p, or a GIF of any part up to 60 seconds.
- Copy a link anywhere and click the notification, or press **Ctrl+Alt+D**.
- Queue with 1 to 4 downloads at once. Playlists get their own folder.
- Sets up yt-dlp and ffmpeg on first run and keeps yt-dlp updated.
- Optional osu! Mode (Settings > osu! Mode > Download, about 2.4 MB): the pink theme, osu! map and skin links imported into lazer or stable, a replay renderer to MP4, and the pages below. Not everyone wants it, so it isn't part of Pour.exe and adds nothing to its size (about 1.4 MB); it is downloaded once, on demand, only if you click Download.
- osu! Mode also mixes skins: swap hitsounds, cursor or interface between them, save presets and apply tweaks.
- BeatSnap tab in osu! Mode: make a practice difficulty of any map. Change the rate or BPM, HP, CS, AR and OD (with locks, AR/OD scaling, Hard Rock circle size, no spinners, four presets) and Pour writes the new .osu and a matching mp3.
- Dark, OLED and Light themes.

## Install
Get it from [Minibar](https://github.com/iiiPingo/minibar), or download the zip from [Releases](../../releases/latest), unzip it into its own folder and run `Pour.exe`. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

The first launch downloads yt-dlp and ffmpeg (about 150 MB, once). osu! Mode is downloaded from the same release (`Pour-osu-mode-<version>.zip`) when you click **Download** in Settings. Release notes are on the [Releases](../../releases) page.

## Build
C# WinForms, .NET Framework 4.8.
```
cd src
dotnet build -c Release
```
osu! Mode is a second project, `osu/Pour.Osu.csproj`, built against that Pour.exe. `package.ps1` builds both and writes `release\Pour-<version>.zip` and `release\Pour-osu-mode-<version>.zip`; upload both to the release. The two projects must have the same version.

To try the Download button before the release exists, set `POUR_OSU_MODULE_URL` to the path (or URL) of `Pour-osu-mode-<version>.zip` before starting Pour.

On Linux it builds against Mono (`mono-devel`).

## Credits
[yt-dlp](https://github.com/yt-dlp/yt-dlp) and [FFmpeg](https://ffmpeg.org) do the heavy lifting. They are downloaded at runtime, not bundled. The BeatSnap star rating uses a copy of oppai-ng that is built into the osu! Mode module and unpacked on first use.

## Third-party
- [Lexend](https://fonts.google.com/specimen/Lexend) and [Noto Sans Arabic](https://fonts.google.com/noto/specimen/Noto+Sans+Arabic), SIL Open Font License 1.1 (`src/fonts/OFL.txt`).
- BeatSnap follows the behaviour of [osu!beatsnap](https://github.com/ISdook/osu-beatsnap) (MIT, ISdook), itself a rebuild of [osu-trainer](https://github.com/FunOrange/osu-trainer) (MIT, FunOrange). [oppai-ng](https://github.com/Francesco149/oppai-ng) (public domain) rates the stars (`osu/oppai.bin`). BeatSnap follows your song select: osu! stable through [OsuMemoryDataProvider](https://github.com/Piotrekol/ProcessMemoryDataFinder) (MIT, `osu/lib`, built into Pour.exe), osu!lazer through [tosu](https://github.com/tosuapp/tosu) (LGPL-3.0), downloaded once (about 50 MB) when lazer is running and you click Download in the tab, then run hidden. A map picked in lazer is added to its set through [Realm](https://github.com/realm/realm-dotnet) (Apache-2.0, `osu/lib`, built into Pour.exe) after a backup of lazer's database.

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`.
