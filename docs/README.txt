Pour - video & audio downloader for your tray
=============================================

NEW IN 1.12.0
- osu! Mode is now an optional download, so Pour stays small and not everyone has to carry it. Pour.exe is about 1.4 MB, smaller than before, and the osu! parts add nothing to it. If you don't play osu!, you never download them. If you do, Settings has a Download button for osu! Mode (about 2.4 MB, with progress and a retry if it fails); when it finishes the button turns into the usual switch and osu! Mode works at once, without restarting. The pink theme, Download, Render, Convert and BeatSnap are all in that download. If you had osu! Mode on, click Download once. It comes from this release (Pour-osu-mode-1.12.0.zip) and always matches your version of Pour.
- New BeatSnap tab on the osu! page (osu! Mode on), next to Download, Render and Convert. Make a practice difficulty of any map: change the rate or BPM, HP, CS, AR and OD, then Create map. Pour writes the new .osu and a matching mp3 (made with Pour's own ffmpeg) and never changes the original.
- Lock any value to keep it for every map, let AR and OD follow the rate, use Hard Rock circle size, remove spinners, change the pitch with the speed, or use high-quality mp3. Four presets keep your favourite settings. A live star rating shows for osu!standard maps.
- BeatSnap follows osu! song select by itself, for osu!lazer and osu! stable. A pill under the tabs shows Lazer, Stable or Waiting. Click a map in the game and it appears. Browse, or drop a .osu, .osz or map folder, still works. A drop-arrow lists the map's difficulties from easiest to hardest.
- osu! stable: the new difficulty and audio are saved next to the original (press F5 on song select).
- osu!lazer: Create adds the new difficulty to the same set (a backup of lazer's database is saved first), or goes through lazer's Edit externally if the database can't be written. lazer is read through tosu, which Pour only downloads (about 50 MB, once) after you click Download in the tab.
- The osu! Mode tab bar is a little wider, with room for the refresh button.
- BeatSnap follows the behaviour of osu!beatsnap by ISdook (https://github.com/ISdook/osu-beatsnap), credited at the bottom of the tab. Star rating uses oppai-ng (public domain).
- This update has been made by ISdook.

NEW IN 1.11.0
- New Copy button on finished downloads (next to Play, Open folder and Remove): copies the video, audio, GIF or playlist files right to your clipboard so you can paste them straight into Discord, WhatsApp or Explorer.
- Drag any finished download straight out of Pour into Discord, Explorer or another app without closing Pour.
- Much sharper Arabic and mixed Arabic/English titles in the download list, using Noto Sans Arabic alongside Lexend with crisp grayscale text across Dark, OLED and Light themes.

NEW IN 1.10.0
- New "Save preset" button next to Convert: it saves your whole mix, the picked parts and the tweaks, as one preset. Click it in Presets (or "Use a whole preset") to get the same mix back, even if the skins it came from are gone.
- Fixed: putting Pour away no longer cancels a skin conversion. It keeps going, the tray ring shows how far it is, and a notification tells you when it's done.
- Fixed: changing hitsound volume no longer breaks the silent sounds some skins use to mute things.

NEW IN 1.9.0
- New Convert tab on the osu! page (osu! Mode on), next to Download and Render. It changes skins for stable and lazer.
- Mix: pick one skin or several, then swap in hitsounds, menu sounds, interface, cursor or gameplay from another skin or a saved preset.
- Tweaks: mute sounds, change hitsound volume, hide judgements and HUD bits, resize the cursor, set combo and slider colours, or remove taiko, catch and mania files. Tweaks reset each time you start Pour.
- You get a new copy by default, in your stable Skins folder or as a .osk. "Replace in place" saves a backup first, and the Backups tab puts the old skin back.
- Presets: keep the parts you like from any skin and use them again, export them as .osk, rename or delete them.
- Fixed: rendered videos no longer replace your skin's colours with rainbow colours.
- Fixed: rendered videos no longer show a thin square frame in the middle.
- Fixed: during breaks, rendered videos now follow your background dim setting (a little lighter than during play).
- In stable, press Ctrl+Shift+Alt+S to reload skins after converting.

NEW IN 1.8.0
- New pin button at the top of Pour, the same as Pulp's. Pin it and Pour stays open when you click somewhere else. Pour remembers it.
- A pinned Pour still hides with Esc or a click on the tray icon (and with the close button when osu! Mode is on).
- Opening a file or folder picker no longer lets Pour disappear behind it, and Alt+F4 now just hides Pour.

NEW IN 1.7.0
- Paste an osu! beatmap link and Pour downloads it from a mirror and imports it into osu!. Maps come without their background video unless you switch that on.
- Skins too: direct .osk links, GitHub releases and Google Drive. Mega, MediaFire and other sites get an "Open in browser" button.
- Works with the normal link box, drag and drop, the copy notification and Ctrl+Alt+D.
- With osu! Mode on, the osu! page now has Download and Render at the top. Download lets you pick Auto, Lazer, Stable or Both.
- Pour never starts your game on its own. With lazer closed, downloads show "Waiting" and are all imported once you open it. Switch on "Open lazer to import" if you want Pour to start it.
- If stable is closed, maps wait in its Songs folder and load next time.

NEW IN 1.6.0
- New Light theme alongside Dark and OLED black, plus collapsible sidebar navigation and draggable window placement when osu! Mode is on.
- New off-by-default osu! Mode in Settings: picks up the newest osu! standard .osr replay (Stable or Lazer), downloads missing beatmaps from mirrors, and renders MP4s locally with danser-go + ffmpeg.
- Render as link and Copy link upload directly to Catbox (with Litterbox fallback) so videos embed inline in Discord, with live progress and auto-sizing when needed.
- Skin dropdown with Lazer .osk support, curated minimal skins you can install in one click, Clean play toggle (hitsounds only), and Copy video.

NEW IN 1.5
- New "OLED black" switch in Settings: a pure black look, the same as Minibar's OLED theme. It changes right away and is off by default.

NEW IN 1.4
- New GIF option next to MP4 and MP3. Pick From and To times, up to 60 seconds, and Pour saves just that part as a GIF.
- Works with Pour & open, so the GIF can open as soon as it is ready.

NEW IN 1.3
- New look: Lexend, the same font as Minibar, with sharper text.
- New Settings box (gear icon) with clear switches, replacing the old menu.
- New "Pour & open" button (or Ctrl+Enter): the video or song opens by itself when it finishes. A playlist opens its folder. Several links open the download folder once, after the last one.
- Fixed: notification clicks that sometimes did nothing.
- Fixed: Cancel could freeze the window for a few seconds.
- Fixed: Retry could open the previous file or show old playlist numbers.
- Fixed: clicks left over from a closed menu could press a button.
- Fixed: links copied with a comma or dot at the end failed.
- Fixed: Start with Windows stopped working after moving Pour to another folder.
- Fixed: with clipboard watching off, Pour no longer reads the clipboard while closed.

NEW IN 1.2.1
- Bolder tray icon: a solid terracotta disc with a white dripper (dark disc + progress ring while downloading,
  green when done, red on an error), easy to spot and click.

NEW IN 1.2
- Smooth scrolling in the download list (touchpads scroll by the pixel).
- "Pour.exe --exit" closes a running Pour cleanly (Minibar uses it for Stop and updates).
- App icon is the dripper logo built in (no icon swap needed).

Start: double-click Pour.exe (keep it in this folder, e.g. Downloads\Pour).
First launch downloads yt-dlp + ffmpeg (~150 MB, one time) into
%LOCALAPPDATA%\Pour\bin. The footer shows progress. Links you add meanwhile wait in the queue.

Using it
- Left-click the tray icon (ring + arrow) to open the panel.
- Paste one or more links, pick MP4/MP3 and Best / 2K / 1080p / 720p, hit Pour (or Enter).
- "Pour & open" (or Ctrl+Enter) does the same, then opens the result when it finishes.
- Copy a link anywhere -> a notification pops up -> click it to pour.
- Ctrl+Alt+D pours whatever link is on your clipboard instantly.
- Drag links from the browser onto the panel, or drag finished downloads out into Discord or Explorer.
- Pin button (top of the panel): Pour stays open when you click somewhere else.
- Hover a row for cancel / open / copy file / show in folder / retry. Right-click for more.
- "Whole playlist" saves playlists into their own subfolder, numbered.
- Gear icon: Settings for download folder, clipboard watching, cover art + info,
  start with Windows, downloads at once, update yt-dlp.

Files save to Downloads\Pour by default. The tray ring fills amber while downloading,
then flashes green when done (red if something failed).

If a site suddenly stops working: gear icon -> "Update now".
DRM-protected services (Netflix, Spotify, Shahid, etc.) can't be downloaded.

Code: github.com/iiiPingo/Pour (C#, .NET Framework 4.8, no install needed on Windows 10/11).
Fonts: Lexend and Noto Sans Arabic, SIL Open Font License 1.1 (see FONT-LICENSE.txt).
