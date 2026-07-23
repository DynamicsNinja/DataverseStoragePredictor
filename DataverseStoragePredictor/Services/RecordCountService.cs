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
    /// <summary>Lightweight entity index (logical names, custom flags, display names) loaded once per run.</summary>
    public class EntityIndex
    {
        public HashSet<string> ValidNames { get; set; }

        /// <summary>Subset of <see cref="ValidNames"/> that RetrieveTotalRecordCount can handle
        /// (excludes virtual/elastic tables and logical entities, which fault the request).</summary>
        public HashSet<string> CountableNames { get; set; }

        public Dictionary<string, bool> IsCustomByLogical { get; set; }
        public Dictionary<string, string> DisplayByLogical { get; set; }

        public EntityIndex()
        {
            ValidNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CountableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IsCustomByLogical = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            DisplayByLogical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Resolved identity of a licensing resourceId: its entity logical/display name and custom flag.</summary>
    public class TableIdentity
    {
        public string Logical { get; set; }
        public string Display { get; set; }
        public bool? IsCustom { get; set; }
    }

    public class RecordCountService
    {
        private const int SnapshotBatchSize = 100;
        private const int MaxParallelism = 8;

        /// <summary>
        /// Loads LogicalName + IsCustomEntity + DisplayName for every entity via RetrieveMetadataChanges.
        /// Far lighter than RetrieveAllEntities, and safe to run in parallel with the licensing call.
        /// </summary>
        public EntityIndex LoadEntityIndex(IOrganizationService service)
        {
            var query = new EntityQueryExpression
            {
                Properties = new MetadataPropertiesExpression(
                    "LogicalName", "IsCustomEntity", "DisplayName", "DataProviderId", "IsLogicalEntity")
            };
            var response = (RetrieveMetadataChangesResponse)service.Execute(
                new RetrieveMetadataChangesRequest { Query = query });

            var index = new EntityIndex();
            foreach (var m in response.EntityMetadata)
            {
                index.ValidNames.Add(m.LogicalName);

                // Virtual/elastic tables (external data provider) and logical entities fault
                // RetrieveTotalRecordCount — keep them out of the count batches entirely.
                var countable = m.DataProviderId == null && m.IsLogicalEntity != true;
                if (countable) index.CountableNames.Add(m.LogicalName);

                index.IsCustomByLogical[m.LogicalName] = m.IsCustomEntity.GetValueOrDefault();

                var label = m.DisplayName != null && m.DisplayName.UserLocalizedLabel != null
                    ? m.DisplayName.UserLocalizedLabel.Label
                    : null;
                if (!string.IsNullOrEmpty(label)) index.DisplayByLogical[m.LogicalName] = label;
            }
            return index;
        }

        /// <summary>Maps each resourceId (lowercased) to its entity identity, without counting anything.</summary>
        public Dictionary<string, TableIdentity> ResolveIdentities(IEnumerable<string> resourceIds, EntityIndex index)
        {
            var map = new Dictionary<string, TableIdentity>(StringComparer.OrdinalIgnoreCase);
            foreach (var resourceId in resourceIds)
            {
                if (string.IsNullOrEmpty(resourceId)) continue;
                var key = resourceId.ToLowerInvariant();
                if (map.ContainsKey(key)) continue;

                var identity = new TableIdentity();
                if (index != null)
                {
                    var logical = ResolveLogicalName(resourceId, index.ValidNames);
                    if (logical != null)
                    {
                        identity.Logical = logical;
                        bool custom;
                        if (index.IsCustomByLogical.TryGetValue(logical, out custom)) identity.IsCustom = custom;
                        string display;
                        if (index.DisplayByLogical.TryGetValue(logical, out display)) identity.Display = display;
                    }
                }
                map[key] = identity;
            }
            return map;
        }

        /// <summary>
        /// Record counts from the snapshot in parallel batches of <see cref="SnapshotBatchSize"/>.
        /// Invokes <paramref name="onBatch"/> with each batch's results (logical name -> count) as
        /// soon as that request responds, so the UI can populate progressively.
        /// </summary>
        public void SnapshotCounts(IOrganizationService service, IEnumerable<string> logicals, Action<Dictionary<string, long>> onBatch)
        {
            var distinct = logicals
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var batches = new List<string[]>();
            for (int i = 0; i < distinct.Count; i += SnapshotBatchSize)
            {
                batches.Add(distinct.Skip(i).Take(SnapshotBatchSize).ToArray());
            }

            Parallel.ForEach(batches, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism }, batch =>
            {
                CountBatch(service, batch, 0, batch.Length, onBatch);
            });
        }

        /// <summary>Exact live counts (ReturnTotalRecordCount) for entities the snapshot didn't cover.
        /// Invokes <paramref name="onCount"/> (keyed by logical name) as each resolves.</summary>
        public void LiveCounts(IOrganizationService service, IEnumerable<string> logicals, Action<string, long> onCount)
        {
            var distinct = logicals
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            Parallel.ForEach(distinct, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism }, logical =>
            {
                try
                {
                    long value;
                    if (TryLiveCount(service, logical, out value) && onCount != null) onCount(logical, value);
                }
                catch
                {
                    // Not readable or not queryable: leave blank.
                }
            });
        }

        /// <summary>Fallback when entity metadata is unavailable: count each resourceId individually,
        /// invoking <paramref name="onCount"/> keyed by lowercased resourceId.</summary>
        public void LiveCountsForResources(IOrganizationService service, IEnumerable<string> resourceIds, Action<string, long> onCount)
        {
            var distinct = resourceIds
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            Parallel.ForEach(distinct, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism }, resourceId =>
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
                            if (onCount != null) onCount(resourceId.ToLowerInvariant(), collection[candidate]);
                            return;
                        }
                    }
                    catch { }

                    try
                    {
                        long live;
                        if (TryLiveCount(service, candidate, out live))
                        {
                            if (onCount != null) onCount(resourceId.ToLowerInvariant(), live);
                            return;
                        }
                    }
                    catch { }
                }
            });
        }

        /// <summary>
        /// Counts a slice of <paramref name="names"/>. When a bad name faults the request, the slice
        /// is split in half and each half retried, so isolating it costs O(log n) requests instead of
        /// probing every name one by one — and each successful slice is emitted immediately.
        /// </summary>
        private static void CountBatch(IOrganizationService service, string[] names, int offset, int length,
            Action<Dictionary<string, long>> onBatch)
        {
            if (length <= 0) return;
            try
            {
                var slice = new string[length];
                Array.Copy(names, offset, slice, 0, length);
                var response = (RetrieveTotalRecordCountResponse)service.Execute(
                    new RetrieveTotalRecordCountRequest { EntityNames = slice });
                var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                Absorb(response, result);
                if (result.Count > 0 && onBatch != null) onBatch(result);
            }
            catch
            {
                if (length == 1) return; // this name can't be counted; skip it
                int half = length / 2;
                CountBatch(service, names, offset, half, onBatch);
                CountBatch(service, names, offset + half, length - half, onBatch);
            }
        }

        private static void Absorb(RetrieveTotalRecordCountResponse response, IDictionary<string, long> result)
        {
            var collection = response.EntityRecordCountCollection;
            if (collection == null) return;
            foreach (var kvp in collection)
            {
                if (kvp.Value >= 0) result[kvp.Key] = kvp.Value;
            }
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
            // Physical base tables carry a trailing "Base" (AnnotationBase -> annotation).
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
