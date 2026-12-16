using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pour
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, "Pour.SingleInstance.v1", out bool created))
            {
                bool exit = args.Contains("--exit");
                if (!created)
                {
                    // --tray (Start with Windows) must never pop the panel open on a Pour that's already running
                    if (exit || !args.Contains("--tray"))
                        Native.PostMessage((IntPtr)0xffff, exit ? Native.WM_EXITPOUR : Native.WM_SHOWPOUR, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                if (exit) return;   // asked to close, but Pour wasn't running
                try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
                catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
                // the downloader marshals yt-dlp output back to the UI thread through this context,
                // so it must exist before anything is created
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                // the panel follows each screen's own scale: sharp on every screen, rebuilt once when it moves to another
                Dpi.PerMonitorThread();
                Application.Run(new App(args.Contains("--tray")));
                GC.KeepAlive(mutex);
            }
        }
    }

    static class Log
    {
        // tests point this at their own output folder
        public static string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "crash.log");
        public static void Crash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                File.AppendAllText(Path, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ex + "\r\n\r\n");
            }
            catch { }
        }
    }

    class MsgWindow : NativeWindow, IDisposable
    {
        readonly App app;
        public bool HotkeyOk;
        public MsgWindow(App a)
        {
            app = a;
            CreateHandle(new CreateParams { Caption = "PourMsgWindow" });
            Native.AddClipboardFormatListener(Handle);
            HotkeyOk = Native.RegisterHotKey(Handle, 1, 0x0001 | 0x0002 | 0x4000, (int)Keys.D); // Ctrl+Alt+D, no repeat
        }
        protected override void WndProc(ref Message m)
        {
            try
            {
                if (m.Msg == 0x031D) app.OnClipboard();
                else if (m.Msg == 0x0312) app.OnHotkey();
                else if (m.Msg == Native.WM_SHOWPOUR && m.Msg != 0) app.ShowPanel();
                else if (m.Msg == Native.WM_EXITPOUR && m.Msg != 0) app.ExitSoon();
                else if (m.Msg == Native.WM_MBTHEME && m.Msg != 0) app.TakeOutsideTheme();
            }
            catch (Exception ex) { Log.Crash(ex); }
            base.WndProc(ref m);
        }
        public void Dispose()
        {
            Native.RemoveClipboardFormatListener(Handle);
            Native.UnregisterHotKey(Handle, 1);
            DestroyHandle();
        }
    }

    class App : ApplicationContext
    {
        public readonly Settings S;
        public readonly Downloader Dl;
        public Icon AppIcon => Theme.AppIcon;
        public readonly PourPanel Panel;
        public string Status = "";
        public bool StatusIsError;
        public string UpdateNote = "";
        public double OsuProgress = -1;

        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly MsgWindow msg;
        readonly System.Windows.Forms.Timer tick;
        // only runs while a download is waiting for osu! to be opened
        readonly System.Windows.Forms.Timer osuWait = new System.Windows.Forms.Timer { Interval = 3000 };
        bool delivering;
        Action balloonAction;
        DateTime balloonShown = DateTime.MinValue;
        string lastClip;
        DateTime ignoreClipUntil = DateTime.MinValue;
        DateTime flashUntil = DateTime.MinValue;
        bool flashError;
        internal string LastConvertNotice;      // what the last hidden conversion reported
        string lastIconKey;

        // test harness only: the panel with no tray, hotkey, clipboard or setup
        internal App(Settings settings, Downloader unused)
        {
            S = settings;
            Theme.SetMode(S.ThemeMode);
            Theme.SetAccent(S.OsuMode ? Theme.OsuPink : S.AccentColor);
            Dl = new Downloader(S);
            Panel = new PourPanel(this);
        }

        public App(bool startHidden)
        {
            S = Settings.Load();
            if (S.FirstRun) { Settings.StartWithWindows = true; S.Save(); }
            else Settings.RepairRunPath();

            Theme.SetMode(S.ThemeMode);
            Theme.SetAccent(S.OsuMode ? Theme.OsuPink : S.AccentColor);
            Dl = new Downloader(S);
            Panel = new PourPanel(this);
            menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Ui(9.5f), ShowImageMargin = false };
            menu.Opening += (o, e) => { try { BuildMenu(); e.Cancel = false; } catch (Exception ex) { Log.Crash(ex); } };
            menu.Closed += (o, e) => ReleasePanel();

            tray = new NotifyIcon { Text = "Pour", Visible = true, ContextMenuStrip = menu };
            tray.Icon = TrayArt.Render(-1, false, false);
            tray.MouseClick += (o, e) => { try { if (e.Button == MouseButtons.Left) TogglePanel(); } catch (Exception ex) { Log.Crash(ex); } };
            tray.BalloonTipClicked += (o, e) => { try { var a = balloonAction; balloonAction = null; a?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } };
            // replacing a notification closes the old one: that must not wipe the new one's click
            tray.BalloonTipClosed += (o, e) => { if ((DateTime.Now - balloonShown).TotalMilliseconds > 1000) balloonAction = null; };

            msg = new MsgWindow(this);

            Dl.Changed += () =>
            {
                if (Dl.SettleOpenGroups()) OpenFolder();
                if (Panel.Visible) { Panel.Relayout(); Panel.Invalidate(); }
                UpdateTray();
            };
            Dl.Finished += OnFinished;
            // the browser extension's door (Settings > Browser extension, off by default); a grab is added on this thread
            CookieJar.Sweep();
            var uiCtx = SynchronizationContext.Current;
            Door = new WebDoor(() => S, g =>
            {
                Job j = null;
                if (uiCtx == null) return null;
                uiCtx.Send(_ => { try { j = Dl.AddWeb(g); } catch (Exception ex) { Log.Crash(ex); } }, null);
                return j;
            });
            Door.Restart();
            osuWait.Tick += (o, e) => DeliverOsu();
            Dl.RestoreWaiting();
            if (Dl.Jobs.Any(j => j.Waiting)) osuWait.Start();

            tick = new System.Windows.Forms.Timer { Interval = 400 };
            tick.Tick += (o, e) => { try { UpdateTray(); } catch (Exception ex) { Log.Crash(ex); } };
            tick.Start();

            lastClip = Fmt.OnlyUrls(ReadClipboard()).FirstOrDefault();

            _ = SetupAsync();
            if (!startHidden) Panel.ShowNearTray();
        }

        // Minibar changed the theme for every app: take only theme and accent from the file (everything else in memory
        // may be newer), so the next save keeps them, and retheme the open panel, menus and title bar right away
        public void TakeOutsideTheme() => TakeOutsideTheme(Settings.Load(S.SaveTo ?? Settings.FilePath));

        internal bool TakeOutsideTheme(Settings file)
        {
            string acc = Theme.TryHex(file.Accent, out var c) ? Theme.Hex(c) : Theme.Hex(Theme.DefaultAccent);   // empty = Pour's own
            if (file.ThemeMode == S.ThemeMode && string.Equals(acc, S.Accent, StringComparison.OrdinalIgnoreCase)) return false;
            S.ThemeMode = file.ThemeMode;
            S.Accent = acc;
            RefreshAppearance();   // osu! Mode keeps its pink until it is turned off
            return true;
        }

        public void RefreshAppearance()
        {
            Theme.SetMode(S.ThemeMode);
            Theme.SetAccent(S.OsuMode ? Theme.OsuPink : S.AccentColor);
            Panel.ApplyAppearance();
            if (tray != null) UpdateTray(true);
        }

        // ------------------------------------------------------------ setup
        async Task SetupAsync()
        {
            StatusIsError = false;
            _ = Task.Run(() => { OsuGet.CleanTemp(); OsuSkinArchive.CleanTemp(); });
            try
            {
                if (!Tools.Ready || !File.Exists(Tools.YtDlp)) SetStatus("Setting up…");
                await Tools.EnsureAsync(SetStatus);
                if (S.AutoUpdate && (DateTime.Now - S.LastUpdate).TotalHours > 20)
                {
                    SetStatus("Checking for yt-dlp updates…");
                    await Tools.UpdateYtDlpAsync();
                    S.LastUpdate = DateTime.Now; S.Save();
                }
                SetStatus("");
                Dl.ToolsReady = true;
                Dl.Pump();
            }
            catch (Exception ex)
            {
                StatusIsError = true;
                SetStatus("Setup failed (" + Short(ex.Message) + "). Click to retry.");
            }
        }

        public void RetrySetup() { if (StatusIsError) _ = SetupAsync(); }

        static string Short(string s) => s.Length > 60 ? s.Substring(0, 60) + "…" : s;

        void SetStatus(string s)
        {
            Status = s;
            if (Panel.Visible) Panel.Invalidate();
        }

        // ------------------------------------------------------------ tray
        public void UpdateTray(bool forceIcon = false)
        {
            if (tray == null) return;
            var running = Dl.Jobs.Where(j => j.State == JobState.Running).ToList();
            bool flashing = DateTime.Now < flashUntil;
            bool osuBusy = OsuEngine.IsBusy;
            double converting = Panel?.ConvertProgress ?? -1;
            double prog = running.Count > 0 ? running.Average(j => j.Phase == "Finishing" ? 1 : Math.Max(0, j.Progress))
                : osuBusy ? (OsuProgress >= 0 ? OsuProgress : 0.05)
                : converting >= 0 ? Math.Max(0.05, converting)
                : (Dl.Jobs.Any(j => j.State == JobState.Queued) ? 0 : -1);
            string key = Theme.Accent.ToArgb() + ":" + (flashing ? (flashError ? "err" : "done") : prog < 0 ? "idle" : ((int)(prog * 40)).ToString());
            if (forceIcon || key != lastIconKey)
            {
                lastIconKey = key;
                var old = tray.Icon;
                tray.Icon = TrayArt.Render(flashing ? -1 : prog, flashing && !flashError, flashing && flashError);
                old?.Dispose();
            }
            int queued = Dl.Jobs.Count(j => j.State == JobState.Queued);
            string tip = running.Count + queued > 0
                ? "Pour · " + running.Count + " pouring" + (prog >= 0 ? " · " + (int)(prog * 100) + "%" : "") + (queued > 0 ? " · " + queued + " waiting" : "")
                : osuBusy ? "Pour · rendering replay" + (OsuProgress >= 0 ? " · " + (int)(OsuProgress * 100) + "%" : "")
                : converting >= 0 ? "Pour · converting skins · " + (int)(converting * 100) + "%"
                : "Pour";
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (tray.Text != tip) tray.Text = tip;
        }

        // tray click: hides a showing panel, pinned or not
        internal void TogglePanel()
        {
            if (Panel.DialogOpen) { Panel.FocusDialog(); return; }
            if (Panel.Visible) { Panel.Hide(); return; }
            if ((DateTime.Now - Panel.LastHidden).TotalMilliseconds < 300) return; // the click that just closed it
            Panel.ShowNearTray();
        }

        public void ShowPanel()
        {
            if (Panel.DialogOpen) Panel.FocusDialog();
            else if (!Panel.Visible) Panel.ShowNearTray();
            else Panel.Activate();
        }

        // the pin button: saved at once
        public void SetKeepOnTop(bool on)
        {
            try
            {
                S.KeepOnTop = on;
                S.Save();
                Panel.Invalidate();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public void NotifyOsuDone(bool ok, string title, string pathOrError, bool suppressBalloon = false)
        {
            flashUntil = DateTime.Now.AddSeconds(4);
            flashError = !ok;
            UpdateTray(true);
            if (Panel.Visible || (ok && suppressBalloon)) return;
            if (ok) Balloon("Rendered replay", title, ToolTipIcon.None, () => ShowFileInFolder(pathOrError, OsuPaths.OsuOutputDir(S.Folder)));
            else Balloon("Couldn't render replay", pathOrError ?? title, ToolTipIcon.Warning, ShowPanel);
        }

        public void NotifyConvertDone(bool ok, string title, string text)
        {
            LastConvertNotice = title + ": " + text;
            if (tray == null) return;
            flashUntil = DateTime.Now.AddSeconds(4);
            flashError = !ok;
            UpdateTray(true);
            Balloon(title, text, ok ? ToolTipIcon.None : ToolTipIcon.Warning, () => { ShowPanel(); Panel.ShowConvertResults(); });
        }

        void Balloon(string title, string text, ToolTipIcon icon, Action click)
        {
            balloonAction = click;
            balloonShown = DateTime.Now;
            try { tray.ShowBalloonTip(5000, title, string.IsNullOrEmpty(text) ? "Pour" : text, icon); } catch (Exception ex) { Log.Crash(ex); }
        }

        void OnFinished(Job j)
        {
            if (j.Waiting) osuWait.Start();
            if (!Dl.Jobs.Any(x => x.State == JobState.Running)) { flashUntil = DateTime.Now.AddSeconds(4); flashError = j.State == JobState.Failed; }
            UpdateTray();
            if (j.State == JobState.Done && j.OpenWhenDone) { j.OpenWhenDone = false; OpenResult(j); return; }
            if (j.State == JobState.Done && j.OpenGroup > 0) return;    // the folder opens when the whole batch is done
            if (Panel.Visible) return;
            if (j.IsOsu)
            {
                if (j.State == JobState.Done) Balloon(j.DisplayTitle, j.Note, ToolTipIcon.None, ShowPanel);
                else if (j.NeedsBrowser) Balloon("Click to open in the browser", j.Error, ToolTipIcon.Info, () => OpenLink(j.Url));
                else if (j.State == JobState.Failed) Balloon("Couldn't get that", j.Error ?? j.DisplayTitle, ToolTipIcon.Warning, ShowPanel);
                return;
            }
            if (j.State == JobState.Done) Balloon("Poured", j.DisplayTitle, ToolTipIcon.None, () => ShowInFolder(j));
            else if (j.State == JobState.Failed) Balloon("Couldn't pour that", j.Error ?? j.DisplayTitle, ToolTipIcon.Warning, ShowPanel);
        }

        async void DeliverOsu()
        {
            if (delivering) return;
            delivering = true;
            try
            {
                var sent = await Task.Run(() => OsuGet.DeliverWaiting());
                if (sent.Count > 0)
                {
                    Dl.Delivered(sent);
                    if (!Panel.Visible) Balloon(sent[0].Note, sent.Count == 1 ? "1 download" : sent.Count + " downloads", ToolTipIcon.None, ShowPanel);
                }
                if (OsuGet.Waiting().Count == 0) osuWait.Stop();
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally { delivering = false; }
        }

        public void OpenLazer()
        {
            var options = OsuGetOptions.From(S);
            Task.Run(() => { try { OsuGet.OpenLazer(options); } catch (Exception ex) { Log.Crash(ex); } });
        }

        // ------------------------------------------------------------ clipboard + hotkey
        public static string ReadClipboard()
        {
            for (int i = 0; i < 4; i++)
            {
                try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
                catch { Thread.Sleep(30); }
            }
            return "";
        }

        public void OnClipboard()
        {
            if (DateTime.Now < ignoreClipUntil) return;
            if (!Panel.Visible && !S.WatchClipboard) return;    // watching is off: don't even read the clipboard
            var urls = Fmt.OnlyUrls(ReadClipboard());
            if (urls.Count == 0) return;
            string first = urls[0];
            if (first == lastClip) return;
            lastClip = first;
            if (Panel.Visible) { Panel.SetUrl(string.Join(" ", urls)); return; }
            if (urls.All(Dl.HasActive)) return;
            string what = urls.Count == 1 ? "Click to pour it" : "Click to pour all " + urls.Count;
            string how = " as " + S.FormatLabel(S.Mp3, S.Quality) + ".";
            if (urls.All(u => OsuLink.Parse(u).Kind != OsuKind.None)) { what = "Click to add " + (urls.Count == 1 ? "it" : "all " + urls.Count) + " to osu!"; how = "."; }
            Balloon("Link copied", what + how, ToolTipIcon.None, () =>
            {
                foreach (var u in urls) Dl.Add(u);
            });
        }

        public void OnHotkey()
        {
            var urls = Fmt.OnlyUrls(ReadClipboard());
            if (urls.Count == 0) { ShowPanel(); return; }
            var jobs = urls.Select(u => Dl.Add(u)).Where(j => j != null).ToList();
            int added = jobs.Count;
            if (added > 0 && jobs.All(j => j.Osu != null && j.Osu.Kind == OsuKind.Browser)) return;    // its own notification is already up
            string label = urls.All(u => OsuLink.Parse(u).Kind != OsuKind.None) ? "osu!" : S.FormatLabel(S.Mp3, S.Quality);
            if (!Panel.Visible)
                Balloon(added > 0 ? "Pouring" : "Already pouring", (added == 1 ? Fmt.ShortUrl(urls[0]) : added + " links") + " · " + label, ToolTipIcon.None, ShowPanel);
        }

        // ------------------------------------------------------------ actions
        public void OpenFolder()
        {
            try { Directory.CreateDirectory(S.Folder); Process.Start("explorer.exe", "\"" + S.Folder + "\""); } catch { }
        }

        public void OpenOsuFolder()
        {
            try
            {
                string dir = OsuPaths.OsuOutputDir(S.Folder);
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        public void OpenResult(Job j)
        {
            try
            {
                if (j.OpensFolder)
                {
                    string dir = j.ResultFolder;
                    if (dir != null && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"")?.Dispose();
                    else OpenFolder();
                    return;
                }
                if (j.FilePath == null || !File.Exists(j.FilePath)) { ShowInFolder(j); return; }
                Process.Start(new ProcessStartInfo(j.FilePath) { UseShellExecute = true });
            }
            catch { ShowInFolder(j); }
        }

        public void OpenFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { OpenFolder(); return; }
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch { ShowFileInFolder(path); }
        }

        public void ShowFileInFolder(string path, string fallbackDir = null)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (!string.IsNullOrEmpty(fallbackDir)) { Directory.CreateDirectory(fallbackDir); Process.Start("explorer.exe", "\"" + fallbackDir + "\""); }
                else OpenFolder();
            }
            catch { }
        }

        public bool CopyFilesToClipboard(IList<string> paths)
        {
            try
            {
                if (paths == null || paths.Count == 0) return false;
                var files = new System.Collections.Specialized.StringCollection();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in paths)
                {
                    if (string.IsNullOrEmpty(p) || !seen.Add(p)) continue;
                    if (File.Exists(p) || Directory.Exists(p)) files.Add(p);
                }
                if (files.Count == 0) return false;
                ignoreClipUntil = DateTime.Now.AddSeconds(1);
                for (int i = 0; i < 4; i++)
                {
                    try { Clipboard.SetFileDropList(files); return true; }
                    catch (Exception ex) { if (i == 3) Log.Crash(ex); else Thread.Sleep(30); }
                }
                return false;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        public bool CopyFileToClipboard(string path) =>
            CopyFilesToClipboard(string.IsNullOrEmpty(path) ? null : new[] { path });

        public bool CopyTextToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            ignoreClipUntil = DateTime.Now.AddSeconds(2);
            lastClip = text;
            for (int i = 0; i < 4; i++)
            {
                try { Clipboard.SetText(text); return true; }
                catch (Exception ex) { if (i == 3) Log.Crash(ex); else Thread.Sleep(30); }
            }
            return false;
        }

        public void ShowInFolder(Job j) => ShowFileInFolder(j.FilePath);

        public void OpenLink(string url)
        {
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ browser extension
        internal WebDoor Door;
        public string WebNote = "";

        public void ToggleWebExt()
        {
            S.WebExt = !S.WebExt;
            if (S.WebExt && S.WebToken.Length == 0) S.WebToken = WebDoor.NewToken();
            S.Save();
            Door?.Restart();
            if (!S.WebExt) PourExtension.ShareCode(S);   // saved copies stop offering Pour
            WebNote = S.WebExt && Door != null && !Door.Listening ? "Port " + S.WebPort + " is taken. Change webport= in settings.ini" : "";
            if (Panel.Visible) Panel.Invalidate();
        }

        public void CopyWebCode()
        {
            WebNote = CopyTextToClipboard(S.WebToken) ? "Pairing code copied" : "Couldn't copy";
            if (Panel.Visible) Panel.Invalidate();
        }

        public void GetExtension()
        {
            string err = PourExtension.Export(S, out string dir);
            if (err != null) { WebNote = err; if (Panel.Visible) Panel.Invalidate(); return; }
            WebNote = "Saved. Load it unpacked in Extensions";
            try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
            if (Panel.Visible) Panel.Invalidate();
        }

        public void ChangeFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Where should Pour save downloads?", SelectedPath = S.Folder, ShowNewFolderButton = true })
            {
                var result = Panel.WhilePicking(() => Panel.Visible ? d.ShowDialog(Panel) : d.ShowDialog());
                if (result == DialogResult.OK) { S.Folder = d.SelectedPath; S.Save(); }
                if (Panel.Visible) { Panel.Activate(); Panel.Invalidate(); }
            }
        }

        void Say(string text)
        {
            UpdateNote = text;
            if (Panel.Visible) Panel.Invalidate();
            else Balloon("Pour", text, ToolTipIcon.None, null);
        }

        public async void UpdateNow()
        {
            // also covers first-time setup and an update that's already running
            if (!Dl.ToolsReady || !File.Exists(Tools.YtDlp)) { Say("Busy, try again in a moment"); return; }
            if (Dl.Jobs.Any(j => j.State == JobState.Running) || OsuEngine.IsBusy) { Say("Wait for active work to finish"); return; }
            bool wasReady = Dl.ToolsReady;
            Dl.ToolsReady = false;
            UpdateNote = "Updating…";
            SetStatus("Updating yt-dlp…");
            string r = await Tools.UpdateYtDlpAsync();
            S.LastUpdate = DateTime.Now; S.Save();
            SetStatus("");
            Dl.ToolsReady = wasReady || Tools.Ready;
            Dl.Pump();
            Say(r);
        }

        // clean exit on request: after this message is handled, not inside it
        public void ExitSoon()
        {
            var t = new System.Windows.Forms.Timer { Interval = 10 };
            t.Tick += (o, e) => { t.Stop(); t.Dispose(); try { Exit(); } catch (Exception ex) { Log.Crash(ex); ExitThread(); } };
            t.Start();
        }

        void Exit()
        {
            Door?.Stop();
            Dl.KillAll();
            Panel?.StopConvert();
            Panel?.StopBeatSnap();
            OsuEngine.KillSyncAndCleanup();
            if (tray != null) tray.Visible = false;
            msg?.Dispose();
            ExitThread();
        }

        // ------------------------------------------------------------ menus
        // after a menu closes: hide the panel if focus went elsewhere, unless it is pinned or a picker is up
        internal void ReleasePanel()
        {
            if (!Panel.IsHandleCreated) { Panel.SuppressHide = false; return; }
            Panel.BeginInvoke((Action)(() =>
            {
                if (Panel.DialogOpen) return;   // the picker still needs the panel left alone
                Panel.SuppressHide = false;
                if (!S.KeepOnTop && Panel.Visible && Form.ActiveForm != Panel) { Panel.Hide(); Panel.LastHidden = DateTime.Now; }
            }));
        }

        readonly Font menuBold = Theme.UiBold(9.5f);

        ToolStripMenuItem Item(string text, Action click, bool check = false, bool isChecked = false)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = Theme.Text, CheckOnClick = false, Checked = check && isChecked };
            if (click != null) it.Click += (o, e) => click();
            return it;
        }

        void BuildMenu()
        {
            foreach (ToolStripItem old in menu.Items.Cast<ToolStripItem>().ToList()) old.Dispose();
            menu.Items.Clear();
            var open = Item("Open Pour", ShowPanel);
            open.Font = menuBold;
            menu.Items.Add(open);
            menu.Items.Add(Item("Open download folder", OpenFolder));
            menu.Items.Add(Item("Settings", () => { ShowPanel(); Panel.ShowSettings(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("Exit", Exit));
        }

        public void ShowRowMenu(Form owner, Job j, Point screen)
        {
            var m = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = menu.Font, ShowImageMargin = false };
            if (j.IsOsu)
            {
                if (j.Waiting) m.Items.Add(Item("Open lazer now", OpenLazer));
                m.Items.Add(Item("Open in browser", () => OpenLink(j.Url)));
                if (!j.Waiting && !string.IsNullOrEmpty(j.FilePath)) m.Items.Add(Item("Copy file", () => Panel.CopyJob(j)));
                if (!string.IsNullOrEmpty(j.FilePath)) m.Items.Add(Item("Show in folder", () => ShowInFolder(j)));
            }
            else if (j.State == JobState.Done)
            {
                m.Items.Add(Item("Open", () => OpenResult(j)));
                m.Items.Add(Item(j.OpensFolder ? "Copy files" : "Copy file", () => Panel.CopyJob(j)));
                m.Items.Add(Item("Show in folder", () => ShowInFolder(j)));
            }
            m.Items.Add(Item("Copy link", () => { ignoreClipUntil = DateTime.Now.AddSeconds(1); try { Clipboard.SetText(j.Url); } catch { } }));
            if (j.Active) m.Items.Add(Item("Cancel", () => Dl.Cancel(j)));
            else
            {
                if (j.Osu == null || j.Osu.Kind != OsuKind.Browser) m.Items.Add(Item(j.State == JobState.Done ? "Download again" : "Retry", () => Dl.Retry(j)));
                m.Items.Add(Item(j.Waiting ? "Don't import" : "Remove from list", () => Dl.Remove(j)));
            }
            Panel.SuppressHide = true;
            m.Closed += (o, e) => { ReleasePanel(); Panel.BeginInvoke((Action)m.Dispose); };
            m.Show(screen);
        }
    }
}
