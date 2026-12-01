using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Pour
{
    enum OsuSource { Stable, Lazer, Both }
    enum OsuQuality { P1080_60, P720_60, CompactDiscord }

    // ---------------------------------------------------------------- .osr binary header parser (zero dependencies)
    sealed class OsuReplay
    {
        public string FilePath;
        public byte GameMode;
        public int GameVersion;
        public string BeatmapMd5 = "";
        public string PlayerName = "";
        public string ReplayMd5 = "";
        public ushort Count300;
        public ushort Count100;
        public ushort Count50;
        public ushort CountGeki;
        public ushort CountKatu;
        public ushort CountMiss;
        public int TotalScore;
        public ushort MaxCombo;
        public bool Perfect;
        public int Mods;
        public DateTime TimestampUtc = DateTime.MinValue;
        public OsuSource? SourceHint;

        public bool IsStandard => GameMode == 0;

        public string ModeName
        {
            get
            {
                switch (GameMode)
                {
                    case 0: return "osu!standard";
                    case 1: return "osu!taiko";
                    case 2: return "osu!catch";
                    case 3: return "osu!mania";
                    default: return "Mode " + GameMode;
                }
            }
        }

        public double Accuracy
        {
            get
            {
                if (GameMode == 0)
                {
                    int total = Count300 + Count100 + Count50 + CountMiss;
                    if (total <= 0) return 100.0;
                    return (300.0 * Count300 + 100.0 * Count100 + 50.0 * Count50) / (300.0 * total) * 100.0;
                }
                if (GameMode == 1)
                {
                    int total = Count300 + Count100 + CountMiss;
                    if (total <= 0) return 100.0;
                    return (Count300 + 0.5 * Count100) / total * 100.0;
                }
                if (GameMode == 2)
                {
                    int total = Count300 + Count100 + Count50 + CountKatu + CountMiss;
                    if (total <= 0) return 100.0;
                    return (double)(Count300 + Count100 + Count50) / total * 100.0;
                }
                int mtotal = CountGeki + Count300 + CountKatu + Count100 + Count50 + CountMiss;
                if (mtotal <= 0) return 100.0;
                return (300.0 * (CountGeki + Count300) + 200.0 * CountKatu + 100.0 * Count100 + 50.0 * Count50) / (300.0 * mtotal) * 100.0;
            }
        }

        public string ModsText => FormatMods(Mods);

        public string DisplayMap
        {
            get
            {
                string name = Path.GetFileNameWithoutExtension(FilePath ?? "") ?? "";
                if (string.IsNullOrWhiteSpace(name)) return "Unknown replay";
                return name;
            }
        }

        public string ShortHash => string.IsNullOrEmpty(BeatmapMd5) ? "" : BeatmapMd5.Length > 8 ? BeatmapMd5.Substring(0, 8) : BeatmapMd5;

        public static string FormatMods(int m)
        {
            if (m == 0) return "NM";
            var list = new List<string>();
            bool nc = (m & (1 << 9)) != 0;
            bool pf = (m & (1 << 14)) != 0;
            if ((m & (1 << 1)) != 0) list.Add("EZ");
            if ((m & (1 << 0)) != 0) list.Add("NF");
            if ((m & (1 << 8)) != 0) list.Add("HT");
            if ((m & (1 << 3)) != 0) list.Add("HD");
            if ((m & (1 << 4)) != 0) list.Add("HR");
            if (pf) list.Add("PF"); else if ((m & (1 << 5)) != 0) list.Add("SD");
            if (nc) list.Add("NC"); else if ((m & (1 << 6)) != 0) list.Add("DT");
            if ((m & (1 << 10)) != 0) list.Add("FL");
            if ((m & (1 << 12)) != 0) list.Add("SO");
            if ((m & (1 << 7)) != 0) list.Add("RX");
            if ((m & (1 << 13)) != 0) list.Add("AP");
            if ((m & (1 << 2)) != 0) list.Add("TD");
            if ((m & (1 << 11)) != 0) list.Add("AT");
            if ((m & (1 << 29)) != 0) list.Add("V2");
            return list.Count == 0 ? "NM" : string.Join(" ", list);
        }

        public static bool TryParse(string path, out OsuReplay replay, out string error)
        {
            replay = null;
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { error = "Replay file not found."; return false; }
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    replay = Parse(fs, path);
                return true;
            }
            catch (Exception ex)
            {
                error = "Couldn't read replay: " + ex.Message;
                return false;
            }
        }

        public static OsuReplay Parse(Stream s, string filePath = null)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            using (var r = new BinaryReader(s, Encoding.UTF8, true))
            {
                var rep = new OsuReplay { FilePath = filePath ?? "" };
                rep.GameMode = r.ReadByte();
                rep.GameVersion = r.ReadInt32();
                rep.BeatmapMd5 = ReadOsuString(r);
                rep.PlayerName = ReadOsuString(r);
                rep.ReplayMd5 = ReadOsuString(r);
                rep.Count300 = r.ReadUInt16();
                rep.Count100 = r.ReadUInt16();
                rep.Count50 = r.ReadUInt16();
                rep.CountGeki = r.ReadUInt16();
                rep.CountKatu = r.ReadUInt16();
                rep.CountMiss = r.ReadUInt16();
                rep.TotalScore = r.ReadInt32();
                rep.MaxCombo = r.ReadUInt16();
                rep.Perfect = r.ReadByte() != 0;
                rep.Mods = r.ReadInt32();
                ReadOsuString(r); // life bar graph
                long rawTicks = r.ReadInt64();
                long ticks = rawTicks & 0x3FFFFFFFFFFFFFFFL;
                if (ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                    rep.TimestampUtc = new DateTime(ticks, DateTimeKind.Utc);
                return rep;
            }
        }

        static string ReadOsuString(BinaryReader r)
        {
            byte flag = r.ReadByte();
            if (flag == 0x00) return "";
            if (flag != 0x0b) throw new InvalidDataException("Invalid osu! string marker 0x" + flag.ToString("X2"));
            int len = ReadUleb128(r);
            if (len < 0 || len > 1024 * 1024) throw new InvalidDataException("Invalid osu! string length");
            if (len == 0) return "";
            byte[] bytes = r.ReadBytes(len);
            if (bytes.Length != len) throw new EndOfStreamException("Unexpected end of .osr header");
            return Encoding.UTF8.GetString(bytes);
        }

        static int ReadUleb128(BinaryReader r)
        {
            int result = 0, shift = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = r.ReadByte();
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("Invalid ULEB128 integer");
        }
    }

    // ---------------------------------------------------------------- Stable & Lazer detection + on-demand scanner
    static class OsuPaths
    {
        public static OsuSource ParseSource(string s, OsuSource fallback = OsuSource.Stable)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "stable": return OsuSource.Stable;
                case "lazer": return OsuSource.Lazer;
                case "both": return OsuSource.Both;
                default: return fallback;
            }
        }

        public static string SourceKey(OsuSource s) => s == OsuSource.Lazer ? "lazer" : s == OsuSource.Both ? "both" : "stable";
        public static string SourceLabel(OsuSource s) => s == OsuSource.Lazer ? "Lazer" : s == OsuSource.Both ? "Both" : "Stable";

        public static OsuQuality ParseQuality(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "720p60": return OsuQuality.P720_60;
                case "compact": return OsuQuality.CompactDiscord;
                default: return OsuQuality.P1080_60;
            }
        }

        public static string QualityKey(OsuQuality q) => q == OsuQuality.P720_60 ? "720p60" : q == OsuQuality.CompactDiscord ? "compact" : "1080p60";

        public static string DetectStableRoot(string overrideDir = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
                return NormalizeStableRoot(overrideDir);

            var candidates = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!"),
                @"C:\osu!",
                @"D:\osu!"
            };

            try
            {
                foreach (var rootKey in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    foreach (var sub in new[]
                    {
                        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                    })
                    {
                        using (var k = rootKey.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (var name in k.GetSubKeyNames())
                            {
                                using (var sk = k.OpenSubKey(name))
                                {
                                    if (sk == null) continue;
                                    string dn = (sk.GetValue("DisplayName") as string ?? "").Trim();
                                    string il = sk.GetValue("InstallLocation") as string ?? "";
                                    string di = sk.GetValue("DisplayIcon") as string ?? "";
                                    string us = sk.GetValue("UninstallString") as string ?? "";
                                    if (!dn.Equals("osu!", StringComparison.OrdinalIgnoreCase)
                                        && !dn.StartsWith("osu! ", StringComparison.OrdinalIgnoreCase)
                                        && di.IndexOf("osu!.exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    AddExeOrDir(candidates, il);
                                    AddExeOrDir(candidates, di);
                                    AddExeOrDir(candidates, us);
                                }
                            }
                        }
                    }
                }
                using (var k = Registry.ClassesRoot.OpenSubKey(@"osu\DefaultIcon")) AddExeOrDir(candidates, k?.GetValue(null) as string);
                using (var k = Registry.ClassesRoot.OpenSubKey(@"osu\shell\open\command")) AddExeOrDir(candidates, k?.GetValue(null) as string);
            }
            catch { }

            foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(c) || !Directory.Exists(c)) continue;
                if (File.Exists(Path.Combine(c, "osu!.exe")) || Directory.Exists(Path.Combine(c, "Replays")) || Directory.Exists(Path.Combine(c, "Songs")))
                    return c;
            }
            return null;
        }

        static string NormalizeStableRoot(string dir)
        {
            dir = dir.Trim().TrimEnd('\\', '/');
            string leaf = Path.GetFileName(dir);
            if (leaf.Equals("Replays", StringComparison.OrdinalIgnoreCase) || leaf.Equals("Songs", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
            }
            return dir;
        }

        static void AddExeOrDir(List<string> list, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string p = raw.Trim();
            if (p.StartsWith("\""))
            {
                int q = p.IndexOf('"', 1);
                if (q > 1) p = p.Substring(1, q - 1);
            }
            else
            {
                int exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe > 0) p = p.Substring(0, exe + 4);
            }
            int comma = p.LastIndexOf(',');
            if (comma > 0 && int.TryParse(p.Substring(comma + 1), out _)) p = p.Substring(0, comma);
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = Path.GetDirectoryName(p);
            if (!string.IsNullOrWhiteSpace(p)) list.Add(p);
        }

        public static string DetectLazerRoot(string overrideDir = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
                return NormalizeLazerRoot(overrideDir);

            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");
            if (Directory.Exists(appData) && (Directory.Exists(Path.Combine(appData, "exports"))
                || File.Exists(Path.Combine(appData, "client.realm"))
                || Directory.Exists(Path.Combine(appData, "files"))))
                return appData;
            return null;
        }

        static string NormalizeLazerRoot(string dir)
        {
            dir = dir.Trim().TrimEnd('\\', '/');
            if (Path.GetFileName(dir).Equals("exports", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
            }
            return dir;
        }

        public static string StableReplaysDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Replays");
        public static string StableSongsDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Songs");
        public static string StableSkinsDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Skins");
        public static string LazerExportsDir(string lazerRoot) => string.IsNullOrWhiteSpace(lazerRoot) ? null : Path.Combine(lazerRoot, "exports");
        public static string OsuOutputDir(string baseFolder) =>
            Path.Combine(string.IsNullOrWhiteSpace(baseFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Pour")
                : baseFolder, "osu");

        public static string ResolveSongsDir(string stableOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(stableOverride) && Directory.Exists(stableOverride))
            {
                string trimmed = stableOverride.Trim().TrimEnd('\\', '/');
                if (Path.GetFileName(trimmed).Equals("Songs", StringComparison.OrdinalIgnoreCase))
                    return trimmed;
                string sub = Path.Combine(trimmed, "Songs");
                if (Directory.Exists(sub)) return sub;
                // User may have selected a custom flat Songs folder directly
                try
                {
                    if (!Directory.Exists(Path.Combine(trimmed, "Replays"))
                        && !File.Exists(Path.Combine(trimmed, "osu!.exe"))
                        && Directory.EnumerateDirectories(trimmed).Any())
                        return trimmed;
                }
                catch { }
            }
            string root = DetectStableRoot(stableOverride);
            string songs = StableSongsDir(root);
            return !string.IsNullOrWhiteSpace(songs) && Directory.Exists(songs) ? songs : null;
        }

        public static string ResolveSkinsDir(string stableOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(stableOverride) && Directory.Exists(stableOverride))
            {
                string trimmed = stableOverride.Trim().TrimEnd('\\', '/');
                string sub = Path.Combine(trimmed, "Skins");
                if (Directory.Exists(sub)) return sub;
                string parent = Path.GetDirectoryName(trimmed);
                if (!string.IsNullOrEmpty(parent))
                {
                    string pSkins = Path.Combine(parent, "Skins");
                    if (Directory.Exists(pSkins)) return pSkins;
                }
            }
            string root = DetectStableRoot(stableOverride);
            string skins = StableSkinsDir(root);
            return !string.IsNullOrWhiteSpace(skins) && Directory.Exists(skins) ? skins : null;
        }

        public static OsuSource DefaultSource(string stableOverride = null, string lazerOverride = null)
        {
            bool stable = DetectStableRoot(stableOverride) != null;
            bool lazer = DetectLazerRoot(lazerOverride) != null;
            if (stable && lazer) return OsuSource.Both;
            if (lazer) return OsuSource.Lazer;
            return OsuSource.Stable;
        }

        // On-demand scan: never uses a background FileSystemWatcher.
        public static string FindNewestReplay(OsuSource source, string stableRoot, string lazerRoot, out OsuSource detectedFrom)
        {
            OsuSource bestSource = source == OsuSource.Lazer ? OsuSource.Lazer : OsuSource.Stable;
            string bestPath = null;
            DateTime bestTime = DateTime.MinValue;

            void Scan(string dir, OsuSource tag)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.osr", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            DateTime wt = File.GetLastWriteTimeUtc(f);
                            if (bestPath == null || wt > bestTime)
                            {
                                bestTime = wt;
                                bestPath = f;
                                bestSource = tag;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            if (source == OsuSource.Stable || source == OsuSource.Both)
            {
                string rep = StableReplaysDir(stableRoot);
                Scan(Directory.Exists(rep) ? rep : stableRoot, OsuSource.Stable);
            }
            if (source == OsuSource.Lazer || source == OsuSource.Both)
            {
                string exp = LazerExportsDir(lazerRoot);
                Scan(Directory.Exists(exp) ? exp : lazerRoot, OsuSource.Lazer);
            }
            detectedFrom = bestSource;
            return bestPath;
        }

        static readonly HashSet<string> SkinAssetExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".png", ".jpg", ".wav", ".ogg", ".mp3" };

        public static bool IsSkinAssetFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            string name = Path.GetFileName(filePath);
            if (name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase)) return true;
            return SkinAssetExts.Contains(Path.GetExtension(name));
        }

        public static bool IsValidSkinDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            try
            {
                return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(IsSkinAssetFile);
            }
            catch { return false; }
        }

        public static List<string> ListSkins(string stableRoot, string cachedSkinsDir = null)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void ScanDir(string dir)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        string name = Path.GetFileName(sub);
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".") || name.StartsWith("_")
                            || name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsValidSkinDir(sub)) found.Add(name);
                    }
                    foreach (var osk in Directory.EnumerateFiles(dir, "*.osk", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileNameWithoutExtension(osk);
                        if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith(".")
                            && !name.Equals("Default", StringComparison.OrdinalIgnoreCase))
                            found.Add(name);
                    }
                }
                catch { }
            }

            ScanDir(StableSkinsDir(stableRoot));
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir)) ScanDir(cachedSkinsDir);

            var skins = new List<string> { "Default" };
            skins.AddRange(found.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            return skins;
        }

        public static string FindOskForSkin(string skinName, string stableRoot, string cachedSkinsDir)
        {
            if (string.IsNullOrWhiteSpace(skinName) || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (var dir in new[] { cachedSkinsDir, StableSkinsDir(stableRoot) })
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    var match = Directory.EnumerateFiles(dir, "*.osk", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(skinName, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
                catch { }
            }
            return null;
        }

        public static string EnsureSkinExtracted(string skinName, string stableRoot, string cachedSkinsDir)
        {
            if (string.IsNullOrWhiteSpace(skinName) || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir))
            {
                string cached = Path.Combine(cachedSkinsDir, skinName);
                if (IsValidSkinDir(cached)) return cached;
            }
            string stableSkins = StableSkinsDir(stableRoot);
            if (!string.IsNullOrWhiteSpace(stableSkins))
            {
                string stableDir = Path.Combine(stableSkins, skinName);
                if (IsValidSkinDir(stableDir)) return stableDir;
            }
            string osk = FindOskForSkin(skinName, stableRoot, cachedSkinsDir);
            if (osk != null && !string.IsNullOrWhiteSpace(cachedSkinsDir))
                return ImportOskSkin(osk, cachedSkinsDir);
            return null;
        }

        public static string ImportOskSkin(string oskPath, string cachedSkinsDir)
        {
            if (string.IsNullOrWhiteSpace(oskPath) || !File.Exists(oskPath))
                throw new FileNotFoundException("Skin archive (.osk) not found.", oskPath);
            if (string.IsNullOrWhiteSpace(cachedSkinsDir))
                throw new ArgumentException("Target skins directory is missing.");

            string rawName = Path.GetFileNameWithoutExtension(oskPath) ?? "ImportedSkin";
            foreach (char c in Path.GetInvalidFileNameChars()) rawName = rawName.Replace(c, '_');
            string skinName = rawName.Trim();
            if (skinName.Length == 0 || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase))
                skinName = "ImportedSkin";

            string destDir = Path.Combine(cachedSkinsDir, skinName);
            if (IsValidSkinDir(destDir)) return skinName;

            Directory.CreateDirectory(cachedSkinsDir);
            string tempZip = Path.Combine(cachedSkinsDir, "_skin_" + Guid.NewGuid().ToString("N") + ".zip");
            string stageDir = Path.Combine(cachedSkinsDir, "_unpack_" + Guid.NewGuid().ToString("N"));
            try
            {
                File.Copy(oskPath, tempZip, true);
                Directory.CreateDirectory(stageDir);

                string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
                if (File.Exists(tar)) RunSimpleProc(tar, "-xf \"" + tempZip + "\" -C \"" + stageDir + "\"", cachedSkinsDir, 120000);

                if (!IsValidSkinDir(stageDir))
                {
                    string ps = "Expand-Archive -LiteralPath '" + tempZip.Replace("'", "''") + "' -DestinationPath '" + stageDir.Replace("'", "''") + "' -Force";
                    RunSimpleProc("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + ps + "\"", cachedSkinsDir, 120000);
                }

                if (!IsValidSkinDir(stageDir))
                    throw new Exception("Archive does not look like an osu! skin.");

                // Unwrap single enclosing folder if .osk packed everything inside one root folder
                string contentRoot = stageDir;
                if (!Directory.EnumerateFiles(stageDir, "*", SearchOption.TopDirectoryOnly).Any(IsSkinAssetFile))
                {
                    var subs = Directory.EnumerateDirectories(stageDir).ToList();
                    if (subs.Count == 1 && IsValidSkinDir(subs[0])) contentRoot = subs[0];
                }

                if (Directory.Exists(destDir)) try { Directory.Delete(destDir, true); } catch { }
                try
                {
                    Directory.Move(contentRoot, destDir);
                }
                catch
                {
                    Directory.CreateDirectory(destDir);
                    foreach (var d in Directory.EnumerateDirectories(contentRoot, "*", SearchOption.AllDirectories))
                    {
                        string rel = d.Substring(contentRoot.Length).TrimStart('\\', '/');
                        Directory.CreateDirectory(Path.Combine(destDir, rel));
                    }
                    foreach (var f in Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories))
                    {
                        string rel = f.Substring(contentRoot.Length).TrimStart('\\', '/');
                        string dst = Path.Combine(destDir, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        File.Copy(f, dst, true);
                    }
                }
                return skinName;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
            }
        }

        public static string ResolveSkinsDirForSkin(string stableOverride, string cachedSkinsDir, string skinName)
        {
            if (!string.IsNullOrWhiteSpace(skinName)
                && !skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(cachedSkinsDir)
                && IsValidSkinDir(Path.Combine(cachedSkinsDir, skinName)))
                return cachedSkinsDir;
            return ResolveSkinsDir(stableOverride);
        }

        static void RunSimpleProc(string exe, string args, string workDir, int timeoutMs)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir }))
                if (!p.WaitForExit(timeoutMs)) try { p.Kill(); } catch { }
        }
    }

    // ---------------------------------------------------------------- minimal zero-dependency JSON parser/writer
    static class MiniJson
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            int i = 0;
            SkipWs(json, ref i);
            return ReadValue(json, ref i) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static Dictionary<string, object> EnsureObj(Dictionary<string, object> parent, string key)
        {
            if (parent.TryGetValue(key, out object v) && v is Dictionary<string, object> d) return d;
            d = new Dictionary<string, object>();
            parent[key] = d;
            return d;
        }

        static void SkipWs(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object ReadValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ReadObj(s, ref i);
            if (c == '[') return ReadArr(s, ref i);
            if (c == '"') return ReadStr(s, ref i);
            if (c == 't' && s.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (c == 'f' && s.Substring(i).StartsWith("false")) { i += 5; return false; }
            if (c == 'n' && s.Substring(i).StartsWith("null")) { i += 4; return null; }
            return ReadNum(s, ref i);
        }

        static Dictionary<string, object> ReadObj(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; // '{'
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') break;
                string k = ReadStr(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                d[k] = ReadValue(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                break;
            }
            return d;
        }

        static List<object> ReadArr(string s, ref int i)
        {
            var list = new List<object>();
            i++; // '['
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (i < s.Length)
            {
                list.Add(ReadValue(s, ref i));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                break;
            }
            return list;
        }

        static string ReadStr(string s, ref int i)
        {
            i++; // '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int u))
                            { sb.Append((char)u); i += 4; }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static object ReadNum(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && s[i] == '-') i++;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
            string raw = s.Substring(start, i - start);
            if (raw.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) return lv;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) return dv;
            return 0;
        }

        public static string Write(object value, int indent = 0)
        {
            var sb = new StringBuilder();
            WriteVal(sb, value, indent);
            return sb.ToString();
        }

        static void WriteVal(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is int || v is long || v is double || v is float) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is string s) { WriteStr(sb, s); return; }
            if (v is IDictionary dict)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int k = 0;
                foreach (DictionaryEntry de in dict)
                {
                    if (k++ > 0) sb.Append(",\n");
                    sb.Append(' ', (indent + 1) * 2);
                    WriteStr(sb, de.Key.ToString());
                    sb.Append(": ");
                    WriteVal(sb, de.Value, indent + 1);
                }
                sb.Append('\n').Append(' ', indent * 2).Append('}');
                return;
            }
            if (v is IEnumerable list)
            {
                var items = list.Cast<object>().ToList();
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    sb.Append(' ', (indent + 1) * 2);
                    WriteVal(sb, items[i], indent + 1);
                }
                sb.Append('\n').Append(' ', indent * 2).Append(']');
                return;
            }
            WriteStr(sb, v.ToString());
        }

        static void WriteStr(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // ---------------------------------------------------------------- danser-go config + arguments + renderer
    class OsuRenderOptions
    {
        public string ReplayPath;
        public OsuSource Source = OsuSource.Stable;
        public string StableRoot;
        public string LazerRoot;
        public string SongsDir;
        public string SkinsDir;
        public string Skin = "Default";
        public OsuQuality Quality = OsuQuality.P1080_60;
        public int Dim = 85;
        public bool PpCounter = true;
        public bool HitError = true;
        public bool Storyboard = false;
        public int Volume = 80;
        public string OutputDir;
        public string OutputName;
    }

    static class DanserConfig
    {
        public static string SelectEncoder(bool nvencAvailable, bool nvencFailed = false) =>
            nvencAvailable && !nvencFailed ? "h264_nvenc" : "libx264";

        public static string BuildSettingsJson(OsuRenderOptions opt, bool useNvenc, string baseDefaultJson = null)
        {
            var root = MiniJson.ParseObject(baseDefaultJson);

            var gen = MiniJson.EnsureObj(root, "General");
            string songs = !string.IsNullOrWhiteSpace(opt.SongsDir) ? opt.SongsDir : OsuPaths.StableSongsDir(opt.StableRoot);
            string skins = !string.IsNullOrWhiteSpace(opt.SkinsDir) ? opt.SkinsDir : OsuPaths.StableSkinsDir(opt.StableRoot);
            if (!string.IsNullOrWhiteSpace(songs)) gen["OsuSongsDir"] = songs;
            if (!string.IsNullOrWhiteSpace(skins)) gen["OsuSkinsDir"] = skins;
            // danser-go cannot read lazer's client.realm database; always clear OsuLazerDir so it uses extracted Songs folders
            gen.Remove("OsuLazerDir");

            var audio = MiniJson.EnsureObj(root, "Audio");
            double vol = Math.Max(0, Math.Min(100, opt.Volume)) / 100.0;
            audio["GeneralVolume"] = Math.Round(vol, 2);
            audio["MusicVolume"] = 1.0;
            audio["SampleVolume"] = 1.0;

            var skin = MiniJson.EnsureObj(root, "Skin");
            skin["CurrentSkin"] = string.IsNullOrWhiteSpace(opt.Skin) || opt.Skin.Equals("Default", StringComparison.OrdinalIgnoreCase) ? "default" : opt.Skin;

            double dimVal = Math.Max(0, Math.Min(100, opt.Dim)) / 100.0;
            var playfield = MiniJson.EnsureObj(root, "Playfield");
            var bg = MiniJson.EnsureObj(playfield, "Background");
            bg["LoadStoryboards"] = opt.Storyboard;
            bg["LoadVideos"] = opt.Storyboard;
            var dimObj = MiniJson.EnsureObj(bg, "Dim");
            dimObj["Intro"] = Math.Round(dimVal, 2);
            dimObj["Normal"] = Math.Round(dimVal, 2);
            dimObj["Break"] = Math.Round(Math.Max(0, dimVal - 0.20), 2);

            var gameplay = MiniJson.EnsureObj(root, "Gameplay");
            var pp = MiniJson.EnsureObj(gameplay, "PPCounter");
            pp["Show"] = opt.PpCounter;
            var err = MiniJson.EnsureObj(gameplay, "HitErrorMeter");
            err["Show"] = opt.HitError;

            var rec = MiniJson.EnsureObj(root, "Recording");
            int w = opt.Quality == OsuQuality.P1080_60 ? 1920 : 1280;
            int h = opt.Quality == OsuQuality.P1080_60 ? 1080 : 720;
            rec["FrameWidth"] = w;
            rec["FrameHeight"] = h;
            rec["FPS"] = 60;
            rec["Container"] = "mp4";
            rec["Encoder"] = useNvenc ? "h264_nvenc" : "libx264";
            rec["PixelFormat"] = "yuv420p";
            if (!string.IsNullOrWhiteSpace(opt.OutputDir)) rec["OutputDir"] = opt.OutputDir;
            rec["AudioCodec"] = "aac";

            bool compact = opt.Quality == OsuQuality.CompactDiscord;
            var aac = MiniJson.EnsureObj(rec, "aac");
            aac["Bitrate"] = compact ? "96k" : opt.Quality == OsuQuality.P720_60 ? "160k" : "192k";

            var x264 = MiniJson.EnsureObj(rec, "libx264");
            if (compact)
            {
                // Tuned so typical 1.5-2.5 min plays stay under Discord's 10 MB upload cap
                x264["RateControl"] = "vbr";
                x264["Bitrate"] = "420k";
                x264["Preset"] = "medium";
                x264["Profile"] = "high";
                x264["AdditionalOptions"] = "-maxrate 480k -bufsize 840k";
            }
            else
            {
                x264["RateControl"] = "crf";
                x264["CRF"] = opt.Quality == OsuQuality.P720_60 ? 21 : 19;
                x264["Preset"] = "medium";
                x264["Profile"] = "high";
                x264["AdditionalOptions"] = "";
            }

            var nvenc = MiniJson.EnsureObj(rec, "h264_nvenc");
            if (compact)
            {
                nvenc["RateControl"] = "vbr";
                nvenc["Bitrate"] = "420k";
                nvenc["Preset"] = "p5";
                nvenc["Profile"] = "high";
                nvenc["AdditionalOptions"] = "-maxrate 480k -bufsize 840k";
            }
            else
            {
                nvenc["RateControl"] = "cq";
                nvenc["CQ"] = opt.Quality == OsuQuality.P720_60 ? 22 : 20;
                nvenc["Preset"] = "p6";
                nvenc["Profile"] = "high";
                nvenc["AdditionalOptions"] = "";
            }

            return MiniJson.Write(root);
        }

        public static string SanitizeOutName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "osu-play";
            // Always strip any drive/directory prefix and .mp4 extension; danser -out accepts base name only
            string name = raw.Trim();
            int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace(":", "_").Trim().TrimEnd('.');
            if (name.Length > 100) name = name.Substring(0, 100).Trim();
            return name.Length == 0 ? "osu-play" : name;
        }

        public static List<string> BuildArgs(string replayPath, string settingsName, string outputBaseName)
        {
            string safeOut = SanitizeOutName(outputBaseName);
            return new List<string>
            {
                "-replay=" + replayPath,
                "-settings=" + settingsName,
                "-out=" + safeOut,
                "-record",
                "-preciseprogress",
                "-noupdatecheck"
            };
        }

        public static ProcessStartInfo BuildProcessStartInfo(string danserExe, string danserDir, string ffmpegDir, string replayPath, string settingsName, string outputBaseName)
        {
            string args = string.Join(" ", BuildArgs(replayPath, settingsName, outputBaseName).Select(Q));
            var psi = new ProcessStartInfo(danserExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = danserDir
            };
            string oldPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!string.IsNullOrWhiteSpace(ffmpegDir))
                psi.EnvironmentVariables["PATH"] = ffmpegDir + (oldPath.Length > 0 ? ";" + oldPath : "");
            return psi;
        }

        public static string SafeOutputBaseName(OsuReplay replay)
        {
            string raw = replay != null ? Path.GetFileNameWithoutExtension(replay.FilePath ?? "") : "osu-play";
            return SanitizeOutName(raw);
        }

        static string Q(string a)
        {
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

        public static string FreeMp4Path(string folder, string baseName)
        {
            string path = Path.Combine(folder, baseName + ".mp4");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, baseName + " (" + i + ").mp4");
            return path;
        }

        public static bool LooksLikeNvencError(string logText)
        {
            if (string.IsNullOrEmpty(logText)) return false;
            string low = logText.ToLowerInvariant();
            return low.Contains("nvenc") || low.Contains("cuda") || low.Contains("nvcuda") || low.Contains("incompatible client key") || low.Contains("capable devices found");
        }
    }

    static class OsuEngine
    {
        public static string ToolsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "tools", "danser");
        public static string CachedSongsDir => Path.Combine(ToolsDir, "songs");
        public static string CachedSkinsDir => Path.Combine(ToolsDir, "skins");
        const string ReleaseApi = "https://api.github.com/repos/Wieku/danser-go/releases/latest";
        public const string CatboyMd5Prefix = "https://catboy.best/api/v2/md5/";
        public const string OsuDirectMd5Prefix = "https://osu.direct/api/v2/md5/";
        public const string CatboyOszPrefix = "https://catboy.best/d/";
        public const string NerinyanOszPrefix = "https://api.nerinyan.moe/d/";
        public const string MissingBeatmapMessage = "Beatmap not found locally or on mirrors. Pick your osu! Songs folder or import the map.";

        static readonly object procLock = new object();
        static Process activeProc;
        static string activeTempDir;
        static bool cancelRequested;
        static bool? nvencSupported;

        public static readonly object CancelUploadSentinel = new object();
        public const long CatboxMaxBytes = 200L * 1024L * 1024L;
        public const string CatboxApiUrl = "https://catbox.moe/user/api.php";
        public const string LitterboxApiUrl = "https://litterbox.catbox.moe/resources/internals/api.php";

        public static bool IsBusy { get; private set; }
        public static bool IsRendering { get; private set; }

        public static void SetBusyForTest(bool busy) => IsBusy = busy;

        public static bool IsValidUploadUrl(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            return Uri.TryCreate(t, UriKind.Absolute, out var u)
                && (u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
                    || u.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase));
        }

        public static async Task<string> UploadVideoAsync(
            string filePath,
            Action<string, double> progress,
            CancellationToken ct,
            Func<string, string, IReadOnlyDictionary<string, string>, Action<double>, CancellationToken, Task<string>> postMultipart = null)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Rendered MP4 file not found.", filePath);

            bool ownBusy = !IsBusy;
            if (ownBusy) IsBusy = true;
            try
            {
                var sender = postMultipart ?? PostMultipartFileAsync;
                long size = new FileInfo(filePath).Length;
                string url = null;

                if (size <= CatboxMaxBytes)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke("Uploading to Catbox…", 0);
                    try
                    {
                        var fields = new Dictionary<string, string> { { "reqtype", "fileupload" } };
                        string res = await sender(CatboxApiUrl, filePath, fields,
                            p => progress?.Invoke(p >= 0 ? "Uploading to Catbox · " + (int)(p * 100) + "%" : "Uploading to Catbox…", p), ct);
                        if (IsValidUploadUrl(res)) url = res.Trim();
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { url = null; }
                }

                if (url == null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke(size > CatboxMaxBytes ? "File over 200 MB, uploading to Litterbox…" : "Catbox failed, trying Litterbox…", 0);
                    var fields = new Dictionary<string, string> { { "reqtype", "fileupload" }, { "time", "72h" } };
                    string res = await sender(LitterboxApiUrl, filePath, fields,
                        p => progress?.Invoke(p >= 0 ? "Uploading to Litterbox · " + (int)(p * 100) + "%" : "Uploading to Litterbox…", p), ct);
                    if (!IsValidUploadUrl(res))
                        throw new Exception("Upload failed: host did not return a valid link.");
                    url = res.Trim();
                }

                return url;
            }
            finally
            {
                if (ownBusy) IsBusy = false;
            }
        }

        static async Task<string> PostMultipartFileAsync(
            string endpoint,
            string filePath,
            IReadOnlyDictionary<string, string> fields,
            Action<double> onProgress,
            CancellationToken ct)
        {
            string boundary = "----PourBoundary" + Guid.NewGuid().ToString("N");
            var prefix = new StringBuilder();
            if (fields != null)
            {
                foreach (var kv in fields)
                {
                    prefix.Append("--").Append(boundary).Append("\r\n");
                    prefix.Append("Content-Disposition: form-data; name=\"").Append(kv.Key).Append("\"\r\n\r\n");
                    prefix.Append(kv.Value).Append("\r\n");
                }
            }
            string safeName = Path.GetFileName(filePath).Replace("\"", "_");
            prefix.Append("--").Append(boundary).Append("\r\n");
            prefix.Append("Content-Disposition: form-data; name=\"fileToUpload\"; filename=\"").Append(safeName).Append("\"\r\n");
            prefix.Append("Content-Type: video/mp4\r\n\r\n");

            byte[] head = Encoding.UTF8.GetBytes(prefix.ToString());
            byte[] tail = Encoding.UTF8.GetBytes("\r\n--" + boundary + "--\r\n");
            long fileLen = new FileInfo(filePath).Length;
            long totalLen = head.Length + fileLen + tail.Length;

            var req = (HttpWebRequest)WebRequest.Create(endpoint);
            req.Method = "POST";
            req.UserAgent = "Pour/1.0";
            req.ContentType = "multipart/form-data; boundary=" + boundary;
            req.AllowWriteStreamBuffering = false;
            req.SendChunked = false;
            req.ContentLength = totalLen;
            req.Timeout = 300000;
            req.ReadWriteTimeout = 300000;

            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            {
                using (var reqStream = await req.GetRequestStreamAsync())
                {
                    await reqStream.WriteAsync(head, 0, head.Length, ct);
                    byte[] buf = new byte[65536];
                    long sent = 0;
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length, true))
                    {
                        int n;
                        while ((n = await fs.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                        {
                            await reqStream.WriteAsync(buf, 0, n, ct);
                            sent += n;
                            if (fileLen > 0) onProgress?.Invoke(Math.Max(0, Math.Min(1, (double)sent / fileLen)));
                        }
                    }
                    await reqStream.WriteAsync(tail, 0, tail.Length, ct);
                }

                using (var resp = (HttpWebResponse)await req.GetResponseAsync())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return (await rd.ReadToEndAsync()).Trim();
            }
        }

        public static string FindExe()
        {
            if (!Directory.Exists(ToolsDir)) return null;
            foreach (var name in new[] { "danser-cli.exe", "danser.exe" })
            {
                string top = Path.Combine(ToolsDir, name);
                if (File.Exists(top)) return top;
                try
                {
                    var found = Directory.EnumerateFiles(ToolsDir, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (found != null) return found;
                }
                catch { }
            }
            return null;
        }

        public static bool Ready => FindExe() != null;

        public static async Task EnsureDanserAsync(Action<string, double> progress, CancellationToken ct)
        {
            if (Ready) return;
            Directory.CreateDirectory(ToolsDir);
            string zip = Path.Combine(ToolsDir, "danser-win.zip");
            string part = zip + ".part";
            string unpack = Path.Combine(ToolsDir, "_unpack");
            try
            {
                progress("Checking latest danser-go…", -1);
                string url = await Task.Run(() => FetchLatestWinZipUrl(), ct);
                ct.ThrowIfCancellationRequested();

                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "Pour/1.0";
                    using (ct.Register(() => wc.CancelAsync()))
                    {
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            double p = e.TotalBytesToReceive > 0 ? Math.Max(0, Math.Min(1, (double)e.BytesReceived / e.TotalBytesToReceive)) : -1;
                            string label = p >= 0 ? "Downloading danser-go " + (int)(p * 100) + "%" : "Downloading danser-go " + Fmt.Size(e.BytesReceived);
                            progress(label, p);
                        };
                        await wc.DownloadFileTaskAsync(new Uri(url), part);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (File.Exists(zip)) File.Delete(zip);
                File.Move(part, zip);

                progress("Unpacking danser-go…", -1);
                await Task.Run(() => ExtractZip(zip, unpack), ct);

                string exe = FindExe();
                if (exe == null) throw new Exception("Couldn't find danser-cli.exe in the downloaded archive.");
            }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                try { if (File.Exists(zip)) File.Delete(zip); } catch { }
                try { if (Directory.Exists(unpack)) Directory.Delete(unpack, true); } catch { }
            }
        }

        static string FetchLatestWinZipUrl()
        {
            var req = (HttpWebRequest)WebRequest.Create(ReleaseApi);
            req.UserAgent = "Pour/1.0";
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            string json;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                json = rd.ReadToEnd();
            var urls = Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"")
                .Cast<Match>().Select(m => Regex.Unescape(m.Groups[1].Value)).ToList();
            string pick = urls.FirstOrDefault(u => u.EndsWith("-win.zip", StringComparison.OrdinalIgnoreCase))
                ?? urls.FirstOrDefault(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && u.IndexOf("win", StringComparison.OrdinalIgnoreCase) >= 0);
            if (string.IsNullOrEmpty(pick)) throw new Exception("No Windows release found for danser-go.");
            return pick;
        }

        static void ExtractZip(string zip, string unpack)
        {
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
            Directory.CreateDirectory(unpack);
            string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(tar)) RunSimple(tar, "-xf \"" + zip + "\" -C \"" + unpack + "\"", ToolsDir, 300000);
            if (!Directory.EnumerateFiles(unpack, "danser*.exe", SearchOption.AllDirectories).Any())
            {
                string ps = "Expand-Archive -LiteralPath '" + zip.Replace("'", "''") + "' -DestinationPath '" + unpack.Replace("'", "''") + "' -Force";
                RunSimple("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + ps + "\"", ToolsDir, 300000);
            }
            string exe = Directory.EnumerateFiles(unpack, "danser-cli.exe", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.EnumerateFiles(unpack, "danser.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) throw new Exception("Couldn't unpack danser-go.");
            string srcRoot = Path.GetDirectoryName(exe);
            foreach (var dir in Directory.EnumerateDirectories(srcRoot, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(srcRoot.Length).TrimStart('\\', '/');
                Directory.CreateDirectory(Path.Combine(ToolsDir, rel));
            }
            foreach (var f in Directory.EnumerateFiles(srcRoot, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(srcRoot.Length).TrimStart('\\', '/');
                string dst = Path.Combine(ToolsDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(f, dst);
            }
        }

        static void RunSimple(string exe, string args, string workDir, int timeoutMs)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir }))
                if (!p.WaitForExit(timeoutMs)) try { p.Kill(); } catch { }
        }

        public static bool ProbeNvenc(string ffmpegExe)
        {
            if (nvencSupported.HasValue) return nvencSupported.Value;
            try
            {
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) { nvencSupported = false; return false; }
                var psi = new ProcessStartInfo(ffmpegExe, "-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.1 -frames:v 1 -c:v h264_nvenc -f null -")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
                };
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } nvencSupported = false; return false; }
                    nvencSupported = p.ExitCode == 0;
                    return nvencSupported.Value;
                }
            }
            catch { nvencSupported = false; return false; }
        }

        public static string DanserLastLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "danser-last.log");

        public static async Task<string> RenderAsync(OsuReplay replay, Settings st, Action<string, double> progress, CancellationTokenSource cts)
        {
            if (IsBusy) throw new InvalidOperationException("A render is already running.");
            IsBusy = true;
            cancelRequested = false;
            string tempDir = Path.Combine(Path.GetTempPath(), "Pour-osu-" + Guid.NewGuid().ToString("N"));
            lock (procLock) { activeTempDir = tempDir; }

            try
            {
                string stableRoot = OsuPaths.DetectStableRoot(st.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(st.OsuLazerDir);
                string songsDir = OsuPaths.ResolveSongsDir(st.OsuStableDir);
                OsuPaths.EnsureSkinExtracted(st.OsuSkin, stableRoot, CachedSkinsDir);
                string skinsDir = OsuPaths.ResolveSkinsDirForSkin(st.OsuStableDir, CachedSkinsDir, st.OsuSkin);

                if (!Tools.FfmpegReady)
                    await Tools.EnsureFfmpegAsync(msg => progress(msg, -1));
                cts.Token.ThrowIfCancellationRequested();

                await EnsureDanserAsync((msg, p) => progress(msg, p), cts.Token);
                cts.Token.ThrowIfCancellationRequested();

                string danserExe = FindExe();
                if (danserExe == null) throw new Exception("danser-go is missing.");
                string danserDir = Path.GetDirectoryName(danserExe);
                string ffmpegExe = Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
                if (!File.Exists(ffmpegExe)) throw new Exception("ffmpeg.exe not found.");

                Directory.CreateDirectory(tempDir);
                IsRendering = true;

                OsuSource src = replay.SourceHint ?? OsuPaths.ParseSource(st.OsuSource, OsuPaths.DefaultSource(st.OsuStableDir, st.OsuLazerDir));
                string baseName = DanserConfig.SafeOutputBaseName(replay);

                var opt = new OsuRenderOptions
                {
                    ReplayPath = replay.FilePath,
                    Source = src,
                    StableRoot = stableRoot,
                    LazerRoot = lazerRoot,
                    SongsDir = songsDir,
                    SkinsDir = skinsDir,
                    Skin = st.OsuSkin,
                    Quality = OsuPaths.ParseQuality(st.OsuQuality),
                    Dim = st.OsuDim,
                    PpCounter = st.OsuPp,
                    HitError = st.OsuHitError,
                    Storyboard = st.OsuStoryboard,
                    Volume = st.OsuVolume,
                    OutputDir = tempDir,
                    OutputName = baseName
                };

                progress("Checking GPU encoder…", -1);
                bool tryNvenc = await Task.Run(() => ProbeNvenc(ffmpegExe), cts.Token);

                string renderedFile = await RenderWithBeatmapFallbackAsync(
                    replay,
                    opt,
                    danserDir,
                    CachedSongsDir,
                    progress,
                    cts.Token,
                    curOpt => RunWithNvencFallbackAsync(
                        tryNvenc,
                        cts.Token,
                        useNvenc => RunDanserOnceAsync(danserExe, danserDir, curOpt, useNvenc, progress, cts.Token),
                        () => progress("NVENC failed, retrying with CPU (libx264)…", -1)));

                cts.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(renderedFile) || !File.Exists(renderedFile))
                    throw new Exception("danser-go exited without producing an MP4. See danser-last.log.");

                string osuOutDir = OsuPaths.OsuOutputDir(st.Folder);
                Directory.CreateDirectory(osuOutDir);
                string dest = DanserConfig.FreeMp4Path(osuOutDir, baseName);
                File.Move(renderedFile, dest);
                return dest;
            }
            finally
            {
                IsRendering = false;
                IsBusy = false;
                CleanupTemp();
            }
        }

        public static bool LooksLikeBeatmapNotFound(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string low = text.ToLowerInvariant();
            return low.Contains("beatmap not found")
                || low.Contains("beatmap wasn't found")
                || low.Contains("couldn't find beatmap")
                || low.Contains("could not find beatmap");
        }

        static string PourUserAgent
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                string ver = v != null ? v.ToString(3) : "1.6.0";
                return "Pour/" + ver;
            }
        }

        static HttpClient CreateHttpClient(HttpMessageHandler handler, int timeoutSec = 30)
        {
            var client = handler != null ? new HttpClient(handler, false) : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(timeoutSec);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(PourUserAgent);
            return client;
        }

        public static long ParseBeatmapSetId(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            try
            {
                var obj = MiniJson.ParseObject(json);
                foreach (var k in new[] { "beatmapset_id", "BeatmapSetID", "beatmapSetId", "beatmapsetId" })
                {
                    if (obj.TryGetValue(k, out var val) && TryPositiveLong(val, out long id)) return id;
                }
                if (obj.TryGetValue("beatmapset", out var bsObj) && bsObj is IDictionary bsDict)
                {
                    foreach (var k in new[] { "id", "BeatmapSetID", "beatmapset_id" })
                    {
                        if (bsDict.Contains(k) && TryPositiveLong(bsDict[k], out long id)) return id;
                    }
                }
            }
            catch { }
            var m = Regex.Match(json, "\"beatmapset_id\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
            return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rid) && rid > 0 ? rid : 0;
        }

        static bool TryPositiveLong(object val, out long id)
        {
            id = 0;
            if (val == null) return false;
            try
            {
                long v = Convert.ToInt64(val, CultureInfo.InvariantCulture);
                if (v > 0) { id = v; return true; }
            }
            catch { }
            return false;
        }

        public static async Task<long> LookupBeatmapSetIdAsync(string md5, CancellationToken ct, HttpMessageHandler handler = null)
        {
            string clean = (md5 ?? "").Trim().ToLowerInvariant();
            if (clean.Length != 32 || !clean.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return 0;

            using (var http = CreateHttpClient(handler, 20))
            {
                foreach (var endpoint in new[] { CatboyMd5Prefix + clean, OsuDirectMd5Prefix + clean })
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using (var resp = await http.GetAsync(endpoint, ct))
                        {
                            if (!resp.IsSuccessStatusCode) continue;
                            string body = await resp.Content.ReadAsStringAsync();
                            long setId = ParseBeatmapSetId(body);
                            if (setId > 0) return setId;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
            return 0;
        }

        public static async Task<string> FetchBeatmapByMd5Async(
            string md5,
            string cacheSongsDir,
            Action<string, double> progress,
            CancellationToken ct,
            HttpMessageHandler handler = null)
        {
            long setId = await LookupBeatmapSetIdAsync(md5, ct, handler);
            if (setId <= 0) return null;

            string mapDir = Path.Combine(cacheSongsDir, setId.ToString(CultureInfo.InvariantCulture));
            if (Directory.Exists(mapDir))
            {
                try
                {
                    if (Directory.EnumerateFiles(mapDir, "*.osu", SearchOption.AllDirectories).Any())
                        return mapDir;
                }
                catch { }
            }

            Directory.CreateDirectory(cacheSongsDir);
            string tempZip = Path.Combine(cacheSongsDir, "_dl_" + setId + "_" + Guid.NewGuid().ToString("N") + ".zip");
            string tempExtract = Path.Combine(cacheSongsDir, "_unpack_" + setId + "_" + Guid.NewGuid().ToString("N"));
            try
            {
                progress?.Invoke("Downloading beatmap…", -1);
                bool downloaded = false;
                using (var http = CreateHttpClient(handler, 120))
                {
                    foreach (var url in new[] { CatboyOszPrefix + setId, NerinyanOszPrefix + setId })
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                            {
                                if (!resp.IsSuccessStatusCode) continue;
                                long total = resp.Content.Headers.ContentLength ?? -1;
                                using (var src = await resp.Content.ReadAsStreamAsync())
                                using (var dst = File.Create(tempZip))
                                {
                                    byte[] buf = new byte[65536];
                                    long got = 0;
                                    int n;
                                    while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                                    {
                                        await dst.WriteAsync(buf, 0, n, ct);
                                        got += n;
                                        if (total > 0) progress?.Invoke("Downloading beatmap · " + (int)(got * 100 / total) + "%", Math.Max(0, Math.Min(1, (double)got / total)));
                                    }
                                }
                                if (File.Exists(tempZip) && new FileInfo(tempZip).Length >= 32)
                                {
                                    downloaded = true;
                                    break;
                                }
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                        try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                    }
                }

                if (!downloaded) return null;
                ct.ThrowIfCancellationRequested();

                progress?.Invoke("Unpacking beatmap…", -1);
                await Task.Run(() => ExtractOszZip(tempZip, tempExtract, mapDir), ct);
                return Directory.Exists(mapDir) && Directory.EnumerateFiles(mapDir, "*.osu", SearchOption.AllDirectories).Any()
                    ? mapDir
                    : null;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch { }
            }
        }

        static void ExtractOszZip(string zipPath, string stageDir, string destDir)
        {
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
            Directory.CreateDirectory(stageDir);

            string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(tar)) RunSimple(tar, "-xf \"" + zipPath + "\" -C \"" + stageDir + "\"", Path.GetDirectoryName(zipPath), 120000);

            if (!Directory.EnumerateFiles(stageDir, "*.osu", SearchOption.AllDirectories).Any())
            {
                string ps = "Expand-Archive -LiteralPath '" + zipPath.Replace("'", "''") + "' -DestinationPath '" + stageDir.Replace("'", "''") + "' -Force";
                RunSimple("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + ps + "\"", Path.GetDirectoryName(zipPath), 120000);
            }

            if (!Directory.EnumerateFiles(stageDir, "*.osu", SearchOption.AllDirectories).Any())
                return;

            if (Directory.Exists(destDir)) try { Directory.Delete(destDir, true); } catch { }
            Directory.CreateDirectory(Path.GetDirectoryName(destDir));
            try
            {
                Directory.Move(stageDir, destDir);
            }
            catch
            {
                Directory.CreateDirectory(destDir);
                foreach (var d in Directory.EnumerateDirectories(stageDir, "*", SearchOption.AllDirectories))
                {
                    string rel = d.Substring(stageDir.Length).TrimStart('\\', '/');
                    Directory.CreateDirectory(Path.Combine(destDir, rel));
                }
                foreach (var f in Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(stageDir.Length).TrimStart('\\', '/');
                    string dst = Path.Combine(destDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst, true);
                }
            }
        }

        public static void RefreshDanserDb(string danserDir)
        {
            if (string.IsNullOrWhiteSpace(danserDir) || !Directory.Exists(danserDir)) return;
            foreach (var name in new[] { "danser.db", "danser.db-wal", "danser.db-shm" })
            {
                string p = Path.Combine(danserDir, name);
                if (File.Exists(p)) try { File.Delete(p); } catch { }
            }
        }

        public static async Task<string> RenderWithBeatmapFallbackAsync(
            OsuReplay replay,
            OsuRenderOptions opt,
            string danserDir,
            string cachedSongsDir,
            Action<string, double> progress,
            CancellationToken ct,
            Func<OsuRenderOptions, Task<string>> renderAttempt,
            HttpMessageHandler mirrorHandler = null)
        {
            bool hasLocal = !string.IsNullOrWhiteSpace(opt.SongsDir) && Directory.Exists(opt.SongsDir);
            if (hasLocal)
            {
                try
                {
                    return await renderAttempt(opt);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (LooksLikeBeatmapNotFound(ex.Message))
                {
                    // Fall through to public beatmap mirror lookup
                }
            }

            ct.ThrowIfCancellationRequested();
            progress?.Invoke("Downloading beatmap…", -1);
            string cachedMapDir = await FetchBeatmapByMd5Async(replay?.BeatmapMd5, cachedSongsDir, progress, ct, mirrorHandler);
            if (string.IsNullOrEmpty(cachedMapDir))
                throw new InvalidOperationException(MissingBeatmapMessage);

            opt.SongsDir = cachedSongsDir;
            RefreshDanserDb(danserDir);
            progress?.Invoke("Rendering…", -1);

            try
            {
                return await renderAttempt(opt);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (LooksLikeBeatmapNotFound(ex.Message))
            {
                throw new InvalidOperationException(MissingBeatmapMessage, ex);
            }
        }

        public static async Task<T> RunWithNvencFallbackAsync<T>(
            bool tryNvenc,
            CancellationToken ct,
            Func<bool, Task<T>> runAttempt,
            Action onFallback = null) where T : class
        {
            if (tryNvenc)
            {
                try
                {
                    T res = await runAttempt(true);
                    if (res != null) return res;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (!LooksLikeBeatmapNotFound(ex.Message)) { Log.Crash(ex); }

                ct.ThrowIfCancellationRequested();
                nvencSupported = false;
                onFallback?.Invoke();
            }

            return await runAttempt(false);
        }

        static async Task<string> RunDanserOnceAsync(string danserExe, string danserDir, OsuRenderOptions opt, bool useNvenc, Action<string, double> progress, CancellationToken ct)
        {
            string settingsDir = Path.Combine(danserDir, "settings");
            Directory.CreateDirectory(settingsDir);
            string defaultJsonPath = Path.Combine(settingsDir, "default.json");
            string baseJson = File.Exists(defaultJsonPath) ? File.ReadAllText(defaultJsonPath, Encoding.UTF8) : null;

            string profileName = "pour";
            string profilePath = Path.Combine(settingsDir, profileName + ".json");
            File.WriteAllText(profilePath, DanserConfig.BuildSettingsJson(opt, useNvenc, baseJson), Encoding.UTF8);

            var psi = DanserConfig.BuildProcessStartInfo(danserExe, danserDir, Tools.FfmpegDir, opt.ReplayPath, profileName, opt.OutputName);
            var fullLog = new StringBuilder();
            string encLabel = useNvenc ? "NVENC" : "CPU";
            DateTime startedUtc = DateTime.UtcNow.AddSeconds(-2);
            progress("Rendering (" + encLabel + ")…", 0);

            int code = await Task.Run(() =>
            {
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (o, e) => { if (e.Data != null) HandleLine("[out] " + e.Data, e.Data, encLabel, fullLog, progress); };
                    p.ErrorDataReceived += (o, e) => { if (e.Data != null) HandleLine("[err] " + e.Data, e.Data, encLabel, fullLog, progress); };
                    p.Start();
                    lock (procLock) { activeProc = p; }
                    try
                    {
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        while (!p.WaitForExit(150))
                        {
                            if (ct.IsCancellationRequested || cancelRequested)
                            {
                                Downloader.KillTree(p);
                                break;
                            }
                        }
                        try { p.WaitForExit(1500); } catch { }
                        return p.HasExited ? p.ExitCode : -1;
                    }
                    finally
                    {
                        lock (procLock) { if (activeProc == p) activeProc = null; }
                    }
                }
            });

            string captured;
            lock (fullLog) captured = fullLog.ToString();
            WriteDanserLastLog(psi, opt, encLabel, code, captured);

            if (ct.IsCancellationRequested || cancelRequested) throw new OperationCanceledException();

            string videosDir = Path.Combine(danserDir, "videos");
            string outFile = code == 0 ? FindRenderedMp4(opt.OutputDir, videosDir, opt.OutputName, startedUtc) : null;
            if (outFile == null)
            {
                string reason = ExtractErrorReason(captured, code);
                var ex = new Exception(reason);
                Log.Crash(new Exception("danser-go (" + encLabel + ") failed with code " + code + ": " + reason + "\r\nLog: " + DanserLastLogPath));
                throw ex;
            }
            return outFile;
        }

        public static string FindRenderedMp4(string configuredOutputDir, string danserVideosDir, string outputBaseName, DateTime startedUtc)
        {
            string safeBase = DanserConfig.SanitizeOutName(outputBaseName);
            string exact = safeBase + ".mp4";

            string SearchDir(string dir, bool requireRecent)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
                try
                {
                    var files = Directory.EnumerateFiles(dir, "*.mp4", SearchOption.AllDirectories)
                        .Select(f => new FileInfo(f))
                        .Where(fi => fi.Length > 0 && (!requireRecent || fi.LastWriteTimeUtc >= startedUtc))
                        .OrderByDescending(fi => fi.Name.Equals(exact, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(fi => fi.Name.StartsWith(safeBase, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(fi => fi.LastWriteTimeUtc)
                        .ToList();
                    return files.FirstOrDefault()?.FullName;
                }
                catch { return null; }
            }

            return SearchDir(configuredOutputDir, false) ?? SearchDir(danserVideosDir, true);
        }

        static void WriteDanserLastLog(ProcessStartInfo psi, OsuRenderOptions opt, string encLabel, int exitCode, string output)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DanserLastLogPath));
                var sb = new StringBuilder();
                sb.AppendLine("Timestamp: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("Encoder: " + encLabel);
                sb.AppendLine("WorkingDirectory: " + psi.WorkingDirectory);
                sb.AppendLine("Executable: " + psi.FileName);
                sb.AppendLine("Arguments: " + psi.Arguments);
                sb.AppendLine("OsuSongsDir: " + (opt?.SongsDir ?? ""));
                sb.AppendLine("OsuSkinsDir: " + (opt?.SkinsDir ?? ""));
                sb.AppendLine("ConfiguredOutputDir: " + (opt?.OutputDir ?? ""));
                sb.AppendLine("ExitCode: " + exitCode);
                sb.AppendLine("---- OUTPUT ----");
                sb.AppendLine(output);
                File.WriteAllText(DanserLastLogPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        static readonly Regex PctRx = new Regex(@"Progress:\s*(\d{1,3})%", RegexOptions.IgnoreCase);
        static void HandleLine(string logLine, string rawLine, string encLabel, StringBuilder fullLog, Action<string, double> progress)
        {
            lock (fullLog)
            {
                if (fullLog.Length > 512 * 1024) fullLog.Remove(0, fullLog.Length - 256 * 1024);
                fullLog.AppendLine(logLine);
            }
            var m = PctRx.Match(rawLine);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
            {
                double v = Math.Max(0, Math.Min(100, pct)) / 100.0;
                progress("Rendering (" + encLabel + ") · " + pct + "%", v);
            }
        }

        public static string ExtractErrorReason(string text, int exitCode)
        {
            var lines = (text ?? "")
                .Split('\n')
                .Select(r =>
                {
                    string s = r.Trim();
                    if (s.StartsWith("[out] ") || s.StartsWith("[err] ")) s = s.Substring(6).Trim();
                    return s;
                })
                .Where(s => s.Length > 0)
                .ToList();

            string[] keys = { "panic:", "fatal", "error", "fail", "not found", "doesn't exist", "does not exist", "no such file", "unable to", "could not", "cannot ", "missing", "invalid", "nvenc", "cuda", "exit status", "access is denied" };
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string s = lines[i];
                if (PctRx.IsMatch(s)) continue;
                foreach (var k in keys)
                {
                    if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                        return s.Length > 140 ? s.Substring(0, 140) + "…" : s;
                }
            }

            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string s = lines[i];
                if (!PctRx.IsMatch(s))
                    return s.Length > 140 ? s.Substring(0, 140) + "…" : s;
            }

            return exitCode == 0
                ? "danser-go finished without creating an MP4 (see danser-last.log)"
                : "danser-go exited with code " + exitCode + " (see danser-last.log)";
        }

        public static void CancelAndCleanup()
        {
            cancelRequested = true;
            Process p;
            lock (procLock) { p = activeProc; }
            if (p != null) Task.Run(() => Downloader.KillTree(p));
        }

        public static void KillSyncAndCleanup()
        {
            cancelRequested = true;
            Process p;
            lock (procLock) { p = activeProc; }
            if (p != null) Downloader.KillTree(p);
            CleanupTemp();
        }

        static void CleanupTemp()
        {
            string dir;
            lock (procLock) { dir = activeTempDir; activeTempDir = null; }
            if (!string.IsNullOrEmpty(dir))
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
