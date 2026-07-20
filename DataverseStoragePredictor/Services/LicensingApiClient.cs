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

    public class LicensingApiClient
    {
        private const int WaveSize = 8;
        private const int SafetyCap = 50000;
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

        /// <summary>Fetches size pages, invoking <paramref name="onPage"/> with each page's new rows
        /// (ordered largest-consumed first) so the UI can populate progressively.</summary>
        public void GetDatabaseResources(string accessToken, Guid tenantId, string environmentId,
            Action<List<LicensingResource>> onPage)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0;

            // First page (sequential) tells us the server's page size, which becomes the stride.
            var firstPage = FetchPage(accessToken, tenantId, environmentId, 0);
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
                    pages[skip] = FetchPage(accessToken, tenantId, environmentId, skip);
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

        private static List<LicensingResource> FetchPage(string accessToken, Guid tenantId, string environmentId, int skip)
        {
            var url = string.Format(
                "https://licensing.powerplatform.microsoft.com/v2.0/tenants/{0}/entitlements/Database/environments/{1}/resources?skip={2}&filter=contains(resourceId,%27%27)&orderby=consumed%20desc",
                tenantId, environmentId, skip);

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
            if (!response.IsSuccessStatusCode)
            {
                var snippet = body != null && body.Length > 300 ? body.Substring(0, 300) : body;
                throw new Exception(string.Format("Licensing API error {0} ({1}): {2}",
                    (int)response.StatusCode, response.ReasonPhrase, snippet));
            }

            return ParsePage(body);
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
