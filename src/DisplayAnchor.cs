using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NetPulse
{
    internal struct TaskbarSlot
    {
        internal bool Available;
        internal IntPtr TrayHwnd;
        internal Rectangle Bounds;
        internal int Dpi;
        internal int HeightDip;
    }

    internal static class TaskbarAnchor
    {
        internal static int RegisterTaskbarCreated()
        {
            return RegisterWindowMessage("TaskbarCreated");
        }

        internal static TaskbarSlot Resolve(int widthDip)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            Rect trayRc;
            if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out trayRc))
                return new TaskbarSlot();
            Rectangle trayRect = Rectangle.FromLTRB(trayRc.Left, trayRc.Top, trayRc.Right, trayRc.Bottom);
            if (trayRect.Width <= trayRect.Height || trayRect.Height < 24 ||
                !Screen.AllScreens.Any(s => s.Bounds.IntersectsWith(trayRect))) return new TaskbarSlot();

            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            Rect notifyRect;
            if (notify == IntPtr.Zero || !IsWindowVisible(notify) || !GetWindowRect(notify, out notifyRect))
                notifyRect = new Rect { Left = trayRect.Right - 1 };

            int dpi = DesktopUi.DpiAt(new Point(trayRect.Left + trayRect.Width / 2, trayRect.Top + trayRect.Height / 2));
            int heightDip = Math.Min(30, Math.Max(24, (int)Math.Round(trayRect.Height * 96.0 / dpi) - 16));
            int wPx = DesktopUi.Scale(widthDip, dpi);
            int hPx = DesktopUi.Scale(heightDip, dpi);
            int gap = DesktopUi.Scale(6, dpi);
            int x = Math.Max(trayRect.Left + gap, notifyRect.Left - wPx - gap);
            int y = trayRect.Top + (trayRect.Height - hPx) / 2;
            return new TaskbarSlot
            {
                Available = true, TrayHwnd = tray, Bounds = new Rectangle(x, y, wPx, hPx), Dpi = dpi, HeightDip = heightDip
            };
        }

        internal delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoOwnerZOrder = 0x0200;
        private const uint WinEventOutOfContext = 0x0000;
        private const uint WinEventSkipOwnProcess = 0x0002;
        private const int DwmwaExcludedFromPeek = 12;

        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hwnd, int command);

        internal static bool MatchesBounds(IntPtr hwnd, Rectangle expected)
        {
            Rect actual;
            return GetWindowRect(hwnd, out actual) && actual.Left == expected.Left && actual.Top == expected.Top &&
                actual.Right == expected.Right && actual.Bottom == expected.Bottom;
        }

        internal static bool IsAbove(IntPtr target, IntPtr reference)
        {
            if (target == IntPtr.Zero || reference == IntPtr.Zero) return false;
            for (int i = 0; i < 256 && reference != IntPtr.Zero; i++)
            {
                reference = GetWindow(reference, 3 /* GW_HWNDPREV */);
                if (reference == IntPtr.Zero) break;
                if (reference == target) return true;
            }
            return false;
        }

        internal static void EnsureAbove(IntPtr target, IntPtr reference)
        {
            if (target == IntPtr.Zero) return;
            if (reference != IntPtr.Zero && IsAbove(target, reference)) return;
            uint flags = SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder;
            if (reference != IntPtr.Zero)
            {
                IntPtr aboveRef = GetWindow(reference, 3 /* GW_HWNDPREV */);
                if (aboveRef != IntPtr.Zero && aboveRef != target)
                {
                    SetWindowPos(target, aboveRef, 0, 0, 0, 0, flags);
                    if (IsAbove(target, reference)) return;
                }
            }
            SetWindowPos(target, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
        }

        internal static void EnsureTopMost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }

        internal static uint GetProcessId(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        internal static IntPtr HookProcessEvents(uint eventMin, uint eventMax, uint processId, WinEventProc callback)
        {
            if (processId == 0 || callback == null) return IntPtr.Zero;
            return SetWinEventHook(eventMin, eventMax, IntPtr.Zero, callback, processId, 0,
                WinEventOutOfContext | WinEventSkipOwnProcess);
        }

        internal static void UnhookEvents(IntPtr hook)
        {
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        }

        internal static void ExcludeFromPeek(IntPtr hwnd, bool exclude)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int val = exclude ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DwmwaExcludedFromPeek, ref val, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback,
            uint processId, uint threadId, uint flags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
    }

    internal sealed class DisplayAnchor
    {
        private const uint QdcOnlyActivePaths = 2;
        private const int InsufficientBuffer = 122;
        private readonly Point position;
        private readonly string edge, monitorPath;
        private readonly double rx, ry;

        internal DisplayAnchor(Rectangle bounds, Rectangle workArea, string edge, string monitorPath)
        {
            position = bounds.Location;
            this.edge = edge;
            this.monitorPath = monitorPath;
            rx = Ratio(bounds.X - workArea.Left, workArea.Width - bounds.Width);
            ry = Ratio(bounds.Y - workArea.Top, workArea.Height - bounds.Height);
        }

        private static double Ratio(int offset, int travel)
        {
            return travel > 0 ? Math.Max(0, Math.Min(1, offset / (double)travel)) : 0;
        }

        internal void SaveTo(AppConfig config)
        {
            config.OrbX = position.X;
            config.OrbY = position.Y;
            config.OrbHasAnchor = true;
            config.OrbDockEdge = edge;
            config.OrbAnchorRx = rx;
            config.OrbAnchorRy = ry;
            config.OrbMonitorPath = monitorPath;
        }

        internal static bool SamePosition(AppConfig a, AppConfig b)
        {
            return a.OrbX == b.OrbX && a.OrbY == b.OrbY && a.OrbHasAnchor == b.OrbHasAnchor &&
                a.OrbDockEdge == b.OrbDockEdge && a.OrbAnchorRx == b.OrbAnchorRx && a.OrbAnchorRy == b.OrbAnchorRy &&
                string.Equals(a.OrbMonitorPath, b.OrbMonitorPath, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasPosition(AppConfig config)
        {
            return config.OrbHasAnchor || config.OrbX != -1 || config.OrbY != -1;
        }

        internal static Screen RestoreScreen(AppConfig config, out bool missingMonitor)
        {
            Screen[] screens = Screen.AllScreens;
            missingMonitor = config.OrbHasAnchor && !string.IsNullOrEmpty(config.OrbMonitorPath);
            if (missingMonitor)
            {
                foreach (KeyValuePair<string, string> path in ActivePaths())
                {
                    if (!string.Equals(path.Value, config.OrbMonitorPath, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (Screen screen in screens)
                    {
                        if (!string.Equals(screen.DeviceName, path.Key, StringComparison.OrdinalIgnoreCase)) continue;
                        missingMonitor = false;
                        return screen;
                    }
                }
            }
            if (HasPosition(config))
            {
                var position = new Point(config.OrbX, config.OrbY);
                foreach (Screen screen in screens)
                    if (screen.Bounds.Contains(position)) return screen;
            }
            return Screen.PrimaryScreen;
        }

        internal static Rectangle Resolve(AppConfig config, Rectangle area, Size fullSize, int dpi, bool missingMonitor)
        {
            int travelX = Math.Max(0, area.Width - fullSize.Width);
            int travelY = Math.Max(0, area.Height - fullSize.Height);
            int x = config.OrbX, y = config.OrbY;
            if (!HasPosition(config))
            {
                x = area.Left + travelX - DesktopUi.Scale(22, dpi);
                y = area.Bottom - DesktopUi.Scale(116, dpi);
            }
            else if (config.OrbHasAnchor && (!missingMonitor || config.OrbDockEdge != "none"))
            {
                x = area.Left + (int)Math.Round(travelX * config.OrbAnchorRx);
                y = area.Top + (int)Math.Round(travelY * config.OrbAnchorRy);
            }
            if (config.OrbHasAnchor)
            {
                if (config.OrbDockEdge == "left") x = area.Left;
                else if (config.OrbDockEdge == "right") x = area.Left + travelX;
                else if (config.OrbDockEdge == "top") y = area.Top;
            }
            return new Rectangle(Math.Max(area.Left, Math.Min(x, area.Left + travelX)),
                Math.Max(area.Top, Math.Min(y, area.Top + travelY)), fullSize.Width, fullSize.Height);
        }

        internal static string MonitorPath(string deviceName)
        {
            foreach (KeyValuePair<string, string> path in ActivePaths())
                if (string.Equals(path.Key, deviceName, StringComparison.OrdinalIgnoreCase)) return path.Value;
            return "";
        }

        private static List<KeyValuePair<string, string>> ActivePaths()
        {
            var result = new List<KeyValuePair<string, string>>();
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    uint paths, modes;
                    if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out paths, out modes) != 0 ||
                        paths == 0 || paths > 1024 || modes > 4096) break;
                    var pathArray = new PathInfo[paths];
                    var modeArray = new ModeInfo[modes];
                    int status = QueryDisplayConfig(QdcOnlyActivePaths, ref paths, pathArray, ref modes, modeArray, IntPtr.Zero);
                    if (status == InsufficientBuffer) continue;
                    if (status != 0) break;
                    for (int i = 0; i < paths; i++)
                    {
                        PathInfo path = pathArray[i];
                        var source = new SourceName { Header = Header(1, typeof(SourceName), path.Source.Adapter, path.Source.Id) };
                        var target = new TargetName { Header = Header(2, typeof(TargetName), path.Target.Adapter, path.Target.Id) };
                        if (GetSourceName(ref source) == 0 && GetTargetName(ref target) == 0 &&
                            !string.IsNullOrEmpty(source.GdiDeviceName) && !string.IsNullOrEmpty(target.MonitorDevicePath))
                            result.Add(new KeyValuePair<string, string>(source.GdiDeviceName, target.MonitorDevicePath));
                    }
                    break;
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return result;
        }

        private static DeviceInfoHeader Header(uint type, Type structure, Luid adapter, uint id)
        {
            return new DeviceInfoHeader { Type = type, Size = (uint)Marshal.SizeOf(structure), Adapter = adapter, Id = id };
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid { internal uint Low; internal int High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathSource
        {
            internal Luid Adapter;
            internal uint Id, ModeIndex, StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathTarget
        {
            internal Luid Adapter;
            internal uint Id, ModeIndex, OutputTechnology, Rotation, Scaling;
            internal uint RefreshNumerator, RefreshDenominator, ScanLineOrdering, TargetAvailable, StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathInfo { internal PathSource Source; internal PathTarget Target; internal uint Flags; }

        // DISPLAYCONFIG_MODE_INFO holds a native union of three modes. Only its storage is needed.
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        private struct ModeInfo { [FieldOffset(16)] internal ulong Mode; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfoHeader { internal uint Type, Size; internal Luid Adapter; internal uint Id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceName
        {
            internal DeviceInfoHeader Header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string GdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TargetName
        {
            internal DeviceInfoHeader Header;
            internal uint Flags, OutputTechnology;
            internal ushort EdidManufactureId, EdidProductCodeId;
            internal uint ConnectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string FriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string MonitorDevicePath;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] pathArray,
            ref uint modes, [Out] ModeInfo[] modeArray, IntPtr topologyId);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", ExactSpelling = true)]
        private static extern int GetSourceName(ref SourceName packet);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", ExactSpelling = true)]
        private static extern int GetTargetName(ref TargetName packet);
    }
}
