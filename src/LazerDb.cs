// Adds a difficulty to the set of an osu!lazer map directly in lazer's database (client.realm), the way osu!beatsnap does.
// Ported from osu!beatsnap (MIT, (c) 2026 ISdook, https://github.com/ISdook/osu-beatsnap), which uses Realm (Apache-2.0).
// Every Realm type is used only in here and in LazerWriter below; BsLibs unpacks Realm from inside Pour.exe before first use.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Realms;
using Realms.Schema;

namespace Pour
{
    /// <summary>Everything needed to add one generated difficulty to the set of an existing osu!lazer difficulty.</summary>
    sealed class LazerDifficultyRequest
    {
        /// <summary>osu!lazer's data folder (the one holding client.realm and files\).</summary>
        public string LazerDataDirectory { get; set; } = "";
        /// <summary>MD5 of the original difficulty's .osu (osu!lazer's BeatmapInfo.MD5Hash; what tosu reports as checksum).</summary>
        public string OriginalMd5 { get; set; } = "";
        /// <summary>The generated .osu on disk, and the file name it gets inside the set.</summary>
        public string NewOsuPath { get; set; } = "";
        public string NewOsuFileName { get; set; } = "";
        /// <summary>Generated audio (null when the original audio is reused), and its file name inside the set.</summary>
        public string? NewAudioPath { get; set; }
        public string AudioFileName { get; set; } = "";
        public string DifficultyName { get; set; } = "";
        public float DrainRate { get; set; }
        public float CircleSize { get; set; }
        public float OverallDifficulty { get; set; }
        public float ApproachRate { get; set; }
        /// <summary>Speed of the new difficulty relative to the original (length is divided, BPM multiplied by it).</summary>
        public double Rate { get; set; } = 1.0;
        /// <summary>Star rating if known, else null (lazer then shows it after its own background processing).</summary>
        public double? StarRating { get; set; }
        public int TotalObjectCount { get; set; } = -1;
        public int EndTimeObjectCount { get; set; } = -1;
        public int PreviewTime { get; set; } = -1;
        /// <summary>Where the pre-write backup of client.realm goes (the newest few are kept).</summary>
        public string BackupDirectory { get; set; } = "";
        public int BackupsToKeep { get; set; } = 5;
    }

    sealed class LazerDifficultyResult
    {
        public Guid BeatmapId { get; set; }
        public string SetTitle { get; set; } = "";
        public string? BackupPath { get; set; }
        public ulong SchemaVersion { get; set; }
    }

    sealed class LazerSetFile { public string Name = ""; public string Hash = ""; }

    /// <summary>Thrown when the database is not one this writer can safely change (nothing has been written then).</summary>
    sealed class LazerDatabaseException : Exception
    {
        public LazerDatabaseException(string message, Exception? inner = null) : base(message, inner) { }

        /// <summary>True when lazer's database was read fine and the answer is "no" (a duplicate, a set being deleted, a map lazer
        /// doesn't have): its own Edit externally would not help either.</summary>
        public bool Final { get; private set; }

        public static LazerDatabaseException Refused(string message) => new LazerDatabaseException(message) { Final = true };
    }

    /// <summary>
    /// Adds a difficulty to an existing beatmap set directly in osu!lazer's realm database, so it shows up in the set right away
    /// (lazer refreshes from the database while running). Safety rules:
    /// <list type="bullet">
    /// <item>the realm file format must be the one this Realm build writes (never upgrade lazer's file);</item>
    /// <item>the database is opened with its own schema version (never bumped) and the same fallback pipe path lazer uses;</item>
    /// <item>a consistent backup copy is written before anything changes;</item>
    /// <item>the new difficulty is a copy of the original difficulty's record with only the differing fields replaced, so every
    /// field this code does not know about keeps a value lazer itself produced.</item>
    /// </list>
    /// </summary>
    static class LazerDatabase
    {
        public const string RealmFileName = "client.realm";

        /// <summary>osu!lazer's default data folder (<c>%APPDATA%\osu</c>), honouring a custom location in its storage.ini.</summary>
        public static string? FindDataDirectory(string? tosuFilesFolder = null)
        {
            // tosu reports lazer's file store (<data>\files): its parent is the data folder in use, custom locations included
            if (!string.IsNullOrWhiteSpace(tosuFilesFolder))
            {
                string? parent = Path.GetDirectoryName(Path.GetFullPath(tosuFilesFolder!).TrimEnd('\\', '/'));
                if (parent != null && File.Exists(Path.Combine(parent, RealmFileName))) return parent;
            }
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");
            string ini = Path.Combine(standard, "storage.ini");
            if (File.Exists(ini))
            {
                foreach (string line in File.ReadAllLines(ini))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim().Equals("FullPath", StringComparison.OrdinalIgnoreCase))
                    {
                        string custom = line.Substring(eq + 1).Trim();
                        if (custom.Length > 0 && File.Exists(Path.Combine(custom, RealmFileName))) return custom;
                    }
                }
            }
            return File.Exists(Path.Combine(standard, RealmFileName)) ? standard : null;
        }

        // ---- realm file format guard -----------------------------------------------------------------------------------

        /// <summary>
        /// The realm file-format version stored in the file header (bytes 20/21, the active one selected by bit 0 of byte 23).
        /// Returns -1 when the header cannot be read.
        /// </summary>
        public static int ReadFileFormatVersion(string realmPath)
        {
            try
            {
                using (var stream = new FileStream(realmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // realm-core header: uint64 top_ref[2]; char mnemonic[4] = "T-DB"; uint8 file_format[2]; uint8 reserved; uint8 flags
                    var header = new byte[24];
                    if (stream.Read(header, 0, header.Length) < 24) return -1;
                    if (header[16] != (byte)'T' || header[17] != (byte)'-' || header[18] != (byte)'D' || header[19] != (byte)'B') return -1;
                    int select = header[23] & 1;
                    return header[20 + select];
                }
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
        }

        /// <summary>File format written by the Realm build this assembly uses (measured on a fresh file the first time it is needed).</summary>
        public static int OwnFileFormatVersion()
        {
            lock (FormatGate)
            {
                if (_ownFormat != 0) return _ownFormat;
                string dir = Path.Combine(Path.GetTempPath(), "osu-beatsnap-realm-probe-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string probe = Path.Combine(dir, "probe.realm");
                    using (Realm.GetInstance(new RealmConfiguration(probe) { IsDynamic = true, FallbackPipePath = dir }))
                    {
                    }
                    _ownFormat = ReadFileFormatVersion(probe);
                    return _ownFormat;
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static readonly object FormatGate = new object();
        private static int _ownFormat;

        // ---- opening -----------------------------------------------------------------------------------------------------

        private static readonly Regex LastSetVersion = new Regex(@"last set version\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Opens lazer's realm dynamically with exactly its current schema version: a too-low version is rejected by Realm with a
        /// message naming the real one, which is then used. A higher one would be written into the file and lock lazer out.
        /// </summary>
        public static Realm OpenDynamic(string realmPath, out ulong schemaVersion)
        {
            if (!File.Exists(realmPath)) throw new LazerDatabaseException("osu!lazer's database was not found: " + realmPath);

            int fileFormat = ReadFileFormatVersion(realmPath);
            int ownFormat = OwnFileFormatVersion();
            if (fileFormat <= 0 || fileFormat != ownFormat)
                throw new LazerDatabaseException("osu!lazer's database uses file format " + fileFormat + ", this version of osu!beatsnap writes format " +
                                                 ownFormat + ". Nothing was changed (update osu!beatsnap or osu!lazer).");

            // the same named-pipe fallback folder osu!lazer configures, so both processes coordinate on the same file
            string pipes = Path.Combine(Path.GetTempPath(), "lazer");
            Directory.CreateDirectory(pipes);

            schemaVersion = 0;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var config = new RealmConfiguration(realmPath)
                {
                    IsDynamic = true,
                    SchemaVersion = schemaVersion,
                    FallbackPipePath = pipes,
                };
                try
                {
                    Realm realm = Realm.GetInstance(config);
                    schemaVersion = realm.Config.SchemaVersion;
                    return realm;
                }
                catch (Exception ex) when (attempt == 0 && LastSetVersion.IsMatch(ex.Message))
                {
                    schemaVersion = ulong.Parse(LastSetVersion.Match(ex.Message).Groups[1].Value, CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (!(ex is LazerDatabaseException))
                {
                    throw new LazerDatabaseException("osu!lazer's database could not be opened: " + ex.Message, ex);
                }
            }
            throw new LazerDatabaseException("osu!lazer's database could not be opened (schema version " + schemaVersion + ").");
        }

        // ---- the write ---------------------------------------------------------------------------------------------------

        public static LazerDifficultyResult AddDifficulty(LazerDifficultyRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!File.Exists(request.NewOsuPath)) throw new FileNotFoundException("generated .osu missing", request.NewOsuPath);
            if (request.NewAudioPath != null && !File.Exists(request.NewAudioPath)) throw new FileNotFoundException("generated audio missing", request.NewAudioPath);

            string realmPath = Path.Combine(request.LazerDataDirectory, RealmFileName);
            string filesRoot = Path.Combine(request.LazerDataDirectory, "files");

            using (Realm realm = OpenDynamic(realmPath, out ulong schemaVersion))
            {
                IRealmObject original = FindOriginal(realm, request.OriginalMd5);
                IRealmObject set = original.DynamicApi.Get<IRealmObject>("BeatmapSet")
                                   ?? throw new LazerDatabaseException("the original difficulty has no beatmap set");
                if (set.DynamicApi.Get<bool>("DeletePending")) throw LazerDatabaseException.Refused("the beatmap set is being deleted in osu!lazer");

                string osuHash = Sha256(request.NewOsuPath);
                string osuMd5 = Md5(request.NewOsuPath);
                if (realm.DynamicApi.All("Beatmap").Filter("MD5Hash == $0", osuMd5).Any())
                    throw LazerDatabaseException.Refused("this difficulty is already in osu!lazer");
                string? audioHash = request.NewAudioPath != null ? Sha256(request.NewAudioPath) : null;
                bool addAudio = audioHash != null;
                foreach (IEmbeddedObject usage in set.DynamicApi.GetList<IEmbeddedObject>("Files"))
                {
                    string name = usage.DynamicApi.Get<string>("Filename") ?? "";
                    if (string.Equals(name, request.NewOsuFileName, StringComparison.OrdinalIgnoreCase))
                        throw LazerDatabaseException.Refused("the set already contains \"" + name + "\"");
                    if (audioHash != null && string.Equals(name, request.AudioFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        string? existingHash = usage.DynamicApi.Get<IRealmObject>("File")?.DynamicApi.Get<string>("Hash");
                        if (!string.Equals(existingHash, audioHash, StringComparison.OrdinalIgnoreCase))
                            throw LazerDatabaseException.Refused("the set already has a different file called \"" + name + "\"");
                        addAudio = false; // the same audio is already there (another difficulty at this speed): share it
                    }
                }

                string backup = Backup(realm, request.BackupDirectory, request.BackupsToKeep);

                // files go into lazer's store first (content-addressed, so a later failure leaves only unused files behind)
                StoreFile(filesRoot, request.NewOsuPath, osuHash);
                if (addAudio) StoreFile(filesRoot, request.NewAudioPath!, audioHash!);

                Guid id = Guid.NewGuid();
                string setTitle = "";
                using (Transaction transaction = realm.BeginWrite())
                {
                    // metadata: a copy of the original's, with the new audio and preview point
                    IRealmObject? originalMetadata = original.DynamicApi.Get<IRealmObject>("Metadata");
                    IRealmObject metadata = (IRealmObject)realm.DynamicApi.CreateObject("BeatmapMetadata");
                    if (originalMetadata != null) CopyObject(realm, originalMetadata, metadata, Skip());
                    metadata.DynamicApi.Set("AudioFile", request.AudioFileName);
                    metadata.DynamicApi.Set("PreviewTime", request.PreviewTime);
                    setTitle = metadata.DynamicApi.Get<string>("Artist") + " - " + metadata.DynamicApi.Get<string>("Title");

                    // the difficulty: a copy of the original's record, then everything that differs
                    IRealmObject beatmap = (IRealmObject)realm.DynamicApi.CreateObject("Beatmap", id);
                    CopyObject(realm, original, beatmap, Skip("ID", "Metadata", "Scores"));
                    beatmap.DynamicApi.Set("Metadata", RealmValue.Object(metadata));
                    beatmap.DynamicApi.Set("BeatmapSet", RealmValue.Object(set));
                    beatmap.DynamicApi.Set("DifficultyName", request.DifficultyName);
                    beatmap.DynamicApi.Set("Hash", osuHash);
                    beatmap.DynamicApi.Set("MD5Hash", osuMd5);
                    beatmap.DynamicApi.Set("OnlineMD5Hash", "");
                    beatmap.DynamicApi.Set("OnlineID", -1);
                    beatmap.DynamicApi.Set("Status", -3); // BeatmapOnlineStatus.None: a local difficulty without a leaderboard
                    beatmap.DynamicApi.Set("StarRating", request.StarRating ?? -1.0);
                    double rate = request.Rate > 0 ? request.Rate : 1.0;
                    beatmap.DynamicApi.Set("Length", original.DynamicApi.Get<double>("Length") / rate);
                    beatmap.DynamicApi.Set("BPM", original.DynamicApi.Get<double>("BPM") * rate);
                    beatmap.DynamicApi.Set("TotalObjectCount", request.TotalObjectCount);
                    beatmap.DynamicApi.Set("EndTimeObjectCount", request.EndTimeObjectCount);
                    beatmap.DynamicApi.Set("LastLocalUpdate", DateTimeOffset.UtcNow);
                    beatmap.DynamicApi.Set("LastOnlineUpdate", RealmValue.Null);
                    beatmap.DynamicApi.Set("LastPlayed", RealmValue.Null);
                    beatmap.DynamicApi.Set("Hidden", false);

                    IEmbeddedObject? difficulty = beatmap.DynamicApi.Get<IEmbeddedObject>("Difficulty");
                    if (difficulty == null) throw new LazerDatabaseException("the copied difficulty has no difficulty settings");
                    difficulty.DynamicApi.Set("DrainRate", request.DrainRate);
                    difficulty.DynamicApi.Set("CircleSize", request.CircleSize);
                    difficulty.DynamicApi.Set("OverallDifficulty", request.OverallDifficulty);
                    difficulty.DynamicApi.Set("ApproachRate", request.ApproachRate);

                    IEmbeddedObject? userSettings = beatmap.DynamicApi.Get<IEmbeddedObject>("UserSettings");
                    userSettings?.DynamicApi.Set("Offset", 0.0);

                    set.DynamicApi.GetList<IRealmObject>("Beatmaps").Add(beatmap);

                    // file entries of the set
                    AddFileUsage(realm, set, osuHash, request.NewOsuFileName);
                    if (addAudio) AddFileUsage(realm, set, audioHash!, request.AudioFileName);

                    set.DynamicApi.Set("Hash", ComputeSetHash(set, filesRoot));
                    transaction.Commit();
                }

                return new LazerDifficultyResult { BeatmapId = id, SetTitle = setTitle, BackupPath = backup, SchemaVersion = schemaVersion };
            }
        }

        private static IRealmObject FindOriginal(Realm realm, string md5)
        {
            var matches = realm.DynamicApi.All("Beatmap").Filter("MD5Hash == $0", (md5 ?? "").ToLowerInvariant()).ToList();
            foreach (IRealmObject candidate in matches)
            {
                IRealmObject? set = candidate.DynamicApi.Get<IRealmObject>("BeatmapSet");
                if (set != null && !set.DynamicApi.Get<bool>("DeletePending")) return candidate;
            }
            throw LazerDatabaseException.Refused(matches.Count == 0
                ? "the original difficulty (md5 " + md5 + ") is not in osu!lazer's database"
                : "the original difficulty's set is being deleted in osu!lazer");
        }

        private static void AddFileUsage(Realm realm, IRealmObject set, string hash, string filename)
        {
            IList<IEmbeddedObject> usages = set.DynamicApi.GetList<IEmbeddedObject>("Files");
            foreach (IEmbeddedObject existing in usages)
            {
                if (string.Equals(existing.DynamicApi.Get<string>("Filename"), filename, StringComparison.OrdinalIgnoreCase))
                    throw LazerDatabaseException.Refused("the set already contains a file called \"" + filename + "\"");
            }
            IRealmObject file = (IRealmObject?)realm.DynamicApi.Find("File", hash) ?? (IRealmObject)realm.DynamicApi.CreateObject("File", hash);
            IEmbeddedObject usage = realm.DynamicApi.AddEmbeddedObjectToList(usages);
            usage.DynamicApi.Set("File", RealmValue.Object(file));
            usage.DynamicApi.Set("Filename", filename);
        }

        // ---- generic record copy -----------------------------------------------------------------------------------------

        private static HashSet<string> Skip(params string[] names) => new HashSet<string>(names, StringComparer.Ordinal);

        /// <summary>Copies every stored property of <paramref name="source"/> to <paramref name="target"/> (embedded objects deep, links shared).</summary>
        private static void CopyObject(Realm realm, IRealmObjectBase source, IRealmObjectBase target, HashSet<string> skip)
        {
            ObjectSchema schema = source.ObjectSchema!;
            foreach (Property property in schema)
            {
                if (skip.Contains(property.Name) || property.IsPrimaryKey) continue;
                PropertyType type = property.Type;
                if ((type & PropertyType.LinkingObjects) == PropertyType.LinkingObjects) continue; // backlinks are computed
                if ((type & (PropertyType.Set | PropertyType.Dictionary)) != 0) continue;           // none on beatmap records

                bool isObject = (type & ~PropertyType.Flags) == PropertyType.Object;
                if ((type & PropertyType.Array) == PropertyType.Array)
                {
                    if (!isObject)
                    {
                        IList<RealmValue> from = source.DynamicApi.GetList<RealmValue>(property.Name);
                        IList<RealmValue> to = target.DynamicApi.GetList<RealmValue>(property.Name);
                        foreach (RealmValue value in from) to.Add(value);
                    }
                    else if (IsEmbedded(realm, property.ObjectType))
                    {
                        IList<IEmbeddedObject> from = source.DynamicApi.GetList<IEmbeddedObject>(property.Name);
                        IList<IEmbeddedObject> to = target.DynamicApi.GetList<IEmbeddedObject>(property.Name);
                        foreach (IEmbeddedObject item in from)
                            CopyObject(realm, item, realm.DynamicApi.AddEmbeddedObjectToList(to), Skip());
                    }
                    else
                    {
                        IList<IRealmObject> from = source.DynamicApi.GetList<IRealmObject>(property.Name);
                        IList<IRealmObject> to = target.DynamicApi.GetList<IRealmObject>(property.Name);
                        foreach (IRealmObject item in from) to.Add(item);
                    }
                    continue;
                }

                if (isObject)
                {
                    if (IsEmbedded(realm, property.ObjectType))
                    {
                        IEmbeddedObject? from = source.DynamicApi.Get<IEmbeddedObject>(property.Name);
                        if (from == null) continue;
                        IEmbeddedObject to = realm.DynamicApi.CreateEmbeddedObjectForProperty(target, property.Name);
                        CopyObject(realm, from, to, Skip());
                    }
                    else
                    {
                        target.DynamicApi.Set(property.Name, source.DynamicApi.Get<RealmValue>(property.Name));
                    }
                    continue;
                }

                target.DynamicApi.Set(property.Name, source.DynamicApi.Get<RealmValue>(property.Name));
            }
        }

        private static bool IsEmbedded(Realm realm, string? className)
            => className != null && realm.Schema.TryFindObjectSchema(className, out ObjectSchema? schema) && schema != null
               && schema.BaseType == ObjectSchema.ObjectType.EmbeddedObject;

        // ---- reading a set (nothing is written) ---------------------------------------------------------------------------

        /// <summary>The files of the set that holds the difficulty with this MD5: name inside the set and content hash.</summary>
        public static List<LazerSetFile> ReadSetFiles(string dataDirectory, string md5)
        {
            string realmPath = Path.Combine(dataDirectory, RealmFileName);
            using (Realm realm = OpenDynamic(realmPath, out _))
            {
                IRealmObject original = FindOriginal(realm, md5);
                IRealmObject set = original.DynamicApi.Get<IRealmObject>("BeatmapSet") ?? throw new LazerDatabaseException("the difficulty has no beatmap set");
                var files = new List<LazerSetFile>();
                foreach (IEmbeddedObject usage in set.DynamicApi.GetList<IEmbeddedObject>("Files"))
                {
                    string name = usage.DynamicApi.Get<string>("Filename") ?? "";
                    string? hash = usage.DynamicApi.Get<IRealmObject>("File")?.DynamicApi.Get<string>("Hash");
                    if (name.Length > 0 && !string.IsNullOrEmpty(hash)) files.Add(new LazerSetFile { Name = name, Hash = hash! });
                }
                return files;
            }
        }

        /// <summary>The MD5 of any difficulty in the database (for a read-only check), or null.</summary>
        public static string? SampleMd5(string dataDirectory)
        {
            using (Realm realm = OpenDynamic(Path.Combine(dataDirectory, RealmFileName), out _))
            {
                foreach (IRealmObject b in realm.DynamicApi.All("Beatmap"))
                {
                    string? md5 = b.DynamicApi.Get<string>("MD5Hash");
                    if (!string.IsNullOrEmpty(md5)) return md5;
                }
                return null;
            }
        }

        // ---- backup ------------------------------------------------------------------------------------------------------

        private static string Backup(Realm realm, string directory, int keep)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new LazerDatabaseException("no backup folder configured; nothing was changed");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "client-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".realm");
            if (File.Exists(path)) path = Path.Combine(directory, "client-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".realm");
            try
            {
                realm.WriteCopy(new RealmConfiguration(path) { IsDynamic = true, SchemaVersion = realm.Config.SchemaVersion });
            }
            catch (Exception ex)
            {
                throw new LazerDatabaseException("the backup of osu!lazer's database failed, so nothing was changed: " + ex.Message, ex);
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new LazerDatabaseException("the backup of osu!lazer's database is empty; nothing was changed");

            foreach (string old in Directory.GetFiles(directory, "client-*.realm").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Math.Max(1, keep)))
            {
                try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { if (File.Exists(old + ".lock")) File.Delete(old + ".lock"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return path;
        }

        // ---- files -------------------------------------------------------------------------------------------------------

        /// <summary>osu!lazer's content-addressed store: files\a\ab\abcdef… (lower-case SHA-256).</summary>
        public static string StoragePath(string filesRoot, string hash) => Path.Combine(filesRoot, hash.Substring(0, 1), hash.Substring(0, 2), hash);

        private static void StoreFile(string filesRoot, string source, string hash)
        {
            string target = StoragePath(filesRoot, hash);
            if (File.Exists(target) && string.Equals(Sha256(target), hash, StringComparison.Ordinal)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string temp = target + ".beatsnap-tmp";
            File.Copy(source, temp, overwrite: true);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
        }

        /// <summary>Same as lazer's ComputeHash: SHA-256 over the set's .osu files concatenated in file name order.</summary>
        private static string ComputeSetHash(IRealmObject set, string filesRoot)
        {
            var parts = new List<(string Name, string Hash)>();
            foreach (IEmbeddedObject usage in set.DynamicApi.GetList<IEmbeddedObject>("Files"))
            {
                string name = usage.DynamicApi.Get<string>("Filename") ?? "";
                if (!name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)) continue;
                IRealmObject? file = usage.DynamicApi.Get<IRealmObject>("File");
                string? hash = file?.DynamicApi.Get<string>("Hash");
                if (!string.IsNullOrEmpty(hash)) parts.Add((name, hash!));
            }
            using (var sha = SHA256.Create())
            using (var all = new MemoryStream())
            {
                foreach (var (_, hash) in parts.OrderBy(p => p.Name, StringComparer.InvariantCulture))
                {
                    string path = StoragePath(filesRoot, hash);
                    if (!File.Exists(path)) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    all.Write(bytes, 0, bytes.Length);
                }
                all.Position = 0;
                return Hex(sha.ComputeHash(all));
            }
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return Hex(sha.ComputeHash(stream));
        }

        public static string Md5(string path)
        {
            using (var md5 = MD5.Create())
            using (var stream = File.OpenRead(path))
                return Hex(md5.ComputeHash(stream));
        }

        private static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}

namespace Pour
{
    // the only door to LazerDatabase: makes sure Realm is unpacked and loadable first
    static class LazerWriter
    {
        public static string BackupDir = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Pour", "lazer-backups");

        // Realm's native library is 64-bit only
        public static bool Available => System.Environment.Is64BitProcess;

        public sealed class Outcome { public bool Success, Final; public string Message = ""; public string? Backup; public string? SetTitle; }

        // Realm posts work back to the synchronization context of the thread that opened it; a window's thread would hand it to the
        // message loop and crash. So it always runs on a plain thread of its own
        static T OnPlainThread<T>(System.Func<T> work)
        {
            T result = default(T)!;
            System.Exception? failed = null;
            var t = new System.Threading.Thread(() =>
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(null);
                try { result = work(); } catch (System.Exception ex) { failed = ex; }
            }) { IsBackground = true, Name = "lazer database" };
            t.Start();
            t.Join();
            if (failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
            return result;
        }

        public static Outcome Add(LazerDifficultyRequest request)
        {
            if (!Available) return new Outcome { Message = "this needs 64-bit Windows" };
            try
            {
                BsLibs.InstallRealm();
                return OnPlainThread(() => Run(request));
            }
            catch (LazerDatabaseException ex) { return new Outcome { Message = ex.Message, Final = ex.Final }; }
            catch (System.Exception ex) when (ex is System.IO.IOException || ex is System.UnauthorizedAccessException || ex is System.DllNotFoundException
                || ex is System.BadImageFormatException || ex is System.TypeInitializationException || ex is System.InvalidOperationException
                || ex is System.IO.FileNotFoundException || ex is System.FormatException)
            {
                Log.Crash(ex);
                return new Outcome { Message = ex.Message };
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static Outcome Run(LazerDifficultyRequest request)
        {
            var r = LazerDatabase.AddDifficulty(request);
            return new Outcome { Success = true, Message = "added", Backup = r.BackupPath, SetTitle = r.SetTitle };
        }

        // for the self test: proves Realm's native library loads
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static int OwnFormat() { BsLibs.InstallRealm(); return OnPlainThread(() => LazerDatabase.OwnFileFormatVersion()); }

        // the files of a lazer set, read from the database without changing it; null and the reason when it can't be
        public static List<LazerSetFile>? ReadSet(string dataDir, string md5, out string error)
        {
            error = "";
            try
            {
                BsLibs.InstallRealm();
                return OnPlainThread(() => LazerDatabase.ReadSetFiles(dataDir, md5));
            }
            catch (LazerDatabaseException ex) { error = ex.Message; }
            catch (System.Exception ex) when (ex is System.IO.IOException || ex is System.UnauthorizedAccessException || ex is System.DllNotFoundException
                || ex is System.BadImageFormatException || ex is System.TypeInitializationException || ex is System.InvalidOperationException || ex is System.IO.FileNotFoundException)
            { Log.Crash(ex); error = ex.Message; }
            return null;
        }

        public static string? SampleMd5(string dataDir) { BsLibs.InstallRealm(); return OnPlainThread(() => LazerDatabase.SampleMd5(dataDir)); }

        public static int FileFormat(string realmPath) => LazerDatabase.ReadFileFormatVersion(realmPath);
        public static string? DataDir(string? filesFolder) => LazerDatabase.FindDataDirectory(filesFolder);
        public static string Md5(string path) => LazerDatabase.Md5(path);
    }
}
