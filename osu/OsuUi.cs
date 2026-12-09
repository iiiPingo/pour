using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Hit = Pour.PourPanel.Hit;
using Timer = System.Windows.Forms.Timer;

namespace Pour
{
    // The osu! page of one panel. It used to be a part of PourPanel; as a module it can't be, so it holds the panel
    // and borrows what it draws with. The forwarders below keep the page's own code reading the way it always did.
    sealed partial class OsuUi : IOsuUi
    {
        readonly PourPanel p;
        readonly CrispTextBox osuUrl;
        string osuInstallsLine = "";

        internal OsuUi(PourPanel panel)
        {
            p = panel;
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
            cvName = CvBox("");
            cvName.TextChanged += (o, e) => { if (cvName.Text.Length > 0) CvForgetResult(); };
            cvPresetName = CvBox("Preset name (optional)");
            osuPoll.Tick += (o, e) => { try { PollLatestReplay(); } catch (Exception ex) { Log.Crash(ex); } };
        }

        // ------------------------------------------------------------ what the page borrows from the panel
        App app => p.app;
        float s => p.s;
        int S(float v) => p.S(v);
        void Invalidate() => p.Invalidate();
        void Invalidate(Rectangle r) => p.Invalidate(r);
        bool IsDisposed => p.IsDisposed;
        void Activate() => p.Activate();
        int Height => p.Height;
        bool Visible => p.Visible;
        bool SuppressHide { get => p.SuppressHide; set => p.SuppressHide = value; }
        IAsyncResult BeginInvoke(Delegate d) => p.BeginInvoke(d);
        bool IsHandleCreated => p.IsHandleCreated;
        Point PointToScreen(Point pt) => p.PointToScreen(pt);
        bool Capture { set => p.Capture = value; }
        Control.ControlCollection Controls => p.Controls;
        T WhilePicking<T>(Func<T> show) => p.WhilePicking(show);
        string hover => p.hover;
        List<Hit> hits => p.hits;
        NavPage activePage => p.activePage;
        bool urlError { get => p.urlError; set => p.urlError = value; }
        string sliderDragKey { get => p.sliderDragKey; set => p.sliderDragKey = value; }
        Rectangle sliderDragRect { get => p.sliderDragRect; set => p.sliderDragRect = value; }
        Action<int> sliderDragSet { get => p.sliderDragSet; set => p.sliderDragSet = value; }
        Timer scrollAnim => p.scrollAnim;
        Font fBody => p.fBody;
        Font fBold => p.fBold;
        Font fSmall => p.fSmall;
        Font fLabel => p.fLabel;
        Font fIcon => p.fIcon;
        Font fIconSmall => p.fIconSmall;
        int CX => p.CX;
        int CW => p.CW;
        int W => p.W;
        int NavW => p.NavW;
        int ContentW => p.ContentW;
        int Pad => p.Pad;
        int FooterH => p.FooterH;
        int RowH => p.RowH;
        int CollapsedNavW => p.CollapsedNavW;
        int ExpandedNavW => p.ExpandedNavW;
        Rectangle UrlField => p.UrlField;
        Rectangle HeaderSlot(int fromRight) => p.HeaderSlot(fromRight);
        void AddHit(Rectangle r, string key, Action click, Action<Point> right = null, string tipText = null) => p.AddHit(r, key, click, right, tipText);
        void Section(Graphics g, string text, int y) => p.Section(g, text, y);
        void Edge(Graphics g, Rectangle r, float rad) => p.Edge(g, r, rad);
        void IconButton(Graphics g, string glyph, Rectangle r, string key, Action click, Font f = null, Color? color = null, string tipText = null) => p.IconButton(g, glyph, r, key, click, f, color, tipText);
        void SmallButton(Graphics g, Rectangle r, string text, string key, Action click) => p.SmallButton(g, r, text, key, click);
        void Button(Graphics g, Rectangle r, string text, string glyph, string key, Action click, bool primary, bool enabled = true, bool compact = false, bool inCard = false, string tipText = null) => p.Button(g, r, text, glyph, key, click, primary, enabled, compact, inCard, tipText);
        void DropdownChip(Graphics g, Rectangle r, string label, string key, Action<Rectangle> open) => p.DropdownChip(g, r, label, key, open);
        void Segmented(Graphics g, Rectangle r, string[] labels, int selected, string key, Action<int> pick, float[] weights = null, bool inCard = false) => p.Segmented(g, r, labels, selected, key, pick, weights, inCard);
        void Switch(Graphics g, Rectangle pill, bool on, bool hot) => p.Switch(g, pill, on, hot);
        void PinButton(Graphics g, Rectangle r) => p.PinButton(g, r);
        void Dismiss() => p.Dismiss();
        void DrawRow(Graphics g, Job j, Rectangle r) => p.DrawRow(g, j, r);
        void ApplySliderX(int x) => p.ApplySliderX(x);
        static string ShortFolder(string f) => PourPanel.ShortFolder(f);

        const TextFormatFlags L = PourPanel.L, LPath = PourPanel.LPath, LWrap = PourPanel.LWrap, R = PourPanel.R, C = PourPanel.C, Measure = PourPanel.Measure;
        const string GSettings = PourPanel.GSettings, GFolder = PourPanel.GFolder, GPaste = PourPanel.GPaste, GCheck = PourPanel.GCheck, GCancel = PourPanel.GCancel,
            GPlay = PourPanel.GPlay, GRetry = PourPanel.GRetry, GDownload = PourPanel.GDownload, GGame = PourPanel.GGame, GCopy = PourPanel.GCopy,
            GChevron = PourPanel.GChevron, GBack = PourPanel.GBack, GLink = PourPanel.GLink, GAdd = PourPanel.GAdd;

        // ------------------------------------------------------------ the views
        bool OsuDownloadView => activePage == NavPage.Osu && app.S.OsuView != "render" && app.S.OsuView != "convert" && app.S.OsuView != "beatsnap";
        bool OsuRenderView => activePage == NavPage.Osu && app.S.OsuView == "render";

        void ShowOsuView(string view)
        {
            if (app.S.OsuView != view) { app.S.OsuView = view; app.S.Save(); }
            p.SwitchPage(NavPage.Osu);
        }

        void SyncOsuPoll()
        {
            bool shouldRun = app.OsuOn && Visible && OsuRenderView && !OsuEngine.IsBusy && !osuUploading && !osuInstalling;
            if (shouldRun) { if (!osuPoll.Enabled) osuPoll.Start(); }
            else { if (osuPoll.Enabled) osuPoll.Stop(); }
        }

        // ------------------------------------------------------------ IOsuUi
        bool IOsuUi.DownloadView => OsuDownloadView;
        bool IOsuUi.ScrollsPage => OsuConvertView || OsuBeatSnapView;
        void IOsuUi.Paint(Graphics g) => PaintOsu(g);

        bool IOsuUi.AnimTick()
        {
            if (OsuRenderView && (OsuEngine.IsBusy || osuUploading || osuInstalling) && osuProgress < 0) return true;
            if (OsuConvertView && cvBusy) return true;
            if (OsuBeatSnapView && (bsBusy || BsLinkBusy)) return true;
            if (osuCopiedUntil > DateTime.MinValue && DateTime.Now >= osuCopiedUntil) { osuCopiedUntil = DateTime.MinValue; return true; }
            return false;
        }

        bool IOsuUi.DragEnter(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (OsuBeatSnapView)
            {
                e.Effect = !bsBusy && BsDroppable(files) != null ? DragDropEffects.Copy : DragDropEffects.None;
                return true;
            }
            if (OsuConvertView)
            {
                e.Effect = CvDroppable(files).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
                return true;
            }
            if (files != null && files.Any(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase)))
            { e.Effect = DragDropEffects.Copy; return true; }
            return false;
        }

        bool IOsuUi.Drop(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (OsuBeatSnapView)
            {
                string map = BsDroppable(files);
                if (map != null) BsOpen(map);
                return true;
            }
            if (OsuConvertView) { CvDrop(files); return true; }
            string osr = files?.FirstOrDefault(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
            if (osr != null)
            {
                ShowOsuView("render");
                LoadReplayFile(osr, null, isManual: true);
                return true;
            }
            string osk = files?.FirstOrDefault(f => f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
            if (osk != null)
            {
                ShowOsuView("render");
                ImportOskSkinAsync(osk);
                return true;
            }
            return false;
        }

        bool IOsuUi.TakesLink(string url) => OsuDownloadView && IsForOsuView(url);

        bool IOsuUi.TrySetUrl(string text)
        {
            if (!OsuDownloadView || !Fmt.AnyUrls(text).All(IsForOsuView)) return false;
            osuUrl.Text = text;
            osuUrl.Focus();
            osuUrl.SelectAll();
            return true;
        }

        void IOsuUi.PrefillFromClipboard()
        {
            if (!OsuDownloadView || !string.IsNullOrWhiteSpace(osuUrl.Text)) return;
            var clip = Fmt.OnlyUrls(App.ReadClipboard()).Where(u => IsForOsuView(u) && !app.Dl.Jobs.Any(j => j.Url == u)).ToList();
            if (clip.Count > 0) osuUrl.Text = string.Join(" ", clip);
        }

        void IOsuUi.FocusAfterShow(bool fromTray)
        {
            if (!OsuDownloadView) return;
            osuUrl.Focus();
            if (fromTray) { osuUrl.SelectAll(); RefreshInstalls(); }
        }

        void IOsuUi.SyncInputs()
        {
            osuUrl.Visible = OsuDownloadView;
            CvSyncInputs();
        }

        void IOsuUi.PositionInputs()
        {
            CvSyncInputs();
            var uf = UrlField;
            int nx = uf.X + S(14), nw = uf.Width - S(14) - S(40);
            int ny = uf.Y + (uf.Height - osuUrl.PreferredHeight) / 2;
            if (osuUrl.Left != nx || osuUrl.Top != ny || osuUrl.Width != nw) osuUrl.SetBounds(nx, ny, nw, osuUrl.PreferredHeight);
        }

        void IOsuUi.ApplyAppearance()
        {
            osuUrl.BackColor = cvName.BackColor = cvPresetName.BackColor = Theme.Field;
            osuUrl.ForeColor = cvName.ForeColor = cvPresetName.ForeColor = Theme.Text;
        }

        void IOsuUi.PageShown()
        {
            SyncMadeDir();
            if (OsuDownloadView) RefreshInstalls();
            else if (OsuConvertView) CvShown();
            else if (OsuBeatSnapView) BsShown();
            else if (!osuScannedOnce) ScanLatestReplay();
            else PollLatestReplay();
        }

        void IOsuUi.ViewsSync()
        {
            if (!OsuConvertView) CvLeft();
            if (!OsuBeatSnapView) BsLeft();
        }

        void IOsuUi.Revealed()
        {
            PollLatestReplay();
            if (OsuDownloadView) RefreshInstalls();
            else if (OsuConvertView) CvShown();
            else if (OsuBeatSnapView) BsShown();
        }

        void IOsuUi.Hidden() { CvHidden(); BsLeft(); }
        void IOsuUi.SyncPoll() => SyncOsuPoll();

        bool IOsuUi.MouseDown(string key, int x)
        {
            if (key.StartsWith("cvs:")) { CvStartSlide(key, x); return true; }
            if (key.StartsWith("bs:") && OsuBeatSnapView) { BsStartSlide(key, x); return true; }
            if (key == "osudim" || key == "osuvol")
            {
                sliderDragKey = key;
                sliderDragRect = key == "osudim" ? dimTrack : volTrack;
                sliderDragSet = key == "osudim" ? dimSet : volSet;
                Capture = true;
                ApplySliderX(x);
                return true;
            }
            return false;
        }

        void IOsuUi.SliderReleased() { if (OsuBeatSnapView) BsPersist(); }

        bool IOsuUi.Wheel(MouseEventArgs e)
        {
            if (hover == "osudim" || hover == "osuvol")
            {
                int step = (int)Math.Round(e.Delta * 5f / 120f);
                if (step == 0) step = e.Delta > 0 ? 1 : -1;
                if (hover == "osudim") app.S.OsuDim = Math.Max(0, Math.Min(100, app.S.OsuDim + step));
                else app.S.OsuVolume = Math.Max(0, Math.Min(100, app.S.OsuVolume + step));
                app.S.Save();
                Invalidate();
                return true;
            }
            if (OsuConvertView || OsuBeatSnapView)
            {
                if (OsuBeatSnapView && BsWheel(e.Delta)) { Invalidate(); return true; }
                cvScrollGoal = Math.Max(0, Math.Min(CvMaxScroll, cvScrollGoal - e.Delta * S(56) / 120f));
                if (!scrollAnim.Enabled) scrollAnim.Start();
                return true;
            }
            return false;
        }

        bool IOsuUi.ScrollStep()
        {
            float d = cvScrollGoal - cvScrollPx;
            if (Math.Abs(d) < 0.6f) { cvScrollPx = cvScrollGoal; return false; }
            cvScrollPx += d * 0.3f;
            return true;
        }

        void IOsuUi.DrawInputs(Bitmap b)
        {
            if (OsuDownloadView && osuUrl.Text.Length > 0) osuUrl.DrawToBitmap(b, osuUrl.Bounds);
            foreach (var box in new[] { cvName, cvPresetName })
                if (box.Visible && box.Text.Length > 0) box.DrawToBitmap(b, box.Bounds);
        }

        double IOsuUi.ConvertProgress => ConvertProgress;
        void IOsuUi.ShowConvertResults() => ShowConvertResults();
        void IOsuUi.ShowBeatSnapResults() => ShowBeatSnapResults();
        void IOsuUi.Stop() => StopConvert();

        void IDisposable.Dispose()
        {
            try { osuPoll.Stop(); osuPoll.Dispose(); } catch { }
            try { StopConvert(); CvDisposeThumbs(); bsStarTimer?.Dispose(); bsBg?.Dispose(); } catch { }
        }
    }
}
