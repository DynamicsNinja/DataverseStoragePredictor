using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DataverseStoragePredictor.Services
{
    public class RecordCountService
    {
        private const int BatchSize = 100;

        /// <summary>
        /// Returns record counts keyed by the original resourceId (lowercased). The licensing API
        /// reports physical table names (e.g. "AnnotationBase", "span_invoiceBase"), so each id is
        /// resolved to an entity logical name before counting.
        /// </summary>
        public Dictionary<string, long> GetRecordCounts(IOrganizationService service, IEnumerable<string> resourceIds)
        {
            var metadataRequest = new RetrieveAllEntitiesRequest
            {
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = false
            };
            var metadataResponse = (RetrieveAllEntitiesResponse)service.Execute(metadataRequest);
            var validNames = new HashSet<string>(
                metadataResponse.EntityMetadata.Select(m => m.LogicalName),
                StringComparer.OrdinalIgnoreCase);

            // resourceId (lowercased) -> entity logical name
            var resourceToLogical = new Dictionary<string, string>();
            foreach (var resourceId in resourceIds)
            {
                if (string.IsNullOrEmpty(resourceId)) continue;
                var key = resourceId.ToLowerInvariant();
                if (resourceToLogical.ContainsKey(key)) continue;
                var logical = ResolveLogicalName(resourceId, validNames);
                if (logical != null) resourceToLogical[key] = logical;
            }

            var logicals = resourceToLogical.Values.Distinct().ToList();

            var countByLogical = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < logicals.Count; i += BatchSize)
            {
                var batch = logicals.Skip(i).Take(BatchSize).ToArray();
                var request = new RetrieveTotalRecordCountRequest { EntityNames = batch };
                var response = (RetrieveTotalRecordCountResponse)service.Execute(request);
                foreach (var kvp in response.EntityRecordCountCollection)
                {
                    countByLogical[kvp.Key] = kvp.Value;
                }
            }

            var counts = new Dictionary<string, long>();
            foreach (var pair in resourceToLogical)
            {
                long value;
                if (countByLogical.TryGetValue(pair.Value, out value))
                {
                    counts[pair.Key] = value;
                }
            }
            return counts;
        }

        private static string ResolveLogicalName(string resourceId, HashSet<string> validNames)
        {
            if (validNames.Contains(resourceId))
            {
                return resourceId.ToLowerInvariant();
            }
            // Physical base tables carry a trailing "Base" (AnnotationBase -> annotation).
            if (resourceId.EndsWith("Base", StringComparison.Ordinal) && resourceId.Length > 4)
            {
                var stripped = resourceId.Substring(0, resourceId.Length - 4);
                if (validNames.Contains(stripped))
                {
                    return stripped.ToLowerInvariant();
                }
            }
            return null;
        }
    }
}
