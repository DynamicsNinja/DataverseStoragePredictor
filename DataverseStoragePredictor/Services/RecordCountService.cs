using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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
        private const int BatchSize = 100;
        private const int MaxParallelism = 8;

        /// <summary>
        /// Returns record counts keyed by the original resourceId (lowercased).
        ///
        /// The licensing API reports physical table names (e.g. "AnnotationBase", "sys_columns").
        /// Entity metadata tells us up front which of those are real Dataverse entities, so we only
        /// send countable names to the batched RetrieveTotalRecordCount API (which faults for the
        /// WHOLE batch if any single name is invalid). Entities the snapshot doesn't cover
        /// (userquery, stringmap, ...) get an exact live count. Non-entities are skipped.
        /// </summary>
        public Dictionary<string, long> GetRecordCounts(IOrganizationService service, IEnumerable<string> resourceIds)
        {
            var distinct = resourceIds
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            HashSet<string> validNames;
            try
            {
                var metadata = (RetrieveAllEntitiesResponse)service.Execute(new RetrieveAllEntitiesRequest
                {
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = false
                });
                validNames = new HashSet<string>(
                    metadata.EntityMetadata.Select(m => m.LogicalName),
                    StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                // Metadata unavailable (e.g. missing privilege): fall back to isolated per-table probing.
                return PerTableFallback(service, distinct);
            }

            // resourceId -> entity logical name (only real entities survive)
            var resourceToLogical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resourceId in distinct)
            {
                var logical = ResolveLogicalName(resourceId, validNames);
                if (logical != null) resourceToLogical[resourceId] = logical;
            }

            var logicals = resourceToLogical.Values
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Batched snapshot counts over valid entities only.
            var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < logicals.Count; i += BatchSize)
            {
                var batch = logicals.Skip(i).Take(BatchSize).ToArray();
                CountBatch(service, batch, counts);
            }

            // Entities the snapshot didn't return -> exact live count, in parallel.
            var missing = logicals.Where(n => !counts.ContainsKey(n)).ToList();
            var live = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism }, name =>
            {
                try
                {
                    long value;
                    if (TryLiveCount(service, name, out value)) live[name] = value;
                }
                catch
                {
                    // Not readable (privilege) or not queryable: leave blank.
                }
            });

            var result = new Dictionary<string, long>();
            foreach (var pair in resourceToLogical)
            {
                long value;
                if (counts.TryGetValue(pair.Value, out value) || live.TryGetValue(pair.Value, out value))
                {
                    result[pair.Key.ToLowerInvariant()] = value;
                }
            }
            return result;
        }

        private static void CountBatch(IOrganizationService service, string[] batch, Dictionary<string, long> counts)
        {
            try
            {
                var response = (RetrieveTotalRecordCountResponse)service.Execute(
                    new RetrieveTotalRecordCountRequest { EntityNames = batch });
                Absorb(response, counts);
            }
            catch
            {
                // One name faulted the batch; probe each individually so the rest survive.
                foreach (var name in batch)
                {
                    try
                    {
                        var response = (RetrieveTotalRecordCountResponse)service.Execute(
                            new RetrieveTotalRecordCountRequest { EntityNames = new[] { name } });
                        Absorb(response, counts);
                    }
                    catch
                    {
                        // Skip this one.
                    }
                }
            }
        }

        private static void Absorb(RetrieveTotalRecordCountResponse response, Dictionary<string, long> counts)
        {
            var collection = response.EntityRecordCountCollection;
            if (collection == null) return;
            foreach (var kvp in collection)
            {
                if (kvp.Value >= 0) counts[kvp.Key] = kvp.Value;
            }
        }

        /// <summary>Used when entity metadata cannot be read: probe every resource individually.</summary>
        private static Dictionary<string, long> PerTableFallback(IOrganizationService service, List<string> resourceIds)
        {
            var result = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(resourceIds, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism }, resourceId =>
            {
                foreach (var candidate in CandidateNames(resourceId))
                {
                    try
                    {
                        var response = (RetrieveTotalRecordCountResponse)service.Execute(
                            new RetrieveTotalRecordCountRequest { EntityNames = new[] { candidate } });
                        var collection = response.EntityRecordCountCollection;
                        if (collection != null && collection.ContainsKey(candidate) && collection[candidate] >= 0)
                        {
                            result[resourceId.ToLowerInvariant()] = collection[candidate];
                            return;
                        }
                    }
                    catch { }

                    try
                    {
                        long live;
                        if (TryLiveCount(service, candidate, out live))
                        {
                            result[resourceId.ToLowerInvariant()] = live;
                            return;
                        }
                    }
                    catch { }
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

        private static string ResolveLogicalName(string resourceId, HashSet<string> validNames)
        {
            if (validNames.Contains(resourceId))
            {
                return resourceId.ToLowerInvariant();
            }
            if (resourceId.EndsWith("Base", StringComparison.Ordinal) && resourceId.Length > 4)
            {
                var stripped = resourceId.Substring(0, resourceId.Length - 4);
                if (validNames.Contains(stripped)) return stripped.ToLowerInvariant();
            }
            return null;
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
