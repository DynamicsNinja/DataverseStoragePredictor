using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace DataverseStoragePredictor.Services
{
    public class LicensingResource
    {
        public string ResourceId { get; set; }
        public double ConsumedBytes { get; set; }
    }

    public class LicensingApiClient
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            return new HttpClient();
        }

        public List<LicensingResource> GetDatabaseResources(string accessToken, Guid tenantId, string environmentId)
        {
            var all = new List<LicensingResource>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int skip = 0;

            while (true)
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

                var page = ParsePage(body);
                if (page.Count == 0) break;

                int added = 0;
                foreach (var resource in page)
                {
                    if (seen.Add(resource.ResourceId))
                    {
                        all.Add(resource);
                        added++;
                    }
                }

                // Stop if the API returned nothing new (e.g. it ignored skip) or a safety cap is hit.
                if (added == 0 || all.Count > 50000) break;
                skip += page.Count;
            }

            return all;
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
