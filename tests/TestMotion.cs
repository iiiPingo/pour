using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Pour
{
    // 1.14: Smooth really animates (hover fades, the side menu's highlight slides, pages fade), bigger side menu icons,
    // text centred on its real middle, and the theme and accent pickers. Run: PourTests.exe <folder> premium
    static partial class Tests
    {
        static void MotionTests(string dir)
        {
            var st = new Settings { OsuMode = true, SaveTo = Path.Combine(dir, "motion-settings.ini") };
            var app = new App(st, null);
            var p = app.Panel;
            var h = p.Handle;
            float dpiScale;
            using (var g = p.CreateGraphics()) dpiScale = g.DpiX / 96f;
            int Sc(float v) => (int)Math.Round(v * dpiScale);
            Bitmap Frame() { p.Relayout(); var b = new Bitmap(p.Width, p.Height); p.PaintForTest(b); return b; }

            PourPanel.AnimateHiddenForTest = true;
            try
            {
                // Smooth off: hovers, pages and the highlight jump, and no timer runs
                st.Smooth = Motion.Smooth = false;
                p.SetHoverForTest("navfolder");
                Check("smooth off: a hover shows at once", p.HotTForTest("navfolder") == 1f && p.HoverFadesForTest == 0 && !p.FxRunningForTest);
                p.SetHoverForTest(null);
                p.SwitchPageForTest(NavPage.Settings);
                Check("smooth off: switching pages neither fades nor slides", !p.PageFadingForTest && !p.NavSlidingForTest && !p.FxRunningForTest);
                p.SwitchPageForTest(NavPage.Downloads);

                // Smooth on: a hover fades in over about 90 ms and out over about 170 ms
                st.Smooth = Motion.Smooth = true;
                using (Frame()) { }
                p.SetHoverForTest("navfolder");
                Check("smooth on: a hover starts at rest", p.HotTForTest("navfolder") < 0.01f && p.FxRunningForTest);
                p.FxStepForTest(45);
                float mid = p.HotTForTest("navfolder");
                Check("smooth on: a hover is part way in after 45 ms", mid > 0.2f && mid < 0.9f);
                p.FxStepForTest(60);
                Check("smooth on: a hover is fully in after ~100 ms", p.HotTForTest("navfolder") == 1f && p.HoverFadesForTest == 0);
                Check("smooth on: the timer stops once nothing moves", !p.FxRunningForTest);
                p.SetHoverForTest(null);
                p.FxStepForTest(80);
                float outMid = p.HotTForTest("navfolder");
                Check("smooth on: leaving fades out, not at once", outMid > 0.05f && outMid < 0.95f);
                for (int i = 0; i < 6; i++) p.FxStepForTest(40);
                Check("smooth on: the fade out finishes and the timer stops", p.HotTForTest("navfolder") == 0f && p.HoverFadesForTest == 0 && !p.FxRunningForTest);

                // switching pages: the highlight slides between rows and the old page fades out
                using (Frame()) { }
                p.SwitchPageForTest(NavPage.Settings);
                Check("page switch: the highlight slides and the old page fades", p.NavSlidingForTest && p.PageFadingForTest && p.FxRunningForTest);
                p.FxStepForTest(100);
                float pos = p.NavSelPosForTest;
                Check("page switch: the highlight is between rows half way", pos > 0.2f && pos < 2f);
                using (var b = Frame()) Check("page switch: a frame mid fade paints", b.Width > 0);
                p.FxStepForTest(150);
                Check("page switch: the slide ends on the new row", !p.NavSlidingForTest && Math.Abs(p.NavSelPosForTest - 2f) < 0.001f);
                Check("page switch: the fade's picture is let go", !p.PageFadingForTest && !p.FxRunningForTest);
                p.SwitchPageForTest(NavPage.Downloads);
                st.Smooth = Motion.Smooth = false;
                p.FxStepForTest(1);
                Check("turning Smooth off mid move stops it at once", !p.PageFadingForTest && !p.NavSlidingForTest && !p.FxRunningForTest);
                st.Smooth = Motion.Smooth = true;

                // the side menu's icons: a size up, on taller rows
                using (Frame()) { }
                var nav = p.HitForTest("nav:Downloads");
                Check("side menu rows are 40 px tall (were 36)", nav.Height == Sc(40));
                Check("side menu rows are at least 40 px wide", nav.Width >= Sc(40));
                Check("side menu icons are bigger than the small icons", Theme.NavIconPt >= 13f);
                var folder = p.HitForTest("navfolder");
                Check("the folder button is as tall as the rows", folder.Height == Sc(40));

                // text sits on its real middle
                using (var bmp = new Bitmap(10, 10))
                using (var g = Graphics.FromImage(bmp))
                {
                    var f = Theme.Ui(Weight.Medium, 10f * dpiScale, 1f);
                    int a = Centre.InkShift(g, f, Sc(32)), b2 = Centre.InkShift(g, f, Sc(32));
                    Check("centre: the shift is measured once and kept", a == b2);
                    Check("centre: the shift stays small", Math.Abs(a) <= Sc(32) / 4);
                }
                Check("centre: only single-line, middle-aligned text moves",
                    Centre.Centres(TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine)
                    && !Centre.Centres(TextFormatFlags.Top | TextFormatFlags.SingleLine)
                    && !Centre.Centres(TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak));

                // the family colours
                Check("accent presets: 11, Pour's own first", Theme.Presets.Length == 11 && Theme.Presets[0].ToArgb() == Theme.DefaultAccent.ToArgb());
                Check("accent presets: all different", Theme.Presets.Select(c => c.ToArgb()).Distinct().Count() == Theme.Presets.Length);
                Check("accent presets: each has a name", Theme.PresetNames.Length == Theme.Presets.Length);
                Check("colour picker: HSV round trip keeps every preset", Theme.Presets.All(c =>
                {
                    ColourPad.ToHsv(c, out float hh, out float ss, out float vv);
                    return ColourPad.FromHsv(hh, ss, vv).ToArgb() == c.ToArgb();
                }));

                // the pickers on Settings
                st.OsuMode = false;
                app.RefreshAppearance();
                p.SwitchPageForTest(NavPage.Settings);
                using (var b = Frame()) b.Save(Path.Combine(dir, "settings-pickers.png"), ImageFormat.Png);
                Check("settings: three theme cards", Enumerable.Range(0, 3).All(i => !p.HitForTest("themecard" + i).IsEmpty));
                Check("settings: eleven colours and a custom one", Enumerable.Range(0, 11).All(i => !p.HitForTest("swatch" + i).IsEmpty) && !p.HitForTest("swatch+").IsEmpty);
                Check("settings: a colour's tip is its name", p.TipForTest("swatch2") == "Blue");
                Check("settings: the old Dark/OLED/Light buttons are gone", p.HitForTest("theme0").IsEmpty);
                var tc = p.HitForTest("themecard0");
                Check("settings: theme cards sit inside the page", tc.Left >= 0 && tc.Right <= p.Width);

                p.ClickForTest("themecard1");
                Check("theme card: picks OLED and saves it", st.ThemeMode == ThemeMode.Oled && Theme.Mode == ThemeMode.Oled);
                using (Frame()) { }
                p.ClickForTest("themecard2");
                Check("theme card: picks Light", st.ThemeMode == ThemeMode.Light && Theme.IsLight);
                using (Frame()) { }
                p.ClickForTest("themecard0");
                Check("theme card: back to Dark", st.ThemeMode == ThemeMode.Dark);

                using (Frame()) { }
                p.ClickForTest("swatch2");
                Check("accent: a colour is saved and shown", string.Equals(st.Accent, Theme.Hex(Theme.Presets[2]), StringComparison.OrdinalIgnoreCase)
                    && Theme.Accent.ToArgb() == Theme.Presets[2].ToArgb());
                Check("accent: the chosen colour is ringed", PourPanel.SelectedSwatch(st.AccentColor) == 2);

                var custom = Color.FromArgb(18, 52, 86);
                p.AskCustomAccent = c => custom;
                using (Frame()) { }
                p.ClickForTest("swatch+");
                Check("accent: a custom colour is saved", string.Equals(st.Accent, "#123456", StringComparison.OrdinalIgnoreCase));
                Check("accent: a custom colour selects the custom circle", PourPanel.SelectedSwatch(st.AccentColor) == Theme.Presets.Length);
                p.AskCustomAccent = c => null;
                using (Frame()) { }
                p.ClickForTest("swatch+");
                Check("accent: cancelling the picker keeps the colour", string.Equals(st.Accent, "#123456", StringComparison.OrdinalIgnoreCase));
                p.AskCustomAccent = null;
                using (var b = Frame()) b.Save(Path.Combine(dir, "settings-pickers-custom.png"), ImageFormat.Png);

                st.OsuMode = true;
                app.RefreshAppearance();
                using (Frame()) { }
                p.ClickForTest("swatch0");
                Check("osu! Mode: a pick is saved but the pink stays", string.Equals(st.Accent, Theme.Hex(Theme.DefaultAccent), StringComparison.OrdinalIgnoreCase)
                    && Theme.Accent.ToArgb() == Theme.OsuPink.ToArgb());
                st.OsuMode = false;
                app.RefreshAppearance();

                // the colour dialog
                using (var dlg = new ColourDialog(Theme.DefaultAccent, dpiScale))
                {
                    var dh = dlg.Handle;
                    Check("dialog: opens on the current colour", dlg.Value.ToArgb() == Theme.DefaultAccent.ToArgb());
                    dlg.TypeHexForTest("#3366cc");
                    Check("dialog: typing a hex sets it", dlg.Value.ToArgb() == Color.FromArgb(0x33, 0x66, 0xCC).ToArgb());
                    dlg.TypeHexForTest("zz");
                    Check("dialog: a bad hex is ignored", dlg.Value.ToArgb() == Color.FromArgb(0x33, 0x66, 0xCC).ToArgb());
                    dlg.PickSwatchForTest(3);
                    Check("dialog: a family colour sets it", dlg.Value.ToArgb() == Theme.Presets[3].ToArgb());
                    dlg.DragForTest(new PointF(1f, 0f), 0f);
                    Check("dialog: the square's top right is pure red", dlg.Value.ToArgb() == Color.FromArgb(255, 0, 0).ToArgb());
                    dlg.BackForTest();
                    Check("dialog: the old colour comes back", dlg.Value.ToArgb() == Theme.DefaultAccent.ToArgb());
                    using (var b = new Bitmap(dlg.Width, dlg.Height)) { dlg.DrawToBitmap(b, new Rectangle(0, 0, dlg.Width, dlg.Height)); b.Save(Path.Combine(dir, "colour-dialog.png"), ImageFormat.Png); }
                }
            }
            finally
            {
                PourPanel.AnimateHiddenForTest = false;
                st.Smooth = Motion.Smooth = true;
                try { p.Dispose(); } catch { }
            }
        }
    }
}
