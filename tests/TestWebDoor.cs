using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Pour
{
    // The browser extension's door: pairing, web pages turned away, grabs becoming jobs, the browser's sign-in used once
    // and deleted. Run alone: PourTests.exe <folder> web
    static partial class Tests
    {
        static WebHttp.Request Req(string method, string path, string token = null, string origin = "chrome-extension://abcdef", string host = "127.0.0.1:17346", string body = "")
        {
            var r = new WebHttp.Request { Method = method, Path = path, Body = body };
            if (token != null) r.Headers["X-Pour-Token"] = token;
            if (origin != null) r.Headers["Origin"] = origin;
            if (host != null) r.Headers["Host"] = host;
            return r;
        }

        static Dictionary<string, object> J(string s) => MiniJson.ParseValue(s) as Dictionary<string, object> ?? new Dictionary<string, object>();

        static void WebDoorTests(string dir)
        {
            string root = Path.Combine(Path.GetFullPath(dir), "webdoor");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            string keepAppData = PourExtension.AppData, keepJar = CookieJar.Folder, keepTools = Tools.Dir;
            PourExtension.AppData = Path.Combine(root, "AppData");
            CookieJar.Folder = Path.Combine(root, "temp"); Directory.CreateDirectory(CookieJar.Folder);
            try
            {
                // settings: off by default, round trip
                var fresh = new Settings();
                Check("web: the browser door is off by default", !fresh.WebExt && fresh.WebPort == 17346 && fresh.WebToken == "");
                string tok = WebDoor.NewToken();
                Check("web: pairing codes are long and URL-safe", tok.Length >= 20 && tok.All(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') && tok != WebDoor.NewToken());
                string ini = Path.Combine(root, "settings.ini");
                new Settings { WebExt = true, WebPort = 17999, WebToken = tok }.Save(ini);
                var back = Settings.Load(ini);
                Check("web: switch, port and code survive a restart", back.WebExt && back.WebPort == 17999 && back.WebToken == tok);
                File.WriteAllText(ini, "webext=1\r\nwebport=80\r\nwebtoken=short\r\n");
                back = Settings.Load(ini);
                Check("web: a bad port or code in settings.ini is ignored", back.WebPort == 17346 && back.WebToken == "");

                // the door's answers
                var st = new Settings { WebExt = true, WebToken = tok };
                var added = new List<WebGrab>();
                var dl = new Downloader(st);
                Func<WebGrab, Job> add = g => { added.Add(g); return dl.AddWeb(g); };
                var r = WebDoor.Handle(Req("GET", "/ping", tok, "https://evil.example"), st, add);
                Check("web: a web page's request is turned away", r.code == 403 && r.origin == null);
                r = WebDoor.Handle(Req("GET", "/ping", tok, null, "attacker.example:17346"), st, add);
                Check("web: a foreign Host (DNS rebinding) is turned away", r.code == 403);
                r = WebDoor.Handle(Req("GET", "/ping", "wrong-code-wrong-code-12"), st, add);
                var pong = J(r.body);
                Check("web: ping without the right code says not paired and shows nothing else", r.code == 200 && pong["paired"] is bool p0 && !p0 && !pong.ContainsKey("theme"));
                r = WebDoor.Handle(Req("GET", "/ping", tok), st, add);
                pong = J(r.body);
                Check("web: ping with the code is paired and carries Pour's look", r.code == 200 && pong["paired"] is bool p1 && p1 && pong.ContainsKey("theme") && pong.ContainsKey("accent") && pong["qualities"] is List<object> ql && ql.Count >= 3);
                Check("web: the answer is only for the extension that asked", r.origin == "chrome-extension://abcdef");
                Check("web: CORS preflight is answered", WebDoor.Handle(Req("OPTIONS", "/grab"), st, add).code == 204);

                string body = "{\"url\":\"https://cdn.example/v/master.m3u8\",\"page\":\"https://site.example/watch/1\",\"title\":\"My \\\"clip\\\" 50%\\n\",\"as\":\"mp4\",\"quality\":720,\"kind\":\"hls\"," +
                    "\"agent\":\"Mozilla/5.0 Test\",\"cookies\":[{\"d\":\".site.example\",\"p\":\"/\",\"s\":true,\"n\":\"sid\",\"v\":\"SECRET-VALUE\",\"e\":1900000000,\"ho\":false}," +
                    "{\"d\":\"site.example\",\"p\":\"/\",\"s\":false,\"n\":\"bad\",\"v\":\"a\\tb\",\"e\":0,\"ho\":true}]}";
                r = WebDoor.Handle(Req("POST", "/grab", "x" + tok.Substring(1), body: body), st, add);
                Check("web: a grab with the wrong code is refused", r.code == 401 && added.Count == 0);
                st.WebExt = false;
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: body), st, add);
                Check("web: with the switch off nothing is taken", r.code == 403 && added.Count == 0);
                st.WebExt = true;
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: body), st, add);
                var res = J(r.body);
                Check("web: a grab becomes a job", r.code == 200 && res["ok"] is bool ok && ok && dl.Jobs.Count == 1);
                var job = dl.Jobs[0];
                Check("web: the stream, its page and the browser's name come along", job.Url == "https://cdn.example/v/master.m3u8" && job.Referer == "https://site.example/watch/1" && job.Agent == "Mozilla/5.0 Test" && job.FromBrowser);
                Check("web: quality and MP4 per request", job.Quality == "720" && !job.Mp3 && !job.Gif && !job.Playlist);
                Check("web: a cookie with a tab in it is dropped, the good one kept", job.Cookies != null && job.Cookies.Count == 1 && job.Cookies[0].Name == "sid");
                Check("web: the title loses its line break", job.Title == "My \"clip\" 50%");
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: body), st, add);
                Check("web: the same video twice isn't poured twice", r.code == 200 && dl.Jobs.Count == 1);

                r = WebDoor.Handle(Req("POST", "/grab", tok, body: "{\"url\":\"file:///C:/Windows/win.ini\",\"kind\":\"file\"}"), st, add);
                Check("web: a file:// link is refused", r.code == 400 && dl.Jobs.Count == 1);
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: "{\"url\":\"--exec=calc\",\"kind\":\"file\"}"), st, add);
                Check("web: something that isn't a link is refused", r.code == 400 && dl.Jobs.Count == 1);
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: "{\"url\":\"\",\"page\":\"https://www.youtube.com/watch?v=abc\",\"as\":\"mp3\",\"quality\":\"best\",\"kind\":\"page\"}"), st, add);
                var pageJob = dl.Jobs[0];
                Check("web: a page grab pours the page itself, as MP3", r.code == 200 && pageJob.Url == "https://www.youtube.com/watch?v=abc" && pageJob.Mp3 && pageJob.Quality == "best" && pageJob.Cookies == null);
                r = WebDoor.Handle(Req("POST", "/grab", tok, body: "{\"url\":\"https://a.example/x.mp4\",\"quality\":\"99999\",\"kind\":\"file\"}"), st, add);
                Check("web: an odd quality falls back to best", dl.Jobs[0].Quality == "best");
                Check("web: unknown paths are not found", WebDoor.Handle(Req("GET", "/list", tok), st, add).code == 404);

                // yt-dlp's arguments: sign-in by file only, page as referer, the page's title as the name
                job.CookieFile = Path.Combine(CookieJar.Folder, "Pour-ck-test.txt");
                var args = Downloader.BuildArgs(job, st, "ffmpeg");
                int dash = args.IndexOf("--");
                Check("web: the link stays after --, never an option", dash > 0 && args[dash + 1] == job.Url && args.Count == dash + 2);
                Check("web: referer, user agent and cookie file passed", args.SkipWhile(a => a != "--referer").Skip(1).FirstOrDefault() == job.Referer
                    && args.SkipWhile(a => a != "--user-agent").Skip(1).FirstOrDefault() == job.Agent && args.SkipWhile(a => a != "--cookies").Skip(1).FirstOrDefault() == job.CookieFile);
                Check("web: the cookie itself is never on the command line", !string.Join(" ", args).Contains("SECRET-VALUE"));
                string outName = args.SkipWhile(a => a != "-o").Skip(1).FirstOrDefault() ?? "";
                Check("web: a stream is named after its page title, % kept literal", outName == "My  clip  50%%.%(ext)s" || outName == "My clip 50%%.%(ext)s");
                Check("web: a page grab keeps yt-dlp's own title", (Downloader.BuildArgs(pageJob, st, "ffmpeg").SkipWhile(a => a != "-o").Skip(1).FirstOrDefault() ?? "").StartsWith("%(title)"));
                var plain = Downloader.BuildArgs(new Job { Url = "https://a.example/v", Quality = "1080" }, st, "ffmpeg");
                Check("web: ordinary pours carry no referer or cookies", !plain.Contains("--referer") && !plain.Contains("--cookies") && !plain.Contains("--user-agent"));
                Check("web: SafeName clears path characters", Downloader.SafeName("a/b\\c:d*e?f\"g<h>i|j") == "a b c d e f g h i j" && Downloader.SafeName("  ...  ") == null);

                // the cookie file: Netscape format, written for the run, gone after
                string txt = CookieJar.Format(job.Cookies);
                var line = txt.Split('\n')[1].Split('\t');
                Check("web: cookies.txt is Netscape format", txt.StartsWith("# Netscape HTTP Cookie File\n") && line.Length == 7 && line[0] == ".site.example" && line[1] == "TRUE" && line[3] == "TRUE" && line[4] == "1900000000" && line[5] == "sid" && line[6] == "SECRET-VALUE");
                var host = CookieJar.Format(new[] { new WebCookie { Domain = ".only.example", Name = "a", Value = "b", HostOnly = true } }).Split('\n')[1].Split('\t');
                Check("web: a host-only cookie isn't widened to subdomains", host[0] == "only.example" && host[1] == "FALSE");
                job.CookieFile = null;
                string written = CookieJar.Write(job.Cookies);
                Check("web: the cookie file is written to the temp folder", written != null && File.Exists(written) && Path.GetFileName(written).StartsWith(CookieJar.Prefix) && File.ReadAllBytes(written)[0] == (byte)'#');
                CookieJar.Delete(written);
                Check("web: and deleted", !File.Exists(written));
                string other = Path.Combine(CookieJar.Folder, "keep-me.txt"); File.WriteAllText(other, "x");
                CookieJar.Delete(other);
                Check("web: only Pour's own cookie files are ever deleted", File.Exists(other));
                File.WriteAllText(Path.Combine(CookieJar.Folder, CookieJar.Prefix + "stale.txt"), "x");
                Check("web: a stale cookie file from a crash is swept at start", CookieJar.Sweep() == 1 && File.Exists(other));

                // a run that can't start (no yt-dlp here) still deletes the cookie file
                Tools.Dir = Path.Combine(root, "no-tools");
                dl.ToolsReady = true;
                dl.Pump();
                Check("web: a failed start leaves no cookie file", job.State == JobState.Failed && job.CookieFile == null && Directory.GetFiles(CookieJar.Folder, CookieJar.Prefix + "*").Length == 0);
                Check("web: the cookies stay in memory for a retry", job.Cookies != null && job.Cookies.Count == 1);

                // the real listener: only while switched on, answers the paired extension, refuses a page
                int port;
                { var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); }
                var live = new Settings { WebExt = false, WebToken = tok, WebPort = port };
                var door = new WebDoor(() => live, add);
                door.Restart();
                Check("web: switched off, nothing listens", !door.Listening);
                live.WebExt = true;
                door.Restart();
                Check("web: switched on, the door listens", door.Listening);
                string Raw(string origin)
                {
                    using (var c = new TcpClient("127.0.0.1", port))
                    {
                        var s = c.GetStream();
                        var req = Encoding.ASCII.GetBytes("GET /ping HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nX-Pour-Token: " + tok + "\r\nOrigin: " + origin + "\r\n\r\n");
                        s.Write(req, 0, req.Length);
                        return new StreamReader(s, Encoding.UTF8).ReadToEnd();
                    }
                }
                string ans = Raw("chrome-extension://abcdef");
                Check("web: over the network, the paired extension gets an answer", ans.StartsWith("HTTP/1.1 200") && ans.Contains("\"paired\": true") && ans.Contains("Access-Control-Allow-Origin: chrome-extension://abcdef"));
                ans = Raw("https://evil.example");
                Check("web: over the network, a web page gets 403", ans.StartsWith("HTTP/1.1 403") && !ans.Contains("Access-Control-Allow-Origin"));
                live.WebExt = false;
                door.Restart();
                Check("web: switched off again, the door closes", !door.Listening);
                bool refused = false;
                try { using (new TcpClient("127.0.0.1", port)) { } } catch (SocketException) { refused = true; }
                Check("web: nothing answers on the port after that", refused);

                // Get the extension: written out, paired with both apps
                string refillDir = Path.Combine(PourExtension.AppData, "Refill");
                Directory.CreateDirectory(refillDir);
                File.WriteAllText(Path.Combine(refillDir, "settings.ini"), "\uFEFFdlport=17345\r\ndltoken=refill-code\r\n");
                var pst = new Settings { WebExt = true, WebToken = tok, WebPort = 17346 };
                string err = PourExtension.Export(pst, out string extDir);
                Check("web: Get the extension writes it out", err == null && File.Exists(Path.Combine(extDir, "manifest.json")) && File.Exists(Path.Combine(extDir, "grabber.js")) && File.Exists(Path.Combine(extDir, "icons", "icon128.png")));
                var cfg = J(File.ReadAllText(Path.Combine(extDir, "config.json")));
                Check("web: one config.json pairs both apps", (cfg["token"] as string) == "refill-code" && Convert.ToInt32(cfg["port"]) == 17345 && (cfg["pourToken"] as string) == tok && Convert.ToInt32(cfg["pourPort"]) == 17346);
                Check("web: no README or stray config shipped inside", !File.Exists(Path.Combine(extDir, "README.txt")));

                string refillExt = Path.Combine(refillDir, "extension");
                Directory.CreateDirectory(refillExt);
                File.WriteAllText(Path.Combine(refillExt, "config.json"), "{\"port\":17345,\"token\":\"refill-code\"}");
                pst.WebPort = 17400;
                Check("web: Pour's code reaches the extension Refill saved too", PourExtension.ShareCode(pst) == 2);
                cfg = J(File.ReadAllText(Path.Combine(refillExt, "config.json")));
                Check("web: Refill's own pairing there is untouched", (cfg["token"] as string) == "refill-code" && Convert.ToInt32(cfg["port"]) == 17345 && (cfg["pourToken"] as string) == tok && Convert.ToInt32(cfg["pourPort"]) == 17400);
                Check("web: nothing rewritten when nothing changed", PourExtension.ShareCode(pst) == 0);
                pst.WebExt = false;
                PourExtension.ShareCode(pst);
                cfg = J(File.ReadAllText(Path.Combine(refillExt, "config.json")));
                Check("web: switching off takes the code back out", (cfg["pourToken"] as string) == "");

                foreach (var f in Directory.GetFiles(extDir, "*", SearchOption.AllDirectories).Where(x => new[] { ".js", ".json", ".html", ".css" }.Contains(Path.GetExtension(x))))
                {
                    var b = File.ReadAllBytes(f);
                    Check("web: no BOM in " + Path.GetFileName(f), !(b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF));
                }
            }
            finally { PourExtension.AppData = keepAppData; CookieJar.Folder = keepJar; Tools.Dir = keepTools; }
        }
    }
}
