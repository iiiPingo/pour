using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Pour
{
    sealed class SkinPreset
    {
        public string Id, Dir, Name, Source;
        public DateTime CreatedUtc;
        public SkinPart Parts;
        public int Files;
    }

    // parts stripped out of skins, kept for reuse. A preset folder is itself a tiny skin: the files
    // plus a skin.ini holding only the keys of its groups.
    static class OsuSkinPresetStore
    {
        // settable: tests keep presets in their own temp folder
        public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "osu-presets");

        const string Manifest = "preset.ini";

        public static List<SkinPreset> List()
        {
            var list = new List<SkinPreset>();
            try
            {
                if (Directory.Exists(Root))
                    foreach (var d in Directory.EnumerateDirectories(Root))
                        try { if (!Path.GetFileName(d).StartsWith(".") && Load(d) is SkinPreset p) list.Add(p); } catch { }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.CreatedUtc).ToList();
        }

        public static SkinPreset Load(string dir)
        {
            string ini = Path.Combine(dir, Manifest);
            if (!File.Exists(ini)) return null;
            var p = new SkinPreset { Dir = dir, Id = Path.GetFileName(dir) };
            foreach (var line in File.ReadAllLines(ini, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k == "DisplayName") p.Name = v;
                else if (k == "SourceSkin") p.Source = v;
                else if (k == "CreatedUtc") DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out p.CreatedUtc);
                else if (k == "IncludedCategories")
                    foreach (var c in v.Split(','))
                        if (Enum.TryParse(c.Trim(), out SkinPart part)) p.Parts |= part;
                if (k == "FileCount") int.TryParse(v, out p.Files);
            }
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
            return p.Parts == SkinPart.None ? null : p;
        }

        static void Write(SkinPreset p) => File.WriteAllLines(Path.Combine(p.Dir, Manifest), new[]
        {
            "DisplayName=" + OneLine(p.Name), "SourceSkin=" + OneLine(p.Source),
            "CreatedUtc=" + p.CreatedUtc.ToString("o", CultureInfo.InvariantCulture),
            "IncludedCategories=" + string.Join(",", OsuSkinManifest.Parts.Where(x => (p.Parts & x) != 0).Select(x => x.ToString())),
            "FileCount=" + p.Files.ToString(CultureInfo.InvariantCulture)
        }, Encoding.UTF8);

        static string OneLine(string v) => (v ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);

        public static string DefaultName(string skinName, SkinPart parts)
        {
            var chosen = OsuSkinManifest.Parts.Where(p => (parts & p) != 0).ToList();
            string what = chosen.Count == 0 ? "preset" : chosen.Count > 2 ? "bundle" : string.Join(" + ", chosen.Select(OsuSkinManifest.ShortLabel)).ToLowerInvariant();
            return skinName + " " + what;
        }

        // copies the chosen groups of a skin (folder or .osk) into a new preset
        public static SkinPreset Strip(string source, SkinPart parts, string name, CancellationToken ct = default(CancellationToken))
        {
            if (parts == SkinPart.None) throw new InvalidOperationException("Pick at least one group.");
            string sourceName = Directory.Exists(source) ? Path.GetFileName(source.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(source);
            string work = OsuSkinArchive.NewWork();
            string staging = null;
            try
            {
                string skin = Path.Combine(work, "skin");
                OsuSkinArchive.Open(source, skin, ct);
                var ini = OsuSkinIni.FindIn(skin) is string path ? OsuSkinIni.Load(path) : null;
                var prefixes = SkinPrefixes.From(ini);

                string id = NewId();
                staging = Path.Combine(Root, ".new-" + id);
                Directory.CreateDirectory(staging);
                int count = 0;
                var found = SkinPart.None;
                foreach (var f in OsuSkinManifest.Files(skin))
                {
                    var match = OsuSkinManifest.Classify(f, prefixes) & parts;
                    if (match == SkinPart.None) continue;
                    ct.ThrowIfCancellationRequested();
                    string to = OsuSkinManifest.Full(staging, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(OsuSkinManifest.Full(skin, f), to, true);
                    found |= match;
                    count++;
                }

                var keys = OsuSkinIni.Parse("[General]\r\n");
                foreach (var part in OsuSkinManifest.Parts.Where(p => (parts & p) != 0))
                    foreach (var key in OsuSkinManifest.IniKeys(part))
                        if (ini?.Get(key.Item1, key.Item2) is string v) { keys.Set(key.Item1, key.Item2, v); found |= part; }

                // an empty group would only wipe the target's own: leave it out
                if (found == SkinPart.None) throw new Exception(sourceName + " has nothing in " + OsuSkinManifest.Describe(parts) + ".");
                keys.Save(Path.Combine(staging, "skin.ini"));

                var preset = new SkinPreset
                {
                    Id = id, Dir = staging, Name = string.IsNullOrWhiteSpace(name) ? DefaultName(sourceName, found) : OneLine(name),
                    Source = sourceName, CreatedUtc = DateTime.UtcNow, Parts = found, Files = count
                };
                Write(preset);
                string dir = Path.Combine(Root, id);
                Directory.Move(staging, dir);
                return Load(dir);
            }
            finally
            {
                OsuSkinArchive.Delete(work);
                if (staging != null) OsuSkinArchive.Delete(staging);
            }
        }

        public static void Rename(SkinPreset p, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            p.Name = OneLine(name);
            Write(p);
        }

        public static SkinPreset Duplicate(SkinPreset p)
        {
            string id = NewId();
            string dir = Path.Combine(Root, id);
            OsuSkinArchive.CopyTree(p.Dir, dir);
            var copy = Load(dir);
            copy.Name = p.Name + " copy";
            copy.CreatedUtc = DateTime.UtcNow;
            Write(copy);
            return copy;
        }

        public static void Delete(SkinPreset p) => OsuSkinBackups.Trash(p.Dir);

        public static string ExportOsk(SkinPreset p, string oskDir, CancellationToken ct = default(CancellationToken))
        {
            string work = OsuSkinArchive.NewWork();
            try
            {
                string skin = Path.Combine(work, "skin");
                OsuSkinArchive.CopyTree(p.Dir, skin, ct);
                File.Delete(Path.Combine(skin, Manifest));
                string name = OsuSkinConverter.SafeName(p.Name);
                string dest = Path.Combine(oskDir, name + ".osk");
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(oskDir, name + " (" + i + ").osk");
                var ini = OsuSkinIni.LoadOrNew(skin, name);
                ini.Name = Path.GetFileNameWithoutExtension(dest);
                if (ini.Get("General", "Version") == null) ini.Set("General", "Version", "2.5");
                ini.SaveIn(skin);
                OsuSkinArchive.Pack(skin, dest, ct);
                return dest;
            }
            finally { OsuSkinArchive.Delete(work); }
        }
    }
}
