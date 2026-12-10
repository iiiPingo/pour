using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Pour
{
    // tosu (~50 MB) is not part of Pour: the Download / Retry / Remove flow, against a local stand-in for GitHub
    static partial class Tests
    {
        static void TosuFlowTests(PourPanel p, string tmp, Func<Bitmap> paint, Action<Func<bool>> wait)
        {
            string oldRoot = BsTosuInstaller.Root, oldApi = BsTosuInstaller.LatestApi;
            BsTosuInstaller.Root = Path.Combine(tmp, "tosu-root");
            var zipBytes = new MemoryStream();
            using (var z = new ZipArchive(zipBytes, ZipArchiveMode.Create, true))
            {
                using (var w = z.CreateEntry("tosu.exe").Open()) w.Write(new byte[] { 1, 2, 3, 4 }, 0, 4);
                using (var w = z.CreateEntry("static/page.txt").Open()) w.Write(new byte[] { 65 }, 0, 1);
                using (var w = z.CreateEntry("../escape.txt").Open()) w.Write(new byte[] { 66 }, 0, 1);
            }
            var tcp = new TcpListener(IPAddress.Loopback, 0); tcp.Start(); int port = ((IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop();
            string baseUrl = "http://localhost:" + port + "/";
            var server = new HttpListener(); server.Prefixes.Add(baseUrl); server.Start();
            var serverThread = new Thread(() =>
            {
                try
                {
                    while (server.IsListening)
                    {
                        var ctx = server.GetContext();
                        byte[] body = ctx.Request.Url.AbsolutePath == "/zip" ? zipBytes.ToArray()
                            : Encoding.UTF8.GetBytes("{\"tag_name\":\"v9.9.9\",\"assets\":[{\"name\":\"tosu-linux-v9.9.9.zip\",\"browser_download_url\":\"" + baseUrl + "nope\"},{\"name\":\"tosu-windows-v9.9.9.zip\",\"browser_download_url\":\"" + baseUrl + "zip\"}]}");
                        ctx.Response.ContentLength64 = body.Length;
                        ctx.Response.OutputStream.Write(body, 0, body.Length);
                        ctx.Response.Close();
                    }
                }
                catch (Exception) { }       // the listener was stopped
            }) { IsBackground = true };
            serverThread.Start();
            try
            {
                bool Idle() => BsTosuInstaller.Phase != TosuPhase.Downloading && BsTosuInstaller.Phase != TosuPhase.Removing;
                string root = BsTosuInstaller.Root;

                // not installed: the BeatSnap banner and the Settings row both offer Download; the banner is not shown for osu! stable
                p.SwitchPageForTest(NavPage.Osu);
                p.BsLinkOverride = BsLink.LazerNeedsHelper;
                p.BsScrollForTest(0);
                paint().Dispose();
                Check("tosu: not installed: the BeatSnap tab offers Download tosu", !BsTosuInstaller.IsInstalled && !p.HitForTest("bstosu").IsEmpty);
                p.BsLinkOverride = BsLink.Stable;
                paint().Dispose();
                Check("tosu: following osu! stable needs no tosu: no banner", p.HitForTest("bstosu").IsEmpty);
                p.BsLinkOverride = null;
                p.SwitchPageForTest(NavPage.Settings);
                paint().Dispose();
                Check("tosu: Settings offers Download and no Remove", !p.HitForTest("tosudownload").IsEmpty && p.HitForTest("tosuremove").IsEmpty);

                // a failed download shows an error with Retry and installs nothing
                BsTosuInstaller.LatestApi = "http://localhost:1/none";
                BsTosuInstaller.Download();
                BsTosuInstaller.Download();         // pressed twice: still one download
                wait(Idle);
                Check("tosu: a failed download says so and installs nothing", BsTosuInstaller.Phase == TosuPhase.Failed && BsTosuInstaller.Error.Length > 0 && !BsTosuInstaller.IsInstalled);
                paint().Dispose();
                Check("tosu: after a failure the button is Retry (same key)", !p.HitForTest("tosudownload").IsEmpty);

                // Retry works: unpacked, quiet config written, nothing outside the folder
                BsTosuInstaller.LatestApi = baseUrl + "latest";
                BsTosuInstaller.Download();
                wait(Idle);
                Check("tosu: Download installs it (tosu.exe, its files, the quiet config)", BsTosuInstaller.Phase == TosuPhase.Idle && BsTosuInstaller.IsInstalled
                    && File.Exists(Path.Combine(root, "static", "page.txt")) && File.ReadAllText(Path.Combine(root, "tosu.env")).Contains("ENABLE_AUTOUPDATE=false")
                    && File.ReadAllText(Path.Combine(root, "installed-version.txt")).Trim() == "v9.9.9");
                Check("tosu: entries that climb out of the folder are skipped; no temp files are left", !File.Exists(Path.Combine(tmp, "escape.txt")) && !File.Exists(Path.Combine(root, "escape.txt")) && !File.Exists(Path.Combine(root, "download.zip")) && !Directory.Exists(Path.Combine(root, "new")));
                paint().Dispose();
                Check("tosu: installed: Settings shows Remove instead of Download", !p.HitForTest("tosuremove").IsEmpty && p.HitForTest("tosudownload").IsEmpty);
                p.SwitchPageForTest(NavPage.Osu);
                p.BsLinkOverride = BsLink.LazerNeedsHelper;
                paint().Dispose();
                Check("tosu: installed: the banner is gone", p.HitForTest("bstosu").IsEmpty);
                p.BsLinkOverride = null;

                // a failed update keeps what is installed
                BsTosuInstaller.LatestApi = "http://localhost:1/none";
                BsTosuInstaller.Download();
                wait(Idle);
                Check("tosu: a failed re-download leaves the installed copy alone", BsTosuInstaller.IsInstalled && File.Exists(Path.Combine(root, "static", "page.txt")));

                // Remove frees the folder
                bool stopped = false;
                BsTosuInstaller.Remove(() => stopped = true);
                wait(Idle);
                Check("tosu: Remove stops it, deletes the folder and goes back to Download", stopped && !BsTosuInstaller.IsInstalled && !Directory.Exists(root) && BsTosuInstaller.Phase == TosuPhase.Idle);
                p.SwitchPageForTest(NavPage.Settings);
                paint().Dispose();
                Check("tosu: after Remove Settings offers Download again", !p.HitForTest("tosudownload").IsEmpty);
                p.SwitchPageForTest(NavPage.Osu);
                // the update path never installs by itself
                Check("tosu: an update check never downloads it for someone who removed it", !BsTosuInstaller.EnsureInstalled(null) && !Directory.Exists(root));
            }
            finally
            {
                try { server.Stop(); server.Close(); } catch { }
                BsTosuInstaller.Root = oldRoot; BsTosuInstaller.LatestApi = oldApi;
                try { Directory.Delete(Path.Combine(tmp, "tosu-root"), true); } catch { }
            }
        }
    }
}
