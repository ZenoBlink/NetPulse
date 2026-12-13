using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetPulse
{
    internal sealed class ProbeEngine
    {
        private const int SampleCount = 30;
        private static readonly Uri CloudflareTraceUri = new Uri("https://www.cloudflare.com/cdn-cgi/trace");
        private static readonly Uri CountryIsUri = new Uri("https://api.country.is/");
        private readonly ProxyDetector detector;
        private readonly Dictionary<string, Queue<ProbeSample>> history = new Dictionary<string, Queue<ProbeSample>>();
        private readonly Dictionary<string, TargetProbeResult> latest = new Dictionary<string, TargetProbeResult>();
        private readonly Queue<ProbeSample> primaryHistory = new Queue<ProbeSample>();
        private readonly object freshnessGate = new object();
        private bool lastHealthy;
        private DateTime lastFullRoundUtc = DateTime.MinValue;
        private string lastNodeName;
        private string lastNodeEndpoint;
        private string lastEgressCode;
        private string lastEgressName;
        private string lastEgressColo;
        private string lastEgressKey;
        private string lastEgressNode;
        private DateTime lastEgressAttemptUtc = DateTime.MinValue;
        private bool lastEgressOk;
        private DiagnosisResult lastDiagnosis;
        private string lastCheckedAtUtcIso;

        internal ProbeEngine(ProxyDetector detector)
        {
            this.detector = detector;
        }

        internal void MarkStale()
        {
            lock (freshnessGate)
            {
                lastHealthy = false;
                lastFullRoundUtc = DateTime.MinValue;
                lastEgressAttemptUtc = DateTime.MinValue;
                lastEgressOk = false;
            }
        }

        internal void InvalidateEgress()
        {
            lock (freshnessGate)
            {
                lastEgressAttemptUtc = DateTime.MinValue;
                lastEgressOk = false;
            }
        }

        internal Task<ProbeSnapshot> RunAsync(AppConfig config, bool allowSaver, CancellationToken token)
        {
            return RunAsync(config, allowSaver, token, null);
        }

        internal async Task<ProbeSnapshot> RunAsync(AppConfig config, bool allowSaver, CancellationToken token,
            Action<ProbeSnapshot> onProgress)
        {
            using (var egressCts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                return await RunCoreAsync(config, allowSaver, token, egressCts, onProgress).ConfigureAwait(false);
            }
        }

        private async Task<ProbeSnapshot> RunCoreAsync(AppConfig config, bool allowSaver, CancellationToken token,
            CancellationTokenSource egressCts, Action<ProbeSnapshot> onProgress)
        {
            var targets = config.Targets.Where(target => target.Enabled).ToList();
            var includedIds = new HashSet<string>(targets.Where(target => target.IncludeInOverall)
                .Select(target => target.Id), StringComparer.Ordinal);
            var overallTargets = includedIds.Count == 0 ? targets : targets.Where(target => includedIds.Contains(target.Id)).ToList();
            var sentinels = targets.Where(target => target.Id == "google" || target.Id == "baidu").ToList();
            bool available = NetworkInterface.GetIsNetworkAvailable();
            ProxyInspection inspection = await detector.InspectAsync(config, true, token).ConfigureAwait(false);
            bool wantEgress = config.DetectProxyRegion && available && config.ProxyMode != "direct" &&
                (!string.IsNullOrEmpty(inspection.Status.PrimaryEndpoint) || inspection.Status.AutoConfigEnabled ||
                 inspection.Status.AutoDetectEnabled || inspection.Status.PrimarySource == "tun") &&
                inspection.Status.PrimaryListening != false;
            string egressKey = EgressIdentityKey(inspection.Status);
            bool egressSameKey;
            bool egressCacheValid;
            lock (freshnessGate)
            {
                egressSameKey = !string.IsNullOrEmpty(egressKey) &&
                    string.Equals(egressKey, lastEgressKey, StringComparison.Ordinal);
                egressCacheValid = egressSameKey && lastEgressAttemptUtc != DateTime.MinValue &&
                    (DateTime.UtcNow - lastEgressAttemptUtc).TotalSeconds < (lastEgressOk ? 300.0 : 45.0);
                if (!config.DetectProxyRegion || config.ProxyMode == "direct")
                {
                    lastEgressCode = lastEgressName = lastEgressColo = lastEgressKey = lastEgressNode = null;
                    lastEgressAttemptUtc = DateTime.MinValue;
                    lastEgressOk = false;
                }
            }
            Task<EgressInfo> egressTask = wantEgress && !egressCacheValid ? QueryEgressRegionAsync(inspection, egressCts.Token) : null;
            bool saver;
            lock (freshnessGate)
            {
                saver = allowSaver && config.DataSaverMode && lastHealthy && sentinels.Count == 2 && available &&
                    (includedIds.Count == 0 || sentinels.Any(target => includedIds.Contains(target.Id))) &&
                    (DateTime.UtcNow - lastFullRoundUtc).TotalMinutes < 5;
            }

            ProbeTarget primary = overallTargets.OrderBy(target => target.Id != "google").ThenBy(target => target.Channel != "proxy")
                .FirstOrDefault();
            var progressGate = new object();
            long progressSeq = 0;
            bool roundSaver = saver;
            var roundResults = new Dictionary<string, TargetProbeResult>(StringComparer.Ordinal);
            var pendingIds = new HashSet<string>((saver ? sentinels : targets).Select(target => target.Id), StringComparer.Ordinal);
            Action<TargetProbeResult> emitProgress = null;
            if (onProgress != null)
            {
                emitProgress = delegate(TargetProbeResult completed)
                {
                    if (completed == null || token.IsCancellationRequested) return;
                    ProbeSnapshot partial;
                    lock (progressGate)
                    {
                        roundResults[completed.Id] = completed;
                        pendingIds.Remove(completed.Id);

                        var mergedResults = new List<TargetProbeResult>(targets.Count);
                        var mergedHistory = new Dictionary<string, ProbeSample[]>(StringComparer.Ordinal);
                        for (int i = 0; i < targets.Count; i++)
                        {
                            ProbeTarget t = targets[i];
                            TargetProbeResult r;
                            if (roundResults.TryGetValue(t.Id, out r)) mergedResults.Add(r);
                            else if (latest.TryGetValue(t.Id, out r)) mergedResults.Add(roundSaver ? r.CachedCopy() : r);

                            Queue<ProbeSample> q;
                            bool hasQ = history.TryGetValue(t.Id, out q);
                            TargetProbeResult roundItem;
                            if (roundResults.TryGetValue(t.Id, out roundItem))
                            {
                                var preview = new ProbeSample
                                {
                                    Success = roundItem.Success,
                                    LatencyMs = roundItem.Success ? (int?)roundItem.LatencyMs : null
                                };
                                if (hasQ && q.Count > 0)
                                {
                                    int copyCount = q.Count >= SampleCount ? SampleCount - 1 : q.Count;
                                    ProbeSample[] arr = q.ToArray();
                                    var nextArr = new ProbeSample[copyCount + 1];
                                    int srcOffset = arr.Length - copyCount;
                                    Array.Copy(arr, srcOffset, nextArr, 0, copyCount);
                                    nextArr[copyCount] = preview;
                                    mergedHistory[t.Id] = nextArr;
                                }
                                else
                                {
                                    mergedHistory[t.Id] = new[] { preview };
                                }
                            }
                            else if (hasQ)
                            {
                                mergedHistory[t.Id] = q.ToArray();
                            }
                        }

                        int? primaryLat = null;
                        if (primary != null)
                        {
                            TargetProbeResult pr;
                            if (roundResults.TryGetValue(primary.Id, out pr))
                                primaryLat = pr.Success ? (int?)pr.LatencyMs : null;
                            else if (latest.TryGetValue(primary.Id, out pr))
                                primaryLat = pr.Success ? (int?)pr.LatencyMs : null;
                        }

                        DiagnosisResult diag = lastDiagnosis ?? DiagnosisResult.Create("waiting", "idle", "正在检测…",
                            string.Format(CultureInfo.InvariantCulture, "已完成 {0} / {1} 个站点…", roundResults.Count, targets.Count));

                        partial = new ProbeSnapshot
                        {
                            ProgressSequence = ++progressSeq,
                            CheckedAtUtcIso = lastCheckedAtUtcIso,
                            DataSaverRound = roundSaver,
                            NetworkAvailable = available,
                            Proxy = CloneProxyForProgress(inspection.Status),
                            Diagnosis = diag,
                            Results = mergedResults,
                            History = mergedHistory,
                            PrimaryHistory = primaryHistory.ToArray(),
                            PrimaryLatencyMs = primaryLat,
                            PrimaryTargetName = primary != null ? primary.Name : "",
                            PendingTargetIds = new HashSet<string>(pendingIds, StringComparer.Ordinal)
                        };
                    }
                    onProgress(partial);
                };
            }

            List<TargetProbeResult> results;
            using (var slots = new SemaphoreSlim(12))
            {
                if (!saver)
                    results = (await Task.WhenAll(StartProbes(targets, inspection, slots, emitProgress, token)).ConfigureAwait(false)).ToList();
                else
                {
                    Task<TargetProbeResult>[] work = StartProbes(sentinels, inspection, slots, emitProgress, token).ToArray();
                    List<ProbeTarget> others = targets.Except(sentinels).ToList();
                    Task<TargetProbeResult> first = await Task.WhenAny(work).ConfigureAwait(false);
                    if (first.Status == TaskStatus.RanToCompletion && NeedsFullRound(first.Result, config.SlowLatencyMs))
                    {
                        saver = false;
                        lock (progressGate)
                        {
                            roundSaver = false;
                            foreach (ProbeTarget target in others) pendingIds.Add(target.Id);
                        }
                        work = work.Concat(StartProbes(others, inspection, slots, emitProgress, token)).ToArray();
                    }
                    results = (await Task.WhenAll(work).ConfigureAwait(false)).ToList();
                    if (saver && results.Any(result => NeedsFullRound(result, config.SlowLatencyMs)))
                    {
                        saver = false;
                        lock (progressGate)
                        {
                            roundSaver = false;
                            foreach (ProbeTarget target in others) pendingIds.Add(target.Id);
                        }
                        results.AddRange(await Task.WhenAll(StartProbes(others, inspection, slots, emitProgress, token)).ConfigureAwait(false));
                    }
                }
            }

            bool hasProxyTargets = targets.Any(target => !string.Equals(target.Channel, "direct", StringComparison.OrdinalIgnoreCase));
            bool proxyAnyOk = !hasProxyTargets || results.Any(result =>
                !string.Equals(result.Channel, "direct", StringComparison.OrdinalIgnoreCase) && result.Success);
            if (!proxyAnyOk && egressTask != null)
            {
                egressCts.Cancel();
                ObserveFault(egressTask);
                egressTask = null;
                lock (freshnessGate)
                {
                    lastEgressAttemptUtc = DateTime.UtcNow;
                    lastEgressKey = egressKey;
                    lastEgressOk = false;
                    if (!egressSameKey) lastEgressCode = lastEgressName = lastEgressColo = "";
                }
            }

            Task<string> node = detector.GetNodeAsync(inspection, config, !saver, token);
            long extraProxyBytes = 0;
            inspection.Status.NodeName = await node.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (wantEgress && proxyAnyOk && egressTask == null)
            {
                bool nodeChanged;
                lock (freshnessGate)
                {
                    string curNode = inspection.Status.NodeName ?? "";
                    nodeChanged = curNode.Length > 0 && !string.Equals(curNode, lastEgressNode ?? "", StringComparison.Ordinal);
                }
                if (nodeChanged) egressTask = QueryEgressRegionAsync(inspection, egressCts.Token);
            }
            if (egressTask != null)
            {
                EgressInfo egress;
                try { egress = await egressTask.ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    egress = new EgressInfo();
                }
                token.ThrowIfCancellationRequested();
                extraProxyBytes += egress.EstimatedBytes;
                lock (freshnessGate)
                {
                    lastEgressAttemptUtc = DateTime.UtcNow;
                    lastEgressKey = egressKey;
                    lastEgressNode = inspection.Status.NodeName ?? "";
                    lastEgressOk = !string.IsNullOrEmpty(egress.Code);
                    if (lastEgressOk)
                    {
                        lastEgressCode = egress.Code;
                        lastEgressName = egress.Name;
                        lastEgressColo = egress.Colo;
                    }
                    else if (!egressSameKey)
                    {
                        lastEgressCode = lastEgressName = lastEgressColo = "";
                    }
                }
            }
            if (wantEgress)
            {
                lock (freshnessGate)
                {
                    if (!string.IsNullOrEmpty(egressKey) && string.Equals(egressKey, lastEgressKey, StringComparison.Ordinal))
                    {
                        inspection.Status.EgressCountryCode = lastEgressCode ?? "";
                        inspection.Status.EgressCountryName = lastEgressName ?? "";
                        inspection.Status.EgressColo = lastEgressColo ?? "";
                    }
                }
            }
            else
            {
                inspection.Status.EgressCountryCode = "";
                inspection.Status.EgressCountryName = "";
                inspection.Status.EgressColo = "";
            }

            string checkedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            lastCheckedAtUtcIso = checkedAt;
            lastNodeName = inspection.Status.NodeName;
            lastNodeEndpoint = inspection.Status.PrimaryEndpoint;
            foreach (TargetProbeResult result in results)
            {
                latest[result.Id] = result;
                Queue<ProbeSample> samples;
                if (!history.TryGetValue(result.Id, out samples))
                {
                    samples = new Queue<ProbeSample>();
                    history.Add(result.Id, samples);
                }
                AddSample(samples, result);
            }
            TargetProbeResult primaryResult = primary == null ? null : results.Find(result => result.Id == primary.Id);
            if (primaryResult != null) AddSample(primaryHistory, primaryResult);
            else if (saver && primary != null) latest.TryGetValue(primary.Id, out primaryResult);
            var rows = targets.Where(target => latest.ContainsKey(target.Id))
                .Select(target => saver && !sentinels.Contains(target) ? latest[target.Id].CachedCopy() : latest[target.Id]).ToList();
            DiagnosisResult diagnosis = Diagnose(rows, inspection.Status, available, config.SlowLatencyMs, saver, includedIds);
            lock (freshnessGate)
            {
                token.ThrowIfCancellationRequested();
                lastHealthy = diagnosis.Level == "healthy";
                if (!saver) lastFullRoundUtc = DateTime.UtcNow;
            }
            lastDiagnosis = diagnosis;
            return new ProbeSnapshot
            {
                CheckedAtUtcIso = checkedAt,
                DataSaverRound = saver, NetworkAvailable = available, Proxy = inspection.Status, Diagnosis = diagnosis,
                Results = rows,
                History = targets.Where(target => history.ContainsKey(target.Id))
                    .ToDictionary(target => target.Id, target => history[target.Id].ToArray()),
                PrimaryHistory = primaryHistory.ToArray(),
                PrimaryTargetName = primary != null ? primary.Name : "",
                PrimaryLatencyMs = primaryResult != null && primaryResult.Success ? (int?)primaryResult.LatencyMs : null,
                ExtraProxyBytes = extraProxyBytes
            };
        }

        private static string EgressIdentityKey(ProxyStatusInfo status)
        {
            if (status == null || status.Mode == "direct") return "";
            if (status.PrimarySource == "tun")
                return "tun|" + (status.TunInterfaceName ?? "") + "|" + (status.TunAddress ?? "");
            return (status.PrimaryEndpoint ?? "") + "|" + (status.ProxyBridgeProfile ?? "") + "|" + (status.Mode ?? "");
        }

        private ProxyStatusInfo CloneProxyForProgress(ProxyStatusInfo src)
        {
            if (src == null) return null;
            bool sameNode = !string.IsNullOrEmpty(lastNodeEndpoint) &&
                string.Equals(src.PrimaryEndpoint, lastNodeEndpoint, StringComparison.Ordinal);
            string egressCode = src.EgressCountryCode;
            string egressName = src.EgressCountryName;
            string egressColo = src.EgressColo;
            if (string.IsNullOrEmpty(egressCode))
            {
                string key = EgressIdentityKey(src);
                lock (freshnessGate)
                {
                    if (!string.IsNullOrEmpty(key) && string.Equals(key, lastEgressKey, StringComparison.Ordinal))
                    {
                        egressCode = lastEgressCode;
                        egressName = lastEgressName;
                        egressColo = lastEgressColo;
                    }
                }
            }
            return new ProxyStatusInfo
            {
                Mode = src.Mode,
                SystemEnabled = src.SystemEnabled,
                AutoConfigEnabled = src.AutoConfigEnabled,
                AutoDetectEnabled = src.AutoDetectEnabled,
                SystemEndpoint = src.SystemEndpoint,
                ProxyOverride = src.ProxyOverride,
                PrimaryEndpoint = src.PrimaryEndpoint,
                PrimarySource = src.PrimarySource,
                PrimaryType = src.PrimaryType,
                PrimaryPort = src.PrimaryPort,
                PrimaryListening = src.PrimaryListening,
                PrimaryProcessId = src.PrimaryProcessId,
                ClientName = src.ClientName,
                NodeName = src.NodeName ?? (sameNode ? lastNodeName : null),
                ProxyBridgeRunning = src.ProxyBridgeRunning,
                ProxyBridgeProfile = src.ProxyBridgeProfile,
                ProxyBridgeEndpoint = src.ProxyBridgeEndpoint,
                ProxyBridgeUpstreamName = src.ProxyBridgeUpstreamName,
                ProxyBridgeRuleCount = src.ProxyBridgeRuleCount,
                ProxyBridgeHasAuth = src.ProxyBridgeHasAuth,
                TunActive = src.TunActive,
                TunInterfaceName = src.TunInterfaceName,
                TunDescription = src.TunDescription,
                TunAddress = src.TunAddress,
                EgressCountryCode = egressCode,
                EgressCountryName = egressName,
                EgressColo = egressColo
            };
        }

        private static void AddSample(Queue<ProbeSample> samples, TargetProbeResult result)
        {
            if (samples.Count == SampleCount) samples.Dequeue();
            samples.Enqueue(new ProbeSample { Success = result.Success, LatencyMs = result.Success ? (int?)result.LatencyMs : null });
        }

        private static bool NeedsFullRound(TargetProbeResult result, int slowLatency)
        {
            return !result.Success || result.LatencyMs >= slowLatency;
        }

        private static IEnumerable<Task<TargetProbeResult>> StartProbes(IEnumerable<ProbeTarget> targets,
            ProxyInspection inspection, SemaphoreSlim slots, Action<TargetProbeResult> onCompleted, CancellationToken token)
        {
            return targets.Select(target => RunSlotAsync(target, inspection, slots, onCompleted, token));
        }

        private static async Task<TargetProbeResult> RunSlotAsync(ProbeTarget target, ProxyInspection inspection,
            SemaphoreSlim slots, Action<TargetProbeResult> onCompleted, CancellationToken token)
        {
            await slots.WaitAsync(token).ConfigureAwait(false);
            TargetProbeResult res;
            try
            {
                res = await ProbeAsync(target, inspection, null, target.TimeoutMs, token).ConfigureAwait(false);
            }
            finally { slots.Release(); }
            if (onCompleted != null) onCompleted(res);
            return res;
        }

        private static async Task<TargetProbeResult> ProbeAsync(ProbeTarget target, ProxyInspection inspection,
            ProxyRoute forcedRoute, int timeout, CancellationToken token)
        {
            var result = new TargetProbeResult { Id = target.Id, Name = target.Name, Channel = target.Channel, Route = target.Channel };
            var clock = Stopwatch.StartNew();
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                budget.CancelAfter(timeout);
                try
                {
                    var uri = new Uri(target.Url);
                    ProxyRoute route = forcedRoute;
                    if (route == null)
                    {
                        var resolve = Stopwatch.StartNew();
                        try { route = await inspection.ResolveAsync(uri, target.Channel, budget.Token).ConfigureAwait(false); }
                        finally { result.ResolveMs = (int)resolve.ElapsedMilliseconds; }
                    }
                    result.Route = route.Label;
                    result.ResolvedEndpoint = route.Endpoint != null ? route.Endpoint.Address : "";
                    using (OutboundResponse response = await OutboundHttp.OpenAsync(uri, target.Method, route, budget.Token, result).ConfigureAwait(false))
                    {
                        result.HttpStatus = response.StatusCode;
                        result.Success = target.Accepts(response.StatusCode);
                        if (!result.Success) result.ErrorCode = "http";
                    }
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    result.ErrorCode = budget.IsCancellationRequested ? "timeout" : TransportError(ex, result.Route);
                }
            }
            result.Error = ErrorText(result.ErrorCode);
            result.LatencyMs = (int)clock.ElapsedMilliseconds;
            result.CheckedAtUtcIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            return result;
        }

        private struct EgressInfo
        {
            internal string Code;
            internal string Name;
            internal string Colo;
            internal long EstimatedBytes;
        }

        private struct EgressFetch
        {
            internal string Body;
            internal bool HardProxyFailure;
            internal long EstimatedBytes;
        }

        private static async Task<EgressInfo> QueryEgressRegionAsync(ProxyInspection inspection, CancellationToken token)
        {
            long totalBytes = 0;
            EgressFetch trace = await FetchViaProxyAsync(CloudflareTraceUri, inspection, 1600, 4096, token).ConfigureAwait(false);
            totalBytes += trace.EstimatedBytes;
            if (!string.IsNullOrEmpty(trace.Body))
            {
                EgressInfo parsed = ParseCloudflareTrace(trace.Body);
                if (!string.IsNullOrEmpty(parsed.Code))
                {
                    parsed.EstimatedBytes = totalBytes;
                    return parsed;
                }
            }
            if (trace.HardProxyFailure || token.IsCancellationRequested) return new EgressInfo { EstimatedBytes = totalBytes };
            EgressFetch json = await FetchViaProxyAsync(CountryIsUri, inspection, 1600, 2048, token).ConfigureAwait(false);
            totalBytes += json.EstimatedBytes;
            if (!string.IsNullOrEmpty(json.Body))
            {
                EgressInfo parsed = ParseCountryIs(json.Body);
                if (!string.IsNullOrEmpty(parsed.Code))
                {
                    parsed.EstimatedBytes = totalBytes;
                    return parsed;
                }
            }
            return new EgressInfo { EstimatedBytes = totalBytes };
        }

        private static async Task<EgressFetch> FetchViaProxyAsync(Uri uri, ProxyInspection inspection, int timeoutMs, int maxBytes,
            CancellationToken token)
        {
            if (token.IsCancellationRequested) return new EgressFetch { HardProxyFailure = true };
            var probeStats = new TargetProbeResult();
            try
            {
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    budget.CancelAfter(timeoutMs);
                    ProxyRoute route = await inspection.ResolveAsync(uri, "proxy", budget.Token).ConfigureAwait(false);
                    if (route == null || route.ErrorCode != null || (route.Endpoint == null && route.Label != "tun"))
                        return new EgressFetch { HardProxyFailure = true };
                    using (OutboundResponse response = await OutboundHttp.OpenAsync(uri, "GET", route, budget.Token, probeStats).ConfigureAwait(false))
                    {
                        if (response.StatusCode != 200) return new EgressFetch { EstimatedBytes = response.WireBytes > 0 ? response.WireBytes : probeStats.EstimatedBytes };
                        byte[] body = await response.ReadBodyAsync(maxBytes, true, budget.Token).ConfigureAwait(false);
                        long used = response.WireBytes > 0 ? response.WireBytes : probeStats.EstimatedBytes + (body != null ? body.Length : 0);
                        if (body == null || body.Length == 0) return new EgressFetch { EstimatedBytes = used };
                        return new EgressFetch { Body = Encoding.UTF8.GetString(body), EstimatedBytes = used };
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return new EgressFetch { HardProxyFailure = true, EstimatedBytes = probeStats.EstimatedBytes };
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return new EgressFetch { HardProxyFailure = true, EstimatedBytes = probeStats.EstimatedBytes };
                return new EgressFetch { HardProxyFailure = IsHardProxyFailure(ex), EstimatedBytes = probeStats.EstimatedBytes };
            }
        }

        private static bool IsHardProxyFailure(Exception ex)
        {
            var transport = ex as ProbeTransportException;
            if (transport != null)
            {
                return transport.Code == "noListener" || transport.Code == "proxyAuth" ||
                    transport.Code == "bridgeOff" || transport.Code == "noBridgeProfile" ||
                    transport.Code == "noProxy";
            }
            var socket = ex as SocketException ?? ex.InnerException as SocketException;
            return socket != null && socket.SocketErrorCode == SocketError.ConnectionRefused;
        }

        private static void ObserveFault(Task task)
        {
            if (task == null) return;
            GC.KeepAlive(task.ContinueWith(t => { GC.KeepAlive(t.Exception); }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        }

        private static EgressInfo ParseCloudflareTrace(string body)
        {
            string code = "";
            string colo = "";
            string[] lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("loc=", StringComparison.OrdinalIgnoreCase))
                    code = RegionFlags.NormalizeCode(line.Substring(4));
                else if (line.StartsWith("colo=", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = line.Substring(5).Trim().ToUpperInvariant();
                    if (raw.Length == 3 && raw[0] >= 'A' && raw[0] <= 'Z' && raw[1] >= 'A' && raw[1] <= 'Z' && raw[2] >= 'A' && raw[2] <= 'Z')
                        colo = raw;
                }
            }
            if (code.Length == 0) return new EgressInfo();
            return new EgressInfo { Code = code, Name = RegionFlags.CountryName(code), Colo = colo };
        }

        private static EgressInfo ParseCountryIs(string body)
        {
            try
            {
                var map = ConfigStore.Serializer().DeserializeObject(body) as Dictionary<string, object>;
                object raw;
                if (map == null || !map.TryGetValue("country", out raw)) return new EgressInfo();
                string code = RegionFlags.NormalizeCode(raw as string);
                if (code.Length == 0) return new EgressInfo();
                return new EgressInfo { Code = code, Name = RegionFlags.CountryName(code), Colo = "" };
            }
            catch (ArgumentException) { return new EgressInfo(); }
            catch (InvalidOperationException) { return new EgressInfo(); }
        }

        private static string TransportError(Exception ex, string route)
        {
            var transport = ex as ProbeTransportException;
            if (transport != null) return transport.Code;
            var web = ex as WebException;
            if (web != null)
            {
                if (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure) return "tls";
                if (web.Status == WebExceptionStatus.Timeout) return "timeout";
                if (web.Status == WebExceptionStatus.NameResolutionFailure) return "dns";
                return "network";
            }
            bool proxied = route != "direct" && route != "bypass";
            var socket = ex as SocketException ?? ex.InnerException as SocketException;
            if (socket != null)
            {
                if (proxied && socket.SocketErrorCode == SocketError.ConnectionRefused) return "noListener";
                if (socket.SocketErrorCode == SocketError.HostNotFound || socket.SocketErrorCode == SocketError.NoData) return "dns";
                return proxied ? "proxy" : "network";
            }
            if (ex is IOException || ex is ObjectDisposedException) return proxied ? "proxy" : "network";
            if (ex is AuthenticationException) return "tls";
            if (ex is OperationCanceledException) return "timeout";
            throw new InvalidOperationException("探测请求未能完成。", ex);
        }

        private static string ErrorText(string code)
        {
            switch (code)
            {
                case "http": return "HTTP 状态码超出预期";
                case "noProxy": return "没有可用的代理配置";
                case "bridgeOff": return "ProxyBridge 未运行";
                case "noBridgeProfile": return "未检测到 ProxyBridge 有效上游";
                case "noListener": return "代理端口未监听或拒绝连接";
                case "timeout": return "等待响应超时";
                case "tls": return "TLS 握手或证书校验失败";
                case "proxyAuth": return "代理要求身份验证";
                case "proxy": return "代理未能建立连接";
                case "dns": return "无法解析主机名";
                case "network": return "无法建立连接";
                default: return "";
            }
        }

        internal static DiagnosisResult Diagnose(IList<TargetProbeResult> results, ProxyStatusInfo proxy, bool available, int slowMs)
        {
            return Diagnose(results, proxy, available, slowMs, results.Any(result => result.FromCache));
        }

        internal static DiagnosisResult Diagnose(IList<TargetProbeResult> results, ProxyStatusInfo proxy, bool available, int slowMs,
            bool saverRound)
        {
            return Diagnose(results, proxy, available, slowMs, saverRound, null);
        }

        internal static DiagnosisResult Diagnose(IList<TargetProbeResult> results, ProxyStatusInfo proxy, bool available, int slowMs,
            bool saverRound, HashSet<string> includedIds = null)
        {
            if (includedIds != null && includedIds.Count > 0)
            {
                var included = results.Where(r => includedIds.Contains(r.Id)).ToList();
                if (included.Count > 0) results = included;
            }
            bool hasCached = results.Any(result => result.FromCache);
            if (hasCached) results = results.Where(result => !result.FromCache).ToList();
            if (results.Count == 0)
                return DiagnosisResult.Create("empty", "idle", "暂无检测站点", "可在站点设置中开启探测。");

            if (!available && !results.Any(result => result.Success))
                return DiagnosisResult.Create("offline", "error", "本地网络断开", "Windows 当前没有可用的网络连接。", true);

            var proxied = results.Where(result => result.Channel == "proxy" &&
                result.Route != "direct" && result.Route != "bypass").ToList();
            var badProxy = proxied.Where(result => !result.Success).ToList();
            if (badProxy.Any(result => result.ErrorCode == "bridgeOff"))
                return DiagnosisResult.Create("bridgeOff", "error", "ProxyBridge 未运行",
                    "请先启动 ProxyBridge，或在代理设置中切换模式。", true);
            if (badProxy.Any(result => result.ErrorCode == "noBridgeProfile"))
                return DiagnosisResult.Create("noBridgeProfile", "error", "ProxyBridge 无有效上游",
                    "未从当前活动配置读取到可用的代理地址。", true);
            if (badProxy.Any(result => result.ErrorCode == "noProxy"))
            {
                if (proxy.Mode == "auto")
                    return DiagnosisResult.Create("noProxy", "error", "未检测到活动代理",
                        "Windows 系统代理未开启，且未检测到运行中的 ProxyBridge 或活动 TUN 虚拟网卡。", true);
                if (proxy.Mode == "system")
                {
                    string hint = proxy.ProxyBridgeRunning && !string.IsNullOrEmpty(proxy.ProxyBridgeEndpoint)
                        ? "检测到 ProxyBridge（" + proxy.ProxyBridgeProfile + "），可在设置中切换为跟随 ProxyBridge 或智能自动。"
                        : "代理站点等待 Windows 提供代理地址。";
                    return DiagnosisResult.Create("systemOff", "error", "系统代理未开启", hint, true);
                }
                return DiagnosisResult.Create("proxy", "error", "代理通道异常", "请填写有效的自定义代理地址。", true);
            }
            if (badProxy.Any(result => result.ErrorCode == "noListener"))
            {
                string address = proxy.PrimaryEndpoint;
                return DiagnosisResult.Create("noListener", "error", "代理端口未监听",
                    string.IsNullOrEmpty(address) ? "检测到代理连接被拒绝。" : address + " 无法建立连接。", true);
            }
            if (badProxy.Any(result => result.ErrorCode == "tls") &&
                (badProxy.Count == proxied.Count || badProxy.Count(result => result.ErrorCode == "tls") >= 2))
                return DiagnosisResult.Create("tls", "error", "代理节点 TLS 握手失败",
                    "代理站点的 TLS 握手或证书校验未通过。", true);
            if (badProxy.Any(result => result.ErrorCode == "proxyAuth") ||
                (proxied.Count > 0 && badProxy.Count == proxied.Count && badProxy.Any(result => result.ErrorCode != "http")))
                return DiagnosisResult.Create("proxy", "error", "代理通道异常",
                    badProxy.Any(result => result.ErrorCode == "proxyAuth") ? "代理要求身份验证。NetPulse 仅支持无凭据探测。" :
                    "代理通道无法完成端到端检测。", true);

            int failed = results.Count(result => !result.Success);
            if (failed > 0)
                return DiagnosisResult.Create("partial", failed == results.Count ? "error" : "warning", "部分站点异常",
                    string.Format(CultureInfo.InvariantCulture, "本轮 {0} / {1} 个站点检测失败。", failed, results.Count), true);
            int slow = results.Count(result => result.LatencyMs >= slowMs);
            if (slow > 0)
                return DiagnosisResult.Create("slow", "warning", "网络延迟偏高",
                    string.Format(CultureInfo.InvariantCulture, "本轮 {0} 个站点延迟达到 {1} ms。", slow, slowMs));
            if (saverRound && hasCached)
                return DiagnosisResult.Create("healthy", "healthy", "抽检站点正常", "省流抽检通过，其余站点保留最近一次结果。");
            if (proxy.Mode == "direct" || results.All(result => result.Channel == "direct"))
                return DiagnosisResult.Create("healthy", "healthy", "直连网络正常", "本轮直连站点均收到预期响应。");
            if (results.Where(result => result.Channel == "proxy").All(result => result.Route == "bypass"))
                return DiagnosisResult.Create("healthy", "healthy", "当前站点均按规则直连", "本轮代理站点按系统规则直连，均收到预期响应。");
            if (results.All(result => result.Channel == "proxy"))
                return DiagnosisResult.Create("healthy", "healthy", "代理通道可用", "本轮代理站点均收到预期响应。");
            return DiagnosisResult.Create("healthy", "healthy", "网络与代理正常", "本轮已检测站点均收到预期响应。");
        }
    }

    internal sealed class ProbeTransportException : IOException
    {
        internal readonly string Code;

        internal ProbeTransportException(string code, Exception inner = null) : base(code, inner)
        {
            Code = code;
        }
    }

    internal sealed class BufferedProtocolReader : Stream
    {
        private readonly Stream inner;
        private readonly byte[] buffer = new byte[4096];
        private int offset, end;

        internal BufferedProtocolReader(Stream stream)
        {
            inner = stream;
        }

        private async Task FillAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            end = await inner.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            offset = 0;
            token.ThrowIfCancellationRequested();
            if (end == 0) throw new EndOfStreamException();
        }

        internal async Task<string> ReadLineAsync(int limit, CancellationToken token)
        {
            var line = new StringBuilder(Math.Min(limit, 128));
            while (line.Length < limit)
            {
                token.ThrowIfCancellationRequested();
                if (offset == end) await FillAsync(token).ConfigureAwait(false);
                while (offset < end && line.Length < limit)
                {
                    byte value = buffer[offset++];
                    if (value != 10)
                    {
                        line.Append((char)value);
                        continue;
                    }
                    if (line.Length == 0 || line[line.Length - 1] != '\r') throw new IOException("Invalid HTTP line ending.");
                    line.Length--;
                    return line.ToString();
                }
            }
            throw new IOException("HTTP line exceeds the probe limit.");
        }

        internal async Task<byte[]> ReadExactAsync(int length, CancellationToken token)
        {
            var data = new byte[length];
            for (int copied = 0; copied < length;)
            {
                token.ThrowIfCancellationRequested();
                if (offset == end) await FillAsync(token).ConfigureAwait(false);
                copied += CopyBuffered(data, copied, length - copied);
            }
            return data;
        }

        private int CopyBuffered(byte[] destination, int start, int count)
        {
            int size = Math.Min(count, end - offset);
            Buffer.BlockCopy(buffer, offset, destination, start, size);
            offset += size;
            return size;
        }

        // Hand ownership to TLS. Only keep this stream as a prefix if the handshake read ahead.
        internal Stream DetachUnreadStream()
        {
            return offset == end ? inner : this;
        }

        public override int Read(byte[] destination, int start, int count)
        {
            return offset < end ? CopyBuffered(destination, start, count) : inner.Read(destination, start, count);
        }

        public override Task<int> ReadAsync(byte[] destination, int start, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return offset < end ? Task.FromResult(CopyBuffered(destination, start, count)) :
                inner.ReadAsync(destination, start, count, token);
        }

        public override bool CanRead { get { return inner.CanRead; } }
        public override bool CanWrite { get { return inner.CanWrite; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override void Flush() { inner.Flush(); }
        public override void Write(byte[] data, int start, int count) { inner.Write(data, start, count); }
        public override Task WriteAsync(byte[] data, int start, int count, CancellationToken token)
        {
            return inner.WriteAsync(data, start, count, token);
        }
        public override long Seek(long value, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class CountingStream : Stream
    {
        private readonly Stream inner;
        private long totalBytes;

        internal CountingStream(Stream stream)
        {
            inner = stream;
        }

        internal long TotalBytes { get { return Interlocked.Read(ref totalBytes); } }

        public override bool CanRead { get { return inner.CanRead; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return inner.CanWrite; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }
        public override void Flush() { inner.Flush(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            if (n > 0) Interlocked.Add(ref totalBytes, n);
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > 0) Interlocked.Add(ref totalBytes, count);
            inner.Write(buffer, offset, count);
        }

        public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback callback, object state)
        {
            return inner.BeginRead(buffer, offset, count, callback, state);
        }

        public override int EndRead(IAsyncResult asyncResult)
        {
            int n = inner.EndRead(asyncResult);
            if (n > 0) Interlocked.Add(ref totalBytes, n);
            return n;
        }

        public override IAsyncResult BeginWrite(byte[] buffer, int offset, int count, AsyncCallback callback, object state)
        {
            if (count > 0) Interlocked.Add(ref totalBytes, count);
            return inner.BeginWrite(buffer, offset, count, callback, state);
        }

        public override void EndWrite(IAsyncResult asyncResult)
        {
            inner.EndWrite(asyncResult);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int n = await inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            if (n > 0) Interlocked.Add(ref totalBytes, n);
            return n;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (count > 0) Interlocked.Add(ref totalBytes, count);
            return inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class OutboundResponse : IDisposable
    {
        private readonly HttpWebResponse webResponse;
        private readonly BufferedProtocolReader rawStream;
        private readonly Action abort;
        private readonly CancellationTokenRegistration cancellation;
        private readonly bool chunked;
        private readonly long contentLength;
        private readonly TcpClient tcp;
        private readonly CountingStream counter;

        internal readonly int StatusCode;
        internal readonly string Location;
        internal long WireBytes { get { return counter != null ? counter.TotalBytes + 320L : 0L; } }

        internal OutboundResponse(HttpWebResponse response, Action abort, CancellationTokenRegistration cancellation)
        {
            webResponse = response;
            this.abort = abort;
            this.cancellation = cancellation;
            StatusCode = (int)response.StatusCode;
            Location = response.Headers[HttpResponseHeader.Location];
            contentLength = response.ContentLength;
        }

        internal OutboundResponse(int status, Dictionary<string, string> headers, BufferedProtocolReader stream, TcpClient tcp,
            CancellationTokenRegistration cancellation, CountingStream counter = null)
        {
            StatusCode = status;
            string value;
            if (headers.TryGetValue("Location", out value)) Location = value;
            chunked = headers.TryGetValue("Transfer-Encoding", out value) &&
                value.Split(',').Any(item => item.Trim().Equals("chunked", StringComparison.OrdinalIgnoreCase));
            long size;
            contentLength = !chunked && headers.TryGetValue("Content-Length", out value) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out size) ? size : -1;
            rawStream = stream;
            this.tcp = tcp;
            this.cancellation = cancellation;
            this.counter = counter;
        }

        internal async Task<byte[]> ReadBodyAsync(int limit, bool allowPrefix, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!allowPrefix && contentLength > limit) return null;
            Stream stream = webResponse == null ? rawStream : webResponse.GetResponseStream();
            if (stream == null) return new byte[0];
            int maximum = allowPrefix ? limit : limit + 1;
            var buffer = new byte[Math.Min(8192, maximum)];
            using (var result = new MemoryStream())
            {
                long remaining = contentLength < 0 ? long.MaxValue : contentLength;
                while (result.Length < maximum && remaining > 0)
                {
                    if (chunked)
                    {
                        string header = await rawStream.ReadLineAsync(1024, token).ConfigureAwait(false);
                        if (!long.TryParse(header.Split(';')[0].Trim(), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out remaining) || remaining < 0)
                            throw new IOException("Invalid chunk header.");
                        if (remaining == 0) break;
                    }
                    do
                    {
                        int requested = (int)Math.Min(Math.Min(buffer.Length, maximum - result.Length), remaining);
                        int count = await stream.ReadAsync(buffer, 0, requested, token).ConfigureAwait(false);
                        if (count == 0)
                        {
                            if (chunked || contentLength >= 0) throw new EndOfStreamException();
                            return result.ToArray();
                        }
                        result.Write(buffer, 0, count);
                        remaining -= count;
                    } while (remaining > 0 && result.Length < maximum);

                    if (chunked && remaining == 0 && result.Length < maximum)
                    {
                        if ((await rawStream.ReadLineAsync(2, token).ConfigureAwait(false)).Length != 0)
                            throw new IOException("Invalid chunk delimiter.");
                        remaining = long.MaxValue;
                    }
                }
                return result.Length > limit ? null : result.ToArray();
            }
        }

        public void Dispose()
        {
            cancellation.Dispose();
            if (abort != null) abort();
            if (webResponse != null) webResponse.Dispose();
            if (tcp != null) tcp.Close();
            if (rawStream != null) rawStream.Dispose();
        }
    }

    internal static class OutboundHttp
    {
        internal static async Task<OutboundResponse> OpenAsync(Uri uri, string method, ProxyRoute route, CancellationToken token,
            TargetProbeResult timing = null)
        {
            token.ThrowIfCancellationRequested();
            if (route.ErrorCode != null) throw new ProbeTransportException(route.ErrorCode);
            if (route.Endpoint == null) return await OpenWebRequestAsync(uri, method, token, timing).ConfigureAwait(false);
            return await OpenProxyAsync(uri, method, route.Endpoint, token, timing).ConfigureAwait(false);
        }

        private static async Task<OutboundResponse> OpenWebRequestAsync(Uri uri, string method, CancellationToken token,
            TargetProbeResult timing)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = method;
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.AllowReadStreamBuffering = false;
            request.CookieContainer = null;
            request.UseDefaultCredentials = false;
            request.KeepAlive = false;
            request.UserAgent = "NetPulse/1.0";
            CancellationTokenRegistration cancel = token.Register(request.Abort);
            HttpWebResponse response = null;
            try
            {
                // HttpWebRequest exposes a single interval through receipt of the response headers.
                var stage = Stopwatch.StartNew();
                try { response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false); }
                catch (WebException ex)
                {
                    response = ex.Response as HttpWebResponse;
                    if (ex.Status != WebExceptionStatus.ProtocolError || response == null) throw;
                }
                finally { if (timing != null) timing.ResponseMs = (int)stage.ElapsedMilliseconds; }
                if (timing != null)
                {
                    long est = 320L + 180L + uri.AbsoluteUri.Length + (uri.Scheme == "https" ? 4500L : 0L);
                    if (response != null && response.Headers != null)
                    {
                        for (int i = 0; i < response.Headers.Count; i++)
                        {
                            string k = response.Headers.GetKey(i);
                            string v = response.Headers.Get(i);
                            est += (k != null ? k.Length : 0) + (v != null ? v.Length : 0) + 4;
                        }
                    }
                    timing.EstimatedBytes = est;
                }
                return new OutboundResponse(response, request.Abort, cancel);
            }
            catch
            {
                if (timing != null && timing.EstimatedBytes == 0)
                    timing.EstimatedBytes = uri.Scheme == "https" ? 900L : 300L;
                cancel.Dispose();
                request.Abort();
                if (response != null) response.Dispose();
                throw;
            }
        }

        private static async Task<OutboundResponse> OpenProxyAsync(Uri uri, string method, ProxyEndpoint proxy, CancellationToken token,
            TargetProbeResult timing)
        {
            var tcp = NewClient(proxy.Host);
            CancellationTokenRegistration cancel = token.Register(tcp.Close);
            Stream stream = null;
            CountingStream counter = null;
            try
            {
                var stage = Stopwatch.StartNew();
                try { await tcp.ConnectAsync(proxy.Host, proxy.Port).ConfigureAwait(false); }
                finally { if (timing != null) timing.ConnectMs = (int)stage.ElapsedMilliseconds; }
                counter = new CountingStream(tcp.GetStream());
                stream = counter;
                string authority = ProxyEndpoint.Authority(uri.IdnHost, uri.Port);
                bool secure = uri.Scheme == "https";
                BufferedProtocolReader reader = null;
                if (proxy.Scheme == "https") stream = await TlsAsync(stream, proxy.Host, token).ConfigureAwait(false);
                if (proxy.Scheme == "socks5" || secure)
                {
                    stage.Restart();
                    try
                    {
                        if (proxy.Scheme == "socks5")
                        {
                            reader = new BufferedProtocolReader(stream);
                            await OpenSocksTunnelAsync(reader, uri.IdnHost, uri.Port, token).ConfigureAwait(false);
                        }
                        else
                        {
                            await SendAsync(stream, "CONNECT " + authority + " HTTP/1.1\r\nHost: " + authority +
                                "\r\nUser-Agent: NetPulse/1.0\r\n\r\n", token).ConfigureAwait(false);
                            Dictionary<string, string> ignored = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            reader = new BufferedProtocolReader(stream);
                            int connected = await ReadHeadersAsync(reader, ignored, token).ConfigureAwait(false);
                            if (connected < 200 || connected >= 300)
                                throw new ProbeTransportException(connected == 407 ? "proxyAuth" : "proxy");
                        }
                    }
                    finally { if (timing != null) timing.TunnelMs = (int)stage.ElapsedMilliseconds; }
                }
                if (secure)
                {
                    stage.Restart();
                    try { stream = await TlsAsync(reader.DetachUnreadStream(), uri.IdnHost.Trim('[', ']'), token).ConfigureAwait(false); }
                    finally { if (timing != null) timing.TlsMs = (int)stage.ElapsedMilliseconds; }
                    reader = null;
                }
                string requestTarget = secure || proxy.Scheme == "socks5" ? uri.PathAndQuery :
                    uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int status;
                stage.Restart();
                try
                {
                    await SendAsync(stream, method + " " + requestTarget + " HTTP/1.1\r\nHost: " + authority +
                        "\r\nUser-Agent: NetPulse/1.0\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n", token)
                        .ConfigureAwait(false);
                    if (reader == null) reader = new BufferedProtocolReader(stream);
                    status = await ReadHeadersAsync(reader, headers, token).ConfigureAwait(false);
                }
                finally { if (timing != null) timing.ResponseMs = (int)stage.ElapsedMilliseconds; }
                if (status == 407 && !secure && proxy.Scheme != "socks5") throw new ProbeTransportException("proxyAuth");
                if (timing != null) timing.EstimatedBytes = counter.TotalBytes + 320L;
                return new OutboundResponse(status, headers, reader, tcp, cancel, counter);
            }
            catch
            {
                if (timing != null && counter != null && counter.TotalBytes > 0)
                    timing.EstimatedBytes = counter.TotalBytes + 180L;
                cancel.Dispose();
                tcp.Close();
                if (stream != null) stream.Dispose();
                throw;
            }
        }

        private static TcpClient NewClient(string host)
        {
            IPAddress ip;
            var client = IPAddress.TryParse(host, out ip) ? new TcpClient(ip.AddressFamily) :
                new TcpClient(Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
            if (ip == null && Socket.OSSupportsIPv6) client.Client.DualMode = true;
            client.NoDelay = true;
            return client;
        }

        private static async Task<SslStream> TlsAsync(Stream stream, string host, CancellationToken token)
        {
            var tls = new SslStream(stream, false);
            try
            {
                await tls.AuthenticateAsClientAsync(host, null, SslProtocols.None, false).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return tls;
            }
            catch (Exception ex)
            {
                tls.Dispose();
                token.ThrowIfCancellationRequested();
                if (!(ex is IOException || ex is AuthenticationException)) throw;
                throw new ProbeTransportException("tls", ex);
            }
        }

        private static async Task SocksGreetingAsync(BufferedProtocolReader stream, CancellationToken token)
        {
            byte[] greeting = { 5, 1, 0 };
            await stream.WriteAsync(greeting, 0, greeting.Length, token).ConfigureAwait(false);
            byte[] method = await stream.ReadExactAsync(2, token).ConfigureAwait(false);
            if (method[0] != 5) throw new ProbeTransportException("proxy");
            if (method[1] != 0) throw new ProbeTransportException("proxyAuth");
        }

        private static async Task OpenSocksTunnelAsync(BufferedProtocolReader stream, string host, int port, CancellationToken token)
        {
            await SocksGreetingAsync(stream, token).ConfigureAwait(false);
            IPAddress address;
            byte[] encoded;
            int offset;
            byte type;
            if (IPAddress.TryParse(host.Trim('[', ']'), out address))
            {
                encoded = address.GetAddressBytes();
                type = address.AddressFamily == AddressFamily.InterNetwork ? (byte)1 : (byte)4;
                offset = 4;
            }
            else
            {
                encoded = Encoding.ASCII.GetBytes(host);
                if (encoded.Length == 0 || encoded.Length > 255) throw new ProbeTransportException("proxy");
                type = 3;
                offset = 5;
            }
            byte[] request = new byte[offset + encoded.Length + 2];
            request[0] = 5;
            request[1] = 1;
            request[3] = type;
            if (type == 3) request[4] = (byte)encoded.Length;
            Buffer.BlockCopy(encoded, 0, request, offset, encoded.Length);
            request[request.Length - 2] = (byte)(port >> 8);
            request[request.Length - 1] = (byte)port;
            await stream.WriteAsync(request, 0, request.Length, token).ConfigureAwait(false);
            byte[] reply = await stream.ReadExactAsync(4, token).ConfigureAwait(false);
            if (reply[0] != 5 || reply[1] != 0 || reply[2] != 0) throw new ProbeTransportException("proxy");
            int tail;
            if (reply[3] == 1) tail = 4;
            else if (reply[3] == 4) tail = 16;
            else if (reply[3] == 3) tail = (await stream.ReadExactAsync(1, token).ConfigureAwait(false))[0];
            else throw new ProbeTransportException("proxy");
            await stream.ReadExactAsync(tail + 2, token).ConfigureAwait(false);
        }

        private static Task SendAsync(Stream stream, string text, CancellationToken token)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            return stream.WriteAsync(bytes, 0, bytes.Length, token);
        }

        private static async Task<int> ReadHeadersAsync(BufferedProtocolReader stream, Dictionary<string, string> headers, CancellationToken token)
        {
            int total = 0;
            for (int interim = 0; interim < 5; interim++)
            {
                string statusLine = await stream.ReadLineAsync(4096, token).ConfigureAwait(false);
                string[] parts = statusLine.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
                int status;
                if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal) ||
                    !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out status) ||
                    status < 100 || status > 599) throw new IOException("Invalid HTTP status line.");
                headers.Clear();
                while (true)
                {
                    string line = await stream.ReadLineAsync(8192, token).ConfigureAwait(false);
                    if (line.Length == 0) break;
                    total += line.Length + 2;
                    if (total > 32 * 1024) throw new IOException("HTTP headers exceed the probe limit.");
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string name = line.Substring(0, colon).Trim();
                    if (name.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                        headers[name] = line.Substring(colon + 1).Trim();
                }
                if (status == 101 || status >= 200) return status;
            }
            throw new IOException("Too many informational HTTP responses.");
        }

        internal static async Task<T> WithCancellation<T>(Task<T> work, CancellationToken token)
        {
            var canceled = new TaskCompletionSource<bool>();
            using (token.Register(() => canceled.TrySetResult(true)))
            {
                if (await Task.WhenAny(work, canceled.Task).ConfigureAwait(false) != work)
                {
                    GC.KeepAlive(work.ContinueWith(task => { GC.KeepAlive(task.Exception); }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
                    token.ThrowIfCancellationRequested();
                }
            }
            return await work.ConfigureAwait(false);
        }
    }
}
