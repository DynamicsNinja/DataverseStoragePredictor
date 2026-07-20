using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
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
                foreach (var candidate in CandidateNames(resourceId))
                {
                    try
                    {
                        var request = new RetrieveTotalRecordCountRequest { EntityNames = new[] { candidate } };
                        var response = (RetrieveTotalRecordCountResponse)service.Execute(request);
                        var collection = response.EntityRecordCountCollection;
                        if (collection != null && collection.ContainsKey(candidate))
                        {
                            result[resourceId.ToLowerInvariant()] = collection[candidate];
                            break;
                        }
                    }
                    catch
                    {
                        // Unknown/uncountable entity or missing privilege for this one table:
                        // try the next candidate name, otherwise leave this table's count blank.
                    }
                }
            });

            return new Dictionary<string, long>(result, StringComparer.OrdinalIgnoreCase);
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
