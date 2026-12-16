using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace Pour
{
    // Settings > "Smooth scrolling and animations". When it is on, hovers fade in and out, the side menu's highlight slides
    // to the page you pick and the new page fades in over the old one. When it is off every one of these snaps straight
    // to where it ends. One 15 ms timer drives them all, and it runs only while something is moving (0% CPU at rest).
    partial class PourPanel
    {
        internal const double HoverInMs = 90, HoverOutMs = 170, NavSlideMs = 200, PageFadeMs = 170;

        Timer fx;
        readonly Dictionary<string, float> hoverFade = new Dictionary<string, float>();   // linear 0..1 per hit key, while it moves
        double fxLastMs;
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static double NowMs => clock.Elapsed.TotalMilliseconds;

        // the side menu's highlight, as a row index that can sit between rows while it slides
        float navSelPos = -1, navSlideFrom, navSlideTo;
        double navSlideStart;
        bool navSliding;

        // the page you just left, fading out over the new one
        Bitmap pageFadeBmp;
        double pageFadeStart;

        internal static bool AnimateHiddenForTest = false;   // tests run the panel without showing it
        bool Animating => Motion.Smooth && (AnimateHiddenForTest || (Visible && IsHandleCreated)) && ClientSize.Width > 0 && ClientSize.Height > 0;

        // how far this key's hover look is shown: 0 at rest, 1 hovered; in between while it fades
        float HotT(string key)
        {
            if (key == null) return 0f;
            float target = hover == key ? 1f : 0f;
            if (!Motion.Smooth || !hoverFade.TryGetValue(key, out float v)) return target;
            return Ease01(v);
        }

        static float Ease01(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return t * t * (3f - 2f * t);   // smoothstep: soft at both ends
        }

        // the pointer moved from one hit to another: the old one fades out, the new one fades in
        void HoverChanged(string from, string to)
        {
            if (!Animating) { hoverFade.Clear(); return; }
            if (from != null && !hoverFade.ContainsKey(from)) hoverFade[from] = 1f;
            if (to != null && !hoverFade.ContainsKey(to)) hoverFade[to] = 0f;
            StartFx();
        }

        void StartFx()
        {
            if (fx == null)
            {
                fx = new Timer { Interval = 15 };
                fx.Tick += (o, e) => { try { FxStep(); } catch (Exception ex) { Log.Crash(ex); StopFx(); } };
            }
            if (!fx.Enabled) { fxLastMs = NowMs; fx.Start(); }
        }

        // every moving thing jumps to where it ends and the timer stops (Smooth turned off, the panel hid, the scale changed)
        void StopFx()
        {
            fx?.Stop();
            hoverFade.Clear();
            if (navSliding) { navSliding = false; navSelPos = navSlideTo; }
            DropPageFade();
        }

        void DropPageFade()
        {
            var b = pageFadeBmp;
            pageFadeBmp = null;
            b?.Dispose();
        }

        internal bool FxRunningForTest => fx != null && fx.Enabled;
        internal int HoverFadesForTest => hoverFade.Count;
        internal bool PageFadingForTest => pageFadeBmp != null;
        internal bool NavSlidingForTest => navSliding;
        internal float NavSelPosForTest => navSelPos;
        internal float HotTForTest(string key) => HotT(key);
        internal void SetHoverForTest(string key) { string old = hover; hover = key; if (old != key) HoverChanged(old, key); }
        internal void FxStepForTest(double ms) { fxLastMs = NowMs - ms; navSlideStart -= ms; pageFadeStart -= ms; FxStep(); }

        void FxStep()
        {
            if (!Animating) { StopFx(); Invalidate(); return; }
            double now = NowMs;
            float dt = (float)Math.Max(0, Math.Min(50, now - fxLastMs));
            fxLastMs = now;
            bool more = false;
            var dirty = Rectangle.Empty;

            foreach (var key in hoverFade.Keys.ToList())
            {
                float target = hover == key ? 1f : 0f, v = hoverFade[key];
                if (target > v) v = Math.Min(target, v + dt / (float)HoverInMs);
                else v = Math.Max(target, v - dt / (float)HoverOutMs);
                if (v == target) hoverFade.Remove(key);
                else { hoverFade[key] = v; more = true; }
                foreach (var h in hits)
                    if (h.Key == key) dirty = Union(dirty, Rectangle.Inflate(h.R, S(8), S(8)));
            }

            if (navSliding)
            {
                double t = (now - navSlideStart) / NavSlideMs;
                if (t >= 1) { navSelPos = navSlideTo; navSliding = false; }
                else { navSelPos = navSlideFrom + (navSlideTo - navSlideFrom) * (float)EaseOutCubic(t); more = true; }
                dirty = Union(dirty, new Rectangle(0, 0, NavW + S(6), Height));
            }

            if (pageFadeBmp != null)
            {
                if (now - pageFadeStart >= PageFadeMs) DropPageFade();
                else more = true;
                dirty = Union(dirty, ClientRectangle);
            }

            if (!dirty.IsEmpty) Invalidate(dirty);
            if (!more) fx.Stop();
        }

        static Rectangle Union(Rectangle a, Rectangle b) => a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

        static int NavIndex(NavPage p) => p == NavPage.Downloads ? 0 : p == NavPage.Osu ? 1 : 2;

        // called by SwitchPage before the new page is set up: start the highlight slide and keep a picture of the old page
        // (view: the osu! page's own tabs changed, so the page fades but the highlight stays)
        void BeginPageChange(NavPage from, NavPage to, bool view = false)
        {
            if (from == to && !view) return;
            hoverFade.Clear();
            if (!Animating) { DropPageFade(); navSliding = false; navSelPos = NavIndex(to); return; }
            if (app.S.OsuMode && from != to)
            {
                navSlideFrom = navSliding || navSelPos >= 0 ? navSelPos : NavIndex(from);
                navSlideTo = NavIndex(to);
                navSlideStart = NowMs;
                navSliding = true;
            }
            else navSelPos = NavIndex(to);
            DropPageFade();
            try
            {
                var bmp = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp)) PaintFrame(g, new Rectangle(Point.Empty, ClientSize));
                pageFadeBmp = bmp;
                pageFadeStart = NowMs;
            }
            catch (Exception ex) { Log.Crash(ex); DropPageFade(); }
            StartFx();
        }

        // the old page, drawn over the new one and fading out (the side menu is left alone: its highlight slides instead)
        void PaintPageFade(Graphics g)
        {
            var b = pageFadeBmp;
            if (b == null) return;
            double t = (NowMs - pageFadeStart) / PageFadeMs;
            float a = 1f - (float)EaseOutCubic(Math.Max(0, Math.Min(1, t)));
            if (a <= 0.01f) return;
            int x0 = app.S.OsuMode ? NavW : 0;
            var area = Rectangle.Intersect(new Rectangle(x0, 0, ClientSize.Width - x0, ClientSize.Height), new Rectangle(0, 0, b.Width, b.Height));
            if (area.Width <= 0 || area.Height <= 0) return;
            var cm = new ColorMatrix { Matrix33 = a };
            using (var ia = new ImageAttributes())
            {
                ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(b, area, area.X, area.Y, area.Width, area.Height, GraphicsUnit.Pixel, ia);
            }
        }

        // the row the side menu's highlight is drawn on right now
        float NavHighlightPos => navSliding ? navSelPos : NavIndex(activePage);
    }

    static partial class Theme
    {
        // the side menu's icon size in points (the small icons elsewhere are 9.5)
        public const float NavIconPt = 13.5f;

        // a surface stand-in's glass, shown only this much (0 = not at all, 1 = as usual); for hovers that fade
        public static Color Faded(Color c, float t)
        {
            var gl = Glass(c);
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)Math.Round(gl.A * t), gl);
        }

        // from one surface to another, glass and all
        public static Color Between(Color a, Color b, float t) => MixA(Glass(a), Glass(b), t);

        // a tile whose fill and lit edge both fade with t
        public static void TileFaded(Graphics g, RectangleF r, Color c, float rad, float scale, float t)
        {
            if (t <= 0.004f) return;
            Fill(g, r, Faded(c, t), rad);
            if (r.Width < 2 || r.Height < 2) return;
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var p = Round(e, rad))
            using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2),
                Color.FromArgb((int)(P.EdgeTop.A * t), P.EdgeTop), Color.FromArgb((int)(P.EdgeBottom.A * t), P.EdgeBottom), 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }
    }
}
