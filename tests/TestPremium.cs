using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Pour
{
    // The premium look and the shared features (themes, zoom, Smooth, drawn icons). Run: PourTests.exe <folder> premium
    static partial class Tests
    {
        static void PremiumTests(string dir)
        {
            string pics = Path.Combine(dir, "premium");
            Directory.CreateDirectory(pics);

            // palettes: every stand-in is its own colour, and Fill turns it into glass
            foreach (var pal in new[] { Palette.Dark, Palette.Oled, Palette.Light })
            {
                var keys = new[] { pal.Bg, pal.Card, pal.CardSoft, pal.CardHi, pal.CardHover, pal.Selected, pal.Field }.Select(c => c.ToArgb()).ToList();
                Check(pal.Mode + ": surface colours are all different", keys.Distinct().Count() == keys.Count);
                Theme.SetMode(pal.Mode);
                Check(pal.Mode + ": a card is see-through glass", Theme.Glass(Theme.Card).A < 255 && Theme.Glass(Theme.Selected).A < 255);
                Check(pal.Mode + ": a field stays solid (a text box sits on it)", Theme.Glass(Theme.Field).A == 255);
                Check(pal.Mode + ": text colours are solid", Theme.Text.A == 255 && Theme.Sub.A == 255 && Theme.Dim.A == 255);
            }
            Theme.SetMode(ThemeMode.Dark);
            Check("OLED page is still pure black away from the glow", Palette.Oled.Bg.ToArgb() == Color.Black.ToArgb() && Palette.Oled.Grain == 0);

            // the page picture is made once per size and then only copied
            Theme.SetAccent(Theme.DefaultAccent);
            int before = Theme.CanvasBuildsForTest;
            using (var b = new Bitmap(300, 200))
            using (var g = Graphics.FromImage(b))
            {
                Theme.Canvas(g, new Size(300, 200), new Rectangle(0, 0, 300, 200));
                Theme.Canvas(g, new Size(300, 200), new Rectangle(0, 0, 300, 200));
                Theme.Canvas(g, new Size(300, 200), new Rectangle(40, 40, 50, 50));
                Check("canvas: built once for repeated paints", Theme.CanvasBuildsForTest == before + 1);
                var top = b.GetPixel(150, 2); var bottom = b.GetPixel(150, 197);
                Check("canvas: a gradient (top lighter than bottom)", top.GetBrightness() > bottom.GetBrightness());
                var corner = b.GetPixel(296, 3); var other = b.GetPixel(3, 3);
                Check("canvas: the accent glows in the top right", corner.R - corner.B > other.R - other.B);
            }
            Theme.SetAccent(Theme.OsuPink);
            using (var b = new Bitmap(300, 200)) using (var g = Graphics.FromImage(b)) Theme.Canvas(g, new Size(300, 200), new Rectangle(0, 0, 300, 200));
            Check("canvas: a new accent makes a new picture", Theme.CanvasBuildsForTest == before + 2);
            Theme.SetAccent(Theme.DefaultAccent);

            // every glyph Pour draws has its own drawing (sharp at every size, same on every PC)
            var glyphs = new[] { "", "", "", "", "", "", "", "", "", "", "", "",
                "", "", "", "", "", "", "" };
            var missing = glyphs.Where(x => !Icons.Has(x)).Select(x => ((int)x[0]).ToString("X4")).ToList();
            Check("icons: every glyph is drawn" + (missing.Count > 0 ? " (missing " + string.Join(", ", missing) + ")" : ""), missing.Count == 0);
            using (var b = new Bitmap(24 * glyphs.Length + 8, 64))
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(24, 23, 30));
                for (int i = 0; i < glyphs.Length; i++)
                {
                    Icons.Draw(g, glyphs[i], new RectangleF(4 + i * 24, 4, 20, 20), Color.White, 16);
                    Icons.Draw(g, glyphs[i], new RectangleF(4 + i * 24, 30, 24, 30), Color.White, 22);
                }
                b.Save(Path.Combine(pics, "icons.png"), ImageFormat.Png);
                Check("icons: the drawings leave marks", b.GetPixel(12, 14).ToArgb() != Color.FromArgb(24, 23, 30).ToArgb() || CountLit(b) > 200);
            }

            PremiumPictures(pics);
        }

        static int CountLit(Bitmap b)
        {
            int n = 0;
            for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) if (b.GetPixel(x, y).R > 120) n++;
            return n;
        }

        static void SharedFeatureTests(string dir)
        {
            // settings round trip
            string ini = Path.Combine(dir, "shared-settings.ini");
            var st = new Settings { Zoom = 125, Smooth = false };
            st.Save(ini);
            var back = Settings.Load(ini);
            Check("settings: zoom and smooth are kept", back.Zoom == 125 && !back.Smooth);
            File.WriteAllText(ini, "zoom=400\r\nsmooth=x\r\n");
            back = Settings.Load(ini);
            Check("settings: a bad zoom is clamped, a bad smooth stays on", back.Zoom == 150 && back.Smooth);
            Check("settings: new files default to 100% and smooth", new Settings().Zoom == 100 && new Settings().Smooth);

            // smooth off: one step lands
            Motion.Smooth = false;
            Check("smooth off: scrolling jumps straight there", Motion.Step(0.3f) == 1f);
            Motion.Smooth = true;
            Check("smooth on: scrolling eases", Motion.Step(0.3f) < 1f);

            // Minibar's "Apply theme to all apps": only theme and accent come from the file, the rest stays as it was in memory
            {
                var mine = new Settings { ThemeMode = ThemeMode.Dark, Accent = "#D0644A", Parallel = 3, SaveTo = Path.Combine(dir, "theme-mine.ini") };
                var app = new App(mine, null);
                var file = new Settings { ThemeMode = ThemeMode.Light, Accent = "#4CA8FF", Parallel = 1 };
                Check("theme sync: a new theme from Minibar is taken", app.TakeOutsideTheme(file));
                Check("theme sync: Light and the new accent show at once", Theme.P == Palette.Light && Theme.Accent.ToArgb() == Color.FromArgb(0x4C, 0xA8, 0xFF).ToArgb());
                Check("theme sync: other settings in memory are kept", mine.Parallel == 3 && mine.ThemeMode == ThemeMode.Light && mine.Accent == "#4CA8FF");
                Check("theme sync: the same theme again changes nothing", !app.TakeOutsideTheme(file));
                file.Accent = "";
                app.TakeOutsideTheme(file);
                Check("theme sync: an empty accent means Pour's own", Theme.Accent.ToArgb() == Theme.DefaultAccent.ToArgb());
                mine.OsuMode = true; file.ThemeMode = ThemeMode.Oled; file.Accent = "#3DDBB0";
                app.TakeOutsideTheme(file);
                Check("theme sync: osu! Mode keeps its pink, the accent waits for when it is off", Theme.Accent.ToArgb() == Theme.OsuPink.ToArgb() && mine.Accent == "#3DDBB0");
                Check("theme sync: the window border is solid (no white outline)", Palette.Over(Theme.P.CanvasTop, Theme.P.Hairline).A == 255 && Palette.Over(Theme.P.CanvasTop, Theme.P.Border).A == 255);
                app.Panel.Dispose();
                Theme.SetMode(ThemeMode.Dark);
                Theme.SetAccent(Theme.DefaultAccent);
            }

            // focus rings: Pour draws a focus border only around real text boxes (the caret is there),
            // so the stray outline from Windows handing out focus can't show on buttons (see shared-focus-outline.md)
            string src = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "src"));
            if (!Directory.Exists(src)) src = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "src"));
            var bad = new List<string>();
            if (Directory.Exists(src))
                foreach (var f in Directory.GetFiles(src, "*.cs"))
                {
                    var lines = File.ReadAllLines(f);
                    for (int i = 0; i < lines.Length; i++)
                        if (lines[i].Contains(".Focused") && !lines[i].Contains("FieldBox(")) bad.Add(Path.GetFileName(f) + ":" + (i + 1));
                }
            Check("focus: only text boxes draw a focus border" + (bad.Count > 0 ? " (" + string.Join(", ", bad) + ")" : ""), Directory.Exists(src) && bad.Count == 0);
        }

        static void PremiumPictures(string pics)
        {
            var st = new Settings { Playlist = true };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            var js = app.Dl.Jobs;
            js.Add(new Job { Url = "https://a.com/1", Title = "Building a tiny espresso machine from scratch", State = JobState.Running, Progress = 0.62, Phase = "Video", Speed = 8200000, Eta = 74, Total = 412000000, Quality = "1080" });
            js.Add(new Job { Url = "https://a.com/2", Title = "Late night lo-fi mix", State = JobState.Done, Playlist = true, Count = 24, FilesDone = 24, Quality = "720" });
            js.Add(new Job { Url = "https://a.com/3", Title = "Lecture 7: Fourier series", State = JobState.Done, Mp3 = true, FilesDone = 1, Quality = "best" });
            js.Add(new Job { Url = "https://a.com/4", Title = "Private video", State = JobState.Failed, Error = "This video is private", Quality = "1080" });

            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light })
            {
                string m = Theme.ModeName(mode);
                p.ApplyTheme(mode);
                SavePage(p, Path.Combine(pics, m + "-downloads.png"), NavPage.Downloads);
                SavePage(p, Path.Combine(pics, m + "-settings.png"), NavPage.Settings);
            }
            p.ApplyTheme(ThemeMode.Dark);
            st.Gif = true; p.Relayout();
            SavePage(p, Path.Combine(pics, "dark-gif.png"), NavPage.Downloads);
            st.Gif = false; p.Relayout();
            p.SwitchPageForTest(NavPage.Downloads);
            p.Relayout();
            using (var b = new Bitmap(p.Width, p.Height)) { p.PaintForTest(b, "pour"); b.Save(Path.Combine(pics, "dark-downloads-hover-pour.png"), ImageFormat.Png); }

            st.OsuMode = true; st.NavExpanded = true; st.OsuView = "download";
            app.RefreshAppearance();
            SavePage(p, Path.Combine(pics, "osu-dark-download.png"), NavPage.Osu);
            st.OsuView = "render"; app.RefreshAppearance();
            SavePage(p, Path.Combine(pics, "osu-dark-render.png"), NavPage.Osu);
            st.OsuView = "convert"; app.RefreshAppearance();
            SavePage(p, Path.Combine(pics, "osu-dark-convert.png"), NavPage.Osu);
            st.NavExpanded = false; st.OsuView = "download"; app.RefreshAppearance();
            p.ApplyTheme(ThemeMode.Light);
            SavePage(p, Path.Combine(pics, "osu-light-download.png"), NavPage.Osu);
            p.ApplyTheme(ThemeMode.Oled);
            SavePage(p, Path.Combine(pics, "osu-oled-settings.png"), NavPage.Settings);
            p.ApplyTheme(ThemeMode.Dark);
            st.OsuMode = false; app.RefreshAppearance();

            // zoom: everything scales together, sharp, and comes back exactly
            st.SaveTo = Path.Combine(pics, "zoom-settings.ini");
            p.SetZoom(100);
            p.SwitchPageForTest(NavPage.Downloads); p.Relayout();
            int w100 = p.Width, h100 = p.Height;
            float s100 = p.ScaleForTest;
            foreach (int z in new[] { 80, 125, 150 })
            {
                p.SetZoom(z);
                Check("zoom " + z + "%: the scale follows", Math.Abs(p.ScaleForTest - s100 * z / 100f) < 0.01f);
                SavePage(p, Path.Combine(pics, "zoom-" + z + "-downloads.png"), NavPage.Downloads);
                Check("zoom " + z + "%: the window grows with it", Math.Abs(p.Width - w100 * z / 100f) <= 2 && Math.Abs(p.Height - h100 * z / 100f) <= 3);
                SavePage(p, Path.Combine(pics, "zoom-" + z + "-settings.png"), NavPage.Settings);
                // every control in Settings ends the same distance from its card's right edge
                int change = p.HitForTest("changefolder").Right, upd = p.HitForTest("updatenow").Right, zin = p.HitForTest("zoomin").Right;
                int theme = p.HitForTest("themecard2").Right, par = p.HitForTest("par3").Right;   // "Downloads at once" may be scrolled out of view under the pickers
                Check("zoom " + z + "%: buttons line up on the right (" + change + ", " + upd + ", " + zin + ")", change == zin && (upd == 0 || upd == zin));   // "Update now" may be scrolled out of view
                Check("zoom " + z + "%: pickers line up with the buttons (" + theme + ", " + par + ", " + change + ")", (par == 0 || theme == par) && Math.Abs(theme - change) <= (int)Math.Ceiling(4 * p.ScaleForTest));
            }
            Check("zoom is saved", Settings.Load(st.SaveTo).Zoom == 150);
            p.SetZoom(100);
            p.SwitchPageForTest(NavPage.Downloads); p.Relayout();
            Check("zoom back to 100%: same size as before", p.Width == w100 && p.Height == h100);
            p.Dispose();
            Theme.SetMode(ThemeMode.Dark);
            Theme.SetAccent(Theme.DefaultAccent);
        }
    }
}
