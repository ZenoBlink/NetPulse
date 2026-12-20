using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace NetPulse
{
    internal sealed class WebPanelForm : Form
    {
        private const string HostName = "netpulse.local";
        private const string Address = "https://netpulse.local/index.html";
        private static readonly string[] RequiredAssets =
        {
            "index.html", "styles.css", "tokens.css", "bar-themes.css", "animations.css",
            "barFxMaterials.js", "barFx.js", "icons.js", "app.js"
        };
        private const string RuntimeDownload = "https://developer.microsoft.com/microsoft-edge/webview2/";
        private readonly string uiDir, userDataDir;
        private readonly Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        private readonly Timer idle = new Timer { Interval = 600000 };
        private readonly Action<WebPanelForm, string, Dictionary<string, object>> onMessage;
        private readonly Action<WebPanelForm> onDispose;
        private WebView2 web;
        private bool creating, ready, switching, closing;
        private int suspendEpoch;
        private Point anchor;
        private AppConfig config;
        private string pendingTab;

        internal WebPanelForm(string uiDir, string userDataDir, Action<WebPanelForm, string, Dictionary<string, object>> message,
            Action<WebPanelForm> disposed)
        {
            this.uiDir = uiDir;
            this.userDataDir = userDataDir;
            onMessage = message;
            onDispose = disposed;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            ShowInTaskbar = true;
            MinimizeBox = true;
            MaximizeBox = true;
            TopMost = false;
            DoubleBuffered = true;
            Text = "NetPulse";
            Icon = appIcon;

            idle.Tick += delegate { Dispose(); };
        }

        internal string Mode { get { return "settings"; } }
        internal bool Ready { get { return ready && !IsDisposed; } }
        internal Point PlacementAnchor { get { return anchor; } }

        internal void Open(Point placement, AppConfig settings, string initialTab = null)
        {
            if (IsDisposed) return;
            switching = true;
            suspendEpoch++;
            idle.Stop();
            if (!string.IsNullOrEmpty(initialTab)) pendingTab = initialTab;
            try
            {
                bool resize = !Visible;
                anchor = placement;
                ApplyAppearance(settings);
                if (resize || Bounds.Width < 200) Place();

                ResumeWebViewIfNeeded();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                if (!Visible) Show();
                // A hidden process launch can leave the HWND hidden after WinForms reports Visible.
                if (Visible && !IsWindowVisible(Handle))
                    ShowWindow(Handle, 5 /* SW_SHOW */);
                if (ready)
                {
                    Post(new { type = "visibility", visible = true });
                    if (!string.IsNullOrEmpty(pendingTab))
                    {
                        Post(new { type = "openTab", tab = pendingTab });
                        pendingTab = null;
                    }
                }
                BringToFrontCleanly();
                if (IsHandleCreated && !IsDisposed && !closing)
                    BeginInvoke(new Action(BringToFrontCleanly));
            }
            finally { switching = false; }
            if (web == null && !creating) Initialize();
        }

        private void Place()
        {
            Rectangle area = Screen.FromPoint(anchor).WorkingArea;
            int dpi = DesktopUi.DpiAt(anchor);
            int gap = DesktopUi.Scale(8, dpi);
            area.Inflate(-gap, -gap);
            MinimumSize = new Size(Math.Min(area.Width, DesktopUi.Scale(660, dpi)), Math.Min(area.Height, DesktopUi.Scale(500, dpi)));
            int width = DesktopUi.Scale(760, dpi);
            int height = DesktopUi.Scale(600, dpi);
            Bounds = DesktopUi.Clamp(new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2,
                width, height), area);
        }

        internal void DisplayChanged()
        {
            if (Visible) Place();
        }

        internal void ApplyAppearance(AppConfig settings)
        {
            config = settings;
            bool dark = DesktopUi.IsDark(config);
            Color page = PageColor(config, dark);
            BackColor = page;
            if (web != null) web.DefaultBackgroundColor = page;
            ApplyTitleBarTheme(dark);
            if (!ready && Visible) Invalidate();
        }

        private void ApplyTitleBarTheme(bool dark)
        {
            if (!IsHandleCreated) return;
            int useDark = dark ? 1 : 0;
            if (DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            ApplyTitleBarTheme(config != null ? DesktopUi.IsDark(config) : DesktopUi.SystemUsesDark());
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            if (ready || (web != null && web.Visible)) return;
            bool dark = config != null ? DesktopUi.IsDark(config) : DesktopUi.SystemUsesDark();
            Color ink = BarFxNative.Rgb(dark ? 0xb7c4d8 : 0x526174);
            using (var font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular))
            using (var brush = new SolidBrush(ink))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                args.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                args.Graphics.DrawString("正在载入设置…", font, brush, ClientRectangle, fmt);
            }
        }

        private static Color PageColor(AppConfig settings, bool dark)
        {
            Color page = BarFxNative.Rgb(dark ? 0x151920 : 0xf5f7fa);
            ThemePalette p = BarFxNative.Palette(settings.Theme, settings.Accent, dark);
            return DesktopUi.Blend(page, p.Bed, settings.Theme == "minimal" ? 0 : 0.34);
        }

        private string BootstrapScript()
        {
            AppConfig cfg = config ?? new AppConfig();
            string theme = cfg.Theme == "minimal" || cfg.Theme == "liquid" || cfg.Theme == "cyber" || cfg.Theme == "snow" ? cfg.Theme : "aurora";
            string accent = cfg.Accent == "emerald" || cfg.Accent == "amber" || cfg.Accent == "violet" || cfg.Accent == "cyan" || cfg.Accent == "rose" ? cfg.Accent : "blue";
            string color = DesktopUi.IsDark(cfg) ? "dark" : "light";
            return "(function(){function apply(){var root=document.documentElement;if(!root)return false;" +
                "var d=root.dataset;d.theme=d.barTheme='" + theme + "';d.accent='" + accent +
                "';d.color=d.colorScheme='" + color + "';d.reduced='" + (cfg.ReducedMotion ? "true" : "false") +
                "';return true;}if(!apply()){var watch=new MutationObserver(function(){if(apply())watch.disconnect();});" +
                "watch.observe(document,{childList:true});}})();";
        }

        private void ResumeWebViewIfNeeded()
        {
            if (IsDisposed || closing || web == null) return;
            try
            {
                CoreWebView2 core = web.CoreWebView2;
                if (core != null && core.IsSuspended) core.Resume();
            }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        private void BringToFrontCleanly()
        {
            if (IsDisposed || closing || !Visible) return;
            if (WindowState == FormWindowState.Minimized)
            {
                ShowWindow(Handle, 9 /* SW_RESTORE */);
                WindowState = FormWindowState.Normal;
            }
            BringToFront();
            SetForegroundWindow(Handle);
            Activate();
            if (GetForegroundWindow() != Handle)
            {
                const uint flags = 0x0001 | 0x0002; // SWP_NOSIZE | SWP_NOMOVE
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, flags);
                SetWindowPos(Handle, new IntPtr(-2), 0, 0, 0, 0, flags);
                SetForegroundWindow(Handle);
                Activate();
            }
            if (web != null && ready) web.Focus();
        }

        private async void Initialize()
        {
            creating = true;
            try
            {
                foreach (string asset in RequiredAssets)
                    if (!File.Exists(Path.Combine(uiDir, asset))) throw new FileNotFoundException("缺少窗口资源。", asset);
                var options = new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-component-update --no-first-run --no-proxy-server");
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userDataDir, options);
                if (IsDisposed) return;
                var control = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, Visible = false };
                web = control;
                Controls.Add(control);
                GC.KeepAlive(control.Handle);
                await control.EnsureCoreWebView2Async(environment);
                if (IsDisposed) return;
                CoreWebView2 core = control.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsBuiltInErrorPageEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.SetVirtualHostNameToFolderMapping(HostName, uiDir, CoreWebView2HostResourceAccessKind.Allow);
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BootstrapScript());
                if (IsDisposed) return;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs args)
                {
                    string uri = args.Request.Uri;
                    if (!LocalAsset(uri) && !uri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                        args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                };
                core.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs args)
                {
                    args.Cancel = !string.Equals(args.Uri, Address, StringComparison.OrdinalIgnoreCase);
                };
                core.FrameNavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs args) { args.Cancel = true; };
                core.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs args) { args.Handled = true; };
                core.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs args)
                {
                    args.State = CoreWebView2PermissionState.Deny;
                };
                core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs args) { args.Cancel = true; };
                core.WebMessageReceived += Receive;
                core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs args)
                {
                    if (!args.IsSuccess && !IsDisposed) Fail("无法载入 NetPulse 设置窗口。", false);
                };
                core.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs args)
                {
                    if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    {
                        if (!IsDisposed && !closing && IsHandleCreated)
                            BeginInvoke(new Action(() => Fail("WebView2 已退出。请重新打开设置窗口。", false)));
                    }
                };
                control.BringToFront();
                control.Visible = true;
                core.Navigate(Address);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                Fail("设置窗口需要 Microsoft Edge WebView2 Runtime。要打开官方下载页吗？", true);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !(ex is OperationCanceledException))
                    Fail("无法启动 NetPulse 设置窗口。错误代码 " + ex.HResult.ToString("X8") + "。", false);
            }
            finally { creating = false; }
        }

        private static bool LocalAsset(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || uri.IdnHost != HostName ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0) return false;
            string asset = uri.AbsolutePath.Substring(1);
            return Array.IndexOf(RequiredAssets, asset) >= 0 || DesktopUi.SiteAssets.Contains(asset);
        }

        private void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (IsDisposed || !string.Equals(args.Source, Address, StringComparison.OrdinalIgnoreCase)) return;
            string json = args.WebMessageAsJson;
            if (json.Length > 32768) return;
            Dictionary<string, object> message;
            try { message = ConfigStore.Serializer().DeserializeObject(json) as Dictionary<string, object>; }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            object value;
            if (message == null || message.Count > 2 || !message.TryGetValue("type", out value)) return;
            string type = value as string;
            if (type == null || type.Length == 0 || type.Length > 32) return;
            message.TryGetValue("payload", out value);
            var payload = value as Dictionary<string, object>;
            if (value != null && payload == null) return;
            if (type == "ready")
            {
                ready = true;
                Post(new { type = "visibility", visible = Visible && WindowState != FormWindowState.Minimized });
                if (!string.IsNullOrEmpty(pendingTab))
                {
                    Post(new { type = "openTab", tab = pendingTab });
                    pendingTab = null;
                }
                if (Visible && web != null) web.Focus();
            }
            else if (type == "painted")
            {
                return;
            }
            if ((Visible || type == "ready" || type == "saveSettings") && IsHandleCreated && !IsDisposed && !closing)
            {
                var payloadCopy = payload ?? new Dictionary<string, object>();
                BeginInvoke(new Action(delegate
                {
                    if (!IsDisposed && !closing) onMessage(this, type, payloadCopy);
                }));
            }
        }

        internal void Post(object value)
        {
            if (!Ready || web == null || web.CoreWebView2 == null ||
                !string.Equals(web.CoreWebView2.Source, Address, StringComparison.OrdinalIgnoreCase)) return;
            try { web.CoreWebView2.PostWebMessageAsJson(ConfigStore.Serializer().Serialize(value)); }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        private void Fail(string reason, bool download)
        {
            if (IsDisposed || closing) return;
            bool wasShown = Visible;
            HidePanel();
            Dispose();
            if (!wasShown) return;
            DialogResult result = MessageBox.Show(reason, "NetPulse", download ? MessageBoxButtons.YesNo : MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            if (download && result == DialogResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(RuntimeDownload) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { MessageBox.Show(RuntimeDownload, "NetPulse"); }
            }
        }

        internal void HidePanel()
        {
            if (IsDisposed) return;
            int epoch = ++suspendEpoch;
            if (!Visible) return;
            Hide();
            idle.Stop();
            idle.Start();
            SuspendHiddenAsync(epoch);
        }

        private async void SuspendHiddenAsync(int epoch)
        {
            try
            {
                await Task.Delay(300);
                if (epoch != suspendEpoch || Visible || IsDisposed || closing || web == null || web.CoreWebView2 == null) return;
                CoreWebView2 core = web.CoreWebView2;
                await core.TrySuspendAsync();
                if ((epoch != suspendEpoch || Visible) && !IsDisposed && !closing && core.IsSuspended)
                    core.Resume();
            }
            catch (Exception)
            {
                // Suspension is optional. The idle timer still releases the hidden WebView.
            }
        }

        protected override void OnResize(EventArgs args)
        {
            base.OnResize(args);
            if (!switching && !closing && WindowState == FormWindowState.Minimized) HidePanel();
        }

        protected override void OnVisibleChanged(EventArgs args)
        {
            base.OnVisibleChanged(args);
            if (closing) return;
            if (Visible) ResumeWebViewIfNeeded();
            Post(new { type = "visibility", visible = Visible && WindowState != FormWindowState.Minimized });
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (!closing && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                HidePanel();
            }
            base.OnFormClosing(args);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closing)
            {
                closing = true;
                ready = false;
                suspendEpoch++;
                idle.Dispose();
                if (appIcon != null) appIcon.Dispose();
                if (web != null)
                {
                    web.Dispose();
                    web = null;
                }
                onDispose(this);
            }
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
