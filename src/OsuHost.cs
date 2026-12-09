using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pour
{
    // osu! Mode is not part of Pour.exe. It is a separate module (Pour.Osu.dll with its libraries) that the Settings
    // page downloads into %LOCALAPPDATA%\Pour\modules\osu\<version> and loads when it is there. Everything the base
    // needs from it goes through these two interfaces, so Pour.exe never mentions an osu! type.

    internal interface IOsuLink
    {
        string Url { get; }
        bool IsBrowser { get; }     // a site that has to be downloaded in the browser
        bool IsSkin { get; }
        bool IsMap { get; }
        string BrowserName { get; }
    }

    internal sealed class OsuRunResult { public string Note, FilePath, HeldPath; }

    // a file that was waiting for osu! to be opened and has been sent
    internal sealed class OsuDelivered { public string HeldPath, Note; }

    internal interface IOsuModule
    {
        IOsuLink ParseLink(string url, bool asSkin);
        Task<OsuRunResult> RunAsync(IOsuLink link, Settings s, Action<string, double> progress, Action<string> title, CancellationToken ct);
        IEnumerable<Job> HeldJobs();
        void Discard(string heldPath);
        List<OsuDelivered> DeliverWaiting();
        int WaitingCount { get; }
        void OpenLazer(Settings s);
        void CleanTemp();
        bool Busy { get; }                          // a replay is rendering
        void Shutdown();                            // stops the renderer
        IOsuUi CreateUi(PourPanel panel);
    }

    // what the osu! page needs from the panel's events; one per panel
    internal interface IOsuUi : IDisposable
    {
        bool DownloadView { get; }                  // the osu! Download view is showing (its link box is on screen)

        bool ScrollsPage { get; }                   // the shown view scrolls (Convert, BeatSnap)
        void Paint(Graphics g);
        bool AnimTick();                            // true: repaint
        bool DragEnter(DragEventArgs e);            // true: the page set the effect
        bool Drop(DragEventArgs e);                 // true: the page took the drop
        bool TakesLink(string url);                 // a link typed or dropped for the Download view
        bool TrySetUrl(string text);
        void PrefillFromClipboard();
        void FocusAfterShow(bool fromTray);
        void SyncInputs();
        void PositionInputs();
        void ApplyAppearance();
        void PageShown();                           // the page was opened
        void ViewsSync();                           // after any page switch: stop what the shown view doesn't use
        void Revealed();                            // the panel became visible on the osu! page
        void Hidden();
        void SyncPoll();
        bool MouseDown(string key, int x);          // sliders; true: started
        void SliderReleased();
        bool Wheel(MouseEventArgs e);               // true: handled
        bool ScrollStep();                          // true: more steps to go
        void DrawInputs(Bitmap b);                  // for the test pictures
        double ConvertProgress { get; }             // -1: none
        void ShowConvertResults();
        void ShowBeatSnapResults();
        void Stop();                                // cancels a running conversion
    }

    static class OsuHost
    {
        public static IOsuModule Module;            // null: not installed (or not loaded yet)
        public const string UrlOverrideVar = "POUR_OSU_MODULE_URL";   // for testing before the release asset exists: a .zip path or URL
        const string Repo = "iiiPingo/pour";
        internal static string RootOverride;      // the tests install into a scratch folder
        public static string Root => RootOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "modules", "osu");

        // the module is built against this exact Pour.exe, so it is the same version
        public static string Version
        {
            get { var v = typeof(OsuHost).Assembly.GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }
        public static string AssetName => "Pour-osu-mode-" + Version + ".zip";
        public static string AssetUrl => "https://github.com/" + Repo + "/releases/download/v" + Version + "/" + AssetName;
        public static string VersionDir => Path.Combine(Root, Version);
        public static string DllPath => Path.Combine(VersionDir, "Pour.Osu.dll");
        public static string FolderOf(string version) => Path.Combine(Root, version);

        public static bool Installed => Module != null;
        public static string OutputDir(string baseFolder) =>
            Path.Combine(string.IsNullOrWhiteSpace(baseFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Pour")
                : baseFolder, "osu");

        public static bool IsOsuLink(string url) => Module != null && Module.ParseLink(url, false) != null;

        // loads the module if it is installed for this version; never throws
        public static bool TryLoad(out string error)
        {
            error = null;
            if (Module != null) return true;
            try
            {
                string dll = DllPath;
                if (!File.Exists(dll)) { error = "not installed"; return false; }
                var v = AssemblyName.GetAssemblyName(dll).Version;
                if (v.Major + "." + v.Minor + "." + v.Build != Version) { error = "built for another Pour version"; return false; }
                var asm = Assembly.LoadFrom(dll);
                var type = asm.GetType("Pour.OsuModule", true);
                Module = (IOsuModule)Activator.CreateInstance(type, true);
                return true;
            }
            catch (Exception ex) { error = ex.Message; Log.Crash(ex); return false; }
        }

        // ------------------------------------------------------------ download and install
        public enum Phase { Idle, Downloading, Installing, Failed }
        public static Phase State { get; private set; }
        public static double Progress { get; private set; } = -1;
        public static string Error { get; private set; }
        public static event Action Changed;
        static CancellationTokenSource cts;
        static SynchronizationContext ui;

        public static bool Busy => State == Phase.Downloading || State == Phase.Installing;

        static void Set(Phase p, double progress = -1, string error = null)
        {
            State = p; Progress = progress; Error = error;
            var h = Changed;
            if (h == null) return;
            if (ui != null && SynchronizationContext.Current != ui) ui.Post(_ => h(), null); else h();
        }

        // Download button: one run at a time; `done` runs on the UI thread once the module is loaded
        public static void Install(Action done)
        {
            if (Busy) return;
            ui = SynchronizationContext.Current;
            cts = new CancellationTokenSource();
            Set(Phase.Downloading, 0);
            Task.Run(async () =>
            {
                try
                {
                    string zip = await FetchAsync(cts.Token).ConfigureAwait(false);
                    try
                    {
                        Set(Phase.Installing);
                        Unpack(zip);
                    }
                    finally { try { File.Delete(zip); } catch { } }
                    // the module becomes visible to the rest of Pour on the UI thread, right before the panel picks it up
                    if (ui != null) ui.Post(_ => Finish(done), null); else Finish(done);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { Set(Phase.Idle); }
                catch (Exception ex) { Log.Crash(ex); Set(Phase.Failed, -1, Friendly(ex)); }
            });
        }

        internal static void SetStateForTest(Phase p, double progress = -1, string error = null) => Set(p, progress, error);

        static void Finish(Action done)
        {
            try
            {
                if (!TryLoad(out string err)) { Set(Phase.Failed, -1, "osu! Mode didn't load: " + err); return; }
                Set(Phase.Idle);
                done?.Invoke();
            }
            catch (Exception ex) { Log.Crash(ex); Set(Phase.Failed, -1, ex.Message); }
        }

        public static void Cancel() { try { cts?.Cancel(); } catch { } }

        static string Friendly(Exception ex)
        {
            var he = ex as HttpRequestException;
            if (ex is FileNotFoundException && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UrlOverrideVar))) return ex.Message;
            if (ex is FileNotFoundException || (he != null && he.Message.Contains("404")))
                return "Not published yet for Pour " + Version + ".";
            if (he != null || ex is System.Net.WebException || ex is OperationCanceledException) return "Couldn't download. Check your connection.";
            return ex.Message;
        }

        static async Task<string> FetchAsync(CancellationToken ct)
        {
            Directory.CreateDirectory(Root);
            string part = Path.Combine(Root, "download-" + Guid.NewGuid().ToString("N") + ".zip");
            string source = Environment.GetEnvironmentVariable(UrlOverrideVar);
            if (string.IsNullOrWhiteSpace(source)) source = AssetUrl;
            source = source.Trim().Trim('"');
            try
            {
                if (File.Exists(source)) { File.Copy(source, part, true); return part; }
                if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                    throw new FileNotFoundException("module not found: " + source);
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("Pour/" + Version);
                    using (var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        res.EnsureSuccessStatusCode();
                        long total = res.Content.Headers.ContentLength ?? -1, got = 0;
                        using (var inp = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var outp = File.Create(part))
                        {
                            var buf = new byte[81920];
                            int n, lastPct = -1;
                            // HttpClient.Timeout stops at the headers: a connection that goes quiet would hang here for good
                            while (true)
                            {
                                using (var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                {
                                    quiet.CancelAfter(TimeSpan.FromSeconds(60));
                                    var read = inp.ReadAsync(buf, 0, buf.Length, quiet.Token);
                                    if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, quiet.Token)).ConfigureAwait(false) != read)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        throw new System.Net.WebException("the download stopped");
                                    }
                                    n = await read.ConfigureAwait(false);
                                }
                                if (n <= 0) break;
                                outp.Write(buf, 0, n);
                                got += n;
                                if (total > 0)
                                {
                                    int pct = (int)(got * 100 / total);
                                    if (pct != lastPct) { lastPct = pct; Set(Phase.Downloading, pct / 100.0); }
                                }
                            }
                        }
                    }
                }
                return part;
            }
            catch { try { File.Delete(part); } catch { } throw; }
        }

        // unpacks next to the other versions, then renames: a half-extracted folder is never the one that gets loaded
        internal static void Unpack(string zip)
        {
            string tmp = Path.Combine(Root, ".unpack-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string full = Path.GetFullPath(tmp).TrimEnd('\\') + "\\";
                using (var za = ZipFile.OpenRead(zip))
                {
                    foreach (var e in za.Entries)
                    {
                        if (string.IsNullOrEmpty(e.Name)) continue;            // a folder entry
                        string target = Path.GetFullPath(Path.Combine(tmp, e.FullName));
                        if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("unsafe path in the module: " + e.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, true);
                    }
                }
                string dll = Path.Combine(tmp, "Pour.Osu.dll");
                if (!File.Exists(dll)) throw new InvalidDataException("the download isn't an osu! Mode module");
                var v = AssemblyName.GetAssemblyName(dll).Version;
                if (v.Major + "." + v.Minor + "." + v.Build != Version)
                    throw new InvalidDataException("the module is for Pour " + v.Major + "." + v.Minor + "." + v.Build + ", this is Pour " + Version);
                if (Directory.Exists(VersionDir)) Directory.Delete(VersionDir, true);
                Directory.Move(tmp, VersionDir);
            }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
            RemoveOldVersions();
        }

        // a loaded dll can't be deleted: it goes at the next start
        static void RemoveOldVersions()
        {
            try
            {
                foreach (var d in Directory.GetDirectories(Root))
                {
                    string n = Path.GetFileName(d);
                    if (n != Version) try { Directory.Delete(d, true); } catch { }
                }
                foreach (var f in Directory.GetFiles(Root, "download-*.zip"))      // left by a download that was cut off
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)) try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }
}
