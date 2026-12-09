using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Pour
{
    // Convert (skin mixer, presets, tweaks): temp folders and made-up skins only
    static partial class Tests
    {
        static void CvRedirect(string root)
        {
            OsuSkinPresetStore.Root = Path.Combine(root, "presets");
            OsuSkinBackups.Root = Path.Combine(root, "backups");
            OsuSkinArchive.WorkRoot = Path.Combine(root, "work");
            OsuSkinBackups.Trash = path =>        // never the real Recycle Bin
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
            };
            OsuUi.CvScanOff = true;           // never walk the real skin folders
        }

        static void ConvertTests(string dir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "PourCvTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            CvRedirect(tmp);
            try
            {
                CvClassifyTests();
                CvIniTests(tmp);
                CvEngineTests(tmp);
                CvTweakTests(Path.Combine(tmp, "tweaks"));
                CvArchiveTests(Path.Combine(tmp, "archives"));
                CvMixTests(Path.Combine(tmp, "mixes"));
                CvPanelTests(dir, Path.Combine(tmp, "ui"));
            }
            finally
            {
                OsuPaths.MadeSkinsDir = null;
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        // ------------------------------------------------------------ made-up skins
        static byte[] Png(int w, int h, Color c, bool dot = false)
        {
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(dot ? Color.Transparent : c);
                    if (dot) using (var br = new SolidBrush(c)) g.FillEllipse(br, w / 4, h / 4, w / 2, h / 2);
                }
                b.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        static byte[] Wav(double amplitude)
        {
            const int rate = 22050, n = 4410;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 2);
                for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(i * 2 * Math.PI * 440 / rate) * amplitude * 32767));
                w.Flush();
                return ms.ToArray();
            }
        }

        // keeps an .ogg's two header pages and ends the stream at once
        static byte[] EmptyOgg(byte[] ogg)
        {
            int at = 0;
            for (int page = 0; page < 2; page++)
            {
                int n = ogg[at + 26], size = 27 + n;
                for (int i = 0; i < n; i++) size += ogg[at + 27 + i];
                at += size;
            }
            var end = new byte[29];
            Array.Copy(ogg, 0, end, 0, 4);
            end[5] = 4;                                     // last page, at sample 0
            Array.Copy(ogg, 14, end, 14, 4);                // the same stream
            end[18] = 2; end[26] = 1; end[27] = 1;
            uint crc = 0;
            foreach (byte b in end)
            {
                crc ^= (uint)b << 24;
                for (int k = 0; k < 8; k++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04c11db7 : crc << 1;
            }
            Array.Copy(BitConverter.GetBytes(crc), 0, end, 22, 4);
            return ogg.Take(at).Concat(end).ToArray();
        }

        static int Peak(string wav)
        {
            var d = File.ReadAllBytes(wav);
            int at = 12;
            while (at + 8 <= d.Length && Encoding.ASCII.GetString(d, at, 4) != "data") at += 8 + BitConverter.ToInt32(d, at + 4);
            int peak = 0;
            for (int i = at + 8; i + 1 < d.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(d, i)));
            return peak;
        }

        // names ending in .png/.wav get real content; the tag makes each skin's copy of a file different
        static string Skin(string parent, string name, string ini, string tag, params string[] files)
        {
            string dir = Path.Combine(parent, name);
            Directory.CreateDirectory(dir);
            if (ini != null) File.WriteAllText(Path.Combine(dir, "skin.ini"), ini);
            foreach (var f in files)
            {
                string path = Path.Combine(dir, f.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, Encoding.UTF8.GetBytes(tag + ":" + f + new string('.', 80)));
            }
            return dir;
        }

        static Dictionary<string, string> Snapshot(string dir) =>
            OsuSkinManifest.Files(dir).ToDictionary(f => f.ToLowerInvariant(), f => Convert.ToBase64String(File.ReadAllBytes(OsuSkinManifest.Full(dir, f))));

        static bool SameFiles(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

        static bool Has(string dir, string file) => File.Exists(Path.Combine(dir, file.Replace('/', '\\')));
        static bool IsBytes(string dir, string file, byte[] bytes) => Has(dir, file) && File.ReadAllBytes(Path.Combine(dir, file)).SequenceEqual(bytes);
        static bool FromSkin(string dir, string file, string tag) => Has(dir, file) && File.ReadAllText(Path.Combine(dir, file.Replace('/', '\\'))).StartsWith(tag + ":");

        static List<ConvertResult> Go(ConvertRequest r) => OsuSkinConverter.Run(r, null, CancellationToken.None);

        // ------------------------------------------------------------ a whole mix saved as one preset
        static void CvMixTests(string tmp)
        {
            foreach (var old in OsuSkinPresetStore.List()) OsuSkinPresetStore.Delete(old);
            string stable = Path.Combine(tmp, "Skins"), donors = Path.Combine(tmp, "donors");
            string target = Skin(stable, "Mine", "[General]\r\nName: Mine\r\nCursorExpand: 1\r\n[Colours]\r\nCombo1: 1,2,3\r\nCombo2: 4,5,6\r\n", "T",
                "normal-hitnormal.ogg", "combobreak.wav", "cursor.png", "cursortrail.png", "hitcircle.png", "followpoint-0.png", "menuhit.wav", "score-0.png");
            string sounds = Skin(donors, "Sounds", "[General]\r\nLayeredHitSounds: 0\r\n", "S", "normal-hitnormal.wav", "soft-hitclap.wav", "combobreak.wav", "cursor.png");
            string looks = Skin(donors, "Looks", "[General]\r\nCursorRotate: 0\r\n[Fonts]\r\nHitCirclePrefix: fonts/c\r\n[Colours]\r\nCombo1: 200,100,50\r\n", "L",
                "cursor.png", "cursor@2x.png", "hitcircle.png", "fonts/c-1.png", "approachcircle.png", "normal-hitnormal.wav");

            ConvertRequest Mix(params KeyValuePair<SkinPart, SkinSlot>[] slots)
            {
                var r = new ConvertRequest { Targets = { target }, ToStable = true, StableSkinsDir = stable };
                foreach (var s in slots) r.Slots[s.Key] = s.Value;
                return r;
            }
            KeyValuePair<SkinPart, SkinSlot> Pick(SkinPart part, string path, string label) => new KeyValuePair<SkinPart, SkinSlot>(part, new SkinSlot(path, label));
            var live = Mix(Pick(SkinPart.Hitsounds, sounds, "Sounds"), Pick(SkinPart.Cursor, looks, "Looks"), Pick(SkinPart.Gameplay, looks, "Looks"));
            live.Tweaks.MuteComboBreak = true;
            live.Tweaks.HideFollowPoints = true;
            live.Tweaks.SmoothTrail = true;
            live.Tweaks.CursorExpand = TriState.Off;
            live.Tweaks.SliderBorder = Color.FromArgb(255, 10, 20, 30);
            live.Tweaks.Combo[1] = Color.FromArgb(255, 250, 0, 128);

            var saved = OsuSkinPresetStore.SaveMix(live.Slots, live.Tweaks, "  My favourite  ");
            Check("a mix is saved with its groups, tweaks and sources", saved != null && saved.Mix && saved.Name == "My favourite" && saved.Source == "Sounds, Looks"
                && saved.Parts == (SkinPart.Hitsounds | SkinPart.Cursor | SkinPart.Gameplay) && saved.Tweaks.Total == live.Tweaks.Total);
            Check("the mix takes only each pick's own group", FromSkin(saved.Dir, "normal-hitnormal.wav", "S") && FromSkin(saved.Dir, "cursor.png", "L")
                && FromSkin(saved.Dir, "fonts/c-1.png", "L") && !Has(saved.Dir, "menuhit.wav"));
            var t = saved.Tweaks;
            Check("tweaks come back as they were", t.MuteComboBreak && t.HideFollowPoints && t.SmoothTrail && !t.NoTrail && t.CursorExpand == TriState.Off
                && t.CursorRotate == TriState.Keep && t.CursorPercent == 100 && t.SliderBorder?.ToArgb() == live.Tweaks.SliderBorder.Value.ToArgb()
                && t.Combo[1]?.ToArgb() == live.Tweaks.Combo[1].Value.ToArgb() && t.Combo[0] == null && t.SliderTrack == null);

            var direct = Go(live).Single();
            Directory.Move(donors, donors + "-gone");      // the preset must stand on its own
            var again = Mix();
            foreach (var part in OsuSkinManifest.Parts.Where(x => (saved.Parts & x) != 0)) again.Slots[part] = new SkinSlot(saved.Dir, saved.Name);
            again.Tweaks.CopyFrom(saved.Tweaks);
            var reused = Go(again).Single();
            Dictionary<string, string> Made(ConvertResult r)
            {
                var files = Snapshot(r.FolderPath);
                string ini = File.ReadAllText(Path.Combine(r.FolderPath, "skin.ini")).Replace(r.Name, "NAME");
                files["skin.ini"] = string.Join("\n", ini.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).OrderBy(x => x, StringComparer.Ordinal));
                return files;
            }
            Check("converting with the saved mix gives the same skin as the original picks", direct.Ok && reused.Ok && SameFiles(Made(direct), Made(reused)));
            Check("the new skin is named after the preset", reused.Name == "Mine [My favourite]");

            var renamed = OsuSkinPresetStore.Duplicate(saved);
            OsuSkinPresetStore.Rename(renamed, "Second");
            var back = OsuSkinPresetStore.Load(renamed.Dir);
            Check("renaming and duplicating keep it a mix", back.Mix && back.Name == "Second" && back.Tweaks.Total == saved.Tweaks.Total);

            var only = new TweakSet { HideLighting = true, CursorPercent = 150 };
            var tweaksOnly = OsuSkinPresetStore.SaveMix(new Dictionary<SkinPart, SkinSlot>(), only, "Just tweaks");
            Check("tweaks alone can be saved", tweaksOnly != null && tweaksOnly.Mix && tweaksOnly.Parts == SkinPart.None && tweaksOnly.Tweaks.CursorPercent == 150
                && OsuSkinPresetStore.List().Any(p => p.Id == tweaksOnly.Id));
            bool refused = false;
            try { OsuSkinPresetStore.SaveMix(new Dictionary<SkinPart, SkinSlot>(), new TweakSet(), "Nothing"); }
            catch (InvalidOperationException) { refused = true; }
            Check("an empty mix is not saved", refused && !Directory.GetDirectories(OsuSkinPresetStore.Root).Any(d => Path.GetFileName(d).StartsWith(".")));

            string osk = OsuSkinPresetStore.ExportOsk(saved, Path.Combine(tmp, "osk"));
            var names = ZipCheck.Names(osk);
            Check("an exported mix holds the skin, not Pour's own files", names.Contains("skin.ini") && names.Contains("cursor.png") && names.Contains("combobreak.wav")
                && !names.Any(n => n == "preset.ini" || n == "tweaks.ini"));
            string unpacked = Path.Combine(tmp, "unpacked");
            OsuSkinArchive.Extract(osk, unpacked);
            Check("the exported mix has its tweaks applied", IsBytes(unpacked, "combobreak.wav", OsuPaths.SilentWav44) && IsBytes(unpacked, "followpoint.png", OsuPaths.TransparentPng1x1));
            Check("odd tweak lines are ignored", TweakSet.FromLines(new[] { "GainDb=99", "CursorPercent=abc", "Nope=1", "CursorRotate=7", "Combo9=#ffffff", "" }) is TweakSet odd
                && odd.GainDb == 12 && odd.CursorPercent == 100 && odd.CursorRotate == TriState.Keep && odd.Total == 1);
        }

        // ------------------------------------------------------------ which file belongs where
        static void CvClassifyTests()
        {
            void All(SkinPart want, SkinPrefixes prefixes, string label, params string[] files)
            {
                var wrong = files.Where(f => OsuSkinManifest.Classify(f, prefixes) != want).ToList();
                Check("convert sorts " + label + (wrong.Count == 0 ? "" : " (wrong: " + string.Join(", ", wrong) + ")"), wrong.Count == 0);
            }
            All(SkinPart.Hitsounds, null, "hitsounds in every format", "normal-hitnormal.wav", "soft-hitclap2.ogg", "drum-sliderslide.mp3", "Normal-HitWhistle.WAV",
                "combobreak.wav", "spinnerbonus-max.wav", "comboburst.mp3", "comboburst-1.wav", "failsound.ogg", "sectionpass.wav", "spinnerspin.wav");
            All(SkinPart.MenuAudio, null, "menu audio", "menuhit.wav", "menu-back-click.ogg", "applause.mp3", "click-short.wav", "heartbeat.wav", "welcome.mp3", "count1.wav", "pause-loop.ogg");
            All(SkinPart.Interface, null, "interface pictures", "menu-back.png", "menu-back-0@2x.png", "selection-mode.png", "scorebar-bg.png", "scorebar-colour-12.png",
                "score-0.png", "score-percent@2x.png", "ranking-panel.png", "mode-osu.png", "count1.png", "inputoverlay-key.png", "star2.png", "menu-snow.jpg");
            All(SkinPart.Cursor, null, "cursor pictures", "cursor.png", "cursor@2x.png", "cursortrail.png", "cursormiddle@2x.png", "Cursor.PNG", "cursor-smoke.png");
            All(SkinPart.Gameplay, null, "gameplay pictures with @2x and frames", "hitcircle.png", "hitcircleoverlay-0@2x.png", "approachcircle.png", "default-0.png", "default-9@2x.png",
                "sliderb0.png", "sliderb12@2x.png", "followpoint-3.png", "hit300g-0.png", "spinner-circle.png", "sliderfollowcircle-5@2x.png", "reversearrow.jpg", "comboburst-0.png", "lighting.png");
            All(SkinPart.None, null, "other modes and other files into no group", "taiko-bar-left.png", "fruit-catcher-idle.png", "mania-key1.png", "comboburst-fruits.png",
                "lightingL.png", "lightingN-0.png", "pippidonclear0.png", "taiko-normal-hitnormal.wav", "skin.ini", "readme.txt", "extra/whatever.png", "extra/normal-hitnormal.wav");

            var custom = SkinPrefixes.From(OsuSkinIni.Parse("[Fonts]\r\nHitCirclePrefix: Fonts\\circle\r\nScorePrefix: digits/score\r\nComboPrefix: ./combo\r\n"));
            All(SkinPart.Gameplay, custom, "a custom hit circle font", "fonts/circle-1@2x.png", "Fonts/Circle-0.png");
            All(SkinPart.Interface, custom, "custom score and combo fonts", "digits/score-comma.png", "digits/score-7@2x.png", "combo-x.png");
            All(SkinPart.None, custom, "other files beside the custom fonts as nothing", "digits/other.png", "fonts/circle-extra.png");
            var shared = SkinPrefixes.From(OsuSkinIni.Parse("[Fonts]\r\nComboPrefix: default\r\n"));
            Check("convert knows digits used by two groups", OsuSkinManifest.Classify("default-3.png", shared) == (SkinPart.Gameplay | SkinPart.Interface));
            Check("frames, @2x and extensions are one element",
                OsuSkinManifest.ElementKey("followpoint-3@2x.png") == OsuSkinManifest.ElementKey("followpoint.jpg")
                && OsuSkinManifest.ElementKey("normal-hitnormal.ogg") == OsuSkinManifest.ElementKey("normal-hitnormal.wav")
                && OsuSkinManifest.ElementKey("combobreak.wav") != OsuSkinManifest.ElementKey("combobreak.png"));
        }

        // ------------------------------------------------------------ skin.ini keeps what the author wrote
        static void CvIniTests(string tmp)
        {
            string text = "// my skin\r\n[General]\r\nName: Foo // nice\r\nAuthor:Bar\r\n  CursorExpand: 0\r\n\r\n[Colours]\r\nCombo1: 1,2,3\r\nUnknownThing : x\r\n[Mania]\r\nKeys: 4\r\n";
            var ini = OsuSkinIni.Parse(text);
            Check("skin.ini round trip is identical", ini.Text == text && !ini.Changed);
            Check("skin.ini reads values without comments", ini.Name == "Foo" && ini.Author == "Bar" && ini.Get("colours", "combo1") == "1,2,3");
            ini.Set("General", "CursorExpand", "1");
            Check("skin.ini changes only the asked line and keeps indentation",
                ini.Text == text.Replace("  CursorExpand: 0", "  CursorExpand: 1"));
            ini.Set("Colours", "SliderBorder", "9,9,9");
            Check("a new key lands inside its section", ini.Text.Contains("UnknownThing : x\r\nSliderBorder: 9,9,9\r\n[Mania]"));

            string path = Path.Combine(tmp, "bom.ini");
            var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("[General]\nName: café ♥\n")).ToArray();
            File.WriteAllBytes(path, bytes);
            Check("skin.ini keeps a BOM and Unix line ends", OsuSkinIni.Load(path).ToBytes().SequenceEqual(bytes));
            bytes = Encoding.GetEncoding(28591).GetBytes("[General]\r\nAuthor: José\r\n");
            File.WriteAllBytes(path, bytes);
            var old = OsuSkinIni.Load(path);
            old.Name = "x";
            Check("skin.ini keeps old non UTF-8 bytes while editing", old.ToBytes().Contains((byte)0xE9) && !Encoding.GetEncoding(28591).GetString(old.ToBytes()).Contains("Ã"));

            Check("a new skin.ini is version 2.5", OsuSkinIni.New("X").Get("General", "Version") == "2.5" && OsuSkinIni.New("X").Name == "X");
            var bare = OsuSkinIni.Parse("[Colours]\r\nCombo1: 1,1,1\r\n");
            bare.Name = "N";
            Check("a missing [General] is added on top", bare.Text.StartsWith("[General]\r\n") && bare.Name == "N" && bare.Get("Colours", "Combo1") == "1,1,1");
            Check("an old skin.ini without Version doesn't get one", bare.Get("General", "Version") == null);
        }

        // ------------------------------------------------------------ strip, mix, copy, replace, undo
        static void CvEngineTests(string tmp)
        {
            string home = Path.Combine(tmp, "engine"), stable = Path.Combine(home, "stable", "Skins"), osk = Path.Combine(home, "osk");
            Directory.CreateDirectory(stable);
            string target = Skin(stable, "Target",
                "// keep me\r\n[General]\r\nName: Target\r\nVersion: 2.4\r\nAnimationFramerate: 30\r\n[Fonts]\r\nHitCirclePrefix: mycircle\r\nScorePrefix: score\r\n[Colours]\r\nCombo1: 10,10,10\r\nCombo3: 30,30,30\r\nSliderBorder: 1,2,3\r\nMenuGlow: 4,5,6\r\n",
                "T", "cursor.png", "cursor@2x.png", "cursortrail.png", "normal-hitnormal.ogg", "normal-hitnormal.wav", "soft-hitclap2.wav", "hitcircle.png", "hitcircle@2x.png",
                "followpoint-0.png", "followpoint-1@2x.png", "followpoint-2.png", "mycircle-0.png", "mycircle-1@2x.png", "menu-back-0.png", "applause.mp3", "score-0.png", "taiko-bar-left.png", "readme.txt");
            string donor = Skin(home, "Donor",
                "[General]\r\nName: Donor\r\nCursorExpand: 0\r\n[Colours]\r\nCombo1: 200,0,0\r\n",
                "D", "cursor.png", "normal-hitnormal.mp3", "hitcircle.png", "followpoint.png", "default-0.png", "score-0.png");
            var before = Snapshot(target);

            var preset = OsuSkinPresetStore.Strip(donor, SkinPart.Hitsounds | SkinPart.Gameplay, "");
            Check("a preset holds only the picked groups", preset != null && preset.Parts == (SkinPart.Hitsounds | SkinPart.Gameplay) && preset.Files == 4
                && Has(preset.Dir, "normal-hitnormal.mp3") && !Has(preset.Dir, "cursor.png") && !Has(preset.Dir, "score-0.png"));
            var keys = OsuSkinIni.Load(Path.Combine(preset.Dir, "skin.ini"));
            Check("a preset keeps only its own skin.ini keys", keys.Get("Colours", "Combo1") == "200,0,0" && keys.Get("General", "CursorExpand") == null);
            string manifest = File.ReadAllText(Path.Combine(preset.Dir, "preset.ini"));
            Check("preset.ini describes the preset", manifest.Contains("DisplayName=Donor sounds + gameplay") && manifest.Contains("SourceSkin=Donor")
                && manifest.Contains("CreatedUtc=") && manifest.Contains("IncludedCategories=Hitsounds,Gameplay") && manifest.Contains("FileCount=4"));
            bool empty = false;
            try { OsuSkinPresetStore.Strip(donor, SkinPart.MenuAudio, "nothing"); } catch { empty = true; }
            Check("a group the skin doesn't have makes no preset", empty && OsuSkinPresetStore.List().Count == 1);

            var req = new ConvertRequest { Targets = { target }, ToStable = true, ToOsk = true, StableSkinsDir = stable, OskDir = osk };
            Check("convert asks for something to change", OsuSkinConverter.Problem(req) != null);
            req.Slots[SkinPart.Hitsounds] = new SkinSlot(preset.Dir, preset.Name);
            req.Slots[SkinPart.Gameplay] = new SkinSlot(preset.Dir, preset.Name);
            req.Slots[SkinPart.Cursor] = new SkinSlot(donor, "Donor");
            Check("a full request has no problem", OsuSkinConverter.Problem(req) == null);
            Check("a mix is named after the target", OsuSkinConverter.AutoName(req, "Target") == "Target [Mix]");

            var res = Go(req).Single();
            string made = res.FolderPath;
            Check("a new copy lands in Skins and as .osk", res.Ok && res.Name == "Target [Mix]" && made == Path.Combine(stable, "Target [Mix]")
                && Directory.Exists(made) && File.Exists(Path.Combine(osk, "Target [Mix].osk")));
            Check("the target itself is untouched", SameFiles(before, Snapshot(target)));
            Check("swapped sounds leave nothing behind", FromSkin(made, "normal-hitnormal.mp3", "D") && !Has(made, "normal-hitnormal.ogg") && !Has(made, "normal-hitnormal.wav") && !Has(made, "soft-hitclap2.wav"));
            Check("swapped gameplay leaves no @2x, frames or custom font",
                FromSkin(made, "hitcircle.png", "D") && !Has(made, "hitcircle@2x.png") && FromSkin(made, "followpoint.png", "D")
                && !Has(made, "followpoint-0.png") && !Has(made, "followpoint-1@2x.png") && !Has(made, "followpoint-2.png")
                && !Has(made, "mycircle-0.png") && !Has(made, "mycircle-1@2x.png") && FromSkin(made, "default-0.png", "D"));
            Check("swapped cursor leaves no old @2x or trail", FromSkin(made, "cursor.png", "D") && !Has(made, "cursor@2x.png") && !Has(made, "cursortrail.png"));
            Check("groups that weren't picked stay", FromSkin(made, "menu-back-0.png", "T") && FromSkin(made, "applause.mp3", "T") && FromSkin(made, "score-0.png", "T")
                && FromSkin(made, "taiko-bar-left.png", "T") && FromSkin(made, "readme.txt", "T"));
            var ini = OsuSkinIni.Load(Path.Combine(made, "skin.ini"));
            Check("only the swapped groups' skin.ini keys change",
                ini.Get("Colours", "Combo1") == "200,0,0" && ini.Get("Colours", "Combo3") == null && ini.Get("Colours", "SliderBorder") == null
                && ini.Get("Fonts", "HitCirclePrefix") == null && ini.Get("General", "AnimationFramerate") == null && ini.Get("General", "CursorExpand") == "0"
                && ini.Get("Colours", "MenuGlow") == "4,5,6" && ini.Get("Fonts", "ScorePrefix") == "score");
            Check("the copy is renamed, its version and comments kept", ini.Name == "Target [Mix]" && ini.Get("General", "Version") == "2.4" && ini.Text.Contains("// keep me"));

            var names = ZipCheck.Names(res.OskPath);
            Check(".osk is a clean zip of the skin", names != null && names.Contains("skin.ini") && names.Contains("normal-hitnormal.mp3")
                && !names.Any(n => n.StartsWith("./") || n.Contains("\\")) && ZipCheck.Looks(res.OskPath, OsuKind.Skin));
            Check("a second run doesn't overwrite the first", Go(req).Single().Name == "Target [Mix] (2)");

            OsuPaths.MadeSkinsDir = osk;
            Check("Render lists the .osk files Convert made", OsuPaths.ListSkins(null).Contains("Target [Mix]") && OsuPaths.FindOskForSkin("Target [Mix]", null, null) != null);
            OsuPaths.MadeSkinsDir = null;

            // batch
            var three = new[] { "One", "Two", "Three" }.Select(n => Skin(stable, n, "[General]\r\nName: " + n + "\r\n", n, "combobreak.mp3", "cursor.png")).ToList();
            var batch = new ConvertRequest { Targets = three.ToList(), ToStable = true, StableSkinsDir = stable, Name = "ignored for a batch" };
            batch.Tweaks.MuteComboBreak = true;
            var done = Go(batch);
            Check("a batch makes one copy per skin", done.Count == 3 && done.All(x => x.Ok && x.Name == x.Name.Split(' ')[0] + " [Tweaked]" && IsBytes(x.FolderPath, "combobreak.wav", OsuPaths.SilentWav44) && !Has(x.FolderPath, "combobreak.mp3")));
            var single = new ConvertRequest { Targets = { three[0] }, ToStable = true, StableSkinsDir = stable, Name = "My own name?" };
            single.Tweaks.MuteComboBreak = true;
            Check("a single copy takes the typed name, made safe", Go(single).Single().Name == "My own name_");
            var broken = new ConvertRequest { Targets = { Path.Combine(home, "gone"), three[1] }, ToStable = true, StableSkinsDir = stable };
            broken.Tweaks.MuteComboBreak = true;
            var mixed = Go(broken);
            Check("one bad skin doesn't stop the batch", mixed.Count == 2 && !mixed[0].Ok && mixed[0].Error != null && mixed[1].Ok);

            // cancel
            int skins = Directory.GetDirectories(stable).Length;
            var cts = new CancellationTokenSource();
            var inPlace = new ConvertRequest { Targets = { target }, InPlace = true };
            inPlace.Tweaks.MuteComboBreak = true;
            bool canceled = false;
            try { OsuSkinConverter.Run(inPlace, (msg, p) => { if (msg.Contains("Applying")) cts.Cancel(); }, cts.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Check("cancel leaves the skin as it was, with no backup", canceled && SameFiles(before, Snapshot(target)) && OsuSkinBackups.List().Count == 0 && Directory.GetDirectories(stable).Length == skins);

            // in place and undo
            var changed = Go(inPlace).Single();
            Check("replace in place changes the skin itself", changed.Ok && changed.FolderPath == target && IsBytes(target, "combobreak.wav", OsuPaths.SilentWav44)
                && OsuSkinIni.Load(Path.Combine(target, "skin.ini")).Name == "Target" && Directory.GetDirectories(stable).Length == skins);
            var backups = OsuSkinBackups.List();
            Check("a backup was made first", backups.Count == 1 && backups[0].Name == "Target" && backups[0].IsFolder && changed.Backup != null);
            Check("a backup knows its size", backups[0].Bytes >= before.Values.Count);
            OsuSkinBackups.Restore(backups[0]);
            Check("restore gives back exactly the old files", SameFiles(before, Snapshot(target)) && !Directory.GetDirectories(stable).Any(d => Path.GetFileName(d).StartsWith(".pour")));

            string file = Path.Combine(home, "Packed.osk");
            OsuSkinArchive.Pack(target, file);
            var packed = File.ReadAllBytes(file);
            var onFile = new ConvertRequest { Targets = { file }, InPlace = true };
            onFile.Tweaks.MuteComboBreak = true;
            var onOsk = Go(onFile).Single();
            Check("replace in place works on a .osk", onOsk.Ok && onOsk.OskPath == file && ZipCheck.Names(file).Contains("combobreak.wav") && !File.ReadAllBytes(file).SequenceEqual(packed));
            OsuSkinBackups.Restore(OsuSkinBackups.List().First(b => !b.IsFolder));
            Check("restore gives back the old .osk byte for byte", File.ReadAllBytes(file).SequenceEqual(packed));
            foreach (var b in OsuSkinBackups.List()) OsuSkinBackups.Delete(b);
            Check("backups can be deleted", OsuSkinBackups.List().Count == 0);

            // preset management
            OsuSkinPresetStore.Rename(preset, "Crisp");
            var copy = OsuSkinPresetStore.Duplicate(OsuSkinPresetStore.List().Single());
            Check("presets rename and duplicate", OsuSkinPresetStore.List().Count == 2 && copy.Name == "Crisp copy" && copy.Id != preset.Id && Has(copy.Dir, "normal-hitnormal.mp3"));
            string exported = OsuSkinPresetStore.ExportOsk(copy, osk);
            var inside = ZipCheck.Names(exported);
            Check("a preset exports as a .osk of its own", Path.GetFileName(exported) == "Crisp copy.osk" && inside.Contains("skin.ini") && !inside.Contains("preset.ini"));
            OsuSkinPresetStore.Delete(copy);
            Check("presets can be deleted", OsuSkinPresetStore.List().Single().Name == "Crisp");

            // the skin list
            Directory.CreateDirectory(Path.Combine(stable, "User"));
            File.Copy(exported, Path.Combine(home, "osk", "Zed.osk"));
            var list = OsuSkinLibrary.Scan(Path.Combine(home, "stable"), null, null, osk);
            Check("the skin list finds folders and .osk files and skips empty ones",
                list.Any(e => e.Name == "Target" && e.Badge == "Stable" && e.IsFolder) && list.Any(e => e.Name == "Zed" && e.Badge == "Made .osk") && !list.Any(e => e.Name == "User"));
            var zed = list.First(e => e.Name == "Zed");
            OsuSkinLibrary.Describe(zed);
            var t = list.First(e => e.Name == "Target");
            OsuSkinLibrary.Describe(t);
            Check("skin names are read from folders and from inside .osk files", t.IniName == "Target" && t.CursorImage != null && zed.IniName == "Crisp copy");
            Check("search matches name and badge", t.Matches("targ stab") && !t.Matches("targ zed"));
            Check("no working folders are left behind", !Directory.Exists(OsuSkinArchive.WorkRoot) || Directory.GetDirectories(OsuSkinArchive.WorkRoot).Length == 0);
        }

        // ------------------------------------------------------------ tweaks
        static void CvTweakTests(string tmp)
        {
            string stable = Path.Combine(tmp, "Skins");
            string skin = Skin(stable, "Loud", "[General]\r\nName: Loud\r\n[Colours]\r\nCombo1: 1,1,1\r\nCombo2: 2,2,2\r\nCombo3: 3,3,3\r\n[Mania]\r\nKeys: 4\r\nKeyImage0: mine\\key\r\n[CatchTheBeat]\r\nHyperDash: 1,1,1\r\n",
                "L", "combobreak.mp3", "normal-sliderslide.ogg", "failsound.mp3", "hit0-0.png", "hit0-1@2x.png", "hit50@2x.png", "hit300.png", "lighting.png", "comboburst-0.png",
                "followpoint-4.png", "sliderendcircle@2x.png", "scorebar-colour-0.png", "scorebar-colour-1.png", "taiko-bar-left.png", "mine/key.png", "keep.png", "hitcircle.png");
            File.WriteAllBytes(Path.Combine(skin, "cursor.png"), Png(40, 40, Color.Red, true));
            File.WriteAllBytes(Path.Combine(skin, "cursor@2x.png"), Png(80, 80, Color.Red, true));

            var r = new ConvertRequest { Targets = { skin }, ToStable = true, StableSkinsDir = stable };
            var t = r.Tweaks;
            t.MuteComboBreak = t.MuteSliders = t.MuteFailSection = true;
            t.HideLowHits = t.Hide300 = t.HideLighting = t.HideComboBursts = t.HideFollowPoints = t.HideSliderEnds = t.HideScorebar = true;
            t.CursorPercent = 150;
            t.CursorExpand = TriState.Off;
            t.CursorRotate = TriState.On;
            t.SmoothTrail = true;
            t.Combo[0] = Color.FromArgb(255, 92, 158);
            t.Combo[2] = Color.White;
            t.SliderBorder = Color.FromArgb(1, 2, 3);
            t.SliderTrack = Color.FromArgb(4, 5, 6);
            t.StripModes = true;
            Check("tweaks are counted per group", t.AudioCount == 3 && t.HudCount == 7 && t.CursorCount == 4 && t.ColourCount == 4 && t.SlimCount == 1 && t.Total == 19);
            var res = Go(r).Single();
            string d = res.FolderPath;
            Check("tweaked copies say so in the name", res.Ok && res.Name == "Loud [Tweaked]");
            Check("muted sounds are silent in every format", IsBytes(d, "combobreak.wav", OsuPaths.SilentWav44) && !Has(d, "combobreak.mp3")
                && IsBytes(d, "normal-sliderslide.wav", OsuPaths.SilentWav44) && IsBytes(d, "drum-slidertick.wav", OsuPaths.SilentWav44) && !Has(d, "normal-sliderslide.ogg") && !Has(d, "failsound.mp3"));
            Check("hidden elements are one blank pixel with no leftovers",
                IsBytes(d, "hit0.png", OsuPaths.TransparentPng1x1) && !Has(d, "hit0-0.png") && !Has(d, "hit0-1@2x.png") && !Has(d, "hit50@2x.png")
                && IsBytes(d, "hit300.png", OsuPaths.TransparentPng1x1) && IsBytes(d, "lighting.png", OsuPaths.TransparentPng1x1) && !Has(d, "comboburst-0.png")
                && !Has(d, "followpoint-4.png") && IsBytes(d, "followpoint.png", OsuPaths.TransparentPng1x1) && !Has(d, "sliderendcircle@2x.png")
                && !Has(d, "scorebar-colour-0.png") && IsBytes(d, "scorebar-colour.png", OsuPaths.TransparentPng1x1) && FromSkin(d, "hitcircle.png", "L"));
            using (var c = new Bitmap(Path.Combine(d, "cursor.png")))
            using (var c2 = new Bitmap(Path.Combine(d, "cursor@2x.png")))
                Check("the cursor is resized with its transparency", c.Width == 60 && c.Height == 60 && c2.Width == 120 && c.GetPixel(0, 0).A == 0 && c.GetPixel(30, 30).A == 255 && c.GetPixel(30, 30).R == 255);
            var ini = OsuSkinIni.Load(Path.Combine(d, "skin.ini"));
            Check("cursor switches and colours are written",
                ini.Get("General", "CursorExpand") == "0" && ini.Get("General", "CursorRotate") == "1" && ini.Get("Colours", "Combo1") == "255,92,158"
                && ini.Get("Colours", "Combo2") == "255,255,255" && ini.Get("Colours", "Combo3") == null && ini.Get("Colours", "SliderBorder") == "1,2,3" && ini.Get("Colours", "SliderTrackOverride") == "4,5,6");
            Check("smooth trail adds a cursor middle", IsBytes(d, "cursormiddle.png", OsuPaths.TransparentPng1x1));
            Check("other modes are stripped, their folders too", !Has(d, "taiko-bar-left.png") && !Has(d, "mine/key.png") && !Directory.Exists(Path.Combine(d, "mine"))
                && !ini.HasSection("Mania") && !ini.HasSection("CatchTheBeat") && FromSkin(d, "keep.png", "L"));

            var trail = new ConvertRequest { Targets = { skin }, ToStable = true, StableSkinsDir = stable };
            trail.Tweaks.NoTrail = true;
            Check("removing the trail blanks it", IsBytes(Go(trail).Single().FolderPath, "cursortrail.png", OsuPaths.TransparentPng1x1));

            string noIni = Skin(stable, "NoIni", null, "N", "hitcircle.png", "combobreak.mp3");
            var fix = new ConvertRequest { Targets = { noIni }, ToStable = true, StableSkinsDir = stable };
            fix.Tweaks.MuteComboBreak = true;
            var fixedIni = OsuSkinIni.Load(Path.Combine(Go(fix).Single().FolderPath, "skin.ini"));
            Check("a missing skin.ini is written", fixedIni.Name == "NoIni [Tweaked]" && fixedIni.Get("General", "Version") == "2.5");

            // preview order
            string sounds = Path.Combine(stable, "Sounds");
            Directory.CreateDirectory(sounds);
            foreach (var n in new[] { "soft-hitnormal.wav", "normal-hitclap.wav", "combobreak.wav", "menuhit.wav" }) File.WriteAllBytes(Path.Combine(sounds, n), Wav(0.1));
            Check("preview plays hitsounds, falling back to soft", OsuSkinAudio.PreviewFiles(sounds).Select(Path.GetFileName).SequenceEqual(new[] { "soft-hitnormal.wav", "normal-hitclap.wav", "combobreak.wav" }));
            Check("menu audio previews menu sounds", OsuSkinAudio.PreviewFiles(sounds, SkinPart.MenuAudio).Select(Path.GetFileName).SequenceEqual(new[] { "menuhit.wav" }));

            var gain = new ConvertRequest { Targets = { sounds }, ToStable = true, StableSkinsDir = stable, FfmpegExe = Path.Combine(tmp, "no-ffmpeg.exe") };
            gain.Tweaks.Normalize = true;
            Check("volume changes wait for ffmpeg", OsuSkinConverter.Problem(gain) != null);
            // Pour's own ffmpeg, or one on PATH
            string ffmpeg = new[] { Tools.FfmpegDir }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                .Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0 && d.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                .Select(d => Path.Combine(d, "ffmpeg.exe")).FirstOrDefault(File.Exists);
            if (ffmpeg == null) { o.WriteLine("note  no ffmpeg here: volume changes not run"); return; }
            gain.FfmpegExe = ffmpeg;
            var loud = Go(gain).Single();
            int peak = Peak(Path.Combine(loud.FolderPath, "soft-hitnormal.wav"));
            Check("normalize raises quiet hitsounds to about -1 dB", loud.Ok && peak > 27000 && peak <= 32767 && Peak(Path.Combine(sounds, "soft-hitnormal.wav")) < 4000);
            Check("normalize leaves menu sounds alone", Peak(Path.Combine(loud.FolderPath, "menuhit.wav")) < 4000);
            gain.Tweaks.Normalize = false;
            gain.Tweaks.GainDb = -6;
            int quiet = Peak(Path.Combine(Go(gain).Single().FolderPath, "soft-hitnormal.wav"));
            Check("-6 dB halves the loudness", quiet > 1500 && quiet < 1800);

            // an .ogg with headers but no sound, as skins use to mute an element
            string seed = Path.Combine(tmp, "seed.ogg"), mute = Path.Combine(sounds, "normal-sliderwhistle2.ogg");
            OsuSkinArchive.Run(ffmpeg, "-v error -y -f lavfi -i anullsrc=r=44100:cl=mono -t 0.005 -c:a libvorbis \"" + seed + "\"", tmp, CancellationToken.None, out _, 30000);
            if (!File.Exists(seed)) { o.WriteLine("note  this ffmpeg can't write .ogg: empty sound not run"); return; }
            File.WriteAllBytes(mute, EmptyOgg(File.ReadAllBytes(seed)));
            var silentBytes = File.ReadAllBytes(mute);
            var muted = Go(gain).Single();
            string result = Path.Combine(muted.FolderPath, "normal-sliderwhistle2.ogg");
            Check("a sound with no audio stays readable after a volume change", muted.Ok
                && (File.ReadAllBytes(result).SequenceEqual(silentBytes) || OsuSkinArchive.Run(ffmpeg, "-v error -i \"" + result + "\" -f null -", tmp, CancellationToken.None, out _, 30000) == 0));
        }

        // ------------------------------------------------------------ .osk in and out
        static void CvArchiveTests(string tmp)
        {
            string outer = Path.Combine(tmp, "outer");
            Skin(Path.Combine(outer, "Skin"), "Skin", "[General]\r\nName: Deep\r\n", "N", "hitcircle.png", "sub/score-0.png");
            string nested = Path.Combine(tmp, "Deep.osk");
            OsuSkinArchive.Pack(outer, nested);
            string flat = Path.Combine(tmp, "flat");
            OsuSkinArchive.Extract(nested, flat);
            Check("a nested Skin/Skin .osk is flattened", Has(flat, "skin.ini") && Has(flat, "hitcircle.png") && Has(flat, "sub/score-0.png") && !Directory.Exists(Path.Combine(flat, "Skin")));
            var r = new ConvertRequest { Targets = { nested }, ToOsk = true, OskDir = Path.Combine(tmp, "out") };
            r.Tweaks.HideLighting = true;
            var res = Go(r).Single();
            var names = res.Ok ? ZipCheck.Names(res.OskPath) : null;
            Check("and packed flat again", names != null && names.Contains("skin.ini") && names.Contains("sub/score-0.png") && !names.Any(n => n.StartsWith("Skin/")));

            string uni = Skin(tmp, "テスト skin", "[General]\r\nName: テスト\r\n", "U", "hitcircle.png", "ノート.png", "[brackets] it's.png");
            string uniOsk = Path.Combine(tmp, "テスト.osk"), back = Path.Combine(tmp, "uni-back");
            OsuSkinArchive.Pack(uni, uniOsk);
            OsuSkinArchive.Extract(uniOsk, back);
            Check("names in any language survive .osk packing", SameFiles(Snapshot(uni), Snapshot(back)));

            string evil = Path.Combine(tmp, "evil.osk");
            File.WriteAllBytes(evil, MakeStoredZipBytes("../escape.png", new byte[] { 1, 2, 3 }));
            bool refused = false;
            try { OsuSkinArchive.Extract(evil, Path.Combine(tmp, "evil-out")); } catch { refused = true; }
            Check("a .osk that unpacks outside its folder is refused", refused && !File.Exists(Path.Combine(tmp, "escape.png")));

            string stale = OsuSkinArchive.NewWork();
            OsuSkinArchive.CleanTemp(DateTime.UtcNow.AddHours(2));
            Check("old working folders are cleared", !Directory.Exists(stale));
        }

        // ------------------------------------------------------------ the tab itself
        static void CvPanelTests(string dir, string tmp)
        {
            string root = Path.Combine(tmp, "stable"), skins = Path.Combine(root, "Skins");
            Directory.CreateDirectory(skins);
            string[] names = { "WhiteCat 2.1", "- # Aristia(Edit) # -", "Rafis HDDT", "Seoul v9", "Cookiezi 35", "yugen" };
            Color[] tints = { Color.White, Color.HotPink, Color.Gold, Color.DeepSkyBlue, Color.LimeGreen, Color.Violet };
            for (int i = 0; i < names.Length; i++)
            {
                string s = Skin(skins, names[i], "[General]\r\nName: " + names[i] + "\r\nAuthor: " + (i % 2 == 0 ? "sample author" : "") + "\r\n", "S" + i,
                    "normal-hitnormal.wav", "combobreak.wav", "hitcircle.png", "menuhit.wav", "score-0.png");
                File.WriteAllBytes(Path.Combine(s, "cursor.png"), Png(64, 64, tints[i], true));
            }
            var library = OsuSkinLibrary.Scan(root, null, null, null);
            library.ForEach(OsuSkinLibrary.Describe);
            foreach (var p0 in OsuSkinPresetStore.List()) OsuSkinPresetStore.Delete(p0);
            var sounds = OsuSkinPresetStore.Strip(library[2].Path, SkinPart.Hitsounds, "Crisp hitsounds");
            OsuSkinPresetStore.Strip(library[0].Path, SkinPart.Cursor, "");
            OsuSkinPresetStore.Strip(library[3].Path, SkinPart.All, "Everything from Seoul with a rather long preset name that has to be cut");

            Theme.SetMode(ThemeMode.Dark);
            string ini = Path.Combine(tmp, "settings.ini");
            var st = new Settings { SaveTo = ini, OsuStableDir = root, OsuLazerDir = Path.Combine(tmp, "lazer"), Folder = Path.Combine(tmp, "downloads"), OsuMode = true, OsuView = "convert" };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            app.RefreshAppearance();
            p.Location = new Point(-4000, -4000);
            p.SwitchPageForTest(NavPage.Osu);
            p.Show();
            Application.DoEvents();
            p.O.CvSetLibraryForTest(library, skins);
            void Draw() { p.Relayout(); using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b); }
            void Shot(string file) { Draw(); SavePage(p, Path.Combine(dir, file + ".png"), NavPage.Osu); }
            void Click(string key) { Draw(); p.ClickForTest(key); Draw(); }
            TextBox NameBox() => p.Controls.OfType<TextBox>().FirstOrDefault(b => b.Visible);

            Check("Convert never runs the replay poll", !p.O.OsuPollActiveForTest);
            foreach (bool wide in new[] { false, true })
            {
                st.NavExpanded = wide;
                Draw();
                var header = new[] { "osuview0", "osuview1", "osuview2", "cvrefresh", "ontop", "hide" }.Select(k => p.HitForTest(k)).ToList();
                bool apart = header.All(x => !x.IsEmpty && x.Right <= p.Width && x.X >= p.NavWForTest)
                    && !header.SelectMany((a, i) => header.Skip(i + 1).Select(b => a.IntersectsWith(b))).Any(x => x);
                Check("Convert header: tabs, refresh, pin and close don't overlap, sidebar " + (wide ? "open" : "closed"), apart);
            }
            st.NavExpanded = false;

            Shot("cv-empty");
            Check("nothing picked: Convert is off", p.HitForTest("cvgo").IsEmpty && NameBox() == null);
            p.O.CvSetTargetsForTest(library.First(e => e.Name == "WhiteCat 2.1"));
            Draw();
            Check("one skin shows the name box", NameBox() != null && p.HitForTest("cvgo").IsEmpty);
            p.O.CvSetSlotForTest(SkinPart.Hitsounds, sounds.Dir, sounds.Name);
            p.O.CvSetSlotForTest(SkinPart.Cursor, library[3].Path, library[3].Name);
            Draw();
            Check("with a change picked Convert is on", !p.HitForTest("cvgo").IsEmpty);
            Shot("cv-mix");

            Click("cvgroup1"); Click("cvgroup1");
            p.O.CvOpenGroupForTest(0, true);
            Click("cvmutecombo");
            Check("a tweak chip turns on", p.O.CvTweaksForTest.MuteComboBreak);
            Click("cvnotrail");     // closed group: nothing to click yet
            p.O.CvOpenGroupForTest(2, true);
            Click("cvnotrail");
            Click("cvsmooth");
            Check("remove trail and smooth trail switch each other off", p.O.CvTweaksForTest.SmoothTrail && !p.O.CvTweaksForTest.NoTrail);
            Click("cvexpand2");
            Check("grow on click: Keep, On, Off", p.O.CvTweaksForTest.CursorExpand == TriState.Off);
            p.O.CvTweaksForTest.GainDb = -4;
            p.O.CvTweaksForTest.CursorPercent = 130;
            p.O.CvTweaksForTest.Combo[0] = Color.HotPink;
            p.O.CvTweaksForTest.SliderBorder = Color.White;
            Shot("cv-mix-audio-cursor");
            int top = p.HitForTest("cvgroup0").Y;
            for (int i = 0; i < 5; i++) p.O.CvOpenGroupForTest(i, true);
            Draw();
            Check("the Mix list scrolls when groups are open", p.O.CvMaxScrollForTest > 0);
            p.O.CvScrollForTest(330);
            Shot("cv-mix-scrolled");
            Check("scrolled controls can't be clicked outside the list", new[] { "cvtarget", "cvslot1", "cvgroup0" }.All(k => p.HitForTest(k).IsEmpty || p.O.CvListForTest.Contains(p.HitForTest(k))));
            p.O.CvScrollForTest(10000);
            Draw();
            Shot("cv-mix-bottom");
            Click("cvstrip");
            Check("slim down chip works at the bottom", p.O.CvTweaksForTest.StripModes);
            Click("cvmode1");
            Check("Replace in place is remembered", st.CvInPlace && Settings.Load(ini).CvInPlace && p.O.CvRequestForTest.InPlace);
            Check("replacing in place has no name box", NameBox() == null);
            Shot("cv-inplace");
            Click("cvmode0");
            Click("cvosk");
            Check("outputs are remembered", !st.CvInPlace && st.CvOsk && Settings.Load(ini).CvOsk && Settings.Load(ini).CvStable);
            Click("cvosk");
            var request = p.O.CvRequestForTest;
            Check("stable found: a new copy goes there", request.ToStable && !request.ToOsk && request.StableSkinsDir == skins);
            p.O.CvSetLibraryForTest(library, null);
            request = p.O.CvRequestForTest;
            Check("no stable: .osk instead", !request.ToStable && request.ToOsk && request.OskDir == Path.Combine(tmp, "downloads", "osu", "skins"));
            p.O.CvSetLibraryForTest(library, skins);
            Click("cvreset");
            Check("Reset clears every tweak", !p.O.CvTweaksForTest.Any && p.O.CvRequestForTest.Slots.Count == 2);
            for (int i = 0; i < 5; i++) p.O.CvOpenGroupForTest(i, false);
            p.O.CvScrollForTest(0);

            p.O.CvSetTargetsForTest(library[0], library[1], library[2]);
            Draw();
            Check("a batch has no name box", NameBox() == null && !p.HitForTest("cvgo").IsEmpty);
            Shot("cv-batch");

            p.O.CvSetBusyForTest(true, "2/3 · Packing .osk…", 0.55);
            Draw();
            Check("while converting only Cancel and the tabs work", p.HitForTest("cvtarget").IsEmpty && p.HitForTest("cvslot1").IsEmpty && p.HitForTest("cvgo").IsEmpty && !p.HitForTest("cvcancel").IsEmpty);
            Shot("cv-busy");
            p.O.CvSetBusyForTest(false);

            // a real run through the button
            p.O.CvSetTargetsForTest(library.First(e => e.Name == "yugen"));
            Click("cvgo");
            var until = DateTime.Now.AddSeconds(30);
            do { Application.DoEvents(); Thread.Sleep(10); Draw(); } while (p.HitForTest("cvuse").IsEmpty && DateTime.Now < until);
            string expected = Path.Combine(skins, "yugen [Mix]");
            Check("the Convert button makes the skin", Directory.Exists(expected) && !p.HitForTest("cvuse").IsEmpty && NameBox() == null);
            Check("no .osk was asked for, so Open .osk is off", p.HitForTest("cvopenosk").IsEmpty);
            Shot("cv-done");
            Click("cvuse");
            Check("Use in Render picks the new skin and switches tab", st.OsuSkin == "yugen [Mix]" && st.OsuView == "render");
            st.OsuView = "convert";
            p.SwitchPageForTest(NavPage.Osu);
            p.O.CvSetResultsForTest(new List<ConvertResult> { new ConvertResult { Name = "Seoul v9", Error = "The skin folder is in use. Switch to another skin in osu! and try again." } });
            Shot("cv-failed");
            Click("cvback");

            // drag and drop, folders
            Check("a whole Skins folder is not taken for one skin", !OsuUi.CvLooksLikeSkin(skins) && OsuUi.CvLooksLikeSkin(library[0].Path));
            var drop = OsuUi.CvDroppable(new[] { library[0].Path, skins, Path.Combine(tmp, "missing.osk"), ini });
            Check("only skins can be dropped", drop.SequenceEqual(new[] { library[0].Path }));

            Click("cvtab1");
            Check("Presets tab has its own name box", NameBox() != null && !p.HitForTest("cvpreset" + sounds.Id).IsEmpty);
            Shot("cv-presets-empty-source");
            p.O.CvSetPresetSourceForTest(library[1]);
            Click("cvpart" + (int)SkinPart.Cursor);
            Shot("cv-presets");
            int count = OsuSkinPresetStore.List().Count;
            Click("cvsave");
            until = DateTime.Now.AddSeconds(30);
            do { Application.DoEvents(); Thread.Sleep(10); Draw(); } while (p.HitForTest("cvsave").IsEmpty && DateTime.Now < until);
            Check("Save makes a preset", OsuSkinPresetStore.List().Count == count + 1);
            Click("cvpreset" + sounds.Id);
            Check("clicking a preset puts it into Mix", p.O.CvRequestForTest.Slots[SkinPart.Hitsounds].Path == sounds.Dir && !p.HitForTest("cvtarget").IsEmpty);

            Click("cvtab2");
            Shot("cv-backups-empty");
            var change = new ConvertRequest { Targets = { library[4].Path }, InPlace = true };
            change.Tweaks.HideLighting = true;
            Go(change);
            Click("cvtab0");
            Click("cvtab2");
            Check("Backups lists the saved skin", OsuSkinBackups.List().Count == 1 && !p.HitForTest("cvbackup" + Path.GetFileName(OsuSkinBackups.List()[0].Dir)).IsEmpty && NameBox() == null);
            Shot("cv-backups");

            foreach (var mode in new[] { ThemeMode.Oled, ThemeMode.Light })
            {
                p.ApplyTheme(mode);
                string tag = mode == ThemeMode.Oled ? "oled" : "light";
                Click("cvtab0");
                p.O.CvOpenGroupForTest(3, true);
                p.O.CvTweaksForTest.Combo[1] = Color.Gold;
                Shot("cv-mix-" + tag);
                Click("cvtab1");
                Shot("cv-presets-" + tag);
                Click("cvtab2");
                Shot("cv-backups-" + tag);
            }
            Check("Convert keeps the pink accent", Theme.Accent.ToArgb() == Theme.OsuPink.ToArgb());

            // save the mix as a preset, then bring it back
            Theme.SetMode(ThemeMode.Dark);
            p.ApplyTheme(ThemeMode.Dark);
            foreach (var old in OsuSkinPresetStore.List()) OsuSkinPresetStore.Delete(old);
            Click("cvtab0");
            for (int i = 0; i < 5; i++) p.O.CvOpenGroupForTest(i, false);
            p.O.CvScrollForTest(0);
            p.O.CvTweaksForTest.CopyFrom(new TweakSet());
            foreach (var part in OsuSkinManifest.Parts) p.O.CvClearSlotForTest(part);
            p.O.CvSetTargetsForTest();
            Draw();
            Check("nothing mixed: Save preset is off", p.HitForTest("cvsavemix").IsEmpty);
            p.O.CvSetSlotForTest(SkinPart.Hitsounds, library[2].Path, library[2].Name);
            p.O.CvSetSlotForTest(SkinPart.Cursor, library[3].Path, library[3].Name);
            p.O.CvTweaksForTest.HideLighting = true;
            Draw();
            Check("a mix can be saved without picking a target", !p.HitForTest("cvsavemix").IsEmpty && p.HitForTest("cvgo").IsEmpty);
            Check("Save preset and Convert sit side by side", p.O.CvMixNameForTest == "My mix");
            p.O.CvSetTargetsForTest(library[4]);
            Draw();
            Check("the two bar buttons don't overlap", !p.HitForTest("cvgo").IsEmpty && p.HitForTest("cvsavemix").Right <= p.HitForTest("cvgo").X);
            p.O.CvSaveMixForTest("Evening mix");
            var done2 = DateTime.Now.AddSeconds(30);
            while (p.O.CvSavingForTest && DateTime.Now < done2) { Application.DoEvents(); Thread.Sleep(10); }
            var made = OsuSkinPresetStore.List().SingleOrDefault();
            Check("Save preset stores the mix", made != null && made.Mix && made.Name == "Evening mix" && made.Tweaks.HideLighting);
            Shot("cv-mix-saved");
            p.O.CvTweaksForTest.CopyFrom(new TweakSet { Hide300 = true });
            foreach (var part in OsuSkinManifest.Parts) p.O.CvClearSlotForTest(part);
            p.O.CvSetSlotForTest(SkinPart.Interface, library[0].Path, library[0].Name);
            Click("cvtab1");
            Shot("cv-presets-mix");
            Click("cvpreset" + made.Id);
            var restored = p.O.CvRequestForTest;
            Check("using a saved mix brings back its picks and tweaks, and nothing else",
                restored.Slots.Count == 2 && restored.Slots.ContainsKey(SkinPart.Hitsounds) && restored.Slots[SkinPart.Cursor].Path == made.Dir
                && restored.Tweaks.HideLighting && !restored.Tweaks.Hide300);

            // popups
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
            {
                Theme.SetMode(mode);
                string tag = mode == ThemeMode.Dark ? "dark" : "light";
                float scale;
                using (var g = p.CreateGraphics()) scale = g.DpiX / 96f;
                var thumbs = library.ToDictionary(e => e.Path, e => new Bitmap(e.CursorImage ?? Path.Combine(e.Path, "cursor.png")));
                using (var pick = new SkinPickerPopup(library, new[] { library[0], library[2] }, true, new Point(-4000, -4000), (int)(400 * scale), scale,
                    e => thumbs.TryGetValue(e.Path, out var b) ? b : null, l => { }, () => { }, () => { }))
                {
                    var hh = pick.Handle;
                    using (var b = new Bitmap(pick.Width, pick.Height)) { pick.DrawToBitmap(b, new Rectangle(0, 0, pick.Width, pick.Height)); b.Save(Path.Combine(dir, "cv-picker-" + tag + ".png"), ImageFormat.Png); }
                }
                foreach (var b in thumbs.Values) b.Dispose();
                using (var input = new InputPopup("Combo colour 1", "#FF5C9E", true, new Point(-3000, -4000), scale, t => { }, () => { }, () => { }))
                {
                    var hh = input.Handle;
                    using (var b = new Bitmap(input.Width, input.Height)) { input.DrawToBitmap(b, new Rectangle(0, 0, input.Width, input.Height)); b.Save(Path.Combine(dir, "cv-colour-" + tag + ".png"), ImageFormat.Png); }
                }
            }

            // putting Pour away in the middle of a conversion must not cancel it
            st.OsuView = "convert";
            p.SwitchPageForTest(NavPage.Osu);
            Click("cvtab0");
            p.O.CvSetTargetsForTest(library.First(e => e.Name == "Seoul v9"));
            Click("cvgo");
            var run = p.O.CvRunForTest;
            p.Hide();
            Check("hiding Pour doesn't cancel a conversion", run != null && !run.IsCancellationRequested && p.ConvertProgress >= 0);
            var wait = DateTime.Now.AddSeconds(30);
            while (p.ConvertProgress >= 0 && DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(10); }
            Check("it finishes while hidden and says so", p.ConvertProgress < 0 && Directory.GetDirectories(skins, "Seoul v9 [*").Length == 1
                && app.LastConvertNotice != null && app.LastConvertNotice.StartsWith("Skin converted: Seoul v9"));
            p.Show();
            p.ShowConvertResults();
            Draw();
            Check("the result is waiting when Pour opens again", !p.HitForTest("cvuse").IsEmpty);
            Click("cvback");

            // exiting is different: that stops it and leaves no half made skin
            p.O.CvSetTargetsForTest(library.First(e => e.Name == "Rafis HDDT"));
            Click("cvgo");
            run = p.O.CvRunForTest;
            app.LastConvertNotice = null;
            p.StopConvert();
            bool stopped = run != null && run.IsCancellationRequested;
            wait = DateTime.Now.AddSeconds(30);
            while (p.ConvertProgress >= 0 && DateTime.Now < wait) { Application.DoEvents(); Thread.Sleep(10); }
            Check("exiting cancels a conversion cleanly", stopped && p.ConvertProgress < 0 && !Directory.GetDirectories(skins).Any(d => Path.GetFileName(d).StartsWith(".pour")));

            p.Hide();
            Check("hiding Pour leaves nothing polling or playing", !p.O.OsuPollActiveForTest && !OsuSkinAudio.IsPlaying);
            p.Dispose();
            Theme.SetMode(ThemeMode.Dark);
            Theme.SetAccent(Theme.DefaultAccent);
        }
    }
}
