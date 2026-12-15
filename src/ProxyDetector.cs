using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace NetPulse
{
    internal sealed class ProxyEndpoint
    {
        internal readonly string Scheme;
        internal readonly string Host;
        internal readonly int Port;

        internal ProxyEndpoint(string scheme, string host, int port)
        {
            Scheme = scheme;
            Host = host;
            Port = port;
        }

        internal string Address { get { return Scheme + "://" + Authority(Host, Port); } }
        internal bool IsLoopback { get { return IsLoopbackHost(Host); } }

        internal static string Authority(string host, int port)
        {
            return (host.Contains(":") ? "[" + host.Trim('[', ']') + "]" : host) +
                ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool IsLoopbackHost(string host)
        {
            IPAddress ip;
            return string.Equals(host.TrimEnd('.'), "localhost", StringComparison.OrdinalIgnoreCase) ||
                (IPAddress.TryParse(host.Trim('[', ']'), out ip) && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));
        }

        internal static ProxyEndpoint Parse(string value, string implicitScheme)
        {
            string text = (value ?? "").Trim();
            if (text.Length == 0 || text.Length > 2048 || text.Any(char.IsControl)) return null;
            if (text.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                if (implicitScheme == null) return null;
                text = implicitScheme + "://" + text;
            }
            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || ConfigStore.ValidHost(uri.IdnHost).Length == 0) return null;
            string scheme = uri.Scheme == "socks" ? "socks5" : uri.Scheme;
            if (scheme != "http" && scheme != "https" && scheme != "socks5") return null;
            int port = uri.Port < 0 && scheme == "socks5" ? 1080 : uri.Port;
            if (port < 1 || port > 65535) return null;
            return new ProxyEndpoint(scheme, uri.IdnHost.Trim('[', ']'), port);
        }
    }

    internal sealed class ProxyRoute
    {
        internal readonly ProxyEndpoint Endpoint;
        internal readonly string ErrorCode;
        internal readonly string Label;

        internal ProxyRoute(ProxyEndpoint endpoint, string errorCode, string label)
        {
            Endpoint = endpoint;
            ErrorCode = errorCode;
            Label = endpoint == null ? label : endpoint.Scheme;
        }
    }

    internal sealed class ProxyBridgeInfo
    {
        internal bool Running;
        internal string ProfileName;
        internal string UpstreamName;
        internal ProxyEndpoint Endpoint;
        internal int EnabledRuleCount;
        internal bool HasAuth;
    }

    internal sealed class TunInfo
    {
        internal bool Active;
        internal string InterfaceName;
        internal string Description;
        internal string Address;
        internal string ClientName;
    }

    internal sealed class ProxyInspection
    {
        internal readonly ProxyStatusInfo Status;
        internal readonly TcpOwner[] Listeners;
        internal readonly Dictionary<string, ProxyEndpoint> Manual;
        internal readonly ProxyBridgeInfo Bridge;
        internal readonly TunInfo Tun;
        internal readonly ProxyEndpoint Configured;
        private readonly IWebProxy automatic;
        private readonly SemaphoreSlim automaticGate;
        private readonly string[] overrides;

        internal ProxyInspection(ProxyStatusInfo status, TcpOwner[] listeners, Dictionary<string, ProxyEndpoint> manual,
            ProxyEndpoint configured, ProxyBridgeInfo bridge, TunInfo tun, IWebProxy automatic,
            SemaphoreSlim automaticGate, string[] overrides)
        {
            Status = status;
            Listeners = listeners;
            Manual = manual;
            Bridge = bridge;
            Tun = tun;
            Configured = configured;
            this.automatic = automatic;
            this.automaticGate = automaticGate;
            this.overrides = overrides;
        }

        internal ProxyEndpoint ManualFor(string scheme)
        {
            ProxyEndpoint endpoint;
            if (!Status.SystemEnabled) return null;
            if (Manual.TryGetValue(scheme, out endpoint) || Manual.TryGetValue("*", out endpoint) ||
                Manual.TryGetValue("socks", out endpoint)) return endpoint;
            return null;
        }

        internal async Task<ProxyRoute> ResolveAsync(Uri target, string channel, CancellationToken token)
        {
            if (channel == "direct" || Status.Mode == "direct") return new ProxyRoute(null, null, "direct");
            if (Status.Mode == "custom")
                return Configured == null ? new ProxyRoute(null, "noProxy", "proxy") : EndpointRoute(Configured);
            if (Status.Mode == "proxybridge")
                return ResolveBridge();
            if (Status.Mode == "auto")
            {
                if (Status.SystemEnabled || Status.AutoConfigEnabled || Status.AutoDetectEnabled)
                {
                    ProxyRoute sys = await ResolveSystemAsync(target, token).ConfigureAwait(false);
                    if (sys.ErrorCode != "noProxy") return sys;
                }
                if (Bridge != null && Bridge.Running && (Bridge.Endpoint != null || Bridge.HasAuth))
                    return ResolveBridge();
                if (Tun != null && Tun.Active)
                    return new ProxyRoute(null, null, "tun");
                return new ProxyRoute(null, "noProxy", "proxy");
            }
            return await ResolveSystemAsync(target, token).ConfigureAwait(false);
        }

        internal ProxyRoute ResolveBridge()
        {
            if (Bridge == null || !Bridge.Running) return new ProxyRoute(null, "bridgeOff", "proxy");
            if (Bridge.HasAuth) return new ProxyRoute(null, "proxyAuth", "proxy");
            if (Bridge.Endpoint == null) return new ProxyRoute(null, "noBridgeProfile", "proxy");
            return EndpointRoute(Bridge.Endpoint);
        }

        internal async Task<ProxyRoute> ResolveSystemAsync(Uri target, CancellationToken token)
        {
            if (automatic != null)
            {
                try
                {
                    Uri resolved = await OutboundHttp.WithCancellation(ResolveAutomaticAsync(target, token), token).ConfigureAwait(false);
                    if (resolved != null && !resolved.Equals(target))
                    {
                        ProxyEndpoint endpoint = ProxyEndpoint.Parse(resolved.AbsoluteUri, null);
                        return endpoint == null ? new ProxyRoute(null, "proxy", "proxy") : EndpointRoute(endpoint);
                    }
                    // WPAD may return the target itself when no configuration was found.
                    if (resolved != null && Status.AutoConfigEnabled) return new ProxyRoute(null, null, "bypass");
                }
                catch (WebException) { }
                catch (InvalidOperationException) { token.ThrowIfCancellationRequested(); }
            }
            if (Status.SystemEnabled && IsBypassed(target))
                return new ProxyRoute(null, null, "bypass");
            ProxyEndpoint manual = ManualFor(target.Scheme);
            if (manual != null) return EndpointRoute(manual);
            if (Status.SystemEnabled && Manual.Count > 0)
                return new ProxyRoute(null, null, "bypass");
            return new ProxyRoute(null, Status.SystemEnabled || Status.AutoConfigEnabled
                ? "proxy" : "noProxy", "proxy");
        }

        private async Task<Uri> ResolveAutomaticAsync(Uri target, CancellationToken token)
        {
            await automaticGate.WaitAsync(token).ConfigureAwait(false);
            try { return await Task.Run(() => automatic.GetProxy(target), token).ConfigureAwait(false); }
            finally { automaticGate.Release(); }
        }

        internal ProxyRoute EndpointRoute(ProxyEndpoint endpoint)
        {
            return new ProxyRoute(endpoint, IsListening(endpoint) == false ? "noListener" : null, "proxy");
        }

        internal bool? IsListening(ProxyEndpoint endpoint)
        {
            if (!endpoint.IsLoopback || Listeners == null) return null;
            return OwnerOf(endpoint) != null;
        }

        internal TcpOwner OwnerOf(ProxyEndpoint endpoint)
        {
            if (Listeners == null || endpoint == null || !endpoint.IsLoopback) return null;
            IPAddress address;
            IPAddress.TryParse(endpoint.Host, out address);
            return Listeners.FirstOrDefault(item => item.Port == endpoint.Port && item.MatchesLoopback(address));
        }

        private bool IsBypassed(Uri target)
        {
            foreach (string pattern in overrides)
            {
                if (pattern.Equals("<local>", StringComparison.OrdinalIgnoreCase))
                {
                    if (target.HostNameType == UriHostNameType.Dns && !target.IdnHost.Contains(".")) return true;
                    continue;
                }
                string input = target.IdnHost;
                if (pattern.Contains("://")) input = target.Scheme + "://" + target.Authority;
                else if (pattern.Contains(":")) input = target.Authority;
                string expression = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                try
                {
                    if (Regex.IsMatch(input, expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(25))) return true;
                }
                catch (RegexMatchTimeoutException) { }
            }
            return false;
        }
    }

    internal sealed class ProxyDetector
    {
        private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        private readonly SemaphoreSlim automaticGate = new SemaphoreSlim(1);
        private static readonly object BridgeCacheGate = new object();
        private static ProxyBridgeInfo cachedBridge;
        private static DateTime bridgeSettingsUtc, bridgeProfileUtc;
        private static string bridgeProfilePath;
        private string nodeCacheKey;
        private string cachedNode;
        private DateTime nextNodeLookup;

        internal async Task<ProxyInspection> InspectAsync(AppConfig config, bool resolveSummary, CancellationToken token)
        {
            ProxyInspection inspection = await Task.Run(() => ReadSettings(config), token).ConfigureAwait(false);
            ProxyStatusInfo status = inspection.Status;
            Uri representative = new Uri(config.Targets.Where(target => target.Enabled && target.Channel == "proxy")
                .OrderBy(target => target.Id != "google").Select(target => target.Url).FirstOrDefault() ??
                "https://www.google.com/generate_204");
            ProxyEndpoint system = inspection.ManualFor(representative.Scheme);
            if (resolveSummary && (status.AutoConfigEnabled || status.AutoDetectEnabled))
            {
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    budget.CancelAfter(650);
                    try
                    {
                        ProxyRoute resolved = await inspection.ResolveSystemAsync(representative, budget.Token).ConfigureAwait(false);
                        if (resolved.ErrorCode == null || resolved.Endpoint != null) system = resolved.Endpoint;
                    }
                    catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                }
            }

            status.SystemEndpoint = system == null ? "" : system.Address;
            ProxyBridgeInfo bridge = inspection.Bridge;
            if (bridge != null)
            {
                status.ProxyBridgeRunning = bridge.Running;
                status.ProxyBridgeProfile = bridge.ProfileName;
                status.ProxyBridgeEndpoint = bridge.Endpoint != null ? bridge.Endpoint.Address : "";
                status.ProxyBridgeUpstreamName = bridge.UpstreamName;
                status.ProxyBridgeRuleCount = bridge.EnabledRuleCount;
                status.ProxyBridgeHasAuth = bridge.HasAuth;
            }
            TunInfo tun = inspection.Tun;
            if (tun != null && tun.Active)
            {
                status.TunActive = true;
                status.TunInterfaceName = tun.InterfaceName ?? "";
                status.TunDescription = tun.Description ?? "";
                status.TunAddress = tun.Address ?? "";
            }

            ProxyEndpoint primary = null;
            string source = "none";
            if (config.ProxyMode == "direct")
            {
                source = "direct";
            }
            else if (config.ProxyMode == "custom")
            {
                primary = inspection.Configured;
                if (primary != null) source = "custom";
            }
            else if (config.ProxyMode == "proxybridge")
            {
                source = "proxybridge";
                if (bridge != null && bridge.Running && !bridge.HasAuth) primary = bridge.Endpoint;
            }
            else if (config.ProxyMode == "auto")
            {
                if (system != null)
                {
                    primary = system;
                    source = "system";
                }
                else if (bridge != null && bridge.Running && !bridge.HasAuth && bridge.Endpoint != null)
                {
                    primary = bridge.Endpoint;
                    source = "proxybridge";
                }
                else if (tun != null && tun.Active)
                {
                    source = "tun";
                }
            }
            else
            {
                primary = system;
                if (primary != null) source = "system";
            }
            status.PrimarySource = source;

            if (primary != null)
            {
                status.PrimaryEndpoint = primary.Address;
                status.PrimaryPort = primary.Port;
                status.PrimaryType = primary.Scheme;
                status.PrimaryListening = inspection.IsListening(primary);
                TcpOwner owner = inspection.OwnerOf(primary);
                if (owner != null)
                {
                    status.PrimaryProcessId = owner.ProcessId;
                    status.ClientName = FriendlyName(owner.ProcessId, ProcessName(owner.ProcessId));
                }
            }
            else if (source == "tun" && tun != null && tun.Active)
            {
                status.PrimaryType = "tun";
                status.PrimaryListening = true;
                if (!string.IsNullOrEmpty(tun.ClientName)) status.ClientName = tun.ClientName;
            }
            return inspection;
        }

        private ProxyInspection ReadSettings(AppConfig config)
        {
            var status = new ProxyStatusInfo
            {
                Mode = config.ProxyMode
            };
            string server = "";
            string overrides = "";
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(InternetSettings))
            {
                if (key != null)
                {
                    status.SystemEnabled = object.Equals(key.GetValue("ProxyEnable"), 1);
                    server = key.GetValue("ProxyServer") as string ?? "";
                    overrides = key.GetValue("ProxyOverride") as string ?? "";
                    status.AutoConfigEnabled = !string.IsNullOrWhiteSpace(key.GetValue("AutoConfigURL") as string);
                    status.AutoDetectEnabled = object.Equals(key.GetValue("AutoDetect"), 1);
                    using (RegistryKey connections = key.OpenSubKey("Connections"))
                    {
                        byte[] settings = connections == null ? null : connections.GetValue("DefaultConnectionSettings") as byte[];
                        if (settings != null && settings.Length >= 12) status.AutoDetectEnabled |= (settings[8] & 8) != 0;
                    }
                }
            }
            status.ProxyOverride = overrides.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry.Trim()).Where(entry => entry.Length > 0 && entry.Length <= 128 &&
                    !entry.Contains("@") && !entry.Any(char.IsControl)).Take(64).ToArray();
            ProxyEndpoint configured = config.ProxyMode == "custom" ? ProxyEndpoint.Parse(config.CustomProxyUrl, null) : null;
            bool inspectLocal = config.ProxyMode != "direct" && (config.ProxyMode != "custom" ||
                (configured != null && configured.IsLoopback));
            IWebProxy automatic = config.ProxyMode != "direct" && (status.AutoConfigEnabled || status.AutoDetectEnabled)
                ? WebRequest.GetSystemWebProxy() : null;
            if (automatic != null) automatic.Credentials = null;
            return new ProxyInspection(status, inspectLocal ? TcpOwner.ReadListeners() : null, ParseProxyServer(server),
                configured, inspectLocal ? ReadProxyBridge() : null,
                config.ProxyMode == "auto" ? TunDetector.Detect() : null, automatic, automaticGate, status.ProxyOverride);
        }

        internal static Dictionary<string, ProxyEndpoint> ParseProxyServer(string server)
        {
            var endpoints = new Dictionary<string, ProxyEndpoint>(StringComparer.OrdinalIgnoreCase);
            foreach (string item in (server ?? "").Split(';'))
            {
                int split = item.IndexOf('=');
                string key = split >= 0 ? item.Substring(0, split).Trim().ToLowerInvariant() : "*";
                if (key == "socks5") key = "socks";
                if (key != "*" && key != "http" && key != "https" && key != "socks") continue;
                ProxyEndpoint endpoint = ProxyEndpoint.Parse(item.Substring(split + 1), key == "socks" ? "socks5" : "http");
                if (endpoint != null) endpoints[key] = endpoint;
            }
            return endpoints;
        }

        internal async Task<string> GetNodeAsync(ProxyInspection inspection, AppConfig config, CancellationToken token)
        {
            if (!config.DetectClientNodeName || inspection.Listeners == null || config.ProxyMode == "direct") return null;
            int? processId = inspection.Status.PrimaryProcessId;
            if (!processId.HasValue) return null;
            string processName = ProcessName(processId.Value).ToLowerInvariant();
            if (!processName.Contains("clash") && !processName.Contains("mihomo")) return null;
            // Only try known controller ports already owned by the detected local process.
            TcpOwner[] controllers = inspection.Listeners.Where(item => item.ProcessId == processId.Value &&
                (item.Port == 9090 || item.Port == 9097) && item.MatchesLoopback(null)).ToArray();
            if (controllers.Length == 0) return null;
            string key = processId.Value.ToString(CultureInfo.InvariantCulture) + "/" + processName;
            if (key == nodeCacheKey && DateTime.UtcNow < nextNodeLookup) return cachedNode;
            nodeCacheKey = key;
            cachedNode = null;
            nextNodeLookup = DateTime.UtcNow.AddSeconds(60);
            foreach (TcpOwner owner in controllers)
            {
                string host = owner.Address.AddressFamily == AddressFamily.InterNetworkV6 ? "::1" : "127.0.0.1";
                var baseUri = new Uri("http://" + ProxyEndpoint.Authority(host, owner.Port));
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    budget.CancelAfter(700);
                    try
                    {
                        var version = await ControllerObject(baseUri, "/version", budget.Token).ConfigureAwait(false);
                        if (version == null || !version.ContainsKey("version")) continue;
                        var group = await ControllerObject(baseUri, "/proxies/GLOBAL", budget.Token).ConfigureAwait(false);
                        var seen = new HashSet<string>(StringComparer.Ordinal) { "GLOBAL" };
                        for (int depth = 0; group != null && depth < 4; depth++)
                        {
                            object selection;
                            if (!group.TryGetValue("now", out selection)) break;
                            string name = selection as string;
                            if (!SafeNodeName(name) || !seen.Add(name)) break;
                            if (name == "DIRECT" || name.StartsWith("REJECT", StringComparison.Ordinal)) break;
                            cachedNode = name;
                            if (depth < 3)
                                group = await ControllerObject(baseUri, "/proxies/" + Uri.EscapeDataString(name),
                                    budget.Token).ConfigureAwait(false);
                        }
                        if (cachedNode != null) return cachedNode;
                    }
                    catch (Exception ex)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!(ex is OperationCanceledException || ex is System.IO.IOException || ex is WebException ||
                            ex is ArgumentException || ex is InvalidOperationException || ex is SocketException)) throw;
                    }
                }
            }
            return cachedNode;
        }

        private static bool SafeNodeName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 80 &&
                !name.Any(char.IsControl) && name.IndexOfAny(new[] { '/', '\\', '@', '?', '#', '=', ':' }) < 0 &&
                !name.Equals(".", StringComparison.Ordinal) && !name.Equals("..", StringComparison.Ordinal);
        }

        private static async Task<Dictionary<string, object>> ControllerObject(Uri baseUri, string path, CancellationToken token)
        {
            var route = new ProxyRoute(null, null, "direct");
            using (OutboundResponse response = await OutboundHttp.OpenAsync(new Uri(baseUri, path), "GET", route, token).ConfigureAwait(false))
            {
                if (response.StatusCode != 200) return null;
                byte[] body = await response.ReadBodyAsync(32 * 1024, false, token).ConfigureAwait(false);
                if (body == null) return null;
                return ConfigStore.Serializer().DeserializeObject(Encoding.UTF8.GetString(body)) as Dictionary<string, object>;
            }
        }

        private static string ProcessName(int processId)
        {
            try { using (Process process = Process.GetProcessById(processId)) return process.ProcessName; }
            catch (ArgumentException) { return ""; }
            catch (InvalidOperationException) { return ""; }
            catch (System.ComponentModel.Win32Exception) { return ""; }
        }

        private static string ProcessPath(int processId)
        {
            try
            {
                using (Process process = Process.GetProcessById(processId))
                {
                    return process.MainModule != null ? (process.MainModule.FileName ?? "") : "";
                }
            }
            catch (ArgumentException) { return ""; }
            catch (InvalidOperationException) { return ""; }
            catch (System.ComponentModel.Win32Exception) { return ""; }
        }

        private static string FriendlyName(int processId, string processName)
        {
            string name = processName ?? "";
            if (name.IndexOf("mihomo", StringComparison.OrdinalIgnoreCase) >= 0) return "Mihomo · " + name;
            if (name.IndexOf("clash", StringComparison.OrdinalIgnoreCase) >= 0) return "Clash · " + name;
            if (name.IndexOf("sing-box", StringComparison.OrdinalIgnoreCase) >= 0) return "sing-box";
            if (name.Equals("xray", StringComparison.OrdinalIgnoreCase)) return "Xray";
            if (name.Equals("v2ray", StringComparison.OrdinalIgnoreCase)) return "V2Ray";
            string path = ProcessPath(processId);
            if (path.IndexOf("sakuracat", StringComparison.OrdinalIgnoreCase) >= 0)
                return name.Length > 0 ? "SakuraCat · " + name : "SakuraCat";
            if (path.IndexOf("flclash", StringComparison.OrdinalIgnoreCase) >= 0) return "FlClash";
            if (path.IndexOf("v2rayn", StringComparison.OrdinalIgnoreCase) >= 0) return "v2rayN";
            return name;
        }

        private static ProxyBridgeInfo ReadProxyBridge()
        {
            var info = new ProxyBridgeInfo { Running = HasProcess("ProxyBridge") || HasProcess("ProxyBridgeSvc") };
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ProxyBridge");
                string settingsPath = Path.Combine(dir, "settings.json");
                lock (BridgeCacheGate)
                {
                    DateTime settingsUtc = File.GetLastWriteTimeUtc(settingsPath);
                    if (cachedBridge != null && cachedBridge.Running == info.Running && settingsUtc == bridgeSettingsUtc &&
                        (bridgeProfilePath == null || File.GetLastWriteTimeUtc(bridgeProfilePath) == bridgeProfileUtc))
                        return cachedBridge;

                    string profilePath;
                    DateTime profileUtc;
                    LoadProxyBridge(info, dir, settingsPath, out profilePath, out profileUtc);
                    cachedBridge = info;
                    bridgeSettingsUtc = settingsUtc;
                    bridgeProfilePath = profilePath;
                    bridgeProfileUtc = profileUtc;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.Security.SecurityException) { }
            return info;
        }

        private static void LoadProxyBridge(ProxyBridgeInfo info, string dir, string settingsPath,
            out string profilePath, out DateTime profileUtc)
        {
            profilePath = null;
            profileUtc = DateTime.MinValue;
            Dictionary<string, object> settings = ReadSmallJson(settingsPath, 128 * 1024);
            if (settings == null) return;

            object rawProfile;
            if (!settings.TryGetValue("ActiveProfileName", out rawProfile)) return;
            string profileName = rawProfile as string;
            if (string.IsNullOrWhiteSpace(profileName)) return;
            profileName = profileName.Trim();
            if (profileName.Length > 128 || profileName.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
                profileName.Contains("..") || profileName.Any(char.IsControl) ||
                profileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return;

            info.ProfileName = profileName;
            profilePath = Path.Combine(dir, "profiles", profileName + ".pbprofile");
            profileUtc = File.GetLastWriteTimeUtc(profilePath);
            Dictionary<string, object> profile = ReadSmallJson(profilePath, 512 * 1024);
            if (profile == null) return;

            int? preferredId = null;
            object rawRules;
            if (profile.TryGetValue("ProxyRules", out rawRules))
            {
                var rules = rawRules as IEnumerable;
                if (rules != null)
                {
                    foreach (object item in rules)
                    {
                        var rule = item as Dictionary<string, object>;
                        if (rule == null) continue;
                        object enObj, actObj;
                        bool enabled = rule.TryGetValue("IsEnabled", out enObj) && enObj is bool && (bool)enObj;
                        string action = rule.TryGetValue("Action", out actObj) ? actObj as string : null;
                        if (!enabled || !string.Equals(action, "PROXY", StringComparison.OrdinalIgnoreCase)) continue;
                        info.EnabledRuleCount++;
                        if (!preferredId.HasValue)
                        {
                            object cidObj;
                            int cid;
                            if (rule.TryGetValue("ProxyConfigId", out cidObj) && TryParseInt(cidObj, out cid))
                                preferredId = cid;
                        }
                    }
                }
            }

            object rawConfigs;
            if (!profile.TryGetValue("ProxyConfigs", out rawConfigs)) return;
            var configs = rawConfigs as IEnumerable;
            if (configs == null) return;

            Dictionary<string, object> selected = null, idOne = null, first = null;
            foreach (object item in configs)
            {
                var cfg = item as Dictionary<string, object>;
                if (cfg == null) continue;
                if (first == null) first = cfg;
                object idObj;
                int id;
                if (cfg.TryGetValue("Id", out idObj) && TryParseInt(idObj, out id))
                {
                    if (preferredId.HasValue && id == preferredId.Value) { selected = cfg; break; }
                    if (id == 1 && idOne == null) idOne = cfg;
                }
            }
            if (selected == null) selected = idOne ?? first;
            if (selected == null) return;

            object userObj, passObj;
            bool hasUser = selected.TryGetValue("Username", out userObj) && !string.IsNullOrEmpty(userObj as string);
            bool hasPass = selected.TryGetValue("Password", out passObj) && !string.IsNullOrEmpty(passObj as string);
            info.HasAuth = hasUser || hasPass;

            object nameObj, typeObj, hostObj, portObj;
            if (selected.TryGetValue("Name", out nameObj))
            {
                string upName = (nameObj as string ?? "").Trim();
                if (upName.Length > 0 && upName.Length <= 80 && !upName.Any(char.IsControl))
                    info.UpstreamName = upName;
            }

            string rawType = selected.TryGetValue("Type", out typeObj) ? (typeObj as string ?? "").Trim().ToUpperInvariant() : "";
            string scheme = (rawType == "SOCKS5" || rawType == "SOCKS") ? "socks5" :
                rawType == "HTTP" ? "http" : rawType == "HTTPS" ? "https" : null;
            string host = ConfigStore.ValidHost(selected.TryGetValue("Host", out hostObj) ? hostObj as string : null);
            int port;
            if (scheme != null && host.Length > 0 && selected.TryGetValue("Port", out portObj) &&
                TryParseInt(portObj, out port) && port >= 1 && port <= 65535)
            {
                info.Endpoint = new ProxyEndpoint(scheme, host, port);
            }
        }

        private static bool HasProcess(string name)
        {
            Process[] list = null;
            try
            {
                list = Process.GetProcessesByName(name);
                return list != null && list.Length > 0;
            }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
            finally
            {
                if (list != null)
                {
                    for (int i = 0; i < list.Length; i++) list[i].Dispose();
                }
            }
        }

        private static Dictionary<string, object> ReadSmallJson(string path, int maxBytes)
        {
            if (!File.Exists(path)) return null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (stream.Length > maxBytes) return null;
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    return ConfigStore.Serializer().DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                }
            }
        }

        private static bool TryParseInt(object value, out int result)
        {
            if (value is int) { result = (int)value; return true; }
            if (value is long)
            {
                long l = (long)value;
                if (l >= int.MinValue && l <= int.MaxValue) { result = (int)l; return true; }
            }
            if (value is decimal)
            {
                decimal d = (decimal)value;
                if (d >= int.MinValue && d <= int.MaxValue && decimal.Truncate(d) == d) { result = (int)d; return true; }
            }
            string s = value as string;
            if (s != null) return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
            result = 0;
            return false;
        }
    }

    internal sealed class TcpOwner
    {
        internal IPAddress Address;
        internal int Port;
        internal int ProcessId;

        internal bool MatchesLoopback(IPAddress requested)
        {
            IPAddress address = Address.IsIPv4MappedToIPv6 ? Address.MapToIPv4() : Address;
            if (address.Equals(IPAddress.IPv6Any)) return true;
            if (requested != null && requested.IsIPv4MappedToIPv6) requested = requested.MapToIPv4();
            if (address.Equals(IPAddress.Any))
                return requested == null || requested.AddressFamily == AddressFamily.InterNetwork;
            return IPAddress.IsLoopback(address) && (requested == null || address.Equals(requested));
        }

        internal static TcpOwner[] ReadListeners()
        {
            var owners = new List<TcpOwner>();
            bool ipv4 = Read(2, 24, 4, 8, 20, owners);
            bool ipv6 = Read(23, 56, 0, 20, 52, owners);
            if (!ipv4 || (!ipv6 && Socket.OSSupportsIPv6)) return null;
            return owners.ToArray();
        }

        private static bool Read(int family, int stride, int addressOffset, int portOffset, int pidOffset, List<TcpOwner> owners)
        {
            const uint InsufficientBuffer = 122;
            int size = 0;
            uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0);
            for (int attempt = 0; attempt < 3 && result == InsufficientBuffer; attempt++)
            {
                int capacity = size;
                IntPtr buffer = Marshal.AllocHGlobal(capacity);
                try
                {
                    result = GetExtendedTcpTable(buffer, ref size, false, family, 3, 0);
                    if (result != 0) continue;
                    int count = Marshal.ReadInt32(buffer);
                    if (count < 0 || count > (capacity - 4) / stride) return false;
                    for (int i = 0; i < count; i++)
                    {
                        int row = 4 + i * stride;
                        var address = new byte[family == 2 ? 4 : 16];
                        Marshal.Copy(IntPtr.Add(buffer, row + addressOffset), address, 0, address.Length);
                        owners.Add(new TcpOwner
                        {
                            Address = family == 2 ? new IPAddress(address) :
                                new IPAddress(address, (uint)Marshal.ReadInt32(buffer, row + 16)),
                            Port = (Marshal.ReadByte(buffer, row + portOffset) << 8) | Marshal.ReadByte(buffer, row + portOffset + 1),
                            ProcessId = Marshal.ReadInt32(buffer, row + pidOffset)
                        });
                    }
                    return true;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return result == 0;
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort,
            int family, int tableClass, uint reserved);
    }

    internal static class TunDetector
    {
        private static readonly string[] ExcludedKeywords =
        {
            "vmware", "virtualbox", "vbox", "hyper-v", "vethernet", "wsl", "docker",
            "bluetooth", "teredo", "isatap", "6to4", "kernel debug", "loopback",
            "npcap", "tailscale", "zerotier", "hamachi", "radmin", "parsec"
        };

        private static readonly string[] DriverKeywords =
        {
            "wintun", "sing-tun", "tap-windows", "tap-win", "wireguard", "openvpn",
            "mihomo", "clash", "flclash", "sakuracat", "sakura", "hiddify",
            "nekoray", "nekobox", "karing", "v2rayn", "sing-box", "utun"
        };

        private static readonly string[] ExactOrPrefixNames =
        {
            "meta", "clash", "mihomo", "sing-tun", "sing-box", "flclash", "sakura",
            "wintun", "tun", "utun", "hiddify", "nekobox", "karing"
        };

        private static readonly KeyValuePair<string, string>[] KnownTunClients =
        {
            new KeyValuePair<string, string>("verge-mihomo", "Clash Verge"),
            new KeyValuePair<string, string>("clash-verge", "Clash Verge"),
            new KeyValuePair<string, string>("mihomo", "Mihomo"),
            new KeyValuePair<string, string>("flclash", "FlClash"),
            new KeyValuePair<string, string>("clash", "Clash"),
            new KeyValuePair<string, string>("sing-box", "sing-box"),
            new KeyValuePair<string, string>("v2rayn", "v2rayN"),
            new KeyValuePair<string, string>("com.sakuracat.app", "SakuraCat"),
            new KeyValuePair<string, string>("sakuracat", "SakuraCat"),
            new KeyValuePair<string, string>("hiddify", "Hiddify"),
            new KeyValuePair<string, string>("nekobox", "NekoBox"),
            new KeyValuePair<string, string>("karing", "Karing")
        };

        private static readonly object CacheGate = new object();
        private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(10);
        private static TunInfo cachedTun;
        private static DateTime cachedTunUtc = DateTime.MinValue;

        internal static void InvalidateCache()
        {
            lock (CacheGate) cachedTunUtc = DateTime.MinValue;
        }

        internal static TunInfo Detect()
        {
            DateTime nowUtc = DateTime.UtcNow;
            lock (CacheGate)
            {
                if (cachedTunUtc != DateTime.MinValue && (nowUtc - cachedTunUtc) < CacheTtl)
                    return cachedTun;
            }
            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (NetworkInformationException) { return null; }
            if (nics == null || nics.Length == 0) return null;

            bool routesAvailable;
            HashSet<uint> defaultRouteIfs = ReadDefaultRouteInterfaces(out routesAvailable);

            TunInfo best = null;
            int bestScore = -1;
            for (int i = 0; i < nics.Length; i++)
            {
                NetworkInterface nic = nics[i];
                if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                string name = (nic.Name ?? "").Trim();
                string desc = (nic.Description ?? "").Trim();
                int score = EvaluateCandidate(name, desc, nic, defaultRouteIfs, routesAvailable);
                if (score <= bestScore) continue;

                string ipv4 = FirstIpv4Address(nic);
                bestScore = score;
                best = new TunInfo
                {
                    Active = true,
                    InterfaceName = name.Length > 0 ? name : (desc.Length > 0 ? desc : "TUN"),
                    Description = desc,
                    Address = ipv4
                };
            }

            if (best != null)
                best.ClientName = DetectRunningClientName();
            lock (CacheGate)
            {
                cachedTun = best;
                cachedTunUtc = DateTime.UtcNow;
            }
            return best;
        }

        internal static int EvaluateCandidate(string name, string desc, NetworkInterface nic,
            HashSet<uint> defaultRouteIfs, bool routesAvailable)
        {
            if (ContainsAny(name, ExcludedKeywords) || ContainsAny(desc, ExcludedKeywords)) return -1;

            bool driverHit = ContainsAny(name, DriverKeywords) || ContainsAny(desc, DriverKeywords) || MatchesTunName(name);
            if (!driverHit) return -1;

            IPInterfaceProperties ipProps = null;
            try { ipProps = nic.GetIPProperties(); }
            catch (NetworkInformationException) { return -1; }
            if (ipProps == null) return -1;

            bool hasFakeIp = false;
            bool hasIpv4 = false;
            for (int i = 0; i < ipProps.UnicastAddresses.Count; i++)
            {
                IPAddress addr = ipProps.UnicastAddresses[i].Address;
                if (addr == null || addr.AddressFamily != AddressFamily.InterNetwork) continue;
                hasIpv4 = true;
                byte[] b = addr.GetAddressBytes();
                if (b.Length == 4 && b[0] == 198 && (b[1] == 18 || b[1] == 19))
                    hasFakeIp = true;
            }
            if (!hasIpv4) return -1;

            bool hasDefaultRoute = false;
            try
            {
                IPv4InterfaceProperties v4 = ipProps.GetIPv4Properties();
                if (v4 != null && defaultRouteIfs != null && defaultRouteIfs.Contains((uint)v4.Index))
                    hasDefaultRoute = true;
            }
            catch (NetworkInformationException) { }

            bool hasGateway = ipProps.GatewayAddresses != null && ipProps.GatewayAddresses.Count > 0;
            if (routesAvailable)
            {
                if (!hasDefaultRoute && !hasFakeIp) return -1;
            }
            else if (!hasFakeIp && !hasGateway)
            {
                return -1;
            }

            int score = 10;
            if (hasDefaultRoute) score += 40;
            if (hasFakeIp) score += 35;
            if (ContainsAny(desc, new[] { "wintun", "sing-tun" }) || MatchesProxyBrand(name, desc)) score += 15;
            return score;
        }

        private static bool MatchesTunName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string low = name.ToLowerInvariant();
            for (int i = 0; i < ExactOrPrefixNames.Length; i++)
            {
                string p = ExactOrPrefixNames[i];
                if (low == p) return true;
                if (low.StartsWith(p, StringComparison.Ordinal) && low.Length > p.Length)
                {
                    char next = low[p.Length];
                    if (next == ' ' || next == '-' || next == '_' || (next >= '0' && next <= '9')) return true;
                }
            }
            return false;
        }

        private static bool MatchesProxyBrand(string name, string desc)
        {
            string[] brands = { "meta", "mihomo", "clash", "sing-tun", "sing-box", "flclash", "sakura", "hiddify", "nekobox", "karing" };
            return ContainsAny(name, brands) || ContainsAny(desc, brands);
        }

        private static bool ContainsAny(string text, string[] keywords)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < keywords.Length; i++)
            {
                if (text.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string FirstIpv4Address(NetworkInterface nic)
        {
            try
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                if (props == null) return "";
                for (int i = 0; i < props.UnicastAddresses.Count; i++)
                {
                    IPAddress addr = props.UnicastAddresses[i].Address;
                    if (addr != null && addr.AddressFamily == AddressFamily.InterNetwork)
                        return addr.ToString();
                }
            }
            catch (NetworkInformationException) { }
            return "";
        }

        private static string DetectRunningClientName()
        {
            try
            {
                Process[] all = Process.GetProcesses();
                try
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < all.Length; i++)
                    {
                        try { names.Add(all[i].ProcessName); }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                    for (int i = 0; i < KnownTunClients.Length; i++)
                    {
                        if (names.Contains(KnownTunClients[i].Key)) return KnownTunClients[i].Value;
                    }
                }
                finally
                {
                    for (int i = 0; i < all.Length; i++) all[i].Dispose();
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return "";
        }

        internal static HashSet<uint> ReadDefaultRouteInterfaces(out bool available)
        {
            IPAddress ignored;
            return ReadDefaultRoutes(out available, out ignored);
        }

        // Native MIB_IF_ROW2 (Windows x64). Only use InterfaceIndex and the hardware/filter flags.
        [StructLayout(LayoutKind.Explicit, Size = 1352)]
        private struct InterfaceRow
        {
            [FieldOffset(8)] public uint Index;
            [FieldOffset(1152)] public byte Flags;
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetIfEntry2(ref InterfaceRow row);

        private static bool GatewayCandidate(int routeCount, IPAddress gateway)
        {
            return routeCount == 1 && gateway != null && gateway.AddressFamily == AddressFamily.InterNetwork &&
                gateway.GetAddressBytes()[0] > 0 && gateway.GetAddressBytes()[0] < 224 && !IPAddress.IsLoopback(gateway);
        }

        private static bool PhysicalAdapter(byte flags, string label)
        {
            return (flags & 3) == 1 && !ContainsAny(label, ExcludedKeywords) && !ContainsAny(label, DriverKeywords) &&
                !ContainsAny(label, new[] { "virtual", "vpn", "tunnel", "tap-", "tun-" }) &&
                !Regex.IsMatch(label, @"\b(tun|tap)\d*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static IPAddress SinglePhysicalGateway()
        {
            bool available;
            IPAddress gateway;
            HashSet<uint> routes = ReadDefaultRoutes(out available, out gateway);
            if (!available || !GatewayCandidate(routes.Count, gateway)) return null;
            var row = new InterfaceRow { Index = routes.First() };
            if (GetIfEntry2(ref row) != 0) return null;
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                     nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) ||
                    !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
                IPInterfaceProperties properties = nic.GetIPProperties();
                IPv4InterfaceProperties ipv4 = properties.GetIPv4Properties();
                if (ipv4 == null || ipv4.Index != row.Index) continue;
                string label = nic.Name + " " + nic.Description;
                if (!PhysicalAdapter(row.Flags, label)) return null;
                IPAddress[] hops = properties.GatewayAddresses.Select(g => g.Address)
                    .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork).ToArray();
                return hops.Length == 1 && gateway.Equals(hops[0]) ? gateway : null;
            }
            return null;
        }

        private static HashSet<uint> ReadDefaultRoutes(out bool available, out IPAddress gateway)
        {
            gateway = null;
            available = false;
            var result = new HashSet<uint>();
            const uint InsufficientBuffer = 122;
            const int RowSize = 56;
            uint halfMask = BitConverter.IsLittleEndian ? 0x00000080u : 0x80000000u;

            int size = 0;
            uint status = GetIpForwardTable(IntPtr.Zero, ref size, false);
            for (int attempt = 0; attempt < 3 && status == InsufficientBuffer; attempt++)
            {
                int capacity = size;
                IntPtr buffer = Marshal.AllocHGlobal(capacity);
                try
                {
                    status = GetIpForwardTable(buffer, ref size, false);
                    if (status != 0) continue;
                    int count = Marshal.ReadInt32(buffer);
                    if (count < 0 || count > (capacity - 4) / RowSize) return result;
                    var lowHalf = new HashSet<uint>();
                    var highHalf = new HashSet<uint>();
                    int defaultCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int row = 4 + i * RowSize;
                        uint dest = (uint)Marshal.ReadInt32(buffer, row);
                        uint mask = (uint)Marshal.ReadInt32(buffer, row + 4);
                        uint ifIndex = (uint)Marshal.ReadInt32(buffer, row + 16);
                        if (dest == 0 && mask == 0)
                        {
                            result.Add(ifIndex);
                            defaultCount++;
                            gateway = new IPAddress((long)(uint)Marshal.ReadInt32(buffer, row + 12));
                        }
                        else if (mask == halfMask)
                        {
                            if (dest == 0) lowHalf.Add(ifIndex);
                            else if (dest == halfMask) highHalf.Add(ifIndex);
                        }
                    }
                    foreach (uint idx in lowHalf)
                    {
                        if (highHalf.Contains(idx)) result.Add(idx);
                    }
                    if (defaultCount != 1 || lowHalf.Count != 0 || highHalf.Count != 0) gateway = null;
                    available = true;
                    return result;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return result;
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetIpForwardTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order);
    }
}
