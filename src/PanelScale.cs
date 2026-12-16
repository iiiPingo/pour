using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pour
{
    // Settings > Smooth scrolling and animations. Off: lists and the side menu jump straight to where they are going.
    // Either way nothing runs while Pour sits still.
    static class Motion
    {
        public static bool Smooth = true;
        public static float Step(float k) => Smooth ? k : 1f;
    }

    // Each screen's own scale. Pour's UI thread runs "per monitor": on a second screen with another scale the panel is
    // rebuilt once, sharp, instead of Windows stretching a picture of it (blurry text, stretched rows).
    static class Dpi
    {
        public const int WM_DPICHANGED = 0x02E0;
        const int WM_SETREDRAW = 0x000B;
        public static bool PerMonitor { get; private set; }

        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, int flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        // call once on the UI thread before any window is made (Windows 10 1703 or newer; older ones keep the old way)
        public static void PerMonitorThread()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            try { PerMonitor = SetThreadDpiAwarenessContext((IntPtr)(-4)) != IntPtr.Zero; }   // PER_MONITOR_AWARE_V2
            catch { PerMonitor = false; }
        }

        // the scale of the screen under a point (1 = 100%); the fallback when Windows can't say
        public static float At(Point p, float fallback)
        {
            if (!PerMonitor) return fallback;
            try
            {
                var mon = MonitorFromPoint(p, 2);   // MONITOR_DEFAULTTONEAREST
                if (GetDpiForMonitor(mon, 0, out uint x, out _) == 0 && x >= 48) return x / 96f;
            }
            catch { }
            return fallback;
        }

        public static void Redraw(Control c, bool on)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !c.IsHandleCreated) return;
            try { SendMessage(c.Handle, WM_SETREDRAW, (IntPtr)(on ? 1 : 0), IntPtr.Zero); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }
    }

    partial class PourPanel
    {
        float ZoomK => Settings.ClampZoom(app.S.Zoom) / 100f;
        internal float ScaleForTest => s;

        void BuildFonts()
        {
            fTitle = Theme.Ui(Weight.Bold, 13f, s);
            fBody = Theme.Ui(Weight.Medium, 10f, s);
            fBold = Theme.Ui(Weight.Bold, 10f, s);
            fSmall = Theme.Ui(Weight.Medium, 8.75f, s);
            fLabel = Theme.Ui(Weight.Bold, 8.25f, s);
            fNav = Theme.Ui(Weight.Medium, 10f, s);
            fLogo = Theme.Ui(Weight.Bold, 12f, s);
            fIcon = Theme.Icon(11f, s);
            fIconSmall = Theme.Icon(9.5f, s);
            fNavIcon = Theme.Icon(Theme.NavIconPt, s);   // the side menu's icons, a size up from the small ones
        }

        // ------------------------------------------------------------ zoom (Settings > Zoom, Ctrl + wheel, Ctrl + / Ctrl - / Ctrl 0)
        static int? ZoomKey(Keys k)
        {
            switch (k)
            {
                case Keys.Oemplus: case Keys.Add: return 1;
                case Keys.OemMinus: case Keys.Subtract: return -1;
                case Keys.D0: case Keys.NumPad0: return 0;
                default: return null;
            }
        }

        // the biggest zoom whose tallest page still fits the screen Pour is on
        int MaxZoom()
        {
            int best = Settings.ZoomSteps[0];
            try
            {
                var wa = Screen.FromPoint(Visible ? Location : Cursor.Position).WorkingArea;
                float base1 = Math.Max(Math.Max(SettingsH, OsuH), ListTop + S(5 * 62) + FooterH) / s;   // page heights at scale 1
                float wide1 = (ExpandedNavW + ContentW) / s;
                foreach (int z in Settings.ZoomSteps)
                {
                    float k = dpi * z / 100f;
                    if (z <= 100 || (base1 * k <= wa.Height - 24 * dpi && wide1 * k <= wa.Width - 24 * dpi)) best = Math.Max(best, z);
                }
            }
            catch { best = 100; }
            return best;
        }

        public void StepZoom(int dir)
        {
            var steps = Settings.ZoomSteps;
            int i = Array.IndexOf(steps, app.S.Zoom);
            if (i < 0) i = Math.Max(0, Array.FindIndex(steps, v => v >= app.S.Zoom));
            SetZoom(steps[Math.Max(0, Math.Min(steps.Length - 1, i + dir))]);
        }

        public void SetZoom(int pct)
        {
            pct = Math.Min(Settings.ClampZoom(pct), MaxZoom());
            if (pct == app.S.Zoom) { Invalidate(); return; }
            app.S.Zoom = pct;
            app.S.Save();
            Rescale(dpi);
        }

        // rebuild everything for a new scale (zoom changed, or the screen's scale changed); drawn once, at the end
        internal void Rescale(float newDpi)
        {
            float ns = newDpi * ZoomK;
            if (Math.Abs(ns - s) < 0.001f && Math.Abs(newDpi - dpi) < 0.001f) return;
            float k = ns / Math.Max(0.1f, s);
            Dpi.Redraw(this, false);
            try
            {
                dpi = newDpi;
                s = ns;
                BuildFonts();
                foreach (var b in new[] { url, osuUrl, clipFrom, clipTo, cvName, cvPresetName })
                    if (b != null) b.Font = fBody;
                scrollPx *= k; scrollGoal *= k;
                scrollSetPx *= k; scrollSetGoal *= k;
                cvScrollPx *= k; cvScrollGoal *= k;
                scrollAnim.Stop();
                CvDisposeThumbs();
                navAnimating = false;
                navAnim.Stop();
                navWCurrent = TargetNavW;
                StopFx();
                hover = pressed = null;
                Relayout();
            }
            finally
            {
                Dpi.Redraw(this, true);
                Invalidate(true);
            }
        }

        // before the panel shows on a screen: match that screen's scale first, so it never opens stretched
        void MatchScreen(Point p)
        {
            float d = Dpi.At(p, dpi);
            if (Math.Abs(d - dpi) > 0.001f) Rescale(d);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Dpi.WM_DPICHANGED)
            {
                // dragged to a screen with another scale (or the scale changed): rebuild at the new size where Windows says
                try
                {
                    var r = (Dpi.Rect)Marshal.PtrToStructure(m.LParam, typeof(Dpi.Rect));
                    float d = ((int)((long)m.WParam & 0xFFFF)) / 96f;
                    Rescale(d);
                    var wa = Screen.FromPoint(new Point(r.Left + 8, r.Top + 8)).WorkingArea;
                    Location = ClampWindowPos(r.Left, r.Top, Width, Height, wa);
                }
                catch (Exception ex) { Log.Crash(ex); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // Settings > Appearance > Zoom: minus, the value (click for 100%), plus
        void ZoomRow(Graphics g, Rectangle r)
        {
            int z = app.S.Zoom, max = MaxZoom();
            RowText(g, r, "Zoom", "Ctrl + mouse wheel works too", S(150));
            var plus = new Rectangle(r.Right - S(14) - S(32), r.Y + S(7), S(32), S(28));
            var val = new Rectangle(plus.X - S(64), plus.Y, S(60), S(28));
            var minus = new Rectangle(val.X - S(36), plus.Y, S(32), S(28));
            SmallButton(g, minus, "", "zoomout", () => StepZoom(-1));
            PlusMinus(g, minus, false);
            bool hot = hover == "zoomreset";
            if (hot && z != 100) Theme.Fill(g, val, Theme.CardHover, S(7));
            Centre.Text(g, z + "%", fBody, val, z >= max && z > 100 ? Theme.Sub : Theme.Text, C);
            AddHit(val, "zoomreset", () => SetZoom(100), tipText: "Back to 100%");
            SmallButton(g, plus, "", "zoomin", () => StepZoom(1));
            PlusMinus(g, plus, true);
        }

        // drawn, so they sit dead centre in their button at every zoom (font glyphs ride low and differ in width)
        void PlusMinus(Graphics g, Rectangle r, bool plus)
        {
            var keep = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, h = S(5);
            using (var p = new Pen(Theme.Text, Math.Max(1.25f, 1.5f * s)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            {
                g.DrawLine(p, cx - h, cy, cx + h, cy);
                if (plus) g.DrawLine(p, cx, cy - h, cx, cy + h);
            }
            g.SmoothingMode = keep;
        }
    }
}
