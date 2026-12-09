using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pour
{
    // the groups Convert can strip and swap
    [Flags]
    enum SkinPart
    {
        None = 0,
        Hitsounds = 1,
        MenuAudio = 2,
        Interface = 4,
        Cursor = 8,
        Gameplay = 16,
        All = 31
    }

    sealed class SkinPrefixes
    {
        public string HitCircle = "default", Score = "score", Combo = "score";

        public static SkinPrefixes From(OsuSkinIni ini)
        {
            var p = new SkinPrefixes();
            if (ini == null) return p;
            p.HitCircle = Norm(ini.Get("Fonts", "HitCirclePrefix"), p.HitCircle);
            p.Score = Norm(ini.Get("Fonts", "ScorePrefix"), p.Score);
            p.Combo = Norm(ini.Get("Fonts", "ComboPrefix"), p.Combo);
            return p;
        }

        static string Norm(string v, string fallback)
        {
            v = (v ?? "").Replace('\\', '/').Trim().Trim('/').ToLowerInvariant();
            while (v.StartsWith("./")) v = v.Substring(2);
            return v.Length == 0 ? fallback : v;
        }
    }

    // which files and skin.ini keys belong to which group
    static class OsuSkinManifest
    {
        public static readonly SkinPart[] Parts = { SkinPart.Hitsounds, SkinPart.MenuAudio, SkinPart.Interface, SkinPart.Cursor, SkinPart.Gameplay };

        public static string Label(SkinPart p)
        {
            switch (p)
            {
                case SkinPart.Hitsounds: return "Hitsounds";
                case SkinPart.MenuAudio: return "Menu audio";
                case SkinPart.Interface: return "Interface";
                case SkinPart.Cursor: return "Cursor";
                case SkinPart.Gameplay: return "Gameplay";
                default: return "";
            }
        }

        public static string ShortLabel(SkinPart p) => p == SkinPart.Hitsounds ? "Sounds" : p == SkinPart.MenuAudio ? "Menu audio" : p == SkinPart.Interface ? "UI" : Label(p);

        public static string Describe(SkinPart parts) => string.Join(", ", Parts.Where(p => (parts & p) != 0).Select(Label));

        public static readonly string[] AudioExts = { ".wav", ".mp3", ".ogg" };
        public static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg" };

        public static bool IsAudio(string path) => AudioExts.Contains(Path.GetExtension(path).ToLowerInvariant());
        public static bool IsImage(string path) => ImageExts.Contains(Path.GetExtension(path).ToLowerInvariant());

        static Regex Rx(string pattern) => new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static readonly Regex HitsoundRx = Rx(@"^((normal|soft|drum)-(hitnormal|hitwhistle|hitfinish|hitclap|sliderslide|slidertick|sliderwhistle)\d*|combobreak|failsound|sectionpass|sectionfail|spinnerspin|spinnerbonus(-max)?|spinner-osu|comboburst(-\d+)?)$");
        static readonly Regex MenuAudioRx = Rx(@"^(menu.*|back-button.*|click-.*|applause|pause-.*|welcome.*|seeya|check-.*|select-.*|shutter|key-.*|readys|count.*|gos|match-.*|heartbeat|nightcore-.*|sliderbar|metronome.*)$");
        static readonly Regex InterfaceRx = Rx(@"^(menu-.*|mode-.*|selection-.*|button-.*|options-.*|songselect-.*|back-button.*|welcome_text|scorebar-.*|score-.*|scoreentry-.*|combo-.*|inputoverlay-.*|skip(-\d+)?|play-skip.*|play-warningarrow.*|play-unranked|multi-skipped|arrow-.*|section-.*|star\d?(-\d+)?|count[123](-\d+)?|go(-\d+)?|ready(-\d+)?|pause-.*|fail-.*|ranking-.*|masking-border)$");
        static readonly Regex CursorRx = Rx(@"^cursor(trail|middle|-smoke|expand|-ripple)?(-\d+)?$");
        static readonly Regex GameplayRx = Rx(@"^((hitcircle|hitcircleoverlay|hitcircleselect|approachcircle|sliderfollowcircle|sliderstartcircle|sliderstartcircleoverlay|sliderendcircle|sliderendcircleoverlay|sliderscorepoint|sliderpoint10|sliderpoint30|reversearrow|followpoint|hit0|hit50|hit100|hit100k|hit300|hit300g|hit300k|particle50|particle100|particle300|lighting|comboburst|circularmetre)(-\d+)?|default-\d|sliderb.*|spinner-.*)$");
        static readonly Regex ModeRx = Rx(@"^(taiko.*|pippidon.*|fruit-.*|mania-.*|comboburst-(fruits|mania).*|lighting[ln](-\d+)?)$");
        static readonly Regex DigitRx = Rx(@"^(\d|comma|dot|percent|x)$");
        static readonly Regex FrameRx = Rx(@"(-\d+|(?<=sliderb)\d+)$");

        // lower case, '/' separators, no extension and no @2x
        public static string Stem(string relativePath)
        {
            string r = (relativePath ?? "").Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            string ext = Path.GetExtension(r);
            r = r.Substring(0, r.Length - ext.Length);
            if (r.EndsWith("@2x")) r = r.Substring(0, r.Length - 3);
            return r;
        }

        // one element with all its variants: any extension, @2x and animation frames
        public static string ElementKey(string relativePath)
        {
            string kind = IsAudio(relativePath) ? "a:" : "i:";
            return kind + FrameRx.Replace(Stem(relativePath), "");
        }

        static bool IsDigitOf(string stem, string prefix) =>
            stem.Length > prefix.Length + 1 && stem.StartsWith(prefix + "-", StringComparison.Ordinal) && DigitRx.IsMatch(stem.Substring(prefix.Length + 1));

        public static bool IsModeAsset(string relativePath)
        {
            if (!IsAudio(relativePath) && !IsImage(relativePath)) return false;
            string stem = Stem(relativePath);
            return stem.IndexOf('/') < 0 && ModeRx.IsMatch(stem);
        }

        // a file can serve two groups (a skin that reuses its circle numbers as the combo font)
        public static SkinPart Classify(string relativePath, SkinPrefixes prefixes = null)
        {
            prefixes = prefixes ?? new SkinPrefixes();
            bool audio = IsAudio(relativePath), image = IsImage(relativePath);
            if (!audio && !image) return SkinPart.None;
            string stem = Stem(relativePath);
            bool root = stem.IndexOf('/') < 0;
            if (root && ModeRx.IsMatch(stem)) return SkinPart.None;

            if (audio)
            {
                if (!root) return SkinPart.None;
                if (HitsoundRx.IsMatch(stem)) return SkinPart.Hitsounds;
                return MenuAudioRx.IsMatch(stem) ? SkinPart.MenuAudio : SkinPart.None;
            }

            var parts = SkinPart.None;
            if (IsDigitOf(stem, prefixes.HitCircle)) parts |= SkinPart.Gameplay;
            if (IsDigitOf(stem, prefixes.Score) || IsDigitOf(stem, prefixes.Combo)) parts |= SkinPart.Interface;
            if (root)
            {
                if (CursorRx.IsMatch(stem)) parts |= SkinPart.Cursor;
                else if (GameplayRx.IsMatch(stem)) parts |= SkinPart.Gameplay;
                else if (InterfaceRx.IsMatch(stem)) parts |= SkinPart.Interface;
            }
            return parts;
        }

        static readonly Dictionary<SkinPart, string[]> Keys = new Dictionary<SkinPart, string[]>
        {
            [SkinPart.Hitsounds] = new[] { "General.LayeredHitSounds", "General.SpinnerFrequencyModulate" },
            [SkinPart.MenuAudio] = new string[0],
            [SkinPart.Interface] = new[]
            {
                "Fonts.ScorePrefix", "Fonts.ScoreOverlap", "Fonts.ComboPrefix", "Fonts.ComboOverlap",
                "Colours.SongSelectActiveText", "Colours.SongSelectInactiveText", "Colours.MenuGlow", "Colours.InputOverlayText"
            },
            [SkinPart.Cursor] = new[] { "General.CursorExpand", "General.CursorRotate", "General.CursorCentre", "General.CursorTrailRotate" },
            [SkinPart.Gameplay] = new[]
            {
                "General.SliderBallFlip", "General.SliderBallFrames", "General.SliderStyle", "General.AnimationFramerate",
                "General.AllowSliderBallTint", "General.CustomComboBurstSounds", "General.ComboBurstRandom",
                "General.HitCircleOverlayAboveNumber", "General.HitCircleOverlayAboveNumer", "General.SpinnerFadePlayfield", "General.SpinnerNoBlink",
                "Fonts.HitCirclePrefix", "Fonts.HitCircleOverlap",
                "Colours.Combo1", "Colours.Combo2", "Colours.Combo3", "Colours.Combo4", "Colours.Combo5", "Colours.Combo6", "Colours.Combo7", "Colours.Combo8",
                "Colours.SliderBall", "Colours.SliderBallTint", "Colours.SliderBorder", "Colours.SliderTrackOverride", "Colours.SpinnerBackground"
            }
        };

        // (section, key) pairs owned by the given groups
        public static IEnumerable<Tuple<string, string>> IniKeys(SkinPart parts) =>
            Parts.Where(p => (parts & p) != 0).SelectMany(p => Keys[p])
                .Select(k => { int dot = k.IndexOf('.'); return Tuple.Create(k.Substring(0, dot), k.Substring(dot + 1)); });

        // every file under a skin folder, as '/' relative paths
        public static List<string> Files(string skinDir)
        {
            string root = Path.GetFullPath(skinDir).TrimEnd('\\', '/');
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(root.Length + 1).Replace('\\', '/'))
                .Where(f => !f.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public static string Full(string dir, string relative) => Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));

        // which groups a skin folder actually has something for
        public static SkinPart PartsIn(string skinDir)
        {
            var ini = OsuSkinIni.FindIn(skinDir) is string p ? OsuSkinIni.Load(p) : null;
            var prefixes = SkinPrefixes.From(ini);
            var found = SkinPart.None;
            foreach (var f in Files(skinDir)) found |= Classify(f, prefixes);
            return found;
        }
    }

    // ---------------------------------------------------------------- the skins Convert can pick from
    sealed class SkinEntry
    {
        public string Path;
        public string Name;         // folder or file name: what osu! and Pour list it as
        public string IniName;
        public string Author;
        public string Kind;         // Stable | Pour | Lazer | Made | File
        public bool IsFolder;
        public string CursorImage;  // folder skins only
        public DateTime Modified;

        public static SkinEntry From(string path, string kind = "File")
        {
            bool folder = Directory.Exists(path);
            return new SkinEntry
            {
                Path = System.IO.Path.GetFullPath(path),
                Name = folder ? System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) : System.IO.Path.GetFileNameWithoutExtension(path),
                Kind = kind,
                IsFolder = folder,
                Modified = folder ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)
            };
        }

        public string Badge => Kind == "Stable" ? "Stable" : Kind == "Pour" ? (IsFolder ? "Pour" : "Pour .osk") : Kind == "Lazer" ? "Lazer .osk"
            : Kind == "Made" ? "Made .osk" : IsFolder ? "Folder" : ".osk";

        public bool Matches(string search)
        {
            if (string.IsNullOrWhiteSpace(search)) return true;
            string all = Name + " " + IniName + " " + Author + " " + Badge;
            return search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .All(w => all.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }
    }

    static class OsuSkinLibrary
    {
        // folders and .osk files from every place Pour knows about; runs only when asked
        public static List<SkinEntry> Scan(string stableRoot, string cachedSkinsDir, string lazerRoot, string madeDir)
        {
            var found = new List<SkinEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string path, string kind)
            {
                try
                {
                    var e = SkinEntry.From(path, kind);
                    if (e.Name.Length == 0 || e.Name.StartsWith(".") || e.Name.StartsWith("_") || e.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) return;
                    if (e.IsFolder && !OsuPaths.IsValidSkinDir(path)) return;   // empty folders such as "User"
                    if (seen.Add(e.Path)) found.Add(e);
                }
                catch { }
            }

            void Folder(string dir, string kind, bool folders, bool archives)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    if (folders) foreach (var d in Directory.EnumerateDirectories(dir)) Add(d, kind);
                    if (archives) foreach (var f in Directory.EnumerateFiles(dir, "*.osk")) Add(f, kind);
                }
                catch { }
            }

            Folder(OsuPaths.StableSkinsDir(stableRoot), "Stable", true, true);
            Folder(cachedSkinsDir, "Pour", true, true);
            Folder(OsuPaths.LazerExportsDir(lazerRoot), "Lazer", false, true);
            Folder(madeDir, "Made", false, true);
            return found.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Kind, StringComparer.Ordinal).ToList();
        }

        static readonly Dictionary<string, Tuple<DateTime, string, string>> Meta = new Dictionary<string, Tuple<DateTime, string, string>>(StringComparer.OrdinalIgnoreCase);

        // name and author from skin.ini, and the cursor picture; slower than the scan, so it comes after
        public static void Describe(SkinEntry e)
        {
            try
            {
                if (e.IsFolder)
                {
                    e.CursorImage = new[] { "cursor.png", "cursor@2x.png" }.Select(n => System.IO.Path.Combine(e.Path, n)).FirstOrDefault(File.Exists);
                }
                lock (Meta)
                    if (Meta.TryGetValue(e.Path, out var m) && m.Item1 == e.Modified) { e.IniName = m.Item2; e.Author = m.Item3; return; }
                OsuSkinIni ini = null;
                if (e.IsFolder)
                {
                    string p = OsuSkinIni.FindIn(e.Path);
                    if (p != null) ini = OsuSkinIni.Load(p);
                }
                else
                {
                    string text = OsuSkinArchive.ReadIni(e.Path);
                    if (text != null) ini = OsuSkinIni.Parse(text);
                }
                e.IniName = ini?.Name;
                e.Author = ini?.Author;
                lock (Meta) Meta[e.Path] = Tuple.Create(e.Modified, e.IniName, e.Author);
            }
            catch { }
        }
    }
}
