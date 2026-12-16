using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pour
{
    // Text sits in the true middle of its row, button or pill (the family's "centre text everywhere", as in Tonic 0.10.4).
    // GDI centres a line by the font's whole line box (ascent + descent), and Lexend's line box puts its letters a little
    // low on Windows, more so at bigger zoom. So single-line, vertically centred text is centred by where its capital
    // letters really land: each font size and box height is drawn once off screen and measured on the PC it runs on
    // (no numbers baked in), then cached.
    static class Centre
    {
        static readonly Dictionary<string, int> shifts = new Dictionary<string, int>();

        // pixels to move single-line, vertically centred text so its capitals sit in the middle of a box this tall
        public static int InkShift(Graphics dc, Font f, int boxH)
        {
            if (f == null || boxH <= 0 || boxH > 400) return 0;
            float dpiX = dc?.DpiX ?? 96f, dpiY = dc?.DpiY ?? 96f;
            string key = f.Name + "|" + f.SizeInPoints.ToString("0.###") + "|" + f.Unit + "|" + (int)f.Style + "|" + dpiY.ToString("0") + "|" + boxH;
            lock (shifts)
                if (shifts.TryGetValue(key, out int have)) return have;
            int shift = 0;
            try
            {
                int w = Math.Max(8, (int)Math.Ceiling(f.SizeInPoints * dpiY / 72f * 2));
                using (var bmp = new Bitmap(w, boxH, PixelFormat.Format32bppArgb))
                {
                    bmp.SetResolution(dpiX, dpiY);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Black);
                        TextRenderer.DrawText(g, "H", f, new Rectangle(0, 0, w, boxH), Color.White,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }
                    var (top, bottom) = InkRows(bmp);
                    if (top >= 0)
                    {
                        float ink = (top + bottom + 1) / 2f;
                        shift = (int)Math.Round(boxH / 2f - ink, MidpointRounding.AwayFromZero);
                        int cap = Math.Max(1, boxH / 4);
                        shift = Math.Max(-cap, Math.Min(cap, shift));
                    }
                }
            }
            catch { shift = 0; }
            lock (shifts) shifts[key] = shift;
            return shift;
        }

        // the first and last rows with lit (green > 110) pixels; -1 when none
        static (int, int) InkRows(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height, top = -1, bottom = -1;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[w];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, w);
                    for (int x = 0; x < w; x++)
                        if (((row[x] >> 8) & 255) > 110) { if (top < 0) top = y; bottom = y; break; }
                }
            }
            finally { bmp.UnlockBits(data); }
            return (top, bottom);
        }

        internal static bool Centres(TextFormatFlags fl) =>
            (fl & TextFormatFlags.VerticalCenter) != 0 && (fl & TextFormatFlags.SingleLine) != 0 && (fl & TextFormatFlags.WordBreak) == 0;

        static bool IsIconFont(Font f) => f != null && (f.Name.StartsWith("Segoe MDL2", StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith("Segoe Fluent", StringComparison.OrdinalIgnoreCase));

        // TextRenderer.DrawText, with single-line centred text moved onto its visual middle
        public static void Text(Graphics g, string text, Font font, Rectangle r, Color c, TextFormatFlags fl)
        {
            if (Centres(fl) && !string.IsNullOrEmpty(text) && !IsIconFont(font)) r.Offset(0, InkShift(g, font, r.Height));
            TextRenderer.DrawText(g, text, font, r, c, fl);
        }

        public static void Text(Graphics g, string text, Font font, Rectangle r, Color c) =>
            TextRenderer.DrawText(g, text, font, r, c);
    }
}
