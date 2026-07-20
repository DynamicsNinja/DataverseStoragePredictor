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
        public Dictionary<string, bool> IsCustomByLogical { get; set; }
        public Dictionary<string, string> DisplayByLogical { get; set; }

        public EntityIndex()
        {
            ValidNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
        private const int BatchSize = 100;
        private const int MaxParallelism = 8;

        /// <summary>
        /// Loads LogicalName + IsCustomEntity + DisplayName for every entity via RetrieveMetadataChanges.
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
        /// Counts records for each resourceId, invoking <paramref name="onCount"/> (keyed by lowercased
        /// resourceId) as each count is resolved, so the UI can populate progressively.
        /// </summary>
        public void GetRecordCounts(IOrganizationService service, IEnumerable<string> resourceIds,
            EntityIndex index, Action<string, long> onCount)
        {
            var distinct = resourceIds
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (index == null)
            {
                PerTableFallback(service, distinct, onCount);
                return;
            }

            // logical name -> the resourceId keys (lowercased) that map to it
            var logicalToResources = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var resourceId in distinct)
            {
                var logical = ResolveLogicalName(resourceId, index.ValidNames);
                if (logical == null) continue;
                List<string> keys;
                if (!logicalToResources.TryGetValue(logical, out keys))
                {
                    keys = new List<string>();
                    logicalToResources[logical] = keys;
                }
                keys.Add(resourceId.ToLowerInvariant());
            }

            var logicals = logicalToResources.Keys.ToList();
            var reported = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            Action<string, long> reportLogical = (logical, value) =>
            {
                if (!reported.TryAdd(logical, true)) return;
                List<string> keys;
                if (!logicalToResources.TryGetValue(logical, out keys)) return;
                foreach (var key in keys)
                {
                    if (onCount != null) onCount(key, value);
                }
            };

            var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism };

            // Snapshot counts, batched, in parallel.
            var batches = new List<string[]>();
            for (int i = 0; i < logicals.Count; i += BatchSize)
            {
                batches.Add(logicals.Skip(i).Take(BatchSize).ToArray());
            }
            Parallel.ForEach(batches, options, batch => CountBatch(service, batch, reportLogical));

            // Entities the snapshot didn't return -> exact live count, in parallel.
            var missing = logicals.Where(l => !reported.ContainsKey(l)).ToList();
            Parallel.ForEach(missing, options, logical =>
            {
                try
                {
                    long value;
                    if (TryLiveCount(service, logical, out value)) reportLogical(logical, value);
                }
                catch
                {
                    // Not readable or not queryable: leave blank.
                }
            });
        }

        private static void CountBatch(IOrganizationService service, string[] batch, Action<string, long> reportLogical)
        {
            try
            {
                var response = (RetrieveTotalRecordCountResponse)service.Execute(
                    new RetrieveTotalRecordCountRequest { EntityNames = batch });
                Report(response, reportLogical);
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
                        Report(response, reportLogical);
                    }
                    catch
                    {
                        // Skip this one.
                    }
                }
            }
        }

        private static void Report(RetrieveTotalRecordCountResponse response, Action<string, long> reportLogical)
        {
            var collection = response.EntityRecordCountCollection;
            if (collection == null) return;
            foreach (var kvp in collection)
            {
                if (kvp.Value >= 0) reportLogical(kvp.Key, kvp.Value);
            }
        }

        /// <summary>Used when entity metadata cannot be read: probe every resource individually.</summary>
        private static void PerTableFallback(IOrganizationService service, List<string> resourceIds, Action<string, long> onCount)
        {
            var reported = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism };

            Parallel.ForEach(resourceIds, options, resourceId =>
            {
                var key = resourceId.ToLowerInvariant();
                foreach (var candidate in CandidateNames(resourceId))
                {
                    try
                    {
                        var response = (RetrieveTotalRecordCountResponse)service.Execute(
                            new RetrieveTotalRecordCountRequest { EntityNames = new[] { candidate } });
                        var collection = response.EntityRecordCountCollection;
                        if (collection != null && collection.ContainsKey(candidate) && collection[candidate] >= 0)
                        {
                            if (reported.TryAdd(key, true) && onCount != null) onCount(key, collection[candidate]);
                            return;
                        }
                    }
                    catch { }

                    try
                    {
                        long live;
                        if (TryLiveCount(service, candidate, out live))
                        {
                            if (reported.TryAdd(key, true) && onCount != null) onCount(key, live);
                            return;
                        }
                    }
                    catch { }
                }
            });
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
