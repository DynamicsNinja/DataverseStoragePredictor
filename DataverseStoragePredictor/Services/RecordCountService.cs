using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata.Query;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DataverseStoragePredictor.Services
{
    /// <summary>Per-table facts keyed by resourceId (lowercased): count, custom flag, logical &amp; display names.</summary>
    public class TableCountInfo
    {
        public Dictionary<string, long> Counts { get; set; }
        public Dictionary<string, bool> IsCustom { get; set; }
        public Dictionary<string, string> LogicalName { get; set; }
        public Dictionary<string, string> DisplayName { get; set; }

        public TableCountInfo()
        {
            Counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            IsCustom = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            LogicalName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            DisplayName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Lightweight entity index (logical names + custom flags) loaded once per run.</summary>
    public class EntityIndex
    {
        public HashSet<string> ValidNames { get; set; }
        public Dictionary<string, bool> IsCustomByLogical { get; set; }
        public Dictionary<string, string> DisplayByLogical { get; set; }

        public EntityIndex()
        {
            ValidNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IsCustomByLogical = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            DisplayByLogical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class RecordCountService
    {
        private const int BatchSize = 100;
        private const int MaxParallelism = 8;

        /// <summary>
        /// Loads only LogicalName + IsCustomEntity for every entity via RetrieveMetadataChanges.
        /// Far lighter than RetrieveAllEntities, and safe to run in parallel with the licensing call.
        /// </summary>
        public EntityIndex LoadEntityIndex(IOrganizationService service)
        {
            var query = new EntityQueryExpression
            {
                Properties = new MetadataPropertiesExpression("LogicalName", "IsCustomEntity", "DisplayName")
            };
            var response = (RetrieveMetadataChangesResponse)service.Execute(
                new RetrieveMetadataChangesRequest { Query = query });

            var index = new EntityIndex();
            foreach (var m in response.EntityMetadata)
            {
                index.ValidNames.Add(m.LogicalName);
                index.IsCustomByLogical[m.LogicalName] = m.IsCustomEntity.GetValueOrDefault();

                var label = m.DisplayName != null && m.DisplayName.UserLocalizedLabel != null
                    ? m.DisplayName.UserLocalizedLabel.Label
                    : null;
                if (!string.IsNullOrEmpty(label)) index.DisplayByLogical[m.LogicalName] = label;
            }
            return index;
        }

        /// <summary>
        /// Returns record counts keyed by the original resourceId (lowercased).
        ///
        /// The licensing API reports physical table names (e.g. "AnnotationBase", "sys_columns").
        /// Entity metadata tells us up front which of those are real Dataverse entities, so we only
        /// send countable names to the batched RetrieveTotalRecordCount API (which faults for the
        /// WHOLE batch if any single name is invalid). Entities the snapshot doesn't cover
        /// (userquery, stringmap, ...) get an exact live count. Non-entities are skipped.
        /// </summary>
        public TableCountInfo GetRecordCounts(IOrganizationService service, IEnumerable<string> resourceIds, EntityIndex index)
        {
            var distinct = resourceIds
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (index == null)
            {
                // Metadata unavailable (e.g. missing privilege): fall back to isolated per-table probing.
                return PerTableFallback(service, distinct);
            }
            var validNames = index.ValidNames;
            var isCustomByLogical = index.IsCustomByLogical;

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

            // Batched snapshot counts over valid entities only, batches run in parallel.
            var counts = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var batches = new List<string[]>();
            for (int i = 0; i < logicals.Count; i += BatchSize)
            {
                batches.Add(logicals.Skip(i).Take(BatchSize).ToArray());
            }
            Parallel.ForEach(batches, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism },
                batch => CountBatch(service, batch, counts));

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

            var result = new TableCountInfo();
            foreach (var pair in resourceToLogical)
            {
                var key = pair.Key.ToLowerInvariant();
                var logical = pair.Value;

                long value;
                if (counts.TryGetValue(logical, out value) || live.TryGetValue(logical, out value))
                {
                    result.Counts[key] = value;
                }
                bool custom;
                if (isCustomByLogical.TryGetValue(logical, out custom))
                {
                    result.IsCustom[key] = custom;
                }
                result.LogicalName[key] = logical;
                string display;
                if (index.DisplayByLogical.TryGetValue(logical, out display))
                {
                    result.DisplayName[key] = display;
                }
            }
            return result;
        }

        private static void CountBatch(IOrganizationService service, string[] batch, ConcurrentDictionary<string, long> counts)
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

        private static void Absorb(RetrieveTotalRecordCountResponse response, ConcurrentDictionary<string, long> counts)
        {
            var collection = response.EntityRecordCountCollection;
            if (collection == null) return;
            foreach (var kvp in collection)
            {
                if (kvp.Value >= 0) counts[kvp.Key] = kvp.Value;
            }
        }

        /// <summary>Used when entity metadata cannot be read: probe every resource individually.
        /// Custom/OOB classification is unavailable on this path.</summary>
        private static TableCountInfo PerTableFallback(IOrganizationService service, List<string> resourceIds)
        {
            var counts = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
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
                            counts[resourceId.ToLowerInvariant()] = collection[candidate];
                            return;
                        }
                    }
                    catch { }

                    try
                    {
                        long live;
                        if (TryLiveCount(service, candidate, out live))
                        {
                            counts[resourceId.ToLowerInvariant()] = live;
                            return;
                        }
                    }
                    catch { }
                }
            });
            var info = new TableCountInfo();
            foreach (var kvp in counts) info.Counts[kvp.Key] = kvp.Value;
            return info;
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
