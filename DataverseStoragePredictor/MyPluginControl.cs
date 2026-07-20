using McTools.Xrm.Connection;
using DataverseStoragePredictor.Models;
using DataverseStoragePredictor.Services;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using XrmToolBox.Extensibility;

namespace DataverseStoragePredictor
{
    public partial class MyPluginControl : PluginControlBase
    {
        private Settings mySettings;
        private string _licensingToken;
        private readonly LicensingApiClient _licensingClient = new LicensingApiClient();
        private readonly RecordCountService _recordCountService = new RecordCountService();
        private List<TableStorageRow> _rows = new List<TableStorageRow>();
        private string _countWarning;

        private const int ColTable = 0;
        private const int ColRecords = 1;
        private const int ColConsumed = 2;
        private const int ColBytesPerRecord = 3;
        private const int ColProjected = 4;
        private const int ColPredicted = 5;

        public MyPluginControl()
        {
            InitializeComponent();
            SetupGridColumns();
            gridTables.SortCompare += gridTables_SortCompare;
        }

        private void SetupGridColumns()
        {
            gridTables.Columns.Clear();
            gridTables.Columns.Add(NewTextColumn("Table", 220, true));
            gridTables.Columns.Add(NewTextColumn("Records", 110, true));
            gridTables.Columns.Add(NewTextColumn("Consumed", 110, true));
            gridTables.Columns.Add(NewTextColumn("Bytes/record", 110, true));
            var projected = NewTextColumn("Projected records", 130, false);
            projected.ReadOnly = false;
            gridTables.Columns.Add(projected);
            gridTables.Columns.Add(NewTextColumn("Predicted size", 120, true));
        }

        private static DataGridViewTextBoxColumn NewTextColumn(string header, int width, bool readOnly)
        {
            return new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.Automatic
            };
        }

        private void MyPluginControl_Load(object sender, EventArgs e)
        {
            if (!SettingsManager.Instance.TryLoad(GetType(), out mySettings))
            {
                mySettings = new Settings();
                LogWarning("Settings not found => a new settings file has been created!");
            }
        }

        private void tsbClose_Click(object sender, EventArgs e)
        {
            CloseTool();
        }

        private void tsbLoad_Click(object sender, EventArgs e)
        {
            ExecuteMethod(LoadData);
        }

        private void LoadData()
        {
            var detail = ConnectionDetail;
            if (detail == null || detail.TenantId == Guid.Empty || string.IsNullOrEmpty(detail.EnvironmentId))
            {
                MessageBox.Show(
                    "Tenant Id / Environment Id are not available on this connection. " +
                    "Reconnect using a modern (OAuth) connection so XrmToolBox can resolve them.",
                    "Missing connection info", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var tenantId = detail.TenantId;
            var environmentId = detail.EnvironmentId;

            if (string.IsNullOrEmpty(_licensingToken))
            {
                using (var capture = new TokenCaptureForm())
                {
                    if (capture.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(capture.CapturedToken))
                    {
                        return;
                    }
                    _licensingToken = capture.CapturedToken;
                }
            }
            var token = _licensingToken;

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading storage data...",
                Work = (worker, args) =>
                {
                    var resources = _licensingClient.GetDatabaseResources(token, tenantId, environmentId);

                    worker.ReportProgress(50, "Counting records...");
                    _countWarning = null;
                    Dictionary<string, long> counts;
                    try
                    {
                        counts = _recordCountService.GetRecordCounts(
                            Service, resources.Select(r => r.ResourceId));
                    }
                    catch (Exception countEx)
                    {
                        counts = new Dictionary<string, long>();
                        _countWarning = countEx.Message;
                        LogError("Record count retrieval failed: " + countEx);
                    }

                    var rows = new List<TableStorageRow>();
                    foreach (var resource in resources)
                    {
                        long count;
                        var hasCount = counts.TryGetValue(resource.ResourceId.ToLowerInvariant(), out count);
                        rows.Add(new TableStorageRow
                        {
                            TableName = resource.ResourceId,
                            ConsumedBytes = resource.ConsumedBytes,
                            RecordCount = hasCount ? (long?)count : null
                        });
                    }
                    args.Result = rows;
                },
                ProgressChanged = e2 => SetWorkingMessage(e2.UserState as string ?? "Working..."),
                PostWorkCallBack = (args) =>
                {
                    if (args.Error != null)
                    {
                        LogError(args.Error.ToString());
                        if (args.Error is UnauthorizedAccessException ||
                            args.Error.InnerException is UnauthorizedAccessException)
                        {
                            _licensingToken = null;
                            MessageBox.Show(
                                args.Error.Message + "\n\nClick Load Data again to paste a fresh token.",
                                "Token rejected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        else
                        {
                            MessageBox.Show(args.Error.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        return;
                    }
                    _rows = (List<TableStorageRow>)args.Result;
                    RenderRows();

                    if (!string.IsNullOrEmpty(_countWarning))
                    {
                        MessageBox.Show(
                            "Storage data loaded, but record counts could not be read from Dataverse:\n\n" +
                            _countWarning +
                            "\n\nThis usually means the connected identity lacks a required privilege. " +
                            "Reconnect as a user with full read privileges to populate the Records column.",
                            "Record counts unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            });
        }

        private void RenderRows()
        {
            gridTables.CellValueChanged -= gridTables_CellValueChanged;
            gridTables.Rows.Clear();
            foreach (var row in _rows)
            {
                var index = gridTables.Rows.Add(
                    row.TableName,
                    row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "",
                    StorageMath.FormatSize(row.ConsumedBytes),
                    row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("N0") : "",
                    row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString("N0") : "",
                    StorageMath.FormatSize(row.PredictedBytes));
                gridTables.Rows[index].Tag = row;
            }
            gridTables.CellValueChanged += gridTables_CellValueChanged;
            UpdateTotals();
        }

        private void gridTables_SortCompare(object sender, DataGridViewSortCompareEventArgs e)
        {
            var a = gridTables.Rows[e.RowIndex1].Tag as TableStorageRow;
            var b = gridTables.Rows[e.RowIndex2].Tag as TableStorageRow;
            if (a == null || b == null) return;

            switch (e.Column.Index)
            {
                case ColRecords: e.SortResult = CompareNullableLong(a.RecordCount, b.RecordCount); break;
                case ColConsumed: e.SortResult = a.ConsumedBytes.CompareTo(b.ConsumedBytes); break;
                case ColBytesPerRecord: e.SortResult = CompareNullableDouble(a.BytesPerRecord, b.BytesPerRecord); break;
                case ColProjected: e.SortResult = CompareNullableLong(a.ProjectedRecords, b.ProjectedRecords); break;
                case ColPredicted: e.SortResult = CompareNullableDouble(a.PredictedBytes, b.PredictedBytes); break;
                default:
                    e.SortResult = string.Compare(
                        Convert.ToString(a.TableName), Convert.ToString(b.TableName),
                        StringComparison.OrdinalIgnoreCase);
                    break;
            }
            e.Handled = true;
        }

        private static int CompareNullableLong(long? a, long? b)
        {
            if (a == b) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            return a.Value.CompareTo(b.Value);
        }

        private static int CompareNullableDouble(double? a, double? b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            return a.Value.CompareTo(b.Value);
        }

        private void gridTables_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (e.ColumnIndex != ColProjected) return;
            var text = Convert.ToString(e.FormattedValue).Replace(",", "").Trim();
            if (text.Length == 0) return;
            long value;
            if (!long.TryParse(text, out value) || value < 0)
            {
                MessageBox.Show("Projected records must be a non-negative whole number.",
                    "Invalid value", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            }
        }

        private void gridTables_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != ColProjected) return;
            var gridRow = gridTables.Rows[e.RowIndex];
            var row = gridRow.Tag as TableStorageRow;
            if (row == null) return;

            var text = Convert.ToString(gridRow.Cells[ColProjected].Value ?? "").Replace(",", "").Trim();
            long value;
            row.ProjectedRecords = long.TryParse(text, out value) ? (long?)value : null;

            gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
            UpdateTotals();
        }

        private void UpdateTotals()
        {
            double currentTotal = _rows.Sum(r => r.ConsumedBytes);
            double predictedTotal = _rows.Sum(r => r.PredictedBytes ?? r.ConsumedBytes);
            double delta = predictedTotal - currentTotal;
            lblTotals.Text = string.Format("Current: {0}   |   Predicted: {1}   |   Delta: {2}{3}",
                StorageMath.FormatSize(currentTotal),
                StorageMath.FormatSize(predictedTotal),
                delta >= 0 ? "+" : "-",
                StorageMath.FormatSize(Math.Abs(delta)));
        }

        private void tsbExport_Click(object sender, EventArgs e)
        {
            if (_rows.Count == 0)
            {
                MessageBox.Show("Nothing to export. Load data first.", "Export CSV",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv",
                FileName = "dataverse-storage-prediction.csv"
            })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                var sb = new StringBuilder();
                sb.AppendLine("Table,Records,ConsumedBytes,BytesPerRecord,ProjectedRecords,PredictedBytes");
                foreach (var row in _rows)
                {
                    sb.AppendLine(string.Join(",",
                        row.TableName,
                        row.RecordCount.HasValue ? row.RecordCount.Value.ToString(CultureInfo.InvariantCulture) : "",
                        row.ConsumedBytes.ToString("F0", CultureInfo.InvariantCulture),
                        row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                        row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString(CultureInfo.InvariantCulture) : "",
                        row.PredictedBytes.HasValue ? row.PredictedBytes.Value.ToString("F0", CultureInfo.InvariantCulture) : ""));
                }
                File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
                MessageBox.Show("Exported to " + dialog.FileName, "Export CSV",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void MyPluginControl_OnCloseTool(object sender, EventArgs e)
        {
            SettingsManager.Instance.Save(GetType(), mySettings);
        }

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);
            if (mySettings != null && detail != null)
            {
                mySettings.LastUsedOrganizationWebappUrl = detail.WebApplicationUrl;
                LogInfo("Connection has changed to: {0}", detail.WebApplicationUrl);
            }
        }
    }
}
