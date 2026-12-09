using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Pour
{
    enum NavPage { Downloads, Osu, Settings }
    enum OsuRenderAction { OpenWhenDone, AsLink }

    sealed class DropdownItem
    {
        public string Text;
        public string Badge;
        public bool SeparatorBefore;
        public DropdownItem(string text, string badge = null, bool separatorBefore = false)
        {
            Text = text;
            Badge = badge;
            SeparatorBefore = separatorBefore;
        }
    }

    // Custom-drawn dropdown popup (no native white ComboBox / ListBox)
    sealed class DropdownPopup : Form
    {
        readonly List<DropdownItem> items;
        readonly int selectedIndex;
        readonly float s;
        readonly Font fBody, fIcon, fBadge;
        readonly Action<int> onPick;
        readonly Action onClose;
        int hover = -1;
        float scrollPx, scrollGoal;
        readonly Timer scrollAnim = new Timer { Interval = 15 };
        const int MaxVisible = 9;

        int S(float v) => (int)Math.Round(v * s);
        int RowH => S(32);
        int Pad => S(4);
        int MaxScrollPx => Math.Max(0, (items.Count - visibleCount) * RowH);
        readonly int visibleCount;

        public DropdownPopup(List<string> items, int selectedIndex, int width, Point screenPos, float scale, Action<int> onPick, Action onClose)
            : this((items ?? new List<string>()).Select(t => new DropdownItem(t)).ToList(), selectedIndex, width, screenPos, scale, onPick, onClose)
        { }

        public DropdownPopup(List<DropdownItem> items, int selectedIndex, int width, Point screenPos, float scale, Action<int> onPick, Action onClose)
        {
            this.items = items ?? new List<DropdownItem>();
            this.selectedIndex = selectedIndex;
            this.s = scale;
            this.onPick = onPick;
            this.onClose = onClose;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.MenuBack;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            fBody = Theme.Ui(Weight.Medium, 9.5f, scale);
            fIcon = Theme.Icon(9f, scale);
            fBadge = Theme.Ui(Weight.Medium, 7.75f, scale);

            var wa = Screen.FromPoint(screenPos).WorkingArea;
            int maxVisByScreen = Math.Max(3, (wa.Height - S(24) - Pad * 2) / Math.Max(1, RowH));
            visibleCount = Math.Max(1, Math.Min(Math.Min(MaxVisible, maxVisByScreen), this.items.Count));
            int h = visibleCount * RowH + Pad * 2;
            int x = Math.Max(wa.Left + S(4), Math.Min(screenPos.X, wa.Right - width - S(4)));
            int y = screenPos.Y + h <= wa.Bottom - S(4) ? screenPos.Y : Math.Max(wa.Top + S(4), screenPos.Y - h - S(36));
            Bounds = new Rectangle(x, y, width, h);

            if (selectedIndex >= visibleCount)
                scrollPx = scrollGoal = Math.Min(MaxScrollPx, (selectedIndex - visibleCount + 1) * RowH);

            scrollAnim.Tick += (o, e) => StepScroll();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                cp.ExStyle |= 0x80;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindowChrome(Handle);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            CloseSafe();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; CloseSafe(); }
            base.OnKeyDown(e);
        }

        void CloseSafe()
        {
            scrollAnim.Stop();
            try { if (!IsDisposed) Close(); } catch { }
            onClose?.Invoke();
        }

        void StepScroll()
        {
            float d = scrollGoal - scrollPx;
            if (Math.Abs(d) < 0.6f) { scrollPx = scrollGoal; scrollAnim.Stop(); }
            else scrollPx += d * 0.35f;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScrollPx <= 0) return;
            scrollGoal = Math.Max(0, Math.Min(MaxScrollPx, scrollGoal - e.Delta * RowH / 120f));
            if (!scrollAnim.Enabled) scrollAnim.Start();
        }

        int HitIndex(Point p)
        {
            int y = p.Y - Pad + (int)Math.Round(scrollPx);
            if (p.X < Pad || p.X >= Width - Pad || p.Y < Pad || p.Y >= Height - Pad) return -1;
            int idx = y / RowH;
            return idx >= 0 && idx < items.Count ? idx : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitIndex(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitIndex(e.Location);
            if (h >= 0) { var cb = onPick; CloseSafe(); cb?.Invoke(h); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Crisp(g);
            g.Clear(Theme.MenuBack);
            Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Theme.Border, S(8), Math.Max(1, s));

            int off = (int)Math.Round(scrollPx);
            var clip = new Rectangle(Pad, Pad, Width - Pad * 2, Height - Pad * 2);
            var st = g.Save();
            g.SetClip(clip);
            for (int i = Math.Max(0, off / RowH); i < items.Count; i++)
            {
                int y = Pad + i * RowH - off;
                if (y > clip.Bottom) break;
                var item = items[i];
                if (item.SeparatorBefore && i > 0)
                {
                    using (var pen = new Pen(Theme.Border, Math.Max(1, s)))
                        g.DrawLine(pen, Pad + S(6), y, Width - Pad - (MaxScrollPx > 0 ? S(10) : S(6)), y);
                }
                var r = new Rectangle(Pad, y, Width - Pad * 2 - (MaxScrollPx > 0 ? S(6) : 0), RowH);
                if (i == hover) Theme.Fill(g, r, Theme.MenuHi, S(6));
                bool sel = i == selectedIndex;
                if (sel)
                    TextRenderer.DrawText(g, "\uE73E", fIcon, new Rectangle(r.X + S(6), r.Y, S(18), r.Height), Theme.AccentText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                int rightUsed = 0;
                if (!string.IsNullOrEmpty(item.Badge))
                {
                    int bw = TextRenderer.MeasureText(g, item.Badge, fBadge, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + S(12);
                    int bh = S(18);
                    var br = new Rectangle(r.Right - bw - S(6), r.Y + (r.Height - bh) / 2, bw, bh);
                    Theme.Fill(g, br, sel ? Theme.AccentSoft : Theme.Field, S(5));
                    Theme.Stroke(g, br, sel ? Theme.Accent : Theme.Border, S(5), Math.Max(1, s));
                    TextRenderer.DrawText(g, item.Badge, fBadge, br, sel ? Theme.AccentText : Theme.Sub,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    rightUsed = bw + S(12);
                }

                MixedText.Draw(g, item.Text, Weight.Medium, 9.5f, s, new Rectangle(r.X + S(26), r.Y, Math.Max(1, r.Width - S(32) - rightUsed), r.Height),
                    sel ? Theme.Text : Theme.Sub);
            }
            g.Restore(st);
            if (MaxScrollPx > 0)
            {
                int thTrack = Height - Pad * 2;
                int th = Math.Max(S(20), thTrack * visibleCount / Math.Max(1, items.Count));
                int ty = Pad + (int)((long)(thTrack - th) * off / Math.Max(1, MaxScrollPx));
                Theme.Fill(g, new Rectangle(Width - S(6), ty, S(3), th), Theme.Track, S(2));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { scrollAnim.Dispose(); }
            base.Dispose(disposing);
        }
    }

    partial class PourPanel : Form
    {
        internal class Hit { public Rectangle R; public string Key; public Action Click; public Action<Point> Right; public string Tip; }

        // Segoe Fluent Icons
        internal const string GSettings = "\uE713", GFolder = "\uE8B7", GPaste = "\uE77F", GCheck = "\uE73E", GCancel = "\uE711",
            GPlay = "\uE768", GRetry = "\uE72C", GDownload = "\uE896", GGame = "\uE7FC", GCopy = "\uE8C8", GChevron = "\uE70D",
            GBack = "\uE72B", GLink = "\uE71B", GAdd = "\uE710";

        internal readonly App app;
        internal readonly float s;
        readonly CrispTextBox url, clipFrom, clipTo;
        IOsuUi osu;                 // the osu! page, once the osu! Mode module is installed
        bool clipError;
        internal readonly Font fTitle, fBody, fBold, fSmall, fLabel, fIcon, fIconSmall, fNav, fLogo;
        internal readonly List<Hit> hits = new List<Hit>();
        readonly Timer anim;
        readonly Timer navAnim = new Timer { Interval = 15 };
        internal readonly ToolTip tip;
        internal string hover, pressed, activeTip;
        internal NavPage activePage = NavPage.Downloads;

        // smooth sidebar animation (~60 FPS, 180 ms ease-out cubic)
        internal const float CollapsedNavDp = 52f;
        internal const float ExpandedNavDp = 152f;
        internal const double NavAnimDurationMs = 180.0;
        float navWCurrent;
        float navAnimFrom, navAnimTo;
        long navAnimStartTick;
        bool navAnimating;
        bool navAnchorRight;
        int navRightEdge;

        // smooth scrolling in pixels (Downloads list & Settings page)
        float scrollPx, scrollGoal;
        float scrollSetPx, scrollSetGoal;
        int settingsContentH;
        internal readonly Timer scrollAnim = new Timer { Interval = 15 };
        internal bool urlError, startWithWindows;
        public bool SuppressHide;
        public DateTime LastHidden = DateTime.MinValue;

        // window drag state
        bool windowDragging, windowMoved;
        Point dragStartScreen, dragStartWin;

        // completed download row drag-and-drop & copy feedback state
        Job rowDragJob;
        Point rowDragStart;
        bool rowDragActive;
        int rowCopiedId;
        DateTime rowCopiedUntil = DateTime.MinValue;
        int rowNoticeId;
        string rowNoticeText;
        DateTime rowNoticeUntil = DateTime.MinValue;

        internal string sliderDragKey;
        internal Rectangle sliderDragRect;
        internal Action<int> sliderDragSet;

        const int MaxRows = 5;
        internal int S(float v) => (int)Math.Round(v * s);
        internal int CollapsedNavW => S(CollapsedNavDp);
        internal int ExpandedNavW => S(ExpandedNavDp);
        int TargetNavW => app.OsuOn ? (app.S.NavExpanded ? ExpandedNavW : CollapsedNavW) : 0;
        internal int NavW => app.OsuOn ? (navAnimating ? (int)Math.Round(navWCurrent) : TargetNavW) : 0;
        internal int ContentW => app.OsuOn ? S(448) : S(412);
        internal int W => NavW + ContentW;
        internal int Pad => S(16);
        internal int CX => NavW + Pad;
        internal int CW => ContentW - Pad * 2;
        int ListTop => S(242);
        internal int RowH => S(62);
        internal int FooterH => S(36);
        int SettingsH => S(578);
        int OsuH => S(626);
        int VisibleRows => Math.Max(1, Math.Min(MaxRows, app.Dl.Jobs.Count));
        int ListH => app.Dl.Jobs.Count == 0 ? S(92) : VisibleRows * RowH;

        bool OsuDownloadView => osu != null && osu.DownloadView;

        internal Rectangle UrlField => new Rectangle(CX, S(58), CW, S(42));
        Rectangle PourButton => new Rectangle(CX, S(154), (CW - S(8)) / 2, S(40));
        Rectangle OpenButton { get { var p = PourButton; return new Rectangle(p.Right + S(8), p.Y, CW - p.Width - S(8), p.Height); } }

        internal static double EaseOutCubic(double t)
        {
            t = Math.Max(0.0, Math.Min(1.0, t));
            double u = 1.0 - t;
            return 1.0 - u * u * u;
        }

        internal static float InterpolateNavWidth(float fromW, float toW, double elapsedMs, double durationMs = NavAnimDurationMs)
        {
            double t = durationMs <= 0 ? 1.0 : Math.Max(0.0, Math.Min(1.0, elapsedMs / durationMs));
            return (float)(fromW + (toW - fromW) * EaseOutCubic(t));
        }

        public PourPanel(App a)
        {
            app = a;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            Text = "Pour";
            Icon = app.AppIcon;
            KeyPreview = true;
            AllowDrop = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            using (var g = CreateGraphics()) s = g.DpiX / 96f;

            fTitle = Theme.Ui(Weight.Bold, 13f, s);
            fBody = Theme.Ui(Weight.Medium, 10f, s);
            fBold = Theme.Ui(Weight.Bold, 10f, s);
            fSmall = Theme.Ui(Weight.Medium, 8.75f, s);
            fLabel = Theme.Ui(Weight.Bold, 8.25f, s);
            fNav = Theme.Ui(Weight.Medium, 10f, s);
            fLogo = Theme.Ui(Weight.Bold, 12f, s);
            fIcon = Theme.Icon(11f, s);
            fIconSmall = Theme.Icon(9.5f, s);

            // ShowAlways: a pinned Pour that is not the active window still names its buttons
            tip = new ToolTip { OwnerDraw = true, ShowAlways = true, InitialDelay = 420, ReshowDelay = 120, AutoPopDelay = 5000 };
            tip.Popup += (o, e) =>
            {
                try
                {
                    string txt = tip.GetToolTip(this);
                    if (string.IsNullOrEmpty(txt)) { e.ToolTipSize = new Size(1, 1); return; }
                    var sz = TextRenderer.MeasureText(txt, fSmall, Size.Empty, Measure);
                    e.ToolTipSize = new Size(sz.Width + S(16), sz.Height + S(10));
                }
                catch { }
            };
            tip.Draw += (o, e) =>
            {
                try
                {
                    var g = e.Graphics;
                    Theme.Crisp(g);
                    using (var b = new SolidBrush(Theme.MenuBack)) g.FillRectangle(b, e.Bounds);
                    using (var p = new Pen(Theme.Border, 1)) g.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                    TextRenderer.DrawText(g, e.ToolTipText, fSmall, e.Bounds, Theme.Text, C);
                }
                catch { }
            };

            url = new CrispTextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody };
            url.KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Submit(e.Control); }
                else if (e.KeyCode == Keys.A && e.Control) { e.SuppressKeyPress = true; url.SelectAll(); }
            };
            url.TextChanged += (o, e) => { if (urlError) { urlError = false; Invalidate(); } };
            url.GotFocus += (o, e) => Invalidate();
            url.LostFocus += (o, e) => Invalidate();
            url.HandleCreated += (o, e) => Native.SendMessage(url.Handle, 0x1501, (IntPtr)1, "Paste a link, or a few");
            Controls.Add(url);

            clipFrom = ClipBox(app.S.GifFrom, t => app.S.GifFrom = t);
            clipTo = ClipBox(app.S.GifTo, t => app.S.GifTo = t);
            if (OsuHost.Module != null) AttachOsu();
            OsuHost.Changed += OsuHostChanged;

            DragEnter += (o, e) =>
            {
                try
                {
                    if (rowDragActive) { e.Effect = DragDropEffects.None; return; }
                    if (osu != null && app.OsuOn && osu.DragEnter(e)) return;
                    e.Effect = e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text)
                        ? DragDropEffects.Copy : DragDropEffects.None;
                }
                catch { e.Effect = DragDropEffects.None; }
            };
            DragDrop += (o, e) =>
            {
                try
                {
                    if (rowDragActive) return;
                    if (osu != null && app.OsuOn && osu.Drop(e)) return;
                    string t = (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text)) as string;
                    foreach (var u in Fmt.AnyUrls(t)) { if (osu != null && osu.TakesLink(u)) app.Dl.AddOsu(u); else app.Dl.Add(u); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            };

            scrollAnim.Tick += (o, e) => { try { ScrollStep(); } catch (Exception ex) { Log.Crash(ex); } };
            navAnim.Tick += (o, e) => { try { StepNavAnim(); } catch (Exception ex) { Log.Crash(ex); navAnimating = false; navAnim.Stop(); } };

            anim = new Timer { Interval = 50 };
            anim.Tick += (o, e) =>
            {
                try
                {
                    if (!Visible) return;
                    if ((activePage == NavPage.Downloads || OsuDownloadView) && app.Dl.Jobs.Any(j => j.State == JobState.Running && (j.Progress < 0 || j.Phase == "Finishing")))
                        Invalidate();
                    else if (activePage == NavPage.Osu && osu != null && osu.AnimTick())
                        Invalidate();

                    bool rowRepaint = false;
                    if (rowCopiedUntil > DateTime.MinValue && DateTime.Now >= rowCopiedUntil)
                    { rowCopiedUntil = DateTime.MinValue; rowCopiedId = 0; rowRepaint = true; }
                    if (rowNoticeUntil > DateTime.MinValue && DateTime.Now >= rowNoticeUntil)
                    { rowNoticeUntil = DateTime.MinValue; rowNoticeId = 0; rowNoticeText = null; rowRepaint = true; }
                    if (rowRepaint) Invalidate();
                }
                catch (Exception ex) { Log.Crash(ex); }
            };
            anim.Start();

            navWCurrent = TargetNavW;
            Relayout();
        }

        CrispTextBox ClipBox(string value, Action<string> store)
        {
            var b = new CrispTextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = fBody, Text = value, MaxLength = 8, Visible = false, TextAlign = HorizontalAlignment.Center };
            b.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Submit(e.Control); } };
            b.TextChanged += (o, e) =>
            {
                string t = b.Text.Trim();
                if (Fmt.Seconds(t) >= 0) store(t);
                if (clipError) { clipError = false; Invalidate(); }
            };
            b.GotFocus += (o, e) => b.SelectAll();
            b.LostFocus += (o, e) => app.S.Save();
            Controls.Add(b);
            return b;
        }

        Rectangle ClipField(int i)
        {
            int x = CX + S(158), w = (CW - S(158) - S(6)) / 2;
            return new Rectangle(x + i * (w + S(6)), S(108), w, S(38));
        }

        internal static Point ClampWindowPos(int x, int y, int w, int h, Rectangle wa)
        {
            int maxX = Math.Max(wa.Left, wa.Right - w);
            int maxY = Math.Max(wa.Top, wa.Bottom - h);
            return new Point(Math.Max(wa.Left, Math.Min(x, maxX)), Math.Max(wa.Top, Math.Min(y, maxY)));
        }

        void SyncInputs()
        {
            bool dl = activePage == NavPage.Downloads;
            url.Visible = dl;
            osu?.SyncInputs();
            bool showClip = dl && app.S.Gif;
            clipFrom.Visible = clipTo.Visible = showClip;
            if (!showClip) return;
            for (int i = 0; i < 2; i++)
            {
                var f = ClipField(i);
                var box = i == 0 ? clipFrom : clipTo;
                box.SetBounds(f.X + S(42), f.Y + (f.Height - box.PreferredHeight) / 2 - S(2), f.Width - S(42) - S(8), box.PreferredHeight);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                cp.ExStyle |= 0x80;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyWindowChrome(Handle);
        }

        public void ApplyTheme(bool oled) => ApplyTheme(oled ? ThemeMode.Oled : ThemeMode.Dark);

        public void ApplyTheme(ThemeMode mode)
        {
            app.S.ThemeMode = mode;
            Theme.SetMode(mode);
            ApplyAppearance();
        }

        public void ApplyAppearance()
        {
            try
            {
                Icon = Theme.AppIcon;
                BackColor = Theme.Bg;
                url.BackColor = Theme.Field;
                url.ForeColor = Theme.Text;
                osu?.ApplyAppearance();
                clipFrom.BackColor = clipTo.BackColor = Theme.Card;
                clipFrom.ForeColor = clipTo.ForeColor = Theme.Text;
                if (IsHandleCreated) Theme.ApplyWindowChrome(Handle);
                if (!app.OsuOn && activePage == NavPage.Osu) activePage = NavPage.Settings;
                Relayout();
                osu?.SyncPoll();
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        internal void Edge(Graphics g, Rectangle r, float rad)
        {
            if (Theme.Hairline != Color.Empty) Theme.Stroke(g, r, Theme.Hairline, rad, Math.Max(1, s));
        }

        public void Relayout()
        {
            if (!navAnimating) navWCurrent = TargetNavW;
            int targetH;
            if (activePage == NavPage.Downloads)
                targetH = ListTop + ListH + FooterH;
            else if (activePage == NavPage.Osu)
                targetH = OsuH;
            else
                targetH = SettingsH;

            Rectangle wa = Rectangle.Empty;
            try
            {
                wa = Screen.FromPoint(Visible ? Location : Cursor.Position).WorkingArea;
                if (wa.Height > 200) targetH = Math.Min(targetH, wa.Height - S(24));
            }
            catch { }

            if (Width != W || Height != targetH)
            {
                if (Visible)
                {
                    int nx = app.S.HasWindowPos ? Left : Right - W;
                    int ny = app.S.HasWindowPos ? Top : Bottom - targetH;
                    if (!wa.IsEmpty)
                    {
                        var clamped = ClampWindowPos(nx, ny, W, targetH, wa);
                        nx = clamped.X;
                        ny = clamped.Y;
                    }
                    SetBounds(nx, ny, W, targetH);
                }
                else Size = new Size(W, targetH);
            }
            PositionInputsOnly();
            SyncInputs();
        }

        // the osu! Mode module was just downloaded and loaded: the osu! page can exist now
        internal void AttachOsu()
        {
            if (osu != null || OsuHost.Module == null) return;
            osu = OsuHost.Module.CreateUi(this);
            Relayout();
            Invalidate();
        }

        void OsuHostChanged() { try { if (IsHandleCreated && Visible) Invalidate(); } catch { } }
        internal double ConvertProgress => osu?.ConvertProgress ?? -1;
        internal void StopConvert() => osu?.Stop();
        internal void ShowConvertResults() => osu?.ShowConvertResults();
        internal void ShowBeatSnapResults() => osu?.ShowBeatSnapResults();

        void PositionInputsOnly()
        {
            var uf = UrlField;
            int nx = uf.X + S(14);
            int ny = uf.Y + (uf.Height - url.PreferredHeight) / 2;
            int nw = uf.Width - S(14) - S(40);
            if (url.Left != nx || url.Top != ny || url.Width != nw)
                url.SetBounds(nx, ny, nw, url.PreferredHeight);
            osu?.PositionInputs();
            if (activePage == NavPage.Downloads && app.S.Gif)
            {
                for (int i = 0; i < 2; i++)
                {
                    var f = ClipField(i);
                    var box = i == 0 ? clipFrom : clipTo;
                    int bx = f.X + S(42), by = f.Y + (f.Height - box.PreferredHeight) / 2 - S(2), bw = f.Width - S(42) - S(8);
                    if (box.Left != bx || box.Top != by || box.Width != bw)
                        box.SetBounds(bx, by, bw, box.PreferredHeight);
                }
            }
        }

        void ToggleSidebar()
        {
            app.S.NavExpanded = !app.S.NavExpanded;
            app.S.Save();
            StartNavAnim();
        }

        void StartNavAnim()
        {
            if (!app.OsuOn)
            {
                navAnimating = false;
                navAnim.Stop();
                navWCurrent = 0;
                Relayout();
                Invalidate();
                return;
            }
            navAnimFrom = navAnimating ? navWCurrent : (app.S.NavExpanded ? CollapsedNavW : ExpandedNavW);
            navAnimTo = TargetNavW;
            navWCurrent = navAnimFrom;
            navAnimStartTick = Stopwatch.GetTimestamp();
            navAnchorRight = !app.S.HasWindowPos;
            navRightEdge = Right;
            navAnimating = true;
            if (!navAnim.Enabled) navAnim.Start();
        }

        void StepNavAnim()
        {
            if (!navAnimating || !app.OsuOn)
            {
                navAnimating = false;
                navAnim.Stop();
                return;
            }
            double elapsedMs = (Stopwatch.GetTimestamp() - navAnimStartTick) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= NavAnimDurationMs)
            {
                navWCurrent = navAnimTo;
                navAnimating = false;
                navAnim.Stop();
            }
            else
            {
                navWCurrent = InterpolateNavWidth(navAnimFrom, navAnimTo, elapsedMs, NavAnimDurationMs);
            }

            int curW = (int)Math.Round(navWCurrent) + ContentW;
            if (Visible && Width != curW)
            {
                int nx = navAnchorRight ? navRightEdge - curW : Left;
                try
                {
                    var wa = Screen.FromRectangle(Bounds).WorkingArea;
                    if (!navAnchorRight && nx + curW > wa.Right) nx = Math.Max(wa.Left, wa.Right - curW);
                    if (nx < wa.Left) nx = wa.Left;
                }
                catch { }
                SetBounds(nx, Top, curW, Height);
            }
            PositionInputsOnly();
            Invalidate();
        }

        public void ShowNearTray()
        {
            Relayout();
            if (app.S.HasWindowPos)
            {
                var target = new Rectangle(app.S.WindowX, app.S.WindowY, Width, Height);
                var wa = Screen.FromRectangle(target).WorkingArea;
                Location = ClampWindowPos(app.S.WindowX, app.S.WindowY, Width, Height, wa);
            }
            else
            {
                var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(wa.Right - Width - S(12), wa.Bottom - Height - S(12));
            }
            hover = pressed = null;
            if (activePage == NavPage.Downloads && string.IsNullOrWhiteSpace(url.Text))
            {
                var clip = Fmt.OnlyUrls(App.ReadClipboard());
                clip = clip.Where(u => !app.Dl.HasActive(u) && !app.Dl.Jobs.Any(j => j.Url == u)).ToList();
                if (clip.Count > 0) url.Text = string.Join(" ", clip);
            }
            osu?.PrefillFromClipboard();
            Show();
            Activate();
            Native.SetForegroundWindow(Handle);
            if (activePage == NavPage.Downloads) { url.Focus(); url.SelectAll(); }
            else osu?.FocusAfterShow(true);
            Invalidate();
        }


        public void SetUrl(string text)
        {
            if (osu != null && osu.TrySetUrl(text)) return;
            if (activePage != NavPage.Downloads) SwitchPage(NavPage.Downloads);
            url.Text = text;
            url.Focus();
            url.SelectAll();
        }

        public void ShowSettings() => SwitchPage(NavPage.Settings);
        public void ShowMain() => SwitchPage(NavPage.Downloads);

        internal void SwitchPage(NavPage next)
        {
            if (next == NavPage.Osu && !app.OsuOn) next = NavPage.Downloads;
            activePage = next;
            if (next == NavPage.Settings)
            {
                startWithWindows = Settings.StartWithWindows;
                app.UpdateNote = "";
            }
            else if (next == NavPage.Osu)
            {
                osu?.PageShown();
            }
            osu?.ViewsSync();
            hover = pressed = null;
            urlError = false;
            Relayout();
            osu?.SyncPoll();
            if (Visible && next == NavPage.Downloads) url.Focus();
            if (Visible) osu?.FocusAfterShow(false);
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                windowDragging = windowMoved = false;
                rowDragJob = null;
                if (activePage == NavPage.Settings) { activePage = NavPage.Downloads; SyncInputs(); }
                if (activeTip != null) { activeTip = null; try { tip.SetToolTip(this, ""); } catch { } }
                osu?.Hidden();      // sounds and the skin scan stop; a running conversion carries on
            }
            else if (activePage == NavPage.Osu && app.OsuOn) osu?.Revealed();
            osu?.SyncPoll();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Pinned stays. So does the osu! tab, so Explorer drag-and-drop and render monitoring work cleanly
            if (!app.S.KeepOnTop && !SuppressHide && !windowDragging && !rowDragActive && activePage != NavPage.Osu && !(OsuHost.Module?.Busy ?? false))
                Dismiss();
        }

        internal void Dismiss()
        {
            Hide();
            LastHidden = DateTime.Now;
        }

        // Alt+F4 only puts the panel away: Pour keeps running in the tray, and the window can open again
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!DialogOpen) Dismiss();
                return;
            }
            base.OnFormClosing(e);
        }

        // a file or folder picker is up: nothing may hide the panel underneath it
        int dialogs;
        public bool DialogOpen => dialogs > 0;

        public T WhilePicking<T>(Func<T> show)
        {
            bool before = SuppressHide;
            dialogs++;
            SuppressHide = true;
            try { return show(); }
            finally { dialogs--; SuppressHide = before; }
        }

        // tray click or "Open Pour" while a picker is up: bring the picker forward
        public void FocusDialog()
        {
            if (IsHandleCreated) Native.SetForegroundWindow(Native.GetLastActivePopup(Handle));
        }

        // the pin button, the same as Pulp's Keep on top: off = dim icon, on = accent fill
        internal void PinButton(Graphics g, Rectangle r)
        {
            bool on = app.S.KeepOnTop, hot = hover == "ontop";
            var box = Rectangle.Inflate(r, -S(1), -S(1));   // 30 x 30 like Pulp's
            if (on) Theme.Fill(g, box, hot ? Theme.AccentHover : Theme.Accent, S(8));
            else if (hot) Theme.Fill(g, box, Theme.CardHover, S(8));
            float ib = S(16);
            Theme.DrawOnTopIcon(g, new RectangleF(r.X + (r.Width - ib) / 2f, r.Y + (r.Height - ib) / 2f, ib, ib),
                on ? Theme.OnAccent : hot ? Theme.Text : Theme.Sub, s);
            AddHit(r, "ontop", () => app.SetKeepOnTop(!app.S.KeepOnTop), null, on ? "Stop keeping on top" : "Keep on top");
        }

        // header buttons, 32 wide on a 36 step, slot 0 at the right edge
        internal Rectangle HeaderSlot(int fromRight) => new Rectangle(W - Pad - S(32) - fromRight * S(36), S(12), S(32), S(32));

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (activePage == NavPage.Settings) SwitchPage(NavPage.Downloads);
                else Dismiss();
            }
            base.OnKeyDown(e);
        }

        void Submit(bool openWhenDone)
        {
            var urls = Fmt.AnyUrls(url.Text);
            if (urls.Count == 0) urls = Fmt.OnlyUrls(App.ReadClipboard());
            bool videos = urls.Count == 0 || urls.Any(u => !OsuHost.IsOsuLink(u));   // the GIF range doesn't matter to osu!
            if (app.S.Gif && videos && !Fmt.GifRange(clipFrom.Text, clipTo.Text, out _, out _)) { clipError = true; Invalidate(); return; }
            if (urls.Count == 0) { urlError = true; Invalidate(); url.Focus(); return; }
            if (openWhenDone) app.Dl.AddAndOpen(urls);
            else foreach (var u in urls) app.Dl.Add(u);
            url.Clear();
            ScrollTo(0);
        }

        void Paste()
        {
            var urls = Fmt.AnyUrls(App.ReadClipboard());
            if (urls.Count > 0) SetUrl(string.Join(" ", urls));
        }


        // ------------------------------------------------------------ painting helpers
        internal void AddHit(Rectangle r, string key, Action click, Action<Point> right = null, string tipText = null) =>
            hits.Add(new Hit { R = r, Key = key, Click = click, Right = right, Tip = tipText });

        Hit FindHit(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i];
            return null;
        }

        internal const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags LClip = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        internal const TextFormatFlags LPath = (L & ~TextFormatFlags.EndEllipsis) | TextFormatFlags.PathEllipsis;
        internal const TextFormatFlags LWrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
        internal const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        internal const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        internal const TextFormatFlags Measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        internal void IconButton(Graphics g, string glyph, Rectangle r, string key, Action click, Font f = null, Color? color = null, string tipText = null)
        {
            if (click != null && hover == key) Theme.Fill(g, r, Theme.CardHover, S(7));
            TextRenderer.DrawText(g, glyph, f ?? fIcon, r, color ?? (click != null && hover == key ? Theme.Text : Theme.Sub), C);
            if (click != null) AddHit(r, key, click, null, tipText);
        }

        internal void Button(Graphics g, Rectangle r, string text, string glyph, string key, Action click, bool primary, bool enabled = true, bool compact = false, bool inCard = false, string tipText = null)
        {
            bool hot = enabled && hover == key, down = hot && pressed == key;
            Color restBg = inCard ? Theme.Field : Theme.Card;
            Color bg = !enabled ? Theme.CardSoft : primary ? (down ? Theme.Accent : hot ? Theme.AccentHover : Theme.Accent) : (down ? Theme.Selected : hot ? Theme.CardHover : restBg);
            Color fg = !enabled ? Theme.Dim : primary ? Theme.OnAccent : Theme.Text;
            Theme.Fill(g, r, bg, S(9));
            if (!primary) { if (inCard) Theme.Stroke(g, r, Theme.Border, S(9), Math.Max(1, s)); else Edge(g, r, S(9)); }
            var tf = compact ? fSmall : fBold;
            int tw = TextRenderer.MeasureText(g, text, tf, Size.Empty, Measure).Width;
            int iconW = S(15);
            int iconGap = compact || r.Width < S(130) ? S(5) : S(7);
            int iw = glyph == null ? 0 : iconW + iconGap;
            int x = r.X + Math.Max(S(6), (r.Width - tw - iw) / 2);
            if (glyph != null) TextRenderer.DrawText(g, glyph, fIconSmall, new Rectangle(x, r.Y, iconW, r.Height), fg, C);
            TextRenderer.DrawText(g, text, tf, new Rectangle(x + iw, r.Y, Math.Min(tw + S(2), Math.Max(1, r.Right - S(6) - x - iw)), r.Height), fg, L);
            if (enabled) AddHit(r, key, click, null, tipText);
        }

        internal void Segmented(Graphics g, Rectangle r, string[] labels, int selected, string key, Action<int> pick, float[] weights = null, bool inCard = false)
        {
            Theme.Fill(g, r, inCard ? Theme.Field : Theme.Card, S(9));
            if (inCard) Theme.Stroke(g, r, Theme.Border, S(9), Math.Max(1, s));
            else Edge(g, r, S(9));
            int n = labels.Length;
            float totalW = weights != null ? weights.Sum() : n;
            float acc = 0;
            for (int i = 0; i < n; i++)
            {
                float w = weights != null ? weights[i] : 1f;
                int x0 = r.X + (int)Math.Round(r.Width * acc / totalW);
                acc += w;
                int x1 = r.X + (int)Math.Round(r.Width * acc / totalW);
                var cell = new Rectangle(x0, r.Y, x1 - x0, r.Height);
                var inner = Rectangle.Inflate(cell, -S(3), -S(3));
                string k = key + i;
                if (i == selected) Theme.Fill(g, inner, inCard ? Theme.Card : Theme.Selected, S(6));
                else if (hover == k) Theme.Fill(g, inner, Theme.CardHover, S(6));
                if (i == selected && inCard) Edge(g, inner, S(6));
                TextRenderer.DrawText(g, labels[i], i == selected ? fBold : fBody, cell, i == selected ? Theme.Text : Theme.Sub, C);
                int idx = i;
                AddHit(cell, k, () => pick(idx));
            }
        }

        internal void Switch(Graphics g, Rectangle pill, bool on, bool hot)
        {
            if (on) Theme.Fill(g, pill, hot ? Theme.AccentHover : Theme.Accent, pill.Height / 2f);
            else Theme.Stroke(g, pill, hot ? Theme.Text : Theme.Sub, pill.Height / 2f, Math.Max(1, s));
            float d = on ? S(14) : S(11);
            float kx = on ? pill.Right - S(3) - d : pill.X + S(4);
            using (var b = new SolidBrush(on ? Theme.OnAccent : hot ? Theme.Text : Theme.Sub))
                g.FillEllipse(b, kx, pill.Y + (pill.Height - d) / 2f, d, d);
        }

        internal void DropdownChip(Graphics g, Rectangle r, string label, string key, Action<Rectangle> open)
        {
            bool hot = hover == key;
            Theme.Fill(g, r, hot ? Theme.CardHover : Theme.Field, S(8));
            Theme.Stroke(g, r, Theme.Border, S(8), Math.Max(1, s));
            TextRenderer.DrawText(g, label, fSmall, new Rectangle(r.X + S(10), r.Y, r.Width - S(28), r.Height), Theme.Text, L);
            TextRenderer.DrawText(g, GChevron, fIconSmall, new Rectangle(r.Right - S(22), r.Y, S(18), r.Height), Theme.Sub, C);
            AddHit(r, key, () => open(r));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                var g = e.Graphics;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Theme.Crisp(g);
                g.Clear(Theme.Bg);
                hits.Clear();

                PaintNav(g);

                if (activePage == NavPage.Downloads) PaintDownloads(g);
                else if (activePage == NavPage.Osu) osu?.Paint(g);
                else PaintSettings(g);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        internal static bool TopHeaderShowsFolderButton(bool osuMode) => !osuMode;

        internal static void GetContextFolderMeta(NavPage page, Settings st, out string folderPath, out string expandedLabel, out string tooltip)
        {
            if (page == NavPage.Osu)
            {
                folderPath = OsuHost.OutputDir(st?.Folder);
                expandedLabel = "osu! folder";
                tooltip = "Open osu! folder";
            }
            else
            {
                folderPath = st?.Folder ?? "";
                expandedLabel = "Open folder";
                tooltip = "Open Poured videos folder";
            }
        }

        // ------------------------------------------------------------ left navigation (Win11 collapsible rail, visible only when osu! Mode is ON)
        void PaintNav(Graphics g)
        {
            if (!app.OsuOn) return;
            int navW = NavW;
            float span = Math.Max(1f, ExpandedNavW - CollapsedNavW);
            float reveal = Math.Max(0f, Math.Min(1f, (navW - CollapsedNavW) / span));
            float textT = Math.Max(0f, Math.Min(1f, (reveal - 0.12f) / 0.88f));

            using (var b = new SolidBrush(Theme.Nav)) g.FillRectangle(b, 0, 0, navW, Height);
            using (var p = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(p, navW - 1, 0, navW - 1, Height);

            var navClip = new Rectangle(0, 0, Math.Max(1, navW - S(2)), Height);
            var navGs = g.Save();
            g.SetClip(navClip);

            // Top toggle: clean inner Pour glyph (no coloured squircle tile), matches nav pill hover/press
            int slotW = S(38);
            var topR = new Rectangle(S(7), S(10), Math.Max(slotW, navW - S(14)), S(38));
            bool topHot = hover == "navtoggle", topDown = topHot && pressed == "navtoggle";
            if (topDown) Theme.Fill(g, topR, Theme.Selected, S(7));
            else if (topHot) Theme.Fill(g, topR, Theme.CardHover, S(7));

            var glyphR = new RectangleF(S(7) + (slotW - S(20)) / 2f, S(10) + (S(38) - S(21)) / 2f, S(20), S(21));
            Color glyphColor = Theme.IsLight ? Theme.Text : Color.White;
            Theme.DrawDripper(g, glyphR, glyphColor, null);

            if (textT > 0.02f)
            {
                Color brandFg = Theme.Mix(Theme.Nav, Theme.Text, textT);
                TextRenderer.DrawText(g, "Pour", fLogo, new Rectangle(S(49), S(10), Math.Max(1, navW - S(56)), S(38)), brandFg, LClip);
            }
            AddHit(topR, "navtoggle", ToggleSidebar, null, app.S.NavExpanded ? "Collapse sidebar" : "Expand sidebar");

            var navItems = new List<Tuple<NavPage, string, string>>
            {
                Tuple.Create(NavPage.Downloads, "Downloads", GDownload),
                Tuple.Create(NavPage.Osu, "osu!", GGame),
                Tuple.Create(NavPage.Settings, "Settings", GSettings)
            };

            for (int i = 0; i < navItems.Count; i++)
            {
                var item = navItems[i];
                var r = new Rectangle(S(7), S(60) + i * S(40), Math.Max(slotW, navW - S(14)), S(36));
                bool active = activePage == item.Item1;
                string key = "nav:" + item.Item1;
                bool hot = hover == key, down = hot && pressed == key;
                if (active)
                {
                    Theme.Fill(g, r, Theme.Card, S(7));
                    Edge(g, r, S(7));
                    Theme.Fill(g, new Rectangle(r.X, r.Y + S(8), S(3), r.Height - S(16)), Theme.Accent, S(1.5f));
                }
                else if (down)
                {
                    Theme.Fill(g, r, Theme.Selected, S(7));
                }
                else if (hot)
                {
                    Theme.Fill(g, r, Theme.CardHover, S(7));
                }
                Color nc = active ? Theme.Text : Theme.Sub;
                TextRenderer.DrawText(g, item.Item3, fIconSmall, new Rectangle(S(7), r.Y, slotW, r.Height), nc, C);
                if (textT > 0.02f)
                {
                    Color labelFg = Theme.Mix(Theme.Nav, nc, textT);
                    TextRenderer.DrawText(g, item.Item2, fNav, new Rectangle(S(49), r.Y, Math.Max(1, navW - S(56)), r.Height), labelFg, LClip);
                }
                var target = item.Item1;
                AddHit(r, key, () => SwitchPage(target), null, !app.S.NavExpanded && !navAnimating ? item.Item2 : null);
            }

            // Bottom: Context-aware folder button (Downloads -> Poured videos, osu! -> Poured videos\osu)
            GetContextFolderMeta(activePage, app.S, out _, out string folderLabel, out string folderTip);
            var fr = new Rectangle(S(7), Height - S(46), Math.Max(slotW, navW - S(14)), S(34));
            bool fHot = hover == "navfolder", fDown = fHot && pressed == "navfolder";
            if (fDown) Theme.Fill(g, fr, Theme.Selected, S(7));
            else if (fHot) Theme.Fill(g, fr, Theme.CardHover, S(7));
            Color fc = fHot ? Theme.Text : Theme.Sub;
            TextRenderer.DrawText(g, GFolder, fIconSmall, new Rectangle(S(7), fr.Y, slotW, fr.Height), fc, C);
            if (textT > 0.02f)
            {
                Color folderFg = Theme.Mix(Theme.Nav, fc, textT);
                TextRenderer.DrawText(g, folderLabel, fSmall, new Rectangle(S(49), fr.Y, Math.Max(1, navW - S(56)), fr.Height), folderFg, LClip);
            }
            AddHit(fr, "navfolder", () => { if (activePage == NavPage.Osu) app.OpenOsuFolder(); else app.OpenFolder(); }, null,
                !app.S.NavExpanded && !navAnimating ? folderTip : null);

            g.Restore(navGs);
        }

        // ------------------------------------------------------------ Downloads page
        void PaintDownloads(Graphics g)
        {
            if (!TopHeaderShowsFolderButton(app.OsuOn))
            {
                TextRenderer.DrawText(g, "Downloads", fTitle, new Rectangle(CX, S(12), S(200), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(1));
                IconButton(g, GCancel, HeaderSlot(0), "hide", Dismiss, fIconSmall, tipText: "Hide");
            }
            else
            {
                Theme.DrawLogo(g, new RectangleF(CX, S(14), S(28), S(28)));
                TextRenderer.DrawText(g, "Pour", fTitle, new Rectangle(CX + S(38), S(12), S(120), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(2));
                IconButton(g, GFolder, new Rectangle(W - Pad - S(68), S(12), S(32), S(32)), "folder", app.OpenFolder, tipText: "Open Poured videos folder");
                IconButton(g, GSettings, new Rectangle(W - Pad - S(32), S(12), S(32), S(32)), "settings", ShowSettings, tipText: "Settings");
            }

            // link field
            var uf = UrlField;
            Theme.Fill(g, uf, Theme.Field, S(9));
            Edge(g, uf, S(9));
            if (urlError) Theme.Stroke(g, uf, Theme.Red, S(9), Math.Max(1, s));
            else if (url.Focused) Theme.Stroke(g, uf, Theme.Accent, S(9), Math.Max(1, s));
            IconButton(g, GPaste, new Rectangle(uf.Right - S(36), uf.Y + S(5), S(32), S(32)), "paste", Paste, fIconSmall, tipText: "Paste link");

            // format + quality
            var st = app.S;
            Segmented(g, new Rectangle(CX, S(108), S(150), S(38)), new[] { "MP4", "MP3", "GIF" }, st.Gif ? 2 : st.Mp3 ? 1 : 0, "fmt", i =>
            {
                st.Mp3 = i == 1; st.Gif = i == 2; clipError = false;
                st.Save(); SyncInputs(); Invalidate();
            });
            var qr = new Rectangle(CX + S(158), S(108), CW - S(158), S(38));
            if (st.Gif)
            {
                for (int i = 0; i < 2; i++)
                {
                    var f = ClipField(i);
                    Theme.Fill(g, f, Theme.Card, S(9));
                    Edge(g, f, S(9));
                    if (clipError) Theme.Stroke(g, f, Theme.Red, S(9), Math.Max(1, s));
                    else if ((i == 0 ? clipFrom : clipTo).Focused) Theme.Stroke(g, f, Theme.Accent, S(9), Math.Max(1, s));
                    TextRenderer.DrawText(g, i == 0 ? "From" : "To", fSmall, new Rectangle(f.X + S(10), f.Y, S(34), f.Height), Theme.Sub, L);
                }
            }
            else if (st.Mp3)
            {
                Theme.Fill(g, qr, Theme.Card, S(9));
                Edge(g, qr, S(9));
                TextRenderer.DrawText(g, st.EmbedExtras ? "Best audio, with cover" : "Best audio quality", fBody, qr, Theme.Sub, C);
            }
            else
            {
                var qv = new[] { "best", "1440", "1080", "720" };
                Segmented(g, qr, new[] { "Best", "2K", "1080p", "720p" }, Array.IndexOf(qv, st.Quality), "q", i => { st.Quality = qv[i]; st.Save(); Invalidate(); });
            }

            // buttons
            Button(g, PourButton, "Pour", GDownload, "pour", () => Submit(false), true);
            Button(g, OpenButton, "Pour & open", GPlay, "pouropen", () => Submit(true), false);

            // playlist switch + clear
            var tr = new Rectangle(CX, S(200), S(170), S(28));
            bool plHot = hover == "pl" && !st.Gif, plOn = st.Playlist && !st.Gif;
            Switch(g, new Rectangle(CX, tr.Y + (tr.Height - S(20)) / 2, S(36), S(20)), plOn, plHot);
            TextRenderer.DrawText(g, "Whole playlist", fBody, new Rectangle(CX + S(46), tr.Y, S(124), tr.Height), st.Gif ? Theme.Dim : plHot || plOn ? Theme.Text : Theme.Sub, L);
            if (!st.Gif) AddHit(tr, "pl", () => { st.Playlist = !st.Playlist; st.Save(); Invalidate(); });

            if (app.Dl.Jobs.Any(j => j.Finished))
            {
                var cr = new Rectangle(W - Pad - S(110), tr.Y, S(110), tr.Height);
                TextRenderer.DrawText(g, "Clear finished", fSmall, cr, hover == "clear" ? Theme.Text : Theme.Sub, R);
                AddHit(cr, "clear", () => { app.Dl.ClearFinished(); ScrollTo(0); });
            }

            using (var p = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(p, CX, S(234), W - Pad, S(234));

            // list
            var jobs = app.Dl.Jobs;
            if (jobs.Count == 0)
            {
                var er = new Rectangle(CX, ListTop, CW, ListH);
                TextRenderer.DrawText(g, "Nothing pouring yet", fBold, new Rectangle(er.X, er.Y + S(20), er.Width, S(24)), Theme.Sub, C);
                TextRenderer.DrawText(g, "Copy a link, drop one here, or press Ctrl+Alt+D", fSmall, new Rectangle(er.X, er.Y + S(46), er.Width, S(20)), Theme.Dim, C);
            }
            else
            {
                int maxPx = MaxScrollPx;
                scrollPx = Math.Max(0, Math.Min(scrollPx, maxPx));
                scrollGoal = Math.Max(0, Math.Min(scrollGoal, maxPx));
                int off = (int)Math.Round(scrollPx);
                var listRect = new Rectangle(NavW, ListTop, ContentW, ListH);
                var state = g.Save();
                g.SetClip(listRect);
                for (int i = Math.Max(0, off / RowH); i < jobs.Count; i++)
                {
                    int y = ListTop + i * RowH - off;
                    if (y > listRect.Bottom) break;
                    var r = new Rectangle(CX - S(6), y + S(2), CW + S(12), RowH - S(4));
                    int before = hits.Count;
                    DrawRow(g, jobs[i], r);
                    for (int k = before; k < hits.Count; k++) hits[k].R = Rectangle.Intersect(hits[k].R, listRect);
                }
                g.Restore(state);
                if (jobs.Count > MaxRows)
                {
                    int trackH = VisibleRows * RowH - S(8);
                    int thumbH = Math.Max(S(20), trackH * MaxRows / jobs.Count);
                    int thumbY = ListTop + S(4) + (int)((long)(trackH - thumbH) * off / Math.Max(1, maxPx));
                    Theme.Fill(g, new Rectangle(W - S(5), thumbY, S(3), thumbH), Theme.Track, S(2));
                }
            }

            // footer
            var fr = new Rectangle(CX, Height - FooterH, CW, FooterH - S(6));
            string status = app.Status;
            Color sc = app.StatusIsError ? Theme.Red : Theme.Dim;
            if (clipError) { status = "Use times like 1:20. A GIF can be up to " + Fmt.MaxGifSeconds + " seconds."; sc = Theme.Red; }
            else if (string.IsNullOrEmpty(status))
            {
                int running = jobs.Count(j => j.State == JobState.Running), queued = jobs.Count(j => j.State == JobState.Queued);
                status = running + queued > 0 ? running + " pouring" + (queued > 0 ? " · " + queued + " waiting" : "") : "Saving to " + ShortFolder(st.Folder);
            }
            var footColor = hover == "status" && app.StatusIsError ? Theme.Text : sc;
            if (Bidi.HasRtl(status)) MixedText.Draw(g, status, Weight.Medium, 8.75f, s, fr, footColor);
            else TextRenderer.DrawText(g, status, fSmall, fr, footColor, LPath);
            if (app.StatusIsError) AddHit(fr, "status", app.RetrySetup);
        }


        internal static string ShortFolder(string f)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (f.StartsWith(home, StringComparison.OrdinalIgnoreCase)) f = "~" + f.Substring(home.Length);
            return f;
        }

        sealed class RowAct
        {
            public string Glyph, Key, Tip;
            public Action Click;
            public Color? Color;
        }

        internal bool CopyJob(Job j)
        {
            try
            {
                var paths = Job.FileDropPaths(j);
                if (paths.Count == 0)
                {
                    ShowRowNotice(j, j != null && j.OpensFolder ? "Files not found (moved or deleted)" : "File not found (moved or deleted)");
                    return false;
                }
                if (app.CopyFilesToClipboard(paths))
                {
                    if (j != null && rowNoticeId == j.Id) { rowNoticeId = 0; rowNoticeText = null; rowNoticeUntil = DateTime.MinValue; }
                    rowCopiedId = j.Id;
                    rowCopiedUntil = DateTime.Now.AddMilliseconds(1200);
                    Invalidate();
                    return true;
                }
                ShowRowNotice(j, "Couldn't copy to clipboard");
            }
            catch (Exception ex) { Log.Crash(ex); ShowRowNotice(j, "Couldn't copy to clipboard"); }
            return false;
        }

        void ShowRowNotice(Job j, string msg)
        {
            rowNoticeId = j?.Id ?? 0;
            rowNoticeText = msg;
            rowNoticeUntil = DateTime.Now.AddMilliseconds(2500);
            if (j != null && rowCopiedId == j.Id) { rowCopiedId = 0; rowCopiedUntil = DateTime.MinValue; }
            Invalidate();
        }

        internal static bool ExceedsDragThreshold(Point start, Point current, int minPx, Size dragSize)
        {
            int tx = Math.Max(minPx, dragSize.Width);
            int ty = Math.Max(minPx, dragSize.Height);
            return Math.Abs(current.X - start.X) >= tx || Math.Abs(current.Y - start.Y) >= ty;
        }

        void StartJobDrag(Job j)
        {
            var paths = Job.FileDropPaths(j);
            if (paths.Count == 0)
            {
                ShowRowNotice(j, j != null && j.OpensFolder ? "Files not found (moved or deleted)" : "File not found (moved or deleted)");
                return;
            }
            bool prevSuppress = SuppressHide;
            rowDragActive = true;
            SuppressHide = true;
            try
            {
                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, paths.ToArray());
                DoDragDrop(data, DragDropEffects.Copy);
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally
            {
                rowDragActive = false;
                SuppressHide = prevSuppress;
                hover = pressed = null;
                Invalidate();
            }
        }

        internal void DrawRow(Graphics g, Job j, Rectangle r)
        {
            string rowKey = "row:" + j.Id, actPrefix = "act:" + j.Id + ":";
            Action<Point> rowMenu = pt => app.ShowRowMenu(this, j, PointToScreen(pt));
            bool hov = hover == rowKey || (hover != null && hover.StartsWith(actPrefix));
            if (hov) Theme.Fill(g, r, Theme.Card, S(9));
            AddHit(r, rowKey, () =>
            {
                if (j.IsOsu) { if (j.State == JobState.Done && !string.IsNullOrEmpty(j.FilePath)) app.ShowInFolder(j); }
                else if (j.State == JobState.Done) app.OpenResult(j);
            }, rowMenu);

            var inner = Rectangle.Inflate(r, -S(8), 0);
            string fmt = j.IsOsu ? j.OsuLabel : j.Gif ? "GIF · " + Fmt.Clock(j.ClipFrom) + " to " + Fmt.Clock(j.ClipTo) : j.Mp3 ? "MP3" : "MP4 · " + Settings.QualityLabel(j.Quality);

            bool copied = rowCopiedId == j.Id && DateTime.Now < rowCopiedUntil;
            bool hasNotice = rowNoticeId == j.Id && DateTime.Now < rowNoticeUntil && !string.IsNullOrEmpty(rowNoticeText);

            string right; Color rc; Color bar;
            switch (j.State)
            {
                case JobState.Running:
                    right = j.Phase == "Finishing" ? "Finishing" : j.Progress >= 0 ? (int)(j.Progress * 100) + "%" : "…";
                    rc = Theme.AccentText; bar = Theme.Accent; break;
                case JobState.Done: right = copied ? "Copied" : "Done"; rc = Theme.Green; bar = Theme.Green; break;
                case JobState.Failed: right = "Failed"; rc = Theme.Red; bar = Theme.Red; break;
                case JobState.Canceled: right = "Canceled"; rc = Theme.Dim; bar = Theme.Dim; break;
                default: right = "Queued"; rc = Theme.Sub; bar = Theme.Track; break;
            }
            if (j.Waiting) { right = "Waiting"; rc = Theme.AccentText; bar = Theme.AccentSoft; }

            int rightW;
            var top = new Rectangle(inner.X, r.Y + S(6), inner.Width, S(22));
            if (hov)
            {
                var acts = new List<RowAct>();
                if (j.Active) acts.Add(new RowAct { Glyph = GCancel, Key = "cancel", Click = () => app.Dl.Cancel(j), Tip = "Cancel" });
                if (j.State == JobState.Done && j.IsOsu)
                {
                    if (!j.Waiting && !string.IsNullOrEmpty(j.FilePath))
                    {
                        acts.Add(new RowAct
                        {
                            Glyph = copied ? GCheck : GCopy,
                            Key = "copy",
                            Click = () => CopyJob(j),
                            Color = copied ? Theme.Green : (Color?)null,
                            Tip = copied ? "Copied" : "Copy file"
                        });
                    }
                    if (!string.IsNullOrEmpty(j.FilePath)) acts.Add(new RowAct { Glyph = GFolder, Key = "show", Click = () => app.ShowInFolder(j), Tip = "Show in folder" });
                }
                else if (j.State == JobState.Done)
                {
                    acts.Add(new RowAct { Glyph = j.OpensFolder ? GFolder : GPlay, Key = "open", Click = () => app.OpenResult(j), Tip = j.OpensFolder ? "Open folder" : "Open" });
                    acts.Add(new RowAct
                    {
                        Glyph = copied ? GCheck : GCopy,
                        Key = "copy",
                        Click = () => CopyJob(j),
                        Color = copied ? Theme.Green : (Color?)null,
                        Tip = copied ? "Copied" : (j.OpensFolder ? "Copy files" : "Copy file")
                    });
                    if (!j.OpensFolder) acts.Add(new RowAct { Glyph = GFolder, Key = "show", Click = () => app.ShowInFolder(j), Tip = "Show in folder" });
                }
                if ((j.State == JobState.Failed || j.State == JobState.Canceled) && !(j.Osu != null && j.Osu.IsBrowser))
                    acts.Add(new RowAct { Glyph = GRetry, Key = "retry", Click = () => app.Dl.Retry(j), Tip = "Retry" });
                if (!j.Active) acts.Add(new RowAct { Glyph = GCancel, Key = "remove", Click = () => app.Dl.Remove(j), Tip = "Remove" });
                int bw = S(26), x = inner.Right - bw * acts.Count;
                foreach (var a in acts)
                {
                    IconButton(g, a.Glyph, new Rectangle(x, top.Y - S(2), bw, bw), actPrefix + a.Key, a.Click, fIconSmall, a.Color, a.Tip);
                    hits[hits.Count - 1].Right = rowMenu;
                    x += bw;
                }
                rightW = bw * acts.Count + S(8);
            }
            else if (j.NeedsBrowser) rightW = 0;
            else
            {
                rightW = TextRenderer.MeasureText(g, right, fBold, Size.Empty, Measure).Width + S(10);
                TextRenderer.DrawText(g, right, fBold, top, rc, R);
            }
            if (j.NeedsBrowser)
            {
                var open = new Rectangle(inner.Right - rightW - S(108), top.Y - S(1), S(108), S(24));
                SmallButton(g, open, "Open in browser", actPrefix + "browser", () => app.OpenLink(j.Url));
                hits[hits.Count - 1].Right = rowMenu;
                rightW += open.Width + S(8);
            }

            string title = j.DisplayTitle;
            MixedText.Draw(g, title, Weight.Medium, 10f, s, new Rectangle(top.X, top.Y, Math.Max(0, top.Width - rightW), top.Height), Theme.Text);

            var br = new Rectangle(inner.X, r.Y + S(32), inner.Width, Math.Max(3, S(4)));
            Theme.Fill(g, br, Theme.Track, br.Height / 2f);
            if (j.State == JobState.Running && (j.Progress < 0 || j.Phase == "Finishing"))
            {
                int seg = br.Width / 4;
                int pos = (int)(((Environment.TickCount & int.MaxValue) / 4) % (br.Width + seg)) - seg;
                var sr = Rectangle.Intersect(br, new Rectangle(br.X + pos, br.Y, seg, br.Height));
                Theme.Fill(g, sr, bar, br.Height / 2f);
            }
            else
            {
                double p = j.State == JobState.Running ? Math.Max(0, j.Progress) : j.State == JobState.Queued ? 0 : 1;
                Theme.Fill(g, new RectangleF(br.X, br.Y, (float)(br.Width * p), br.Height), bar, br.Height / 2f);
            }

            var parts = new List<string>();
            Color subc = Theme.Sub;
            if (hasNotice)
            {
                parts.Add(rowNoticeText);
                subc = Theme.Red;
            }
            else
            {
                switch (j.State)
                {
                    case JobState.Queued:
                        parts.Add(fmt); parts.Add(app.Dl.ToolsReady || j.IsOsu ? "waiting" : "waiting for setup");
                        if (j.OpenWhenDone || j.OpenGroup > 0) parts.Add("opens when done");
                        break;
                    case JobState.Running:
                        if (j.Count > 1 && j.Index > 0) parts.Add(j.Index + " of " + j.Count);
                        if (j.Phase.Length > 0 && j.Phase != "Finishing") parts.Add(j.Phase);
                        else if (j.Phase == "Finishing") parts.Add(j.Gif ? "making GIF" : j.Mp3 ? "converting to MP3" : "merging");
                        if (!double.IsNaN(j.Total) && j.Total > 0) parts.Add(Fmt.Size(j.Total));
                        var sp = Fmt.Speed(j.Speed); if (sp.Length > 0) parts.Add(sp);
                        var et = Fmt.Eta(j.Eta); if (et.Length > 0) parts.Add(et);
                        if (j.OpenWhenDone || j.OpenGroup > 0) parts.Add("opens when done");
                        break;
                    case JobState.Done:
                        parts.Add(fmt);
                        if (j.IsOsu) { parts.Add(j.Note ?? "done"); break; }
                        if (j.FilesDone > 1) parts.Add(j.FilesDone + " files");
                        else try { if (j.FilePath != null && File.Exists(j.FilePath)) parts.Add(Fmt.Size(new FileInfo(j.FilePath).Length)); } catch { }
                        if (j.Playlist && !string.IsNullOrEmpty(j.Error)) parts.Add("some skipped");
                        parts.Add(j.OpensFolder ? "click for folder" : "click to open");
                        break;
                    case JobState.Failed: parts.Add(j.Error ?? "Something went wrong"); subc = Theme.Red; break;
                    case JobState.Canceled: parts.Add(fmt); parts.Add("canceled"); break;
                }
            }
            MixedText.Draw(g, string.Join("  ·  ", parts), Weight.Medium, 8.75f, s, new Rectangle(inner.X, r.Y + S(39), inner.Width, S(17)), subc);
        }

        // ------------------------------------------------------------ Settings page
        internal void Section(Graphics g, string text, int y) =>
            TextRenderer.DrawText(g, text, fLabel, new Rectangle(CX + S(2), y, CW, S(18)), Theme.Dim, L);

        Rectangle Card(Graphics g, int y, int rows, int rowH)
        {
            var c = new Rectangle(CX, y, CW, rows * rowH);
            Theme.Fill(g, c, Theme.Card, S(10));
            Edge(g, c, S(10));
            using (var p = new Pen(Theme.Border, Math.Max(1, s)))
                for (int i = 1; i < rows; i++) g.DrawLine(p, c.X + S(14), y + i * rowH, c.Right - S(14), y + i * rowH);
            return c;
        }

        void RowText(Graphics g, Rectangle r, string title, string sub, int rightSpace)
        {
            TextRenderer.DrawText(g, title, fBody, new Rectangle(r.X + S(14), r.Y + S(4), r.Width - S(14) - rightSpace, S(20)), Theme.Text, L);
            if (Bidi.HasRtl(sub)) MixedText.Draw(g, sub, Weight.Medium, 8.75f, s, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(14) - rightSpace, S(17)), Theme.Sub);
            else TextRenderer.DrawText(g, sub, fSmall, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(14) - rightSpace, S(17)), Theme.Sub, LPath);
        }

        void ToggleRow(Graphics g, Rectangle r, string title, string sub, string key, bool on, Action flip)
        {
            bool hot = hover == key;
            if (hot) Theme.Fill(g, Rectangle.Inflate(r, -S(3), -S(3)), Theme.CardHover, S(7));
            RowText(g, r, title, sub, S(64));
            Switch(g, new Rectangle(r.Right - S(14) - S(36), r.Y + (r.Height - S(20)) / 2, S(36), S(20)), on, hot);
            AddHit(r, key, () => { flip(); Invalidate(); });
        }

        // osu! Mode lives in a downloadable module: a Download button until it is installed, the toggle after
        void OsuModeRow(Graphics g, Rectangle r, Settings st)
        {
            const string what = "Pink theme, replay renderer, skins, BeatSnap";
            if (OsuHost.Installed)
            {
                ToggleRow(g, r, "osu! Mode", what, "osumode", st.OsuMode, () => { st.OsuMode = !st.OsuMode; st.Save(); app.RefreshAppearance(); });
                return;
            }
            var phase = OsuHost.State;
            bool busy = OsuHost.Busy;
            string note = phase == OsuHost.Phase.Downloading ? (OsuHost.Progress >= 0 ? "Downloading… " + (int)Math.Round(OsuHost.Progress * 100) + "%" : "Downloading…")
                : phase == OsuHost.Phase.Installing ? "Installing…" : null;
            TextRenderer.DrawText(g, "osu! Mode", fBody, new Rectangle(r.X + S(14), r.Y + S(4), r.Width - S(14) - S(92), S(20)), Theme.Text, L);
            bool failed = phase == OsuHost.Phase.Failed;
            TextRenderer.DrawText(g, failed ? OsuHost.Error : note ?? what, fSmall, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(14) - S(92), S(17)),
                failed ? Theme.Red : Theme.Sub, LPath);
            var btn = new Rectangle(r.Right - S(84), r.Y + S(7), S(72), S(28));
            if (busy)
            {
                Theme.Fill(g, btn, Theme.Field, S(7));
                Edge(g, btn, S(7));
                TextRenderer.DrawText(g, phase == OsuHost.Phase.Installing || OsuHost.Progress < 0 ? "…" : (int)Math.Round(OsuHost.Progress * 100) + "%", fSmall, btn, Theme.Dim, C);
            }
            else SmallButton(g, btn, failed ? "Retry" : "Download", "osudownload", app.InstallOsuModule);
        }

        internal void SmallButton(Graphics g, Rectangle r, string text, string key, Action click)
        {
            bool hot = hover == key;
            Theme.Fill(g, r, hot ? Theme.Selected : Theme.Field, S(7));
            Edge(g, r, S(7));
            TextRenderer.DrawText(g, text, fSmall, r, Theme.Text, C);
            AddHit(r, key, click);
        }

        int SettingsViewportTop => S(50);
        int SettingsViewportH => Height - SettingsViewportTop - S(42);
        int MaxSettingsScrollPx => Math.Max(0, settingsContentH - SettingsViewportH);

        void PaintSettings(Graphics g)
        {
            var st = app.S;
            const int RH = 42;
            int rh = S(RH);

            if (app.OsuOn)
            {
                TextRenderer.DrawText(g, "Settings", fTitle, new Rectangle(CX, S(12), S(200), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(1));
                IconButton(g, GCancel, HeaderSlot(0), "hide", Dismiss, fIconSmall, tipText: "Hide");
            }
            else
            {
                IconButton(g, GBack, new Rectangle(CX - S(4), S(12), S(32), S(32)), "back", ShowMain, fIconSmall, tipText: "Back");
                TextRenderer.DrawText(g, "Settings", fTitle, new Rectangle(CX + S(36), S(12), S(200), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(0));
            }

            int maxSet = MaxSettingsScrollPx;
            scrollSetPx = Math.Max(0, Math.Min(scrollSetPx, maxSet));
            scrollSetGoal = Math.Max(0, Math.Min(scrollSetGoal, maxSet));
            int off = (int)Math.Round(scrollSetPx);

            var viewRect = new Rectangle(NavW, SettingsViewportTop, ContentW, SettingsViewportH);
            var gs = g.Save();
            g.SetClip(viewRect);
            int before = hits.Count;

            int yStart = SettingsViewportTop - off;
            int y = yStart;

            // Appearance
            Section(g, "APPEARANCE", y);
            var c = Card(g, y + S(18), 2, rh);
            var themeRow = new Rectangle(c.X, c.Y, c.Width, rh);
            RowText(g, themeRow, "Theme", "Dark, pure black OLED, or Light", S(174));
            Segmented(g, new Rectangle(themeRow.Right - S(172), themeRow.Y + S(5), S(160), S(32)),
                new[] { "Dark", "OLED", "Light" }, (int)st.ThemeMode, "theme",
                i => { st.ThemeMode = (ThemeMode)i; st.Save(); app.RefreshAppearance(); }, null, true);

            OsuModeRow(g, new Rectangle(c.X, c.Y + rh, c.Width, rh), st);

            // Save to
            y = c.Bottom + S(7);
            Section(g, "SAVE TO", y);
            c = Card(g, y + S(18), 1, rh);
            RowText(g, c, "Download folder", ShortFolder(st.Folder), S(92));
            SmallButton(g, new Rectangle(c.Right - S(84), c.Y + S(7), S(72), S(28)), "Change", "changefolder", app.ChangeFolder);

            // Downloads
            y = c.Bottom + S(7);
            Section(g, "DOWNLOADS", y);
            c = Card(g, y + S(18), 3, rh);
            ToggleRow(g, new Rectangle(c.X, c.Y, c.Width, rh), "Watch clipboard", "Offer to pour links you copy", "clip", st.WatchClipboard,
                () => { st.WatchClipboard = !st.WatchClipboard; st.Save(); });
            ToggleRow(g, new Rectangle(c.X, c.Y + rh, c.Width, rh), "Cover art and info", "Saved inside each file", "extras", st.EmbedExtras,
                () => { st.EmbedExtras = !st.EmbedExtras; st.Save(); });
            var par = new Rectangle(c.X, c.Y + rh * 2, c.Width, rh);
            RowText(g, par, "Downloads at once", "How many run together", S(150));
            Segmented(g, new Rectangle(par.Right - S(142), par.Y + S(5), S(130), S(32)), new[] { "1", "2", "3", "4" }, st.Parallel - 1, "par",
                i => { st.Parallel = i + 1; st.Save(); app.Dl.Pump(); Invalidate(); }, null, true);

            // App
            y = c.Bottom + S(7);
            Section(g, "APP", y);
            c = Card(g, y + S(18), 3, rh);
            ToggleRow(g, new Rectangle(c.X, c.Y, c.Width, rh), "Start with Windows", "Waits quietly in the tray", "startup", startWithWindows,
                () => { Settings.StartWithWindows = !startWithWindows; startWithWindows = Settings.StartWithWindows; });
            ToggleRow(g, new Rectangle(c.X, c.Y + rh, c.Width, rh), "Keep yt-dlp updated", "Checks once a day", "autoupdate", st.AutoUpdate,
                () => { st.AutoUpdate = !st.AutoUpdate; st.Save(); });
            var upd = new Rectangle(c.X, c.Y + rh * 2, c.Width, rh);
            RowText(g, upd, "Update yt-dlp", app.UpdateNote.Length > 0 ? app.UpdateNote : "If a site stops working", S(112));
            SmallButton(g, new Rectangle(upd.Right - S(104), upd.Y + S(7), S(92), S(28)), "Update now", "updatenow", app.UpdateNow);

            settingsContentH = c.Bottom - yStart + S(6);
            for (int k = before; k < hits.Count; k++) hits[k].R = Rectangle.Intersect(hits[k].R, viewRect);
            g.Restore(gs);

            if (MaxSettingsScrollPx > 0)
            {
                int trackH = SettingsViewportH - S(8);
                int thumbH = Math.Max(S(24), trackH * SettingsViewportH / Math.Max(1, settingsContentH));
                int thumbY = SettingsViewportTop + S(4) + (int)((long)(trackH - thumbH) * off / Math.Max(1, MaxSettingsScrollPx));
                Theme.Fill(g, new Rectangle(W - S(5), thumbY, S(3), thumbH), Theme.Track, S(2));
            }

            // footer
            var ex = new Rectangle(W - Pad - S(84), Height - S(36), S(84), S(28));
            TextRenderer.DrawText(g, "Exit Pour", fSmall, ex, hover == "exit" ? Theme.Red : Theme.Sub, R);
            AddHit(ex, "exit", app.ExitSoon);
        }

        // ------------------------------------------------------------ mouse & scrolling
        void UpdateHover(Point p)
        {
            var h = FindHit(p);
            string k = h?.Key;
            if (k != hover) { hover = k; Invalidate(); }
            string newTip = h?.Tip;
            if (newTip != activeTip)
            {
                activeTip = newTip;
                try { tip.SetToolTip(this, newTip ?? ""); } catch { }
            }
            Cursor = h != null && !(h.Key.StartsWith("row:") && app.Dl.Jobs.FirstOrDefault(j => "row:" + j.Id == h.Key)?.State != JobState.Done) ? Cursors.Hand : Cursors.Default;
        }

        internal void ApplySliderX(int x)
        {
            if (sliderDragRect.Width <= 0) return;
            int v = (int)Math.Round(Math.Max(0, Math.Min(1, (x - sliderDragRect.X) / (float)sliderDragRect.Width)) * 100f);
            sliderDragSet?.Invoke(v);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            try
            {
                if (sliderDragKey != null) { ApplySliderX(e.X); Invalidate(); return; }
                if (windowDragging)
                {
                    Point cur = PointToScreen(e.Location);
                    int dx = cur.X - dragStartScreen.X;
                    int dy = cur.Y - dragStartScreen.Y;
                    if (!windowMoved && (Math.Abs(dx) > 2 || Math.Abs(dy) > 2)) windowMoved = true;
                    if (windowMoved) Location = new Point(dragStartWin.X + dx, dragStartWin.Y + dy);
                    return;
                }
                if (rowDragJob != null)
                {
                    if ((e.Button & MouseButtons.Left) == 0) rowDragJob = null;
                    else if (ExceedsDragThreshold(rowDragStart, e.Location, S(6), SystemInformation.DragSize))
                    {
                        var dragJob = rowDragJob;
                        rowDragJob = null;
                        pressed = null;
                        StartJobDrag(dragJob);
                        return;
                    }
                }
                UpdateHover(e.Location);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (sliderDragKey == null && !windowDragging && hover != null)
            {
                hover = null;
                if (activeTip != null) { activeTip = null; try { tip.SetToolTip(this, ""); } catch { } }
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            try
            {
                rowDragJob = null;
                var h = FindHit(e.Location);
                pressed = h?.Key;
                if (e.Button == MouseButtons.Left && h != null && h.Key.StartsWith("row:"))
                {
                    if (int.TryParse(h.Key.Substring(4), out int jid))
                    {
                        var j = app.Dl.Jobs.FirstOrDefault(x => x.Id == jid);
                        if (j != null && j.State == JobState.Done && !j.Waiting)
                        {
                            rowDragJob = j;
                            rowDragStart = e.Location;
                        }
                    }
                }
                if (e.Button == MouseButtons.Left && h != null && osu != null && osu.MouseDown(h.Key, e.X)) { }
                else if (e.Button == MouseButtons.Left && h == null)
                {
                    windowDragging = true;
                    windowMoved = false;
                    dragStartScreen = PointToScreen(e.Location);
                    dragStartWin = Location;
                    Capture = true;
                    return;
                }
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            try
            {
                rowDragJob = null;
                if (windowDragging)
                {
                    windowDragging = false;
                    Capture = false;
                    if (windowMoved)
                    {
                        var wa = Screen.FromRectangle(Bounds).WorkingArea;
                        Location = ClampWindowPos(Left, Top, Width, Height, wa);
                        app.S.WindowX = Left;
                        app.S.WindowY = Top;
                        app.S.Save();
                    }
                    windowMoved = false;
                    return;
                }
                if (sliderDragKey != null)
                {
                    sliderDragKey = null;
                    sliderDragSet = null;
                    Capture = false;
                    pressed = null;
                    osu?.SliderReleased();
                    app.S.Save();
                    Invalidate();
                    return;
                }
                var h = FindHit(e.Location);
                string was = pressed;
                pressed = null;
                Invalidate();
                if (h == null || h.Key != was) return;
                if (e.Button == MouseButtons.Left) h.Click?.Invoke();
                else if (e.Button == MouseButtons.Right) h.Right?.Invoke(e.Location);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) { windowDragging = windowMoved = false; sliderDragKey = null; rowDragJob = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { tip?.Dispose(); } catch { }
                try { anim?.Dispose(); } catch { }
                try { navAnim?.Dispose(); } catch { }
                try { scrollAnim?.Dispose(); } catch { }
                OsuHost.Changed -= OsuHostChanged;
                try { osu?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        int MaxScrollPx => Math.Max(0, (app.Dl.Jobs.Count - MaxRows) * RowH);

        void ScrollTo(int px) { scrollAnim.Stop(); scrollGoal = scrollPx = px; Invalidate(); }

        void ScrollStep()
        {
            bool more = false;
            if (activePage == NavPage.Downloads)
            {
                float d = scrollGoal - scrollPx;
                if (Math.Abs(d) < 0.6f) scrollPx = scrollGoal;
                else { scrollPx += d * 0.3f; more = true; }
            }
            else if (osu != null && osu.ScrollsPage)
            {
                if (osu.ScrollStep()) more = true;
            }
            else if (activePage == NavPage.Settings)
            {
                float d = scrollSetGoal - scrollSetPx;
                if (Math.Abs(d) < 0.6f) scrollSetPx = scrollSetGoal;
                else { scrollSetPx += d * 0.3f; more = true; }
            }
            if (!more) scrollAnim.Stop();
            Invalidate();
            Update();
            if (!more) UpdateHover(PointToClient(Cursor.Position));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (activePage == NavPage.Downloads)
            {
                scrollGoal = Math.Max(0, Math.Min(MaxScrollPx, scrollGoal - e.Delta * RowH / 120f));
                if (!scrollAnim.Enabled) scrollAnim.Start();
            }
            else if (activePage == NavPage.Osu && osu != null && osu.Wheel(e)) { }
            else if (activePage == NavPage.Settings)
            {
                scrollSetGoal = Math.Max(0, Math.Min(MaxSettingsScrollPx, scrollSetGoal - e.Delta * S(48) / 120f));
                if (!scrollAnim.Enabled) scrollAnim.Start();
            }
        }

        // test harness: draw the current state to a picture
        internal bool RowDragActiveForTest { get => rowDragActive; set => rowDragActive = value; }
        internal int RowCopiedIdForTest => rowCopiedId;
        internal string RowNoticeTextForTest => rowNoticeText;
        internal void SetRowCopiedForTest(int jobId) { rowCopiedId = jobId; rowCopiedUntil = DateTime.Now.AddSeconds(5); }
        internal void SwitchPageForTest(NavPage page) => SwitchPage(page);
        internal void ClickAwayForTest() => OnDeactivate(EventArgs.Empty);
        internal Rectangle HitForTest(string key) => hits.LastOrDefault(h => h.Key == key)?.R ?? Rectangle.Empty;
        internal string TipForTest(string key) => hits.LastOrDefault(h => h.Key == key)?.Tip;
        internal void ClickForTest(string key) => hits.LastOrDefault(h => h.Key == key)?.Click?.Invoke();
        internal bool ToolTipAlwaysForTest => tip.ShowAlways;
        internal bool PinOverlapsForTest
        {
            get
            {
                var pin = HitForTest("ontop");
                return pin.IsEmpty || pin.X < NavW || pin.Right > W || hits.Any(h => h.Key != "ontop" && h.R.IntersectsWith(pin));
            }
        }
        internal void PaintForTest(Bitmap b, string hoverKey = null)
        {
            hover = hoverKey;
            DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
            hover = null;
        }
        internal void RenderTo(Bitmap b, bool settings) => RenderPageTo(b, settings ? NavPage.Settings : NavPage.Downloads);

        internal void RenderPageTo(Bitmap b, NavPage page)
        {
            SwitchPage(page);
            DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
            if (page == NavPage.Downloads && app.S.Gif)
                foreach (var box in new[] { clipFrom, clipTo }) box.DrawToBitmap(b, box.Bounds);
            osu?.DrawInputs(b);
        }

    }
}
