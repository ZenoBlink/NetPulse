using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace NetPulse
{
    // All transitions run on the tray dispatcher. Only the optional ICMP work runs off-thread.
    internal sealed class IncidentTracker
    {
        private readonly Action<IncidentRecord> save;
        private readonly Action<Action> dispatch;
        private readonly Func<long> timestamp;
        private readonly Func<DateTime> utc;
        private readonly Dictionary<string, string> hosts = new Dictionary<string, string>();
        private List<ProbeTarget> targets;
        private IncidentSnapshot baseline, candidate;
        private IncidentRecord current;
        private string scope;
        private long started, lastPublished;
        private CancellationTokenSource gateway;
        private bool stopped, unpublishedStage;
        internal string State { get { return current != null ? current.State : candidate != null ? "Candidate" : "Normal"; } }

        internal IncidentTracker(Action<IncidentRecord> save, Action<Action> dispatch)
            : this(save, dispatch, Stopwatch.GetTimestamp, () => DateTime.UtcNow) { }

        internal IncidentTracker(Action<IncidentRecord> save, Action<Action> dispatch, Func<long> timestamp, Func<DateTime> utc)
        {
            this.save = save;
            this.dispatch = dispatch;
            this.timestamp = timestamp;
            this.utc = utc;
        }

        private static long Elapsed(long start, long now)
        {
            return Math.Max(0L, (long)Math.Round((now - start) * 1000.0 / Stopwatch.Frequency));
        }

        private static bool Responded(TargetProbeResult row)
        {
            return row.Success || row.HttpStatus.HasValue || row.ErrorCode == "http";
        }

        private static bool IsDirect(TargetProbeResult row)
        {
            return row.Route == "direct" || row.Route == "bypass";
        }

        private static bool IsProxy(TargetProbeResult row)
        {
            return row.Route == "http" || row.Route == "https" || row.Route == "socks5" || row.Route == "tun";
        }

        private static bool TransportFailure(TargetProbeResult row)
        {
            if (Responded(row) || row.FailureStage == "route") return false;
            switch (row.ErrorCode)
            {
                case "network": case "proxy": case "timeout": case "tls": case "dns": case "noListener": return true;
                default: return false;
            }
        }

        internal void Observe(ProbeSnapshot sample, AppConfig config)
        {
            if (stopped || sample == null || sample.PendingTargetIds != null || sample.Results == null ||
                sample.Results.Any(r => r == null || r.FromCache)) return;
            if (targets != config.Targets)
            {
                targets = config.Targets;
                hosts.Clear();
                foreach (ProbeTarget t in targets.Where(t => t.Enabled))
                    hosts[t.Id] = new Uri(t.Url).IdnHost.TrimEnd('.').ToLowerInvariant();
            }
            if (sample.Results.Count != hosts.Count || hosts.Count == 0 ||
                sample.Results.Any(r => !hosts.ContainsKey(r.Id)) ||
                sample.Results.Select(r => r.Id).Distinct().Count() != hosts.Count) return;

            bool filter = targets.Any(t => t.Enabled && t.IncludeInOverall);
            var included = new HashSet<string>(targets.Where(t => t.Enabled && (!filter || t.IncludeInOverall)).Select(t => t.Id));
            var rows = sample.Results.Where(r => included.Contains(r.Id)).ToList();
            var proxies = rows.Where(IsProxy).ToList();
            var direct = rows.Where(IsDirect).ToList();
            bool proxied = proxies.Count > 0;
            var path = proxied ? proxies : direct;
            // Compare actual per-target paths, including PAC choices, only in memory.
            string key = string.Join("\n", rows.Select(r => r.Id + "|" + r.Route + "|" + r.ResolvedEndpoint));
            if (scope != null && scope != key) Interrupt("route");
            scope = key;
            bool local = proxies.Any(r => r.Route != "tun" && r.IsLocalProxy &&
                (r.ErrorCode == "noListener" || (sample.Proxy != null && sample.Proxy.PrimaryListening == false &&
                 sample.Proxy.PrimaryEndpoint == r.ResolvedEndpoint && r.FailureStage == "proxy_connect" && !Responded(r))));
            if (!local && (proxies.Count + direct.Count != rows.Count ||
                path.Any(r => !Responded(r) && !TransportFailure(r))))
            {
                Interrupt("policy");
                return;
            }

            int hostCount = path.Select(r => hosts[r.Id]).Distinct().Count();
            bool failed = local || (hostCount > 0 && path.All(TransportFailure));
            bool recovered = path.Count > 0 && path.All(Responded) && !local;
            long now = timestamp();
            string time = utc().ToString("o", CultureInfo.InvariantCulture);
            if (current == null && !failed)
            {
                candidate = null;
                if (rows.All(r => r.Success))
                    baseline = Capture(sample, rows, "baseline", time);
                return;
            }

            bool opened = false;
            if (current == null)
            {
                bool confirming = candidate != null;
                if (!confirming)
                {
                    started = now;
                    candidate = Capture(sample, rows, "onset", time);
                    if (!local && hostCount == 1) return;
                }
                current = new IncidentRecord
                {
                    SchemaVersion = 1, Id = Guid.NewGuid().ToString("N"), State = "Open",
                    Category = local ? "local_proxy_entry" : !proxied ? "direct" :
                        proxies.All(r => r.Route == "tun") ? "tun" : "proxy",
                    Confidence = local || hostCount >= 2 ? "high" : "low",
                    StartedUtcIso = candidate.CheckedAtUtcIso, GatewayResult = "skipped",
                    Snapshots = new List<IncidentSnapshot>(), Changes = new List<IncidentChange>()
                };
                if (baseline != null) current.Snapshots.Add(baseline);
                current.Snapshots.Add(candidate);
                if (confirming)
                {
                    current.FailedRounds++;
                    Change(candidate.CheckedAtUtcIso, Stage(candidate, proxied));
                }
                candidate = baseline = null;
                opened = true;
            }

            if (recovered)
            {
                if (current.State == "Open")
                {
                    current.State = "Recovering";
                    current.FirstRecoveredUtcIso = time;
                    current.DurationMs = Elapsed(started, now);
                    Change(time, "recovering");
                    Publish(now);
                }
                else
                {
                    current.State = "Closed";
                    current.ClosedUtcIso = time;
                    current.Snapshots.Add(Capture(sample, rows, "recovery", time));
                    Change(time, "closed");
                    Finish(now);
                    if (rows.All(r => r.Success)) baseline = Capture(sample, rows, "baseline", time);
                }
                return;
            }

            bool resumed = current.State == "Recovering";
            current.State = "Open";
            current.FirstRecoveredUtcIso = null;
            current.DurationMs = Elapsed(started, now);
            if (failed) current.FailedRounds++;
            string stage = !failed ? "partial" : local ? "proxy_connect" :
                MainStage(path.Select(r => r.FailureStage));
            unpublishedStage |= Change(time, stage);
            bool review = current.DurationMs >= 60000 && !current.Snapshots.Any(s => s.Kind == "review");
            if (review) current.Snapshots.Add(Capture(sample, rows, "review", time));
            if (opened && NeedsGateway(sample, local)) StartGateway();
            if (opened || resumed || review || (unpublishedStage && Elapsed(lastPublished, now) >= 2000))
                Publish(now);
        }

        private static bool NeedsGateway(ProbeSnapshot sample, bool local)
        {
            if (local || (sample.Proxy != null && sample.Proxy.TunActive) ||
                sample.Results.Any(r => r.Route == "tun")) return false;
            return !sample.NetworkAvailable ||
                !sample.Results.Any(r => !r.FromCache && IsDirect(r) && Responded(r));
        }

        private static string MainStage(IEnumerable<string> stages)
        {
            return stages.Select(IncidentReport.SafeStage).GroupBy(s => s)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        }

        private static string Stage(IncidentSnapshot snapshot, bool proxy)
        {
            return MainStage(snapshot.Targets.Where(t => proxy == (t.Route != "direct" && t.Route != "bypass"))
                .Select(t => t.FailureStage));
        }

        private IncidentSnapshot Capture(ProbeSnapshot sample, List<TargetProbeResult> rows, string kind, string time)
        {
            var proxies = rows.Where(IsProxy).ToList();
            var direct = rows.Where(IsDirect).ToList();
            var status = sample.Proxy;
            var snap = new IncidentSnapshot
            {
                Kind = kind, CheckedAtUtcIso = time, NetworkAvailable = sample.NetworkAvailable,
                LocalListening = status != null && proxies.Any(r => r.IsLocalProxy && r.ResolvedEndpoint == status.PrimaryEndpoint)
                    ? status.PrimaryListening : null,
                ProxyPathKind = proxies.Count == 0 ? "none" : proxies.All(r => r.Route == "tun") ? "tun" :
                    proxies.Any(r => r.Route == "tun") ? "mixed" : "explicit",
                ProxyTotal = proxies.Count, ProxyFailed = proxies.Count(TransportFailure),
                DirectTotal = direct.Count, DirectFailed = direct.Count(TransportFailure),
                UnexpectedHttp = rows.Count(r => !r.Success && Responded(r)),
                Targets = new List<IncidentTarget>()
            };
            var byId = rows.ToDictionary(r => r.Id);
            int ordinal = 0;
            foreach (ProbeTarget t in targets)
            {
                bool builtin = t.IsBuiltin && IncidentReport.Presets.ContainsKey(t.Id);
                if (!builtin) ordinal++;
                TargetProbeResult r;
                if (!byId.TryGetValue(t.Id, out r)) continue;
                snap.Targets.Add(new IncidentTarget
                {
                    PresetId = builtin ? t.Id : null, CustomOrdinal = builtin ? 0 : ordinal,
                    Route = r.Route, Success = r.Success, HttpStatus = r.HttpStatus,
                    FailureStage = Responded(r) ? "" : IncidentReport.SafeStage(r.FailureStage),
                    ErrorCode = IncidentReport.SafeError(r.ErrorCode), LatencyMs = r.LatencyMs,
                    ConnectMs = r.ConnectMs, TunnelMs = r.TunnelMs, TlsMs = r.TlsMs, ResponseMs = r.ResponseMs
                });
            }
            return snap;
        }

        private bool Change(string time, string stage)
        {
            var changes = current.Changes;
            if (changes.Count != 0 && changes[changes.Count - 1].Stage == stage) return false;
            if (changes.Count == 8)
            {
                changes.RemoveAt(1); // retain onset and the most recent sequence
                current.OmittedChanges++;
            }
            changes.Add(new IncidentChange { UtcIso = time, Stage = stage });
            return true;
        }

        private void Publish(long now)
        {
            lastPublished = now;
            unpublishedStage = false;
            save(current.Copy());
        }

        private void StartGateway()
        {
            if (dispatch == null || !GatewayProbe.TryStart()) return;
            var source = new CancellationTokenSource();
            CancellationToken token = source.Token;
            gateway = source;
            current.GatewayResult = "pending";
            Task.Run(async delegate
            {
                string result = await GatewayProbe.Check(token).ConfigureAwait(false);
                dispatch(delegate
                {
                    if (gateway != source || current == null || stopped) return;
                    gateway = null;
                    source.Dispose();
                    current.GatewayResult = result;
                    Publish(timestamp());
                });
            });
        }

        private void Finish(long now)
        {
            CancelGateway();
            if (current.GatewayResult == "pending") current.GatewayResult = "skipped";
            Publish(now);
            current = null;
        }

        private void CancelGateway()
        {
            if (gateway == null) return;
            gateway.Cancel();
            gateway.Dispose();
            gateway = null;
        }

        internal void Interrupt(string reason)
        {
            baseline = candidate = null;
            scope = null;
            if (current == null) return;
            long now = timestamp();
            current.State = "Interrupted";
            current.InterruptedReason = reason;
            current.ClosedUtcIso = utc().ToString("o", CultureInfo.InvariantCulture);
            current.DurationMs = Elapsed(started, now);
            Change(current.ClosedUtcIso, "interrupted");
            Finish(now);
        }

        internal void Discard()
        {
            stopped = true;
            CancelGateway();
            current = null;
            baseline = candidate = null;
        }
    }

    internal static class GatewayProbe
    {
        private static readonly object Gate = new object();
        private static bool running;
        private static long last;

        internal static bool TryStart()
        {
            lock (Gate)
            {
                long now = Stopwatch.GetTimestamp();
                if (running || (last != 0 && now - last < 60L * Stopwatch.Frequency)) return false;
                running = true;
                last = now;
                return true;
            }
        }

        internal static async Task<string> Check(CancellationToken token)
        {
            try
            {
                if (token.IsCancellationRequested) return "skipped";
                IPAddress address = TunDetector.SinglePhysicalGateway();
                if (address == null) return "skipped";
                using (var ping = new Ping())
                {
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        if (token.IsCancellationRequested) return "skipped";
                        var reply = await ping.SendPingAsync(address, 700).ConfigureAwait(false);
                        if (reply.Status == IPStatus.Success) return "reachable";
                    }
                }
                return "no_reply";
            }
            catch (Exception) { return "skipped"; }
            finally { lock (Gate) running = false; }
        }
    }

    internal static class IncidentReport
    {
        internal static readonly Dictionary<string, string> Presets = ProbeTarget.Presets().ToDictionary(t => t.Id, t => t.Name);
        internal static readonly Dictionary<string, string> Stages = new Dictionary<string, string>
        {
            { "route", "路由解析" }, { "proxy_connect", "连接代理入口" }, { "proxy_tls", "HTTPS 代理入口 TLS 握手" },
            { "proxy_handshake", "代理隧道协商" }, { "target_tls", "目标站点 TLS 握手" },
            { "response", "请求发送或等待响应" }, { "direct_request", "系统网络请求（直连或 TUN）" },
            { "unknown", "阶段未确定" }, { "partial", "部分目标已响应" }, { "recovering", "首次全部响应" },
            { "closed", "确认恢复" }, { "interrupted", "观测中断" }
        };
        internal static readonly Dictionary<string, string> Reasons = new Dictionary<string, string>
        {
            { "network", "网络变化" }, { "sleep", "系统休眠" }, { "resume", "系统唤醒" },
            { "config", "检测配置变化" }, { "route", "请求路径变化" }, { "pause", "检测暂停" },
            { "policy", "代理配置或策略变化" }, { "exit", "程序退出" }, { "restart", "上次运行未完成" }
        };

        internal static string SafeError(string code)
        {
            switch (code)
            {
                case "http": case "network": case "proxy": case "timeout": case "tls": case "dns":
                case "noListener": case "proxyAuth": case "proxyPolicy": case "noProxy": case "bridgeOff":
                case "noBridgeProfile": return code;
                default: return string.IsNullOrEmpty(code) ? "" : "unknown";
            }
        }

        internal static string SafeStage(string stage)
        {
            return stage != null && Stages.ContainsKey(stage) ? stage : "unknown";
        }

        private static string LocalTime(string iso)
        {
            return DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                .ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
        }

        internal static string Suspicion(IncidentRecord r)
        {
            if (r.Category == "local_proxy_entry") return "本地代理入口未监听或拒绝连接";
            if (r.Category == "direct") return "本地网络或直连请求路径异常";
            if (r.Category == "tun") return "透明代理路径或系统网络请求异常";
            IncidentSnapshot onset = r.Snapshots.First(s => s.Kind == "onset");
            if (onset.DirectTotal > 0 && onset.DirectFailed == onset.DirectTotal) return "直连和代理同时异常，优先检查共同网络路径";
            if (r.Changes[0].Stage == "proxy_tls") return "HTTPS 代理入口 TLS 协商异常";
            if (r.Confidence == "low") return "单一目标或其代理路径异常";
            return "代理转发、上游传输或远端出口异常";
        }

        internal static object Summary(IncidentRecord r)
        {
            return new { r.Id, r.State, r.StartedUtcIso, r.DurationMs, r.Category, suspicion = Suspicion(r) };
        }

        internal static string Format(IncidentRecord r)
        {
            string state = r.State == "Closed" ? "已恢复" : r.State == "Recovering" ? "恢复确认中" :
                r.State == "Open" ? "持续中" : "观测中断";
            var lines = new List<string> { "NetPulse · 故障诊断报告", LocalTime(r.StartedUtcIso) + " · " + state };
            if (r.FirstRecoveredUtcIso != null) lines.Add("首次恢复记录 " + LocalTime(r.FirstRecoveredUtcIso));
            if (r.ClosedUtcIso != null) lines.Add("观测结束 " + LocalTime(r.ClosedUtcIso));
            if (r.InterruptedReason != null) lines.Add("中断原因 · " + Reasons[r.InterruptedReason]);
            lines.Add((r.State == "Closed" ? "观测持续 " : "已记录时长 ") +
                (r.DurationMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " 秒 · 范围判断置信度" +
                (r.Confidence == "low" ? "低（单主机）" : "高"));
            lines.Add("");
            lines.Add("【已观察到】");
            foreach (IncidentSnapshot s in r.Snapshots)
            {
                string label = s.Kind == "baseline" ? "最近健康" : s.Kind == "onset" ? "首次异常" :
                    s.Kind == "review" ? "持续复查" : "恢复确认";
                string listening = s.LocalListening.HasValue ? (s.LocalListening.Value ? "有监听" : "未检测到监听") : "未知或不适用";
                lines.Add(label + " · " + LocalTime(s.CheckedAtUtcIso));
                lines.Add("传输失败 · 代理 " + s.ProxyFailed + "/" + s.ProxyTotal + "，应用层直连 " +
                    s.DirectFailed + "/" + s.DirectTotal + " · 本地入口" + listening +
                    " · 系统网络" + (s.NetworkAvailable ? "可用" : "不可用"));
                if (s.UnexpectedHttp != 0) lines.Add("已响应但 HTTP 状态不符合预期 " + s.UnexpectedHttp + " 项");
                foreach (var t in s.Targets)
                {
                    string name = t.PresetId == null ? "自定义站点 #" + t.CustomOrdinal : Presets[t.PresetId];
                    string detail = t.HttpStatus.HasValue ? "HTTP " + t.HttpStatus : t.Success ? "已响应" :
                        Stages[SafeStage(t.FailureStage)] + " · " + SafeError(t.ErrorCode);
                    lines.Add("  " + name + " · " + TargetProbeResult.RouteLabel(t.Route) + " · " + detail + " · " + t.LatencyMs + " ms");
                }
            }
            lines.Add(r.GatewayResult == "reachable" ? "网关 ICMP 有响应" :
                r.GatewayResult == "no_reply" ? "网关 ICMP 无响应（可能禁 Ping 或本地网关异常）" :
                r.GatewayResult == "pending" ? "网关检查中" : "未执行或未完成网关检查");
            lines.Add("");
            lines.Add("【故障演变】");
            foreach (var change in r.Changes) lines.Add(LocalTime(change.UtcIso) + " · " + Stages[change.Stage]);
            if (r.OmittedChanges > 0) lines.Add("省略中间变化 " + r.OmittedChanges + " 条");
            if (r.Truncated) lines.Add("受记录大小限制，已精简明细。");
            lines.Add("");
            lines.Add("【优先怀疑】");
            lines.Add(Suspicion(r) + "。");
            lines.Add("");
            lines.Add("【仍无法判断】");
            lines.Add("本机采样无法确定具体责任端或精确中断时刻。应用层直连仍可能经过透明代理，HTTP 响应也不能证明业务可用。");
            if (r.Category == "proxy" || r.Category == "tun")
                lines.Add("无法单独区分客户端内部、上游线路、远端服务器与目标站点故障。");
            return string.Join(Environment.NewLine, lines);
        }
    }
}
