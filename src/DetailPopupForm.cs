using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetPulse
{
    internal sealed class DetailPopupForm : Form
    {
        private sealed class HitRegion
        {
            internal string Key;
            internal RectangleF DipBounds;
            internal bool Enabled;
        }

        private sealed class PointerFeedback
        {
            private sealed class Highlight
            {
                internal readonly MotionValue Hover = new MotionValue();
                internal readonly MotionValue Press = new MotionValue();
            }

            private readonly Dictionary<string, Highlight> items = new Dictionary<string, Highlight>();
            private readonly List<string> expired = new List<string>();

            internal bool Running { get; private set; }

            internal void Set(string hovered, string pressed, bool still)
            {
                if (hovered != null && !items.ContainsKey(hovered)) items.Add(hovered, new Highlight());
                if (pressed != null && !items.ContainsKey(pressed)) items.Add(pressed, new Highlight());
                foreach (KeyValuePair<string, Highlight> entry in items)
                {
                    entry.Value.Hover.To(entry.Key == hovered ? 1 : 0, still ? 0 : 0.13);
                    entry.Value.Press.To(entry.Key == pressed ? 1 : 0, still ? 0 : 0.10);
                }
                Advance(0);
            }

            internal float Hover(string key)
            {
                Highlight value;
                return items.TryGetValue(key, out value) ? (float)value.Hover.Value : 0;
            }

            internal float Press(string key)
            {
                Highlight value;
                return items.TryGetValue(key, out value) ? (float)value.Press.Value : 0;
            }

            internal void Advance(double dt)
            {
                Running = false;
                expired.Clear();
                foreach (KeyValuePair<string, Highlight> entry in items)
                {
                    var value = entry.Value;
                    value.Hover.Advance(dt);
                    value.Press.Advance(dt);
                    bool moving = value.Hover.Running || value.Press.Running;
                    if (!moving && value.Hover.Value == 0 && value.Press.Value == 0) expired.Add(entry.Key);
                    Running |= moving;
                }
                foreach (string key in expired) items.Remove(key);
            }
        }

        private sealed class CardFonts : IDisposable
        {
            internal readonly Font Brand = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font Caption = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            internal readonly Font HeroTitle = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font HeroMetric = new Font("Segoe UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font KpiMetric = new Font("Segoe UI", 15.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font HeroUnit = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
            internal readonly Font Small = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
            internal readonly Font SmallBold = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font Micro = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel);
            internal readonly Font SiteName = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font Latency = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly StringFormat LeftCenter = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.Character, FormatFlags = StringFormatFlags.NoWrap };
            internal readonly StringFormat RightCenter = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.Character, FormatFlags = StringFormatFlags.NoWrap };
            internal readonly StringFormat Center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            internal readonly StringFormat HeroLine = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            internal readonly StringFormat Tight = (StringFormat)StringFormat.GenericTypographic.Clone();

            internal CardFonts()
            {
                Tight.FormatFlags |= StringFormatFlags.NoWrap;
            }

            public void Dispose()
            {
                Brand.Dispose();
                Caption.Dispose();
                HeroTitle.Dispose();
                HeroMetric.Dispose();
                KpiMetric.Dispose();
                HeroUnit.Dispose();
                Small.Dispose();
                SmallBold.Dispose();
                Micro.Dispose();
                SiteName.Dispose();
                Latency.Dispose();
                LeftCenter.Dispose();
                RightCenter.Dispose();
                Center.Dispose();
                HeroLine.Dispose();
                Tight.Dispose();
            }
        }

        private const int CardWidthDip = 362;
        private const int ProxyRowDip = 44;
        private const int ShadowPadDip = 14;
        private const int SlideOffsetDip = 8;
        private const int DrawerDip = 74;
        private const int PageCount = 2;

        private readonly Action onRefresh;
        private readonly Action onTogglePause;
        private readonly Action onToggleSaver;
        private readonly Action onOpenSettings;
        private readonly Func<ProbeTarget, byte[]> loadIconBytes;
        private readonly Action<bool> onVisibilityChanged;
        private readonly Action onCopySummary;
        private readonly HistoryStore historyStore;
        private readonly Action onOpenLogs;
        internal Action OnDeactivated;
        private readonly LayeredSurface surface = new LayeredSurface();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly FrameClock frame = new FrameClock();
        private readonly AnimationClockScope precision = new AnimationClockScope();
        private readonly MotionValue reveal = new MotionValue();
        private readonly MotionValue pageOffset = new MotionValue();
        private readonly MotionValue ratio = new MotionValue();
        private readonly BarFxNative.StatusMotion status = new BarFxNative.StatusMotion();
        private readonly PointerFeedback feedback = new PointerFeedback();
        private readonly Odometer digits = new Odometer();
        private readonly BarFxNative fx = new BarFxNative();
        private readonly BarFxNative.SnowField heroSnow = new BarFxNative.SnowField();
        private readonly BarFxNative.SnowField railSnow = new BarFxNative.SnowField();
        private readonly Timer animation = new Timer();
        private readonly Timer copyReset = new Timer { Interval = 1500 };
        private readonly Timer freshness = new Timer { Interval = 15000 };
        private sealed class RowMotion
        {
            internal readonly Odometer Latency = new Odometer();
            internal readonly MotionValue BarRatio = new MotionValue();
            internal readonly MotionValue ProbingAlpha = new MotionValue();
            internal readonly MotionValue SparkCap = new MotionValue();
            internal readonly MotionValue SparkReveal = new MotionValue();
            internal readonly BarFxNative.StatusMotion RowStatus = new BarFxNative.StatusMotion();
            internal readonly TextCrossfade CodeBadge = new TextCrossfade();
            internal readonly TextCrossfade Subtext = new TextCrossfade();
            internal string LastCheckedIso;
            internal bool HasPrevTail;
            internal float PrevTailYNorm;
            internal bool Initialized;

            internal bool Running
            {
                get
                {
                    return Latency.Running || BarRatio.Running || ProbingAlpha.Running || SparkCap.Running ||
                        SparkReveal.Running || RowStatus.Running ||
                        CodeBadge.Running || Subtext.Running;
                }
            }

            internal void Advance(double dt)
            {
                Latency.Advance(dt);
                BarRatio.Advance(dt);
                ProbingAlpha.Advance(dt);
                SparkCap.Advance(dt);
                SparkReveal.Advance(dt);
                RowStatus.Advance(dt);
                CodeBadge.Advance(dt);
                Subtext.Advance(dt);
            }
        }

        private sealed class CardMotion
        {
            internal readonly TextCrossfade HeroStatus = new TextCrossfade();
            internal readonly TextCrossfade HeroTime = new TextCrossfade();
            internal readonly TextCrossfade HeroTitle = new TextCrossfade();
            internal readonly TextCrossfade HeroDetail = new TextCrossfade();
            internal readonly TextCrossfade ProxyGroupCount = new TextCrossfade();
            internal readonly TextCrossfade DirectGroupCount = new TextCrossfade();
            internal readonly TextCrossfade RefreshLabel = new TextCrossfade();
            internal readonly TextCrossfade PauseLabel = new TextCrossfade();
            internal readonly TextCrossfade SaverLabel = new TextCrossfade();
            internal readonly TextCrossfade EgressName = new TextCrossfade();
            internal readonly MotionValue RefreshEnabled = new MotionValue();
            internal readonly MotionValue SaverActive = new MotionValue();
            internal readonly MotionValue EgressAlpha = new MotionValue();
            internal string EgressCode = "";
            internal int ProxyCount, DirectCount;
            internal readonly Dictionary<string, RowMotion> Rows = new Dictionary<string, RowMotion>(StringComparer.Ordinal);
            private readonly List<string> stale = new List<string>();
            private bool initialized;

            internal bool Running
            {
                get
                {
                    if (HeroStatus.Running || HeroTime.Running || HeroTitle.Running || HeroDetail.Running ||
                        ProxyGroupCount.Running || DirectGroupCount.Running ||
                        RefreshLabel.Running || PauseLabel.Running || SaverLabel.Running || EgressName.Running ||
                        RefreshEnabled.Running || SaverActive.Running || EgressAlpha.Running)
                        return true;
                    foreach (RowMotion row in Rows.Values)
                        if (row.Running) return true;
                    return false;
                }
            }

            internal void Advance(double dt)
            {
                HeroStatus.Advance(dt);
                HeroTime.Advance(dt);
                HeroTitle.Advance(dt);
                HeroDetail.Advance(dt);
                ProxyGroupCount.Advance(dt);
                DirectGroupCount.Advance(dt);
                RefreshLabel.Advance(dt);
                PauseLabel.Advance(dt);
                SaverLabel.Advance(dt);
                EgressName.Advance(dt);
                RefreshEnabled.Advance(dt);
                SaverActive.Advance(dt);
                EgressAlpha.Advance(dt);
                foreach (RowMotion row in Rows.Values) row.Advance(dt);
            }

            internal void Update(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag, bool isPaused, bool isBusy,
                bool allowRefresh, bool useDark, bool still)
            {
                bool snapInit = still || !initialized;
                initialized = true;

                DiagnosisResult d = diag ?? DiagnosisResult.Create("waiting", "idle", "等待检测", "NetPulse 正在获取连接状态。");
                string source = snap != null && !string.IsNullOrEmpty(snap.PrimaryTargetName) ? " · " + snap.PrimaryTargetName : "";
                HeroStatus.Set(StatusLabel(d.Level) + source, snapInit, 0.18);
                bool live = cfg.ActiveIntervalSeconds == 0 && !isPaused;
                string checkedAt = snap != null ? snap.CheckedAtUtcIso : null;
                string time = live ? (string.IsNullOrEmpty(checkedAt) ? "实时检测中…" : "实时 · " + FormatLocalClock(checkedAt))
                    : (isBusy ? "检测中…" : FormatLocalClock(checkedAt));
                HeroTime.Set(time, snapInit, 0.18);
                HeroTitle.Set(d.Title, snapInit, 0.20);
                HeroDetail.Set(d.Detail, snapInit, 0.20);

                ProxyStatusInfo proxy = snap != null ? snap.Proxy : null;
                string egressCode = cfg.DetectProxyRegion && cfg.ProxyMode != "direct" && proxy != null
                    ? RegionFlags.NormalizeCode(proxy.EgressCountryCode) : "";
                if (egressCode.Length > 0)
                {
                    string egressLabel = !string.IsNullOrEmpty(proxy.EgressCountryName)
                        ? proxy.EgressCountryName : RegionFlags.CountryName(egressCode);
                    EgressCode = egressCode;
                    EgressName.Set(egressLabel, snapInit, 0.20);
                    if (snapInit) EgressAlpha.Snap(1);
                    else EgressAlpha.To(1, 0.20);
                }
                else
                {
                    if (snapInit)
                    {
                        EgressCode = "";
                        EgressName.Set("", true, 0);
                        EgressAlpha.Snap(0);
                    }
                    else
                    {
                        EgressAlpha.To(0, 0.18);
                    }
                }

                RefreshLabel.Set(allowRefresh ? "立即检测" : live ? "实时检测中" : "检测中…", snapInit, 0.16);
                PauseLabel.Set(isPaused ? "恢复" : "暂停", snapInit, 0.16);
                SaverLabel.Set(cfg.DataSaverMode ? "省流中" : "省流", snapInit, 0.16);
                if (snapInit)
                {
                    RefreshEnabled.Snap(allowRefresh ? 1 : 0);
                    SaverActive.Snap(cfg.DataSaverMode ? 1 : 0);
                }
                else
                {
                    RefreshEnabled.To(allowRefresh ? 1 : 0, 0.16);
                    SaverActive.To(cfg.DataSaverMode ? 1 : 0, 0.18);
                }

                List<ProbeTarget> proxyTargets, directTargets;
                SplitTargets(cfg, out proxyTargets, out directTargets);
                ProxyCount = proxyTargets.Count;
                DirectCount = directTargets.Count;
                var resultById = new Dictionary<string, TargetProbeResult>(StringComparer.Ordinal);
                if (snap != null && snap.Results != null)
                {
                    foreach (TargetProbeResult r in snap.Results) resultById[r.Id] = r;
                }
                ProxyGroupCount.Set(CountLabel(proxyTargets, resultById), snapInit, 0.18);
                DirectGroupCount.Set(CountLabel(directTargets, resultById), snapInit, 0.18);

                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                int slowCap = Math.Max(1, cfg.SlowLatencyMs);

                UpdateRowList(proxyTargets, activeIds, snap, resultById, cfg, useDark, slowCap, isBusy, still);
                UpdateRowList(directTargets, activeIds, snap, resultById, cfg, useDark, slowCap, isBusy, still);

                stale.Clear();
                foreach (string key in Rows.Keys)
                    if (!activeIds.Contains(key)) stale.Add(key);
                foreach (string key in stale) Rows.Remove(key);
            }

            private static string CountLabel(List<ProbeTarget> items, Dictionary<string, TargetProbeResult> results)
            {
                int ok = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    TargetProbeResult r;
                    if (results.TryGetValue(items[i].Id, out r) && r.Success) ok++;
                }
                return ok.ToString(CultureInfo.InvariantCulture) + "/" + items.Count.ToString(CultureInfo.InvariantCulture) + " 可达";
            }

            private void UpdateRowList(List<ProbeTarget> targets, HashSet<string> activeIds, ProbeSnapshot snap,
                Dictionary<string, TargetProbeResult> resultById, AppConfig cfg, bool useDark,
                int slowCap, bool isBusy, bool still)
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ProbeTarget t = targets[i];
                    activeIds.Add(t.Id);
                    RowMotion row;
                    if (!Rows.TryGetValue(t.Id, out row))
                    {
                        row = new RowMotion();
                        Rows.Add(t.Id, row);
                    }
                    bool rowStill = still || !row.Initialized;

                    TargetProbeResult res;
                    resultById.TryGetValue(t.Id, out res);
                    bool hasResult = res != null;
                    bool ok = hasResult && res.Success;
                    bool slow = ok && res.LatencyMs >= slowCap;
                    string rowLevel = !hasResult ? "idle" : !ok ? "error" : slow ? "warning" : "healthy";
                    float barTarget = !hasResult ? 0f : !ok ? 1f : Math.Max(0.10f, Math.Min(1f, res.LatencyMs / (float)slowCap));
                    string codeLabel = !hasResult ? "待测" : (res.HttpStatus.HasValue ? res.HttpStatus.Value.ToString(CultureInfo.InvariantCulture) : "ERR");
                    string subtext = !hasResult ? "" : ok ? RouteAndAge(res) : res.Error;
                    bool isRowPending = isBusy && (snap == null || snap.PendingTargetIds == null || snap.PendingTargetIds.Contains(t.Id));

                    row.Latency.Set(ok ? (int?)res.LatencyMs : null, rowStill, hasResult ? "异常" : "—");
                    if (rowStill) row.BarRatio.Snap(barTarget);
                    else row.BarRatio.To(barTarget, 0.24);
                    row.RowStatus.Set(cfg, useDark, rowLevel, rowStill);
                    row.CodeBadge.Set(codeLabel, rowStill, 0.18);
                    row.Subtext.Set(subtext, rowStill, 0.20);
                    if (rowStill) row.ProbingAlpha.Snap(isRowPending ? 1 : 0);
                    else row.ProbingAlpha.To(isRowPending ? 1 : 0, 0.20);

                    ProbeSample[] samples = null;
                    if (snap != null && snap.History != null) snap.History.TryGetValue(t.Id, out samples);
                    float targetCap = slowCap;
                    if (samples != null)
                    {
                        int count = Math.Min(30, samples.Length);
                        int start = samples.Length - count;
                        for (int sIdx = 0; sIdx < count; sIdx++)
                        {
                            ProbeSample s = samples[start + sIdx];
                            if (s.Success && s.LatencyMs.HasValue && s.LatencyMs.Value > targetCap)
                                targetCap = s.LatencyMs.Value;
                        }
                    }

                    string checkedIso = res != null ? res.CheckedAtUtcIso : null;
                    if (rowStill)
                    {
                        row.SparkCap.Snap(targetCap);
                        row.SparkReveal.Snap(1);
                        row.LastCheckedIso = checkedIso;
                    }
                    else
                    {
                        row.SparkCap.To(targetCap, 0.26);
                        if (checkedIso != null && checkedIso != row.LastCheckedIso)
                        {
                            row.HasPrevTail = false;
                            if (samples != null && samples.Length >= 2)
                            {
                                ProbeSample prev = samples[samples.Length - 2];
                                if (prev.Success && prev.LatencyMs.HasValue)
                                {
                                    row.HasPrevTail = true;
                                    row.PrevTailYNorm = Math.Min(1f, prev.LatencyMs.Value / Math.Max(1f, (float)row.SparkCap.Value));
                                }
                            }
                            row.LastCheckedIso = checkedIso;
                            row.SparkReveal.Snap(0);
                            row.SparkReveal.To(1, 0.22);
                        }
                    }
                    row.Initialized = true;
                }
            }
        }

        private readonly CardFonts fonts = new CardFonts();
        private readonly CardMotion cardMotion = new CardMotion();
        private readonly List<HitRegion> hits = new List<HitRegion>();
        private readonly Dictionary<string, Bitmap> iconBitmaps = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> badgeCache = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private Bitmap shellCache;
        private string shellCacheKey;

        private AppConfig config;
        private ProbeSnapshot snapshot;
        private DiagnosisResult diagnosis;
        private Rectangle anchorRect;
        private string dockSide = "none";
        private Rectangle layoutAnchor;
        private string layoutDockSide;
        private int layoutProxyCount, layoutDirectCount;
        private Rectangle finalCardBounds;
        private int dpi = 96;
        private int cardHeightDip = 360;
        private int listAreaHeightDip;
        private int totalListContentDip;
        private float scrollDip, scrollTarget;
        private bool paused;
        private bool busy;
        private bool canRefresh = true;
        private bool dark, disposing;
        private long deactivatedAtMs = -10000;
        private string hoverKey;
        private string pressKey;
        private int slideDirX;
        private int slideDirY;
        private string expandedTargetId, focusedTargetId;
        private string timings, httpNote, sampleStats, resolution;
        private string copyLabel = "复制摘要";
        private int pageIndex;
        private long lastPageFlipMs = -10000;
        private long lastWheelMs = -10000;
        private int wheelAccum;
        private HistoryRange historyRange = HistoryRange.Day;
        private int historyDayOffset;
        private bool historyFine = true;
        private bool historySmooth = true;
        private string historyTargetId = "";
        private bool historyScopeMenuOpen;
        private int historyScopeScroll;
        private HistoryViewModel cachedHistoryVm;
        private string cachedHistoryKey;
        private HistoryPageLayout historyLayout;
        private PointF? hoverDip;
        private long lastRenderMs = -10000;
        private bool pendingRender;

        internal DetailPopupForm(
            Action refresh,
            Action togglePause,
            Action toggleSaver,
            Action openSettings,
            Func<ProbeTarget, byte[]> iconLoader,
            Action<bool> visibilityChanged)
            : this(refresh, togglePause, toggleSaver, openSettings, iconLoader, visibilityChanged, null, null, null)
        {
        }

        internal DetailPopupForm(
            Action refresh,
            Action togglePause,
            Action toggleSaver,
            Action openSettings,
            Func<ProbeTarget, byte[]> iconLoader,
            Action<bool> visibilityChanged,
            Action copySummary,
            HistoryStore history,
            Action openLogs)
        {
            onRefresh = refresh;
            onTogglePause = togglePause;
            onToggleSaver = toggleSaver;
            onOpenSettings = openSettings;
            loadIconBytes = iconLoader;
            onVisibilityChanged = visibilityChanged;
            onCopySummary = copySummary;
            historyStore = history;
            onOpenLogs = openLogs;
            copyReset.Tick += delegate
            {
                copyReset.Stop();
                copyLabel = "复制摘要";
                if (IsShowing) Render();
            };
            freshness.Tick += delegate
            {
                if (!IsShowing || snapshot == null || snapshot.Results == null) return;
                foreach (TargetProbeResult result in snapshot.Results)
                {
                    RowMotion row;
                    if (result.Success && cardMotion.Rows.TryGetValue(result.Id, out row))
                        row.Subtext.Set(RouteAndAge(result), true);
                }
                Render();
            };

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AccessibleName = "NetPulse 详情卡片";
            KeyPreview = true;

            animation.Tick += OnAnimateTick;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= DesktopUi.Layered | DesktopUi.ToolWindow | DesktopUi.Topmost;
                return parameters;
            }
        }

        internal bool IsShowing { get { return Visible && reveal.Target > 0; } }

        internal bool JustDeactivated(int windowMs)
        {
            return (clock.ElapsedMilliseconds - deactivatedAtMs) <= windowMs;
        }

        internal void Present(Rectangle anchor, string side, AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag,
            bool isPaused, bool isBusy, bool allowRefresh)
        {
            anchorRect = anchor;
            dockSide = side ?? "none";
            bool wasVisible = Visible;
            ResetDrawer();
            focusedTargetId = null;
            pageIndex = 0;
            pageOffset.Snap(0);
            wheelAccum = 0;
            hoverDip = null;
            historyTargetId = "";
            historyScopeMenuOpen = false;
            historyScopeScroll = 0;
            cachedHistoryKey = null;
            ApplyData(cfg, snap, diag, isPaused, isBusy, allowRefresh, !wasVisible);
            scrollDip = scrollTarget = 0;
            hoverKey = null;
            pressKey = null;
            feedback.Set(null, null, true);

            if (!IsHandleCreated) CreateHandle();
            ComputeLayoutAndPlacement();
            if (!wasVisible) reveal.Snap(0);
            reveal.To(1, config.ReducedMotion ? 0 : 0.135);
            Render();
            if (!Visible) Show();
            Activate();
            if (!wasVisible) onVisibilityChanged(true);
            UpdateTimers();
        }

        internal void UpdateData(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag, bool isPaused, bool isBusy, bool allowRefresh)
        {
            string previousExpanded = expandedTargetId;
            ApplyData(cfg, snap, diag, isPaused, isBusy, allowRefresh, !Visible);
            if (!Visible) return;
            if (cfg.ReducedMotion && reveal.Target == 0) { HideImmediately(); return; }
            if (previousExpanded != expandedTargetId ||
                layoutProxyCount != cardMotion.ProxyCount ||
                layoutDirectCount != cardMotion.DirectCount || layoutAnchor != anchorRect || layoutDockSide != dockSide ||
                dpi != DesktopUi.DpiAt(AnchorCenter()))
                ComputeLayoutAndPlacement();
            Render();
            UpdateTimers();
        }

        private void ApplyData(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag, bool isPaused, bool isBusy,
            bool allowRefresh, bool opening)
        {
            config = cfg;
            snapshot = snap;
            diagnosis = diag;
            paused = isPaused;
            busy = isBusy;
            canRefresh = allowRefresh;
            dark = DesktopUi.IsDark(cfg);
            string level = diag == null ? "idle" : diag.Level;
            bool still = cfg.ReducedMotion || opening;
            digits.Set(PrimaryLatency(snap), still);
            status.Set(cfg, dark, level, still);
            ratio.To(PassRatio(cfg, snap), still ? 0 : 0.24);
            cardMotion.Update(cfg, snap, diag, isPaused, isBusy, allowRefresh, dark, still);
            if (focusedTargetId != null && !cardMotion.Rows.ContainsKey(focusedTargetId)) focusedTargetId = null;
            if (expandedTargetId != null)
            {
                if (!cardMotion.Rows.ContainsKey(expandedTargetId)) ResetDrawer();
                else UpdateDrawer();
            }
            if (!cfg.ReducedMotion) return;
            reveal.Snap(reveal.Target);
            scrollDip = scrollTarget;
            feedback.Set(hoverKey, pressKey, true);
        }

        private static int? PrimaryLatency(ProbeSnapshot snap)
        {
            return snap == null ? null : snap.PrimaryLatencyMs;
        }

        private static float PassRatio(AppConfig cfg, ProbeSnapshot snap)
        {
            if (snap == null || snap.Results == null || snap.Results.Count == 0) return 0;
            var included = new HashSet<string>(StringComparer.Ordinal);
            int enabledCount = 0;
            if (cfg != null && cfg.Targets != null)
            {
                foreach (ProbeTarget target in cfg.Targets)
                {
                    if (!target.Enabled) continue;
                    enabledCount++;
                    if (target.IncludeInOverall) included.Add(target.Id);
                }
            }
            int passes = 0;
            foreach (TargetProbeResult result in snap.Results)
                if (result.Success && (included.Count == 0 || included.Contains(result.Id))) passes++;
            int total = included.Count > 0 ? included.Count : Math.Max(enabledCount, snap.Results.Count);
            return passes / (float)Math.Max(1, total);
        }

        internal void DisplayChanged()
        {
            if (!Visible || config == null) return;
            ComputeLayoutAndPlacement();
            Render();
        }

        internal void InvalidateIcon(string targetId)
        {
            Bitmap old;
            if (iconBitmaps.TryGetValue(targetId, out old))
            {
                iconBitmaps.Remove(targetId);
                if (old != null) old.Dispose();
            }
            string prefix = targetId + "|";
            var removeKeys = new List<string>();
            foreach (string key in badgeCache.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal)) removeKeys.Add(key);
            foreach (string key in removeKeys)
            {
                Bitmap b = badgeCache[key];
                badgeCache.Remove(key);
                if (b != null) b.Dispose();
            }
            if (Visible) Render();
        }

        private static void ClearBitmaps(Dictionary<string, Bitmap> cache)
        {
            foreach (Bitmap bitmap in cache.Values)
                if (bitmap != null) bitmap.Dispose();
            cache.Clear();
        }

        internal void InvalidateAllIcons()
        {
            ClearBitmaps(iconBitmaps);
            ClearBitmaps(badgeCache);
            if (!disposing && Visible) Render();
        }

        internal void Dismiss()
        {
            if (!IsShowing) return;
            if (config != null && config.ReducedMotion)
            {
                HideImmediately();
                return;
            }
            reveal.To(0, 0.105);
            UpdateTimers();
        }

        internal void HideImmediately()
        {
            historyScopeMenuOpen = false;
            historyScopeScroll = 0;
            reveal.Snap(0);
            StopAnimation();
            if (!Visible) return;
            Hide();
            onVisibilityChanged(false);
        }

        private Point AnchorCenter()
        {
            return new Point(anchorRect.Left + anchorRect.Width / 2, anchorRect.Top + anchorRect.Height / 2);
        }

        private void ComputeLayoutAndPlacement()
        {
            Point centerAnchor = AnchorCenter();
            Screen screen = Screen.FromPoint(centerAnchor);
            Rectangle area = screen.WorkingArea;
            dpi = DesktopUi.DpiAt(centerAnchor);
            int margin = DesktopUi.Scale(10, dpi);
            area.Inflate(-margin, -margin);

            layoutAnchor = anchorRect;
            layoutDockSide = dockSide;
            layoutProxyCount = cardMotion.ProxyCount;
            layoutDirectCount = cardMotion.DirectCount;

            int contentH = 0;
            if (layoutProxyCount > 0) contentH += 24 + layoutProxyCount * 48;
            if (layoutDirectCount > 0) contentH += (layoutProxyCount > 0 ? 8 : 0) + 24 + layoutDirectCount * 48;
            if (layoutProxyCount == 0 && layoutDirectCount == 0) contentH = 60;
            if (expandedTargetId != null) contentH += DrawerDip;
            totalListContentDip = contentH;

            int fixedChromeDip = 44 + 104 + 8 + ProxyRowDip + 8 + 52 + 10;
            int maxCardDip = Math.Max(260, (int)Math.Floor(area.Height * 96.0 / dpi));
            int maxListDip = Math.Min(340, Math.Max(96, maxCardDip - fixedChromeDip));
            listAreaHeightDip = Math.Min(totalListContentDip, maxListDip);
            int maxScroll = Math.Max(0, totalListContentDip - listAreaHeightDip);
            scrollDip = Math.Min(scrollDip, maxScroll);
            scrollTarget = Math.Min(scrollTarget, maxScroll);
            cardHeightDip = fixedChromeDip + listAreaHeightDip;

            int cardW = DesktopUi.Scale(CardWidthDip, dpi);
            int cardH = DesktopUi.Scale(cardHeightDip, dpi);
            int gap = DesktopUi.Scale(10, dpi);

            int x, y;
            slideDirX = 0;
            slideDirY = 1;

            if (dockSide == "taskbar" || dockSide == "tray")
            {
                x = area.Right - cardW;
                if (anchorRect.Bottom <= screen.WorkingArea.Top + gap)
                {
                    y = area.Top;
                    slideDirY = -1;
                }
                else
                {
                    y = area.Bottom - cardH;
                    slideDirY = 1;
                }
            }
            else if (dockSide == "left")
            {
                x = anchorRect.Right + gap;
                y = anchorRect.Top - DesktopUi.Scale(12, dpi);
                slideDirX = -1;
                slideDirY = 0;
            }
            else if (dockSide == "right")
            {
                x = anchorRect.Left - gap - cardW;
                y = anchorRect.Top - DesktopUi.Scale(12, dpi);
                slideDirX = 1;
                slideDirY = 0;
            }
            else if (dockSide == "top")
            {
                x = anchorRect.Left + (anchorRect.Width - cardW) / 2;
                y = anchorRect.Bottom + gap;
                slideDirX = 0;
                slideDirY = -1;
            }
            else
            {
                x = anchorRect.Right - cardW;
                if (x < area.Left) x = anchorRect.Left;
                if (anchorRect.Top - gap - cardH >= area.Top)
                {
                    y = anchorRect.Top - gap - cardH;
                    slideDirY = 1;
                }
                else if (anchorRect.Bottom + gap + cardH <= area.Bottom)
                {
                    y = anchorRect.Bottom + gap;
                    slideDirY = -1;
                }
                else
                {
                    y = area.Bottom - cardH;
                    slideDirY = 1;
                }
            }

            finalCardBounds = DesktopUi.Clamp(new Rectangle(x, y, cardW, cardH), area);
        }

        private static void SplitTargets(AppConfig cfg, out List<ProbeTarget> proxyTargets, out List<ProbeTarget> directTargets)
        {
            proxyTargets = new List<ProbeTarget>();
            directTargets = new List<ProbeTarget>();
            if (cfg == null || cfg.Targets == null) return;
            foreach (ProbeTarget t in cfg.Targets)
            {
                if (!t.Enabled) continue;
                if (string.Equals(t.Channel, "direct", StringComparison.OrdinalIgnoreCase)) directTargets.Add(t);
                else proxyTargets.Add(t);
            }
        }

        private void UpdateTimers()
        {
            bool transition = reveal.Running || pageOffset.Running || digits.Running || ratio.Running || status.Running || feedback.Running ||
                cardMotion.Running || scrollDip != scrollTarget || (!busy && fx.Boost > 0.005f);
            bool onPage0 = pageIndex == 0 || pageOffset.Running;
            bool ambient = onPage0 && config != null && (config.Theme != "minimal" || busy);
            bool needsTick = transition || ambient || pendingRender;
            if (!Visible || config == null || (config.ReducedMotion && !pendingRender) || !needsTick)
            {
                StopAnimation();
                return;
            }
            int interval = (transition || pendingRender) ? 15 : 16;
            precision.SetActive(transition || ambient);
            if (animation.Interval != interval) animation.Interval = interval;
            if (!animation.Enabled)
            {
                frame.Reset();
                animation.Start();
            }
        }

        private void StopAnimation()
        {
            animation.Stop();
            precision.SetActive(false);
        }

        private void OnAnimateTick(object sender, EventArgs args)
        {
            if (!Visible)
            {
                pendingRender = false;
                StopAnimation();
                return;
            }
            if (config.ReducedMotion)
            {
                if (pendingRender) Render();
                UpdateTimers();
                return;
            }
            double dt = frame.Tick();
            reveal.Advance(dt);
            if (reveal.Value <= 0 && reveal.Target == 0)
            {
                HideImmediately();
                return;
            }
            pageOffset.Advance(dt);
            ratio.Advance(dt);
            status.Advance(dt);
            feedback.Advance(dt);
            digits.Advance(dt);
            cardMotion.Advance(dt);
            scrollDip += (scrollTarget - scrollDip) * (float)(1 - Math.Exp(-dt / 0.036));
            if (Math.Abs(scrollDip - scrollTarget) < 0.06f) scrollDip = scrollTarget;
            if (pageIndex == 0 || pageOffset.Running) fx.Advance(dt, busy);
            Render();
            UpdateTimers();
        }

        private Bitmap EnsureShellCache(Size bitmapSize, int curDpi, int padPx, int widthDip, int heightDip,
            AppConfig cfg, bool useDark)
        {
            string key = bitmapSize.Width.ToString(CultureInfo.InvariantCulture) + "|" +
                bitmapSize.Height.ToString(CultureInfo.InvariantCulture) + "|" +
                curDpi.ToString(CultureInfo.InvariantCulture) + "|" +
                padPx.ToString(CultureInfo.InvariantCulture) + "|" +
                cfg.Theme + "|" + cfg.Accent + "|" + (useDark ? "d" : "l");
            if (shellCache != null && shellCacheKey == key) return shellCache;
            if (shellCache != null) { shellCache.Dispose(); shellCache = null; }
            var bmp = new Bitmap(bitmapSize.Width, bitmapSize.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float scale = curDpi / 96f;
                g.TranslateTransform(padPx, padPx);
                g.ScaleTransform(scale, scale);
                DrawStaticShell(g, widthDip, heightDip, cfg, useDark, fonts);
            }
            shellCache = bmp;
            shellCacheKey = key;
            return bmp;
        }

        private Bitmap ResolveBadgeBitmap(ProbeTarget target)
        {
            if (target == null) return null;
            string key = (target.Id ?? "") + "|" + (target.Name ?? "") + "|" +
                dpi.ToString(CultureInfo.InvariantCulture) + "|" + (dark ? "d" : "l");
            Bitmap cached;
            if (badgeCache.TryGetValue(key, out cached)) return cached;
            if (badgeCache.Count >= 64) ClearBitmaps(badgeCache);
            int px = DesktopUi.Scale(26, dpi) + 2;
            var bmp = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float scale = dpi / 96f;
                g.TranslateTransform(1f, 1f);
                g.ScaleTransform(scale, scale);
                DesktopUi.DrawSiteIcon(g, new RectangleF(0f, 0f, 26f, 26f), target, ResolveIconBitmap(target), dark);
            }
            badgeCache[key] = bmp;
            return bmp;
        }

        private void Render()
        {
            if (config == null || !IsHandleCreated) return;
            pendingRender = false;
            int pad = DesktopUi.Scale(ShadowPadDip, dpi);
            Size bitmapSize = new Size(finalCardBounds.Width + pad * 2, finalCardBounds.Height + pad * 2);
            surface.Ensure(bitmapSize);
            Bitmap cachedShell = EnsureShellCache(bitmapSize, dpi, pad, CardWidthDip, cardHeightDip, config, dark);

            double eased = reveal.Value;

            int shiftPx = DesktopUi.Scale(SlideOffsetDip, dpi);
            int curX = finalCardBounds.X - pad + (int)Math.Round(slideDirX * shiftPx * (1.0 - eased));
            int curY = finalCardBounds.Y - pad + (int)Math.Round(slideDirY * shiftPx * (1.0 - eased));
            byte opacity = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(255 * eased)));

            hits.Clear();
            DrawCard(surface.Bitmap, cachedShell, dpi, pad, CardWidthDip, cardHeightDip, config, snapshot, diagnosis,
                paused, busy, canRefresh, scrollDip, totalListContentDip, feedback,
                dark, status, (float)ratio.Value,
                fx, heroSnow, railSnow, digits, cardMotion, fonts, hits, ResolveBadgeBitmap, this);

            surface.Present(Handle, new Point(curX, curY), opacity);
            lastRenderMs = clock.ElapsedMilliseconds;
        }

        private HistoryViewModel ResolveHistoryView()
        {
            if (historyStore == null) return null;
            string scopeId = historyTargetId ?? "";
            string scopeLabel = null;
            string scopeChannel = null;
            if (scopeId.Length > 0)
            {
                ProbeTarget match = config != null && config.Targets != null
                    ? config.Targets.Find(item => item.Enabled && string.Equals(item.Id, scopeId, StringComparison.Ordinal))
                    : null;
                if (match == null)
                {
                    historyTargetId = "";
                    scopeId = "";
                }
                else
                {
                    scopeLabel = match.Name;
                    scopeChannel = match.Channel;
                }
            }
            DateTime now = DateTime.Now;
            string key = historyStore.Version.ToString(CultureInfo.InvariantCulture) + "|" +
                ((int)historyRange).ToString(CultureInfo.InvariantCulture) + "|" +
                historyDayOffset.ToString(CultureInfo.InvariantCulture) + "|" +
                (historyFine ? "1" : "0") + "|" + (historySmooth ? "1" : "0") + "|" +
                scopeId + "|" + (scopeLabel ?? "") + "|" +
                now.ToString("yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture);
            if (cachedHistoryVm != null && cachedHistoryKey == key) return cachedHistoryVm;
            cachedHistoryVm = historyStore.BuildView(historyRange, historyDayOffset, historyFine, historySmooth, now,
                scopeId, scopeLabel, scopeChannel);
            cachedHistoryKey = key;
            return cachedHistoryVm;
        }

        private static List<HistoryScopeOption> BuildScopeOptions(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag)
        {
            var list = new List<HistoryScopeOption>();
            list.Add(new HistoryScopeOption
            {
                Id = "",
                Label = "整体概览",
                Tag = "全部",
                Level = diag != null ? (diag.Level ?? "idle") : "idle"
            });
            if (cfg == null) return list;
            List<ProbeTarget> proxyTargets, directTargets;
            SplitTargets(cfg, out proxyTargets, out directTargets);
            var byId = new Dictionary<string, TargetProbeResult>(StringComparer.Ordinal);
            if (snap != null && snap.Results != null)
            {
                for (int i = 0; i < snap.Results.Count; i++)
                {
                    TargetProbeResult r = snap.Results[i];
                    if (r != null && !string.IsNullOrEmpty(r.Id)) byId[r.Id] = r;
                }
            }
            int slowCap = Math.Max(1, cfg.SlowLatencyMs);
            foreach (List<ProbeTarget> group in new[] { proxyTargets, directTargets })
            {
                for (int i = 0; i < group.Count; i++)
                {
                    ProbeTarget t = group[i];
                    TargetProbeResult r;
                    string lvl = "idle";
                    if (byId.TryGetValue(t.Id, out r) && r != null)
                        lvl = !r.Success ? "error" : (r.LatencyMs >= slowCap ? "warning" : "healthy");
                    list.Add(new HistoryScopeOption
                    {
                        Id = t.Id,
                        Label = t.Name,
                        Tag = string.Equals(t.Channel, "direct", StringComparison.OrdinalIgnoreCase) ? "直连" : "代理",
                        Level = lvl
                    });
                }
            }
            return list;
        }

        private void SwitchPage(int next)
        {
            int target = Math.Max(0, Math.Min(PageCount - 1, next));
            if (target == pageIndex) return;
            pageIndex = target;
            lastPageFlipMs = clock.ElapsedMilliseconds;
            wheelAccum = 0;
            historyScopeMenuOpen = false;
            historyScopeScroll = 0;
            hoverKey = null;
            pressKey = null;
            Cursor = Cursors.Default;
            if (config != null && config.ReducedMotion) pageOffset.Snap(pageIndex);
            else pageOffset.To(pageIndex, 0.25);
            feedback.Set(null, null, config != null && config.ReducedMotion);
            Render();
            UpdateTimers();
        }

        private Bitmap ResolveIconBitmap(ProbeTarget target)
        {
            if (target == null || target.IsBuiltin || loadIconBytes == null) return null;
            Bitmap cached;
            if (iconBitmaps.TryGetValue(target.Id, out cached)) return cached;
            if (iconBitmaps.Count >= 64) ClearBitmaps(iconBitmaps);
            byte[] bytes = loadIconBytes(target);
            if (bytes == null || bytes.Length == 0)
            {
                iconBitmaps[target.Id] = null;
                return null;
            }
            Bitmap decoded = DecodeRaster(bytes);
            iconBitmaps[target.Id] = decoded;
            return decoded;
        }

        private static Bitmap DecodeRaster(byte[] bytes)
        {
            try
            {
                using (var ms = new MemoryStream(bytes))
                {
                    if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0)
                    {
                        using (var ico = new Icon(ms))
                        using (Bitmap image = ico.ToBitmap())
                            return IconThumbnail(image);
                    }
                    using (Image img = Image.FromStream(ms, false, false))
                        return IconThumbnail(img);
                }
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (Exception) { return null; }
        }

        private static Bitmap IconThumbnail(Image image)
        {
            if (image.Width <= 0 || image.Height <= 0 || image.Width > 2048 || image.Height > 2048) return null;
            var thumbnail = new Bitmap(64, 64, PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(thumbnail))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(image, new Rectangle(0, 0, 64, 64));
                }
                return thumbnail;
            }
            catch
            {
                thumbnail.Dispose();
                throw;
            }
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            float scale = dpi / 96f;
            int pad = DesktopUi.Scale(ShadowPadDip, dpi);
            PointF pt = new PointF((args.X - pad) / scale, (args.Y - pad) / scale);
            bool trackHoverChart = !historyScopeMenuOpen && pageIndex == 1 && historyLayout != null &&
                (RectangleF.Inflate(historyLayout.PlotRect, 10f, 10f).Contains(pt) ||
                 RectangleF.Inflate(historyLayout.HeatmapRect, 6f, 8f).Contains(pt) ||
                 (hoverDip.HasValue && (RectangleF.Inflate(historyLayout.PlotRect, 10f, 10f).Contains(hoverDip.Value) ||
                 RectangleF.Inflate(historyLayout.HeatmapRect, 6f, 8f).Contains(hoverDip.Value))));
            hoverDip = pt;
            string next = HitKeyAt(args.Location);
            if (next != hoverKey)
            {
                hoverKey = next;
                Cursor = hoverKey != null && hoverKey != "hist:scope:close" ? Cursors.Hand : Cursors.Default;
                UpdatePointer();
            }
            else if (trackHoverChart)
            {
                RequestHoverRender();
            }
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            base.OnMouseLeave(args);
            bool hadChartHover = hoverDip.HasValue && pageIndex == 1;
            hoverDip = null;
            if (hoverKey != null || pressKey != null)
            {
                hoverKey = null;
                pressKey = null;
                Cursor = Cursors.Default;
                UpdatePointer();
            }
            else if (hadChartHover)
            {
                RequestHoverRender();
            }
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if (args.Button != MouseButtons.Left) return;
            string key = HitKeyAt(args.Location);
            if (key != null)
            {
                pressKey = key;
                UpdatePointer();
            }
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            base.OnMouseUp(args);
            if (args.Button != MouseButtons.Left) return;
            string active = pressKey;
            pressKey = null;
            string upKey = HitKeyAt(args.Location);
            UpdatePointer();
            if (active != null && active == upKey) ExecuteAction(active);
        }

        private void RequestHoverRender()
        {
            if (!Visible || config == null) return;
            if (!animation.Enabled && (clock.ElapsedMilliseconds - lastRenderMs) >= 14)
            {
                Render();
                return;
            }
            pendingRender = true;
            UpdateTimers();
        }

        private void UpdatePointer()
        {
            feedback.Set(hoverKey, pressKey, config.ReducedMotion);
            RequestHoverRender();
            UpdateTimers();
        }

        protected override void OnMouseWheel(MouseEventArgs args)
        {
            base.OnMouseWheel(args);
            if (args.Delta == 0 || config == null) return;
            float scale = dpi / 96f;
            int pad = DesktopUi.Scale(ShadowPadDip, dpi);
            float dipX = (args.X - pad) / scale;
            float dipY = (args.Y - pad) / scale;

            if (pageIndex == 1 && historyScopeMenuOpen)
            {
                wheelAccum = 0;
                if (historyLayout != null && historyLayout.ScopeMaxScroll > 0 &&
                    historyLayout.ScopeMenuRect.Contains(dipX, dipY))
                {
                    historyScopeScroll = Math.Max(0, Math.Min(historyLayout.ScopeMaxScroll,
                        historyScopeScroll - (int)Math.Round(args.Delta * (25f / 120f))));
                    Render();
                }
                return;
            }

            if (pageIndex == 0)
            {
                float listTop = 156f + ProxyRowDip + 8f;
                float listBottom = cardHeightDip - 52f;
                int maxScroll = Math.Max(0, totalListContentDip - listAreaHeightDip);
                bool inList = dipY >= listTop && dipY <= listBottom;
                bool canScrollDown = args.Delta < 0 && scrollTarget < maxScroll - 0.5f;
                bool canScrollUp = args.Delta > 0 && scrollTarget > 0.5f;
                if (maxScroll > 0 && inList && (canScrollDown || canScrollUp))
                {
                    wheelAccum = 0;
                    scrollTarget = Math.Max(0, Math.Min(maxScroll, scrollTarget - args.Delta * (44f / 120f)));
                    if (config.ReducedMotion)
                    {
                        scrollDip = scrollTarget;
                        Render();
                    }
                    UpdateTimers();
                    return;
                }
                if (args.Delta > 0)
                {
                    wheelAccum = 0;
                    return;
                }
            }
            else if (args.Delta < 0 && pageIndex >= PageCount - 1)
            {
                wheelAccum = 0;
                return;
            }

            long nowMs = clock.ElapsedMilliseconds;
            if (nowMs - lastWheelMs > 240 || (wheelAccum != 0 && Math.Sign(wheelAccum) != Math.Sign(args.Delta)))
                wheelAccum = 0;
            lastWheelMs = nowMs;
            wheelAccum += args.Delta;
            if (Math.Abs(wheelAccum) < 120 || nowMs - lastPageFlipMs < 280) return;

            if (wheelAccum < 0 && pageIndex < PageCount - 1) SwitchPage(pageIndex + 1);
            else if (wheelAccum > 0 && pageIndex > 0) SwitchPage(pageIndex - 1);
            else wheelAccum = 0;
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (!disposing && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                Dismiss();
            }
            base.OnFormClosing(args);
        }

        protected override void OnDeactivate(EventArgs args)
        {
            base.OnDeactivate(args);
            deactivatedAtMs = clock.ElapsedMilliseconds;
            if (OnDeactivated != null) OnDeactivated();
            Dismiss();
        }

        protected override void OnVisibleChanged(EventArgs args)
        {
            base.OnVisibleChanged(args);
            if (!disposing) freshness.Enabled = Visible;
            if (!disposing && !Visible)
            {
                StopAnimation();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (pageIndex == 1 && historyScopeMenuOpen)
                {
                    historyScopeMenuOpen = false;
                    hoverKey = pressKey = null;
                    Cursor = Cursors.Default;
                    Render();
                    return true;
                }
                if (pageIndex == 0 && expandedTargetId != null) ToggleDrawer(expandedTargetId);
                else Dismiss();
                return true;
            }
            if (keyData == Keys.F5) { ExecuteAction("refresh"); return true; }
            if (keyData == (Keys.Control | Keys.Oemcomma)) { ExecuteAction("settings"); return true; }
            if (keyData == Keys.PageDown) { if (pageIndex < PageCount - 1) SwitchPage(pageIndex + 1); return true; }
            if (keyData == Keys.PageUp) { if (pageIndex > 0) SwitchPage(pageIndex - 1); return true; }
            if (pageIndex == 0 && (keyData == Keys.Up || keyData == Keys.Down))
            {
                MoveFocus(keyData == Keys.Down ? 1 : -1);
                return true;
            }
            if (pageIndex == 0 && (keyData == Keys.Enter || keyData == Keys.Space) && focusedTargetId != null)
            {
                ToggleDrawer(focusedTargetId);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private string HitKeyAt(Point clientPx)
        {
            float scale = dpi / 96f;
            int pad = DesktopUi.Scale(ShadowPadDip, dpi);
            float dipX = (clientPx.X - pad) / scale;
            float dipY = (clientPx.Y - pad) / scale;
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                if (hits[i].Enabled && hits[i].DipBounds.Contains(dipX, dipY)) return hits[i].Key;
            }
            return null;
        }

        private void ResetDrawer()
        {
            expandedTargetId = null;
            copyReset.Stop();
            copyLabel = "复制摘要";
        }

        private void ToggleDrawer(string id)
        {
            bool opening = expandedTargetId != id;
            ResetDrawer();
            if (opening && cardMotion.Rows.ContainsKey(id))
            {
                expandedTargetId = id;
                UpdateDrawer();
            }
            ComputeLayoutAndPlacement();
            if (opening) RevealRow(id);
            hoverKey = pressKey = null;
            Cursor = Cursors.Default;
            UpdatePointer();
        }

        private void MoveFocus(int direction)
        {
            List<ProbeTarget> rows, direct;
            SplitTargets(config, out rows, out direct);
            rows.AddRange(direct);
            if (rows.Count == 0) return;
            int index = rows.FindIndex(item => item.Id == focusedTargetId);
            if (index < 0) index = direction > 0 ? 0 : rows.Count - 1;
            else index = Math.Max(0, Math.Min(rows.Count - 1, index + direction));
            focusedTargetId = rows[index].Id;
            RevealRow(focusedTargetId);
            Render();
            UpdateTimers();
        }

        private void RevealRow(string id)
        {
            List<ProbeTarget> proxy, direct;
            SplitTargets(config, out proxy, out direct);
            int top = 0;
            foreach (List<ProbeTarget> group in new[] { proxy, direct })
            {
                if (group.Count == 0) continue;
                top += top == 0 ? 24 : 32;
                foreach (ProbeTarget target in group)
                {
                    int height = RowHeight(target.Id);
                    if (target.Id == id)
                    {
                        if (top < scrollTarget) scrollTarget = top;
                        if (top + height > scrollTarget + listAreaHeightDip)
                            scrollTarget = top + height - listAreaHeightDip;
                        if (config.ReducedMotion) scrollDip = scrollTarget;
                        return;
                    }
                    top += height;
                }
            }
        }

        private int RowHeight(string id)
        {
            return 48 + (expandedTargetId == id ? DrawerDip : 0);
        }

        private void ExecuteAction(string key)
        {
            if (key.StartsWith("row:", StringComparison.Ordinal))
            {
                focusedTargetId = key.Substring(4);
                ToggleDrawer(focusedTargetId);
                return;
            }
            if (key.StartsWith("trend:", StringComparison.Ordinal))
            {
                historyTargetId = key.Substring(6);
                historyScopeMenuOpen = false;
                historyScopeScroll = 0;
                cachedHistoryKey = null;
                SwitchPage(1);
                return;
            }
            if (key.StartsWith("page:", StringComparison.Ordinal))
            {
                int targetPage;
                if (int.TryParse(key.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out targetPage))
                    SwitchPage(targetPage);
                return;
            }
            if (key == "hist:scope")
            {
                historyScopeMenuOpen = !historyScopeMenuOpen;
                historyScopeScroll = 0;
                hoverKey = pressKey = null;
                Render();
                return;
            }
            if (key == "hist:scope:close")
            {
                if (historyScopeMenuOpen)
                {
                    historyScopeMenuOpen = false;
                    hoverKey = pressKey = null;
                    Cursor = Cursors.Default;
                    Render();
                }
                return;
            }
            if (key.StartsWith("hist:scope:item:", StringComparison.Ordinal))
            {
                historyTargetId = key.Substring(16);
                historyScopeMenuOpen = false;
                historyScopeScroll = 0;
                cachedHistoryKey = null;
                hoverKey = pressKey = null;
                Cursor = Cursors.Default;
                Render();
                return;
            }
            if (key.StartsWith("hist:range:", StringComparison.Ordinal))
            {
                int r;
                if (int.TryParse(key.Substring(11), NumberStyles.None, CultureInfo.InvariantCulture, out r) && r >= 0 && r <= 3)
                {
                    historyRange = (HistoryRange)r;
                    historyDayOffset = 0;
                    cachedHistoryKey = null;
                    Render();
                }
                return;
            }
            switch (key)
            {
                case "hist:prev":
                    historyDayOffset = Math.Max(-(HistoryStore.RetentionDays - 1), historyDayOffset - 1);
                    cachedHistoryKey = null;
                    Render();
                    break;
                case "hist:next":
                    historyDayOffset = Math.Min(0, historyDayOffset + 1);
                    cachedHistoryKey = null;
                    Render();
                    break;
                case "hist:gran":
                    historyFine = !historyFine;
                    cachedHistoryKey = null;
                    Render();
                    break;
                case "hist:smooth":
                    historySmooth = !historySmooth;
                    cachedHistoryKey = null;
                    Render();
                    break;
                case "hist:logs":
                    Dismiss();
                    if (onOpenLogs != null) onOpenLogs();
                    else onOpenSettings();
                    break;
                case "copy":
                    if (onCopySummary == null) break;
                    try { onCopySummary(); copyLabel = "已复制"; }
                    catch (System.Runtime.InteropServices.ExternalException) { copyLabel = "复制失败"; }
                    copyReset.Stop();
                    copyReset.Start();
                    Render();
                    break;
                case "close": Dismiss(); break;
                case "settings":
                    Dismiss();
                    onOpenSettings();
                    break;
                case "refresh":
                case "egress":
                    if (canRefresh) onRefresh();
                    break;
                case "pause": onTogglePause(); break;
                case "saver": onToggleSaver(); break;
            }
        }

        private static void DrawStaticShell(Graphics g, int widthDip, int heightDip, AppConfig config, bool dark, CardFonts f)
        {
            Color accent = DesktopUi.Accent(config.Accent);
            Color text = BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631);
            Color muted = BarFxNative.Rgb(dark ? 0xabb8ce : 0x526174);

            var cardRect = new RectangleF(0.5f, 0.5f, widthDip - 1f, heightDip - 1f);
            DesktopUi.DrawSoftShadow(g, cardRect, 14f, 6, 9f, 3.5f, dark ? 140 : 95);
            DesktopUi.DrawGlassShell(g, cardRect, 14f, config, dark, dark ? 246 : 250, 0, Color.Transparent);

            // Top Bar (44 DIP, fixed across pages)
            DrawPulseEmblem(g, new RectangleF(14f, 12f, 20f, 20f), accent, dark);
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                g.DrawString("NetPulse", f.Brand, ink, new PointF(40f, 12.5f), f.Tight);
                g.DrawString("实时监测", f.Caption, mute, new PointF(109f, 15.5f), f.Tight);
            }
        }

        private static void DrawCard(
            Bitmap bitmap, Bitmap cachedShell, int dpi, int padPx, int widthDip, int heightDip,
            AppConfig config, ProbeSnapshot snapshot, DiagnosisResult diagnosis,
            bool paused, bool busy, bool canRefresh,
            float scrollDip, int totalListDip, PointerFeedback feedback, bool dark,
            BarFxNative.StatusMotion statusMotion, float passRatio,
            BarFxNative fx, BarFxNative.SnowField heroSnow, BarFxNative.SnowField railSnow,
            Odometer digits, CardMotion motion, CardFonts f, List<HitRegion> hits, Func<ProbeTarget, Bitmap> badgeResolver,
            DetailPopupForm popup = null, HistoryViewModel previewHistory = null, bool previewScopeMenuOpen = false)
        {
            Color accent = DesktopUi.Accent(config.Accent);
            Color panel = BarFxNative.Surface(config, dark);
            Color text = BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631);
            Color muted = BarFxNative.Rgb(dark ? 0xabb8ce : 0x526174);
            Color subtle = DesktopUi.Blend(panel, text, 0.03);
            Color border = DesktopUi.Blend(panel, text, dark ? 0.14 : 0.16);
            Color tone = statusMotion.ToneColor;
            ThemePalette pal = statusMotion.Pigment;
            DiagnosisResult diag = diagnosis ?? DiagnosisResult.Create("waiting", "idle", "等待检测", "NetPulse 正在获取连接状态。");
            float scale = dpi / 96f;

            using (Graphics g = Graphics.FromImage(bitmap))
            {
                if (cachedShell != null)
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(cachedShell, 0, 0);
                    g.CompositingMode = CompositingMode.SourceOver;
                }
                else
                {
                    g.Clear(Color.Transparent);
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.TranslateTransform(padPx, padPx);
                g.ScaleTransform(scale, scale);

                if (cachedShell == null)
                    DrawStaticShell(g, widthDip, heightDip, config, dark, f);

                var settingsRect = new RectangleF(widthDip - 68f, 9f, 26f, 26f);
                var closeRect = new RectangleF(widthDip - 38f, 9f, 26f, 26f);
                DrawIconButton(g, settingsRect, "settings", dark, accent, text, feedback.Hover("settings"), feedback.Press("settings"));
                DrawIconButton(g, closeRect, "close", dark, accent, text, feedback.Hover("close"), feedback.Press("close"));
                hits.Add(new HitRegion { Key = "settings", DipBounds = settingsRect, Enabled = true });
                hits.Add(new HitRegion { Key = "close", DipBounds = closeRect, Enabled = true });

                float egressAlpha = (float)Math.Max(0.0, Math.Min(1.0, motion.EgressAlpha.Value));
                if (egressAlpha > 0.02f && !string.IsNullOrEmpty(motion.EgressCode))
                {
                    string egText = motion.EgressName.Text ?? "";
                    float egW = g.MeasureString(egText, f.Micro, 100, f.LeftCenter).Width;
                    if (motion.EgressName.Running && !string.IsNullOrEmpty(motion.EgressName.Previous))
                        egW = Math.Max(egW, g.MeasureString(motion.EgressName.Previous, f.Micro, 100, f.LeftCenter).Width);
                    float pillW = Math.Min(122f, Math.Max(46f, 6f + 15f + 5f + egW + 8f));
                    var egressRect = new RectangleF(widthDip - 76f - pillW, 12f, pillW, 20f);
                    float egHover = feedback.Hover("egress");
                    float egPress = feedback.Press("egress");
                    Color pillFill = DesktopUi.Blend(DesktopUi.Blend(panel, text, dark ? 0.08 : 0.045), accent,
                        (dark ? 0.16 : 0.10) * egHover + (dark ? 0.12 : 0.08) * egPress);
                    Color pillRim = DesktopUi.Blend(Color.FromArgb(dark ? 44 : 40, text), accent, 0.55 * egHover);
                    using (GraphicsPath ep = DesktopUi.Round(egressRect, 10f))
                    using (var eb = new SolidBrush(DesktopUi.WithAlpha(pillFill, (int)Math.Round((dark ? 218 : 228) * egressAlpha))))
                    using (var er = new Pen(DesktopUi.WithAlpha(pillRim, (int)Math.Round((dark ? 58 + 75 * egHover : 48 + 70 * egHover) * egressAlpha)), 0.85f))
                    {
                        g.FillPath(eb, ep);
                        g.DrawPath(er, ep);
                    }
                    if (egressAlpha > 0.25f)
                        RegionFlags.Draw(g, new RectangleF(egressRect.X + 6f, egressRect.Y + 5f, 15f, 10f), motion.EgressCode, dark);
                    motion.EgressName.Draw(g, f.Micro, DesktopUi.WithAlpha(text, (int)Math.Round((dark ? 226 : 216) * egressAlpha)),
                        new RectangleF(egressRect.X + 25.5f, egressRect.Y, Math.Max(14f, egressRect.Width - 31f), egressRect.Height), f.LeftCenter, 1.5f);
                    hits.Add(new HitRegion { Key = "egress", DipBounds = egressRect, Enabled = canRefresh });
                }

                // Clipped scrollable page viewport (below fixed 44 DIP top bar)
                var viewport = new RectangleF(0f, 44f, widthDip, Math.Max(40f, heightDip - 44f));
                float pagePos = previewHistory != null ? 1f : (popup != null ? (float)popup.pageOffset.Value : 0f);
                float offsetPx = pagePos * viewport.Height;

                GraphicsState pageClip = g.Save();
                using (GraphicsPath cardClip = DesktopUi.Round(new RectangleF(1f, 1f, widthDip - 2f, heightDip - 2f), 13.5f))
                {
                    g.SetClip(cardClip, CombineMode.Intersect);
                    g.SetClip(viewport, CombineMode.Intersect);
                }

                if (pagePos < 0.999f)
                {
                    GraphicsState p0State = g.Save();
                    g.TranslateTransform(0f, -offsetPx);
                    bool p0Interactive = pagePos < 0.15f;
                    List<HitRegion> p0Hits = p0Interactive ? hits : new List<HitRegion>();

                // Hero Diagnosis Card (104 DIP)
                var heroRect = new RectangleF(12f, 44f, widthDip - 24f, 104f);
                using (GraphicsPath heroPath = DesktopUi.Round(heroRect, 12f))
                {
                    Color hTop = DesktopUi.Blend(subtle, DesktopUi.Blend(pal.Bed, tone, 0.14), dark ? 0.68 : 0.28);
                    Color hBot = DesktopUi.Blend(subtle, tone, dark ? 0.07 : 0.035);
                    using (var hBg = new LinearGradientBrush(heroRect, hTop, hBot, 125f))
                        g.FillPath(hBg, heroPath);
                    fx.DrawBackdrop(g, heroRect, 12f, config, dark, diag.Level, 0.61f,
                        config.ReducedMotion, scale, heroSnow, pal, statusMotion);
                    using (var hRim = new Pen(Color.FromArgb(dark ? 52 : 68, pal.B), 1f))
                        g.DrawPath(hRim, heroPath);
                }

                // Hero top line
                float pulseBoost = !config.ReducedMotion && fx.Boost > 0.01f
                    ? (float)(0.5 + 0.5 * Math.Sin(fx.Time * 5.2)) * fx.Boost
                    : 0f;
                using (var dotBr = new SolidBrush(tone))
                using (var haloBr = new SolidBrush(DesktopUi.WithAlpha(tone, (int)(55 + 48 * pulseBoost))))
                {
                    float hr = 6f + 1.4f * pulseBoost;
                    g.FillEllipse(haloBr, 27f - hr, 60f - hr, hr * 2f, hr * 2f);
                    g.FillEllipse(dotBr, 23.5f, 56.5f, 7f, 7f);
                }
                float timeWidth = config.ActiveIntervalSeconds == 0 && !paused ? 88f : 60f;
                motion.HeroStatus.Draw(g, f.SmallBold, text, new RectangleF(37f, 52f, 298f - timeWidth, 16f), f.HeroLine);
                motion.HeroTime.Draw(g, f.Micro, muted, new RectangleF(heroRect.Right - 12f - timeWidth, 52f, timeWidth, 16f), f.RightCenter);

                // Hero title + primary latency
                float unitAlpha = Math.Max(0f, Math.Min(1f, digits.UnitAlpha));
                float fullUnitW = g.MeasureString("ms", f.HeroUnit, 64, f.Tight).Width + 3f;
                float unitWidth = fullUnitW * unitAlpha;
                float rightEdge = heroRect.Right - 14f;
                float numberRight = rightEdge - unitWidth;
                float numberWidth = digits.Width(g, f.HeroMetric, f.Tight);
                float numX = numberRight - numberWidth - 2f;
                digits.Draw(g, f.HeroMetric, text, new RectangleF(numX, 68f, Math.Max(12f, numberRight - numX), 33f), f.Tight);
                if (unitAlpha > 0.02f)
                {
                    using (var unitBrush = new SolidBrush(DesktopUi.WithAlpha(muted, (int)Math.Round(muted.A * unitAlpha))))
                        g.DrawString("ms", f.HeroUnit, unitBrush, new PointF(rightEdge - fullUnitW + 3f, 83f), f.Tight);
                }
                motion.HeroTitle.Draw(g, f.HeroTitle, text, new RectangleF(24f, 74f, Math.Max(80f, numX - 30f), 24f), f.LeftCenter);
                motion.HeroDetail.Draw(g, f.Small, muted, new RectangleF(24f, 102f, heroRect.Width - 28f, 18f), f.LeftCenter);

                // Hero pass-rate bar
                var railRect = new RectangleF(24f, 128f, heroRect.Width - 24f, 7f);
                fx.DrawBar(g, railRect, passRatio, diag.Level, config, dark, config.ReducedMotion, false, scale, railSnow, pal, statusMotion);

                // Proxy strip container + dynamic content (44 DIP)
                float curY = 156f;
                var stripRect = new RectangleF(12f, curY, widthDip - 24f, ProxyRowDip);
                using (GraphicsPath sp = DesktopUi.Round(stripRect, 9f))
                using (var sBg = new SolidBrush(subtle))
                using (var sRim = new Pen(border, 0.8f))
                {
                    g.FillPath(sBg, sp);
                    g.DrawPath(sRim, sp);
                }
                DrawRouteIcon(g, new RectangleF(22f, curY + (ProxyRowDip - 16f) * 0.5f, 16f, 16f), accent);
                ProxyStatusInfo proxy = snapshot != null ? snapshot.Proxy : null;
                string modeName = ProxyModeName(config.ProxyMode, proxy);
                string endpointText = ProxyEndpointLabel(config, proxy);
                string badgeText = ProxyBadgeLabel(config, proxy);
                using (var ink = new SolidBrush(text))
                using (var mute = new SolidBrush(muted))
                {
                    float row1Right = stripRect.Right - 10f;
                    if (!string.IsNullOrEmpty(badgeText))
                    {
                        SizeF bSz = g.MeasureString(badgeText, f.Micro, 130, f.Center);
                        float bw = Math.Min(128f, bSz.Width + 14f);
                        var bRect = new RectangleF(stripRect.Right - 10f - bw, curY + (ProxyRowDip - 20f) * 0.5f, bw, 20f);
                        using (GraphicsPath bp = DesktopUi.Round(bRect, 6f))
                        using (var bb = new SolidBrush(DesktopUi.WithAlpha(accent, dark ? 44 : 30)))
                        using (var bt = new SolidBrush(DesktopUi.Blend(accent, text, dark ? 0.45 : 0.52)))
                        {
                            g.FillPath(bb, bp);
                            g.DrawString(badgeText, f.Micro, bt, bRect, f.Center);
                        }
                        row1Right = bRect.Left - 8f;
                    }
                    float textX = 46f;
                    float row1W = Math.Max(60f, row1Right - textX);
                    g.DrawString(modeName, f.SmallBold, ink, new RectangleF(textX, curY + 7.5f, row1W, 16f), f.LeftCenter);
                    g.DrawString(endpointText, f.Micro, mute, new RectangleF(textX, curY + 22.5f, row1W, 14f), f.LeftCenter);
                }
                curY += ProxyRowDip + 8f;

                // Target List Area
                List<ProbeTarget> proxyTargets, directTargets;
                SplitTargets(config, out proxyTargets, out directTargets);
                int footerTotalDip = 52;
                int listH = Math.Max(0, heightDip - (int)curY - footerTotalDip - 10);

                var listRect = new RectangleF(10f, curY, widthDip - 20f, listH);
                var resultById = new Dictionary<string, TargetProbeResult>(StringComparer.Ordinal);
                if (snapshot != null && snapshot.Results != null)
                {
                    foreach (TargetProbeResult r in snapshot.Results) resultById[r.Id] = r;
                }

                GraphicsState listClip = g.Save();
                g.SetClip(listRect, CombineMode.Intersect);
                float yCursor = curY - scrollDip;
                int slowCap = Math.Max(1, config.SlowLatencyMs);

                foreach (List<ProbeTarget> group in new[] { proxyTargets, directTargets })
                {
                    if (group.Count == 0) continue;
                    bool direct = group == directTargets;
                    if (direct && proxyTargets.Count > 0) yCursor += 8f;
                    DrawGroupHeader(g, 16f, yCursor, widthDip - 32f, direct ? "直连基线" : "代理通道",
                        direct ? motion.DirectGroupCount : motion.ProxyGroupCount, muted, f);
                    yCursor += 24f;
                    foreach (ProbeTarget t in group)
                    {
                        RowMotion rowMotion;
                        motion.Rows.TryGetValue(t.Id, out rowMotion);
                        var rect = new RectangleF(12f, yCursor, widthDip - 24f, 44f);
                        DrawVisibleRow(g, rect, listRect, t, snapshot, resultById, rowMotion, badgeResolver, slowCap,
                            config, dark, text, muted, subtle, scale, feedback, fx, f, p0Hits, popup != null && popup.focusedTargetId == t.Id);
                        if (popup != null && popup.expandedTargetId == t.Id)
                            popup.DrawDrawer(g, rect, listRect, t, accent, text, muted, subtle);
                        yCursor += popup == null ? 48 : popup.RowHeight(t.Id);
                    }
                }
                g.Restore(listClip);

                // Subtle scrollbar thumb when overflowing (shifted left to clear vertical page dots)
                if (totalListDip > listH && listH > 20)
                {
                    float thumbH = Math.Max(20f, listH * (listH / (float)totalListDip));
                    float thumbY = curY + (listH - thumbH) * (scrollDip / (float)(totalListDip - listH));
                    var thumbRect = new RectangleF(widthDip - 11f, thumbY, 3f, thumbH);
                    using (GraphicsPath tp = DesktopUi.Round(thumbRect, 1.5f))
                    using (var tb = new SolidBrush(Color.FromArgb(dark ? 70 : 60, muted)))
                        g.FillPath(tb, tp);
                }

                // Footer Action Bar (52 DIP, slides with Page 0)
                float footerY = heightDip - 52f;
                using (var fDiv = new Pen(Color.FromArgb(dark ? 36 : 45, text), 0.8f))
                    g.DrawLine(fDiv, 12f, footerY, widthDip - 12f, footerY);
                float by = footerY + 10f;
                var refRect = new RectangleF(12f, by, 134f, 32f);
                var pauseRect = new RectangleF(154f, by, 94f, 32f);
                var saverRect = new RectangleF(256f, by, 94f, 32f);

                DrawPillButton(g, refRect, motion.RefreshLabel, (float)motion.RefreshEnabled.Value, true,
                    feedback.Hover("refresh"), feedback.Press("refresh"),
                    dark, accent, text, f.SmallBold, f.Center);
                DrawPillButton(g, pauseRect, motion.PauseLabel, 0f, false,
                    feedback.Hover("pause"), feedback.Press("pause"),
                    dark, accent, text, f.Small, f.Center);
                DrawPillButton(g, saverRect, motion.SaverLabel, (float)motion.SaverActive.Value, false,
                    feedback.Hover("saver"), feedback.Press("saver"),
                    dark, accent, text, f.Small, f.Center);

                if (p0Interactive)
                {
                    hits.Add(new HitRegion { Key = "refresh", DipBounds = refRect, Enabled = canRefresh });
                    hits.Add(new HitRegion { Key = "pause", DipBounds = pauseRect, Enabled = true });
                    hits.Add(new HitRegion { Key = "saver", DipBounds = saverRect, Enabled = true });
                }
                g.Restore(p0State);
                }

                if (pagePos > 0.001f)
                {
                    GraphicsState p1State = g.Save();
                    g.TranslateTransform(0f, viewport.Height - offsetPx);
                    bool p1Interactive = pagePos > 0.85f;
                    HistoryViewModel vm = previewHistory ?? (popup != null ? popup.ResolveHistoryView() : null);
                    List<HistoryScopeOption> scopeOpts = BuildScopeOptions(config, snapshot, diag);
                    bool menuOpen = previewHistory != null ? previewScopeMenuOpen : (popup != null && popup.historyScopeMenuOpen);
                    int menuScroll = popup != null ? popup.historyScopeScroll : 0;
                    PointF? ptr = p1Interactive && popup != null ? popup.hoverDip : null;
                    string hKey = p1Interactive && popup != null ? popup.hoverKey : null;
                    string pKey = p1Interactive && popup != null ? popup.pressKey : null;
                    HistoryPageLayout hLayout = HistoryPageRenderer.Draw(
                        g, viewport, config, vm, scopeOpts, menuOpen, menuScroll, dark, ptr, hKey, pKey,
                        f.SiteName, f.KpiMetric, f.Small, f.SmallBold, f.Micro,
                        f.LeftCenter, f.RightCenter, f.Center,
                        delegate(string key, RectangleF bounds, bool enabled)
                        {
                            if (p1Interactive) hits.Add(new HitRegion { Key = key, DipBounds = bounds, Enabled = enabled });
                        });
                    if (popup != null) popup.historyLayout = hLayout;
                    g.Restore(p1State);
                }

                g.Restore(pageClip);

                // Subtle vertical page indicator dots on right rim (supports future pages automatically)
                DrawPageDots(g, widthDip, viewport, pagePos, dark, accent, muted, hits, feedback);
            }
        }

        private static void DrawPageDots(Graphics g, int widthDip, RectangleF viewport, float pagePos,
            bool dark, Color accent, Color muted, List<HitRegion> hits, PointerFeedback feedback)
        {
            float cx = widthDip - 5.5f;
            float spacing = 12f;
            float startY = viewport.Y + viewport.Height * 0.5f - (PageCount - 1) * spacing * 0.5f;
            for (int i = 0; i < PageCount; i++)
            {
                string key = "page:" + i.ToString(CultureInfo.InvariantCulture);
                float active = Math.Max(0f, 1f - Math.Abs(pagePos - i));
                float hov = feedback.Hover(key);
                float dotW = 3.2f + 0.6f * hov;
                float dotH = 3.6f + 7.4f * active;
                float cy = startY + i * spacing;
                var pill = new RectangleF(cx - dotW * 0.5f, cy - dotH * 0.5f, dotW, dotH);
                Color col = DesktopUi.Blend(DesktopUi.WithAlpha(muted, dark ? 110 : 120), accent, Math.Max(active, hov * 0.7f));
                using (GraphicsPath p = DesktopUi.Round(pill, dotW * 0.5f))
                using (var b = new SolidBrush(col))
                    g.FillPath(b, p);
                hits.Add(new HitRegion { Key = key, DipBounds = new RectangleF(cx - 7f, cy - 6f, 14f, 12f), Enabled = true });
            }
        }

        private static void DrawGroupHeader(Graphics g, float x, float y, float w, string title,
            TextCrossfade countFade, Color muted, CardFonts f)
        {
            using (var mute = new SolidBrush(muted))
                g.DrawString(title, f.Micro, mute, new RectangleF(x, y, 120f, 22f), f.LeftCenter);
            countFade.Draw(g, f.Micro, muted, new RectangleF(x + w - 90f, y, 90f, 22f), f.RightCenter, 1.5f);
        }

        private static void DrawVisibleRow(Graphics g, RectangleF rect, RectangleF list, ProbeTarget target, ProbeSnapshot snap,
            Dictionary<string, TargetProbeResult> results, RowMotion rowMotion, Func<ProbeTarget, Bitmap> badgeResolver,
            int slowCap, AppConfig config, bool dark, Color text, Color muted, Color subtle, float scale,
            PointerFeedback feedback, BarFxNative fx, CardFonts f, List<HitRegion> hits, bool focused)
        {
            RectangleF hit = RectangleF.Intersect(rect, list);
            if (hit.Width <= 0 || hit.Height <= 0) return;
            string key = "row:" + target.Id;
            ProbeSample[] samples = null;
            if (snap != null && snap.History != null) snap.History.TryGetValue(target.Id, out samples);
            TargetProbeResult result;
            results.TryGetValue(target.Id, out result);
            DrawTargetRow(g, rect, target, result, samples, rowMotion, badgeResolver(target), slowCap, config, dark, text, muted, subtle,
                scale, feedback.Hover(key), fx, f);
            if (focused)
            {
                using (GraphicsPath path = DesktopUi.Round(RectangleF.Inflate(rect, -0.7f, -0.7f), 9f))
                using (var rim = new Pen(Color.FromArgb(145, DesktopUi.Accent(config.Accent)), 1.2f))
                    g.DrawPath(rim, path);
            }
            hits.Add(new HitRegion { Key = key, DipBounds = hit, Enabled = true });
        }

        private static string RouteAndAge(TargetProbeResult result)
        {
            string route = TargetProbeResult.RouteLabel(result.Route);
            if (result.FromCache) return route + " · 抽检缓存";
            DateTime checkedAt;
            if (!DateTime.TryParse(result.CheckedAtUtcIso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out checkedAt))
                return route;
            TimeSpan age = DateTime.UtcNow - checkedAt.ToUniversalTime();
            if (age.TotalMinutes < 1) return route + " · 刚刚";
            if (age.TotalHours < 1) return route + " · " + (int)age.TotalMinutes + " 分钟前";
            if (age.TotalDays < 1) return route + " · " + (int)age.TotalHours + " 小时前";
            return route + " · " + (int)age.TotalDays + " 天前";
        }

        private void UpdateDrawer()
        {
            TargetProbeResult result = snapshot == null || snapshot.Results == null ? null :
                snapshot.Results.Find(r => r.Id == expandedTargetId);
            timings = "等待检测";
            httpNote = resolution = "";
            if (result != null)
            {
                var parts = new List<string>();
                if (result.ConnectMs.HasValue) parts.Add("建连 " + result.ConnectMs.Value + "ms");
                if (result.TunnelMs.HasValue) parts.Add("隧道 " + result.TunnelMs.Value + "ms");
                if (result.TlsMs.HasValue) parts.Add("TLS " + result.TlsMs.Value + "ms");
                if (parts.Count == 0) parts.Add("实际通道 " + TargetProbeResult.RouteLabel(result.Route));
                if (result.ResponseMs.HasValue) parts.Add("响应 " + result.ResponseMs.Value + "ms");
                timings = string.Join(" · ", parts);
                if (result.ResolveMs.HasValue) resolution = "路由解析 " + result.ResolveMs.Value + "ms";
                if (result.HttpStatus.HasValue)
                    httpNote = "HTTP " + result.HttpStatus.Value + (result.Success ? "（预期）" : "（非预期）");
            }
            ProbeSample[] samples = null;
            if (snapshot != null && snapshot.History != null) snapshot.History.TryGetValue(expandedTargetId, out samples);
            sampleStats = "暂无样本";
            if (samples != null && samples.Length > 0)
            {
                int count = Math.Min(30, samples.Length);
                int passed = 0;
                var latencies = new List<int>(count);
                for (int i = samples.Length - count; i < samples.Length; i++)
                {
                    if (!samples[i].Success) continue;
                    passed++;
                    if (samples[i].LatencyMs.HasValue) latencies.Add(samples[i].LatencyMs.Value);
                }
                sampleStats = passed + "/" + count + " 可达";
                if (latencies.Count > 0)
                {
                    latencies.Sort();
                    double median = (latencies[(latencies.Count - 1) / 2] + latencies[latencies.Count / 2]) / 2.0;
                    sampleStats += " · 中位 " + median.ToString("0.#", CultureInfo.InvariantCulture) + " ms";
                }
            }
            string time = result == null ? "" : FormatLocalClock(result.CheckedAtUtcIso);
            if (time.Length > 0) sampleStats += " · " + time;
        }

        private void DrawDrawer(Graphics g, RectangleF row, RectangleF list, ProbeTarget target,
            Color accent, Color text, Color muted, Color subtle)
        {
            var rect = new RectangleF(row.X + 6f, row.Bottom + 2f, row.Width - 12f, 68f);
            if (!list.IntersectsWith(rect)) return;
            using (GraphicsPath path = DesktopUi.Round(rect, 8f))
            using (var fill = new SolidBrush(DesktopUi.Blend(subtle, accent, dark ? 0.08 : 0.045)))
            using (var rim = new Pen(Color.FromArgb(dark ? 55 : 38, accent), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(rim, path);
            }
            float x = rect.X + 8f;
            float width = rect.Width - 16f;
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                float noteWidth = httpNote.Length == 0 ? 0 : g.MeasureString(httpNote, fonts.Micro).Width + 4f;
                float timingWidth = width - noteWidth;
                float measured = g.MeasureString(timings, fonts.Micro).Width + 2f;
                GraphicsState saved = g.Save();
                g.TranslateTransform(x, rect.Y + 6f);
                if (measured > timingWidth) g.ScaleTransform(timingWidth / measured, 1f);
                g.DrawString(timings, fonts.Micro, ink, new RectangleF(0, 0, measured, 16f), fonts.LeftCenter);
                g.Restore(saved);
                g.DrawString(httpNote, fonts.Micro, mute, new RectangleF(x, rect.Y + 6f, width, 16f), fonts.RightCenter);
                g.DrawString(sampleStats, fonts.Micro, mute, new RectangleF(x, rect.Y + 24f, width - 92f, 16f), fonts.LeftCenter);
                g.DrawString(resolution, fonts.Micro, mute, new RectangleF(x, rect.Y + 24f, width, 16f), fonts.RightCenter);

                DrawDrawerButton(g, list, new RectangleF(x, rect.Y + 44f, 62f, 19f), "copy", copyLabel,
                    onCopySummary != null, accent, text);
                if (historyStore != null)
                {
                    DrawDrawerButton(g, list, new RectangleF(x + width - 64f, rect.Y + 44f, 64f, 19f),
                        "trend:" + target.Id, "看趋势 →", true, accent, text);
                }
            }
        }

        private void DrawDrawerButton(Graphics g, RectangleF list, RectangleF bounds, string key, string label,
            bool enabled, Color accent, Color text)
        {
            int alpha = (dark ? 48 : 30) + (int)(25 * feedback.Hover(key) + 24 * feedback.Press(key));
            using (GraphicsPath path = DesktopUi.Round(bounds, 9f))
            using (var fill = new SolidBrush(Color.FromArgb(alpha, accent)))
            using (var ink = new SolidBrush(DesktopUi.Blend(accent, text, enabled ? 0.48 : 0.72)))
            {
                g.FillPath(fill, path);
                g.DrawString(label, fonts.Micro, ink, bounds, fonts.Center);
            }
            hits.Add(new HitRegion { Key = key, DipBounds = RectangleF.Intersect(bounds, list), Enabled = enabled });
        }

        private static Color LatencyColor(string level, Color tone, Color text, Color muted)
        {
            if (level == "idle") return muted;
            return level == "healthy" ? text : DesktopUi.Blend(tone, text, 0.48);
        }

        private static void DrawTargetRow(Graphics g, RectangleF rect, ProbeTarget target, TargetProbeResult res,
            ProbeSample[] samples, RowMotion rowMotion, Bitmap badgeBitmap, int slowCap, AppConfig config, bool dark,
            Color text, Color muted, Color subtle, float scale, float hovered, BarFxNative fx, CardFonts f)
        {
            using (GraphicsPath rp = DesktopUi.Round(rect, 9f))
            {
                Color accent = DesktopUi.Accent(config.Accent);
                Color rowBg = DesktopUi.Blend(subtle, accent, 0.10 * hovered);
                using (var rb = new SolidBrush(rowBg))
                    g.FillPath(rb, rp);
                if (hovered > 0)
                {
                    using (var rRim = new Pen(Color.FromArgb((int)((dark ? 45 : 65) * hovered), accent), 0.9f))
                        g.DrawPath(rRim, rp);
                }
            }

            if (badgeBitmap != null)
            {
                g.DrawImage(badgeBitmap, rect.X + 8f - 1f / scale, rect.Y + 9f - 1f / scale,
                    badgeBitmap.Width / scale, badgeBitmap.Height / scale);
            }
            else
            {
                DesktopUi.DrawSiteIcon(g, new RectangleF(rect.X + 8f, rect.Y + 9f, 26f, 26f), target, null, dark);
            }

            bool hasResult = res != null;
            bool ok = hasResult && res.Success;
            bool slow = ok && res.LatencyMs >= slowCap;
            string level = !hasResult ? "idle" : !ok ? "error" : slow ? "warning" : "healthy";
            Color tone = rowMotion != null ? rowMotion.RowStatus.ToneColor : DesktopUi.Tone(level);
            if (hasResult && res.FromCache)
            {
                text = DesktopUi.Blend(text, muted, 0.32);
                tone = DesktopUi.Blend(tone, muted, 0.24);
            }
            Color latColor = LatencyColor(level, tone, text, muted);
            if (rowMotion != null && rowMotion.RowStatus.Running)
            {
                Color fromInk = LatencyColor(rowMotion.RowStatus.FromLevel, tone, text, muted);
                latColor = DesktopUi.Blend(fromInk, latColor, rowMotion.RowStatus.Progress);
            }

            using (var ink = new SolidBrush(text))
            {
                SizeF nameSz = g.MeasureString(target.Name, f.SiteName, 120, f.LeftCenter);
                float nameW = Math.Min(123f, nameSz.Width + 7f);
                g.DrawString(target.Name, f.SiteName, ink, new RectangleF(rect.X + 42f, rect.Y + 6f, nameW, 20f), f.LeftCenter);

                var codeRect = new RectangleF(rect.X + 42f + nameW + 5f, rect.Y + 8.5f, 34f, 15f);
                using (GraphicsPath cp = DesktopUi.Round(codeRect, 4f))
                using (var cb = new SolidBrush(DesktopUi.WithAlpha(tone, dark ? 38 : 26)))
                {
                    g.FillPath(cb, cp);
                }
                Color codeInk = DesktopUi.Blend(tone, text, dark ? 0.35 : 0.52);
                if (rowMotion != null)
                    rowMotion.CodeBadge.Draw(g, f.Micro, codeInk, codeRect, f.Center, 1.5f);
                else
                {
                    string codeLabel = !hasResult ? "待测" : (res.HttpStatus.HasValue ? res.HttpStatus.Value.ToString(CultureInfo.InvariantCulture) : "ERR");
                    using (var ct = new SolidBrush(codeInk))
                        g.DrawString(codeLabel, f.Micro, ct, codeRect, f.Center);
                }

                var subRect = new RectangleF(rect.X + 42f, rect.Y + 23f, 152f, 14f);
                if (rowMotion != null)
                    rowMotion.Subtext.Draw(g, f.Micro, muted, subRect, f.LeftCenter, 1.5f);
                else if (hasResult)
                {
                    using (var mute = new SolidBrush(muted))
                        g.DrawString(ok ? RouteAndAge(res) : res.Error ?? "", f.Micro, mute, subRect, f.LeftCenter);
                }

                float sparkCap = rowMotion != null ? Math.Max(1f, (float)rowMotion.SparkCap.Value) : Math.Max(1f, slowCap);
                float sparkReveal = rowMotion != null ? (float)rowMotion.SparkReveal.Value : 1f;
                bool hasPrevTail = rowMotion != null && rowMotion.HasPrevTail;
                float prevTailYNorm = hasPrevTail ? rowMotion.PrevTailYNorm : 0f;
                DrawSparkline(g, new RectangleF(rect.Right - 122f, rect.Y + 8f, 54f, 18f), samples, sparkCap,
                    sparkReveal, hasPrevTail, prevTailYNorm, tone, dark);

                if (rowMotion != null)
                {
                    float uAlpha = Math.Max(0f, Math.Min(1f, rowMotion.Latency.UnitAlpha));
                    float fullUnitW = g.MeasureString("ms", f.Latency, 64, f.Tight).Width + 4f;
                    float rightEdge = rect.Right - 8f;
                    float numRight = rightEdge - fullUnitW * uAlpha;
                    var numBox = new RectangleF(rect.Right - 72f, rect.Y + 6f, Math.Max(12f, numRight - (rect.Right - 72f)), 22f);
                    rowMotion.Latency.Draw(g, f.Latency, latColor, numBox, f.Tight);
                    if (uAlpha > 0.02f)
                    {
                        float unitY = rect.Y + 6f + (22f - f.Latency.GetHeight(g)) * 0.5f;
                        using (var ub = new SolidBrush(DesktopUi.WithAlpha(latColor, (int)Math.Round(latColor.A * uAlpha))))
                            g.DrawString("ms", f.Latency, ub, new PointF(rightEdge - fullUnitW + 3f, unitY), f.Tight);
                    }
                }
                else
                {
                    string latText = !hasResult ? "—" : !ok ? "异常" : (res.LatencyMs.ToString(CultureInfo.InvariantCulture) + " ms");
                    using (var lBrush = new SolidBrush(latColor))
                        g.DrawString(latText, f.Latency, lBrush, new RectangleF(rect.Right - 66f, rect.Y + 6f, 58f, 22f), f.RightCenter);
                }
            }

            float barRatio = rowMotion != null
                ? (float)rowMotion.BarRatio.Value
                : (!hasResult ? 0f : !ok ? 1f : Math.Max(0.10f, Math.Min(1f, res.LatencyMs / (float)slowCap)));
            var barRect = new RectangleF(rect.X + 42f, rect.Bottom - 7.5f, rect.Width - 50f, 3f);
            fx.DrawBar(g, barRect, barRatio, level, config, dark, true, true, scale, null,
                rowMotion != null ? (ThemePalette?)rowMotion.RowStatus.Pigment : null,
                rowMotion != null ? rowMotion.RowStatus : null);

            if (rowMotion != null && !config.ReducedMotion && rowMotion.ProbingAlpha.Value > 0.02)
            {
                float pa = (float)rowMotion.ProbingAlpha.Value;
                double phase = fx.Time * 0.95 - Math.Floor(fx.Time * 0.95);
                float bw = Math.Max(26f, barRect.Width * 0.28f);
                float bx = barRect.X + (float)(phase * 1.4 - 0.2) * barRect.Width - bw * 0.5f;
                var sweepRect = new RectangleF(bx, barRect.Y, bw, barRect.Height);
                GraphicsState saved = g.Save();
                using (GraphicsPath bp = DesktopUi.Round(barRect, barRect.Height * 0.5f))
                {
                    g.SetClip(bp, CombineMode.Intersect);
                    using (var shimmer = new LinearGradientBrush(sweepRect, Color.Transparent, Color.Transparent, 0f))
                    {
                        shimmer.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { Color.Transparent, Color.FromArgb((int)(120 * pa), 255, 255, 255), Color.Transparent },
                            Positions = new[] { 0f, 0.5f, 1f }
                        };
                        g.FillRectangle(shimmer, sweepRect);
                    }
                }
                g.Restore(saved);
            }
        }

        private static void DrawSparkline(Graphics g, RectangleF rect, ProbeSample[] samples, float capValue,
            float reveal, bool hasPrevTail, float prevTailYNorm, Color tone, bool dark)
        {
            using (var baseLine = new Pen(Color.FromArgb(dark ? 34 : 36, 140, 160, 185), 0.7f))
                g.DrawLine(baseLine, rect.Left, rect.Bottom - 2f, rect.Right, rect.Bottom - 2f);

            if (samples == null || samples.Length == 0) return;
            int count = Math.Min(30, samples.Length);
            int start = samples.Length - count;
            float cap = Math.Max(1f, capValue);
            float plotH = rect.Height - 5f;

            var pts = new List<PointF>();
            for (int i = 0; i < count; i++)
            {
                ProbeSample s = samples[start + i];
                float x = rect.Left + 1f + (30 - count + i) * ((rect.Width - 2f) / 29f);
                bool revealing = i == count - 1 && reveal < 0.999f;
                if (!s.Success || !s.LatencyMs.HasValue)
                {
                    FlushSparkSegment(g, pts, rect.Bottom - 2f, tone, dark);
                    Color error = DesktopUi.Tone("error");
                    if (revealing && !hasPrevTail) error = DesktopUi.WithAlpha(error, (int)Math.Round(error.A * reveal));
                    using (var err = new SolidBrush(error))
                        g.FillEllipse(err, x - 1.3f, rect.Bottom - 3.6f, 2.6f, 2.6f);
                    continue;
                }
                float targetNorm = Math.Min(1f, s.LatencyMs.Value / cap);
                float norm = targetNorm;
                if (revealing)
                {
                    if (hasPrevTail) norm = prevTailYNorm + (targetNorm - prevTailYNorm) * reveal;
                    else tone = DesktopUi.WithAlpha(tone, (int)Math.Round(tone.A * reveal));
                }
                float y = rect.Bottom - 3f - norm * plotH;
                y = Math.Max(rect.Top + 1f, Math.Min(rect.Bottom - 3f, y));
                pts.Add(new PointF(x, y));
            }
            FlushSparkSegment(g, pts, rect.Bottom - 2f, tone, dark);
        }

        private static void FlushSparkSegment(Graphics g, List<PointF> pts, float baseY, Color tone, bool dark)
        {
            if (pts.Count == 0) return;
            if (pts.Count == 1)
            {
                using (var dot = new SolidBrush(tone))
                    g.FillEllipse(dot, pts[0].X - 1.1f, pts[0].Y - 1.1f, 2.2f, 2.2f);
                pts.Clear();
                return;
            }
            using (var area = new GraphicsPath())
            {
                area.AddLine(pts[0].X, baseY, pts[0].X, pts[0].Y);
                area.AddLines(pts.ToArray());
                area.AddLine(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, pts[pts.Count - 1].X, baseY);
                area.CloseFigure();
                var bounds = area.GetBounds();
                if (bounds.Height > 0.5f)
                {
                    using (var fill = new LinearGradientBrush(bounds,
                        DesktopUi.WithAlpha(tone, (int)Math.Round((dark ? 52 : 42) * (tone.A / 255f))),
                        DesktopUi.WithAlpha(tone, 0), 90f))
                        g.FillPath(fill, area);
                }
            }
            using (var pen = new Pen(tone, 1.35f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(pen, pts.ToArray());
            pts.Clear();
        }

        private static void DrawIconButton(Graphics g, RectangleF rect, string kind, bool dark, Color accent, Color text,
            float hovered, float pressed)
        {
            using (GraphicsPath p = DesktopUi.Round(rect, 8f))
            {
                if (hovered > 0 || pressed > 0)
                {
                    Color bg = DesktopUi.WithAlpha(accent, (int)((dark ? 46 : 30) * hovered + (dark ? 32 : 24) * pressed));
                    using (var b = new SolidBrush(bg)) g.FillPath(b, p);
                }
            }
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            using (var pen = new Pen(DesktopUi.WithAlpha(text, (int)(190 + 55 * hovered)), 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (kind == "close")
                {
                    g.DrawLine(pen, cx - 4f, cy - 4f, cx + 4f, cy + 4f);
                    g.DrawLine(pen, cx + 4f, cy - 4f, cx - 4f, cy + 4f);
                }
                else
                {
                    g.DrawEllipse(pen, cx - 3f, cy - 3f, 6f, 6f);
                    for (int i = 0; i < 6; i++)
                    {
                        double a = i * Math.PI / 3.0;
                        g.DrawLine(pen,
                            cx + (float)Math.Cos(a) * 4.5f, cy + (float)Math.Sin(a) * 4.5f,
                            cx + (float)Math.Cos(a) * 6.2f, cy + (float)Math.Sin(a) * 6.2f);
                    }
                }
            }
        }

        private static Color BlendButtonColor(Color from, Color to, float mix)
        {
            return DesktopUi.WithAlpha(DesktopUi.Blend(from, to, mix), (int)Math.Round(from.A + (to.A - from.A) * mix));
        }

        private static void DrawPillButton(Graphics g, RectangleF rect, TextCrossfade label, float activeMix, bool primary, float hovered, float pressed,
            bool dark, Color accent, Color text, Font font, StringFormat format)
        {
            Color bg, fg, rim;
            float mix = Math.Max(0f, Math.Min(1f, activeMix));
            double shade = 0.36 - 0.10 * hovered + 0.13 * pressed;
            if (primary)
            {
                Color fill = DesktopUi.Blend(accent, BarFxNative.Rgb(0x182436), shade);
                bg = DesktopUi.WithAlpha(fill, (int)Math.Round(95 + (255 - 95) * mix));
                fg = DesktopUi.Blend(text, Color.White, mix);
                rim = DesktopUi.WithAlpha(fill, (int)Math.Round(100 + 135 * mix));
            }
            else
            {
                int a = (int)((dark ? 28 : 16) + (dark ? 20 : 16) * hovered + (dark ? 24 : 16) * pressed);
                bg = DesktopUi.WithAlpha(accent, a);
                fg = DesktopUi.WithAlpha(text, 240);
                rim = Color.FromArgb(dark ? 46 : 55, DesktopUi.Blend(text, accent, hovered));
                if (mix > 0f)
                {
                    Color fill = DesktopUi.Blend(DesktopUi.Tone("healthy"), BarFxNative.Rgb(0x182436), shade);
                    bg = BlendButtonColor(bg, fill, mix);
                    fg = BlendButtonColor(fg, Color.White, mix);
                    rim = BlendButtonColor(rim, DesktopUi.WithAlpha(fill, 235), mix);
                }
            }
            using (GraphicsPath p = DesktopUi.Round(rect, 9f))
            using (var b = new SolidBrush(bg))
            using (var pen = new Pen(rim, 0.9f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            label.Draw(g, font, fg, rect, format, 1.8f);
        }

        private static void DrawPulseEmblem(Graphics g, RectangleF rect, Color accent, bool dark)
        {
            using (GraphicsPath p = DesktopUi.Round(rect, 6f))
            using (var bg = new LinearGradientBrush(rect,
                DesktopUi.Blend(accent, dark ? Color.FromArgb(18, 28, 46) : Color.White, 0.35),
                DesktopUi.Blend(accent, Color.FromArgb(14, 22, 38), 0.55), 135f))
            {
                g.FillPath(bg, p);
            }
            float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
            using (var pen = new Pen(Color.FromArgb(245, 250, 255), 1.6f)
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(x + w * 0.16f, y + h * 0.54f),
                    new PointF(x + w * 0.34f, y + h * 0.54f),
                    new PointF(x + w * 0.45f, y + h * 0.25f),
                    new PointF(x + w * 0.58f, y + h * 0.74f),
                    new PointF(x + w * 0.69f, y + h * 0.54f),
                    new PointF(x + w * 0.84f, y + h * 0.54f)
                });
            }
        }

        private static void DrawRouteIcon(Graphics g, RectangleF rect, Color accent)
        {
            using (var pen = new Pen(accent, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, rect.X + 1.5f, rect.Y + 2f, 4f, 4f);
                g.DrawEllipse(pen, rect.Right - 5.5f, rect.Bottom - 6f, 4f, 4f);
                g.DrawBezier(pen, rect.X + 5.5f, rect.Y + 4f, rect.X + 10f, rect.Y + 4f,
                    rect.X + 6f, rect.Bottom - 4f, rect.Right - 5.5f, rect.Bottom - 4f);
            }
        }

        private static string StatusLabel(string level)
        {
            switch (level)
            {
                case "healthy": return "连接正常";
                case "warning": return "连接波动";
                case "error": return "连接异常";
                case "paused": return "已暂停";
                default: return "等待检测";
            }
        }

        private static string FormatLocalClock(string iso)
        {
            DateTime dt;
            if (!DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt)) return "";
            return dt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        internal static string ProxyModeName(string mode, ProxyStatusInfo proxy)
        {
            if (proxy != null && proxy.PrimarySource == "proxybridge") return "ProxyBridge";
            if (proxy != null && proxy.PrimarySource == "system") return "系统代理";
            if (proxy != null && proxy.PrimarySource == "tun") return "TUN 虚拟网卡";
            if (mode == "auto") return "智能自动";
            if (mode == "proxybridge") return "ProxyBridge";
            if (mode == "custom") return "自定义代理";
            if (mode == "direct") return "直连模式";
            return "系统代理";
        }

        private static string CompactEndpoint(string endpoint)
        {
            if (string.IsNullOrEmpty(endpoint)) return "";
            int idx = endpoint.IndexOf("://", StringComparison.Ordinal);
            return idx > 0 ? endpoint.Substring(idx + 3) : endpoint;
        }

        private static string ShortClient(string clientName)
        {
            if (string.IsNullOrEmpty(clientName)) return "";
            int dot = clientName.IndexOf('·');
            return dot > 0 ? clientName.Substring(0, dot).Trim() : clientName;
        }

        private static string ProxyEndpointLabel(AppConfig cfg, ProxyStatusInfo proxy)
        {
            if (cfg.ProxyMode == "direct") return "直连不经过代理";
            if (proxy == null) return "正在识别…";
            if (cfg.ProxyMode == "system" && !proxy.SystemEnabled) return "未开启";
            if (cfg.ProxyMode == "proxybridge" && !proxy.ProxyBridgeRunning) return "ProxyBridge 未运行";
            if (proxy.PrimarySource == "tun")
            {
                string nic = !string.IsNullOrEmpty(proxy.TunInterfaceName) ? proxy.TunInterfaceName : "Wintun";
                return !string.IsNullOrEmpty(proxy.TunAddress) ? (nic + " · " + proxy.TunAddress) : nic;
            }
            if (string.IsNullOrEmpty(proxy.PrimaryEndpoint)) return "未检测到端口";
            return CompactEndpoint(proxy.PrimaryEndpoint);
        }

        private static string ProxyBadgeLabel(AppConfig cfg, ProxyStatusInfo proxy)
        {
            if (proxy == null) return "";
            if (proxy.PrimarySource == "proxybridge" && !string.IsNullOrEmpty(proxy.ProxyBridgeProfile))
                return proxy.ProxyBridgeProfile;
            if (!string.IsNullOrEmpty(proxy.NodeName)) return proxy.NodeName;
            string client = ShortClient(proxy.ClientName);
            if (!string.IsNullOrEmpty(client)) return client;
            return proxy.PrimarySource == "tun" ? "透明代理" : "";
        }

        internal static Bitmap RenderPreview(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag,
            bool isPaused, bool isBusy, int dpi)
        {
            return RenderPreview(cfg, snap, diag, isPaused, isBusy, dpi, null);
        }

        internal static Bitmap RenderPreview(AppConfig cfg, ProbeSnapshot snap, DiagnosisResult diag,
            bool isPaused, bool isBusy, int dpi, HistoryViewModel previewHistory, bool previewScopeMenuOpen = false)
        {
            List<ProbeTarget> proxyTargets, directTargets;
            SplitTargets(cfg, out proxyTargets, out directTargets);
            int contentH = 0;
            if (proxyTargets.Count > 0) contentH += 24 + proxyTargets.Count * 48;
            if (directTargets.Count > 0) contentH += (proxyTargets.Count > 0 ? 8 : 0) + 24 + directTargets.Count * 48;
            if (contentH == 0) contentH = 60;
            int listH = Math.Min(340, contentH);
            int hDip = 44 + 104 + 8 + ProxyRowDip + 8 + 52 + 10 + listH;
            int pad = DesktopUi.Scale(ShadowPadDip, dpi);
            var bmp = new Bitmap(DesktopUi.Scale(CardWidthDip, dpi) + pad * 2, DesktopUi.Scale(hDip, dpi) + pad * 2, PixelFormat.Format32bppPArgb);
            using (var f = new CardFonts())
            using (var fx = new BarFxNative())
            {
                var digits = new Odometer();
                digits.Set(PrimaryLatency(snap), true);
                fx.Advance(0.85, isBusy);
                bool dark = DesktopUi.IsDark(cfg);
                string level = diag == null ? "idle" : diag.Level;
                var sm = new BarFxNative.StatusMotion();
                sm.Set(cfg, dark, level, true);
                var cm = new CardMotion();
                cm.Update(cfg, snap, diag, isPaused, isBusy, !isBusy, dark, true);
                DrawCard(bmp, null, dpi, pad, CardWidthDip, hDip, cfg, snap, diag, isPaused, isBusy, !isBusy,
                    0, contentH, new PointerFeedback(), dark,
                    sm, PassRatio(cfg, snap), fx,
                    new BarFxNative.SnowField(), new BarFxNative.SnowField(), digits, cm, f, new List<HitRegion>(), delegate { return null; },
                    null, previewHistory, previewScopeMenuOpen);
            }
            return bmp;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !this.disposing)
            {
                this.disposing = true;
                precision.Dispose();
                animation.Dispose();
                copyReset.Dispose();
                freshness.Dispose();
                surface.Dispose();
                fx.Dispose();
                fonts.Dispose();
                if (shellCache != null) { shellCache.Dispose(); shellCache = null; }
                InvalidateAllIcons();
            }
            base.Dispose(disposing);
        }
    }
}
