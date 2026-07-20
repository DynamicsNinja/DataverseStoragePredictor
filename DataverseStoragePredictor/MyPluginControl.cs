using McTools.Xrm.Connection;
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
        private volatile bool _sizesDone, _snapshotDone, _liveStarted, _liveDone;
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
        private bool _suppressToggle;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;

        private const int ColTable = 0;
        private const int ColRecords = 1;
        private const int ColConsumed = 2;
        private const int ColBytesPerRecord = 3;
        private const int ColProjected = 4;
        private const int ColPredicted = 5;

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
            gridTables.Columns.Add(NewTextColumn("Bytes / record", 120, true, true));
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
            gridTables.MultiSelect = false;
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

            // Toolbar
            toolStripMenu.Renderer = new ToolStripProfessionalRenderer(new ModernColors()) { RoundedEdges = false };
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
            tsbExport.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            tsbExport.Image = PngIcon("icon_export.png");
            tsbExport.Text = "Export CSV";
            tsbClose.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            tsbClose.Image = PngIcon("icon_close.png");
            tsbClose.Text = "Close";
            tsbClose.Alignment = ToolStripItemAlignment.Right;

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
            _btnZeroRecords = NewToggle("Count 0", "Show only tables with 0 records", OnExclusiveToggle);
            _btnNonZeroRecords = NewToggle("Count >0", "Show only tables with records", OnExclusiveToggle);
            _btnZeroSize = NewToggle("Size 0", "Show only tables using 0 storage", OnExclusiveToggle);
            _btnNonZeroSize = NewToggle("Size >0", "Show only tables using storage", OnExclusiveToggle);
            _btnCustom = NewToggle("Custom", "Show only custom tables", OnExclusiveToggle);
            _btnOob = NewToggle("OOB", "Show only out-of-box (standard) tables", OnExclusiveToggle);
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
        }

        private void SetLoading(bool loading)
        {
            if (_progressBar != null) _progressBar.Visible = loading;
        }

        private static ToolStripButton NewToggle(string text, string tooltip, EventHandler onChanged)
        {
            var button = new ToolStripButton(text)
            {
                CheckOnClick = true,
                DisplayStyle = ToolStripItemDisplayStyle.Text,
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

            var token = _tokenStore.GetValidToken();
            if (string.IsNullOrEmpty(token))
            {
                using (var capture = new TokenCaptureForm(environmentId))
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
            lblTotals.Text = "Loading metadata…";

            var service = Service;
            Task.Run(() =>
            {
                EntityIndex index = null;
                try { index = _recordCountService.LoadEntityIndex(service); }
                catch (Exception metaEx) { LogWarning("Entity metadata load failed: " + metaEx.Message); }
                var loaded = index;
                UiInvoke(() =>
                {
                    _index = loaded;
                    StartStreaming(token, tenantId, environmentId);
                });
            });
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
            var index = _index;

            _pageQueue = new ConcurrentQueue<List<LicensingResource>>();
            _countApplyQueue = new ConcurrentQueue<KeyValuePair<string, long>>();
            _liveResourceQueue = new ConcurrentQueue<KeyValuePair<string, long>>();
            _countMap = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _rowsByLogical = new Dictionary<string, List<TableStorageRow>>(StringComparer.OrdinalIgnoreCase);
            _sizesDone = _snapshotDone = _liveStarted = _liveDone = false;
            _authFailed = false;
            _sizeError = _countError = null;
            _countedTotal = 0;

            lblTotals.Text = "Loading…";

            // Record counts first (streamed, creating entity rows), then sizes (streamed into rows).
            Task.Run(() =>
            {
                if (index != null)
                {
                    try
                    {
                        _recordCountService.SnapshotCounts(service, index.ValidNames, batch =>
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

                try
                {
                    _licensingClient.GetDatabaseResources(token, tenantId, environmentId,
                        page => { var q = _pageQueue; if (q != null) q.Enqueue(page); });
                }
                catch (UnauthorizedAccessException uex) { _sizeError = uex.Message; _authFailed = true; }
                catch (Exception ex) { _sizeError = ex.Message; LogError("Size fetch failed: " + ex); }
                finally { _sizesDone = true; }
            });

            _drainTimer = new Timer { Interval = 150 };
            _drainTimer.Tick += StreamTick;
            _drainTimer.Start();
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
            _sizesDone = _snapshotDone = _liveDone = true;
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
                var pageQueue = _pageQueue;
                List<LicensingResource> page;
                while (pageQueue != null && pageQueue.TryDequeue(out page)) UpsertSizes(page);

                // 3. After counts + sizes, fill the few size-bearing tables the snapshot missed.
                if (_sizesDone && _snapshotDone && !_liveStarted) StartLiveFallback();

                // 4. Live-count results.
                var liveResource = _liveResourceQueue;
                while (liveResource != null && liveResource.TryDequeue(out kv)) UpsertResourceCount(kv.Key, kv.Value);
            }
            finally
            {
                gridTables.CellValueChanged += gridTables_CellValueChanged;
            }

            // 5. Completion.
            bool countsDrained = _snapshotDone && _liveDone && (_countApplyQueue == null || _countApplyQueue.IsEmpty);
            bool sizesDrained = _sizesDone && (_pageQueue == null || _pageQueue.IsEmpty);
            bool liveResDrained = _liveResourceQueue == null || _liveResourceQueue.IsEmpty;
            if (countsDrained && sizesDrained && liveResDrained)
            {
                if (_drainTimer != null) { _drainTimer.Stop(); _drainTimer.Dispose(); _drainTimer = null; }
                SetLoading(false);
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
                var stage = !_snapshotDone ? "counting records" : (!_sizesDone ? "loading sizes" : "finishing up");
                lblTotals.Text = string.Format("{0}…  {1} tables, {2} counted",
                    char.ToUpper(stage[0]) + stage.Substring(1),
                    _rows.Count.ToString("N0"),
                    _countedTotal.ToString("N0"));
            }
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
            if (PassesFilter(row)) AddGridRow(key, row);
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
                row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("N0") : "",
                row.ProjectedRecords.HasValue ? row.ProjectedRecords.Value.ToString("N0") : "",
                StorageMath.FormatSize(row.PredictedBytes));
            gridTables.Rows[index].Tag = row;
            _gridRowByKey[key] = gridTables.Rows[index];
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
            DataGridViewRow gridRow;
            if (!_gridRowByKey.TryGetValue(RowKey(row), out gridRow)) return;
            gridRow.Cells[ColRecords].Value = row.RecordCount.HasValue ? row.RecordCount.Value.ToString("N0") : "";
            gridRow.Cells[ColConsumed].Value = StorageMath.FormatSize(row.ConsumedBytes);
            gridRow.Cells[ColBytesPerRecord].Value = row.BytesPerRecord.HasValue ? row.BytesPerRecord.Value.ToString("N0") : "";
            gridRow.Cells[ColPredicted].Value = StorageMath.FormatSize(row.PredictedBytes);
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
            IEnumerable<TableStorageRow> query = _rows;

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
            double currentTotal = _visibleRows.Sum(r => r.ConsumedBytes);
            double predictedTotal = _visibleRows.Sum(r => r.PredictedBytes ?? r.ConsumedBytes);
            double delta = predictedTotal - currentTotal;

            var scope = _visibleRows.Count == _rows.Count
                ? string.Format("{0} tables", _rows.Count)
                : string.Format("{0} of {1} tables", _visibleRows.Count, _rows.Count);

            lblTotals.Text = string.Format("{0}   |   Current: {1}   |   Predicted: {2}   |   Delta: {3}{4}",
                scope,
                StorageMath.FormatSize(currentTotal),
                StorageMath.FormatSize(predictedTotal),
                delta >= 0 ? "+" : "-",
                StorageMath.FormatSize(Math.Abs(delta)));
        }

        private void tsbExport_Click(object sender, EventArgs e)
        {
            if (_visibleRows.Count == 0)
            {
                MessageBox.Show("Nothing to export. Load data first (or clear the filter).", "Export CSV",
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
                sb.AppendLine("DisplayName,LogicalName,PhysicalName,Records,ConsumedBytes,BytesPerRecord,ProjectedRecords,PredictedBytes");
                foreach (var row in _visibleRows)
                {
                    sb.AppendLine(string.Join(",",
                        Csv(row.DisplayName),
                        Csv(row.LogicalName),
                        Csv(row.TableName),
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
