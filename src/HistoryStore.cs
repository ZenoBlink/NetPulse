using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetPulse
{
    public sealed class TargetHistoryStat
    {
        public int Ok { get; set; }
        public int Warn { get; set; }
        public int Err { get; set; }
        public long SumMs { get; set; }
        public int MinMs { get; set; }
        public int MaxMs { get; set; }
        public long Bytes { get; set; }
    }

    public sealed class HistoryBucket
    {
        public int Slot { get; set; }
        public int Total { get; set; }
        public int Ok { get; set; }
        public int Warn { get; set; }
        public int Err { get; set; }
        public long ProxySumMs { get; set; }
        public int ProxyCount { get; set; }
        public int ProxyMinMs { get; set; }
        public int ProxyMaxMs { get; set; }
        public long DirectSumMs { get; set; }
        public int DirectCount { get; set; }
        public int DirectMinMs { get; set; }
        public int DirectMaxMs { get; set; }
        public long ProxyBytes { get; set; }
        public long DirectBytes { get; set; }
        public string Region { get; set; }
        public Dictionary<string, TargetHistoryStat> Targets { get; set; }
    }

    public sealed class HistoryEvent
    {
        public int MinuteOfDay { get; set; }
        public string Level { get; set; }
        public string Title { get; set; }
        public int DurationSec { get; set; }
    }

    public sealed class DailyHistoryFile
    {
        public string Date { get; set; }
        public List<HistoryBucket> Buckets { get; set; }
        public List<HistoryEvent> Events { get; set; }

        public DailyHistoryFile()
        {
            Buckets = new List<HistoryBucket>();
            Events = new List<HistoryEvent>();
        }
    }

    internal enum HistoryRange
    {
        Day = 0,
        Days7 = 1,
        Days14 = 2,
        Days30 = 3
    }

    internal sealed class TrendPoint
    {
        internal int Index;
        internal string Label;
        internal string ShortTick;
        internal bool HasData;
        internal bool IsFuture;
        internal double RawAvgMs;
        internal double PlotMs;
        internal int MinMs;
        internal int MaxMs;
        internal double? DirectAvgMs;
        internal int DirectMinMs;
        internal int DirectMaxMs;
        internal int Total;
        internal int Ok;
        internal int Warn;
        internal int Err;
        internal string Level;
        internal string Region;
    }

    internal sealed class HeatmapCell
    {
        internal int Index;
        internal string Label;
        internal string Tick;
        internal int Total;
        internal int Ok;
        internal int Warn;
        internal int Err;
        internal int AvgMs;
        internal int MaxMs;
        internal double UptimePct;
        internal string Level;
        internal bool IsFuture;
    }

    internal sealed class TrendEventView
    {
        internal string TimeLabel;
        internal string Level;
        internal string Title;
        internal int DurationSec;
    }

    internal sealed class HistoryViewModel
    {
        internal HistoryRange Range;
        internal int DayOffset;
        internal string ScopeId;
        internal string ScopeLabel;
        internal string ScopeChannel;
        internal bool IsSingleTarget { get { return !string.IsNullOrEmpty(ScopeId); } }
        internal string TitleText;
        internal string DateSubtitle;
        internal bool FineGranularity;
        internal bool Smooth;
        internal string GranularityLabel;
        internal int TotalSamples;
        internal double UptimePct;
        internal int AvgMs;
        internal int MinMs;
        internal int MaxMs;
        internal int DirectAvgMs;
        internal bool HasDirect;
        internal bool DirectOnly;
        internal int ErrCount;
        internal int WarnCount;
        internal int OutageEvents;
        internal int OutageSeconds;
        internal long TotalBytes;
        internal long ProxyBytes;
        internal long DirectBytes;
        internal int ActiveDays;
        internal List<TrendPoint> Points = new List<TrendPoint>();
        internal int PeakIndex = -1;
        internal int TroughIndex = -1;
        internal double ChartMaxMs = 200;
        internal List<HeatmapCell> Heatmap = new List<HeatmapCell>();
        internal string HeatmapTitle;
        internal List<TrendEventView> Events = new List<TrendEventView>();
        internal int TotalEventCount;
    }

    internal sealed class HistoryStore
    {
        internal const int RetentionDays = 30;
        private const int SlotsPerDay = 288;
        private const int MaxEventsPerDay = 48;
        private const int FlushIntervalSec = 45;
        private const long LegacyProxyBytesPerProbe = 5400L;
        private const long LegacyDirectBytesPerProbe = 5200L;
        private const long LegacyFailedBytesPerProbe = 900L;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly double[] SmoothKernel = { 0.12, 0.22, 0.32, 0.22, 0.12 };

        private readonly object gate = new object();
        private readonly object flushGate = new object();
        private readonly string historyDir;
        private readonly Dictionary<string, DailyHistoryFile> days = new Dictionary<string, DailyHistoryFile>(StringComparer.Ordinal);
        private readonly HashSet<string> dirtyDates = new HashSet<string>(StringComparer.Ordinal);
        private DateTime lastFlushUtc = DateTime.MinValue;
        private DateTime lastPruneDate = DateTime.MinValue;
        private long version;
        private bool discarded;
        private int flushQueued;

        internal HistoryStore(string dataDir)
        {
            historyDir = Path.Combine(dataDir, "history");
            LoadRecentDays();
        }

        internal long Version
        {
            get { lock (gate) return version; }
        }

        internal void DiscardPending()
        {
            lock (flushGate)
            {
                lock (gate)
                {
                    discarded = true;
                    dirtyDates.Clear();
                }
            }
        }

        internal void RecordProbe(ProbeSnapshot snap, DateTime localNow)
        {
            RecordProbe(snap, localNow, 1200);
        }

        internal void RecordProbe(ProbeSnapshot snap, DateTime localNow, int slowLatencyMs)
        {
            if (snap == null || snap.Diagnosis == null) return;
            string level = snap.Diagnosis.Level ?? "idle";
            if (level != "healthy" && level != "warning" && level != "error") return;
            string dateKey = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            int slot = Math.Max(0, Math.Min(SlotsPerDay - 1, localNow.Hour * 12 + localNow.Minute / 5));

            bool directMode = snap.Proxy != null && string.Equals(snap.Proxy.Mode, "direct", StringComparison.OrdinalIgnoreCase);
            int? proxyMs = null;
            int? directMs = null;
            if (snap.Results != null)
            {
                for (int i = 0; i < snap.Results.Count; i++)
                {
                    TargetProbeResult r = snap.Results[i];
                    if (r == null || !r.Success) continue;
                    if (directMode)
                    {
                        if (!directMs.HasValue) directMs = r.LatencyMs;
                        if (!string.IsNullOrEmpty(snap.PrimaryTargetName) &&
                            string.Equals(r.Name, snap.PrimaryTargetName, StringComparison.Ordinal))
                        {
                            directMs = r.LatencyMs;
                        }
                    }
                    else if (string.Equals(r.Channel, "direct", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!directMs.HasValue) directMs = r.LatencyMs;
                    }
                    else
                    {
                        if (!proxyMs.HasValue) proxyMs = r.LatencyMs;
                        if (!string.IsNullOrEmpty(snap.PrimaryTargetName) &&
                            string.Equals(r.Name, snap.PrimaryTargetName, StringComparison.Ordinal))
                        {
                            proxyMs = r.LatencyMs;
                        }
                    }
                }
            }
            if (directMode)
            {
                if (!directMs.HasValue && snap.PrimaryLatencyMs.HasValue)
                    directMs = snap.PrimaryLatencyMs;
            }
            else if (!proxyMs.HasValue && snap.PrimaryLatencyMs.HasValue &&
                (snap.Results == null || snap.Results.Count == 0))
            {
                proxyMs = snap.PrimaryLatencyMs;
            }
            string region = snap.Proxy != null ? RegionFlags.NormalizeCode(snap.Proxy.EgressCountryCode) : "";

            bool shouldFlush = false;
            lock (gate)
            {
                if (discarded) return;
                EnsurePrunedLocked(localNow.Date);
                DailyHistoryFile day = GetOrCreateDayLocked(dateKey);
                HistoryBucket bucket = FindOrCreateBucket(day, slot);
                bucket.Total++;
                if (level == "error") bucket.Err++;
                else if (level == "warning") bucket.Warn++;
                else bucket.Ok++;

                if (proxyMs.HasValue && proxyMs.Value >= 0)
                {
                    int ms = proxyMs.Value;
                    bucket.ProxySumMs += ms;
                    bucket.ProxyCount++;
                    if (bucket.ProxyCount == 1 || ms < bucket.ProxyMinMs) bucket.ProxyMinMs = ms;
                    if (bucket.ProxyCount == 1 || ms > bucket.ProxyMaxMs) bucket.ProxyMaxMs = ms;
                }
                if (directMs.HasValue && directMs.Value >= 0)
                {
                    int dms = directMs.Value;
                    bucket.DirectSumMs += dms;
                    bucket.DirectCount++;
                    if (bucket.DirectCount == 1 || bucket.DirectMinMs <= 0 || dms < bucket.DirectMinMs) bucket.DirectMinMs = dms;
                    if (bucket.DirectCount == 1 || dms > bucket.DirectMaxMs) bucket.DirectMaxMs = dms;
                }
                if (region.Length > 0) bucket.Region = region;

                if (snap.Results != null)
                {
                    for (int i = 0; i < snap.Results.Count; i++)
                    {
                        TargetProbeResult r = snap.Results[i];
                        if (r == null || r.FromCache || string.IsNullOrEmpty(r.Id)) continue;
                        if (bucket.Targets == null)
                            bucket.Targets = new Dictionary<string, TargetHistoryStat>(StringComparer.Ordinal);
                        TargetHistoryStat st;
                        if (!bucket.Targets.TryGetValue(r.Id, out st) || st == null)
                        {
                            st = new TargetHistoryStat();
                            bucket.Targets[r.Id] = st;
                        }
                        if (r.Success)
                        {
                            if (slowLatencyMs > 0 && r.LatencyMs >= slowLatencyMs) st.Warn++;
                            else st.Ok++;
                            if (r.LatencyMs >= 0)
                            {
                                int okCount = st.Ok + st.Warn;
                                st.SumMs += r.LatencyMs;
                                if (okCount == 1 || st.MinMs <= 0 || r.LatencyMs < st.MinMs) st.MinMs = r.LatencyMs;
                                if (okCount == 1 || r.LatencyMs > st.MaxMs) st.MaxMs = r.LatencyMs;
                            }
                        }
                        else
                        {
                            st.Err++;
                        }
                        long usedBytes = r.EstimatedBytes > 0
                            ? r.EstimatedBytes
                            : (r.Success ? (string.Equals(r.Channel, "direct", StringComparison.OrdinalIgnoreCase) ? LegacyDirectBytesPerProbe : LegacyProxyBytesPerProbe) : LegacyFailedBytesPerProbe);
                        st.Bytes += usedBytes;
                        bool isDirectRoute = directMode ||
                            string.Equals(r.Channel, "direct", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(r.Route, "direct", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(r.Route, "bypass", StringComparison.OrdinalIgnoreCase);
                        if (isDirectRoute) bucket.DirectBytes += usedBytes;
                        else bucket.ProxyBytes += usedBytes;
                    }
                }
                if (snap.ExtraProxyBytes > 0) bucket.ProxyBytes += snap.ExtraProxyBytes;

                dirtyDates.Add(dateKey);
                version++;
                DateTime utcNow = DateTime.UtcNow;
                if (lastFlushUtc == DateTime.MinValue || (utcNow - lastFlushUtc).TotalSeconds >= FlushIntervalSec)
                    shouldFlush = true;
            }
            if (shouldFlush) FlushAsync();
        }

        internal void RecordEvent(string level, string title, int durationSec, DateTime localNow)
        {
            if (string.IsNullOrEmpty(title)) return;
            if (level != "error" && level != "warning" && durationSec <= 0) return;
            string dateKey = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            int minute = Math.Max(0, Math.Min(1439, localNow.Hour * 60 + localNow.Minute));

            lock (gate)
            {
                if (discarded) return;
                EnsurePrunedLocked(localNow.Date);
                DailyHistoryFile day = GetOrCreateDayLocked(dateKey);
                if (day.Events == null) day.Events = new List<HistoryEvent>();
                day.Events.Add(new HistoryEvent
                {
                    MinuteOfDay = minute,
                    Level = level ?? "info",
                    Title = title.Length > 48 ? title.Substring(0, 48) : title,
                    DurationSec = Math.Max(0, durationSec)
                });
                if (day.Events.Count > MaxEventsPerDay)
                    day.Events.RemoveRange(0, day.Events.Count - MaxEventsPerDay);
                dirtyDates.Add(dateKey);
                version++;
            }
            FlushAsync();
        }

        internal void FlushAsync()
        {
            if (Interlocked.CompareExchange(ref flushQueued, 1, 0) != 0) return;
            Task.Run(delegate
            {
                try
                {
                    while (true)
                    {
                        Flush();
                        Interlocked.Exchange(ref flushQueued, 0);
                        bool more;
                        lock (gate) more = !discarded && dirtyDates.Count > 0;
                        if (!more || Interlocked.CompareExchange(ref flushQueued, 1, 0) != 0) break;
                    }
                }
                catch (Exception)
                {
                    Interlocked.Exchange(ref flushQueued, 0);
                }
            });
        }

        internal void Flush()
        {
            lock (flushGate)
            {
                var snapshots = new List<KeyValuePair<string, string>>();
                lock (gate)
                {
                    if (discarded || dirtyDates.Count == 0) return;
                    var serializer = ConfigStore.Serializer();
                    foreach (string key in dirtyDates)
                    {
                        DailyHistoryFile day;
                        if (days.TryGetValue(key, out day))
                        {
                            day.Buckets.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                            snapshots.Add(new KeyValuePair<string, string>(key, serializer.Serialize(day)));
                        }
                    }
                    dirtyDates.Clear();
                }
                var failedKeys = new List<string>();
                int succeeded = 0;
                for (int i = 0; i < snapshots.Count; i++)
                {
                    string path = Path.Combine(historyDir, snapshots[i].Key + ".json");
                    try
                    {
                        ConfigStore.WriteTextAtomic(path, snapshots[i].Value);
                        succeeded++;
                    }
                    catch (IOException) { failedKeys.Add(snapshots[i].Key); }
                    catch (UnauthorizedAccessException) { failedKeys.Add(snapshots[i].Key); }
                }
                lock (gate)
                {
                    if (!discarded)
                    {
                        for (int i = 0; i < failedKeys.Count; i++)
                            dirtyDates.Add(failedKeys[i]);
                    }
                    if (succeeded > 0) lastFlushUtc = DateTime.UtcNow;
                }
            }
        }

        internal HistoryViewModel BuildView(HistoryRange range, int dayOffset, bool fineGranularity, bool smooth, DateTime localNow)
        {
            return BuildView(range, dayOffset, fineGranularity, smooth, localNow, null, null, null);
        }

        internal HistoryViewModel BuildView(HistoryRange range, int dayOffset, bool fineGranularity, bool smooth, DateTime localNow,
            string targetId, string targetLabel, string targetChannel)
        {
            int clampedOffset = Math.Max(-(RetentionDays - 1), Math.Min(0, dayOffset));
            string normalizedScope = string.IsNullOrEmpty(targetId) ? "" : targetId;
            var vm = new HistoryViewModel
            {
                Range = range,
                DayOffset = clampedOffset,
                ScopeId = normalizedScope,
                ScopeLabel = normalizedScope.Length > 0 ? (string.IsNullOrEmpty(targetLabel) ? normalizedScope : targetLabel) : "整体概览",
                ScopeChannel = normalizedScope.Length > 0 ? (targetChannel ?? "") : "",
                FineGranularity = fineGranularity,
                Smooth = smooth
            };

            lock (gate)
            {
                if (range == HistoryRange.Day)
                    BuildSingleDayLocked(vm, localNow.Date.AddDays(clampedOffset), localNow, fineGranularity, normalizedScope);
                else
                    BuildMultiDayLocked(vm, range, localNow, fineGranularity, normalizedScope);
            }

            ApplySmoothingAndExtrema(vm, smooth);
            return vm;
        }

        private static bool TryGetTargetStat(HistoryBucket b, string targetId, out TargetHistoryStat stat)
        {
            stat = null;
            if (b == null || b.Targets == null || string.IsNullOrEmpty(targetId)) return false;
            return b.Targets.TryGetValue(targetId, out stat) && stat != null && (stat.Ok + stat.Warn + stat.Err) > 0;
        }

        private static long EstimateTargetBytes(TargetHistoryStat st, bool isDirect)
        {
            if (st == null) return 0;
            if (st.Bytes > 0) return st.Bytes;
            long okCnt = st.Ok + st.Warn;
            return okCnt * (isDirect ? LegacyDirectBytesPerProbe : LegacyProxyBytesPerProbe) + st.Err * LegacyFailedBytesPerProbe;
        }

        private static void AccumulateBucketBytes(HistoryBucket b, ref long proxyBytes, ref long directBytes)
        {
            if (b == null || b.Total <= 0) return;
            if (b.ProxyBytes > 0 || b.DirectBytes > 0)
            {
                proxyBytes += b.ProxyBytes;
                directBytes += b.DirectBytes;
                return;
            }
            if (b.ProxyCount > 0)
            {
                int proxySiteCount = 3;
                if (b.Targets != null && b.Targets.Count > 0)
                    proxySiteCount = Math.Max(1, b.Targets.Count - (b.DirectCount > 0 ? 1 : 0));
                proxyBytes += b.ProxyCount * (long)proxySiteCount * LegacyProxyBytesPerProbe;
            }
            if (b.DirectCount > 0)
                directBytes += b.DirectCount * LegacyDirectBytesPerProbe;
            if (b.ProxyCount == 0 && b.DirectCount == 0)
                proxyBytes += b.Total * LegacyFailedBytesPerProbe;
        }

        private void BuildSingleDayLocked(HistoryViewModel vm, DateTime targetDate, DateTime localNow, bool fine, string targetId)
        {
            bool single = !string.IsNullOrEmpty(targetId);
            bool isToday = targetDate.Date == localNow.Date;
            string dateKey = targetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            vm.TitleText = isToday ? "今日趋势" : (targetDate.ToString("MM-dd", CultureInfo.InvariantCulture) + " 趋势");
            vm.DateSubtitle = targetDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            vm.GranularityLabel = fine ? "5分" : "15分";
            vm.HeatmapTitle = isToday ? "24 小时状态分布" : (targetDate.ToString("MM-dd", CultureInfo.InvariantCulture) + " 小时状态");

            DailyHistoryFile day;
            days.TryGetValue(dateKey, out day);

            var bySlot = new HistoryBucket[SlotsPerDay];
            if (day != null && day.Buckets != null)
            {
                for (int i = 0; i < day.Buckets.Count; i++)
                {
                    HistoryBucket b = day.Buckets[i];
                    if (b != null && b.Slot >= 0 && b.Slot < SlotsPerDay) bySlot[b.Slot] = b;
                }
            }

            int nowSlot = isToday ? Math.Min(SlotsPerDay - 1, localNow.Hour * 12 + localNow.Minute / 5) : SlotsPerDay - 1;
            int stepSlots = fine ? 1 : 3;
            int pointCount = SlotsPerDay / stepSlots;

            long totalProxySum = 0, totalDirectSum = 0;
            long totalProxyBytes = 0, totalDirectBytes = 0;
            int totalProxyCnt = 0, totalDirectCnt = 0;
            int minMs = int.MaxValue, maxMs = 0;
            int directMinMs = int.MaxValue, directMaxMs = 0;
            bool singleDirect = single && string.Equals(vm.ScopeChannel, "direct", StringComparison.OrdinalIgnoreCase);

            for (int p = 0; p < pointCount; p++)
            {
                int startSlot = p * stepSlots;
                int endSlot = startSlot + stepSlots - 1;
                int startMin = startSlot * 5;
                int endMin = (endSlot + 1) * 5;

                int total = 0, ok = 0, warn = 0, err = 0;
                long pSum = 0, dSum = 0;
                int pCnt = 0, dCnt = 0;
                int bMin = int.MaxValue, bMax = 0;
                int bdMin = int.MaxValue, bdMax = 0;
                string region = "";

                for (int s = startSlot; s <= endSlot; s++)
                {
                    HistoryBucket b = bySlot[s];
                    if (b == null) continue;
                    if (single)
                    {
                        TargetHistoryStat st;
                        if (!TryGetTargetStat(b, targetId, out st)) continue;
                        int stOkCnt = st.Ok + st.Warn;
                        total += stOkCnt + st.Err;
                        ok += st.Ok;
                        warn += st.Warn;
                        err += st.Err;
                        if (stOkCnt > 0)
                        {
                            pSum += st.SumMs;
                            pCnt += stOkCnt;
                            int stAvg = (int)Math.Round(st.SumMs / (double)stOkCnt);
                            int curMin = st.MinMs > 0 ? st.MinMs : stAvg;
                            int curMax = st.MaxMs > 0 ? st.MaxMs : stAvg;
                            if (curMin < bMin) bMin = curMin;
                            if (curMax > bMax) bMax = curMax;
                        }
                        if (!string.IsNullOrEmpty(b.Region)) region = b.Region;
                        long stBytes = EstimateTargetBytes(st, singleDirect);
                        if (singleDirect) totalDirectBytes += stBytes;
                        else totalProxyBytes += stBytes;
                        continue;
                    }
                    if (b.Total <= 0) continue;
                    AccumulateBucketBytes(b, ref totalProxyBytes, ref totalDirectBytes);
                    total += b.Total;
                    ok += b.Ok;
                    warn += b.Warn;
                    err += b.Err;
                    if (b.ProxyCount > 0)
                    {
                        pSum += b.ProxySumMs;
                        pCnt += b.ProxyCount;
                        if (b.ProxyMinMs < bMin) bMin = b.ProxyMinMs;
                        if (b.ProxyMaxMs > bMax) bMax = b.ProxyMaxMs;
                    }
                    if (b.DirectCount > 0)
                    {
                        dSum += b.DirectSumMs;
                        dCnt += b.DirectCount;
                        int dAvg = (int)Math.Round(b.DirectSumMs / (double)b.DirectCount);
                        int curDMin = b.DirectMinMs > 0 ? b.DirectMinMs : dAvg;
                        int curDMax = b.DirectMaxMs > 0 ? b.DirectMaxMs : dAvg;
                        if (curDMin < bdMin) bdMin = curDMin;
                        if (curDMax > bdMax) bdMax = curDMax;
                    }
                    if (!string.IsNullOrEmpty(b.Region)) region = b.Region;
                }

                vm.TotalSamples += total;
                vm.ErrCount += err;
                vm.WarnCount += warn;
                totalProxySum += pSum;
                totalProxyCnt += pCnt;
                totalDirectSum += dSum;
                totalDirectCnt += dCnt;
                if (pCnt > 0)
                {
                    if (bMin < minMs) minMs = bMin;
                    if (bMax > maxMs) maxMs = bMax;
                }
                if (dCnt > 0)
                {
                    if (bdMin < directMinMs) directMinMs = bdMin;
                    if (bdMax > directMaxMs) directMaxMs = bdMax;
                }

                string hStart = FormatMinute(startMin);
                string hEnd = endMin >= 1440 ? "24:00" : FormatMinute(endMin);
                bool hasData = total > 0;
                double avg = pCnt > 0 ? pSum / (double)pCnt : 0;
                vm.Points.Add(new TrendPoint
                {
                    Index = p,
                    Label = hStart + "–" + hEnd,
                    ShortTick = (startMin % 360 == 0) ? (startMin / 60).ToString("00", CultureInfo.InvariantCulture) + ":00" : "",
                    HasData = hasData,
                    IsFuture = isToday && startSlot > nowSlot,
                    RawAvgMs = avg,
                    PlotMs = avg,
                    MinMs = pCnt > 0 && bMin != int.MaxValue ? bMin : 0,
                    MaxMs = pCnt > 0 ? bMax : 0,
                    DirectAvgMs = !single && dCnt > 0 ? (double?)(dSum / (double)dCnt) : null,
                    DirectMinMs = !single && dCnt > 0 && bdMin != int.MaxValue ? bdMin : 0,
                    DirectMaxMs = !single && dCnt > 0 ? bdMax : 0,
                    Total = total,
                    Ok = ok,
                    Warn = warn,
                    Err = err,
                    Level = BucketLevel(total, ok, warn, err),
                    Region = region
                });
            }

            // 24 hourly heatmap cells
            bool directOnly = !single && totalProxyCnt == 0 && totalDirectCnt > 0;
            int currentHour = isToday ? localNow.Hour : 23;
            for (int h = 0; h < 24; h++)
            {
                int total = 0, ok = 0, warn = 0, err = 0;
                long pSum = 0, dSum = 0;
                int pCnt = 0, dCnt = 0, hMax = 0, hdMax = 0;
                for (int s = h * 12; s < (h + 1) * 12; s++)
                {
                    HistoryBucket b = bySlot[s];
                    if (b == null) continue;
                    if (single)
                    {
                        TargetHistoryStat st;
                        if (!TryGetTargetStat(b, targetId, out st)) continue;
                        int stOkCnt = st.Ok + st.Warn;
                        total += stOkCnt + st.Err;
                        ok += st.Ok;
                        warn += st.Warn;
                        err += st.Err;
                        if (stOkCnt > 0)
                        {
                            pSum += st.SumMs;
                            pCnt += stOkCnt;
                            int stCurMax = st.MaxMs > 0 ? st.MaxMs : (int)Math.Round(st.SumMs / (double)stOkCnt);
                            if (stCurMax > hMax) hMax = stCurMax;
                        }
                        continue;
                    }
                    if (b.Total <= 0) continue;
                    total += b.Total;
                    ok += b.Ok;
                    warn += b.Warn;
                    err += b.Err;
                    pSum += b.ProxySumMs;
                    pCnt += b.ProxyCount;
                    if (b.ProxyCount > 0 && b.ProxyMaxMs > hMax) hMax = b.ProxyMaxMs;
                    if (b.DirectCount > 0)
                    {
                        dSum += b.DirectSumMs;
                        dCnt += b.DirectCount;
                        int dCurMax = b.DirectMaxMs > 0 ? b.DirectMaxMs : (int)Math.Round(b.DirectSumMs / (double)b.DirectCount);
                        if (dCurMax > hdMax) hdMax = dCurMax;
                    }
                }
                vm.Heatmap.Add(new HeatmapCell
                {
                    Index = h,
                    Label = h.ToString("00", CultureInfo.InvariantCulture) + ":00–" + (h + 1).ToString("00", CultureInfo.InvariantCulture) + ":00",
                    Tick = h.ToString("00", CultureInfo.InvariantCulture),
                    Total = total,
                    Ok = ok,
                    Warn = warn,
                    Err = err,
                    AvgMs = directOnly
                        ? (dCnt > 0 ? (int)Math.Round(dSum / (double)dCnt) : 0)
                        : (pCnt > 0 ? (int)Math.Round(pSum / (double)pCnt) : 0),
                    MaxMs = directOnly ? hdMax : hMax,
                    UptimePct = total > 0 ? (ok + warn) * 100.0 / total : 0,
                    Level = BucketLevel(total, ok, warn, err),
                    IsFuture = isToday && h > currentHour
                });
            }

            // Events for the day (newest first)
            if (day != null && day.Events != null)
            {
                for (int i = day.Events.Count - 1; i >= 0; i--)
                {
                    HistoryEvent ev = day.Events[i];
                    if (ev == null) continue;
                    if (!single)
                    {
                        if (ev.Level == "error") vm.OutageEvents++;
                        vm.OutageSeconds += ev.DurationSec;
                    }
                    vm.TotalEventCount++;
                    if (vm.Events.Count < 6)
                    {
                        vm.Events.Add(new TrendEventView
                        {
                            TimeLabel = FormatMinute(ev.MinuteOfDay),
                            Level = ev.Level,
                            Title = ev.Title,
                            DurationSec = ev.DurationSec
                        });
                    }
                }
            }

            vm.ProxyBytes = totalProxyBytes;
            vm.DirectBytes = totalDirectBytes;
            vm.TotalBytes = totalProxyBytes + totalDirectBytes;
            vm.ActiveDays = vm.TotalSamples > 0 ? 1 : 0;
            FinalizeSummary(vm, totalProxySum, totalProxyCnt, totalDirectSum, totalDirectCnt, minMs, maxMs, directMinMs, directMaxMs);
        }

        private void BuildMultiDayLocked(HistoryViewModel vm, HistoryRange range, DateTime localNow, bool fine, string targetId)
        {
            bool single = !string.IsNullOrEmpty(targetId);
            bool singleDirect = single && string.Equals(vm.ScopeChannel, "direct", StringComparison.OrdinalIgnoreCase);
            int dayCount = range == HistoryRange.Days7 ? 7 : range == HistoryRange.Days14 ? 14 : 30;
            DateTime endDate = localNow.Date;
            DateTime startDate = endDate.AddDays(-(dayCount - 1));
            int hoursPerPoint = range == HistoryRange.Days7 ? (fine ? 1 : 3)
                : range == HistoryRange.Days14 ? (fine ? 2 : 6)
                : (fine ? 4 : 12);
            int slotsPerPoint = hoursPerPoint * 12;
            int pointsPerDay = 24 / hoursPerPoint;

            vm.TitleText = "近 " + dayCount.ToString(CultureInfo.InvariantCulture) + " 天趋势";
            vm.DateSubtitle = startDate.ToString("MM-dd", CultureInfo.InvariantCulture) + " – " + endDate.ToString("MM-dd", CultureInfo.InvariantCulture);
            vm.GranularityLabel = fine ? "细" : "中";
            vm.HeatmapTitle = "近 " + dayCount.ToString(CultureInfo.InvariantCulture) + " 天每日状态";

            long totalProxySum = 0, totalDirectSum = 0;
            long totalProxyBytes = 0, totalDirectBytes = 0;
            int totalProxyCnt = 0, totalDirectCnt = 0;
            int minMs = int.MaxValue, maxMs = 0;
            int directMinMs = int.MaxValue, directMaxMs = 0;
            int activeDays = 0;
            var dayDirectAvg = new int[dayCount];
            var dayDirectMax = new int[dayCount];
            var collectedEvents = new List<KeyValuePair<DateTime, HistoryEvent>>();

            int pIndex = 0;
            for (int d = 0; d < dayCount; d++)
            {
                DateTime date = startDate.AddDays(d);
                bool isToday = date == endDate;
                string key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string shortDate = date.ToString("MM-dd", CultureInfo.InvariantCulture);

                DailyHistoryFile day;
                days.TryGetValue(key, out day);
                var bySlot = new HistoryBucket[SlotsPerDay];
                if (day != null && day.Buckets != null)
                {
                    for (int i = 0; i < day.Buckets.Count; i++)
                    {
                        HistoryBucket b = day.Buckets[i];
                        if (b != null && b.Slot >= 0 && b.Slot < SlotsPerDay) bySlot[b.Slot] = b;
                    }
                }

                int dayTotal = 0, dayOk = 0, dayWarn = 0, dayErr = 0;
                long dayProxySum = 0, dayDirectSum = 0;
                int dayProxyCnt = 0, dayDirectCnt = 0, dayMax = 0, dayDMax = 0;
                int nowSlot = isToday ? Math.Min(SlotsPerDay - 1, localNow.Hour * 12 + localNow.Minute / 5) : SlotsPerDay - 1;

                for (int seg = 0; seg < pointsPerDay; seg++)
                {
                    int startSlot = seg * slotsPerPoint;
                    int endSlot = startSlot + slotsPerPoint - 1;
                    int total = 0, ok = 0, warn = 0, err = 0;
                    long pSum = 0, dSum = 0;
                    int pCnt = 0, dCnt = 0;
                    int bMin = int.MaxValue, bMax = 0;
                    int bdMin = int.MaxValue, bdMax = 0;
                    string region = "";

                    for (int s = startSlot; s <= endSlot; s++)
                    {
                        HistoryBucket b = bySlot[s];
                        if (b == null) continue;
                        if (single)
                        {
                            TargetHistoryStat st;
                            if (!TryGetTargetStat(b, targetId, out st)) continue;
                            int stOkCnt = st.Ok + st.Warn;
                            total += stOkCnt + st.Err;
                            ok += st.Ok;
                            warn += st.Warn;
                            err += st.Err;
                            if (stOkCnt > 0)
                            {
                                pSum += st.SumMs;
                                pCnt += stOkCnt;
                                int stAvg = (int)Math.Round(st.SumMs / (double)stOkCnt);
                                int curMin = st.MinMs > 0 ? st.MinMs : stAvg;
                                int curMax = st.MaxMs > 0 ? st.MaxMs : stAvg;
                                if (curMin < bMin) bMin = curMin;
                                if (curMax > bMax) bMax = curMax;
                            }
                            if (!string.IsNullOrEmpty(b.Region)) region = b.Region;
                            long stBytes = EstimateTargetBytes(st, singleDirect);
                            if (singleDirect) totalDirectBytes += stBytes;
                            else totalProxyBytes += stBytes;
                            continue;
                        }
                        if (b.Total <= 0) continue;
                        AccumulateBucketBytes(b, ref totalProxyBytes, ref totalDirectBytes);
                        total += b.Total;
                        ok += b.Ok;
                        warn += b.Warn;
                        err += b.Err;
                        if (b.ProxyCount > 0)
                        {
                            pSum += b.ProxySumMs;
                            pCnt += b.ProxyCount;
                            if (b.ProxyMinMs < bMin) bMin = b.ProxyMinMs;
                            if (b.ProxyMaxMs > bMax) bMax = b.ProxyMaxMs;
                        }
                        if (b.DirectCount > 0)
                        {
                            dSum += b.DirectSumMs;
                            dCnt += b.DirectCount;
                            int dAvg = (int)Math.Round(b.DirectSumMs / (double)b.DirectCount);
                            int curDMin = b.DirectMinMs > 0 ? b.DirectMinMs : dAvg;
                            int curDMax = b.DirectMaxMs > 0 ? b.DirectMaxMs : dAvg;
                            if (curDMin < bdMin) bdMin = curDMin;
                            if (curDMax > bdMax) bdMax = curDMax;
                        }
                        if (!string.IsNullOrEmpty(b.Region)) region = b.Region;
                    }

                    dayTotal += total;
                    dayOk += ok;
                    dayWarn += warn;
                    dayErr += err;
                    dayProxySum += pSum;
                    dayProxyCnt += pCnt;
                    dayDirectSum += dSum;
                    dayDirectCnt += dCnt;
                    if (pCnt > 0 && bMax > dayMax) dayMax = bMax;
                    if (dCnt > 0 && bdMax > dayDMax) dayDMax = bdMax;

                    vm.TotalSamples += total;
                    vm.ErrCount += err;
                    vm.WarnCount += warn;
                    totalProxySum += pSum;
                    totalProxyCnt += pCnt;
                    totalDirectSum += dSum;
                    totalDirectCnt += dCnt;
                    if (pCnt > 0)
                    {
                        if (bMin < minMs) minMs = bMin;
                        if (bMax > maxMs) maxMs = bMax;
                    }
                    if (dCnt > 0)
                    {
                        if (bdMin < directMinMs) directMinMs = bdMin;
                        if (bdMax > directMaxMs) directMaxMs = bdMax;
                    }

                    int startH = seg * hoursPerPoint;
                    int endH = startH + hoursPerPoint;
                    double avg = pCnt > 0 ? pSum / (double)pCnt : 0;
                    vm.Points.Add(new TrendPoint
                    {
                        Index = pIndex++,
                        Label = shortDate + " " + startH.ToString("00", CultureInfo.InvariantCulture) + ":00–" + endH.ToString("00", CultureInfo.InvariantCulture) + ":00",
                        ShortTick = seg == 0 ? shortDate : "",
                        HasData = total > 0,
                        IsFuture = isToday && startSlot > nowSlot,
                        RawAvgMs = avg,
                        PlotMs = avg,
                        MinMs = pCnt > 0 && bMin != int.MaxValue ? bMin : 0,
                        MaxMs = pCnt > 0 ? bMax : 0,
                        DirectAvgMs = !single && dCnt > 0 ? (double?)(dSum / (double)dCnt) : null,
                        DirectMinMs = !single && dCnt > 0 && bdMin != int.MaxValue ? bdMin : 0,
                        DirectMaxMs = !single && dCnt > 0 ? bdMax : 0,
                        Total = total,
                        Ok = ok,
                        Warn = warn,
                        Err = err,
                        Level = BucketLevel(total, ok, warn, err),
                        Region = region
                    });
                }

                if (dayTotal > 0) activeDays++;
                dayDirectAvg[d] = dayDirectCnt > 0 ? (int)Math.Round(dayDirectSum / (double)dayDirectCnt) : 0;
                dayDirectMax[d] = dayDMax;

                vm.Heatmap.Add(new HeatmapCell
                {
                    Index = d,
                    Label = shortDate,
                    Tick = shortDate,
                    Total = dayTotal,
                    Ok = dayOk,
                    Warn = dayWarn,
                    Err = dayErr,
                    AvgMs = dayProxyCnt > 0 ? (int)Math.Round(dayProxySum / (double)dayProxyCnt) : 0,
                    MaxMs = dayMax,
                    UptimePct = dayTotal > 0 ? (dayOk + dayWarn) * 100.0 / dayTotal : 0,
                    Level = BucketLevel(dayTotal, dayOk, dayWarn, dayErr),
                    IsFuture = false
                });

                if (day != null && day.Events != null)
                {
                    for (int i = 0; i < day.Events.Count; i++)
                    {
                        HistoryEvent ev = day.Events[i];
                        if (ev == null) continue;
                        if (!single)
                        {
                            if (ev.Level == "error") vm.OutageEvents++;
                            vm.OutageSeconds += ev.DurationSec;
                        }
                        vm.TotalEventCount++;
                        collectedEvents.Add(new KeyValuePair<DateTime, HistoryEvent>(date.AddMinutes(ev.MinuteOfDay), ev));
                    }
                }
            }

            if (!single && totalProxyCnt == 0 && totalDirectCnt > 0)
            {
                for (int d = 0; d < vm.Heatmap.Count && d < dayCount; d++)
                {
                    vm.Heatmap[d].AvgMs = dayDirectAvg[d];
                    vm.Heatmap[d].MaxMs = dayDirectMax[d];
                }
            }

            collectedEvents.Sort((a, b) => b.Key.CompareTo(a.Key));
            for (int i = 0; i < collectedEvents.Count && i < 6; i++)
            {
                DateTime ts = collectedEvents[i].Key;
                HistoryEvent ev = collectedEvents[i].Value;
                vm.Events.Add(new TrendEventView
                {
                    TimeLabel = ts.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                    Level = ev.Level,
                    Title = ev.Title,
                    DurationSec = ev.DurationSec
                });
            }

            vm.ProxyBytes = totalProxyBytes;
            vm.DirectBytes = totalDirectBytes;
            vm.TotalBytes = totalProxyBytes + totalDirectBytes;
            vm.ActiveDays = activeDays;
            FinalizeSummary(vm, totalProxySum, totalProxyCnt, totalDirectSum, totalDirectCnt, minMs, maxMs, directMinMs, directMaxMs);
        }

        private static void FinalizeSummary(HistoryViewModel vm, long proxySum, int proxyCnt, long directSum, int directCnt,
            int minMs, int maxMs, int directMinMs, int directMaxMs)
        {
            if (vm.TotalSamples > 0)
                vm.UptimePct = (vm.TotalSamples - vm.ErrCount) * 100.0 / vm.TotalSamples;
            if (directCnt > 0)
            {
                vm.HasDirect = true;
                vm.DirectAvgMs = (int)Math.Round(directSum / (double)directCnt);
            }
            if (proxyCnt > 0)
            {
                vm.AvgMs = (int)Math.Round(proxySum / (double)proxyCnt);
                vm.MinMs = minMs == int.MaxValue ? 0 : minMs;
                vm.MaxMs = maxMs;
            }
            else if (directCnt > 0)
            {
                vm.DirectOnly = true;
                vm.AvgMs = vm.DirectAvgMs;
                vm.MinMs = directMinMs == int.MaxValue ? vm.DirectAvgMs : directMinMs;
                vm.MaxMs = directMaxMs > 0 ? directMaxMs : vm.DirectAvgMs;
                for (int i = 0; i < vm.Points.Count; i++)
                {
                    TrendPoint p = vm.Points[i];
                    if (p.DirectAvgMs.HasValue && p.DirectAvgMs.Value > 0)
                    {
                        p.RawAvgMs = p.DirectAvgMs.Value;
                        p.PlotMs = p.DirectAvgMs.Value;
                        int rounded = (int)Math.Round(p.DirectAvgMs.Value);
                        p.MinMs = p.DirectMinMs > 0 ? p.DirectMinMs : rounded;
                        p.MaxMs = p.DirectMaxMs > 0 ? p.DirectMaxMs : rounded;
                        p.DirectAvgMs = null;
                    }
                }
            }
        }

        private static void ApplySmoothingAndExtrema(HistoryViewModel vm, bool smooth)
        {
            List<TrendPoint> pts = vm.Points;
            int n = pts.Count;
            if (n == 0) return;

            if (smooth)
            {
                for (int i = 0; i < n; i++)
                {
                    if (!pts[i].HasData || pts[i].RawAvgMs <= 0) continue;
                    double wSum = 0;
                    double vSum = 0;
                    for (int k = -2; k <= 2; k++)
                    {
                        int idx = i + k;
                        if (idx < 0 || idx >= n) continue;
                        if (!pts[idx].HasData || pts[idx].RawAvgMs <= 0) continue;
                        // Stop smoothing across gaps so isolated segments stay faithful.
                        bool contiguous = true;
                        if (k != 0)
                        {
                            int step = k > 0 ? 1 : -1;
                            for (int mid = i + step; mid != idx; mid += step)
                            {
                                if (!pts[mid].HasData || pts[mid].RawAvgMs <= 0) { contiguous = false; break; }
                            }
                        }
                        if (!contiguous) continue;
                        double w = SmoothKernel[k + 2];
                        wSum += w;
                        vSum += pts[idx].RawAvgMs * w;
                    }
                    pts[i].PlotMs = wSum > 0 ? vSum / wSum : pts[i].RawAvgMs;
                }
            }

            double peakVal = -1;
            double troughVal = double.MaxValue;
            int activeCount = 0;
            double chartMax = 100;

            for (int i = 0; i < n; i++)
            {
                TrendPoint p = pts[i];
                if (!p.HasData || p.RawAvgMs <= 0) continue;
                activeCount++;
                if (p.PlotMs > chartMax) chartMax = p.PlotMs;
                if (p.DirectAvgMs.HasValue && p.DirectAvgMs.Value > chartMax) chartMax = p.DirectAvgMs.Value;
                if (p.RawAvgMs > peakVal)
                {
                    peakVal = p.RawAvgMs;
                    vm.PeakIndex = i;
                }
                if (p.RawAvgMs < troughVal)
                {
                    troughVal = p.RawAvgMs;
                    vm.TroughIndex = i;
                }
            }

            if (activeCount < 2 || vm.PeakIndex == vm.TroughIndex)
            {
                vm.TroughIndex = -1;
                if (activeCount < 1) vm.PeakIndex = -1;
            }
            vm.ChartMaxMs = NiceCeiling(chartMax * 1.18);
        }

        private static double NiceCeiling(double value)
        {
            if (value <= 100) return 100;
            if (value <= 200) return 200;
            if (value <= 300) return 300;
            if (value <= 500) return 500;
            if (value <= 800) return 800;
            if (value <= 1000) return 1000;
            if (value <= 1500) return 1500;
            if (value <= 2000) return 2000;
            if (value <= 3000) return 3000;
            return Math.Ceiling(value / 1000.0) * 1000.0;
        }

        private static string BucketLevel(int total, int ok, int warn, int err)
        {
            if (total <= 0) return "none";
            if (err > 0 && (err * 10 >= total || ok + warn == 0)) return "error";
            if (err > 0 || warn > 0) return "warning";
            return "healthy";
        }

        private static string FormatMinute(int minuteOfDay)
        {
            int m = Math.Max(0, Math.Min(1439, minuteOfDay));
            return (m / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (m % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private DailyHistoryFile GetOrCreateDayLocked(string dateKey)
        {
            DailyHistoryFile day;
            if (!days.TryGetValue(dateKey, out day))
            {
                day = new DailyHistoryFile { Date = dateKey };
                days[dateKey] = day;
            }
            return day;
        }

        private static HistoryBucket FindOrCreateBucket(DailyHistoryFile day, int slot)
        {
            if (day.Buckets == null) day.Buckets = new List<HistoryBucket>();
            for (int i = day.Buckets.Count - 1; i >= 0; i--)
                if (day.Buckets[i].Slot == slot) return day.Buckets[i];
            var created = new HistoryBucket { Slot = slot };
            day.Buckets.Add(created);
            return created;
        }

        private void LoadRecentDays()
        {
            lock (gate)
            {
                DateTime cutoff = DateTime.Now.Date.AddDays(-(RetentionDays - 1));
                lastPruneDate = DateTime.Now.Date;
                if (!Directory.Exists(historyDir)) return;
                var serializer = ConfigStore.Serializer();
                string[] files;
                try { files = Directory.GetFiles(historyDir, "*.json"); }
                catch (IOException) { return; }
                catch (UnauthorizedAccessException) { return; }

                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    string name = Path.GetFileNameWithoutExtension(file);
                    DateTime parsed;
                    if (!DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                        continue;
                    if (parsed.Date < cutoff)
                    {
                        try { File.Delete(file); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        continue;
                    }
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length > 2 * 1024 * 1024) continue;
                        string json = File.ReadAllText(file, Utf8);
                        DailyHistoryFile day = serializer.Deserialize<DailyHistoryFile>(json);
                        if (day != null)
                        {
                            day.Date = name;
                            if (day.Buckets == null) day.Buckets = new List<HistoryBucket>();
                            if (day.Events == null) day.Events = new List<HistoryEvent>();
                            days[name] = day;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException))
                            throw;
                    }
                }
            }
        }

        private void EnsurePrunedLocked(DateTime today)
        {
            if (today == lastPruneDate) return;
            lastPruneDate = today;
            DateTime cutoff = today.AddDays(-(RetentionDays - 1));
            var removeKeys = new List<string>();
            foreach (string key in days.Keys)
            {
                DateTime parsed;
                if (DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) &&
                    parsed.Date < cutoff)
                    removeKeys.Add(key);
            }
            for (int i = 0; i < removeKeys.Count; i++)
            {
                days.Remove(removeKeys[i]);
                dirtyDates.Remove(removeKeys[i]);
                try { File.Delete(Path.Combine(historyDir, removeKeys[i] + ".json")); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
