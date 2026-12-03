using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Pour
{
    // ---------------------------------------------------------------- .osk files and working copies
    static class OsuSkinArchive
    {
        // settable: tests keep everything in their own temp folder
        public static string WorkRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pour", "osu-convert");

        public static string NewWork()
        {
            string dir = Path.Combine(WorkRoot, "work-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void CleanTemp(DateTime? now = null)
        {
            try
            {
                if (!Directory.Exists(WorkRoot)) return;
                var limit = (now ?? DateTime.UtcNow).AddHours(-1);
                foreach (var d in Directory.EnumerateDirectories(WorkRoot, "work-*"))
                    if (Directory.GetCreationTimeUtc(d) < limit) Delete(d);
            }
            catch { }
        }

        public static void Delete(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var a = File.GetAttributes(f);
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(dir, true);
            }
            catch { }
        }

        static string Tar => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");

        // runs a tool without a window; cancelling kills it
        public static int Run(string exe, string args, string workDir, CancellationToken ct, out string output, int timeoutMs = 180000)
        {
            var text = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = new Process { StartInfo = psi })
            {
                DataReceivedEventHandler take = (o, e) => { if (e.Data != null) lock (text) if (text.Length < 200000) text.AppendLine(e.Data); };
                p.OutputDataReceived += take;
                p.ErrorDataReceived += take;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                var watch = Stopwatch.StartNew();
                while (!p.WaitForExit(100))
                {
                    if (ct.IsCancellationRequested || watch.ElapsedMilliseconds > timeoutMs)
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch { }
                        ct.ThrowIfCancellationRequested();
                        output = "timed out";
                        return -1;
                    }
                }
                p.WaitForExit();
                lock (text) output = text.ToString();
                return p.ExitCode;
            }
        }

        static void PowerShell(string script, string workDir, CancellationToken ct)
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';" + script));
            int code = Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded, workDir, ct, out var output, 300000);
            if (code != 0) throw new Exception("Windows couldn't handle this archive.");
        }

        static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

        static int FileCount(string dir) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() : 0;

        // unpacks a .osk / .zip into destDir and lifts Skin/Skin/skin.ini nesting
        public static void Extract(string archive, string destDir, CancellationToken ct = default(CancellationToken))
        {
            var names = ZipCheck.Names(archive);
            if (names != null && names.Any(ZipCheck.Unsafe)) throw new Exception("This archive has paths that would unpack outside the skin folder.");
            int expected = names?.Where(n => !n.EndsWith("/")).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;

            destDir = Path.GetFullPath(destDir).TrimEnd('\\', '/');
            Directory.CreateDirectory(destDir);
            string zip = destDir + "_src.zip";
            try
            {
                File.Copy(archive, zip, true);
                File.SetAttributes(zip, FileAttributes.Normal);
                int code = -1;
                if (File.Exists(Tar)) code = Run(Tar, "-xf \"" + zip + "\" -C \"" + destDir + "\"", destDir, ct, out _);
                // tar can't write some non-English file names: PowerShell can
                if (code != 0 || FileCount(destDir) < expected)
                {
                    Delete(destDir);
                    Directory.CreateDirectory(destDir);
                    PowerShell("Expand-Archive -LiteralPath " + Ps(zip) + " -DestinationPath " + Ps(destDir) + " -Force", Path.GetDirectoryName(destDir), ct);
                }
                if (!OsuPaths.IsValidSkinDir(destDir)) throw new Exception("Archive does not look like an osu! skin.");
                OsuPaths.FlattenSkinDirectoryIfNested(destDir);
            }
            finally { try { File.Delete(zip); } catch { } }
        }

        // a private, flat copy of a skin folder or archive
        public static void Open(string source, string destDir, CancellationToken ct = default(CancellationToken))
        {
            if (Directory.Exists(source))
            {
                CopyTree(source, destDir, ct);
                if (!OsuPaths.IsValidSkinDir(destDir)) throw new Exception("That folder doesn't look like an osu! skin.");
                OsuPaths.FlattenSkinDirectoryIfNested(destDir);
            }
            else if (File.Exists(source)) Extract(source, destDir, ct);
            else throw new FileNotFoundException("The skin is no longer there: " + Path.GetFileName(source));
        }

        public static void CopyTree(string src, string dst, CancellationToken ct = default(CancellationToken))
        {
            Directory.CreateDirectory(dst);
            string root = Path.GetFullPath(src).TrimEnd('\\', '/');
            foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(dst, d.Substring(root.Length + 1)));
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                string to = Path.Combine(dst, f.Substring(root.Length + 1));
                File.Copy(f, to, true);
                var a = File.GetAttributes(to);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(to, a & ~FileAttributes.ReadOnly);
            }
        }

        // packs the contents of a skin folder into a .osk (a plain zip), replacing one already there
        public static void Pack(string skinDir, string oskPath, CancellationToken ct = default(CancellationToken))
        {
            skinDir = Path.GetFullPath(skinDir).TrimEnd('\\', '/');
            var expected = OsuSkinManifest.Files(skinDir)
                .Where(f => !f.StartsWith(".") && (File.GetAttributes(OsuSkinManifest.Full(skinDir, f)) & FileAttributes.Hidden) == 0).ToList();
            if (expected.Count == 0) throw new Exception("There is nothing to pack.");

            string work = NewWork();
            try
            {
                string zip = Path.Combine(work, "pack.zip");
                bool Complete()
                {
                    var names = ZipCheck.Names(zip);
                    if (names == null) return false;
                    var have = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
                    return expected.All(have.Contains);
                }

                // tar is quick, but Windows' copy crashes on names outside the system code page
                bool plain = (skinDir + zip + string.Concat(expected)).All(c => c < 128);
                if (plain && File.Exists(Tar)) Run(Tar, "-a -cf \"" + zip + "\" -C \"" + skinDir + "\" *", work, ct, out _, 300000);
                if (!Complete())
                {
                    try { File.Delete(zip); } catch { }
                    PowerShell("Add-Type -AssemblyName System.IO.Compression.FileSystem;[System.IO.Compression.ZipFile]::CreateFromDirectory(" + Ps(skinDir) + "," + Ps(zip) + ")", work, ct);
                    if (!Complete()) throw new Exception("Couldn't pack the skin into a .osk.");
                }
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(oskPath)));
                File.Copy(zip, oskPath, true);
            }
            finally { Delete(work); }
        }

        // just the skin.ini text from inside an archive, for the skin list
        public static string ReadIni(string archive)
        {
            string work = null;
            try
            {
                var name = ZipCheck.Names(archive)?.Where(n => Path.GetFileName(n).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n.Length).FirstOrDefault();
                if (name == null || name.IndexOfAny(new[] { '*', '?', '[', '"' }) >= 0 || name.Any(c => c > 127) || !File.Exists(Tar)) return null;
                work = NewWork();
                if (Run(Tar, "-xf \"" + Path.GetFullPath(archive) + "\" -C \"" + work + "\" \"" + name + "\"", work, CancellationToken.None, out _, 20000) != 0) return null;
                string got = OsuSkinManifest.Full(work, name);
                return File.Exists(got) ? File.ReadAllText(got) : null;
            }
            catch { return null; }
            finally { Delete(work); }
        }
    }

    // ---------------------------------------------------------------- backups of skins changed in place
    sealed class SkinBackup
    {
        public string Dir, Name, Original;
        public bool IsFolder;
        public DateTime Created;
        public long Bytes;          // worked out once, when the backup is made
    }

    static class OsuSkinBackups
    {
        public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "osu-skin-backups");

        // deleted things go to the Recycle Bin; tests swap this for a plain delete
        public static Action<string> Trash = path =>
        {
            if (Directory.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (File.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        };

        public static SkinBackup Create(string target, CancellationToken ct = default(CancellationToken))
        {
            bool folder = Directory.Exists(target);
            target = Path.GetFullPath(target).TrimEnd('\\', '/');
            string name = folder ? Path.GetFileName(target) : Path.GetFileNameWithoutExtension(target);
            var now = DateTime.Now;
            string id = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "_" + OsuSkinConverter.SafeName(name, 60);
            string dir = Path.Combine(Root, id);
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(Root, id + "_" + i);
            try
            {
                if (folder) OsuSkinArchive.CopyTree(target, Path.Combine(dir, "skin"), ct);
                else
                {
                    Directory.CreateDirectory(Path.Combine(dir, "file"));
                    File.Copy(target, Path.Combine(dir, "file", Path.GetFileName(target)), false);
                }
                long bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                File.WriteAllLines(Path.Combine(dir, "backup.ini"), new[]
                {
                    "name=" + name, "original=" + target, "kind=" + (folder ? "folder" : "file"),
                    "created=" + now.Ticks.ToString(CultureInfo.InvariantCulture), "bytes=" + bytes.ToString(CultureInfo.InvariantCulture)
                }, Encoding.UTF8);
            }
            catch { OsuSkinArchive.Delete(dir); throw; }
            return Read(dir);
        }

        static SkinBackup Read(string dir)
        {
            string ini = Path.Combine(dir, "backup.ini");
            if (!File.Exists(ini)) return null;
            var b = new SkinBackup { Dir = dir };
            foreach (var line in File.ReadAllLines(ini, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1);
                if (k == "name") b.Name = v;
                else if (k == "original") b.Original = v;
                else if (k == "kind") b.IsFolder = v == "folder";
                else if (k == "bytes" && long.TryParse(v, out var n) && n > 0) b.Bytes = n;
                else if (k == "created" && long.TryParse(v, out var t) && t > 0 && t < DateTime.MaxValue.Ticks) b.Created = new DateTime(t);
            }
            return string.IsNullOrEmpty(b.Original) ? null : b;
        }

        public static List<SkinBackup> List()
        {
            var list = new List<SkinBackup>();
            try
            {
                if (Directory.Exists(Root))
                    foreach (var d in Directory.EnumerateDirectories(Root))
                        try { var b = Read(d); if (b != null) list.Add(b); } catch { }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return list.OrderByDescending(b => b.Created).ToList();
        }

        // puts the saved copy back where it came from; what was there goes to the Recycle Bin
        public static void Restore(SkinBackup b)
        {
            if (b.IsFolder)
            {
                string saved = Path.Combine(b.Dir, "skin");
                if (!Directory.Exists(saved)) throw new Exception("The backup is missing its files.");
                OsuSkinConverter.ReplaceFolder(saved, b.Original, Trash, CancellationToken.None);
            }
            else
            {
                string saved = Path.Combine(b.Dir, "file", Path.GetFileName(b.Original));
                if (!File.Exists(saved)) throw new Exception("The backup is missing its file.");
                Directory.CreateDirectory(Path.GetDirectoryName(b.Original));
                if (File.Exists(b.Original)) Trash(b.Original);
                File.Copy(saved, b.Original, true);
            }
        }

        public static void Delete(SkinBackup b) => Trash(b.Dir);
    }

    // ---------------------------------------------------------------- the converter
    sealed class SkinSlot
    {
        public string Path;         // a preset folder, skin folder or .osk
        public string Label;        // used in the new skin's name
        public SkinSlot(string path, string label) { Path = path; Label = label; }
    }

    sealed class ConvertRequest
    {
        public List<string> Targets = new List<string>();
        public Dictionary<SkinPart, SkinSlot> Slots = new Dictionary<SkinPart, SkinSlot>();
        public TweakSet Tweaks = new TweakSet();
        public bool InPlace;
        public string Name;             // single new copy only; empty = automatic
        public bool ToStable, ToOsk;
        public string StableSkinsDir, OskDir, FfmpegExe;
    }

    sealed class ConvertResult
    {
        public string Target, Name, FolderPath, OskPath, Error;
        public SkinBackup Backup;
        public List<string> Notes = new List<string>();
        public bool Ok => Error == null;
    }

    static class OsuSkinConverter
    {
        public static string SafeName(string raw, int max = 100)
        {
            string n = raw ?? "";
            foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            n = n.Trim().TrimStart('.', '_').Trim();
            if (n.Length > max) n = n.Substring(0, max);
            n = n.TrimEnd('.', ' ');
            if (n.Length == 0 || n.Equals("Default", StringComparison.OrdinalIgnoreCase) || n.Equals("User", StringComparison.OrdinalIgnoreCase)) n = "Converted skin";
            return n;
        }

        public static string Tag(ConvertRequest r)
        {
            var labels = r.Slots.Values.Select(v => v.Label).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (labels.Count == 1) return labels[0].Length > 40 ? labels[0].Substring(0, 40).Trim() : labels[0];
            if (labels.Count > 1) return "Mix";
            return r.Tweaks.Any ? "Tweaked" : "Copy";
        }

        public static string AutoName(ConvertRequest r, string targetName) => targetName + " [" + Tag(r) + "]";

        // null when the request can run
        public static string Problem(ConvertRequest r)
        {
            if (r.Targets.Count == 0) return "Pick a skin to convert";
            if (r.Slots.Count == 0 && !r.Tweaks.Any) return "Pick a preset, a skin to mix from, or a tweak";
            if (!r.InPlace)
            {
                if (!r.ToStable && !r.ToOsk) return "Switch on osu! stable or .osk output";
                if (r.ToStable && string.IsNullOrWhiteSpace(r.StableSkinsDir)) return "osu! stable's Skins folder wasn't found";
            }
            if (r.ToOsk && string.IsNullOrWhiteSpace(r.OskDir)) return "No folder for .osk files";
            if (r.Tweaks.NeedsFfmpeg && (string.IsNullOrEmpty(r.FfmpegExe) || !File.Exists(r.FfmpegExe))) return "Volume changes need ffmpeg, which Pour is still setting up";
            return null;
        }

        sealed class Source { public string Dir; public OsuSkinIni Ini; public SkinPrefixes Prefixes; public List<string> Files; }

        public static List<ConvertResult> Run(ConvertRequest r, Action<string, double> progress, CancellationToken ct)
        {
            string problem = Problem(r);
            if (problem != null) throw new InvalidOperationException(problem);
            progress = progress ?? ((a, b) => { });
            var results = new List<ConvertResult>();
            string shared = OsuSkinArchive.NewWork();
            try
            {
                // each donor is opened once, however many skins it goes onto
                var sources = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
                foreach (var slot in r.Slots.Values)
                {
                    if (sources.ContainsKey(slot.Path)) continue;
                    progress("Reading " + slot.Label + "…", 0);
                    string dir = Path.Combine(shared, "from-" + sources.Count);
                    OsuSkinArchive.Open(slot.Path, dir, ct);
                    var ini = OsuSkinIni.FindIn(dir) is string p ? OsuSkinIni.Load(p) : null;
                    sources[slot.Path] = new Source { Dir = dir, Ini = ini, Prefixes = SkinPrefixes.From(ini), Files = OsuSkinManifest.Files(dir) };
                }

                for (int i = 0; i < r.Targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string target = r.Targets[i];
                    var entry = Directory.Exists(target) ? Path.GetFileName(target.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(target);
                    var res = new ConvertResult { Target = target, Name = entry };
                    int n = i;
                    Action<string, double> step = (msg, part) => progress((r.Targets.Count > 1 ? (n + 1) + "/" + r.Targets.Count + " · " : "") + msg, (n + part) / r.Targets.Count);
                    try { One(r, target, entry, sources, res, step, ct); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Log.Crash(ex); res.Error = ex.Message; }
                    results.Add(res);
                }
                progress("Done", 1);
                return results;
            }
            finally { OsuSkinArchive.Delete(shared); }
        }

        static void One(ConvertRequest r, string target, string display, Dictionary<string, Source> sources, ConvertResult res, Action<string, double> step, CancellationToken ct)
        {
            string work = OsuSkinArchive.NewWork();
            try
            {
                string skin = Path.Combine(work, "skin");
                step("Opening " + display + "…", 0.05);
                OsuSkinArchive.Open(target, skin, ct);
                var ini = OsuSkinIni.LoadOrNew(skin, display);

                step("Swapping elements…", 0.3);
                Swap(skin, ini, r.Slots.ToDictionary(kv => kv.Key, kv => sources[kv.Value.Path].Dir), ct);

                step("Applying tweaks…", 0.5);
                r.Tweaks.Apply(skin, ini, r.FfmpegExe, res.Notes, ct);

                string name = display;
                if (!r.InPlace)
                {
                    string wanted = SafeName(r.Targets.Count == 1 && !string.IsNullOrWhiteSpace(r.Name) ? r.Name : AutoName(r, display));
                    name = FreeName(wanted, r.ToStable ? r.StableSkinsDir : null, r.ToOsk ? r.OskDir : null);
                    ini.Name = name;
                }
                ini.EnsureGeneral();
                if (ini.Changed) ini.SaveIn(skin);
                res.Name = name;
                ct.ThrowIfCancellationRequested();

                if (r.InPlace) WriteInPlace(r, target, skin, work, res, step, ct);
                else WriteCopy(r, name, skin, work, res, step, ct);
            }
            finally { OsuSkinArchive.Delete(work); }
        }

        // replaces whole groups: everything the target had in a group goes (every extension, @2x and frame),
        // then the donor's files and only that group's skin.ini keys come in
        public static void Swap(string targetDir, OsuSkinIni ini, Dictionary<SkinPart, string> donors, CancellationToken ct = default(CancellationToken))
        {
            if (donors.Count == 0) return;
            var replaced = donors.Keys.Aggregate(SkinPart.None, (a, b) => a | b);
            var prefixes = SkinPrefixes.From(ini);
            foreach (var f in OsuSkinManifest.Files(targetDir))
            {
                var parts = OsuSkinManifest.Classify(f, prefixes);
                // a file another, untouched group also uses stays
                if ((parts & replaced) != 0 && (parts & ~replaced) == 0) File.Delete(OsuSkinManifest.Full(targetDir, f));
            }

            var incoming = new List<Tuple<string, string>>();
            foreach (var kv in donors)
            {
                var donorIni = OsuSkinIni.FindIn(kv.Value) is string p ? OsuSkinIni.Load(p) : null;
                var donorPrefixes = SkinPrefixes.From(donorIni);
                foreach (var f in OsuSkinManifest.Files(kv.Value))
                    if ((OsuSkinManifest.Classify(f, donorPrefixes) & kv.Key) != 0) incoming.Add(Tuple.Create(kv.Value, f));

                // the group's keys become exactly the donor's: one it doesn't set goes back to osu!'s default
                foreach (var key in OsuSkinManifest.IniKeys(kv.Key))
                {
                    string v = donorIni?.Get(key.Item1, key.Item2);
                    if (v == null) ini.Remove(key.Item1, key.Item2);
                    else ini.Set(key.Item1, key.Item2, v);
                }
            }

            // leftovers under a font folder the target never used would otherwise mix with the new files
            var elements = new HashSet<string>(incoming.Select(t => OsuSkinManifest.ElementKey(t.Item2)));
            foreach (var f in OsuSkinManifest.Files(targetDir))
                if (elements.Contains(OsuSkinManifest.ElementKey(f)) && (OsuSkinManifest.Classify(f, prefixes) & ~replaced) == 0)
                    File.Delete(OsuSkinManifest.Full(targetDir, f));

            foreach (var t in incoming)
            {
                ct.ThrowIfCancellationRequested();
                string to = OsuSkinManifest.Full(targetDir, t.Item2);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(OsuSkinManifest.Full(t.Item1, t.Item2), to, true);
            }
        }

        static string FreeName(string wanted, string stableDir, string oskDir)
        {
            string name = wanted;
            for (int i = 2; Taken(name, stableDir, oskDir); i++) name = wanted + " (" + i + ")";
            return name;
        }

        static bool Taken(string name, string stableDir, string oskDir)
        {
            if (stableDir != null && (Directory.Exists(Path.Combine(stableDir, name)) || File.Exists(Path.Combine(stableDir, name)))) return true;
            return oskDir != null && File.Exists(Path.Combine(oskDir, name + ".osk"));
        }

        static void WriteCopy(ConvertRequest r, string name, string skin, string work, ConvertResult res, Action<string, double> step, CancellationToken ct)
        {
            string packed = null, staging = null;
            try
            {
                if (r.ToOsk)
                {
                    step("Packing .osk…", 0.65);
                    packed = Path.Combine(work, "out.osk");
                    OsuSkinArchive.Pack(skin, packed, ct);
                }
                if (r.ToStable)
                {
                    step("Copying into osu! Skins…", 0.85);
                    staging = Path.Combine(r.StableSkinsDir, ".pour-new-" + Guid.NewGuid().ToString("N"));
                    OsuSkinArchive.CopyTree(skin, staging, ct);
                }
                ct.ThrowIfCancellationRequested();
                // nothing visible appears until both are ready
                if (staging != null)
                {
                    string dest = Path.Combine(r.StableSkinsDir, name);
                    Directory.Move(staging, dest);
                    res.FolderPath = dest;
                }
                if (packed != null)
                {
                    Directory.CreateDirectory(r.OskDir);
                    string dest = Path.Combine(r.OskDir, name + ".osk");
                    File.Move(packed, dest);
                    res.OskPath = dest;
                }
            }
            finally { if (staging != null) OsuSkinArchive.Delete(staging); }
        }

        static void WriteInPlace(ConvertRequest r, string target, string skin, string work, ConvertResult res, Action<string, double> step, CancellationToken ct)
        {
            bool folder = Directory.Exists(target);
            step("Backing up…", 0.6);
            var backup = OsuSkinBackups.Create(target, ct);
            bool written = false;
            try
            {
                if (folder)
                {
                    step("Replacing the skin…", 0.8);
                    ReplaceFolder(skin, target, OsuSkinArchive.Delete, ct);
                    res.FolderPath = target;
                }
                else
                {
                    step("Packing .osk…", 0.8);
                    string packed = Path.Combine(work, "out.osk");
                    OsuSkinArchive.Pack(skin, packed, ct);
                    ct.ThrowIfCancellationRequested();
                    File.Copy(packed, target, true);
                    res.OskPath = target;
                }
                written = true;
                res.Backup = backup;
            }
            finally { if (!written) OsuSkinArchive.Delete(backup.Dir); }

            if (r.ToOsk && folder)
            {
                step("Exporting .osk…", 0.9);
                string name = FreeName(SafeName(res.Name), null, r.OskDir);
                string dest = Path.Combine(r.OskDir, name + ".osk");
                OsuSkinArchive.Pack(skin, dest, ct);
                res.OskPath = dest;
            }
        }

        // swaps a folder for a new one in two renames, so a half-written skin is never left behind
        public static void ReplaceFolder(string content, string target, Action<string> discard, CancellationToken ct)
        {
            target = Path.GetFullPath(target).TrimEnd('\\', '/');
            string parent = Path.GetDirectoryName(target);
            Directory.CreateDirectory(parent);
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string staging = Path.Combine(parent, ".pour-new-" + id);
            string old = Path.Combine(parent, ".pour-old-" + id + " " + Path.GetFileName(target));
            try
            {
                OsuSkinArchive.CopyTree(content, staging, ct);
                ct.ThrowIfCancellationRequested();
                bool had = Directory.Exists(target);
                if (had)
                {
                    try { Directory.Move(target, old); }
                    catch (IOException) { throw new Exception("The skin folder is in use. Switch to another skin in osu! and try again."); }
                }
                try { Directory.Move(staging, target); }
                catch { if (had) Directory.Move(old, target); throw; }
                if (had) try { discard(old); } catch (Exception ex) { Log.Crash(ex); }
            }
            finally { OsuSkinArchive.Delete(staging); }
        }
    }
}
