using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pour
{
    // Run: PourTests.exe <output folder>. Writes results.txt and panel pictures. Never reads or saves the real settings.
    static partial class Tests
    {
        static int fails; static StringWriter o = new StringWriter();
        static void Check(string name, bool ok) { o.WriteLine((ok ? "ok    " : "FAIL  ") + name); if (!ok) fails++; }

        [STAThread]
        static int Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : ".";
            Settings.FilePathOverride = Path.GetFullPath(Path.Combine(dir, "test-settings.ini"));   // never the real settings.ini
            Log.Path = Path.GetFullPath(Path.Combine(dir, "crash.log"));   // never the real one
            CvRedirect(Path.Combine(Path.GetFullPath(dir), "convert-data"));    // never the real skin, preset or backup folders
            BsRedirect(Path.Combine(Path.GetFullPath(dir), "beatsnap-data"));    // never the real BeatSnap folder or presets
            if (args.Length > 1 && args[1] == "web")
            {
                try { WebDoorTests(dir); } catch (Exception ex) { o.WriteLine("CRASH " + ex); fails++; }
                o.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
                File.WriteAllText(Path.Combine(dir, "results.txt"), o.ToString());
                return fails;
            }
            if (args.Length > 1 && (args[1] == "premium" || args[1] == "ui"))
            {
                // "ui": the window tests alone, for machines without PowerShell (the convert tests need it)
                try { if (args[1] == "ui") { Pictures(dir); PinTests(dir); BeatSnapTests(dir); } SharedFeatureTests(dir); PremiumTests(dir); MotionTests(dir); }
                catch (Exception ex) { o.WriteLine("CRASH " + ex); fails++; }
                o.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
                File.WriteAllText(Path.Combine(dir, "results.txt"), o.ToString());
                return fails;
            }
            try { Logic(); DragCopyArabicTests(dir); SkinColourTests(); ConvertTests(dir); Pictures(dir); PinTests(dir); BeatSnapTests(dir); SharedFeatureTests(dir); MotionTests(dir); WebDoorTests(dir); }
            catch (Exception ex) { o.WriteLine("CRASH " + ex); fails++; }
            o.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
            File.WriteAllText(Path.Combine(dir, "results.txt"), o.ToString());
            return fails;
        }

        static void Logic()
        {
            string realSettings = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "settings.ini"));
            Check("tests never touch real settings.ini", !string.Equals(Path.GetFullPath(Settings.FilePath), realSettings, StringComparison.OrdinalIgnoreCase));
            Check("Lexend Medium loads", AppFonts.Medium != null);
            Check("Lexend Bold loads", AppFonts.Bold != null);
            Check("link keeps no trailing comma", Fmt.AnyUrls("see https://a.com/x, ok")[0] == "https://a.com/x");
            Check("link keeps no trailing dot", Fmt.OnlyUrls("https://a.com/x.")[0] == "https://a.com/x");
            Check("query link untouched", Fmt.OnlyUrls("https://a.com/w?v=1_-")[0] == "https://a.com/w?v=1_-");

            Check("single video opens file", !new Job { FilesDone = 1 }.OpensFolder);
            Check("playlist toggle with one video opens file", !new Job { Playlist = true, Count = 1, FilesDone = 1 }.OpensFolder);
            Check("playlist opens folder", new Job { Playlist = true, Count = 8, FilesDone = 8 }.OpensFolder);
            Check("partial playlist opens folder", new Job { Playlist = true, Count = 8, FilesDone = 1 }.OpensFolder);
            Check("result folder", new Job { FilePath = @"C:\a\List\01.mp4" }.ResultFolder == @"C:\a\List");

            var d = new Downloader(new Settings());
            var j = d.Add("https://a.com/1");
            Check("plain pour doesn't open", !j.OpenWhenDone);
            Check("duplicate isn't added", d.Add("https://a.com/1", true) == null && d.Jobs.Count == 1);
            Check("Pour & open applies to a running link", j.OpenWhenDone);

            d = new Downloader(new Settings());
            d.AddAndOpen(new[] { "https://a.com/1", "https://a.com/2" });
            Check("several links don't each open", d.Jobs.All(x => !x.OpenWhenDone && x.OpenGroup > 0));
            d.Jobs[0].State = JobState.Done;
            Check("batch waits for the last one", !d.SettleOpenGroups());
            d.Jobs[1].State = JobState.Failed;
            Check("batch opens once when finished", d.SettleOpenGroups());
            Check("batch never opens twice", !d.SettleOpenGroups());

            d = new Downloader(new Settings());
            d.AddAndOpen(new[] { "https://a.com/1", "https://a.com/2" });
            foreach (var x in d.Jobs) x.State = JobState.Failed;
            Check("all failed opens nothing", !d.SettleOpenGroups());

            Check("time in seconds", Fmt.Seconds("83") == 83);
            Check("time m:ss", Fmt.Seconds("1:23") == 83);
            Check("time h:mm:ss", Fmt.Seconds("1:02:03") == 3723);
            Check("bad times refused", Fmt.Seconds("") < 0 && Fmt.Seconds("abc") < 0 && Fmt.Seconds("1:75") < 0 && Fmt.Seconds("1:2:3:4") < 0 && Fmt.Seconds("-5") < 0);
            Check("clock text", Fmt.Clock(83) == "1:23" && Fmt.Clock(3723) == "1:02:03");
            Check("GIF range ok", Fmt.GifRange("1:00", "1:10", out int ga, out int gb) && ga == 60 && gb == 70);
            Check("GIF To must be after From", !Fmt.GifRange("0:10", "0:10", out _, out _));
            Check("GIF limit is 60 seconds", Fmt.GifRange("0:00", "1:00", out _, out _) && !Fmt.GifRange("0:00", "1:01", out _, out _));

            var gs = new Settings { Gif = true, Mp3 = true, Playlist = true, GifFrom = "0:05", GifTo = "0:12" };
            d = new Downloader(gs);
            var g = d.Add("https://a.com/gif");
            Check("GIF job is one video, not MP3", g.Gif && !g.Mp3 && !g.Playlist);
            Check("GIF job keeps the range", g.ClipFrom == 5 && g.ClipTo == 12);
            gs.GifTo = "9:00";
            var g2 = d.Add("https://a.com/gif2");
            Check("bad range from clipboard uses first 10 seconds", g2.ClipFrom == 0 && g2.ClipTo == 10);

            g.TempDir = @"C:\t\x";
            var ga2 = Downloader.BuildArgs(g, gs, "ff");
            Check("GIF cuts only the chosen part", ga2.Contains("*5-12") && ga2.Contains("--force-keyframes-at-cuts"));
            Check("GIF works in its temp folder", ga2[ga2.IndexOf("-P") + 1] == @"C:\t\x");
            Check("GIF skips cover art", !ga2.Contains("--embed-thumbnail"));
            var mp4 = Downloader.BuildArgs(new Job { Url = "https://a.com/v", Quality = "1080" }, new Settings(), "ff");
            Check("normal MP4 is not cut", !mp4.Contains("--download-sections"));


            string tmp = Path.Combine(Path.GetTempPath(), "PourTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                Check("GIF name", Path.GetFileName(Downloader.FreeGifPath(tmp, "Clip")) == "Clip.gif");
                File.WriteAllText(Path.Combine(tmp, "Clip.gif"), "x");
                Check("GIF never overwrites", Path.GetFileName(Downloader.FreeGifPath(tmp, "Clip")) == "Clip (2).gif");

                OsuTests(tmp);
                OsuGetTests(tmp);
            }
            finally { Directory.Delete(tmp, true); }
        }

        // renders must use the skin's colours: danser-go's defaults are rainbow circles, sliders and cursor
        static void SkinColourTests()
        {
            Dictionary<string, object> Obj(Dictionary<string, object> from, params string[] path)
            {
                foreach (var k in path) from = (Dictionary<string, object>)from[k];
                return from;
            }
            string rainbowBase = "{\"Skin\":{\"UseColorsFromSkin\":false,\"UseBeatmapColors\":true,\"Cursor\":{\"UseSkinCursor\":false,\"Scale\":1.5}},"
                + "\"Cursor\":{\"Colors\":{\"EnableRainbow\":true,\"RainbowSpeed\":8}},"
                + "\"Objects\":{\"Colors\":{\"UseSkinComboColors\":false,\"UseBeatmapComboColors\":true,\"UseComboColors\":true,\"Color\":{\"EnableRainbow\":true},"
                + "\"Sliders\":{\"Border\":{\"Color\":{\"EnableRainbow\":true}},\"Body\":{\"Color\":{\"EnableRainbow\":true},\"InnerAlpha\":0.8}}}}}";

            foreach (var baseJson in new[] { null, rainbowBase })
                foreach (var skinName in new[] { "Default", "WhiteCat" })
                {
                    var json = MiniJson.ParseObject(DanserConfig.BuildSettingsJson(new OsuRenderOptions { Skin = skinName }, false, baseJson));
                    string what = " (" + skinName + (baseJson == null ? ", new profile)" : ", over a rainbow profile)");
                    var sk = Obj(json, "Skin");
                    var oc = Obj(json, "Objects", "Colors");
                    Check("render uses the skin's colours and cursor" + what,
                        Equals(sk["UseColorsFromSkin"], true) && Equals(sk["UseBeatmapColors"], false) && Equals(Obj(sk, "Cursor")["UseSkinCursor"], true)
                        && Equals(oc["UseSkinComboColors"], true) && Equals(oc["UseComboColors"], false) && Equals(oc["UseBeatmapComboColors"], false));
                    Check("render has no rainbow on objects, sliders or cursor" + what,
                        Equals(Obj(oc, "Color")["EnableRainbow"], false)
                        && Equals(Obj(oc, "Sliders", "Border", "Color")["EnableRainbow"], false)
                        && Equals(Obj(oc, "Sliders", "Body", "Color")["EnableRainbow"], false)
                        && Equals(Obj(json, "Cursor", "Colors")["EnableRainbow"], false));
                    Check("render draws no frame around the play area" + what, Equals(Obj(json, "Gameplay", "Boundaries")["Enabled"], false));
                }
            var dimmed = Obj(MiniJson.ParseObject(DanserConfig.BuildSettingsJson(new OsuRenderOptions { Dim = 80 }, false,
                "{\"Playfield\":{\"Background\":{\"Dim\":{\"Intro\":0,\"Normal\":0.95,\"Breaks\":0.5}}}}")), "Playfield", "Background", "Dim");
            Check("break dim follows the dim setting, under danser's own key",
                Math.Abs(Convert.ToDouble(dimmed["Normal"]) - 0.8) < 0.001 && Math.Abs(Convert.ToDouble(dimmed["Breaks"]) - 0.6) < 0.001 && !dimmed.ContainsKey("Break"));
            string kept = DanserConfig.BuildSettingsJson(new OsuRenderOptions(), false, rainbowBase);
            Check("other danser settings are kept", kept.Contains("InnerAlpha") && kept.Contains("RainbowSpeed") && kept.Contains("1.5"));
        }

        static void OsuGetTests(string tmp)
        {
            // links
            var l = OsuLink.Parse("https://osu.ppy.sh/beatmapsets/2282701#osu/4867578");
            Check("beatmapset link", l.Kind == OsuKind.Map && l.SetId == 2282701 && l.BeatmapId == 0);
            Check("/s/ link", OsuLink.Parse("https://osu.ppy.sh/s/39804").SetId == 39804);
            Check("/beatmaps/ link", OsuLink.Parse("https://osu.ppy.sh/beatmaps/4867578").BeatmapId == 4867578);
            Check("/b/ link with a mode query", OsuLink.Parse("https://old.ppy.sh/b/129891?m=0").BeatmapId == 129891);
            Check("legacy /p/beatmap link", OsuLink.Parse("https://osu.ppy.sh/p/beatmap?s=41823").SetId == 41823);
            Check("other osu! pages are left alone", OsuLink.Parse("https://osu.ppy.sh/users/2").Kind == OsuKind.None && OsuLink.Parse("https://osu.ppy.sh/beatmapsets?q=x").Kind == OsuKind.None);
            Check("videos stay with yt-dlp", OsuLink.Parse("https://www.youtube.com/watch?v=abc").Kind == OsuKind.None);
            Check("direct .osk", OsuLink.Parse("https://example.com/skins/My%20Skin.osk?x=1").Kind == OsuKind.Skin);
            Check("GitHub blob becomes raw", OsuLink.Parse("https://github.com/a/b/blob/main/Skin.osk").DirectUrl == "https://github.com/a/b/raw/main/Skin.osk");
            Check("GitHub release download", OsuLink.Parse("https://github.com/a/b/releases/download/v1/Skin.osk").Kind == OsuKind.Skin);
            Check("a GitHub release page is only a skin in the osu! view",
                OsuLink.Parse("https://github.com/a/b/releases/tag/v2").Kind == OsuKind.None
                && OsuLink.Parse("https://github.com/a/b/releases/tag/v2", true).GitHubApi == "https://api.github.com/repos/a/b/releases/tags/v2"
                && OsuLink.Parse("https://github.com/a/b/releases/latest", true).GitHubApi == "https://api.github.com/repos/a/b/releases/latest");
            string drive = "https://drive.usercontent.google.com/download?id=1AbCdEfGhIjKlMn&export=download&confirm=t";
            Check("Google Drive file link", OsuLink.Parse("https://drive.google.com/file/d/1AbCdEfGhIjKlMn/view?usp=sharing", true).DirectUrl == drive);
            Check("Google Drive open link", OsuLink.Parse("https://drive.google.com/open?id=1AbCdEfGhIjKlMn", true).DirectUrl == drive);
            Check("Drive in normal pasting stays with yt-dlp", OsuLink.Parse("https://drive.google.com/file/d/1AbCdEfGhIjKlMn/view").Kind == OsuKind.None);
            Check("Mega and MediaFire go to the browser",
                OsuLink.Parse("https://mega.nz/file/abc#key", true).Kind == OsuKind.Browser
                && OsuLink.Parse("https://www.mediafire.com/file/q1/Skin.osk/file").Kind == OsuKind.Browser);
            Check("unknown host in the osu! view goes to the browser", OsuLink.Parse("https://skins.example.com/skin/55", true).Kind == OsuKind.Browser);
            Check("GitHub asset prefers .osk", OsuGet.PickGitHubAsset("{\"assets\":[{\"browser_download_url\":\"https://github.com/a/b/releases/download/v1/x.zip\"},{\"browser_download_url\":\"https://github.com/a/b/releases/download/v1/x.osk\"}]}") == "https://github.com/a/b/releases/download/v1/x.osk");

            // mirrors
            Check("Catboy no-video address", OsuGet.Mirrors[0].Url(5, false) == "https://catboy.best/d/5n" && OsuGet.Mirrors[0].Url(5, true) == "https://catboy.best/d/5");
            Check("osu.direct no-video address", OsuGet.Mirrors[1].Url(5, false) == "https://osu.direct/api/d/5?noVideo=1");
            Check("server names can't leave the folder", OsuGet.SafeFileName("..\\..\\evil.osz", "x", ".osz") == "evil.osz" && OsuGet.SafeFileName("..", "77", ".osz") == "77.osz" && OsuGet.SafeFileName("CON", "x", ".osk") == "_CON.osk" && OsuGet.SafeFileName("a\"b.exe", "x", ".osz") == "ab.exe.osz");
            Check("title from a mirror file name", OsuGet.TitleFromFileName("2282701 Artist - Song [no video].osz", 2282701) == "Artist - Song");

            // zip check
            string z = Path.Combine(tmp, "z.bin");
            byte[] map = MakeStoredZipBytes("a [Hard].osu", Encoding.UTF8.GetBytes("osu file format v14 and some padding"));
            File.WriteAllBytes(z, map);
            Check("a map zip passes", ZipCheck.Looks(z, OsuKind.Map));
            File.WriteAllBytes(z, map.Take(map.Length - 10).ToArray());
            Check("a cut-off zip fails", !ZipCheck.Looks(z, OsuKind.Map));
            File.WriteAllText(z, "<!doctype html><html><body>Not found, try again later</body></html>");
            Check("a web page fails", !ZipCheck.Looks(z, OsuKind.Map));
            File.WriteAllBytes(z, MakeStoredZipBytes("cursor.png", new byte[64]));
            Check("a skin zip is a skin, not a map", ZipCheck.Looks(z, OsuKind.Skin) && !ZipCheck.Looks(z, OsuKind.Map));
            File.WriteAllBytes(z, MakeStoredZipBytes("../../skin.ini", new byte[64]));
            Check("a zip that unpacks outside its folder fails", !ZipCheck.Looks(z, OsuKind.Skin));
            File.WriteAllBytes(z, MakeStoredZipBytes("setup.exe", new byte[64]));
            Check("a program zip isn't a skin", !ZipCheck.Looks(z, OsuKind.Skin));

            // the fallback chain, with no network
            string oldRoot = OsuGet.TempRoot;
            OsuGet.TempRoot = Path.Combine(tmp, "osu-get");
            try
            {
                var asked = new System.Collections.Generic.List<string>();
                var mock = new MockHttpHandler(req =>
                {
                    string u = req.RequestUri.ToString();
                    asked.Add(u);
                    if (u.Contains("/api/v2/b/")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"beatmapset_id\":2282701}") };
                    if (u.StartsWith("https://catboy.best/d/")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>slow down, this is not a beatmap</html>") };
                    if (u.StartsWith("https://osu.direct/")) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                    var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(map) };
                    ok.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "\"2282701 Artist - Song.osz\"" };
                    return ok;
                });
                string got = null, title = null;
                var r = Task.Run(() => OsuGet.RunAsync(OsuLink.Parse("https://osu.ppy.sh/b/4867578"), new OsuGetOptions(), null, t => title = t, CancellationToken.None, mock,
                    (file, kind, opt) => { got = file; return new OsuGetResult { Note = "imported" }; })).GetAwaiter().GetResult();
                Check("beatmap id is looked up, then mirrors are tried in order", asked.Count == 4 && asked[1] == "https://catboy.best/d/2282701n" && asked[2].StartsWith("https://osu.direct/") && asked[3].Contains("nerinyan"));
                Check("the first real zip is imported under the mirror's name", r.Note == "imported" && Path.GetFileName(got) == "2282701 Artist - Song.osz" && title == "Artist - Song");
                Check("the file stays for osu! to read", File.Exists(got));
                OsuGet.CleanTemp();
                Check("a fresh download isn't cleaned", File.Exists(got));
                OsuGet.CleanTemp(DateTime.UtcNow.AddMinutes(20));
                Check("old downloads are cleaned", !File.Exists(got));

                var dead = new MockHttpHandler(req => new HttpResponseMessage(HttpStatusCode.NotFound));
                string message = null;
                try { Task.Run(() => OsuGet.RunAsync(OsuLink.Parse("https://osu.ppy.sh/s/1"), new OsuGetOptions(), null, null, CancellationToken.None, dead, (f, k, op) => null)).GetAwaiter().GetResult(); }
                catch (Exception ex) { message = ex.Message; }
                Check("every mirror failing says so and leaves nothing", message == "No mirror has this beatmap right now" && Directory.GetDirectories(OsuGet.TempRoot).Length == 0);

                // stable closed: maps go to the configured Songs folder, skins are unpacked
                string root = Path.Combine(tmp, "stable-closed");
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, "osu!.me.cfg"), "# osu\r\nBeatmapDirectory = MyMaps\r\n");
                Check("cfg BeatmapDirectory, relative", OsuInstalls.SongsDir(root, "me") == Path.Combine(root, "MyMaps"));
                Check("cfg BeatmapDirectory, absolute", OsuInstalls.ParseBeatmapDirectory("BeatmapDirectory = D:\\Maps\r\n") == "D:\\Maps");
                Check("Songs without a cfg", OsuInstalls.SongsDir(Path.Combine(tmp, "nothing"), "me").EndsWith("Songs"));
                string osz = Path.Combine(tmp, "drop.osz");
                File.WriteAllBytes(osz, map);
                OsuGet.DropIntoStable(osz, OsuKind.Map, root);
                Check("closed stable gets the .osz in its Songs folder", File.Exists(Path.Combine(root, "MyMaps", "drop.osz")) && !File.Exists(osz));
                string osk = Path.Combine(tmp, "Neat.osk");
                File.WriteAllBytes(osk, MakeStoredZipBytes("skin.ini", Encoding.UTF8.GetBytes("[General]\r\nName: Neat and padded out\r\n")));
                OsuGet.DropIntoStable(osk, OsuKind.Skin, root);
                Check("closed stable gets the skin unpacked", File.Exists(Path.Combine(root, "Skins", "Neat", "skin.ini")));
            }
            finally { OsuGet.TempRoot = oldRoot; }

            // where it goes
            Check("auto prefers a running lazer", OsuGet.ResolveTargets("auto", true, true, true, true) == OsuTargets.Lazer);
            Check("auto follows a running stable", OsuGet.ResolveTargets("auto", true, false, true, true) == OsuTargets.Stable);
            Check("auto with nothing running opens lazer", OsuGet.ResolveTargets("auto", false, false, true, true) == OsuTargets.Lazer);
            Check("auto with only stable", OsuGet.ResolveTargets("auto", false, false, true, false) == OsuTargets.Stable);
            Check("both means both that exist", OsuGet.ResolveTargets("both", false, false, true, true) == (OsuTargets.Lazer | OsuTargets.Stable) && OsuGet.ResolveTargets("both", false, false, false, true) == OsuTargets.Lazer);
            Check("a missing target resolves to nothing", OsuGet.ResolveTargets("stable", false, true, false, true) == OsuTargets.None);

            WaitingTests(tmp, map);

            // queue and settings
            var s = new Settings { Folder = Path.Combine(tmp, "dl"), Gif = true, OsuTarget = "both", OsuMapVideo = true, OsuView = "render", OsuLazerApp = @"D:\lazer", OsuLaunch = true };
            string ini = Path.Combine(tmp, "osuget.ini");
            s.Save(ini);
            var back = Settings.Load(ini);
            Check("osu! download settings round-trip", back.OsuTarget == "both" && back.OsuMapVideo && back.OsuView == "render" && back.OsuLaunch && back.OsuLazerApp == @"D:\lazer");
            Check("map video is off and the target automatic by default", !new Settings().OsuMapVideo && !new Settings().OsuLaunch && new Settings().OsuTarget == "auto");
            var d = new Downloader(s);
            int started = 0;
            CancellationToken token = default(CancellationToken);
            d.RunOsu = (link, options, progress, t, ct) => { token = ct; Interlocked.Increment(ref started); return new TaskCompletionSource<OsuGetResult>().Task; };
            var job = d.Add("https://osu.ppy.sh/beatmapsets/2282701", true);
            Check("an osu! link doesn't wait for yt-dlp", job.IsOsu && job.State == JobState.Running && !job.Gif && !job.OpenWhenDone && !d.ToolsReady);
            Check("the same map isn't added twice", d.Add("https://osu.ppy.sh/beatmapsets/2282701") == null);
            var video = d.Add("https://a.com/video");
            Check("videos still wait for setup", video.State == JobState.Queued);
            for (int i = 0; i < 200 && Volatile.Read(ref started) == 0; i++) Thread.Sleep(5);
            d.Cancel(job);
            Check("cancel reaches the download", token.IsCancellationRequested);
            var mega = d.AddOsu("https://mega.nz/file/abc");
            Check("a Mega link becomes a browser row", mega.NeedsBrowser && mega.State == JobState.Failed);
            d.Retry(mega);
            Check("a browser row can't be retried", mega.State == JobState.Failed);
        }

        // lazer closed: nothing is started, the files wait. Fake games only.
        static void WaitingTests(string tmp, byte[] map)
        {
            Check("a ready lazer is handed the file", OsuGet.PlanLazer(true, true, false, false) == LazerStep.Send);
            Check("closed lazer waits unless launching is on", OsuGet.PlanLazer(false, false, false, false) == LazerStep.Hold && OsuGet.PlanLazer(false, false, false, true) == LazerStep.Launch);
            Check("a loading lazer is never started twice", OsuGet.PlanLazer(true, false, false, true) == LazerStep.Hold && OsuGet.PlanLazer(false, false, true, true) == LazerStep.Hold);

            string oldTemp = OsuGet.TempRoot, oldWait = OsuGet.WaitRoot;
            var oldDetect = OsuGet.Detect; var oldLook = OsuGet.Look; var oldSend = OsuGet.Send;
            OsuGet.TempRoot = Path.Combine(tmp, "w-get");
            OsuGet.WaitRoot = Path.Combine(tmp, "w-wait");
            try
            {
                var now = new OsuInstalls { LazerExe = @"C:\fake\lazer\osu!.exe" };
                var sends = new System.Collections.Generic.List<string[]>();
                OsuGet.Detect = (a, b) => now;
                OsuGet.Look = () => now;
                OsuGet.Send = (exe, files) => sends.Add(files.ToArray());
                OsuGet.ForgetLaunchForTest();
                Func<string, string> download = name =>
                {
                    string d = Path.Combine(OsuGet.TempRoot, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(d);
                    string f = Path.Combine(d, name);
                    File.WriteAllBytes(f, map);
                    File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));
                    return f;
                };

                var one = OsuGet.Import(download("1 One - A.osz"), OsuKind.Map, new OsuGetOptions());
                var two = OsuGet.Import(download("2 Two - B.osz"), OsuKind.Map, new OsuGetOptions());
                Check("with lazer closed nothing is started", sends.Count == 0 && File.Exists(one.HeldPath) && File.Exists(two.HeldPath) && one.Note == "Waiting for you to open lazer");
                OsuGet.CleanTemp(DateTime.UtcNow.AddDays(3));
                Check("waiting files are never cleaned", OsuGet.Waiting().Count == 2);
                Check("nothing is handed over while closed", OsuGet.DeliverWaiting().Count == 0 && sends.Count == 0);
                now.LazerRunning = true;
                Check("nothing is handed over while lazer loads", OsuGet.DeliverWaiting().Count == 0 && sends.Count == 0);

                var d2 = new Downloader(new Settings { Folder = Path.Combine(tmp, "dl2") });
                d2.RestoreWaiting();
                Check("waiting files get their rows back", d2.Jobs.Count == 2 && d2.Jobs.All(j => j.Waiting && !j.Finished) && d2.Jobs.Any(j => j.Title == "One - A"));
                d2.ClearFinished();
                Check("Clear finished keeps waiting rows", d2.Jobs.Count == 2);

                now.LazerReady = true;
                var sent = OsuGet.DeliverWaiting();
                Check("a ready lazer gets the whole batch in one go", sends.Count == 1 && sends[0].Length == 2 && sent.Count == 2 && OsuGet.Waiting().Count == 0);
                OsuGet.CleanTemp();
                Check("handed-over files stay for lazer to read", sends[0].All(File.Exists));
                d2.Delivered(sent);
                Check("rows say where they went", d2.Jobs.All(j => !j.Waiting && j.Note == "Sent to lazer"));

                // removing a waiting row cancels its import
                now.LazerRunning = now.LazerReady = false;
                var three = OsuGet.Import(download("3 Three - C.osz"), OsuKind.Map, new OsuGetOptions());
                var d3 = new Downloader(new Settings());
                d3.RestoreWaiting();
                d3.Remove(d3.Jobs[0]);
                Check("removing a waiting row drops the file", !File.Exists(three.HeldPath) && OsuGet.Waiting().Count == 0);

                // launching switched on: one start for a whole batch
                sends.Clear();
                OsuGet.ForgetLaunchForTest();
                var launch = new OsuGetOptions { Launch = true };
                var a1 = OsuGet.Import(download("4 D.osz"), OsuKind.Map, launch);
                var a2 = OsuGet.Import(download("5 E.osz"), OsuKind.Map, launch);
                Check("launch on starts lazer once and holds the rest", sends.Count == 1 && a1.HeldPath == null && a1.Note == "Opening lazer to import" && a2.HeldPath != null && a2.Note == "Waiting for lazer to finish loading");

                // both games closed on Auto: whichever is opened takes it
                OsuGet.ForgetLaunchForTest();
                foreach (var f in OsuGet.Waiting()) OsuGet.Discard(f);
                sends.Clear();
                now.StableRoot = Path.Combine(tmp, "w-stable"); now.StableExe = Path.Combine(now.StableRoot, "osu!.exe");
                var either = OsuGet.Import(download("6 F.osz"), OsuKind.Map, new OsuGetOptions());
                now.StableRunning = now.StableReady = true;
                var toStable = OsuGet.DeliverWaiting();
                Check("opening stable instead sends it there", either.Note == "Waiting for you to open osu!" && toStable.Count == 1 && toStable[0].Note == "Sent to stable" && sends.Count == 1);
            }
            finally
            {
                OsuGet.TempRoot = oldTemp; OsuGet.WaitRoot = oldWait;
                OsuGet.Detect = oldDetect; OsuGet.Look = oldLook; OsuGet.Send = oldSend;
                OsuGet.ForgetLaunchForTest();
            }
        }

        static void WriteOsuStr(BinaryWriter bw, string s)
        {
            if (string.IsNullOrEmpty(s)) { bw.Write((byte)0x00); return; }
            bw.Write((byte)0x0b);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(s);
            int len = bytes.Length;
            while (len >= 0x80) { bw.Write((byte)((len & 0x7F) | 0x80)); len >>= 7; }
            bw.Write((byte)len);
            bw.Write(bytes);
        }

        static byte[] BuildSyntheticOsr(byte mode, string md5, string player, ushort c300, ushort c100, ushort c50, ushort miss, ushort combo, int mods, DateTime utc)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
            {
                bw.Write(mode);
                bw.Write(20250101);
                WriteOsuStr(bw, md5);
                WriteOsuStr(bw, player);
                WriteOsuStr(bw, "replaymd5");
                bw.Write(c300);
                bw.Write(c100);
                bw.Write(c50);
                bw.Write((ushort)10); // geki
                bw.Write((ushort)2);  // katu
                bw.Write(miss);
                bw.Write(1234567);    // score
                bw.Write(combo);
                bw.Write((byte)(miss == 0 ? 1 : 0));
                bw.Write(mods);
                WriteOsuStr(bw, ""); // lifebar
                bw.Write(utc.ToBinary());
                bw.Flush();
                return ms.ToArray();
            }
        }

        static void OsuTests(string tmp)
        {
            // 1. .osr header parsing
            var when = new DateTime(2026, 6, 15, 14, 30, 0, DateTimeKind.Utc);
            byte[] rawStd = BuildSyntheticOsr(0, "abc123def4567890", "Anas", 450, 12, 3, 2, 612, (1 << 3) | (1 << 6), when);
            using (var ms = new MemoryStream(rawStd))
            {
                var rep = OsuReplay.Parse(ms, @"C:\replays\Artist - Song [Insane].osr");
                Check("osr standard mode", rep.GameMode == 0 && rep.IsStandard);
                Check("osr player name", rep.PlayerName == "Anas");
                Check("osr beatmap md5", rep.BeatmapMd5 == "abc123def4567890");
                Check("osr hit counts", rep.Count300 == 450 && rep.Count100 == 12 && rep.Count50 == 3 && rep.CountMiss == 2);
                Check("osr max combo", rep.MaxCombo == 612);
                Check("osr mods HD DT", rep.ModsText == "HD DT");
                double expectedAcc = (300.0 * 450 + 100.0 * 12 + 50.0 * 3) / (300.0 * (450 + 12 + 3 + 2)) * 100.0;
                Check("osr accuracy calc", Math.Abs(rep.Accuracy - expectedAcc) < 0.0001);
                Check("osr timestamp", rep.TimestampUtc == when);
            }

            Check("mods NM", OsuReplay.FormatMods(0) == "NM");
            Check("mods NC hides DT", OsuReplay.FormatMods((1 << 3) | (1 << 6) | (1 << 9)) == "HD NC");
            Check("mods PF hides SD", OsuReplay.FormatMods((1 << 4) | (1 << 5) | (1 << 14)) == "HR PF");

            byte[] rawTaiko = BuildSyntheticOsr(1, "md5", "Pingo", 100, 5, 0, 1, 80, 0, when);
            string taikoFile = Path.Combine(tmp, "taiko.osr");
            File.WriteAllBytes(taikoFile, rawTaiko);
            Check("osr non-standard rejected", OsuReplay.TryParse(taikoFile, out var taikoRep, out _) && !taikoRep.IsStandard && taikoRep.ModeName == "osu!taiko");

            string badFile = Path.Combine(tmp, "bad.osr");
            File.WriteAllBytes(badFile, new byte[] { 0, 1, 2 });
            Check("osr truncated returns false safely", !OsuReplay.TryParse(badFile, out _, out var badErr) && !string.IsNullOrEmpty(badErr));

            // 2. On-demand replay scanning (Stable, Lazer, Both) + Skins
            string stableRoot = Path.Combine(tmp, "osu_stable");
            string stableReplays = Path.Combine(stableRoot, "Replays");
            string stableSkins = Path.Combine(stableRoot, "Skins");
            string lazerRoot = Path.Combine(tmp, "osu_lazer");
            string lazerExports = Path.Combine(lazerRoot, "exports");
            Directory.CreateDirectory(stableReplays);
            Directory.CreateDirectory(Path.Combine(stableSkins, "WhiteCat"));
            Directory.CreateDirectory(Path.Combine(stableSkins, "Aristia"));
            Directory.CreateDirectory(Path.Combine(stableSkins, "User")); // empty placeholder folder (must be ignored)
            File.WriteAllText(Path.Combine(stableSkins, "WhiteCat", "skin.ini"), "[General]\nName: WhiteCat\n");
            File.WriteAllBytes(Path.Combine(stableSkins, "Aristia", "hitnormal.wav"), new byte[] { 1, 2, 3 });
            Directory.CreateDirectory(Path.Combine(stableRoot, "Songs"));
            Directory.CreateDirectory(lazerExports);

            string cachedSkinsTestDir = Path.Combine(tmp, "cached-skins");
            byte[] oskZip = MakeStoredZipBytes("skin.ini", Encoding.UTF8.GetBytes("[General]\nName: SampleLazer\n"));
            File.WriteAllBytes(Path.Combine(stableSkins, "DroppedPack.osk"), oskZip);
            File.WriteAllBytes(Path.Combine(tmp, "ImportedSkin.osk"), oskZip);

            string sOld = Path.Combine(stableReplays, "stable_old.osr");
            string sNew = Path.Combine(stableReplays, "stable_new.osr");
            string lNew = Path.Combine(lazerExports, "lazer_newest.osr");
            File.WriteAllBytes(sOld, rawStd);
            File.WriteAllBytes(sNew, rawStd);
            File.WriteAllBytes(lNew, rawStd);
            var t0 = DateTime.UtcNow.AddMinutes(-10);
            File.SetLastWriteTimeUtc(sOld, t0);
            File.SetLastWriteTimeUtc(sNew, t0.AddMinutes(3));
            File.SetLastWriteTimeUtc(lNew, t0.AddMinutes(6));

            Check("scan Stable finds newest stable replay",
                OsuPaths.FindNewestReplay(OsuSource.Stable, stableRoot, lazerRoot, out var f1) == sNew && f1 == OsuSource.Stable);
            Check("scan Lazer finds newest lazer replay",
                OsuPaths.FindNewestReplay(OsuSource.Lazer, stableRoot, lazerRoot, out var f2) == lNew && f2 == OsuSource.Lazer);
            Check("scan Both picks newest across both",
                OsuPaths.FindNewestReplay(OsuSource.Both, stableRoot, lazerRoot, out var f3) == lNew && f3 == OsuSource.Lazer);
            File.SetLastWriteTimeUtc(sNew, t0.AddMinutes(9));
            Check("scan Both switches when Stable is newer",
                OsuPaths.FindNewestReplay(OsuSource.Both, stableRoot, lazerRoot, out var f4) == sNew && f4 == OsuSource.Stable);

            var skins = OsuPaths.ListSkins(stableRoot, cachedSkinsTestDir);
            Check("skins exclude empty User folder and include valid folders plus .osk files",
                skins.Count == 4 && skins[0] == "Default" && skins[1] == "Aristia" && skins[2] == "DroppedPack" && skins[3] == "WhiteCat"
                && !skins.Contains("User"));

            string importedName = OsuPaths.ImportOskSkin(Path.Combine(tmp, "ImportedSkin.osk"), cachedSkinsTestDir);
            byte[] lazerOskZip = MakeStoredZipBytes("skin.ini", Encoding.UTF8.GetBytes("[General]\nName: LazerExportedSkin\n"));
            File.WriteAllBytes(Path.Combine(lazerExports, "LazerExportedSkin.osk"), lazerOskZip);
            var skinsAfterImport = OsuPaths.ListSkins(stableRoot, cachedSkinsTestDir, lazerRoot);
            string extractedLazerSkinDir = OsuPaths.EnsureSkinExtracted("LazerExportedSkin", stableRoot, cachedSkinsTestDir, lazerRoot);
            Check("ImportOskSkin and Lazer exports discover, deduplicate, and lazily extract .osk skins",
                importedName == "ImportedSkin"
                && File.Exists(Path.Combine(cachedSkinsTestDir, "ImportedSkin", "skin.ini"))
                && skinsAfterImport.Contains("ImportedSkin")
                && skinsAfterImport.Contains("LazerExportedSkin")
                && File.Exists(Path.Combine(extractedLazerSkinDir ?? "", "skin.ini"))
                && OsuPaths.ResolveSkinsDirForSkin(stableRoot, cachedSkinsTestDir, "ImportedSkin") == cachedSkinsTestDir
                && OsuPaths.ResolveSkinsDirForSkin(stableRoot, cachedSkinsTestDir, "WhiteCat") == stableSkins);

            // Curated minimal skins state, installed vs uninstalled badge, and o!rdr JSON URL parsing
            var curatedStates = OsuPaths.GetCuratedSkinsState(stableRoot, cachedSkinsTestDir, lazerRoot);
            var skinMenu = OsuPaths.BuildSkinMenuItems(stableRoot, cachedSkinsTestDir, lazerRoot);
            var aristiaCurated = curatedStates.FirstOrDefault(x => x.Item1.Name == "Aristia");
            var whiteCat21Curated = curatedStates.FirstOrDefault(x => x.Item1.Name == "WhiteCat 2.1");
            var whiteCatMenuEntry = skinMenu.FirstOrDefault(x => x.Name == "WhiteCat 2.1");
            var aristiaMenuEntry = skinMenu.FirstOrDefault(x => x.Name == "Aristia");
            var firstCuratedEntry = skinMenu.FirstOrDefault(x => x.Name == "owoTuna v1.4 Selyu");
            Check("Curated skin listing distinguishes installed local skins from uninstalled Install entries",
                curatedStates.Count == 5
                && aristiaCurated != null && aristiaCurated.Item2
                && whiteCat21Curated != null && !whiteCat21Curated.Item2
                && aristiaMenuEntry != null && !aristiaMenuEntry.NeedsInstall
                && firstCuratedEntry != null && firstCuratedEntry.NeedsInstall && firstCuratedEntry.SeparatorBefore
                && whiteCatMenuEntry != null && whiteCatMenuEntry.NeedsInstall && !whiteCatMenuEntry.SeparatorBefore
                && skinMenu.Count(x => x.Name == "Aristia") == 1);

            Check("o!rdr skin JSON parsing supports downloadLink, url, array, and skins[]",
                OsuEngine.ParseOrdrSkinDownloadUrl("{\"skins\":[{\"skin\":\"WhiteCat_2.1\",\"presentationName\":\"WhiteCat 2.1\",\"url\":\"https://dl.issou.best/ordr/skins/WhiteCat.osk\"}]}", "WhiteCat 2.1") == "https://dl.issou.best/ordr/skins/WhiteCat.osk"
                && OsuEngine.ParseOrdrSkinDownloadUrl("{\"skinName\":\"owoTuna v1.4 Selyu\",\"downloadLink\":\"https://dl.issou.best/skins/owoTuna.osk\"}", "owoTuna v1.4 Selyu") == "https://dl.issou.best/skins/owoTuna.osk"
                && OsuEngine.ParseOrdrSkinDownloadUrl("[{\"name\":\"Rafis HDDT\",\"downloadUrl\":\"https://dl.issou.best/skins/Rafis.osk\"}]", "Rafis HDDT") == "https://dl.issou.best/skins/Rafis.osk");

            // Mocked curated skin install via o!rdr -> .osk download -> cached skins dir
            string curatedCacheDir = Path.Combine(tmp, "curated-cache");
            byte[] tunaOsk = MakeStoredZipBytes("skin.ini", Encoding.UTF8.GetBytes("[General]\nName: owoTuna v1.4 Selyu\n"));
            using (var skinHandler = new MockHttpHandler(req =>
            {
                string u = req.RequestUri.ToString();
                if (u.StartsWith(OsuEngine.OrdrSkinsApiPrefix))
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"skins\":[{\"presentationName\":\"owoTuna v1.4 Selyu\",\"downloadLink\":\"https://skins.example.test/owoTuna.osk\"}]}", Encoding.UTF8, "application/json")
                    };
                if (u == "https://skins.example.test/owoTuna.osk")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tunaOsk) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }))
            {
                string installedCuratedName = OsuEngine.InstallCuratedSkinAsync(
                    OsuPaths.FindCuratedSkin("owoTuna v1.4 Selyu"), curatedCacheDir, null, CancellationToken.None, skinHandler).GetAwaiter().GetResult();
                var afterCuratedState = OsuPaths.GetCuratedSkinsState(null, curatedCacheDir, null)
                    .First(x => x.Item1.Name == "owoTuna v1.4 Selyu");
                Check("InstallCuratedSkinAsync downloads, extracts once, and clears NeedsInstall state",
                    installedCuratedName == "owoTuna v1.4 Selyu"
                    && File.Exists(Path.Combine(curatedCacheDir, "owoTuna v1.4 Selyu", "skin.ini"))
                    && afterCuratedState.Item2);
            }

            // Clean play skin patching: keeps original skin intact, writes 44-byte silent wav + 1x1 transparent png, strips mp3/ogg/animated variants
            string origCleanSrc = Path.Combine(tmp, "orig-clean-src");
            string cleanPatchDst = Path.Combine(tmp, "skins", OsuPaths.CleanTempSkinName);
            Directory.CreateDirectory(origCleanSrc);
            byte[] realHit = { 9, 8, 7, 6 };
            File.WriteAllText(Path.Combine(origCleanSrc, "skin.ini"), "[General]\nName: CleanTest\n");
            File.WriteAllBytes(Path.Combine(origCleanSrc, "normal-hitnormal.wav"), realHit);
            File.WriteAllBytes(Path.Combine(origCleanSrc, "combobreak.mp3"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(origCleanSrc, "normal-sliderslide.ogg"), new byte[] { 4, 5, 6 });
            File.WriteAllBytes(Path.Combine(origCleanSrc, "hit50-0.png"), new byte[] { 7, 8, 9 });
            File.WriteAllBytes(Path.Combine(origCleanSrc, "hit100-12.png"), new byte[] { 7, 8, 9 });
            File.WriteAllBytes(Path.Combine(origCleanSrc, "hit0-0@2x.png"), new byte[] { 7, 8, 9 });
            File.WriteAllBytes(Path.Combine(origCleanSrc, "hit300.png"), new byte[] { 1, 1, 1 });

            OsuPaths.PrepareCleanPlaySkin(origCleanSrc, cleanPatchDst);
            bool pngValid1x1 = false;
            using (var pngMs = new MemoryStream(File.ReadAllBytes(Path.Combine(cleanPatchDst, "hit0.png"))))
            using (var bmp = new Bitmap(pngMs))
                pngValid1x1 = bmp.Width == 1 && bmp.Height == 1 && bmp.GetPixel(0, 0).A == 0;

            Check("Clean play skin patch writes 44-byte silent wavs, 1x1 transparent pngs, removes variants, leaves original untouched",
                File.Exists(Path.Combine(origCleanSrc, "combobreak.mp3"))
                && File.Exists(Path.Combine(origCleanSrc, "hit50-0.png"))
                && !File.Exists(Path.Combine(cleanPatchDst, "combobreak.mp3"))
                && !File.Exists(Path.Combine(cleanPatchDst, "normal-sliderslide.ogg"))
                && !File.Exists(Path.Combine(cleanPatchDst, "hit50-0.png"))
                && !File.Exists(Path.Combine(cleanPatchDst, "hit100-12.png"))
                && !File.Exists(Path.Combine(cleanPatchDst, "hit0-0@2x.png"))
                && File.Exists(Path.Combine(cleanPatchDst, "hit300.png"))
                && File.ReadAllBytes(Path.Combine(cleanPatchDst, "normal-hitnormal.wav")).SequenceEqual(realHit)
                && new FileInfo(Path.Combine(cleanPatchDst, "combobreak.wav")).Length == 44
                && new FileInfo(Path.Combine(cleanPatchDst, "drum-sliderwhistle.wav")).Length == 44
                && pngValid1x1);
            OsuPaths.CleanupCleanTempSkin(cleanPatchDst);
            Check("Clean play temp folder cleans up cleanly", !Directory.Exists(cleanPatchDst));

            // Nested .osk flattening & ResolveRenderSkin parent folder routing
            string nestedCache = Path.Combine(tmp, "nested-skins-cache");
            byte[] nestedOskZip = MakeStoredZipBytes("InnerPack/skin.ini", Encoding.UTF8.GetBytes("[General]\nName: InnerPack\n"));
            string nestedOskPath = Path.Combine(tmp, "WrappedSkin.osk");
            File.WriteAllBytes(nestedOskPath, nestedOskZip);
            string flatName = OsuPaths.ImportOskSkin(nestedOskPath, nestedCache);
            Check("ImportOskSkin flattens nested .osk so skin.ini sits directly in skins/<SkinName>",
                flatName == "WrappedSkin"
                && File.Exists(Path.Combine(nestedCache, "WrappedSkin", "skin.ini"))
                && !Directory.Exists(Path.Combine(nestedCache, "WrappedSkin", "InnerPack")));

            // Pre-existing nested extracted skin gets auto-flattened when selected / resolved
            string preNestedDir = Path.Combine(nestedCache, "PreNested", "InnerSub");
            Directory.CreateDirectory(preNestedDir);
            File.WriteAllText(Path.Combine(preNestedDir, "skin.ini"), "[General]\nName: PreNested\n");
            File.WriteAllBytes(Path.Combine(preNestedDir, "cursor.png"), new byte[] { 1, 2, 3 });
            OsuPaths.ResolveRenderSkin("PreNested", stableRoot, nestedCache, lazerRoot, false, out string resolvedParent, out string resolvedFolder);
            Check("Already-extracted nested skin flattens and points OsuSkinsDir to its parent folder",
                File.Exists(Path.Combine(nestedCache, "PreNested", "skin.ini"))
                && File.Exists(Path.Combine(nestedCache, "PreNested", "cursor.png"))
                && string.Equals(Path.GetFullPath(resolvedParent).TrimEnd('\\'), Path.GetFullPath(nestedCache).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && resolvedFolder == "PreNested");

            // Clean play ON switches OsuSkinsDir to Clean temp parent + _pour_clean_temp
            OsuPaths.ResolveRenderSkin("WhiteCat", stableRoot, nestedCache, lazerRoot, true, out string cleanParent, out string cleanFolder);
            string jsonCleanTemp = DanserConfig.BuildSettingsJson(new OsuRenderOptions { SkinsDir = cleanParent, Skin = cleanFolder, CleanPlay = true }, false);
            var parsedCleanTemp = MiniJson.ParseObject(jsonCleanTemp);
            var genCleanTemp = parsedCleanTemp["General"] as System.Collections.Generic.Dictionary<string, object>;
            var skCleanTemp = parsedCleanTemp["Skin"] as System.Collections.Generic.Dictionary<string, object>;
            Check("Clean play switches OsuSkinsDir to clean temp parent folder and CurrentSkin to _pour_clean_temp",
                string.Equals(Path.GetFullPath(cleanParent).TrimEnd('\\'), Path.GetFullPath(nestedCache).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && cleanFolder == OsuPaths.CleanTempSkinName
                && Equals(genCleanTemp["OsuSkinsDir"], cleanParent)
                && Equals(skCleanTemp["CurrentSkin"], OsuPaths.CleanTempSkinName)
                && File.Exists(Path.Combine(nestedCache, OsuPaths.CleanTempSkinName, "skin.ini")));
            OsuPaths.CleanupCleanTempSkin(Path.Combine(nestedCache, OsuPaths.CleanTempSkinName));

            // -skin CLI arg & skin fallback trace warning
            var dArgsSkin = DanserConfig.BuildArgs(sNew, "pour", "play", "WrappedSkin");
            Check("danser CLI args include -skin=<name> for non-default skin", dArgsSkin.Contains("-skin=WrappedSkin"));
            string fallbackLogged = null;
            bool caughtFallback = OsuEngine.CheckSkinFallbackLog(
                "[out] Skin \"WrappedSkin\" not found, falling back to \"default\" skin\n",
                new OsuRenderOptions { Skin = "WrappedSkin", SkinsDir = nestedCache },
                msg => fallbackLogged = msg);
            Check("CheckSkinFallbackLog logs OsuSkinsDir and skin name on danser skin fallback",
                caughtFallback && !string.IsNullOrEmpty(fallbackLogged) && fallbackLogged.Contains("WrappedSkin") && fallbackLogged.Contains(nestedCache));

            // 3. danser-go settings & args + Compact Discord + NVENC fallback
            var opt = new OsuRenderOptions
            {
                ReplayPath = sNew,
                Source = OsuSource.Stable,
                StableRoot = stableRoot,
                LazerRoot = lazerRoot,
                Skin = "WhiteCat",
                Quality = OsuQuality.CompactDiscord,
                Dim = 85,
                PpCounter = true,
                HitError = false,
                Storyboard = true,
                Volume = 65,
                OutputDir = Path.Combine(tmp, "out"),
                OutputName = "play"
            };
            var dArgs = DanserConfig.BuildArgs(opt.ReplayPath, "pour", opt.OutputName);
            Check("danser args include replay/settings/out/record",
                dArgs.Contains("-replay=" + sNew) && dArgs.Contains("-settings=pour") && dArgs.Contains("-out=play") && dArgs.Contains("-record"));

            var unsafeOutArgs = DanserConfig.BuildArgs(sNew, "pour", @"C:\Users\Anas\Desktop\bad:name.mp4");
            string outArg = unsafeOutArgs.FirstOrDefault(a => a.StartsWith("-out="));
            Check("-out strips drive path and extension to safe base filename",
                outArg == "-out=bad_name" && !outArg.Contains(":") && !outArg.Contains("\\") && !outArg.Contains(".mp4"));

            string fakeDanserDir = Path.Combine(tmp, "tools", "danser");
            string fakeFfmpegDir = Path.Combine(tmp, "tools", "ffmpeg");
            var psi = DanserConfig.BuildProcessStartInfo(Path.Combine(fakeDanserDir, "danser-cli.exe"), fakeDanserDir, fakeFfmpegDir, sNew, "pour", @"D:\dir\clip.mp4");
            Check("danser ProcessStartInfo WorkingDirectory and PATH include danser and ffmpeg dirs",
                psi.WorkingDirectory == fakeDanserDir
                && (psi.EnvironmentVariables["PATH"] ?? "").StartsWith(fakeFfmpegDir, StringComparison.OrdinalIgnoreCase)
                && psi.Arguments.Contains("-out=clip"));

            string jsonLazer = DanserConfig.BuildSettingsJson(new OsuRenderOptions
            {
                Source = OsuSource.Lazer,
                SongsDir = OsuPaths.ResolveSongsDir(stableRoot),
                SkinsDir = OsuPaths.ResolveSkinsDir(stableRoot),
                LazerRoot = lazerRoot
            }, false);
            var genLazer = MiniJson.ParseObject(jsonLazer)["General"] as System.Collections.Generic.Dictionary<string, object>;
            Check("Lazer replay still points General.OsuSongsDir and OsuSkinsDir to resolved Songs/Skins",
                genLazer.ContainsKey("OsuSongsDir")
                && genLazer.ContainsKey("OsuSkinsDir")
                && Equals(genLazer["OsuSongsDir"], OsuPaths.StableSongsDir(stableRoot))
                && Equals(genLazer["OsuSkinsDir"], OsuPaths.StableSkinsDir(stableRoot))
                && !genLazer.ContainsKey("OsuLazerDir")
                && OsuPaths.ResolveSongsDir(Path.Combine(stableRoot, "Songs")) == OsuPaths.StableSongsDir(stableRoot));

            Check("FindRenderedMp4 falls back to danser videos folder when configured dir empty",
                TestFindMp4InVideos(tmp));

            string sampleLog = "[out] Loading beatmap\n[err] Beatmap MD5 1234abcd not found in Songs directory\n";
            Check("ExtractErrorReason surfaces real danser error line",
                OsuEngine.ExtractErrorReason(sampleLog, 1).Contains("Beatmap MD5 1234abcd not found"));
            Check("ExtractErrorReason ignores Progress lines and finds real failure",
                OsuEngine.ExtractErrorReason("[out] Progress: 99%\n[err] panic: unable to open encoder", 2).Contains("panic: unable to open encoder"));

            // NVENC-to-libx264 retry logic (both non-zero throw and null MP4)
            int nvAttemptsThrow = 0;
            string resAfterThrow = OsuEngine.RunWithNvencFallbackAsync<string>(true, System.Threading.CancellationToken.None, useNvenc =>
            {
                nvAttemptsThrow++;
                if (useNvenc) throw new Exception("h264_nvenc exited code 1");
                return System.Threading.Tasks.Task.FromResult("cpu-ok.mp4");
            }).GetAwaiter().GetResult();
            Check("NVENC non-zero failure retries once with CPU libx264", nvAttemptsThrow == 2 && resAfterThrow == "cpu-ok.mp4");

            int nvAttemptsEmpty = 0;
            string resAfterEmpty = OsuEngine.RunWithNvencFallbackAsync<string>(true, System.Threading.CancellationToken.None, useNvenc =>
            {
                nvAttemptsEmpty++;
                return System.Threading.Tasks.Task.FromResult(useNvenc ? null : "cpu-fallback.mp4");
            }).GetAwaiter().GetResult();
            Check("NVENC missing MP4 retries once with CPU libx264", nvAttemptsEmpty == 2 && resAfterEmpty == "cpu-fallback.mp4");

            // Upload host failover (Catbox -> Litterbox), progress, cancellation & pre-upload embed guard
            string fakeMp4 = Path.Combine(tmp, "upload-test.mp4");
            File.WriteAllBytes(fakeMp4, new byte[4096]);
            var uploadHostsSeen = new System.Collections.Generic.List<string>();
            var headUrlsSeen = new System.Collections.Generic.List<string>();
            string seenUploadProgress = "";

            using (var catboxHandler = new MockHttpHandler(req =>
            {
                string u = req.RequestUri.ToString();
                if (req.Method == HttpMethod.Post)
                {
                    uploadHostsSeen.Add(u);
                    if (u == OsuEngine.CatboxApiUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://files.catbox.moe/abc123.mp4", Encoding.UTF8, "text/plain") };
                }
                else if (req.Method == HttpMethod.Head && u == "https://files.catbox.moe/abc123.mp4")
                {
                    headUrlsSeen.Add(u);
                    var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                    r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                    return r;
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }))
            {
                string primaryUrl = OsuEngine.UploadVideoAsync(fakeMp4, (msg, _) => seenUploadProgress = msg, CancellationToken.None, catboxHandler).GetAwaiter().GetResult();
                Check("UploadVideoAsync uses Catbox primary with HEAD Content-Type video/ and live progress",
                    primaryUrl == "https://files.catbox.moe/abc123.mp4"
                    && uploadHostsSeen.Count == 1
                    && uploadHostsSeen[0] == OsuEngine.CatboxApiUrl
                    && headUrlsSeen.Contains("https://files.catbox.moe/abc123.mp4")
                    && seenUploadProgress.StartsWith("Uploading ") && seenUploadProgress.EndsWith("%"));
            }

            uploadHostsSeen.Clear();
            headUrlsSeen.Clear();
            using (var uploadHandler = new MockHttpHandler(req =>
            {
                string u = req.RequestUri.ToString();
                if (req.Method == HttpMethod.Post)
                {
                    uploadHostsSeen.Add(u);
                    if (u == OsuEngine.CatboxApiUrl)
                        return new HttpResponseMessage(HttpStatusCode.BadGateway);
                    if (u == OsuEngine.LitterboxApiUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://litter.catbox.moe/xyz789.mp4", Encoding.UTF8, "text/plain") };
                }
                else if (req.Method == HttpMethod.Head)
                {
                    headUrlsSeen.Add(u);
                    if (u == "https://litter.catbox.moe/xyz789.mp4")
                    {
                        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                        r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                        return r;
                    }
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }))
            {
                string finalUrl = OsuEngine.UploadVideoAsync(fakeMp4, null, CancellationToken.None, uploadHandler).GetAwaiter().GetResult();
                Check("UploadVideoAsync fails over from Catbox to Litterbox and verifies HEAD Content-Type video/",
                    finalUrl == "https://litter.catbox.moe/xyz789.mp4"
                    && uploadHostsSeen.Count == 2
                    && uploadHostsSeen[0] == OsuEngine.CatboxApiUrl
                    && uploadHostsSeen[1] == OsuEngine.LitterboxApiUrl
                    && headUrlsSeen.Contains("https://litter.catbox.moe/xyz789.mp4"));
            }

            // Cancellation aborts active upload cleanly without failing over
            var uploadCts = new CancellationTokenSource();
            uploadCts.Cancel();
            bool uploadCanceled = false;
            try
            {
                OsuEngine.UploadVideoAsync(fakeMp4, null, uploadCts.Token, new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { uploadCanceled = true; }
            Check("UploadVideoAsync cancellation aborts immediately", uploadCanceled);

            // Unicode MP4 filenames sanitize safely for multipart Content-Disposition headers
            string unicodeMp4 = Path.Combine(tmp, "xi - ★ μ's [FOUR DIMENSIONS].mp4");
            File.WriteAllBytes(unicodeMp4, new byte[1024]);
            using (var uniHandler = new MockHttpHandler(req =>
            {
                if (req.Method == HttpMethod.Post)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://files.catbox.moe/unicode1.mp4", Encoding.UTF8, "text/plain") };
                var hr = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                hr.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                return hr;
            }))
            {
                string uniHeaderName = OsuEngine.ToAsciiSafeMp4HeaderName(unicodeMp4);
                string uniUrl = OsuEngine.UploadVideoAsync(unicodeMp4, null, CancellationToken.None, uniHandler).GetAwaiter().GetResult();
                Check("Unicode MP4 filename uploads cleanly with ASCII-safe multipart header",
                    uniHeaderName.EndsWith(".mp4") && !uniHeaderName.Any(ch => ch >= 127) && uniUrl == "https://files.catbox.moe/unicode1.mp4");
            }

            // Pre-upload embed guard (> 25 MB triggers compression args + preserves original MP4)
            DanserConfig.ComputeUploadBitrates(180.0, (long)(20.5 * 1024 * 1024), out int compV, out int compA);
            string compArgs = DanserConfig.BuildUploadCompressArgs(@"C:\in.mp4", @"C:\out.mp4", compV, compA);
            string remuxArgs = DanserConfig.BuildFaststartRemuxArgs(@"C:\in.mp4", @"C:\fast.mp4");
            Check("Pre-upload compression and faststart args enforce libx264, yuv420p, and +faststart",
                compV > 120 && compA <= 96
                && compArgs.Contains("-c:v libx264") && compArgs.Contains("-pix_fmt yuv420p") && compArgs.Contains("-movflags +faststart")
                && remuxArgs.Contains("-c copy") && remuxArgs.Contains("-movflags +faststart"));

            string bigMp4 = Path.Combine(tmp, "big-26mb.mp4");
            using (var fs = new FileStream(bigMp4, FileMode.Create, FileAccess.Write)) fs.SetLength(26L * 1024L * 1024L);
            string compressorSrc = null, compressorDst = null;
            using (var bigHandler = new MockHttpHandler(req =>
            {
                if (req.Method == HttpMethod.Post)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://files.catbox.moe/bigslim.mp4", Encoding.UTF8, "text/plain") };
                var hr = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                hr.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                return hr;
            }))
            {
                string bigUrl = OsuEngine.UploadVideoAsync(bigMp4, null, CancellationToken.None, bigHandler,
                    (srcPath, dstPath, ct) =>
                    {
                        compressorSrc = srcPath;
                        compressorDst = dstPath;
                        File.WriteAllBytes(dstPath, new byte[2048]);
                        return Task.FromResult(dstPath);
                    }).GetAwaiter().GetResult();
                Check("Pre-upload guard re-encodes >25 MB into temp file, deletes temp upload copy, and preserves original MP4",
                    bigUrl == "https://files.catbox.moe/bigslim.mp4"
                    && compressorSrc == bigMp4
                    && !string.IsNullOrEmpty(compressorDst) && !File.Exists(compressorDst)
                    && File.Exists(bigMp4) && new FileInfo(bigMp4).Length == 26L * 1024L * 1024L);
            }

            // Beatmap MD5 lookup, mirror failover (catboy.best -> osu.direct & nerinyan.moe), and cached retry after Beatmap not found
            Check("ParseBeatmapSetId parses top-level and nested JSON",
                OsuEngine.ParseBeatmapSetId("{\"beatmapset_id\": 241526}") == 241526
                && OsuEngine.ParseBeatmapSetId("{\"beatmapset\": {\"id\": 998877}}") == 998877
                && OsuEngine.ParseBeatmapSetId("{\"error\": \"not found\"}") == 0);

            string testMd5 = "0123456789abcdef0123456789abcdef";
            byte[] oszBytes = MakeStoredZipBytes("freedom_dive.osu", Encoding.UTF8.GetBytes("osu file format v14\n[General]\nMode: 0\n"));
            var seenRequests = new System.Collections.Generic.List<string>();
            string seenUa = "";
            using (var handler = new MockHttpHandler(req =>
            {
                string u = req.RequestUri.ToString();
                seenRequests.Add(u);
                seenUa = req.Headers.UserAgent.ToString();
                if (u.StartsWith(OsuEngine.CatboyMd5Prefix))
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (u == OsuEngine.OsuDirectMd5Prefix + testMd5)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"beatmapset_id\": 241526}", Encoding.UTF8, "application/json") };
                if (u == OsuEngine.CatboyOszPrefix + 241526)
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                if (u == OsuEngine.NerinyanOszPrefix + 241526)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(oszBytes) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }))
            {
                string fakeDanserHome = Path.Combine(tmp, "danser-mirror-test");
                string fakeSongsCache = Path.Combine(fakeDanserHome, "songs");
                Directory.CreateDirectory(fakeDanserHome);
                string staleDb = Path.Combine(fakeDanserHome, "danser.db");
                File.WriteAllText(staleDb, "stale");

                var mirrorOpt = new OsuRenderOptions
                {
                    ReplayPath = sNew,
                    Source = OsuSource.Lazer,
                    SongsDir = OsuPaths.ResolveSongsDir(stableRoot),
                    OutputDir = Path.Combine(tmp, "out-mirror"),
                    OutputName = "mirror-play"
                };
                var mirrorReplay = new OsuReplay { BeatmapMd5 = testMd5, FilePath = sNew, GameMode = 0 };
                int renderTries = 0;
                string songsUsedOnRetry = null;
                string fetchedMp4 = OsuEngine.RenderWithBeatmapFallbackAsync(
                    mirrorReplay,
                    mirrorOpt,
                    fakeDanserHome,
                    fakeSongsCache,
                    null,
                    CancellationToken.None,
                    curOpt =>
                    {
                        renderTries++;
                        if (renderTries == 1) throw new Exception("Beatmap not found, closing...");
                        songsUsedOnRetry = curOpt.SongsDir;
                        return Task.FromResult(Path.Combine(tmp, "rendered-mirror.mp4"));
                    },
                    handler).GetAwaiter().GetResult();

                string extractedOsu = Path.Combine(fakeSongsCache, "241526", "freedom_dive.osu");
                Check("Beatmap MD5 failover downloads .osz and retries against cached songs dir",
                    renderTries == 2
                    && songsUsedOnRetry == fakeSongsCache
                    && !File.Exists(staleDb)
                    && File.Exists(extractedOsu)
                    && seenUa.StartsWith("Pour/")
                    && seenRequests.Contains(OsuEngine.CatboyMd5Prefix + testMd5)
                    && seenRequests.Contains(OsuEngine.OsuDirectMd5Prefix + testMd5)
                    && seenRequests.Contains(OsuEngine.CatboyOszPrefix + 241526)
                    && seenRequests.Contains(OsuEngine.NerinyanOszPrefix + 241526));
            }

            // Missing unsubmitted beatmap message when all mirrors 404
            using (var notFoundHandler = new MockHttpHandler(req => new HttpResponseMessage(HttpStatusCode.NotFound)))
            {
                string errMsg = "";
                try
                {
                    OsuEngine.RenderWithBeatmapFallbackAsync(
                        new OsuReplay { BeatmapMd5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", GameMode = 0 },
                        new OsuRenderOptions { SongsDir = null },
                        Path.Combine(tmp, "danser-404"),
                        Path.Combine(tmp, "danser-404", "songs"),
                        null,
                        CancellationToken.None,
                        _ => Task.FromResult("never.mp4"),
                        notFoundHandler).GetAwaiter().GetResult();
                }
                catch (Exception ex) { errMsg = ex.Message; }
                Check("Unsubmitted beatmap surfaces clear mirror-missing prompt",
                    errMsg == OsuEngine.MissingBeatmapMessage);
            }

            // Context-aware folder metadata & dedicated osu subfolder
            var folderTestSettings = new Settings { Folder = Path.Combine(tmp, "Poured videos") };
            PourPanel.GetContextFolderMeta(NavPage.Downloads, folderTestSettings, out string dlF, out string dlLbl, out string dlTip);
            PourPanel.GetContextFolderMeta(NavPage.Osu, folderTestSettings, out string osuF, out string osuLbl, out string osuTip);
            Check("Context folder targets Poured videos on Downloads and osu subfolder on osu tab",
                dlF == folderTestSettings.Folder && dlLbl == "Open folder" && dlTip == "Open Poured videos folder"
                && osuF == Path.Combine(folderTestSettings.Folder, "osu") && osuLbl == "osu! folder" && osuTip == "Open osu! folder");
            Check("Downloads top-right folder button hides when sidebar shown and shows when off",
                !PourPanel.TopHeaderShowsFolderButton(true) && PourPanel.TopHeaderShowsFolderButton(false));

            opt.CleanPlay = true;
            string jsonNvenc = DanserConfig.BuildSettingsJson(opt, true);
            var parsed = MiniJson.ParseObject(jsonNvenc);
            var rec = parsed["Recording"] as System.Collections.Generic.Dictionary<string, object>;
            var x264 = rec["libx264"] as System.Collections.Generic.Dictionary<string, object>;
            var nvEnc = rec["h264_nvenc"] as System.Collections.Generic.Dictionary<string, object>;
            var aac = rec["aac"] as System.Collections.Generic.Dictionary<string, object>;
            var gen = parsed["General"] as System.Collections.Generic.Dictionary<string, object>;
            var sk = parsed["Skin"] as System.Collections.Generic.Dictionary<string, object>;
            var gp = parsed["Gameplay"] as System.Collections.Generic.Dictionary<string, object>;
            var pp = gp["PPCounter"] as System.Collections.Generic.Dictionary<string, object>;
            var hit = gp["HitErrorMeter"] as System.Collections.Generic.Dictionary<string, object>;
            var pf = parsed["Playfield"] as System.Collections.Generic.Dictionary<string, object>;
            var bg = pf["Background"] as System.Collections.Generic.Dictionary<string, object>;
            var dim = bg["Dim"] as System.Collections.Generic.Dictionary<string, object>;
            var au = parsed["Audio"] as System.Collections.Generic.Dictionary<string, object>;

            Check("danser compact uses 720p60, yuv420p, faststart, and 780k/96k (<18 MB target)",
                Convert.ToInt32(rec["FrameWidth"]) == 1280 && Convert.ToInt32(rec["FrameHeight"]) == 720
                && Equals(rec["PixelFormat"], "yuv420p")
                && Equals(x264["Bitrate"], "780k") && Equals(aac["Bitrate"], "96k")
                && (x264["AdditionalOptions"] + "").Contains("-pix_fmt yuv420p")
                && (x264["AdditionalOptions"] + "").Contains("-movflags +faststart")
                && (nvEnc["AdditionalOptions"] + "").Contains("-pix_fmt yuv420p")
                && (nvEnc["AdditionalOptions"] + "").Contains("-movflags +faststart"));
            Check("danser encoder NVENC when available", Equals(rec["Encoder"], "h264_nvenc"));
            Check("danser paths/skin/dim/volume/toggles + CleanPlay audio overrides",
                Equals(gen["OsuSongsDir"], OsuPaths.StableSongsDir(stableRoot))
                && Equals(sk["CurrentSkin"], "WhiteCat")
                && Math.Abs(Convert.ToDouble(dim["Normal"]) - 0.85) < 0.01
                && Math.Abs(Convert.ToDouble(au["GeneralVolume"]) - 0.65) < 0.01
                && Equals(au["IgnoreBeatmapSamples"], true)
                && Equals(au["IgnoreBeatmapSampleVolume"], true)
                && Equals(pp["Show"], true) && Equals(hit["Show"], false) && Equals(bg["LoadStoryboards"], true));

            Check("NVENC error detection and libx264 fallback",
                DanserConfig.SelectEncoder(true, false) == "h264_nvenc"
                && DanserConfig.SelectEncoder(true, true) == "libx264"
                && DanserConfig.SelectEncoder(false, false) == "libx264"
                && DanserConfig.LooksLikeNvencError("Error initializing output stream: nvenc OpenEncodeSessionEx failed"));

            string jsonCpu = DanserConfig.BuildSettingsJson(new OsuRenderOptions { Quality = OsuQuality.P1080_60, OutputDir = tmp }, false);
            var recCpu = MiniJson.ParseObject(jsonCpu)["Recording"] as System.Collections.Generic.Dictionary<string, object>;
            var x264Cpu = recCpu["libx264"] as System.Collections.Generic.Dictionary<string, object>;
            var nvCpu = recCpu["h264_nvenc"] as System.Collections.Generic.Dictionary<string, object>;
            Check("danser 1080p60 uses yuv420p, faststart, CRF 23 fast / CQ 24 p4",
                Convert.ToInt32(recCpu["FrameWidth"]) == 1920 && Convert.ToInt32(recCpu["FrameHeight"]) == 1080
                && Equals(recCpu["Encoder"], "libx264")
                && Equals(recCpu["PixelFormat"], "yuv420p")
                && Convert.ToInt32(x264Cpu["CRF"]) == 23 && Equals(x264Cpu["Preset"], "fast")
                && Convert.ToInt32(nvCpu["CQ"]) == 24 && Equals(nvCpu["Preset"], "p4")
                && (x264Cpu["AdditionalOptions"] + "").Contains("-movflags +faststart"));

            Check("MP4 free path", Path.GetFileName(DanserConfig.FreeMp4Path(tmp, "Play")) == "Play.mp4");
            File.WriteAllText(Path.Combine(tmp, "Play.mp4"), "x");
            Check("MP4 never overwrites", Path.GetFileName(DanserConfig.FreeMp4Path(tmp, "Play")) == "Play (2).mp4");

            // 4. settings.ini round-trip & pink accent override / restore
            string ini = Path.Combine(tmp, "settings.ini");
            var defSet = new Settings();
            Check("osu! Mode off by default", !defSet.OsuMode && !defSet.NavExpanded && !defSet.HasWindowPos && defSet.OsuDim == 85 && defSet.ThemeMode == ThemeMode.Dark);

            var custom = new Settings
            {
                Folder = Path.Combine(tmp, "Out"),
                ThemeMode = ThemeMode.Light,
                Accent = "#4CA8FF",
                OsuMode = true,
                NavExpanded = true,
                WindowX = 180,
                WindowY = 240,
                OsuSource = "both",
                OsuStableDir = stableRoot,
                OsuLazerDir = lazerRoot,
                OsuSkin = "WhiteCat",
                OsuQuality = "compact",
                OsuDim = 90,
                OsuPp = false,
                OsuHitError = true,
                OsuStoryboard = true,
                OsuCleanPlay = true,
                OsuVolume = 55
            };
            custom.Save(ini);
            var loaded = Settings.Load(ini);
            Check("settings.ini round-trip",
                loaded.ThemeMode == ThemeMode.Light && loaded.Accent == "#4CA8FF" && loaded.OsuMode
                && loaded.NavExpanded && loaded.HasWindowPos && loaded.WindowX == 180 && loaded.WindowY == 240
                && loaded.OsuSource == "both" && loaded.OsuStableDir == stableRoot && loaded.OsuLazerDir == lazerRoot
                && loaded.OsuSkin == "WhiteCat" && loaded.OsuQuality == "compact"
                && loaded.OsuDim == 90 && !loaded.OsuPp && loaded.OsuHitError && loaded.OsuStoryboard && loaded.OsuCleanPlay && loaded.OsuVolume == 55);

            // Window position clamping inside monitor working area
            var wa = new Rectangle(0, 0, 1920, 1040);
            var c1 = PourPanel.ClampWindowPos(-200, -100, 412, 370, wa);
            Check("ClampWindowPos pulls top-left inside working area", c1 == new Point(0, 0));
            var c2 = PourPanel.ClampWindowPos(2200, 1400, 482, 596, wa);
            Check("ClampWindowPos pulls bottom-right inside working area", c2 == new Point(1920 - 482, 1040 - 596));
            var c3 = PourPanel.ClampWindowPos(300, 200, 412, 370, wa);
            Check("ClampWindowPos preserves valid in-bounds position", c3 == new Point(300, 200));
            var c4 = PourPanel.ClampWindowPos(50, 50, 600, 700, new Rectangle(100, 80, 500, 600));
            Check("ClampWindowPos handles undersized work area safely", c4 == new Point(100, 80));

            // Pink accent override & clean restore
            Theme.SetMode(ThemeMode.Dark);
            Theme.SetAccent(loaded.AccentColor);
            Check("saved accent applied when osu! off", Theme.Accent.ToArgb() == Color.FromArgb(76, 168, 255).ToArgb());
            Theme.SetAccent(Theme.OsuPink);
            Check("pink accent active when osu! on", Theme.Accent.ToArgb() == Theme.OsuPink.ToArgb() && Theme.LogoB.ToArgb() != Theme.DefaultLogoB.ToArgb());
            Theme.SetAccent(loaded.AccentColor);
            Check("saved accent restored when osu! off", Theme.Accent.ToArgb() == Color.FromArgb(76, 168, 255).ToArgb() && loaded.Accent == "#4CA8FF");
            Theme.SetAccent(Theme.DefaultAccent);
            Check("default terracotta restores default logo", Theme.LogoA.ToArgb() == Theme.DefaultLogoA.ToArgb() && Theme.LogoB.ToArgb() == Theme.DefaultLogoB.ToArgb());
        }

        // the pin button (Keep on top): settings, hiding rules, header layout. Temp files only.
        static void PinTests(string dir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "PourPinTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string ini = Path.Combine(tmp, "settings.ini");
                Check("pin: off when there is no settings file", !Settings.Load(ini).KeepOnTop);
                new Settings { KeepOnTop = true }.Save(ini);
                Check("pin: saved as keepontop=1 and read back", File.ReadAllText(ini).Contains("keepontop=1") && Settings.Load(ini).KeepOnTop);
                new Settings().Save(ini);
                Check("pin: off survives a round trip", File.ReadAllText(ini).Contains("keepontop=0") && !Settings.Load(ini).KeepOnTop);
                foreach (var bad in new[] { "keepontop=", "keepontop=yes", "keepontop=2", "keepontop=true" })
                {
                    File.WriteAllText(ini, bad + "\r\n");
                    Check("pin: bad value means off: " + bad, !Settings.Load(ini).KeepOnTop);
                }
                File.Delete(ini);

                Theme.SetMode(ThemeMode.Dark);
                Theme.SetAccent(Theme.DefaultAccent);
                Directory.CreateDirectory(Path.Combine(tmp, "stable", "Skins"));
                var st = new Settings { SaveTo = ini, OsuStableDir = Path.Combine(tmp, "stable"), OsuLazerDir = Path.Combine(tmp, "lazer") };
                var app = new App(st, null);
                var p = app.Panel;
                var h = p.Handle;
                p.Location = new Point(-4000, -4000);
                Bitmap Paint(string hover = null) { p.Relayout(); var b = new Bitmap(p.Width, p.Height); p.PaintForTest(b, hover); return b; }
                void Draw() { using (Paint()) { } }
                void Open() { p.Location = new Point(-4000, -4000); p.Show(); Application.DoEvents(); Draw(); }

                Open();
                Check("pin: button says Keep on top when off", p.TipForTest("ontop") == "Keep on top");
                Check("pin: tooltips also show while Pour is not the active window", p.ToolTipAlwaysForTest);
                p.ClickAwayForTest();
                Check("pin: unpinned, clicking away hides Pour", !p.Visible);

                Open();
                p.ClickForTest("ontop");
                Draw();
                Check("pin: clicking the button pins and saves at once", st.KeepOnTop && Settings.Load(ini).KeepOnTop);
                Check("pin: button says Stop keeping on top when on", p.TipForTest("ontop") == "Stop keeping on top");
                p.ClickAwayForTest();
                Check("pin: pinned, clicking away keeps Pour open and on top", p.Visible && p.TopMost);
                app.ReleasePanel();
                Application.DoEvents();
                Check("pin: pinned, closing a menu keeps Pour open", p.Visible);
                p.ShowSettings();
                p.ClickAwayForTest();
                Check("pin: pinned, the Settings page stays too", p.Visible);
                p.ShowMain();
                app.TogglePanel();
                Check("pin: the tray click still hides a pinned Pour", !p.Visible);
                Open();
                Check("pin: compact header keeps its buttons (no close button, as before)", p.HitForTest("hide").IsEmpty && !p.HitForTest("folder").IsEmpty && !p.HitForTest("settings").IsEmpty);
                p.ClickForTest("settings");
                Draw();
                p.ClickForTest("back");
                p.ClickAwayForTest();
                Check("pin: Settings and back stay open while pinned", p.Visible);
                app.TogglePanel();
                Open();
                p.Close();
                Check("pin: Alt+F4 only hides Pour, the window can open again", !p.Visible && !p.IsDisposed);

                Open();
                p.ClickForTest("ontop");
                Check("pin: clicking again unpins and saves", !st.KeepOnTop && !Settings.Load(ini).KeepOnTop);
                bool inside = p.WhilePicking(() =>
                {
                    p.ClickAwayForTest();
                    bool a = p.DialogOpen && p.Visible;
                    app.TogglePanel();
                    bool b = p.Visible;
                    app.ReleasePanel();
                    Application.DoEvents();
                    bool c = p.Visible && p.SuppressHide;
                    p.Close();
                    return a && b && c && p.Visible;
                });
                Check("pin: while a file picker is open, click-away, tray, menus and Alt+F4 leave Pour alone", inside);
                Check("pin: after the picker Pour behaves as before", !p.DialogOpen && !p.SuppressHide);
                try { p.WhilePicking<int>(() => throw new InvalidOperationException()); } catch (InvalidOperationException) { }
                Check("pin: a failing picker does not leave Pour stuck open", !p.DialogOpen && !p.SuppressHide);
                p.ClickAwayForTest();
                Check("pin: and clicking away hides it again", !p.Visible);

                // osu! Mode: the button on every page, with the sidebar open and closed
                st.OsuMode = true;
                app.RefreshAppearance();
                foreach (bool wide in new[] { false, true })
                {
                    st.NavExpanded = wide;
                    foreach (var page in new[] { "Downloads", "Download", "Render", "Convert", "Settings" })
                    {
                        if (page == "Downloads") p.SwitchPageForTest(NavPage.Downloads);
                        else if (page == "Settings") p.SwitchPageForTest(NavPage.Settings);
                        else { st.OsuView = page.ToLowerInvariant(); p.SwitchPageForTest(NavPage.Osu); }
                        Draw();
                        Check("pin: on " + page + " without overlapping, sidebar " + (wide ? "open" : "closed"), !p.PinOverlapsForTest);
                    }
                }
                st.KeepOnTop = true;
                st.NavExpanded = false;
                st.OsuView = "render";
                p.SwitchPageForTest(NavPage.Osu);
                Open();
                Check("pin: replay auto-refresh runs while pinned and showing", p.OsuPollActiveForTest);
                p.ClickAwayForTest();
                Check("pin: replay auto-refresh keeps running after clicking away", p.Visible && p.OsuPollActiveForTest);
                p.SwitchPageForTest(NavPage.Downloads);
                p.ClickAwayForTest();
                Check("pin: pinned, going from the osu! page to Downloads stays open", p.Visible && !p.OsuPollActiveForTest);
                Draw();
                p.ClickForTest("hide");
                Check("pin: the close button still hides a pinned Pour", !p.Visible && st.KeepOnTop);
                Open();
                p.SwitchPageForTest(NavPage.Osu);
                app.TogglePanel();
                Check("pin: hiding a pinned Pour stops the replay auto-refresh", !p.Visible && !p.OsuPollActiveForTest);

                // picture: the header in every theme, off / hover / pinned
                st.OsuView = "download";
                var shots = new List<Bitmap>();
                foreach (bool osu in new[] { false, true })
                    foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light })
                    {
                        st.OsuMode = osu;
                        app.RefreshAppearance();
                        p.ApplyTheme(mode);
                        foreach (var page in osu ? new[] { NavPage.Downloads, NavPage.Osu } : new[] { NavPage.Downloads, NavPage.Settings })
                        {
                            p.SwitchPageForTest(page);
                            foreach (int state in new[] { 0, 1, 2 })
                            {
                                st.KeepOnTop = state == 2;
                                using (var whole = Paint(state == 1 ? "ontop" : null))
                                    shots.Add(whole.Clone(new Rectangle(0, 0, whole.Width, (int)(whole.Width * 0.14)), whole.PixelFormat));
                            }
                        }
                    }
                int cw = shots.Max(b => b.Width) + 8, ch = shots.Max(b => b.Height) + 8;
                using (var sheet = new Bitmap(cw * 3, ch * (shots.Count / 3)))
                {
                    using (var g = Graphics.FromImage(sheet))
                    {
                        g.Clear(Color.FromArgb(255, 0, 160));
                        for (int i = 0; i < shots.Count; i++) g.DrawImageUnscaled(shots[i], i % 3 * cw, i / 3 * ch);
                    }
                    sheet.Save(Path.Combine(dir, "pin-headers.png"), ImageFormat.Png);
                }
                foreach (var b in shots) b.Dispose();

                st.OsuMode = false;
                st.KeepOnTop = true;
                app.RefreshAppearance();
                p.ApplyTheme(ThemeMode.Dark);
                p.SwitchPageForTest(NavPage.Downloads);
                using (var whole = Paint()) whole.Save(Path.Combine(dir, "pin-main.png"), ImageFormat.Png);

                // last (it takes the windows down): "Pour.exe --exit" ends the message loop: a pinned, showing panel must not hold it open
                st.KeepOnTop = true;
                Open();
                var loop = new ApplicationContext();
                bool gaveUp = false;
                using (var quit = new System.Windows.Forms.Timer { Interval = 150 })
                using (var watchdog = new System.Windows.Forms.Timer { Interval = 5000 })
                {
                    quit.Tick += (o2, e) => { quit.Stop(); loop.ExitThread(); };
                    watchdog.Tick += (o2, e) => { gaveUp = true; Application.ExitThread(); };
                    quit.Start(); watchdog.Start();
                    Application.Run(loop);
                }
                Check("pin: exiting works while a pinned Pour is showing", !gaveUp);
                p.Dispose();
                Theme.SetMode(ThemeMode.Dark);
                Theme.SetAccent(Theme.DefaultAccent);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static void Save(PourPanel p, string file, bool settings)
        {
            p.Relayout();
            if (settings) p.ShowSettings();
            using (var b = new Bitmap(p.Width, p.Height)) { p.RenderTo(b, settings); b.Save(file, ImageFormat.Png); }
        }

        static void SavePage(PourPanel p, string file, NavPage page)
        {
            p.SwitchPageForTest(page);
            p.Relayout();
            using (var b = new Bitmap(p.Width, p.Height)) { p.RenderPageTo(b, page); b.Save(file, ImageFormat.Png); }
        }

        static void Pictures(string dir)
        {
            var st = new Settings { Playlist = true };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            float dpiScale;
            using (var g = p.CreateGraphics()) dpiScale = g.DpiX / 96f;
            int Sc(float v) => (int)Math.Round(v * dpiScale);

            p.Relayout();
            Check("osu! Mode off hides sidebar and keeps pre-1.6.0 compact size",
                p.NavWForTest == 0 && p.Width == Sc(412) && p.Height == Sc(242) + Sc(92) + Sc(36));

            Save(p, Path.Combine(dir, "main-empty.png"), false);
            Save(p, Path.Combine(dir, "settings.png"), true);
            Check("Settings page keeps compact width/height when osu! Mode off",
                p.NavWForTest == 0 && p.Width == Sc(412) && p.Height == Sc(578));
            var js = app.Dl.Jobs;
            js.Add(new Job { Url = "https://a.com/1", Title = "Building a tiny espresso machine from scratch", State = JobState.Running, Progress = 0.62, Phase = "Video", Speed = 8200000, Eta = 74, Total = 412000000, OpenWhenDone = true, Quality = "1080" });
            js.Add(new Job { Url = "https://a.com/2", Title = "أغنية طويلة جدا بعنوان عربي لاختبار عرض النص في القائمة", State = JobState.Done, Mp3 = true, FilesDone = 1, Quality = "best" });
            js.Add(new Job { Url = "https://a.com/3", Title = "Late night lo-fi mix", State = JobState.Done, Playlist = true, Count = 24, FilesDone = 24, Quality = "720" });
            js.Add(new Job { Url = "https://a.com/4", Title = "Private video", State = JobState.Failed, Error = "This video is private", Quality = "1080" });
            js.Insert(0, new Job { Url = "https://a.com/5", Title = "Cat jumps off a shelf", State = JobState.Running, Progress = -1, Phase = "Finishing", Gif = true, ClipFrom = 12, ClipTo = 20, Quality = "1080" });
            Save(p, Path.Combine(dir, "main-list.png"), false);
            st.Gif = true;
            p.Relayout();
            Save(p, Path.Combine(dir, "main-gif.png"), false);

            // OLED, switched live like the Settings toggle does
            var darkBg = Theme.Bg;
            p.ApplyTheme(true);
            Check("OLED background is pure black", Theme.Bg.ToArgb() == Color.Black.ToArgb() && p.BackColor.ToArgb() == Color.Black.ToArgb());
            Check("OLED has hairlines", Theme.Hairline != Color.Empty);
            Save(p, Path.Combine(dir, "oled-main-gif.png"), false);
            st.Gif = false; p.Relayout();
            Save(p, Path.Combine(dir, "oled-main-list.png"), false);
            Save(p, Path.Combine(dir, "oled-settings.png"), true);
            using (var b = new Bitmap(p.Width, p.Height))
            {
                p.RenderTo(b, true);
                Check("OLED settings draw black", b.GetPixel(2, p.Height / 2).ToArgb() == Color.Black.ToArgb());
            }
            p.ApplyTheme(false);
            Check("back to Dark", Theme.Bg == darkBg && Theme.P == Palette.Dark);
            js.Clear(); p.Relayout();
            Save(p, Path.Combine(dir, "main-empty-after.png"), false);

            // osu! Mode renders (Collapsed slim rail default, Expanded sidebar, OLED, Light, Non-standard)
            st.OsuMode = true;
            st.NavExpanded = false;
            st.OsuQuality = "compact";
            st.OsuView = "render";
            app.RefreshAppearance();
            Check("osu! Mode switches active accent to pink", Theme.Accent.ToArgb() == Theme.OsuPink.ToArgb());
            Check("osu! Mode shows slim collapsed rail by default",
                p.NavWForTest >= Sc(48) && p.NavWForTest <= Sc(54) && p.Width == p.CollapsedNavWForTest + Sc(432));
            p.SetReplayForTest(new OsuReplay
            {
                FilePath = @"C:\osu!\Replays\Anas -xi - FREEDOM DiVE [FOUR DIMENSIONS] (2026-12-01).osr",
                GameMode = 0,
                PlayerName = "Anas",
                BeatmapMd5 = "7f3a91c0deadbeef",
                Count300 = 1984,
                Count100 = 14,
                Count50 = 1,
                CountMiss = 2,
                MaxCombo = 1842,
                Mods = (1 << 3) | (1 << 4), // HD HR
                TimestampUtc = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc),
                SourceHint = OsuSource.Stable
            });
            SavePage(p, Path.Combine(dir, "osu-dark.png"), NavPage.Osu);
            Check("osu! Render page exposes Render, Render & open, Render as link, and Browse buttons",
                p.HasHitForTest("osurender") && p.HasHitForTest("osurenderopen")
                && p.HasHitForTest("osurenderlink") && p.HasHitForTest("osubrowse"));

            // Render / Render & open intent state handling
            Check("Render without open does not set openWhenDone",
                !PourPanel.ShouldOpenAfterRender(OsuRenderAction.SaveOnly)
                && PourPanel.ShouldOpenAfterRender(OsuRenderAction.OpenWhenDone)
                && !PourPanel.ShouldOpenAfterRender(OsuRenderAction.AsLink));
            p.BeginRenderIntentForTest(PourPanel.ShouldOpenAfterRender(OsuRenderAction.SaveOnly));
            Check("SaveOnly render finishes without opening", !p.OsuOpenWhenDoneForTest && !p.FinishRenderIntentForTest());
            p.BeginRenderIntentForTest(PourPanel.ShouldOpenAfterRender(OsuRenderAction.OpenWhenDone));
            Check("Render & open state tracks openWhenDone flag", p.OsuOpenWhenDoneForTest);
            Check("Render & open finishes and clears flag", p.FinishRenderIntentForTest() && !p.OsuOpenWhenDoneForTest);

            // Post Render & open: Copy link uploads once, caches URL, second click copies cached URL without re-uploading
            string testRendered = Path.Combine(dir, "Very Long Beatmap Artist Name - Extremely Long Song Title [Another Super Long Difficulty Name] (2026-12-01).mp4");
            File.WriteAllBytes(testRendered, new byte[] { 0, 1, 2, 3 });
            p.SetFinishedRenderForTest(testRendered, null);
            SavePage(p, Path.Combine(dir, "osu-open-done.png"), NavPage.Osu);
            int uploadCalls = 0;
            string clip1 = null, clip2 = null;
            using (var mockLinkHandler = new MockHttpHandler(req =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    uploadCalls++;
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("https://files.catbox.moe/cached1.mp4", Encoding.UTF8, "text/plain")
                    };
                }
                var hr = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                hr.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                return hr;
            }))
            {
                string link1 = WaitTask(p.CopyOrUploadLinkAsync(mockLinkHandler, txt => { clip1 = txt; return true; }, CancellationToken.None));
                string link2 = WaitTask(p.CopyOrUploadLinkAsync(mockLinkHandler, txt => { clip2 = txt; return true; }, CancellationToken.None));
                Check("Copy link uploads once after Render & open and reuses cached URL on repeat clicks",
                    uploadCalls == 1 && link1 == "https://files.catbox.moe/cached1.mp4"
                    && link2 == link1 && clip1 == link1 && clip2 == link1
                    && p.OsuUploadedUrlForTest == link1);
            }

            // Render as link flow: render -> upload -> HEAD verify -> clipboard link + UI finish state
            string clipboardLink = null;
            using (var mockRenderLinkHandler = new MockHttpHandler(req =>
            {
                if (req.Method == HttpMethod.Post)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://files.catbox.moe/test99.mp4", Encoding.UTF8, "text/plain") };
                var hr = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[0]) };
                hr.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
                return hr;
            }))
            {
                WaitTask(p.RunRenderAsLinkForTestAsync(testRendered, mockRenderLinkHandler, copied => clipboardLink = copied));
            }
            Check("Render as link sets link status and copies URL",
                clipboardLink == "https://files.catbox.moe/test99.mp4"
                && p.OsuUploadedUrlForTest == "https://files.catbox.moe/test99.mp4"
                && p.OsuStatusForTest.StartsWith("Link copied"));
            SavePage(p, Path.Combine(dir, "osu-link-done.png"), NavPage.Osu);

            // Sidebar animation interpolation & bounds (ease-out cubic 0..180ms)
            float nav0 = p.CollapsedNavWForTest, nav1 = p.ExpandedNavWForTest;
            float wStart = PourPanel.InterpolateNavWidth(nav0, nav1, 0);
            float wMid = PourPanel.InterpolateNavWidth(nav0, nav1, PourPanel.NavAnimDurationMs * 0.5);
            float wEnd = PourPanel.InterpolateNavWidth(nav0, nav1, PourPanel.NavAnimDurationMs);
            float wRevMid = PourPanel.InterpolateNavWidth(nav1, nav0, PourPanel.NavAnimDurationMs * 0.5);
            Check("Sidebar animation ease-out cubic stays within bounds and settles cleanly",
                Math.Abs(wStart - nav0) < 0.01f
                && wMid > (nav0 + nav1) * 0.5f && wMid < nav1
                && Math.Abs(wEnd - nav1) < 0.01f
                && wRevMid < (nav0 + nav1) * 0.5f && wRevMid > nav0);

            // Expanded sidebar state
            st.NavExpanded = true;
            p.Relayout();
            Check("Expanded sidebar widens nav rail with labels", p.NavWForTest == p.ExpandedNavWForTest && p.Width == p.ExpandedNavWForTest + Sc(432));
            SavePage(p, Path.Combine(dir, "osu-expanded.png"), NavPage.Osu);

            // 3-second auto-refresh change detection & manual selection preservation
            string repA = Path.Combine(dir, "auto_a.osr");
            string repB = Path.Combine(dir, "auto_b.osr");
            DateTime tA = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            DateTime tB = tA.AddSeconds(5);
            Check("Auto-refresh loads initial scan and skips unchanged 3s poll",
                p.EvaluateAutoRefreshChange(repA, tA, false)
                && !p.EvaluateAutoRefreshChange(repA, tA, true));
            p.MarkManualSelectionForTest(repA, tA);
            Check("Auto-refresh preserves manual selection until a newer export arrives",
                !p.EvaluateAutoRefreshChange(repA, tA, true)
                && p.EvaluateAutoRefreshChange(repB, tB, true));
            Check("3-second auto-refresh timer stays stopped when panel is offscreen/hidden",
                !p.OsuPollActiveForTest);

            st.NavExpanded = false;
            p.Relayout();

            p.ApplyTheme(ThemeMode.Oled);
            SavePage(p, Path.Combine(dir, "osu-oled.png"), NavPage.Osu);

            p.ApplyTheme(ThemeMode.Light);
            SavePage(p, Path.Combine(dir, "osu-light.png"), NavPage.Osu);

            p.ApplyTheme(ThemeMode.Dark);
            p.SetReplayForTest(new OsuReplay
            {
                FilePath = @"C:\osu!\Replays\TaikoMap.osr",
                GameMode = 1,
                PlayerName = "Anas",
                SourceHint = OsuSource.Lazer
            });
            SavePage(p, Path.Combine(dir, "osu-nonstandard.png"), NavPage.Osu);

            // osu! Download view: empty, then with rows
            st.OsuView = "download";
            p.SetInstallsLineForTest("lazer running  ·  stable found");
            SavePage(p, Path.Combine(dir, "osu-get-empty.png"), NavPage.Osu);
            js.Add(new Job { Url = "https://osu.ppy.sh/beatmapsets/2282701", Osu = OsuLink.Parse("https://osu.ppy.sh/beatmapsets/2282701"), Title = "Take Us To Vegas - For The Love Of The Game (Nightcore & Cut Ver.)", State = JobState.Running, Progress = 0.44, Phase = "Downloading from Catboy" });
            js.Add(new Job { Url = "https://osu.ppy.sh/b/129891", Osu = OsuLink.Parse("https://osu.ppy.sh/b/129891"), Title = "xi - FREEDOM DiVE", State = JobState.Done, Note = "Sent to lazer" });
            js.Add(new Job { Url = "https://mega.nz/file/abc", Osu = OsuLink.Parse("https://mega.nz/file/abc", true), State = JobState.Failed, Error = "Mega links have to be downloaded in the browser" });
            js.Add(new Job { Url = "https://drive.google.com/file/d/1AbCdEfGhIjKlMn/view", Osu = OsuLink.Parse("https://drive.google.com/file/d/1AbCdEfGhIjKlMn/view", true), State = JobState.Failed, Error = "That link didn't give a skin file" });
            js.Add(new Job { Url = "https://osu.ppy.sh/s/1", Osu = OsuLink.Parse("https://osu.ppy.sh/s/1"), Title = "Kenji Ninuma - DISCO PRINCE", State = JobState.Done, HeldPath = "x", Note = "Waiting for you to open osu!" });
            js.Reverse();
            p.SetOsuLinkForTest("https://osu.ppy.sh/beatmapsets/2282701#osu/4867578");
            SavePage(p, Path.Combine(dir, "osu-get-list.png"), NavPage.Osu);
            p.SetUrl("https://osu.ppy.sh/b/75");
            Check("a copied map link stays on the Download view", p.OsuLinkForTest == "https://osu.ppy.sh/b/75");
            Check("Download view never runs the replay poll", !p.OsuPollActiveForTest);
            p.ApplyTheme(ThemeMode.Light);
            SavePage(p, Path.Combine(dir, "osu-get-light.png"), NavPage.Osu);
            p.ApplyTheme(ThemeMode.Dark);
            st.OsuMode = false;
            app.RefreshAppearance();
            Save(p, Path.Combine(dir, "main-osu-rows.png"), false);
            js.Clear();
            p.Relayout();

            st.OsuMode = false;
            app.RefreshAppearance();
            Check("turning osu! Mode off hides sidebar and restores terracotta",
                p.NavWForTest == 0 && p.Width == Sc(412) && Theme.Accent.ToArgb() == Theme.DefaultAccent.ToArgb());

            RenderArabicCompare(dir);
        }

        static void DragCopyArabicTests(string dir)
        {
            // 1. Embedded fonts + DPI pixel scaling
            var asm = typeof(Fonts).Assembly;
            Check("five bundled font files", Fonts.Files.Length == 5);
            foreach (var f in Fonts.Files)
                Check("embedded font: " + f, asm.GetManifestResourceStream("fonts." + f) != null);

            foreach (var f in new[] { "NotoSansArabic-Medium.ttf", "NotoSansArabic-SemiBold.ttf", "NotoSansArabic-Bold.ttf" })
            {
                using (var st = asm.GetManifestResourceStream("fonts." + f))
                {
                    var tables = ReadFontTables(st);
                    Check("hinted static Noto font: " + f, tables.Contains("fpgm") && tables.Contains("prep") && !tables.Contains("fvar"));
                }
            }

            Check("Noto Sans Arabic loads", Fonts.Family(Fonts.Arabic) != null || Fonts.Family(Fonts.ArabicMedium) != null);
            foreach (Weight w in Enum.GetValues(typeof(Weight)))
                foreach (bool ar in new[] { false, true })
                {
                    var f = Fonts.Get(w, 12f, 1.5f, ar);
                    Check(w + (ar ? " Arabic" : " Lexend") + " 12pt at 150% is 24px",
                        f.Unit == GraphicsUnit.Pixel && Math.Abs(f.Size - 24f) < 0.01f
                        && f.Name.StartsWith(ar ? "Noto Sans Arabic" : "Lexend"));
                }
            Check("cached font reference identity", ReferenceEquals(Fonts.Get(Weight.Bold, 10f, 1f, true), Fonts.Get(Weight.Bold, 10f, 1f, true)));

            // 2. Arabic & mixed-script Bidi run splitting
            string Show(string t)
            {
                var runs = Bidi.VisualOrder(Bidi.Runs(t, out bool rtl), rtl);
                return (rtl ? "RTL " : "LTR ") + string.Join("|", runs.Select(x => (x.Arabic ? "A" : "L") + (x.Rtl ? "<" : ">") + x.Of(t)));
            }
            Check("English title: one Lexend LTR run", Show("Coffee espresso guide") == "LTR L>Coffee espresso guide");
            Check("Arabic title: one Noto RTL run", Show("مو عاجبك سو احسن منه") == "RTL A<مو عاجبك سو احسن منه");
            Check("Arabic punctuation stays in RTL run", Show("هلا والله، كيف الحال؟") == "RTL A<هلا والله، كيف الحال؟");
            Check("mixed Arabic-first title orders runs visually", Show("شرح YouTube 4K كامل") == "RTL A< كامل|L>YouTube 4K|A<شرح ");
            Check("mixed English-first title keeps Arabic run", Show("Song by أحمد today") == "LTR L>Song by |A<أحمد|L> today");
            Check("RtlParagraph ignores leading spaces and digits", Bidi.RtlParagraph("  123 مرحبا") && !Bidi.RtlParagraph("123"));
            Check("Prefix never splits emoji surrogate pair", Bidi.Prefix("ab\U0001F600cd", 3) == "ab");
            var parts = Bidi.Runs("x مرحبا y 12 مع السلامة!", out _);
            Check("Bidi runs partition string exactly", parts.Sum(x => x.Length) == "x مرحبا y 12 مع السلامة!".Length && parts.All(x => x.Length > 0));

            // 3. FileDropPaths + playlist file tracking + missing-file safety
            string tmp = Path.Combine(dir, "drag-copy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string f1 = Path.Combine(tmp, "one.mp4");
                string plDir = Path.Combine(tmp, "Playlist");
                Directory.CreateDirectory(plDir);
                string p1 = Path.Combine(plDir, "001 - a.mp3");
                string p2 = Path.Combine(plDir, "002 - b.mp3");
                File.WriteAllBytes(f1, new byte[] { 1, 2 });
                File.WriteAllBytes(p1, new byte[] { 1, 2 });
                File.WriteAllBytes(p2, new byte[] { 1, 2 });

                var singleDone = new Job { State = JobState.Done, FilePath = f1, FilesDone = 1 };
                var singleDrop = Job.FileDropPaths(singleDone);
                Check("FileDropPaths returns single existing file", singleDrop.Count == 1 && singleDrop[0] == f1);

                var queued = new Job { State = JobState.Running, FilePath = f1 };
                Check("FileDropPaths skips unfinished jobs", Job.FileDropPaths(queued).Count == 0);
                var waitingOsu = new Job { State = JobState.Done, FilePath = f1, HeldPath = f1 };
                Check("FileDropPaths skips waiting osu! jobs", Job.FileDropPaths(waitingOsu).Count == 0);

                var dl = new Downloader(new Settings());
                var plJob = new Job { State = JobState.Running, Playlist = true, Count = 2 };
                dl.OnOut(plJob, "[file]" + p1);
                dl.OnOut(plJob, "[file]" + p1);
                dl.OnOut(plJob, "[file]" + p2);
                plJob.State = JobState.Done;
                var plDrop = Job.FileDropPaths(plJob);
                Check("Downloader [file] tracks unique playlist files", plJob.FilePaths.Count == 2 && plDrop.Count == 2 && plDrop[0] == p1 && plDrop[1] == p2);

                File.Delete(p1);
                var partialDrop = Job.FileDropPaths(plJob);
                Check("FileDropPaths filters out deleted playlist track", partialDrop.Count == 1 && partialDrop[0] == p2);

                File.Delete(p2);
                Check("FileDropPaths returns empty when all tracked files are gone", Job.FileDropPaths(plJob).Count == 0);

                // Legacy/fallback playlist without tracked FilePaths returns folder if it exists
                string p3 = Path.Combine(plDir, "003 - c.mp3");
                File.WriteAllBytes(p3, new byte[] { 1 });
                var folderFallback = new Job { State = JobState.Done, Playlist = true, Count = 3, FilesDone = 3, FilePath = p3 };
                var fbDrop = Job.FileDropPaths(folderFallback);
                Check("FileDropPaths falls back to playlist folder when individual paths aren't tracked", fbDrop.Count == 1 && fbDrop[0] == plDir);

                Directory.Delete(plDir, true);
                Check("FileDropPaths returns empty when fallback folder is deleted", Job.FileDropPaths(folderFallback).Count == 0);

                File.Delete(f1);
                Check("FileDropPaths returns empty when single file is deleted", Job.FileDropPaths(singleDone).Count == 0);

                // 4. Drag threshold + UI hits + missing-file notice + OnDeactivate guard
                Check("drag threshold ignores tiny jitter", !PourPanel.ExceedsDragThreshold(new Point(10, 10), new Point(14, 14), 6, new Size(4, 4)));
                Check("drag threshold triggers at >= 6px", PourPanel.ExceedsDragThreshold(new Point(10, 10), new Point(16, 10), 6, new Size(4, 4)));
                Check("drag threshold honors larger SystemInformation.DragSize", !PourPanel.ExceedsDragThreshold(new Point(10, 10), new Point(17, 10), 6, new Size(10, 10))
                    && PourPanel.ExceedsDragThreshold(new Point(10, 10), new Point(20, 10), 6, new Size(10, 10)));

                var st = new Settings { KeepOnTop = false, OsuMode = false };
                var app = new App(st, null);
                var p = app.Panel;
                var _ = p.Handle;
                string liveFile = Path.Combine(tmp, "live.mp4");
                File.WriteAllBytes(liveFile, new byte[] { 9, 9 });
                var doneSingle = new Job { Url = "https://a.com/d1", Title = "مو عاجبك", State = JobState.Done, FilesDone = 1, Quality = "1080", FilePath = liveFile };
                var doneMissing = new Job { Url = "https://a.com/d2", Title = "Gone", State = JobState.Done, FilesDone = 1, Quality = "1080", FilePath = Path.Combine(tmp, "missing.mp4") };
                app.Dl.Jobs.Add(doneSingle);
                app.Dl.Jobs.Add(doneMissing);
                p.SwitchPageForTest(NavPage.Downloads);
                p.Relayout();
                using (var bmp = new Bitmap(p.Width, p.Height))
                    p.PaintForTest(bmp, "row:" + doneSingle.Id);

                var rOpen = p.HitForTest("act:" + doneSingle.Id + ":open");
                var rCopy = p.HitForTest("act:" + doneSingle.Id + ":copy");
                var rShow = p.HitForTest("act:" + doneSingle.Id + ":show");
                var rRem = p.HitForTest("act:" + doneSingle.Id + ":remove");
                Check("completed row hover has Play, Copy, Folder, Remove buttons in order",
                    !rOpen.IsEmpty && !rCopy.IsEmpty && !rShow.IsEmpty && !rRem.IsEmpty
                    && rOpen.Right <= rCopy.X && rCopy.Right <= rShow.X && rShow.Right <= rRem.X);

                Check("CopyJob on missing file sets notice instead of crashing",
                    !p.CopyJob(doneMissing) && p.RowCopiedIdForTest == 0 && !string.IsNullOrEmpty(p.RowNoticeTextForTest));

                p.Show();
                p.RowDragActiveForTest = true;
                p.ClickAwayForTest();
                Check("panel stays open during active row drag-and-drop", p.Visible);
                p.RowDragActiveForTest = false;
                p.Hide();
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static HashSet<string> ReadFontTables(Stream st)
        {
            var r = new BinaryReader(st);
            r.ReadBytes(4);
            int n = (r.ReadByte() << 8) | r.ReadByte();
            r.ReadBytes(6);
            var set = new HashSet<string>();
            for (int i = 0; i < n; i++) { set.Add(Encoding.ASCII.GetString(r.ReadBytes(4))); r.ReadBytes(12); }
            return set;
        }

        static void RenderArabicCompare(string dir)
        {
            string mediaDir = Path.Combine(dir, "arabic-sample-files");
            Directory.CreateDirectory(mediaDir);
            string clip1 = Path.Combine(mediaDir, "clip1.mp4");
            string clip2 = Path.Combine(mediaDir, "clip2.mp4");
            string plDir = Path.Combine(mediaDir, "Arabic Playlist");
            Directory.CreateDirectory(plDir);
            string pl1 = Path.Combine(plDir, "001 - song.mp3");
            File.WriteAllBytes(clip1, new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(clip2, new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(pl1, new byte[] { 1, 2, 3, 4 });

            var st = new Settings { Playlist = false, OsuMode = false };
            var app = new App(st, null);
            var p = app.Panel;
            var _ = p.Handle;
            var j1 = new Job { Url = "https://a.com/ar1", Title = "مو عاجبك سو احسن منه", State = JobState.Done, FilesDone = 1, Quality = "1080", FilePath = clip1 };
            var j2 = new Job { Url = "https://a.com/ar2", Title = "شرح YouTube 4K كامل - مو عاجبك", State = JobState.Done, FilesDone = 1, Quality = "1080", FilePath = clip2 };
            var j3 = new Job { Url = "https://a.com/ar3", Title = "أغاني عربية 2026 Playlist", State = JobState.Done, Mp3 = true, Playlist = true, Count = 12, FilesDone = 12, FilePath = pl1 };
            app.Dl.Jobs.Add(j1);
            app.Dl.Jobs.Add(j2);
            app.Dl.Jobs.Add(j3);
            p.SwitchPageForTest(NavPage.Downloads);
            p.Relayout();

            p.ApplyTheme(ThemeMode.Dark);
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b); b.Save(Path.Combine(dir, "arabic-dark.png"), ImageFormat.Png); }
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b, "row:" + j1.Id); b.Save(Path.Combine(dir, "arabic-dark-hover.png"), ImageFormat.Png); }
            p.SetRowCopiedForTest(j1.Id);
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b, "row:" + j1.Id); b.Save(Path.Combine(dir, "arabic-dark-copied.png"), ImageFormat.Png); }
            p.SetRowCopiedForTest(0);

            p.ApplyTheme(ThemeMode.Oled);
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b, "row:" + j1.Id); b.Save(Path.Combine(dir, "arabic-oled-hover.png"), ImageFormat.Png); }

            p.ApplyTheme(ThemeMode.Light);
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b, "row:" + j1.Id); b.Save(Path.Combine(dir, "arabic-light-hover.png"), ImageFormat.Png); }

            p.ApplyTheme(ThemeMode.Dark);
        }

        static T WaitTask<T>(Task<T> task)
        {
            while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); }
            return task.GetAwaiter().GetResult();
        }

        static void WaitTask(Task task)
        {
            while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(5); }
            task.GetAwaiter().GetResult();
        }

        static bool TestFindMp4InVideos(string tmp)
        {
            string cfgOut = Path.Combine(tmp, "empty-out");
            string vidDir = Path.Combine(tmp, "danser-vid", "videos");
            Directory.CreateDirectory(cfgOut);
            Directory.CreateDirectory(vidDir);
            string file = Path.Combine(vidDir, "my-play.mp4");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            string found = OsuEngine.FindRenderedMp4(cfgOut, vidDir, "my-play", DateTime.UtcNow.AddSeconds(-5));
            return found != null && found.Equals(file, StringComparison.OrdinalIgnoreCase);
        }

        sealed class MockHttpHandler : HttpMessageHandler
        {
            readonly Func<HttpRequestMessage, HttpResponseMessage> handler;
            public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> h) => handler = h;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(handler(request));
        }

        // Pure uncompressed PKZIP builder (no System.IO.Compression) for local .osz mirror extract tests
        static byte[] MakeStoredZipBytes(string entryName, byte[] data)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(entryName);
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            crc ^= 0xFFFFFFFFu;

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                // Local file header
                w.Write(0x04034B50u); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)0);
                w.Write((ushort)0); w.Write((ushort)0); w.Write(crc);
                w.Write((uint)data.Length); w.Write((uint)data.Length);
                w.Write((ushort)nameBytes.Length); w.Write((ushort)0);
                w.Write(nameBytes); w.Write(data);

                uint cdOffset = (uint)ms.Position;
                // Central directory header
                w.Write(0x02014B50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)0);
                w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write(crc);
                w.Write((uint)data.Length); w.Write((uint)data.Length);
                w.Write((ushort)nameBytes.Length); w.Write((ushort)0); w.Write((ushort)0);
                w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(0u);
                w.Write(nameBytes);

                uint cdSize = (uint)ms.Position - cdOffset;
                // End of central directory
                w.Write(0x06054B50u); w.Write((ushort)0); w.Write((ushort)0);
                w.Write((ushort)1); w.Write((ushort)1);
                w.Write(cdSize); w.Write(cdOffset); w.Write((ushort)0);
                return ms.ToArray();
            }
        }
    }
}
