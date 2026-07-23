using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace DataverseStoragePredictor.Services
{
    public class LicensingResource
    {
        public string ResourceId { get; set; }
        public double ConsumedBytes { get; set; }
    }

    /// <summary>Tenant-level capacity entitlement for one storage category (Database / File / Log).</summary>
    public class CapacityEntitlement
    {
        public string Category { get; set; }
        public double TotalBytes { get; set; }
        public double ConsumedBytes { get; set; }
    }

    public class LicensingApiClient
    {
        private const int WaveSize = 4;
        private const int SafetyCap = 50000;
        private const int MaxRetries = 6;
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 24;
            return new HttpClient();
        }

        public List<LicensingResource> GetDatabaseResources(string accessToken, Guid tenantId, string environmentId)
        {
            var all = new List<LicensingResource>();
            GetDatabaseResources(accessToken, tenantId, environmentId, page => all.AddRange(page));
            return all;
        }

        public void GetDatabaseResources(string accessToken, Guid tenantId, string environmentId,
            Action<List<LicensingResource>> onPage)
        {
            GetResources("Database", accessToken, tenantId, environmentId, onPage);
        }

        /// <summary>Fetches size pages for one capacity category (Database / File / Log), invoking
        /// <paramref name="onPage"/> with each page's new rows (ordered largest-consumed first)
        /// so the UI can populate progressively.</summary>
        public void GetResources(string category, string accessToken, Guid tenantId, string environmentId,
            Action<List<LicensingResource>> onPage)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0;

            // First page (sequential) tells us the server's page size, which becomes the stride.
            var firstPage = FetchPage(category, accessToken, tenantId, environmentId, 0);
            total += Emit(firstPage, seen, onPage);
            var pageSize = firstPage.Count;
            if (pageSize == 0) return;

            // Remaining pages fetched in parallel waves; dedupe guards against overlap, and we
            // stop as soon as a whole wave adds nothing new (handles the final/partial page).
            int waveStart = pageSize;
            while (total <= SafetyCap)
            {
                var skips = Enumerable.Range(0, WaveSize).Select(i => waveStart + i * pageSize).ToList();
                var pages = new ConcurrentDictionary<int, List<LicensingResource>>();
                Parallel.ForEach(skips, new ParallelOptions { MaxDegreeOfParallelism = WaveSize }, skip =>
                {
                    pages[skip] = FetchPage(category, accessToken, tenantId, environmentId, skip);
                });

                int waveAdded = 0;
                foreach (var skip in skips)
                {
                    List<LicensingResource> page;
                    if (pages.TryGetValue(skip, out page)) waveAdded += Emit(page, seen, onPage);
                }

                total += waveAdded;
                if (waveAdded == 0) break;
                waveStart += WaveSize * pageSize;
            }
        }

        private static int Emit(List<LicensingResource> page, HashSet<string> seen, Action<List<LicensingResource>> onPage)
        {
            var fresh = new List<LicensingResource>(page.Count);
            foreach (var resource in page)
            {
                if (seen.Add(resource.ResourceId)) fresh.Add(resource);
            }
            if (fresh.Count > 0 && onPage != null) onPage(fresh);
            return fresh.Count;
        }

        /// <summary>Tenant capacity entitlements per category, or null when the endpoint is
        /// unavailable / the shape is unrecognized (callers degrade gracefully).</summary>
        public List<CapacityEntitlement> TryGetTenantCapacity(string accessToken, Guid tenantId)
        {
            var result = new List<CapacityEntitlement>();
            foreach (var category in new[] { "Database", "File", "Log" })
            {
                var cap = TryGetEntitlement(category, accessToken, tenantId);
                if (cap != null) result.Add(cap);
            }
            if (result.Count > 0) return result;

            // The per-category endpoint gave us nothing; fall back to the older alpha endpoint.
            return TryGetTenantCapacityLegacy(accessToken, tenantId);
        }

        /// <summary>One category's entitlement from the v2.0 endpoint, or null on any failure.</summary>
        private static CapacityEntitlement TryGetEntitlement(string category, string accessToken, Guid tenantId)
        {
            try
            {
                var url = string.Format(
                    "https://licensing.powerplatform.microsoft.com/v2.0/tenants/{0}/entitlements/{1}",
                    tenantId, category);
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                var response = Http.SendAsync(request).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) return null;
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                // Shape: { "entitlement": { "unit": "MB", "capacity": { "entitled": { "value": … },
                //          "consumed": { "value": … } } }, "entitlementId": "Database" }
                var root = JToken.Parse(body);
                var capacity = root["entitlement"] == null ? null : root["entitlement"]["capacity"];
                if (capacity == null) return null;

                var entitled = capacity["entitled"] == null ? null : AsDouble(capacity["entitled"]["value"]);
                var consumed = capacity["consumed"] == null ? null : AsDouble(capacity["consumed"]["value"]);
                if (entitled == null) return null;

                return new CapacityEntitlement
                {
                    Category = (string)root["entitlementId"] ?? category,
                    // The licensing API reports capacity in megabytes.
                    TotalBytes = entitled.Value * 1048576d,
                    ConsumedBytes = (consumed ?? 0d) * 1048576d
                };
            }
            catch
            {
                return null;
            }
        }

        private static List<CapacityEntitlement> TryGetTenantCapacityLegacy(string accessToken, Guid tenantId)
        {
            try
            {
                var url = string.Format(
                    "https://licensing.powerplatform.microsoft.com/v0.1-alpha/tenants/{0}/TenantCapacity",
                    tenantId);
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                var response = Http.SendAsync(request).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) return null;
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                var root = JToken.Parse(body);
                var items = root["capacities"] as JArray ?? root["value"] as JArray ?? root as JArray;
                if (items == null) return null;

                var result = new List<CapacityEntitlement>();
                foreach (var item in items)
                {
                    var cap = ParseEntitlement(item, null);
                    if (cap != null) result.Add(cap);
                }
                return result.Count > 0 ? result : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Reads a category / total / consumed triple out of one entitlement JSON object,
        /// tolerating the field-name variations the licensing API has shipped over time.
        /// <paramref name="fallbackCategory"/> is used when the payload doesn't name the category
        /// itself (the v2.0 per-category endpoint). Returns null when no total is present.</summary>
        private static CapacityEntitlement ParseEntitlement(JToken item, string fallbackCategory)
        {
            var category = (string)(item["capacityType"] ?? item["type"] ?? item["category"]) ?? fallbackCategory;
            var total = AsDouble(item["totalCapacity"]) ?? AsDouble(item["total"]) ?? AsDouble(item["entitled"]);
            var consumed = AsDouble(item["consumedCapacity"]) ?? AsDouble(item["consumed"]);
            if (consumed == null)
            {
                var nested = item["consumed"];
                if (nested != null) consumed = AsDouble(nested["actual"]) ?? AsDouble(nested["total"]);
            }
            if (string.IsNullOrEmpty(category) || total == null) return null;
            // The licensing API reports capacity in megabytes.
            return new CapacityEntitlement
            {
                Category = category,
                TotalBytes = total.Value * 1048576d,
                ConsumedBytes = (consumed ?? 0d) * 1048576d
            };
        }

        private static double? AsDouble(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Object) return null;
            try { return (double)token; }
            catch { return null; }
        }

        private static List<LicensingResource> FetchPage(string category, string accessToken, Guid tenantId, string environmentId, int skip)
        {
            var url = string.Format(
                "https://licensing.powerplatform.microsoft.com/v2.0/tenants/{0}/entitlements/{1}/environments/{2}/resources?skip={3}&filter=contains(resourceId,%27%27)&orderby=consumed%20desc",
                tenantId, category, environmentId, skip);

            for (int attempt = 0; ; attempt++)
            {
                // A request message can't be reused across sends, so build a fresh one each attempt.
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

                var response = Http.SendAsync(request).GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                {
                    throw new UnauthorizedAccessException(string.Format(
                        "Licensing API rejected the token ({0}). It may be expired or issued for the wrong app/audience.",
                        (int)response.StatusCode));
                }

                // Back off and retry on throttling / transient service errors.
                if ((response.StatusCode == (HttpStatusCode)429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                    && attempt < MaxRetries)
                {
                    System.Threading.Thread.Sleep(GetRetryDelay(response, attempt));
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var snippet = body != null && body.Length > 300 ? body.Substring(0, 300) : body;
                    throw new Exception(string.Format("Licensing API error {0} ({1}): {2}",
                        (int)response.StatusCode, response.ReasonPhrase, snippet));
                }

                return ParsePage(body);
            }
        }

        private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue && retryAfter.Delta.Value > TimeSpan.Zero) return retryAfter.Delta.Value;
                if (retryAfter.Date.HasValue)
                {
                    var delta = retryAfter.Date.Value - DateTimeOffset.UtcNow;
                    if (delta > TimeSpan.Zero) return delta;
                }
            }
            // Exponential backoff: 1, 2, 4, 8, 16 … capped at 30s.
            var seconds = Math.Min(30d, Math.Pow(2, attempt));
            return TimeSpan.FromSeconds(seconds);
        }

        private static List<LicensingResource> ParsePage(string json)
        {
            var result = new List<LicensingResource>();
            var token = JToken.Parse(json);
            var items = token as JArray ?? token["value"] as JArray;
            if (items == null) return result;

            foreach (var item in items)
            {
                var resourceId = (string)item["resourceId"];
                if (string.IsNullOrEmpty(resourceId)) continue;
                var consumed = item["consumed"];
                // The licensing API reports "consumed" in megabytes; convert to bytes.
                result.Add(new LicensingResource
                {
                    ResourceId = resourceId,
                    ConsumedBytes = consumed == null ? 0d : (double)consumed * 1048576d
                });
            }
            return result;
        }
    }
}
