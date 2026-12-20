using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetPulse
{
    internal static class DesktopUi
    {
        internal const int Layered = 0x00080000, ToolWindow = 0x00000080, Topmost = 0x00000008, NoActivate = 0x08000000;
        internal const int MouseActivate = 0x0021, DoNotActivate = 3;

        internal static bool IsDark(AppConfig config)
        {
            return config.ColorMode == "system" ? SystemUsesDark() : config.ColorMode == "dark";
        }

        internal static bool SystemUsesDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key != null && object.Equals(key.GetValue("AppsUseLightTheme"), 0);
            }
            catch (System.Security.SecurityException) { return false; }
        }

        internal static bool TaskbarUsesDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue("SystemUsesLightTheme");
                    if (value is int) return (int)value == 0;
                }
            }
            catch (System.Security.SecurityException) { }
            return SystemUsesDark();
        }

        internal static bool IsTaskbarDark(AppConfig cfg)
        {
            return cfg.ColorMode == "system" ? TaskbarUsesDark() : cfg.ColorMode == "dark";
        }

        internal static Color Accent(string accent)
        {
            switch (accent)
            {
                case "emerald": return Color.FromArgb(36, 174, 125);
                case "amber": return Color.FromArgb(221, 143, 44);
                case "violet": return Color.FromArgb(146, 112, 245);
                case "cyan": return Color.FromArgb(20, 168, 198);
                case "rose": return Color.FromArgb(233, 88, 128);
                default: return Color.FromArgb(69, 135, 248);
            }
        }

        internal static Color Tone(string level)
        {
            switch (level)
            {
                case "healthy": return Color.FromArgb(49, 196, 138);
                case "warning": return Color.FromArgb(242, 171, 56);
                case "error": return Color.FromArgb(245, 92, 114);
                default: return Color.FromArgb(143, 157, 177);
            }
        }

        internal static Color Blend(Color from, Color to, double fraction)
        {
            if (fraction < 0) fraction = 0;
            if (fraction > 1) fraction = 1;
            return Color.FromArgb(
                (int)Math.Round(from.R + (to.R - from.R) * fraction),
                (int)Math.Round(from.G + (to.G - from.G) * fraction),
                (int)Math.Round(from.B + (to.B - from.B) * fraction));
        }

        internal static Color WithAlpha(Color c, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }

        internal static void DrawSoftShadow(Graphics g, RectangleF rect, float radius, int layers, float spread, float offsetY, int peakAlpha)
        {
            if (layers <= 0 || peakAlpha <= 0) return;
            for (int i = layers; i >= 1; i--)
            {
                float t = i / (float)layers;
                float grow = spread * t;
                float yShift = offsetY * t;
                int alpha = (int)Math.Round(peakAlpha * (1f - t * 0.85f) / layers * 1.45f);
                if (alpha <= 0) continue;
                var box = new RectangleF(rect.X - grow, rect.Y - grow * 0.45f + yShift, rect.Width + grow * 2f, rect.Height + grow * 1.65f);
                using (GraphicsPath path = Round(box, radius + grow * 0.7f))
                using (var brush = new SolidBrush(Color.FromArgb(Math.Min(255, alpha), 6, 12, 24)))
                {
                    g.FillPath(brush, path);
                }
            }
        }

        internal static void DrawGlassShell(Graphics g, RectangleF rect, float radius, AppConfig config, bool dark, int bodyAlpha, float emphasis, Color edgeTone, float rimWidth = 0f)
        {
            ThemePalette pal = BarFxNative.Palette(config.Theme, config.Accent, dark);
            Color baseSurf = BarFxNative.Surface(config, dark);
            Color topCol = WithAlpha(Blend(baseSurf, pal.A, dark ? 0.10 : 0.04), bodyAlpha);
            Color botCol = WithAlpha(Blend(baseSurf, pal.C, dark ? 0.07 : 0.02), bodyAlpha);

            using (GraphicsPath body = Round(rect, radius))
            {
                using (var bg = new LinearGradientBrush(rect, topCol, botCol, 90f))
                {
                    g.FillPath(bg, body);
                }

                // Subtle top-half glass specular highlight bevel
                GraphicsState saved = g.Save();
                g.SetClip(body, CombineMode.Intersect);
                var sheenRect = new RectangleF(rect.X, rect.Y, rect.Width, Math.Max(8f, rect.Height * 0.46f));
                using (var sheen = new LinearGradientBrush(sheenRect,
                    Color.FromArgb(dark ? 22 : 120, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255), 90f))
                {
                    g.FillRectangle(sheen, sheenRect);
                }
                g.Restore(saved);

                // Crisp 1px hairline outer rim
                Color neutralRim = Color.FromArgb(dark ? 58 : 115, dark ? 226 : 165, dark ? 236 : 185, dark ? 255 : 210);
                Color rimColor = WithAlpha(Blend(neutralRim, Blend(edgeTone, pal.Glow, 0.35), emphasis),
                    (int)(neutralRim.A + (dark ? 132 : 95) * emphasis));
                using (var rim = new Pen(rimColor, rimWidth > 0f ? rimWidth : 1f + emphasis * 0.25f))
                {
                    g.DrawPath(rim, body);
                }
            }
        }

        internal static readonly HashSet<string> SiteAssets = new HashSet<string>(
            ProbeTarget.Presets().ConvertAll(t => "site-" + t.Id + ".png"), StringComparer.Ordinal);

        internal static void DrawSiteIcon(Graphics g, RectangleF rect, ProbeTarget target, Bitmap customBitmap)
        {
            // Both WebView2 and the native badge cache use the same packaged artwork.
            if (target.IsBuiltin)
            {
                string asset = "site-" + target.Id + ".png";
                if (SiteAssets.Contains(asset))
                {
                    try
                    {
                        using (var image = new Bitmap(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ui", asset)))
                        {
                            var mode = g.InterpolationMode;
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(image, rect);
                            g.InterpolationMode = mode;
                            return;
                        }
                    }
                    catch (ArgumentException) { }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            using (GraphicsPath badge = Round(rect, rect.Width * 0.23f))
            {
                if (customBitmap != null)
                {
                    GraphicsState saved = g.Save();
                    g.SetClip(badge, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(customBitmap, rect);
                    g.Restore(saved);
                    return;
                }
                string letter = string.IsNullOrWhiteSpace(target.Name) ? "?" :
                    System.Globalization.StringInfo.GetNextTextElement(target.Name.Trim()).ToUpperInvariant();
                using (var bg = new SolidBrush(Color.FromArgb(62, 94, 167)))
                using (var font = new Font("Segoe UI", rect.Width * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(bg, badge);
                    g.DrawString(letter, font, Brushes.White, rect, fmt);
                }
            }
        }

        internal static int Scale(int dip, int dpi)
        {
            return (int)Math.Round(dip * dpi / 96.0);
        }

        internal static int DpiAt(Point point)
        {
            try
            {
                uint x, y;
                if (GetDpiForMonitor(MonitorFromPoint(point, 2), 0, out x, out y) == 0 && x >= 72 && x <= 480) return (int)x;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return 96;
        }

        internal static Rectangle Clamp(Rectangle bounds, Rectangle area)
        {
            int width = Math.Min(bounds.Width, area.Width);
            int height = Math.Min(bounds.Height, area.Height);
            return new Rectangle(Math.Max(area.Left, Math.Min(bounds.X, area.Right - width)),
                Math.Max(area.Top, Math.Min(bounds.Y, area.Bottom - height)), width, height);
        }

        internal static Point TrayAnchor()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            if (area.Left != screen.Left) return new Point(area.Left, area.Bottom - 12);
            if (area.Top != screen.Top) return new Point(area.Right - 12, area.Top);
            return new Point(area.Right - 12, area.Bottom - 1);
        }

        internal static GraphicsPath Round(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (diameter <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("User32.dll")]
        private static extern IntPtr MonitorFromPoint(Point point, int flags);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);
    }

    internal sealed class FloatingOrbForm : Form
    {
        private const int ShadowPadDip = 10;
        private const int TaskbarWidthDip = 76;
        private const int TaskbarDefaultHeightDip = 30;
        private const int TaskbarPadDip = 2;
        private const int WM_SETTINGCHANGE = 0x001A, WM_DPICHANGED = 0x02E0, WM_CANCELMODE = 0x001F;
        private static readonly int[] LoginRetryIntervals = { 1500, 2500, 4000 };
        private readonly Action<Rectangle, string> openDetail;
        private readonly Action<Point> openMenu;
        private readonly Func<DisplayAnchor, bool> savePosition;
        private readonly Timer animation = new Timer();
        private readonly Timer foldDelay = new Timer();
        private readonly Timer fullscreenPoll = new Timer { Interval = 1200 };
        private readonly Timer taskbarWatch = new Timer { Interval = 300 };
        private readonly int taskbarCreatedMsg = TaskbarAnchor.RegisterTaskbarCreated();
        private readonly Timer displayDebounce = new Timer { Interval = 250 };
        private readonly Timer loginRetry = new Timer();
        private readonly Timer gesturePoll = new Timer { Interval = 20 };
        private readonly LayeredSurface surface = new LayeredSurface();
        private readonly FrameClock frame = new FrameClock();
        private readonly AnimationClockScope precision = new AnimationClockScope();
        private readonly MotionValue folded = new MotionValue();
        private readonly MotionValue hover = new MotionValue();
        private readonly MotionValue press = new MotionValue();
        private readonly MotionValue barRatio = new MotionValue();
        private readonly MotionValue arcSweep = new MotionValue();
        private readonly ColorMotion valueInk = new ColorMotion();
        private readonly BarFxNative.StatusMotion status = new BarFxNative.StatusMotion();
        private readonly Odometer digits = new Odometer();
        private readonly BarFxNative fx = new BarFxNative();
        private readonly BarFxNative.SnowField snow = new BarFxNative.SnowField();
        private readonly Font latencyFont = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font taskbarLatencyFont = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font unitFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly StringFormat tight = (StringFormat)StringFormat.GenericTypographic.Clone();

        private AppConfig config;
        private readonly Action<string, string, string> log;
        private DateTime nextRepairLog, nextHandleRetry;
        private int failedPresents;
        private bool taskbarAvailable;
        private IntPtr taskbarTrayHwnd;
        private IntPtr hookedTrayHwnd, fgEventHook, capEventHook;
        private uint hookedTrayPid;
        private TaskbarAnchor.WinEventProc taskbarEventCallback;
        private int taskbarHeightDip = TaskbarDefaultHeightDip;
        private bool IsTaskbarMode { get { return config != null && string.Equals(config.OrbPlacement, "taskbar", StringComparison.Ordinal); } }
        private Rectangle fullBounds, workArea;
        private string dock = "none";
        private bool dark, locked, visualVisible, pinnedOpen, probing, layoutCapsule;
        private bool mouseInside, pressed, dragged, presenting, placementPending, disposing;
        private Point downAt, dragOrigin;
        private int dpi, gripDpi, retryIndex;
        private string level = "idle";
        private int? latencyValue;

        internal FloatingOrbForm(AppConfig config, Action<Rectangle, string> detail, Action<Point> menu,
            Func<DisplayAnchor, bool> remember, bool initiallyLocked, Action<string, string, string> log)
        {
            this.config = config;
            openDetail = detail;
            openMenu = menu;
            savePosition = remember;
            locked = initiallyLocked;
            this.log = log;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AccessibleName = "NetPulse 悬浮窗";
            Cursor = Cursors.Hand;
            dark = IsTaskbarMode ? DesktopUi.IsTaskbarDark(config) : DesktopUi.IsDark(config);
            tight.FormatFlags |= StringFormatFlags.NoWrap;
            status.Set(config, dark, level, true);
            barRatio.Snap(0);
            arcSweep.Snap(160);
            valueInk.Set(BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631), true, 0);

            animation.Tick += PaintTick;
            foldDelay.Tick += delegate
            {
                foldDelay.Stop();
                if (!mouseInside && !pressed && !pinnedOpen) Slide(1);
            };
            fullscreenPoll.Tick += delegate { UpdateVisibility(); };
            taskbarWatch.Tick += delegate { if (!disposing && !locked && IsTaskbarMode) SyncTaskbar(false); };
            displayDebounce.Tick += delegate { displayDebounce.Stop(); RefreshPlacement(true); };
            loginRetry.Tick += delegate { loginRetry.Stop(); RefreshPlacement(false); };
            gesturePoll.Tick += delegate { if (pressed) UpdateDrag(); };

            RestorePlacement(true);
            if (!IsTaskbarMode)
            {
                UpdateVisibility();
                if (config.OrbHideOnFullscreen && !locked) fullscreenPoll.Start();
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= DesktopUi.Layered | DesktopUi.ToolWindow | DesktopUi.Topmost | DesktopUi.NoActivate;
                return parameters;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (!disposing && taskbarCreatedMsg != 0 && message.Msg == taskbarCreatedMsg && IsTaskbarMode)
                SyncTaskbar(true);
            if (message.Msg == DesktopUi.MouseActivate)
            {
                message.Result = new IntPtr(DesktopUi.DoNotActivate);
                return;
            }
            if (message.Msg == WM_DPICHANGED)
            {
                // Resolve the full anchor with the new DPI instead of using WinForms' layered canvas bounds.
                if (!presenting && !dragged) DisplayChanged();
                return;
            }
            if (message.Msg == WM_SETTINGCHANGE || message.Msg == 0x002F) DisplayChanged();
            if (message.Msg == WM_CANCELMODE && pressed) CancelGesture();
            base.WndProc(ref message);
        }

        internal Point ScreenAnchor { get { return new Point(fullBounds.Left + fullBounds.Width / 2, fullBounds.Top + fullBounds.Height / 2); } }
        internal Rectangle VisualBounds { get { return fullBounds; } }
        internal string DockSide { get { return dock; } }

        internal void SetPinnedOpen(bool pinned)
        {
            if (pinnedOpen == pinned) return;
            pinnedOpen = pinned;
            SyncPointer();
        }

        internal void SetProbing(bool busy)
        {
            if (probing == busy) return;
            probing = busy;
            if (folded.Value < 1) Render();
            SetAnimation();
        }

        internal void Apply(AppConfig updated, string newLevel, int? milliseconds)
        {
            bool placementChanged = updated.OrbPlacement != config.OrbPlacement;
            if (placementChanged && pressed) EndGesture();
            bool restore = placementChanged || updated.OrbShape != config.OrbShape || !DisplayAnchor.SamePosition(updated, config);
            if (updated.OrbAutoHideDelayMs != config.OrbAutoHideDelayMs) foldDelay.Stop();
            config = updated;
            dark = IsTaskbarMode ? DesktopUi.IsTaskbarDark(config) : DesktopUi.IsDark(config);

            bool instant = placementChanged || config.ReducedMotion || !visualVisible || folded.Value >= 1;
            status.Set(config, dark, newLevel, instant);
            level = newLevel;
            latencyValue = milliseconds;
            digits.Set(milliseconds, instant);
            float targetBar = newLevel == "error" ? 0.26f : !milliseconds.HasValue ? 0f :
                1f - 0.72f * Math.Min(1f, milliseconds.Value / (float)Math.Max(1, config.SlowLatencyMs));
            float targetSweep = newLevel == "error" ? 110f : newLevel == "warning" ? 235f : newLevel == "healthy" ? 335f : 160f;
            if (instant)
            {
                barRatio.Snap(targetBar);
                arcSweep.Snap(targetSweep);
            }
            else
            {
                barRatio.To(targetBar, 0.24);
                arcSweep.To(targetSweep, 0.26);
            }
            ThemePalette targetPal = BarFxNative.Palette(config.Theme, config.Accent, dark, newLevel);
            int speed = SpeedTier(milliseconds, config.SlowLatencyMs);
            Color targetText = BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631);
            Color targetValueColor = DesktopUi.Blend(targetText,
                speed >= 3 ? targetPal.Hot : speed >= 1 ? targetPal.Ink : targetPal.Muted, speed >= 2 ? 0.74 : 0.52);
            valueInk.Set(targetValueColor, instant, 0.22);

            if (IsTaskbarMode)
            {
                if (restore || placementPending || !visualVisible || !taskbarAvailable) RestorePlacement(true);
                else if (!animation.Enabled) RenderFrame();
                UpdatePointerTargets();
                SetAnimation();
                return;
            }
            if (restore || placementPending) RestorePlacement(true);
            if (config.OrbHideOnFullscreen && !locked) fullscreenPoll.Start();
            else fullscreenPoll.Stop();
            UpdateVisibility();
            if (dragged) return;
            SyncPointer();
        }

        internal void DisplayChanged()
        {
            if (disposing) return;
            displayDebounce.Stop();
            displayDebounce.Start();
        }

        internal void SetLocked(bool value)
        {
            if (locked == value) return;
            locked = value;
            if (IsTaskbarMode)
            {
                RestorePlacement(true);
                return;
            }
            if (locked) fullscreenPoll.Stop();
            else
            {
                if (config.OrbHideOnFullscreen) fullscreenPoll.Start();
                DisplayChanged();
            }
            UpdateVisibility();
        }

        private void RefreshPlacement(bool retry)
        {
            RestorePlacement(retry);
            if (!IsTaskbarMode && !pressed) SyncPointer();
        }

        private void SyncTaskbar(bool forceRender)
        {
            TaskbarSlot slot = TaskbarAnchor.Resolve(TaskbarWidthDip);
            taskbarAvailable = slot.Available;
            taskbarTrayHwnd = slot.TrayHwnd;
            bool wasVisible = visualVisible;
            UpdateVisibility();
            if (!visualVisible || !slot.Available) return;

            bool sizeChanged = slot.Dpi != dpi || slot.HeightDip != taskbarHeightDip || slot.Bounds.Size != fullBounds.Size;
            bool moved = slot.Bounds.Location != fullBounds.Location;
            dpi = slot.Dpi;
            taskbarHeightDip = slot.HeightDip;
            fullBounds = slot.Bounds;
            dock = "taskbar";
            layoutCapsule = true;
            if (!wasVisible || moved || sizeChanged)
            {
                mouseInside = HitBounds().Contains(Cursor.Position);
                UpdatePointerTargets();
                SetAnimation();
            }
            // The shell can hide or move the HWND independently of WinForms' Visible flag.
            bool hidden = wasVisible && (!Visible || !IsHandleCreated ||
                !TaskbarAnchor.IsWindowVisible(Handle) || TaskbarAnchor.IsIconic(Handle));
            int pad = DesktopUi.Scale(TaskbarPadDip, dpi);
            bool displaced = wasVisible && !hidden && !moved && !sizeChanged &&
                !TaskbarAnchor.MatchesBounds(Handle, Rectangle.Inflate(fullBounds, pad, pad));
            bool rebuild = failedPresents >= 3 && !pressed && DateTime.UtcNow >= nextHandleRetry;
            bool retrying = failedPresents != 0;
            if (rebuild)
            {
                nextHandleRetry = DateTime.UtcNow.AddMinutes(1);
                UnhookTaskbarEvents();
                RecreateHandle();
            }
            if (forceRender || !wasVisible || sizeChanged || hidden || displaced || retrying) RenderFrame();
            else if (moved)
                surface.MoveOnly(Handle, new Point(fullBounds.X - pad, fullBounds.Y - pad));
            if (!Visible) Show();
            if (hidden || rebuild)
                TaskbarAnchor.ShowWindow(Handle, 4 /* SW_SHOWNOACTIVATE */);
            if (hidden || displaced || retrying || failedPresents != 0)
            {
                string reason = rebuild ? "连续绘制失败，重建窗口" : retrying || failedPresents != 0 ? "窗口绘制失败" :
                    hidden ? "检测到窗口隐藏或最小化" : "窗口位置或尺寸异常";
                LogTaskbarRepair(reason, pad);
            }
            if (taskbarTrayHwnd != IntPtr.Zero)
                TaskbarAnchor.EnsureAbove(Handle, taskbarTrayHwnd);
            UpdateTaskbarHooks();
        }

        private void LogTaskbarRepair(string reason, int pad)
        {
            DateTime now = DateTime.UtcNow;
            if (now < nextRepairLog) return;
            nextRepairLog = now.AddMinutes(1);
            bool restored = failedPresents == 0 && TaskbarAnchor.IsWindowVisible(Handle) &&
                !TaskbarAnchor.IsIconic(Handle) && TaskbarAnchor.MatchesBounds(Handle, Rectangle.Inflate(fullBounds, pad, pad));
            log("warning", "任务栏胶囊异常", reason + (restored ? "，已恢复。" : "，等待重试。"));
        }

        internal void EnsureAboveTaskbar(bool deferFollowUp = false)
        {
            if (disposing || !IsTaskbarMode || !visualVisible || !IsHandleCreated) return;
            if (taskbarTrayHwnd != IntPtr.Zero)
                TaskbarAnchor.EnsureAbove(Handle, taskbarTrayHwnd);
            if (deferFollowUp)
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (!disposing && IsTaskbarMode && visualVisible && IsHandleCreated && taskbarTrayHwnd != IntPtr.Zero)
                            TaskbarAnchor.EnsureAbove(Handle, taskbarTrayHwnd);
                    }));
                }
                catch (InvalidOperationException) { }
            }
        }

        private void OnTaskbarWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (disposing || !IsTaskbarMode || !visualVisible || !IsHandleCreated) return;
            if (taskbarTrayHwnd != IntPtr.Zero)
                TaskbarAnchor.EnsureAbove(Handle, taskbarTrayHwnd);
        }

        private void UpdateTaskbarHooks()
        {
            if (disposing || !IsTaskbarMode || !visualVisible || !IsHandleCreated || taskbarTrayHwnd == IntPtr.Zero)
            {
                UnhookTaskbarEvents();
                return;
            }
            uint pid = TaskbarAnchor.GetProcessId(taskbarTrayHwnd);
            if (pid == 0)
            {
                UnhookTaskbarEvents();
                return;
            }
            if (fgEventHook != IntPtr.Zero && hookedTrayPid == pid && hookedTrayHwnd == taskbarTrayHwnd) return;
            UnhookTaskbarEvents();
            TaskbarAnchor.ExcludeFromPeek(Handle, true);
            if (taskbarEventCallback == null) taskbarEventCallback = OnTaskbarWinEvent;
            fgEventHook = TaskbarAnchor.HookProcessEvents(0x0003 /* EVENT_SYSTEM_FOREGROUND */, 0x0003, pid, taskbarEventCallback);
            capEventHook = TaskbarAnchor.HookProcessEvents(0x0008 /* EVENT_SYSTEM_CAPTURESTART */, 0x0009 /* EVENT_SYSTEM_CAPTUREEND */, pid, taskbarEventCallback);
            hookedTrayHwnd = taskbarTrayHwnd;
            hookedTrayPid = pid;
        }

        private void UnhookTaskbarEvents()
        {
            if (fgEventHook != IntPtr.Zero) { TaskbarAnchor.UnhookEvents(fgEventHook); fgEventHook = IntPtr.Zero; }
            if (capEventHook != IntPtr.Zero) { TaskbarAnchor.UnhookEvents(capEventHook); capEventHook = IntPtr.Zero; }
            hookedTrayHwnd = IntPtr.Zero;
            hookedTrayPid = 0;
        }

        private void RestorePlacement(bool restartRetries)
        {
            if (IsTaskbarMode)
            {
                fullscreenPoll.Stop();
                loginRetry.Stop();
                foldDelay.Stop();
                folded.Snap(0);
                placementPending = false;
                dock = "taskbar";
                layoutCapsule = true;
                dark = DesktopUi.IsTaskbarDark(config);
                SyncTaskbar(true);
                if (locked) taskbarWatch.Stop();
                else taskbarWatch.Start();
                return;
            }
            taskbarWatch.Stop();
            UnhookTaskbarEvents();
            if (IsHandleCreated) TaskbarAnchor.ExcludeFromPeek(Handle, false);
            if (pressed)
            {
                placementPending = true;
                return;
            }
            placementPending = false;
            if (restartRetries)
            {
                loginRetry.Stop();
                retryIndex = 0;
            }
            bool missing;
            Screen target = DisplayAnchor.RestoreScreen(config, out missing);
            Rectangle area = target.WorkingArea;
            bool invalidArea = area.Width <= 0 || area.Height <= 0;
            if (invalidArea)
            {
                target = Screen.PrimaryScreen;
                area = target.WorkingArea;
                if (area.Width <= 0 || area.Height <= 0) area = target.Bounds;
            }
            if ((missing || invalidArea) && !loginRetry.Enabled && retryIndex < LoginRetryIntervals.Length)
            {
                loginRetry.Interval = LoginRetryIntervals[retryIndex++];
                loginRetry.Start();
            }
            else if (!missing && !invalidArea) loginRetry.Stop();

            workArea = area;
            dpi = DesktopUi.DpiAt(new Point(target.Bounds.Left + target.Bounds.Width / 2, target.Bounds.Top + target.Bounds.Height / 2));
            layoutCapsule = config.OrbShape == "capsule";
            fullBounds = DisplayAnchor.Resolve(config, workArea, FullSize(layoutCapsule, dpi), dpi, missing);
            string oldDock = dock;
            dock = config.OrbHasAnchor ? config.OrbDockEdge : DisplayAnchor.HasPosition(config) ? SnapToEdge() : "none";
            if (dock != oldDock)
            {
                foldDelay.Stop();
                folded.Snap(0);
            }
            mouseInside = HitBounds().Contains(Cursor.Position);
        }

        private static Size FullSize(bool capsule, int scale)
        {
            return new Size(DesktopUi.Scale(capsule ? 126 : 62, scale), DesktopUi.Scale(capsule ? 38 : 62, scale));
        }

        private string SnapToEdge()
        {
            int left = fullBounds.Left - workArea.Left;
            int right = workArea.Right - fullBounds.Right;
            int top = fullBounds.Top - workArea.Top;
            int nearest = Math.Min(top, Math.Min(left, right));
            if (nearest > DesktopUi.Scale(16, dpi)) return "none";
            if (nearest == top) { fullBounds.Y = workArea.Top; return "top"; }
            if (nearest == left) { fullBounds.X = workArea.Left; return "left"; }
            fullBounds.X = workArea.Left + Math.Max(0, workArea.Width - fullBounds.Width);
            return "right";
        }

        private static Rectangle ShiftedBounds(Rectangle full, string edge, int dpi, double amount)
        {
            if (edge == "top") full.Y -= (int)Math.Round((full.Height - DesktopUi.Scale(6, dpi)) * amount);
            if (edge == "left") full.X -= (int)Math.Round((full.Width - DesktopUi.Scale(6, dpi)) * amount);
            if (edge == "right") full.X += (int)Math.Round((full.Width - DesktopUi.Scale(6, dpi)) * amount);
            return full;
        }

        private Rectangle HitBounds()
        {
            Rectangle hit = ShiftedBounds(fullBounds, dock, dpi, folded.Value);
            return dock == "none" || IsTaskbarMode ? hit : Rectangle.Intersect(hit, workArea);
        }

        protected override void OnMouseEnter(EventArgs args)
        {
            base.OnMouseEnter(args);
            UpdateHover();
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            base.OnMouseLeave(args);
            if (pressed) return;
            mouseInside = false;
            SyncPointer();
        }

        private void UpdateHover()
        {
            if (pressed) return;
            bool inside = HitBounds().Contains(Cursor.Position);
            if (inside == mouseInside) return;
            mouseInside = inside;
            SyncPointer();
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if (args.Button != MouseButtons.Left || !HitBounds().Contains(Cursor.Position)) return;
            pressed = true;
            if (IsTaskbarMode)
            {
                Capture = true;
                if (!Capture) { CancelGesture(); return; }
                mouseInside = true;
                SyncPointer();
                return;
            }
            downAt = Cursor.Position;
            dragOrigin = fullBounds.Location;
            gripDpi = dpi;
            Capture = true;
            if (!Capture) { CancelGesture(); return; }
            gesturePoll.Start();
            // Prepare the full expanded snapshot before the pointer crosses the drag threshold.
            folded.Snap(0);
            mouseInside = true;
            SyncPointer();
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            if (!pressed) { UpdateHover(); return; }
            UpdateDrag();
        }

        private void UpdateDrag()
        {
            if (IsTaskbarMode) return;
            if (GetAsyncKeyState((int)Keys.Escape) < 0) { CancelGesture(); return; }
            if ((Control.MouseButtons & MouseButtons.Left) == 0) { FinishGesture(false); return; }
            if (config.OrbLockPosition && !dragged) return;

            Point pointer = Cursor.Position;
            int dx = pointer.X - downAt.X, dy = pointer.Y - downAt.Y;
            if (!dragged)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < DesktopUi.Scale(5, gripDpi)) return;
                dragged = true;
                dock = "none";
                StopAnimation();
            }

            MoveDrag(pointer);
        }

        private void MoveDrag(Point pointer)
        {
            Screen screen = Screen.FromPoint(pointer);
            Rectangle area = screen.WorkingArea;
            if (area.Width <= 0 || area.Height <= 0) return;
            int nextDpi = DesktopUi.DpiAt(pointer);
            Size size = FullSize(layoutCapsule, nextDpi);
            double gripScale = nextDpi / (double)gripDpi;
            int x = pointer.X - (int)Math.Round((downAt.X - dragOrigin.X) * gripScale);
            int y = pointer.Y - (int)Math.Round((downAt.Y - dragOrigin.Y) * gripScale);
            Point next = new Point(Math.Max(area.Left, Math.Min(x, area.Left + Math.Max(0, area.Width - size.Width))),
                Math.Max(area.Top, Math.Min(y, area.Top + Math.Max(0, area.Height - size.Height))));
            bool changedDpi = dpi != nextDpi;
            bool moved = next != fullBounds.Location;
            workArea = area;
            dpi = nextDpi;
            fullBounds = new Rectangle(next, size);
            if (changedDpi) RenderFrame();
            else if (moved)
            {
                int pad = DesktopUi.Scale(ShadowPadDip, dpi);
                surface.MoveOnly(Handle, new Point(next.X - pad, next.Y - pad));
            }
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            base.OnMouseUp(args);
            if (args.Button == MouseButtons.Right) { openMenu(Cursor.Position); return; }
            if (args.Button != MouseButtons.Left || !pressed) return;
            if (GetAsyncKeyState((int)Keys.Escape) < 0) { CancelGesture(); return; }
            FinishGesture(true);
        }

        private void FinishGesture(bool allowClick)
        {
            bool wasDragged = EndGesture();
            if (IsTaskbarMode)
            {
                if (allowClick && HitBounds().Contains(Cursor.Position)) openDetail(fullBounds, "taskbar");
            }
            else if (wasDragged)
            {
                dock = SnapToEdge();
                mouseInside = HitBounds().Contains(Cursor.Position);
                Screen screen = Screen.FromPoint(ScreenAnchor);
                var anchor = new DisplayAnchor(fullBounds, workArea, dock, DisplayAnchor.MonitorPath(screen.DeviceName));
                if (savePosition(anchor)) return; // Apply receives the committed anchor.
                RestorePlacement(true);
            }
            else
            {
                bool clicked = allowClick && HitBounds().Contains(Cursor.Position);
                if (placementPending) RestorePlacement(true);
                if (clicked) openDetail(fullBounds, DockSide);
            }
            mouseInside = HitBounds().Contains(Cursor.Position);
            SyncPointer();
        }

        private bool EndGesture()
        {
            bool wasDragged = dragged;
            pressed = dragged = false;
            gesturePoll.Stop();
            if (Capture) Capture = false;
            return wasDragged;
        }

        private void CancelGesture()
        {
            bool moved = EndGesture();
            if (moved || placementPending) RestorePlacement(true);
            mouseInside = HitBounds().Contains(Cursor.Position);
            SyncPointer();
        }

        protected override void OnMouseCaptureChanged(EventArgs args)
        {
            base.OnMouseCaptureChanged(args);
            if (disposing || Capture || !pressed) return;
            if ((Control.MouseButtons & MouseButtons.Left) == 0 && GetAsyncKeyState((int)Keys.Escape) >= 0)
                FinishGesture(false);
            else CancelGesture();
        }

        private void UpdatePointerTargets()
        {
            double duration = config.ReducedMotion || !visualVisible ? 0 : 1;
            bool open = IsTaskbarMode || mouseInside || pressed || pinnedOpen || !config.OrbAutoHideEdge || dock == "none";
            hover.To(mouseInside || pinnedOpen ? 1 : 0, 0.135 * duration);
            press.To(pressed ? 1 : 0, 0.11 * duration);
            if (open)
            {
                foldDelay.Stop();
                folded.To(0, 0.185 * duration);
            }
            else if (config.ReducedMotion && folded.Running) folded.Snap(folded.Target);
            ArmFold();
        }

        private void SyncPointer()
        {
            if (dragged || disposing) return;
            UpdatePointerTargets();
            Render();
            SetAnimation();
        }

        private void ArmFold()
        {
            if (IsTaskbarMode || !visualVisible || !config.OrbAutoHideEdge || dock == "none" || mouseInside || pressed ||
                pinnedOpen || folded.Target == 1 || foldDelay.Enabled) return;
            if (config.OrbAutoHideDelayMs == 0) folded.To(1, config.ReducedMotion ? 0 : 0.185);
            else
            {
                foldDelay.Interval = Math.Max(1, config.OrbAutoHideDelayMs);
                foldDelay.Start();
            }
        }

        private void Slide(double destination)
        {
            if (IsTaskbarMode) return;
            if (destination > 0 && (dock == "none" || pinnedOpen || !config.OrbAutoHideEdge)) return;
            folded.To(destination, config.ReducedMotion ? 0 : 0.185);
            Render();
            SetAnimation();
        }

        private void UpdateVisibility()
        {
            bool show = !locked && (!IsTaskbarMode || taskbarAvailable) && (!config.OrbHideOnFullscreen || !FullscreenActive());
            if (show == visualVisible) return;
            visualVisible = show;
            if (!show)
            {
                foldDelay.Stop();
                StopAnimation();
                if (pressed) CancelGesture();
                UnhookTaskbarEvents();
                Hide();
                digits.Set(latencyValue, true);
                status.Set(config, dark, level, true);
                barRatio.Snap(barRatio.Target);
                arcSweep.Snap(arcSweep.Target);
                valueInk.SnapToTarget();
                return;
            }
            // SyncTaskbar must set the slot and DPI before presenting the first frame.
            if (IsTaskbarMode) return;
            Render();
            Show();
            mouseInside = HitBounds().Contains(Cursor.Position);
            SyncPointer();
        }

        private static bool FullscreenActive()
        {
            int state;
            return SHQueryUserNotificationState(out state) == 0 && (state == 2 || state == 3 || state == 4);
        }

        private void StopAnimation()
        {
            animation.Stop();
            precision.SetActive(false);
        }

        private void SetAnimation()
        {
            bool transition = folded.Running || hover.Running || press.Running || status.Running || digits.Running ||
                barRatio.Running || arcSweep.Running || valueInk.Running || (!probing && fx.Boost > 0.005f);
            bool ambient = folded.Value < 1 && (config.Theme != "minimal" || probing);
            if (!visualVisible || dragged || config.ReducedMotion || (!transition && !ambient))
            {
                StopAnimation();
                return;
            }
            int interval = transition ? 15 : (mouseInside || pinnedOpen ? 16 : 27);
            precision.SetActive(transition);
            if (animation.Interval != interval) animation.Interval = interval;
            if (!animation.Enabled)
            {
                frame.Reset();
                animation.Start();
            }
        }

        private void PaintTick(object sender, EventArgs args)
        {
            if (!visualVisible || dragged || config.ReducedMotion) { StopAnimation(); return; }
            double dt = frame.Tick();
            folded.Advance(dt);
            hover.Advance(dt);
            press.Advance(dt);
            barRatio.Advance(dt);
            arcSweep.Advance(dt);
            valueInk.Advance(dt);
            status.Advance(dt);
            digits.Advance(dt);
            fx.Advance(dt, probing);
            RenderFrame();
            SetAnimation();
        }

        private void Render()
        {
            if (visualVisible && !dragged && !disposing) RenderFrame();
        }

        private void RenderFrame()
        {
            int pad = DesktopUi.Scale(IsTaskbarMode ? TaskbarPadDip : ShadowPadDip, dpi);
            Rectangle body = ShiftedBounds(fullBounds, dock, dpi, folded.Value);
            Point window = new Point(body.X - pad, body.Y - pad);
            Size size = new Size(fullBounds.Width + pad * 2, fullBounds.Height + pad * 2);
            bool clipToWorkArea = dock != "none" && !IsTaskbarMode;
            Rectangle clip = clipToWorkArea ? workArea : new Rectangle(Point.Empty, size);
            if (clipToWorkArea) clip.Offset(-window.X, -window.Y);
            surface.Ensure(size);
            DrawFrame(surface.Bitmap, new Rectangle(pad, pad, fullBounds.Width, fullBounds.Height), clip, dpi,
                config, dark, layoutCapsule, dock, taskbarHeightDip, folded.Value, hover.Value, press.Value, probing, level,
                status, (float)barRatio.Value, (float)arcSweep.Value, valueInk.Value, latencyValue, fx, snow, digits,
                IsTaskbarMode ? taskbarLatencyFont : latencyFont, unitFont, tight);
            presenting = true;
            try
            {
                bool submitted = surface.Present(Handle, window, (byte)Math.Round(config.OrbOpacity * 255));
                failedPresents = submitted || !IsTaskbarMode ? 0 : Math.Min(3, failedPresents + 1);
            }
            finally { presenting = false; }
        }

        private static int SpeedTier(int? latency, int slowMs)
        {
            return !latency.HasValue ? 0 : latency.Value <= slowMs * 0.13 ? 3 :
                latency.Value <= slowMs * 0.34 ? 2 : latency.Value <= slowMs * 0.68 ? 1 : 0;
        }

        private static void DrawFrame(Bitmap bitmap, Rectangle body, Rectangle clip, int dpi, AppConfig config, bool dark,
            bool capsule, string dock, int taskbarHeightDip, double folded, double hover, double press, bool probing, string level,
            BarFxNative.StatusMotion statusMotion, float curBarRatio, float curArcSweep, Color curValueColor,
            int? latency, BarFxNative fx, BarFxNative.SnowField snow, Odometer digits, Font latencyFont, Font unitFont,
            StringFormat format)
        {
            Color tone = statusMotion.ToneColor;
            ThemePalette pigment = statusMotion.Pigment;
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                g.SetClip(Rectangle.Intersect(new Rectangle(Point.Empty, bitmap.Size), clip));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float scale = dpi / 96f;
                if (folded < 0.999)
                {
                    g.TranslateTransform(body.X, body.Y);
                    g.ScaleTransform(scale, scale);
                    DrawBody(g, config, dark, capsule, dock == "taskbar" ? taskbarHeightDip : 0,
                        (float)hover, (float)press, probing, level, tone, pigment, statusMotion,
                        curBarRatio, curArcSweep, curValueColor, latency, scale, fx, snow, digits, latencyFont, unitFont, format);
                    g.ResetTransform();
                }
                if (folded > 0.84)
                {
                    Rectangle visible = Rectangle.Intersect(body, clip);
                    if (visible.Width <= 0 || visible.Height <= 0) return;
                    float alpha = (float)Math.Min(1, (folded - 0.84) / 0.16);
                    RectangleF tab;
                    if (dock == "top")
                    {
                        float w = Math.Min(visible.Width, 42f * scale);
                        tab = new RectangleF(visible.Left + (visible.Width - w) / 2, visible.Top, w, Math.Min(visible.Height, 5f * scale));
                    }
                    else
                    {
                        float h = Math.Min(visible.Height, 42f * scale), w = Math.Min(visible.Width, 5f * scale);
                        tab = new RectangleF(dock == "left" ? visible.Left : visible.Right - w,
                            visible.Top + (visible.Height - h) / 2, w, h);
                    }
                    using (GraphicsPath path = DesktopUi.Round(tab, 3 * scale))
                    using (var ink = new SolidBrush(DesktopUi.WithAlpha(tone, (int)(255 * alpha))))
                    using (var halo = new Pen(DesktopUi.WithAlpha(tone, (int)(70 * alpha)), 2 * scale))
                    {
                        g.DrawPath(halo, path);
                        g.FillPath(ink, path);
                    }
                }
            }
        }

        private static void DrawBody(Graphics g, AppConfig config, bool dark, bool capsule, int taskbarHeightDip, float hover, float press, bool probing,
            string level, Color tone, ThemePalette p, BarFxNative.StatusMotion statusMotion, float curBarRatio, float curArcSweep,
            Color valueColor, int? latency, float scale, BarFxNative fx, BarFxNative.SnowField snow,
            Odometer digits, Font valueFont, Font unitFont, StringFormat format)
        {
            bool taskbar = taskbarHeightDip > 0;
            int w = taskbar ? TaskbarWidthDip : capsule ? 126 : 62;
            int h = taskbar ? taskbarHeightDip : capsule ? 38 : 62;
            float cy = h * 0.5f;
            float inset = taskbar ? 0.5f / scale : 0.5f;
            var rect = new RectangleF(inset, inset, w - 2 * inset, h - 2 * inset);
            float radius = cy - inset;
            if (!taskbar) DesktopUi.DrawSoftShadow(g, rect, radius, 5, 6.5f, 2.2f, (int)(88 + 32 * hover));
            int bodyAlpha = taskbar ? (dark ? 218 : 232) : (dark ? 246 : 250);
            DesktopUi.DrawGlassShell(g, rect, radius, config, dark, bodyAlpha, hover, tone, taskbar ? 1f / scale : 0f);
            fx.DrawBackdrop(g, rect, radius, config, dark, level, 0.67f + 0.38f * hover, config.ReducedMotion, scale, snow, p, statusMotion);
            if (press > 0.01f)
            {
                using (GraphicsPath shell = DesktopUi.Round(rect, radius))
                using (var veil = new SolidBrush(DesktopUi.WithAlpha(tone, (int)(25 * press))))
                    g.FillPath(veil, shell);
            }
            int speed = SpeedTier(latency, config.SlowLatencyMs);
            double t = config.ReducedMotion ? 0 : fx.Time;
            double pulse = !config.ReducedMotion && probing ? 0.5 + 0.5 * Math.Sin(t * 5.2) : 0.25;
            if (capsule)
            {
                float dotX = taskbar ? 13f : 16f;
                float dotR = taskbar ? 3.5f : 4f;
                float shineSize = taskbar ? 2.2f : 2.5f;
                for (int i = 3; i >= 1; i--)
                {
                    float r = taskbar ? (3.5f + i * 1.5f) : (4.2f + i * 2f);
                    using (var glow = new SolidBrush(DesktopUi.WithAlpha(tone, (int)((32 + 32 * pulse) * (4 - i) / 3))))
                        g.FillEllipse(glow, dotX - r, cy - r, r * 2, r * 2);
                }
                using (var core = new SolidBrush(tone)) g.FillEllipse(core, dotX - dotR, cy - dotR, dotR * 2, dotR * 2);
                using (var shine = new SolidBrush(Color.FromArgb(143, Color.White)))
                    g.FillEllipse(shine, dotX - dotR * 0.5f, cy - dotR * 0.82f, shineSize, shineSize);
                if (!taskbar)
                    fx.DrawBar(g, new RectangleF(94, cy - 1.8f, 22, 3.6f), curBarRatio, level, config, dark, true, true, scale, null, p, statusMotion);
            }
            else
            {
                float start = !config.ReducedMotion && probing ? (float)(t * 160 % 360) : -90f;
                BarFxNative.DrawRing(g, RectangleF.Inflate(rect, -3.5f, -3.5f), curArcSweep, start, p, tone);
            }

            float uAlpha = Math.Max(0f, Math.Min(1f, digits.UnitAlpha));
            float unitWidth = g.MeasureString("ms", unitFont, 100, format).Width;
            RectangleF number;
            PointF unitPos;
            if (taskbar)
            {
                float contentLeft = 19.5f;
                float contentRight = w - 7.5f;
                float unitGap = 2f;
                float digitsW = digits.Width(g, valueFont, format);
                float unitSpan = (unitGap + unitWidth) * uAlpha;
                float groupW = digitsW + unitSpan;
                float groupLeft = Math.Max(contentLeft, contentLeft + (contentRight - contentLeft - groupW) * 0.5f);
                float textRight = Math.Min(contentRight - unitSpan, groupLeft + digitsW);
                number = new RectangleF(contentLeft, cy - 10.5f, Math.Max(10f, textRight - contentLeft), 21f);
                unitPos = new PointF(textRight + unitGap, cy - 3.5f);
            }
            else
            {
                float anchoredRight = capsule ? 72f : 48f;
                float centeredRight = (w + digits.Width(g, valueFont, format)) * 0.5f;
                float textRight = centeredRight + (anchoredRight - centeredRight) * uAlpha;
                float textLeft = capsule ? 24f : 3f;
                number = new RectangleF(textLeft, capsule ? cy - 11f : 15f, Math.Max(10f, textRight - textLeft), 23f);
                unitPos = new PointF(capsule ? textRight + 3f : (w - unitWidth) * 0.5f, capsule ? cy - 3f : 36f);
            }
            if (config.Theme != "minimal" && speed >= 2 && level == "healthy")
            {
                float intensity = (float)(0.52 + 0.19 * Math.Sin(t * (speed == 3 ? 4.65 : 2.4)) + pulse * 0.22);
                Color glowColor = DesktopUi.WithAlpha(p.Glow, (int)((dark ? 32 : 18) * intensity));
                digits.Draw(g, valueFont, glowColor, new RectangleF(number.X, number.Y + 1f, number.Width + 0.65f, number.Height), format);
            }
            digits.Draw(g, valueFont, valueColor, number, format);
            if (uAlpha > 0.02f)
            {
                using (var unit = new SolidBrush(DesktopUi.WithAlpha(p.Muted, (int)Math.Round(p.Muted.A * uAlpha))))
                    g.DrawString("ms", unitFont, unit, unitPos, format);
            }
        }

        internal static Bitmap RenderPreview(AppConfig cfg, string level, int? ms, bool hovered, bool foldedTab, int dpi)
        {
            bool taskbar = cfg.OrbPlacement == "taskbar";
            bool capsule = taskbar || cfg.OrbShape == "capsule";
            if (taskbar) foldedTab = false;
            Size size = taskbar ? new Size(DesktopUi.Scale(TaskbarWidthDip, dpi), DesktopUi.Scale(TaskbarDefaultHeightDip, dpi)) : FullSize(capsule, dpi);
            int pad = DesktopUi.Scale(taskbar ? TaskbarPadDip : ShadowPadDip, dpi);
            var bmp = new Bitmap(size.Width + pad * 2, size.Height + pad * 2, PixelFormat.Format32bppPArgb);
            using (var fx = new BarFxNative())
            using (var valueFont = new Font("Segoe UI", taskbar ? 13f : 14f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var unitFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                var digits = new Odometer();
                digits.Set(ms, true);
                fx.Advance(0.5, false);
                var body = new Rectangle(new Point(pad, pad), size);
                var clip = new Rectangle(Point.Empty, bmp.Size);
                if (foldedTab) clip.Width = pad + DesktopUi.Scale(6, dpi);
                bool dark = taskbar ? DesktopUi.IsTaskbarDark(cfg) : DesktopUi.IsDark(cfg);
                var sm = new BarFxNative.StatusMotion();
                sm.Set(cfg, dark, level, true);
                ThemePalette pal = BarFxNative.Palette(cfg.Theme, cfg.Accent, dark, level);
                int speed = SpeedTier(ms, cfg.SlowLatencyMs);
                Color text = BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631);
                Color valColor = DesktopUi.Blend(text, speed >= 3 ? pal.Hot : speed >= 1 ? pal.Ink : pal.Muted, speed >= 2 ? 0.74 : 0.52);
                float br = level == "error" ? 0.26f : !ms.HasValue ? 0f : 1f - 0.72f * Math.Min(1f, ms.Value / (float)Math.Max(1, cfg.SlowLatencyMs));
                float sw = level == "error" ? 110f : level == "warning" ? 235f : level == "healthy" ? 335f : 160f;
                DrawFrame(bmp, body, clip, dpi, cfg, dark, capsule, taskbar ? "taskbar" : foldedTab ? "right" : "none", TaskbarDefaultHeightDip,
                    foldedTab ? 1 : 0, hovered ? 1 : 0, 0, false, level, sm, br, sw, valColor, ms,
                    fx, new BarFxNative.SnowField(), digits, valueFont, unitFont, format);
            }
            return bmp;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !this.disposing)
            {
                this.disposing = true;
                UnhookTaskbarEvents();
                precision.Dispose();
                animation.Dispose();
                foldDelay.Dispose();
                fullscreenPoll.Dispose();
                taskbarWatch.Dispose();
                displayDebounce.Dispose();
                loginRetry.Dispose();
                gesturePoll.Dispose();
                surface.Dispose();
                fx.Dispose();
                latencyFont.Dispose();
                taskbarLatencyFont.Dispose();
                unitFont.Dispose();
                tight.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);
    }

}
