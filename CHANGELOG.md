# Changelog

The release notes for older versions are in `docs/README.txt` and on the [Releases](../../releases) page.

## 1.12.0

- **tosu (about 50 MB) is an optional download.** osu! Mode is built into Pour, with BeatSnap, Render and Convert ready as soon as you switch it on. Only following osu!lazer live needs tosu, and it is not in the Pour download. Press **Download tosu** in the BeatSnap tab or in Settings > Live beatmap detection: it shows progress, offers Retry if the download fails, and live detection starts the moment it finishes. When tosu is installed Settings shows Installed, and **Remove** deletes it to free the space. Without tosu, manual selection (Browse, drop), editing, presets, Download, Render, Convert and following osu! stable all work.
- **New BeatSnap tab** on the osu! page, next to Download, Render and Convert. Make a practice difficulty of any map: change the rate or BPM, HP, CS, AR and OD, then Create map. Pour writes the new .osu and a matching mp3 (made with Pour's own ffmpeg) and never changes the original.
- Lock any value to keep it for every map, let AR and OD follow the rate, use Hard Rock circle size, remove spinners, change the pitch with the speed, or use high-quality mp3. Four presets keep your favourite settings. A live star rating shows for osu!standard maps.
- BeatSnap follows osu! song select by itself, for osu!lazer and osu! stable, with a pill under the tabs (Lazer, Stable or Waiting). Browse, or drop a .osu, .osz or map folder, still works. A drop-arrow lists the map's difficulties from easiest to hardest.
- osu! stable: the new difficulty and audio are saved next to the original (press F5 on song select).
- osu!lazer: Create adds the new difficulty to the same set (a backup of lazer's database is saved first), or goes through lazer's Edit externally if the database can't be written. lazer is read through tosu (see the first item).
- The osu! Mode tab bar is a little wider, with room for the refresh button.
- BeatSnap follows the behaviour of [osu!beatsnap](https://github.com/ISdook/osu-beatsnap) by ISdook, credited at the bottom of the tab. Star rating uses oppai-ng (public domain).

This update has been made by ISdook.
