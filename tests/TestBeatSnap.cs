using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Pour
{
    // BeatSnap: the maths and rules ported from osu!beatsnap (same expected values) and the export.
    // The add-on around them (install, uninstall, switching off) is in TestBeatSnapAddon.cs
    static partial class Tests
    {
        static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

        static string BsFixture(int mode = 0, string version = "Insane", string tags = "tag1 tag2") => @"osu file format v14

[General]
AudioFilename: audio.mp3
PreviewTime: 10000
Mode: " + mode + @"
CustomUnknownKey: keep me

[Editor]
Bookmarks: 1000,2000

[Metadata]
Title:Test Song: Remix?
Artist:Some Artist
Creator:Mapper
Version:" + version + @"
Tags:" + tags + @"
BeatmapID:123
BeatmapSetID:456

[Difficulty]
HPDrainRate:5
CircleSize:4
OverallDifficulty:8
ApproachRate:9
SliderMultiplier:1.4

[Events]
//Background and Video events
0,0,""bg, name.jpg"",0,0
Video,500,""video.avi"",0,0
2,20000,25000

[TimingPoints]
1000,500,4,2,0,60,1,0
5000,-50,4,2,0,60,0,0
10000,400,4,2,0,60,1,1

[Colours]
Combo1 : 255,0,0

[Variables]
$x=5

[HitObjects]
256,192,1000,5,0,0:0:0:0:
100,100,2000,2,0,L|200:100,1,100,0|0,0:0|0:0,0:0:0:0:
256,192,3000,12,0,6000,0:0:0:0:
300,300,20001,1,0,0:0:0:0:
64,128,30001,1,0,0:0:0:0:
";

        static void BsEngineTests(string tmp)
        {
            BsMathTests();
            BsMapTests();
            BsEditorTests();
            BsAudioTests();
            BsExportTests(tmp);
        }

        static void BsMathTests()
        {
            Check("bs: AR to ms", BsMath.ArToMs(0) == 1800 && BsMath.ArToMs(5) == 1200 && BsMath.ArToMs(9) == 600 && BsMath.ArToMs(10) == 450 && BsMath.ArToMs(11) == 300);
            Check("bs: ms to AR quirks", BsMath.MsToAr(0m) == 300m && BsMath.MsToAr(2000m) == 0m && BsMath.MsToAr(1200m) == 5m && BsMath.MsToAr(1192.5m) == 5.0m);
            var ar = new[] { new[] { "9", "1.5", "10.3" }, new[] { "5", "1.5", "7.7" }, new[] { "8", "1.5", "9.7" }, new[] { "10", "1.5", "11" }, new[] { "10", "1", "10" },
                new[] { "0", "1", "0" }, new[] { "3", "0.75", "0" }, new[] { "9", "1.1", "9.4" }, new[] { "10", "2", "11" }, new[] { "7", "0.5", "0" } };
            Check("bs: scaled AR golden values", ar.All(t => BsMath.ScaledAr(D(t[0]), D(t[1])) == D(t[2])));
            var od = new[] { new[] { "8", "1.5", "9.8" }, new[] { "5", "1.5", "7.8" }, new[] { "10", "1.5", "11" }, new[] { "9", "1.1", "9.4" }, new[] { "0", "1", "0" },
                new[] { "7", "0.75", "4.9" }, new[] { "10", "1", "10" }, new[] { "6", "1.25", "7.4" }, new[] { "4", "1.5", "7.1" } };
            Check("bs: scaled OD golden values", od.All(t => BsMath.ScaledOd(D(t[0]), D(t[1])) == D(t[2])));
            Check("bs: hard rock CS is not clamped", BsMath.HardRockCs(4m) == 5.2m && BsMath.HardRockCs(8.5m) == 11.05m);
            Check("bs: pre-DoubleTime AR inverse", BsMath.ScaledAr(10.5m, 1m / 1.5m) == 9.3m);
            bool refused = false;
            try { BsMath.ScaledAr(8m, 0m); } catch (ArgumentOutOfRangeException) { refused = true; }
            Check("bs: a rate of zero is refused", refused);
            Check("bs: file names lose forbidden characters", BsMath.Safe("a\"b*c\\d/e?f<g>h|i:j") == "abcdefghij" && BsMath.Safe(null) == "");
        }

        static void BsMapTests()
        {
            var m = BsMap.Parse(BsFixture(), "x.osu");
            Check("bs: map fields", m.Artist == "Some Artist" && m.Title == "Test Song: Remix?" && m.Creator == "Mapper" && m.HP == 5 && m.CS == 4 && m.AR == 9 && m.OD == 8 && m.HitCount == 5);
            Check("bs: BPM is the one that lasts longest", m.OriginalBpms.Bpm == 150m && m.OriginalBpms.Min == 120m && m.OriginalBpms.Max == 150m);
            m.SetRate(1.25m);
            Check("bs: rate scales times and red beat lengths only", m.Timing[0].Time == 800 && m.Timing[0].Beat == 400m && m.Timing[1].Beat == -50m && m.Timing[1].Time == 4000);
            Check("bs: rate truncates object times", BsMap.Parse(BsFixture(), "x").Hits.Count == 5 && Rate(1.1m).Hits[3].Time == 18182 && Rate(1.1m).Hits[0].Time == 909);
            Check("bs: rate moves preview, break and video; background stays", Rate(2m).PreviewTime == 5000 && Rate(2m).Events.Any(e => e.Kind == 'K' && e.A == 10000 && e.B == 12500) && Rate(2m).Events.Any(e => e.Kind == 'V' && e.A == 250));
            Check("bs: spinner end time moves too", Rate(2m).Hits[2].Serialize() == "256,192,1500,12,0,3000,0:0:0:0:");
            Check("bs: rate is drift free", Rate(1.1m).Hits[3].Time == BsMap.Parse(BsFixture(), "x").Also(x => { x.SetRate(1.7m); x.SetRate(1.1m); }).Hits[3].Time);
            var legacy = BsMap.Parse("osu file format v5\r\n\r\n[General]\r\nAudioFilename: old.mp3\r\n\r\n[Difficulty]\r\nOverallDifficulty:6\r\n\r\n[TimingPoints]\r\n0,600,4,1,0,70\r\n3000,-100,4,1,0,70\r\n\r\n[HitObjects]\r\n5,5,1000,1,0\r\n", "o");
            Check("bs: old map: AR is OD, red line decided by sign", legacy.AR == 6 && legacy.Src.Timing[0].Uninherited && !legacy.Src.Timing[1].Uninherited);
            string text = m.Serialize();
            Check("bs: writes UTF-8 header and keeps what it doesn't understand",
                text.StartsWith("osu file format v14\r\n") && text.Contains("CustomUnknownKey: keep me") && text.Contains("Combo1 : 255,0,0") && text.Contains("[Variables]\r\n$x=5")
                && text.Contains("0,0,\"bg, name.jpg\",0,0") && text.Contains("Video,400,\"video.avi\"") && !text.Contains("video.avi\",0,0"));
            Check("bs: writes the new numbers", text.Contains("PreviewTime: 8000") && text.Contains("800,400,4,2,0,60,1,0"));
            var back = BsMap.Parse(text, "y");
            Check("bs: round trip", back.Artist == m.Artist && back.HitCount == 5 && back.HP == 5);
            var noSpin = Rate(1.5m); noSpin.RemoveSpinners();
            Check("bs: no spinners survives a rate change", noSpin.HitCount == 4 && Rate(1.5m).Also(x => { x.RemoveSpinners(); x.SetRate(2m); }).HitCount == 4);
            bool bad = false;
            try { BsMap.Parse("hello", "z"); } catch (BsParseException) { bad = true; }
            Check("bs: not a map is refused", bad);
            Check("bs: mode", BsMap.Parse(BsFixture(3), "m").Mode == BsMode.Mania && !BsMap.Parse(BsFixture(1), "m").StdOrCatch && BsMap.Parse(BsFixture(2), "m").StdOrCatch);
            Check("bs: generated tags", BsMap.Parse(BsFixture(0, "x", "a osutrainer"), "g").Generated && !m.Generated);
        }

        static BsMap Rate(decimal r) { var m = BsMap.Parse(BsFixture(), "x.osu"); m.SetRate(r); return m; }
        static T Also<T>(this T x, Action<T> a) { a(x); return x; }

        static BsEditor BsLoaded0(int mode = 0)
        {
            var e = new BsEditor();
            e.Load(BsMap.Parse(BsFixture(mode), "C:\\songs\\a\\x.osu"));
            return e;
        }

        static void BsEditorTests()
        {
            var e = BsLoaded0();
            Check("bs: loads ready and unchanged", e.Ready && !e.Different && e.Rate == 1m);
            e.SetRate(1.5m);
            Check("bs: rate scales AR and OD", e.New.AR == 10.3m && e.New.OD == 9.8m && e.Different);
            Check("bs: BPM follows the rate", e.New.Bpms.Bpm == 225m);
            e.SetAR(9.5m);
            e.SetRate(1.2m);
            Check("bs: a hand-set AR stops scaling, OD keeps scaling", e.New.AR == 9.5m && !e.ScaleAR && e.New.OD == BsMath.ScaledOd(8m, 1.2m));
            e.SetScaleAR(true);
            Check("bs: scaling AR again follows the rate", e.New.AR == BsMath.ScaledAr(9m, 1.2m));
            e.SetBpm(180);
            Check("bs: typed BPM sets the rate", e.Rate == 1.2m && e.New.Bpms.Bpm == 180m);
            Check("bs: below 0.1 is refused, above 5 is clamped", !e.SetRate(0.05m) && e.Rate == 1.2m && e.SetRate(9m) && e.Rate == 5m);
            e.Reset();
            Check("bs: reset goes back to the original", !e.Different && e.Rate == 1m && e.New.AR == 9m && e.New.Bpms.Bpm == 150m && e.ScaleAR && e.ScaleOD);

            e.SetHP(7m); e.LockHP(true); e.SetCS(5m); e.LockCS(true); e.SetRate(1.1m);
            var e2 = new BsEditor { HpLocked = e.HpLocked, LockedHP = e.LockedHP, CsLocked = e.CsLocked, LockedCS = e.LockedCS, Rate = e.Rate };
            e2.Load(BsMap.Parse(BsFixture(), "n"));
            Check("bs: locks and rate carry over to the next map", e2.New.HP == 7m && e2.New.CS == 5m && e2.Rate == 1.1m && e2.New.AR == BsMath.ScaledAr(9m, 1.1m));
            e.LockHP(false);
            Check("bs: unlocking HP goes back to the original", e.New.HP == 5m);

            e = BsLoaded0();
            e.SetHardRock(true);
            Check("bs: hard rock circle size", e.New.CS == 5.2m);
            e.SetCS(4.5m);
            Check("bs: moving CS turns hard rock off", !e.HardRock);

            e = BsLoaded0(3);
            e.SetRate(1.5m);
            Check("bs: mania keeps CS and AR", e.New.CS == 4m && e.New.AR == 9m && e.New.OD == 9.8m);

            e = BsLoaded0();
            e.NoSpin = true;
            Check("bs: no spinners alone counts as a change", e.Different);
            e.NoSpin = false;
            e.SetRate(1.5m); e.SetHP(6m); e.LockHP(true); e.Pitch = true;
            e.SaveProfile(2);
            Check("bs: preset keeps rate, locks and toggles", e.Profiles[2].Rate == 1.5m && e.Profiles[2].HpLocked && e.Profiles[2].HP == 6m && e.Profiles[2].Pitch && e.Profiles[2].ScaleAR);
            e.Reset(); e.Pitch = false;
            e.LoadProfile(2);
            Check("bs: loading a preset brings it back", e.Rate == 1.5m && e.New.HP == 6m && e.Pitch && e.New.AR == 10.3m);

            e.Profiles[1].Name = "Practice";
            BsStore.Save(e);
            var back = new BsEditor();
            BsStore.Load(back);
            Check("bs: presets and settings are kept on disk", back.Profiles[1].Name == "Practice" && back.Profiles[2].Rate == 1.5m && back.Profiles[2].HpLocked && back.Pitch && back.HpLocked && back.LockedHP == 6m);
        }

        static void BsAudioTests()
        {
            Check("bs: audio keeps the pitch with atempo", BsAudio.Filter(1.25m, false, false) == "atempo=1.25");
            Check("bs: slowing for DoubleTime", BsAudio.Filter(1.5m, true, false) == "atempo=1");
            Check("bs: a big change is chained", BsAudio.Filter(0.2m, false, false) == "atempo=0.5,atempo=0.5,atempo=0.8" && BsAudio.Filter(5m, false, false) == "atempo=2.0,atempo=2.0,atempo=1.25");
            Check("bs: pitch follows the speed", BsAudio.Filter(1.25m, false, true) == "aresample=44100,asetrate=55125,aresample=44100");
            Check("bs: pitch with DoubleTime compensation", BsAudio.Filter(1.5m, true, true).EndsWith(",atempo=0.66666667"));
            Check("bs: audio args use dots and quality", BsAudio.Args("a.mp3", "b.mp3", 1.25m, false, false, true).Contains("-q:a 2") && BsAudio.Args("a.mp3", "b.mp3", 1.25m, false, false, false).Contains("-q:a 4")
                && !BsAudio.Args("a.mp3", "b.mp3", 1.25m, false, false, false).Contains("1,25"));
            Check("bs: audio names", BsExport.AudioName("audio.mp3", 1.1m, false, false) == "audio 1.100x.mp3" && BsExport.AudioName("audio.mp3", 1.1m, false, true) == "audio 1.100x (pitch raised).mp3"
                && BsExport.AudioName("audio.mp3", 0.8m, false, true) == "audio 0.800x (pitch lowered).mp3" && BsExport.AudioName("audio.mp3", 1.25m, true, true) == "audio 1.250x withDT (pitch raised).mp3"
                && BsExport.AudioName("audio.mp3", 1.0005m, false, true) == "audio.mp3" && BsExport.AudioName("My Song.ogg", 1.5m, false, false) == "My Song 1.500x.mp3");
            Check("bs: oppai output is read", BsOppai.ParseStars("{\"errstr\": \"no error\", \"stars\": 5.25, \"aim_stars\": 2}") == 5.25 && BsOppai.ParseStars("{\"errstr\": \"bad\", \"stars\": 5}") == 0 && BsOppai.ParseStars("") == 0);
        }

        static void BsMetadataChecks()
        {
            var o = BsMap.Parse(BsFixture(), "o");
            var n = o.Clone(); n.SetRate(1.1m); n.AR = BsMath.ScaledAr(o.AR, 1.1m); n.OD = BsMath.ScaledOd(o.OD, 1.1m);
            var x = n.Clone();
            BsExport.ModifyMetadata(x, n, o, false, false);
            Check("bs: version names the rate and BPM", x.Version == "Insane 1.1x (165bpm)" && x.Tags == "tag1 tag2 osubeatsnap" && x.AudioFilename == "audio 1.100x.mp3"
                && x.OutputFileName == "Some Artist - Test Song Remix (Mapper) [Insane 1.1x (165bpm)].osu");
            n.HP = 6m; n.CS = 4.5m; n.AR = 9.7m; n.OD = 10.4m;
            x = n.Clone();
            BsExport.ModifyMetadata(x, n, o, false, false);
            Check("bs: version lists changed values", x.Version == "Insane 1.1x (165bpm) HP6 CS4.5 AR9.7 OD10.4");
        }

        static void BsExportTests(string tmp)
        {
            BsMetadataChecks();
            string ff = Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
            bool haveFfmpeg = File.Exists(ff);
            string songs = Path.Combine(tmp, "Songs"), map = Path.Combine(songs, "1 Some Artist - Test Song");
            Directory.CreateDirectory(map);
            string osu = Path.Combine(map, "Some Artist - Test Song Remix (Mapper) [Insane].osu");
            File.WriteAllText(osu, BsFixture(), new UTF8Encoding(true));
            File.WriteAllBytes(Path.Combine(map, "bg, name.jpg"), new byte[] { 1, 2, 3 });
            string audio = Path.Combine(map, "audio.mp3");
            if (haveFfmpeg)
            {
                var psi = new ProcessStartInfo(ff, "-y -hide_banner -f lavfi -i sine=frequency=440:duration=4 -c:a libmp3lame \"" + audio + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                using (var pr = Process.Start(psi)) { pr.StandardError.ReadToEnd(); pr.WaitForExit(); }
            }
            else File.WriteAllBytes(audio, new byte[] { 1 });

            var res = BsLoader.Resolve(map);
            Check("bs: a map folder opens", res.Map != null && res.Diffs.Count == 1 && res.Dir == map);
            Check("bs: a .osu opens", BsLoader.Resolve(osu).Map != null && BsLoader.Resolve(Path.Combine(map, "nope.osu")).Error != null);

            var ed = new BsEditor();
            ed.Load(res.Map);
            string problem = null;
            try { BsExport.Run(ed, map, songs, Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None); } catch (Exception ex) { problem = ex.Message; }
            Check("bs: an unchanged map is refused rather than overwriting the original", problem != null && problem.Contains("overwrite") && File.ReadAllText(osu) == BsFixture());

            ed.SetRate(1.25m);
            ed.SetHP(6m);
            var progress = new List<double>();
            BsResult r = null;
            problem = null;
            try { r = BsExport.Run(ed, map, songs, Path.Combine(tmp, "out"), ff, (m, p) => progress.Add(p), CancellationToken.None); } catch (Exception ex) { problem = ex.Message; }
            if (haveFfmpeg)
            {
                Check("bs: export inside Songs writes next to the original (" + problem + ")", r != null && !r.Standalone && File.Exists(r.OsuPath) && Path.GetDirectoryName(r.OsuPath) == map);
                Check("bs: the original map and audio are untouched", File.ReadAllText(osu) == BsFixture() && new FileInfo(audio).Length > 1000);
                if (r != null)
                {
                    var made = BsMap.ParseFile(r.OsuPath);
                    Check("bs: new difficulty has the new numbers", made.Version == "Insane 1.25x (188bpm) HP6" && made.HP == 6m && made.Generated && made.AudioFilename == "audio 1.250x.mp3" && made.Hits[0].Time == 800
                        && made.BeatmapID == 123);
                    string newAudio = Path.Combine(map, made.AudioFilename);
                    Check("bs: new audio exists and is 1.25x shorter", File.Exists(newAudio) && AudioSeconds(ff, newAudio) is double secs && secs > 3.0 && secs < 3.5);
                    Check("bs: progress ends at 1", progress.Count > 0 && progress.Last() == 1 && progress.All(p => p >= 0 && p <= 1));
                    var again = BsLoader.Resolve(r.OsuPath);
                    Check("bs: opening the generated difficulty goes back to its original", again.Map != null && again.Map.Version == "Insane" && again.Map.Filename == Path.GetFullPath(osu));
                    ed.Pitch = true; ed.SetRate(1.1m);
                    var r2 = BsExport.Run(ed, map, songs, Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None);
                    Check("bs: pitch change names the audio", File.Exists(Path.Combine(map, "audio 1.100x (pitch raised).mp3")) && r2.AudioMade);
                    var r3 = BsExport.Run(ed, map, songs, Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None);
                    Check("bs: the same settings again reuse the audio", !r3.AudioMade);
                }
            }
            else Check("bs: export skipped, ffmpeg isn't installed here", true);

            // outside the Songs folder: a stand-alone .osz, never the folder itself
            string other = Path.Combine(tmp, "elsewhere", "map");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "x [Insane].osu"), BsFixture(), new UTF8Encoding(true));
            File.Copy(audio, Path.Combine(other, "audio.mp3"));
            File.WriteAllBytes(Path.Combine(other, "bg, name.jpg"), new byte[] { 1 });
            var ed2 = new BsEditor();
            ed2.Load(BsLoader.Resolve(other).Map);
            ed2.NoSpin = true;
            string oszDir = Path.Combine(tmp, "osz");
            if (haveFfmpeg)
            {
                var ro = BsExport.Run(ed2, other, songs, oszDir, ff, (m, p) => { }, CancellationToken.None);
                Check("bs: outside Songs makes a .osz and leaves the folder alone", ro.Standalone && File.Exists(ro.OszPath) && Directory.GetFiles(other, "*.osu").Length == 1 && !File.Exists(Path.Combine(other, "audio 1.000x.mp3")));
                using (var z = ZipFile.OpenRead(ro.OszPath))
                {
                    var names = z.Entries.Select(e => e.FullName).ToList();
                    Check("bs: the .osz has one difficulty, the audio and the picture", names.Count(n => n.EndsWith(".osu")) == 1 && names.Contains("audio.mp3") && names.Contains("bg, name.jpg") && names.Any(n => n.Contains("nospin")));
                    var entry = z.Entries.First(en => en.FullName.EndsWith(".osu"));
                    string content;
                    using (var rd = new StreamReader(entry.Open(), Encoding.UTF8)) content = rd.ReadToEnd();
                    var inOsz = BsMap.Parse(content, "z");
                    Check("bs: no spinners, and no link to the original set", inOsz.HitCount == 4 && inOsz.BeatmapID == 0 && content.Contains("BeatmapSetID:-1"));
                }
                string osz = ro.OszPath;
                var opened = BsLoader.Resolve(osz);
                Check("bs: a .osz opens (unpacked into a work folder)", opened.Map != null && opened.Dir.StartsWith(BsLoader.WorkRoot));
            }

            // a .osz whose names climb out of its folder must not write outside
            string evil = Path.Combine(tmp, "evil.osz");
            using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                var e1 = z.CreateEntry("..\\..\\escaped.txt"); using (var w = new StreamWriter(e1.Open())) w.Write("x");
                var e2 = z.CreateEntry("a.osu"); using (var w = new StreamWriter(e2.Open())) w.Write(BsFixture());
            }
            BsLoader.Resolve(evil);
            Check("bs: a .osz can't write outside its work folder", !File.Exists(Path.Combine(tmp, "escaped.txt")) && !File.Exists(Path.Combine(Path.GetDirectoryName(BsLoader.WorkRoot), "escaped.txt")));

            Check("bs: droppable files", PourPanel.BsDroppable(new[] { osu }) == osu && PourPanel.BsDroppable(new[] { map }) == map && PourPanel.BsDroppable(new[] { audio }) == null && PourPanel.BsDroppable(null) == null);
            Check("bs: latest map in Songs", BsLoader.Latest(songs) != null && BsLoader.Latest(Path.Combine(tmp, "none")) == null);

            string olz = Path.Combine(tmp, "from-lazer.olz");
            using (var z = ZipFile.Open(olz, ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("a.osu"); using (var w = new StreamWriter(e.Open())) w.Write(BsFixture());
            }
            Check("bs: a lazer .olz export opens and can be dropped", BsLoader.Resolve(olz).Map != null && PourPanel.BsDroppable(new[] { olz }) == olz);
        }

        static double AudioSeconds(string ff, string file)
        {
            var psi = new ProcessStartInfo(ff, "-hide_banner -i \"" + file + "\" -f null -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                var m = System.Text.RegularExpressions.Regex.Matches(err, @"time=(\d+):(\d+):(\d+\.\d+)");
                if (m.Count == 0) return 0;
                var last = m[m.Count - 1];
                return int.Parse(last.Groups[1].Value) * 3600 + int.Parse(last.Groups[2].Value) * 60 + double.Parse(last.Groups[3].Value, CultureInfo.InvariantCulture);
            }
        }
    }
}
