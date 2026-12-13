using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetPulse
{
    internal sealed class FaviconFetchResult
    {
        internal string DataUri;
        internal bool Fresh;
    }

    internal sealed class FaviconFetcher
    {
        private const int IconLimit = 256 * 1024;
        private const int HtmlLimit = 64 * 1024;
        private static readonly Regex Link = new Regex(@"<link(?=\s)[^>]{1,2048}>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Attribute = new Regex(
            @"(?<key>[\w-]+)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly ConfigStore store;
        private readonly ProxyDetector detector;

        internal FaviconFetcher(ConfigStore store, ProxyDetector detector)
        {
            this.store = store;
            this.detector = detector;
        }

        internal byte[] CachedBytes(ProbeTarget target)
        {
            try
            {
                string path = CachePath(target);
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > IconLimit) return null;
                byte[] bytes = File.ReadAllBytes(path);
                return Mime(bytes) == null ? null : bytes;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal string CachedDataUri(ProbeTarget target)
        {
            byte[] bytes = CachedBytes(target);
            return bytes == null ? null : ToDataUri(bytes);
        }

        internal async Task<FaviconFetchResult> FetchAsync(ProbeTarget target, AppConfig config, CancellationToken token)
        {
            Uri site = new Uri(target.Url);
            string origin = site.GetLeftPart(UriPartial.Authority);
            byte[] icon = null;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(4000);
                try
                {
                    ProxyInspection inspection = await detector.InspectAsync(config, false, deadline.Token).ConfigureAwait(false);
                    var rootIcon = new Uri(origin + "/favicon.ico");
                    icon = await TryIconAsync(rootIcon, target, inspection, 1050, deadline.Token).ConfigureAwait(false);
                    if (icon == null)
                    {
                        Uri link = await FindLinkAsync(new Uri(origin + "/"), target, inspection, deadline.Token).ConfigureAwait(false);
                        if (link != null && link != rootIcon)
                            icon = await TryIconAsync(link, target, inspection, 1100, deadline.Token).ConfigureAwait(false);
                    }
                    if (icon == null && config.AllowPublicFaviconFallback && CanUsePublicFallback(site))
                    {
                        var fallback = new Uri("https://www.google.com/s2/favicons?sz=64&domain=" + Uri.EscapeDataString(site.IdnHost));
                        icon = await TryIconAsync(fallback, target, inspection, 1400, deadline.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            }
            token.ThrowIfCancellationRequested();
            if (icon == null) return new FaviconFetchResult { DataUri = CachedDataUri(target), Fresh = false };
            ConfigStore.WriteBytesAtomic(CachePath(target), icon);
            return new FaviconFetchResult { DataUri = ToDataUri(icon), Fresh = true };
        }

        private string CachePath(ProbeTarget target)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] key = sha.ComputeHash(Encoding.UTF8.GetBytes(target.Id + "\n" + target.Url));
                return Path.Combine(store.IconsDir, string.Concat(key.Select(value => value.ToString("x2", CultureInfo.InvariantCulture))) + ".icon");
            }
        }

        internal void RemoveCached(ProbeTarget target)
        {
            File.Delete(CachePath(target));
        }

        private static async Task<byte[]> TryIconAsync(Uri uri, ProbeTarget target, ProxyInspection inspection,
            int milliseconds, CancellationToken token)
        {
            Download download = await TryDownloadAsync(uri, target, inspection, IconLimit, false, milliseconds, token).ConfigureAwait(false);
            return download == null || Mime(download.Bytes) == null ? null : download.Bytes;
        }

        private static bool SameOrigin(Uri candidate, string origin)
        {
            return string.Equals(candidate.GetLeftPart(UriPartial.Authority), origin, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<Uri> FindLinkAsync(Uri uri, ProbeTarget target, ProxyInspection inspection, CancellationToken token)
        {
            Download page = await TryDownloadAsync(uri, target, inspection, HtmlLimit, true, 1100, token).ConfigureAwait(false);
            if (page == null) return null;
            string origin = uri.GetLeftPart(UriPartial.Authority);
            string html = Encoding.UTF8.GetString(page.Bytes);
            foreach (Match tag in Link.Matches(html))
            {
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match attribute in Attribute.Matches(tag.Value))
                    values[attribute.Groups["key"].Value] = WebUtility.HtmlDecode(attribute.Groups["value"].Value);
                string rel, href;
                Uri link;
                if (values.TryGetValue("rel", out rel) && values.TryGetValue("href", out href) &&
                    rel.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Any(value =>
                        value.Equals("icon", StringComparison.OrdinalIgnoreCase)) &&
                    href.Length > 0 && Uri.TryCreate(page.Url, href, out link) &&
                    ConfigStore.TrySiteUri(link.AbsoluteUri, out link) && SameOrigin(link, origin)) return link;
            }
            return null;
        }

        private sealed class Download
        {
            internal Uri Url;
            internal byte[] Bytes;
        }

        private static async Task<Download> TryDownloadAsync(Uri uri, ProbeTarget target, ProxyInspection inspection,
            int limit, bool prefix, int milliseconds, CancellationToken token)
        {
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                budget.CancelAfter(milliseconds);
                string origin = uri.GetLeftPart(UriPartial.Authority);
                try
                {
                    for (int redirects = 0; redirects <= 3; redirects++)
                    {
                        ProxyRoute route = await inspection.ResolveAsync(uri, target.Channel, budget.Token).ConfigureAwait(false);
                        using (OutboundResponse response = await OutboundHttp.OpenAsync(uri, "GET", route, budget.Token).ConfigureAwait(false))
                        {
                            if (response.StatusCode >= 300 && response.StatusCode < 400 && !string.IsNullOrEmpty(response.Location))
                            {
                                Uri next;
                                if (!Uri.TryCreate(uri, response.Location, out next) ||
                                    !ConfigStore.TrySiteUri(next.AbsoluteUri, out next) ||
                                    !SameOrigin(next, origin) || (prefix && next.PathAndQuery != "/")) return null;
                                uri = next;
                                continue;
                            }
                            if (response.StatusCode != 200) return null;
                            byte[] bytes = await response.ReadBodyAsync(limit, prefix, budget.Token).ConfigureAwait(false);
                            return bytes == null ? null : new Download { Url = uri, Bytes = bytes };
                        }
                    }
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (!(ex is WebException || ex is IOException || ex is SocketException || ex is OperationCanceledException ||
                        ex is ArgumentException || ex is InvalidOperationException)) throw;
                }
            }
            return null;
        }

        private static bool CanUsePublicFallback(Uri site)
        {
            string host = site.IdnHost.TrimEnd('.');
            return site.HostNameType == UriHostNameType.Dns && host.Contains(".") &&
                !new[] { ".localhost", ".local", ".internal", ".lan", ".home", ".test", ".invalid", ".example", ".arpa" }
                    .Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        }

        private static string ToDataUri(byte[] data)
        {
            string mime = Mime(data);
            return mime == null || data.Length > IconLimit ? null : "data:" + mime + ";base64," + Convert.ToBase64String(data);
        }

        private static string Mime(byte[] data)
        {
            if (data.Length >= 24 && Starts(data, 137, 80, 78, 71, 13, 10, 26, 10)) return "image/png";
            if (data.Length >= 22 && Starts(data, 0, 0, 1, 0) && (data[4] != 0 || data[5] != 0)) return "image/x-icon";
            if (data.Length >= 8 && Starts(data, 255, 216, 255)) return "image/jpeg";
            if (data.Length >= 14 && (Starts(data, 71, 73, 70, 56, 55, 97) || Starts(data, 71, 73, 70, 56, 57, 97)))
                return "image/gif";
            return null;
        }

        private static bool Starts(byte[] bytes, params byte[] signature)
        {
            for (int i = 0; i < signature.Length; i++) if (bytes[i] != signature[i]) return false;
            return true;
        }
    }
}
