using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace NetPulse
{
    internal sealed class TrayController : ApplicationContext
    {
        private readonly ConfigStore store;
        private readonly HistoryStore history;
        private readonly IncidentStore incidents;
        private readonly IncidentTracker incidentTracker;
        private bool incidentsStopped;
        private readonly AutoStartManager startup;
        private readonly ProxyDetector detector = new ProxyDetector();
        private readonly FaviconFetcher favicons;
        private readonly Control dispatcher = new Control();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ToolWindowContextMenu menu = new ToolWindowContextMenu();
        private readonly HiddenMenuHost menuHost = new HiddenMenuHost();
        private readonly Timer scheduler = new Timer();
        private readonly Timer networkDebounce = new Timer { Interval = 600 };
        private readonly Timer displayLayout = new Timer { Interval = 250 };
        private readonly Dictionary<int, ToolStripMenuItem> intervalItems = new Dictionary<int, ToolStripMenuItem>();
        private readonly Dictionary<int, ToolStripMenuItem> activeIntervalItems = new Dictionary<int, ToolStripMenuItem>();
        private readonly Dictionary<string, CancellationTokenSource> iconRequests = new Dictionary<string, CancellationTokenSource>();
        private readonly HashSet<Task<FaviconFetchResult>> iconTasks = new HashSet<Task<FaviconFetchResult>>();
        private readonly ToolStripMenuItem statusItem, refreshItem, orbItem, pauseItem;
        private readonly ToolStripMenuItem floatingItem, taskbarItem;
        private readonly string uiDir;
        private readonly bool configLoadFailed;
        private AppConfig config;
        private StartupStatus startupStatus;
        private ProbeEngine engine;
        private ProbeSnapshot snapshot;
        private ProbeSnapshot progressSnapshot;
        private readonly object progressLock = new object();
        private ProbeSnapshot pendingProgress;
        private bool progressFlushQueued;
        private long lastAppliedProgressSeq;
        private string lastOrbLevel;
        private int? lastOrbLatency;
        private FloatingOrbForm orb;
        private DetailPopupForm detail;
        private WebPanelForm panel;
        private Icon trayIcon;
        private string iconKey, lastLoggedCode;
        private CancellationTokenSource running;
        private DateTime? outageStartedUtc;
        private bool queuedProbe, paused, sessionLocked, cleaning;
        private int networkGeneration;
        private volatile bool exiting;
        private DateTime nextProbe, graceUntil, lastProbeCompletedUtc = DateTime.MinValue;
        private Point trayAnchor;
        private int revision;

        internal TrayController(bool minimized)
        {
            string executable = Application.ExecutablePath;
            string executableDir = Path.GetDirectoryName(executable);
            uiDir = Path.Combine(executableDir, "ui");
            store = new ConfigStore(executableDir);
            history = new HistoryStore(store.DataDir);
            config = store.Load(out configLoadFailed);
            startup = new AutoStartManager(executable);
            try { startup.RepairIfEnabled(config.AutoStart); }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                store.Log("warning", "无法更新自启动", "自启动设置可在控制中心中检查。");
            }
            ReadStartup();
            if (configLoadFailed) store.Log("warning", "配置未能载入", "本次使用默认设置。");
            engine = new ProbeEngine(detector);
            favicons = new FaviconFetcher(store, detector);
            trayAnchor = DesktopUi.TrayAnchor();
            GC.KeepAlive(dispatcher.Handle);
            incidents = new IncidentStore(store.DataDir);
            incidentTracker = new IncidentTracker(incidents.Save, Dispatch);
            incidents.Changed += delegate
            {
                Dispatch(delegate
                {
                    if (panel != null && panel.Ready && panel.Visible)
                        panel.Post(new { type = "incidentsChanged" });
                });
            };

            statusItem = Item(menu.Items, "", null);
            menu.Items.Add(new ToolStripSeparator());
            refreshItem = Item(menu.Items, "立即检测", ManualRefresh);
            Item(menu.Items, "打开详情面板", () => OpenDetail(new Rectangle(trayAnchor, new Size(1, 1)), "tray"));
            Item(menu.Items, "复制诊断摘要", delegate
            {
                try { CopySummary(); }
                catch (ExternalException ex) { ReportActionError(ex); }
            });
            orbItem = Item(menu.Items, "显示悬浮窗", ToggleOrb);
            ToolStripMenuItem placement = Item(menu.Items, "展示位置", null);
            placement.DropDown = new ToolWindowDropDownMenu();
            placement.Enabled = true;
            floatingItem = Item(placement.DropDownItems, "桌面悬浮窗", () => SetOrbPlacement("floating"));
            taskbarItem = Item(placement.DropDownItems, "任务栏嵌入", () => SetOrbPlacement("taskbar"));
            pauseItem = Item(menu.Items, "", TogglePause);
            ToolStripMenuItem intervals = Item(menu.Items, "闲时检测间隔", null);
            intervals.DropDown = new ToolWindowDropDownMenu();
            intervals.Enabled = true;
            foreach (int interval in AppConfig.Intervals)
            {
                int seconds = interval;
                string label = seconds >= 120 ? (seconds / 60) + " 分钟" : seconds + " 秒";
                intervalItems.Add(seconds, Item(intervals.DropDownItems, label, delegate
                {
                    Change(next => next.IntervalSeconds = seconds, false);
                }));
            }
            ToolStripMenuItem activeIntervals = Item(menu.Items, "展开详情间隔", null);
            activeIntervals.DropDown = new ToolWindowDropDownMenu();
            activeIntervals.Enabled = true;
            foreach (int interval in AppConfig.ActiveIntervals)
            {
                int seconds = interval;
                string label = seconds == 0 ? "连续检测" : seconds == -1 ? "跟随闲时" : seconds + " 秒";
                activeIntervalItems.Add(seconds, Item(activeIntervals.DropDownItems, label, delegate
                {
                    Change(next => next.ActiveIntervalSeconds = seconds, false);
                }));
            }
            menu.Items.Add(new ToolStripSeparator());
            Item(menu.Items, "设置与外观…", () => OpenSettings(trayAnchor));
            Item(menu.Items, "退出", ExitThread);
            menu.Opening += delegate { UpdateMenu(); };
            menu.Closed += delegate { if (!exiting && !cleaning && orb != null) orb.EnsureAboveTaskbar(true); };
            tray.Text = "NetPulse";
            tray.ContextMenuStrip = menu;
            tray.MouseDown += delegate { trayAnchor = Cursor.Position; };
            tray.MouseClick += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left)
                    ToggleDetail(new Rectangle(trayAnchor, new Size(1, 1)), "tray", true);
            };

            scheduler.Tick += OnSchedule;
            networkDebounce.Tick += delegate
            {
                networkDebounce.Stop();
                if (!exiting && !cleaning) BeginGrace();
            };
            displayLayout.Tick += delegate
            {
                displayLayout.Stop();
                trayAnchor = DesktopUi.TrayAnchor();
                if (detail != null && !detail.IsDisposed) detail.DisplayChanged();
                if (panel != null) panel.DisplayChanged();
            };
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.DisplaySettingsChanged += OnDisplay;
            SystemEvents.SessionSwitch += OnSession;
            SystemEvents.UserPreferenceChanged += OnPreference;
            NetworkChange.NetworkAvailabilityChanged += OnNetwork;
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            UpdateSurfaces();
            tray.Visible = true;
            Dispatch(delegate
            {
                if (!minimized) OpenDetail(new Rectangle(trayAnchor, new Size(1, 1)), "tray");
                else RequestProbe(true);
            });
        }

        private static ToolStripMenuItem Item(ToolStripItemCollection target, string text, Action click)
        {
            var item = new ToolStripMenuItem(text) { Enabled = click != null };
            if (click != null) item.Click += delegate { click(); };
            target.Add(item);
            return item;
        }

        private ProbeSnapshot DisplaySnapshot()
        {
            return running != null && progressSnapshot != null ? progressSnapshot : snapshot;
        }

        private DiagnosisResult Diagnosis()
        {
            return Diagnosis(DisplaySnapshot());
        }

        private DiagnosisResult Diagnosis(ProbeSnapshot source)
        {
            if (paused) return DiagnosisResult.Paused();
            if (source != null) return source.Diagnosis;
            return DiagnosisResult.Create("waiting", "idle", "等待检测", "NetPulse 正在获取连接状态。");
        }

        private void UpdateMenu()
        {
            statusItem.Text = (Diagnosis().Title + LatencyText()).Replace("&", "&&");
            refreshItem.Enabled = running == null;
            orbItem.Checked = config.OrbEnabled;
            floatingItem.Checked = config.OrbPlacement == "floating";
            taskbarItem.Checked = config.OrbPlacement == "taskbar";
            pauseItem.Text = paused ? "恢复检测" : "暂停检测";
            foreach (KeyValuePair<int, ToolStripMenuItem> entry in intervalItems)
                entry.Value.Checked = entry.Key == config.IntervalSeconds;
            foreach (KeyValuePair<int, ToolStripMenuItem> entry in activeIntervalItems)
                entry.Value.Checked = entry.Key == config.ActiveIntervalSeconds;
        }

        private string RegionTooltipText(ProbeSnapshot display)
        {
            if (!config.DetectProxyRegion || config.ProxyMode == "direct" || display == null || display.Proxy == null)
                return "";
            string name = display.Proxy.EgressCountryName;
            if (string.IsNullOrEmpty(name)) name = RegionFlags.CountryName(display.Proxy.EgressCountryCode);
            return string.IsNullOrEmpty(name) ? "" : " · " + name;
        }

        private string LatencyText()
        {
            ProbeSnapshot display = DisplaySnapshot();
            if (display == null) return "";
            string name = display.PrimaryTargetName ?? "";
            string latency = display.PrimaryLatencyMs.HasValue ?
                display.PrimaryLatencyMs.Value.ToString(CultureInfo.InvariantCulture) + " ms" : "";
            string label = (name + " " + latency).Trim();
            return label.Length == 0 ? "" : " · " + label;
        }

        private void CopySummary()
        {
            ProbeSnapshot display = DisplaySnapshot();
            Clipboard.SetText(BuildRedactedSummary(config, display, Diagnosis(display)));
        }

        internal static string BuildRedactedSummary(AppConfig config, ProbeSnapshot snap, DiagnosisResult diag)
        {
            // Only fixed diagnosis titles, known route labels and preset names are safe to share.
            // Details, raw errors, custom labels and addresses can contain private information.
            var summary = new StringBuilder();
            DateTime time = DateTime.Now;
            bool hasTime = snap != null && DateTime.TryParse(snap.CheckedAtUtcIso, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out time);
            summary.Append("NetPulse 诊断摘要 · ").AppendLine((hasTime ? time.ToLocalTime() : DateTime.Now)
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            summary.Append("网络 · ").AppendLine(snap == null ? "待检测" : snap.NetworkAvailable ? "已连接" : "未连接");
            ProxyStatusInfo proxy = snap == null ? null : snap.Proxy;
            string mode = config != null ? config.ProxyMode : proxy != null ? proxy.Mode : null;
            summary.Append("代理模式 · ").Append(DetailPopupForm.ProxyModeName(mode, null));
            if (proxy != null && !string.IsNullOrEmpty(proxy.PrimaryType))
                summary.Append(" · ").Append(TargetProbeResult.RouteLabel(proxy.PrimaryType));
            if (proxy != null && !string.IsNullOrEmpty(proxy.EgressCountryCode))
            {
                string regionName = !string.IsNullOrEmpty(proxy.EgressCountryName)
                    ? proxy.EgressCountryName : RegionFlags.CountryName(proxy.EgressCountryCode);
                if (!string.IsNullOrEmpty(regionName)) summary.Append(" · 出口 ").Append(regionName);
            }
            summary.AppendLine();
            if (diag == null && snap != null) diag = snap.Diagnosis;
            summary.Append("诊断 · ").AppendLine(diag == null ? "等待检测" : diag.Title);
            if (snap != null && snap.PendingTargetIds != null) summary.AppendLine("本轮检测中，部分站点沿用上次结果。");
            if (snap != null && snap.Results != null)
            {
                List<ProbeTarget> presets = ProbeTarget.Presets();
                int custom = 0;
                foreach (TargetProbeResult row in snap.Results)
                {
                    ProbeTarget preset = presets.Find(item => item.Id == row.Id);
                    string name = preset != null ? preset.Name : "自定义站点 " + (++custom).ToString(CultureInfo.InvariantCulture);
                    summary.Append(name).Append(row.Success ? " · 可达" : " · 异常");
                    if (row.HttpStatus.HasValue) summary.Append(" · HTTP ").Append(row.HttpStatus.Value);
                    summary.Append(" · ").Append(TargetProbeResult.RouteLabel(row.Route))
                        .Append(" · ").Append(row.LatencyMs).Append(" ms");
                    summary.AppendLine();
                }
            }
            return summary.ToString().TrimEnd();
        }

        private void UpdateSurfaces()
        {
            if (exiting || cleaning) return;
            ProbeSnapshot display = DisplaySnapshot();
            DiagnosisResult diagnosis = Diagnosis();
            string tooltip = "NetPulse · " + diagnosis.Title + RegionTooltipText(display) + LatencyText();
            if (tooltip.Length > 63) tooltip = tooltip.Substring(0, char.IsHighSurrogate(tooltip[62]) ? 62 : 63);
            tray.Text = tooltip;
            string key = diagnosis.Level;
            if (key != iconKey)
            {
                Icon replacement = DrawTrayIcon(diagnosis.Level);
                tray.Icon = replacement;
                if (trayIcon != null) trayIcon.Dispose();
                trayIcon = replacement;
                iconKey = key;
            }

            if (config.OrbEnabled && orb == null)
            {
                orb = new FloatingOrbForm(config, (rect, side) => ToggleDetail(rect, side, false),
                    ShowContextMenu, SaveOrbPosition, sessionLocked, store.Log);
                if (IsDetailActive()) orb.SetPinnedOpen(true);
                lastOrbLevel = null;
                lastOrbLatency = null;
            }
            if (!config.OrbEnabled && orb != null)
            {
                orb.Close();
                orb.Dispose();
                orb = null;
                lastOrbLevel = null;
                lastOrbLatency = null;
            }
            if (orb != null)
            {
                orb.SetProbing(running != null);
                int? latency = display == null ? null : display.PrimaryLatencyMs;
                orb.Apply(config, diagnosis.Level, latency);
                lastOrbLevel = diagnosis.Level;
                lastOrbLatency = latency;
            }
            if (detail != null && !detail.IsDisposed && detail.Visible)
                detail.UpdateData(config, display, diagnosis, paused, running != null, running == null);
            if (panel != null)
            {
                panel.ApplyAppearance(config);
                SendState(panel);
            }
        }

        private static Icon DrawTrayIcon(string level)
        {
            using (var bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var backing = new SolidBrush(Color.FromArgb(22, 36, 59)))
            using (var edge = new Pen(DesktopUi.Tone(level), 2.8f))
            using (var pulse = new Pen(DesktopUi.Tone(level), 2.5f)
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillEllipse(backing, 1, 1, 30, 30);
                graphics.DrawEllipse(edge, 2.6f, 2.6f, 26.8f, 26.8f);
                graphics.DrawLines(pulse, new[] { new PointF(7, 16), new PointF(12, 16), new PointF(15, 10),
                    new PointF(18, 22), new PointF(21, 16), new PointF(25, 16) });
                IntPtr handle = bitmap.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        internal void Wake()
        {
            Dispatch(delegate
            {
                if (orb != null && orb.Visible) OpenDetail(orb.VisualBounds, orb.DockSide);
                else OpenDetail(new Rectangle(DesktopUi.TrayAnchor(), new Size(1, 1)), "tray");
            });
        }

        private void Dispatch(Action action)
        {
            if (exiting || dispatcher.IsDisposed) return;
            try
            {
                dispatcher.BeginInvoke(new Action(delegate { if (!exiting && !cleaning) action(); }));
            }
            catch (InvalidOperationException) { }
        }

        private void ToggleDetail(Rectangle anchorRect, string dockSide, bool fromTray)
        {
            if (cleaning || exiting || sessionLocked) return;
            if (IsDetailActive())
            {
                detail.Dismiss();
                return;
            }
            if (fromTray && detail != null && !detail.IsDisposed && detail.JustDeactivated(280)) return;
            OpenDetail(anchorRect, dockSide);
        }

        private void OpenDetail(Rectangle anchorRect, string dockSide)
        {
            if (cleaning || exiting || sessionLocked) return;
            if (detail == null || detail.IsDisposed)
            {
                detail = new DetailPopupForm(
                    ManualRefresh,
                    TogglePause,
                    () => OpenSettings(orb != null && orb.Visible ? orb.ScreenAnchor : trayAnchor),
                    favicons.CachedBytes,
                    isOpen =>
                    {
                        if (orb != null) orb.SetPinnedOpen(isOpen);
                        DateTime now = DateTime.UtcNow;
                        if (paused || now < graceUntil) return;
                        if (isOpen)
                        {
                            if (running != null) return;
                            DateTime activeDue = lastProbeCompletedUtc == DateTime.MinValue ? now :
                                lastProbeCompletedUtc.AddMilliseconds(EffectiveDelayMs(false));
                            if (activeDue < nextProbe) nextProbe = activeDue;
                        }
                        else
                        {
                            DateTime idleDue = (lastProbeCompletedUtc == DateTime.MinValue ? now : lastProbeCompletedUtc)
                                .AddSeconds(config.IntervalSeconds);
                            if (idleDue > nextProbe) nextProbe = idleDue;
                        }
                        ArmScheduler();
                    },
                    CopySummary, history,
                    () => OpenSettings(orb != null && orb.Visible ? orb.ScreenAnchor : trayAnchor, "logs"));
                detail.OnDeactivated = () => { if (orb != null) orb.EnsureAboveTaskbar(true); };
            }
            ProbeSnapshot display = DisplaySnapshot();
            detail.Present(anchorRect, dockSide, config, display, Diagnosis(), paused, running != null, running == null);
            if (!paused && DateTime.UtcNow >= graceUntil && snapshot == null)
                RequestProbe(true);
        }

        private void ShowContextMenu(Point point)
        {
            if (cleaning || exiting || sessionLocked) return;
            trayAnchor = point;
            if (detail != null && !detail.IsDisposed && detail.Visible) detail.HideImmediately();
            if (menuHost.Handle != IntPtr.Zero) SetForegroundWindow(menuHost.Handle);
            menu.Show(point);
        }

        private void OpenSettings(Point point, string tab = null)
        {
            if (cleaning || exiting || sessionLocked) return;
            ReadStartup();
            if (panel == null || panel.IsDisposed)
                panel = new WebPanelForm(uiDir, store.WebViewDataDir, OnMessage, delegate(WebPanelForm closed)
                {
                    if (panel == closed) panel = null;
                });
            panel.Open(point, config, tab);
            if (detail != null && !detail.IsDisposed && detail.Visible) detail.HideImmediately();
            SendState(panel);
            if (!paused && (snapshot == null || (DateTime.UtcNow - lastProbeCompletedUtc).TotalSeconds >= 5))
                RequestProbe(true);
        }

        private void ManualRefresh()
        {
            TunDetector.InvalidateCache();
            if (engine != null) engine.InvalidateEgress();
            RequestProbe(true);
        }

        private void ResetProgress()
        {
            progressSnapshot = null;
            lock (progressLock)
            {
                pendingProgress = null;
                progressFlushQueued = false;
                lastAppliedProgressSeq = 0;
            }
        }

        private void CancelProbe()
        {
            if (running != null) running.Cancel();
            ResetProgress();
        }

        private void FlushPendingProgress(CancellationTokenSource activeCts, ProbeEngine worker)
        {
            ProbeSnapshot partial;
            lock (progressLock)
            {
                // A delayed dispatch from an old round must not drain the current round's queue.
                if (running != activeCts || worker != engine || exiting || cleaning || activeCts.IsCancellationRequested) return;
                partial = pendingProgress;
                pendingProgress = null;
                progressFlushQueued = false;
                if (partial == null || partial.ProgressSequence <= lastAppliedProgressSeq) return;
                lastAppliedProgressSeq = partial.ProgressSequence;
            }
            progressSnapshot = partial;
            DiagnosisResult curDiag = Diagnosis();
            if (orb != null && (curDiag.Level != lastOrbLevel || partial.PrimaryLatencyMs != lastOrbLatency))
            {
                orb.Apply(config, curDiag.Level, partial.PrimaryLatencyMs);
                lastOrbLevel = curDiag.Level;
                lastOrbLatency = partial.PrimaryLatencyMs;
            }
            if (detail != null && !detail.IsDisposed && detail.Visible)
                detail.UpdateData(config, DisplaySnapshot(), curDiag, paused, true, false);
        }

        private bool IsDetailActive()
        {
            return detail != null && !detail.IsDisposed && detail.IsShowing;
        }

        private int EffectiveDelayMs(bool fastFailure)
        {
            if (IsDetailActive())
            {
                if (config.ActiveIntervalSeconds == 0) return fastFailure ? 1000 : 300;
                if (config.ActiveIntervalSeconds > 0) return config.ActiveIntervalSeconds * 1000;
            }
            return config.IntervalSeconds * 1000;
        }

        private async void RequestProbe(bool force)
        {
            if (exiting || cleaning) return;
            if (!force && (paused || DateTime.UtcNow < graceUntil)) return;
            if (running != null)
            {
                if (force && running.IsCancellationRequested) queuedProbe = true;
                return;
            }
            int roundGen = networkGeneration;
            Stopwatch roundSw = Stopwatch.StartNew();
            bool roundFailed = false;
            bool observe = !paused && DateTime.UtcNow >= graceUntil && !networkDebounce.Enabled;
            incidents.Maintain();
            var cancellation = new CancellationTokenSource();
            running = cancellation;
            try
            {
                ProbeEngine worker = engine;
                if (orb != null) orb.SetProbing(true);
                if (detail != null && !detail.IsDisposed && detail.Visible)
                    detail.UpdateData(config, DisplaySnapshot(), Diagnosis(), paused, true, false);
                SendState(panel);
                ArmScheduler();
                ProbeSnapshot result = await worker.RunAsync(config, cancellation.Token, delegate(ProbeSnapshot partial)
                {
                    lock (progressLock)
                    {
                        long latestQueuedSeq = pendingProgress == null ? lastAppliedProgressSeq : pendingProgress.ProgressSequence;
                        if (partial == null || partial.ProgressSequence <= latestQueuedSeq || cancellation.IsCancellationRequested ||
                            running != cancellation || worker != engine || exiting || cleaning) return;
                        pendingProgress = partial;
                        if (progressFlushQueued) return;
                        progressFlushQueued = true;
                        Dispatch(() => FlushPendingProgress(cancellation, worker));
                    }
                });
                if (exiting || cleaning || cancellation.IsCancellationRequested || worker != engine || running != cancellation) return;
                snapshot = result;
                progressSnapshot = null;
                lastProbeCompletedUtc = DateTime.UtcNow;
                DiagnosisResult diagnosis = result.Diagnosis;
                if (observe && !paused && roundGen == networkGeneration && !networkDebounce.Enabled &&
                    DateTime.UtcNow >= graceUntil)
                    incidentTracker.Observe(result, config);
                if (!paused) history.RecordProbe(result, DateTime.Now, config.SlowLatencyMs);
                if (!paused && (lastLoggedCode != diagnosis.Code || outageStartedUtc.HasValue != diagnosis.IsFailure))
                {
                    string detailText = diagnosis.Detail;
                    int outageSecs = 0;
                    if (diagnosis.IsFailure && !outageStartedUtc.HasValue) outageStartedUtc = DateTime.UtcNow;
                    else if (outageStartedUtc.HasValue && !diagnosis.IsFailure)
                    {
                        outageSecs = Math.Max(1, (int)Math.Round((DateTime.UtcNow - outageStartedUtc.Value).TotalSeconds));
                        outageStartedUtc = null;
                        detailText += "（异常持续约 " + outageSecs + " 秒）";
                    }
                    store.Log(diagnosis.Level, diagnosis.Title, detailText);
                    history.RecordEvent(diagnosis.Level, diagnosis.Title, outageSecs, DateTime.Now);
                    lastLoggedCode = diagnosis.Code;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                roundFailed = true;
                if (!cleaning && !exiting)
                {
                    store.Log("error", "检测未能完成", "探测错误代码 " + ex.HResult.ToString("X8") + "。");
                    SendNotice(panel, "检测未能完成。请查看事件日志。", true);
                }
            }
            finally
            {
                running = null;
                ResetProgress();
                cancellation.Dispose();
                if (!exiting && !cleaning)
                {
                    bool again = queuedProbe;
                    queuedProbe = false;
                    DateTime now = DateTime.UtcNow;
                    if (roundGen == networkGeneration)
                    {
                        ProbeSnapshot display = DisplaySnapshot();
                        bool fastFailure = roundFailed || (roundSw.ElapsedMilliseconds < 250 && display != null &&
                            display.Diagnosis != null && display.Diagnosis.IsFailure);
                        nextProbe = now < graceUntil ? graceUntil : now.AddMilliseconds(EffectiveDelayMs(fastFailure));
                    }
                    try { UpdateSurfaces(); }
                    finally
                    {
                        ArmScheduler();
                        if (again) Dispatch(() => RequestProbe(true));
                    }
                }
            }
        }

        private void ArmScheduler()
        {
            scheduler.Stop();
            if (exiting || cleaning) return;
            DateTime now = DateTime.UtcNow;
            DateTime due = nextProbe >= graceUntil ? nextProbe : graceUntil;
            DateTime next = !paused && running == null ? due : DateTime.MaxValue;
            if (next == DateTime.MaxValue) return;
            scheduler.Interval = (int)Math.Min(int.MaxValue, Math.Max(25, Math.Ceiling((next - now).TotalMilliseconds)));
            scheduler.Start();
        }

        private void OnSchedule(object sender, EventArgs args)
        {
            scheduler.Stop();
            DateTime now = DateTime.UtcNow;
            if (!paused && running == null && now >= nextProbe && now >= graceUntil) RequestProbe(false);
            else ArmScheduler();
        }

        private void OnPower(object sender, PowerModeChangedEventArgs args)
        {
            if (args.Mode == PowerModes.Suspend) Dispatch(delegate { BeginGrace("sleep"); });
            if (args.Mode == PowerModes.Resume) Dispatch(delegate { BeginGrace("resume"); });
        }

        private void OnNetwork(object sender, NetworkAvailabilityEventArgs args)
        {
            Dispatch(delegate { BeginGrace("network"); });
        }

        private void OnAddressChanged(object sender, EventArgs args)
        {
            Dispatch(delegate
            {
                incidentTracker.Interrupt("network");
                networkDebounce.Stop();
                networkDebounce.Start();
            });
        }

        private void BeginGrace(string reason = "network")
        {
            incidentTracker.Interrupt(reason);
            TunDetector.InvalidateCache();
            networkGeneration++;
            graceUntil = DateTime.UtcNow.AddSeconds(config.WakeGraceSeconds);
            nextProbe = graceUntil;
            queuedProbe = false;
            CancelProbe();
            if (engine != null) engine.InvalidateEgress();
            ArmScheduler();
        }

        private void OnDisplay(object sender, EventArgs args)
        {
            Dispatch(delegate
            {
                if (orb != null) orb.DisplayChanged();
                displayLayout.Stop();
                displayLayout.Start();
            });
        }

        private void OnSession(object sender, SessionSwitchEventArgs args)
        {
            if (args.Reason != SessionSwitchReason.SessionLock && args.Reason != SessionSwitchReason.SessionUnlock) return;
            Dispatch(delegate
            {
                sessionLocked = args.Reason == SessionSwitchReason.SessionLock;
                if (orb != null) orb.SetLocked(sessionLocked);
                if (sessionLocked)
                {
                    if (detail != null && !detail.IsDisposed) detail.HideImmediately();
                    if (panel != null) panel.HidePanel();
                }
            });
        }

        private void OnPreference(object sender, UserPreferenceChangedEventArgs args)
        {
            if (args.Category == UserPreferenceCategory.General || args.Category == UserPreferenceCategory.Color ||
                args.Category == UserPreferenceCategory.VisualStyle) Dispatch(UpdateSurfaces);
        }

        private void TogglePause()
        {
            paused = !paused;
            queuedProbe = false;
            if (paused)
            {
                incidentTracker.Interrupt("pause");
                CancelProbe();
            }
            else if (DateTime.UtcNow >= graceUntil) RequestProbe(true);
            else nextProbe = graceUntil;
            store.Log("info", paused ? "检测已暂停" : "检测已恢复", "");
            UpdateSurfaces();
            ArmScheduler();
        }

        private void ToggleOrb()
        {
            Change(next => next.OrbEnabled = !next.OrbEnabled, false);
        }

        private void SetOrbPlacement(string placement)
        {
            Change(next =>
            {
                next.OrbPlacement = placement;
                next.OrbEnabled = true;
            }, false);
        }

        private bool SaveOrbPosition(DisplayAnchor anchor)
        {
            if (configLoadFailed && revision == 0) return false;
            return Change(anchor.SaveTo, false);
        }

        private bool Change(Action<AppConfig> apply, bool invalidate, string scope = null)
        {
            try
            {
                AppConfig candidate = ConfigStore.Copy(config);
                apply(candidate);
                Commit(ConfigStore.Normalize(candidate), invalidate);
                return true;
            }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                ReportActionError(ex, scope);
                return false;
            }
        }

        private void Commit(AppConfig candidate, bool invalidate)
        {
            store.Save(candidate);
            if (candidate.AutoStart != config.AutoStart)
            {
                try { startup.SetEnabled(candidate.AutoStart); }
                catch
                {
                    store.Save(config);
                    throw;
                }
                ReadStartup();
            }
            bool timingChanged = candidate.IntervalSeconds != config.IntervalSeconds ||
                candidate.ActiveIntervalSeconds != config.ActiveIntervalSeconds;
            config = candidate;
            if (timingChanged)
            {
                DateTime now = DateTime.UtcNow;
                nextProbe = now < graceUntil ? graceUntil : lastProbeCompletedUtc == DateTime.MinValue ? now :
                    lastProbeCompletedUtc.AddMilliseconds(EffectiveDelayMs(false));
            }
            revision++;
            if (invalidate)
            {
                incidentTracker.Interrupt("config");
                CancelProbe();
                engine = new ProbeEngine(detector);
                snapshot = null;
                lastOrbLevel = null;
                lastOrbLatency = null;
                lastLoggedCode = null;
            }
            UpdateSurfaces();
            ArmScheduler();
            if (invalidate && !paused && DateTime.UtcNow >= graceUntil) RequestProbe(true);
        }

        private void ReadStartup()
        {
            try { startupStatus = startup.ReadStatus(); }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                startupStatus = new StartupStatus();
            }
        }

        private void SendState(WebPanelForm view)
        {
            if (view == null || !view.Ready || !view.Visible) return;
            view.Post(new
            {
                type = "state", mode = view.Mode, config, revision,
                snapshot = snapshot == null ? null : new
                {
                    snapshot.CheckedAtUtcIso, snapshot.NetworkAvailable,
                    snapshot.Proxy, snapshot.Diagnosis, snapshot.Results, snapshot.PrimaryLatencyMs
                },
                diagnosis = Diagnosis(snapshot), paused,
                busy = running != null, canRefresh = running == null,
                portable = store.Portable, startup = startupStatus, configLoadFailed, systemDark = DesktopUi.SystemUsesDark()
            });
        }

        private static void SendNotice(WebPanelForm view, string message, bool error, string scope = null)
        {
            if (view != null && !view.IsDisposed) view.Post(new { type = "notice", message, error, scope });
        }

        private void OnMessage(WebPanelForm view, string type, Dictionary<string, object> payload)
        {
            if (exiting || cleaning || view != panel) return;
            string scope = type == "saveSettings" ? "settings" : type == "targetSave" ? "site" :
                type == "iconRefresh" ? "icon" : null;
            try
            {
                switch (type)
                {
                    case "ready": SendState(view); return;
                    case "close": view.HidePanel(); return;
                    case "settings": OpenSettings(view.PlacementAnchor); return;
                    case "detail":
                        view.HidePanel();
                        if (orb != null && orb.Visible) OpenDetail(orb.VisualBounds, orb.DockSide);
                        else OpenDetail(new Rectangle(trayAnchor, new Size(1, 1)), "tray");
                        return;
                    case "refresh": ManualRefresh(); return;
                    case "pause": TogglePause(); return;
                    case "orb": ToggleOrb(); return;
                    case "iconRequest": SendCachedIcon(view, ReadText(payload, "id", 64)); return;
                }
                if (view.Mode != "settings") return;
                switch (type)
                {
                    case "saveSettings":
                        SaveSettings(view, payload);
                        break;
                    case "targetEnabled": SetTargetEnabled(payload); break;
                    case "targetSave": SaveTarget(payload); break;
                    case "targetDelete": DeleteTarget(payload); break;
                    case "iconRefresh": RefreshIcon(view, FindTarget(ReadText(payload, "id", 64))); break;
                    case "resetOrb":
                        if (Change(next => next.ResetOrbPosition(), false)) SendNotice(view, "悬浮窗位置已重置。", false);
                        break;
                    case "incidentsList":
                    case "incidentDetail":
                    case "incidentCopy":
                        ReadIncident(view, type, payload);
                        break;
                    case "events": view.Post(new { type = "events", events = store.ReadEvents() }); break;
                    case "openData": OpenData(); break;
                    case "export": Export(view); break;
                    case "import": Import(view); break;
                    case "clean": Clean(view); break;
                }
            }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                ReportActionError(ex, scope);
            }
        }

        private async void ReadIncident(WebPanelForm view, string type, Dictionary<string, object> payload)
        {
            bool list = type == "incidentsList";
            bool copy = type == "incidentCopy";
            int seq = 0;
            try
            {
                if (!copy) seq = ReadInt(payload, "seq");
                string id = list ? null : ReadText(payload, "id", 32);
                if (!list && !IncidentStore.ValidId(id)) throw new InvalidDataException("故障记录编号无效。");
                await incidents.Ready;
                if (exiting || cleaning || view != panel || !view.Ready || !view.Visible) return;
                if (list)
                {
                    view.Post(new { type, seq, items = incidents.List(), unavailable = incidents.Unavailable });
                    return;
                }
                IncidentRecord record = await Task.Run(() => incidents.Read(id));
                if (exiting || cleaning || view != panel || !view.Ready || !view.Visible) return;
                if (record == null) throw new InvalidDataException("故障记录已过期或不可读，请刷新列表。");
                string report = IncidentReport.Format(record);
                if (copy)
                {
                    Clipboard.SetText(report);
                    SendNotice(view, "已复制脱敏故障报告。", false);
                }
                else view.Post(new { type, seq, id, report });
            }
            catch (Exception ex)
            {
                if (!IsLocalError(ex) && !(ex is ExternalException)) throw;
                if (exiting || cleaning || view != panel || !view.Ready || !view.Visible) return;
                if (!copy) view.Post(new { type, seq, error = true });
                SendNotice(view, copy ? "无法复制故障报告，请重试。" : "无法读取故障记录，请刷新重试。", true);
            }
        }

        private void SaveSettings(WebPanelForm view, Dictionary<string, object> payload)
        {
            string section = "";
            int seq = 0;
            try
            {
                section = ReadText(payload, "section", 16);
                if (payload.ContainsKey("seq")) seq = ReadInt(payload, "seq");
                var fields = ReadValue(payload, "fields") as Dictionary<string, object>;
                if (fields == null) throw new InvalidDataException("设置数据无效。");
                AppConfig candidate = ConfigStore.Copy(config);
                ApplySection(candidate, section, fields);
                Commit(ConfigStore.Normalize(candidate), section == "proxy");
                if (view != null && !view.IsDisposed)
                    view.Post(new { type = "settingsSaved", section, seq });
            }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                bool validation = ex is InvalidDataException;
                string message = validation ? ex.Message : "无法保存设置。错误代码 " + ex.HResult.ToString("X8") + "。";
                if (view != null && view.Ready && !view.IsDisposed)
                {
                    view.Post(new { type = "settingsSaveFailed", section, seq, validation, message });
                    if (view.Visible) SendNotice(view, message, true, "settings");
                }
                else if (view != null && view.Visible)
                    MessageBox.Show(message, "NetPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void ApplySection(AppConfig next, string section, Dictionary<string, object> values)
        {
            switch (section)
            {
                case "general":
                    next.AutoStart = ReadBool(values, "AutoStart");
                    next.IntervalSeconds = ReadInt(values, "IntervalSeconds");
                    if (values.ContainsKey("ActiveIntervalSeconds"))
                        next.ActiveIntervalSeconds = ReadInt(values, "ActiveIntervalSeconds");
                    next.SlowLatencyMs = ReadInt(values, "SlowLatencyMs");
                    next.WakeGraceSeconds = ReadInt(values, "WakeGraceSeconds");
                    break;
                case "proxy":
                    next.ProxyMode = ReadText(values, "ProxyMode", 16);
                    next.CustomProxyUrl = ConfigStore.SanitizedProxyUrl(ReadText(values, "CustomProxyUrl", 2048));
                    if (next.ProxyMode == "custom" && next.CustomProxyUrl.Length == 0)
                        throw new InvalidDataException("请输入有效的 HTTP、HTTPS 或 SOCKS5 代理地址。");
                    next.DetectClientNodeName = ReadBool(values, "DetectClientNodeName");
                    if (values.ContainsKey("DetectProxyRegion"))
                        next.DetectProxyRegion = ReadBool(values, "DetectProxyRegion");
                    break;
                case "windows":
                    next.OrbEnabled = ReadBool(values, "OrbEnabled");
                    if (values.ContainsKey("OrbPlacement"))
                        next.OrbPlacement = ReadText(values, "OrbPlacement", 12);
                    next.OrbShape = ReadText(values, "OrbShape", 12);
                    next.OrbOpacity = ReadNumber(values, "OrbOpacity");
                    next.OrbAutoHideEdge = ReadBool(values, "OrbAutoHideEdge");
                    next.OrbAutoHideDelayMs = ReadInt(values, "OrbAutoHideDelayMs");
                    next.OrbHideOnFullscreen = ReadBool(values, "OrbHideOnFullscreen");
                    next.OrbLockPosition = ReadBool(values, "OrbLockPosition");
                    break;
                case "appearance":
                    next.Theme = ReadText(values, "Theme", 12);
                    next.Accent = ReadText(values, "Accent", 12);
                    next.ColorMode = ReadText(values, "ColorMode", 12);
                    next.ReducedMotion = ReadBool(values, "ReducedMotion");
                    break;
                default: throw new InvalidDataException("设置页无效。");
            }
        }

        private ProbeTarget FindTarget(string id)
        {
            return config.Targets.Find(target => target.Id == id);
        }

        private void SetTargetEnabled(Dictionary<string, object> fields)
        {
            string id = ReadText(fields, "id", 64);
            bool enabled = ReadBool(fields, "enabled");
            ProbeTarget target = FindTarget(id);
            if (target == null || target.Enabled == enabled) return;
            Change(next => next.Targets.Find(item => item.Id == id).Enabled = enabled, true);
        }

        private void SaveTarget(Dictionary<string, object> fields)
        {
            string id = ReadText(fields, "id", 64);
            ProbeTarget prior = id.Length == 0 ? null : FindTarget(id);
            if (id.Length > 0 && prior == null) throw new InvalidDataException("找不到可编辑的站点。");
            bool include = fields.ContainsKey("includeInOverall") ? ReadBool(fields, "includeInOverall") : true;
            AppConfig candidate = ConfigStore.Copy(config);
            if (prior != null && prior.IsBuiltin)
            {
                ProbeTarget preset = candidate.Targets.Find(item => item.Id == id);
                preset.Enabled = ReadBool(fields, "enabled");
                preset.IncludeInOverall = include;
                Commit(ConfigStore.Normalize(candidate), true);
                panel.Post(new { type = "targetSaved", id = id });
                return;
            }
            var target = new ProbeTarget
            {
                Id = prior == null ? Guid.NewGuid().ToString("N") : prior.Id,
                Name = ReadText(fields, "name", 80), Url = ReadText(fields, "url", 2048),
                Method = ReadText(fields, "method", 4), Channel = ReadText(fields, "channel", 8),
                ValidStatusCodes = ReadText(fields, "codes", 200), TimeoutMs = ReadInt(fields, "timeout"),
                Enabled = ReadBool(fields, "enabled"), IncludeInOverall = include
            };
            ConfigStore.NormalizeTarget(target);
            if (prior == null) candidate.Targets.Add(target);
            else candidate.Targets[candidate.Targets.FindIndex(item => item.Id == prior.Id)] = target;
            Commit(ConfigStore.Normalize(candidate), true);
            panel.Post(new { type = "targetSaved", id = target.Id });
            if (prior != null && prior.Url != target.Url)
            {
                CancelIcon(prior.Id);
                if (detail != null && !detail.IsDisposed) detail.InvalidateIcon(prior.Id);
                try { favicons.RemoveCached(prior); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (target.Enabled) RefreshIcon(panel, target);
        }

        private void DeleteTarget(Dictionary<string, object> fields)
        {
            ProbeTarget target = FindTarget(ReadText(fields, "id", 64));
            if (target == null || target.IsBuiltin) return;
            if (Change(next => next.Targets.RemoveAll(item => item.Id == target.Id), true))
            {
                CancelIcon(target.Id);
                if (detail != null && !detail.IsDisposed) detail.InvalidateIcon(target.Id);
                try { favicons.RemoveCached(target); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                SendNotice(panel, "站点已删除。", false);
            }
        }

        private void SendCachedIcon(WebPanelForm view, string id)
        {
            ProbeTarget target = FindTarget(id);
            if (target != null && !target.IsBuiltin)
                view.Post(new { type = "icon", id, url = target.Url, data = favicons.CachedDataUri(target) });
        }

        private void CancelIcon(string id)
        {
            CancellationTokenSource prior;
            if (iconRequests.TryGetValue(id, out prior)) prior.Cancel();
        }

        private async void RefreshIcon(WebPanelForm view, ProbeTarget target)
        {
            if (target == null || target.IsBuiltin) return;
            CancelIcon(target.Id);
            var cancellation = new CancellationTokenSource();
            iconRequests[target.Id] = cancellation;
            SendNotice(view, "正在获取站点图标…", false, "icon");
            Task<FaviconFetchResult> task = favicons.FetchAsync(target, config, cancellation.Token);
            iconTasks.Add(task);
            try
            {
                FaviconFetchResult result = await task;
                ProbeTarget current = FindTarget(target.Id);
                if (exiting || cleaning || cancellation.IsCancellationRequested || current == null || current.Url != target.Url) return;
                WebPanelForm currentView = panel;
                if (currentView != null && currentView.Ready)
                    currentView.Post(new { type = "icon", id = target.Id, url = target.Url, data = result.DataUri });
                if (detail != null && !detail.IsDisposed) detail.InvalidateIcon(target.Id);
                SendNotice(view, result.Fresh ? "站点图标已更新。" : "未能获取新图标，已保留原有或默认图标。", false, "icon");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!exiting && !cleaning && !cancellation.IsCancellationRequested)
                {
                    store.Log("warning", "图标更新失败", "错误代码 " + ex.HResult.ToString("X8") + "。");
                    SendNotice(view, "图标更新失败。", true, "icon");
                }
            }
            finally
            {
                iconTasks.Remove(task);
                CancellationTokenSource active;
                if (iconRequests.TryGetValue(target.Id, out active) && active == cancellation) iconRequests.Remove(target.Id);
                cancellation.Dispose();
            }
        }

        private void OpenData()
        {
            Directory.CreateDirectory(store.DataDir);
            Process.Start(new ProcessStartInfo(store.DataDir) { UseShellExecute = true });
        }

        private void Export(WebPanelForm view)
        {
            using (var dialog = new SaveFileDialog { Filter = "JSON 配置 (*.json)|*.json", FileName = "NetPulse-settings.json",
                AddExtension = true, DefaultExt = "json", OverwritePrompt = true, RestoreDirectory = true })
            {
                if (dialog.ShowDialog(view) != DialogResult.OK) return;
                if (Path.GetFullPath(dialog.FileName).Equals(Path.Combine(store.DataDir, "config.json"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择当前配置文件之外的导出位置。");
                store.Export(dialog.FileName, config);
                SendNotice(view, "已导出分享配置。", false);
            }
        }

        private void Import(WebPanelForm view)
        {
            using (var dialog = new OpenFileDialog { Filter = "JSON 配置 (*.json)|*.json", CheckFileExists = true, RestoreDirectory = true })
            {
                if (dialog.ShowDialog(view) != DialogResult.OK) return;
                if (MessageBox.Show(view, "导入将替换当前站点与设置。是否继续？", "导入配置",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                Commit(store.Import(dialog.FileName, config), true);
                foreach (CancellationTokenSource request in iconRequests.Values.ToArray()) request.Cancel();
                if (detail != null && !detail.IsDisposed) detail.InvalidateAllIcons();
                store.Log("info", "已导入分享配置", "");
                SendNotice(view, "配置已导入。", false);
            }
        }

        private async void Clean(WebPanelForm view)
        {
            if (MessageBox.Show(view, "将关闭开机自启，清理以下目录中的配置、日志、故障记录和站点图标：" +
                Environment.NewLine + store.DataDir + Environment.NewLine + "同时清理面板缓存并退出 NetPulse。是否继续？",
                "清理本机数据", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            try { startup.SetEnabled(false); }
            catch (Exception ex)
            {
                if (!IsLocalError(ex)) throw;
                ReportActionError(ex);
                return;
            }
            cleaning = true;
            incidentsStopped = true;
            incidentTracker.Discard();
            Task writer = incidents.Stop(true);
            if (history != null) history.DiscardPending();
            tray.Visible = false;
            scheduler.Stop();
            CancelProbe();
            foreach (CancellationTokenSource request in iconRequests.Values) request.Cancel();
            view.Dispose();
            if (detail != null && !detail.IsDisposed) detail.Hide();
            if (orb != null) orb.Hide();
            Task<FaviconFetchResult>[] pending = iconTasks.ToArray();
            try { await Task.WhenAll(pending); }
            catch (Exception) { }
            try
            {
                if (await Task.WhenAny(writer, Task.Delay(5000)) != writer)
                    throw new IOException("等待故障记录写入结束超时。");
                await writer;
                await Task.Run(async delegate
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        bool retry = false;
                        try
                        {
                            IncidentStore.Clean(store.DataDir);
                            store.Clean();
                        }
                        catch (IOException) { if (attempt >= 9) throw; retry = true; }
                        catch (UnauthorizedAccessException) { if (attempt >= 9) throw; retry = true; }
                        if (!retry) return;
                        await Task.Delay(400).ConfigureAwait(false);
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("开机自启已关闭。部分本地数据无法删除，错误代码 " + ex.HResult.ToString("X8") + "。",
                    "NetPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            ExitThread();
        }

        private static object ReadValue(Dictionary<string, object> fields, string name)
        {
            object value;
            if (!fields.TryGetValue(name, out value)) throw new InvalidDataException("缺少设置字段。");
            return value;
        }

        private static string ReadText(Dictionary<string, object> fields, string name, int max)
        {
            string value = ReadValue(fields, name) as string;
            if (value == null || value.Length > max) throw new InvalidDataException("文本字段无效或太长。");
            return value;
        }

        private static int ReadInt(Dictionary<string, object> fields, string name)
        {
            object value = ReadValue(fields, name);
            if (!(value is int)) throw new InvalidDataException("请输入整数。");
            return (int)value;
        }

        private static double ReadNumber(Dictionary<string, object> fields, string name)
        {
            object value = ReadValue(fields, name);
            if (!(value is int || value is decimal || value is double)) throw new InvalidDataException("请输入数值。");
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        private static bool ReadBool(Dictionary<string, object> fields, string name)
        {
            object value = ReadValue(fields, name);
            if (!(value is bool)) throw new InvalidDataException("开关字段无效。");
            return (bool)value;
        }

        private static bool IsLocalError(Exception ex)
        {
            return ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is Win32Exception ||
                ex is FormatException || ex is OverflowException;
        }

        private void ReportActionError(Exception ex, string scope = null)
        {
            string message = ex is InvalidDataException ? ex.Message : "无法完成操作。错误代码 " + ex.HResult.ToString("X8") + "。";
            if (panel != null && panel.Ready && panel.Visible) SendNotice(panel, message, true, scope);
            else MessageBox.Show(message, "NetPulse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void StopIncidents()
        {
            if (incidentsStopped) return;
            incidentsStopped = true;
            incidentTracker.Interrupt("exit");
            incidents.Stop(false).Wait(1500);
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            StopIncidents();
            if (!cleaning && history != null) history.Flush();
            tray.Visible = false;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                exiting = true;
                StopIncidents();
                if (!cleaning && history != null) history.Flush();
                SystemEvents.PowerModeChanged -= OnPower;
                SystemEvents.DisplaySettingsChanged -= OnDisplay;
                SystemEvents.SessionSwitch -= OnSession;
                SystemEvents.UserPreferenceChanged -= OnPreference;
                NetworkChange.NetworkAvailabilityChanged -= OnNetwork;
                NetworkChange.NetworkAddressChanged -= OnAddressChanged;
                CancelProbe();
                foreach (CancellationTokenSource request in iconRequests.Values) request.Cancel();
                scheduler.Dispose();
                networkDebounce.Dispose();
                displayLayout.Dispose();
                if (panel != null) panel.Dispose();
                if (detail != null && !detail.IsDisposed) detail.Dispose();
                if (orb != null) orb.Dispose();
                tray.Dispose();
                menu.Dispose();
                menuHost.DestroyHandle();
                if (trayIcon != null) trayIcon.Dispose();
                dispatcher.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class ToolWindowContextMenu : ContextMenuStrip
        {
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle = (cp.ExStyle | DesktopUi.ToolWindow) & ~0x00040000;
                    return cp;
                }
            }
        }

        private sealed class ToolWindowDropDownMenu : ToolStripDropDownMenu
        {
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle = (cp.ExStyle | DesktopUi.ToolWindow) & ~0x00040000;
                    return cp;
                }
            }
        }

        private sealed class HiddenMenuHost : NativeWindow
        {
            internal HiddenMenuHost()
            {
                var cp = new CreateParams
                {
                    Caption = "",
                    Style = unchecked((int)0x80000000),
                    ExStyle = DesktopUi.ToolWindow
                };
                CreateHandle(cp);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr window);
    }
}
