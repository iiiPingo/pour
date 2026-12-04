using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pour
{
    // Grayscale antialiased text everywhere (no ClearType colour fringes).
    // Owner-drawn text sets the hint on its Graphics (Theme.Crisp). Native controls (TextBox)
    // draw with the HFONT they are given, so they get a copy of their Font made with ANTIALIASED_QUALITY.
    static class Crisp
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class LOGFONT
        {
            public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
            public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
        }
        [DllImport("gdi32.dll", CharSet = CharSet.Auto)] static extern IntPtr CreateFontIndirect([In] LOGFONT lf);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int WM_SETFONT = 0x0030;
        const byte ANTIALIASED_QUALITY = 4;

        // gives a native control a grayscale-antialiased copy of its Font
        public static void ApplyFont(Control c, ref IntPtr hfont)
        {
            if (c == null || !c.IsHandleCreated) return;
            try
            {
                var lf = new LOGFONT();
                c.Font.ToLogFont(lf);
                lf.lfQuality = ANTIALIASED_QUALITY;
                IntPtr h = CreateFontIndirect(lf);
                if (h == IntPtr.Zero) return;
                SendMessage(c.Handle, WM_SETFONT, h, (IntPtr)1);
                Free(ref hfont);
                hfont = h;
            }
            catch { }
        }

        public static void Free(ref IntPtr hfont)
        {
            if (hfont == IntPtr.Zero) return;
            try { DeleteObject(hfont); } catch { }
            hfont = IntPtr.Zero;
        }
    }

    class CrispTextBox : TextBox
    {
        IntPtr hf;
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Crisp.ApplyFont(this, ref hf); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Crisp.ApplyFont(this, ref hf); }
        protected override void OnHandleDestroyed(EventArgs e) { base.OnHandleDestroyed(e); Crisp.Free(ref hf); }
    }

    // One line of text in two fonts: Arabic runs in Noto Sans Arabic, the rest in Lexend, placed in
    // bidi order. A line whose first letter is Arabic is right-aligned and reads right to left.
    // Too long: cut at the logical end with "…". Never clipped top or bottom (NoClipping).
    static class MixedText
    {
        const TextFormatFlags Base = TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix
            | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping;
        const TextFormatFlags Measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        sealed class Piece { public string Text; public bool Arabic, Rtl; public int X, W; }
        sealed class Line { public List<Piece> Pieces = new List<Piece>(); public bool Rtl; public int Width; }

        static readonly Dictionary<string, Line> cache = new Dictionary<string, Line>();

        public static void Draw(Graphics g, string text, Weight w, float pt, float scale, Rectangle r, Color c)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 0) return;
            var lat = Theme.Ui(w, pt, scale);
            if (!Bidi.HasRtl(text))
            {
                TextRenderer.DrawText(g, text, lat, r, c, Base | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
                return;
            }
            var ar = Theme.UiArabic(w, pt, scale);
            var line = Get(g, text, lat, ar, r.Width);
            int x0 = line.Rtl ? r.Right - line.Width : r.X;
            foreach (var p in line.Pieces)
            {
                var pr = new Rectangle(x0 + p.X, r.Y, p.W, r.Height);
                TextRenderer.DrawText(g, p.Text, p.Arabic ? ar : lat, pr, c,
                    Base | (p.Rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left));
            }
        }

        static Line Get(Graphics g, string text, Font lat, Font ar, int width)
        {
            string key = text + "\u0001" + lat.Name + lat.Size + "\u0001" + ar.Size + "\u0001" + width;
            if (cache.TryGetValue(key, out var hit)) return hit;
            var line = Build(g, text, lat, ar);
            if (line.Width > width)
            {
                // longest logical start that still fits with "…" after it
                int lo = 0, hi = text.Length - 1;
                Line best = Build(g, "…", lat, ar);
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    var l = Build(g, Bidi.Prefix(text, mid) + "…", lat, ar);
                    if (l.Width <= width) { best = l; lo = mid + 1; } else hi = mid - 1;
                }
                best.Rtl = line.Rtl;   // keep the alignment of the whole text
                line = best;
            }
            if (cache.Count > 600) cache.Clear();
            cache[key] = line;
            return line;
        }

        static Line Build(Graphics g, string text, Font lat, Font ar)
        {
            var line = new Line();
            var runs = Bidi.VisualOrder(Bidi.Runs(text, out bool rtl), rtl);
            line.Rtl = rtl;
            int x = 0;
            foreach (var run in runs)
            {
                string s = run.Of(text);
                var f = run.Arabic ? ar : lat;
                int w = TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Measure | (run.Rtl ? TextFormatFlags.RightToLeft : 0)).Width;
                if (s.Trim().Length == 0) w = Math.Max(w, TextRenderer.MeasureText(g, "x" + s + "x", f, Size.Empty, Measure).Width - TextRenderer.MeasureText(g, "xx", f, Size.Empty, Measure).Width);
                line.Pieces.Add(new Piece { Text = s, Arabic = run.Arabic, Rtl = run.Rtl, X = x, W = w });
                x += w;
            }
            line.Width = x;
            return line;
        }
    }
}
