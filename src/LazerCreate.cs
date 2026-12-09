using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Pour
{
    // Create map for a map picked in osu!lazer. Like osu!beatsnap (MIT, (c) 2026 ISdook): the new difficulty goes straight into the
    // same set in lazer's database (a backup of client.realm first); if lazer's database isn't one it may write, lazer's own
    // "Edit externally" folder is used instead (the set is mounted in %TEMP%; "Finish editing and import changes" re-imports it).

    // finds the folder lazer mounts for "Edit externally": 64 hex characters in %TEMP%, holding an .osu with the same MD5 (or, failing
    // that, the same artist, title and mapper)
    static class BsLazerMounts
    {
        static readonly System.Text.RegularExpressions.Regex SetHash = new System.Text.RegularExpressions.Regex("^[0-9a-fA-F]{64}$");
        public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

        public static string Find(string md5, string tempRoot, string artist, string title, string creator)
        {
            if (string.IsNullOrWhiteSpace(md5)) return null;
            string root = tempRoot ?? Path.GetTempPath();
            if (!Directory.Exists(root)) return null;
            string[] candidates;
            try
            {
                candidates = Directory.GetDirectories(root).Where(d => SetHash.IsMatch(Path.GetFileName(d)))
                    .Where(d => DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) < MaxAge).OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray();
            }
            catch { return null; }
            string byMeta = null;
            foreach (string dir in candidates)
            {
                try
                {
                    foreach (string osu in Directory.EnumerateFiles(dir, "*.osu", SearchOption.TopDirectoryOnly))
                    {
                        if (string.Equals(Md5(osu), md5, StringComparison.OrdinalIgnoreCase)) return dir;
                        if (byMeta == null && Same(osu, artist, title, creator)) byMeta = dir;
                    }
                }
                catch { }
            }
            return byMeta;
        }

        static bool Same(string osu, string artist, string title, string creator)
        {
            try
            {
                var m = BsMap.ParseFile(osu);
                return m.Artist.Trim() == (artist ?? "").Trim() && m.Title.Trim() == (title ?? "").Trim() && m.Creator.Trim() == (creator ?? "").Trim();
            }
            catch { return false; }
        }

        public static string Md5(string path)
        {
            using (var md5 = MD5.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(md5.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }
    }

    static class BsLazerFlow
    {
        public static readonly TimeSpan EditWait = TimeSpan.FromMinutes(10);
        // tests: where lazer's edit folders would be, and how long to wait for one
        public static string EditRoot = null;
        public static TimeSpan Wait = EditWait;
        public static Func<LazerDifficultyRequest, LazerWriter.Outcome> Write = LazerWriter.Add;

        public static BsResult Run(BsEditor ed, string sourceDir, string filesFolder, string ffmpeg, Action<string, double> progress, CancellationToken ct)
        {
            BsMap original = ed.Original;
            string scratch = Path.Combine(Path.GetTempPath(), "pour-beatsnap-lazer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var built = BsExport.BuildScratch(ed, sourceDir, scratch, ffmpeg, progress, ct);
                ct.ThrowIfCancellationRequested();
                string md5 = BsLazerMounts.Md5(original.Filename);
                var doc = BsMap.ParseFile(built.OsuPath);
                decimal oldBpm = original.OriginalBpms.Bpm, newBpm = doc.OriginalBpms.Bpm;
                double stars = !built.PreDt && doc.Mode == BsMode.Osu ? BsOppai.Stars(doc) : 0;
                string dataDir = LazerWriter.DataDir(filesFolder);
                string why;

                if (dataDir == null) why = "osu!lazer's database (client.realm) wasn't found";
                else
                {
                    progress("Adding it to osu!lazer", 0.97);
                    var outcome = Write(new LazerDifficultyRequest
                    {
                        LazerDataDirectory = dataDir,
                        OriginalMd5 = md5,
                        NewOsuPath = built.OsuPath,
                        NewOsuFileName = built.OsuName,
                        NewAudioPath = built.AudioMade ? built.AudioPath : null,
                        AudioFileName = built.AudioName,
                        DifficultyName = doc.Version,
                        DrainRate = (float)doc.HP, CircleSize = (float)doc.CS, OverallDifficulty = (float)doc.OD, ApproachRate = (float)doc.AR,
                        Rate = oldBpm > 0 && newBpm > 0 ? (double)(newBpm / oldBpm) : 1.0,
                        StarRating = stars > 0 ? stars : (double?)null,
                        TotalObjectCount = doc.HitCount,
                        EndTimeObjectCount = doc.Hits.Count(h => (h.Type & (2 | 8 | 128)) != 0),
                        PreviewTime = doc.PreviewTime,
                        BackupDirectory = LazerWriter.BackupDir
                    });
                    if (outcome.Success)
                    {
                        progress("Done", 1);
                        return new BsResult { Name = built.Name, Mode = "direct", Folder = LazerWriter.BackupDir, Note = outcome.Backup };
                    }
                    why = outcome.Message;
                    // lazer's database answered "no" (a duplicate, a set being deleted, a map it doesn't have): Edit externally can't fix that
                    if (outcome.Final) throw new InvalidOperationException("osu!lazer didn't take it: " + why);
                }

                // lazer's own "Edit externally": wait for it to mount the set, then put the new files in
                string mount = BsLazerMounts.Find(md5, EditRoot, original.Artist, original.Title, original.Creator);
                var until = DateTime.UtcNow + Wait;
                while (mount == null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow > until) throw new TimeoutException("Gave up waiting for osu!lazer's Edit externally");
                    progress("Couldn't add it directly (" + Short(why) + "). In osu!lazer open File → Edit externally for this map", 0.97);
                    Thread.Sleep(1000);
                    mount = BsLazerMounts.Find(md5, EditRoot, original.Artist, original.Title, original.Creator);
                }
                if (built.AudioMade) File.Copy(built.AudioPath, Path.Combine(mount, built.AudioName), true);
                File.Copy(built.OsuPath, Path.Combine(mount, built.OsuName), true);
                progress("Done", 1);
                return new BsResult { Name = built.Name, Mode = "edit", Folder = mount, Note = why };
            }
            finally { try { Directory.Delete(scratch, true); } catch { } }
        }

        static string Short(string s) => string.IsNullOrEmpty(s) ? "" : s.Length > 90 ? s.Substring(0, 90) + "…" : s;
    }
}
