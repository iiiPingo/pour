using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pour
{
    // ---------------------------------------------------------------- native
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string msg);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public static readonly int WM_SHOWPOUR = Msg("Pour.ShowPanel.v1");
        public static readonly int WM_EXITPOUR = Msg("Pour.Exit.v1");   // "Pour.exe --exit" (Minibar's Stop / updates)
        // Minibar's "Apply theme to all apps": it writes theme= and accent= into settings.ini, then broadcasts this
        public static readonly int WM_MBTHEME = Msg("Minibar.Theme.v1");
        // 0 when Windows can't give one (or off Windows, in the tests): every check below also tests != 0
        static int Msg(string name) { try { return RegisterWindowMessage(name); } catch { return 0; } }
    }

    // ---------------------------------------------------------------- settings
    class Settings
    {
        public string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Pour");
        public bool Mp3 = false;
        public bool Gif = false;          // never on together with Mp3
        public string GifFrom = "0:00", GifTo = "0:10";
        public string Quality = "1080";   // best | 1440 | 1080 | 720
        public bool Playlist = false;
        public bool WatchClipboard = true;
        public bool EmbedExtras = true;
        public bool AutoUpdate = true;
        public int Parallel = 2;
        public ThemeMode ThemeMode = ThemeMode.Dark;
        public bool Oled
        {
            get => ThemeMode == ThemeMode.Oled;
            set => ThemeMode = value ? ThemeMode.Oled : ThemeMode.Dark;
        }
        public string Accent = Theme.Hex(Theme.DefaultAccent);
        public Color AccentColor => Theme.TryHex(Accent, out var c) ? c : Theme.DefaultAccent;

        // osu! Mode (off by default)
        public bool OsuMode = false;
        public bool NavExpanded = false;  // Win11 collapsible sidebar (collapsed icon rail by default)
        public bool KeepOnTop = false;    // the pin button: the window stays when you click away (missing or bad value = off)
        public int Zoom = 100;            // Settings > Zoom (Ctrl + wheel): 80 to 150 percent on top of the screen's own scale
        public bool Smooth = true;        // Settings > Smooth: off makes the sidebar and scrolling jump instead of glide
        // Settings > Browser extension (off by default): the shared Refill & Pour extension hands videos to Pour on this port
        public bool WebExt = false;
        public int WebPort = 17346;
        public string WebToken = "";      // made the first time the switch is turned on, then kept
        public static readonly int[] ZoomSteps = { 80, 90, 100, 110, 125, 150 };
        public static int ClampZoom(int z) => Math.Max(ZoomSteps[0], Math.Min(ZoomSteps[ZoomSteps.Length - 1], z));
        internal string SaveTo = null;    // tests only: Save() writes here instead of the real settings file
        public int WindowX = int.MinValue;
        public int WindowY = int.MinValue;
        public bool HasWindowPos => WindowX != int.MinValue && WindowY != int.MinValue;
        public string OsuSource = "";       // "" (auto) | stable | lazer | both
        public string OsuStableDir = "";
        public string OsuLazerDir = "";
        public string OsuSkin = "Default";
        public string OsuQuality = "1080p60"; // 1080p60 | 720p60 | compact
        public int OsuDim = 85;
        public bool OsuPp = true;
        public bool OsuHitError = true;
        public bool OsuStoryboard = false;
        public bool OsuCleanPlay = false;
        public int OsuVolume = 80;
        public string OsuView = "download";  // download | render | convert | beatsnap
        public bool BeatSnap;                // the optional BeatSnap add-on inside osu! Mode, once installed
        public bool CvInPlace = false;       // Convert: change the skin itself (backed up first) instead of making a copy
        public bool CvStable = true;         // Convert output: osu! stable Skins folder
        public bool CvOsk = false;           // Convert output: .osk file
        public string OsuTarget = "auto";    // auto | lazer | stable | both
        public bool OsuMapVideo = false;
        public bool OsuLaunch = false;       // start lazer to import (off: wait until it is opened)
        public string OsuLazerApp = "";      // custom lazer install folder (OsuLazerDir is its data folder)

        public DateTime LastUpdate = DateTime.MinValue;
        public bool FirstRun;

        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour");
        internal static string FilePathOverride { get; set; }   // tests only: redirects all Settings.Load() / Save() away from %APPDATA%\Pour
        internal static string FilePath => FilePathOverride ?? Path.Combine(Dir, "settings.ini");

        public static Settings Load() => Load(FilePath);

        public static Settings Load(string path)
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(path)) { s.FirstRun = true; return s; }
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "folder": if (v.Length > 0) s.Folder = v; break;
                        case "mp3": s.Mp3 = v == "1"; break;
                        case "gif": s.Gif = v == "1"; break;
                        case "giffrom": if (Fmt.Seconds(v) >= 0) s.GifFrom = v; break;
                        case "gifto": if (Fmt.Seconds(v) >= 0) s.GifTo = v; break;
                        case "quality": if (new[] { "best", "1440", "1080", "720" }.Contains(v)) s.Quality = v; break;
                        case "playlist": s.Playlist = v == "1"; break;
                        case "clipboard": s.WatchClipboard = v == "1"; break;
                        case "extras": s.EmbedExtras = v == "1"; break;
                        case "autoupdate": s.AutoUpdate = v == "1"; break;
                        case "parallel": if (int.TryParse(v, out int p) && p >= 1 && p <= 4) s.Parallel = p; break;
                        case "theme": s.ThemeMode = Theme.ParseMode(v); break;
                        case "accent": if (Theme.TryHex(v, out var ac)) s.Accent = Theme.Hex(ac); break;
                        case "osumode": s.OsuMode = v == "1"; break;
                        case "navexpanded": s.NavExpanded = v == "1"; break;
                        case "winx": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wx)) s.WindowX = wx; break;
                        case "winy": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wy)) s.WindowY = wy; break;
                        case "osusource": if (new[] { "stable", "lazer", "both" }.Contains(v.ToLowerInvariant())) s.OsuSource = v.ToLowerInvariant(); break;
                        case "osustabledir": s.OsuStableDir = v; break;
                        case "osulazerdir": s.OsuLazerDir = v; break;
                        case "osuskin": if (v.Length > 0) s.OsuSkin = v; break;
                        case "osuquality": if (new[] { "1080p60", "720p60", "compact" }.Contains(v.ToLowerInvariant())) s.OsuQuality = v.ToLowerInvariant(); break;
                        case "osudim": if (int.TryParse(v, out int dim)) s.OsuDim = Math.Max(0, Math.Min(100, dim)); break;
                        case "osupp": s.OsuPp = v == "1"; break;
                        case "osuhiterror": s.OsuHitError = v == "1"; break;
                        case "osustoryboard": s.OsuStoryboard = v == "1"; break;
                        case "osucleanplay": s.OsuCleanPlay = v == "1"; break;
                        case "osuvolume": if (int.TryParse(v, out int vol)) s.OsuVolume = Math.Max(0, Math.Min(100, vol)); break;
                        case "osuview": if (v == "download" || v == "render" || v == "convert" || v == "beatsnap") s.OsuView = v; break;
                        case "beatsnap": s.BeatSnap = v == "1"; break;
                        case "cvmode": s.CvInPlace = v == "inplace"; break;
                        case "cvstable": s.CvStable = v != "0"; break;
                        case "cvosk": s.CvOsk = v == "1"; break;
                        case "osutarget": if (new[] { "auto", "lazer", "stable", "both" }.Contains(v)) s.OsuTarget = v; break;
                        case "osumapvideo": s.OsuMapVideo = v == "1"; break;
                        case "osulazerapp": s.OsuLazerApp = v; break;
                        case "osulaunch": s.OsuLaunch = v == "1"; break;
                        case "keepontop": s.KeepOnTop = v == "1"; break;
                        case "zoom": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int z)) s.Zoom = ClampZoom(z); break;
                        case "smooth": s.Smooth = v != "0"; break;
                        case "webext": s.WebExt = v == "1"; break;
                        case "webport": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wp) && wp > 1024 && wp < 65536) s.WebPort = wp; break;
                        case "webtoken": if (System.Text.RegularExpressions.Regex.IsMatch(v, "^[A-Za-z0-9_-]{16,128}$")) s.WebToken = v; break;
                        case "lastupdate": if (long.TryParse(v, out long t)) s.LastUpdate = new DateTime(t); break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save() => Save(SaveTo ?? FilePath);

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, string.Join("\r\n", new[]
                {
                    "folder=" + Folder, "mp3=" + B(Mp3), "quality=" + Quality, "playlist=" + B(Playlist),
                    "clipboard=" + B(WatchClipboard), "extras=" + B(EmbedExtras), "autoupdate=" + B(AutoUpdate),
                    "parallel=" + Parallel, "lastupdate=" + LastUpdate.Ticks,
                    "gif=" + B(Gif), "giffrom=" + GifFrom, "gifto=" + GifTo,
                    "theme=" + Theme.ModeName(ThemeMode), "accent=" + Accent,
                    "osumode=" + B(OsuMode), "navexpanded=" + B(NavExpanded),
                    "winx=" + (HasWindowPos ? WindowX.ToString(CultureInfo.InvariantCulture) : ""),
                    "winy=" + (HasWindowPos ? WindowY.ToString(CultureInfo.InvariantCulture) : ""),
                    "osusource=" + OsuSource,
                    "osustabledir=" + OsuStableDir, "osulazerdir=" + OsuLazerDir,
                    "osuskin=" + OsuSkin, "osuquality=" + OsuQuality,
                    "osudim=" + OsuDim, "osupp=" + B(OsuPp), "osuhiterror=" + B(OsuHitError),
                    "osustoryboard=" + B(OsuStoryboard), "osucleanplay=" + B(OsuCleanPlay), "osuvolume=" + OsuVolume,
                    "osuview=" + OsuView, "osutarget=" + OsuTarget, "osumapvideo=" + B(OsuMapVideo), "osulazerapp=" + OsuLazerApp, "osulaunch=" + B(OsuLaunch),
                    "keepontop=" + B(KeepOnTop), "beatsnap=" + B(BeatSnap),
                    "zoom=" + Zoom.ToString(CultureInfo.InvariantCulture), "smooth=" + B(Smooth),
                    "cvmode=" + (CvInPlace ? "inplace" : "copy"), "cvstable=" + B(CvStable), "cvosk=" + B(CvOsk),
                    "webext=" + B(WebExt), "webport=" + WebPort.ToString(CultureInfo.InvariantCulture), "webtoken=" + WebToken
                }), Encoding.UTF8);
            }
            catch { }
        }
        static string B(bool b) => b ? "1" : "0";

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool StartWithWindows
        {
            get { try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue("Pour") != null; } catch { return false; } }
            set
            {
                try
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue("Pour", "\"" + Application.ExecutablePath + "\" --tray");
                        else k.DeleteValue("Pour", false);
                    }
                }
                catch { }
            }
        }

        // the app was moved or renamed: point Start with Windows at this copy, only if the old path is gone
        public static void RepairRunPath()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (!(k?.GetValue("Pour") is string v) || v.Length == 0) return;
                    string old = v[0] == '"' ? v.Substring(1, v.IndexOf('"', 1) - 1) : v.Split(' ')[0];
                    if (!File.Exists(old)) k.SetValue("Pour", "\"" + Application.ExecutablePath + "\" --tray");
                }
            }
            catch { }
        }

        public string FormatLabel(bool mp3, string quality) => Gif ? "GIF" : mp3 ? "MP3" : "MP4 · " + QualityLabel(quality);
        public static string QualityLabel(string q) => q == "best" ? "Best" : q == "1440" ? "2K" : q + "p";
    }

    // ---------------------------------------------------------------- tools (yt-dlp + ffmpeg)
    static class Tools
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "bin");
        public static string YtDlp => Path.Combine(Dir, "yt-dlp.exe");
        public static string FfmpegDir = Dir;
        static string BundledFfmpeg => Path.Combine(Dir, "ffmpeg.exe");

        const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        const string FfmpegUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

        static string FindFfmpegOnPath()
        {
            try
            {
                foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    var dir = d.Trim().Trim('"');
                    if (File.Exists(Path.Combine(dir, "ffmpeg.exe")) && File.Exists(Path.Combine(dir, "ffprobe.exe"))) return dir;
                }
            }
            catch { }
            return null;
        }

        public static bool Ready => File.Exists(YtDlp) && File.Exists(Path.Combine(FfmpegDir, "ffmpeg.exe"));
        public static bool FfmpegReady => File.Exists(Path.Combine(FfmpegDir, "ffmpeg.exe"));

        public static async Task EnsureFfmpegAsync(Action<string> status)
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(BundledFfmpeg))
            {
                var onPath = FindFfmpegOnPath();
                if (onPath != null) { FfmpegDir = onPath; return; }
                string zip = Path.Combine(Dir, "ffmpeg.zip");
                await Download(FfmpegUrl, zip, p => status("Getting ffmpeg " + p));
                status("Unpacking ffmpeg…");
                await Task.Run(() => Unzip(zip));
                if (!File.Exists(BundledFfmpeg)) throw new Exception("couldn't unpack ffmpeg");
            }
            FfmpegDir = Dir;
        }

        public static async Task EnsureAsync(Action<string> status)
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(YtDlp))
            {
                await Download(YtDlpUrl, YtDlp, p => status("Setting up · getting yt-dlp " + p));
            }
            if (!File.Exists(BundledFfmpeg))
            {
                var onPath = FindFfmpegOnPath();
                if (onPath != null) { FfmpegDir = onPath; return; }
                string zip = Path.Combine(Dir, "ffmpeg.zip");
                await Download(FfmpegUrl, zip, p => status("Setting up · getting ffmpeg " + p));
                status("Setting up · unpacking ffmpeg");
                await Task.Run(() => Unzip(zip));
                if (!File.Exists(BundledFfmpeg)) throw new Exception("couldn't unpack ffmpeg");
            }
            FfmpegDir = Dir;
        }

        static void Run(string exe, string args, int timeoutMs)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir }))
                if (!p.WaitForExit(timeoutMs)) try { p.Kill(); } catch { }
        }

        static void Unzip(string zip)
        {
            string tmp = Path.Combine(Dir, "ffmpeg_unpack");
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
                if (File.Exists(tar)) Run(tar, "-xf \"" + zip + "\" -C \"" + tmp + "\"", 300000);
                if (!Directory.EnumerateFiles(tmp, "ffmpeg.exe", SearchOption.AllDirectories).Any())
                    Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath '" + zip + "' -DestinationPath '" + tmp + "' -Force\"", 300000);
                foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
                {
                    var src = Directory.EnumerateFiles(tmp, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (src == null) continue;
                    string dst = Path.Combine(Dir, name);
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(src, dst);
                }
            }
            finally
            {
                try { Directory.Delete(tmp, true); } catch { }
                try { File.Delete(zip); } catch { }
            }
        }

        static async Task Download(string url, string dest, Action<string> progress)
        {
            string tmp = dest + ".part";
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Pour/1.0";
                wc.DownloadProgressChanged += (s, e) =>
                {
                    if (e.TotalBytesToReceive > 0) progress(e.ProgressPercentage + "%");
                    else progress(Fmt.Size(e.BytesReceived));
                };
                await wc.DownloadFileTaskAsync(new Uri(url), tmp);
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }

        // runs "yt-dlp -U"; returns a short human message
        public static Task<string> UpdateYtDlpAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo(YtDlp, "-U --no-colors")
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                    };
                    using (var p = Process.Start(psi))
                    {
                        var outTask = p.StandardOutput.ReadToEndAsync();
                        var errTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } return "Update timed out"; }
                        string all = outTask.Result + "\n" + errTask.Result;
                        if (all.Contains("is up to date")) return "yt-dlp is up to date";
                        var m = Regex.Match(all, @"Updated yt-dlp to\s+(\S+)");
                        if (m.Success) return "yt-dlp updated to " + m.Groups[1].Value.Trim();
                        return p.ExitCode == 0 ? "yt-dlp checked for updates" : "yt-dlp update failed";
                    }
                }
                catch (Exception ex) { return "Update failed: " + ex.Message; }
            });
        }
    }

    static class Fmt
    {
        public static string Size(double b)
        {
            if (double.IsNaN(b) || b < 0) return "";
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return (i >= 2 ? b.ToString("0.0", CultureInfo.InvariantCulture) : b.ToString("0", CultureInfo.InvariantCulture)) + " " + u[i];
        }
        public static string Speed(double bps) => double.IsNaN(bps) || bps <= 0 ? "" : Size(bps) + "/s";
        public static string Eta(double sec)
        {
            if (double.IsNaN(sec) || sec < 0 || sec > 360000) return "";
            var t = TimeSpan.FromSeconds(Math.Round(sec));
            return (t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") : t.Minutes.ToString()) + ":" + t.Seconds.ToString("00") + " left";
        }
        public static double Num(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "NA" || s == "None") return double.NaN;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
        }
        public static string ShortUrl(string url)
        {
            try
            {
                var u = new Uri(url);
                string host = u.Host.StartsWith("www.") ? u.Host.Substring(4) : u.Host;
                string rest = u.PathAndQuery.Length > 40 ? u.PathAndQuery.Substring(0, 40) + "…" : u.PathAndQuery;
                return host + rest;
            }
            catch { return url; }
        }

        public const int MaxGifSeconds = 60;

        // "83", "1:23" or "1:02:03" in seconds; -1 when it isn't a time
        public static int Seconds(string text)
        {
            var p = (text ?? "").Trim().Split(':');
            if (p.Length > 3) return -1;
            long total = 0;
            for (int i = 0; i < p.Length; i++)
            {
                if (p[i].Length == 0 || p[i].Length > 6 || !p[i].All(c => c >= '0' && c <= '9')) return -1;
                int n = int.Parse(p[i], CultureInfo.InvariantCulture);
                if (i > 0 && n > 59) return -1;
                total = total * 60 + n;
            }
            return total > int.MaxValue ? -1 : (int)total;
        }

        public static string Clock(int sec)
        {
            var t = TimeSpan.FromSeconds(sec);
            return (t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") : t.Minutes.ToString()) + ":" + t.Seconds.ToString("00");
        }

        // a usable GIF range: To after From, and no longer than the limit
        public static bool GifRange(string from, string to, out int a, out int b)
        {
            a = Seconds(from); b = Seconds(to);
            return a >= 0 && b > a && b - a <= MaxGifSeconds;
        }

        static readonly Regex UrlRx = new Regex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase);

        // a link pasted from a sentence often carries the sentence's punctuation
        static string CleanUrl(string u) => u.TrimEnd('.', ',', ';', '!', '?');

        // strict: the text must be nothing but links (used for the clipboard watcher)
        public static List<string> OnlyUrls(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 8000) return list;
            if (UrlRx.Replace(text, "").Trim().Length > 0) return list;
            foreach (Match m in UrlRx.Matches(text)) { string u = CleanUrl(m.Value); if (!list.Contains(u)) list.Add(u); }
            return list;
        }

        // loose: anything that looks like a link inside the text
        public static List<string> AnyUrls(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            foreach (Match m in UrlRx.Matches(text)) { string u = CleanUrl(m.Value); if (!list.Contains(u)) list.Add(u); }
            if (list.Count == 0)
            {
                string t = text.Trim();
                if (!t.Contains(" ") && t.Contains(".") && t.Length > 4) list.Add("https://" + t);
            }
            return list;
        }
    }

    // ---------------------------------------------------------------- jobs
    enum JobState { Queued, Running, Done, Failed, Canceled }

    class Job
    {
        static int nextId = 1;
        public readonly int Id = nextId++;
        public string Url;
        public bool Mp3;
        public bool Gif;
        public int ClipFrom, ClipTo;     // GIF range in seconds
        public string TempDir;           // GIF only: the clip is cut here, so it can't collide with a real download
        public string Quality;
        public bool Playlist;
        public string Title;
        public JobState State = JobState.Queued;
        public double Progress;          // 0..1 or -1 when unknown
        public string Phase = "";        // Video / Audio / Finishing
        public double Speed = double.NaN, Eta = double.NaN, Total = double.NaN;
        public string Error;
        public string FilePath;
        public readonly List<string> FilePaths = new List<string>();
        public int Index, Count, FilesDone;
        public Process Proc;
        public bool CancelRequested, RemoveAfter;
        public bool OpenWhenDone;        // "Pour & open" on one link
        public int OpenGroup;            // "Pour & open" on several links: the folder opens once when all are finished
        public OsuLink Osu;              // set for osu! beatmap and skin links: no yt-dlp involved
        public CancellationTokenSource Cts;
        public string Note;              // osu!: where it went
        public string HeldPath;          // osu!: downloaded, waiting for the game to be opened
        // from the browser extension: the page it played on, the browser's own name and its sign-in cookies for that site
        public bool FromBrowser;
        public string Kind = "";         // hls | dash | file | page
        public string Referer, Agent;
        public List<WebCookie> Cookies;  // memory only; written to CookieFile for one run
        public string CookieFile;
        public bool Waiting => HeldPath != null && State == JobState.Done;
        public bool Finished => !Active && !Waiting;

        public bool IsOsu => Osu != null;
        public bool NeedsBrowser => Osu != null && (Osu.Kind == OsuKind.Browser || (Osu.Kind == OsuKind.Skin && State == JobState.Failed));
        public string OsuLabel => Osu == null ? null : Osu.Kind == OsuKind.Map ? "osu! beatmap" : "osu! skin";

        // a playlist result opens its folder; a single video or song opens itself
        public bool OpensFolder => FilesDone > 1 || (Playlist && Count > 1);
        public string ResultFolder
        {
            get { try { return string.IsNullOrEmpty(FilePath) ? null : Path.GetDirectoryName(FilePath); } catch { return null; } }
        }

        // resolves real file/folder paths on disk for Copy and drag-and-drop
        public static List<string> FileDropPaths(Job j)
        {
            var result = new List<string>();
            if (j == null || j.State != JobState.Done || j.Waiting) return result;
            try
            {
                if (j.FilePaths.Count > 0)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in j.FilePaths)
                    {
                        if (string.IsNullOrEmpty(p) || !seen.Add(p)) continue;
                        if (File.Exists(p) || Directory.Exists(p)) result.Add(p);
                    }
                    return result;
                }
                if (string.IsNullOrEmpty(j.FilePath)) return result;
                if (j.OpensFolder)
                {
                    string dir = j.ResultFolder;
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) result.Add(dir);
                    else if (File.Exists(j.FilePath)) result.Add(j.FilePath);
                }
                else if (File.Exists(j.FilePath))
                {
                    result.Add(j.FilePath);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return result;
        }

        public string DisplayTitle => !string.IsNullOrEmpty(Title) ? Title : Fmt.ShortUrl(Url);
        public bool Active => State == JobState.Queued || State == JobState.Running;
    }

    class Downloader
    {
        public readonly List<Job> Jobs = new List<Job>();   // newest first
        public event Action Changed;
        public event Action<Job> Finished;
        readonly SynchronizationContext ui;
        readonly Settings s;
        public bool ToolsReady;
        // swapped out by the tests, which never go online
        internal Func<OsuLink, OsuGetOptions, Action<string, double>, Action<string>, CancellationToken, Task<OsuGetResult>> RunOsu =
            (link, options, progress, title, ct) => OsuGet.RunAsync(link, options, progress, title, ct);

        public Downloader(Settings settings)
        {
            s = settings;
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        }

        void Post(Action a) => ui.Post(_ => { try { a(); } catch (Exception ex) { Log.Crash(ex); } }, null);
        void Raise() => Changed?.Invoke();

        public bool HasActive(string url) => Jobs.Any(j => j.Active && j.Url == url);

        public Job Add(string url, bool openWhenDone = false, int openGroup = 0)
        {
            var osu = OsuLink.Parse(url);
            if (osu.Kind != OsuKind.None) return AddOsuJob(osu);
            var running = Jobs.FirstOrDefault(x => x.Active && x.Url == url);
            if (running != null)
            {
                // already pouring: "Pour & open" still applies to it
                if (openWhenDone || openGroup > 0) { running.OpenWhenDone = openWhenDone; running.OpenGroup = openGroup; Raise(); }
                return null;
            }
            var j = new Job { Url = url, Mp3 = s.Mp3 && !s.Gif, Gif = s.Gif, Quality = s.Quality, Playlist = s.Playlist && !s.Gif, OpenWhenDone = openWhenDone, OpenGroup = openGroup };
            if (j.Gif)
            {
                // links from the clipboard or a drop skip the panel's check, so a bad range falls back to the first 10 seconds
                if (!Fmt.GifRange(s.GifFrom, s.GifTo, out int from, out int to)) { from = 0; to = 10; }
                j.ClipFrom = from; j.ClipTo = to;
            }
            Jobs.Insert(0, j);
            Pump();
            return j;
        }

        // from the browser extension: one video, its own MP4/MP3 and quality, signed in as the browser is
        public Job AddWeb(WebGrab g)
        {
            string url = g.Target;
            var running = Jobs.FirstOrDefault(x => x.Active && x.Url == url);
            if (running != null) return running;
            var j = new Job
            {
                Url = url, Mp3 = g.As == "mp3", Quality = g.Quality, Playlist = false, FromBrowser = true, Kind = g.Kind,
                Title = g.Title.Length > 0 ? g.Title : null, Referer = g.Referer.Length > 0 ? g.Referer : null,
                Agent = g.Agent.Length > 0 ? g.Agent : null, Cookies = g.Cookies.Count > 0 ? new List<WebCookie>(g.Cookies) : null,
            };
            Jobs.Insert(0, j);
            Pump();
            Raise();
            return j;
        }

        // from the osu! Download view: anything that isn't a map is meant to be a skin
        public Job AddOsu(string url)
        {
            var osu = OsuLink.Parse(url, true);
            return osu.Kind == OsuKind.None ? null : AddOsuJob(osu);
        }

        Job AddOsuJob(OsuLink osu)
        {
            if (HasActive(osu.Url) || Jobs.Any(x => x.Waiting && x.Url == osu.Url)) return null;
            var j = new Job { Url = osu.Url, Osu = osu };
            Jobs.Insert(0, j);
            if (osu.Kind == OsuKind.Browser)
            {
                // nothing to download: the row only offers the browser
                string name = OsuLink.BrowserHostName(osu.Host);
                j.State = JobState.Failed;
                j.Error = name != null ? name + " links have to be downloaded in the browser" : "This site has to be downloaded in the browser";
                Raise();
                Finished?.Invoke(j);
                return j;
            }
            Pump();
            return j;
        }

        int lastGroup;

        // one link opens when done; several links open the download folder once, after the last one
        public void AddAndOpen(IList<string> urls)
        {
            if (urls.Count == 1) { Add(urls[0], true); return; }
            int group = ++lastGroup;
            foreach (var u in urls) Add(u, false, group);
        }

        // returns true when a "Pour & open" batch just finished with at least one file
        public bool SettleOpenGroups()
        {
            bool open = false;
            foreach (var g in Jobs.Where(x => x.OpenGroup > 0).GroupBy(x => x.OpenGroup).ToList())
            {
                if (g.Any(x => x.Active)) continue;
                if (g.Any(x => x.State == JobState.Done)) open = true;
                foreach (var x in g) x.OpenGroup = 0;
            }
            return open;
        }

        public void Pump()
        {
            int running = Jobs.Count(j => j.State == JobState.Running);
            for (int i = Jobs.Count - 1; i >= 0 && running < s.Parallel; i--)
            {
                // osu! downloads don't wait for yt-dlp and ffmpeg
                if (i < Jobs.Count && Jobs[i].State == JobState.Queued && (ToolsReady || Jobs[i].IsOsu)) { Start(Jobs[i]); running++; }
            }
            Raise();
        }

        public void Cancel(Job j)
        {
            if (j.State == JobState.Queued) { j.State = JobState.Canceled; Raise(); return; }
            if (j.State != JobState.Running) return;
            j.CancelRequested = true;
            if (j.IsOsu) { j.Cts?.Cancel(); Raise(); return; }
            var proc = j.Proc;
            Task.Run(() => KillTree(proc));     // taskkill can take seconds: never on the UI thread
            Raise();
        }

        public void Retry(Job j)
        {
            if (j.Active || (j.Osu != null && j.Osu.Kind == OsuKind.Browser)) return;
            DropHeld(j);
            j.State = JobState.Queued; j.Error = null; j.Progress = 0; j.Phase = ""; j.CancelRequested = false;
            j.Speed = j.Eta = double.NaN;
            Pump();
        }

        public void Remove(Job j)
        {
            if (j.State == JobState.Running) { j.RemoveAfter = true; Cancel(j); return; }
            DropHeld(j);
            Jobs.Remove(j);
            Raise();
        }

        public void ClearFinished()
        {
            Jobs.RemoveAll(j => j.Finished);
            Raise();
        }

        static void DropHeld(Job j)
        {
            if (j.HeldPath == null) return;
            OsuGet.Discard(j.HeldPath);
            j.HeldPath = null;
        }

        // files still waiting from last time get their rows back
        public void RestoreWaiting()
        {
            foreach (var held in OsuGet.Waiting())
            {
                if (Jobs.Any(j => j.HeldPath == held)) continue;
                string url = OsuGet.LinkOf(held);
                bool skin = held.EndsWith(".osk", StringComparison.OrdinalIgnoreCase);
                var link = OsuLink.Parse(url, skin);
                if (link.Kind == OsuKind.None || link.Kind == OsuKind.Browser) link = new OsuLink { Kind = skin ? OsuKind.Skin : OsuKind.Map, Url = url };
                Jobs.Add(new Job
                {
                    Url = url, Osu = link, State = JobState.Done, Progress = 1, HeldPath = held, Note = "Waiting for you to open osu!",
                    Title = skin ? Path.GetFileNameWithoutExtension(held) : Regex.Replace(OsuGet.TitleFromFileName(held, link.SetId) ?? Path.GetFileNameWithoutExtension(held), @"^\d+\s+", "")
                });
            }
            Raise();
        }

        public void Delivered(IEnumerable<OsuDelivered> sent)
        {
            foreach (var d in sent)
                foreach (var j in Jobs.Where(x => x.HeldPath == d.HeldPath).ToList()) { j.HeldPath = null; j.Note = d.Note; }
            Raise();
        }

        public void KillAll()
        {
            foreach (var j in Jobs.Where(j => j.State == JobState.Running)) { j.CancelRequested = true; j.Cts?.Cancel(); KillTree(j.Proc); CookieJar.Delete(j.CookieFile); }
        }

        public static void KillTree(Process p)
        {
            try
            {
                if (p == null || p.HasExited) return;
                using (var k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { CreateNoWindow = true, UseShellExecute = false }))
                    k?.WaitForExit(3000);
            }
            catch { }
        }

        static string Q(string a)
        {
            // quote one argument for the Windows command line
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // a title made safe as a file name and as a yt-dlp output template (% doubled); null when nothing is left
        internal static string SafeName(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var sb = new StringBuilder();
            foreach (char c in title.Trim())
            {
                if (c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0) sb.Append(' ');
                else sb.Append(c);
            }
            string t = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (t.Length > 120) t = t.Substring(0, 120).TrimEnd('.', ' ');
            if (t.Length == 0) return null;
            return t.Replace("%", "%%");
        }

        public static List<string> BuildArgs(Job j, Settings s, string ffmpegDir)
        {
            var a = new List<string>
            {
                "--newline", "--no-colors", "--progress", "--no-simulate", "--encoding", "utf-8",
                "--ffmpeg-location", ffmpegDir,
                "-P", j.Gif ? j.TempDir : s.Folder,
                "--concurrent-fragments", "8",
                "--retries", "10", "--fragment-retries", "10",
                "--no-mtime",
                "--progress-template", "download:[pour]%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(info.vcodec)s",
                "--print", "before_dl:[title]%(title)s",
                "--print", "before_dl:[item]%(playlist_index|)s|%(n_entries|)s",
                "--print", "after_move:[file]%(filepath)s",
            };

            if (j.Gif)
            {
                // only the chosen part, video only, small enough to convert quickly
                a.AddRange(new[] { "-f", "bv*/b", "-S", "res:720,fps,vcodec:h264", "--remux-video", "mp4",
                    "--download-sections", "*" + j.ClipFrom + "-" + j.ClipTo, "--force-keyframes-at-cuts" });
            }
            else if (j.Mp3)
            {
                a.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
            }
            else
            {
                string res = j.Quality == "best" ? "res" : "res:" + j.Quality;
                a.AddRange(new[] { "-f", "bv*+ba/b", "-S", res + ",fps,vcodec:h264,acodec:aac", "--merge-output-format", "mp4", "--remux-video", "mp4" });
            }

            if (s.EmbedExtras && !j.Gif)
            {
                a.AddRange(new[] { "--embed-metadata", "--embed-thumbnail" });
                if (!j.Mp3) a.Add("--embed-chapters");
            }

            // from the browser: the page it played on and the browser's sign-in, so members-only and hotlink-protected videos work
            if (!string.IsNullOrEmpty(j.Referer)) a.AddRange(new[] { "--referer", j.Referer });
            if (!string.IsNullOrEmpty(j.Agent)) a.AddRange(new[] { "--user-agent", j.Agent });
            if (!string.IsNullOrEmpty(j.CookieFile)) a.AddRange(new[] { "--cookies", j.CookieFile });

            if (j.Playlist)
            {
                a.AddRange(new[] { "--yes-playlist", "-o", "%(playlist_title,playlist_id|Singles)s/%(playlist_index&{:03d} - |)s%(title).120B.%(ext)s" });
            }
            else
            {
                // a stream or file from the browser has no title of its own (it would be "master" or "index"): use the page's
                string name = j.FromBrowser && j.Kind != "page" ? SafeName(j.Title) : null;
                a.AddRange(new[] { "--no-playlist", "-o", name != null ? name + ".%(ext)s" : "%(title).150B.%(ext)s" });
            }

            a.Add("--");
            a.Add(j.Url);
            return a;
        }

        void Start(Job j)
        {
            j.State = JobState.Running; j.Progress = -1; j.Phase = "Starting"; j.Error = null; j.FilesDone = 0;
            j.FilePath = null; j.FilePaths.Clear(); j.Index = j.Count = 0; j.Total = double.NaN;     // a retry must not reuse the last run's file
            if (j.IsOsu) { StartOsu(j); return; }
            try
            {
                Directory.CreateDirectory(s.Folder);
                if (j.Gif)
                {
                    j.TempDir = Path.Combine(Path.GetTempPath(), "Pour-gif-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(j.TempDir);
                }
                if (j.Cookies != null && j.Cookies.Count > 0) j.CookieFile = CookieJar.Write(j.Cookies);
                string args = string.Join(" ", BuildArgs(j, s, Tools.FfmpegDir).Select(Q));
                var psi = new ProcessStartInfo(Tools.YtDlp, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = s.Folder
                };
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                psi.EnvironmentVariables["PYTHONUTF8"] = "1";
                var p = new Process { StartInfo = psi };
                p.OutputDataReceived += (o, e) => { if (e.Data != null) Post(() => OnOut(j, e.Data)); };
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) Post(() => OnErr(j, e.Data)); };
                p.Start();
                j.Proc = p;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                Task.Run(() =>
                {
                    try { p.WaitForExit(); } catch { }
                    int code = -1;
                    try { code = p.ExitCode; } catch { }
                    Post(() => { OnExit(j, code); try { p.Dispose(); } catch { } });
                });
            }
            catch (Exception ex)
            {
                j.State = JobState.Failed; j.Error = ex.Message;
                CleanTemp(j);
                Finished?.Invoke(j);
            }
        }

        void StartOsu(Job j)
        {
            j.Note = null;
            var cts = j.Cts = new CancellationTokenSource();
            var options = OsuGetOptions.From(s);
            var link = j.Osu;
            Task.Run(async () =>
            {
                OsuGetResult result = null;
                string error = null;
                try
                {
                    result = await RunOsu(link, options,
                        (phase, p) => Post(() => { if (j.Cts == cts && j.State == JobState.Running) { j.Phase = phase; j.Progress = p; Raise(); } }),
                        title => Post(() => { j.Title = title; Raise(); }),
                        cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Crash(ex); error = ex.Message; }
                Post(() =>
                {
                    if (j.Cts != cts) return;
                    j.Cts = null; cts.Dispose();
                    if (result != null)
                    {
                        j.Note = result.Note; j.FilePath = result.FilePath; j.FilePaths.Clear();
                        if (!string.IsNullOrEmpty(result.FilePath)) j.FilePaths.Add(result.FilePath);
                        j.CancelRequested = false;
                        j.HeldPath = result.HeldPath;
                        // handed over between the download finishing and this row hearing about it
                        if (j.HeldPath != null && !File.Exists(j.HeldPath)) { j.HeldPath = null; j.Note = "Sent to osu!"; }
                        if (j.RemoveAfter) DropHeld(j);
                    }
                    else j.Error = error ?? "Download stopped";
                    Finish(j, result != null ? 0 : 1);
                });
            });
        }

        public const string GifFilter = "fps=15,scale='min(480,iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle";

        // never overwrites: "Name.gif", then "Name (2).gif"
        public static string FreeGifPath(string folder, string name)
        {
            string path = Path.Combine(folder, name + ".gif");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, name + " (" + i + ").gif");
            return path;
        }

        void StartGif(Job j)
        {
            j.Progress = -1; j.Phase = "Finishing"; j.Speed = j.Eta = double.NaN; j.Total = double.NaN;
            Raise();
            string clip = j.FilePath, made = Path.Combine(j.TempDir, "made.gif"), lastError = null;
            try
            {
                var args = new[] { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-i", clip, "-vf", GifFilter, "-loop", "0", "-f", "gif", made };
                var psi = new ProcessStartInfo(Path.Combine(Tools.FfmpegDir, "ffmpeg.exe"), string.Join(" ", args.Select(Q)))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = j.TempDir
                };
                var p = new Process { StartInfo = psi };
                p.ErrorDataReceived += (o, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data; };
                p.Start();
                j.Proc = p;
                p.BeginErrorReadLine();
                Task.Run(() =>
                {
                    try { p.WaitForExit(); } catch { }
                    int code = -1;
                    try { code = p.ExitCode; } catch { }
                    Post(() => { OnGifExit(j, code, clip, made, lastError); try { p.Dispose(); } catch { } });
                });
            }
            catch (Exception ex)
            {
                j.Error = "Couldn't make the GIF: " + ex.Message;
                j.FilePath = null;
                Finish(j, 1);
            }
        }

        void OnGifExit(Job j, int code, string clip, string made, string lastError)
        {
            j.Proc = null;
            j.FilePath = null;
            j.FilePaths.Clear();
            if (!j.CancelRequested)
            {
                if (code == 0 && File.Exists(made))
                {
                    try
                    {
                        Directory.CreateDirectory(s.Folder);
                        string dest = FreeGifPath(s.Folder, Path.GetFileNameWithoutExtension(clip));
                        File.Move(made, dest);
                        j.FilePath = dest;
                        j.FilePaths.Add(dest);
                    }
                    catch (Exception ex) { j.Error = "Couldn't save the GIF: " + ex.Message; code = 1; }
                }
                else
                {
                    j.Error = "Couldn't make the GIF" + (string.IsNullOrEmpty(lastError) ? "" : ": " + lastError);
                    if (code == 0) code = 1;
                }
            }
            Finish(j, code);
        }

        // only ever removes the folder this job created
        static void CleanTemp(Job j)
        {
            CookieJar.Delete(j.CookieFile);   // the browser's sign-in never outlives the run
            j.CookieFile = null;
            string dir = j.TempDir;
            j.TempDir = null;
            if (dir == null) return;
            try { Directory.Delete(dir, true); } catch { }
        }

        internal void OnOut(Job j, string line)
        {
            if (line.StartsWith("[pour]"))
            {
                var p = line.Substring(6).Split('|');
                if (p.Length < 7) return;
                double done = Fmt.Num(p[1]), total = Fmt.Num(p[2]);
                if (double.IsNaN(total)) total = Fmt.Num(p[3]);
                if (p[0] == "downloading")
                {
                    j.Phase = j.Mp3 ? "Audio" : (p[6] == "none" ? "Audio" : "Video");
                    j.Progress = total > 0 && !double.IsNaN(done) ? Math.Min(1, done / total) : -1;
                    j.Speed = Fmt.Num(p[4]); j.Eta = Fmt.Num(p[5]); j.Total = total;
                }
                else if (p[0] == "finished")
                {
                    j.Progress = 1; j.Phase = "Finishing"; j.Speed = j.Eta = double.NaN;
                }
                Raise();
            }
            else if (line.StartsWith("[title]")) { j.Title = line.Substring(7).Trim(); Raise(); }
            else if (line.StartsWith("[item]"))
            {
                var p = line.Substring(6).Split('|');
                int.TryParse(p[0], out j.Index);
                if (p.Length > 1) int.TryParse(p[1], out j.Count);
                j.Progress = -1; j.Phase = "Starting";
                Raise();
            }
            else if (line.StartsWith("[file]"))
            {
                string fp = line.Substring(6).Trim();
                j.FilePath = fp;
                if (!string.IsNullOrEmpty(fp) && !j.FilePaths.Any(x => string.Equals(x, fp, StringComparison.OrdinalIgnoreCase)))
                    j.FilePaths.Add(fp);
                j.FilesDone++;
                Raise();
            }
        }

        static readonly Regex ErrRx = new Regex(@"^ERROR:\s*(\[[^\]]+\]\s*[^:\s]+:\s*)?");
        void OnErr(Job j, string line)
        {
            if (line.StartsWith("ERROR:"))
            {
                string m = ErrRx.Replace(line, "").Trim();
                int c = m.IndexOf(" (caused by", StringComparison.Ordinal);
                if (c > 0) m = m.Substring(0, c);
                if (m.Contains("Unsupported URL")) m = "This site isn't supported";
                j.Error = m; Raise();
            }
        }

        void OnExit(Job j, int code)
        {
            j.Proc = null;
            if (j.Gif && code == 0 && !j.CancelRequested)
            {
                if (!string.IsNullOrEmpty(j.FilePath) && File.Exists(j.FilePath)) { StartGif(j); return; }
                j.Error = "Couldn't get that part of the video";
                code = 1;
            }
            Finish(j, code);
        }

        void Finish(Job j, int code)
        {
            CleanTemp(j);
            if (j.CancelRequested) j.State = JobState.Canceled;
            else if (code == 0 || (j.Playlist && j.FilesDone > 0)) { j.State = JobState.Done; j.Progress = 1; }
            else
            {
                j.State = JobState.Failed;
                if (string.IsNullOrEmpty(j.Error)) j.Error = "yt-dlp stopped (code " + code + ")";
            }
            j.Speed = j.Eta = double.NaN;
            if (j.RemoveAfter) Jobs.Remove(j);
            else if (!j.CancelRequested) Finished?.Invoke(j);
            Pump();
        }
    }

    // ---------------------------------------------------------------- tray icon renderer
    static class TrayArt
    {
        // A solid disc so it's easy to spot and click in the tray: terracotta when idle, a dark disc with a thick
        // progress ring while downloading, green when done, red on an error; always a white dripper. Drawn 4x and scaled down.
        public static Icon Render(double progress, bool done, bool error)
        {
            int sz = SystemInformation.SmallIconSize.Width;
            if (sz < 16) sz = 16;
            int big = sz * 4;
            using (var hi = new Bitmap(big, big))
            using (var bmp = new Bitmap(sz, sz))
            {
                using (var g = Graphics.FromImage(hi))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    var disc = new RectangleF(big * 0.02f, big * 0.02f, big * 0.96f, big * 0.96f);
                    bool active = progress >= 0 && !done && !error;
                    Color fill = error ? Theme.Red : done ? Theme.Green : active ? Theme.Mix(Theme.Accent, Color.Black, 0.72f) : Theme.Accent;
                    using (var b = new SolidBrush(fill)) g.FillEllipse(b, disc);
                    if (active)
                    {
                        float pw = big * 0.16f;
                        var ring = new RectangleF(pw / 2 + big * 0.02f, pw / 2 + big * 0.02f, big * 0.96f - pw, big * 0.96f - pw);
                        using (var tp = new Pen(Color.FromArgb(90, 255, 255, 255), pw)) g.DrawEllipse(tp, ring);
                        float sweep = (float)Math.Max(0.04, Math.Min(1, progress)) * 360f;
                        using (var ap = new Pen(Theme.Accent, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawArc(ap, ring, -90, sweep);
                    }
                    float ins = big * (active ? 0.27f : 0.21f);
                    Theme.DrawDripper(g, new RectangleF(ins, ins * 1.04f, big - 2 * ins, big - 2 * ins), Color.White);
                }
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    g.DrawImage(hi, new Rectangle(0, 0, sz, sz));
                }
                IntPtr h = bmp.GetHicon();
                using (var tmp = Icon.FromHandle(h))
                {
                    var ico = (Icon)tmp.Clone();
                    try { Native.DestroyIcon(h); } catch { }
                    return ico;
                }
            }
        }
    }
}
