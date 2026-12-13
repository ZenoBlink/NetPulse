using System;
using Microsoft.Win32;

namespace NetPulse
{
    internal sealed class AutoStartManager
    {
        private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ValueName = "NetPulse";
        private readonly string command;

        internal AutoStartManager(string executable)
        {
            command = "\"" + executable + "\" --minimized";
        }

        internal void RepairIfEnabled(bool enabled)
        {
            if (!enabled) return;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunPath))
            {
                if (key != null && string.Equals(key.GetValue(ValueName) as string, command, StringComparison.Ordinal))
                    return;
            }
            SetEnabled(true);
        }

        internal void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunPath))
                    key.SetValue(ValueName, command, RegistryValueKind.String);
                return;
            }
            DeleteValue(RunPath);
            DeleteValue(ApprovalPath);
        }

        internal StartupStatus ReadStatus()
        {
            var status = new StartupStatus();
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunPath))
                status.Registered = run != null && run.GetValue(ValueName) is string;
            using (RegistryKey approval = Registry.CurrentUser.OpenSubKey(ApprovalPath))
            {
                byte[] data = approval == null ? null : approval.GetValue(ValueName) as byte[];
                status.DisabledInTaskManager = data != null && data.Length > 0 && (data[0] & 1) != 0;
            }
            return status;
        }

        private static void DeleteValue(string path)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path, true))
            {
                if (key != null) key.DeleteValue(ValueName, false);
            }
        }
    }

    public sealed class StartupStatus
    {
        public bool Registered { get; set; }
        public bool DisabledInTaskManager { get; set; }
    }
}
