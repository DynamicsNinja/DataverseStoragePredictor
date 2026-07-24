using McTools.Xrm.Connection;
using DataverseStoragePredictor.Forms;
using DataverseStoragePredictor.Models;
using DataverseStoragePredictor.Services;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using XrmToolBox.Extensibility;

namespace DataverseStoragePredictor
{
    public partial class MyPluginControl : PluginControlBase
    {
        private Settings mySettings;
        private readonly TokenStore _tokenStore = new TokenStore();
        private readonly LicensingApiClient _licensingClient = new LicensingApiClient();
        private readonly RecordCountService _recordCountService = new RecordCountService();
        private List<TableStorageRow> _rows = new List<TableStorageRow>();
        private List<TableStorageRow> _visibleRows = new List<TableStorageRow>();
        private Dictionary<string, TableStorageRow> _modelByKey = new Dictionary<string, TableStorageRow>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, DataGridViewRow> _gridRowByKey = new Dictionary<string, DataGridViewRow>(StringComparer.OrdinalIgnoreCase);
        private EntityIndex _index;
        private ConcurrentQueue<List<LicensingResource>> _pageQueue;
        private ConcurrentDictionary<string, long> _countMap;
        private Dictionary<string, List<TableStorageRow>> _rowsByLogical = new Dictionary<string, List<TableStorageRow>>(StringComparer.OrdinalIgnoreCase);
        private ConcurrentQueue<KeyValuePair<string, long>> _countApplyQueue;
        private ConcurrentQueue<KeyValuePair<string, long>> _liveResourceQueue;
        private Timer _drainTimer;
        private long _countedTotal;
        private volatile bool _sizesDone, _snapshotDone, _liveStarted, _liveDone, _metaDone;
        private volatile bool _authFailed;
        private string _sizeError, _countError;
        private ToolStripProgressBar _progressBar;
        private string _filterText = "";
        private ToolStripTextBox _search;
        private ToolStripButton _btnZeroRecords;
        private ToolStripButton _btnNonZeroRecords;
        private ToolStripButton _btnZeroSize;
        private ToolStripButton _btnNonZeroSize;
        private ToolStripButton _btnCustom;
        private ToolStripButton _btnOob;
        private ToolStripButton _btnPredict;
        private ToolStripButton _btnTop;
        private ToolStripComboBox _categoryPicker;
        private ToolStripComboBox _growthPicker;
        private List<StorageSnapshot> _usableSnapshots = new List<StorageSnapshot>();
        private bool _populatingGrowthPicker;
        private bool _suppressToggle;

        private enum StorageCategory { Database, File, Log }
        private StorageCategory _category = StorageCategory.Database;
        private readonly object _resourceLock = new object();
        private List<LicensingResource> _fileResources = new List<LicensingResource>();
        private List<LicensingResource> _logResources = new List<LicensingResource>();
        private List<TableStorageRow> _fileRowsCache = new List<TableStorageRow>();
        private List<TableStorageRow> _logRowsCache = new List<TableStorageRow>();
        private volatile bool _fileDirty, _logDirty, _fileDone, _logDone;
        private List<CapacityEntitlement> _capacity;
        private readonly SnapshotStore _snapshotStore = new SnapshotStore();
        private string _environmentId;
        private bool _growthApplied;
        private DateTime? _baselineUtc;
        private int _hoverRow = -1;
        private ToolTip _tip;
        private Timer _tipTimer;
        private ToolStripItem _tipItem;
        private string _tipText;
        private static readonly Font TipFont = new Font("Segoe UI", 9F);

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;

        private const int ColTable = 0;
        private const int ColRecords = 1;
        private const int ColConsumed = 2;
        private const int ColBytesPerRecord = 3;
        private const int ColGrowth = 4;
        private const int ColProjected = 5;
        private const int ColPredicted = 6;

        /// <summary>Well-known reclaimable tables and how to clean them; shown when the table is large.</summary>
        private static readonly Dictionary<string, string> CleanupAdvice =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "asyncoperation", "System jobs — completed/canceled jobs are safe to remove with a Bulk Record Deletion job (or the AsyncRemoveCompletedJobs OrgDB setting)." },
            { "workflowlog", "Workflow execution logs — clean with Bulk Record Deletion; consider turning off 'Keep logs for workflow jobs' on workflows." },
            { "principalobjectaccess", "Record-sharing (POA) table — grows with sharing and cascade behaviors; review sharing patterns / cascade settings. Cleanup usually goes through Microsoft support." },
            { "activitypointer", "Activities — old completed activities can be removed with Bulk Record Deletion." },
            { "audit", "Audit log — delete old audit data or set retention in the Power Platform admin center (Environment > Audit)." },
            { "annotation", "Notes & attachments — delete old attachments or move them to SharePoint / Azure Blob storage." },
            { "activitymimeattachment", "Email attachments — remove attachments from old emails with Bulk Record Deletion." },
            { "attachment", "Email attachments — remove attachments from old emails with Bulk Record Deletion." },
            { "email", "Emails — attachments usually dominate; consider cleaning old emails with attachments." },
            { "tracelog", "Plug-in trace log — disable plug-in tracing or clean old traces with Bulk Record Deletion." },
            { "bulkdeletefailure", "Bulk-delete failure records — safe to remove with Bulk Record Deletion." },
            { "duplicaterecord", "Duplicate detection results — safe to remove with Bulk Record Deletion." },
            { "importlog", "Import logs — old import data is safe to remove." },
            { "importjob", "Import jobs — old import data is safe to remove." },
            { "syncerror", "Sync errors — safe to clean with Bulk Record Deletion." },
            { "exchangesyncidmapping", "Exchange (server-side sync) id mappings — cleanup typically via Microsoft support guidance." }
        };
        private const double CleanupThresholdBytes = 100d * 1048576d; // flag from 100 MB up

        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color HeaderFore = Color.FromArgb(90, 90, 95);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);
        private static readonly Color AltRow = Color.FromArgb(248, 249, 251);
        private static readonly Color GridLine = Color.FromArgb(233, 234, 238);
        private static readonly Color EditableCol = Color.FromArgb(255, 251, 230);
        private static readonly Color StripBack = Color.FromArgb(245, 246, 248);
        private static readonly Color IconGray = Color.FromArgb(96, 96, 100);

        public MyPluginControl()
        {
            InitializeComponent();
            SetupGridColumns();
            StyleUi();
            gridTables.SortCompare += gridTables_SortCompare;
        }

        private void SetupGridColumns()
        {
            gridTables.Columns.Clear();
            gridTables.Columns.Add(NewTextColumn("Table", 240, true, false));
            gridTables.Columns.Add(NewTextColumn("Records", 110, true, true));
            gridTables.Columns.Add(NewTextColumn("Consumed", 120, true, true));
            gridTables.Columns.Add(NewTextColumn("Size / record", 120, true, true));
            gridTables.Columns.Add(NewTextColumn("Growth / month", 115, true, true));
            var projected = NewTextColumn("Projected records", 140, false, true);
            projected.DefaultCellStyle.BackColor = EditableCol;
            projected.DefaultCellStyle.SelectionBackColor = Color.FromArgb(255, 244, 200);
            projected.DefaultCellStyle.SelectionForeColor = CellFore;
            gridTables.Columns.Add(projected);
            gridTables.Columns.Add(NewTextColumn("Predicted size", 130, true, true));

            gridTables.Columns[ColTable].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            gridTables.Columns[ColTable].FillWeight = 100;
            gridTables.Columns[ColTable].MinimumWidth = 180;
        }

        private static DataGridViewTextBoxColumn NewTextColumn(string header, int width, bool readOnly, bool rightAlign)
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.Automatic
            };
            var align = rightAlign ? DataGridViewContentAlignment.MiddleRight : DataGridViewContentAlignment.MiddleLeft;
            column.DefaultCellStyle.Alignment = align;
            column.HeaderCell.Style.Alignment = align;
            return column;
        }

        private void StyleUi()
        {
            BackColor = Color.White;

            // Grid
            gridTables.BackgroundColor = Color.White;
            gridTables.BorderStyle = BorderStyle.None;
            gridTables.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            gridTables.GridColor = GridLine;
            gridTables.RowHeadersVisible = false;
            gridTables.AllowUserToResizeRows = false;
            gridTables.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            gridTables.MultiSelect = true;
            gridTables.EnableHeadersVisualStyles = false;
            gridTables.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            gridTables.ColumnHeadersHeight = 40;
            gridTables.RowTemplate.Height = 30;
            gridTables.Font = new Font("Segoe UI", 9F);

            gridTables.ColumnHeadersDefaultCellStyle.BackColor = Color.White;
            gridTables.ColumnHeadersDefaultCellStyle.ForeColor = HeaderFore;
            gridTables.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9F);
            gridTables.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
            gridTables.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.White;
            gridTables.ColumnHeadersDefaultCellStyle.SelectionForeColor = HeaderFore;

            gridTables.DefaultCellStyle.ForeColor = CellFore;
            gridTables.DefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
            gridTables.DefaultCellStyle.SelectionBackColor = Color.FromArgb(225, 240, 253);
            gridTables.DefaultCellStyle.SelectionForeColor = CellFore;
            gridTables.AlternatingRowsDefaultCellStyle.BackColor = AltRow;
            gridTables.AlternatingRowsDefaultCellStyle.SelectionBackColor = Color.FromArgb(225, 240, 253);
            gridTables.AlternatingRowsDefaultCellStyle.SelectionForeColor = CellFore;

            SetDoubleBuffered(gridTables);

            // Subtle hover highlight on grid rows.
            gridTables.CellMouseEnter += (s, e) => SetHoverRow(e.RowIndex);
            gridTables.MouseLeave += (s, e) => SetHoverRow(-1);

            // Toolbar
            toolStripMenu.Renderer = new ModernRenderer();
            toolStripMenu.GripStyle = ToolStripGripStyle.Hidden;
            toolStripMenu.BackColor = Color.White;
            toolStripMenu.Padding = new Padding(8, 6, 8, 6);
            toolStripMenu.ImageScalingSize = new Size(18, 18);
            toolStripMenu.Font = new Font("Segoe UI", 9F);
            foreach (ToolStripItem item in toolStripMenu.Items)
            {
                item.Padding = new Padding(6, 3, 6, 3);
            }

            // Action-button icons (embedded PNGs)
            tsbLoad.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            tsbLoad.Image = PngIcon("icon_load.png");
            tsbLoad.Text = "Load data";
            tsbLoad.ToolTipText = "Load table sizes and record counts for this environment";
            tsbLoad.Tag = "primary";
            tsbLoad.Padding = new Padding(10, 3, 10, 3);
            tsbExport.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            tsbExport.Image = PngIcon("icon_export.png");
            tsbExport.Text = "Export";
            tsbExport.ToolTipText = "Export to Excel or CSV (whole list or only predicted tables)";
            // Donation link, kept at the far right.
            var btnCoffee = new ToolStripButton("Buy me a coffee")
            {
                Image = GlyphIcons.Coffee(),
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                ToolTipText = "Enjoying the tool? Support its development with a coffee!",
                Alignment = ToolStripItemAlignment.Right,
                Tag = "coffee"
            };
            btnCoffee.Click += (s, e) =>
            {
                try { System.Diagnostics.Process.Start("https://buymeacoffee.com/dynamicsninja"); }
                catch { /* no browser available */ }
            };
            toolStripMenu.Items.Add(btnCoffee);

            // Growth prediction for the selected row.
            _btnPredict = new ToolStripButton("Predict growth")
            {
                Image = GlyphIcons.TrendUp(),
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                ToolTipText = "Estimate monthly / yearly storage growth for the selected table",
                Enabled = false
            };
            _btnPredict.Click += (s, e) => PredictGrowthForSelection();
            toolStripMenu.Items.Insert(toolStripMenu.Items.IndexOf(tsbExport) + 1, _btnPredict);
            gridTables.SelectionChanged += (s, e) => UpdatePredictButton();

            // Capacity category (Database / File / Log) and top-consumers summary.
            _categoryPicker = new ToolStripComboBox("tscCategory")
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                AutoSize = false,
                Width = 96,
                ToolTipText = "Storage capacity category to display"
            };
            _categoryPicker.Items.AddRange(new object[] { "Database", "File", "Log" });
            _categoryPicker.SelectedIndex = 0;
            _categoryPicker.SelectedIndexChanged += (s, e) =>
            {
                _category = (StorageCategory)_categoryPicker.SelectedIndex;
                RenderRows();
                UpdatePredictButton();
            };

            // Baseline snapshot for measured growth.
            _growthPicker = new ToolStripComboBox("tscGrowthSince")
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                AutoSize = false,
                Width = 150,
                Enabled = false,
                ToolTipText = "Baseline snapshot used to measure growth. Only recorded snapshot dates are offered."
            };
            _growthPicker.Items.Add("Auto (latest usable)");
            _growthPicker.SelectedIndex = 0;
            _growthPicker.SelectedIndexChanged += (s, e) => OnGrowthBaselineChanged();

            _btnTop = new ToolStripButton("Top 10")
            {
                Image = GlyphIcons.BarChart(),
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                ToolTipText = "Show the top storage consumers in the current category"
            };
            _btnTop.Click += (s, e) => ShowTopTables();

            var btnReport = new ToolStripButton("Report")
            {
                Image = GlyphIcons.Document(),
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                ToolTipText = "Generate an HTML capacity report (entitlement, top consumers, growth, projections, cleanup)"
            };
            btnReport.Click += (s, e) => GenerateReport();

            var afterPredict = toolStripMenu.Items.IndexOf(_btnPredict) + 1;
            toolStripMenu.Items.Insert(afterPredict, btnReport);
            toolStripMenu.Items.Insert(afterPredict, _btnTop);
            toolStripMenu.Items.Insert(afterPredict, _growthPicker);
            toolStripMenu.Items.Insert(afterPredict, new ToolStripLabel("Growth since:"));
            toolStripMenu.Items.Insert(afterPredict, _categoryPicker);

            // Search / filter box
            toolStripMenu.Items.Add(new ToolStripSeparator());
            toolStripMenu.Items.Add(new ToolStripLabel { Image = PngIcon("icon_search.png") });
            _search = new ToolStripTextBox("tstSearch") { AutoSize = false, Width = 220 };
            _search.TextChanged += (s, e) =>
            {
                _filterText = _search.Text ?? "";
                RenderRows();
            };
            _search.TextBox.HandleCreated += (s, e) =>
                SendMessage(_search.TextBox.Handle, EM_SETCUEBANNER, (IntPtr)1, "Search tables…");
            toolStripMenu.Items.Add(_search);

            // Quick-filter toggles
            toolStripMenu.Items.Add(new ToolStripSeparator());
            _btnZeroRecords = NewToggle("Count 0", "Show only tables with 0 records", GlyphIcons.EmptySet(), OnExclusiveToggle);
            _btnNonZeroRecords = NewToggle("Count >0", "Show only tables with records", GlyphIcons.RecordList(), OnExclusiveToggle);
            _btnZeroSize = NewToggle("Size 0", "Show only tables using 0 storage", GlyphIcons.DatabaseEmpty(), OnExclusiveToggle);
            _btnNonZeroSize = NewToggle("Size >0", "Show only tables using storage", GlyphIcons.DatabaseFilled(), OnExclusiveToggle);
            _btnCustom = NewToggle("Custom", "Show only custom tables", GlyphIcons.Star(), OnExclusiveToggle);
            _btnOob = NewToggle("OOB", "Show only out-of-box (standard) tables", GlyphIcons.Cube(), OnExclusiveToggle);
            toolStripMenu.Items.Add(_btnZeroRecords);
            toolStripMenu.Items.Add(_btnNonZeroRecords);
            toolStripMenu.Items.Add(new ToolStripSeparator());
            toolStripMenu.Items.Add(_btnZeroSize);
            toolStripMenu.Items.Add(_btnNonZeroSize);
            toolStripMenu.Items.Add(new ToolStripSeparator());
            toolStripMenu.Items.Add(_btnCustom);
            toolStripMenu.Items.Add(_btnOob);

            // Totals strip
            statusStrip.BackColor = StripBack;
            statusStrip.SizingGrip = false;
            statusStrip.Font = new Font("Segoe UI Semibold", 9F);
            lblTotals.ForeColor = Color.FromArgb(60, 60, 65);
            lblTotals.Padding = new Padding(6, 0, 0, 0);
            lblTotals.Spring = true;
            lblTotals.TextAlign = ContentAlignment.MiddleLeft;

            _progressBar = new ToolStripProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                AutoSize = false,
                Width = 160,
                Visible = false
            };
            statusStrip.Items.Insert(0, _progressBar);

            SetupModernTooltips();
        }

        /// <summary>Replaces the classic yellow ToolStrip tooltips with a flat, Fluent-style owner-drawn one.</summary>
        private void SetupModernTooltips()
        {
            toolStripMenu.ShowItemToolTips = false;

            _tip = new ToolTip { OwnerDraw = true, ShowAlways = true };
            _tip.Popup += Tip_Popup;
            _tip.Draw += Tip_Draw;

            _tipTimer = new Timer { Interval = 350 };
            _tipTimer.Tick += (s, e) =>
            {
                _tipTimer.Stop();
                var item = _tipItem;
                if (item == null) return;
                _tipText = item.ToolTipText;
                _tip.Show(_tipText, toolStripMenu, item.Bounds.Left, item.Bounds.Bottom + 6);
            };

            foreach (ToolStripItem item in toolStripMenu.Items) HookTooltip(item);
        }

        private void HookTooltip(ToolStripItem item)
        {
            item.MouseEnter += (s, e) =>
            {
                if (string.IsNullOrEmpty(item.ToolTipText)) return;
                _tipItem = item;
                _tipTimer.Stop();
                _tipTimer.Start();
            };
            item.MouseLeave += (s, e) =>
            {
                if (_tipItem == item) _tipItem = null;
                _tipTimer.Stop();
                _tip.Hide(toolStripMenu);
            };
        }

        private void Tip_Popup(object sender, PopupEventArgs e)
        {
            var size = TextRenderer.MeasureText(_tipText ?? "", TipFont);
            e.ToolTipSize = new Size(size.Width + 25, size.Height + 14);
        }

        private void Tip_Draw(object sender, DrawToolTipEventArgs e)
        {
            var g = e.Graphics;
            var rect = e.Bounds;
            using (var back = new SolidBrush(Color.White)) g.FillRectangle(back, rect);
            using (var border = new Pen(Color.FromArgb(210, 211, 216)))
                g.DrawRectangle(border, new Rectangle(rect.X, rect.Y, rect.Width - 1, rect.Height - 1));
            using (var accent = new SolidBrush(Accent)) g.FillRectangle(accent, rect.X, rect.Y, 3, rect.Height);

            var textRect = new Rectangle(rect.X + 12, rect.Y, rect.Width - 16, rect.Height);
            TextRenderer.DrawText(g, e.ToolTipText, TipFont, textRect, CellFore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void UpdatePredictButton()
        {
            if (_btnPredict != null)
            {
                _btnPredict.Enabled = _category == StorageCategory.Database && SelectedRowModel() != null;
            }
        }

        private List<TableStorageRow> ActiveRows()
        {
            switch (_category)
            {
                case StorageCategory.File: return _fileRowsCache;
                case StorageCategory.Log: return _logRowsCache;
                default: return _rows;
            }
        }

        private void GenerateReport()
        {
            if (_rows.Count == 0)
            {
                MessageBox.Show("Load data first — the report is built from the loaded tables.",
                    "Capacity report", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var cleanup = new List<KeyValuePair<TableStorageRow, string>>();
            foreach (var row in _rows)
            {
                var key = row.LogicalName ?? row.TableName;
                if (key == null || row.ConsumedBytes < CleanupThresholdBytes) continue;
                string advice;
                if (!CleanupAdvice.TryGetValue(key, out advice)
                    && key.EndsWith("Base", StringComparison.OrdinalIgnoreCase) && key.Length > 4)
                {
                    CleanupAdvice.TryGetValue(key.Substring(0, key.Length - 4), out advice);
                }
                if (advice != null) cleanup.Add(new KeyValuePair<TableStorageRow, string>(row, advice));
            }

            string company = null, author = null, logoUri = null;
            using (var options = new ReportOptionsForm(
                mySettings != null ? mySettings.ReportCompanyName : null,
                mySettings != null ? mySettings.ReportAuthor : null,
                mySettings != null ? mySettings.ReportLogoPath : null))
            {
                if (options.ShowDialog(this) != DialogResult.OK) return;
                company = options.Company;
                author = options.Author;
                if (mySettings != null)
                {
                    mySettings.ReportCompanyName = company;
                    mySettings.ReportAuthor = author;
                    mySettings.ReportLogoPath = options.LogoPath;
                    SettingsManager.Instance.Save(GetType(), mySettings);
                }
                logoUri = LoadLogoDataUri(options.LogoPath);
            }

            var data = new CapacityReportData
            {
                EnvironmentName = ConnectionDetail != null ? ConnectionDetail.ConnectionName : "Dataverse environment",
                DatabaseRows = _rows,
                FileRows = _fileRowsCache,
                LogRows = _logRowsCache,
                Capacity = _capacity,
                CleanupCandidates = cleanup,
                CompanyName = company,
                Author = author,
                LogoDataUri = logoUri,
                GrowthBaselineUtc = _baselineUtc
            };

            using (var dialog = new SaveFileDialog
            {
                Filter = "HTML report (*.html)|*.html|PDF report (*.pdf)|*.pdf",
                FileName = "dataverse-capacity-report.html"
            })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                var html = ReportGenerator.Build(data);

                if (dialog.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    // Render the HTML to PDF through WebView2 (Edge print engine).
                    var tempHtml = Path.Combine(Path.GetTempPath(),
                        "dsp-report-" + Guid.NewGuid().ToString("N") + ".html");
                    File.WriteAllText(tempHtml, html, Encoding.UTF8);
                    try
                    {
                        using (var renderer = new PdfExportForm(tempHtml, dialog.FileName))
                        {
                            if (renderer.ShowDialog(this) != DialogResult.OK)
                            {
                                MessageBox.Show(
                                    "PDF generation failed: " + (renderer.Error ?? "unknown error") +
                                    "\n\nTip: the HTML format always works — save as .html and print to PDF from the browser.",
                                    "Capacity report", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                return;
                            }
                        }
                    }
                    finally
                    {
                        try { File.Delete(tempHtml); } catch { }
                    }
                }
                else
                {
                    File.WriteAllText(dialog.FileName, html, Encoding.UTF8);
                }

                if (MessageBox.Show("Report saved. Open it now?", "Capacity report",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    try { System.Diagnostics.Process.Start(dialog.FileName); }
                    catch (Exception ex) { LogWarning("Could not open report: " + ex.Message); }
                }
            }
        }

        /// <summary>Embeds the logo file as a data URI so the report stays self-contained.</summary>
        private static string LoadLogoDataUri(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var extension = Path.GetExtension(path).ToLowerInvariant();
                var mime = extension == ".jpg" || extension == ".jpeg" ? "image/jpeg"
                    : extension == ".gif" ? "image/gif"
                    : "image/png";
                return "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(path));
            }
            catch
            {
                return null;
            }
        }

        private void ShowTopTables()
        {
            var rows = ActiveRows();
            if (rows.Count == 0)
            {
                MessageBox.Show("No data yet for this category — load data first.", "Top storage consumers",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new TopTablesForm(rows, _categoryPicker.SelectedItem.ToString()))
            {
                dialog.ShowDialog(this);
            }
        }

        private TableStorageRow SelectedRowModel()
        {
            return gridTables.SelectedRows.Count > 0
                ? gridTables.SelectedRows[0].Tag as TableStorageRow
                : null;
        }

        private List<DataGridViewRow> SelectedGridRows()
        {
            var rows = new List<DataGridViewRow>();
            foreach (DataGridViewRow gridRow in gridTables.SelectedRows)
            {
                if (gridRow.Tag is TableStorageRow) rows.Add(gridRow);
            }
            return rows;
        }

        private void PredictGrowthForSelection()
        {
            if (_category != StorageCategory.Database) return;
            var selection = SelectedGridRows();
            if (selection.Count == 0) return;
            if (selection.Count == 1)
            {
                PredictSingle(selection[0]);
            }
            else
            {
                PredictMultiple(selection);
            }
        }

        private void PredictSingle(DataGridViewRow gridRow)
        {
            var row = (TableStorageRow)gridRow.Tag;
            if (!row.RecordCount.HasValue || !row.BytesPerRecord.HasValue)
            {
                MessageBox.Show(
                    "This table has no record count or size yet, so growth can't be predicted. " +
                    "Wait for the load to finish (or pick a table with records and storage).",
                    "Predict growth", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var dialog = new GrowthPredictionForm(row))
            {
                if (dialog.ShowDialog(this) == DialogResult.OK && dialog.ProjectedRecords.HasValue)
                {
                    ApplyProjection(gridRow, dialog.ProjectedRecords.Value);
                    UpdateTotals();
                }
            }
        }

        /// <summary>Writes a projection into the model and both grid cells directly — not via the
        /// CellValueChanged pipeline, which is reserved for manual edits.</summary>
        private void ApplyProjection(DataGridViewRow gridRow, long projectedRecords)
        {
            var row = gridRow.Tag as TableStorageRow;
            if (row == null) return;
            row.ProjectedRecords = projectedRecords;

            gridTables.CellValueChanged -= gridTables_CellValueChanged;
            try
            {
                gridRow.Cells[ColProjected].Value = projectedRecords.ToString("N0");
                gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
            }
            finally
            {
                gridTables.CellValueChanged += gridTables_CellValueChanged;
            }
        }

        /// <summary>Multi-table prediction via the three-step wizard (baseline/horizon →
        /// growth per table → review), applying each table's projection to the grid.</summary>
        private void PredictMultiple(List<DataGridViewRow> selection)
        {
            var models = selection.Select(g => (TableStorageRow)g.Tag).ToList();
            using (var wizard = new GrowthWizardForm(models))
            {
                if (wizard.ShowDialog(this) != DialogResult.OK || wizard.Results == null) return;

                var gridRowByModel = new Dictionary<TableStorageRow, DataGridViewRow>();
                foreach (var gridRow in selection) gridRowByModel[(TableStorageRow)gridRow.Tag] = gridRow;

                foreach (var result in wizard.Results)
                {
                    DataGridViewRow gridRow;
                    if (gridRowByModel.TryGetValue(result.Row, out gridRow))
                    {
                        ApplyProjection(gridRow, result.ProjectedRecords);
                    }
                }
                UpdateTotals();
            }
        }

        private void SetHoverRow(int index)
        {
            if (index == _hoverRow) return;
            if (_hoverRow >= 0 && _hoverRow < gridTables.Rows.Count)
            {
                gridTables.Rows[_hoverRow].DefaultCellStyle.BackColor = Color.Empty;
            }
            _hoverRow = index;
            if (_hoverRow >= 0 && _hoverRow < gridTables.Rows.Count)
            {
                gridTables.Rows[_hoverRow].DefaultCellStyle.BackColor = Color.FromArgb(238, 245, 252);
            }
        }

        private void SetLoading(bool loading)
        {
            if (_progressBar != null) _progressBar.Visible = loading;
        }

        private static ToolStripButton NewToggle(string text, string tooltip, Image icon, EventHandler onChanged)
        {
            var button = new ToolStripButton(text)
            {
                CheckOnClick = true,
                Image = icon,
                DisplayStyle = icon != null ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Text,
                ToolTipText = tooltip
            };
            button.CheckedChanged += onChanged;
            return button;
        }

        private void OnExclusiveToggle(object sender, EventArgs e)
        {
            if (_suppressToggle) return;
            var button = sender as ToolStripButton;
            if (button != null && button.Checked)
            {
                var sibling = Sibling(button);
                if (sibling != null)
                {
                    _suppressToggle = true;
                    sibling.Checked = false;
                    _suppressToggle = false;
                }
            }
            RenderRows();
        }

        private ToolStripButton Sibling(ToolStripButton button)
        {
            if (button == _btnZeroRecords) return _btnNonZeroRecords;
            if (button == _btnNonZeroRecords) return _btnZeroRecords;
            if (button == _btnZeroSize) return _btnNonZeroSize;
            if (button == _btnNonZeroSize) return _btnZeroSize;
            if (button == _btnCustom) return _btnOob;
            if (button == _btnOob) return _btnCustom;
            return null;
        }

        private static void SetDoubleBuffered(DataGridView grid)
        {
            var property = typeof(DataGridView).GetProperty(
                "DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
            if (property != null) property.SetValue(grid, true, null);
        }

        /// <summary>Loads an embedded PNG toolbar icon (independent of any installed icon font).</summary>
        private static Image PngIcon(string fileName)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var stream = asm.GetManifestResourceStream("DataverseStoragePredictor.Resources." + fileName))
                {
                    if (stream == null) return null;
                    using (var img = Image.FromStream(stream))
                    {
                        return new Bitmap(img);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Flat renderer with rounded "pill" hover / pressed / checked button backgrounds.</summary>
        private class ModernRenderer : ToolStripProfessionalRenderer
        {
            private static readonly Color Hover = Color.FromArgb(235, 243, 252);
            private static readonly Color Pressed = Color.FromArgb(204, 229, 250);
            private static readonly Color CheckedFill = Color.FromArgb(221, 237, 252);

            private static readonly Color PrimaryHover = Color.FromArgb(0, 103, 184);
            private static readonly Color PrimaryPressed = Color.FromArgb(0, 90, 158);

            // Buy Me a Coffee brand yellow, with darker shades for hover / pressed.
            private static readonly Color CoffeeFill = Color.FromArgb(255, 221, 0);
            private static readonly Color CoffeeHover = Color.FromArgb(240, 206, 0);
            private static readonly Color CoffeePressed = Color.FromArgb(222, 190, 0);
            private static readonly Color CoffeeFore = Color.FromArgb(13, 12, 34);

            public ModernRenderer() : base(new ModernColors()) { RoundedEdges = false; }

            private static bool IsPrimary(ToolStripItem item)
            {
                return (item.Tag as string) == "primary";
            }

            private static bool IsCoffee(ToolStripItem item)
            {
                return (item.Tag as string) == "coffee";
            }

            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
            {
                var button = e.Item as ToolStripButton;
                if (button == null) { base.OnRenderButtonBackground(e); return; }

                bool primary = IsPrimary(button);
                bool coffee = IsCoffee(button);
                bool isChecked = button.Checked;
                if (!primary && !coffee && !button.Selected && !button.Pressed && !isChecked) return;

                var g = e.Graphics;
                var oldMode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, e.Item.Width - 1, e.Item.Height - 1);
                using (var path = RoundedRect(rect, 4))
                {
                    Color fill;
                    if (primary)
                    {
                        fill = button.Pressed ? PrimaryPressed : button.Selected ? PrimaryHover : Accent;
                    }
                    else if (coffee)
                    {
                        fill = button.Pressed ? CoffeePressed : button.Selected ? CoffeeHover : CoffeeFill;
                    }
                    else
                    {
                        fill = button.Pressed ? Pressed : isChecked ? CheckedFill : Hover;
                    }
                    using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                    if (!primary && isChecked)
                    {
                        using (var pen = new Pen(Accent)) g.DrawPath(pen, path);
                    }
                }
                g.SmoothingMode = oldMode;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (IsPrimary(e.Item)) e.TextColor = Color.White;
                else if (IsCoffee(e.Item)) e.TextColor = CoffeeFore;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
            {
                if (IsPrimary(e.Item) && e.Image != null)
                {
                    DrawTinted(e, Color.White);
                    return;
                }
                if (IsCoffee(e.Item) && e.Image != null)
                {
                    DrawTinted(e, CoffeeFore);
                    return;
                }
                base.OnRenderItemImage(e);
            }

            /// <summary>Repaints the glyph in a flat color (preserving alpha) so it reads on a filled button.</summary>
            private static void DrawTinted(ToolStripItemImageRenderEventArgs e, Color color)
            {
                var tint = new ColorMatrix(new[]
                {
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 },
                    new float[] { color.R / 255f, color.G / 255f, color.B / 255f, 0, 1 }
                });
                using (var attributes = new ImageAttributes())
                {
                    attributes.SetColorMatrix(tint);
                    e.Graphics.DrawImage(e.Image, e.ImageRectangle,
                        0, 0, e.Image.Width, e.Image.Height, GraphicsUnit.Pixel, attributes);
                }
            }

            private static GraphicsPath RoundedRect(Rectangle rect, int radius)
            {
                var path = new GraphicsPath();
                int d = radius * 2;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }
        }

        /// <summary>Crisp 18x18 toolbar glyphs drawn at runtime (no icon font or resources needed).</summary>
        private static class GlyphIcons
        {
            private static Bitmap Make(Action<Graphics, Pen> draw)
            {
                var bmp = new Bitmap(18, 18);
                using (var g = Graphics.FromImage(bmp))
                using (var pen = new Pen(IconGray, 1.6f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    draw(g, pen);
                }
                return bmp;
            }

            /// <summary>∅ — circle with a slash (zero records).</summary>
            public static Image EmptySet()
            {
                return Make((g, pen) =>
                {
                    g.DrawEllipse(pen, 3.5f, 3.5f, 11f, 11f);
                    g.DrawLine(pen, 5.5f, 12.5f, 12.5f, 5.5f);
                });
            }

            /// <summary>Stacked record rows (has records).</summary>
            public static Image RecordList()
            {
                return Make((g, pen) =>
                {
                    g.DrawLine(pen, 4f, 5f, 14f, 5f);
                    g.DrawLine(pen, 4f, 9f, 14f, 9f);
                    g.DrawLine(pen, 4f, 13f, 10f, 13f);
                });
            }

            private static void Cylinder(Graphics g, Pen pen)
            {
                g.DrawEllipse(pen, 4f, 2.5f, 10f, 4f);
                g.DrawLine(pen, 4f, 4.5f, 4f, 13f);
                g.DrawLine(pen, 14f, 4.5f, 14f, 13f);
                g.DrawArc(pen, 4f, 11f, 10f, 4f, 0f, 180f);
            }

            /// <summary>Empty database cylinder (zero size).</summary>
            public static Image DatabaseEmpty()
            {
                return Make(Cylinder);
            }

            /// <summary>Database cylinder with a filled lower band (uses storage).</summary>
            public static Image DatabaseFilled()
            {
                return Make((g, pen) =>
                {
                    using (var fill = new SolidBrush(Color.FromArgb(120, IconGray)))
                    {
                        g.FillRectangle(fill, 4.5f, 9.5f, 9f, 3.5f);
                        g.FillEllipse(fill, 4.5f, 11.2f, 9f, 3.4f);
                    }
                    Cylinder(g, pen);
                });
            }

            /// <summary>Coffee cup with steam (donation link).</summary>
            public static Image Coffee()
            {
                return Make((g, pen) =>
                {
                    g.DrawLine(pen, 4f, 7.5f, 12f, 7.5f);
                    g.DrawLine(pen, 4f, 7.5f, 4.5f, 12.5f);
                    g.DrawLine(pen, 12f, 7.5f, 11.5f, 12.5f);
                    g.DrawArc(pen, 4.5f, 10.5f, 7f, 4f, 0f, 180f);
                    g.DrawArc(pen, 11.5f, 8f, 3.5f, 3.5f, -80f, 160f);
                    g.DrawLine(pen, 6.5f, 3f, 6.5f, 5f);
                    g.DrawLine(pen, 9.5f, 3f, 9.5f, 5f);
                });
            }

            /// <summary>Five-point star outline (custom tables).</summary>
            public static Image Star()
            {
                return Make((g, pen) =>
                {
                    var points = new PointF[10];
                    for (int i = 0; i < 10; i++)
                    {
                        var radius = i % 2 == 0 ? 6.5f : 2.8f;
                        var angle = -Math.PI / 2 + i * Math.PI / 5;
                        points[i] = new PointF(
                            9f + (float)(radius * Math.Cos(angle)),
                            9.5f + (float)(radius * Math.Sin(angle)));
                    }
                    g.DrawPolygon(pen, points);
                });
            }

            /// <summary>Document page with folded corner (report).</summary>
            public static Image Document()
            {
                return Make((g, pen) =>
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(11f, 2.5f),
                        new PointF(4.5f, 2.5f),
                        new PointF(4.5f, 15.5f),
                        new PointF(13.5f, 15.5f),
                        new PointF(13.5f, 5f),
                        new PointF(11f, 2.5f)
                    });
                    g.DrawLine(pen, 11f, 2.5f, 11f, 5f);
                    g.DrawLine(pen, 11f, 5f, 13.5f, 5f);
                    g.DrawLine(pen, 6.8f, 8.5f, 11.2f, 8.5f);
                    g.DrawLine(pen, 6.8f, 11.5f, 11.2f, 11.5f);
                });
            }

            /// <summary>Three rising bars (top consumers).</summary>
            public static Image BarChart()
            {
                return Make((g, pen) =>
                {
                    g.DrawLine(pen, 4.5f, 14f, 4.5f, 10f);
                    g.DrawLine(pen, 9f, 14f, 9f, 6.5f);
                    g.DrawLine(pen, 13.5f, 14f, 13.5f, 3.5f);
                });
            }

            /// <summary>Rising trend line with arrowhead (growth prediction).</summary>
            public static Image TrendUp()
            {
                return Make((g, pen) =>
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(3f, 13.5f),
                        new PointF(7f, 9f),
                        new PointF(10f, 11f),
                        new PointF(14.8f, 4.8f)
                    });
                    g.DrawLine(pen, 11.2f, 4.5f, 14.8f, 4.8f);
                    g.DrawLine(pen, 14.8f, 4.8f, 14.4f, 8.4f);
                });
            }

            /// <summary>Isometric cube (out-of-box tables).</summary>
            public static Image Cube()
            {
                return Make((g, pen) =>
                {
                    var top = new PointF(9f, 2.5f);
                    var left = new PointF(3.5f, 5.5f);
                    var right = new PointF(14.5f, 5.5f);
                    var center = new PointF(9f, 8.5f);
                    var bottomLeft = new PointF(3.5f, 12f);
                    var bottomRight = new PointF(14.5f, 12f);
                    var bottom = new PointF(9f, 15f);
                    g.DrawPolygon(pen, new[] { top, right, bottomRight, bottom, bottomLeft, left });
                    g.DrawLine(pen, left.X, left.Y, center.X, center.Y);
                    g.DrawLine(pen, right.X, right.Y, center.X, center.Y);
                    g.DrawLine(pen, center.X, center.Y, bottom.X, bottom.Y);
                });
            }
        }

        /// <summary>Flat, accent-tinted color table for a modern toolbar look.</summary>
        private class ModernColors : ProfessionalColorTable
        {
            private static readonly Color Hover = Color.FromArgb(225, 240, 253);
            private static readonly Color Pressed = Color.FromArgb(204, 229, 250);
            private static readonly Color Border = Color.FromArgb(0, 120, 212);

            public ModernColors() { UseSystemColors = false; }

            public override Color ButtonSelectedHighlight { get { return Hover; } }
            public override Color ButtonSelectedGradientBegin { get { return Hover; } }
            public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
            public override Color ButtonSelectedGradientEnd { get { return Hover; } }
            public override Color ButtonPressedGradientBegin { get { return Pressed; } }
            public override Color ButtonPressedGradientMiddle { get { return Pressed; } }
            public override Color ButtonPressedGradientEnd { get { return Pressed; } }
            public override Color ButtonCheckedGradientBegin { get { return Pressed; } }
            public override Color ButtonCheckedGradientMiddle { get { return Pressed; } }
            public override Color ButtonCheckedGradientEnd { get { return Pressed; } }
            public override Color ButtonCheckedHighlight { get { return Pressed; } }
            public override Color ButtonSelectedBorder { get { return Border; } }
            public override Color CheckBackground { get { return Pressed; } }
            public override Color CheckSelectedBackground { get { return Pressed; } }
            public override Color CheckPressedBackground { get { return Pressed; } }
            public override Color ToolStripBorder { get { return Color.FromArgb(230, 230, 235); } }
            public override Color ToolStripGradientBegin { get { return Color.White; } }
            public override Color ToolStripGradientMiddle { get { return Color.White; } }
            public override Color ToolStripGradientEnd { get { return Color.White; } }
            public override Color SeparatorDark { get { return Color.FromArgb(224, 224, 228); } }
            public override Color SeparatorLight { get { return Color.White; } }
        }

        private void MyPluginControl_Load(object sender, EventArgs e)
        {
            if (!SettingsManager.Instance.TryLoad(GetType(), out mySettings))
            {
                mySettings = new Settings();
                LogWarning("Settings not found => a new settings file has been created!");
            }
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

            var token = _tokenStore.GetValidToken(tenantId);
            if (string.IsNullOrEmpty(token))
            {
                using (var capture = new TokenCaptureForm(environmentId, tenantId))
                {
                    capture.ShowDialog(this);
                    token = capture.CapturedToken;
                }
                if (string.IsNullOrEmpty(token))
                {
                    return; // window was closed before a token could be captured
                }
                _tokenStore.Save(token);
            }

            StopStreaming();

            // Everything runs in the background (no blocking spinner): the grid stays visible and
            // fills as metadata, sizes, and counts arrive.
            _index = null;
            _rows = new List<TableStorageRow>();
            RenderRows();
            SetLoading(true);
            lblTotals.Text = "Loading…";

            StartStreaming(token, tenantId, environmentId);
        }

        private void UiInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch { /* control closing */ }
        }

        private void StartStreaming(string token, Guid tenantId, string environmentId)
        {
            var service = Service;

            _pageQueue = new ConcurrentQueue<List<LicensingResource>>();
            _countApplyQueue = new ConcurrentQueue<KeyValuePair<string, long>>();
            _liveResourceQueue = new ConcurrentQueue<KeyValuePair<string, long>>();
            _countMap = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _rowsByLogical = new Dictionary<string, List<TableStorageRow>>(StringComparer.OrdinalIgnoreCase);
            _sizesDone = _snapshotDone = _liveStarted = _liveDone = _metaDone = false;
            _authFailed = false;
            _sizeError = _countError = null;
            _countedTotal = 0;
            _environmentId = environmentId;
            _growthApplied = false;
            if (_growthPicker != null)
            {
                _populatingGrowthPicker = true;
                _growthPicker.SelectedIndex = 0;
                _growthPicker.Enabled = false;
                _populatingGrowthPicker = false;
            }
            _capacity = null;
            lock (_resourceLock)
            {
                _fileResources = new List<LicensingResource>();
                _logResources = new List<LicensingResource>();
            }
            _fileRowsCache = new List<TableStorageRow>();
            _logRowsCache = new List<TableStorageRow>();
            _fileDirty = _logDirty = _fileDone = _logDone = false;

            // Tenant entitlement (best effort) plus File / Log category sizes, all in parallel.
            Task.Run(() =>
            {
                var capacity = _licensingClient.TryGetTenantCapacity(token, tenantId);
                if (capacity != null) UiInvoke(() => { _capacity = capacity; UpdateTotals(); });
            });
            FetchCategoryInBackground("File", token, tenantId, environmentId,
                _fileResources, () => _fileDirty = true, () => _fileDone = true);
            FetchCategoryInBackground("Log", token, tenantId, environmentId,
                _logResources, () => _logDirty = true, () => _logDone = true);

            // Sizes fetch runs immediately, in parallel with metadata + counts (different service).
            // Pages queue up and drain into the grid as soon as metadata resolves.
            Task.Run(() =>
            {
                try
                {
                    _licensingClient.GetDatabaseResources(token, tenantId, environmentId,
                        page => { var q = _pageQueue; if (q != null) q.Enqueue(page); });
                }
                catch (UnauthorizedAccessException uex) { _sizeError = uex.Message; _authFailed = true; }
                catch (Exception ex) { _sizeError = ex.Message; LogError("Size fetch failed: " + ex); }
                finally { _sizesDone = true; }
            });

            // Metadata, then streamed record counts (each batch creates/updates entity rows).
            Task.Run(() =>
            {
                EntityIndex index = null;
                try { index = _recordCountService.LoadEntityIndex(service); }
                catch (Exception metaEx) { LogWarning("Entity metadata load failed: " + metaEx.Message); }
                _index = index;
                _metaDone = true; // volatile write publishes _index to the UI thread

                if (index != null)
                {
                    try
                    {
                        _recordCountService.SnapshotCounts(service, index.CountableNames, batch =>
                        {
                            var q = _countApplyQueue;
                            foreach (var kv in batch)
                            {
                                if (_countMap != null) _countMap[kv.Key] = kv.Value;
                                if (q != null) q.Enqueue(kv);
                            }
                        });
                    }
                    catch (Exception ex) { _countError = ex.Message; LogError("Count failed: " + ex); }
                }
                _snapshotDone = true;
            });

            _drainTimer = new Timer { Interval = 150 };
            _drainTimer.Tick += StreamTick;
            _drainTimer.Start();
        }

        private void FetchCategoryInBackground(string category, string token, Guid tenantId, string environmentId,
            List<LicensingResource> target, Action markDirty, Action markDone)
        {
            Task.Run(() =>
            {
                try
                {
                    _licensingClient.GetResources(category, token, tenantId, environmentId, page =>
                    {
                        lock (_resourceLock) target.AddRange(page);
                        markDirty();
                    });
                }
                catch (Exception ex) { LogWarning(category + " capacity fetch failed: " + ex.Message); }
                finally { markDone(); }
            });
        }

        /// <summary>Builds display rows for a File / Log resource list (sizes only — no counts).</summary>
        private List<TableStorageRow> BuildCategoryRows(List<LicensingResource> source)
        {
            List<LicensingResource> copy;
            lock (_resourceLock) copy = source.ToList();

            var identities = _recordCountService.ResolveIdentities(copy.Select(r => r.ResourceId), _index);
            var rows = new List<TableStorageRow>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in copy)
            {
                var rk = resource.ResourceId.ToLowerInvariant();
                if (!seen.Add(rk)) continue;
                TableIdentity id;
                identities.TryGetValue(rk, out id);
                rows.Add(new TableStorageRow
                {
                    TableName = resource.ResourceId,
                    LogicalName = id != null ? id.Logical : null,
                    DisplayName = id != null ? id.Display : null,
                    IsCustom = id != null ? id.IsCustom : null,
                    ConsumedBytes = resource.ConsumedBytes
                });
            }
            return rows;
        }

        private void StopStreaming()
        {
            if (_drainTimer != null)
            {
                _drainTimer.Stop();
                _drainTimer.Dispose();
                _drainTimer = null;
            }
            _pageQueue = null;
            _countApplyQueue = null;
            _liveResourceQueue = null;
            _sizesDone = _snapshotDone = _liveDone = _metaDone = _fileDone = _logDone = true;
            SetLoading(false);
        }

        private void StreamTick(object sender, EventArgs e)
        {
            gridTables.CellValueChanged -= gridTables_CellValueChanged;
            try
            {
                // 1. Record counts first — each creates/updates an entity row.
                KeyValuePair<string, long> kv;
                var countQueue = _countApplyQueue;
                while (countQueue != null && countQueue.TryDequeue(out kv)) UpsertCount(kv.Key, kv.Value);

                // 2. Sizes stream in and fill each row's Consumed value (adding non-entity rows).
                //    Held until metadata resolves so resource ids map to the same row keys as counts.
                if (_metaDone)
                {
                    var pageQueue = _pageQueue;
                    List<LicensingResource> page;
                    while (pageQueue != null && pageQueue.TryDequeue(out page)) UpsertSizes(page);
                }

                // 3. After counts + sizes, fill the few size-bearing tables the snapshot missed.
                if (_metaDone && _sizesDone && _snapshotDone && !_liveStarted) StartLiveFallback();

                // 4. Live-count results.
                var liveResource = _liveResourceQueue;
                while (liveResource != null && liveResource.TryDequeue(out kv)) UpsertResourceCount(kv.Key, kv.Value);
            }
            finally
            {
                gridTables.CellValueChanged += gridTables_CellValueChanged;
            }

            // 5. File / Log category rows (rebuilt when fresh pages arrived). Kept outside the
            // detach/attach guard above — RenderRows manages that subscription itself.
            if (_metaDone)
            {
                if (_fileDirty)
                {
                    _fileDirty = false;
                    _fileRowsCache = BuildCategoryRows(_fileResources);
                    if (_category == StorageCategory.File) RenderRows();
                }
                if (_logDirty)
                {
                    _logDirty = false;
                    _logRowsCache = BuildCategoryRows(_logResources);
                    if (_category == StorageCategory.Log) RenderRows();
                }
            }

            // 6. Completion.
            bool countsDrained = _snapshotDone && _liveDone && (_countApplyQueue == null || _countApplyQueue.IsEmpty);
            bool sizesDrained = _metaDone && _sizesDone && (_pageQueue == null || _pageQueue.IsEmpty);
            bool liveResDrained = _liveResourceQueue == null || _liveResourceQueue.IsEmpty;
            bool extrasDone = _fileDone && _logDone && !_fileDirty && !_logDirty;
            if (countsDrained && sizesDrained && liveResDrained && extrasDone)
            {
                if (_drainTimer != null) { _drainTimer.Stop(); _drainTimer.Dispose(); _drainTimer = null; }
                SetLoading(false);
                if (!_growthApplied)
                {
                    _growthApplied = true;
                    try
                    {
                        if (!string.IsNullOrEmpty(_environmentId) && _rows.Count > 0)
                        {
                            ApplyMeasuredGrowth(_snapshotStore.GetLatest(_environmentId, TimeSpan.FromHours(6)));
                            SaveSnapshot();
                            PopulateGrowthPicker();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarning("Snapshot compare/save failed: " + ex.Message);
                    }
                }
                UpdateTotals();
                if (_authFailed)
                {
                    _tokenStore.Clear();
                    MessageBox.Show(
                        (_sizeError ?? "The licensing token was rejected.") +
                        "\n\nClick Load Data again to sign in and get a fresh token.",
                        "Token rejected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    var problem = _sizeError ?? _countError;
                    if (!string.IsNullOrEmpty(problem))
                    {
                        MessageBox.Show(
                            "Loaded with some issues:\n\n" + problem,
                            "Partial load", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            }
            else
            {
                var stage = !_metaDone ? "loading metadata"
                    : !_snapshotDone && !_sizesDone ? "counting records & loading sizes"
                    : !_snapshotDone ? "counting records"
                    : !_sizesDone ? "loading sizes"
                    : "finishing up";
                lblTotals.Text = string.Format("{0}…  {1} tables, {2} counted",
                    char.ToUpper(stage[0]) + stage.Substring(1),
                    _rows.Count.ToString("N0"),
                    _countedTotal.ToString("N0"));
            }
        }

        /// <summary>Recomputes the measured "Growth / month" values for every row against the
        /// given baseline snapshot. A null or too-recent baseline clears the values.</summary>
        private void ApplyMeasuredGrowth(StorageSnapshot baseline)
        {
            _baselineUtc = null;
            var prevByKey = new Dictionary<string, TableSnapshotRow>(StringComparer.OrdinalIgnoreCase);
            double days = 0;
            if (baseline != null && baseline.Rows != null)
            {
                days = (DateTime.UtcNow - baseline.TakenUtc).TotalDays;
                if (days > 0.2)
                {
                    foreach (var prev in baseline.Rows) prevByKey[prev.Key] = prev;
                    _baselineUtc = baseline.TakenUtc;
                }
            }

            const double DaysPerMonth = 30.4375;
            foreach (var row in _rows)
            {
                TableSnapshotRow prev;
                if (prevByKey.TryGetValue(RowKey(row), out prev))
                {
                    row.MonthlyGrowthBytes = (row.ConsumedBytes - prev.Bytes) / days * DaysPerMonth;
                    row.MonthlyGrowthRecords = row.RecordCount.HasValue && prev.Records.HasValue
                        ? (row.RecordCount.Value - prev.Records.Value) / days * DaysPerMonth
                        : (double?)null;
                }
                else
                {
                    row.MonthlyGrowthBytes = null;
                    row.MonthlyGrowthRecords = null;
                }
                UpdateGridCells(row);
            }
        }

        /// <summary>Stores the current load as the newest snapshot for this environment.</summary>
        private void SaveSnapshot()
        {
            _snapshotStore.Append(_environmentId, new StorageSnapshot
            {
                TakenUtc = DateTime.UtcNow,
                Rows = _rows.Select(r => new TableSnapshotRow
                {
                    Key = RowKey(r),
                    Records = r.RecordCount,
                    Bytes = r.ConsumedBytes
                }).ToList()
            });
        }

        /// <summary>Fills the "Growth since:" dropdown with usable snapshot dates
        /// (at least 6 hours old, newest first) and resets it to Auto.</summary>
        private void PopulateGrowthPicker()
        {
            _populatingGrowthPicker = true;
            try
            {
                _usableSnapshots = _snapshotStore.ListUsable(_environmentId, TimeSpan.FromHours(6));
                _growthPicker.Items.Clear();
                _growthPicker.Items.Add("Auto (latest usable)");
                foreach (var snap in _usableSnapshots)
                {
                    _growthPicker.Items.Add(snap.TakenUtc.ToLocalTime().ToString("g"));
                }
                _growthPicker.SelectedIndex = 0;
                _growthPicker.Enabled = _usableSnapshots.Count > 0;
            }
            finally
            {
                _populatingGrowthPicker = false;
            }
        }

        private void OnGrowthBaselineChanged()
        {
            if (_populatingGrowthPicker || !_growthApplied) return;
            var idx = _growthPicker.SelectedIndex;
            var baseline = idx <= 0
                ? _snapshotStore.GetLatest(_environmentId, TimeSpan.FromHours(6))
                : (idx - 1 < _usableSnapshots.Count ? _usableSnapshots[idx - 1] : null);
            try
            {
                ApplyMeasuredGrowth(baseline);
            }
            catch (Exception ex)
            {
                LogWarning("Growth recompute failed: " + ex.Message);
            }
        }

        /// <summary>Tints the table cell and attaches cleanup guidance when a well-known
        /// reclaimable table is consuming significant storage.</summary>
        private void ApplyCleanupHint(DataGridViewRow gridRow, TableStorageRow row)
        {
            string advice = null;
            var key = row.LogicalName ?? row.TableName;
            if (key != null && !CleanupAdvice.TryGetValue(key, out advice)
                && key.EndsWith("Base", StringComparison.OrdinalIgnoreCase) && key.Length > 4)
            {
                CleanupAdvice.TryGetValue(key.Substring(0, key.Length - 4), out advice);
            }

            var cell = gridRow.Cells[ColTable];
            if (advice != null && row.ConsumedBytes >= CleanupThresholdBytes)
            {
                cell.Style.BackColor = Color.FromArgb(255, 247, 224);
                cell.Style.SelectionBackColor = Color.FromArgb(250, 236, 200);
                cell.ToolTipText = "Cleanup candidate: " + advice;
            }
            else if (cell.ToolTipText.Length > 0)
            {
                cell.Style.BackColor = Color.Empty;
                cell.Style.SelectionBackColor = Color.Empty;
                cell.ToolTipText = "";
            }
        }

        private static string FormatGrowth(double? monthlyBytes)
        {
            if (!monthlyBytes.HasValue) return "";
            var v = monthlyBytes.Value;
            return (v >= 0 ? "+" : "-") + StorageMath.FormatSize(Math.Abs(v));
        }

        private void StartLiveFallback()
        {
            _liveStarted = true;
            var service = Service;

            if (_index == null)
            {
                // No metadata: count each table resource individually.
                var resourceIds = _rows.Select(r => r.TableName).ToList();
                Task.Run(() =>
                {
                    try
                    {
                        _recordCountService.LiveCountsForResources(service, resourceIds,
                            (key, count) => { var q = _liveResourceQueue; if (q != null) q.Enqueue(new KeyValuePair<string, long>(key, count)); });
                    }
                    catch (Exception ex) { if (_countError == null) _countError = ex.Message; }
                    finally { _liveDone = true; }
                });
                return;
            }

            var missing = _rowsByLogical.Keys
                .Where(l => _countMap == null || !_countMap.ContainsKey(l))
                .ToList();
            if (missing.Count == 0) { _liveDone = true; return; }

            Task.Run(() =>
            {
                try
                {
                    _recordCountService.LiveCounts(service, missing, (logical, count) =>
                    {
                        if (_countMap != null) _countMap[logical] = count;
                        var q = _countApplyQueue;
                        if (q != null) q.Enqueue(new KeyValuePair<string, long>(logical, count));
                    });
                }
                catch (Exception ex) { if (_countError == null) _countError = ex.Message; }
                finally { _liveDone = true; }
            });
        }

        private static string RowKey(TableStorageRow row)
        {
            return row.LogicalName != null
                ? "L:" + row.LogicalName.ToLowerInvariant()
                : "R:" + (row.TableName ?? "").ToLowerInvariant();
        }

        private TableStorageRow GetOrCreateRow(string key, string logical, string display, bool? isCustom, string physicalName)
        {
            TableStorageRow row;
            if (_modelByKey.TryGetValue(key, out row))
            {
                if (physicalName != null) row.TableName = physicalName;
                return row;
            }

            row = new TableStorageRow
            {
                TableName = physicalName ?? logical,
                LogicalName = logical,
                DisplayName = display,
                IsCustom = isCustom,
                ConsumedBytes = 0,
                RecordCount = null
            };
            _modelByKey[key] = row;
            _rows.Add(row);
            if (logical != null)
            {
                List<TableStorageRow> list;
                if (!_rowsByLogical.TryGetValue(logical, out list))
                {
                    list = new List<TableStorageRow>();
                    _rowsByLogical[logical] = list;
                }
                list.Add(row);
            }
            if (_category == StorageCategory.Database && PassesFilter(row))
            {
                // Keep the visible-row list in sync while streaming — RenderRows only rebuilds
                // it on filter/category changes, and export/totals read from it.
                _visibleRows.Add(row);
                AddGridRow(key, row);
            }
            return row;
        }

        private void UpsertCount(string logical, long count)
        {
            if (_index == null) return;
            string display;
            _index.DisplayByLogical.TryGetValue(logical, out display);
            bool custom;
            var hasCustom = _index.IsCustomByLogical.TryGetValue(logical, out custom);
            var row = GetOrCreateRow("L:" + logical.ToLowerInvariant(), logical, display, hasCustom ? (bool?)custom : null, null);
            SetCount(row, count);
        }

        private void UpsertResourceCount(string resourceKey, long count)
        {
            TableStorageRow row;
            if (_modelByKey.TryGetValue("R:" + resourceKey, out row)) SetCount(row, count);
        }

        private void UpsertSizes(List<LicensingResource> page)
        {
            var identities = _recordCountService.ResolveIdentities(page.Select(r => r.ResourceId), _index);
            foreach (var resource in page)
            {
                var rk = resource.ResourceId.ToLowerInvariant();
                TableIdentity id;
                identities.TryGetValue(rk, out id);
                var logical = id != null ? id.Logical : null;
                var key = logical != null ? "L:" + logical.ToLowerInvariant() : "R:" + rk;

                var row = GetOrCreateRow(key, logical, id != null ? id.Display : null,
                    id != null ? id.IsCustom : null, resource.ResourceId);
                SetSize(row, resource.ConsumedBytes);
            }
            UpdateTotals();
        }

        private void AddGridRow(string key, TableStorageRow row)
        {
            var index = gridTables.Rows.Add(
                row.Label,
                row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "",
                StorageMath.FormatSize(row.ConsumedBytes),
                StorageMath.FormatSize(row.BytesPerRecord),
                FormatGrowth(row.MonthlyGrowthBytes),
                row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString("N0") : "",
                StorageMath.FormatSize(row.PredictedBytes));
            gridTables.Rows[index].Tag = row;
            _gridRowByKey[key] = gridTables.Rows[index];
            ApplyCleanupHint(gridTables.Rows[index], row);

            // The first added row is auto-selected before its Tag is set, so the
            // SelectionChanged handler saw no model — re-evaluate now.
            UpdatePredictButton();
        }

        private void SetCount(TableStorageRow row, long count)
        {
            if (!row.RecordCount.HasValue) _countedTotal++;
            row.RecordCount = count;
            UpdateGridCells(row);
        }

        private void SetSize(TableStorageRow row, double bytes)
        {
            row.ConsumedBytes = bytes;
            UpdateGridCells(row);
        }

        private void UpdateGridCells(TableStorageRow row)
        {
            if (_category != StorageCategory.Database) return; // grid is showing another category
            DataGridViewRow gridRow;
            if (!_gridRowByKey.TryGetValue(RowKey(row), out gridRow)) return;
            gridRow.Cells[ColRecords].Value = row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "";
            gridRow.Cells[ColConsumed].Value = StorageMath.FormatSize(row.ConsumedBytes);
            gridRow.Cells[ColBytesPerRecord].Value = StorageMath.FormatSize(row.BytesPerRecord);
            gridRow.Cells[ColGrowth].Value = FormatGrowth(row.MonthlyGrowthBytes);
            gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
            ApplyCleanupHint(gridRow, row);
        }

        private bool PassesFilter(TableStorageRow r)
        {
            var filter = (_filterText ?? "").Trim();
            if (!string.IsNullOrEmpty(filter) && !Matches(r, filter)) return false;
            if (_btnZeroRecords != null && _btnZeroRecords.Checked && r.RecordCount != 0) return false;
            if (_btnNonZeroRecords != null && _btnNonZeroRecords.Checked && !(r.RecordCount.HasValue && r.RecordCount.Value != 0)) return false;
            if (_btnZeroSize != null && _btnZeroSize.Checked && r.ConsumedBytes != 0) return false;
            if (_btnNonZeroSize != null && _btnNonZeroSize.Checked && r.ConsumedBytes == 0) return false;
            if (_btnCustom != null && _btnCustom.Checked && r.IsCustom != true) return false;
            if (_btnOob != null && _btnOob.Checked && r.IsCustom != false) return false;
            return true;
        }

        private void RenderRows()
        {
            var filter = (_filterText ?? "").Trim();
            IEnumerable<TableStorageRow> query = ActiveRows();

            if (!string.IsNullOrEmpty(filter))
            {
                query = query.Where(r => Matches(r, filter));
            }
            if (_btnZeroRecords != null && _btnZeroRecords.Checked)
            {
                query = query.Where(r => r.RecordCount == 0);
            }
            if (_btnNonZeroRecords != null && _btnNonZeroRecords.Checked)
            {
                query = query.Where(r => r.RecordCount.HasValue && r.RecordCount.Value != 0);
            }
            if (_btnZeroSize != null && _btnZeroSize.Checked)
            {
                query = query.Where(r => r.ConsumedBytes == 0);
            }
            if (_btnNonZeroSize != null && _btnNonZeroSize.Checked)
            {
                query = query.Where(r => r.ConsumedBytes != 0);
            }
            if (_btnCustom != null && _btnCustom.Checked)
            {
                query = query.Where(r => r.IsCustom == true);
            }
            if (_btnOob != null && _btnOob.Checked)
            {
                query = query.Where(r => r.IsCustom == false);
            }

            _visibleRows = query.ToList();

            _modelByKey = new Dictionary<string, TableStorageRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _rows) _modelByKey[RowKey(row)] = row;
            _gridRowByKey = new Dictionary<string, DataGridViewRow>(StringComparer.OrdinalIgnoreCase);

            gridTables.CellValueChanged -= gridTables_CellValueChanged;
            _hoverRow = -1;
            gridTables.Rows.Clear();
            foreach (var row in _visibleRows)
            {
                AddGridRow(RowKey(row), row);
            }
            gridTables.CellValueChanged += gridTables_CellValueChanged;
            UpdateTotals();
        }

        private static bool Matches(TableStorageRow r, string filter)
        {
            return (r.Label != null && r.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                || (r.TableName != null && r.TableName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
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
                case ColGrowth: e.SortResult = CompareNullableDouble(a.MonthlyGrowthBytes, b.MonthlyGrowthBytes); break;
                case ColProjected: e.SortResult = CompareNullableLong(a.ProjectedRecords, b.ProjectedRecords); break;
                case ColPredicted: e.SortResult = CompareNullableDouble(a.PredictedBytes, b.PredictedBytes); break;
                default:
                    e.SortResult = string.Compare(
                        Convert.ToString(a.Label), Convert.ToString(b.Label),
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

        /// <summary>Parses a record count the way it is displayed: honoring the current culture's
        /// group separator (e.g. "123.456" in sl-SI, "123,456" in en-US), with a raw fallback.</summary>
        private static bool TryParseRecords(string text, out long value)
        {
            text = (text ?? "").Trim();
            if (long.TryParse(text, NumberStyles.Integer | NumberStyles.AllowThousands,
                CultureInfo.CurrentCulture, out value))
            {
                return true;
            }
            var cleaned = text
                .Replace(",", "").Replace(".", "")
                .Replace(" ", "").Replace(" ", "");
            return long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private void gridTables_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (e.ColumnIndex != ColProjected) return;
            var text = Convert.ToString(e.FormattedValue).Trim();
            if (text.Length == 0) return;
            long value;
            if (!TryParseRecords(text, out value) || value < 0)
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

            var text = Convert.ToString(gridRow.Cells[ColProjected].Value ?? "").Trim();
            long value;
            row.ProjectedRecords = TryParseRecords(text, out value) && value >= 0 ? (long?)value : null;

            gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
            UpdateTotals();
        }

        private void UpdateTotals()
        {
            var all = ActiveRows();
            double currentTotal = _visibleRows.Sum(r => r.ConsumedBytes);
            double predictedTotal = _visibleRows.Sum(r => r.PredictedBytes ?? r.ConsumedBytes);
            double delta = predictedTotal - currentTotal;

            var scope = _visibleRows.Count == all.Count
                ? string.Format("{0} tables", all.Count)
                : string.Format("{0} of {1} tables", _visibleRows.Count, all.Count);

            lblTotals.Text = string.Format("{0}   |   Current: {1}   |   Predicted: {2}   |   Delta: {3}{4}{5}",
                scope,
                StorageMath.FormatSize(currentTotal),
                StorageMath.FormatSize(predictedTotal),
                delta >= 0 ? "+" : "-",
                StorageMath.FormatSize(Math.Abs(delta)),
                EntitlementText());
        }

        /// <summary>Entitlement usage for the active category, plus a depletion estimate for
        /// Database when snapshot history gives a measured monthly growth.</summary>
        private string EntitlementText()
        {
            if (_capacity == null) return "";
            CapacityEntitlement cap = null;
            foreach (var entry in _capacity)
            {
                if (entry.Category != null &&
                    entry.Category.IndexOf(_category.ToString(), StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    cap = entry;
                    break;
                }
            }
            if (cap == null || cap.TotalBytes <= 0) return "";

            var used = cap.ConsumedBytes > 0 ? cap.ConsumedBytes : ActiveRows().Sum(r => r.ConsumedBytes);
            var text = string.Format("   |   Tenant {0}: {1} of {2} ({3:P0})",
                _category, StorageMath.FormatSize(used), StorageMath.FormatSize(cap.TotalBytes),
                used / cap.TotalBytes);

            if (_category == StorageCategory.Database)
            {
                double monthlyGrowth = _rows.Sum(r => r.MonthlyGrowthBytes ?? 0d);
                if (monthlyGrowth > 1024 && used < cap.TotalBytes)
                {
                    var monthsLeft = (cap.TotalBytes - used) / monthlyGrowth;
                    if (monthsLeft < 240)
                    {
                        text += string.Format("   |   full ≈ {0:MMM yyyy}",
                            DateTime.Now.AddDays(monthsLeft * 30.4375));
                    }
                }
            }
            return text;
        }

        private void tsbExport_Click(object sender, EventArgs e)
        {
            if (_visibleRows.Count == 0)
            {
                MessageBox.Show("Nothing to export. Load data first (or clear the filter).", "Export",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool onlyPredicted;
            using (var options = new ExportOptionsForm())
            {
                if (options.ShowDialog(this) != DialogResult.OK) return;
                onlyPredicted = options.OnlyPredicted;
            }

            var rows = onlyPredicted
                ? _visibleRows.Where(r => r.ProjectedRecords.HasValue || r.PredictedBytes.HasValue).ToList()
                : _visibleRows;
            if (rows.Count == 0)
            {
                MessageBox.Show("No tables have a prediction yet — apply a projection first.", "Export",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var dialog = new SaveFileDialog
            {
                Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv",
                FileName = "dataverse-storage-prediction.xlsx"
            })
            {
                if (dialog.ShowDialog() != DialogResult.OK) return;

                var asCsv = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
                if (asCsv) WriteCsv(dialog.FileName, rows);
                else ExcelExporter.Write(dialog.FileName, rows);

                MessageBox.Show("Exported " + rows.Count.ToString("N0") + " tables to " + dialog.FileName,
                    "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static void WriteCsv(string path, List<TableStorageRow> rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine("DisplayName,LogicalName,PhysicalName,Records,ConsumedBytes,BytesPerRecord,MonthlyGrowthBytes,ProjectedRecords,PredictedBytes");
            foreach (var row in rows)
            {
                sb.AppendLine(string.Join(",",
                    Csv(row.DisplayName),
                    Csv(row.LogicalName),
                    Csv(row.TableName),
                    row.RecordCount.HasValue ? row.RecordCount.Value.ToString(CultureInfo.InvariantCulture) : "",
                    row.ConsumedBytes.ToString("F0", CultureInfo.InvariantCulture),
                    row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("F2", CultureInfo.InvariantCulture) : "",
                    row.MonthlyGrowthBytes.HasValue ? row.MonthlyGrowthBytes.Value.ToString("F0", CultureInfo.InvariantCulture) : "",
                    row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString(CultureInfo.InvariantCulture) : "",
                    row.PredictedBytes.HasValue ? row.PredictedBytes.Value.ToString("F0", CultureInfo.InvariantCulture) : ""));
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private static string Csv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.IndexOf(',') >= 0 || value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0)
            {
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            }
            return value;
        }

        private void MyPluginControl_OnCloseTool(object sender, EventArgs e)
        {
            StopStreaming();
            if (_tipTimer != null) { _tipTimer.Dispose(); _tipTimer = null; }
            if (_tip != null) { _tip.Dispose(); _tip = null; }
            SettingsManager.Instance.Save(GetType(), mySettings);
        }

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);
            if (_growthPicker != null)
            {
                _populatingGrowthPicker = true;
                _usableSnapshots.Clear();
                _growthPicker.Items.Clear();
                _growthPicker.Items.Add("Auto (latest usable)");
                _growthPicker.SelectedIndex = 0;
                _growthPicker.Enabled = false;
                _populatingGrowthPicker = false;
            }
            if (mySettings != null && detail != null)
            {
                mySettings.LastUsedOrganizationWebappUrl = detail.WebApplicationUrl;
                LogInfo("Connection has changed to: {0}", detail.WebApplicationUrl);
            }
        }
    }
}
