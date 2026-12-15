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
    internal sealed class IncidentStore
    {
        private const int ByteLimit = 128 * 1024;
        private const int RecordLimit = 100;
        private readonly string root, folder;
        private readonly object gate = new object();
        private readonly Dictionary<string, IncidentRecord> pending = new Dictionary<string, IncidentRecord>();
        private readonly Queue<string> order = new Queue<string>();
        private readonly Dictionary<string, Entry> index = new Dictionary<string, Entry>();
        private readonly CancellationTokenSource discard = new CancellationTokenSource();
        private Task writer;
        private bool draining, stopped, pruneRequested;
        private DateTime nextPrune;
        private volatile bool unavailable;

        private sealed class Entry
        {
            internal string Start;
            internal object Summary;
        }

        internal event Action Changed;
        internal bool Unavailable { get { return unavailable; } }
        internal Task Ready { get; private set; }

        internal IncidentStore(string dataDir)
        {
            root = dataDir;
            folder = Path.Combine(root, "incidents");
            nextPrune = DateTime.UtcNow.Date.AddDays(1);
            writer = Ready = Task.Run((Func<Task>)Initialize);
        }

        internal static bool ValidId(string id)
        {
            Guid value;
            return id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out value) &&
                value.ToString("N") == id;
        }

        // Treat disk data as untrusted, including records in portable copies.
        private static bool ValidUtc(string text)
        {
            DateTime parsed;
            return DateTime.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed)
                && parsed.Kind == DateTimeKind.Utc;
        }

        private static bool In(string value, params string[] allowed)
        {
            return value != null && Array.IndexOf(allowed, value) >= 0;
        }

        private static bool Valid(IncidentRecord r)
        {
            if (r == null || r.SchemaVersion != 1 || !ValidId(r.Id) || !ValidUtc(r.StartedUtcIso) ||
                (r.FirstRecoveredUtcIso != null && !ValidUtc(r.FirstRecoveredUtcIso)) ||
                (r.ClosedUtcIso != null && !ValidUtc(r.ClosedUtcIso)) ||
                (r.InterruptedReason != null && !IncidentReport.Reasons.ContainsKey(r.InterruptedReason)) ||
                !In(r.State, "Open", "Recovering", "Closed", "Interrupted") ||
                !In(r.Category, "local_proxy_entry", "proxy", "direct", "tun") ||
                !In(r.Confidence, "high", "low") || !In(r.GatewayResult, "pending", "skipped", "reachable", "no_reply") ||
                r.DurationMs < 0 || r.Changes == null || r.Changes.Count == 0 || r.Changes.Count > 8 ||
                r.Changes.Any(c => c == null || !ValidUtc(c.UtcIso) || c.Stage == null || !IncidentReport.Stages.ContainsKey(c.Stage)) ||
                r.Snapshots == null || r.Snapshots.Count > 4 || !r.Snapshots.Any(s => s != null && s.Kind == "onset"))
                return false;
            foreach (var s in r.Snapshots)
            {
                if (s == null || !ValidUtc(s.CheckedAtUtcIso) || !In(s.Kind, "baseline", "onset", "review", "recovery") ||
                    !In(s.ProxyPathKind, "none", "tun", "explicit", "mixed") || s.Targets == null || s.Targets.Count > 512)
                    return false;
                foreach (var t in s.Targets)
                {
                    if (t == null || (t.PresetId == null ? t.CustomOrdinal < 1 || t.CustomOrdinal > 64 :
                        !IncidentReport.Presets.ContainsKey(t.PresetId) || t.CustomOrdinal != 0) ||
                        !In(t.Route, "http", "https", "socks5", "direct", "bypass", "tun", "proxy") ||
                        t.ErrorCode != IncidentReport.SafeError(t.ErrorCode) ||
                        (t.FailureStage != "" && t.FailureStage != IncidentReport.SafeStage(t.FailureStage))) return false;
                }
            }
            return true;
        }

        internal static byte[] Encode(IncidentRecord record)
        {
            if (!Valid(record)) throw new InvalidDataException();
            var r = record.Copy();
            var serializer = ConfigStore.Serializer();
            int limit = r.Snapshots.Max(s => s.Targets.Count);
            while (true)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(r));
                if (bytes.Length <= ByteLimit) return bytes;
                r.Truncated = true;
                if (limit > 0)
                {
                    limit /= 2;
                    r.Snapshots = r.Snapshots.Select(s => s.Limit(limit)).ToList();
                }
                else if (r.Changes.Count > 2)
                {
                    r.Changes.RemoveAt(1);
                    r.OmittedChanges++;
                }
                else throw new InvalidDataException();
            }
        }

        private static bool Regular(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
        }

        private static bool StorageError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
                ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException || ex is NotSupportedException;
        }

        private bool SafeFolder()
        {
            return Regular(root) && Regular(folder);
        }

        internal IncidentRecord Read(string id)
        {
            if (!ValidId(id) || discard.IsCancellationRequested) return null;
            string path = Path.Combine(folder, id + ".json");
            try
            {
                if (!SafeFolder() || !Regular(path)) return null;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (file.Length == 0 || file.Length > ByteLimit) return null;
                    using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
                    {
                        var record = ConfigStore.Serializer().Deserialize<IncidentRecord>(reader.ReadToEnd());
                        return Valid(record) && record.Id == id ? record : null;
                    }
                }
            }
            catch (Exception ex) { if (!StorageError(ex)) throw; return null; }
        }

        private void Index(IncidentRecord record)
        {
            var item = new Entry { Start = record.StartedUtcIso, Summary = IncidentReport.Summary(record) };
            lock (gate) index[record.Id] = item;
        }

        internal object[] List()
        {
            lock (gate) return index.Values.OrderByDescending(e => e.Start, StringComparer.Ordinal)
                .Take(RecordLimit).Select(e => e.Summary).ToArray();
        }

        private async Task Initialize()
        {
            try
            {
                foreach (string id in Prune())
                {
                    if (discard.IsCancellationRequested) break;
                    IncidentRecord r = Read(id);
                    if (r == null) continue;
                    if (r.State == "Open" || r.State == "Recovering")
                    {
                        r.State = "Interrupted";
                        r.InterruptedReason = "restart";
                        r.ClosedUtcIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                        if (r.GatewayResult == "pending") r.GatewayResult = "skipped";
                        await Write(r).ConfigureAwait(false);
                    }
                    Index(r);
                }
            }
            catch (Exception ex) { if (!StorageError(ex)) throw; unavailable = true; }
        }

        private List<string> Prune()
        {
            var kept = new List<string>();
            if (!SafeFolder() || !Directory.Exists(folder)) return kept;
            DateTime cutoff = DateTime.UtcNow.AddDays(-30);
            var files = new DirectoryInfo(folder).EnumerateFiles("*.json")
                .Where(f => f.Extension == ".json" && ValidId(Path.GetFileNameWithoutExtension(f.Name)) &&
                    (f.Attributes & FileAttributes.ReparsePoint) == 0).OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (FileInfo file in files)
            {
                if (discard.IsCancellationRequested) break;
                string id = Path.GetFileNameWithoutExtension(file.Name);
                if (file.LastWriteTimeUtc >= cutoff && kept.Count < RecordLimit) kept.Add(id);
                else if (SafeFolder() && Regular(file.FullName))
                {
                    File.Delete(file.FullName);
                    lock (gate) index.Remove(id);
                }
            }
            return kept;
        }

        internal void Maintain()
        {
            lock (gate)
            {
                DateTime now = DateTime.UtcNow;
                if (stopped || now < nextPrune) return;
                nextPrune = now.Date.AddDays(1);
                pruneRequested = true;
                StartWriter();
            }
        }

        internal void Save(IncidentRecord record)
        {
            lock (gate)
            {
                if (stopped || !ValidId(record.Id)) return;
                if (!pending.ContainsKey(record.Id))
                {
                    if (order.Count >= RecordLimit) pending.Remove(order.Dequeue());
                    order.Enqueue(record.Id);
                }
                pending[record.Id] = record;
                StartWriter();
            }
        }

        private void StartWriter()
        {
            if (draining) return;
            draining = true;
            writer = Task.Run((Func<Task>)Drain);
        }

        private async Task Drain()
        {
            await Ready.ConfigureAwait(false);
            while (true)
            {
                IncidentRecord record = null;
                bool prune;
                lock (gate)
                {
                    prune = pruneRequested;
                    pruneRequested = false;
                    if (order.Count > 0)
                    {
                        string id = order.Dequeue();
                        record = pending[id];
                        pending.Remove(id);
                    }
                    else if (!prune) { draining = false; return; }
                }
                try
                {
                    if (record != null && await Write(record).ConfigureAwait(false))
                    {
                        lock (gate) prune |= !index.ContainsKey(record.Id);
                        Index(record);
                    }
                    if (prune) Prune();
                }
                catch (Exception ex) { if (!StorageError(ex)) throw; unavailable = true; }
                Action changed = Changed;
                if (changed != null && !discard.IsCancellationRequested) changed();
            }
        }

        private async Task<bool> Write(IncidentRecord record)
        {
            byte[] bytes = Encode(record);
            string path = Path.Combine(folder, record.Id + ".json");
            for (int attempt = 0; !discard.IsCancellationRequested; attempt++)
            {
                try
                {
                    if (!SafeFolder() || !Regular(path)) { unavailable = true; return false; }
                    ConfigStore.WriteBytesAtomic(path, bytes);
                    unavailable = false;
                    return true;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    if (attempt >= 2) { unavailable = true; return false; }
                }
                try { await Task.Delay(attempt == 0 ? 500 : 2000, discard.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return false; }
            }
            return false;
        }

        internal Task Stop(bool dropPending)
        {
            lock (gate)
            {
                stopped = true;
                if (dropPending)
                {
                    pending.Clear();
                    order.Clear();
                    pruneRequested = false;
                    discard.Cancel();
                }
                return writer;
            }
        }

        internal static void Clean(string dataDir)
        {
            string dir = Path.Combine(dataDir, "incidents");
            if (!Regular(dataDir) || !Regular(dir) || !Directory.Exists(dir)) return;
            foreach (string path in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                string ext = Path.GetExtension(path);
                bool owned = (ext == ".json" && ValidId(name)) ||
                    (ext == ".tmp" && name.StartsWith(".netpulse-", StringComparison.Ordinal) && ValidId(name.Substring(10)));
                if (owned && Regular(path)) File.Delete(path);
            }
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
    }
}
