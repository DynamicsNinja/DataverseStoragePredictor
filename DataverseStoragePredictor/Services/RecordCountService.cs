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

        public Dictionary<string, long> GetRecordCounts(IOrganizationService service, IEnumerable<string> logicalNames)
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

            var wanted = logicalNames
                .Where(n => !string.IsNullOrEmpty(n) && validNames.Contains(n))
                .Select(n => n.ToLowerInvariant())
                .Distinct()
                .ToList();

            var counts = new Dictionary<string, long>();
            for (int i = 0; i < wanted.Count; i += BatchSize)
            {
                var batch = wanted.Skip(i).Take(BatchSize).ToArray();
                var request = new RetrieveTotalRecordCountRequest { EntityNames = batch };
                var response = (RetrieveTotalRecordCountResponse)service.Execute(request);
                foreach (var kvp in response.EntityRecordCountCollection)
                {
                    counts[kvp.Key.ToLowerInvariant()] = kvp.Value;
                }
            }
            return counts;
        }
    }
}
