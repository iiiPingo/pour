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
        public bool Mix;            // saved from the Mix tab: using it brings back the whole mix
        public TweakSet Tweaks;     // a mix's tweaks, or null
    }

    // parts stripped out of skins, kept for reuse. A preset folder is itself a tiny skin: the files
    // plus a skin.ini holding only the keys of its groups.
    static class OsuSkinPresetStore
    {
        // settable: tests keep presets in their own temp folder
        public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "osu-presets");

        const string Manifest = "preset.ini";
        const string TweakFile = "tweaks.ini";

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
                else if (k == "Mix") p.Mix = v == "1";
            }
            string tweaks = Path.Combine(dir, TweakFile);
            if (p.Mix && File.Exists(tweaks)) p.Tweaks = TweakSet.FromLines(File.ReadAllLines(tweaks, Encoding.UTF8));
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
            return p.Parts == SkinPart.None && p.Tweaks?.Any != true ? null : p;
        }

        static void Write(SkinPreset p) => File.WriteAllLines(Path.Combine(p.Dir, Manifest), new[]
        {
            "DisplayName=" + OneLine(p.Name), "SourceSkin=" + OneLine(p.Source),
            "CreatedUtc=" + p.CreatedUtc.ToString("o", CultureInfo.InvariantCulture),
            "IncludedCategories=" + string.Join(",", OsuSkinManifest.Parts.Where(x => (p.Parts & x) != 0).Select(x => x.ToString())),
            "FileCount=" + p.Files.ToString(CultureInfo.InvariantCulture),
            "Mix=" + (p.Mix ? "1" : "0")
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

        // the whole Mix tab as one preset: each picked group's files are copied in, so it keeps working
        // after the skins it came from are gone, and the tweaks are kept with it
        public static SkinPreset SaveMix(IDictionary<SkinPart, SkinSlot> slots, TweakSet tweaks, string name, CancellationToken ct = default(CancellationToken))
        {
            tweaks = tweaks ?? new TweakSet();
            if (slots.Count == 0 && !tweaks.Any) throw new InvalidOperationException("Pick something to mix first.");
            string work = OsuSkinArchive.NewWork();
            string staging = null;
            try
            {
                var opened = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var slot in slots.Values)
                {
                    if (opened.ContainsKey(slot.Path)) continue;
                    string from = Path.Combine(work, "from-" + opened.Count);
                    OsuSkinArchive.Open(slot.Path, from, ct);
                    opened[slot.Path] = from;
                }

                string id = NewId();
                staging = Path.Combine(Root, ".new-" + id);
                Directory.CreateDirectory(staging);
                var ini = OsuSkinIni.Parse("[General]\r\n");
                var donors = slots.ToDictionary(kv => kv.Key, kv => opened[kv.Value.Path]);
                // the same swap a conversion does, onto an empty skin
                OsuSkinConverter.Swap(staging, ini, donors, ct);
                var parts = slots.Keys.Aggregate(SkinPart.None, (a, b) => a | b);
                int count = OsuSkinManifest.Files(staging).Count;
                if (count == 0 && !tweaks.Any && !OsuSkinManifest.IniKeys(parts).Any(k => ini.Get(k.Item1, k.Item2) != null))
                    throw new Exception("The picked skins have nothing in " + OsuSkinManifest.Describe(parts) + ".");
                ini.Save(Path.Combine(staging, "skin.ini"));
                if (tweaks.Any) File.WriteAllLines(Path.Combine(staging, TweakFile), tweaks.ToLines(), Encoding.UTF8);

                var labels = OsuSkinManifest.Parts.Where(slots.ContainsKey).Select(x => slots[x].Label)
                    .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var preset = new SkinPreset
                {
                    Id = id, Dir = staging, Name = string.IsNullOrWhiteSpace(name) ? "My mix" : OneLine(name),
                    Source = string.Join(", ", labels), CreatedUtc = DateTime.UtcNow, Parts = parts, Files = count, Mix = true
                };
                Write(preset);
                ct.ThrowIfCancellationRequested();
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

        public static string ExportOsk(SkinPreset p, string oskDir, CancellationToken ct = default(CancellationToken), string ffmpegExe = null)
        {
            if (p.Tweaks?.NeedsFfmpeg == true && (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)))
                throw new Exception("Volume changes need ffmpeg, which Pour is still setting up");
            string work = OsuSkinArchive.NewWork();
            try
            {
                string skin = Path.Combine(work, "skin");
                OsuSkinArchive.CopyTree(p.Dir, skin, ct);
                File.Delete(Path.Combine(skin, Manifest));
                File.Delete(Path.Combine(skin, TweakFile));
                string name = OsuSkinConverter.SafeName(p.Name);
                string dest = Path.Combine(oskDir, name + ".osk");
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(oskDir, name + " (" + i + ").osk");
                var ini = OsuSkinIni.LoadOrNew(skin, name);
                p.Tweaks?.Apply(skin, ini, ffmpegExe, new List<string>(), ct);      // the .osk looks like the mix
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
