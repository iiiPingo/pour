using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Pour
{
    enum CvTab { Mix, Presets, Backups }

    // the Convert tab of the osu! page: Mix | Presets | Backups
    partial class PourPanel
    {
        const string GMore = "";

        // slots, targets and tweaks start fresh each run; output choices are saved in settings
        CvTab cvTab = CvTab.Mix;
        List<SkinEntry> cvLibrary = new List<SkinEntry>();
        List<SkinEntry> cvTargets = new List<SkinEntry>();
        readonly Dictionary<SkinPart, SkinSlot> cvSlots = new Dictionary<SkinPart, SkinSlot>();
        readonly TweakSet cvTweaks = new TweakSet();
        readonly bool[] cvOpen = new bool[5];
        List<SkinPreset> cvPresets = new List<SkinPreset>();
        List<SkinBackup> cvBackups = new List<SkinBackup>();
        SkinEntry cvPresetSource;
        SkinPart cvPresetParts = SkinPart.Hitsounds;
        string cvPresetNote = "", cvBackupNote = "", cvAudioNote = "";
        bool cvPresetError, cvBackupError;
        bool cvBusy, cvPresetBusy, cvRestoring, cvScanning;
        int cvScanId;
        CancellationTokenSource cvCts, cvPresetCts;
        Task cvWork;                // the running conversion, so exiting can wait for it to tidy up
        string cvStatus = "";
        double cvProgress;
        List<ConvertResult> cvResults;
        string cvMessage;           // how a run that produced nothing ended
        bool cvMessageError;
        string cvPlaying;           // key of the play button that is sounding
        string cvStableDir;         // looked up when the tab opens, not on every paint
        float cvScrollPx, cvScrollGoal;
        int cvContentH, cvViewTop, cvViewH;
        TextBox cvName, cvPresetName;
        string cvNameCue, cvPresetCue;
        Form cvPopup;
        readonly Dictionary<string, Bitmap> cvThumbs = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        sealed class CvSlide { public Rectangle Track; public int Min, Max, Step; public Action<int> Set; }
        readonly Dictionary<string, CvSlide> cvSliders = new Dictionary<string, CvSlide>();

        bool OsuConvertView => activePage == NavPage.Osu && app.S.OsuView == "convert";
        int CvBarH => S(126);
        int CvMaxScroll => Math.Max(0, cvContentH - cvViewH);
        string CvOskDir => OsuPaths.SkinsMadeDir(app.S.Folder);
        static string CvFfmpeg => Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
        static bool CvExists(string path) => Directory.Exists(path) || File.Exists(path);

        void SyncMadeDir() => OsuPaths.MadeSkinsDir = OsuPaths.SkinsMadeDir(app.S.Folder);

        // ------------------------------------------------------------ lifecycle
        // the tab was opened or refreshed: nothing here runs unless it is on screen
        void CvShown()
        {
            try
            {
                SyncMadeDir();
                cvStableDir = OsuPaths.ResolveSkinsDir(app.S.OsuStableDir);
                cvPresets = OsuSkinPresetStore.List();
                cvBackups = OsuSkinBackups.List();
                if (!cvBusy)
                {
                    cvTargets.RemoveAll(t => !CvExists(t.Path));
                    foreach (var part in cvSlots.Where(kv => !CvExists(kv.Value.Path)).Select(kv => kv.Key).ToList()) cvSlots.Remove(part);
                }
                if (cvPresetSource != null && !CvExists(cvPresetSource.Path)) cvPresetSource = null;
                if (!cvBusy) ScanSkins();     // never read skins while one is being swapped; the run rescans when done
                CvSyncInputs();
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        internal static bool CvScanOff = false;     // tests: never walk the real skin folders

        async void ScanSkins()
        {
            if (CvScanOff) return;
            int id = ++cvScanId;
            cvScanning = true;
            try
            {
                string stable = OsuPaths.DetectStableRoot(app.S.OsuStableDir), lazer = OsuPaths.DetectLazerRoot(app.S.OsuLazerDir);
                string cached = OsuEngine.CachedSkinsDir, made = OsuPaths.MadeSkinsDir;
                var list = await Task.Run(() => OsuSkinLibrary.Scan(stable, cached, lazer, made));
                if (id != cvScanId || IsDisposed) return;
                cvScanning = false;
                CvSetLibrary(list);
                // names, authors and cursor pictures trickle in afterwards
                for (int i = 0; i < list.Count; i += 6)
                {
                    var batch = list.Skip(i).Take(6).ToList();
                    await Task.Run(() => batch.ForEach(OsuSkinLibrary.Describe));
                    if (id != cvScanId || IsDisposed) return;
                    (cvPopup as SkinPickerPopup)?.Invalidate();
                    Invalidate();
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally { if (id == cvScanId) cvScanning = false; }
        }

        void CvSetLibrary(List<SkinEntry> list)
        {
            cvLibrary = list;
            // picked skins take the freshly scanned entry, so badges and names stay right
            SkinEntry Fresh(SkinEntry e) => list.FirstOrDefault(x => x.Path.Equals(e.Path, StringComparison.OrdinalIgnoreCase)) ?? e;
            if (!cvBusy) cvTargets = cvTargets.Select(Fresh).ToList();
            if (cvPresetSource != null) cvPresetSource = Fresh(cvPresetSource);
            (cvPopup as SkinPickerPopup)?.SetItems(list, false);
            Invalidate();
        }

        // the tab is no longer on screen
        void CvLeft()
        {
            if (cvPlaying != null) { OsuSkinAudio.Stop(); cvPlaying = null; }
            CvClosePopup();
        }

        // the window was put away: sounds, popups and the skin scan stop. Work that was asked for
        // (a conversion, saving or exporting a preset) keeps going, like downloads and renders do
        void CvHidden()
        {
            try
            {
                cvScanId++;
                cvScanning = false;
                CvLeft();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // Pour is exiting: everything stops, and a conversion gets a moment to clean up after itself
        public void StopConvert()
        {
            try
            {
                CvHidden();
                cvCts?.Cancel();
                cvPresetCts?.Cancel();
                try { cvWork?.Wait(5000); } catch (AggregateException) { }    // canceled or failed: already reported
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // for the tray ring: 0 to 1 while converting, otherwise -1
        internal double ConvertProgress => cvBusy ? Math.Max(0, Math.Min(1, cvProgress)) : -1;

        // a click on the "converted" notification
        internal void ShowConvertResults()
        {
            cvTab = CvTab.Mix;
            cvScrollPx = cvScrollGoal = 0;
            ShowOsuView("convert");
        }

        // a run that ended while Pour was put away says so
        void CvTellHidden()
        {
            if (Visible) return;
            var done = cvResults?.Where(x => x.Ok).ToList() ?? new List<ConvertResult>();
            var failed = cvResults?.Where(x => !x.Ok).ToList() ?? new List<ConvertResult>();
            if (done.Count == 0)
                app.NotifyConvertDone(false, "Couldn't convert", failed.FirstOrDefault()?.Error ?? cvMessage);
            else
                app.NotifyConvertDone(failed.Count == 0,
                    failed.Count > 0 ? done.Count + " converted, " + failed.Count + " failed" : done.Count == 1 ? "Skin converted" : done.Count + " skins converted",
                    done.Count == 1 ? done[0].Name : string.Join(", ", done.Select(x => x.Name)));
        }

        void CvDisposeThumbs()
        {
            foreach (var b in cvThumbs.Values) b?.Dispose();
            cvThumbs.Clear();
        }

        void CvClosePopup()
        {
            var p = cvPopup;
            cvPopup = null;
            try
            {
                if (p == null || p.IsDisposed) return;
                if (p is SkinPickerPopup picker) picker.Cancel();
                else if (p is InputPopup input) input.Cancel();
                else p.Close();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // from a worker thread back to the panel
        void CvPost(Action a)
        {
            try
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => { try { a(); } catch (Exception ex) { Log.Crash(ex); } }));
            }
            catch { }
        }

        // ------------------------------------------------------------ text boxes (only in places that never scroll)
        TextBox CvBox(string cue)
        {
            var b = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody, Visible = false, MaxLength = 80 };
            b.HandleCreated += (o, e) => { cvNameCue = cvPresetCue = null; if (cue.Length > 0) Native.SendMessage(b.Handle, 0x1501, (IntPtr)1, cue); };
            b.KeyDown += (o, e) =>
            {
                try
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (b == cvName) StartConvert(); else SavePreset(); }
                    else if (e.KeyCode == Keys.A && e.Control) { e.SuppressKeyPress = true; b.SelectAll(); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            };
            b.GotFocus += (o, e) => Invalidate();
            b.LostFocus += (o, e) => Invalidate();
            Controls.Add(b);
            return b;
        }

        Rectangle CvNameField => new Rectangle(CX, Height - CvBarH + S(32), CW, S(34));
        Rectangle CvPresetCard => new Rectangle(CX, S(108), CW, S(164));
        Rectangle CvPresetNameField { get { var c = CvPresetCard; return new Rectangle(c.X + S(12), c.Bottom - S(44), c.Width - S(112), S(34)); } }

        void CvPlace(TextBox b, Rectangle field, bool show)
        {
            if (show) b.SetBounds(field.X + S(12), field.Y + (field.Height - b.PreferredHeight) / 2, field.Width - S(24), b.PreferredHeight);
            b.Visible = show;
        }

        bool CvShowsName => OsuConvertView && cvTab == CvTab.Mix && cvTargets.Count == 1 && !app.S.CvInPlace && !cvBusy && cvResults == null && cvMessage == null;

        void CvSyncInputs()
        {
            if (cvName == null || cvPresetName == null) return;     // still being built
            CvPlace(cvName, CvNameField, CvShowsName);
            CvPlace(cvPresetName, CvPresetNameField, OsuConvertView && cvTab == CvTab.Presets);
            if (cvName.IsHandleCreated && CvShowsName)
                CvCue(cvName, ref cvNameCue, OsuSkinConverter.AutoName(CvRequest(), cvTargets[0].Name));
            if (cvPresetName.IsHandleCreated && cvTab == CvTab.Presets)
                CvCue(cvPresetName, ref cvPresetCue, cvPresetSource == null ? "Preset name (optional)" : OsuSkinPresetStore.DefaultName(cvPresetSource.Name, cvPresetParts));
        }

        static void CvCue(TextBox b, ref string last, string cue)
        {
            if (cue == last) return;
            last = cue;
            Native.SendMessage(b.Handle, 0x1501, (IntPtr)1, cue);
        }

        void CvForgetResult()
        {
            if (cvBusy || (cvResults == null && cvMessage == null)) return;
            cvResults = null;
            cvMessage = null;
            CvSyncInputs();
            Invalidate();
        }

        // anything about the next run changed
        void CvChanged()
        {
            cvAudioNote = "";
            CvForgetResult();
            CvSyncInputs();
            Invalidate();
        }

        void CvShowTab(CvTab tab)
        {
            try
            {
                CvLeft();
                cvTab = tab;
                cvScrollPx = cvScrollGoal = 0;
                cvContentH = 0;
                cvAudioNote = "";
                if (tab != CvTab.Backups) cvPresets = OsuSkinPresetStore.List();
                else cvBackups = OsuSkinBackups.List();
                CvSyncInputs();
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ painting
        void PaintConvert(Graphics g)
        {
            cvSliders.Clear();
            Segmented(g, new Rectangle(CX, S(52), CW, S(30)), new[] { "Mix", "Presets", "Backups" }, (int)cvTab, "cvtab", i => CvShowTab((CvTab)i));
            if (cvTab == CvTab.Mix) PaintCvMix(g);
            else if (cvTab == CvTab.Presets) PaintCvPresets(g);
            else PaintCvBackups(g);
        }

        GraphicsState CvBeginScroll(Graphics g, int top, int bottom, out int y, out int firstHit)
        {
            cvViewTop = top;
            cvViewH = Math.Max(1, bottom - top);
            cvScrollPx = Math.Max(0, Math.Min(cvScrollPx, CvMaxScroll));
            cvScrollGoal = Math.Max(0, Math.Min(cvScrollGoal, CvMaxScroll));
            var state = g.Save();
            g.SetClip(new Rectangle(NavW, top, ContentW, cvViewH));
            y = top - (int)Math.Round(cvScrollPx);
            firstHit = hits.Count;
            return state;
        }

        void CvEndScroll(Graphics g, GraphicsState state, int yEnd, int firstHit)
        {
            cvContentH = yEnd - (cvViewTop - (int)Math.Round(cvScrollPx));
            var view = new Rectangle(NavW, cvViewTop, ContentW, cvViewH);
            for (int k = firstHit; k < hits.Count; k++) hits[k].R = Rectangle.Intersect(hits[k].R, view);
            g.Restore(state);
            if (CvMaxScroll > 0)
            {
                int track = cvViewH - S(8);
                int thumb = Math.Max(S(24), track * cvViewH / Math.Max(1, cvContentH));
                int ty = cvViewTop + S(4) + (int)((long)(track - thumb) * (int)Math.Min(cvScrollPx, CvMaxScroll) / Math.Max(1, CvMaxScroll));
                Theme.Fill(g, new Rectangle(W - S(5), ty, S(3), thumb), Theme.Track, S(2));
            }
            if (cvScrollPx > CvMaxScroll + 0.5f) { cvScrollPx = cvScrollGoal = CvMaxScroll; Invalidate(); }
        }

        void CvLink(Graphics g, string text, int y, string key, Action click, string tipText = null)
        {
            int w = TextRenderer.MeasureText(g, text, fSmall, Size.Empty, Measure).Width + S(6);
            var r = new Rectangle(W - Pad - w, y - S(2), w, S(20));
            TextRenderer.DrawText(g, text, fSmall, r, hover == key ? Theme.Text : Theme.Sub, R);
            AddHit(r, key, click, null, tipText);
        }

        void CvRule(Graphics g, Rectangle card, int y)
        {
            using (var p = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(p, card.X + S(14), y, card.Right - S(14), y);
        }

        void CvCardBox(Graphics g, Rectangle r)
        {
            Theme.Fill(g, r, Theme.Card, S(10));
            Edge(g, r, S(10));
        }

        Bitmap CvThumb(SkinEntry e)
        {
            if (e?.CursorImage == null) return null;
            string key = e.CursorImage + "|" + e.Modified.Ticks;
            if (cvThumbs.TryGetValue(key, out var made)) return made;
            try
            {
                if (new FileInfo(e.CursorImage).Length < 4 * 1024 * 1024)
                    using (var ms = new MemoryStream(File.ReadAllBytes(e.CursorImage)))
                    using (var src = Image.FromStream(ms))
                        if (src.Width > 1 && src.Height > 1)
                        {
                            int px = S(32);
                            made = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                            using (var tg = Graphics.FromImage(made))
                            {
                                tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                tg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                float k = Math.Min(1f, Math.Min(px / (float)src.Width, px / (float)src.Height));
                                float w = src.Width * k, h = src.Height * k;
                                tg.DrawImage(src, new RectangleF((px - w) / 2, (px - h) / 2, w, h));
                            }
                        }
            }
            catch { made = null; }      // a broken picture just shows the letter
            cvThumbs[key] = made;
            return made;
        }

        // ------------------------------------------------------------ Mix
        void PaintCvMix(Graphics g)
        {
            var state = CvBeginScroll(g, S(90), Height - CvBarH, out int y, out int first);

            Section(g, "TARGET", y);
            if (cvTargets.Count > 0) CvLink(g, "Clear", y, "cvclear", () => { cvTargets = new List<SkinEntry>(); CvChanged(); });
            y += S(18);
            y = PaintCvTarget(g, y) + S(8);

            Section(g, "REPLACE", y);
            if (cvPresets.Count > 0)
            {
                int linkY = y;
                CvLink(g, "Use a whole preset", linkY, "cvwhole", () => CvWholePresetMenu(new Rectangle(W - Pad - S(10), linkY, S(10), S(18))));
            }
            y += S(18);
            y = PaintCvSlots(g, y) + S(8);

            Section(g, "TWEAKS", y);
            if (cvTweaks.Any) CvLink(g, "Reset", y, "cvreset", CvResetTweaks);
            y += S(18);
            y = PaintCvTweaks(g, y) + S(8);

            Section(g, "OUTPUT", y);
            y += S(18);
            y = PaintCvOutput(g, y) + S(8);

            CvEndScroll(g, state, y, first);
            if (cvBusy && hits.Count > first) hits.RemoveRange(first, hits.Count - first);     // locked while converting
            PaintCvBar(g);
        }

        int PaintCvTarget(Graphics g, int y)
        {
            var card = new Rectangle(CX, y, CW, S(56));
            Theme.Fill(g, card, hover == "cvtarget" ? Theme.CardHover : Theme.Card, S(10));
            Edge(g, card, S(10));
            var one = cvTargets.Count > 0 ? cvTargets[0] : null;
            var tile = new Rectangle(card.X + S(10), card.Y + S(8), S(40), S(40));
            SkinPickerPopup.Tile(g, tile, one, CvThumb(one), cvTargets.Count > 1 ? cvTargets.Count.ToString() : null, fBold, fIcon, s);

            string title, sub;
            if (cvTargets.Count == 0) { title = "Pick a skin"; sub = "Or drop skin folders or .osk files here"; }
            else if (cvTargets.Count == 1)
            {
                title = one.Name;
                sub = one.Badge + (string.IsNullOrWhiteSpace(one.Author) ? "" : "  ·  by " + one.Author);
            }
            else { title = cvTargets.Count + " skins"; sub = string.Join(", ", cvTargets.Select(t => t.Name)); }
            int tx = tile.Right + S(10), tw = card.Right - S(92) - tx;
            TextRenderer.DrawText(g, title, fBold, new Rectangle(tx, card.Y + S(8), tw, S(21)), Theme.Text, L | Direction(title));
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(tx, card.Y + S(30), tw, S(18)), Theme.Sub, L);

            AddHit(card, "cvtarget", () => CvPickTargets(card), null, "Pick one skin, or tick several to convert them together");
            var browse = new Rectangle(card.Right - S(80), card.Y + S(14), S(68), S(28));
            SmallButton(g, browse, "Browse", "cvbrowse", () => CvBrowse(browse, true, CvAddTargets));
            return card.Bottom;
        }

        int PaintCvSlots(Graphics g, int y)
        {
            int rh = S(38);
            var card = new Rectangle(CX, y, CW, rh * OsuSkinManifest.Parts.Length);
            CvCardBox(g, card);
            for (int i = 0; i < OsuSkinManifest.Parts.Length; i++)
            {
                var part = OsuSkinManifest.Parts[i];
                var r = new Rectangle(card.X, y + i * rh, card.Width, rh);
                if (i > 0) CvRule(g, card, r.Y);
                cvSlots.TryGetValue(part, out var slot);
                TextRenderer.DrawText(g, OsuSkinManifest.Label(part), fBody, new Rectangle(r.X + S(14), r.Y, S(92), r.Height), slot != null ? Theme.Text : Theme.Sub, L);

                if (part == SkinPart.Hitsounds || part == SkinPart.MenuAudio)
                {
                    string source = slot?.Path ?? cvTargets.FirstOrDefault()?.Path;
                    if (source != null)
                    {
                        string key = "cvplay" + (int)part;
                        var p = part;
                        IconButton(g, cvPlaying == key ? GCancel : GPlay, new Rectangle(r.X + S(108), r.Y + S(5), S(28), S(28)), key,
                            () => CvPreview(key, source, p), fIconSmall, cvPlaying == key ? Theme.AccentText : (Color?)null,
                            cvPlaying == key ? "Stop" : slot != null ? "Hear " + slot.Label : "Hear the target's own");
                    }
                }

                var chip = new Rectangle(r.Right - S(12) - S(220), r.Y + S(5), S(220), S(28));
                var which = part;
                DropdownChip(g, chip, slot?.Label ?? "Keep", "cvslot" + (int)part, a => CvSlotMenu(which, a));
                if (slot != null) Theme.Stroke(g, chip, Theme.Accent, S(8), Math.Max(1, s));
            }
            return card.Bottom;
        }

        static readonly string[] CvGroups = { "Audio", "Judgements & HUD", "Cursor", "Colours", "Slim down" };

        int CvGroupCount(int i) => i == 0 ? cvTweaks.AudioCount : i == 1 ? cvTweaks.HudCount : i == 2 ? cvTweaks.CursorCount : i == 3 ? cvTweaks.ColourCount : cvTweaks.SlimCount;
        int CvGroupBody(int i) => S(i == 0 ? 112 : i == 1 ? 138 : i == 2 ? 154 : i == 3 ? 114 : 62);

        int PaintCvTweaks(Graphics g, int y)
        {
            int head = S(36);
            int height = 0;
            for (int i = 0; i < CvGroups.Length; i++) height += head + (cvOpen[i] ? CvGroupBody(i) : 0);
            var card = new Rectangle(CX, y, CW, height);
            CvCardBox(g, card);
            for (int i = 0; i < CvGroups.Length; i++)
            {
                var h = new Rectangle(card.X, y, card.Width, head);
                if (i > 0) CvRule(g, card, y);
                string key = "cvgroup" + i;
                if (hover == key) Theme.Fill(g, Rectangle.Inflate(h, -S(3), -S(3)), Theme.CardHover, S(7));
                TextRenderer.DrawText(g, CvGroups[i], fBody, new Rectangle(h.X + S(14), h.Y, S(200), h.Height), Theme.Text, L);
                int n = CvGroupCount(i);
                if (n > 0) TextRenderer.DrawText(g, n + " on", fSmall, new Rectangle(h.Right - S(104), h.Y, S(64), h.Height), Theme.AccentText, R);
                TextRenderer.DrawText(g, cvOpen[i] ? "" : GChevron, fIconSmall, new Rectangle(h.Right - S(34), h.Y, S(20), h.Height), Theme.Sub, C);
                int idx = i;
                AddHit(h, key, () => { cvOpen[idx] = !cvOpen[idx]; Invalidate(); });
                y += head;
                if (!cvOpen[i]) continue;
                var body = new Rectangle(card.X + S(12), y, card.Width - S(24), CvGroupBody(i));
                if (i == 0) PaintCvAudio(g, body);
                else if (i == 1) PaintCvHud(g, body);
                else if (i == 2) PaintCvCursor(g, body);
                else if (i == 3) PaintCvColours(g, body);
                else PaintCvSlim(g, body);
                y = body.Bottom;
            }
            return card.Bottom;
        }

        // chips two to a row
        void CvChip(Graphics g, Rectangle body, int index, string text, bool on, string key, Action toggle, string tipText = null)
        {
            int gap = S(6), w = (body.Width - gap) / 2;
            var r = new Rectangle(body.X + (index % 2) * (w + gap), body.Y + S(2) + index / 2 * S(33), w, S(28));
            OptionChip(g, r, text, on, key, () => { toggle(); CvChanged(); }, tipText);
        }

        void PaintCvAudio(Graphics g, Rectangle b)
        {
            var t = cvTweaks;
            CvChip(g, b, 0, "Mute combo break", t.MuteComboBreak, "cvmutecombo", () => t.MuteComboBreak = !t.MuteComboBreak);
            CvChip(g, b, 1, "Mute slider sounds", t.MuteSliders, "cvmuteslider", () => t.MuteSliders = !t.MuteSliders, "Slide, tick and slider whistle");
            CvChip(g, b, 2, "Mute fail and spinner", t.MuteFailSection, "cvmutefail", () => t.MuteFailSection = !t.MuteFailSection, "Fail, section pass and fail, spinner sounds");
            CvChip(g, b, 3, "Normalize volume", t.Normalize, "cvnormalize", () => t.Normalize = !t.Normalize, "Brings the loudest hitsound to the same level in every skin");
            CvSlider(g, new Rectangle(b.X, b.Y + S(70), b.Width, S(34)), "Hitsound volume", t.GainDb, -12, 12, 1, 0,
                t.GainDb == 0 ? "0 dB" : (t.GainDb > 0 ? "+" : "") + t.GainDb + " dB", "cvs:gain", v => t.GainDb = v);
        }

        void PaintCvHud(Graphics g, Rectangle b)
        {
            var t = cvTweaks;
            CvChip(g, b, 0, "Hide 50, 100, miss", t.HideLowHits, "cvhidelow", () => t.HideLowHits = !t.HideLowHits);
            CvChip(g, b, 1, "Hide 300s", t.Hide300, "cvhide300", () => t.Hide300 = !t.Hide300);
            CvChip(g, b, 2, "Hide hit lighting", t.HideLighting, "cvhidelight", () => t.HideLighting = !t.HideLighting);
            CvChip(g, b, 3, "Hide combo bursts", t.HideComboBursts, "cvhideburst", () => t.HideComboBursts = !t.HideComboBursts);
            CvChip(g, b, 4, "Hide follow points", t.HideFollowPoints, "cvhidefollow", () => t.HideFollowPoints = !t.HideFollowPoints);
            CvChip(g, b, 5, "Hide slider ends", t.HideSliderEnds, "cvhideend", () => t.HideSliderEnds = !t.HideSliderEnds);
            CvChip(g, b, 6, "Hide health bar", t.HideScorebar, "cvhidebar", () => t.HideScorebar = !t.HideScorebar);
        }

        void PaintCvCursor(Graphics g, Rectangle b)
        {
            var t = cvTweaks;
            CvSlider(g, new Rectangle(b.X, b.Y, b.Width, S(36)), "Cursor size", t.CursorPercent, 50, 200, 5, 100,
                (t.CursorPercent / 100f).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x", "cvs:cursor", v => t.CursorPercent = v);
            var tri = new[] { "Keep", "On", "Off" };
            int y = b.Y + S(38);
            TextRenderer.DrawText(g, "Grow on click", fBody, new Rectangle(b.X + S(2), y, S(130), S(34)), Theme.Text, L);
            Segmented(g, new Rectangle(b.Right - S(180), y + S(2), S(180), S(30)), tri, (int)t.CursorExpand, "cvexpand",
                i => { t.CursorExpand = (TriState)i; CvChanged(); }, null, true);
            y += S(38);
            TextRenderer.DrawText(g, "Rotate", fBody, new Rectangle(b.X + S(2), y, S(130), S(34)), Theme.Text, L);
            Segmented(g, new Rectangle(b.Right - S(180), y + S(2), S(180), S(30)), tri, (int)t.CursorRotate, "cvrotate",
                i => { t.CursorRotate = (TriState)i; CvChanged(); }, null, true);
            var chips = new Rectangle(b.X, y + S(38), b.Width, S(34));
            CvChip(g, chips, 0, "Remove trail", t.NoTrail, "cvnotrail", () => { t.NoTrail = !t.NoTrail; if (t.NoTrail) t.SmoothTrail = false; });
            CvChip(g, chips, 1, "Smooth trail", t.SmoothTrail, "cvsmooth", () => { t.SmoothTrail = !t.SmoothTrail; if (t.SmoothTrail) t.NoTrail = false; }, "The long, unbroken trail");
        }

        void PaintCvColours(Graphics g, Rectangle b)
        {
            var t = cvTweaks;
            TextRenderer.DrawText(g, "Combo colours", fBody, new Rectangle(b.X + S(2), b.Y, S(130), S(36)), Theme.Text, L);
            for (int i = 0; i < 4; i++)
            {
                int n = i;
                var r = new Rectangle(b.Right - S(30) - (3 - i) * S(36), b.Y + S(3), S(30), S(30));
                CvSwatch(g, r, t.Combo[i], "cvcombo" + i, "Combo colour " + (i + 1), c => t.Combo[n] = c);
            }
            CvColourRow(g, new Rectangle(b.X, b.Y + S(38), b.Width, S(36)), "Slider border", t.SliderBorder, "cvborder", c => t.SliderBorder = c);
            CvColourRow(g, new Rectangle(b.X, b.Y + S(74), b.Width, S(36)), "Slider track", t.SliderTrack, "cvtrack", c => t.SliderTrack = c);
        }

        void CvColourRow(Graphics g, Rectangle r, string label, Color? value, string key, Action<Color?> set)
        {
            TextRenderer.DrawText(g, label, fBody, new Rectangle(r.X + S(2), r.Y, S(130), r.Height), Theme.Text, L);
            TextRenderer.DrawText(g, value.HasValue ? Theme.Hex(value.Value) : "Keep", fSmall, new Rectangle(r.Right - S(140), r.Y, S(100), r.Height), Theme.Sub, R);
            CvSwatch(g, new Rectangle(r.Right - S(30), r.Y + S(3), S(30), S(30)), value, key, label, set);
        }

        void CvSwatch(Graphics g, Rectangle r, Color? value, string key, string title, Action<Color?> set)
        {
            bool hot = hover == key;
            if (value.HasValue) Theme.Fill(g, r, value.Value, S(8));
            else Theme.Fill(g, r, hot ? Theme.CardHover : Theme.Field, S(8));
            Theme.Stroke(g, r, hot ? Theme.Text : Theme.Border, S(8), Math.Max(1, s));
            if (!value.HasValue) TextRenderer.DrawText(g, GAdd, fIconSmall, r, Theme.Dim, C);
            AddHit(r, key, () => CvInput(r, title, value.HasValue ? Theme.Hex(value.Value) : "", true,
                    text => { if (Theme.TryHex(text, out var c)) { set(c); CvChanged(); } }, () => { set(null); CvChanged(); }),
                pt => { set(null); CvChanged(); }, title + (value.HasValue ? " · right-click clears" : ""));
        }

        void PaintCvSlim(Graphics g, Rectangle b)
        {
            var t = cvTweaks;
            OptionChip(g, new Rectangle(b.X, b.Y + S(2), b.Width, S(28)), "Remove taiko, catch and mania files", t.StripModes, "cvstrip",
                () => { t.StripModes = !t.StripModes; CvChanged(); }, "For people who only play osu! standard");
            TextRenderer.DrawText(g, "Nested folders and a missing skin.ini are fixed anyway", fSmall,
                new Rectangle(b.X + S(2), b.Y + S(34), b.Width, S(20)), Theme.Dim, L);
        }

        // a slider whose fill grows from its neutral value; right-click goes back to it
        void CvSlider(Graphics g, Rectangle row, string label, int value, int min, int max, int step, int neutral, string valueText, string key, Action<int> set)
        {
            TextRenderer.DrawText(g, label, fBody, new Rectangle(row.X + S(2), row.Y, S(124), row.Height), Theme.Text, L);
            TextRenderer.DrawText(g, valueText, fSmall, new Rectangle(row.Right - S(52), row.Y, S(52), row.Height), value == neutral ? Theme.Sub : Theme.AccentText, R);
            var hit = new Rectangle(row.X + S(126), row.Y + S(5), row.Width - S(184), row.Height - S(10));
            var track = new Rectangle(hit.X + S(7), hit.Y + hit.Height / 2 - S(2), hit.Width - S(14), S(4));
            Theme.Fill(g, track, Theme.Track, S(2));
            int At(int v) => track.X + (int)Math.Round(track.Width * (v - min) / (float)(max - min));
            int a = At(neutral), z = At(value);
            if (a != z) Theme.Fill(g, new Rectangle(Math.Min(a, z), track.Y, Math.Abs(z - a), track.Height), Theme.Accent, S(2));
            bool hot = hover == key || sliderDragKey == key;
            int kr = hot ? S(7) : S(6);
            using (var br = new SolidBrush(hot ? Theme.AccentHover : Theme.Accent)) g.FillEllipse(br, z - kr, track.Y + track.Height / 2 - kr, kr * 2, kr * 2);
            cvSliders[key] = new CvSlide { Track = track, Min = min, Max = max, Step = step, Set = set };
            AddHit(hit, key, null, pt => { set(neutral); CvChanged(); }, null);
        }

        void CvStartSlide(string key, int x)
        {
            if (!cvSliders.TryGetValue(key, out var sl)) return;
            sliderDragKey = key;
            sliderDragRect = sl.Track;
            sliderDragSet = percent =>
            {
                double v = sl.Min + percent / 100.0 * (sl.Max - sl.Min);
                sl.Set(Math.Max(sl.Min, Math.Min(sl.Max, (int)Math.Round(v / sl.Step) * sl.Step)));
                cvResults = null;
                cvMessage = null;
                CvSyncInputs();
            };
            Capture = true;
            ApplySliderX(x);
        }

        void CvResetTweaks()
        {
            var t = cvTweaks;
            t.MuteComboBreak = t.MuteSliders = t.MuteFailSection = t.Normalize = false;
            t.HideLowHits = t.Hide300 = t.HideLighting = t.HideComboBursts = t.HideFollowPoints = t.HideSliderEnds = t.HideScorebar = false;
            t.GainDb = 0;
            t.CursorPercent = 100;
            t.CursorExpand = t.CursorRotate = TriState.Keep;
            t.NoTrail = t.SmoothTrail = t.StripModes = false;
            for (int i = 0; i < t.Combo.Length; i++) t.Combo[i] = null;
            t.SliderBorder = t.SliderTrack = null;
            CvChanged();
        }

        int PaintCvOutput(Graphics g, int y)
        {
            var st = app.S;
            int rh = S(44);
            var card = new Rectangle(CX, y, CW, S(40) + rh * 2);
            CvCardBox(g, card);
            Segmented(g, new Rectangle(card.X + S(8), y + S(6), card.Width - S(16), S(30)), new[] { "New copy", "Replace in place" }, st.CvInPlace ? 1 : 0, "cvmode",
                i => { st.CvInPlace = i == 1; st.Save(); CvChanged(); }, null, true);

            bool stableUsable = !st.CvInPlace && cvStableDir != null;
            var r1 = new Rectangle(card.X, y + S(40), card.Width, rh);
            CvRule(g, card, r1.Y + S(1));
            CvSwitchRow(g, r1, "osu! stable Skins folder",
                st.CvInPlace ? "Not used: the skin itself is changed" : cvStableDir != null ? "Adds the new skin there" : "osu! stable wasn't found",
                "cvstable", stableUsable && st.CvStable, stableUsable, () => st.CvStable = !st.CvStable);

            bool forced = !st.CvInPlace && cvStableDir == null;
            var r2 = new Rectangle(card.X, r1.Bottom, card.Width, rh);
            CvRule(g, card, r2.Y);
            CvSwitchRow(g, r2, "Export .osk", st.CvInPlace ? "Also saves a .osk of the result" : "For lazer or sharing · saved in " + ShortFolder(CvOskDir),
                "cvosk", forced || st.CvOsk, !forced, () => st.CvOsk = !st.CvOsk);

            string hint = st.CvInPlace ? "A backup is saved first. Undo it any time in Backups"
                : stableUsable && st.CvStable ? "In osu! stable, press Ctrl+Shift+Alt+S to reload skins" : "Open the .osk to import it into osu!";
            TextRenderer.DrawText(g, hint, fSmall, new Rectangle(CX + S(2), card.Bottom + S(5), CW - S(4), S(18)), Theme.Dim, L);
            return card.Bottom + S(23);
        }

        void CvSwitchRow(Graphics g, Rectangle r, string title, string sub, string key, bool on, bool enabled, Action flip)
        {
            bool hot = enabled && hover == key;
            if (hot) Theme.Fill(g, Rectangle.Inflate(r, -S(3), -S(3)), Theme.CardHover, S(7));
            TextRenderer.DrawText(g, title, fBody, new Rectangle(r.X + S(14), r.Y + S(4), r.Width - S(78), S(20)), enabled ? Theme.Text : Theme.Dim, L);
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(78), S(17)), enabled ? Theme.Sub : Theme.Dim, LPath);
            Switch(g, new Rectangle(r.Right - S(50), r.Y + (r.Height - S(20)) / 2, S(36), S(20)), on, hot);
            if (enabled) AddHit(r, key, () => { flip(); app.S.Save(); CvChanged(); });
        }

        // ------------------------------------------------------------ Mix: the bar that stays put
        ConvertRequest CvRequest()
        {
            var st = app.S;
            return new ConvertRequest
            {
                Targets = cvTargets.Select(t => t.Path).ToList(),
                Slots = new Dictionary<SkinPart, SkinSlot>(cvSlots),
                Tweaks = cvTweaks,
                InPlace = st.CvInPlace,
                Name = cvTargets.Count == 1 ? cvName?.Text.Trim() : null,
                ToStable = !st.CvInPlace && st.CvStable && cvStableDir != null,
                ToOsk = st.CvOsk || (!st.CvInPlace && cvStableDir == null),
                StableSkinsDir = cvStableDir,
                OskDir = CvOskDir,
                FfmpegExe = CvFfmpeg
            };
        }

        string CvChangeList()
        {
            var parts = OsuSkinManifest.Parts.Where(cvSlots.ContainsKey).Select(x => OsuSkinManifest.ShortLabel(x) == "UI" ? "UI" : OsuSkinManifest.ShortLabel(x).ToLowerInvariant()).ToList();
            string what = parts.Count == 0 ? "" : "Swaps " + string.Join(", ", parts);
            int n = cvTweaks.Total;
            if (n > 0) what += (what.Length > 0 ? "  ·  " : "") + n + (n == 1 ? " tweak" : " tweaks");
            return what;
        }

        void PaintCvBar(Graphics g)
        {
            int top = Height - CvBarH;
            using (var p = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(p, NavW, top, W, top);
            var line = new Rectangle(CX + S(2), top + S(8), CW - S(4), S(20));
            var button = new Rectangle(CX, top + S(74), CW, S(40));

            if (cvBusy)
            {
                TextRenderer.DrawText(g, cvStatus, fBody, line, Theme.Text, L);
                var bar = new Rectangle(CX, top + S(46), CW, S(6));
                Theme.Fill(g, bar, Theme.Track, S(3));
                Theme.Fill(g, new RectangleF(bar.X, bar.Y, (float)(bar.Width * Math.Max(0.03, Math.Min(1, cvProgress))), bar.Height), Theme.Accent, S(3));
                Button(g, button, "Cancel", GCancel, "cvcancel", () => { cvCts?.Cancel(); cvStatus = "Canceling…"; Invalidate(); }, false);
                return;
            }

            if (cvResults != null || cvMessage != null)
            {
                PaintCvDone(g, top, line, button);
                return;
            }

            var r = CvRequest();
            string problem = OsuSkinConverter.Problem(r);
            string what = cvAudioNote.Length > 0 ? cvAudioNote : problem ?? CvChangeList();
            TextRenderer.DrawText(g, what, fSmall, line, problem != null || cvAudioNote.Length > 0 ? Theme.Sub : Theme.Text, L);

            var field = CvNameField;
            if (CvShowsName)
            {
                Theme.Fill(g, field, Theme.Field, S(9));
                Edge(g, field, S(9));
                if (cvName.Focused) Theme.Stroke(g, field, Theme.Accent, S(9), Math.Max(1, s));
            }
            else
            {
                string detail = cvTargets.Count == 0 ? (cvScanning ? "Looking for your skins…" : cvLibrary.Count + " skins found")
                    : cvTargets.Count == 1 ? "Changes " + cvTargets[0].Name + " itself"
                    : r.InPlace ? "Changes all " + cvTargets.Count + " skins themselves"
                    : "Makes " + cvTargets.Count + " copies, like " + OsuSkinConverter.AutoName(r, cvTargets[0].Name);
                TextRenderer.DrawText(g, detail, fSmall, new Rectangle(field.X + S(2), field.Y, field.Width - S(4), field.Height), Theme.Dim, L);
            }

            // saving the mix needs no target: it is what gets swapped and tweaked
            int saveW = S(118), gap = S(6);
            var save = new Rectangle(button.X, button.Y, saveW, button.Height);
            Button(g, save, cvPresetBusy ? "Saving" : "Save preset", null, "cvsavemix", () => CvAskSaveMix(button), false,
                !cvPresetBusy && (cvSlots.Count > 0 || cvTweaks.Any), true, tipText: "Keep these picks and tweaks as a preset");
            string label = cvTargets.Count > 1 ? "Convert " + cvTargets.Count + " skins" : "Convert";
            Button(g, new Rectangle(save.Right + gap, button.Y, button.Width - saveW - gap, button.Height), label, GCheck, "cvgo", StartConvert, true, problem == null);
        }

        string CvMixName()
        {
            var labels = cvSlots.Values.Select(x => x.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string wanted = cvSlots.Count == 0 ? "My tweaks" : labels.Count == 1 ? labels[0] + " mix" : "My mix";
            if (wanted.Length > 70) wanted = "My mix";
            string name = wanted;
            for (int i = 2; cvPresets.Any(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)); i++) name = wanted + " " + i;
            return name;
        }

        void CvAskSaveMix(Rectangle anchor)
        {
            cvPresets = OsuSkinPresetStore.List();
            CvInput(anchor, "Save mix as preset", CvMixName(), false, CvSaveMix, null);
        }

        async void CvSaveMix(string name)
        {
            if (cvPresetBusy || (cvSlots.Count == 0 && !cvTweaks.Any)) return;
            var cts = new CancellationTokenSource();
            cvPresetCts = cts;
            cvPresetBusy = true;
            cvAudioNote = "Saving preset…";
            Invalidate();
            try
            {
                var slots = new Dictionary<SkinPart, SkinSlot>(cvSlots);
                var tweaks = cvTweaks.Clone();
                var made = await Task.Run(() => OsuSkinPresetStore.SaveMix(slots, tweaks, name, cts.Token));
                cvAudioNote = "Saved " + made.Name + ". It's in Presets";
            }
            catch (OperationCanceledException) { cvAudioNote = "Canceled"; }
            catch (Exception ex) { Log.Crash(ex); cvAudioNote = ex.Message; }
            finally
            {
                cvPresetBusy = false;
                cts.Dispose();
                if (cvPresetCts == cts) cvPresetCts = null;
                if (!IsDisposed) { cvPresets = OsuSkinPresetStore.List(); Invalidate(); }
            }
        }

        void PaintCvDone(Graphics g, int top, Rectangle line, Rectangle button)
        {
            var done = cvResults?.Where(x => x.Ok).ToList() ?? new List<ConvertResult>();
            var failed = cvResults?.Where(x => !x.Ok).ToList() ?? new List<ConvertResult>();
            string head, sub = "";
            bool bad = false;
            if (cvResults == null) { head = cvMessage; bad = cvMessageError; }
            else if (done.Count == 0) { head = "Couldn't convert " + (failed.Count == 1 ? failed[0].Name : failed.Count + " skins"); sub = failed.FirstOrDefault()?.Error ?? ""; bad = true; }
            else
            {
                bool inPlace = done[0].Backup != null;
                head = failed.Count > 0 ? done.Count + " of " + cvResults.Count + " done" : done.Count == 1 ? (inPlace ? "Updated " : "Made ") + done[0].Name : done.Count + " skins done";
                var note = done.SelectMany(x => x.Notes).FirstOrDefault();
                sub = failed.Count > 0 ? failed[0].Name + ": " + failed[0].Error
                    : note ?? (inPlace ? "The old one is in Backups" : done.Any(x => x.FolderPath != null) ? "In osu! press Ctrl+Shift+Alt+S to reload" : "Open the .osk to import it");
            }
            TextRenderer.DrawText(g, head, fBold, new Rectangle(line.X, line.Y, line.Width - S(30), line.Height), bad ? Theme.Red : Theme.Green, L);
            IconButton(g, GCancel, new Rectangle(W - Pad - S(26), line.Y - S(3), S(26), S(26)), "cvdismiss", () => CvForgetResult(), fIconSmall, tipText: "Back");
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(line.X, top + S(34), line.Width, S(34)), Theme.Sub, LWrap);

            if (done.Count == 0) { Button(g, button, "Back", GBack, "cvback", () => CvForgetResult(), false); return; }
            var first = done[0];
            var osk = done.FirstOrDefault(x => x.OskPath != null)?.OskPath;
            int gap = S(6), w = (button.Width - gap * 2) / 3;
            Button(g, new Rectangle(button.X, button.Y, w, button.Height), "Open .osk", GPlay, "cvopenosk", () => app.OpenFile(osk), false, osk != null, true,
                tipText: "Imports it into osu!");
            Button(g, new Rectangle(button.X + w + gap, button.Y, w, button.Height), "Folder", GFolder, "cvopendir", () => CvOpenResult(first), false, true, true);
            Button(g, new Rectangle(button.X + (w + gap) * 2, button.Y, button.Width - (w + gap) * 2, button.Height), "Use in Render", null, "cvuse", () => CvUseInRender(first), true, true, true);
        }

        void CvOpenResult(ConvertResult r)
        {
            if (r.FolderPath != null) app.ShowFileInFolder(null, r.FolderPath);
            else app.ShowFileInFolder(r.OskPath, CvOskDir);
        }

        void CvUseInRender(ConvertResult r)
        {
            app.S.OsuSkin = r.Name;
            app.S.Save();
            ShowOsuView("render");
            cachedSkins = OsuPaths.ListSkins(OsuPaths.DetectStableRoot(app.S.OsuStableDir), OsuEngine.CachedSkinsDir, OsuPaths.DetectLazerRoot(app.S.OsuLazerDir));
            EnsurePickedSkinExtractedAsync(r.Name);
        }

        async void StartConvert()
        {
            if (cvBusy || cvRestoring) return;
            var r = CvRequest();
            if (OsuSkinConverter.Problem(r) != null) { Invalidate(); return; }
            var cts = new CancellationTokenSource();
            cvCts = cts;
            cvBusy = true;
            cvResults = null;
            cvMessage = null;
            cvStatus = "Starting…";
            cvProgress = 0;
            if (cvPlaying != null) { OsuSkinAudio.Stop(); cvPlaying = null; }
            CvClosePopup();
            CvSyncInputs();
            Invalidate();
            try
            {
                var work = Task.Run(() => OsuSkinConverter.Run(r, (msg, p) => CvPost(() => { if (cvBusy) { cvStatus = msg; cvProgress = p; Invalidate(); } }), cts.Token));
                cvWork = work;
                var results = await work;
                cvResults = results;
                CvAfterConvert(results);
            }
            catch (OperationCanceledException) { cvMessage = "Canceled"; cvMessageError = false; }
            catch (Exception ex) { Log.Crash(ex); cvMessage = ex.Message; cvMessageError = true; }
            finally
            {
                bool canceled = cts.IsCancellationRequested;
                cvBusy = false;
                cvWork = null;
                cts.Dispose();
                if (cvCts == cts) cvCts = null;
                try
                {
                    if (!IsDisposed)
                    {
                        cvBackups = OsuSkinBackups.List();
                        if (Visible && OsuConvertView) ScanSkins();
                        CvSyncInputs();
                        Invalidate();
                        if (!canceled) CvTellHidden();
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
        }

        void CvAfterConvert(List<ConvertResult> results)
        {
            foreach (var r in results.Where(x => x.Ok && x.OskPath != null && x.FolderPath == null)) CvForgetExtraction(r.Name, r.Target);
            if (results.Any(x => x.Ok) && cvName.Text.Length > 0) cvName.Text = "";
        }

        // Pour's unpacked copy of a .osk that just changed would be stale: Render unpacks it again
        static void CvForgetExtraction(string skinName, string keep)
        {
            try
            {
                string dir = Path.Combine(OsuEngine.CachedSkinsDir, skinName);
                if (Directory.Exists(dir) && !dir.Equals(keep, StringComparison.OrdinalIgnoreCase)) OsuSkinBackups.Trash(dir);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ picking skins
        void CvMenu(Rectangle anchor, List<DropdownItem> items, int selected, int width, Action<int> pick)
        {
            CvClosePopup();
            SuppressHide = true;
            var pop = new DropdownPopup(items, selected, width, PointToScreen(new Point(anchor.Right - width, anchor.Bottom + S(4))), s,
                i => { try { pick(i); } catch (Exception ex) { Log.Crash(ex); } },
                () => { SuppressHide = false; if (Visible) Activate(); });
            pop.Show(this);
        }

        void CvPicker(Rectangle anchor, bool multi, IEnumerable<SkinEntry> selected, Action<List<SkinEntry>> set, Action<List<SkinEntry>> add)
        {
            CvClosePopup();
            SuppressHide = true;
            SkinPickerPopup pop = null;
            pop = new SkinPickerPopup(cvLibrary, selected, multi, PointToScreen(new Point(CX, Math.Min(anchor.Bottom + S(4), S(110)))), CW, s, CvThumb,
                list => { try { set(list); CvChanged(); } catch (Exception ex) { Log.Crash(ex); } },
                () => CvPost(() => CvBrowse(anchor, multi, add)),
                () => { if (cvPopup == pop) cvPopup = null; SuppressHide = false; if (Visible) Activate(); })
            { Scanning = cvScanning };
            cvPopup = pop;
            pop.Show(this);
        }

        void CvPickTargets(Rectangle anchor) => CvPicker(anchor, true, cvTargets, list => cvTargets = list, CvAddTargets);

        void CvAddTargets(List<SkinEntry> more) =>
            cvTargets = cvTargets.Concat(more).GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();

        void CvBrowse(Rectangle anchor, bool multi, Action<List<SkinEntry>> add)
        {
            CvMenu(anchor, new List<DropdownItem> { new DropdownItem("Browse file…"), new DropdownItem("Browse folder…") }, -1, S(170),
                i => { if (i == 0) CvBrowseFile(multi, add); else CvBrowseFolder(add); });
        }

        void CvBrowseFile(bool multi, Action<List<SkinEntry>> add)
        {
            try
            {
                using (var d = new OpenFileDialog { Title = "Pick an osu! skin", Filter = "osu! skin (*.osk;*.zip)|*.osk;*.zip", Multiselect = multi, CheckFileExists = true })
                {
                    if (cvStableDir != null) d.InitialDirectory = cvStableDir;
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK) CvAddPaths(d.FileNames.ToList(), add);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void CvBrowseFolder(Action<List<SkinEntry>> add)
        {
            try
            {
                using (var d = new FolderBrowserDialog { Description = "Pick one osu! skin folder", ShowNewFolderButton = false })
                {
                    if (cvStableDir != null) d.SelectedPath = cvStableDir;
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res != DialogResult.OK) return;
                    if (CvLooksLikeSkin(d.SelectedPath)) CvAddPaths(new List<string> { d.SelectedPath }, add);
                    else { cvAudioNote = cvPresetNote = "That folder isn't a skin"; cvPresetError = true; CvForgetResult(); Invalidate(); }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // skin files right inside, or one folder deeper (Skin\Skin): never a whole folder full of skins
        internal static bool CvLooksLikeSkin(string dir)
        {
            try
            {
                for (int depth = 0; depth < 4; depth++)
                {
                    if (Directory.EnumerateFiles(dir).Any(OsuPaths.IsSkinAssetFile)) return true;
                    var subs = Directory.EnumerateDirectories(dir).Where(d => !Path.GetFileName(d).Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                    if (subs.Count != 1) return false;
                    dir = subs[0];
                }
            }
            catch { }
            return false;
        }

        internal static List<string> CvDroppable(string[] files)
        {
            var found = new List<string>();
            foreach (var f in files ?? new string[0])
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (Directory.Exists(f) ? CvLooksLikeSkin(f) : (ext == ".osk" || ext == ".zip") && File.Exists(f)) found.Add(f);
            }
            return found;
        }

        void CvDrop(string[] files)
        {
            var paths = CvDroppable(files);
            if (paths.Count == 0 || cvBusy) return;
            if (cvTab == CvTab.Presets) CvAddPaths(paths, list => cvPresetSource = list[0]);
            else
            {
                if (cvTab != CvTab.Mix) CvShowTab(CvTab.Mix);
                CvAddPaths(paths, CvAddTargets);
            }
        }

        async void CvAddPaths(List<string> paths, Action<List<SkinEntry>> add)
        {
            try
            {
                var entries = paths.Select(p => cvLibrary.FirstOrDefault(x => x.Path.Equals(Path.GetFullPath(p), StringComparison.OrdinalIgnoreCase)) ?? SkinEntry.From(p)).ToList();
                add(entries);
                CvChanged();
                await Task.Run(() => entries.ForEach(OsuSkinLibrary.Describe));
                if (!IsDisposed) Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void CvSlotMenu(SkinPart part, Rectangle anchor)
        {
            cvPresets = OsuSkinPresetStore.List();
            var usable = cvPresets.Where(p => (p.Parts & part) != 0).ToList();
            var items = new List<DropdownItem> { new DropdownItem("Keep") };
            items.AddRange(usable.Select((p, i) => new DropdownItem(p.Name, "Preset", i == 0)));
            items.Add(new DropdownItem("From a skin…", null, true));
            cvSlots.TryGetValue(part, out var now);
            int sel = now == null ? 0 : usable.FindIndex(p => p.Dir.Equals(now.Path, StringComparison.OrdinalIgnoreCase)) + 1;
            if (now != null && sel == 0) sel = items.Count - 1;
            CvMenu(anchor, items, sel, S(250), i =>
            {
                if (i == 0) cvSlots.Remove(part);
                else if (i <= usable.Count) cvSlots[part] = new SkinSlot(usable[i - 1].Dir, usable[i - 1].Name);
                else
                {
                    Action<List<SkinEntry>> use = list => { if (list.Count > 0) cvSlots[part] = new SkinSlot(list[0].Path, list[0].Name); };
                    CvPicker(anchor, false, null, use, use);
                }
                CvChanged();
            });
        }

        void CvWholePresetMenu(Rectangle anchor)
        {
            var list = cvPresets.ToList();
            CvMenu(anchor, list.Select(p => new DropdownItem(p.Name, p.Mix ? "Mix" : CvPartsBadge(p.Parts))).ToList(), -1, S(290), i => CvUsePreset(list[i]));
        }

        static string CvPartsBadge(SkinPart parts)
        {
            var chosen = OsuSkinManifest.Parts.Where(p => (parts & p) != 0).ToList();
            return chosen.Count == 1 ? OsuSkinManifest.ShortLabel(chosen[0]) : chosen.Count + " groups";
        }

        void CvUsePreset(SkinPreset p)
        {
            // a saved mix comes back exactly: other groups return to Keep and the tweaks are its own
            if (p.Mix)
            {
                cvSlots.Clear();
                cvTweaks.CopyFrom(p.Tweaks ?? new TweakSet());
            }
            foreach (var part in OsuSkinManifest.Parts.Where(x => (p.Parts & x) != 0)) cvSlots[part] = new SkinSlot(p.Dir, p.Name);
            CvChanged();
        }

        void CvPreview(string key, string source, SkinPart part)
        {
            if (cvPlaying == key) { OsuSkinAudio.Stop(); cvPlaying = null; Invalidate(); return; }
            cvPlaying = key;
            cvAudioNote = "";
            OsuSkinAudio.Play(source, CvFfmpeg, part, message => CvPost(() =>
            {
                if (cvPlaying != key) return;
                cvPlaying = null;
                if (message != null) { cvAudioNote = message; cvPresetNote = message; cvPresetError = false; }
                Invalidate();
            }));
            Invalidate();
        }

        void CvInput(Rectangle anchor, string title, string value, bool colour, Action<string> done, Action clear)
        {
            CvClosePopup();
            SuppressHide = true;
            InputPopup pop = null;
            pop = new InputPopup(title, value, colour, PointToScreen(new Point(anchor.Right, anchor.Bottom + S(4))), s,
                text => { try { done(text); } catch (Exception ex) { Log.Crash(ex); } },
                clear == null ? (Action)null : () => { try { clear(); } catch (Exception ex) { Log.Crash(ex); } },
                () => { if (cvPopup == pop) cvPopup = null; SuppressHide = false; if (Visible) Activate(); });
            cvPopup = pop;
            pop.Show(this);
        }

        // ------------------------------------------------------------ Presets
        void PaintCvPresets(Graphics g)
        {
            Section(g, "SAVE A PRESET", S(90));
            var card = CvPresetCard;
            CvCardBox(g, card);

            TextRenderer.DrawText(g, "From", fBody, new Rectangle(card.X + S(14), card.Y + S(8), S(48), S(28)), Theme.Text, L);
            var chip = new Rectangle(card.X + S(66), card.Y + S(8), card.Width - S(66) - S(88), S(28));
            DropdownChip(g, chip, cvPresetSource?.Name ?? "Pick a skin", "cvsource", a =>
            {
                Action<List<SkinEntry>> use = list => { if (list.Count > 0) cvPresetSource = list[0]; };
                CvPicker(a, false, null, use, use);
            });
            var browse = new Rectangle(card.Right - S(80), card.Y + S(8), S(68), S(28));
            SmallButton(g, browse, "Browse", "cvsourcebrowse", () => CvBrowse(browse, false, list => { if (list.Count > 0) cvPresetSource = list[0]; }));

            int gap = S(6), w = (card.Width - S(24) - gap * 2) / 3;
            for (int i = 0; i < OsuSkinManifest.Parts.Length; i++)
            {
                var part = OsuSkinManifest.Parts[i];
                var r = new Rectangle(card.X + S(12) + (i % 3) * (w + gap), card.Y + S(46) + (i / 3) * S(33), w, S(28));
                OptionChip(g, r, OsuSkinManifest.Label(part), (cvPresetParts & part) != 0, "cvpart" + (int)part,
                    () => { cvPresetParts ^= part; cvPresetNote = ""; CvSyncInputs(); Invalidate(); });
            }

            var field = CvPresetNameField;
            Theme.Fill(g, field, Theme.Field, S(9));
            Theme.Stroke(g, field, cvPresetName.Focused ? Theme.Accent : Theme.Border, S(9), Math.Max(1, s));
            Button(g, new Rectangle(card.Right - S(92), field.Y, S(80), field.Height), cvPresetBusy ? "Saving" : "Save", null, "cvsave", SavePreset, true,
                !cvPresetBusy && cvPresetSource != null && cvPresetParts != SkinPart.None, true);

            int listLabel = card.Bottom + S(10);
            Section(g, cvPresets.Count > 0 ? "PRESETS  " + cvPresets.Count : "PRESETS", listLabel);
            var state = CvBeginScroll(g, listLabel + S(20), Height - FooterH, out int y, out int first);
            if (cvPresets.Count == 0)
                TextRenderer.DrawText(g, "No presets yet. Strip one from a skin above", fBody, new Rectangle(CX, y + S(20), CW, S(24)), Theme.Dim, C);
            foreach (var p in cvPresets)
            {
                var r = new Rectangle(CX, y, CW, S(50));
                if (r.Bottom >= cvViewTop && r.Y <= cvViewTop + cvViewH) PaintCvPresetRow(g, p, r);
                y += S(54);
            }
            CvEndScroll(g, state, y, first);

            string note = cvPresetNote.Length > 0 ? cvPresetNote : cvPresets.Count > 0 ? "Click a preset to use it in Mix" : "Drop a skin here to take parts from it";
            TextRenderer.DrawText(g, note, fSmall, new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), cvPresetError && cvPresetNote.Length > 0 ? Theme.Red : Theme.Dim, L);
        }

        void PaintCvPresetRow(Graphics g, SkinPreset p, Rectangle r)
        {
            string key = "cvpreset" + p.Id;
            bool hot = hover != null && (hover == key || hover == key + ":more" || hover == key + ":play");
            Theme.Fill(g, r, hot ? Theme.CardHover : Theme.Card, S(9));
            Edge(g, r, S(9));
            AddHit(r, key, () => { CvUsePreset(p); CvShowTab(CvTab.Mix); });
            bool audio = (p.Parts & (SkinPart.Hitsounds | SkinPart.MenuAudio)) != 0;
            int right = r.Right - S(40) - (audio ? S(32) : 0);
            TextRenderer.DrawText(g, p.Name, fBody, new Rectangle(r.X + S(12), r.Y + S(5), right - r.X - S(16), S(21)), Theme.Text, L | Direction(p.Name));
            string groups = p.Parts == SkinPart.All ? "All five groups" : string.Join(", ", OsuSkinManifest.Parts.Where(x => (p.Parts & x) != 0).Select(OsuSkinManifest.ShortLabel));
            int tweaked = p.Tweaks?.Total ?? 0;
            string tweakText = tweaked == 0 ? "" : tweaked + (tweaked == 1 ? " tweak" : " tweaks");
            string sub = p.Mix
                ? string.Join("  ·  ", new[] { "Mix", groups, tweakText, p.Source.Length > 0 ? "from " + p.Source : "" }.Where(x => x.Length > 0))
                : groups + "  ·  " + p.Files + (p.Files == 1 ? " file" : " files") + "  ·  from " + p.Source;
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(r.X + S(12), r.Y + S(27), right - r.X - S(16), S(17)), Theme.Sub, L);
            if (audio)
            {
                string play = key + ":play";
                var part = (p.Parts & SkinPart.Hitsounds) != 0 ? SkinPart.Hitsounds : SkinPart.MenuAudio;
                IconButton(g, cvPlaying == play ? GCancel : GPlay, new Rectangle(r.Right - S(68), r.Y + S(11), S(28), S(28)), play,
                    () => CvPreview(play, p.Dir, part), fIconSmall, cvPlaying == play ? Theme.AccentText : (Color?)null, "Hear it");
            }
            var more = new Rectangle(r.Right - S(36), r.Y + S(11), S(28), S(28));
            IconButton(g, GMore, more, key + ":more", () => CvPresetMenu(p, more), fIconSmall, tipText: "More");
        }

        void CvPresetMenu(SkinPreset p, Rectangle anchor)
        {
            var items = new List<DropdownItem>
            {
                new DropdownItem("Use in Mix"), new DropdownItem("Rename"), new DropdownItem("Duplicate"),
                new DropdownItem("Export .osk"), new DropdownItem("Open folder"), new DropdownItem("Delete", null, true)
            };
            CvMenu(anchor, items, -1, S(170), i =>
            {
                if (i == 0) { CvUsePreset(p); CvShowTab(CvTab.Mix); }
                else if (i == 1) CvPost(() => CvInput(anchor, "Rename preset", p.Name, false, name => CvPresetDo(() =>
                {
                    OsuSkinPresetStore.Rename(p, name);
                    foreach (var part in cvSlots.Where(kv => kv.Value.Path.Equals(p.Dir, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
                        cvSlots[part] = new SkinSlot(p.Dir, p.Name);
                }, "Renamed"), null));
                else if (i == 2) CvPresetDo(() => OsuSkinPresetStore.Duplicate(p), "Duplicated");
                else if (i == 3) CvExportPreset(p);
                else if (i == 4) app.ShowFileInFolder(null, p.Dir);
                else CvPresetDo(() =>
                {
                    OsuSkinPresetStore.Delete(p);
                    foreach (var part in cvSlots.Where(kv => kv.Value.Path.Equals(p.Dir, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
                        cvSlots.Remove(part);
                }, "Moved to the Recycle Bin");
            });
        }

        void CvPresetDo(Action work, string done)
        {
            if (cvBusy) { cvPresetNote = "Wait for the conversion to finish"; cvPresetError = false; Invalidate(); return; }
            try { work(); cvPresetNote = done; cvPresetError = false; }
            catch (Exception ex) { Log.Crash(ex); cvPresetNote = ex.Message; cvPresetError = true; }
            cvPresets = OsuSkinPresetStore.List();
            CvForgetResult();
            Invalidate();
        }

        async void CvExportPreset(SkinPreset p)
        {
            cvPresetNote = "Packing…";
            cvPresetError = false;
            Invalidate();
            var cts = new CancellationTokenSource();
            cvPresetCts = cts;
            try
            {
                string dir = CvOskDir;
                string ffmpeg = CvFfmpeg;
                string made = await Task.Run(() => OsuSkinPresetStore.ExportOsk(p, dir, cts.Token, ffmpeg));
                cvPresetNote = "Exported " + Path.GetFileName(made);
                if (Visible) app.ShowFileInFolder(made, dir);
            }
            catch (OperationCanceledException) { cvPresetNote = "Canceled"; }
            catch (Exception ex) { Log.Crash(ex); cvPresetNote = ex.Message; cvPresetError = true; }
            finally { cts.Dispose(); if (cvPresetCts == cts) cvPresetCts = null; if (!IsDisposed) Invalidate(); }
        }

        async void SavePreset()
        {
            if (cvPresetBusy || cvPresetSource == null || cvPresetParts == SkinPart.None) return;
            var cts = new CancellationTokenSource();
            cvPresetCts = cts;
            cvPresetBusy = true;
            cvPresetNote = "Saving…";
            cvPresetError = false;
            Invalidate();
            try
            {
                string source = cvPresetSource.Path, name = cvPresetName.Text;
                var parts = cvPresetParts;
                var made = await Task.Run(() => OsuSkinPresetStore.Strip(source, parts, name, cts.Token));
                cvPresetNote = "Saved " + made.Name + " · " + made.Files + (made.Files == 1 ? " file" : " files");
                cvPresetName.Text = "";
            }
            catch (OperationCanceledException) { cvPresetNote = "Canceled"; }
            catch (Exception ex) { Log.Crash(ex); cvPresetNote = ex.Message; cvPresetError = true; }
            finally
            {
                cvPresetBusy = false;
                cts.Dispose();
                if (cvPresetCts == cts) cvPresetCts = null;
                if (!IsDisposed) { cvPresets = OsuSkinPresetStore.List(); CvSyncInputs(); Invalidate(); }
            }
        }

        // ------------------------------------------------------------ Backups
        void PaintCvBackups(Graphics g)
        {
            Section(g, cvBackups.Count > 0 ? "BACKUPS  " + cvBackups.Count : "BACKUPS", S(90));
            var state = CvBeginScroll(g, S(110), Height - FooterH, out int y, out int first);
            if (cvBackups.Count == 0)
            {
                TextRenderer.DrawText(g, "No backups yet", fBody, new Rectangle(CX, y + S(24), CW, S(24)), Theme.Dim, C);
                TextRenderer.DrawText(g, "A skin changed in place is saved here first", fSmall, new Rectangle(CX, y + S(50), CW, S(20)), Theme.Dim, C);
            }
            foreach (var b in cvBackups)
            {
                var r = new Rectangle(CX, y, CW, S(50));
                y += S(54);
                if (r.Bottom < cvViewTop || r.Y > cvViewTop + cvViewH) continue;
                CvCardBox(g, r);
                string key = "cvbackup" + Path.GetFileName(b.Dir);
                TextRenderer.DrawText(g, b.Name, fBody, new Rectangle(r.X + S(12), r.Y + S(5), r.Width - S(132), S(21)), Theme.Text, L | Direction(b.Name ?? ""));
                TextRenderer.DrawText(g, b.Created.ToString("MMM d, HH:mm") + "  ·  " + (b.IsFolder ? "skin folder" : ".osk file") + (b.Bytes > 0 ? "  ·  " + Fmt.Size(b.Bytes) : ""), fSmall,
                    new Rectangle(r.X + S(12), r.Y + S(27), r.Width - S(132), S(17)), Theme.Sub, L);
                var backup = b;
                SmallButton(g, new Rectangle(r.Right - S(112), r.Y + S(11), S(70), S(28)), "Restore", key, () => RestoreBackup(backup));
                var more = new Rectangle(r.Right - S(36), r.Y + S(11), S(28), S(28));
                IconButton(g, GMore, more, key + ":more", () => CvBackupMenu(backup, more), fIconSmall, tipText: "More");
            }
            CvEndScroll(g, state, y, first);

            string note = cvBackupNote.Length > 0 ? cvBackupNote : "Restore puts the skin back exactly as it was";
            TextRenderer.DrawText(g, note, fSmall, new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), cvBackupError && cvBackupNote.Length > 0 ? Theme.Red : Theme.Dim, L);
        }

        void CvBackupMenu(SkinBackup b, Rectangle anchor)
        {
            CvMenu(anchor, new List<DropdownItem> { new DropdownItem("Open folder"), new DropdownItem("Delete backup", null, true) }, -1, S(170), i =>
            {
                if (i == 0) { app.ShowFileInFolder(null, b.Dir); return; }
                if (cvBusy || cvRestoring) return;
                try { OsuSkinBackups.Delete(b); cvBackupNote = "Moved to the Recycle Bin"; cvBackupError = false; }
                catch (Exception ex) { Log.Crash(ex); cvBackupNote = ex.Message; cvBackupError = true; }
                cvBackups = OsuSkinBackups.List();
                Invalidate();
            });
        }

        async void RestoreBackup(SkinBackup b)
        {
            if (cvBusy || cvRestoring) return;
            cvRestoring = true;
            cvBackupNote = "Restoring " + b.Name + "…";
            cvBackupError = false;
            Invalidate();
            try
            {
                await Task.Run(() => OsuSkinBackups.Restore(b));
                if (!b.IsFolder) CvForgetExtraction(b.Name, b.Original);
                cvBackupNote = "Restored " + b.Name + ". What was there is in the Recycle Bin";
            }
            catch (Exception ex) { Log.Crash(ex); cvBackupNote = ex.Message; cvBackupError = true; }
            finally { cvRestoring = false; if (!IsDisposed) Invalidate(); }
        }

        // ------------------------------------------------------------ test harness
        internal void CvShowTabForTest(CvTab tab) => CvShowTab(tab);
        internal void CvSetLibraryForTest(List<SkinEntry> list, string stableSkinsDir)
        {
            cvStableDir = stableSkinsDir;
            CvSetLibrary(list);
        }
        internal void CvSetTargetsForTest(params SkinEntry[] targets) { cvTargets = targets.ToList(); CvChanged(); }
        internal void CvSetSlotForTest(SkinPart part, string path, string label) { cvSlots[part] = new SkinSlot(path, label); CvChanged(); }
        internal void CvSetPresetSourceForTest(SkinEntry e) { cvPresetSource = e; CvSyncInputs(); Invalidate(); }
        internal void CvOpenGroupForTest(int i, bool open) { cvOpen[i] = open; Invalidate(); }
        internal void CvScrollForTest(int px) { cvScrollPx = cvScrollGoal = px; Invalidate(); }
        internal TweakSet CvTweaksForTest => cvTweaks;
        internal CancellationTokenSource CvRunForTest => cvCts;
        internal void CvSaveMixForTest(string name) => CvSaveMix(name);
        internal void CvClearSlotForTest(SkinPart part) { cvSlots.Remove(part); CvChanged(); }
        internal string CvMixNameForTest => CvMixName();
        internal bool CvSavingForTest => cvPresetBusy;
        internal ConvertRequest CvRequestForTest => CvRequest();
        internal void CvSetResultsForTest(List<ConvertResult> results) { cvResults = results; CvSyncInputs(); Invalidate(); }
        internal void CvSetBusyForTest(bool busy, string status = "", double progress = 0)
        {
            cvBusy = busy; cvStatus = status; cvProgress = progress; CvSyncInputs(); Invalidate();
        }
        internal int CvMaxScrollForTest => CvMaxScroll;
        internal Rectangle CvListForTest => new Rectangle(NavW, cvViewTop, ContentW, cvViewH);
    }

    // ---------------------------------------------------------------- pick skins: search, cursor pictures, badges, ticks for a batch
    sealed class SkinPickerPopup : Form
    {
        readonly float s;
        readonly bool multi;
        List<SkinEntry> all, shown;
        readonly List<SkinEntry> picked;
        readonly TextBox search;
        readonly Func<SkinEntry, Bitmap> thumb;
        readonly Action<List<SkinEntry>> done;
        readonly Action browse, closed;
        readonly Font fBody, fBold, fSmall, fIcon;
        readonly Timer scrollAnim = new Timer { Interval = 15 };
        float scrollPx, scrollGoal;
        int hover = -1;
        string hoverButton;
        bool finished;
        public bool Scanning;

        int S(float v) => (int)Math.Round(v * s);
        int RowH => S(44);
        Rectangle SearchBox => new Rectangle(S(8), S(8), Width - S(16), S(32));
        Rectangle List => new Rectangle(S(4), S(46), Width - S(8), Height - S(46) - S(46));
        Rectangle BrowseLink => new Rectangle(S(12), Height - S(40), S(170), S(32));
        Rectangle UseButton => new Rectangle(Width - S(132), Height - S(40), S(124), S(32));
        int MaxScroll => Math.Max(0, shown.Count * RowH - List.Height);

        public SkinPickerPopup(List<SkinEntry> items, IEnumerable<SkinEntry> selected, bool multi, Point at, int width, float scale,
            Func<SkinEntry, Bitmap> thumb, Action<List<SkinEntry>> done, Action browse, Action closed)
        {
            s = scale;
            this.multi = multi;
            this.thumb = thumb;
            this.done = done;
            this.browse = browse;
            this.closed = closed;
            picked = selected?.ToList() ?? new List<SkinEntry>();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.MenuBack;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fBody = Theme.Ui(9.5f);
            fBold = Theme.UiBold(9.5f);
            fSmall = Theme.Ui(8.25f);
            fIcon = new Font(Theme.IconFont, 9f);

            var wa = Screen.FromPoint(at).WorkingArea;
            int height = Math.Min(S(46) + RowH * 8 + S(46), wa.Height - S(16));
            Bounds = new Rectangle(Math.Max(wa.Left + S(4), Math.Min(at.X, wa.Right - width - S(4))),
                Math.Max(wa.Top + S(4), Math.Min(at.Y, wa.Bottom - height - S(4))), width, height);

            search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody };
            search.HandleCreated += (o, e) => Native.SendMessage(search.Handle, 0x1501, (IntPtr)1, "Search by name or author");
            search.TextChanged += (o, e) => { try { scrollPx = scrollGoal = 0; Filter(); } catch (Exception ex) { Log.Crash(ex); } };
            var box = SearchBox;
            search.SetBounds(box.X + S(10), box.Y + (box.Height - search.PreferredHeight) / 2, box.Width - S(20), search.PreferredHeight);
            Controls.Add(search);

            scrollAnim.Tick += (o, e) =>
            {
                float d = scrollGoal - scrollPx;
                if (Math.Abs(d) < 0.6f) { scrollPx = scrollGoal; scrollAnim.Stop(); }
                else scrollPx += d * 0.3f;
                Invalidate();
            };
            all = items;
            Filter();
        }

        public void SetItems(List<SkinEntry> items, bool scanning)
        {
            all = items;
            Scanning = scanning;
            Filter();
        }

        void Filter()
        {
            // skins already ticked stay on top, including ones browsed from elsewhere
            var extra = picked.Where(p => !all.Any(a => Same(a, p)));
            shown = extra.Concat(all).Where(e => e.Matches(search.Text)).ToList();
            hover = -1;
            scrollGoal = Math.Min(scrollGoal, MaxScroll);
            scrollPx = Math.Min(scrollPx, MaxScroll);
            Invalidate();
        }

        static bool Same(SkinEntry a, SkinEntry b) => a.Path.Equals(b.Path, StringComparison.OrdinalIgnoreCase);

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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            search.Focus();
        }

        public void Cancel() => Finish(false);

        void Finish(bool apply)
        {
            if (finished) return;
            finished = true;
            scrollAnim.Stop();
            var result = apply ? picked.ToList() : null;
            try { Close(); } catch { }
            closed?.Invoke();
            if (result != null) done?.Invoke(result);
        }

        // clicking away keeps the ticks; Esc throws them away
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Finish(multi);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; Finish(false); }
            else if (e.KeyCode == Keys.Enter)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (!multi) Choose(hover >= 0 ? hover : 0);
                else { if (hover >= 0) Choose(hover); else Finish(true); }
            }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
            {
                e.Handled = e.SuppressKeyPress = true;
                if (shown.Count == 0) return;
                hover = Math.Max(0, Math.Min(shown.Count - 1, hover + (e.KeyCode == Keys.Down ? 1 : -1)));
                if (hover * RowH < scrollGoal) scrollGoal = hover * RowH;
                else if ((hover + 1) * RowH > scrollGoal + List.Height) scrollGoal = (hover + 1) * RowH - List.Height;
                if (!scrollAnim.Enabled) scrollAnim.Start();
                Invalidate();
            }
            base.OnKeyDown(e);
        }

        void Choose(int i)
        {
            if (i < 0 || i >= shown.Count) return;
            var e = shown[i];
            if (!multi) { picked.Clear(); picked.Add(e); Finish(true); return; }
            int at = picked.FindIndex(p => Same(p, e));
            if (at >= 0) picked.RemoveAt(at); else picked.Add(e);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scrollGoal = Math.Max(0, Math.Min(MaxScroll, scrollGoal - e.Delta * RowH / 120f));
            if (!scrollAnim.Enabled) scrollAnim.Start();
        }

        int RowAt(Point p)
        {
            if (!List.Contains(p)) return -1;
            int i = (p.Y - List.Y + (int)Math.Round(scrollPx)) / RowH;
            return i >= 0 && i < shown.Count ? i : -1;
        }

        string ButtonAt(Point p) => BrowseLink.Contains(p) ? "browse" : multi && UseButton.Contains(p) ? "use" : null;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = RowAt(e.Location);
            string b = ButtonAt(e.Location);
            if (h == hover && b == hoverButton) return;
            hover = h;
            hoverButton = b;
            Cursor = h >= 0 || b != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover == -1 && hoverButton == null) return;
            hover = -1;
            hoverButton = null;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            try
            {
                string b = ButtonAt(e.Location);
                if (b == "use") Finish(true);
                else if (b == "browse") { var go = browse; Finish(multi); go?.Invoke(); }
                else Choose(RowAt(e.Location));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // a skin's cursor on a dark tile (most cursors are light), or its first letter
        public static void Tile(Graphics g, Rectangle r, SkinEntry e, Bitmap picture, string count, Font letter, Font icon, float s)
        {
            Theme.Fill(g, r, Theme.IsLight ? Color.FromArgb(66, 56, 53) : Theme.Field, 8 * s);
            const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
            var ink = Theme.IsLight ? Color.White : Theme.Sub;
            if (count != null) TextRenderer.DrawText(g, count, letter, r, ink, mid);
            else if (picture != null)
            {
                int side = Math.Min(r.Width, r.Height) - (int)(6 * s);
                g.DrawImage(picture, new Rectangle(r.X + (r.Width - side) / 2, r.Y + (r.Height - side) / 2, side, side));
            }
            else if (e == null) TextRenderer.DrawText(g, "", icon, r, ink, mid);
            else TextRenderer.DrawText(g, e.Name.Length > 0 ? char.ConvertFromUtf32(char.ConvertToUtf32(e.Name, 0)).ToUpperInvariant() : "?", letter, r, ink, mid);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Theme.MenuBack);
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Theme.Border, S(8), Math.Max(1, s));
                const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
                const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

                Theme.Fill(g, SearchBox, Theme.Field, S(8));
                Theme.Stroke(g, SearchBox, Theme.Border, S(8), Math.Max(1, s));
                var list = List;
                var state = g.Save();
                g.SetClip(list);
                int off = (int)Math.Round(scrollPx);
                if (shown.Count == 0)
                    TextRenderer.DrawText(g, Scanning ? "Looking for your skins…" : all.Count == 0 ? "No skins found. Browse for one below" : "Nothing matches", fBody,
                        new Rectangle(list.X, list.Y + S(20), list.Width, S(24)), Theme.Dim, mid);
                for (int i = Math.Max(0, off / RowH); i < shown.Count; i++)
                {
                    int y = list.Y + i * RowH - off;
                    if (y > list.Bottom) break;
                    var item = shown[i];
                    var r = new Rectangle(list.X, y, list.Width - (MaxScroll > 0 ? S(7) : 0), RowH);
                    if (i == hover) Theme.Fill(g, Rectangle.Inflate(r, 0, -S(1)), Theme.MenuHi, S(7));
                    bool on = picked.Any(p => Same(p, item));
                    int x = r.X + S(6);
                    if (multi)
                    {
                        var check = new Rectangle(x + S(2), y + (RowH - S(18)) / 2, S(18), S(18));
                        if (on) { Theme.Fill(g, check, Theme.Accent, S(5)); TextRenderer.DrawText(g, "", fIcon, check, Theme.OnAccent, mid); }
                        else Theme.Stroke(g, check, Theme.Dim, S(5), Math.Max(1, s));
                        x += S(30);
                    }
                    var tile = new Rectangle(x, y + S(4), S(36), S(36));
                    Tile(g, tile, item, thumb(item), null, fBold, fIcon, s);

                    int bw = TextRenderer.MeasureText(g, item.Badge, fSmall, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + S(12);
                    var badge = new Rectangle(r.Right - bw - S(6), y + (RowH - S(18)) / 2, bw, S(18));
                    Theme.Fill(g, badge, Theme.Field, S(5));
                    TextRenderer.DrawText(g, item.Badge, fSmall, badge, Theme.Sub, mid);

                    int tx = tile.Right + S(9), tw = Math.Max(1, badge.X - S(8) - tx);
                    string sub = !string.IsNullOrWhiteSpace(item.Author) ? "by " + item.Author : "";
                    if (!string.IsNullOrWhiteSpace(item.IniName) && !item.IniName.Equals(item.Name, StringComparison.OrdinalIgnoreCase))
                        sub = item.IniName + (sub.Length > 0 ? "  ·  " + sub : "");
                    if (sub.Length == 0) TextRenderer.DrawText(g, item.Name, fBody, new Rectangle(tx, y, tw, RowH), Theme.Text, left);
                    else
                    {
                        TextRenderer.DrawText(g, item.Name, fBody, new Rectangle(tx, y + S(4), tw, S(19)), Theme.Text, left);
                        TextRenderer.DrawText(g, sub, fSmall, new Rectangle(tx, y + S(23), tw, S(17)), Theme.Dim, left);
                    }
                }
                g.Restore(state);
                if (MaxScroll > 0)
                {
                    int th = Math.Max(S(20), list.Height * list.Height / (shown.Count * RowH));
                    int ty = list.Y + (int)((long)(list.Height - th) * off / MaxScroll);
                    Theme.Fill(g, new Rectangle(Width - S(7), ty, S(3), th), Theme.Track, S(2));
                }

                using (var pen = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(pen, S(8), Height - S(46), Width - S(8), Height - S(46));
                TextRenderer.DrawText(g, "Browse file or folder…", fBody, BrowseLink, hoverButton == "browse" ? Theme.Text : Theme.Sub, left);
                if (multi)
                {
                    var u = UseButton;
                    Theme.Fill(g, u, hoverButton == "use" ? Theme.AccentHover : Theme.Accent, S(8));
                    TextRenderer.DrawText(g, picked.Count == 1 ? "Use 1 skin" : "Use " + picked.Count + " skins", fBold, u, Theme.OnAccent, mid);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { scrollAnim.Dispose(); fBody.Dispose(); fBold.Dispose(); fSmall.Dispose(); fIcon.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- one line of input: a new name, or a colour
    sealed class InputPopup : Form
    {
        static readonly int[] Swatches = { 0xFF5C9E, 0xF25F5C, 0xFF8A3D, 0xF2C14E, 0x5FD068, 0x3DDBB0, 0x4CA8FF, 0xB07CFF, 0xFFFFFF, 0xC8C8C8, 0x787878, 0x000000 };

        readonly float s;
        readonly bool colour;
        readonly string title;
        readonly TextBox box;
        readonly Action<string> done;
        readonly Action clear, closed;
        readonly Font fBody, fBold, fSmall;
        string hover;
        bool finished, bad;

        int S(float v) => (int)Math.Round(v * s);
        Rectangle Field => new Rectangle(S(10), S(34), Width - S(20), S(32));
        Rectangle Swatch(int i) => new Rectangle(S(10) + (i % 6) * ((Width - S(20) - S(28)) / 5), S(74) + (i / 6) * S(34), S(28), S(28));
        Rectangle Ok => new Rectangle(Width - S(90), Height - S(40), S(80), S(30));
        Rectangle ClearButton => new Rectangle(S(10), Height - S(40), S(70), S(30));

        public InputPopup(string title, string value, bool colour, Point rightTop, float scale, Action<string> done, Action clear, Action closed)
        {
            s = scale;
            this.title = title;
            this.colour = colour;
            this.done = done;
            this.clear = clear;
            this.closed = closed;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.MenuBack;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fBody = Theme.Ui(9.5f);
            fBold = Theme.UiBold(9.5f);
            fSmall = Theme.Ui(8.75f);

            int width = S(264), height = S(colour ? 188 : 118);
            var wa = Screen.FromPoint(rightTop).WorkingArea;
            int y = rightTop.Y + height <= wa.Bottom - S(4) ? rightTop.Y : Math.Max(wa.Top + S(4), rightTop.Y - height - S(40));
            Bounds = new Rectangle(Math.Max(wa.Left + S(4), Math.Min(rightTop.X - width, wa.Right - width - S(4))), y, width, height);

            box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fBody, Text = value ?? "", MaxLength = colour ? 7 : 80 };
            if (colour) box.HandleCreated += (o, e) => Native.SendMessage(box.Handle, 0x1501, (IntPtr)1, "#FF5C9E");
            box.TextChanged += (o, e) => { bad = false; Invalidate(); };
            var f = Field;
            int left = f.X + S(colour ? 36 : 10);
            box.SetBounds(left, f.Y + (f.Height - box.PreferredHeight) / 2, f.Right - S(10) - left, box.PreferredHeight);
            Controls.Add(box);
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            box.Focus();
            box.SelectAll();
        }

        public void Cancel() => Finish(null);

        void Finish(Action then)
        {
            if (finished) return;
            finished = true;
            try { Close(); } catch { }
            closed?.Invoke();
            then?.Invoke();
        }

        void Accept()
        {
            string text = box.Text.Trim();
            if (colour ? !Theme.TryHex(text, out _) : text.Length == 0) { bad = true; Invalidate(); return; }
            Finish(() => done?.Invoke(text));
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Finish(null);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; Finish(null); }
            else if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Accept(); }
            base.OnKeyDown(e);
        }

        string At(Point p)
        {
            if (Ok.Contains(p)) return "ok";
            if (clear != null && ClearButton.Contains(p)) return "clear";
            if (colour) for (int i = 0; i < Swatches.Length; i++) if (Swatch(i).Contains(p)) return "c" + i;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string h = At(e.Location);
            if (h == hover) return;
            hover = h;
            Cursor = h != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            try
            {
                string h = At(e.Location);
                if (h == "ok") Accept();
                else if (h == "clear") Finish(clear);
                else if (h != null) { int v = Swatches[int.Parse(h.Substring(1))]; Finish(() => done?.Invoke("#" + v.ToString("X6"))); }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Theme.MenuBack);
                Theme.Stroke(g, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Theme.Border, S(8), Math.Max(1, s));
                const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
                const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g, title, fBold, new Rectangle(S(12), S(6), Width - S(24), S(24)), Theme.Text, left);
                var f = Field;
                Theme.Fill(g, f, Theme.Field, S(8));
                Theme.Stroke(g, f, bad ? Theme.Red : Theme.Accent, S(8), Math.Max(1, s));
                if (colour)
                {
                    var preview = new Rectangle(f.X + S(7), f.Y + S(6), S(20), S(20));
                    if (Theme.TryHex(box.Text, out var c)) Theme.Fill(g, preview, c, S(5));
                    Theme.Stroke(g, preview, Theme.Border, S(5), Math.Max(1, s));
                    for (int i = 0; i < Swatches.Length; i++)
                    {
                        var r = Swatch(i);
                        Theme.Fill(g, r, Color.FromArgb(255, Color.FromArgb(Swatches[i])), S(8));
                        Theme.Stroke(g, r, hover == "c" + i ? Theme.Text : Theme.Border, S(8), Math.Max(1, s));
                    }
                }
                if (clear != null)
                {
                    var cr = ClearButton;
                    Theme.Fill(g, cr, hover == "clear" ? Theme.Selected : Theme.Field, S(7));
                    TextRenderer.DrawText(g, "Keep", fSmall, cr, Theme.Text, mid);
                }
                var ok = Ok;
                Theme.Fill(g, ok, hover == "ok" ? Theme.AccentHover : Theme.Accent, S(7));
                TextRenderer.DrawText(g, "OK", fBold, ok, Theme.OnAccent, mid);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fBody.Dispose(); fBold.Dispose(); fSmall.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
