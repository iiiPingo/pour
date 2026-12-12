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

    // every colour the UI draws with, per theme. The premium look (Refill 1.4's, shared by the family): the page is a deep
    // gradient lit by the accent; cards, buttons and pills are panes of glass over it (G* are see-through, drawn by
    // Theme.Fill and Theme.Tile). Bg, Card, CardHi and the rest stay as solid stand-ins, so Theme.Fill knows which glass a
    // colour means and a native control's BackColor stays a real colour.
    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Nav, Card, CardSoft, CardHi, CardHover, Field, Selected, Border, Hairline,
            Text, Sub, Dim, Track, Red, Green, MenuBack, MenuHi, MenuSep, MenuEdge;
        // the gradient: top and bottom of the page, how strongly the accent glows in the top right corner (A) and its
        // partner colour in the bottom left (B), the side menu's shade, the lit edge of raised surfaces and the sunken well
        public Color CanvasTop, CanvasBottom, NavShade, EdgeTop, EdgeBottom, Well;
        public int GlowA, GlowB, Grain;
        // see-through fills for the surface stand-ins (same order as the solid ones)
        public Color GCard, GCardSoft, GCardHi, GCardHover, GSelected;

        static Color G(int v) => Color.FromArgb(v, v, v);
        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        static Color W(int a) => Color.FromArgb(a, 255, 255, 255);
        static Color K(int a) => Color.FromArgb(a, 0, 0, 0);

        // a see-through colour laid over a solid one
        public static Color Over(Color under, Color over)
        {
            float a = over.A / 255f;
            return Color.FromArgb(255, (int)Math.Round(under.R + (over.R - under.R) * a), (int)Math.Round(under.G + (over.G - under.G) * a), (int)Math.Round(under.B + (over.B - under.B) * a));
        }

        // the solid stand-ins follow from the glass (each a different value, so a colour always says which surface it is)
        Palette Done()
        {
            Bg = Color.FromArgb((int)(CanvasTop.R + (CanvasBottom.R - CanvasTop.R) * 0.45f), (int)(CanvasTop.G + (CanvasBottom.G - CanvasTop.G) * 0.45f), (int)(CanvasTop.B + (CanvasBottom.B - CanvasTop.B) * 0.45f));
            Nav = Over(Bg, NavShade);
            var used = new HashSet<int> { Bg.ToArgb(), Nav.ToArgb(), Field.ToArgb() };
            Color Key(Color glass)
            {
                var c = Over(Bg, glass);
                while (!used.Add(c.ToArgb())) c = Color.FromArgb(255, Math.Min(255, c.R + 1), c.G, c.B);
                return c;
            }
            Card = Key(GCard); CardSoft = Key(GCardSoft); CardHi = Key(GCardHi); CardHover = Key(GCardHover); Selected = Key(GSelected);
            return this;
        }

        public static readonly Palette Dark = new Palette
        {
            Mode = ThemeMode.Dark,
            CanvasTop = H(0x1E1C27), CanvasBottom = H(0x0E0D13), GlowA = 44, GlowB = 30, Grain = 5,
            NavShade = K(92), EdgeTop = W(34), EdgeBottom = W(7), Well = K(70),
            GCard = W(13), GCardSoft = W(7), GCardHi = W(21), GCardHover = W(23), GSelected = W(30),
            Field = H(0x121118), Border = W(30), Hairline = W(17),
            Text = H(0xF5F4F8), Sub = H(0xC6C4D0), Dim = H(0xBAB8C4), Track = W(24),
            Red = Color.FromArgb(255, 160, 156), Green = Color.FromArgb(108, 214, 160),
            MenuBack = H(0x1F1E27), MenuHi = H(0x2D2C36), MenuSep = H(0x302F3A), MenuEdge = H(0x383743),
        }.Done();

        // OLED: still pure black, with a faint glow of the accent and near-black glass
        public static readonly Palette Oled = new Palette
        {
            Mode = ThemeMode.Oled,
            CanvasTop = H(0x000000), CanvasBottom = H(0x000000), GlowA = 26, GlowB = 16, Grain = 0,
            NavShade = K(0), EdgeTop = W(30), EdgeBottom = W(9), Well = W(6),
            GCard = W(10), GCardSoft = W(6), GCardHi = W(16), GCardHover = W(20), GSelected = W(26),
            Field = H(0x0B0B0E), Border = W(32), Hairline = W(22),
            Text = G(242), Sub = G(178), Dim = G(150), Track = W(26),
            Red = Color.FromArgb(255, 112, 112), Green = Color.FromArgb(96, 206, 150),
            MenuBack = H(0x0E0E12), MenuHi = H(0x1D1D23), MenuSep = H(0x24242B), MenuEdge = H(0x2A2A31),
        }.Done();

        // Light: a soft white lit by the accent, frosted white cards
        public static readonly Palette Light = new Palette
        {
            Mode = ThemeMode.Light,
            CanvasTop = H(0xF8F7FC), CanvasBottom = H(0xE9E7F0), GlowA = 62, GlowB = 40, Grain = 4,
            NavShade = W(120), EdgeTop = W(255), EdgeBottom = K(26), Well = K(10),
            GCard = W(208), GCardSoft = W(140), GCardHi = W(240), GCardHover = W(170), GSelected = K(16),
            Field = H(0xFFFFFF), Border = K(30), Hairline = K(22),
            Text = H(0x18181D), Sub = H(0x4A4954), Dim = H(0x5A5964), Track = K(34),
            Red = H(0xB3261E), Green = H(0x107C10),
            MenuBack = H(0xFFFFFF), MenuHi = H(0xEFEEF4), MenuSep = H(0xE3E2E9), MenuEdge = H(0xDAD9E1),
        }.Done();

        public static Palette For(ThemeMode m) => m == ThemeMode.Oled ? Oled : m == ThemeMode.Light ? Light : Dark;
    }

    static partial class Theme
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
        public static Color MenuEdge => P.MenuEdge;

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

        // Windows 11 frame: rounded corners, dark or light, and a border that reads as the glass's own edge
        public static void ApplyWindowChrome(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int round = 2; Native.DwmSetWindowAttribute(h, 33, ref round, 4);
                int dark = IsLight ? 0 : 1; Native.DwmSetWindowAttribute(h, 20, ref dark, 4);
                int border = ColorRef(Palette.Over(P.CanvasTop, P.Mode == ThemeMode.Oled ? P.Border : P.Hairline)); Native.DwmSetWindowAttribute(h, 34, ref border, 4);
                int cap = ColorRef(P.CanvasTop); Native.DwmSetWindowAttribute(h, 35, ref cap, 4);
            }
            catch { }
        }

        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        static readonly string UiFamily = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

        public static Font Ui(float size) => Fonts.Get(Weight.Medium, size, Fonts.PrimaryScale());
        public static Font UiBold(float size) => Fonts.Get(Weight.Bold, size, Fonts.PrimaryScale());
        public static Font Ui(Weight w, float pt, float scale) => Fonts.Get(w, pt, scale);
        public static Font UiArabic(Weight w, float pt, float scale) => Fonts.Get(w, pt, scale, true);
        public static Font Icon(float pt, float scale) => Fonts.Plain(IconFont, pt, scale);

        public static void Crisp(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }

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

        // a solid stand-in (Card, CardHover, Selected...) is drawn as its see-through glass; any other colour as it is
        public static void Fill(Graphics g, RectangleF r, Color c, float rad)
        {
            if (r.Width < 1 || r.Height < 1) return;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(Glass(c))) g.FillPath(b, p);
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
        static System.Drawing.Icon appIcon;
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

        public static System.Drawing.Icon AppIcon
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
                            if (st != null) { appIcon = new System.Drawing.Icon(st); return appIcon; }
                        }
                    }
                    using (var bmp = RenderLogo(64))
                    {
                        IntPtr h = bmp.GetHicon();
                        using (var tmp = System.Drawing.Icon.FromHandle(h)) appIcon = (System.Drawing.Icon)tmp.Clone();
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
        public static FontFamily Medium => Fonts.Family(Fonts.SansMedium);
        public static FontFamily Bold => Fonts.Family(Fonts.Sans);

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
        public override Color MenuBorder => Theme.MenuEdge;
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
            Theme.Crisp(e.Graphics);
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
            Theme.Crisp(e.Graphics);
            Icons.Glyph(e.Graphics, "\uE73E", Theme.Icon(9f, Fonts.PrimaryScale()), e.ImageRectangle, Theme.AccentText);
        }
    }
}
