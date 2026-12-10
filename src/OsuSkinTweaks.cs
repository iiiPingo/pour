using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pour
{
    enum TriState { Keep, On, Off }

    // optional changes applied on top of (or without) presets; everything starts off
    sealed class TweakSet
    {
        public bool MuteComboBreak, MuteSliders, MuteFailSection;
        public int GainDb;                      // -12..12
        public bool Normalize;
        public bool HideLowHits, Hide300, HideLighting, HideComboBursts, HideFollowPoints, HideSliderEnds, HideScorebar;
        public int CursorPercent = 100;         // 50..200
        public TriState CursorExpand, CursorRotate;
        public bool NoTrail, SmoothTrail;
        public readonly Color?[] Combo = new Color?[4];
        public Color? SliderBorder, SliderTrack;
        public bool StripModes;

        static int Count(params bool[] on) => on.Count(b => b);
        public int AudioCount => Count(MuteComboBreak, MuteSliders, MuteFailSection, GainDb != 0, Normalize);
        public int HudCount => Count(HideLowHits, Hide300, HideLighting, HideComboBursts, HideFollowPoints, HideSliderEnds, HideScorebar);
        public int CursorCount => Count(CursorPercent != 100, CursorExpand != TriState.Keep, CursorRotate != TriState.Keep, NoTrail, SmoothTrail);
        public int ColourCount => Combo.Count(c => c.HasValue) + Count(SliderBorder.HasValue, SliderTrack.HasValue);
        public int SlimCount => Count(StripModes);
        public int Total => AudioCount + HudCount + CursorCount + ColourCount + SlimCount;
        public bool Any => Total > 0;
        public bool NeedsFfmpeg => GainDb != 0 || Normalize;

        static System.Reflection.FieldInfo[] Plain => typeof(TweakSet).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(f => f.FieldType == typeof(bool) || f.FieldType == typeof(int) || f.FieldType == typeof(TriState)).ToArray();

        public void CopyFrom(TweakSet other)
        {
            foreach (var f in Plain) f.SetValue(this, f.GetValue(other));
            for (int i = 0; i < Combo.Length; i++) Combo[i] = other.Combo[i];
            SliderBorder = other.SliderBorder;
            SliderTrack = other.SliderTrack;
        }

        public TweakSet Clone()
        {
            var t = new TweakSet();
            t.CopyFrom(this);
            return t;
        }

        // only what differs from "off" is written, as readable key=value lines
        public List<string> ToLines()
        {
            var off = new TweakSet();
            var lines = Plain.Where(f => !Equals(f.GetValue(this), f.GetValue(off)))
                .Select(f => f.Name + "=" + Convert.ToString(f.GetValue(this), CultureInfo.InvariantCulture)).ToList();
            Action<string, Color?> colour = (key, c) => { if (c is Color v) lines.Add(key + "=#" + v.R.ToString("X2") + v.G.ToString("X2") + v.B.ToString("X2")); };
            for (int i = 0; i < Combo.Length; i++) colour("Combo" + (i + 1), Combo[i]);
            colour("SliderBorder", SliderBorder);
            colour("SliderTrack", SliderTrack);
            return lines;
        }

        // lines that make no sense (a hand edit, a newer version) are skipped
        public static TweakSet FromLines(IEnumerable<string> lines)
        {
            var t = new TweakSet();
            var plain = Plain;
            foreach (var line in lines)
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                var f = plain.FirstOrDefault(x => x.Name == k);
                if (f != null)
                {
                    if (f.FieldType == typeof(bool)) { if (bool.TryParse(v, out var on)) f.SetValue(t, on); }
                    else if (f.FieldType == typeof(int)) { if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) f.SetValue(t, n); }
                    else if (Enum.TryParse(v, out TriState state) && Enum.IsDefined(typeof(TriState), state)) f.SetValue(t, state);
                }
                else if (Theme.TryHex(v, out var c))
                {
                    if (k == "SliderBorder") t.SliderBorder = c;
                    else if (k == "SliderTrack") t.SliderTrack = c;
                    else for (int n = 0; n < t.Combo.Length; n++) if (k == "Combo" + (n + 1)) t.Combo[n] = c;
                }
            }
            t.GainDb = Math.Max(-12, Math.Min(12, t.GainDb));
            t.CursorPercent = Math.Max(50, Math.Min(200, t.CursorPercent));
            return t;
        }

        static readonly string[] SliderSounds = { "sliderslide", "slidertick", "sliderwhistle" };
        static readonly string[] Banks = { "normal", "soft", "drum" };

        public void Apply(string dir, OsuSkinIni ini, string ffmpegExe, List<string> notes, CancellationToken ct = default(CancellationToken))
        {
            // volume first, so a muted sound stays muted
            if (NeedsFfmpeg) ChangeVolume(dir, ffmpegExe, GainDb, Normalize, notes, ct);

            if (MuteComboBreak) Mute(dir, "combobreak");
            if (MuteSliders) Mute(dir, Banks.SelectMany(b => SliderSounds.Select(n => b + "-" + n)).ToArray());
            if (MuteFailSection) Mute(dir, "failsound", "sectionpass", "sectionfail", "spinnerspin", "spinnerbonus");

            if (HideLowHits) Hide(dir, "hit0", "hit50", "hit100", "hit100k");
            if (Hide300) Hide(dir, "hit300", "hit300g", "hit300k");
            if (HideLighting) Hide(dir, "lighting");
            if (HideComboBursts) Hide(dir, "comboburst");
            if (HideFollowPoints) Hide(dir, "followpoint");
            if (HideSliderEnds) Hide(dir, "sliderendcircle", "sliderendcircleoverlay");
            if (HideScorebar)
            {
                RemoveRoot(dir, s => s.StartsWith("scorebar-", StringComparison.Ordinal), OsuSkinManifest.ImageExts);
                foreach (var n in new[] { "scorebar-bg", "scorebar-colour", "scorebar-ki", "scorebar-kidanger", "scorebar-kidanger2", "scorebar-marker" })
                    Blank(dir, n);
            }

            if (CursorPercent != 100) ScaleCursor(dir, CursorPercent / 100f, notes);
            if (CursorExpand != TriState.Keep) { ini.EnsureGeneral(); ini.Set("General", "CursorExpand", CursorExpand == TriState.On ? "1" : "0"); }
            if (CursorRotate != TriState.Keep) { ini.EnsureGeneral(); ini.Set("General", "CursorRotate", CursorRotate == TriState.On ? "1" : "0"); }
            if (NoTrail)
            {
                RemoveRoot(dir, s => s == "cursortrail", OsuSkinManifest.ImageExts);
                Blank(dir, "cursortrail");
                File.WriteAllBytes(Path.Combine(dir, "cursortrail@2x.png"), OsuPaths.TransparentPng1x1);
            }
            else if (SmoothTrail && !RootFiles(dir, s => s == "cursormiddle", OsuSkinManifest.ImageExts).Any())
                Blank(dir, "cursormiddle");

            if (Combo.Any(c => c.HasValue))
            {
                for (int i = 1; i <= 8; i++) ini.Remove("Colours", "Combo" + i);
                int n = 1;
                foreach (var c in Combo.Where(c => c.HasValue)) ini.Set("Colours", "Combo" + n++, Rgb(c.Value));
            }
            if (SliderBorder.HasValue) ini.Set("Colours", "SliderBorder", Rgb(SliderBorder.Value));
            if (SliderTrack.HasValue) ini.Set("Colours", "SliderTrackOverride", Rgb(SliderTrack.Value));

            if (StripModes) RemoveOtherModes(dir, ini);
        }

        static string Rgb(Color c) => c.R + "," + c.G + "," + c.B;

        // top-level files of one element; the stem passed to the filter has no extension, @2x or frame number
        static IEnumerable<string> RootFiles(string dir, Func<string, bool> element, string[] exts) =>
            Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly).Where(f =>
            {
                string name = Path.GetFileName(f);
                if (!exts.Contains(Path.GetExtension(name).ToLowerInvariant())) return false;
                string stem = OsuSkinManifest.Stem(name);
                return element(stem) || element(Regex.Replace(stem, @"-\d+$", ""));
            });

        static void RemoveRoot(string dir, Func<string, bool> element, string[] exts)
        {
            foreach (var f in RootFiles(dir, element, exts).ToList()) File.Delete(f);
        }

        static void Mute(string dir, params string[] names)
        {
            foreach (var n in names)
            {
                RemoveRoot(dir, s => s == n, OsuSkinManifest.AudioExts);
                File.WriteAllBytes(Path.Combine(dir, n + ".wav"), OsuPaths.SilentWav44);
            }
        }

        static void Blank(string dir, string name) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), OsuPaths.TransparentPng1x1);

        static void Hide(string dir, params string[] names)
        {
            foreach (var n in names)
            {
                RemoveRoot(dir, s => s == n, OsuSkinManifest.ImageExts);
                Blank(dir, n);
            }
        }

        static void ScaleCursor(string dir, float factor, List<string> notes)
        {
            var files = new[] { "cursor", "cursormiddle" }
                .SelectMany(n => new[] { n + ".png", n + "@2x.png", n + ".jpg", n + "@2x.jpg" })
                .Select(n => Path.Combine(dir, n)).Where(File.Exists).ToList();
            if (!files.Any(f => Path.GetFileName(f).StartsWith("cursor", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("cursormiddle", StringComparison.OrdinalIgnoreCase)))
                notes?.Add("Uses the default cursor, so there was nothing to resize");
            foreach (var f in files)
            {
                try { ScaleImage(f, factor); }
                catch (Exception ex) { Log.Crash(ex); notes?.Add("Couldn't resize " + Path.GetFileName(f)); }
            }
        }

        public static void ScaleImage(string path, float factor)
        {
            byte[] data = File.ReadAllBytes(path);
            using (var ms = new MemoryStream(data))
            using (var src = Image.FromStream(ms))
            {
                if (src.Width <= 1 && src.Height <= 1) return;     // an intentionally blank element
                int w = Math.Max(1, (int)Math.Round(src.Width * factor)), h = Math.Max(1, (int)Math.Round(src.Height * factor));
                if (w > 4096 || h > 4096) throw new Exception("Image too large to resize");
                using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(dst))
                    using (var wrap = new ImageAttributes())
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        wrap.SetWrapMode(WrapMode.TileFlipXY);      // no dark fringe at the edges
                        g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
                    }
                    dst.Save(path, Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Png : ImageFormat.Jpeg);
                }
            }
        }

        static readonly Regex VolumeRx = new Regex(@"^(normal|soft|drum)-(hitnormal|hitwhistle|hitfinish|hitclap|sliderslide|slidertick|sliderwhistle)\d*$");

        // one gain for all hitsounds, so claps and whistles keep their balance; originals are only replaced on success
        static void ChangeVolume(string dir, string ffmpegExe, int gainDb, bool normalize, List<string> notes, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) throw new Exception("Volume changes need ffmpeg, which Pour is still setting up.");
            var sounds = RootFiles(dir, s => VolumeRx.IsMatch(s), OsuSkinManifest.AudioExts).Where(f => new FileInfo(f).Length > 64).ToList();
            if (sounds.Count == 0) { notes?.Add("No hitsounds to change the volume of"); return; }

            double gain = Math.Max(-12, Math.Min(12, gainDb));
            if (normalize)
            {
                double loudest = double.NegativeInfinity;
                foreach (var f in sounds)
                {
                    ct.ThrowIfCancellationRequested();
                    OsuSkinArchive.Run(ffmpegExe, "-hide_banner -nostats -i \"" + f + "\" -af volumedetect -f null -", dir, ct, out var log, 30000);
                    var m = Regex.Match(log, @"max_volume:\s*(-?[\d.]+) dB");
                    if (m.Success) loudest = Math.Max(loudest, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                }
                if (double.IsNegativeInfinity(loudest) || loudest < -60) notes?.Add("The hitsounds are silent, so they weren't normalized");
                else gain += -1.0 - loudest;        // loudest peak lands at -1 dB, then the slider on top
            }
            if (Math.Abs(gain) < 0.05) return;

            int failed = 0;
            string filter = "volume=" + gain.ToString("0.##", CultureInfo.InvariantCulture) + "dB";
            foreach (var f in sounds)
            {
                ct.ThrowIfCancellationRequested();
                string tmp = Path.Combine(dir, "_gain_" + Guid.NewGuid().ToString("N") + Path.GetExtension(f).ToLowerInvariant());
                try
                {
                    int code = OsuSkinArchive.Run(ffmpegExe, "-hide_banner -loglevel error -y -i \"" + f + "\" -af " + filter + " -map_metadata -1 \"" + tmp + "\"", dir, ct, out _, 30000);
                    if (code != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0) { failed++; continue; }
                    // skins mute things with sounds that hold no audio; ffmpeg writes those back unreadable,
                    // and osu! would then play its default sound. A tiny result is checked before it is used
                    if (new FileInfo(tmp).Length < 16384 && OsuSkinArchive.Run(ffmpegExe, "-v error -i \"" + tmp + "\" -f null -", dir, ct, out _, 30000) != 0) continue;
                    File.Copy(tmp, f, true);
                }
                finally { try { File.Delete(tmp); } catch { } }
            }
            if (failed > 0) notes?.Add(failed + " sound" + (failed == 1 ? "" : "s") + " couldn't be changed and kept the old volume");
        }

        static readonly Regex ManiaImageKey = new Regex(@"^(KeyImage|NoteImage|Stage|Lighting|Hit|WarningArrow)", RegexOptions.IgnoreCase);

        static void RemoveOtherModes(string dir, OsuSkinIni ini)
        {
            // pictures only mania's skin.ini blocks point at, usually in their own folder
            var mania = new HashSet<string>(ini.Entries("Mania").Where(kv => ManiaImageKey.IsMatch(kv.Key) && kv.Value.Length > 0)
                .Select(kv => kv.Value.Replace('\\', '/').Trim('/').ToLowerInvariant()));
            var prefixes = SkinPrefixes.From(ini);
            foreach (var f in OsuSkinManifest.Files(dir))
            {
                bool other = OsuSkinManifest.IsModeAsset(f);
                if (!other && mania.Count > 0 && OsuSkinManifest.IsImage(f) && OsuSkinManifest.Classify(f, prefixes) == SkinPart.None)
                    other = mania.Contains(Regex.Replace(OsuSkinManifest.Stem(f), @"-\d+$", "")) || mania.Contains(OsuSkinManifest.Stem(f));
                if (other) File.Delete(OsuSkinManifest.Full(dir, f));
            }
            ini.RemoveSection("Mania");
            ini.RemoveSection("CatchTheBeat");
            foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }
    }

    // ---------------------------------------------------------------- hear a skin's hitsounds without opening osu!
    static class OsuSkinAudio
    {
        static readonly string[] Names = { "normal-hitnormal", "normal-hitclap", "normal-hitfinish", "normal-hitwhistle", "combobreak" };

        static readonly string[] MenuNames = { "welcome", "menuhit", "menu-play-click", "menu-back-click", "menuclick", "click-short-confirm", "applause" };

        // the files a preview plays, in order; a missing normal sample falls back to the soft one
        public static List<string> PreviewFiles(string skinDir, SkinPart part = SkinPart.Hitsounds)
        {
            var found = new List<string>();
            bool menu = part == SkinPart.MenuAudio;
            foreach (var name in menu ? MenuNames : Names)
            {
                if (menu && found.Count == 4) break;
                var options = name.StartsWith("normal-") ? new[] { name, "soft-" + name.Substring(7), "drum-" + name.Substring(7) } : new[] { name };
                var file = options.SelectMany(n => new[] { ".wav", ".ogg", ".mp3" }.Select(e => Path.Combine(skinDir, n + e)))
                    .FirstOrDefault(f => File.Exists(f) && new FileInfo(f).Length > 44);
                if (file != null) found.Add(file);
            }
            return found;
        }

        static CancellationTokenSource playing;
        static SoundPlayer player;
        static readonly object Gate = new object();

        public static bool IsPlaying => playing != null;

        public static void Stop()
        {
            lock (Gate)
            {
                try { playing?.Cancel(); player?.Stop(); } catch { }
                playing = null;
            }
        }

        // done runs on a worker thread with a message when there was nothing to hear
        public static void Play(string source, string ffmpegExe, SkinPart part, Action<string> done)
        {
            Stop();
            var cts = new CancellationTokenSource();
            lock (Gate) playing = cts;
            Task.Run(() =>
            {
                string work = null, message = null;
                try
                {
                    string dir = source;
                    if (!Directory.Exists(source))
                    {
                        work = OsuSkinArchive.NewWork();
                        dir = Path.Combine(work, "skin");
                        OsuSkinArchive.Open(source, dir, cts.Token);
                    }
                    var files = PreviewFiles(dir, part);
                    if (files.Count == 0) message = "No sounds of its own here: osu! uses the default ones";
                    else if (work == null) work = OsuSkinArchive.NewWork();
                    int played = 0;
                    foreach (var f in files)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        if (TryPlay(f)) played++;
                        else if (!string.IsNullOrEmpty(ffmpegExe) && File.Exists(ffmpegExe))
                        {
                            // ogg, mp3 and unusual wav files are decoded to a plain wav first
                            string wav = Path.Combine(work, "p" + played + "-" + Path.GetFileNameWithoutExtension(f) + ".wav");
                            if (OsuSkinArchive.Run(ffmpegExe, "-hide_banner -loglevel error -y -t 4 -i \"" + f + "\" -c:a pcm_s16le \"" + wav + "\"", work, cts.Token, out _, 20000) == 0 && TryPlay(wav)) played++;
                        }
                        if (cts.Token.WaitHandle.WaitOne(180)) break;
                    }
                    if (played == 0 && files.Count > 0) message = "Couldn't play these sounds yet (ffmpeg is still setting up)";
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Crash(ex); message = "Couldn't play this skin"; }
                finally
                {
                    OsuSkinArchive.Delete(work);
                    lock (Gate) if (playing == cts) playing = null;
                    try { done?.Invoke(message); } catch (Exception ex) { Log.Crash(ex); }
                }
            });
        }

        static bool TryPlay(string file)
        {
            if (!file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                using (var p = new SoundPlayer(file))
                {
                    p.Load();
                    lock (Gate) player = p;
                    p.PlaySync();
                    lock (Gate) player = null;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
