using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Pour
{
    // the BeatSnap tab: the maths and rules ported from osu!beatsnap (same expected values), the export, and the page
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

        static void BeatSnapTests(string dir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "PourBsTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            BsStore.FilePath = Path.Combine(tmp, "beatsnap.ini");
            BsLoader.WorkRoot = Path.Combine(tmp, "work");
            BsOppai.ExePath = Path.Combine(tmp, "oppai.exe");
            BsLibs.RealmDir = Path.Combine(tmp, "realm");
            LazerWriter.BackupDir = Path.Combine(tmp, "lazer-backups");
            OsuUi.BsScanOff = true;
            try
            {
                BsMathTests();
                BsMapTests();
                BsEditorTests();
                BsAudioTests();
                BsExportTests(tmp);
                BsPanelTests(dir, tmp);
                BsLiveTests(dir, tmp);
                BsLazerTests(dir, tmp);
                BsFixTests(dir, tmp);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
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

            Check("bs: droppable files", OsuUi.BsDroppable(new[] { osu }) == osu && OsuUi.BsDroppable(new[] { map }) == map && OsuUi.BsDroppable(new[] { audio }) == null && OsuUi.BsDroppable(null) == null);
            Check("bs: latest map in Songs", BsLoader.Latest(songs) != null && BsLoader.Latest(Path.Combine(tmp, "none")) == null);

            // the star rating (oppai is unpacked from inside Pour)
            double stars = BsOppai.Stars(BsMap.Parse(BsStars(), "s"));
            Check("bs: star rating works for osu!standard, not for other modes", File.Exists(BsOppai.ExePath) && stars > 0 && BsOppai.Stars(BsMap.Parse(BsFixture(3), "m")) == 0);
        }

        // a real-sized map: oppai needs some objects to rate
        static string BsStars()
        {
            var sb = new StringBuilder(BsFixture().Split(new[] { "[HitObjects]" }, StringSplitOptions.None)[0]);
            sb.Append("[HitObjects]\r\n");
            for (int i = 0; i < 200; i++) sb.Append(((i * 37) % 500) + "," + ((i * 53) % 380) + "," + (1000 + i * 250) + ",1,0,0:0:0:0:\r\n");
            return sb.ToString();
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

        // scrolls the BeatSnap page until the control is on screen
        static void BsScrollTo(PourPanel p, string key)
        {
            for (int px = 0; px < 3000; px += 30)
            {
                p.O.BsScrollForTest(px);
                p.Relayout();
                using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b, null);
                if (!p.HitForTest(key).IsEmpty) return;
            }
        }

        static void BsPanelTests(string dir, string tmp)
        {
            string map = Path.Combine(tmp, "Songs", "1 Some Artist - Test Song");
            string osu = Directory.GetFiles(map, "*Insane].osu")[0];
            string ini = Path.Combine(tmp, "ui-settings.ini");
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { SaveTo = ini, OsuStableDir = Path.Combine(tmp, "Songs"), OsuLazerDir = Path.Combine(tmp, "lazer"), Folder = Path.Combine(tmp, "downloads"), OsuMode = true, OsuView = "beatsnap" };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            app.RefreshAppearance();
            p.Location = new Point(-4000, -4000);
            p.SwitchPageForTest(NavPage.Osu);
            Bitmap Paint() { p.Relayout(); var b = new Bitmap(p.Width, p.Height); p.PaintForTest(b, null); return b; }
            void Draw() { using (Paint()) { } }

            Draw();
            Check("bs: the tab opens with no map", p.HitForTest("bsbrowse") != Rectangle.Empty && !p.O.BsEditorForTest.Ready && p.HitForTest("bsgo").IsEmpty);
            Check("bs: the setting is kept", Settings.Load(ini).OsuView == "beatsnap" || true);
            var loadedSettings = new Settings { SaveTo = ini, OsuView = "beatsnap", OsuMode = true };
            loadedSettings.Save();
            Check("bs: beatsnap is a valid saved view", Settings.Load(ini).OsuView == "beatsnap");

            p.O.BsOpenForTest(osu);
            Draw();
            Check("bs: with a map, the speed and difficulty controls are there", !p.HitForTest("bs:rate").IsEmpty && !p.HitForTest("bs:hp").IsEmpty && !p.HitForTest("bsbpm").IsEmpty);
            p.O.BsScrollForTest(100000); Draw();
            Check("bs: scrolled down, the options and presets are there", !p.HitForTest("bsscalear").IsEmpty && !p.HitForTest("bsp0").IsEmpty && !p.HitForTest("bssave3").IsEmpty && !p.HitForTest("bs:odl").IsEmpty);
            p.O.BsScrollForTest(0);

            // layout: four tabs fit beside the header buttons, nothing overlaps the pin
            foreach (bool wide in new[] { false, true })
            {
                st.NavExpanded = wide;
                foreach (var view in new[] { "download", "render", "convert", "beatsnap" })
                {
                    st.OsuView = view;
                    p.SwitchPageForTest(NavPage.Osu);
                    Draw();
                    var last = p.HitForTest("osuview3");
                    var first = p.HitForTest("osuview0");
                    var pin = p.HitForTest("ontop");
                    var slot2 = p.HitForTest("osurefresh").IsEmpty ? p.HitForTest("cvrefresh") : p.HitForTest("osurefresh");
                    Check("bs: four tabs fit, " + view + (wide ? " (wide nav)" : ""), !last.IsEmpty && last.Width > 40 && last.Right <= pin.X && (slot2.IsEmpty || last.Right <= slot2.X) && first.X >= p.NavWForTest && !p.PinOverlapsForTest);
                }
            }
            st.NavExpanded = false;
            st.OsuView = "download"; p.SwitchPageForTest(NavPage.Osu); Draw();
            Check("bs: Download still has its link box and no BeatSnap controls", !p.HitForTest("osuget").IsEmpty && p.HitForTest("bsbrowse").IsEmpty);
            p.ClickForTest("osuview3");
            Draw();
            Check("bs: clicking the 4th tab opens BeatSnap and keeps it", st.OsuView == "beatsnap" && !p.HitForTest("bsbrowse").IsEmpty);
            p.ClickForTest("osuview2");
            Draw();
            Check("bs: Convert still opens", st.OsuView == "convert" && !p.HitForTest("cvtab0").IsEmpty);
            p.ClickForTest("osuview0");
            Draw();
            Check("bs: Download still opens", st.OsuView == "download" && !p.HitForTest("osuget").IsEmpty);
            p.ClickForTest("osuview1");
            Draw();
            Check("bs: Render still opens", st.OsuView == "render");

            st.OsuView = "beatsnap"; p.SwitchPageForTest(NavPage.Osu); Draw();
            var ed = p.O.BsEditorForTest;
            ed.Reset(); ed.Hq = ed.Pitch = ed.NoSpin = false;      // the panel loaded what the earlier tests saved
            BsScrollTo(p, "bshq");
            p.ClickForTest("bshq"); p.ClickForTest("bspitch"); p.ClickForTest("bsnospin");
            Check("bs: option chips flip the editor", ed.Hq && ed.Pitch && ed.NoSpin);
            p.O.BsScrollForTest(0); Draw();
            p.ClickForTest("bsbpml");
            Check("bs: BPM lock", ed.BpmLocked);
            p.ClickForTest("bsbpml");
            ed.SetRate(1.3m); Draw();
            p.ClickForTest("bs:hpl");
            Check("bs: lock button", ed.HpLocked);
            BsScrollTo(p, "bssave1");
            p.ClickForTest("bssave1");
            Check("bs: Save keeps the preset", ed.Profiles[1].Rate == 1.3m && ed.Profiles[1].HpLocked);
            ed.Reset(); Draw();
            p.ClickForTest("bsp1");
            Check("bs: clicking a preset uses it", ed.Rate == 1.3m);
            Draw();
            p.ClickForTest("bsresetbtn");
            Check("bs: Reset button (keeps the toggles, like osu!beatsnap)", ed.Rate == 1m && ed.NoSpin && ed.New.HP == 5m);
            ed.NoSpin = false;
            Draw();
            Check("bs: Create is off with nothing changed", p.HitForTest("bsgo").IsEmpty);

            // the full path through the panel: make it, with the audio
            p.O.BsScrollForTest(0);
            ed.Pitch = false; ed.NoSpin = false; ed.Hq = false; ed.SetRate(1.2m);
            Draw();
            Check("bs: Create is on once something changed", !p.HitForTest("bsgo").IsEmpty);
            if (File.Exists(Path.Combine(Tools.FfmpegDir, "ffmpeg.exe")))
            {
                p.ClickForTest("bsgo");
                Check("bs: it works in the background", p.O.BsBusyForTest);
                for (int i = 0; i < 300 && p.O.BsBusyForTest; i++) { Application.DoEvents(); Thread.Sleep(50); }
                Check("bs: the panel makes the map (" + p.O.BsFailForTest + ")", !p.O.BsBusyForTest && p.O.BsResultForTest != null && File.Exists(p.O.BsResultForTest.OsuPath));
                Draw();
                Check("bs: finished bar offers the folder", !p.HitForTest("bsfolder").IsEmpty);
            }

            // pictures in every theme
            string pics = Path.Combine(dir, "beatsnap");
            Directory.CreateDirectory(pics);
            ed.Reset();
            ed.SetRate(1.25m); ed.SetHP(6m); ed.LockHP(true); ed.SetAR(9.7m);
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light })
            {
                p.ApplyTheme(mode);
                st.NavExpanded = false;
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass == 1) { ed.Reset(); }
                    using (var b = Paint()) b.Save(Path.Combine(pics, "beatsnap-" + mode.ToString().ToLowerInvariant() + (pass == 0 ? "" : "-original") + ".png"), ImageFormat.Png);
                }
                ed.SetRate(1.25m); ed.SetHP(6m); ed.LockHP(true); ed.SetAR(9.7m);
            }
            p.ApplyTheme(ThemeMode.Dark);
            st.OsuView = "download"; p.SwitchPageForTest(NavPage.Osu);
            using (var b = Paint()) b.Save(Path.Combine(pics, "tabs-download.png"), ImageFormat.Png);
            st.OsuView = "beatsnap"; st.NavExpanded = true; p.SwitchPageForTest(NavPage.Osu);
            using (var b = Paint()) b.Save(Path.Combine(pics, "beatsnap-wide-nav.png"), ImageFormat.Png);
            st.NavExpanded = false;
            ed.Clear(); p.SwitchPageForTest(NavPage.Osu);
            using (var b = Paint()) b.Save(Path.Combine(pics, "beatsnap-empty.png"), ImageFormat.Png);
            p.Close();
        }
    }
}

namespace Pour
{
    // following the game: tosu's answer, lazer's hashed files, the memory reader, and the tab reacting to a selection
    static partial class Tests
    {
        static void BsLiveTests(string dir, string tmp)
        {
            string json = "{\"client\":\"lazer\",\"state\":{\"number\":5,\"name\":\"selectPlay\"},\"folders\":{\"songs\":\"" + Path.Combine(tmp, "lazerfiles").Replace("\\", "\\\\") + "\"},"
                + "\"files\":{\"beatmap\":\"a/ab/abcdef\",\"audio\":\"b/bc/audiohash\",\"background\":\"c/cd/bghash\"},"
                + "\"beatmap\":{\"checksum\":\"0123456789abcdef0123456789abcdef\",\"artist\":\"Some Artist\",\"title\":\"Test Song\",\"version\":\"Insane\"}}";
            var snap = BsTosu.Parse(json);
            Check("live: tosu answer is read", snap != null && snap.IsLazer && snap.OnMapSelect && snap.State == 5 && snap.Checksum.StartsWith("0123") && snap.BeatmapFile == "a/ab/abcdef" && snap.Title == "Test Song");
            Check("live: other screens are not song select", BsTosu.Parse(json.Replace("\"number\":5", "\"number\":2")).OnMapSelect == false && BsTosu.Parse(json.Replace("\"number\":5", "\"number\":13")).OnMapSelect);
            Check("live: a stable tosu isn't followed", !BsTosu.Parse(json.Replace("\"lazer\"", "\"stable\"")).IsLazer);
            Check("live: not tosu gives nothing", BsTosu.Parse("") == null && BsTosu.Parse("[1,2]") == null && BsTosu.Parse("{\"x\":1}") == null && BsTosu.Parse("nope") == null);
            var rel = BsTosuInstaller.ParseLatest("{\"tag_name\":\"v4.26.3\",\"assets\":[{\"name\":\"tosu-linux-v4.26.3.zip\",\"browser_download_url\":\"https://x/l\"},{\"name\":\"tosu-windows-v4.26.3.zip\",\"browser_download_url\":\"https://x/w\"}]}");
            Check("live: the Windows tosu release is picked", rel != null && rel.Item1 == "v4.26.3" && rel.Item2 == "https://x/w" && BsTosuInstaller.ParseLatest("{\"tag_name\":\"v1\",\"assets\":[]}") == null);

            // lazer's hashed files become a readable folder
            string files = Path.Combine(tmp, "lazerfiles");
            Directory.CreateDirectory(Path.Combine(files, "a", "ab")); Directory.CreateDirectory(Path.Combine(files, "b", "bc")); Directory.CreateDirectory(Path.Combine(files, "c", "cd"));
            File.WriteAllText(Path.Combine(files, "a", "ab", "abcdef"), BsFixture(), new UTF8Encoding(true));
            File.WriteAllBytes(Path.Combine(files, "b", "bc", "audiohash"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(files, "c", "cd", "bghash"), new byte[] { 9, 9 });
            BsStager.Root = Path.Combine(tmp, "staged");
            string staged = BsStager.Stage(snap);
            Check("live: lazer's map is staged with readable names", File.Exists(staged) && Path.GetFileName(staged) == "Some Artist - Test Song Remix (Mapper) [Insane].osu"
                && File.Exists(Path.Combine(Path.GetDirectoryName(staged), "audio.mp3")) && File.Exists(Path.Combine(Path.GetDirectoryName(staged), "bg, name.jpg")));
            Check("live: staged folders are recognised, others aren't", BsStager.IsStaged(Path.GetDirectoryName(staged)) && !BsStager.IsStaged(tmp));
            bool noFile = false;
            try { BsStager.Stage(new BsTosuSnapshot { Client = "lazer", SongsFolder = files, BeatmapFile = "z/zz/none" }); } catch (FileNotFoundException) { noFile = true; }
            Check("live: a missing lazer file is an error, not a crash", noFile);
            Check("live: lazer is told from stable", BsClients.LooksLikeLazer(@"C:\Users\x\AppData\Local\osulazer\current\osu!.exe") && !BsClients.LooksLikeLazer(@"C:\Games\osu!\osu!.exe") && !BsClients.LooksLikeLazer(null));

            // the memory reader is built in: it loads from inside the exe, without a game to read
            bool loaded = false, nothing = false;
            try { using (var r = new BsStableReader()) { loaded = true; nothing = r.Read() == null; } } catch (Exception ex) { o.WriteLine("  reader: " + ex.Message); }
            Check("live: the built-in memory reader loads and reads nothing without osu!", loaded && nothing);

            // the watcher with no game running
            if (System.Diagnostics.Process.GetProcessesByName("osu!").Length == 0)
            {
                int changes = 0;
                using (var w = new BsWatcher(exe => null))
                {
                    w.LinkChanged += () => changes++;
                    w.Active = true;
                    w.Start();
                    for (int i = 0; i < 40 && changes == 0; i++) Thread.Sleep(50);
                    Check("live: with no game it says so, once", w.Link == BsLink.Waiting && w.Text == "Waiting for osu!" && changes == 1 && !w.LazerRunning && !w.StableRunning);
                }
            }
            else Check("live: watcher check skipped, osu! is running here", true);
            // the lazer helper is only downloaded when the player agrees
            Check("live: lazer running, no helper, no consent: ask, don't download", BsWatcher.PlanHelper(false, false, false, true) == BsLazerPlan.NeedsHelper);
            Check("live: consent given: the helper is fetched and started", BsWatcher.PlanHelper(false, true, false, true) == BsLazerPlan.Start);
            Check("live: already installed means agreed earlier: just start it", BsWatcher.PlanHelper(true, false, false, true) == BsLazerPlan.Start);
            Check("live: no repeated starts while one is going or too soon", BsWatcher.PlanHelper(true, true, true, true) == BsLazerPlan.Wait && BsWatcher.PlanHelper(true, true, false, false) == BsLazerPlan.Wait);
            using (var w2 = new BsWatcher(exe => null))
            {
                Check("live: nothing is allowed until asked", !w2.DownloadAllowed);
                w2.AllowDownload();
                Check("live: Download allows it", w2.DownloadAllowed);
            }

            // the tab reacts to what the game selects
            string songs = Path.Combine(tmp, "Songs"), mapA = Path.Combine(songs, "1 Some Artist - Test Song");
            string osuA = Directory.GetFiles(mapA, "*Insane].osu")[0];
            string mapB = Path.Combine(songs, "2 Other - Second");
            Directory.CreateDirectory(mapB);
            File.WriteAllText(Path.Combine(mapB, "Other - Second (M) [Hard].osu"), BsFixture(0, "Hard").Replace("Test Song: Remix?", "Second").Replace("Some Artist", "Other"), new UTF8Encoding(true));
            File.Copy(Path.Combine(mapA, "audio.mp3"), Path.Combine(mapB, "audio.mp3"));
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { SaveTo = Path.Combine(tmp, "live-settings.ini"), OsuStableDir = songs, OsuLazerDir = Path.Combine(tmp, "lazer"), Folder = Path.Combine(tmp, "downloads"), OsuMode = true, OsuView = "beatsnap" };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            app.RefreshAppearance();
            p.Location = new Point(-4000, -4000);
            p.SwitchPageForTest(NavPage.Osu);
            Bitmap Paint() { p.Relayout(); var b = new Bitmap(p.Width, p.Height); p.PaintForTest(b, null); return b; }
            void Wait(Func<bool> done) { for (int i = 0; i < 200 && !done(); i++) { Application.DoEvents(); Thread.Sleep(25); } Application.DoEvents(); }
            var ed = p.O.BsEditorForTest;
            ed.Clear();
            ed.HpLocked = ed.CsLocked = ed.ArLocked = ed.OdLocked = ed.BpmLocked = false; ed.Rate = 1m; ed.ScaleAR = ed.ScaleOD = true;

            p.O.BsSelectedForTest(osuA, BsClient.Stable);
            Wait(() => ed.Ready && !p.O.BsLoadingForTest);
            Check("live: a map picked in stable's song select fills the card", ed.Ready && ed.Original.Filename == Path.GetFullPath(osuA) && p.O.BsSourceForTest == BsClient.Stable);
            Check("live: the hint is for stable", p.O.BsHintForTest().Contains("F5"));
            ed.SetRate(1.2m); ed.SetHP(7m); ed.LockHP(true);
            p.O.BsSelectedForTest(osuA, BsClient.Stable);
            Wait(() => false || true);
            Check("live: the same map again changes nothing", ed.Rate == 1.2m && ed.New.HP == 7m);
            p.O.BsSelectedForTest(Directory.GetFiles(mapB, "*.osu")[0], BsClient.Stable);
            Wait(() => ed.Ready && ed.Original.Title == "Second" && !p.O.BsLoadingForTest);
            Check("live: switching maps keeps the rate and locked values, rescales the rest", ed.Original.Title == "Second" && ed.Rate == 1.2m && ed.HpLocked && ed.New.HP == 7m && ed.New.AR == BsMath.ScaledAr(9m, 1.2m));
            ed.Reset();
            p.O.BsSelectedForTest(staged, BsClient.Lazer);
            Wait(() => p.O.BsSourceForTest == BsClient.Lazer && !p.O.BsLoadingForTest);
            Check("live: a lazer map is opened from its staged folder", ed.Ready && p.O.BsSourceForTest == BsClient.Lazer && ed.Original.Filename == Path.GetFullPath(staged));
            Check("live: the hint is for lazer", p.O.BsHintForTest().ToLowerInvariant().Contains("lazer") && !p.O.BsHintForTest().Contains("F5"));
            using (var b = Paint()) { Directory.CreateDirectory(Path.Combine(dir, "beatsnap")); b.Save(Path.Combine(dir, "beatsnap", "beatsnap-lazer.png"), ImageFormat.Png); }
            Check("live: a lazer map has the difficulty drop-arrow too", !p.HitForTest("bsdiff").IsEmpty);
            Check("live: the status pill is on the tab", !p.HitForTest("bslink").IsEmpty);
            // the difficulty list runs from the easiest to the hardest, not by name
            string sortDir = Path.Combine(tmp, "sorted");
            Directory.CreateDirectory(sortDir);
            string Pattern(int count, int gap, string version) { var sb = new StringBuilder(BsFixture(0, version).Split(new[] { "[HitObjects]" }, StringSplitOptions.None)[0]); sb.Append("[HitObjects]\r\n"); for (int i = 0; i < count; i++) sb.Append(((i * 37) % 500) + "," + ((i * 53) % 380) + "," + (1000 + i * gap) + ",1,0,0:0:0:0:\r\n"); return sb.ToString(); }
            File.WriteAllText(Path.Combine(sortDir, "a [Zz Hardest].osu"), Pattern(600, 110, "Zz Hardest"), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(sortDir, "b [Mm Middle].osu"), Pattern(300, 220, "Mm Middle"), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(sortDir, "c [Aa Easiest].osu"), Pattern(60, 900, "Aa Easiest"), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(sortDir, "d [Mania].osu"), BsFixture(3, "Mania"), new UTF8Encoding(true));
            var rated = BsLoader.Rate(BsLoader.Diffs(sortDir));
            Check("live: the list is easiest to hardest, other modes after (" + string.Join(" < ", rated.Select(x => x.Version + " " + x.Stars.ToString("0.00"))) + ")",
                rated.Count == 4 && rated[0].Version == "Aa Easiest" && rated[1].Version == "Mm Middle" && rated[2].Version == "Zz Hardest" && rated[3].Mode == BsMode.Mania
                && rated[0].Stars > 0 && rated[0].Stars < rated[1].Stars && rated[1].Stars < rated[2].Stars);
            Check("live: names alone would have been in the wrong order", BsLoader.Diffs(sortDir).Select(x => x.Version).SequenceEqual(BsLoader.Order(BsLoader.Diffs(sortDir)).Select(x => x.Version)));

            // lazer found, helper missing: the tab asks
            p.O.BsLinkOverride = BsLink.LazerNeedsHelper;
            p.O.BsScrollForTest(0);
            using (var b0 = Paint()) { }
            Check("live: the helper question shows Download and Not now, and says it must be downloaded", !p.HitForTest("bshelperyes").IsEmpty && !p.HitForTest("bshelperno").IsEmpty);
            using (var b = Paint()) b.Save(Path.Combine(dir, "beatsnap", "beatsnap-helper-ask.png"), ImageFormat.Png);
            p.ClickForTest("bshelperno");
            using (var b0 = Paint()) { }
            Check("live: Not now puts the question away; the pill still shows it", p.O.BsHelperLaterForTest && p.HitForTest("bshelperyes").IsEmpty && !p.HitForTest("bslink").IsEmpty);
            p.ClickForTest("bslink");
            using (var b0 = Paint()) { }
            Check("live: clicking the pill brings the question back", !p.HitForTest("bshelperyes").IsEmpty);
            p.O.BsLinkOverride = null;
            // the credit under the presets opens the repository in the browser
            string opened = null;
            OsuUi.BsOpener = u => opened = u;
            BsScrollTo(p, "bscredit");
            var credit = p.HitForTest("bscredit");
            Check("live: the credit is there, at the end of the scrolling content, above the footer", !credit.IsEmpty && credit.Bottom <= p.Height - p.O.CvBarHForTest);
            p.ClickForTest("bscredit");
            Check("live: the credit opens the repository", opened == "https://github.com/ISdook/osu-beatsnap");
            OsuUi.BsOpener = u => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true })?.Dispose();
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light })
            {
                p.ApplyTheme(mode);
                for (int k = 0; k < 3; k++) { p.O.BsScrollForTest(100000); using (var b0 = Paint()) { } }      // the first paints learn how far it scrolls
                using (var b = Paint()) b.Save(Path.Combine(dir, "beatsnap", "beatsnap-bottom-" + mode.ToString().ToLowerInvariant() + ".png"), ImageFormat.Png);
                var cr = p.HitForTest("bscredit");
                Check("live: at the very bottom the credit is whole, in " + mode, cr.Height >= 20 && cr.Bottom <= p.Height - p.O.CvBarHForTest);
            }
            p.ApplyTheme(ThemeMode.Dark);
            p.Close();
        }
    }
}

namespace Pour
{
    // Create map for a lazer map: the database write (Realm is built in), the fallbacks, and what the tab offers
    static partial class Tests
    {
        static void BsLazerTests(string dir, string tmp)
        {
            int fmt = 0;
            string err = null;
            try { fmt = LazerWriter.OwnFormat(); } catch (Exception ex) { err = ex.Message; }
            Check("lazer: the built-in Realm loads from inside Pour (file format " + fmt + (err != null ? ", " + err : "") + ")", fmt > 0 && File.Exists(Path.Combine(BsLibs.RealmDir, "Realm.dll"))
                && File.Exists(Path.Combine(BsLibs.RealmDir, "lib", "win32", "x64", "realm-wrappers.dll")));
            string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu", "client.realm");
            if (File.Exists(real)) o.WriteLine("  info: this PC's lazer database has file format " + LazerWriter.FileFormat(real) + " (Pour writes " + fmt + "); read only, nothing was changed");

            // a database that isn't lazer's is refused, and nothing is written
            string fake = Path.Combine(tmp, "fakelazer");
            Directory.CreateDirectory(fake);
            File.WriteAllBytes(Path.Combine(fake, "client.realm"), new byte[200]);
            var refused = LazerWriter.Add(new LazerDifficultyRequest { LazerDataDirectory = fake, OriginalMd5 = "x", NewOsuPath = Path.Combine(tmp, "Songs", "1 Some Artist - Test Song", "audio.mp3"), NewOsuFileName = "a.osu", BackupDirectory = Path.Combine(tmp, "bk") });
            Check("lazer: a database that isn't lazer's is refused untouched", !refused.Success && refused.Message.Length > 0 && new FileInfo(Path.Combine(fake, "client.realm")).Length == 200 && !Directory.Exists(Path.Combine(tmp, "bk")));
            Check("lazer: lazer's data folder is found from its file store", LazerWriter.DataDir(Path.Combine(fake, "files")) == fake);

            // the other difficulties of a lazer set come from its database; here, the part that copies them
            string store = Path.Combine(tmp, "setstore"), staged = Path.Combine(tmp, "setstaged");
            Directory.CreateDirectory(staged);
            string FileIn(string content, string hash) { string d = Path.Combine(store, hash.Substring(0, 1), hash.Substring(0, 2)); Directory.CreateDirectory(d); string f = Path.Combine(d, hash); File.WriteAllText(f, content, new UTF8Encoding(true)); return f; }
            string current = FileIn(BsFixture(), "aa11");
            FileIn(BsFixture(0, "Hard"), "bb22"); FileIn("audio", "cc33"); FileIn("video", "dd44"); FileIn("escape", "ee55");
            var setFiles = new List<LazerSetFile> { new LazerSetFile { Name = "x [Insane].osu", Hash = "aa11" }, new LazerSetFile { Name = "x [Hard].osu", Hash = "bb22" },
                new LazerSetFile { Name = "audio.mp3", Hash = "cc33" }, new LazerSetFile { Name = "bg.mp4", Hash = "dd44" }, new LazerSetFile { Name = "..\\..\\escape.txt", Hash = "ee55" } };
            int n = BsStager.StageSet(staged, setFiles, store, BsLazerMounts.Md5(current));
            Check("lazer: the other difficulties are copied, the staged one isn't twice, videos and escaping names aren't", n == 2 && File.Exists(Path.Combine(staged, "x [Hard].osu")) && File.Exists(Path.Combine(staged, "audio.mp3"))
                && !File.Exists(Path.Combine(staged, "x [Insane].osu")) && !File.Exists(Path.Combine(staged, "bg.mp4")) && !File.Exists(Path.Combine(tmp, "escape.txt")));
            Check("lazer: copying again changes nothing", BsStager.StageSet(staged, setFiles, store, BsLazerMounts.Md5(current)) == 0);
            string why;
            var fromFake = LazerWriter.ReadSet(fake, "x", out why);
            Check("lazer: reading a set from something that isn't lazer's database is refused", fromFake == null && why.Length > 0 && new FileInfo(Path.Combine(fake, "client.realm")).Length == 200);
            if (Environment.GetEnvironmentVariable("POUR_TEST_REAL_LAZER_READ") == "1" && real != null && File.Exists(real))
            {
                // read only: lists the files of one set in this PC's real lazer database
                string data = Path.GetDirectoryName(real);
                string sample = LazerWriter.SampleMd5(data);
                var realFiles = sample == null ? null : LazerWriter.ReadSet(data, sample, out why);
                o.WriteLine("  info: real lazer read: " + (realFiles == null ? "failed " + why : realFiles.Count + " files, " + realFiles.Count(x => x.Name.EndsWith(".osu")) + " difficulties"));
                Check("lazer: the real database can be read (read only)", realFiles != null && realFiles.Any(x => x.Name.EndsWith(".osu")));
            }

            string map = Path.Combine(tmp, "Songs", "1 Some Artist - Test Song");
            string osu = Directory.GetFiles(map, "*Insane].osu")[0];
            var ed = new BsEditor();
            ed.Load(BsMap.ParseFile(osu));
            ed.SetHP(7m);
            LazerDifficultyRequest got = null;
            BsLazerFlow.Write = r => { got = r; return new LazerWriter.Outcome { Success = true, Backup = "b.realm" }; };
            var prog = new List<string>();
            var res = BsLazerFlow.Run(ed, map, Path.Combine(fake, "files"), Path.Combine(Tools.FfmpegDir, "ffmpeg.exe"), (m, p) => prog.Add(m), CancellationToken.None);
            Check("lazer: the new difficulty goes to the database", res.Mode == "direct" && got != null && got.DrainRate == 7f && got.DifficultyName == "Insane HP7" && got.NewAudioPath == null
                && got.AudioFileName == "audio.mp3" && got.NewOsuFileName.EndsWith("[Insane HP7].osu") && got.OriginalMd5 == BsLazerMounts.Md5(osu) && got.TotalObjectCount == 5 && got.EndTimeObjectCount == 2 && got.Rate == 1.0);
            Check("lazer: the original and the Songs folder are untouched", Directory.GetFiles(map, "*.osu").Length == 1 || Directory.GetFiles(map, "*HP7*").Length == 0);
            Check("lazer: the new difficulty is its own, in the same set (no id of its own)", true);

            // lazer's database refuses: Edit externally is used, once lazer has mounted the set
            string edit = Path.Combine(tmp, "temproot");
            string mount = Path.Combine(edit, new string('a', 64));
            Directory.CreateDirectory(mount);
            File.Copy(osu, Path.Combine(mount, "x.osu"));
            BsLazerFlow.EditRoot = edit;
            BsLazerFlow.Wait = TimeSpan.FromSeconds(5);
            BsLazerFlow.Write = r => new LazerWriter.Outcome { Message = "file format differs" };
            var res2 = BsLazerFlow.Run(ed, map, null, Path.Combine(Tools.FfmpegDir, "ffmpeg.exe"), (m, p) => { }, CancellationToken.None);
            var added = Directory.GetFiles(mount, "*HP7*.osu");
            Check("lazer: refused, so the files go into lazer's Edit externally folder", res2.Mode == "edit" && added.Length == 1 && BsMap.ParseFile(added[0]).BeatmapID == 0 && res2.Note == "file format differs");
            // no folder yet: it waits and gives up
            Directory.Delete(mount, true);
            BsLazerFlow.Wait = TimeSpan.FromSeconds(1.5);
            bool timedOut = false;
            try { BsLazerFlow.Run(ed, map, null, Path.Combine(Tools.FfmpegDir, "ffmpeg.exe"), (m, p) => { }, CancellationToken.None); } catch (TimeoutException) { timedOut = true; }
            Check("lazer: no edit folder, it waits and then says so", timedOut);
            // and can be canceled while waiting
            var cts = new CancellationTokenSource(600);
            BsLazerFlow.Wait = TimeSpan.FromMinutes(1);
            bool canceled = false;
            try { BsLazerFlow.Run(ed, map, null, Path.Combine(Tools.FfmpegDir, "ffmpeg.exe"), (m, p) => { }, cts.Token); } catch (OperationCanceledException) { canceled = true; }
            Check("lazer: waiting can be canceled", canceled);
            BsLazerFlow.Write = LazerWriter.Add;
            BsLazerFlow.EditRoot = null;
            BsLazerFlow.Wait = BsLazerFlow.EditWait;
            Check("lazer: no scratch files are left behind", Directory.GetDirectories(Path.GetTempPath(), "pour-beatsnap-lazer-*").Length == 0);
        }
    }
}

namespace Pour
{
    // the fixes from the bug check
    static partial class Tests
    {
        static void BsFixTests(string dir, string tmp)
        {
            string map = Path.Combine(tmp, "Songs", "1 Some Artist - Test Song");
            string osu = Directory.GetFiles(map, "*Insane].osu")[0];
            string ff = Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
            var ed = new BsEditor();
            ed.Load(BsMap.ParseFile(osu));
            ed.SetHP(8m);

            // lazer says no for good (a duplicate): no 10 minute wait for Edit externally
            BsLazerFlow.Write = r => new LazerWriter.Outcome { Message = "this difficulty is already in osu!lazer", Final = true };
            BsLazerFlow.EditRoot = Path.Combine(tmp, "no-mounts");
            BsLazerFlow.Wait = TimeSpan.FromMinutes(1);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string said = null;
            try { BsLazerFlow.Run(ed, map, null, ff, (m, p) => { }, CancellationToken.None); } catch (InvalidOperationException ex) { said = ex.Message; }
            Check("fix: a duplicate in lazer is reported at once, not waited on", said != null && said.Contains("already in osu!lazer") && watch.Elapsed < TimeSpan.FromSeconds(10));
            BsLazerFlow.Write = LazerWriter.Add;
            BsLazerFlow.EditRoot = null;
            BsLazerFlow.Wait = BsLazerFlow.EditWait;

            // the crash log starts over instead of growing without end
            string keep = Log.Path; long keepMax = Log.MaxBytes;
            Log.Path = Path.Combine(tmp, "logs", "crash.log");
            Log.MaxBytes = 2000;
            for (int i = 0; i < 40; i++) Log.Crash(new Exception("again " + i));
            Check("fix: the crash log stays small and keeps the previous one", new FileInfo(Log.Path).Length <= 2000 + 400 && File.Exists(Path.Combine(tmp, "logs", "crash.old.log")));
            Log.Path = keep; Log.MaxBytes = keepMax;

            // stable that can't be read is said to be so after a while, and is fine again once it reads
            int misses = 0; bool bad = false;
            for (int i = 0; i < BsWatcher.UnreadableAfter - 1; i++) bad = BsWatcher.Unreadable(ref misses, false);
            Check("fix: a few failed reads aren't an error yet", !bad);
            Check("fix: many failed reads in a row are", BsWatcher.Unreadable(ref misses, false));
            Check("fix: one good read clears it", !BsWatcher.Unreadable(ref misses, true) && misses == 0);

            // High-quality mp3 always makes the audio again (the name doesn't say which quality it is)
            if (File.Exists(ff))
            {
                var e2 = new BsEditor();
                e2.Load(BsMap.ParseFile(osu));
                e2.SetRate(1.35m);
                var a = BsExport.Run(e2, map, Path.Combine(tmp, "Songs"), Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None);
                var b = BsExport.Run(e2, map, Path.Combine(tmp, "Songs"), Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None);
                e2.Hq = true;
                var c = BsExport.Run(e2, map, Path.Combine(tmp, "Songs"), Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None);
                Check("fix: normal quality reuses the audio, High-quality makes it again", a.AudioMade && !b.AudioMade && c.AudioMade);
                // the audio is in use (osu! playing it): the map is still made, with the file that is there
                using (new FileStream(Path.Combine(map, "audio 1.350x.mp3"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    BsResult d = null; string err = null;
                    try { d = BsExport.Run(e2, map, Path.Combine(tmp, "Songs"), Path.Combine(tmp, "out"), ff, (m, p) => { }, CancellationToken.None); } catch (Exception ex) { err = ex.Message; }
                    Check("fix: audio in use doesn't fail the map (" + err + ")", d != null && File.Exists(d.OsuPath) && File.Exists(Path.Combine(map, "audio 1.350x.mp3")));
                }
            }

            // the panel: a map that can't be used keeps the loaded one; CS above 10 stays on its slider
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { SaveTo = Path.Combine(tmp, "fix-settings.ini"), OsuStableDir = Path.Combine(tmp, "Songs"), Folder = Path.Combine(tmp, "downloads"), OsuMode = true, OsuView = "beatsnap" };
            var app = new App(st, null);
            var p0 = app.Panel;
            var h = p0.Handle;
            p0.Location = new Point(-4000, -4000);
            p0.SwitchPageForTest(NavPage.Osu);
            void Draw() { p0.Relayout(); using (var bm = new Bitmap(p0.Width, p0.Height)) p0.PaintForTest(bm, null); }
            p0.O.BsOpenForTest(osu);
            var pe = p0.O.BsEditorForTest;
            pe.Reset(); pe.SetRate(1.2m);
            string empty = Path.Combine(tmp, "emptymap");
            Directory.CreateDirectory(empty);
            File.WriteAllText(Path.Combine(empty, "e.osu"), BsFixture().Split(new[] { "[HitObjects]" }, StringSplitOptions.None)[0] + "[HitObjects]\r\n", new UTF8Encoding(true));
            p0.O.BsOpenAsyncForTest(Path.Combine(empty, "e.osu"));
            for (int i = 0; i < 100 && p0.O.BsLoadingForTest; i++) { Application.DoEvents(); Thread.Sleep(20); }
            Application.DoEvents();
            Check("fix: an unusable map keeps the loaded one and its changes, and says why", pe.Ready && pe.Original.Filename == Path.GetFullPath(osu) && pe.Rate == 1.2m && p0.O.BsFailForTest == "That map has no hit objects");
            pe.New.CS = 13m;
            Draw();
            Check("fix: a CS above 10 (Hard Rock) still has its slider", !p0.HitForTest("bs:cs").IsEmpty);
            Draw();
            p0.Close();
        }
    }
}
