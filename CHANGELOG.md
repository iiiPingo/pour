# Changelog

The release notes for older versions are in `docs/README.txt` and on the [Releases](../../releases) page.

## 1.12.0

- **osu! Mode is now an optional download.** Not everyone wants it, so it is no longer part of `Pour.exe` and adds nothing to its size (about 1.4 MB, smaller than before). In Settings, osu! Mode has a **Download** button (about 2.4 MB, with progress and a retry if it fails). When it finishes, the button turns into the usual switch and osu! Mode works at once, without restarting. The pink theme, Download, Render, Convert and BeatSnap are all in that download. If you had osu! Mode on, click Download once. It comes from the same release (`Pour-osu-mode-1.12.0.zip`) and always matches your version of Pour.
- **New BeatSnap tab** on the osu! page, next to Download, Render and Convert. Make a practice difficulty of any map: change the rate or BPM, HP, CS, AR and OD, then Create map. Pour writes the new .osu and a matching mp3 (made with Pour's own ffmpeg) and never changes the original.
- Lock any value to keep it for every map, let AR and OD follow the rate, use Hard Rock circle size, remove spinners, change the pitch with the speed, or use high-quality mp3. Four presets keep your favourite settings. A live star rating shows for osu!standard maps.
- BeatSnap follows osu! song select by itself, for osu!lazer and osu! stable, with a pill under the tabs (Lazer, Stable or Waiting). Browse, or drop a .osu, .osz or map folder, still works. A drop-arrow lists the map's difficulties from easiest to hardest.
- osu! stable: the new difficulty and audio are saved next to the original (press F5 on song select).
- osu!lazer: Create adds the new difficulty to the same set (a backup of lazer's database is saved first), or goes through lazer's Edit externally if the database can't be written. lazer is read through tosu, which Pour only downloads (about 50 MB, once) after you click Download in the tab.
- The osu! Mode tab bar is a little wider, with room for the refresh button.
- BeatSnap follows the behaviour of [osu!beatsnap](https://github.com/ISdook/osu-beatsnap) by ISdook, credited at the bottom of the tab. Star rating uses oppai-ng (public domain).

This update has been made by ISdook.
