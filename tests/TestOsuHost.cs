using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Pour
{
    // osu! Mode is a downloadable module: what the base does without it, and what the download refuses to install
    static partial class Tests
    {
        static void OsuHostTests(string dir)
        {
            string scratch = Path.Combine(Path.GetFullPath(dir), "osu-host");
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            Directory.CreateDirectory(scratch);
            var module = OsuHost.Module;
            OsuHost.RootOverride = Path.Combine(scratch, "modules");
            OsuHost.Module = null;
            try
            {
                // ---- not installed: osu! Mode is off, whatever the saved setting says
                var st = new Settings { OsuMode = true };
                var app = new App(st, null);
                var p = app.Panel;
                Check("host: a saved osu! Mode without the module is not on", !app.OsuOn && !p.HasOsuForTest);
                Check("host: no sidebar and the normal width without the module", p.NavWForTest == 0);
                Check("host: the accent isn't the osu! pink without the module", Theme.Accent != Theme.OsuPink);
                p.SwitchPageForTest(NavPage.Osu);
                p.SwitchPageForTest(NavPage.Settings);
                using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                Check("host: Settings offers Download, not the toggle", p.HitForTest("osudownload") != Rectangle.Empty && p.HitForTest("osumode") == Rectangle.Empty);
                var d = new Downloader(new Settings());
                var j = d.Add("https://osu.ppy.sh/beatmapsets/2282701");
                Check("host: an osu! link is an ordinary link without the module", j != null && !j.IsOsu);
                Check("host: nothing is waiting or busy without the module", OsuHost.Module == null && !OsuHost.IsOsuLink("https://osu.ppy.sh/beatmapsets/1"));
                Check("host: the module isn't found", !OsuHost.TryLoad(out string why) && why == "not installed");

                // ---- the row while it downloads and when it fails
                foreach (var phase in new[] { OsuHost.Phase.Downloading, OsuHost.Phase.Installing, OsuHost.Phase.Failed })
                {
                    OsuHost.SetStateForTest(phase, phase == OsuHost.Phase.Downloading ? 0.42 : -1, phase == OsuHost.Phase.Failed ? "Couldn't download. Check your connection." : null);
                    using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                    bool busy = phase != OsuHost.Phase.Failed;
                    Check("host: while " + phase + " the button " + (busy ? "is gone, so it can't be clicked twice" : "is Retry"),
                        busy == (p.HitForTest("osudownload") == Rectangle.Empty));
                    if (phase == OsuHost.Phase.Downloading) SavePicture(p, Path.Combine(dir, "osu-host-downloading.png"));
                    if (phase == OsuHost.Phase.Failed) SavePicture(p, Path.Combine(dir, "osu-host-failed.png"));
                }
                OsuHost.SetStateForTest(OsuHost.Phase.Idle);
                SavePicture(p, Path.Combine(dir, "osu-host-download.png"));

                // ---- what the install refuses
                string zipEvil = Path.Combine(scratch, "evil.zip");
                using (var za = ZipFile.Open(zipEvil, ZipArchiveMode.Create))
                {
                    var e = za.CreateEntry("..\\..\\escaped.txt");
                    using (var w = new StreamWriter(e.Open())) w.Write("no");
                }
                Check("host: a zip that climbs out of the folder is refused", Throws(() => OsuHost.Unpack(zipEvil)) && !File.Exists(Path.Combine(scratch, "escaped.txt")));
                string zipEmpty = Path.Combine(scratch, "empty.zip");
                using (var za = ZipFile.Open(zipEmpty, ZipArchiveMode.Create)) { var e = za.CreateEntry("readme.txt"); using (var w = new StreamWriter(e.Open())) w.Write("x"); }
                Check("host: a zip without the module is refused", Throws(() => OsuHost.Unpack(zipEmpty)));
                string zipOld = Path.Combine(scratch, "old.zip");
                using (var za = ZipFile.Open(zipOld, ZipArchiveMode.Create))
                    za.CreateEntryFromFile(typeof(object).Assembly.Location, "Pour.Osu.dll");     // a real assembly, of another version
                Check("host: a module built for another version is refused", Throws(() => OsuHost.Unpack(zipOld)));
                Check("host: a refused module leaves nothing behind", !File.Exists(OsuHost.DllPath) && (!Directory.Exists(OsuHost.Root) || !Directory.GetDirectories(OsuHost.Root).Any()));

                // ---- Download with the test override pointing at a bad file, then at nothing
                string old = Environment.GetEnvironmentVariable(OsuHost.UrlOverrideVar);
                try
                {
                    Environment.SetEnvironmentVariable(OsuHost.UrlOverrideVar, zipEvil);
                    RunInstall();
                    Check("host: a bad download ends as an error with a retry", OsuHost.State == OsuHost.Phase.Failed && !string.IsNullOrEmpty(OsuHost.Error) && OsuHost.Module == null);
                    Environment.SetEnvironmentVariable(OsuHost.UrlOverrideVar, Path.Combine(scratch, "missing.zip"));
                    RunInstall();
                    Check("host: a missing file is reported, not thrown", OsuHost.State == OsuHost.Phase.Failed && OsuHost.Error.Length > 0);
                }
                finally { Environment.SetEnvironmentVariable(OsuHost.UrlOverrideVar, old); }
                OsuHost.SetStateForTest(OsuHost.Phase.Idle);
                Check("host: the asset name follows the version", OsuHost.AssetName == "Pour-osu-mode-" + OsuHost.Version + ".zip" && OsuHost.AssetUrl.EndsWith("/v" + OsuHost.Version + "/" + OsuHost.AssetName));
            }
            finally
            {
                OsuHost.Module = module;
                OsuHost.RootOverride = null;
                OsuHost.SetStateForTest(OsuHost.Phase.Idle);
            }

            // ---- the module arrives while Pour is open: the panel that already exists picks it up, no restart
            OsuHost.Module = null;
            {
                var st = new Settings { OsuMode = true };
                var app = new App(st, null);
                var p = app.Panel;
                p.SwitchPageForTest(NavPage.Settings);
                using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                bool before = p.HitForTest("osudownload") != Rectangle.Empty && !app.OsuOn && p.NavWForTest == 0;
                OsuHost.Module = module;                                  // what OsuHost.Install does on the UI thread
                p.AttachOsu();
                app.RefreshAppearance();
                using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                Check("host: Download was showing before the module came", before);
                Check("host: once it has come the same panel has the osu! page and the toggle",
                    p.HasOsuForTest && app.OsuOn && p.NavWForTest > 0 && p.HitForTest("osumode") != Rectangle.Empty && p.HitForTest("osudownload") == Rectangle.Empty);
                bool painted = true;
                try
                {
                    foreach (var view in new[] { "download", "render", "convert", "beatsnap" })
                    {
                        st.OsuView = view;
                        p.SwitchPageForTest(NavPage.Osu);
                        using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                    }
                }
                catch { painted = false; }
                Check("host: every osu! page draws on a panel that got the module late", painted && p.HitForTest("osuview3") != Rectangle.Empty);
            }

            // ---- installed: the toggle
            {
                var st = new Settings { OsuMode = true };
                var app = new App(st, null);
                var p = app.Panel;
                Check("host: with the module a saved osu! Mode is on", app.OsuOn && p.HasOsuForTest && p.NavWForTest > 0);
                p.SwitchPageForTest(NavPage.Settings);
                using (var b = new Bitmap(p.Width, p.Height)) p.PaintForTest(b);
                Check("host: Settings shows the toggle, not Download", p.HitForTest("osumode") != Rectangle.Empty && p.HitForTest("osudownload") == Rectangle.Empty);
                p.ClickForTest("osumode");
                Check("host: the toggle turns it off and the sidebar goes", !st.OsuMode && !app.OsuOn && p.NavWForTest == 0);
            }
        }

        static bool Throws(Action a) { try { a(); return false; } catch { return true; } }

        static void RunInstall()
        {
            OsuHost.Install(null);
            for (int i = 0; i < 200 && OsuHost.Busy; i++) Thread.Sleep(25);
            Thread.Sleep(50);
        }

        static void SavePicture(PourPanel p, string path)
        {
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b); b.Save(path); }
        }
    }
}
