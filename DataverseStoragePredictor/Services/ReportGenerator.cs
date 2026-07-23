using DataverseStoragePredictor.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace DataverseStoragePredictor.Services
{
    public class CapacityReportData
    {
        public string EnvironmentName { get; set; }
        public List<TableStorageRow> DatabaseRows { get; set; }
        public List<TableStorageRow> FileRows { get; set; }
        public List<TableStorageRow> LogRows { get; set; }
        public List<CapacityEntitlement> Capacity { get; set; }
        public DateTime? GrowthBaselineUtc { get; set; }
        public List<KeyValuePair<TableStorageRow, string>> CleanupCandidates { get; set; }

        // Header branding (all optional).
        public string CompanyName { get; set; }
        public string Author { get; set; }
        public string LogoDataUri { get; set; }
    }

    /// <summary>Builds a self-contained HTML capacity report: entitlement usage, top consumers,
    /// measured growth, applied projections, and cleanup recommendations.</summary>
    public static class ReportGenerator
    {
        private const double DaysPerMonth = 30.4375;

        public static string Build(CapacityReportData data)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\">");
            sb.Append("<title>Dataverse capacity report</title><style>").Append(Css()).Append("</style></head><body><div class=\"page\">");

            sb.Append("<div class=\"header\"><div>");
            sb.Append("<h1>Dataverse storage &amp; capacity report</h1>");
            sb.Append("<p class=\"meta\">Environment: <strong>").Append(H(data.EnvironmentName))
              .Append("</strong> &nbsp;·&nbsp; Generated: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            var byLine = string.Join(", ", new[] { data.Author, data.CompanyName }
                .Where(v => !string.IsNullOrEmpty(v)));
            if (byLine.Length > 0)
            {
                sb.Append(" &nbsp;·&nbsp; Prepared by: <strong>").Append(H(byLine)).Append("</strong>");
            }
            sb.Append("</p></div>");
            if (!string.IsNullOrEmpty(data.LogoDataUri))
            {
                sb.Append("<img class=\"logo\" src=\"").Append(data.LogoDataUri).Append("\" alt=\"logo\"/>");
            }
            sb.Append("</div>");

            AppendManagementSummary(sb, data);
            AppendCapacityCards(sb, data);
            AppendOutlook(sb, data);
            AppendTopConsumers(sb, data.DatabaseRows, "Top database consumers");
            AppendGrowth(sb, data.DatabaseRows);
            AppendProjections(sb, data.DatabaseRows);
            AppendCleanup(sb, data.CleanupCandidates);

            sb.Append("<p class=\"footer\">Generated with Dataverse Storage Predictor (XrmToolBox). ")
              .Append("Sizes come from the Power Platform licensing API; record counts from Dataverse. ")
              .Append("Projections assume constant monthly growth.</p>");
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        /// <summary>One readable paragraph condensing the key numbers for management.</summary>
        private static void AppendManagementSummary(StringBuilder sb, CapacityReportData data)
        {
            var rows = data.DatabaseRows ?? new List<TableStorageRow>();
            if (rows.Count == 0) return;

            double total = rows.Sum(r => r.ConsumedBytes);
            var sentences = new List<string>();

            var cap = data.Capacity != null
                ? data.Capacity.FirstOrDefault(c => c.Category != null &&
                    c.Category.IndexOf("Database", StringComparison.OrdinalIgnoreCase) >= 0)
                : null;

            var first = string.Format("The environment currently consumes {0} of database storage across {1} tables",
                StorageMath.FormatSize(total), rows.Count.ToString("N0"));
            if (cap != null && cap.TotalBytes > 0)
            {
                var used = cap.ConsumedBytes > 0 ? cap.ConsumedBytes : total;
                first += string.Format(" ({0:0}% of the {1} tenant database entitlement)",
                    used / cap.TotalBytes * 100, StorageMath.FormatSize(cap.TotalBytes));
            }
            sentences.Add(first);

            var top = rows.OrderByDescending(r => r.ConsumedBytes).FirstOrDefault();
            if (top != null && total > 0 && top.ConsumedBytes > 0)
            {
                sentences.Add(string.Format("The largest consumer is {0} with {1} ({2:0.0}% of the total)",
                    top.Label, StorageMath.FormatSize(top.ConsumedBytes), top.ConsumedBytes / total * 100));
            }

            double monthlyGrowth = rows.Sum(r => r.MonthlyGrowthBytes ?? 0d);
            if (monthlyGrowth > 1024)
            {
                var growthSentence = string.Format("Measured growth is {0} per month",
                    StorageMath.FormatSize(monthlyGrowth));
                if (total > 0)
                {
                    growthSentence += string.Format(" (≈{0:0.0}% per month)", monthlyGrowth / total * 100);
                }
                if (cap != null && cap.TotalBytes > 0)
                {
                    var used = cap.ConsumedBytes > 0 ? cap.ConsumedBytes : total;
                    if (used < cap.TotalBytes)
                    {
                        var monthsLeft = (cap.TotalBytes - used) / monthlyGrowth;
                        if (monthsLeft < 240)
                        {
                            growthSentence += string.Format("; at this rate the tenant entitlement is exhausted around {0}",
                                DateTime.Now.AddDays(monthsLeft * DaysPerMonth).ToString("MMMM yyyy"));
                        }
                    }
                }
                sentences.Add(growthSentence);
            }

            if (data.CleanupCandidates != null && data.CleanupCandidates.Count > 0)
            {
                sentences.Add(string.Format("{0} sits in {1} system table{2} that are candidates for cleanup",
                    StorageMath.FormatSize(data.CleanupCandidates.Sum(c => c.Key.ConsumedBytes)),
                    data.CleanupCandidates.Count,
                    data.CleanupCandidates.Count == 1 ? "" : "s"));
            }

            var projected = rows.Where(r => r.ProjectedRecords.HasValue).ToList();
            if (projected.Count > 0)
            {
                var delta = projected.Sum(r => (r.PredictedBytes ?? r.ConsumedBytes) - r.ConsumedBytes);
                sentences.Add(string.Format("The applied what-if projections for {0} table{1} add {2}{3} at the chosen horizon",
                    projected.Count, projected.Count == 1 ? "" : "s",
                    delta >= 0 ? "+" : "-", StorageMath.FormatSize(Math.Abs(delta))));
            }

            sb.Append("<h2>Management summary</h2><p class=\"summary\">")
              .Append(H(string.Join(". ", sentences)))
              .Append(".</p>");
        }

        private static void AppendCapacityCards(StringBuilder sb, CapacityReportData data)
        {
            sb.Append("<h2>Capacity usage</h2><div class=\"cards\">");
            AppendCard(sb, "Database", data.DatabaseRows, data.Capacity);
            AppendCard(sb, "File", data.FileRows, data.Capacity);
            AppendCard(sb, "Log", data.LogRows, data.Capacity);
            sb.Append("</div>");
        }

        private static void AppendCard(StringBuilder sb, string category,
            List<TableStorageRow> rows, List<CapacityEntitlement> capacity)
        {
            double consumed = rows != null ? rows.Sum(r => r.ConsumedBytes) : 0d;
            CapacityEntitlement cap = null;
            if (capacity != null)
            {
                cap = capacity.FirstOrDefault(c => c.Category != null &&
                    c.Category.IndexOf(category, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (cap != null && cap.ConsumedBytes > 0) consumed = cap.ConsumedBytes;

            sb.Append("<div class=\"card\"><div class=\"card-title\">").Append(category).Append("</div>");
            sb.Append("<div class=\"card-value\">").Append(StorageMath.FormatSize(consumed)).Append("</div>");
            if (cap != null && cap.TotalBytes > 0)
            {
                var pct = Math.Min(1d, consumed / cap.TotalBytes);
                sb.Append("<div class=\"card-sub\">of ").Append(StorageMath.FormatSize(cap.TotalBytes))
                  .Append(" tenant entitlement (").Append((pct * 100).ToString("0")).Append("%)</div>");
                sb.Append("<div class=\"meter\"><div class=\"meter-fill").Append(pct >= 0.85 ? " danger" : "")
                  .Append("\" style=\"width:").Append((pct * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
                  .Append("%\"></div></div>");
            }
            else
            {
                sb.Append("<div class=\"card-sub\">environment consumption (entitlement unavailable)</div>");
            }
            sb.Append("</div>");
        }

        private static void AppendOutlook(StringBuilder sb, CapacityReportData data)
        {
            var rows = data.DatabaseRows ?? new List<TableStorageRow>();
            double monthlyGrowth = rows.Sum(r => r.MonthlyGrowthBytes ?? 0d);
            if (monthlyGrowth <= 1024) return;

            double current = rows.Sum(r => r.ConsumedBytes);
            sb.Append("<h2>Database outlook (measured growth)</h2>");
            sb.Append("<p>Measured growth from stored snapshots");
            if (data.GrowthBaselineUtc.HasValue)
            {
                sb.Append(" (baseline ")
                  .Append(H(data.GrowthBaselineUtc.Value.ToLocalTime().ToString("g")))
                  .Append(")");
            }
            sb.Append(": <strong>+")
              .Append(StorageMath.FormatSize(monthlyGrowth)).Append(" / month</strong>.</p>");
            sb.Append("<table><tr><th>Horizon</th><th class=\"num\">Projected database size</th><th class=\"num\">Increase</th></tr>");
            foreach (var months in new[] { 12, 36, 60 })
            {
                var size = current + monthlyGrowth * months;
                sb.Append("<tr><td>").Append(months / 12).Append(months == 12 ? " year" : " years")
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(size))
                  .Append("</td><td class=\"num\">+").Append(StorageMath.FormatSize(monthlyGrowth * months))
                  .Append("</td></tr>");
            }
            sb.Append("</table>");

            var cap = data.Capacity != null
                ? data.Capacity.FirstOrDefault(c => c.Category != null &&
                    c.Category.IndexOf("Database", StringComparison.OrdinalIgnoreCase) >= 0)
                : null;
            if (cap != null && cap.TotalBytes > 0)
            {
                var used = cap.ConsumedBytes > 0 ? cap.ConsumedBytes : current;
                if (used < cap.TotalBytes)
                {
                    var monthsLeft = (cap.TotalBytes - used) / monthlyGrowth;
                    if (monthsLeft < 240)
                    {
                        sb.Append("<p class=\"callout\">At this growth rate the tenant database entitlement is exhausted around <strong>")
                          .Append(DateTime.Now.AddDays(monthsLeft * DaysPerMonth).ToString("MMMM yyyy"))
                          .Append("</strong>.</p>");
                    }
                }
            }
        }

        private static void AppendTopConsumers(StringBuilder sb, List<TableStorageRow> rows, string title)
        {
            if (rows == null || rows.Count == 0) return;
            double total = rows.Sum(r => r.ConsumedBytes);
            if (total <= 0) return;

            sb.Append("<h2>").Append(H(title)).Append("</h2><table><tr><th>Table</th><th class=\"num\">Records</th><th class=\"num\">Size</th><th style=\"width:220px\">Share</th></tr>");
            foreach (var row in rows.OrderByDescending(r => r.ConsumedBytes).Take(10))
            {
                var share = row.ConsumedBytes / total;
                sb.Append("<tr><td>").Append(H(row.Label))
                  .Append("</td><td class=\"num\">").Append(row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "–")
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(row.ConsumedBytes))
                  .Append("</td><td><div class=\"share\"><div class=\"share-fill\" style=\"width:")
                  .Append((share * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
                  .Append("%\"></div></div> ").Append((share * 100).ToString("0.0")).Append("%</td></tr>");
            }
            sb.Append("</table>");
        }

        private static void AppendGrowth(StringBuilder sb, List<TableStorageRow> rows)
        {
            if (rows == null) return;
            var growing = rows.Where(r => (r.MonthlyGrowthBytes ?? 0d) > 1024)
                .OrderByDescending(r => r.MonthlyGrowthBytes.Value)
                .Take(10)
                .ToList();
            if (growing.Count == 0) return;

            sb.Append("<h2>Fastest growing tables (measured)</h2><table><tr><th>Table</th><th class=\"num\">Size</th><th class=\"num\">Growth / month</th><th class=\"num\">Growth / year</th></tr>");
            foreach (var row in growing)
            {
                sb.Append("<tr><td>").Append(H(row.Label))
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(row.ConsumedBytes))
                  .Append("</td><td class=\"num\">+").Append(StorageMath.FormatSize(row.MonthlyGrowthBytes))
                  .Append("</td><td class=\"num\">+").Append(StorageMath.FormatSize(row.MonthlyGrowthBytes.Value * 12))
                  .Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        private static void AppendProjections(StringBuilder sb, List<TableStorageRow> rows)
        {
            if (rows == null) return;
            var projected = rows.Where(r => r.ProjectedRecords.HasValue).ToList();
            if (projected.Count == 0) return;

            sb.Append("<h2>Applied projections</h2><table><tr><th>Table</th><th class=\"num\">Records now</th><th class=\"num\">Projected records</th><th class=\"num\">Size now</th><th class=\"num\">Predicted size</th><th class=\"num\">Delta</th></tr>");
            double currentTotal = 0, predictedTotal = 0;
            foreach (var row in projected.OrderByDescending(r => r.PredictedBytes ?? 0))
            {
                var predicted = row.PredictedBytes ?? row.ConsumedBytes;
                var delta = predicted - row.ConsumedBytes;
                currentTotal += row.ConsumedBytes;
                predictedTotal += predicted;
                sb.Append("<tr><td>").Append(H(row.Label))
                  .Append("</td><td class=\"num\">").Append(row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "–")
                  .Append("</td><td class=\"num\">").Append(row.ProjectedRecords.Value.ToString("N0"))
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(row.ConsumedBytes))
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(predicted))
                  .Append("</td><td class=\"num\">").Append(delta >= 0 ? "+" : "-").Append(StorageMath.FormatSize(Math.Abs(delta)))
                  .Append("</td></tr>");
            }
            var totalDelta = predictedTotal - currentTotal;
            sb.Append("<tr class=\"total\"><td>Total</td><td></td><td></td><td class=\"num\">")
              .Append(StorageMath.FormatSize(currentTotal))
              .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(predictedTotal))
              .Append("</td><td class=\"num\">").Append(totalDelta >= 0 ? "+" : "-").Append(StorageMath.FormatSize(Math.Abs(totalDelta)))
              .Append("</td></tr></table>");
        }

        private static void AppendCleanup(StringBuilder sb, List<KeyValuePair<TableStorageRow, string>> candidates)
        {
            if (candidates == null || candidates.Count == 0) return;
            sb.Append("<h2>Cleanup recommendations</h2><table><tr><th>Table</th><th class=\"num\">Size</th><th>Recommendation</th></tr>");
            foreach (var pair in candidates.OrderByDescending(p => p.Key.ConsumedBytes))
            {
                sb.Append("<tr><td>").Append(H(pair.Key.Label))
                  .Append("</td><td class=\"num\">").Append(StorageMath.FormatSize(pair.Key.ConsumedBytes))
                  .Append("</td><td>").Append(H(pair.Value)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        private static string H(string value)
        {
            return WebUtility.HtmlEncode(value ?? "");
        }

        private static string Css()
        {
            return @"
body{font-family:'Segoe UI',system-ui,sans-serif;color:#202020;margin:0;background:#f5f6f8}
.page{max-width:940px;margin:0 auto;padding:32px 40px;background:#fff;min-height:100vh}
h1{font-size:26px;font-weight:600;margin:0 0 4px;color:#1a1a1a}
h2{font-size:17px;font-weight:600;margin:32px 0 10px;color:#0b57a4;border-bottom:1px solid #e4e6ea;padding-bottom:6px}
.meta{color:#666;margin:0 0 8px}
.header{display:flex;justify-content:space-between;align-items:flex-start;gap:20px}
.logo{max-height:52px;max-width:180px;object-fit:contain}
.summary{background:#f2f8fd;border-left:4px solid #0078d4;padding:12px 16px;border-radius:0 6px 6px 0;line-height:1.55}
.cards{display:flex;gap:16px;flex-wrap:wrap}
.card{flex:1;min-width:200px;border:1px solid #e4e6ea;border-radius:8px;padding:16px}
.card-title{color:#666;font-size:12px;text-transform:uppercase;letter-spacing:.06em}
.card-value{font-size:26px;font-weight:600;margin:4px 0 2px}
.card-sub{color:#666;font-size:12px;margin-bottom:8px}
.meter{height:8px;background:#e9eaee;border-radius:4px;overflow:hidden}
.meter-fill{height:100%;background:#0078d4;border-radius:4px}
.meter-fill.danger{background:#d13438}
table{border-collapse:collapse;width:100%;font-size:13px}
th{background:#f7f8fa;text-align:left;color:#555;font-weight:600;padding:7px 10px;border-bottom:2px solid #e4e6ea}
th.num{text-align:right}
td{padding:6px 10px;border-bottom:1px solid #eef0f3}
td.num{text-align:right;font-variant-numeric:tabular-nums}
tr.total td{font-weight:600;border-top:2px solid #d5d8dd}
.share{display:inline-block;width:150px;height:8px;background:#e9eaee;border-radius:4px;vertical-align:middle;margin-right:6px}
.share-fill{height:100%;background:#0078d4;border-radius:4px}
.callout{background:#fdf3f4;border-left:4px solid #d13438;padding:10px 14px;border-radius:0 6px 6px 0}
.footer{color:#999;font-size:11px;margin-top:36px;border-top:1px solid #e4e6ea;padding-top:10px}
@media print{body{background:#fff}.page{padding:0}}";
        }
    }
}
