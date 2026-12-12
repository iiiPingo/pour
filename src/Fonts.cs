using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Pour
{
    enum Weight { Medium, SemiBold, Bold }

    // Lexend (English) + Noto Sans Arabic (Arabic) ship inside Pour.exe (src/fonts, SIL Open Font License).
    // Static TTFs loaded for this process only, never installed on Windows.
    // Two registrations are needed: GDI+ (Font objects) uses PrivateFontCollection,
    // and GDI (TextRenderer, TextBox) finds the same fonts by name through AddFontMemResourceEx.
    static class Fonts
    {
        // family names as Windows sees them (name table ID 1). Bold is the "Bold" style of the plain family.
        public const string Sans = "Lexend", SansMedium = "Lexend Medium",
            Arabic = "Noto Sans Arabic", ArabicMedium = "Noto Sans Arabic Med", ArabicSemi = "Noto Sans Arabic SemBd";
        public static readonly string[] Files = {
            "Lexend-Medium.ttf", "Lexend-Bold.ttf",
            "NotoSansArabic-Medium.ttf", "NotoSansArabic-SemiBold.ttf", "NotoSansArabic-Bold.ttf" };

        static readonly PrivateFontCollection pfc = new PrivateFontCollection();
        static bool loaded;
        static readonly object gate = new object();

        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, out uint pcFonts);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);

        static void Load()
        {
            lock (gate)
            {
                if (loaded) return;
                loaded = true;
                var asm = typeof(Fonts).Assembly;
                foreach (var name in Files)
                {
                    try
                    {
                        byte[] data;
                        using (var s = asm.GetManifestResourceStream("fonts." + name))
                        {
                            if (s == null) continue;
                            using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                        }
                        // GDI+ needs the memory to stay alive for the life of the process: never freed on purpose
                        IntPtr mem = Marshal.AllocCoTaskMem(data.Length);
                        Marshal.Copy(data, 0, mem, data.Length);
                        pfc.AddMemoryFont(mem, data.Length);
                        try { AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, out _); }
                        catch (DllNotFoundException) { }      // not Windows (tests)
                        catch (EntryPointNotFoundException) { }
                    }
                    catch { }   // a font that fails to load just falls back to Segoe UI
                }
            }
        }

        // scale of the main screen (1 = 96 dpi)
        public static float PrimaryScale()
        {
            try
            {
                IntPtr dc = GetDC(IntPtr.Zero);
                try { int v = GetDeviceCaps(dc, 88 /* LOGPIXELSX */); return v > 0 ? v / 96f : 1f; }
                finally { ReleaseDC(IntPtr.Zero, dc); }
            }
            catch { return 1f; }
        }

        // the bundled family with this name, or null if it didn't load
        public static FontFamily Family(string name)
        {
            // the Linux test run: Mono's memory fonts draw boxes, so a copy installed there is used instead (never on Windows)
            if (Environment.OSVersion.Platform == PlatformID.Unix)
                try { var sys = new FontFamily(name); if (sys.Name == name) return sys; } catch { }
            Load();
            foreach (var f in pfc.Families) if (f.Name == name) return f;
            return null;
        }

        // family + style for a weight (Bold lives in the plain family as its Bold style)
        public static string FamilyFor(Weight w, bool arabic)
        {
            switch (w)
            {
                case Weight.Bold: return arabic ? Arabic : Sans;
                case Weight.SemiBold: return arabic ? ArabicSemi : SansMedium;
                default: return arabic ? ArabicMedium : SansMedium;
            }
        }

        // points -> pixels at a scale (1 = 96 dpi). Fonts are made in pixels so each window can follow its
        // own monitor's DPI; a size in points would always use the main screen's DPI.
        public static float Px(float pt, float scale) => pt * 96f / 72f * scale;

        static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();

        // shared, cached fonts: never dispose what this returns
        public static Font Get(Weight w, float pt, float scale, bool arabic = false)
        {
            float px = (float)Math.Round(Px(pt, scale) * 4) / 4f;   // quarter pixels, so the cache stays small
            string key = (int)w + (arabic ? "a" : "l") + px.ToString("0.00", CultureInfo.InvariantCulture);
            lock (cache)
            {
                if (cache.TryGetValue(key, out var f)) return f;
                f = Make(w, px, arabic);
                cache[key] = f;
                return f;
            }
        }

        public static Font Make(Weight w, float px, bool arabic)
        {
            var fam = Family(FamilyFor(w, arabic));
            var style = w == Weight.Bold ? FontStyle.Bold : FontStyle.Regular;
            if (fam != null && fam.IsStyleAvailable(style)) return new Font(fam, px, style, GraphicsUnit.Pixel);
            if (fam != null && fam.IsStyleAvailable(FontStyle.Regular)) return new Font(fam, px, FontStyle.Regular, GraphicsUnit.Pixel);
            return new Font("Segoe UI", px, w == Weight.Medium ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel);
        }

        // a system font by name (icon glyphs, Consolas), cached the same way
        public static Font Plain(string family, float pt, float scale)
        {
            float px = (float)Math.Round(Px(pt, scale) * 4) / 4f;
            string key = "i" + family + px.ToString("0.00", CultureInfo.InvariantCulture);
            lock (cache)
            {
                if (cache.TryGetValue(key, out var f)) return f;
                f = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
                cache[key] = f;
                return f;
            }
        }
    }
}
