using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pour
{
    // BeatSnap as an add-on: off and not installed by default, install and uninstall, and nothing left running.
    // Temp folders only, made up downloads, never the network and never a real game
    static partial class Tests
    {
        // before anything draws the panel: BeatSnap's folders are never the real ones
        static void BsRedirect(string root)
        {
            BsAddon.Dir = Path.Combine(root, "Pour", "beatsnap");
            BsStore.FilePath = Path.Combine(root, "Pour", "beatsnap.ini");
            PourPanel.BsScanOff = true;       // never look for a game or walk the real Songs folder
        }

        static void BeatSnapTests(string dir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "PourBsTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            BsRedirect(tmp);
            var real = BsAddon.Parts;
            try
            {
                BsPinnedTests(real);
                BsSettingTests(tmp);
                BsAddon.Parts = BsFakeParts(out var downloads);
                BsInstallTests(downloads);
                BsUninstallTests(tmp, downloads);
                BsAddonPanelTests(tmp, downloads);
                BsReaderTests();
                BsAddon.Parts = real;
                BsEngineTests(tmp);
            }
            finally
            {
                BsAddon.Parts = real;
                PourPanel.BsFetch = null;
                BsProcs.KillAll();
                BsRedirect(Path.Combine(Path.GetFullPath(dir), "beatsnap-data"));
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        static void BsPinnedTests(BsPart[] parts)
        {
            Check("addon: three downloads, each from its author's own release",
                parts.Length == 3
                && parts[0].Url.StartsWith("https://api.nuget.org/v3-flatcontainer/processmemorydatafinder/0.8.5/")
                && parts[1].Url.StartsWith("https://api.nuget.org/v3-flatcontainer/osumemorydataprovider/0.10.3/")
                && parts[2].Url.StartsWith("https://github.com/Francesco149/oppai-ng/releases/download/4.1.0/"));
            Check("addon: every download and every file has a SHA256 and a plain file name",
                parts.All(p => p.ArchiveSha.Length == 64 && p.FileSha.Length == 64 && p.ArchiveSha.All(Uri.IsHexDigit) && p.FileSha.All(Uri.IsHexDigit)
                    && p.File == Path.GetFileName(p.File) && !p.Url.Contains("latest")));
            Check("addon: no BeatSnap binaries are built into Pour",
                !typeof(PourPanel).Assembly.GetManifestResourceNames().Any(n => n.EndsWith(".dll") || n.EndsWith(".exe") || n.EndsWith(".bin")));
        }

        static void BsSettingTests(string tmp)
        {
            string ini = Path.Combine(tmp, "settings.ini");
            Check("addon: off by default", !new Settings().BeatSnap && !Settings.Load(ini).BeatSnap);
            new Settings { OsuMode = true }.Save(ini);
            Check("addon: turning osu! Mode on doesn't turn BeatSnap on", Settings.Load(ini).OsuMode && !Settings.Load(ini).BeatSnap && File.ReadAllText(ini).Contains("beatsnap=0"));
            new Settings { OsuMode = true, BeatSnap = true, OsuView = "beatsnap" }.Save(ini);
            var back = Settings.Load(ini);
            Check("addon: the choice and the tab are remembered", back.BeatSnap && back.OsuView == "beatsnap");
            File.WriteAllText(ini, "beatsnap=yes\r\n");
            Check("addon: a bad value means off", !Settings.Load(ini).BeatSnap);
        }

        static byte[] BsZip(string entry, byte[] content, string extra = null)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                using (var s = zip.CreateEntry(entry).Open()) s.Write(content, 0, content.Length);
                if (extra != null) using (var s = zip.CreateEntry(extra).Open()) s.WriteByte(1);
            }
            return ms.ToArray();
        }

        // stand-ins with the same file names and their own checksums
        static BsPart[] BsFakeParts(out Dictionary<string, byte[]> downloads)
        {
            var got = downloads = new Dictionary<string, byte[]>();
            return new[] { "ProcessMemoryDataFinder.dll", "OsuMemoryDataProvider.dll", "oppai.exe" }.Select(file =>
            {
                byte[] content = Encoding.UTF8.GetBytes("made up " + file);
                byte[] zip = BsZip("lib/" + file, content, "../outside.txt");
                got[file] = zip;
                return new BsPart { Name = file, File = file, Url = "https://example.invalid/" + file, Entry = "lib/" + file, ArchiveSha = BsAddon.Sha(zip), FileSha = BsAddon.Sha(content) };
            }).ToArray();
        }

        static Func<BsPart, CancellationToken, Task<byte[]>> BsServe(Dictionary<string, byte[]> downloads) => (p, ct) => Task.FromResult(downloads[p.File]);

        static Exception BsTryInstall(Func<BsPart, CancellationToken, Task<byte[]>> fetch, CancellationToken ct = default(CancellationToken))
        {
            try { BsAddon.InstallAsync(m => { }, ct, fetch).GetAwaiter().GetResult(); return null; }
            catch (Exception ex) { return ex; }
        }

        static void BsInstallTests(Dictionary<string, byte[]> downloads)
        {
            BsAddon.Recheck();
            Check("addon: not installed to begin with", !BsAddon.Installed && !Directory.Exists(BsAddon.Dir));

            var tampered = BsZip("lib/oppai.exe", Encoding.UTF8.GetBytes("something else"));
            var ex = BsTryInstall((p, ct) => Task.FromResult(p.File == "oppai.exe" ? tampered : downloads[p.File]));
            Check("addon: a download that doesn't match its SHA256 installs nothing at all", ex is InvalidDataException && !BsAddon.Installed && !Directory.Exists(BsAddon.Dir));

            string goodSha = BsAddon.Parts[1].FileSha;
            BsAddon.Parts[1].FileSha = new string('0', 64);
            ex = BsTryInstall(BsServe(downloads));
            BsAddon.Parts[1].FileSha = goodSha;
            Check("addon: a file inside that doesn't match installs nothing", ex is InvalidDataException && !Directory.Exists(BsAddon.Dir));

            var cancel = new CancellationTokenSource();
            ex = BsTryInstall((p, ct) => { cancel.Cancel(); return Task.FromResult(downloads[p.File]); }, cancel.Token);
            Check("addon: a canceled install leaves nothing", ex is OperationCanceledException && !Directory.Exists(BsAddon.Dir));

            ex = BsTryInstall(BsServe(downloads));
            Check("addon: installs into its own folder (" + ex?.Message + ")", ex == null && BsAddon.Installed);
            Check("addon: only the three wanted files are taken out of the downloads",
                Directory.GetFiles(BsAddon.Dir, "*", SearchOption.AllDirectories).Length == 3 && !File.Exists(Path.Combine(Path.GetDirectoryName(BsAddon.Dir), "outside.txt")));

            File.WriteAllText(BsAddon.PathOf("oppai.exe"), "swapped");
            bool refused = false;
            try { BsAddon.ReadVerified("oppai.exe"); } catch (InvalidDataException) { refused = true; }
            Check("addon: a file changed after installing is not used", refused && BsOppai.Stars(BsMap.Parse(BsFixture(), "s")) == 0);
        }

        static void BsUninstallTests(string tmp, Dictionary<string, byte[]> downloads)
        {
            string pour = Path.Combine(tmp, "Pour");
            Check("uninstall: only a Pour\\beatsnap folder may be deleted",
                BsAddon.SafeToDelete(Path.Combine(pour, "beatsnap")) && BsAddon.SafeToDelete(Path.Combine(pour, "beatsnap") + "\\")
                && !BsAddon.SafeToDelete(null) && !BsAddon.SafeToDelete("") && !BsAddon.SafeToDelete(@"Pour\beatsnap")
                && !BsAddon.SafeToDelete(@"C:\") && !BsAddon.SafeToDelete(pour) && !BsAddon.SafeToDelete(Path.Combine(pour, "bin"))
                && !BsAddon.SafeToDelete(Path.Combine(tmp, "other", "beatsnap")) && !BsAddon.SafeToDelete(Path.Combine(pour, "beatsnap", ".."))
                && !BsAddon.SafeToDelete(@"C:\Pour"));

            string keep = Path.Combine(tmp, "unrelated");
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(keep, "mine.txt"), "x");
            string home = BsAddon.Dir;
            BsAddon.Dir = keep;
            Check("uninstall: a wrong folder is left alone", BsAddon.Uninstall() != null && File.Exists(Path.Combine(keep, "mine.txt")));
            BsAddon.Dir = home;

            var others = new[] { Path.Combine(pour, "settings.ini"), Path.Combine(pour, "beatsnap.ini"), Path.Combine(pour, "bin", "yt-dlp.exe"), Path.Combine(pour, "osu-skin-backups", "a", "skin.ini") };
            foreach (var f in others) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "keep"); }
            BsTryInstall(BsServe(downloads));
            Directory.CreateDirectory(Path.Combine(BsAddon.Dir, "work", "map-1"));
            File.WriteAllText(Path.Combine(BsAddon.Dir, "work", "map-1", "a.osu"), "x");
            string problem = BsAddon.Uninstall();
            Check("uninstall: removes the add-on's folder (" + problem + ")", problem == null && !Directory.Exists(BsAddon.Dir) && !BsAddon.Installed);
            Check("uninstall: settings, presets, tools and skin backups stay", others.All(f => File.Exists(f) && File.ReadAllText(f) == "keep"));
            Check("uninstall: doing it twice is fine", BsAddon.Uninstall() == null);
        }

        // a program that would run for half a minute, started the way BeatSnap starts its own
        static Process BsLongProcess(CancellationToken ct)
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 30 127.0.0.1")
                { UseShellExecute = false, CreateNoWindow = true }
            };
            return BsProcs.Start(p, ct) ? p : null;
        }

        static void BsWait(Func<bool> done)
        {
            for (int i = 0; i < 400 && !done(); i++) { Application.DoEvents(); Thread.Sleep(25); }
            Application.DoEvents();
        }

        static void BsAddonPanelTests(string tmp, Dictionary<string, byte[]> downloads)
        {
            string ini = Path.Combine(tmp, "ui-settings.ini");
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { SaveTo = ini, OsuStableDir = Path.Combine(tmp, "stable"), OsuLazerDir = Path.Combine(tmp, "lazer"), Folder = Path.Combine(tmp, "downloads"), OsuMode = true, OsuView = "beatsnap" };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            int asked = 0;
            PourPanel.BsFetch = (part, ct) => { asked++; return Task.FromResult(downloads[part.File]); };

            void Draw() { p.Relayout(); using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b, null); }
            bool Has(string key) { Draw(); return !p.HitForTest(key).IsEmpty; }
            void Click(string key) { Draw(); p.ClickForTest(key); Application.DoEvents(); }

            p.SwitchPageForTest(NavPage.Osu);
            Check("panel: osu! Mode without BeatSnap has Download, Render and Convert only", Has("osuview0") && Has("osuview1") && Has("osuview2") && !Has("osuview3"));
            Check("panel: a remembered BeatSnap tab falls back to Download", !p.BsViewForTest && Has("osupaste"));
            p.SwitchPageForTest(NavPage.Settings);
            Check("panel: Settings offers to install it, and nothing has been downloaded", Has("bsinstall") && !Has("bsaddon") && !Has("bsuninstall") && asked == 0 && !Directory.Exists(BsAddon.Dir));

            Click("bsinstall");
            BsWait(() => !p.BsInstallingForTest);
            Check("panel: Install downloads the three files and switches it on (" + p.BsInstallNoteForTest + ")", asked == 3 && BsAddon.Installed && st.BeatSnap && File.ReadAllText(ini).Contains("beatsnap=1"));
            Check("panel: installed, the row has a switch and Uninstall", Has("bsaddon") && Has("bsuninstall") && !Has("bsinstall"));

            Draw();
            Rectangle sw = p.HitForTest("bsaddon"), un = p.HitForTest("bsuninstall"), mode = p.HitForTest("osumode"), folder = p.HitForTest("changefolder");
            Check("panel: the row's controls sit inside the window without overlapping",
                !sw.IntersectsWith(un) && !sw.IntersectsWith(mode) && !un.IntersectsWith(mode) && !un.IntersectsWith(folder)
                && new Rectangle(0, 0, p.Width, p.Height).Contains(sw) && new Rectangle(0, 0, p.Width, p.Height).Contains(un) && un.Top >= mode.Bottom);

            p.SwitchPageForTest(NavPage.Osu);
            Check("panel: the BeatSnap tab is there, and opens", Has("osuview3") && p.BsViewForTest);
            Draw();
            float scale;
            using (var g = p.CreateGraphics()) scale = g.DpiX / 96f;
            var bold = Theme.Ui(Weight.Bold, 10f, scale);       // shared with the panel: not disposed here
            var names = new[] { "Download", "Render", "Convert", "BeatSnap" };
            var cells = Enumerable.Range(0, 4).Select(i => p.HitForTest("osuview" + i)).ToArray();
            Check("panel: four tab names fit, even in bold",
                Enumerable.Range(0, 4).All(i => TextRenderer.MeasureText(names[i], bold, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width <= cells[i].Width));
            p.ShowOsuViewForTest("convert");        // the tab with a third header button
            Draw();
            Check("panel: the tabs stay clear of the header buttons",
                p.HitForTest("osuview3").Right <= p.HitForTest("cvrefresh").Left && p.HitForTest("cvrefresh").Right <= p.HitForTest("ontop").Left && p.HitForTest("ontop").Right <= p.HitForTest("hide").Left);
            p.ShowOsuViewForTest("beatsnap");
            Check("panel: the BeatSnap page draws", Has("bsbrowse") && Has("bslink"));

            // leaving in every way ends what BeatSnap started
            var running = BsLongProcess(p.BsLifeForTest);
            Check("cleanup: a BeatSnap program is running", running != null && !running.HasExited);
            p.ShowOsuViewForTest("download");
            Check("cleanup: going to another tab ends it", running.WaitForExit(3000) && BsProcs.Count == 0);
            Check("cleanup: and nothing new starts afterwards", BsLongProcess(p.BsLifeForTest) == null && BsProcs.Count == 0);

            p.ShowOsuViewForTest("beatsnap");
            running = BsLongProcess(p.BsLifeForTest);
            p.Show();
            p.Hide();
            Check("cleanup: closing the window ends it", running != null && running.WaitForExit(3000));

            p.ShowOsuViewForTest("beatsnap");
            running = BsLongProcess(p.BsLifeForTest);
            p.SwitchPageForTest(NavPage.Settings);
            Check("cleanup: opening Settings ends it", running != null && running.WaitForExit(3000));

            p.ShowOsuViewForTest("beatsnap");
            running = BsLongProcess(p.BsLifeForTest);
            p.StopBeatSnap();     // what exiting Pour (and Pour.exe --exit) calls
            Check("cleanup: exiting ends it", running != null && running.WaitForExit(3000));

            p.ShowOsuViewForTest("download");
            p.ShowOsuViewForTest("beatsnap");
            running = BsLongProcess(p.BsLifeForTest);
            st.OsuMode = false;
            app.RefreshAppearance();
            Check("cleanup: switching osu! Mode off ends it", running != null && running.WaitForExit(3000));
            p.SwitchPageForTest(NavPage.Settings);
            Check("panel: with osu! Mode off there is no BeatSnap row, and the choice is kept", !Has("bsinstall") && !Has("bsaddon") && st.BeatSnap && !p.BsOnForTest);
            st.OsuMode = true;
            app.RefreshAppearance();

            BsLeaveWhileMaking(tmp, p);

            p.SwitchPageForTest(NavPage.Settings);
            Click("bsaddon");
            Check("panel: switched off, it stays installed but the tab goes", !st.BeatSnap && BsAddon.Installed);
            p.SwitchPageForTest(NavPage.Osu);
            Check("panel: no tab while off", !Has("osuview3") && !p.BsViewForTest);

            p.SwitchPageForTest(NavPage.Settings);
            Click("bsuninstall");
            Check("panel: Uninstall asks first", Has("bsremoveyes") && Has("bsremoveno") && BsAddon.Installed);
            Click("bsremoveno");
            Check("panel: Keep keeps it", BsAddon.Installed && Has("bsuninstall"));
            Click("bsaddon");
            Click("bsuninstall");
            Click("bsremoveyes");
            var saved = Settings.Load(ini);
            Check("panel: Remove deletes the files and switches it off", !Directory.Exists(BsAddon.Dir) && !st.BeatSnap && !saved.BeatSnap && Has("bsinstall"));
            Check("panel: other settings are as they were", saved.OsuMode && saved.Folder == st.Folder && saved.OsuStableDir == st.OsuStableDir);

            PourPanel.BsFetch = (part, ct) => { throw new System.Net.WebException("offline"); };
            Click("bsinstall");
            BsWait(() => !p.BsInstallingForTest);
            Check("panel: a failed download says so and can be retried", !BsAddon.Installed && !st.BeatSnap && p.BsInstallNoteForTest != null && Has("bsinstall"));
            p.Dispose();
        }

        // leaving while a map is being made cancels it and writes nothing
        static void BsLeaveWhileMaking(string tmp, PourPanel p)
        {
            string ff = Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
            if (!File.Exists(ff)) { Check("cleanup: export cancel skipped, ffmpeg isn't installed here", true); return; }
            string map = Path.Combine(tmp, "long map");
            Directory.CreateDirectory(map);
            File.WriteAllText(Path.Combine(map, "x [Insane].osu"), BsFixture(), new UTF8Encoding(true));
            var psi = new ProcessStartInfo(ff, "-y -hide_banner -f lavfi -i sine=frequency=440:duration=900 -c:a libmp3lame \"" + Path.Combine(map, "audio.mp3") + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var make = Process.Start(psi)) { make.StandardError.ReadToEnd(); make.WaitForExit(); }

            p.ShowOsuViewForTest("beatsnap");
            p.BsOpenForTest(map);
            p.BsEditorForTest.SetRate(1.25m);
            p.BsCreateForTest();
            BsWait(() => BsProcs.Count > 0 || !p.BsBusyForTest);
            bool started = BsProcs.Count > 0;
            p.ShowOsuViewForTest("download");
            BsWait(() => !p.BsBusyForTest);
            string out_ = Path.Combine(tmp, "downloads", "osu", "beatsnap");
            Check("cleanup: leaving while a map is being made cancels it (" + p.BsFailForTest + ")",
                started && !p.BsBusyForTest && p.BsFailForTest == "Canceled" && BsProcs.Count == 0 && (!Directory.Exists(out_) || Directory.GetFiles(out_).Length == 0));
        }

        // stand-ins shaped like OsuMemoryDataProvider's reader, which Pour uses by name
        public class BsFakeGeneral { public int OsuStatus { get; set; } }
        public class BsFakeBeatmap { public string FolderName { get; set; } public string OsuFileName { get; set; } }
        public class BsFakeAddresses
        {
            public BsFakeGeneral GeneralData { get; } = new BsFakeGeneral();
            public BsFakeBeatmap Beatmap { get; } = new BsFakeBeatmap();
        }
        public class BsFakeReader
        {
            public static int Status;
            public static bool Readable = true;
            public BsFakeReader(string windowTitleHint = null) { }
            public bool CanRead => Readable;
            public BsFakeAddresses OsuMemoryAddresses { get; } = new BsFakeAddresses();
            public bool TryRead<T>(T into) where T : class
            {
                if (into is BsFakeGeneral g) g.OsuStatus = Status;
                if (into is BsFakeBeatmap b) { b.FolderName = "1 Artist - Song"; b.OsuFileName = "x.osu"; }
                return true;
            }
        }

        static void BsReaderTests()
        {
            using (var reader = new BsStableReader(typeof(BsFakeReader)))
            {
                BsFakeReader.Readable = true;
                BsFakeReader.Status = 5;
                var s = reader.Read();
                Check("reader: in song select it gives the map's folder and file", s != null && s.OnMapSelect && s.Folder == "1 Artist - Song" && s.File == "x.osu");
                BsFakeReader.Status = 2;
                s = reader.Read();
                Check("reader: while playing it reports nothing", s != null && !s.OnMapSelect && s.File == null);
                BsFakeReader.Readable = false;
                Check("reader: no game, no answer", reader.Read() == null);
            }
        }
    }
}
