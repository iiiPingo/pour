using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pour
{
    enum ThemeMode { Dark, Oled, Light }

    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Nav, Card, CardSoft, CardHi, CardHover, Field, Selected, Border, Hairline,
            Text, Sub, Dim, Track, Red, Green, MenuBack, MenuHi, MenuSep;

        static Color G(int v) => Color.FromArgb(v, v, v);
        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static readonly Palette Dark = new Palette
        {
            Mode = ThemeMode.Dark,
            Bg = G(32), Nav = G(27), Card = G(45), CardSoft = G(39), CardHi = G(52), CardHover = G(58),
            Field = G(52), Selected = G(72), Border = G(62), Hairline = Color.Empty,
            Text = G(242), Sub = G(170), Dim = G(120), Track = G(68),
            Red = Color.FromArgb(240, 96, 96), Green = Color.FromArgb(76, 195, 138),
            MenuBack = G(40), MenuHi = G(60), MenuSep = G(64),
        };

        // Discord Onyx style: pure black canvas, near-black raised surfaces, #1F1F24 hairlines
        public static readonly Palette Oled = new Palette
        {
            Mode = ThemeMode.Oled,
            Bg = H(0x000000), Nav = H(0x000000), Card = H(0x131316), CardSoft = H(0x0D0D10), CardHi = H(0x1A1A1E), CardHover = H(0x202026),
            Field = H(0x1A1A1E), Selected = H(0x2A2A30), Border = H(0x1F1F24), Hairline = H(0x1F1F24),
            Text = G(242), Sub = G(170), Dim = G(120), Track = H(0x2A2A30),
            Red = Color.FromArgb(240, 96, 96), Green = Color.FromArgb(76, 195, 138),
            MenuBack = H(0x0D0D10), MenuHi = H(0x1C1C21), MenuSep = H(0x1F1F24),
        };

        // Minibar Light (Rose-Clay): #F7F1EF canvas, #FCF9F8 raised surfaces, #E4D7D3 hairlines
        public static readonly Palette Light = new Palette
        {
            Mode = ThemeMode.Light,
            Bg = H(0xF7F1EF), Nav = H(0xF7F1EF), Card = H(0xFCF9F8), CardSoft = H(0xF4ECE9), CardHi = H(0xF9F4F2), CardHover = H(0xEFE6E3),
            Field = H(0xFCF9F8), Selected = H(0xE4D7D3), Border = H(0xE4D7D3), Hairline = H(0xE4D7D3),
            Text = H(0x1E1918), Sub = H(0x5E5350), Dim = H(0x7A6D69), Track = H(0xCFC0BC),
            Red = H(0xC42B1C), Green = H(0x107C10),
            MenuBack = H(0xFCF9F8), MenuHi = H(0xEFE6E3), MenuSep = H(0xE4D7D3),
        };

        public static Palette For(ThemeMode m) => m == ThemeMode.Oled ? Oled : m == ThemeMode.Light ? Light : Dark;
    }

    static class Theme
    {
        public static Palette P { get; private set; } = Palette.Dark;
        public static ThemeMode Mode => P.Mode;
        public static bool IsLight => P.Mode == ThemeMode.Light;
        public static bool Oled
        {
            get => P.Mode == ThemeMode.Oled;
            set => SetMode(value ? ThemeMode.Oled : ThemeMode.Dark);
        }

        public static Color Bg => P.Bg;
        public static Color Nav => P.Nav;
        public static Color Card => P.Card;
        public static Color CardSoft => P.CardSoft;
        public static Color CardHi => P.CardHi;
        public static Color CardHover => P.CardHover;
        public static Color Field => P.Field;
        public static Color Selected => P.Selected;
        public static Color Border => P.Border;
        public static Color Hairline => P.Hairline;
        public static Color Text => P.Text;
        public static Color Sub => P.Sub;
        public static Color Dim => P.Dim;
        public static Color Track => P.Track;
        public static Color Red => P.Red;
        public static Color Green => P.Green;
        public static Color MenuBack => P.MenuBack;
        public static Color MenuHi => P.MenuHi;
        public static Color MenuSep => P.MenuSep;

        public static readonly Color Ink = Color.FromArgb(22, 22, 22);
        public static readonly Color DefaultAccent = Color.FromArgb(208, 100, 74); // #D0644A Pour terracotta
        public static readonly Color OsuPink = Color.FromArgb(255, 92, 158);       // #FF5C9E family pink
        public static Color Accent { get; private set; } = DefaultAccent;
        public static Color AccentHover { get; private set; } = Mix(DefaultAccent, Color.White, 0.16f);
        public static Color AccentSoft { get; private set; } = Color.FromArgb(40, DefaultAccent);
        public static Color OnAccent => Accent.ToArgb() == DefaultAccent.ToArgb() ? Color.FromArgb(255, 248, 244) : Ink;
        public static Color AccentText => IsLight ? Mix(Accent, Color.Black, 0.45f) : Accent;

        public static ThemeMode ParseMode(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "oled": return ThemeMode.Oled;
                case "light": return ThemeMode.Light;
                default: return ThemeMode.Dark;
            }
        }

        public static string ModeName(ThemeMode m) => m == ThemeMode.Oled ? "oled" : m == ThemeMode.Light ? "light" : "dark";

        public static void SetMode(ThemeMode m) => P = Palette.For(m);

        public static void SetAccent(Color c)
        {
            c = Color.FromArgb(255, c.R, c.G, c.B);
            Accent = c;
            AccentHover = Mix(c, Color.White, c.ToArgb() == DefaultAccent.ToArgb() ? 0.16f : 0.22f);
            AccentSoft = Color.FromArgb(40, c);
            SetLogoColours(c);
        }

        public static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));

        public static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

        public static bool TryHex(string s, out Color c)
        {
            c = DefaultAccent;
            s = (s ?? "").Trim().TrimStart('#');
            if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out int v)) return false;
            c = Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
            return true;
        }

        public static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

        public static void ApplyWindowChrome(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int round = 2; Native.DwmSetWindowAttribute(h, 33, ref round, 4);
                int dark = IsLight ? 0 : 1; Native.DwmSetWindowAttribute(h, 20, ref dark, 4);
                int border = ColorRef(Border); Native.DwmSetWindowAttribute(h, 34, ref border, 4);
            }
            catch { }
        }

        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        static readonly string UiFamily = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

        public static Font Ui(float size) => AppFonts.Make(AppFonts.Medium, size, false) ?? new Font(UiFamily, size);
        public static Font UiBold(float size) => AppFonts.Make(AppFonts.Bold, size, true) ?? new Font(UiFamily, size, FontStyle.Bold);

        static bool FontExists(string name)
        {
            try { using (var f = new Font(name, 10)) return f.Name == name; } catch { return false; }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, Color c, float rad)
        {
            if (r.Width < 1 || r.Height < 1) return;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Stroke(Graphics g, RectangleF r, Color c, float rad, float w = 1)
        {
            if (r.Width < 1 || r.Height < 1) return;
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        // ---------------------------------------------------------------- logo & window icon (Refill pattern)
        public static readonly Color DefaultLogoA = Color.FromArgb(92, 26, 27);
        public static readonly Color DefaultLogoB = Color.FromArgb(196, 96, 62);
        public static Color LogoA { get; private set; } = DefaultLogoA;
        public static Color LogoB { get; private set; } = DefaultLogoB;
        static readonly Dictionary<int, Bitmap> logos = new Dictionary<int, Bitmap>();
        static Icon appIcon;
        static bool appIconMade;

        public static void SetLogoColours(Color c)
        {
            bool def = c.ToArgb() == DefaultAccent.ToArgb();
            LogoA = def ? DefaultLogoA : Mix(c, Color.Black, 0.55f);
            LogoB = def ? DefaultLogoB : Mix(c, Color.White, 0.08f);
            lock (logos) { foreach (var b in logos.Values) b.Dispose(); logos.Clear(); }
            if (appIconMade) appIcon?.Dispose();
            appIcon = null;
            appIconMade = false;
        }

        public static Icon AppIcon
        {
            get
            {
                if (appIcon != null) return appIcon;
                try
                {
                    if (LogoA.ToArgb() == DefaultLogoA.ToArgb() && LogoB.ToArgb() == DefaultLogoB.ToArgb())
                    {
                        using (var st = typeof(Theme).Assembly.GetManifestResourceStream("pour.ico"))
                        {
                            if (st != null) { appIcon = new Icon(st); return appIcon; }
                        }
                    }
                    using (var bmp = RenderLogo(64))
                    {
                        IntPtr h = bmp.GetHicon();
                        using (var tmp = Icon.FromHandle(h)) appIcon = (Icon)tmp.Clone();
                        Native.DestroyIcon(h);
                    }
                    appIconMade = true;
                }
                catch { appIcon = SystemIcons.Application; }
                return appIcon;
            }
        }

        // Keep on top (the pin button), Pulp's icon: two stacked windows, the front one solid
        public static void DrawOnTopIcon(Graphics g, RectangleF box, Color c, float scale)
        {
            float u = Math.Min(box.Width, box.Height) / 16f;   // drawn on a 16-unit grid
            float x = box.X + (box.Width - 16 * u) / 2, y = box.Y + (box.Height - 16 * u) / 2;
            float w = Math.Max(1f, 1.4f * scale);
            var before = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Stroke(g, new RectangleF(x + 5.5f * u, y + 1.5f * u, 9 * u, 9 * u), c, 2 * u, w);
            Fill(g, new RectangleF(x + 1.5f * u, y + 5.5f * u, 9 * u, 9 * u), c, 2 * u);
            g.SmoothingMode = before;
        }

        public static void DrawLogo(Graphics g, RectangleF r)
        {
            try
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                Bitmap bmp;
                lock (logos) { if (!logos.TryGetValue(px, out bmp)) logos[px] = bmp = RenderLogo(px); }
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = old;
            }
            catch { Fill(g, r, Card, r.Width * 0.24f); }
        }

        public static Bitmap RenderLogo(int px)
        {
            int n = Math.Max(32, px * 4);
            bool small = px < 40;
            using (var big = new Bitmap(n, n, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    var tile = new RectangleF(0, 0, n - 1, n - 1);
                    using (var path = Round(tile, n * 0.24f))
                    using (var b = new LinearGradientBrush(new PointF(0, 0), new PointF(n, n), LogoA, LogoB) { WrapMode = WrapMode.TileFlipXY })
                        g.FillPath(b, path);
                    DrawDripper(g, new RectangleF(n * 0.24f, n * 0.22f, n * 0.52f, n * 0.57f), Color.White, small ? (Color?)null : LogoA);
                }
                var outp = new Bitmap(px, px, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(outp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    g.DrawImage(big, new Rectangle(0, 0, px, px));
                }
                return outp;
            }
        }

        public static void DrawDripper(Graphics g, RectangleF box, Color c, Color? rib = null)
        {
            Func<float, float, PointF> P = (u, v) => new PointF(box.X + u * box.Width, box.Y + v * box.Height);
            using (var b = new SolidBrush(c))
            {
                FillRound(g, b, RectangleF.FromLTRB(box.X, box.Y, box.Right, box.Y + box.Height * 0.123f), box.Height * 0.05f);
                g.FillPolygon(b, new[] { P(0.096f, 0.10f), P(0.904f, 0.10f), P(0.587f, 0.526f), P(0.413f, 0.526f) });
                g.FillPolygon(b, Drop(box.X + box.Width * 0.5f, box.Y + box.Height * 0.585f, box.Height * 0.22f));
                FillRound(g, b, RectangleF.FromLTRB(P(0.115f, 0).X, P(0, 0.877f).Y, P(0.885f, 0).X, box.Bottom), box.Height * 0.06f);
            }
            if (rib.HasValue)
                using (var pen = new Pen(rib.Value, Math.Max(1f, box.Width * 0.03f)))
                    for (int k = -1; k <= 1; k++) g.DrawLine(pen, P(0.5f + k * 0.144f, 0.175f), P(0.5f + k * 0.048f, 0.44f));
        }

        static void FillRound(Graphics g, Brush b, RectangleF r, float rad)
        {
            using (var p = Round(r, Math.Max(0.5f, rad))) g.FillPath(b, p);
        }

        static PointF[] Drop(float cx, float top, float h)
        {
            float w = h * 0.72f;
            var pts = new PointF[64];
            for (int i = 0; i < pts.Length; i++)
            {
                double t = 2 * Math.PI * i / pts.Length;
                double x = Math.Sin(t) * Math.Sin(t / 2), y = -Math.Cos(t);
                pts[i] = new PointF(cx + (float)(x * w * 0.62), top + (float)((y + 1) / 2 * h));
            }
            return pts;
        }
    }

    static class AppFonts
    {
        public static FontFamily Medium, Bold;
        static readonly System.Drawing.Text.PrivateFontCollection[] pfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, ref uint pcFonts);

        static AppFonts()
        {
            try
            {
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var names = new[] { "fonts.Lexend-Medium.ttf", "fonts.Lexend-Bold.ttf" };
                for (int i = 0; i < names.Length; i++)
                {
                    byte[] data;
                    using (var st = typeof(AppFonts).Assembly.GetManifestResourceStream(names[i]))
                    {
                        if (st == null) return;
                        data = new byte[st.Length];
                        int read = 0;
                        while (read < data.Length) { int n = st.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    }
                    IntPtr mem = Marshal.AllocCoTaskMem(data.Length);
                    Marshal.Copy(data, 0, mem, data.Length);
                    pfc[i].AddMemoryFont(mem, data.Length);
                    if (windows)
                    {
                        uint count = 0;
                        if (AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count) == IntPtr.Zero) return;
                    }
                }
                if (pfc[0].Families.Length == 0 || pfc[1].Families.Length == 0) return;
                Medium = pfc[0].Families[0];
                Bold = pfc[1].Families[0];
            }
            catch { Medium = Bold = null; }
        }

        public static Font Make(FontFamily f, float size, bool bold)
        {
            if (f == null) return null;
            try
            {
                var want = bold ? FontStyle.Bold : FontStyle.Regular;
                var other = bold ? FontStyle.Regular : FontStyle.Bold;
                var style = f.IsStyleAvailable(want) ? want : f.IsStyleAvailable(other) ? other : (FontStyle?)null;
                return style == null ? null : new Font(f, size, style.Value);
            }
            catch { return null; }
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        static Color Back => Theme.MenuBack;
        static Color Hi => Theme.MenuHi;
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color MenuItemPressedGradientBegin => Hi;
        public override Color MenuItemPressedGradientEnd => Hi;
        public override Color SeparatorDark => Theme.MenuSep;
        public override Color SeparatorLight => Back;
        public override Color CheckBackground => Back;
        public override Color CheckSelectedBackground => Hi;
        public override Color CheckPressedBackground => Hi;
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Sub;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            using (var f = new Font(Theme.IconFont, 9f))
                TextRenderer.DrawText(e.Graphics, "\uE73E", f, e.ImageRectangle, Theme.AccentText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
