using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("NetPulse")]
[assembly: AssemblyDescription("Windows network and proxy connectivity monitor")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace NetPulse
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; }
            catch (NotSupportedException) { }
            catch (ArgumentException) { }
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;

            if (Array.IndexOf(args, "--self-test") >= 0)
            {
                Environment.ExitCode = SelfTest(args);
                return;
            }

            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NetPulse_WakeEvent_v1"))
            using (var instance = new Mutex(false, @"Local\NetPulse_SingleInstance_v1"))
            {
                bool owns;
                try { owns = instance.WaitOne(0); }
                catch (AbandonedMutexException) { owns = true; }
                if (!owns)
                {
                    signal.Set();
                    return;
                }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    bool minimized = Array.IndexOf(args, "--minimized") >= 0;
                    using (var tray = new TrayController(minimized))
                    {
                        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(signal,
                            delegate { tray.Wake(); }, null, Timeout.Infinite, false);
                        try { Application.Run(tray); }
                        finally { wait.Unregister(null); }
                    }
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static int SelfTest(string[] args)
        {
            int flag = Array.IndexOf(args, "--self-test-out");
            if (flag >= 0 && (flag + 1 == args.Length || args[flag + 1].StartsWith("--", StringComparison.Ordinal)))
                return 2;
            string path = flag >= 0 ? args[flag + 1] : Path.Combine(Path.GetTempPath(), "netpulse-self-test.json");
            try
            {
                var config = new AppConfig();
                var engine = new ProbeEngine(new ProxyDetector());
                ProbeSnapshot snapshot = engine.RunAsync(config, false, CancellationToken.None).GetAwaiter().GetResult();
                ConfigStore.WriteTextAtomic(path, ConfigStore.Pretty(ConfigStore.Serializer().Serialize(new
                {
                    GeneratedAtUtcIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    snapshot.NetworkAvailable, snapshot.Proxy, snapshot.Diagnosis, snapshot.Results, snapshot.PrimaryLatencyMs
                })));
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    ConfigStore.WriteTextAtomic(path, ConfigStore.Pretty(ConfigStore.Serializer().Serialize(new
                    {
                        Error = "自检未能完成。",
                        ErrorType = ex.GetType().Name,
                        ErrorCode = ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
                    })));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return 1;
            }
        }
    }
}
