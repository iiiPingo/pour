using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Pour
{
    // the BeatSnap tab of the osu! page: pick a map, change its speed and difficulty, make the new difficulty
    partial class PourPanel
    {
        const string GOpenLink = "", GLock = "", GUnlock = "";

        sealed class BsSlide { public Rectangle Track; public int Min, Max, Step, Value; public Action<int> Set; }

        readonly BsEditor bsEd = new BsEditor();
        readonly Dictionary<string, BsSlide> bsSliders = new Dictionary<string, BsSlide>();
        List<BsDiff> bsDiffs = new List<BsDiff>();
        string bsDir, bsMsg;
        bool bsMsgErr, bsInit, bsLoading, bsBusy;
        int bsLoadId, bsStarId, bsOldStarId;
        double bsOldStars, bsNewStars;
        Bitmap bsBg;
        string bsStatus = "";
        double bsProgress;
        BsResult bsResult;
        string bsFail;
        CancellationTokenSource bsCts;
        Task bsWork;
        Timer bsStarTimer;
        BsWatcher bsWatch;
        BsClient bsSource;          // where the picked map lives: stable (Songs folder), lazer (staged copy) or a file
        bool bsTriedLatest, bsSetBusy;
        internal BsLink? BsLinkOverride { get; set; }     // tests: show a state without a game
        BsLink BsLinkNow => BsLinkOverride ?? bsWatch?.Link ?? BsLink.Waiting;

        bool OsuBeatSnapView => activePage == NavPage.Osu && app.S.OsuView == "beatsnap";
        static string BsFfmpeg => Path.Combine(Tools.FfmpegDir, "ffmpeg.exe");
        string BsSongs => OsuPaths.ResolveSongsDir(app.S.OsuStableDir);
        string BsOszDir => Path.Combine(OsuPaths.OsuOutputDir(app.S.Folder), "beatsnap");
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------ lifecycle
        void BsShown()
        {
            try
            {
                if (!bsInit) { bsInit = true; BsStore.Load(bsEd); }
                if (!BsScanOff) BsWatching(true);
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        internal static bool BsScanOff = false;      // tests: never walk the real Songs folder or look for a game

        // follows the map selected in osu! while this tab is on screen
        void BsWatching(bool on)
        {
            if (on)
            {
                if (bsWatch == null)
                {
                    bsWatch = new BsWatcher(exe => exe != null ? OsuInstalls.SongsDir(Path.GetDirectoryName(exe)) : BsSongs);
                    bsWatch.Selected += (path, client) => BsPost(() => BsSelectedInGame(path, client));
                    bsWatch.LinkChanged += () => BsPost(BsLinkChanged);
                    bsWatch.Start();
                }
                bsWatch.Paused = bsBusy;
                bsWatch.Active = true;
            }
            else if (bsWatch != null) bsWatch.Active = false;
        }

        // the tab was left or Pour was put away
        void BsLeft() { if (bsWatch != null) bsWatch.Active = false; }

        void BsSelectedInGame(string path, BsClient client)
        {
            if (IsDisposed || bsBusy || !OsuBeatSnapView) return;
            // the same map again (after a map was made, or the tab was reopened) must not undo what was set
            if (bsEd.Ready && string.Equals(Path.GetFullPath(path), bsEd.Original.Filename, StringComparison.OrdinalIgnoreCase)) return;
            BsOpen(path, client);
        }

        void BsLinkChanged()
        {
            if (IsDisposed) return;
            // no game: the newest map in the Songs folder is a sensible start
            if (bsWatch.Link == BsLink.Waiting && !bsEd.Ready && !bsLoading && !bsTriedLatest) { bsTriedLatest = true; BsLatest(); }
            Invalidate();
        }

        bool BsLinkBusy => bsWatch != null && OsuBeatSnapView && bsWatch.Link == BsLink.LazerStarting;
        // the Download tosu banner: until tosu is here, unless osu! stable (which needs no helper) is what is followed
        bool BsAskHelper => !BsTosuInstaller.Ready && BsLinkNow != BsLink.Stable && BsLinkNow != BsLink.StableError;

        // tosu was downloaded, removed or failed (any thread): once it is here the watcher starts it right away
        void TosuChanged() => BsPost(() => { if (BsTosuInstaller.Ready) bsWatch?.Retry(); Invalidate(); });

        // Download / Retry, or the progress while it works. Settings and the BeatSnap banner share it
        void TosuButton(Graphics g, Rectangle r, string key, string label = "Download")
        {
            var ph = BsTosuInstaller.Phase;
            if (ph == TosuPhase.Downloading)
            {
                Theme.Fill(g, r, Theme.Field, S(7));
                Edge(g, r, S(7));
                TextRenderer.DrawText(g, BsTosuInstaller.Percent >= 0 ? BsTosuInstaller.Percent + "%" : "…", fSmall, r, Theme.Dim, C);
            }
            else SmallButton(g, r, ph == TosuPhase.Failed ? "Retry" : label, key, BsTosuInstaller.Download);
        }

        // Settings row: Download tosu / progress / Installed + Remove
        void PaintTosuRow(Graphics g, Rectangle r)
        {
            var ph = BsTosuInstaller.Phase;
            bool installed = BsTosuInstaller.IsInstalled, failed = ph == TosuPhase.Failed;
            string sub = ph == TosuPhase.Downloading ? "Downloading tosu…" + (BsTosuInstaller.Percent >= 0 ? " " + BsTosuInstaller.Percent + "%" : "")
                : ph == TosuPhase.Removing ? "Removing…" : failed ? BsTosuInstaller.Error : installed ? "Installed" : "Requires tosu (~50 MB), not installed";
            RowText(g, r, "Live beatmap detection", failed ? "" : sub, S(92));
            if (failed) TextRenderer.DrawText(g, sub, fSmall, new Rectangle(r.X + S(14), r.Y + S(23), r.Width - S(106), S(17)), Theme.Red, LPath);
            var btn = new Rectangle(r.Right - S(84), r.Y + S(7), S(72), S(28));
            if (installed && ph != TosuPhase.Downloading && ph != TosuPhase.Removing)
                SmallButton(g, btn, "Remove", "tosuremove", () => BsTosuInstaller.Remove(() => bsWatch?.StopHelper()));
            else if (ph == TosuPhase.Removing) { Theme.Fill(g, btn, Theme.Field, S(7)); Edge(g, btn, S(7)); TextRenderer.DrawText(g, "…", fSmall, btn, Theme.Dim, C); }
            else TosuButton(g, btn, "tosudownload");
        }

        internal void ShowBeatSnapResults() => ShowOsuView("beatsnap");

        // Pour is exiting: a running export is canceled and gets a moment to remove its temporary files
        void BsStop()
        {
            try
            {
                bsLoadId++;
                bsStarId++;
                bsOldStarId++;
                bsWatch?.Dispose();
                bsWatch = null;
                bsStarTimer?.Stop();
                bsCts?.Cancel();
                try { bsWork?.Wait(5000); } catch (AggregateException) { }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        internal double BeatSnapProgress => bsBusy ? Math.Max(0, Math.Min(1, bsProgress)) : -1;

        void BsPersist() => BsStore.Save(bsEd);

        // anything about the next map changed
        void BsEdited()
        {
            if (bsBusy) return;
            bsResult = null;
            bsFail = null;
            bsStarTimer = bsStarTimer ?? NewStarTimer();
            bsStarTimer.Stop();
            bsStarTimer.Start();
            Invalidate();
        }

        Timer NewStarTimer()
        {
            var t = new Timer { Interval = 180 };
            t.Tick += (o, e) => { t.Stop(); BsStars(false); };
            return t;
        }

        void BsChanged() { BsEdited(); BsPersist(); }

        // ------------------------------------------------------------ opening a map
        async void BsLatest()
        {
            try
            {
                string songs = BsSongs;
                bsLoading = true;
                Invalidate();
                string path = await Task.Run(() => BsLoader.Latest(songs));
                bsLoading = false;
                if (IsDisposed) return;
                if (path != null && !bsEd.Ready) BsOpen(path);
                else if (path == null) { bsMsg = songs == null ? "Waiting for osu!: pick a map in song select, or Browse" : "No maps in the Songs folder yet"; bsMsgErr = false; Invalidate(); }
                else Invalidate();
            }
            catch (Exception ex) { bsLoading = false; Log.Crash(ex); }
        }

        async void BsOpen(string path, BsClient client = BsClient.None)
        {
            if (bsBusy) return;
            int id = ++bsLoadId;
            bsLoading = true;
            bsMsg = null;
            Invalidate();
            try
            {
                var res = await Task.Run(() => BsLoader.Resolve(path));
                if (id != bsLoadId || IsDisposed) return;
                bsLoading = false;
                string err = res.Map == null ? res.Error ?? "Couldn't open that" : bsEd.Load(res.Map);
                if (err != null)
                {
                    // the map that was loaded (and what was set on it) stays; the reason shows where it can be seen
                    if (bsEd.Ready) bsFail = err;
                    else { bsMsg = err; bsMsgErr = true; }
                    Invalidate();
                    return;
                }
                bsDir = res.Dir;
                bsSource = client != BsClient.None ? client : BsStager.IsStaged(res.Dir) ? BsClient.Lazer : BsExport.Inside(res.Dir, BsSongs) ? BsClient.Stable : BsClient.None;
                bsDiffs = res.Diffs;
                BsRateDiffs(res.Dir);
                bsMsg = null;
                bsResult = null;
                bsFail = null;
                bsOldStars = bsNewStars = 0;
                cvScrollPx = cvScrollGoal = 0;
                BsLoadBg(res.Map);
                Invalidate();
                BsStars(true);
                BsStars(false);
            }
            catch (Exception ex) { Log.Crash(ex); bsMsg = ex.Message; bsMsgErr = true; }
            finally { if (id == bsLoadId) { bsLoading = false; if (!IsDisposed) Invalidate(); } }
        }

        void BsLoadBg(BsMap m)
        {
            var old = bsBg;
            bsBg = null;
            try
            {
                string file = m.Background;
                if (!string.IsNullOrEmpty(file) && bsDir != null)
                {
                    string full = Path.Combine(bsDir, file);
                    if (File.Exists(full) && new FileInfo(full).Length < 8 * 1024 * 1024)
                        using (var ms = new MemoryStream(File.ReadAllBytes(full)))
                        using (var src = Image.FromStream(ms))
                        {
                            int px = S(40);
                            var b = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                            using (var tg = Graphics.FromImage(b))
                            {
                                tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                float k = Math.Max(px / (float)src.Width, px / (float)src.Height);
                                float w = src.Width * k, h = src.Height * k;
                                tg.DrawImage(src, new RectangleF((px - w) / 2, (px - h) / 2, w, h));
                            }
                            bsBg = b;
                        }
                }
            }
            catch { bsBg = null; }
            old?.Dispose();
        }

        // star rating, newest request wins; the old (unchanged) map is rated once per load
        async void BsStars(bool original)
        {
            try
            {
                if (!bsEd.Ready) return;
                int id = original ? ++bsOldStarId : ++bsStarId;
                var map = original ? bsEd.Original : bsEd.New.Clone();
                double stars = await Task.Run(() => BsOppai.Stars(map));
                if (id != (original ? bsOldStarId : bsStarId)) return;      // a newer map or change came meanwhile
                if (IsDisposed || !bsEd.Ready) return;
                if (original) bsOldStars = stars; else bsNewStars = stars;
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ files
        internal static string BsDroppable(string[] files)
        {
            foreach (var f in files ?? new string[0])
            {
                try
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (Directory.Exists(f) ? Directory.EnumerateFiles(f, "*.osu").Any() : (ext == ".osu" || ext == ".osz") && File.Exists(f)) return f;
                }
                catch { }
            }
            return null;
        }

        void BsBrowseMenu(Rectangle anchor)
        {
            CvMenu(anchor, new List<DropdownItem> { new DropdownItem("Latest map in Songs"), new DropdownItem("Browse .osu or .osz…"), new DropdownItem("Browse map folder…") }, -1, S(210),
                i => { if (i == 0) BsLatest(); else if (i == 1) BsBrowseFile(); else BsBrowseFolder(); });
        }

        void BsBrowseFile()
        {
            try
            {
                using (var d = new OpenFileDialog { Title = "Pick an osu! beatmap", Filter = "osu! beatmap (*.osu;*.osz)|*.osu;*.osz", CheckFileExists = true })
                {
                    string songs = BsSongs;
                    if (songs != null) d.InitialDirectory = songs;
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK) BsOpen(d.FileName);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void BsBrowseFolder()
        {
            try
            {
                using (var d = new FolderBrowserDialog { Description = "Pick one beatmap folder", ShowNewFolderButton = false })
                {
                    string songs = BsSongs;
                    if (songs != null) d.SelectedPath = songs;
                    var res = WhilePicking(() => d.ShowDialog(this));
                    Activate();
                    if (res == DialogResult.OK) BsOpen(d.SelectedPath);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the list is easiest to hardest: ratings arrive a moment after the map is shown
        async void BsRateDiffs(string dir)
        {
            try
            {
                var before = bsDiffs;
                var list = before.ToList();
                var rated = await Task.Run(() => BsLoader.Rate(list));
                if (IsDisposed || dir != bsDir || !ReferenceEquals(bsDiffs, before)) return;     // the list changed meanwhile (lazer's set was read)
                bsDiffs = rated;
                Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // lazer's selection arrives as one difficulty: the rest of its set is read from lazer's database when the list is opened
        async void BsDiffClick(Rectangle anchor)
        {
            try
            {
                string note = null;
                if (bsSource == BsClient.Lazer && bsDiffs.Count <= 1 && bsEd.Ready)
                {
                    if (bsSetBusy) return;
                    bsSetBusy = true;
                    Invalidate();
                    string dir = bsDir, md5 = BsLazerMounts.Md5(bsEd.Original.Filename), files = bsWatch?.LastFilesFolder;
                    string error = "";
                    List<BsDiff> found = null;
                    int n = await Task.Run(() =>
                    {
                        int c = BsStager.StageSetFrom(dir, md5, files, out string e);
                        error = e;
                        if (c >= 0) found = BsLoader.Rate(BsLoader.Diffs(dir));
                        return c;
                    });
                    bsSetBusy = false;
                    if (IsDisposed || dir != bsDir) return;
                    if (n < 0) note = "Couldn't list the other difficulties: " + error;
                    else bsDiffs = found;
                    Invalidate();
                }
                BsDiffMenu(anchor, note);
            }
            catch (Exception ex) { bsSetBusy = false; Log.Crash(ex); }
        }

        void BsDiffMenu(Rectangle anchor, string note = null)
        {
            string cur = bsEd.Original?.Filename ?? "";
            var items = bsDiffs.Select(d => new DropdownItem(d.Version, d.Stars > 0 ? d.Stars.ToString("0.00", Inv) + " ★" : d.Generated ? "BeatSnap" : BsModeName(d.Mode))).ToList();
            int sel = bsDiffs.FindIndex(d => string.Equals(Path.GetFullPath(d.Path), cur, StringComparison.OrdinalIgnoreCase));
            if (note != null) items.Add(new DropdownItem(note.Length > 70 ? note.Substring(0, 70) + "…" : note, null, true));
            CvMenu(anchor, items, sel, S(300), i => { if (i < bsDiffs.Count) BsOpen(bsDiffs[i].Path); });
        }

        static string BsModeName(BsMode m) => m == BsMode.Taiko ? "Taiko" : m == BsMode.Catch ? "Catch" : m == BsMode.Mania ? "Mania" : "osu!";

        // ------------------------------------------------------------ painting
        void PaintBeatSnap(Graphics g)
        {
            bsSliders.Clear();
            var ed = bsEd;
            PaintBsLink(g);
            var state = CvBeginScroll(g, S(78), Height - CvBarH, out int y, out int first);

            if (BsAskHelper) y = PaintBsHelper(g, y) + S(10);
            Section(g, "BEATMAP", y);
            y += S(18);
            y = PaintBsMap(g, y) + S(8);

            if (ed.Ready)
            {
                Section(g, "SPEED", y);
                if (Math.Abs(ed.Rate - 1m) > 0.0001m || ed.BpmLocked) CvLink(g, "Reset", y, "bsreset", BsReset, "Back to the original map");
                y += S(18);
                y = PaintBsSpeed(g, y) + S(8);

                Section(g, "DIFFICULTY", y);
                y += S(18);
                y = PaintBsDifficulty(g, y) + S(8);

                Section(g, "OPTIONS", y);
                y += S(18);
                y = PaintBsOptions(g, y) + S(8);

                Section(g, "PRESETS", y);
                y += S(18);
                y = PaintBsPresets(g, y) + S(6);
                y = PaintBsCredit(g, y) + S(4);
            }
            else
            {
                string line = bsLoading ? "Opening…" : "Make a practice difficulty: change the speed, HP, CS, AR and OD of any map.";
                TextRenderer.DrawText(g, line, fSmall, new Rectangle(CX + S(2), y, CW - S(4), S(36)), Theme.Dim, LWrap);
                y += S(40);
                y = PaintBsCredit(g, y) + S(4);
            }

            CvEndScroll(g, state, y, first);
            if (bsBusy && hits.Count > first) hits.RemoveRange(first, hits.Count - first);      // locked while working
            PaintBsBar(g);
        }

        // a small pill: which game is followed (Lazer, Stable) or Waiting, with what is going on beside it
        void PaintBsLink(Graphics g)
        {
            var link = BsLinkNow;
            string word = link == BsLink.Stable || link == BsLink.StableError ? "Stable" : link == BsLink.Waiting ? "Waiting" : "Lazer";
            bool live = link == BsLink.Stable || link == BsLink.Lazer;
            Color dot = live ? Theme.Green : link == BsLink.LazerStarting || link == BsLink.LazerNeedsHelper ? Theme.Accent : link == BsLink.LazerNoTosu || link == BsLink.StableError ? Theme.Red : Theme.Dim;
            string detail = live ? "following song select" : link == BsLink.Waiting ? "start osu!, or Browse for a map"
                : link == BsLink.LazerNeedsHelper ? "needs tosu to follow it" : bsWatch?.Text ?? "";
            int tw = TextRenderer.MeasureText(g, word, fSmall, Size.Empty, Measure).Width;
            var pill = new Rectangle(CX, S(51), S(34) + tw, S(22));
            Theme.Fill(g, pill, hover == "bslink" ? Theme.CardHover : Theme.Card, pill.Height / 2f);
            Theme.Stroke(g, pill, Theme.Border, pill.Height / 2f, Math.Max(1, s));
            using (var br = new SolidBrush(dot)) g.FillEllipse(br, pill.X + S(9), pill.Y + (pill.Height - S(8)) / 2, S(8), S(8));
            TextRenderer.DrawText(g, word, fSmall, new Rectangle(pill.X + S(22), pill.Y, tw + S(8), pill.Height), live ? Theme.Text : Theme.Sub, L);
            TextRenderer.DrawText(g, detail, fSmall, new Rectangle(pill.Right + S(8), pill.Y, CW - pill.Width - S(10), pill.Height),
                link == BsLink.LazerNoTosu || link == BsLink.StableError ? Theme.Red : Theme.Dim, L);
            string tip = link == BsLink.Waiting ? "BeatSnap follows the map you pick in osu! song select. Start osu! stable or osu!lazer"
                : link == BsLink.LazerNoTosu ? "osu!lazer is read through tosu, which couldn't be started. Click to try again"
                : link == BsLink.LazerStarting ? "tosu, the reader for osu!lazer, is starting"
                : link == BsLink.LazerNeedsHelper ? "BeatSnap needs tosu (about 50 MB) to follow osu!lazer. Download it below or in Settings"
                : "Connected. Pick a map in song select and it appears here";
            AddHit(new Rectangle(pill.X, pill.Y, CW, pill.Height), "bslink", link == BsLink.LazerNoTosu ? () => { bsWatch?.Retry(); Invalidate(); } : (Action)null, null, tip);
        }

        // a slim banner while tosu isn't installed: osu!lazer can't be followed without it, everything else works
        int PaintBsHelper(Graphics g, int y)
        {
            var ph = BsTosuInstaller.Phase;
            bool failed = ph == TosuPhase.Failed, busy = ph == TosuPhase.Downloading;
            var card = new Rectangle(CX, y, CW, S(58));
            Theme.Fill(g, card, Theme.Card, S(10));
            Theme.Stroke(g, card, failed ? Theme.Red : Theme.Border, S(10), Math.Max(1, s));
            string title = busy ? "Downloading tosu…" + (BsTosuInstaller.Percent >= 0 ? " " + BsTosuInstaller.Percent + "%" : "") : failed ? "Couldn't get tosu" : "Live beatmap detection requires tosu";
            string sub = failed ? BsTosuInstaller.Error : "~50 MB. Everything else works without it";
            var text = new Rectangle(card.X + S(14), card.Y, card.Width - S(14) - S(116), S(58));
            TextRenderer.DrawText(g, title, fBold, new Rectangle(text.X, card.Y + S(8), text.Width, S(22)), Theme.Text, L);
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(text.X, card.Y + S(30), text.Width, S(18)), failed ? Theme.Red : Theme.Sub, L);
            if (busy)
            {
                var bar = new Rectangle(card.X + S(14), card.Bottom - S(6), card.Width - S(28), S(2));
                Theme.Fill(g, bar, Theme.Field, S(1));
                if (BsTosuInstaller.Percent > 0) Theme.Fill(g, new Rectangle(bar.X, bar.Y, bar.Width * BsTosuInstaller.Percent / 100, bar.Height), Theme.Accent, S(1));
            }
            TosuButton(g, new Rectangle(card.Right - S(116), card.Y + (card.Height - S(28)) / 2, S(104), S(28)), "bstosu", "Download tosu");
            return card.Bottom;
        }

        const string BsRepo = "https://github.com/ISdook/osu-beatsnap";

        // under the presets: who this tab is built from; opens the repository in the default browser
        int PaintBsCredit(Graphics g, int y)
        {
            const string text = "Powered by ISdook/osu-beatsnap";
            int tw = TextRenderer.MeasureText(g, text, fSmall, Size.Empty, Measure).Width;
            int w = tw + S(26);
            var r = new Rectangle(CX + (CW - w) / 2, y + S(2), w, S(26));
            bool hot = hover == "bscredit";
            Color c = hot ? Theme.AccentText : Theme.Dim;
            TextRenderer.DrawText(g, text, fSmall, new Rectangle(r.X, r.Y, tw + S(2), r.Height), c, L);
            TextRenderer.DrawText(g, GOpenLink, fIconSmall, new Rectangle(r.X + tw + S(6), r.Y, S(16), r.Height), c, C);
            AddHit(r, "bscredit", () => BsOpenRepo(), null, "Opens github.com/ISdook/osu-beatsnap in your browser");
            return y + S(30);
        }

        // swapped by the tests, which never open a browser
        internal static Action<string> BsOpener = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

        void BsOpenRepo()
        {
            try { BsOpener(BsRepo); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        int PaintBsMap(Graphics g, int y)
        {
            var ed = bsEd;
            bool diffs = ed.Ready && (bsDiffs.Count > 1 || bsSource == BsClient.Lazer);
            var card = new Rectangle(CX, y, CW, S(56) + (diffs ? S(40) : 0));
            var top = new Rectangle(card.X, card.Y, card.Width, S(56));
            Theme.Fill(g, card, hover == "bsmap" ? Theme.CardHover : Theme.Card, S(10));
            Edge(g, card, S(10));

            var tile = new Rectangle(card.X + S(10), card.Y + S(8), S(40), S(40));
            if (bsBg != null && ed.Ready)
            {
                g.DrawImage(bsBg, tile);
                Theme.Stroke(g, tile, Theme.Border, S(8), Math.Max(1, s));
            }
            else
            {
                Theme.Fill(g, tile, Theme.Field, S(8));
                TextRenderer.DrawText(g, GGame, fIcon, tile, Theme.Sub, C);
            }

            string title, sub;
            Color subColor = Theme.Sub;
            if (ed.Ready)
            {
                var o = ed.Original;
                title = o.Artist + " - " + o.Title;
                sub = o.Version + "  ·  by " + o.Creator;
                if (o.Mode != BsMode.Osu) sub += "  ·  " + BsModeName(o.Mode);
                else if (bsOldStars > 0)
                {
                    sub += "  ·  " + bsOldStars.ToString("0.00", Inv);
                    if (bsNewStars > 0 && Math.Abs(bsNewStars - bsOldStars) >= 0.005) sub += " → " + bsNewStars.ToString("0.00", Inv);
                    sub += " stars";
                }
            }
            else
            {
                title = bsLoading ? "Opening…" : "Pick a beatmap";
                sub = bsMsg ?? "Browse, or drop a .osu, .osz or map folder here";
                if (bsMsgErr) subColor = Theme.Red;
            }
            int tx = tile.Right + S(10), tw = card.Right - S(92) - tx;
            MixedText.Draw(g, title, Weight.Bold, 10f, s, new Rectangle(tx, card.Y + S(8), tw, S(21)), Theme.Text);
            if (Bidi.HasRtl(sub)) MixedText.Draw(g, sub, Weight.Medium, 8.75f, s, new Rectangle(tx, card.Y + S(30), tw, S(18)), subColor);
            else TextRenderer.DrawText(g, sub, fSmall, new Rectangle(tx, card.Y + S(30), tw, S(18)), subColor, L);
            AddHit(top, "bsmap", () => BsBrowseMenu(top), null, "Pick a map from your Songs folder, a file or a folder");
            var browse = new Rectangle(card.Right - S(80), card.Y + S(14), S(68), S(28));
            SmallButton(g, browse, "Browse", "bsbrowse", () => BsBrowseMenu(browse));

            if (diffs)
            {
                CvRule(g, card, card.Y + S(56));
                DropdownChip(g, new Rectangle(card.X + S(12), card.Y + S(62), card.Width - S(24), S(28)), bsSetBusy ? "Loading the set…" : ed.Original.Version, "bsdiff", BsDiffClick);
            }
            return card.Bottom;
        }

        // a row: label, a slider that grows from the original value, the value (click to type) and a lock
        void BsRow(Graphics g, Rectangle row, string label, string sub, BsSlide sl, int neutral, string valueText, bool changed, string key,
            Action<Rectangle> typeIt, bool? locked, Action<bool> setLock, bool enabled = true, string lockTip = null)
        {
            Color text = enabled ? Theme.Text : Theme.Dim;
            if (string.IsNullOrEmpty(sub)) TextRenderer.DrawText(g, label, fBody, new Rectangle(row.X + S(14), row.Y, S(84), row.Height), text, L);
            else
            {
                TextRenderer.DrawText(g, label, fBody, new Rectangle(row.X + S(14), row.Y + S(3), S(84), S(20)), text, L);
                TextRenderer.DrawText(g, sub, fSmall, new Rectangle(row.X + S(14), row.Y + S(22), S(90), S(17)), Theme.Dim, L);
            }
            var lockR = new Rectangle(row.Right - S(40), row.Y + (row.Height - S(30)) / 2, S(32), S(30));
            var valR = new Rectangle(lockR.X - S(62), row.Y, S(58), row.Height);
            TextRenderer.DrawText(g, valueText, fSmall, valR, !enabled ? Theme.Dim : changed ? Theme.AccentText : Theme.Sub, R);
            if (enabled && typeIt != null) AddHit(valR, key + "v", () => typeIt(valR), null, "Click to type a value");

            if (locked.HasValue)
            {
                bool on = locked.Value && enabled;
                if (on) Theme.Fill(g, Rectangle.Inflate(lockR, -S(2), -S(2)), Theme.AccentSoft, S(7));
                IconButton(g, on ? GLock : GUnlock, lockR, key + "l", enabled ? () => { setLock(!locked.Value); BsChanged(); } : (Action)null, fIconSmall,
                    on ? Theme.AccentText : (Color?)null, on ? "Locked: stays when you pick another map" : lockTip ?? "Lock this value for every map");
            }

            var hit = new Rectangle(row.X + S(104), row.Y + S(5), valR.X - S(8) - (row.X + S(104)), row.Height - S(10));
            var track = new Rectangle(hit.X + S(7), hit.Y + hit.Height / 2 - S(2), Math.Max(S(20), hit.Width - S(14)), S(4));
            Theme.Fill(g, track, Theme.Track, S(2));
            int At(int v) => track.X + (int)Math.Round(track.Width * (v - sl.Min) / (float)(sl.Max - sl.Min));
            int a = At(neutral), z = At(sl.Value);
            if (enabled && a != z) Theme.Fill(g, new Rectangle(Math.Min(a, z), track.Y, Math.Abs(z - a), track.Height), Theme.Accent, S(2));
            if (enabled)
            {
                bool hot = hover == key || sliderDragKey == key;
                int kr = hot ? S(7) : S(6);
                using (var br = new SolidBrush(hot ? Theme.AccentHover : Theme.Accent)) g.FillEllipse(br, z - kr, track.Y + track.Height / 2 - kr, kr * 2, kr * 2);
                sl.Track = track;
                bsSliders[key] = sl;
                AddHit(hit, key, null, pt => { sl.Set(neutral); }, null);
            }
        }

        static string Dp(decimal d) => d.ToString("0.#", Inv);
        static string Rt(decimal d) => d.ToString("0.0#", Inv) + "x";

        int PaintBsSpeed(Graphics g, int y)
        {
            var ed = bsEd;
            int rh = S(44);
            var card = new Rectangle(CX, y, CW, rh * 2);
            CvCardBox(g, card);

            var r1 = new Rectangle(card.X, y, card.Width, rh);
            int rate = (int)Math.Round(ed.Rate * 100m);
            BsRow(g, r1, "Rate", "was 1.00x", new BsSlide { Min = 10, Max = 500, Step = 5, Value = rate, Set = v => { if (ed.SetRate(v / 100m)) BsChanged(); } }, 100,
                Rt(ed.Rate), rate != 100, "bs:rate", a => BsType(a, "Rate, 0.1 to 5", ed.Rate.ToString("0.0#", Inv), BsTypeRate), null, null);

            CvRule(g, card, r1.Bottom);
            var r2 = new Rectangle(card.X, r1.Bottom, card.Width, rh);
            var ob = ed.Original.OriginalBpms; var nb = ed.New.Bpms;
            string was = ob.Min == ob.Max ? ob.Bpm.ToString("0", Inv) : ob.Min.ToString("0", Inv) + "-" + ob.Max.ToString("0", Inv);
            string now = Math.Abs(nb.Min - nb.Max) < 0.5m ? nb.Bpm.ToString("0", Inv) : nb.Min.ToString("0", Inv) + "-" + nb.Max.ToString("0", Inv);
            bool lockedBpm = ed.BpmLocked;
            if (hover == "bsbpm") Theme.Fill(g, Rectangle.Inflate(new Rectangle(r2.X, r2.Y, r2.Width - S(48), r2.Height), -S(3), -S(3)), Theme.CardHover, S(7));
            TextRenderer.DrawText(g, "BPM", fBody, new Rectangle(r2.X + S(14), r2.Y, S(84), r2.Height), Theme.Text, L);
            TextRenderer.DrawText(g, was + "  →", fSmall, new Rectangle(r2.X + S(104), r2.Y, S(104), r2.Height), Theme.Sub, R);
            TextRenderer.DrawText(g, now + " bpm", fBold, new Rectangle(r2.X + S(214), r2.Y, r2.Width - S(214) - S(52), r2.Height), Math.Abs(ed.Rate - 1m) > 0.0001m ? Theme.AccentText : Theme.Text, L);
            AddHit(new Rectangle(r2.X, r2.Y, r2.Width - S(48), r2.Height), "bsbpm", () => BsType(new Rectangle(r2.Right - S(60), r2.Y, S(10), r2.Height), "New BPM", nb.Bpm.ToString("0", Inv), BsTypeBpm), null, "Click to type the BPM you want");
            var lr = new Rectangle(r2.Right - S(40), r2.Y + (r2.Height - S(30)) / 2, S(32), S(30));
            if (lockedBpm) Theme.Fill(g, Rectangle.Inflate(lr, -S(2), -S(2)), Theme.AccentSoft, S(7));
            IconButton(g, lockedBpm ? GLock : GUnlock, lr, "bsbpml", () => { ed.LockBpm(!ed.BpmLocked); BsChanged(); }, fIconSmall, lockedBpm ? Theme.AccentText : (Color?)null,
                lockedBpm ? "Locked: every map is set to this BPM" : "Keep this BPM for every map");
            return card.Bottom;
        }

        int PaintBsDifficulty(Graphics g, int y)
        {
            var ed = bsEd;
            int rh = S(44);
            bool std = ed.New.StdOrCatch;
            var card = new Rectangle(CX, y, CW, rh * 4);
            CvCardBox(g, card);
            BsMap o = ed.Original, n = ed.New;

            var r = new Rectangle(card.X, y, card.Width, rh);
            BsRow(g, r, "HP", "was " + Dp(o.HP), new BsSlide { Min = 0, Max = 100, Step = 1, Value = (int)Math.Round(n.HP * 10), Set = v => { ed.SetHP(v / 10m); BsChanged(); } },
                (int)Math.Round(o.HP * 10), Dp(n.HP), n.HP != o.HP, "bs:hp", a => BsType(a, "HP, 0 to 10", Dp(n.HP), t => BsTypeDiff(t, 10, ed.SetHP)), ed.HpLocked, v => ed.LockHP(v));

            CvRule(g, card, r.Bottom);
            r = new Rectangle(card.X, r.Bottom, card.Width, rh);
            BsRow(g, r, "CS", std ? "was " + Dp(o.CS) : "osu!/catch only", new BsSlide { Min = 0, Max = Math.Max(100, (int)Math.Ceiling(n.CS * 10)), Step = 1, Value = (int)Math.Round(n.CS * 10), Set = v => { ed.SetCS(v / 10m); BsChanged(); } },
                (int)Math.Round(o.CS * 10), std ? Dp(n.CS) : "-", n.CS != o.CS, "bs:cs", a => BsType(a, "CS, 0 to 10", Dp(n.CS), t => BsTypeDiff(t, 10, ed.SetCS)), ed.CsLocked, v => ed.LockCS(v), std);

            CvRule(g, card, r.Bottom);
            r = new Rectangle(card.X, r.Bottom, card.Width, rh);
            decimal scaledAr = BsMath.ScaledAr(o.AR, ed.Rate);
            BsRow(g, r, "AR", !std ? "osu!/catch only" : ed.ScaleAR && !ed.ArLocked && ed.Rate != 1m ? "follows rate" : "was " + Dp(o.AR),
                new BsSlide { Min = 0, Max = 110, Step = 1, Value = (int)Math.Round(n.AR * 10), Set = v => { ed.SetAR(v / 10m); BsChanged(); } },
                (int)Math.Round(o.AR * 10), std ? Dp(n.AR) : "-", n.AR != o.AR, "bs:ar", a => BsType(a, "AR, 0 to 11", Dp(n.AR), t => BsTypeDiff(t, 11, ed.SetAR)), ed.ArLocked, v => ed.LockAR(v), std,
                "Lock AR so it stops following the rate");

            CvRule(g, card, r.Bottom);
            r = new Rectangle(card.X, r.Bottom, card.Width, rh);
            BsRow(g, r, "OD", ed.ScaleOD && !ed.OdLocked && ed.Rate != 1m ? "follows rate" : "was " + Dp(o.OD),
                new BsSlide { Min = 0, Max = 110, Step = 1, Value = (int)Math.Round(n.OD * 10), Set = v => { ed.SetOD(v / 10m); BsChanged(); } },
                (int)Math.Round(o.OD * 10), Dp(n.OD), n.OD != o.OD, "bs:od", a => BsType(a, "OD, 0 to 11", Dp(n.OD), t => BsTypeDiff(t, 11, ed.SetOD)), ed.OdLocked, v => ed.LockOD(v), true,
                "Lock OD so it stops following the rate");
            return card.Bottom;
        }

        int PaintBsOptions(Graphics g, int y)
        {
            var ed = bsEd;
            bool std = ed.New.StdOrCatch;
            var card = new Rectangle(CX, y, CW, S(110));
            CvCardBox(g, card);
            var b = new Rectangle(card.X + S(12), card.Y + S(8), card.Width - S(24), card.Height - S(16));
            void Chip(int i, string text, bool on, string key, Action toggle, string tip, bool enabled = true)
            {
                int gap = S(6), w = (b.Width - gap) / 2;
                var r = new Rectangle(b.X + (i % 2) * (w + gap), b.Y + (i / 2) * S(33), w, S(28));
                if (!enabled) { Theme.Fill(g, r, Theme.CardSoft, S(7)); TextRenderer.DrawText(g, text, fSmall, new Rectangle(r.X + S(6), r.Y, r.Width - S(12), r.Height), Theme.Dim, C); return; }
                OptionChip(g, r, text, on, key, () => { toggle(); BsChanged(); }, tip);
            }
            Chip(0, "Scale AR with rate", ed.ScaleAR, "bsscalear", () => ed.SetScaleAR(!ed.ScaleAR), "AR follows the rate like DoubleTime does", std);
            Chip(1, "Scale OD with rate", ed.ScaleOD, "bsscaleod", () => ed.SetScaleOD(!ed.ScaleOD), "OD follows the rate like DoubleTime does");
            Chip(2, "Hard Rock circle size", ed.HardRock, "bshr", () => ed.SetHardRock(!ed.HardRock), "Circle size times 1.3", std);
            Chip(3, "No spinners", ed.NoSpin, "bsnospin", () => ed.NoSpin = !ed.NoSpin, "Takes the spinners out of the new difficulty");
            Chip(4, "Change pitch", ed.Pitch, "bspitch", () => ed.Pitch = !ed.Pitch, "The pitch follows the speed, like Nightcore");
            Chip(5, "High-quality mp3", ed.Hq, "bshq", () => ed.Hq = !ed.Hq, "Slower, bigger audio file");
            return card.Bottom;
        }

        static string BsSummary(BsProfile p)
        {
            var l = new List<string> { p.BpmLocked ? p.Bpm + " bpm" : p.Rate.ToString("0.0#", Inv) + "x" };
            if (p.HpLocked) l.Add("HP " + Dp(p.HP));
            if (p.CsLocked) l.Add("CS " + Dp(p.CS));
            if (p.ArLocked) l.Add("AR " + Dp(p.AR));
            if (p.OdLocked) l.Add("OD " + Dp(p.OD));
            if (p.HardRock) l.Add("HR");
            if (p.Pitch) l.Add("pitch");
            if (p.NoSpin) l.Add("no spin");
            return string.Join("  ·  ", l);
        }

        int PaintBsPresets(Graphics g, int y)
        {
            var ed = bsEd;
            int rh = S(44);
            var card = new Rectangle(CX, y, CW, rh * ed.Profiles.Length);
            CvCardBox(g, card);
            for (int i = 0; i < ed.Profiles.Length; i++)
            {
                int n = i;
                var p = ed.Profiles[i];
                var r = new Rectangle(card.X, y + i * rh, card.Width, rh);
                if (i > 0) CvRule(g, card, r.Y);
                var main = new Rectangle(r.X, r.Y, r.Width - S(176), r.Height);
                if (hover == "bsp" + i) Theme.Fill(g, Rectangle.Inflate(main, -S(3), -S(3)), Theme.CardHover, S(7));
                TextRenderer.DrawText(g, p.Name, fBody, new Rectangle(r.X + S(14), r.Y + S(3), main.Width - S(14), S(20)), Theme.Text, L);
                TextRenderer.DrawText(g, BsSummary(p), fSmall, new Rectangle(r.X + S(14), r.Y + S(22), main.Width - S(14), S(17)), Theme.Dim, L);
                AddHit(main, "bsp" + i, () => { ed.LoadProfile(n); BsChanged(); }, null, "Use this preset on the current map");
                SmallButton(g, new Rectangle(r.Right - S(166), r.Y + S(8), S(48), S(28)), "Save", "bssave" + i, () => { ed.SaveProfile(n); BsPersist(); Invalidate(); });
                SmallButton(g, new Rectangle(r.Right - S(112), r.Y + S(8), S(100), S(28)), "Rename", "bsren" + i, () =>
                    CvInput(new Rectangle(r.Right - S(12), r.Y + S(8), S(10), S(28)), "Rename preset", p.Name, false,
                        t => { t = (t ?? "").Trim(); if (t.Length > 0) { p.Name = t.Length > 40 ? t.Substring(0, 40) : t; BsPersist(); Invalidate(); } }, null));
            }
            return card.Bottom;
        }

        // ------------------------------------------------------------ typing a value
        void BsType(Rectangle anchor, string title, string value, Action<string> done) => CvInput(anchor, title, value, false, done, null);

        static bool BsNumber(string text, out decimal d)
        {
            text = (text ?? "").Trim().TrimEnd('x', 'X', '%').Trim().Replace(',', '.');
            return decimal.TryParse(text, NumberStyles.Float, Inv, out d);
        }

        void BsTypeRate(string t)
        {
            if (!BsNumber(t, out decimal d)) return;
            if (t.Contains("%")) d /= 100m;
            if (bsEd.SetRate(Math.Round(d, 3))) BsChanged();
        }

        void BsTypeBpm(string t)
        {
            if (BsNumber(t, out decimal d) && bsEd.SetBpm((int)Math.Round(d))) BsChanged();
        }

        void BsTypeDiff(string t, decimal max, Action<decimal> set)
        {
            if (!BsNumber(t, out decimal d)) return;
            set(Math.Round(BsMath.Clamp(d, 0m, max), 1));
            BsChanged();
        }

        void BsReset()
        {
            if (bsBusy) return;
            bsEd.Reset();
            BsChanged();
        }

        // ------------------------------------------------------------ sliders
        void BsStartSlide(string key, int x)
        {
            if (!bsSliders.TryGetValue(key, out var sl)) return;
            sliderDragKey = key;
            sliderDragRect = sl.Track;
            sliderDragSet = percent =>
            {
                double v = sl.Min + percent / 100.0 * (sl.Max - sl.Min);
                int snapped = Math.Max(sl.Min, Math.Min(sl.Max, (int)Math.Round(v / sl.Step) * sl.Step));
                if (snapped != sl.Value) { sl.Value = snapped; sl.Set(snapped); }
            };
            Capture = true;
            ApplySliderX(x);
        }

        // the wheel over a slider moves it one small step
        bool BsWheel(int delta)
        {
            if (hover == null || !bsSliders.TryGetValue(hover, out var sl) || bsBusy) return false;
            int step = hover == "bs:rate" ? 1 : 1;
            int v = Math.Max(sl.Min, Math.Min(sl.Max, sl.Value + (delta > 0 ? step : -step)));
            if (v != sl.Value) { sl.Value = v; sl.Set(v); }
            return true;
        }

        // ------------------------------------------------------------ the bar that stays put
        string BsProblem()
        {
            if (!bsEd.Ready) return "Pick a beatmap first";
            if (!bsEd.Different) return "Change the speed or a difficulty value first";
            return null;
        }

        void PaintBsBar(Graphics g)
        {
            int top = Height - CvBarH;
            using (var p = new Pen(Theme.Border, Math.Max(1, s))) g.DrawLine(p, NavW, top, W, top);
            var line = new Rectangle(CX + S(2), top + S(8), CW - S(4), S(20));
            var button = new Rectangle(CX, top + S(74), CW, S(40));

            if (bsBusy)
            {
                TextRenderer.DrawText(g, bsStatus, fBody, line, Theme.Text, L);
                var bar = new Rectangle(CX, top + S(46), CW, S(6));
                Theme.Fill(g, bar, Theme.Track, S(3));
                Theme.Fill(g, new RectangleF(bar.X, bar.Y, (float)(bar.Width * Math.Max(0.03, Math.Min(1, bsProgress))), bar.Height), Theme.Accent, S(3));
                Button(g, button, "Cancel", GCancel, "bscancel", () => { bsCts?.Cancel(); bsStatus = "Canceling…"; Invalidate(); }, false);
                return;
            }
            if (bsResult != null || bsFail != null) { PaintBsDone(g, top, line, button); return; }

            string problem = BsProblem();
            BsPlan plan = problem == null ? BsExport.Plan(bsEd) : null;
            TextRenderer.DrawText(g, problem ?? "Makes “" + plan.Version + "”", fSmall, line, problem != null ? Theme.Sub : Theme.Text, L);
            string hint = !bsEd.Ready ? "" : BsHint();
            TextRenderer.DrawText(g, hint, fSmall, new Rectangle(CX + S(2), top + S(32), CW - S(4), S(34)), Theme.Dim, LWrap);

            int resetW = S(96), gap = S(6);
            Button(g, new Rectangle(button.X, button.Y, resetW, button.Height), "Reset", GRetry, "bsresetbtn", BsReset, false, bsEd.Ready && bsEd.Different, true, tipText: "Back to the original map");
            Button(g, new Rectangle(button.X + resetW + gap, button.Y, button.Width - resetW - gap, button.Height), bsSource == BsClient.Lazer ? "Add to osu!lazer" : "Create map", GCheck, "bsgo", BsCreate, true, problem == null);
        }

        // what Create map will do, for the game the map came from
        string BsHint()
        {
            switch (bsSource)
            {
                case BsClient.Stable: return "Saved in the map's folder. In osu! stable press F5 on song select";
                case BsClient.Lazer: return "Added to the same set in osu!lazer, after a backup of its database";
                default: return "Makes a .osz you open in osu!";
            }
        }

        void PaintBsDone(Graphics g, int top, Rectangle line, Rectangle button)
        {
            bool bad = bsFail != null;
            string head = bad ? bsFail : "Made “" + bsResult.Name + "”";
            string sub = bad ? "" : bsResult.Mode == "direct" ? "It's in the same set in osu!lazer. A backup of its database was saved first"
                : bsResult.Mode == "edit" ? "Last step: in osu!lazer click “Finish editing and import changes”"
                : bsResult.Standalone ? "Open the .osz to import it into osu!"
                : "In osu! stable, go to song select and press F5";
            TextRenderer.DrawText(g, head, fBold, new Rectangle(line.X, line.Y, line.Width - S(30), line.Height), bad ? Theme.Red : Theme.Green, L);
            IconButton(g, GCancel, new Rectangle(W - Pad - S(26), line.Y - S(3), S(26), S(26)), "bsdismiss", () => { bsResult = null; bsFail = null; Invalidate(); }, fIconSmall, tipText: "Back");
            TextRenderer.DrawText(g, sub, fSmall, new Rectangle(line.X, top + S(34), line.Width, S(34)), Theme.Sub, LWrap);
            if (bad) { Button(g, button, "Back", GBack, "bsback", () => { bsFail = null; Invalidate(); }, false); return; }
            int gap = S(6);
            if (bsResult.Mode != null)
            {
                string backups = bsResult.Mode == "direct" ? bsResult.Folder : null;
                if (backups == null) { Button(g, button, "Done", GCheck, "bsdone", () => { bsResult = null; Invalidate(); }, true); return; }
                int w2 = (button.Width - gap) / 2;
                Button(g, new Rectangle(button.X, button.Y, w2, button.Height), "Backups", GFolder, "bsfolder", () => app.ShowFileInFolder(null, backups), false, true, true, tipText: "Backups of lazer's database made before each change");
                Button(g, new Rectangle(button.X + w2 + gap, button.Y, button.Width - w2 - gap, button.Height), "Done", GCheck, "bsdone", () => { bsResult = null; Invalidate(); }, true, true, true);
                return;
            }
            string osz = bsResult.OszPath;
            if (osz != null)
            {
                int w = (button.Width - gap) / 2;
                Button(g, new Rectangle(button.X, button.Y, w, button.Height), "Open .osz", GPlay, "bsopenosz", () => app.OpenFile(osz), true, true, true, tipText: "Imports it into osu!");
                Button(g, new Rectangle(button.X + w + gap, button.Y, button.Width - w - gap, button.Height), "Folder", GFolder, "bsfolder", () => app.ShowFileInFolder(osz, bsResult.Folder), false, true, true);
            }
            else
            {
                string osu = bsResult.OsuPath;
                int w = (button.Width - gap) / 2;
                Button(g, new Rectangle(button.X, button.Y, w, button.Height), "Folder", GFolder, "bsfolder", () => app.ShowFileInFolder(osu, bsResult.Folder), true, true, true);
                Button(g, new Rectangle(button.X + w + gap, button.Y, button.Width - w - gap, button.Height), "Done", GCheck, "bsdone", () => { bsResult = null; Invalidate(); }, false, true, true);
            }
        }

        // ------------------------------------------------------------ making the map
        async void BsCreate()
        {
            if (bsBusy || BsProblem() != null) return;
            var ed = bsEd.Snapshot();
            var source = bsSource;
            string filesFolder = bsWatch?.LastFilesFolder;
            string dir = bsDir, oszDir = BsOszDir;
            // a map from the running game is in that game's own Songs folder, wherever it is
            string songs = source == BsClient.Stable ? Path.GetDirectoryName(dir.TrimEnd('\\', '/')) : BsSongs;
            bool needAudio = BsExport.Plan(ed).NeedsAudio;
            var cts = new CancellationTokenSource();
            bsCts = cts;
            bsBusy = true;
            bsResult = null;
            bsFail = null;
            bsStatus = "Starting…";
            bsProgress = 0;
            if (bsWatch != null) bsWatch.Paused = true;
            CvClosePopup();
            Invalidate();
            try
            {
                if (needAudio && !Tools.FfmpegReady)
                    await Tools.EnsureFfmpegAsync(msg => BsPost(() => { bsStatus = msg; Invalidate(); }));
                cts.Token.ThrowIfCancellationRequested();
                string ffmpeg = BsFfmpeg;
                Action<string, double> report = (msg, p) => BsPost(() => { if (bsBusy) { bsStatus = msg; bsProgress = p; Invalidate(); } });
                var work = source == BsClient.Lazer
                    ? Task.Run(() => BsLazerFlow.Run(ed, dir, filesFolder, ffmpeg, report, cts.Token))
                    : Task.Run(() => BsExport.Run(ed, dir, songs, oszDir, ffmpeg, report, cts.Token));
                bsWork = work;
                bsResult = await work;
            }
            catch (OperationCanceledException) { bsFail = "Canceled"; }
            catch (Exception ex) { Log.Crash(ex); bsFail = ex.Message; }
            finally
            {
                bsBusy = false;
                if (bsWatch != null) bsWatch.Paused = false;
                bsWork = null;
                cts.Dispose();
                if (bsCts == cts) bsCts = null;
                if (!IsDisposed)
                {
                    if (!Visible && bsFail != "Canceled") app.NotifyBeatSnapDone(bsResult != null, bsResult != null ? "Map made" : "Couldn't make the map", bsResult?.Name ?? bsFail);
                    Invalidate();
                }
            }
        }

        void BsPost(Action a)
        {
            try
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => { try { a(); } catch (Exception ex) { Log.Crash(ex); } }));
            }
            catch { }
        }

        // ------------------------------------------------------------ test hooks
        internal BsEditor BsEditorForTest => bsEd;
        internal bool BsBusyForTest => bsBusy;
        internal BsResult BsResultForTest => bsResult;
        internal string BsFailForTest => bsFail;
        internal void BsOpenForTest(string path)
        {
            var res = BsLoader.Resolve(path);
            if (res.Map == null) { bsMsg = res.Error; bsMsgErr = true; return; }
            bsInit = true;
            bsEd.Load(res.Map);
            bsDir = res.Dir; bsDiffs = res.Diffs; bsMsg = null;
            BsLoadBg(res.Map);
        }
        internal void BsCreateForTest() => BsCreate();
        internal void BsSelectedForTest(string path, BsClient c) => BsSelectedInGame(path, c);
        internal BsClient BsSourceForTest => bsSource;
        internal string BsHintForTest() => BsHint();
        internal bool BsLoadingForTest => bsLoading;
        internal void BsOpenAsyncForTest(string path) => BsOpen(path);
        internal double BsOldStarsForTest => bsOldStars;
        internal int CvBarHForTest => CvBarH;
        internal List<BsDiff> BsDiffsForTest => bsDiffs;
        internal void BsDiffClickForTest() => BsDiffClick(Rectangle.Empty);
        internal void BsSetFilesFolderForTest(string f) { }
        internal void BsScrollForTest(int px) { cvScrollPx = cvScrollGoal = px; }
    }
}
