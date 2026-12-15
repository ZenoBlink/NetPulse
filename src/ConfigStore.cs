using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace NetPulse
{
    internal sealed class ConfigStore
    {
        internal const int JsonLimit = 512 * 1024;
        private const int LogLimit = 512 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private readonly object gate = new object();
        private readonly string configPath;
        private readonly string legacyPortableConfigPath;
        private readonly string logPath;

        internal ConfigStore(string executableDir)
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetPulse");
            string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetPulse");
            WebViewDataDir = Path.Combine(local, "WebView2");
            Portable = File.Exists(Path.Combine(executableDir, "portable.flag")) && IsWritable(executableDir);
            DataDir = Portable ? Path.Combine(executableDir, "NetPulseData") : roaming;
            legacyPortableConfigPath = Path.Combine(executableDir, "config.json");
            IconsDir = Path.Combine(DataDir, "icons");
            configPath = Path.Combine(DataDir, "config.json");
            logPath = Path.Combine(DataDir, "logs", "events.jsonl");
        }

        internal bool Portable { get; private set; }
        internal string DataDir { get; private set; }
        internal string IconsDir { get; private set; }
        internal string WebViewDataDir { get; private set; }

        private static bool IsWritable(string directory)
        {
            try
            {
                string test = Path.Combine(directory, ".netpulse-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(test, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 24 };
        }

        internal static AppConfig Copy(AppConfig config)
        {
            JavaScriptSerializer serializer = Serializer();
            return serializer.Deserialize<AppConfig>(serializer.Serialize(config));
        }

        internal AppConfig Load(out bool loadFailed)
        {
            loadFailed = false;
            lock (gate)
            {
                string path = configPath;
                if (!File.Exists(configPath))
                {
                    if (!Portable || !File.Exists(legacyPortableConfigPath)) return new AppConfig();
                    path = legacyPortableConfigPath;
                }
                byte[] bytes;
                try { return ReadConfig(path, out bytes); }
                catch (Exception ex)
                {
                    if (!IsConfigError(ex)) throw;
                }
                if (path == configPath)
                {
                    try { File.Copy(configPath, configPath + ".corrupt", true); }
                    catch (Exception ex) { if (!IsConfigError(ex)) throw; }
                }
                AppConfig recovered;
                try { recovered = ReadConfig(configPath + ".bak", out bytes); }
                catch (Exception ex)
                {
                    if (!IsConfigError(ex)) throw;
                    loadFailed = true;
                    return new AppConfig();
                }
                try { WriteBytesAtomic(configPath, bytes); }
                catch (Exception ex)
                {
                    if (!IsConfigError(ex)) throw;
                    Log("warning", "配置恢复未能写回", "本次已使用备份配置。");
                }
                return recovered;
            }
        }

        private static bool IsConfigError(Exception ex)
        {
            return ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is FormatException ||
                ex is OverflowException || ex is System.Security.SecurityException;
        }

        internal void Save(AppConfig config)
        {
            lock (gate)
            {
                byte[] bytes = Utf8.GetBytes(Pretty(Serializer().Serialize(config)));
                if (bytes.Length > JsonLimit) throw new InvalidDataException("配置文件超过 512 KB。");
                if (File.Exists(configPath))
                {
                    try
                    {
                        byte[] previous;
                        ReadConfig(configPath, out previous);
                        WriteBytesAtomic(configPath + ".bak", previous);
                    }
                    catch (Exception ex) { if (!IsConfigError(ex)) throw; }
                }
                WriteBytesAtomic(configPath, bytes);
            }
        }

        internal void Export(string path, AppConfig config)
        {
            JavaScriptSerializer serializer = Serializer();
            var fields = (Dictionary<string, object>)serializer.DeserializeObject(serializer.Serialize(config));
            fields.Remove("AutoStart");
            fields.Remove("OrbX");
            fields.Remove("OrbY");
            fields.Remove("OrbHasAnchor");
            fields.Remove("OrbDockEdge");
            fields.Remove("OrbAnchorRx");
            fields.Remove("OrbAnchorRy");
            fields.Remove("OrbMonitorPath");
            fields["CustomProxyUrl"] = SanitizedProxyUrl(config.CustomProxyUrl);
            WriteTextAtomic(path, Pretty(serializer.Serialize(fields)));
        }

        internal AppConfig Import(string path, AppConfig localConfig)
        {
            byte[] bytes;
            AppConfig imported = ReadConfig(path, out bytes);
            imported.AutoStart = localConfig.AutoStart;
            imported.OrbX = localConfig.OrbX;
            imported.OrbY = localConfig.OrbY;
            imported.OrbHasAnchor = localConfig.OrbHasAnchor;
            imported.OrbDockEdge = localConfig.OrbDockEdge;
            imported.OrbAnchorRx = localConfig.OrbAnchorRx;
            imported.OrbAnchorRy = localConfig.OrbAnchorRy;
            imported.OrbMonitorPath = localConfig.OrbMonitorPath;
            return imported;
        }

        private static AppConfig ReadConfig(string path, out byte[] bytes)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > JsonLimit) throw new InvalidDataException("配置文件超过 512 KB。");
                using (var binary = new BinaryReader(stream))
                    bytes = binary.ReadBytes((int)stream.Length);
            }
            using (var reader = new StreamReader(new MemoryStream(bytes), Utf8, true))
            {
                var config = Serializer().Deserialize<AppConfig>(reader.ReadToEnd());
                if (config == null) throw new InvalidDataException("配置文件需要包含 JSON 对象。");
                return Normalize(config);
            }
        }

        internal static AppConfig Normalize(AppConfig config)
        {
            if (!AppConfig.Intervals.Contains(config.IntervalSeconds)) config.IntervalSeconds = 10;
            if (!AppConfig.ActiveIntervals.Contains(config.ActiveIntervalSeconds)) config.ActiveIntervalSeconds = 3;
            config.SlowLatencyMs = Clamp(config.SlowLatencyMs, 100, 15000);
            config.WakeGraceSeconds = Clamp(config.WakeGraceSeconds, 0, 120);
            config.ProxyMode = Choice(config.ProxyMode, "auto", "proxybridge", "system", "custom", "direct");
            config.CustomProxyUrl = SanitizedProxyUrl(config.CustomProxyUrl);
            config.OrbPlacement = Choice(config.OrbPlacement, "taskbar", "floating");
            config.OrbShape = Choice(config.OrbShape, "orb", "capsule");
            config.OrbOpacity = double.IsNaN(config.OrbOpacity) ? 0.92 : Math.Max(0.2, Math.Min(1, config.OrbOpacity));
            config.OrbAutoHideDelayMs = Clamp(config.OrbAutoHideDelayMs, 0, 10000);
            config.OrbDockEdge = Choice(config.OrbDockEdge, "none", "left", "right", "top");
            string monitorPath = (config.OrbMonitorPath ?? "").Trim();
            config.OrbMonitorPath = monitorPath.Length < 128 && !monitorPath.Any(char.IsControl) ? monitorPath : "";
            if (!(config.OrbAnchorRx >= 0 && config.OrbAnchorRx <= 1 && config.OrbAnchorRy >= 0 && config.OrbAnchorRy <= 1))
                config.OrbHasAnchor = false;
            if (!config.OrbHasAnchor)
            {
                config.OrbDockEdge = "none";
                config.OrbAnchorRx = config.OrbAnchorRy = -1;
                config.OrbMonitorPath = "";
            }
            config.Theme = Choice(config.Theme, "aurora", "minimal", "liquid", "cyber", "snow");
            config.Accent = Choice(config.Accent, "blue", "emerald", "amber", "violet", "cyan", "rose");
            config.ColorMode = Choice(config.ColorMode, "system", "light", "dark");

            var presets = ProbeTarget.Presets();
            var builtinIds = new HashSet<string>(presets.Select(target => target.Id), StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(builtinIds, StringComparer.OrdinalIgnoreCase);
            var incoming = (config.Targets ?? new List<ProbeTarget>()).Where(target => target != null).ToList();
            foreach (ProbeTarget preset in presets)
            {
                ProbeTarget prior = incoming.FirstOrDefault(target => string.Equals(target.Id, preset.Id, StringComparison.OrdinalIgnoreCase));
                if (prior != null)
                {
                    preset.Enabled = prior.Enabled;
                    preset.IncludeInOverall = prior.IncludeInOverall;
                }
            }
            foreach (ProbeTarget target in incoming.Where(target => !target.IsBuiltin && !builtinIds.Contains(target.Id)))
            {
                if (presets.Count >= 81) throw new InvalidDataException("最多可配置 64 个自定义站点。");
                NormalizeTarget(target);
                if (!Regex.IsMatch(target.Id ?? "", @"^[a-zA-Z0-9_-]{1,64}$") || !ids.Add(target.Id))
                {
                    target.Id = Guid.NewGuid().ToString("N");
                    ids.Add(target.Id);
                }
                presets.Add(target);
            }
            config.Targets = presets;
            return config;
        }

        internal static void NormalizeTarget(ProbeTarget target)
        {
            // Keep the constructor default for legacy targets and preserve an explicit false.
            target.Name = (target.Name ?? "").Trim();
            if (target.Name.Length == 0 || target.Name.Length > 80 || target.Name.Any(char.IsControl))
                throw new InvalidDataException("站点名称应为 1–80 个字符。");
            Uri url;
            if ((target.Url ?? "").Length > 2048 || !TrySiteUri(target.Url, out url))
                throw new InvalidDataException("请输入有效且不含凭据的 HTTP 或 HTTPS 地址。");
            target.Url = new UriBuilder(url) { Fragment = "" }.Uri.AbsoluteUri;
            target.Method = Choice((target.Method ?? "").ToUpperInvariant(), "HEAD", "GET");
            target.Channel = Choice(target.Channel, "proxy", "direct");
            string[] codes = (target.ValidStatusCodes ?? "").Split(',')
                .Select(value => value.Trim()).Distinct().ToArray();
            if (codes.Length > 50 || codes.Any(value => !Regex.IsMatch(value, @"^[1-5][0-9]{2}$")))
                throw new InvalidDataException("有效状态码应为逗号分隔的三位 HTTP 状态码。");
            target.ValidStatusCodes = string.Join(",", codes);
            target.TimeoutMs = Clamp(target.TimeoutMs, 500, 15000);
            target.IsBuiltin = false;
        }

        internal static bool TrySiteUri(string value, out Uri uri)
        {
            return Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out uri) &&
                (uri.Scheme == "http" || uri.Scheme == "https") && uri.Host.Length > 0 &&
                uri.UserInfo.Length == 0 && !uri.Authority.Contains("@");
        }

        internal static string ValidHost(string value)
        {
            string host = (value ?? "").Trim();
            if (host.StartsWith("[", StringComparison.Ordinal) && host.EndsWith("]", StringComparison.Ordinal))
                host = host.Substring(1, host.Length - 2);
            if (host.Length == 0 || host.Length > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown) return "";
            return host;
        }

        internal static string SanitizedProxyUrl(string value)
        {
            ProxyEndpoint endpoint = ProxyEndpoint.Parse(value, null);
            return endpoint == null ? "" : endpoint.Address;
        }

        private static string Choice(string value, params string[] choices)
        {
            return choices.Contains(value) ? value : choices[0];
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        internal void Log(string level, string title, string detail)
        {
            var item = new EventLogItem
            {
                TimeUtcIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Level = level, Title = title, Detail = detail
            };
            string line = Serializer().Serialize(item) + Environment.NewLine;
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                    if (File.Exists(logPath) && new FileInfo(logPath).Length + Utf8.GetByteCount(line) > LogLimit)
                    {
                        string backup = logPath + ".1";
                        File.Delete(backup);
                        File.Move(logPath, backup);
                    }
                    File.AppendAllText(logPath, line, Utf8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal List<EventLogItem> ReadEvents()
        {
            var events = new List<EventLogItem>();
            lock (gate)
            {
                JavaScriptSerializer serializer = Serializer();
                foreach (string path in new[] { logPath, logPath + ".1" })
                {
                    if (!File.Exists(path)) continue;
                    foreach (string line in File.ReadAllLines(path, Utf8).Reverse())
                    {
                        try
                        {
                            EventLogItem item = serializer.Deserialize<EventLogItem>(line);
                            if (item != null) events.Add(item);
                        }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                        if (events.Count >= 120) return events;
                    }
                }
            }
            return events;
        }

        internal void Clean()
        {
            lock (gate)
            {
                if (IsRegularDirectory(DataDir))
                {
                    IncidentStore.Clean(DataDir);
                    File.Delete(configPath);
                    File.Delete(configPath + ".bak");
                    File.Delete(configPath + ".corrupt");
                    string logs = Path.GetDirectoryName(logPath);
                    if (IsRegularDirectory(logs))
                    {
                        File.Delete(logPath);
                        File.Delete(logPath + ".1");
                        if (!Directory.EnumerateFileSystemEntries(logs).Any()) Directory.Delete(logs);
                    }
                    string history = Path.Combine(DataDir, "history");
                    if (IsRegularDirectory(history))
                    {
                        foreach (string file in Directory.EnumerateFiles(history, "*.json"))
                            File.Delete(file);
                        if (!Directory.EnumerateFileSystemEntries(history).Any()) Directory.Delete(history);
                    }
                    if (IsRegularDirectory(IconsDir))
                    {
                        foreach (string file in Directory.EnumerateFiles(IconsDir, "*.icon"))
                            if (string.Equals(Path.GetExtension(file), ".icon", StringComparison.OrdinalIgnoreCase))
                                File.Delete(file);
                        if (!Directory.EnumerateFileSystemEntries(IconsDir).Any()) Directory.Delete(IconsDir);
                    }
                    if (!Directory.EnumerateFileSystemEntries(DataDir).Any()) Directory.Delete(DataDir);
                }
                DeleteTree(WebViewDataDir);
            }
        }

        private static bool IsRegularDirectory(string path)
        {
            return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        private static void DeleteTree(string path)
        {
            if (!Directory.Exists(path)) return;
            bool link = (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            if (!link)
            {
                foreach (string directory in Directory.EnumerateDirectories(path)) DeleteTree(directory);
                foreach (string file in Directory.EnumerateFiles(path)) File.Delete(file);
            }
            Directory.Delete(path);
        }

        internal static void WriteTextAtomic(string path, string value)
        {
            WriteBytesAtomic(path, Utf8.GetBytes(value));
        }

        internal static void WriteBytesAtomic(string path, byte[] value)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, ".netpulse-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(value, 0, value.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static string Pretty(string json)
        {
            var output = new StringBuilder(json.Length * 2);
            int depth = 0;
            bool quoted = false, escaped = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (quoted)
                {
                    output.Append(c);
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"')
                {
                    quoted = true;
                    output.Append(c);
                }
                else if (c == '{' || c == '[')
                {
                    output.Append(c);
                    char closer = c == '{' ? '}' : ']';
                    if (i + 1 < json.Length && json[i + 1] == closer) output.Append(json[++i]);
                    else output.AppendLine().Append(' ', ++depth * 2);
                }
                else if (c == '}' || c == ']') output.AppendLine().Append(' ', --depth * 2).Append(c);
                else if (c == ',') output.Append(c).AppendLine().Append(' ', depth * 2);
                else if (c == ':') output.Append(": ");
                else if (!char.IsWhiteSpace(c)) output.Append(c);
            }
            return output.AppendLine().ToString();
        }
    }
}
