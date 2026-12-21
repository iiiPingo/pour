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
    enum OsuRenderAction { SaveOnly, OpenWhenDone, AsLink }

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
            else scrollPx += d * Motion.Step(0.35f);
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
            Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Theme.MenuEdge, S(8), Math.Max(1, s));
            Theme.Lit(g, new RectangleF(0, 0, Width, Height), S(8), s);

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
                    using (var pen = new Pen(Theme.MenuSep, Math.Max(1, s)))
                        g.DrawLine(pen, Pad + S(6), y, Width - Pad - (MaxScrollPx > 0 ? S(10) : S(6)), y);
                }
                var r = new Rectangle(Pad, y, Width - Pad * 2 - (MaxScrollPx > 0 ? S(6) : 0), RowH);
                if (i == hover) Theme.Fill(g, r, Theme.MenuHi, S(6));
                bool sel = i == selectedIndex;
                if (sel)
                    Icons.Glyph(g, "\uE73E", fIcon, new Rectangle(r.X + S(6), r.Y, S(18), r.Height), Theme.AccentText);

                int rightUsed = 0;
                if (!string.IsNullOrEmpty(item.Badge))
                {
                    int bw = TextRenderer.MeasureText(g, item.Badge, fBadge, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + S(12);
                    int bh = S(18);
                    var br = new Rectangle(r.Right - bw - S(6), r.Y + (r.Height - bh) / 2, bw, bh);
                    Theme.Fill(g, br, sel ? Theme.AccentSoft : Theme.Field, S(5));
                    Theme.Stroke(g, br, sel ? Theme.Accent : Theme.Border, S(5), Math.Max(1, s));
                    Centre.Text(g, item.Badge, fBadge, br, sel ? Theme.AccentText : Theme.Sub,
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
        class Hit { public Rectangle R; public string Key; public Action Click; public Action<Point> Right; public string Tip; }

        // Segoe Fluent Icons
        const string GSettings = "\uE713", GFolder = "\uE8B7", GPaste = "\uE77F", GCheck = "\uE73E", GCancel = "\uE711",
            GPlay = "\uE768", GRetry = "\uE72C", GDownload = "\uE896", GGame = "\uE7FC", GCopy = "\uE8C8", GChevron = "\uE70D",
            GBack = "\uE72B", GLink = "\uE71B", GAdd = "\uE710", GVideo = "\uE714";

        readonly App app;
        float s, dpi = 1f;   // s = this screen's scale x Settings > Zoom
        readonly CrispTextBox url, osuUrl, clipFrom, clipTo;
        string osuInstallsLine = "";
        bool clipError;
        Font fTitle, fBody, fBold, fSmall, fLabel, fIcon, fIconSmall, fNav, fLogo, fNavIcon;
        readonly List<Hit> hits = new List<Hit>();
        readonly Timer anim;
        readonly Timer navAnim = new Timer { Interval = 15 };
        readonly ToolTip tip;
        string hover, pressed, activeTip;
        NavPage activePage = NavPage.Downloads;

        // smooth sidebar animation (~60 FPS, 180 ms ease-out cubic)
        internal const float CollapsedNavDp = 52f;
        internal const float ExpandedNavDp = 152f;
        internal const double NavAnimDurationMs = 180.0;

        // the side menu's rows: bigger icons on taller, wider pills, so they are easy to see and hit
        int NavSlotX => S(6);
        int NavSlotW => S(40);
        int NavRowTop => S(60);
        int NavRowH => S(40);
        int NavRowStep => S(44);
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
        readonly Timer scrollAnim = new Timer { Interval = 15 };
        bool urlError, startWithWindows;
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

        // osu! Mode runtime UI state (no FileSystemWatcher, on-demand scan only)
        OsuReplay loadedReplay;
        string osuReplayError;
        string osuStatus = "";
        double osuProgress = -1;
        bool osuIsError;
        bool osuUploading;
        bool osuInstalling;
        bool osuOpenWhenDone;
        string osuOutputPath;
        string osuUploadedUrl;
        string osuCopiedWhat;
        DateTime osuCopiedUntil = DateTime.MinValue;
        CancellationTokenSource osuCts;
        bool osuScannedOnce;
        readonly Timer osuPoll = new Timer { Interval = 3000 };
        string lastSeenAutoPath;
        DateTime lastSeenAutoWriteUtc = DateTime.MinValue;
        bool manualReplaySelected;
        List<string> cachedSkins = new List<string> { "Default" };
        string sliderDragKey;
        Rectangle sliderDragRect;
        Action<int> sliderDragSet;

        const int MaxRows = 5;
        int S(float v) => (int)Math.Round(v * s);
        int CollapsedNavW => S(CollapsedNavDp);
        int ExpandedNavW => S(ExpandedNavDp);
        int TargetNavW => app.S.OsuMode ? (app.S.NavExpanded ? ExpandedNavW : CollapsedNavW) : 0;
        int NavW => app.S.OsuMode ? (navAnimating ? (int)Math.Round(navWCurrent) : TargetNavW) : 0;
        int ContentW => app.S.OsuMode ? S(BsOn ? 448 : 432) : S(412);       // a little wider for a fourth osu! tab
        int W => NavW + ContentW;
        int Pad => S(16);
        int CX => NavW + Pad;
        int CW => ContentW - Pad * 2;
        int ListTop => S(242);
        int RowH => S(62);
        int FooterH => S(36);
        int SettingsH => S(app.S.OsuMode ? 620 : 578);      // osu! Mode adds the BeatSnap add-on row
        int OsuH => S(626);
        int VisibleRows => Math.Max(1, Math.Min(MaxRows, app.Dl.Jobs.Count));
        int ListH => app.Dl.Jobs.Count == 0 ? S(92) : VisibleRows * RowH;

        bool OsuDownloadView => activePage == NavPage.Osu && !OsuRenderView && !OsuConvertView && !OsuBeatSnapView;
        bool OsuRenderView => activePage == NavPage.Osu && app.S.OsuView == "render";

        Rectangle UrlField => new Rectangle(CX, S(58), CW, S(42));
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

            using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
            Motion.Smooth = app.S.Smooth;
            s = dpi * ZoomK;
            BuildFonts();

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
                    using (var p = new Pen(Theme.MenuEdge, 1)) g.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                    Centre.Text(g, e.ToolTipText, fSmall, e.Bounds, Theme.Text, C);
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

            osuUrl = new CrispTextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody, Visible = false };
            osuUrl.KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SubmitOsu(); }
                else if (e.KeyCode == Keys.A && e.Control) { e.SuppressKeyPress = true; osuUrl.SelectAll(); }
            };
            osuUrl.TextChanged += (o, e) => { if (urlError) { urlError = false; Invalidate(); } };
            osuUrl.GotFocus += (o, e) => Invalidate();
            osuUrl.LostFocus += (o, e) => Invalidate();
            osuUrl.HandleCreated += (o, e) => Native.SendMessage(osuUrl.Handle, 0x1501, (IntPtr)1, "Paste a map or skin link");
            Controls.Add(osuUrl);

            clipFrom = ClipBox(app.S.GifFrom, t => app.S.GifFrom = t);
            clipTo = ClipBox(app.S.GifTo, t => app.S.GifTo = t);
            cvName = CvBox("");
            cvName.TextChanged += (o, e) => { if (cvName.Text.Length > 0) CvForgetResult(); };
            cvPresetName = CvBox("Preset name (optional)");

            DragEnter += (o, e) =>
            {
                try
                {
                    if (rowDragActive) { e.Effect = DragDropEffects.None; return; }
                    if (OsuBeatSnapView && e.Data.GetDataPresent(DataFormats.FileDrop) && BsDroppable(e.Data.GetData(DataFormats.FileDrop) as string[]) != null)
                    { e.Effect = DragDropEffects.Copy; return; }
                    if (OsuConvertView && e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effect = CvDroppable(e.Data.GetData(DataFormats.FileDrop) as string[]).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
                        return;
                    }
                    if (app.S.OsuMode && e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                        if (files != null && files.Any(f =>
                            f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase)))
                        { e.Effect = DragDropEffects.Copy; return; }
                    }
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
                    if (OsuBeatSnapView && e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        string map = BsDroppable(e.Data.GetData(DataFormats.FileDrop) as string[]);
                        if (map != null) { BsOpen(map); return; }
                    }
                    if (OsuConvertView && e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        CvDrop(e.Data.GetData(DataFormats.FileDrop) as string[]);
                        return;
                    }
                    if (app.S.OsuMode && e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                        string osr = files?.FirstOrDefault(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
                        if (osr != null)
                        {
                            ShowOsuView("render");
                            LoadReplayFile(osr, null, isManual: true);
                            return;
                        }
                        string osk = files?.FirstOrDefault(f => f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
                        if (osk != null)
                        {
                            ShowOsuView("render");
                            ImportOskSkinAsync(osk);
                            return;
                        }
                    }
                    string t = (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text)) as string;
                    foreach (var u in Fmt.AnyUrls(t)) { if (OsuDownloadView && IsForOsuView(u)) app.Dl.AddOsu(u); else app.Dl.Add(u); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            };

            scrollAnim.Tick += (o, e) => { try { ScrollStep(); } catch (Exception ex) { Log.Crash(ex); } };
            navAnim.Tick += (o, e) => { try { StepNavAnim(); } catch (Exception ex) { Log.Crash(ex); navAnimating = false; navAnim.Stop(); } };
            osuPoll.Tick += (o, e) => { try { PollLatestReplay(); } catch (Exception ex) { Log.Crash(ex); } };

            anim = new Timer { Interval = 50 };
            anim.Tick += (o, e) =>
            {
                try
                {
                    if (!Visible) return;
                    if ((activePage == NavPage.Downloads || OsuDownloadView) && app.Dl.Jobs.Any(j => j.State == JobState.Running && (j.Progress < 0 || j.Phase == "Finishing")))
                        Invalidate();
                    else if (OsuRenderView && (OsuEngine.IsBusy || osuUploading || osuInstalling) && osuProgress < 0)
                        Invalidate();
                    else if (OsuConvertView && cvBusy)
                        Invalidate();
                    else if (activePage == NavPage.Osu && osuCopiedUntil > DateTime.MinValue && DateTime.Now >= osuCopiedUntil)
                    { osuCopiedUntil = DateTime.MinValue; Invalidate(); }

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
            var b = new CrispTextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody, Text = value, MaxLength = 8, Visible = false, TextAlign = HorizontalAlignment.Center };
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
            osuUrl.Visible = OsuDownloadView;
            CvSyncInputs();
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
                url.BackColor = osuUrl.BackColor = cvName.BackColor = cvPresetName.BackColor = Theme.Field;
                url.ForeColor = osuUrl.ForeColor = cvName.ForeColor = cvPresetName.ForeColor = Theme.Text;
                clipFrom.BackColor = clipTo.BackColor = Theme.Field;
                clipFrom.ForeColor = clipTo.ForeColor = Theme.Text;
                if (IsHandleCreated) Theme.ApplyWindowChrome(Handle);
                if (!app.S.OsuMode) { activePage = activePage == NavPage.Osu ? NavPage.Settings : activePage; StopBeatSnap(); }
                Relayout();
                SyncOsuPoll();
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void Edge(Graphics g, Rectangle r, float rad)
        {
            Theme.Lit(g, r, rad, s);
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

        void PositionInputsOnly()
        {
            CvSyncInputs();
            var uf = UrlField;
            int nx = uf.X + S(14);
            int ny = uf.Y + (uf.Height - url.PreferredHeight) / 2;
            int nw = uf.Width - S(14) - S(40);
            if (url.Left != nx || url.Top != ny || url.Width != nw)
                url.SetBounds(nx, ny, nw, url.PreferredHeight);
            if (osuUrl.Left != nx || osuUrl.Top != ny || osuUrl.Width != nw)
                osuUrl.SetBounds(nx, ny, nw, osuUrl.PreferredHeight);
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
            if (!app.S.OsuMode)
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
            if (!navAnimating || !app.S.OsuMode)
            {
                navAnimating = false;
                navAnim.Stop();
                return;
            }
            double elapsedMs = (Stopwatch.GetTimestamp() - navAnimStartTick) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= NavAnimDurationMs || !Motion.Smooth)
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
            try { MatchScreen(app.S.HasWindowPos ? new Point(app.S.WindowX + S(20), app.S.WindowY + S(20)) : Cursor.Position); }
            catch (Exception ex) { Log.Crash(ex); }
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
            if (OsuDownloadView && string.IsNullOrWhiteSpace(osuUrl.Text))
            {
                var clip = Fmt.OnlyUrls(App.ReadClipboard()).Where(u => IsForOsuView(u) && !app.Dl.Jobs.Any(j => j.Url == u)).ToList();
                if (clip.Count > 0) osuUrl.Text = string.Join(" ", clip);
            }
            Show();
            Activate();
            Native.SetForegroundWindow(Handle);
            if (activePage == NavPage.Downloads) { url.Focus(); url.SelectAll(); }
            else if (OsuDownloadView) { osuUrl.Focus(); osuUrl.SelectAll(); RefreshInstalls(); }
            Invalidate();
        }

        // in the osu! Download view: osu! links, and Drive or GitHub files that are meant as skins
        static bool IsForOsuView(string u) => OsuLink.Parse(u).Kind != OsuKind.None || OsuLink.Parse(u, true).Kind == OsuKind.Skin;

        public void SetUrl(string text)
        {
            if (OsuDownloadView && Fmt.AnyUrls(text).All(IsForOsuView))
            {
                osuUrl.Text = text;
                osuUrl.Focus();
                osuUrl.SelectAll();
                return;
            }
            if (activePage != NavPage.Downloads) SwitchPage(NavPage.Downloads);
            url.Text = text;
            url.Focus();
            url.SelectAll();
        }

        public void ShowSettings() => SwitchPage(NavPage.Settings);
        public void ShowMain() => SwitchPage(NavPage.Downloads);

        void SwitchPage(NavPage next)
        {
            if (next == NavPage.Osu && !app.S.OsuMode) next = NavPage.Downloads;
            BeginPageChange(activePage, next);
            activePage = next;
            bsAskRemove = false;
            if (next == NavPage.Settings)
            {
                BsAddon.Recheck();
                startWithWindows = Settings.StartWithWindows;
                app.UpdateNote = "";
            }
            else if (next == NavPage.Osu)
            {
                SyncMadeDir();
                if (OsuDownloadView) RefreshInstalls();
                else if (OsuConvertView) CvShown();
                else if (OsuBeatSnapView) BsShown();
                else if (!osuScannedOnce) ScanLatestReplay();
                else PollLatestReplay();
            }
            if (!OsuConvertView) CvLeft();
            if (!OsuBeatSnapView) BsLeft();
            hover = pressed = null;
            urlError = false;
            Relayout();
            SyncOsuPoll();
            if (Visible && next == NavPage.Downloads) url.Focus();
            if (Visible && OsuDownloadView) osuUrl.Focus();
            Invalidate();
        }

        void ShowOsuView(string view)
        {
            if (app.S.OsuView != view)
            {
                if (activePage == NavPage.Osu) BeginPageChange(NavPage.Osu, NavPage.Osu, true);
                // Convert and BeatSnap share one scroll position
                if (view == "beatsnap" || app.S.OsuView == "beatsnap") { cvScrollPx = cvScrollGoal = 0; cvContentH = 0; }
                app.S.OsuView = view;
                app.S.Save();
            }
            SwitchPage(NavPage.Osu);
        }

        bool findingInstalls;
        async void RefreshInstalls()
        {
            if (findingInstalls || !IsHandleCreated) return;
            findingInstalls = true;
            try
            {
                string stable = app.S.OsuStableDir, lazer = app.S.OsuLazerApp;
                osuInstallsLine = await Task.Run(() => OsuInstalls.Find(stable, lazer).Describe());
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally { findingInstalls = false; }
        }

        void SubmitOsu()
        {
            var urls = Fmt.AnyUrls(osuUrl.Text);
            if (urls.Count == 0) urls = Fmt.OnlyUrls(App.ReadClipboard()).Where(IsForOsuView).ToList();
            if (urls.Count == 0) { urlError = true; osuUrl.Focus(); Invalidate(); return; }
            var bad = urls.Where(u => OsuLink.Parse(u, true).Kind == OsuKind.None).ToList();     // an osu! page that isn't a map
            foreach (var u in urls.Except(bad)) app.Dl.AddOsu(u);
            osuUrl.Text = string.Join(" ", bad);
            urlError = bad.Count > 0;      // after the text: changing it clears the mark
            Invalidate();
        }

        void PasteOsu()
        {
            var urls = Fmt.AnyUrls(App.ReadClipboard());
            if (urls.Count == 0) return;
            osuUrl.Text = string.Join(" ", urls);
            osuUrl.Focus();
            osuUrl.SelectAll();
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
                CvHidden();         // sounds and the skin scan stop; a running conversion carries on
                BsLeft();           // BeatSnap stops altogether
            }
            else if (activePage == NavPage.Osu && app.S.OsuMode)
            {
                PollLatestReplay();
                if (OsuDownloadView) RefreshInstalls();
                else if (OsuConvertView) CvShown();
                else if (OsuBeatSnapView) BsShown();
            }
            SyncOsuPoll();
        }

        void SyncOsuPoll()
        {
            bool shouldRun = app.S.OsuMode && Visible && OsuRenderView && !OsuEngine.IsBusy && !osuUploading && !osuInstalling;
            if (shouldRun) { if (!osuPoll.Enabled) osuPoll.Start(); }
            else { if (osuPoll.Enabled) osuPoll.Stop(); }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Pinned stays. So does the osu! tab, so Explorer drag-and-drop and render monitoring work cleanly
            if (!app.S.KeepOnTop && !SuppressHide && !windowDragging && !rowDragActive && activePage != NavPage.Osu && !OsuEngine.IsBusy)
                Dismiss();
        }

        void Dismiss()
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
        void PinButton(Graphics g, Rectangle r)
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
        Rectangle HeaderSlot(int fromRight) => new Rectangle(W - Pad - S(32) - fromRight * S(36), S(12), S(32), S(32));

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (activePage == NavPage.Settings) SwitchPage(NavPage.Downloads);
                else Dismiss();
            }
            else if (e.Control && !e.Alt && ZoomKey(e.KeyCode) is int dir)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (dir == 0) SetZoom(100); else StepZoom(dir);
            }
            base.OnKeyDown(e);
        }

        void Submit(bool openWhenDone)
        {
            var urls = Fmt.AnyUrls(url.Text);
            if (urls.Count == 0) urls = Fmt.OnlyUrls(App.ReadClipboard());
            bool videos = urls.Count == 0 || urls.Any(u => OsuLink.Parse(u).Kind == OsuKind.None);   // the GIF range doesn't matter to osu!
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

        // ------------------------------------------------------------ osu! actions
        OsuSource ActiveOsuSource() => OsuPaths.ParseSource(app.S.OsuSource, OsuPaths.DefaultSource(app.S.OsuStableDir, app.S.OsuLazerDir));

        void ScanLatestReplay() => ScanReplays(fromPoll: false);

        void PollLatestReplay()
        {
            if (!app.S.OsuMode || !Visible || !OsuRenderView || OsuEngine.IsBusy || osuUploading || osuInstalling) return;
            ScanReplays(fromPoll: true);
        }

        internal bool EvaluateAutoRefreshChange(string newestPath, DateTime newestWriteUtc, bool fromPoll)
        {
            if (!fromPoll)
            {
                lastSeenAutoPath = newestPath;
                lastSeenAutoWriteUtc = newestWriteUtc;
                manualReplaySelected = false;
                return newestPath != null;
            }
            if (string.IsNullOrEmpty(newestPath)) return false;

            bool changed = !string.Equals(newestPath, lastSeenAutoPath, StringComparison.OrdinalIgnoreCase)
                || newestWriteUtc != lastSeenAutoWriteUtc;
            if (!changed) return false;

            if (manualReplaySelected && newestWriteUtc <= lastSeenAutoWriteUtc)
                return false;

            lastSeenAutoPath = newestPath;
            lastSeenAutoWriteUtc = newestWriteUtc;
            manualReplaySelected = false;
            return true;
        }

        void CaptureAutoBaseline(string stableRoot, string lazerRoot)
        {
            try
            {
                string newest = OsuPaths.FindNewestReplay(ActiveOsuSource(), stableRoot, lazerRoot, out _);
                if (!string.IsNullOrEmpty(newest) && File.Exists(newest))
                {
                    DateTime wt = File.GetLastWriteTimeUtc(newest);
                    if (lastSeenAutoPath == null || wt > lastSeenAutoWriteUtc)
                    {
                        lastSeenAutoPath = newest;
                        lastSeenAutoWriteUtc = wt;
                    }
                }
            }
            catch { }
        }

        void ScanReplays(bool fromPoll)
        {
            osuScannedOnce = true;
            if (!fromPoll) osuReplayError = null;
            try
            {
                string stableRoot = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                if (!fromPoll) cachedSkins = OsuPaths.ListSkins(stableRoot, OsuEngine.CachedSkinsDir, lazerRoot);
                var src = ActiveOsuSource();
                string newest = OsuPaths.FindNewestReplay(src, stableRoot, lazerRoot, out var from);
                DateTime wt = !string.IsNullOrEmpty(newest) && File.Exists(newest) ? File.GetLastWriteTimeUtc(newest) : DateTime.MinValue;

                if (!EvaluateAutoRefreshChange(newest, wt, fromPoll))
                {
                    if (!fromPoll && newest == null) { loadedReplay = null; Invalidate(); }
                    return;
                }
                if (fromPoll) cachedSkins = OsuPaths.ListSkins(stableRoot, OsuEngine.CachedSkinsDir, lazerRoot);
                LoadReplayFile(newest, from, isManual: false);
            }
            catch (Exception ex)
            {
                if (!fromPoll)
                {
                    Log.Crash(ex);
                    loadedReplay = null;
                    osuReplayError = "Scan failed: " + ex.Message;
                    Invalidate();
                }
            }
        }

        void LoadReplayFile(string path, OsuSource? sourceHint, bool isManual = false)
        {
            if (OsuReplay.TryParse(path, out var rep, out var err))
            {
                rep.SourceHint = sourceHint;
                loadedReplay = rep;
                osuReplayError = null;
                osuOutputPath = null;
                osuUploadedUrl = null;
                osuCopiedWhat = null;
                osuIsError = false;
                osuStatus = "";
                if (isManual)
                {
                    manualReplaySelected = true;
                    CaptureAutoBaseline(OsuPaths.DetectStableRoot(app.S.OsuStableDir), OsuPaths.DetectLazerRoot(app.S.OsuLazerDir));
                }
                else
                {
                    manualReplaySelected = false;
                }
            }
            else
            {
                loadedReplay = null;
                osuReplayError = err;
            }
            Invalidate();
        }

        void BrowseReplay()
        {
            try
            {
                string stable = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string lazer = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                string init = Directory.Exists(OsuPaths.StableReplaysDir(stable) ?? "") ? OsuPaths.StableReplaysDir(stable)
                    : Directory.Exists(OsuPaths.LazerExportsDir(lazer) ?? "") ? OsuPaths.LazerExportsDir(lazer)
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                using (var d = new OpenFileDialog { Title = "Pick an osu! replay (.osr)", Filter = "osu! replay (*.osr)|*.osr", InitialDirectory = init, CheckFileExists = true })
                {
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK) LoadReplayFile(d.FileName, null, isManual: true);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void PickOsuFolderOverride() => PickOsuFolderOverride(null);

        void PickOsuFolderOverride(string description)
        {
            try
            {
                var src = ActiveOsuSource();
                bool pickLazer = src == OsuSource.Lazer;
                string current = pickLazer
                    ? (OsuPaths.DetectLazerRoot(app.S.OsuLazerDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
                    : (OsuPaths.DetectStableRoot(app.S.OsuStableDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
                using (var d = new FolderBrowserDialog
                {
                    Description = description ?? (pickLazer
                        ? "Pick your osu! folder (Songs / Skins) or osu!lazer exports folder"
                        : "Pick your osu! folder (contains Replays, Songs, Skins)"),
                    SelectedPath = current,
                    ShowNewFolderButton = false
                })
                {
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK)
                    {
                        string sel = d.SelectedPath;
                        bool looksLazer = (Directory.Exists(Path.Combine(sel, "exports"))
                            || File.Exists(Path.Combine(sel, "client.realm"))
                            || Directory.Exists(Path.Combine(sel, "files")))
                            && !Directory.Exists(Path.Combine(sel, "Songs"))
                            && !Path.GetFileName(sel.TrimEnd('\\', '/')).Equals("Songs", StringComparison.OrdinalIgnoreCase);
                        if (OsuInstalls.IsLazerDir(sel) || OsuInstalls.IsLazerDir(Path.Combine(sel, "current"))) app.S.OsuLazerApp = sel;
                        else if (looksLazer) app.S.OsuLazerDir = sel;
                        else app.S.OsuStableDir = sel;
                        app.S.Save();
                        if (OsuDownloadView) RefreshInstalls();
                        else ScanLatestReplay();
                    }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        static readonly string[] OsuTargetKeys = { "auto", "lazer", "stable", "both" };
        static readonly string[] OsuTargetLabels = { "Auto", "Lazer", "Stable", "Both" };

        void ShowTargetDropdown(Rectangle anchor)
        {
            SuppressHide = true;
            var pop = new DropdownPopup(OsuTargetLabels.ToList(), Math.Max(0, Array.IndexOf(OsuTargetKeys, app.S.OsuTarget)), Math.Max(anchor.Width, S(124)),
                PointToScreen(new Point(anchor.X, anchor.Bottom + S(4))), s,
                idx => { app.S.OsuTarget = OsuTargetKeys[idx]; app.S.Save(); Invalidate(); },
                () => { SuppressHide = false; if (Visible) Activate(); });
            pop.Show(this);
        }

        void ShowSourceDropdown(Rectangle anchor)
        {
            var opts = new List<string> { "Stable", "Lazer", "Both" };
            var cur = ActiveOsuSource();
            int sel = cur == OsuSource.Lazer ? 1 : cur == OsuSource.Both ? 2 : 0;
            SuppressHide = true;
            var pop = new DropdownPopup(opts, sel, Math.Max(anchor.Width, S(124)), PointToScreen(new Point(anchor.X, anchor.Bottom + S(4))), s,
                idx =>
                {
                    var next = idx == 1 ? OsuSource.Lazer : idx == 2 ? OsuSource.Both : OsuSource.Stable;
                    app.S.OsuSource = OsuPaths.SourceKey(next);
                    app.S.Save();
                    ScanLatestReplay();
                },
                () => { SuppressHide = false; if (Visible) Activate(); });
            pop.Show(this);
        }

        void ShowSkinDropdown(Rectangle anchor)
        {
            string stableRoot = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
            string lazerRoot = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
            SyncMadeDir();
            var menuItems = OsuPaths.BuildSkinMenuItems(stableRoot, OsuEngine.CachedSkinsDir, lazerRoot);
            if (menuItems.Count == 0)
                menuItems.Add(new SkinMenuItem { Name = "Default" });
            cachedSkins = menuItems.Where(m => !m.NeedsInstall).Select(m => m.Name).ToList();

            if (!menuItems.Any(m => m.Name.Equals(app.S.OsuSkin, StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(app.S.OsuSkin))
            {
                menuItems.Add(new SkinMenuItem { Name = app.S.OsuSkin, Curated = OsuPaths.FindCuratedSkin(app.S.OsuSkin) });
            }

            int sel = menuItems.FindIndex(x => x.Name.Equals(app.S.OsuSkin, StringComparison.OrdinalIgnoreCase));
            if (sel < 0) sel = 0;

            var popItems = menuItems.Select(m => new DropdownItem(m.Name, m.NeedsInstall ? "Install" : null, m.SeparatorBefore)).ToList();
            SuppressHide = true;
            var pop = new DropdownPopup(popItems, sel, Math.Max(anchor.Width, S(252)), PointToScreen(new Point(anchor.X, anchor.Bottom + S(4))), s,
                idx =>
                {
                    var chosen = menuItems[idx];
                    app.S.OsuSkin = chosen.Name;
                    app.S.Save();
                    if (chosen.NeedsInstall && chosen.Curated != null)
                        InstallCuratedSkinUiAsync(chosen.Curated);
                    else
                        EnsurePickedSkinExtractedAsync(chosen.Name);
                    Invalidate();
                },
                () => { SuppressHide = false; if (Visible) Activate(); });
            pop.Show(this);
        }

        async void EnsurePickedSkinExtractedAsync(string skinName)
        {
            try
            {
                string stableRoot = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                await Task.Run(() => OsuPaths.EnsureSkinExtracted(skinName, stableRoot, OsuEngine.CachedSkinsDir, lazerRoot));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async void InstallCuratedSkinUiAsync(CuratedSkin curated)
        {
            if (curated == null || OsuEngine.IsBusy || osuUploading || osuInstalling) return;
            osuCts?.Dispose();
            osuCts = new CancellationTokenSource();
            osuInstalling = true;
            osuIsError = false;
            osuStatus = "Installing skin " + curated.Name + "…";
            osuProgress = -1;
            SyncOsuPoll();
            Invalidate();
            try
            {
                string installed = await OsuEngine.InstallCuratedSkinAsync(curated, OsuEngine.CachedSkinsDir, (msg, p) =>
                {
                    if (IsDisposed) return;
                    Action apply = () => { osuStatus = msg; osuProgress = p; Invalidate(); };
                    if (IsHandleCreated) BeginInvoke(apply);
                    else apply();
                }, osuCts.Token);

                string stableRoot = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                cachedSkins = OsuPaths.ListSkins(stableRoot, OsuEngine.CachedSkinsDir, lazerRoot);
                app.S.OsuSkin = installed;
                app.S.Save();
                osuStatus = "Installed skin " + installed;
                osuProgress = 1;
            }
            catch (OperationCanceledException)
            {
                osuStatus = "Skin install canceled";
                osuProgress = -1;
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                osuIsError = true;
                osuStatus = "Couldn't install skin: " + ex.Message;
                osuProgress = -1;
            }
            finally
            {
                osuInstalling = false;
                SyncOsuPoll();
                Invalidate();
            }
        }

        void BrowseSkinOsk()
        {
            try
            {
                string stable = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string init = Directory.Exists(OsuPaths.StableSkinsDir(stable) ?? "") ? OsuPaths.StableSkinsDir(stable)
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                using (var d = new OpenFileDialog { Title = "Import an osu! skin (.osk)", Filter = "osu! skin (*.osk)|*.osk", InitialDirectory = init, CheckFileExists = true })
                {
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK) ImportOskSkinAsync(d.FileName);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async void ImportOskSkinAsync(string oskPath)
        {
            if (string.IsNullOrEmpty(oskPath) || !File.Exists(oskPath)) return;
            osuIsError = false;
            osuStatus = "Importing skin…";
            Invalidate();
            try
            {
                string importedName = await Task.Run(() => OsuPaths.ImportOskSkin(oskPath, OsuEngine.CachedSkinsDir));
                string stableRoot = OsuPaths.DetectStableRoot(app.S.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                cachedSkins = OsuPaths.ListSkins(stableRoot, OsuEngine.CachedSkinsDir, lazerRoot);
                app.S.OsuSkin = importedName;
                app.S.Save();
                osuStatus = "Imported skin " + importedName;
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                osuIsError = true;
                osuStatus = "Couldn't import skin: " + ex.Message;
            }
            Invalidate();
        }

        async void SetupDanserOnly()
        {
            if (OsuEngine.IsBusy) return;
            osuCts?.Dispose();
            osuCts = new CancellationTokenSource();
            osuIsError = false;
            osuOutputPath = null;
            osuStatus = "Preparing danser-go…";
            osuProgress = -1;
            Invalidate();
            try
            {
                await OsuEngine.EnsureDanserAsync((msg, p) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() => { osuStatus = msg; osuProgress = p; app.OsuProgress = p; Invalidate(); }));
                }, osuCts.Token);
                osuStatus = "danser-go is ready";
                osuProgress = 1;
            }
            catch (OperationCanceledException) { osuStatus = "Setup canceled"; }
            catch (Exception ex) { Log.Crash(ex); osuIsError = true; osuStatus = ex.Message; }
            finally { app.OsuProgress = -1; app.UpdateTray(true); Invalidate(); }
        }

        async void StartOsuRender(OsuRenderAction action)
        {
            if (OsuEngine.IsBusy || osuUploading || loadedReplay == null || !loadedReplay.IsStandard) return;
            osuCts?.Dispose();
            osuCts = new CancellationTokenSource();
            SyncMadeDir();
            osuOpenWhenDone = ShouldOpenAfterRender(action);
            osuUploading = false;
            osuIsError = false;
            osuOutputPath = null;
            osuUploadedUrl = null;
            osuCopiedWhat = null;
            osuCopiedUntil = DateTime.MinValue;
            osuStatus = "Rendering…";
            osuProgress = -1;
            SyncOsuPoll();
            app.OsuProgress = -1;
            app.UpdateTray(true);
            Invalidate();
            try
            {
                string outFile = await OsuEngine.RenderAsync(loadedReplay, app.S, (msg, p) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)(() =>
                    {
                        osuStatus = msg;
                        osuProgress = p;
                        app.OsuProgress = p;
                        app.UpdateTray();
                        Invalidate();
                    }));
                }, osuCts);

                osuOutputPath = outFile;

                if (action == OsuRenderAction.AsLink)
                {
                    osuUploading = true;
                    osuStatus = "Uploading…";
                    osuProgress = 0;
                    app.OsuProgress = 0;
                    app.UpdateTray(true);
                    Invalidate();

                    string link = await OsuEngine.UploadVideoAsync(outFile, (msg, p) =>
                    {
                        if (IsDisposed) return;
                        BeginInvoke((Action)(() =>
                        {
                            osuStatus = msg;
                            osuProgress = p;
                            app.OsuProgress = p;
                            app.UpdateTray();
                            Invalidate();
                        }));
                    }, osuCts.Token);

                    osuUploading = false;
                    osuUploadedUrl = link;
                    bool copied = app.CopyTextToClipboard(link);
                    osuStatus = copied ? "Link copied · " + link : "Uploaded · " + link;
                    osuProgress = 1;
                    app.OsuProgress = -1;
                    if (copied) { osuCopiedWhat = "link"; osuCopiedUntil = DateTime.Now.AddSeconds(3); }
                    app.NotifyOsuDone(true, Path.GetFileName(outFile), outFile, false);
                }
                else
                {
                    bool shouldOpen = osuOpenWhenDone;
                    osuOpenWhenDone = false;
                    osuStatus = "Saved " + Path.GetFileName(outFile);
                    osuProgress = 1;
                    app.OsuProgress = -1;
                    app.NotifyOsuDone(true, Path.GetFileName(outFile), outFile, shouldOpen);
                    if (shouldOpen) app.OpenFile(outFile);
                }
            }
            catch (OperationCanceledException)
            {
                osuOpenWhenDone = false;
                osuUploading = false;
                osuStatus = "Render canceled";
                osuIsError = false;
                osuProgress = -1;
                app.OsuProgress = -1;
                app.UpdateTray(true);
            }
            catch (Exception ex)
            {
                osuOpenWhenDone = false;
                osuUploading = false;
                Log.Crash(ex);
                osuIsError = true;
                osuStatus = ex.Message;
                osuProgress = -1;
                app.OsuProgress = -1;
                app.NotifyOsuDone(false, loadedReplay.DisplayMap, ex.Message);
            }
            SyncOsuPoll();
            Invalidate();
        }

        async void StartCopyOrUploadLink()
        {
            if (OsuEngine.IsBusy || osuUploading || string.IsNullOrEmpty(osuOutputPath) || !File.Exists(osuOutputPath)) return;
            if (!string.IsNullOrEmpty(osuUploadedUrl))
            {
                if (app.CopyTextToClipboard(osuUploadedUrl))
                {
                    osuCopiedWhat = "link";
                    osuCopiedUntil = DateTime.Now.AddSeconds(2);
                    osuStatus = "Link copied · " + osuUploadedUrl;
                    Invalidate();
                }
                return;
            }

            osuCts?.Dispose();
            osuCts = new CancellationTokenSource();
            try
            {
                await CopyOrUploadLinkAsync(null, text => app.CopyTextToClipboard(text), osuCts.Token, marshalUi: true);
            }
            catch { }
        }

        internal async Task<string> CopyOrUploadLinkAsync(
            HttpMessageHandler httpHandler,
            Func<string, bool> copyToClipboard,
            CancellationToken ct,
            bool marshalUi = false,
            Func<string, string, CancellationToken, Task<string>> compressForUpload = null)
        {
            if (string.IsNullOrEmpty(osuOutputPath) || !File.Exists(osuOutputPath))
                return null;

            if (!string.IsNullOrEmpty(osuUploadedUrl))
            {
                if (copyToClipboard?.Invoke(osuUploadedUrl) == true)
                {
                    osuCopiedWhat = "link";
                    osuCopiedUntil = DateTime.Now.AddSeconds(2);
                    osuStatus = "Link copied · " + osuUploadedUrl;
                    Invalidate();
                }
                return osuUploadedUrl;
            }

            osuUploading = true;
            osuIsError = false;
            osuStatus = "Uploading…";
            osuProgress = 0;
            SyncOsuPoll();
            app.OsuProgress = 0;
            app.UpdateTray(true);
            Invalidate();

            try
            {
                string link = await OsuEngine.UploadVideoAsync(osuOutputPath, (msg, p) =>
                {
                    if (IsDisposed) return;
                    Action apply = () =>
                    {
                        osuStatus = msg;
                        osuProgress = p;
                        app.OsuProgress = p;
                        app.UpdateTray();
                        Invalidate();
                    };
                    if (marshalUi && IsHandleCreated) BeginInvoke(apply);
                    else apply();
                }, ct, httpHandler, compressForUpload);

                osuUploading = false;
                osuUploadedUrl = link;
                bool copied = copyToClipboard != null && copyToClipboard(link);
                osuStatus = copied ? "Link copied · " + link : "Uploaded · " + link;
                osuProgress = 1;
                app.OsuProgress = -1;
                if (copied) { osuCopiedWhat = "link"; osuCopiedUntil = DateTime.Now.AddSeconds(3); }
                app.UpdateTray(true);
                SyncOsuPoll();
                Invalidate();
                return link;
            }
            catch (OperationCanceledException)
            {
                osuUploading = false;
                osuStatus = "Saved " + Path.GetFileName(osuOutputPath);
                osuIsError = false;
                osuProgress = 1;
                app.OsuProgress = -1;
                app.UpdateTray(true);
                SyncOsuPoll();
                Invalidate();
                throw;
            }
            catch (Exception ex)
            {
                osuUploading = false;
                Log.Crash(ex);
                osuIsError = true;
                osuStatus = ex.Message;
                osuProgress = -1;
                app.OsuProgress = -1;
                app.UpdateTray(true);
                SyncOsuPoll();
                Invalidate();
                throw;
            }
        }

        void CancelOsuWork()
        {
            osuOpenWhenDone = false;
            try { osuCts?.Cancel(); } catch { }
            OsuEngine.CancelAndCleanup();
            osuStatus = osuUploading ? "Canceling upload…" : osuInstalling ? "Canceling install…" : "Canceling…";
            Invalidate();
        }

        // ------------------------------------------------------------ painting helpers
        void AddHit(Rectangle r, string key, Action click, Action<Point> right = null, string tipText = null) =>
            hits.Add(new Hit { R = r, Key = key, Click = click, Right = right, Tip = tipText });

        Hit FindHit(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i];
            return null;
        }

        const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags LClip = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags LPath = (L & ~TextFormatFlags.EndEllipsis) | TextFormatFlags.PathEllipsis;
        const TextFormatFlags LWrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
        const TextFormatFlags Measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        void IconButton(Graphics g, string glyph, Rectangle r, string key, Action click, Font f = null, Color? color = null, string tipText = null)
        {
            float t = click != null ? HotT(key) : 0f;
            if (click != null && hover == key && pressed == key) Theme.Tile(g, r, Theme.Selected, S(7), s);
            else Theme.TileFaded(g, r, Theme.CardHover, S(7), s, t);
            Icons.Glyph(g, glyph, f ?? fIcon, r, color ?? Theme.Mix(Theme.Sub, Theme.Text, t));
            if (click != null) AddHit(r, key, click, null, tipText);
        }

        void Button(Graphics g, Rectangle r, string text, string glyph, string key, Action click, bool primary, bool enabled = true, bool compact = false, bool inCard = false, string tipText = null)
        {
            bool hot = enabled && hover == key, down = hot && pressed == key;
            float t = enabled ? HotT(key) : 0f;
            Color fg = !enabled ? Theme.Dim : primary ? Theme.OnAccent : Theme.Text;
            if (!enabled) Theme.Fill(g, r, Theme.CardSoft, S(9));
            else if (primary)
            {
                // the juice: the accent as a lit gradient, glowing a little when the pointer is on it
                if (!down && t > 0.01f) Theme.Halo(g, r, S(9), Theme.Accent, S(5), (int)(80 * t));
                Theme.AccentFill(g, r, S(9), down ? -0.6 : t);
            }
            else
            {
                // glass: one step brighter inside a card, so it still reads as a button there
                Color rest = inCard ? Theme.CardHi : Theme.Card;
                Theme.Tile(g, r, down ? Theme.Glass(Theme.CardHover) : Theme.Between(rest, Theme.Selected, t), S(9), s);
            }
            var tf = compact ? fSmall : fBold;
            bool hasText = !string.IsNullOrEmpty(text);
            int tw = hasText ? TextRenderer.MeasureText(g, text, tf, Size.Empty, Measure).Width : 0;
            int iconW = S(15);
            int iconGap = hasText ? (compact || r.Width < S(130) ? S(5) : S(7)) : 0;
            int iw = glyph == null ? 0 : iconW + iconGap;
            int x = r.X + Math.Max(S(6), (r.Width - tw - iw) / 2);
            if (glyph != null) Icons.Glyph(g, glyph, fIconSmall, new Rectangle(x, r.Y, iconW, r.Height), fg);
            if (hasText) Centre.Text(g, text, tf, new Rectangle(x + iw, r.Y, Math.Min(tw + S(2), Math.Max(1, r.Right - S(6) - x - iw)), r.Height), fg, L);
            if (enabled) AddHit(r, key, click, null, tipText);
        }

        void Segmented(Graphics g, Rectangle r, string[] labels, int selected, string key, Action<int> pick, float[] weights = null, bool inCard = false)
        {
            Theme.Well(g, r, S(9), s);     // a sunken groove; the chosen option is a lit glass pill inside it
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
                if (i == selected) Theme.Tile(g, inner, Theme.Selected, S(6), s);
                else Theme.Fill(g, inner, Theme.Faded(Theme.CardHover, HotT(k)), S(6));
                Centre.Text(g, labels[i], i == selected ? fBold : fBody, cell, i == selected ? Theme.Text : Theme.Sub, C);
                int idx = i;
                AddHit(cell, k, () => pick(idx));
            }
        }

        void Switch(Graphics g, Rectangle pill, bool on, bool hot) => Switch(g, pill, on, hot ? 1f : 0f);

        void Switch(Graphics g, Rectangle pill, bool on, float hotT)
        {
            // a sunken track that fills with the accent when on; the knob is a small lit bead
            if (on) Theme.AccentFill(g, pill, pill.Height / 2f, hotT);
            else Theme.Well(g, pill, pill.Height / 2f, s);
            float d = S(14);
            float kx = on ? pill.Right - S(3) - d : pill.X + S(3);
            var knob = new RectangleF(kx, pill.Y + (pill.Height - d) / 2f, d, d);
            using (var sh = new SolidBrush(Color.FromArgb(Theme.IsLight ? 40 : 70, 0, 0, 0)))
                g.FillEllipse(sh, knob.X, knob.Y + Math.Max(1, s), d, d);
            Color kc = on ? Color.White : Theme.Mix(Theme.Mix(Theme.Sub, Theme.Text, 0.3f), Theme.Text, hotT);
            if (Theme.IsLight && !on) kc = Color.White;
            using (var b = new SolidBrush(kc)) g.FillEllipse(b, knob);
            if (Theme.IsLight && !on) using (var pen = new Pen(Color.FromArgb(46, 0, 0, 0), Math.Max(1, s))) g.DrawEllipse(pen, knob);
        }

        void DropdownChip(Graphics g, Rectangle r, string label, string key, Action<Rectangle> open)
        {
            Theme.Tile(g, r, Theme.Between(Theme.CardHi, Theme.Selected, HotT(key)), S(8), s);
            Centre.Text(g, label, fSmall, new Rectangle(r.X + S(10), r.Y, r.Width - S(28), r.Height), Theme.Text, L);
            Icons.Glyph(g, GChevron, fIconSmall, new Rectangle(r.Right - S(22), r.Y, S(18), r.Height), Theme.Sub);
            AddHit(r, key, () => open(r));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                PaintFrame(e.Graphics, e.ClipRectangle);
                PaintPageFade(e.Graphics);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the whole panel: page picture, side menu, then the page itself (also drawn off screen for the page fade)
        void PaintFrame(Graphics g, Rectangle clip)
        {
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Theme.Crisp(g);
            Theme.Canvas(g, new Size(Width, Height), clip);   // borderless: the window is all client area
            hits.Clear();

            PaintNav(g);

            if (activePage == NavPage.Downloads) PaintDownloads(g);
            else if (activePage == NavPage.Osu) PaintOsu(g);
            else PaintSettings(g);
        }

        internal static bool TopHeaderShowsFolderButton(bool osuMode) => !osuMode;

        internal static void GetContextFolderMeta(NavPage page, Settings st, out string folderPath, out string expandedLabel, out string tooltip)
        {
            if (page == NavPage.Osu)
            {
                folderPath = OsuPaths.OsuOutputDir(st?.Folder);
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
            if (!app.S.OsuMode) return;
            int navW = NavW;
            float span = Math.Max(1f, ExpandedNavW - CollapsedNavW);
            float reveal = Math.Max(0f, Math.Min(1f, (navW - CollapsedNavW) / span));
            float textT = Math.Max(0f, Math.Min(1f, (reveal - 0.12f) / 0.88f));

            // the rail is a darker shade of the same glass, with a fine light line where it meets the page
            using (var b = new SolidBrush(Theme.P.NavShade)) g.FillRectangle(b, 0, 0, navW, Height);
            using (var p = new Pen(Theme.Hairline, Math.Max(1, s))) g.DrawLine(p, navW - 1, 0, navW - 1, Height);

            var navClip = new Rectangle(0, 0, Math.Max(1, navW - S(2)), Height);
            var navGs = g.Save();
            g.SetClip(navClip);

            // Top toggle: clean inner Pour glyph (no coloured squircle tile), matches nav pill hover/press
            int slotW = NavSlotW, slotX = NavSlotX;
            var topR = new Rectangle(slotX, S(10), Math.Max(slotW, navW - 2 * slotX), S(38));
            bool topHot = hover == "navtoggle", topDown = topHot && pressed == "navtoggle";
            if (topDown) Theme.Fill(g, topR, Theme.Selected, S(7));
            else Theme.Fill(g, topR, Theme.Faded(Theme.CardHover, HotT("navtoggle")), S(7));

            var glyphR = new RectangleF(slotX + (slotW - S(20)) / 2f, S(10) + (S(38) - S(21)) / 2f, S(20), S(21));
            Color glyphColor = Theme.IsLight ? Theme.Text : Color.White;
            Theme.DrawDripper(g, glyphR, glyphColor, null);

            if (textT > 0.02f)
            {
                Color brandFg = Theme.Mix(Theme.Nav, Theme.Text, textT);
                Centre.Text(g, "Pour", fLogo, new Rectangle(S(49), S(10), Math.Max(1, navW - S(56)), S(38)), brandFg, LClip);
            }
            AddHit(topR, "navtoggle", ToggleSidebar, null, app.S.NavExpanded ? "Collapse sidebar" : "Expand sidebar");

            var navItems = new List<Tuple<NavPage, string, string>>
            {
                Tuple.Create(NavPage.Downloads, "Downloads", GDownload),
                Tuple.Create(NavPage.Osu, "osu!", GGame),
                Tuple.Create(NavPage.Settings, "Settings", GSettings)
            };

            // the chosen page's lit pill and accent bar: one shape that slides from row to row when you switch pages
            float selPos = NavHighlightPos;
            var sel = new Rectangle(slotX, NavRowTop + (int)Math.Round(selPos * NavRowStep), Math.Max(slotW, navW - 2 * slotX), NavRowH);
            Theme.Tile(g, sel, Theme.CardHi, S(7), s);
            var selBar = new Rectangle(sel.X, sel.Y + S(9), S(3), sel.Height - S(18));
            Theme.Halo(g, selBar, S(1.5f), Theme.Accent, S(4), 90);
            Theme.AccentFill(g, selBar, S(1.5f));

            for (int i = 0; i < navItems.Count; i++)
            {
                var item = navItems[i];
                var r = new Rectangle(slotX, NavRowTop + i * NavRowStep, Math.Max(slotW, navW - 2 * slotX), NavRowH);
                bool active = activePage == item.Item1;
                string key = "nav:" + item.Item1;
                bool hot = hover == key, down = hot && pressed == key;
                float near = Math.Max(0f, 1f - Math.Abs(selPos - i));   // 1 where the highlight sits, 0 a row away
                if (!active && down) Theme.Fill(g, r, Theme.Selected, S(7));
                else if (!active) Theme.Fill(g, r, Theme.Faded(Theme.CardHover, HotT(key) * (1f - near)), S(7));
                Color nc = Theme.Mix(Theme.Mix(Theme.Sub, Theme.Text, HotT(key) * 0.6f), Theme.Text, near);
                Icons.Glyph(g, item.Item3, fNavIcon, new Rectangle(slotX, r.Y, slotW, r.Height), nc);
                if (textT > 0.02f)
                {
                    Color labelFg = Theme.Mix(Theme.Nav, nc, textT);
                    Centre.Text(g, item.Item2, fNav, new Rectangle(S(49), r.Y, Math.Max(1, navW - S(56)), r.Height), labelFg, LClip);
                }
                var target = item.Item1;
                AddHit(r, key, () => SwitchPage(target), null, !app.S.NavExpanded && !navAnimating ? item.Item2 : null);
            }

            // Bottom: Context-aware folder button (Downloads -> Poured videos, osu! -> Poured videos\osu)
            GetContextFolderMeta(activePage, app.S, out _, out string folderLabel, out string folderTip);
            var fr = new Rectangle(slotX, Height - S(10) - NavRowH, Math.Max(slotW, navW - 2 * slotX), NavRowH);
            bool fHot = hover == "navfolder", fDown = fHot && pressed == "navfolder";
            float fT = HotT("navfolder");
            if (fDown) Theme.Fill(g, fr, Theme.Selected, S(7));
            else Theme.Fill(g, fr, Theme.Faded(Theme.CardHover, fT), S(7));
            Color fc = Theme.Mix(Theme.Sub, Theme.Text, fT);
            Icons.Glyph(g, GFolder, fNavIcon, new Rectangle(slotX, fr.Y, slotW, fr.Height), fc);
            if (textT > 0.02f)
            {
                Color folderFg = Theme.Mix(Theme.Nav, fc, textT);
                Centre.Text(g, folderLabel, fSmall, new Rectangle(S(49), fr.Y, Math.Max(1, navW - S(56)), fr.Height), folderFg, LClip);
            }
            AddHit(fr, "navfolder", () => { if (activePage == NavPage.Osu) app.OpenOsuFolder(); else app.OpenFolder(); }, null,
                !app.S.NavExpanded && !navAnimating ? folderTip : null);

            g.Restore(navGs);
        }

        // ------------------------------------------------------------ Downloads page
        void PaintDownloads(Graphics g)
        {
            if (!TopHeaderShowsFolderButton(app.S.OsuMode))
            {
                Centre.Text(g, "Downloads", fTitle, new Rectangle(CX, S(12), S(200), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(1));
                IconButton(g, GCancel, HeaderSlot(0), "hide", Dismiss, fIconSmall, tipText: "Hide");
            }
            else
            {
                Theme.DrawLogo(g, new RectangleF(CX, S(14), S(28), S(28)));
                Centre.Text(g, "Pour", fTitle, new Rectangle(CX + S(38), S(12), S(120), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(2));
                IconButton(g, GFolder, new Rectangle(W - Pad - S(68), S(12), S(32), S(32)), "folder", app.OpenFolder, tipText: "Open Poured videos folder");
                IconButton(g, GSettings, new Rectangle(W - Pad - S(32), S(12), S(32), S(32)), "settings", ShowSettings, tipText: "Settings");
            }

            // link field
            var uf = UrlField;
            Theme.FieldBox(g, uf, S(9), s, url.Focused, urlError);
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
                    Theme.FieldBox(g, f, S(9), s, (i == 0 ? clipFrom : clipTo).Focused, clipError);
                    Centre.Text(g, i == 0 ? "From" : "To", fSmall, new Rectangle(f.X + S(10), f.Y, S(34), f.Height), Theme.Sub, L);
                }
            }
            else if (st.Mp3)
            {
                Theme.Tile(g, qr, Theme.Card, S(9), s);
                Centre.Text(g, st.EmbedExtras ? "Best audio, with cover" : "Best audio quality", fBody, qr, Theme.Sub, C);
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
            Centre.Text(g, "Whole playlist", fBody, new Rectangle(CX + S(46), tr.Y, S(124), tr.Height), st.Gif ? Theme.Dim : plHot || plOn ? Theme.Text : Theme.Sub, L);
            if (!st.Gif) AddHit(tr, "pl", () => { st.Playlist = !st.Playlist; st.Save(); Invalidate(); });

            if (app.Dl.Jobs.Any(j => j.Finished))
            {
                var cr = new Rectangle(W - Pad - S(110), tr.Y, S(110), tr.Height);
                Centre.Text(g, "Clear finished", fSmall, cr, hover == "clear" ? Theme.Text : Theme.Sub, R);
                AddHit(cr, "clear", () => { app.Dl.ClearFinished(); ScrollTo(0); });
            }

            using (var p = new Pen(Theme.Hairline, Math.Max(1, s))) g.DrawLine(p, CX, S(234), W - Pad, S(234));

            // list
            var jobs = app.Dl.Jobs;
            if (jobs.Count == 0)
            {
                var er = new Rectangle(CX, ListTop, CW, ListH);
                Centre.Text(g, "Nothing pouring yet", fBold, new Rectangle(er.X, er.Y + S(20), er.Width, S(24)), Theme.Sub, C);
                Centre.Text(g, "Copy a link, drop one here, or press Ctrl+Alt+D", fSmall, new Rectangle(er.X, er.Y + S(46), er.Width, S(20)), Theme.Dim, C);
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
            else Centre.Text(g, status, fSmall, fr, footColor, LPath);
            if (app.StatusIsError) AddHit(fr, "status", app.RetrySetup);
        }

        // ------------------------------------------------------------ osu! page (Stage 1 + Stage 2 o!rdr card)
        void DrawSlider(Graphics g, Rectangle row, string label, int value, string key, Action<int> setVal)
        {
            Centre.Text(g, label, fBody, new Rectangle(row.X + S(14), row.Y, S(86), row.Height), Theme.Text, L);
            Centre.Text(g, value + "%", fSmall, new Rectangle(row.Right - S(48), row.Y, S(36), row.Height), Theme.Sub, R);

            var hitR = new Rectangle(row.X + S(104), row.Y + S(6), row.Width - S(156), row.Height - S(12));
            int ty = hitR.Y + hitR.Height / 2 - S(2);
            var track = new Rectangle(hitR.X + S(6), ty, hitR.Width - S(12), S(4));
            Theme.Well(g, track, S(2), s);

            float frac = Math.Max(0f, Math.Min(1f, value / 100f));
            int fillW = (int)Math.Round(track.Width * frac);
            if (fillW > 0) Theme.AccentFill(g, new Rectangle(track.X, track.Y, fillW, track.Height), S(2));

            bool hot = hover == key || sliderDragKey == key;
            int kr = hot ? S(7) : S(6);
            int kx = track.X + fillW;
            int ky = track.Y + track.Height / 2;
            if (hot) Theme.Halo(g, new RectangleF(kx - kr, ky - kr, kr * 2, kr * 2), kr, Theme.Accent, S(4), 80);
            using (var sh = new SolidBrush(Color.FromArgb(Theme.IsLight ? 40 : 70, 0, 0, 0)))
                g.FillEllipse(sh, kx - kr, ky - kr + Math.Max(1, s), kr * 2, kr * 2);
            Theme.AccentFill(g, new RectangleF(kx - kr, ky - kr, kr * 2, kr * 2), kr, hot ? 1 : 0);

            var h = new Hit
            {
                R = hitR,
                Key = key,
                Click = null,
                Right = null
            };
            hits.Add(h);
            // Store slider metadata on tag-like lookup
            if (key == "osudim") { dimTrack = track; dimSet = setVal; }
            else if (key == "osuvol") { volTrack = track; volSet = setVal; }
        }

        Rectangle dimTrack, volTrack;
        Action<int> dimSet, volSet;

        void OptionChip(Graphics g, Rectangle r, string text, bool on, string key, Action toggle, string tipText = null)
        {
            bool hot = hover == key;
            if (on) { Theme.Fill(g, r, Theme.AccentSoft, S(7)); Theme.Stroke(g, r, Color.FromArgb(170, Theme.Accent), S(7), Math.Max(1, s)); }
            else Theme.Tile(g, r, hot ? Theme.Selected : Theme.CardHi, S(7), s);

            int cw = S(16);
            Icons.Glyph(g, on ? GCheck : "", fIconSmall, new Rectangle(r.X + S(6), r.Y, cw, r.Height), Theme.AccentText);
            int tx = on ? r.X + S(22) : r.X + S(6);
            int tw = on ? r.Width - S(28) : r.Width - S(12);
            Centre.Text(g, text, fSmall, new Rectangle(tx, r.Y, tw, r.Height), on ? Theme.Text : Theme.Sub, on ? L : C);
            AddHit(r, key, toggle, null, tipText);
        }

        static readonly string[] OsuViews = { "download", "render", "convert", "beatsnap" };

        void PaintOsu(Graphics g)
        {
            bool bs = BsOn;     // the BeatSnap tab is only there once the add-on is installed and on
            Segmented(g, new Rectangle(CX, S(11), S(bs ? 304 : 264), S(34)),
                bs ? new[] { "Download", "Render", "Convert", "BeatSnap" } : new[] { "Download", "Render", "Convert" },
                OsuRenderView ? 1 : OsuConvertView ? 2 : OsuBeatSnapView ? 3 : 0, "osuview", i => ShowOsuView(OsuViews[i]),
                bs ? new[] { 1.13f, 0.86f, 0.93f, 1.08f } : null);      // by the length of the names
            if (OsuRenderView) IconButton(g, GRetry, HeaderSlot(2), "osurefresh", ScanLatestReplay, fIconSmall, tipText: "Refresh latest replay");
            else if (OsuConvertView) IconButton(g, GRetry, HeaderSlot(2), "cvrefresh", CvShown, fIconSmall, tipText: "Refresh skins");
            PinButton(g, HeaderSlot(1));
            IconButton(g, GCancel, HeaderSlot(0), "hide", Dismiss, fIconSmall, tipText: "Hide");
            if (OsuRenderView) PaintOsuRender(g);
            else if (OsuConvertView) PaintConvert(g);
            else if (OsuBeatSnapView) PaintBeatSnap(g);
            else PaintOsuDownload(g);
        }

        void PaintOsuDownload(Graphics g)
        {
            var st = app.S;
            var uf = UrlField;
            Theme.FieldBox(g, uf, S(9), s, osuUrl.Focused, urlError);
            IconButton(g, GPaste, new Rectangle(uf.Right - S(36), uf.Y + S(5), S(32), S(32)), "osupaste", PasteOsu, fIconSmall, tipText: "Paste link");

            Button(g, new Rectangle(CX, S(108), CW, S(40)), "Download", GDownload, "osuget", SubmitOsu, true);

            Section(g, "IMPORT", S(160));
            int rh = S(42), y = S(178);
            var card = new Rectangle(CX, y, CW, rh * 3);
            Theme.Tile(g, card, Theme.Card, S(10), s);
            using (var p = new Pen(Theme.Hairline, Math.Max(1, s)))
                for (int i = 1; i < 3; i++) g.DrawLine(p, card.X + S(14), y + i * rh, card.Right - S(14), y + i * rh);

            Centre.Text(g, "Import to", fBody, new Rectangle(card.X + S(14), y, S(120), rh), Theme.Text, L);
            SmallButton(g, new Rectangle(card.Right - S(72), y + S(7), S(58), S(28)), "Folder", "osugetpath",
                () => PickOsuFolderOverride("Pick the folder osu! or osu!lazer is installed in"));
            DropdownChip(g, new Rectangle(card.Right - S(186), y + S(7), S(108), S(28)),
                OsuTargetLabels[Math.Max(0, Array.IndexOf(OsuTargetKeys, st.OsuTarget))], "osutarget", ShowTargetDropdown);

            var vr = new Rectangle(card.X, y + rh, card.Width, rh);
            bool vHot = hover == "osuvideo";
            Centre.Text(g, "Map background video", fBody, new Rectangle(vr.X + S(14), vr.Y, S(220), vr.Height), Theme.Text, L);
            Switch(g, new Rectangle(vr.Right - S(50), vr.Y + (vr.Height - S(20)) / 2, S(36), S(20)), st.OsuMapVideo, vHot);
            AddHit(vr, "osuvideo", () => { st.OsuMapVideo = !st.OsuMapVideo; st.Save(); Invalidate(); }, null, "Off downloads maps without their video: smaller and faster");

            var lr = new Rectangle(card.X, y + rh * 2, card.Width, rh);
            Centre.Text(g, "Open lazer to import", fBody, new Rectangle(lr.X + S(14), lr.Y, S(220), lr.Height), Theme.Text, L);
            Switch(g, new Rectangle(lr.Right - S(50), lr.Y + (lr.Height - S(20)) / 2, S(36), S(20)), st.OsuLaunch, hover == "osulaunch");
            AddHit(lr, "osulaunch", () => { st.OsuLaunch = !st.OsuLaunch; st.Save(); Invalidate(); }, null, "Off: downloads wait until you open osu! yourself");

            Centre.Text(g, osuInstallsLine, fSmall, new Rectangle(CX + S(2), card.Bottom + S(5), CW - S(4), S(18)), Theme.Dim, L);

            int top = card.Bottom + S(30);
            var jobs = app.Dl.Jobs.Where(j => j.IsOsu).ToList();
            Section(g, "DOWNLOADS", top);
            if (jobs.Any(j => j.Finished))
            {
                var cr = new Rectangle(W - Pad - S(110), top - S(4), S(110), S(22));
                Centre.Text(g, "Clear finished", fSmall, cr, hover == "osuclear" ? Theme.Text : Theme.Sub, R);
                AddHit(cr, "osuclear", () => { foreach (var j in app.Dl.Jobs.Where(j => j.IsOsu && j.Finished).ToList()) app.Dl.Remove(j); });
            }
            int listTop = top + S(22);
            if (jobs.Count == 0)
                Centre.Text(g, "No osu! downloads yet", fBody, new Rectangle(CX, listTop + S(24), CW, S(24)), Theme.Dim, C);
            else
            {
                // the newest few; the whole list is on the Downloads page
                int rows = Math.Max(1, (Height - FooterH - listTop) / RowH);
                for (int i = 0; i < Math.Min(rows, jobs.Count); i++)
                    DrawRow(g, jobs[i], new Rectangle(CX - S(6), listTop + i * RowH + S(2), CW + S(12), RowH - S(4)));
            }

            Centre.Text(g, "Paste a map or skin link, or copy it and press Ctrl+Alt+D", fSmall,
                new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), Theme.Dim, L);
        }

        void PaintOsuRender(Graphics g)
        {

            // Replay preview card
            int y = S(52);
            var card = new Rectangle(CX, y, CW, S(94));
            Theme.Tile(g, card, Theme.Card, S(10), s);

            if (loadedReplay == null)
            {
                string title = !string.IsNullOrEmpty(osuReplayError) ? osuReplayError : "No .osr replay found";
                string sub = "Click Refresh, Browse, or drop an .osr file here";
                Centre.Text(g, title, fBold, new Rectangle(card.X + S(14), card.Y + S(20), card.Width - S(28), S(24)),
                    !string.IsNullOrEmpty(osuReplayError) ? Theme.Red : Theme.Sub, C);
                Centre.Text(g, sub, fSmall, new Rectangle(card.X + S(14), card.Y + S(48), card.Width - S(28), S(20)), Theme.Dim, C);
            }
            else
            {
                string srcTag = loadedReplay.SourceHint.HasValue ? OsuPaths.SourceLabel(loadedReplay.SourceHint.Value) : "File";
                int tagW = TextRenderer.MeasureText(g, srcTag, fSmall, Size.Empty, Measure).Width + S(16);
                var tagR = new Rectangle(card.Right - S(14) - tagW, card.Y + S(10), tagW, S(22));
                Theme.Fill(g, tagR, Theme.Field, S(6));
                Centre.Text(g, srcTag, fSmall, tagR, Theme.Sub, C);

                MixedText.Draw(g, loadedReplay.DisplayMap, Weight.Bold, 10f, s, new Rectangle(card.X + S(14), card.Y + S(9), card.Width - S(34) - tagW, S(24)), Theme.Text);

                if (!loadedReplay.IsStandard)
                {
                    Centre.Text(g, loadedReplay.PlayerName + "  ·  " + loadedReplay.ModeName, fBody,
                        new Rectangle(card.X + S(14), card.Y + S(36), card.Width - S(28), S(22)), Theme.Sub, L);
                    Centre.Text(g, "Only osu! standard replays are supported.", fSmall,
                        new Rectangle(card.X + S(14), card.Y + S(62), card.Width - S(28), S(22)), Theme.Red, L);
                }
                else
                {
                    string mods = loadedReplay.ModsText;
                    int modW = TextRenderer.MeasureText(g, mods, fLabel, Size.Empty, Measure).Width + S(14);
                    var modR = new Rectangle(card.X + S(14), card.Y + S(38), modW, S(22));
                    Theme.Fill(g, modR, Theme.AccentSoft, S(6));
                    Centre.Text(g, mods, fLabel, modR, Theme.AccentText, C);

                    string stats = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}  ·  {1:0.00}%  ·  {2}x  ·  {3} miss",
                        string.IsNullOrEmpty(loadedReplay.PlayerName) ? "Player" : loadedReplay.PlayerName,
                        loadedReplay.Accuracy,
                        loadedReplay.MaxCombo,
                        loadedReplay.CountMiss);
                    MixedText.Draw(g, stats, Weight.Medium, 10f, s, new Rectangle(modR.Right + S(8), card.Y + S(37), card.Right - S(14) - modR.Right - S(8), S(24)), Theme.Text);

                    string counts = loadedReplay.Count300 + " / " + loadedReplay.Count100 + " / " + loadedReplay.Count50 + " / " + loadedReplay.CountMiss;
                    if (loadedReplay.TimestampUtc > DateTime.MinValue)
                        counts += "  ·  " + loadedReplay.TimestampUtc.ToLocalTime().ToString("MMM d, HH:mm");
                    if (!string.IsNullOrEmpty(loadedReplay.ShortHash))
                        counts += "  ·  #" + loadedReplay.ShortHash;
                    Centre.Text(g, counts, fSmall, new Rectangle(card.X + S(14), card.Y + S(66), card.Width - S(28), S(20)), Theme.Sub, L);
                }
            }

            // Action row: Render | Render & open | Render as link | Browse
            y = card.Bottom + S(8);
            bool busy = OsuEngine.IsBusy || osuUploading || osuInstalling;
            bool canRender = !busy && loadedReplay != null && loadedReplay.IsStandard;
            int agap = S(6);
            int browseW = S(38);
            int remW = CW - browseW - agap * 3;
            int renderW = (int)Math.Round(remW * 0.27);
            int openW = (int)Math.Round(remW * 0.37);
            int linkW = remW - renderW - openW;
            var renderBtn = new Rectangle(CX, y, renderW, S(38));
            var openBtn = new Rectangle(renderBtn.Right + agap, y, openW, S(38));
            var linkBtn = new Rectangle(openBtn.Right + agap, y, linkW, S(38));
            var browseBtn = new Rectangle(linkBtn.Right + agap, y, browseW, S(38));

            if (busy)
            {
                string cancelLbl = osuUploading ? "Cancel upload" : osuInstalling ? "Cancel install" : "Cancel render";
                Button(g, new Rectangle(CX, y, CW, S(38)), cancelLbl, GCancel, "osucancel", CancelOsuWork, false);
            }
            else
            {
                Button(g, renderBtn, "Render", GVideo, "osurender", () => StartOsuRender(OsuRenderAction.SaveOnly), true, canRender, true, false, "Render MP4 without opening");
                Button(g, openBtn, "Render & open", GPlay, "osurenderopen", () => StartOsuRender(OsuRenderAction.OpenWhenDone), false, canRender, true);
                Button(g, linkBtn, "Render as link", GLink, "osurenderlink", () => StartOsuRender(OsuRenderAction.AsLink), false, canRender, true);
                Button(g, browseBtn, "", GFolder, "osubrowse", BrowseReplay, false, true, true, false, "Browse for .osr replay");
            }

            // Progress / Setup / Output strip
            y = openBtn.Bottom + S(8);
            var progCard = new Rectangle(CX, y, CW, S(62));
            Theme.Tile(g, progCard, Theme.Card, S(10), s);

            if (busy)
            {
                Centre.Text(g, osuStatus, fBody, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), S(22)), Theme.Text, L);
                var br = new Rectangle(progCard.X + S(14), progCard.Y + S(40), progCard.Width - S(28), S(6));
                Theme.Well(g, br, S(3), s);
                if (osuProgress < 0)
                {
                    int seg = br.Width / 4;
                    int pos = (int)(((Environment.TickCount & int.MaxValue) / 4) % (br.Width + seg)) - seg;
                    var sr = Rectangle.Intersect(br, new Rectangle(br.X + pos, br.Y, seg, br.Height));
                    Theme.Bar(g, sr, Theme.Accent, S(3));
                }
                else
                {
                    Theme.Bar(g, new RectangleF(br.X, br.Y, (float)(br.Width * Math.Max(0, Math.Min(1, osuProgress))), br.Height), Theme.Accent, S(3));
                }
            }
            else if (!string.IsNullOrEmpty(osuOutputPath) && File.Exists(osuOutputPath) && !osuIsError)
            {
                bool copiedFlash = DateTime.Now < osuCopiedUntil;
                string topStatus = copiedFlash
                    ? (osuCopiedWhat == "video" ? "Copied video to clipboard" : "Link copied · " + (osuUploadedUrl ?? ""))
                    : (!string.IsNullOrEmpty(osuUploadedUrl) ? "Link copied · " + osuUploadedUrl : "Saved " + Path.GetFileName(osuOutputPath));

                MixedText.Draw(g, topStatus, Weight.Medium, 8.75f, s, new Rectangle(progCard.X + S(14), progCard.Y + S(6), progCard.Width - S(28), S(18)), Theme.Green);

                int bx = progCard.X + S(14);
                int bwTotal = progCard.Width - S(28);
                int by = progCard.Y + S(27);
                bool hasLink = !string.IsNullOrEmpty(osuUploadedUrl);
                int bgap = S(6);
                int cw = (bwTotal - bgap * 2) / 3;
                int cwLast = bwTotal - cw * 2 - bgap * 2;
                Button(g, new Rectangle(bx, by, cw, S(28)),
                    copiedFlash && osuCopiedWhat == "video" ? "Copied!" : "Copy video", GCopy, "osucopy", () =>
                    {
                        if (app.CopyFileToClipboard(osuOutputPath)) { osuCopiedWhat = "video"; osuCopiedUntil = DateTime.Now.AddSeconds(2); Invalidate(); }
                    }, !hasLink, true, true, true);
                Button(g, new Rectangle(bx + cw + bgap, by, cw, S(28)),
                    copiedFlash && osuCopiedWhat == "link" ? "Copied!" : "Copy link", GLink, "osucopylink", StartCopyOrUploadLink, hasLink, true, true, true,
                    "Upload to Catbox and copy a Discord-embeddable link");
                Button(g, new Rectangle(bx + (cw + bgap) * 2, by, cwLast, S(28)),
                    "Open folder", GFolder, "osuopen", () => app.ShowFileInFolder(osuOutputPath, OsuPaths.OsuOutputDir(app.S.Folder)), false, true, true, true);
            }
            else if (osuIsError && !string.IsNullOrEmpty(osuStatus))
            {
                Centre.Text(g, osuStatus, fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), progCard.Height - S(20)), Theme.Red, LWrap);
            }
            else if (!OsuEngine.Ready)
            {
                Centre.Text(g, string.IsNullOrEmpty(osuStatus) ? "danser-go not installed yet (~35 MB)" : osuStatus,
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(116), S(20)), Theme.Text, L);
                Centre.Text(g, "Downloads automatically on first render",
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(32), progCard.Width - S(116), S(18)), Theme.Dim, L);
                SmallButton(g, new Rectangle(progCard.Right - S(98), progCard.Y + S(17), S(84), S(28)), "Set up", "osusetup", SetupDanserOnly);
            }
            else
            {
                string msg = !string.IsNullOrEmpty(osuStatus) ? osuStatus : "Ready · saves to " + ShortFolder(OsuPaths.OsuOutputDir(app.S.Folder));
                Centre.Text(g, msg, fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), S(20)), Theme.Sub, LPath);
                Centre.Text(g, "Reuses Pour's ffmpeg · GPU NVENC with CPU fallback",
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(33), progCard.Width - S(28), S(18)), Theme.Dim, L);
            }

            // o!rdr-style Render Settings Card
            y = progCard.Bottom + S(10);
            Section(g, "RENDER SETTINGS", y);
            y += S(18);
            int rh = S(42);
            int togH = S(76);
            var setCard = new Rectangle(CX, y, CW, rh * 5 + togH);
            Theme.Tile(g, setCard, Theme.Card, S(10), s);
            using (var p = new Pen(Theme.Hairline, Math.Max(1, s)))
                for (int i = 1; i <= 5; i++) g.DrawLine(p, setCard.X + S(14), y + i * rh, setCard.Right - S(14), y + i * rh);

            var st = app.S;

            // Row 1: osu! Source + discreet folder override
            var r1 = new Rectangle(setCard.X, y, setCard.Width, rh);
            Centre.Text(g, "osu! Source", fBody, new Rectangle(r1.X + S(14), r1.Y, S(120), r1.Height), Theme.Text, L);
            SmallButton(g, new Rectangle(r1.Right - S(72), r1.Y + S(7), S(58), S(28)), "Folder", "osupath", PickOsuFolderOverride);
            DropdownChip(g, new Rectangle(r1.Right - S(186), r1.Y + S(7), S(108), S(28)), OsuPaths.SourceLabel(ActiveOsuSource()), "osusrc", ShowSourceDropdown);

            // Row 2: Skin + compact '+' import (.osk) button
            var r2 = new Rectangle(setCard.X, y + rh, setCard.Width, rh);
            Centre.Text(g, "Skin", fBody, new Rectangle(r2.X + S(14), r2.Y, S(76), r2.Height), Theme.Text, L);
            DropdownChip(g, new Rectangle(r2.Right - S(226), r2.Y + S(7), S(178), S(28)), st.OsuSkin, "osuskin", ShowSkinDropdown);
            var addSkinR = new Rectangle(r2.Right - S(42), r2.Y + S(7), S(28), S(28));
            Theme.Tile(g, addSkinR, hover == "osuaddskin" ? Theme.Selected : Theme.CardHi, S(7), s);
            Icons.Glyph(g, GAdd, fIconSmall, addSkinR, hover == "osuaddskin" ? Theme.Text : Theme.Sub);
            AddHit(addSkinR, "osuaddskin", BrowseSkinOsk, null, "Import .osk skin (in osu! lazer: Settings > Skin > Export)");

            // Row 3: Quality
            var r3 = new Rectangle(setCard.X, y + rh * 2, setCard.Width, rh);
            Centre.Text(g, "Quality", fBody, new Rectangle(r3.X + S(14), r3.Y, S(60), r3.Height), Theme.Text, L);
            var qKeys = new[] { "1080p60", "720p60", "compact" };
            int qIdx = Math.Max(0, Array.IndexOf(qKeys, st.OsuQuality));
            Segmented(g, new Rectangle(r3.Right - S(14) - S(306), r3.Y + S(6), S(306), S(30)),
                new[] { "1080p60", "720p60", "Compact (Discord)" }, qIdx, "osuq",
                i => { st.OsuQuality = qKeys[i]; st.Save(); Invalidate(); },
                new[] { 0.25f, 0.25f, 0.50f }, true);

            // Row 4: BG Dim slider
            var r4 = new Rectangle(setCard.X, y + rh * 3, setCard.Width, rh);
            DrawSlider(g, r4, "BG Dim", st.OsuDim, "osudim", v => { st.OsuDim = v; });

            // Row 5: Volume slider
            var r5 = new Rectangle(setCard.X, y + rh * 4, setCard.Width, rh);
            DrawSlider(g, r5, "Volume", st.OsuVolume, "osuvol", v => { st.OsuVolume = v; });

            // Row 6: Toggle grid (PP counter, Hit error / Storyboard / Video, Clean play)
            var r6 = new Rectangle(setCard.X, y + rh * 5, setCard.Width, togH);
            int pad = S(14), gap = S(6);
            int halfW = (r6.Width - pad * 2 - gap) / 2;
            int rightHalfW = r6.Width - pad * 2 - gap - halfW;
            int ch = S(28);
            OptionChip(g, new Rectangle(r6.X + pad, r6.Y + S(8), halfW, ch), "PP counter", st.OsuPp, "osupp", () => { st.OsuPp = !st.OsuPp; st.Save(); Invalidate(); });
            OptionChip(g, new Rectangle(r6.X + pad + halfW + gap, r6.Y + S(8), rightHalfW, ch), "Hit error", st.OsuHitError, "osuhit", () => { st.OsuHitError = !st.OsuHitError; st.Save(); Invalidate(); });
            OptionChip(g, new Rectangle(r6.X + pad, r6.Y + S(41), halfW, ch), "Storyboard / Video", st.OsuStoryboard, "osusb", () => { st.OsuStoryboard = !st.OsuStoryboard; st.Save(); Invalidate(); });
            OptionChip(g, new Rectangle(r6.X + pad + halfW + gap, r6.Y + S(41), rightHalfW, ch), "Clean play", st.OsuCleanPlay, "osucleanplay", () => { st.OsuCleanPlay = !st.OsuCleanPlay; st.Save(); Invalidate(); },
                "Circle hitsounds only: mutes combo break and slider sounds, hides 50/100/miss");

            // Footer hint
            Centre.Text(g, "Drop an .osr replay or .osk skin onto this page", fSmall,
                new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), Theme.Dim, L);
        }

        static string ShortFolder(string f)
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

        void DrawRow(Graphics g, Job j, Rectangle r)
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
                if ((j.State == JobState.Failed || j.State == JobState.Canceled) && !(j.Osu != null && j.Osu.Kind == OsuKind.Browser))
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
                Centre.Text(g, right, fBold, top, rc, R);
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
            Theme.Well(g, br, br.Height / 2f, s);
            if (j.State == JobState.Running && (j.Progress < 0 || j.Phase == "Finishing"))
            {
                int seg = br.Width / 4;
                int pos = (int)(((Environment.TickCount & int.MaxValue) / 4) % (br.Width + seg)) - seg;
                var sr = Rectangle.Intersect(br, new Rectangle(br.X + pos, br.Y, seg, br.Height));
                Theme.Bar(g, sr, bar, br.Height / 2f);
            }
            else
            {
                double p = j.State == JobState.Running ? Math.Max(0, j.Progress) : j.State == JobState.Queued ? 0 : 1;
                Theme.Bar(g, new RectangleF(br.X, br.Y, (float)(br.Width * p), br.Height), bar, br.Height / 2f);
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
        void Section(Graphics g, string text, int y) =>
            Centre.Text(g, text, fLabel, new Rectangle(CX + S(2), y, CW, S(18)), Theme.Dim, L);

        Rectangle Card(Graphics g, int y, int rows, int rowH)
        {
            var c = new Rectangle(CX, y, CW, rows * rowH);
            Theme.Tile(g, c, Theme.Card, S(10), s);
            using (var p = new Pen(Theme.Hairline, Math.Max(1, s)))
                for (int i = 1; i < rows; i++) g.DrawLine(p, c.X + S(14), y + i * rowH, c.Right - S(14), y + i * rowH);
            return c;
        }

        void RowText(Graphics g, Rectangle r, string title, string sub, int rightSpace)
        {
            Centre.Text(g, title, fBody, new Rectangle(r.X + S(14), r.Y + S(4), r.Width - S(14) - rightSpace, S(20)), Theme.Text, L);
            if (Bidi.HasRtl(sub)) MixedText.Draw(g, sub, Weight.Medium, 8.75f, s, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(14) - rightSpace, S(17)), Theme.Sub);
            else Centre.Text(g, sub, fSmall, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(14) - rightSpace, S(17)), Theme.Sub, LPath);
        }

        void ToggleRow(Graphics g, Rectangle r, string title, string sub, string key, bool on, Action flip)
        {
            float t = HotT(key);
            Theme.Fill(g, Rectangle.Inflate(r, -S(3), -S(3)), Theme.Faded(Theme.CardHover, t), S(7));
            RowText(g, r, title, sub, S(64));
            Switch(g, new Rectangle(r.Right - S(14) - S(36), r.Y + (r.Height - S(20)) / 2, S(36), S(20)), on, t);
            AddHit(r, key, () => { flip(); Invalidate(); });
        }

        void SmallButton(Graphics g, Rectangle r, string text, string key, Action click)
        {
            Theme.Tile(g, r, Theme.Between(Theme.CardHi, Theme.Selected, HotT(key)), S(7), s);
            Centre.Text(g, text, fSmall, r, Theme.Text, C);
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

            if (st.OsuMode)
            {
                Centre.Text(g, "Settings", fTitle, new Rectangle(CX, S(12), S(200), S(32)), Theme.Text, L);
                PinButton(g, HeaderSlot(1));
                IconButton(g, GCancel, HeaderSlot(0), "hide", Dismiss, fIconSmall, tipText: "Hide");
            }
            else
            {
                IconButton(g, GBack, new Rectangle(CX - S(4), S(12), S(32), S(32)), "back", ShowMain, fIconSmall, tipText: "Back");
                Centre.Text(g, "Settings", fTitle, new Rectangle(CX + S(36), S(12), S(200), S(32)), Theme.Text, L);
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
            // the theme and accent pickers, then the rest of Appearance in its own card
            var pc = new Rectangle(CX, y + S(18), CW, PickersHeight);
            Theme.Tile(g, pc, Theme.Card, S(10), s);
            PaintPickers(g, pc);
            var c = Card(g, pc.Bottom + S(8), st.OsuMode ? 4 : 3, rh);

            ToggleRow(g, new Rectangle(c.X, c.Y, c.Width, rh), "osu! Mode", "Pink theme + local replay MP4 renderer", "osumode", st.OsuMode,
                () =>
                {
                    st.OsuMode = !st.OsuMode;
                    st.Save();
                    app.RefreshAppearance();
                });
            int ar = 1;
            if (st.OsuMode) PaintBsAddonRow(g, new Rectangle(c.X, c.Y + rh * ar++, c.Width, rh));
            ZoomRow(g, new Rectangle(c.X, c.Y + rh * ar++, c.Width, rh));
            ToggleRow(g, new Rectangle(c.X, c.Y + rh * ar, c.Width, rh), "Smooth scrolling and animations", "Off: lists and the side menu jump straight there", "smooth", st.Smooth,
                () => { st.Smooth = Motion.Smooth = !st.Smooth; st.Save(); if (!st.Smooth) StopFx(); });

            // Save to
            y = c.Bottom + S(7);
            Section(g, "SAVE TO", y);
            c = Card(g, y + S(18), 1, rh);
            RowText(g, c, "Download folder", ShortFolder(st.Folder), S(92));
            SmallButton(g, new Rectangle(c.Right - S(14) - S(72), c.Y + S(7), S(72), S(28)), "Change", "changefolder", app.ChangeFolder);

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
            Segmented(g, new Rectangle(par.Right - S(14) - S(130), par.Y + S(5), S(130), S(32)), new[] { "1", "2", "3", "4" }, st.Parallel - 1, "par",
                i => { st.Parallel = i + 1; st.Save(); app.Dl.Pump(); Invalidate(); }, null, true);

            // Browser extension: the shared Refill & Pour extension finds videos on pages and hands them to Pour
            y = c.Bottom + S(7);
            Section(g, "BROWSER", y);
            c = Card(g, y + S(18), st.WebExt ? 3 : 1, rh);
            ToggleRow(g, new Rectangle(c.X, c.Y, c.Width, rh), "Browser extension", st.WebExt ? "Videos found on pages can be poured" : "Let the Refill & Pour extension send videos here", "webext", st.WebExt,
                app.ToggleWebExt);
            if (st.WebExt)
            {
                var code = new Rectangle(c.X, c.Y + rh, c.Width, rh);
                RowText(g, code, "Pairing code", app.WebNote.Length > 0 ? app.WebNote : "Pairs the extension with Pour", S(92));
                SmallButton(g, new Rectangle(code.Right - S(14) - S(72), code.Y + S(7), S(72), S(28)), "Copy", "webcode", app.CopyWebCode);
                var get = new Rectangle(c.X, c.Y + rh * 2, c.Width, rh);
                RowText(g, get, "Get the extension", "Chrome, Edge or Brave, already paired", S(112));
                SmallButton(g, new Rectangle(get.Right - S(14) - S(92), get.Y + S(7), S(92), S(28)), "Save it", "webget", app.GetExtension);
            }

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
            SmallButton(g, new Rectangle(upd.Right - S(14) - S(92), upd.Y + S(7), S(92), S(28)), "Update now", "updatenow", app.UpdateNow);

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
            Centre.Text(g, "Exit Pour", fSmall, ex, hover == "exit" ? Theme.Red : Theme.Sub, R);
            AddHit(ex, "exit", app.ExitSoon);
        }

        // ------------------------------------------------------------ mouse & scrolling
        void UpdateHover(Point p)
        {
            var h = FindHit(p);
            string k = h?.Key;
            if (k != hover) { string old = hover; hover = k; HoverChanged(old, k); Invalidate(); }
            string newTip = h?.Tip;
            if (newTip != activeTip)
            {
                activeTip = newTip;
                try { tip.SetToolTip(this, newTip ?? ""); } catch { }
            }
            Cursor = h != null && !(h.Key.StartsWith("row:") && app.Dl.Jobs.FirstOrDefault(j => "row:" + j.Id == h.Key)?.State != JobState.Done) ? Cursors.Hand : Cursors.Default;
        }

        void ApplySliderX(int x)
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
                HoverChanged(hover, null);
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
                if (e.Button == MouseButtons.Left && h != null && h.Key.StartsWith("cvs:"))
                {
                    CvStartSlide(h.Key, e.X);
                }
                else if (e.Button == MouseButtons.Left && h != null && h.Key.StartsWith("bs:"))
                {
                    BsStartSlide(h.Key, e.X);
                }
                else if (e.Button == MouseButtons.Left && h != null && (h.Key == "osudim" || h.Key == "osuvol"))
                {
                    sliderDragKey = h.Key;
                    sliderDragRect = h.Key == "osudim" ? dimTrack : volTrack;
                    sliderDragSet = h.Key == "osudim" ? dimSet : volSet;
                    Capture = true;
                    ApplySliderX(e.X);
                }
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
                    bool beatSnap = sliderDragKey.StartsWith("bs:");
                    sliderDragKey = null;
                    sliderDragSet = null;
                    Capture = false;
                    pressed = null;
                    if (beatSnap) BsPersist(); else app.S.Save();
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
                try { StopFx(); fx?.Dispose(); } catch { }
                try { scrollAnim?.Dispose(); } catch { }
                try { osuPoll?.Stop(); osuPoll?.Dispose(); } catch { }
                try { StopConvert(); CvDisposeThumbs(); } catch { }
                try { StopBeatSnap(); bsStarTimer?.Dispose(); bsBg?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        int MaxScrollPx => Math.Max(0, (app.Dl.Jobs.Count - MaxRows) * RowH);

        void ScrollTo(int px) { scrollAnim.Stop(); scrollGoal = scrollPx = px; Invalidate(); }

        // eases the list towards where the wheel sent it; time based, so it moves at the same speed whatever the timer's real rate
        double scrollLastMs;
        float ScrollK()
        {
            double now = NowMs, dt = now - scrollLastMs;
            scrollLastMs = now;
            if (dt <= 0 || dt > 60) dt = 15;
            return Motion.Smooth ? 1f - (float)Math.Pow(0.7, dt / 15.0) : 1f;
        }

        void ScrollStep()
        {
            bool more = false;
            float k = ScrollK();
            if (activePage == NavPage.Downloads)
            {
                float d = scrollGoal - scrollPx;
                if (Math.Abs(d) < 0.6f) scrollPx = scrollGoal;
                else { scrollPx += d * k; more = true; }
            }
            else if (OsuConvertView || OsuBeatSnapView)
            {
                float d = cvScrollGoal - cvScrollPx;
                if (Math.Abs(d) < 0.6f) cvScrollPx = cvScrollGoal;
                else { cvScrollPx += d * k; more = true; }
            }
            else if (activePage == NavPage.Settings)
            {
                float d = scrollSetGoal - scrollSetPx;
                if (Math.Abs(d) < 0.6f) scrollSetPx = scrollSetGoal;
                else { scrollSetPx += d * k; more = true; }
            }
            if (!more) scrollAnim.Stop();
            Invalidate();
            Update();
            if (!more) UpdateHover(PointToClient(Cursor.Position));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) != 0)
            {
                if (e.Delta != 0) StepZoom(e.Delta > 0 ? 1 : -1);
                return;
            }
            if (activePage == NavPage.Downloads)
            {
                scrollGoal = Math.Max(0, Math.Min(MaxScrollPx, scrollGoal - e.Delta * RowH / 120f));
                if (!scrollAnim.Enabled) { scrollLastMs = NowMs - 15; scrollAnim.Start(); }
            }
            else if (activePage == NavPage.Osu && (hover == "osudim" || hover == "osuvol"))
            {
                int step = (int)Math.Round(e.Delta * 5f / 120f);
                if (step == 0) step = e.Delta > 0 ? 1 : -1;
                if (hover == "osudim") app.S.OsuDim = Math.Max(0, Math.Min(100, app.S.OsuDim + step));
                else app.S.OsuVolume = Math.Max(0, Math.Min(100, app.S.OsuVolume + step));
                app.S.Save();
                Invalidate();
            }
            else if (OsuBeatSnapView && BsWheel(e.Delta)) Invalidate();
            else if (OsuConvertView || OsuBeatSnapView)
            {
                cvScrollGoal = Math.Max(0, Math.Min(CvMaxScroll, cvScrollGoal - e.Delta * S(56) / 120f));
                if (!scrollAnim.Enabled) { scrollLastMs = NowMs - 15; scrollAnim.Start(); }
            }
            else if (activePage == NavPage.Settings)
            {
                scrollSetGoal = Math.Max(0, Math.Min(MaxSettingsScrollPx, scrollSetGoal - e.Delta * S(48) / 120f));
                if (!scrollAnim.Enabled) { scrollLastMs = NowMs - 15; scrollAnim.Start(); }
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
            if (OsuDownloadView && osuUrl.Text.Length > 0) osuUrl.DrawToBitmap(b, osuUrl.Bounds);
            foreach (var box in new[] { cvName, cvPresetName })
                if (box.Visible && box.Text.Length > 0) box.DrawToBitmap(b, box.Bounds);
        }

        internal void SetInstallsLineForTest(string line) => osuInstallsLine = line;
        internal void SetOsuLinkForTest(string text) => osuUrl.Text = text;
        internal string OsuLinkForTest => osuUrl.Text;

        internal void SetReplayForTest(OsuReplay r)
        {
            osuScannedOnce = true;
            loadedReplay = r;
            osuReplayError = null;
        }

        internal int NavWForTest => NavW;
        internal int CollapsedNavWForTest => CollapsedNavW;
        internal int ExpandedNavWForTest => ExpandedNavW;
        internal bool OsuPollActiveForTest => osuPoll.Enabled;
        internal void MarkManualSelectionForTest(string baselinePath, DateTime baselineWriteUtc)
        {
            lastSeenAutoPath = baselinePath;
            lastSeenAutoWriteUtc = baselineWriteUtc;
            manualReplaySelected = true;
        }
        internal static bool ShouldOpenAfterRender(OsuRenderAction action) => action == OsuRenderAction.OpenWhenDone;
        internal bool HasHitForTest(string key) => hits.Any(h => h.Key == key);
        internal bool OsuOpenWhenDoneForTest => osuOpenWhenDone;
        internal void BeginRenderIntentForTest(bool openWhenDone) => osuOpenWhenDone = openWhenDone;
        internal bool FinishRenderIntentForTest()
        {
            bool shouldOpen = osuOpenWhenDone;
            osuOpenWhenDone = false;
            return shouldOpen;
        }
        internal string OsuStatusForTest => osuStatus;
        internal string OsuUploadedUrlForTest => osuUploadedUrl;
        internal string OsuOutputPathForTest => osuOutputPath;

        internal void SetFinishedRenderForTest(string mp4Path, string uploadedUrl = null)
        {
            osuOutputPath = mp4Path;
            osuUploadedUrl = uploadedUrl;
            osuIsError = false;
            osuUploading = false;
            osuCopiedWhat = null;
            osuCopiedUntil = DateTime.MinValue;
            osuStatus = uploadedUrl != null ? "Link copied · " + uploadedUrl : "Saved " + Path.GetFileName(mp4Path);
        }

        internal async Task RunRenderAsLinkForTestAsync(
            string renderedFile,
            HttpMessageHandler httpHandler,
            Action<string> copyToClipboard,
            Func<string, string, CancellationToken, Task<string>> compressForUpload = null)
        {
            osuUploadedUrl = null;
            osuCopiedWhat = null;
            osuIsError = false;
            osuStatus = "Rendering…";
            osuOutputPath = renderedFile;
            osuUploading = true;
            osuStatus = "Uploading…";
            try
            {
                string link = await OsuEngine.UploadVideoAsync(renderedFile, (msg, p) => { osuStatus = msg; osuProgress = p; }, CancellationToken.None, httpHandler, compressForUpload);
                osuUploadedUrl = link;
                copyToClipboard?.Invoke(link);
                osuCopiedWhat = "link";
                osuStatus = "Link copied · " + link;
                osuProgress = 1;
            }
            finally
            {
                osuUploading = false;
            }
        }
    }
}
