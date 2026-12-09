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
using Hit = Pour.PourPanel.Hit;
using Timer = System.Windows.Forms.Timer;

namespace Pour
{
    // the osu! page of the panel (Download and Render views), cut from PourPanel when osu! Mode became a module
    sealed partial class OsuUi
    {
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

        // in the osu! Download view: osu! links, and Drive or GitHub files that are meant as skins
        static bool IsForOsuView(string u) => OsuLink.Parse(u).Kind != OsuKind.None || OsuLink.Parse(u, true).Kind == OsuKind.Skin;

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
                    var res = WhilePicking(() => d.ShowDialog(p));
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
                    var res = WhilePicking(() => d.ShowDialog(p));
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
            pop.Show(p);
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
            pop.Show(p);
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
            pop.Show(p);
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
                    var res = WhilePicking(() => d.ShowDialog(p));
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
            osuOpenWhenDone = action == OsuRenderAction.OpenWhenDone;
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

        // ------------------------------------------------------------ osu! page (Stage 1 + Stage 2 o!rdr card)
        void DrawSlider(Graphics g, Rectangle row, string label, int value, string key, Action<int> setVal)
        {
            TextRenderer.DrawText(g, label, fBody, new Rectangle(row.X + S(14), row.Y, S(86), row.Height), Theme.Text, L);
            TextRenderer.DrawText(g, value + "%", fSmall, new Rectangle(row.Right - S(48), row.Y, S(36), row.Height), Theme.Sub, R);

            var hitR = new Rectangle(row.X + S(104), row.Y + S(6), row.Width - S(156), row.Height - S(12));
            int ty = hitR.Y + hitR.Height / 2 - S(2);
            var track = new Rectangle(hitR.X + S(6), ty, hitR.Width - S(12), S(4));
            Theme.Fill(g, track, Theme.Track, S(2));

            float frac = Math.Max(0f, Math.Min(1f, value / 100f));
            int fillW = (int)Math.Round(track.Width * frac);
            if (fillW > 0) Theme.Fill(g, new Rectangle(track.X, track.Y, fillW, track.Height), Theme.Accent, S(2));

            bool hot = hover == key || sliderDragKey == key;
            int kr = hot ? S(7) : S(6);
            int kx = track.X + fillW;
            int ky = track.Y + track.Height / 2;
            using (var b = new SolidBrush(hot ? Theme.AccentHover : Theme.Accent))
                g.FillEllipse(b, kx - kr, ky - kr, kr * 2, kr * 2);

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
            Theme.Fill(g, r, on ? Theme.AccentSoft : (hot ? Theme.CardHover : Theme.Field), S(7));
            if (on) Theme.Stroke(g, r, Theme.Accent, S(7), Math.Max(1, s));
            else Edge(g, r, S(7));

            int cw = S(16);
            TextRenderer.DrawText(g, on ? GCheck : "", fIconSmall, new Rectangle(r.X + S(6), r.Y, cw, r.Height), Theme.AccentText, C);
            int tx = on ? r.X + S(22) : r.X + S(6);
            int tw = on ? r.Width - S(28) : r.Width - S(12);
            TextRenderer.DrawText(g, text, fSmall, new Rectangle(tx, r.Y, tw, r.Height), on ? Theme.Text : Theme.Sub, on ? L : C);
            AddHit(r, key, toggle, null, tipText);
        }

        void PaintOsu(Graphics g)
        {
            // four tabs fill the space up to the header buttons, each cell as wide as its label
            var tabs = new[] { "Download", "Render", "Convert", "BeatSnap" };
            var tabViews = new[] { "download", "render", "convert", "beatsnap" };
            var tabW = tabs.Select(t => (float)TextRenderer.MeasureText(g, t, fBold, Size.Empty, Measure).Width + S(22)).ToArray();
            Segmented(g, new Rectangle(CX, S(11), HeaderSlot(2).X - S(8) - CX, S(34)), tabs,
                OsuRenderView ? 1 : OsuConvertView ? 2 : OsuBeatSnapView ? 3 : 0, "osuview", i => ShowOsuView(tabViews[i]), tabW);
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
            Theme.Fill(g, uf, Theme.Field, S(9));
            Edge(g, uf, S(9));
            if (urlError) Theme.Stroke(g, uf, Theme.Red, S(9), Math.Max(1, s));
            else if (osuUrl.Focused) Theme.Stroke(g, uf, Theme.Accent, S(9), Math.Max(1, s));
            IconButton(g, GPaste, new Rectangle(uf.Right - S(36), uf.Y + S(5), S(32), S(32)), "osupaste", PasteOsu, fIconSmall, tipText: "Paste link");

            Button(g, new Rectangle(CX, S(108), CW, S(40)), "Download", GDownload, "osuget", SubmitOsu, true);

            Section(g, "IMPORT", S(160));
            int rh = S(42), y = S(178);
            var card = new Rectangle(CX, y, CW, rh * 3);
            Theme.Fill(g, card, Theme.Card, S(10));
            Edge(g, card, S(10));
            using (var p = new Pen(Theme.Border, Math.Max(1, s)))
                for (int i = 1; i < 3; i++) g.DrawLine(p, card.X + S(14), y + i * rh, card.Right - S(14), y + i * rh);

            TextRenderer.DrawText(g, "Import to", fBody, new Rectangle(card.X + S(14), y, S(120), rh), Theme.Text, L);
            SmallButton(g, new Rectangle(card.Right - S(72), y + S(7), S(58), S(28)), "Folder", "osugetpath",
                () => PickOsuFolderOverride("Pick the folder osu! or osu!lazer is installed in"));
            DropdownChip(g, new Rectangle(card.Right - S(186), y + S(7), S(108), S(28)),
                OsuTargetLabels[Math.Max(0, Array.IndexOf(OsuTargetKeys, st.OsuTarget))], "osutarget", ShowTargetDropdown);

            var vr = new Rectangle(card.X, y + rh, card.Width, rh);
            bool vHot = hover == "osuvideo";
            TextRenderer.DrawText(g, "Map background video", fBody, new Rectangle(vr.X + S(14), vr.Y, S(220), vr.Height), Theme.Text, L);
            Switch(g, new Rectangle(vr.Right - S(50), vr.Y + (vr.Height - S(20)) / 2, S(36), S(20)), st.OsuMapVideo, vHot);
            AddHit(vr, "osuvideo", () => { st.OsuMapVideo = !st.OsuMapVideo; st.Save(); Invalidate(); }, null, "Off downloads maps without their video: smaller and faster");

            var lr = new Rectangle(card.X, y + rh * 2, card.Width, rh);
            TextRenderer.DrawText(g, "Open lazer to import", fBody, new Rectangle(lr.X + S(14), lr.Y, S(220), lr.Height), Theme.Text, L);
            Switch(g, new Rectangle(lr.Right - S(50), lr.Y + (lr.Height - S(20)) / 2, S(36), S(20)), st.OsuLaunch, hover == "osulaunch");
            AddHit(lr, "osulaunch", () => { st.OsuLaunch = !st.OsuLaunch; st.Save(); Invalidate(); }, null, "Off: downloads wait until you open osu! yourself");

            TextRenderer.DrawText(g, osuInstallsLine, fSmall, new Rectangle(CX + S(2), card.Bottom + S(5), CW - S(4), S(18)), Theme.Dim, L);

            int top = card.Bottom + S(30);
            var jobs = app.Dl.Jobs.Where(j => j.IsOsu).ToList();
            Section(g, "DOWNLOADS", top);
            if (jobs.Any(j => j.Finished))
            {
                var cr = new Rectangle(W - Pad - S(110), top - S(4), S(110), S(22));
                TextRenderer.DrawText(g, "Clear finished", fSmall, cr, hover == "osuclear" ? Theme.Text : Theme.Sub, R);
                AddHit(cr, "osuclear", () => { foreach (var j in app.Dl.Jobs.Where(j => j.IsOsu && j.Finished).ToList()) app.Dl.Remove(j); });
            }
            int listTop = top + S(22);
            if (jobs.Count == 0)
                TextRenderer.DrawText(g, "No osu! downloads yet", fBody, new Rectangle(CX, listTop + S(24), CW, S(24)), Theme.Dim, C);
            else
            {
                // the newest few; the whole list is on the Downloads page
                int rows = Math.Max(1, (Height - FooterH - listTop) / RowH);
                for (int i = 0; i < Math.Min(rows, jobs.Count); i++)
                    DrawRow(g, jobs[i], new Rectangle(CX - S(6), listTop + i * RowH + S(2), CW + S(12), RowH - S(4)));
            }

            TextRenderer.DrawText(g, "Paste a map or skin link, or copy it and press Ctrl+Alt+D", fSmall,
                new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), Theme.Dim, L);
        }

        void PaintOsuRender(Graphics g)
        {

            // Replay preview card
            int y = S(52);
            var card = new Rectangle(CX, y, CW, S(94));
            Theme.Fill(g, card, Theme.Card, S(10));
            Edge(g, card, S(10));

            if (loadedReplay == null)
            {
                string title = !string.IsNullOrEmpty(osuReplayError) ? osuReplayError : "No .osr replay found";
                string sub = "Click Refresh, Browse, or drop an .osr file here";
                TextRenderer.DrawText(g, title, fBold, new Rectangle(card.X + S(14), card.Y + S(20), card.Width - S(28), S(24)),
                    !string.IsNullOrEmpty(osuReplayError) ? Theme.Red : Theme.Sub, C);
                TextRenderer.DrawText(g, sub, fSmall, new Rectangle(card.X + S(14), card.Y + S(48), card.Width - S(28), S(20)), Theme.Dim, C);
            }
            else
            {
                string srcTag = loadedReplay.SourceHint.HasValue ? OsuPaths.SourceLabel(loadedReplay.SourceHint.Value) : "File";
                int tagW = TextRenderer.MeasureText(g, srcTag, fSmall, Size.Empty, Measure).Width + S(16);
                var tagR = new Rectangle(card.Right - S(14) - tagW, card.Y + S(10), tagW, S(22));
                Theme.Fill(g, tagR, Theme.Field, S(6));
                TextRenderer.DrawText(g, srcTag, fSmall, tagR, Theme.Sub, C);

                MixedText.Draw(g, loadedReplay.DisplayMap, Weight.Bold, 10f, s, new Rectangle(card.X + S(14), card.Y + S(9), card.Width - S(34) - tagW, S(24)), Theme.Text);

                if (!loadedReplay.IsStandard)
                {
                    TextRenderer.DrawText(g, loadedReplay.PlayerName + "  ·  " + loadedReplay.ModeName, fBody,
                        new Rectangle(card.X + S(14), card.Y + S(36), card.Width - S(28), S(22)), Theme.Sub, L);
                    TextRenderer.DrawText(g, "Only osu! standard replays are supported.", fSmall,
                        new Rectangle(card.X + S(14), card.Y + S(62), card.Width - S(28), S(22)), Theme.Red, L);
                }
                else
                {
                    string mods = loadedReplay.ModsText;
                    int modW = TextRenderer.MeasureText(g, mods, fLabel, Size.Empty, Measure).Width + S(14);
                    var modR = new Rectangle(card.X + S(14), card.Y + S(38), modW, S(22));
                    Theme.Fill(g, modR, Theme.AccentSoft, S(6));
                    TextRenderer.DrawText(g, mods, fLabel, modR, Theme.AccentText, C);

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
                    TextRenderer.DrawText(g, counts, fSmall, new Rectangle(card.X + S(14), card.Y + S(66), card.Width - S(28), S(20)), Theme.Sub, L);
                }
            }

            // 3-button action row: Render & open | Render as link | Browse
            y = card.Bottom + S(8);
            bool busy = OsuEngine.IsBusy || osuUploading || osuInstalling;
            bool canRender = !busy && loadedReplay != null && loadedReplay.IsStandard;
            int agap = S(6);
            int browseW = S(96);
            int remW = CW - browseW - agap * 2;
            int openW = remW / 2;
            int linkW = remW - openW;
            var openBtn = new Rectangle(CX, y, openW, S(38));
            var linkBtn = new Rectangle(openBtn.Right + agap, y, linkW, S(38));
            var browseBtn = new Rectangle(linkBtn.Right + agap, y, browseW, S(38));

            if (busy)
            {
                string cancelLbl = osuUploading ? "Cancel upload" : osuInstalling ? "Cancel install" : "Cancel render";
                Button(g, new Rectangle(CX, y, CW, S(38)), cancelLbl, GCancel, "osucancel", CancelOsuWork, false);
            }
            else
            {
                Button(g, openBtn, "Render & open", GPlay, "osurenderopen", () => StartOsuRender(OsuRenderAction.OpenWhenDone), true, canRender, true);
                Button(g, linkBtn, "Render as link", GLink, "osurenderlink", () => StartOsuRender(OsuRenderAction.AsLink), false, canRender, true);
                Button(g, browseBtn, "Browse", GFolder, "osubrowse", BrowseReplay, false, true, true);
            }

            // Progress / Setup / Output strip
            y = openBtn.Bottom + S(8);
            var progCard = new Rectangle(CX, y, CW, S(62));
            Theme.Fill(g, progCard, Theme.Card, S(10));
            Edge(g, progCard, S(10));

            if (busy)
            {
                TextRenderer.DrawText(g, osuStatus, fBody, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), S(22)), Theme.Text, L);
                var br = new Rectangle(progCard.X + S(14), progCard.Y + S(40), progCard.Width - S(28), S(6));
                Theme.Fill(g, br, Theme.Track, S(3));
                if (osuProgress < 0)
                {
                    int seg = br.Width / 4;
                    int pos = (int)(((Environment.TickCount & int.MaxValue) / 4) % (br.Width + seg)) - seg;
                    var sr = Rectangle.Intersect(br, new Rectangle(br.X + pos, br.Y, seg, br.Height));
                    Theme.Fill(g, sr, Theme.Accent, S(3));
                }
                else
                {
                    Theme.Fill(g, new RectangleF(br.X, br.Y, (float)(br.Width * Math.Max(0, Math.Min(1, osuProgress))), br.Height), Theme.Accent, S(3));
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
                TextRenderer.DrawText(g, osuStatus, fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), progCard.Height - S(20)), Theme.Red, LWrap);
            }
            else if (!OsuEngine.Ready)
            {
                TextRenderer.DrawText(g, string.IsNullOrEmpty(osuStatus) ? "danser-go not installed yet (~35 MB)" : osuStatus,
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(116), S(20)), Theme.Text, L);
                TextRenderer.DrawText(g, "Downloads automatically on first render",
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(32), progCard.Width - S(116), S(18)), Theme.Dim, L);
                SmallButton(g, new Rectangle(progCard.Right - S(98), progCard.Y + S(17), S(84), S(28)), "Set up", "osusetup", SetupDanserOnly);
            }
            else
            {
                string msg = !string.IsNullOrEmpty(osuStatus) ? osuStatus : "Ready · saves to " + ShortFolder(OsuPaths.OsuOutputDir(app.S.Folder));
                TextRenderer.DrawText(g, msg, fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(10), progCard.Width - S(28), S(20)), Theme.Sub, LPath);
                TextRenderer.DrawText(g, "Reuses Pour's ffmpeg · GPU NVENC with CPU fallback",
                    fSmall, new Rectangle(progCard.X + S(14), progCard.Y + S(33), progCard.Width - S(28), S(18)), Theme.Dim, L);
            }

            // o!rdr-style Render Settings Card
            y = progCard.Bottom + S(10);
            Section(g, "RENDER SETTINGS", y);
            y += S(18);
            int rh = S(42);
            int togH = S(76);
            var setCard = new Rectangle(CX, y, CW, rh * 5 + togH);
            Theme.Fill(g, setCard, Theme.Card, S(10));
            Edge(g, setCard, S(10));
            using (var p = new Pen(Theme.Border, Math.Max(1, s)))
                for (int i = 1; i <= 5; i++) g.DrawLine(p, setCard.X + S(14), y + i * rh, setCard.Right - S(14), y + i * rh);

            var st = app.S;

            // Row 1: osu! Source + discreet folder override
            var r1 = new Rectangle(setCard.X, y, setCard.Width, rh);
            TextRenderer.DrawText(g, "osu! Source", fBody, new Rectangle(r1.X + S(14), r1.Y, S(120), r1.Height), Theme.Text, L);
            SmallButton(g, new Rectangle(r1.Right - S(72), r1.Y + S(7), S(58), S(28)), "Folder", "osupath", PickOsuFolderOverride);
            DropdownChip(g, new Rectangle(r1.Right - S(186), r1.Y + S(7), S(108), S(28)), OsuPaths.SourceLabel(ActiveOsuSource()), "osusrc", ShowSourceDropdown);

            // Row 2: Skin + compact '+' import (.osk) button
            var r2 = new Rectangle(setCard.X, y + rh, setCard.Width, rh);
            TextRenderer.DrawText(g, "Skin", fBody, new Rectangle(r2.X + S(14), r2.Y, S(76), r2.Height), Theme.Text, L);
            DropdownChip(g, new Rectangle(r2.Right - S(226), r2.Y + S(7), S(178), S(28)), st.OsuSkin, "osuskin", ShowSkinDropdown);
            var addSkinR = new Rectangle(r2.Right - S(42), r2.Y + S(7), S(28), S(28));
            Theme.Fill(g, addSkinR, hover == "osuaddskin" ? Theme.Selected : Theme.Field, S(7));
            Edge(g, addSkinR, S(7));
            TextRenderer.DrawText(g, GAdd, fIconSmall, addSkinR, hover == "osuaddskin" ? Theme.Text : Theme.Sub, C);
            AddHit(addSkinR, "osuaddskin", BrowseSkinOsk, null, "Import .osk skin (in osu! lazer: Settings > Skin > Export)");

            // Row 3: Quality
            var r3 = new Rectangle(setCard.X, y + rh * 2, setCard.Width, rh);
            TextRenderer.DrawText(g, "Quality", fBody, new Rectangle(r3.X + S(14), r3.Y, S(60), r3.Height), Theme.Text, L);
            var qKeys = new[] { "1080p60", "720p60", "compact" };
            int qIdx = Math.Max(0, Array.IndexOf(qKeys, st.OsuQuality));
            Segmented(g, new Rectangle(r3.Right - S(318), r3.Y + S(6), S(306), S(30)),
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
            TextRenderer.DrawText(g, "Drop an .osr replay or .osk skin onto this page", fSmall,
                new Rectangle(CX, Height - FooterH, CW, FooterH - S(6)), Theme.Dim, L);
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
