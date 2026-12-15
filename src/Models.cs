using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NetPulse
{
    public sealed class AppConfig
    {
        public bool AutoStart { get; set; }
        public int IntervalSeconds { get; set; }
        public int ActiveIntervalSeconds { get; set; }
        public int SlowLatencyMs { get; set; }
        public int WakeGraceSeconds { get; set; }
        public string ProxyMode { get; set; }
        public string CustomProxyUrl { get; set; }
        public bool DetectClientNodeName { get; set; }
        public bool DetectProxyRegion { get; set; }
        public bool AllowPublicFaviconFallback { get; set; }
        public bool OrbEnabled { get; set; }
        public string OrbPlacement { get; set; }
        public string OrbShape { get; set; }
        public double OrbOpacity { get; set; }
        public bool OrbAutoHideEdge { get; set; }
        public int OrbAutoHideDelayMs { get; set; }
        public bool OrbHideOnFullscreen { get; set; }
        public bool OrbLockPosition { get; set; }
        public int OrbX { get; set; }
        public int OrbY { get; set; }
        public bool OrbHasAnchor { get; set; }
        public string OrbDockEdge { get; set; }
        public double OrbAnchorRx { get; set; }
        public double OrbAnchorRy { get; set; }
        public string OrbMonitorPath { get; set; }
        public string Theme { get; set; }
        public string Accent { get; set; }
        public string ColorMode { get; set; }
        public bool ReducedMotion { get; set; }
        public List<ProbeTarget> Targets { get; set; }

        public static readonly int[] Intervals = { 5, 10, 15, 30, 60, 120, 300 };
        public static readonly int[] ActiveIntervals = { 0, 2, 3, 5, 10, -1 };

        public AppConfig()
        {
            AutoStart = false;
            IntervalSeconds = 10;
            ActiveIntervalSeconds = 3;
            SlowLatencyMs = 1200;
            WakeGraceSeconds = 12;
            ProxyMode = "auto";
            CustomProxyUrl = "";
            DetectClientNodeName = true;
            DetectProxyRegion = true;
            AllowPublicFaviconFallback = false;
            OrbEnabled = true;
            OrbPlacement = "taskbar";
            OrbShape = "orb";
            OrbOpacity = 0.92;
            OrbAutoHideEdge = true;
            OrbAutoHideDelayMs = 800;
            OrbHideOnFullscreen = true;
            OrbLockPosition = false;
            ResetOrbPosition();
            Theme = "aurora";
            Accent = "blue";
            ColorMode = "system";
            ReducedMotion = false;
            Targets = ProbeTarget.Presets();
        }

        internal void ResetOrbPosition()
        {
            OrbX = OrbY = -1;
            OrbHasAnchor = false;
            OrbDockEdge = "none";
            OrbAnchorRx = OrbAnchorRy = -1;
            OrbMonitorPath = "";
        }
    }

    public sealed class ProbeTarget
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Method { get; set; }
        public string Channel { get; set; }
        public string ValidStatusCodes { get; set; }
        public int TimeoutMs { get; set; }
        public bool IsBuiltin { get; set; }
        public bool Enabled { get; set; }
        public bool IncludeInOverall { get; set; }

        public ProbeTarget()
        {
            Method = "HEAD";
            Channel = "proxy";
            ValidStatusCodes = "200,204,301,302";
            TimeoutMs = 5000;
            Enabled = true;
            IncludeInOverall = true;
        }

        internal bool Accepts(int code)
        {
            return ValidStatusCodes.Split(',').Contains(code.ToString(CultureInfo.InvariantCulture));
        }

        internal static List<ProbeTarget> Presets()
        {
            return new List<ProbeTarget>
            {
                Preset("google", "Google", "https://www.google.com/generate_204", "GET", "204,200", true, 4500),
                Preset("antigravity", "Antigravity", "https://daily-cloudcode-pa.googleapis.com", "HEAD", "200,204,301,302,400,401,403,404,405", false, 5000),
                Preset("chatgpt", "ChatGPT", "https://api.openai.com/v1/models", "GET", "200,401,403,429", true, 5000),
                Preset("claude", "Claude", "https://api.anthropic.com/v1/messages", "HEAD", "200,400,401,403,405,429", false, 6500),
                Preset("grok", "Grok", "https://api.x.ai/v1/models", "GET", "200,401,403,404,405,429", false, 5500),
                Preset("baidu", "Baidu", "https://www.baidu.com", "HEAD", "200,301,302", true, 4000, "direct"),
                Preset("github", "GitHub", "https://api.github.com", "HEAD", "200,301,302,403"),
                Preset("youtube", "YouTube", "https://www.youtube.com/generate_204", "GET", "204,200"),
                Preset("x", "X", "https://x.com", "HEAD", "200,301,302,403"),
                Preset("facebook", "Facebook", "https://www.facebook.com", "HEAD", "200,301,302,400,403"),
                Preset("netflix", "Netflix", "https://www.netflix.com", "HEAD", "200,301,302,403"),
                Preset("discord", "Discord", "https://discord.com/api/v10/gateway", "GET", "200,401,403"),
                Preset("telegram", "Telegram", "https://api.telegram.org", "HEAD", "200,301,302,404"),
                Preset("reddit", "Reddit", "https://www.reddit.com", "HEAD", "200,301,302,403"),
                Preset("spotify", "Spotify", "https://open.spotify.com", "HEAD", "200,301,302"),
                Preset("twitch", "Twitch", "https://www.twitch.tv", "HEAD", "200,301,302"),
                Preset("gemini", "Gemini", "https://gemini.google.com", "HEAD", "200,301,302,403")
            };
        }

        private static ProbeTarget Preset(string id, string name, string url, string method, string codes,
            bool enabled = false, int timeout = 5000, string channel = "proxy")
        {
            return new ProbeTarget
            {
                Id = id, Name = name, Url = url, Method = method, Channel = channel, ValidStatusCodes = codes,
                TimeoutMs = timeout, Enabled = enabled, IsBuiltin = true
            };
        }
    }

    public sealed class ProxyStatusInfo
    {
        public string Mode { get; set; }
        public bool SystemEnabled { get; set; }
        public bool AutoConfigEnabled { get; set; }
        public bool AutoDetectEnabled { get; set; }
        public string SystemEndpoint { get; set; }
        public string[] ProxyOverride { get; set; }
        public string PrimaryEndpoint { get; set; }
        public string PrimarySource { get; set; }
        public string PrimaryType { get; set; }
        public int? PrimaryPort { get; set; }
        public bool? PrimaryListening { get; set; }
        public int? PrimaryProcessId { get; set; }
        public string ClientName { get; set; }
        public string NodeName { get; set; }
        public bool ProxyBridgeRunning { get; set; }
        public string ProxyBridgeProfile { get; set; }
        public string ProxyBridgeEndpoint { get; set; }
        public string ProxyBridgeUpstreamName { get; set; }
        public int ProxyBridgeRuleCount { get; set; }
        public bool ProxyBridgeHasAuth { get; set; }
        public bool TunActive { get; set; }
        public string TunInterfaceName { get; set; }
        public string TunDescription { get; set; }
        public string TunAddress { get; set; }
        public string EgressCountryCode { get; set; }
        public string EgressCountryName { get; set; }
        public string EgressColo { get; set; }
    }

    public sealed class TargetProbeResult
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Channel { get; set; }
        public string Route { get; set; }
        public string ResolvedEndpoint { get; set; }
        public bool FromCache { get; set; }
        public bool Success { get; set; }
        public int? HttpStatus { get; set; }
        public int LatencyMs { get; set; }
        public int? ResolveMs { get; set; }
        public int? ConnectMs { get; set; }
        public int? TunnelMs { get; set; }
        public int? TlsMs { get; set; }
        public int? ResponseMs { get; set; }
        public string ErrorCode { get; set; }
        public string Error { get; set; }
        internal string FailureStage { get; set; }
        internal bool IsLocalProxy
        {
            get
            {
                ProxyEndpoint endpoint = ProxyEndpoint.Parse(ResolvedEndpoint, null);
                return endpoint != null && endpoint.IsLoopback;
            }
        }
        public string CheckedAtUtcIso { get; set; }
        public long EstimatedBytes { get; set; }

        internal static string RouteLabel(string route)
        {
            switch (route)
            {
                case "http": return "HTTP 代理";
                case "https": return "HTTPS 代理";
                case "socks5": return "SOCKS5";
                case "tun": return "TUN";
                case "bypass": return "规则直连";
                case "direct": return "直连";
                case "proxy": return "代理";
                default: return "未确定";
            }
        }
    }

    public sealed class ProbeSample
    {
        public int? LatencyMs { get; set; }
        public bool Success { get; set; }
    }

    public sealed class ProbeSnapshot
    {
        public string CheckedAtUtcIso { get; set; }
        public bool NetworkAvailable { get; set; }
        public ProxyStatusInfo Proxy { get; set; }
        public DiagnosisResult Diagnosis { get; set; }
        public List<TargetProbeResult> Results { get; set; }
        public Dictionary<string, ProbeSample[]> History { get; set; }
        public ProbeSample[] PrimaryHistory { get; set; }
        public int? PrimaryLatencyMs { get; set; }
        public string PrimaryTargetName { get; set; }
        public long ExtraProxyBytes { get; set; }
        internal long ProgressSequence;
        internal HashSet<string> PendingTargetIds;
    }

    public sealed class DiagnosisResult
    {
        public string Code { get; set; }
        public string Level { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public bool IsFailure { get; set; }

        internal static DiagnosisResult Create(string code, string level, string title, string detail, bool failure = false)
        {
            return new DiagnosisResult { Code = code, Level = level, Title = title, Detail = detail, IsFailure = failure };
        }

        internal static DiagnosisResult Paused()
        {
            return Create("paused", "paused", "检测已暂停", "可手动立即检测，或恢复定时检测。");
        }
    }

    // Only these projections may cross the incident storage boundary. No raw probe references.
    internal sealed class IncidentRecord
    {
        public int SchemaVersion { get; set; }
        public string Id { get; set; }
        public string State { get; set; }
        public string Category { get; set; }
        public string Confidence { get; set; }
        public string StartedUtcIso { get; set; }
        public string FirstRecoveredUtcIso { get; set; }
        public string ClosedUtcIso { get; set; }
        public string InterruptedReason { get; set; }
        public long DurationMs { get; set; }
        public int FailedRounds { get; set; }
        public string GatewayResult { get; set; }
        public List<IncidentSnapshot> Snapshots { get; set; }
        public List<IncidentChange> Changes { get; set; }
        public int OmittedChanges { get; set; }
        public bool Truncated { get; set; }

        // Published snapshots and change entries are immutable. Only their lists change.
        internal IncidentRecord Copy()
        {
            var copy = (IncidentRecord)MemberwiseClone();
            copy.Snapshots = new List<IncidentSnapshot>(Snapshots);
            copy.Changes = new List<IncidentChange>(Changes);
            return copy;
        }
    }

    internal sealed class IncidentChange
    {
        public string UtcIso { get; set; }
        public string Stage { get; set; }
    }

    internal sealed class IncidentSnapshot
    {
        public string Kind { get; set; }
        public string CheckedAtUtcIso { get; set; }
        public bool NetworkAvailable { get; set; }
        public bool? LocalListening { get; set; }
        public string ProxyPathKind { get; set; }
        public int ProxyTotal { get; set; }
        public int ProxyFailed { get; set; }
        public int DirectTotal { get; set; }
        public int DirectFailed { get; set; }
        public int UnexpectedHttp { get; set; }
        public List<IncidentTarget> Targets { get; set; }

        internal IncidentSnapshot Limit(int count)
        {
            var copy = (IncidentSnapshot)MemberwiseClone();
            copy.Targets = Targets.Take(count).ToList();
            return copy;
        }
    }

    internal sealed class IncidentTarget
    {
        public string PresetId { get; set; }
        public int CustomOrdinal { get; set; }
        public string Route { get; set; }
        public bool Success { get; set; }
        public string ErrorCode { get; set; }
        public string FailureStage { get; set; }
        public int? HttpStatus { get; set; }
        public int LatencyMs { get; set; }
        public int? ConnectMs { get; set; }
        public int? TunnelMs { get; set; }
        public int? TlsMs { get; set; }
        public int? ResponseMs { get; set; }
    }

    public sealed class EventLogItem
    {
        public string TimeUtcIso { get; set; }
        public string Level { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
    }
}
