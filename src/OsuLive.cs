using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pour
{
    // Live detection of the map selected in osu!, for the BeatSnap tab. It works the way osu!beatsnap does
    // (MIT, (c) 2026 ISdook, https://github.com/ISdook/osu-beatsnap):
    //   osu! stable: the game's memory is read (OsuMemoryDataProvider + ProcessMemoryDataFinder, MIT, built into Pour):
    //                the screen and the selected map's folder and .osu name; the file is found in the Songs folder.
    //   osu!lazer:   lazer can't be read that way, so tosu (https://github.com/tosuapp/tosu, LGPL-3.0, a memory reader lazer players
    //                use) does it: Pour downloads the official release once, runs it hidden, and polls its /json/v2 answer. lazer
    //                keeps files under content hashes, so the selected map is copied into a folder with readable names.

    enum BsClient { None, Stable, Lazer }
    enum BsLink { Waiting, Stable, Lazer, LazerStarting, LazerNoTosu, StableError, LazerNeedsHelper }
    enum BsLazerPlan { NeedsHelper, Start, Wait }

    // the two memory reader assemblies are inside Pour.exe (resources "lib.<name>.dll"); this loads them when first needed
    static class BsLibs
    {
        static bool installed, realmInstalled;
        static readonly object gate = new object();
        // Realm and what it needs: unpacked to disk (its native library is found next to Realm.dll), everything else loads from memory
        static readonly string[] RealmSet = { "Realm", "MongoDB.Bson", "Remotion.Linq", "System.Buffers", "System.Memory", "System.Numerics.Vectors",
            "System.Runtime.CompilerServices.Unsafe", "System.Threading.Channels", "System.Threading.Tasks.Extensions" };
        public static string RealmDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "realm", "20.1.0");

        static byte[] Resource(string name)
        {
            using (var r = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (r == null) return null;
                var bytes = new byte[r.Length];
                int got = 0;
                while (got < bytes.Length) { int n = r.Read(bytes, got, bytes.Length - got); if (n <= 0) break; got += n; }
                return bytes;
            }
        }

        public static void Install()
        {
            lock (gate)
            {
                if (installed) return;
                installed = true;
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                {
                    try
                    {
                        string name = new AssemblyName(e.Name).Name;
                        if (Array.IndexOf(RealmSet, name) >= 0)
                        {
                            ExtractRealm();
                            return Assembly.LoadFrom(Path.Combine(RealmDir, name + ".dll"));
                        }
                        var bytes = Resource("lib." + name + ".dll");
                        return bytes == null ? null : Assembly.Load(bytes);
                    }
                    catch { return null; }
                };
            }
        }

        // Realm is needed: unpack it (once; a changed file is replaced)
        public static void InstallRealm()
        {
            Install();
            lock (gate)
            {
                if (realmInstalled) return;
                ExtractRealm();
                realmInstalled = true;
            }
        }

        static void ExtractRealm()
        {
            Directory.CreateDirectory(Path.Combine(RealmDir, "lib", "win32", "x64"));
            foreach (string n in RealmSet) Put("lib." + n + ".dll", Path.Combine(RealmDir, n + ".dll"));
            Put("lib.realm-wrappers.dll", Path.Combine(RealmDir, "lib", "win32", "x64", "realm-wrappers.dll"));
        }

        static void Put(string resource, string target)
        {
            var bytes = Resource(resource);
            if (bytes == null) throw new FileNotFoundException("missing built-in file " + resource);
            if (File.Exists(target) && new FileInfo(target).Length == bytes.Length) return;
            string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try { if (File.Exists(target)) File.Delete(target); File.Move(tmp, target); }
            catch { try { File.Delete(tmp); } catch { } if (!File.Exists(target)) throw; }       // another Pour may have put it there
        }
    }

    // which osu! processes run: stable and lazer are both called "osu!"; lazer has osu.Game.dll next to its exe
    sealed class BsProcess { public int Id; public bool Lazer; public string Path; }

    static class BsClients
    {
        static readonly Dictionary<int, BsProcess> Cache = new Dictionary<int, BsProcess>();

        public static bool LooksLikeLazer(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            if (exe.IndexOf("osulazer", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            try { string dir = Path.GetDirectoryName(exe); return dir != null && File.Exists(Path.Combine(dir, "osu.Game.dll")); }
            catch { return false; }
        }

        public static List<BsProcess> Scan()
        {
            var result = new List<BsProcess>();
            Process[] all;
            try { all = Process.GetProcessesByName("osu!"); } catch { return result; }
            try
            {
                var alive = new HashSet<int>();
                foreach (var p in all)
                {
                    int id;
                    try { id = p.Id; } catch { continue; }
                    alive.Add(id);
                    if (!Cache.TryGetValue(id, out var info))
                    {
                        string path = null;
                        try { path = p.MainModule?.FileName; }
                        catch (Win32Exception) { }          // access denied: treated as stable, without a path
                        catch (InvalidOperationException) { continue; }
                        info = new BsProcess { Id = id, Path = path, Lazer = LooksLikeLazer(path) };
                        Cache[id] = info;
                    }
                    result.Add(info);
                }
                foreach (int stale in Cache.Keys.Where(k => !alive.Contains(k)).ToList()) Cache.Remove(stale);
            }
            finally { foreach (var p in all) p.Dispose(); }
            return result;
        }
    }

    // ---------------------------------------------------------------- osu! stable: process memory
    sealed class BsStableSample { public bool OnMapSelect; public string Folder, File; }

    sealed class BsStableReader : IDisposable
    {
        object reader;      // StructuredOsuMemoryReader; typed in the methods below so loading this class needs nothing

        public BsStableReader() { BsLibs.Install(); Create(); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Create() { reader = new OsuMemoryDataProvider.StructuredOsuMemoryReader(); }

        // null when it can't be read (not ready yet, process gone, access denied)
        [MethodImpl(MethodImplOptions.NoInlining)]
        public BsStableSample Read()
        {
            var r = (OsuMemoryDataProvider.StructuredOsuMemoryReader)reader;
            if (r == null || !r.CanRead) return null;
            var addr = r.OsuMemoryAddresses;
            if (!r.TryRead(addr.GeneralData)) return null;
            var status = addr.GeneralData.OsuStatus;
            bool select = status == OsuMemoryDataProvider.OsuMemoryStatus.SongSelect
                || status == OsuMemoryDataProvider.OsuMemoryStatus.MultiplayerRoom
                || status == OsuMemoryDataProvider.OsuMemoryStatus.MultiplayerSongSelect;
            if (!select) return new BsStableSample();
            if (!r.TryRead(addr.Beatmap)) return new BsStableSample { OnMapSelect = true };
            return new BsStableSample { OnMapSelect = true, Folder = addr.Beatmap.FolderName, File = addr.Beatmap.OsuFileName };
        }

        public void Dispose()
        {
            try { (reader as IDisposable)?.Dispose(); }
            catch { }       // the finder disposes a task that isn't finished
            reader = null;
        }
    }

    // ---------------------------------------------------------------- osu!lazer: tosu
    sealed class BsTosuSnapshot
    {
        public string Client = "", SongsFolder = "", BeatmapFile = "", AudioFile = "", BackgroundFile = "", Checksum = "", Artist = "", Title = "", Version = "";
        public int State = -1;
        public bool IsLazer => string.Equals(Client, "lazer", StringComparison.OrdinalIgnoreCase);
        // song select, multiplayer lobby, multiplayer song select
        public bool OnMapSelect => State == 5 || State == 11 || State == 13;

        public string Resolve(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || string.IsNullOrWhiteSpace(SongsFolder)) return null;
            try { return Path.Combine(SongsFolder, relative.Replace('/', Path.DirectorySeparatorChar)); }
            catch (ArgumentException) { return null; }
        }
    }

    static class BsTosu
    {
        public const string Url = "http://127.0.0.1:24050/json/v2";

        public static BsTosuSnapshot TryRead(int timeoutMs = 700)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(Url);
                req.Proxy = null;                   // localhost: never wait for proxy detection
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = false;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return Parse(rd.ReadToEnd());
            }
            catch { return null; }
        }

        public static BsTosuSnapshot Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            object root;
            try { root = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 256 }.DeserializeObject(json); }
            catch { return null; }
            var obj = root as IDictionary<string, object>;
            if (obj == null) return null;
            string client = Str(obj, "client");
            if (client.Length == 0) return null;
            return new BsTosuSnapshot
            {
                Client = client,
                State = Int(Get(obj, "state"), "number"),
                SongsFolder = Str(Get(obj, "folders"), "songs"),
                BeatmapFile = Str(Get(obj, "files"), "beatmap"),
                AudioFile = Str(Get(obj, "files"), "audio"),
                BackgroundFile = Str(Get(obj, "files"), "background"),
                Checksum = Str(Get(obj, "beatmap"), "checksum"),
                Artist = Str(Get(obj, "beatmap"), "artist"),
                Title = Str(Get(obj, "beatmap"), "title"),
                Version = Str(Get(obj, "beatmap"), "version")
            };
        }

        static IDictionary<string, object> Get(IDictionary<string, object> o, string k) => o != null && o.TryGetValue(k, out var v) ? v as IDictionary<string, object> : null;
        static string Str(IDictionary<string, object> o, string k) => o != null && o.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
        static int Int(IDictionary<string, object> o, string k)
        {
            if (o == null || !o.TryGetValue(k, out var v) || v == null || (v is IEnumerable && !(v is string))) return -1;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return -1; }
        }
    }

    public enum TosuPhase { Idle, Downloading, Removing, Failed }

    // a private copy of tosu next to Pour's other tools. It isn't part of Pour: it is downloaded (about 50 MB) when the player
    // presses Download (Settings or the BeatSnap tab), kept up to date when GitHub has a newer release, and can be removed again
    sealed class BsTosuInstaller
    {
        public static string LatestApi = "https://api.github.com/repos/tosuapp/tosu/releases/latest";
        public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "tosu");
        static string ExePath => Path.Combine(Root, "tosu.exe");
        static string TagFile => Path.Combine(Root, "installed-version.txt");
        public static bool IsInstalled => File.Exists(ExePath);
        // installed and not on its way out: what the watcher may start
        public static bool Ready => IsInstalled && Phase != TosuPhase.Removing;
        public static string Exe => ExePath;

        static readonly object Gate = new object(), PhaseLock = new object();
        public static volatile TosuPhase Phase = TosuPhase.Idle;
        public static volatile int Percent = -1;        // -1: not known
        public static volatile string Error = "";
        public static event Action Changed;             // raised on a worker thread

        static void Set(TosuPhase phase, string error = "", int percent = -1)
        {
            Error = error; Percent = percent; Phase = phase;
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Crash(ex); }
        }

        public static readonly Dictionary<string, string> RequiredConfig = new Dictionary<string, string>
        {
            ["OPEN_DASHBOARD_ON_STARTUP"] = "false", ["ENABLE_AUTOUPDATE"] = "false", ["ENABLE_INGAME_OVERLAY"] = "false", ["ENABLE_KEY_OVERLAY"] = "false"
        };

        static string InstalledTag { get { try { return File.Exists(TagFile) ? File.ReadAllText(TagFile).Trim() : null; } catch { return null; } } }

        // tag and Windows zip of a GitHub "latest release" answer
        public static Tuple<string, string> ParseLatest(string json)
        {
            object root;
            try { root = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.DeserializeObject(json); } catch { return null; }
            var obj = root as IDictionary<string, object>;
            if (obj == null || !obj.TryGetValue("tag_name", out var tagObj) || !obj.TryGetValue("assets", out var assets) || !(assets is IEnumerable list)) return null;
            string tag = Convert.ToString(tagObj, CultureInfo.InvariantCulture);
            foreach (var item in list)
            {
                var a = item as IDictionary<string, object>;
                if (a == null) continue;
                string name = a.TryGetValue("name", out var n) ? Convert.ToString(n, CultureInfo.InvariantCulture) : "";
                if (name.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0 && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && a.TryGetValue("browser_download_url", out var url))
                    return Tuple.Create(tag, Convert.ToString(url, CultureInfo.InvariantCulture));
            }
            return null;
        }

        static WebRequest Create(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "Pour";
            req.Accept = "application/vnd.github+json, application/octet-stream";
            return req;
        }

        // null when GitHub can't be reached or has no Windows build
        static Tuple<string, string> FetchLatest()
        {
            try
            {
                using (var resp = Create(LatestApi).GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return ParseLatest(rd.ReadToEnd());
            }
            catch { return null; }
        }

        // Download button: installs tosu on a worker thread. Progress and the outcome are in Phase / Percent / Error
        public static void Download()
        {
            lock (PhaseLock)
            {
                if (Phase == TosuPhase.Downloading || Phase == TosuPhase.Removing) return;
                Set(TosuPhase.Downloading);
            }
            Task.Run(() =>
            {
                try
                {
                    lock (Gate)
                    {
                        var latest = FetchLatest();
                        if (latest == null) throw new WebException("GitHub didn't answer");
                        Directory.CreateDirectory(Root);
                        Install(latest.Item1, latest.Item2, null);
                        WriteConfig();
                    }
                    Set(TosuPhase.Idle);
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    Set(TosuPhase.Failed, ex is WebException || ex is TimeoutException ? "Couldn't download tosu. Check your connection."
                        : ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ? "Couldn't unpack tosu. Try again." : "Couldn't install tosu.");
                }
            });
        }

        // Remove button: stopRunning ends tosu first (it holds its own files); then the folder goes, freeing the space
        public static void Remove(Action stopRunning)
        {
            lock (PhaseLock)
            {
                if (Phase == TosuPhase.Downloading || Phase == TosuPhase.Removing) return;
                Set(TosuPhase.Removing);
            }
            Task.Run(() =>
            {
                try
                {
                    // before the lock: stopping takes the host's lock, which EnsureRunning holds while it waits for Gate
                    try { stopRunning?.Invoke(); } catch (Exception ex) { Log.Crash(ex); }
                    lock (Gate)
                    {
                        for (int i = 0; ; i++)
                        {
                            try { if (Directory.Exists(Root)) Directory.Delete(Root, true); break; }
                            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && i < 8) { Thread.Sleep(250); }
                        }
                    }
                    Set(TosuPhase.Idle);
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    Set(TosuPhase.Failed, "Couldn't remove tosu. Close it and try again.");
                }
            });
        }

        // true when tosu.exe is ready. Only keeps an installed copy current: it never downloads on its own.
        // A network problem leaves the existing copy in place
        public static bool EnsureInstalled(Action<string> progress)
        {
            lock (Gate)
            {
                if (!IsInstalled) return false;
                var latest = FetchLatest();
                if (latest != null && !string.Equals(InstalledTag, latest.Item1, StringComparison.OrdinalIgnoreCase))
                {
                    try { Install(latest.Item1, latest.Item2, progress); }
                    catch (Exception ex) when (ex is IOException || ex is WebException || ex is InvalidDataException || ex is UnauthorizedAccessException) { Log.Crash(ex); }
                }
                if (!IsInstalled) return false;
                WriteConfig();
                return true;
            }
        }

        // the zip is unpacked beside the install first, so a cut-off download or a bad archive leaves what is there untouched
        static void Install(string tag, string zipUrl, Action<string> progress)
        {
            Directory.CreateDirectory(Root);
            string zip = Path.Combine(Root, "download.zip"), fresh = Path.Combine(Root, "new");
            try
            {
                using (var resp = Create(zipUrl).GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = new FileStream(zip, FileMode.Create, FileAccess.Write))
                {
                    long total = resp.ContentLength, done = 0;
                    var buf = new byte[81920];
                    int last = -1, n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    {
                        output.Write(buf, 0, n);
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : -1;
                        if (pct != last && pct >= 0)
                        {
                            last = pct;
                            progress?.Invoke("Updating tosu… " + pct + "%");
                            if (Phase == TosuPhase.Downloading) { Percent = pct; try { Changed?.Invoke(); } catch { } }
                        }
                    }
                    if (total > 0 && done != total) throw new IOException("the download was cut off");
                }
                if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                using (var archive = ZipFile.OpenRead(zip))
                {
                    if (!archive.Entries.Any(e => string.Equals(e.Name, "tosu.exe", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("no tosu.exe in the download");
                    string root = Path.GetFullPath(fresh).TrimEnd('\\') + "\\";
                    foreach (var e in archive.Entries)
                    {
                        if (e.Name.Length == 0) continue;
                        string rel = string.Equals(e.Name, "tosu.exe", StringComparison.OrdinalIgnoreCase) ? e.Name : e.FullName;
                        string target = Path.GetFullPath(Path.Combine(fresh, rel.Replace('/', '\\')));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, true);
                    }
                }
                foreach (var f in Directory.GetFiles(fresh)) { string t = Path.Combine(Root, Path.GetFileName(f)); File.Delete(t); File.Move(f, t); }
                foreach (var d in Directory.GetDirectories(fresh)) { string t = Path.Combine(Root, Path.GetFileName(d)); if (Directory.Exists(t)) Directory.Delete(t, true); Directory.Move(d, t); }
                File.WriteAllText(TagFile, tag);
            }
            finally
            {
                try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                try { if (Directory.Exists(fresh)) Directory.Delete(fresh, true); } catch { }
            }
        }

        // tosu.env: quiet (no dashboard, no overlay, no self-update); other lines are kept
        public static void WriteConfig()
        {
            string path = Path.Combine(Root, "tosu.env");
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            foreach (var kv in RequiredConfig)
            {
                int i = lines.FindIndex(l => l.TrimStart().StartsWith(kv.Key + "=", StringComparison.Ordinal));
                if (i >= 0) lines[i] = kv.Key + "=" + kv.Value; else lines.Add(kv.Key + "=" + kv.Value);
            }
            File.WriteAllLines(path, lines);
        }
    }

    // runs tosu hidden and in a job object, so it ends with Pour, even after a crash
    sealed class BsTosuHost : IDisposable
    {
        readonly object gate = new object();
        Process proc;
        IntPtr job;
        bool checkedInstall, disposed;
        public string Progress = "";

        public bool EnsureRunning()
        {
            lock (gate)
            {
                if (disposed) return false;
                if (proc != null && !Exited(proc)) return true;
                if (!checkedInstall || !BsTosuInstaller.IsInstalled)
                {
                    checkedInstall = true;
                    if (!BsTosuInstaller.EnsureInstalled(t => Progress = t)) { Progress = ""; return false; }
                    Progress = "";
                }
                else { try { BsTosuInstaller.WriteConfig(); } catch { } }
                try
                {
                    if (disposed) return false;
                    proc = Process.Start(new ProcessStartInfo(BsTosuInstaller.Exe)
                    { WorkingDirectory = BsTosuInstaller.Root, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
                    if (proc == null) return false;
                    Attach(proc);
                    if (disposed) { Kill(proc); return false; }
                    return true;
                }
                catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException) { Log.Crash(ex); return false; }
            }
        }

        // ends tosu and waits for it to let go of its files; it can be started again afterwards
        public void Stop()
        {
            lock (gate)
            {
                var p = proc;
                proc = null;
                checkedInstall = false;
                if (p == null) return;
                Kill(p);
                try { p.WaitForExit(3000); } catch { }
            }
        }

        static bool Exited(Process p) { try { return p.HasExited; } catch { return true; } }
        static void Kill(Process p) { try { if (!p.HasExited) p.Kill(); } catch { } }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            var p = proc;
            if (p != null) Kill(p);
            var j = job;
            job = IntPtr.Zero;
            if (j != IntPtr.Zero) CloseHandle(j);
        }

        void Attach(Process p)
        {
            try
            {
                if (job == IntPtr.Zero)
                {
                    job = CreateJobObject(IntPtr.Zero, null);
                    if (job == IntPtr.Zero) return;
                    var info = new EXTENDED_LIMIT();
                    info.Basic.LimitFlags = 0x2000;      // kill on job close
                    int len = Marshal.SizeOf(typeof(EXTENDED_LIMIT));
                    IntPtr ptr = Marshal.AllocHGlobal(len);
                    try { Marshal.StructureToPtr(info, ptr, false); SetInformationJobObject(job, 9, ptr, (uint)len); }
                    finally { Marshal.FreeHGlobal(ptr); }
                }
                AssignProcessToJobObject(job, p.Handle);
            }
            catch { }       // without the job, Dispose still stops tosu on a normal exit
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BASIC_LIMIT
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
        [StructLayout(LayoutKind.Sequential)]
        struct EXTENDED_LIMIT
        {
            public BASIC_LIMIT Basic;
            public IO_COUNTERS Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    }

    // lazer keeps files under content hashes (files\a\ab\abcdef...): the selected map is copied, with readable names, into
    // <root>\<checksum>\ so it looks like a folder of the stable Songs folder
    static class BsStager
    {
        public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "beatsnap", "lazer");

        public static string Stage(BsTosuSnapshot s)
        {
            string source = s.Resolve(s.BeatmapFile);
            if (source == null || !File.Exists(source)) throw new FileNotFoundException("osu!lazer's beatmap file wasn't found", source);
            string key = SafeName(s.Checksum.Length > 0 ? s.Checksum : Path.GetFileName(source));
            string folder = Path.Combine(Root, key);
            Directory.CreateDirectory(folder);

            var doc = BsMap.ParseFile(source);
            string osuName = BsExport.OsuFileName(doc.Artist, doc.Title, doc.Creator, doc.Version);
            if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(osuName))) osuName = "beatmap.osu";
            string target = Path.Combine(folder, osuName);
            CopyIfDifferent(source, target);
            CopyNamed(s.Resolve(s.AudioFile), folder, doc.AudioFilename);
            CopyNamed(s.Resolve(s.BackgroundFile), folder, doc.Background);
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            return target;
        }

        static readonly string[] Heavy = { ".mp4", ".avi", ".flv", ".m4v", ".mkv", ".webm", ".mov" };

        // the other difficulties of the set (and their audio and pictures), from lazer's database, into the same folder;
        // the difficulty already staged (same MD5) is not copied twice. Returns how many files were copied, or -1 and why not
        public static int StageSetFrom(string folder, string md5, string filesFolder, out string error)
        {
            error = "";
            string dataDir = LazerWriter.DataDir(filesFolder);
            if (dataDir == null) { error = "osu!lazer's database wasn't found"; return -1; }
            var files = LazerWriter.ReadSet(dataDir, md5, out error);
            if (files == null) return -1;
            return StageSet(folder, files, Path.Combine(dataDir, "files"), md5);
        }

        public static int StageSet(string folder, IEnumerable<LazerSetFile> files, string filesRoot, string currentMd5)
        {
            int copied = 0;
            string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            foreach (var f in files)
            {
                try
                {
                    if (f.Hash.Length < 2 || Heavy.Contains(Path.GetExtension(f.Name).ToLowerInvariant())) continue;
                    string source = Path.Combine(filesRoot, f.Hash.Substring(0, 1), f.Hash.Substring(0, 2), f.Hash);
                    if (!File.Exists(source) || new FileInfo(source).Length > 40L * 1024 * 1024) continue;
                    if (f.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) && string.Equals(BsLazerMounts.Md5(source), currentMd5, StringComparison.OrdinalIgnoreCase)) continue;
                    string target = Path.GetFullPath(Path.Combine(folder, f.Name.Replace('/', '\\').TrimStart('\\')));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;      // a name that climbs out of the folder
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(source, target, false);
                    copied++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { }
            }
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            return copied;
        }

        public static bool IsStaged(string dir)
        {
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\', '/'));
                return parent != null && string.Equals(parent.TrimEnd('\\'), Path.GetFullPath(Root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // staged maps not used for a few days are removed
        public static void CleanUp(TimeSpan maxAge)
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var d in Directory.EnumerateDirectories(Root))
                    try { if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > maxAge) Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        static void CopyNamed(string source, string folder, string name)
        {
            if (source == null || string.IsNullOrWhiteSpace(name) || !File.Exists(source)) return;
            string rel = name.Replace('/', '\\').TrimStart('\\');
            string target;
            string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            try { target = Path.GetFullPath(Path.Combine(folder, rel)); } catch { return; }
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) target = Path.Combine(folder, Path.GetFileName(rel));
            if (Path.GetFileName(target).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            CopyIfDifferent(source, target);
        }

        static void CopyIfDifferent(string source, string target)
        {
            if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length) return;
            File.Copy(source, target, true);
        }

        static string SafeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name) sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
            string s = sb.ToString().Trim();
            if (s.Length > 64) s = s.Substring(0, 64);
            return s.Length == 0 ? "beatmap" : s;
        }
    }

    // polls both games on a background thread and reports the map selected in song select
    sealed class BsWatcher : IDisposable
    {
        static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(300), Grace = TimeSpan.FromSeconds(5), ScanEvery = TimeSpan.FromSeconds(1), TosuRetry = TimeSpan.FromSeconds(20);

        readonly Func<string, string> songsOf;      // osu! stable's exe -> its Songs folder
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly BsTosuHost host = new BsTosuHost();
        Thread thread;
        BsStableReader stable;
        DateTime stableSince = DateTime.MinValue, nextScan = DateTime.MinValue, nextTosu = DateTime.MinValue;
        List<BsProcess> procs = new List<BsProcess>();
        string lastStable, lastLazer;
        bool tosuStarting, stableFailed;
        volatile bool active, paused;
        BsLink link = BsLink.Waiting;

        // path of the newly selected .osu (it exists) and which game it came from; raised on the watcher's thread
        public event Action<string, BsClient> Selected;
        public event Action LinkChanged;

        public BsWatcher(Func<string, string> songsOf) { this.songsOf = songsOf; }

        public BsLink Link => link;
        public string LazerExe { get; private set; }
        // lazer's file store as tosu last reported it (its parent holds client.realm)
        public string LastFilesFolder { get; private set; }
        public bool LazerRunning { get; private set; }
        public bool StableRunning { get; private set; }

        // only while the BeatSnap tab is on screen is anything read
        public bool Active
        {
            get => active;
            set { if (value && !active) Forget(); active = value; }
        }

        // while a map is being made selections are not reported; the next one after is
        public bool Paused { get => paused; set { paused = value; if (!value) Forget(); } }

        public void Forget() { lastStable = lastLazer = null; }

        // try the lazer helper again now
        public void Retry() { nextTosu = DateTime.MinValue; }

        // ends the running helper (Remove in Settings needs its files free)
        public void StopHelper() { host.Stop(); nextTosu = DateTime.MinValue; }

        // what to do about the helper while lazer runs and nothing answers: nothing is downloaded on its own.
        // Without tosu the player is shown the Download button; an installed copy is started (and kept up to date)
        public static BsLazerPlan PlanHelper(bool installed, bool starting, bool retryDue) =>
            !installed ? BsLazerPlan.NeedsHelper : !starting && retryDue ? BsLazerPlan.Start : BsLazerPlan.Wait;

        public string Text
        {
            get
            {
                switch (link)
                {
                    case BsLink.Stable: return "Connected: osu! stable";
                    case BsLink.Lazer: return "Connected: osu!lazer";
                    case BsLink.LazerStarting: return string.IsNullOrEmpty(host.Progress) ? "osu!lazer found, starting the helper…" : host.Progress;
                    case BsLink.LazerNoTosu: return "osu!lazer found, but tosu couldn't be started";
                    case BsLink.LazerNeedsHelper: return "osu!lazer found: tosu is needed to follow it";
                    case BsLink.StableError: return "osu! stable found, but it can't be read";
                    default: return "Waiting for osu!";
                }
            }
        }

        public void Start()
        {
            if (thread != null) return;
            BsStager.CleanUp(TimeSpan.FromDays(3));
            thread = new Thread(Run) { IsBackground = true, Name = "BeatSnap watcher" };
            thread.Start();
        }

        void Run()
        {
            var ct = cts.Token;
            while (!ct.IsCancellationRequested)
            {
                try { if (active) Tick(DateTime.UtcNow); }
                catch (Exception ex) { LogOnce(ex); }
                ct.WaitHandle.WaitOne(active ? Poll : TimeSpan.FromMilliseconds(500));
            }
        }

        // the same failure 3 times a second is logged once
        readonly HashSet<string> logged = new HashSet<string>();
        void LogOnce(Exception ex)
        {
            string key = ex.GetType().FullName + ": " + ex.Message;
            lock (logged) { if (logged.Count > 200 || !logged.Add(key)) return; }
            Log.Crash(ex);
        }

        // reads that fail in a row before stable is called unreadable (run as administrator, a new osu! version)
        public const int UnreadableAfter = 20;
        int stableMisses;

        // counts a read: true = something came back. Returns whether stable is now considered unreadable
        public static bool Unreadable(ref int misses, bool gotSomething)
        {
            misses = gotSomething ? 0 : Math.Min(misses + 1, UnreadableAfter);
            return misses >= UnreadableAfter;
        }

        bool firstLink = true;

        void SetLink(BsLink l)
        {
            if (link == l && !firstLink) return;      // the first answer is always reported
            firstLink = false;
            link = l;
            LinkChanged?.Invoke();
        }

        void Tick(DateTime now)
        {
            if (now >= nextScan) { nextScan = now + ScanEvery; procs = BsClients.Scan(); }
            var st = procs.FirstOrDefault(p => !p.Lazer);
            var lz = procs.FirstOrDefault(p => p.Lazer);
            StableRunning = st != null;
            LazerRunning = lz != null;
            if (lz != null) LazerExe = lz.Path;

            BsLink next = BsLink.Waiting;
            if (st != null) next = stableFailed ? BsLink.StableError : BsLink.Stable;
            if (lz != null) next = TickLazer(now);
            else lastLazer = null;
            if (st != null) TickStable(now, st); else StopStable();
            // lazer wins the label only when it is really followed; otherwise a running stable is what's connected
            if (lz != null && next != BsLink.Lazer && st != null && !stableFailed) next = BsLink.Stable;
            SetLink(next);
        }

        void StopStable()
        {
            if (stable != null) { stable.Dispose(); stable = null; }
            stableSince = DateTime.MinValue;
            lastStable = null;
            stableFailed = false;
            stableMisses = 0;
        }

        void TickStable(DateTime now, BsProcess p)
        {
            if (stableSince == DateTime.MinValue) stableSince = now;
            if (now - stableSince < Grace) return;      // right after it starts, osu!'s memory isn't reliable yet
            if (stable == null)
            {
                try { stable = new BsStableReader(); stableFailed = false; stableMisses = 0; }
                catch (Exception ex) { LogOnce(ex); stableFailed = true; return; }
            }
            BsStableSample s;
            try { s = stable.Read(); }
            catch (Exception ex) { LogOnce(ex); s = null; }
            // nothing readable for a while: say so instead of a green "following"
            stableFailed = Unreadable(ref stableMisses, s != null);
            if (s == null || !s.OnMapSelect || paused) return;
            if (string.IsNullOrWhiteSpace(s.Folder) || string.IsNullOrWhiteSpace(s.File)) return;
            string folder = s.Folder.TrimEnd(), file = s.File;
            if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            string key = folder + "\u0001" + file;      // folder AND file: two sets can have a difficulty with the same name
            if (key == lastStable) return;
            string songs = songsOf(p.Path);
            if (string.IsNullOrEmpty(songs)) return;
            string path;
            try { path = Path.Combine(songs, folder, file); } catch (ArgumentException) { return; }
            if (!File.Exists(path)) return;
            lastStable = key;
            Selected?.Invoke(path, BsClient.Stable);
        }

        BsLink TickLazer(DateTime now)
        {
            var snap = BsTosu.TryRead();
            if (snap == null || !snap.IsLazer)
            {
                if (snap == null)
                {
                    var plan = PlanHelper(BsTosuInstaller.Ready, tosuStarting, now >= nextTosu);
                    if (plan == BsLazerPlan.NeedsHelper) return BsLink.LazerNeedsHelper;
                    if (plan == BsLazerPlan.Start)
                    {
                        nextTosu = now + TosuRetry;
                        tosuStarting = true;
                        Task.Run(() =>
                        {
                            try { host.EnsureRunning(); }
                            catch (Exception ex) { Log.Crash(ex); }
                            finally { tosuStarting = false; }
                        });
                    }
                    return tosuStarting || (BsTosuInstaller.Ready && now < nextTosu) ? BsLink.LazerStarting : BsLink.LazerNoTosu;
                }
                return BsLink.LazerNoTosu;
            }
            if (!string.IsNullOrWhiteSpace(snap.SongsFolder)) LastFilesFolder = snap.SongsFolder;
            if (!snap.OnMapSelect || paused || string.IsNullOrEmpty(snap.BeatmapFile)) return BsLink.Lazer;
            string key = snap.Checksum.Length > 0 ? snap.Checksum : snap.BeatmapFile;
            if (key == lastLazer) return BsLink.Lazer;
            string staged;
            try { staged = BsStager.Stage(snap); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is BsParseException || ex is ArgumentException || ex is NotSupportedException)
            {
                lastLazer = key;        // a broken map isn't retried every tick
                return BsLink.Lazer;
            }
            lastLazer = key;
            Selected?.Invoke(staged, BsClient.Lazer);
            return BsLink.Lazer;
        }

        public void Dispose()
        {
            cts.Cancel();
            try { thread?.Join(2000); } catch { }
            StopStable();
            host.Dispose();
            cts.Dispose();
        }
    }
}
