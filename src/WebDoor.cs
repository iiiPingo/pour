using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pour
{
    // One video the browser extension asks Pour to save (POST /grab)
    class WebGrab
    {
        public string Url = "", Page = "", Referer = "", Title = "", Agent = "";
        public string As = "mp4";            // mp4 | mp3
        public string Quality = "best";      // best or a height in pixels
        public string Kind = "";             // hls | dash | file | page
        public readonly List<WebCookie> Cookies = new List<WebCookie>();

        // the link yt-dlp gets: the page itself for "page" (players that hide their source), else the stream or file
        public string Target => Kind == "page" ? Page : Url;

        static bool Web(string u) => Uri.TryCreate(u ?? "", UriKind.Absolute, out var x) && (x.Scheme == "http" || x.Scheme == "https") && x.Host.Length > 0;
        static string Line(string s, int max)
        {
            string t = Regex.Replace(s ?? "", @"[\x00-\x1F\x7F]", " ").Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }

        // null with an error when the request can't be used; nothing in it ever becomes a yt-dlp option of its own
        public static WebGrab Parse(string body, out string error)
        {
            error = null;
            var o = MiniJson.ParseValue(body) as Dictionary<string, object>;
            if (o == null) { error = "Bad request."; return null; }
            string Str(string k) => o.TryGetValue(k, out var v) && v is string s ? s : "";
            var g = new WebGrab
            {
                Url = Str("url").Trim(), Page = Str("page").Trim(), Referer = Str("referer").Trim(),
                Title = Line(Str("title"), 200), Agent = Line(Str("agent"), 400),
                As = Str("as") == "mp3" ? "mp3" : "mp4", Kind = Str("kind").ToLowerInvariant(),
            };
            if (!new[] { "hls", "dash", "file", "page" }.Contains(g.Kind)) g.Kind = g.Url.Length > 0 ? "file" : "page";
            if (g.Kind == "page" && g.Page.Length == 0) g.Page = g.Url;
            if (!Web(g.Target)) { error = "That isn't a web link Pour can open."; return null; }
            if (g.Page.Length > 0 && !Web(g.Page)) g.Page = "";
            if (g.Referer.Length > 0 && !Web(g.Referer)) g.Referer = "";
            if (g.Referer.Length == 0 && g.Page.Length > 0) g.Referer = g.Page;
            g.Referer = Line(g.Referer, 2000);

            object q = o.TryGetValue("quality", out var qv) ? qv : null;
            string qs = q is string qq ? qq.Trim().ToLowerInvariant() : q != null ? Convert.ToString(q, CultureInfo.InvariantCulture) : "best";
            if (int.TryParse(qs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) && h >= 100 && h <= 4320) g.Quality = h.ToString(CultureInfo.InvariantCulture);
            else g.Quality = "best";

            if (o.TryGetValue("cookies", out var cv) && cv is List<object> list)
                foreach (var item in list.OfType<Dictionary<string, object>>().Take(300))
                {
                    var c = WebCookie.From(item);
                    if (c != null) g.Cookies.Add(c);
                }
            return g;
        }
    }

    // A browser cookie for the site the video lives on: kept in memory only, written to a temporary cookies.txt for the
    // one yt-dlp run and deleted when it ends. Never on the command line, never in a log.
    class WebCookie
    {
        public string Domain = "", Path = "/", Name = "", Value = "";
        public bool Secure, HostOnly;
        public long Expires;

        static bool Clean(string s, int max) => s.Length <= max && s.IndexOfAny(new[] { '\t', '\r', '\n', '\0' }) < 0;

        public static WebCookie From(Dictionary<string, object> o)
        {
            string Str(string k) => o.TryGetValue(k, out var v) && v is string s ? s : "";
            bool Bool(string k) => o.TryGetValue(k, out var v) && v is bool b && b;
            var c = new WebCookie { Domain = Str("d").Trim(), Path = Str("p"), Name = Str("n"), Value = Str("v"), Secure = Bool("s"), HostOnly = Bool("ho") };
            if (c.Path.Length == 0) c.Path = "/";
            if (o.TryGetValue("e", out var e) && e != null)
                try { c.Expires = Math.Max(0, (long)Convert.ToDouble(e, CultureInfo.InvariantCulture)); } catch { }
            if (c.Domain.Length == 0 || c.Name.Length == 0) return null;
            if (!Clean(c.Domain, 255) || !Clean(c.Path, 1024) || !Clean(c.Name, 256) || !Clean(c.Value, 8192)) return null;
            if (c.Domain.Contains(" ") || c.Name.StartsWith("#")) return null;
            return c;
        }
    }

    static class CookieJar
    {
        public const string Prefix = "Pour-ck-";

        // Netscape cookies.txt, the format yt-dlp reads with --cookies
        public static string Format(IEnumerable<WebCookie> cookies)
        {
            var sb = new StringBuilder("# Netscape HTTP Cookie File\n");
            foreach (var c in cookies)
            {
                string dom = c.HostOnly ? c.Domain.TrimStart('.') : (c.Domain.StartsWith(".") ? c.Domain : "." + c.Domain);
                sb.Append(dom).Append('\t').Append(c.HostOnly ? "FALSE" : "TRUE").Append('\t').Append(c.Path).Append('\t')
                  .Append(c.Secure ? "TRUE" : "FALSE").Append('\t').Append(c.Expires.ToString(CultureInfo.InvariantCulture)).Append('\t')
                  .Append(c.Name).Append('\t').Append(c.Value).Append('\n');
            }
            return sb.ToString();
        }

        // tests point this somewhere of their own
        internal static string Folder = Path.GetTempPath();

        public static string Write(IList<WebCookie> cookies)
        {
            if (cookies == null || cookies.Count == 0) return null;
            string f = Path.Combine(Folder, Prefix + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(f, Format(cookies), new UTF8Encoding(false));
            return f;
        }

        public static void Delete(string f)
        {
            if (string.IsNullOrEmpty(f)) return;
            try { if (Path.GetFileName(f).StartsWith(Prefix) && File.Exists(f)) File.Delete(f); } catch { }
        }

        // a run cut short by a crash or a shutdown: nothing of Pour's is running yet at start, so any such file is stale
        public static int Sweep()
        {
            int n = 0;
            try { foreach (var f in Directory.GetFiles(Folder, Prefix + "*.txt")) { try { File.Delete(f); n++; } catch { } } } catch { }
            return n;
        }
    }

    // The browser extension's door into Pour: 127.0.0.1 only, the pairing code on every request, web pages turned away.
    // Listens only while Settings > Browser extension is on. Same shape as Refill's LocalApi.
    sealed class WebDoor
    {
        readonly Func<Settings> settings;
        readonly Func<WebGrab, Job> add;
        TcpListener listener;
        int port;
        volatile bool stopped;

        public WebDoor(Func<Settings> s, Func<WebGrab, Job> addOnUi) { settings = s; add = addOnUi; }

        public bool Listening => listener != null;

        public void Restart()
        {
            var st = settings();
            bool want = st.WebExt && st.WebToken.Length > 0;
            if (listener != null && (!want || port != st.WebPort)) Stop();
            if (!want || listener != null) return;
            try
            {
                port = st.WebPort;
                stopped = false;
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                PourExtension.ShareCode(st);   // saved copies of the extension learn this port and code
                var l = listener;
                Task.Run(() => Loop(l));
            }
            catch (Exception ex) { Log.Crash(new Exception("browser door couldn't listen on port " + port + ": " + ex.Message)); listener = null; }
        }

        public void Stop()
        {
            stopped = true;
            try { listener?.Stop(); } catch { }
            listener = null;
        }

        async Task Loop(TcpListener l)
        {
            while (!stopped && ReferenceEquals(l, listener))
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; }
                catch { if (stopped || !ReferenceEquals(l, listener)) return; await Task.Delay(200).ConfigureAwait(false); continue; }
                _ = Task.Run(() => Serve(c));
            }
        }

        void Serve(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                    var s = c.GetStream();
                    WebHttp.Request req;
                    using (new Timer(_ => { try { c.Close(); } catch { } }, null, 15000, Timeout.Infinite)) req = WebHttp.Read(s);
                    if (req == null) return;
                    var (code, body, origin) = Handle(req, settings(), add);
                    WebHttp.Write(s, code, body, origin);
                }
                catch (Exception ex) { Log.Crash(new Exception("browser door: " + ex.Message)); }
            }
        }

        public static readonly string[] Qualities = { "best", "2160", "1440", "1080", "720", "480" };

        public static string Version
        {
            get { try { var v = typeof(WebDoor).Assembly.GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; } catch { return ""; } }
        }

        public static (int code, string body, string origin) Handle(WebHttp.Request r, Settings st, Func<WebGrab, Job> add)
        {
            string origin = r.Header("origin");
            bool fromExtension = origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase);
            string allow = fromExtension ? origin : null;
            string Err(string m) => MiniJson.Write(new Dictionary<string, object> { ["ok"] = false, ["error"] = m });

            // a web page's request carries its own Origin, and DNS tricks show up as a foreign Host: both are turned away
            if (origin.Length > 0 && !fromExtension) return (403, Err("Not allowed."), null);
            string host = r.Header("host").ToLowerInvariant();
            if (host.Length > 0 && !LocalHost(host)) return (403, Err("Not allowed."), null);
            if (r.Method == "OPTIONS") return (204, "", allow);
            if (!st.WebExt) return (403, Err("The browser extension is turned off in Pour's Settings."), allow);

            bool paired = SameToken(r.Header("x-pour-token"), st.WebToken);
            if (r.Path == "/ping")
            {
                var pong = new Dictionary<string, object> { ["app"] = "Pour", ["ok"] = true, ["paired"] = paired, ["version"] = Version };
                if (paired)
                {
                    pong["theme"] = Theme.ModeName(st.ThemeMode);
                    pong["accent"] = Theme.TryHex(st.Accent, out var ac) ? Theme.Hex(ac) : Theme.Hex(Theme.DefaultAccent);
                    pong["qualities"] = Qualities.Cast<object>().ToList();
                }
                return (200, MiniJson.Write(pong), allow);
            }
            if (!paired) return (401, Err("Wrong pairing code. Copy it again from Pour > Settings > Browser extension."), allow);

            if (r.Path == "/grab" && r.Method == "POST")
            {
                var g = WebGrab.Parse(r.Body, out string error);
                if (g == null) return (400, Err(error), allow);
                Job j;
                try { j = add(g); }
                catch (Exception ex) { Log.Crash(ex); return (200, Err("Pour couldn't take that one."), allow); }
                if (j == null) return (200, Err("Pour couldn't take that one."), allow);
                return (200, MiniJson.Write(new Dictionary<string, object>
                {
                    ["ok"] = true, ["id"] = j.Id, ["name"] = j.DisplayTitle,
                    ["note"] = j.Active ? (g.As == "mp3" ? "Pouring as MP3" : "Pouring") : "In Pour's list",
                }), allow);
            }
            return (404, Err("Not found."), allow);
        }

        public static bool LocalHost(string host)
        {
            string h = (host ?? "").Trim().ToLowerInvariant();
            int colon = h.LastIndexOf(':');
            if (colon > 0 && h.IndexOf(']') < colon && h.Substring(colon + 1).All(char.IsDigit)) h = h.Substring(0, colon);
            return h == "127.0.0.1" || h == "localhost" || h == "[::1]";
        }

        public static bool SameToken(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        public static string NewToken()
        {
            var b = new byte[18];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }
    }

    // just enough HTTP/1.1 for one request per connection
    static class WebHttp
    {
        public class Request
        {
            public string Method = "", Path = "", Body = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Header(string n) => Headers.TryGetValue(n, out var v) ? v : "";
        }

        public static Request Read(Stream s)
        {
            var head = new MemoryStream();
            int b, state = 0;
            while (state < 4 && (b = s.ReadByte()) >= 0)
            {
                head.WriteByte((byte)b);
                if (head.Length > 32768) return null;
                state = (b == '\r' && (state == 0 || state == 2)) ? state + 1 : (b == '\n' && (state == 1 || state == 3)) ? state + 1 : 0;
            }
            if (state < 4) return null;
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var r = new Request { Method = first[0].ToUpperInvariant(), Path = first[1].Split('?')[0] };
            foreach (var line in lines.Skip(1))
            {
                int c = line.IndexOf(':');
                if (c > 0) r.Headers[line.Substring(0, c).Trim()] = line.Substring(c + 1).Trim();
            }
            if (int.TryParse(r.Header("content-length"), out int len) && len > 0)
            {
                if (len > 2 * 1024 * 1024) return null;
                var buf = new byte[len];
                int got = 0;
                while (got < len) { int n = s.Read(buf, got, len - got); if (n <= 0) break; got += n; }
                r.Body = Encoding.UTF8.GetString(buf, 0, got);
            }
            return r;
        }

        public static void Write(Stream s, int code, string body, string allowOrigin)
        {
            string reason = code == 200 ? "OK" : code == 204 ? "No Content" : code == 400 ? "Bad Request" : code == 401 ? "Unauthorized" : code == 403 ? "Forbidden" : "Not Found";
            var bytes = Encoding.UTF8.GetBytes(body ?? "");
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\n");
            if (allowOrigin != null)
                sb.Append("Access-Control-Allow-Origin: ").Append(allowOrigin).Append("\r\nAccess-Control-Allow-Headers: content-type, x-pour-token\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nVary: Origin\r\n");
            sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n\r\n");
            var h = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(h, 0, h.Length);
            s.Write(bytes, 0, bytes.Length);
            s.Flush();
        }
    }

    // Settings > Get the extension: the shared Refill & Pour extension (built into Pour.exe), written out already paired with
    // both apps. Its source lives in Refill's repo (extension/); Pour carries a copy.
    static class PourExtension
    {
        // tests move these
        internal static string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string Folder => Path.Combine(AppData, "Pour", "extension");
        static string RefillFolder => Path.Combine(AppData, "Refill", "extension");

        // Refill's port and pairing code from its settings.ini, so one install talks to both apps
        public static void ReadRefill(out int port, out string token)
        {
            port = 17345; token = "";
            try
            {
                string f = Path.Combine(AppData, "Refill", "settings.ini");
                if (!File.Exists(f)) return;
                bool on = true;
                foreach (var raw in File.ReadAllLines(f))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim().TrimStart('\uFEFF').ToLowerInvariant(), v = raw.Substring(eq + 1).Trim();
                    if (k == "dlport" && int.TryParse(v, out int p) && p > 1024 && p < 65536) port = p;
                    else if (k == "dltoken") token = v;
                    else if (k == "dlbrowser") on = v != "0";
                }
                if (!on) token = "";
            }
            catch { token = ""; }
        }

        public static string Export(Settings st, out string dir)
        {
            dir = Folder;
            try
            {
                Directory.CreateDirectory(dir);
                var asm = typeof(PourExtension).Assembly;
                int n = 0;
                foreach (var res in asm.GetManifestResourceNames().Where(r => r.StartsWith("ext/")))
                {
                    string rel = res.Substring(4).Replace('\\', '/');
                    if (rel.Contains("..") || rel == "config.json") continue;
                    string to = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (var s = asm.GetManifestResourceStream(res))
                    using (var f = File.Create(to)) s.CopyTo(f);
                    n++;
                }
                if (n == 0) return "This copy of Pour was built without the extension.";
                string cf = Path.Combine(dir, "config.json");
                var cfg = Load(cf) ?? new Dictionary<string, object>();
                ReadRefill(out int rp, out string rt);
                cfg["port"] = rp;
                if (rt.Length > 0 || !cfg.ContainsKey("token")) cfg["token"] = rt;
                cfg["pourPort"] = st.WebPort;
                cfg["pourToken"] = st.WebExt ? st.WebToken : "";
                File.WriteAllText(cf, MiniJson.Write(cfg), new UTF8Encoding(false));
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Pour's door opened (or moved): every saved copy of the extension, Pour's and Refill's, gets Pour's port and code.
        // Only the pour fields change; Refill's own pairing in that file is left alone. Returns how many files changed.
        public static int ShareCode(Settings st)
        {
            int n = 0;
            foreach (var d in new[] { Folder, RefillFolder })
            {
                try
                {
                    string cf = Path.Combine(d, "config.json");
                    var cfg = Load(cf);
                    if (cfg == null) continue;
                    string tok = st.WebExt ? st.WebToken : "";
                    int oldPort = cfg.TryGetValue("pourPort", out var op) ? SafeInt(op) : 0;
                    string oldTok = cfg.TryGetValue("pourToken", out var ot) ? ot as string ?? "" : "";
                    if (oldPort == st.WebPort && oldTok == tok) continue;
                    cfg["pourPort"] = st.WebPort; cfg["pourToken"] = tok;
                    File.WriteAllText(cf, MiniJson.Write(cfg), new UTF8Encoding(false));
                    n++;
                }
                catch { }
            }
            return n;
        }

        static int SafeInt(object o) { try { return Convert.ToInt32(o, CultureInfo.InvariantCulture); } catch { return 0; } }

        static Dictionary<string, object> Load(string f)
        {
            try { return File.Exists(f) ? MiniJson.ParseValue(File.ReadAllText(f)) as Dictionary<string, object> : null; } catch { return null; }
        }
    }
}
