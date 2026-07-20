using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DataverseStoragePredictor.Services
{
    public class RecordCountService
    {
        private const int MaxParallelism = 8;

        /// <summary>
        /// Returns record counts keyed by the original resourceId (lowercased). Each table is
        /// counted with its own request so a failure on one (e.g. a missing privilege or a
        /// non-countable physical table) never blocks the others. The licensing API reports
        /// physical table names, so each id is tried as-is and with a trailing "Base" stripped
        /// (AnnotationBase -> annotation).
        /// </summary>
        public Dictionary<string, long> GetRecordCounts(IOrganizationService service, IEnumerable<string> resourceIds)
        {
            var distinct = resourceIds
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism };

            Parallel.ForEach(distinct, options, resourceId =>
            {
                var key = resourceId.ToLowerInvariant();

                // Fast path: the periodically-computed record-count snapshot.
                foreach (var candidate in CandidateNames(resourceId))
                {
                    try
                    {
                        var request = new RetrieveTotalRecordCountRequest { EntityNames = new[] { candidate } };
                        var response = (RetrieveTotalRecordCountResponse)service.Execute(request);
                        var collection = response.EntityRecordCountCollection;
                        if (collection != null && collection.ContainsKey(candidate))
                        {
                            result[key] = collection[candidate];
                            return;
                        }
                    }
                    catch
                    {
                        // Try the next candidate, then the live-count fallback below.
                    }
                }

                // Fallback: entities the snapshot doesn't track (userquery, stringmap, ...).
                // A real ReturnTotalRecordCount query gives an exact number up to 50,000 rows.
                foreach (var candidate in CandidateNames(resourceId))
                {
                    try
                    {
                        long live;
                        if (TryLiveCount(service, candidate, out live))
                        {
                            result[key] = live;
                            return;
                        }
                    }
                    catch
                    {
                        // Unknown entity or missing privilege for this table: leave it blank.
                    }
                }
            });

            return new Dictionary<string, long>(result, StringComparer.OrdinalIgnoreCase);
        }

        private static bool TryLiveCount(IOrganizationService service, string entityName, out long count)
        {
            count = 0;
            var query = new QueryExpression(entityName)
            {
                ColumnSet = new ColumnSet(false),
                PageInfo = new PagingInfo { Count = 1, PageNumber = 1, ReturnTotalRecordCount = true }
            };
            var result = service.RetrieveMultiple(query);
            if (result.TotalRecordCount >= 0)
            {
                count = result.TotalRecordCount;
                return true;
            }
            return false;
        }

        private static IEnumerable<string> CandidateNames(string resourceId)
        {
            yield return resourceId.ToLowerInvariant();
            if (resourceId.EndsWith("Base", StringComparison.Ordinal) && resourceId.Length > 4)
            {
                yield return resourceId.Substring(0, resourceId.Length - 4).ToLowerInvariant();
            }
        }
    }
}
