using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Pour
{
    // The premium look (the family's, from Refill): the panel's page is one deep gradient, lit by the accent in the top right
    // corner and by a partner colour in the bottom left, with a fine grain so the dark tones don't band. Cards, buttons and
    // pills are glass laid over it. The picture is made once per panel size, theme and accent and then only copied, so
    // nothing runs while Pour is idle.
    static partial class Theme
    {
        // a see-through fill for a surface stand-in (Card, CardHover, Selected and the rest); any other colour is returned as it is
        public static Color Glass(Color c)
        {
            if (c.A != 255) return c;
            int v = c.ToArgb();
            if (v == P.Card.ToArgb()) return P.GCard;
            if (v == P.CardSoft.ToArgb()) return P.GCardSoft;
            if (v == P.CardHi.ToArgb()) return P.GCardHi;
            if (v == P.CardHover.ToArgb()) return P.GCardHover;
            if (v == P.Selected.ToArgb()) return P.GSelected;
            return c;
        }

        // mixes two colours including how see-through they are
        public static Color MixA(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)Math.Round(a.A + (b.A - a.A) * t), (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        // the accent's partner for the second glow: the accent turned 50 degrees back round the colour wheel, a little softer
        public static Color Partner
        {
            get
            {
                float h = Accent.GetHue(), sat = Accent.GetSaturation(), l = Accent.GetBrightness();
                if (sat < 0.12f) return Color.FromArgb(150, 140, 200);   // silver: a cool lilac
                return FromHsl((h + 310f) % 360f, Math.Min(1f, sat * 0.9f), Math.Max(0.45f, Math.Min(0.62f, l)));
            }
        }

        public static Color FromHsl(float h, float s, float l)
        {
            float c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60f % 2 - 1)), m = l - c / 2;
            float r, g, b;
            if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; } else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; } else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
            return Color.FromArgb(255, (int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        // ------------------------------------------------------------ the page picture, per size (a few kept, the oldest dropped)
        static readonly List<KeyValuePair<long, Bitmap>> canvases = new List<KeyValuePair<long, Bitmap>>();
        static readonly object canvasLock = new object();
        public static int CanvasBuildsForTest;

        static long CanvasKey(Size z) => ((long)z.Width << 40) ^ ((long)z.Height << 20) ^ ((long)Mode << 60) ^ (uint)Accent.ToArgb();

        // paints the page picture of a window this size into r (window coordinates)
        public static void Canvas(Graphics g, Size window, Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            window = new Size(Math.Max(1, window.Width), Math.Max(1, window.Height));
            try
            {
                lock (canvasLock)
                {
                    long key = CanvasKey(window);
                    Bitmap bmp = null;
                    foreach (var kv in canvases) if (kv.Key == key) { bmp = kv.Value; break; }
                    if (bmp == null)
                    {
                        bmp = BuildCanvas(window);
                        canvases.Add(new KeyValuePair<long, Bitmap>(key, bmp));
                        while (canvases.Count > 6) { canvases[0].Value.Dispose(); canvases.RemoveAt(0); }
                    }
                    var inside = Rectangle.Intersect(r, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    if (inside != r) using (var b = new SolidBrush(P.CanvasBottom)) g.FillRectangle(b, r);
                    if (inside.Width <= 0 || inside.Height <= 0) return;
                    // the picture is opaque, so a plain copy is exact; the modes are put back by hand
                    var im = g.InterpolationMode; var po = g.PixelOffsetMode; var cm = g.CompositingMode;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(bmp, inside, inside, GraphicsUnit.Pixel);
                    g.InterpolationMode = im; g.PixelOffsetMode = po; g.CompositingMode = cm;
                }
            }
            catch { using (var b = new SolidBrush(P.Bg)) g.FillRectangle(b, r); }
        }

        static Bitmap BuildCanvas(Size z)
        {
            CanvasBuildsForTest++;
            int w = z.Width, h = z.Height;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                using (var b = new LinearGradientBrush(new Rectangle(0, -1, w, h + 2), P.CanvasTop, P.CanvasBottom, 90f))
                    g.FillRectangle(b, 0, 0, w, h);
                float big = Math.Max(w, h);
                if (P.GlowA > 0) Glow(g, new PointF(w * 0.86f, -h * 0.10f), big * 0.62f, big * 0.46f, Color.FromArgb(P.GlowA, Accent));
                if (P.GlowB > 0) Glow(g, new PointF(w * 0.04f, h * 1.06f), big * 0.52f, big * 0.38f, Color.FromArgb(P.GlowB, Partner));
                if (P.Grain > 0)
                    using (var tb = new TextureBrush(GrainTile()) { WrapMode = WrapMode.Tile })
                        g.FillRectangle(tb, 0, 0, w, h);
            }
            return bmp;
        }

        // a soft round light: strong in the middle, fading smoothly to nothing at its edge
        static void Glow(Graphics g, PointF c, float rx, float ry, Color col)
        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(c.X - rx, c.Y - ry, rx * 2, ry * 2);
                using (var pb = new PathGradientBrush(path))
                {
                    pb.CenterPoint = c;
                    pb.CenterColor = col;
                    pb.SurroundColors = new[] { Color.FromArgb(0, col) };
                    pb.Blend = new Blend { Factors = new[] { 0f, 0.08f, 0.3f, 0.62f, 0.88f, 1f }, Positions = new[] { 0f, 0.2f, 0.45f, 0.7f, 0.9f, 1f } };
                    g.FillPath(pb, path);
                }
            }
        }

        static Bitmap grain;
        static int grainFor = -1;
        // a 96 px tile of faint light and dark specks (the same every time, so the page never shimmers)
        static Bitmap GrainTile()
        {
            if (grain != null && grainFor == P.Grain) return grain;
            grain?.Dispose();
            var rnd = new Random(1407);
            var t = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
            for (int y = 0; y < 96; y++)
                for (int x = 0; x < 96; x++)
                {
                    int v = rnd.Next(-P.Grain, P.Grain + 1);
                    t.SetPixel(x, y, v >= 0 ? Color.FromArgb(v, 255, 255, 255) : Color.FromArgb(-v, 0, 0, 0));
                }
            grainFor = P.Grain;
            return grain = t;
        }

        // ------------------------------------------------------------ glass, light and the juice
        // a card: a pane of tinted glass over the page's gradient, with a lit top edge
        public static void Tile(Graphics g, RectangleF r, Color c, float rad, float scale)
        {
            Fill(g, r, c, rad);
            Lit(g, r, rad, scale);
        }

        // the edge round a raised surface: brighter along the top, as if lit from above
        public static void Lit(Graphics g, RectangleF r, float rad, float scale)
        {
            if (r.Width < 2 || r.Height < 2) return;
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var p = Round(e, rad))
            using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), P.EdgeTop, P.EdgeBottom, 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }

        // a primary button, an on switch, a progress bar: the accent as a gradient, brighter at the top, with a lit rim
        public static void AccentFill(Graphics g, RectangleF r, float rad, double hover = 0, int alpha = 255, Color? accent = null)
        {
            if (r.Width < 1 || r.Height < 1) return;
            var a = accent ?? Accent;
            var top = Mix(a, Color.White, (float)(0.20 + 0.10 * hover));
            var bottom = Mix(a, Color.Black, (float)(0.06 - 0.04 * hover));
            using (var p = Round(r, rad))
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Color.FromArgb(alpha, top), Color.FromArgb(alpha, bottom), 90f))
                g.FillPath(b, p);
            if (r.Height >= 6 && alpha > 200)
            {
                var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                using (var p = Round(e, rad))
                using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), Color.FromArgb(110, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                using (var pen = new Pen(b, 1f))
                    g.DrawPath(pen, p);
            }
        }

        // the filled part of a progress bar: any solid colour as a lit gradient (the accent, green when done, red on error)
        public static void Bar(Graphics g, RectangleF r, Color c, float rad)
        {
            if (r.Width < 1 || r.Height < 1) return;
            if (c.A < 255 || Glass(c) != c) { Fill(g, r, c, rad); return; }
            AccentFill(g, r, rad, 0, 255, c);
        }

        // a soft light round a shape, drawn behind it (the chosen page's pill, hovered primaries, a focused field)
        public static void Halo(Graphics g, RectangleF r, float rad, Color c, float spread, int alpha)
        {
            for (int i = 3; i >= 1; i--)
            {
                float d = spread * i / 3f;
                var e = RectangleF.Inflate(r, d, d);
                Fill(g, e, Color.FromArgb(Math.Max(0, Math.Min(255, alpha / (i + 1))), c), rad + d);
            }
        }

        // a sunken well: switch tracks, the segmented picker's groove, progress and slider tracks
        public static void Well(Graphics g, RectangleF r, float rad, float scale)
        {
            Fill(g, r, P.Well, rad);
            if (r.Width < 2 || r.Height < 2) return;
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var p = Round(e, rad))
            using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), IsLight ? Color.FromArgb(34, 0, 0, 0) : Color.FromArgb(70, 0, 0, 0), IsLight ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(22, 255, 255, 255), 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }

        // a recessed input: the solid field colour (a native text box sits on it) with a sunken edge
        public static void FieldBox(Graphics g, RectangleF r, float rad, float scale, bool focused = false, bool error = false)
        {
            if (focused && !error) Halo(g, r, rad, Accent, 3f * scale, 70);
            Fill(g, r, P.Field, rad);
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            if (error) { Stroke(g, e, P.Red, rad, Math.Max(1, scale)); return; }
            if (focused) { Stroke(g, e, Color.FromArgb(200, AccentText), rad, Math.Max(1, scale)); return; }
            using (var p = Round(e, rad))
            using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), IsLight ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(60, 0, 0, 0), IsLight ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255), 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }
    }
}
