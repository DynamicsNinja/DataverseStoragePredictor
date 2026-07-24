using DataverseStoragePredictor.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    public class GrowthWizardResult
    {
        public TableStorageRow Row { get; set; }
        public long ProjectedRecords { get; set; }
    }

    /// <summary>
    /// Multi-table growth wizard: 1) baseline and horizon, 2) growth per table
    /// (records or % per month, prefilled from measured snapshot growth), 3) review and apply.
    /// </summary>
    public class GrowthWizardForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color SubtleFore = Color.FromArgb(96, 96, 100);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);

        private readonly List<TableStorageRow> _tables;
        private int _step;
        private Label _stepTitle;
        private Panel[] _pages;
        private Button _back;
        private Button _next;

        private ComboBox _baseline;
        private ComboBox _horizon;

        private DataGridView _growthGrid;
        private DataGridView _summaryGrid;
        private Label _summaryTotals;

        /// <summary>Per-table projections; set when the user clicks Apply on the last step.</summary>
        public List<GrowthWizardResult> Results { get; private set; }

        public int Months
        {
            get { return _horizon.SelectedIndex == 2 ? 60 : _horizon.SelectedIndex == 1 ? 36 : 12; }
        }

        private bool NewOrganization
        {
            get { return _baseline.SelectedIndex == 1; }
        }

        public GrowthWizardForm(List<TableStorageRow> tables)
        {
            _tables = tables;
            BuildUi();
            ShowStep(0);
        }

        private void BuildUi()
        {
            Text = "Predict growth — " + _tables.Count + " tables";
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(680, 470);

            _stepTitle = new Label
            {
                Font = new Font("Segoe UI Semibold", 11F),
                ForeColor = CellFore,
                Location = new Point(20, 16),
                Size = new Size(640, 24)
            };
            Controls.Add(_stepTitle);

            _pages = new Panel[3];
            for (int i = 0; i < 3; i++)
            {
                _pages[i] = new Panel
                {
                    Location = new Point(20, 50),
                    Size = new Size(640, 356),
                    Visible = false
                };
                Controls.Add(_pages[i]);
            }
            BuildStep1(_pages[0]);
            BuildStep2(_pages[1]);
            BuildStep3(_pages[2]);

            _back = new Button
            {
                Text = "< Back",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(440, 422),
                Size = new Size(90, 32)
            };
            _back.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            _back.Click += (s, e) => ShowStep(_step - 1);
            Controls.Add(_back);

            _next = new Button
            {
                Text = "Next >",
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Location = new Point(540, 422),
                Size = new Size(120, 32)
            };
            _next.FlatAppearance.BorderSize = 0;
            _next.Click += (s, e) => OnNext();
            Controls.Add(_next);

            var cancel = new Button
            {
                Text = "Cancel",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(20, 422),
                Size = new Size(90, 32),
                DialogResult = DialogResult.Cancel
            };
            cancel.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        private void BuildStep1(Panel page)
        {
            page.Controls.Add(new Label
            {
                Text = "Choose the baseline and the prediction horizon. In the next step you set the " +
                       "expected growth for each table individually.",
                ForeColor = SubtleFore,
                Location = new Point(0, 4),
                Size = new Size(620, 36)
            });

            page.Controls.Add(new Label
            {
                Text = "Predict for:",
                ForeColor = CellFore,
                Location = new Point(0, 58),
                AutoSize = true
            });
            _baseline = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(140, 54),
                Size = new Size(260, 25)
            };
            _baseline.Items.Add("This organization (from current data)");
            _baseline.Items.Add("New organization (from 0 records)");
            _baseline.SelectedIndex = 0;
            page.Controls.Add(_baseline);

            page.Controls.Add(new Label
            {
                Text = "Horizon:",
                ForeColor = CellFore,
                Location = new Point(0, 96),
                AutoSize = true
            });
            _horizon = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(140, 92),
                Size = new Size(120, 25)
            };
            _horizon.Items.Add("1 year");
            _horizon.Items.Add("3 years");
            _horizon.Items.Add("5 years");
            _horizon.SelectedIndex = 0;
            page.Controls.Add(_horizon);

            page.Controls.Add(new Label
            {
                Text = "Growth is entered per month and assumed constant. Where snapshot history exists, " +
                       "the per-table growth is prefilled with the measured value.",
                ForeColor = SubtleFore,
                Location = new Point(0, 140),
                Size = new Size(620, 36)
            });
        }

        private void BuildStep2(Panel page)
        {
            var quickLabel = new Label
            {
                Text = "Set all units:",
                ForeColor = SubtleFore,
                Location = new Point(0, 7),
                AutoSize = true
            };
            page.Controls.Add(quickLabel);
            page.Controls.Add(QuickUnitButton("records", new Point(78, 2)));
            page.Controls.Add(QuickUnitButton("% of records", new Point(162, 2)));

            _growthGrid = NewGrid(page);
            _growthGrid.Location = new Point(0, 34);
            _growthGrid.Height = page.Height - 34;
            _growthGrid.Columns.Add(ReadOnlyColumn("Table", 230));
            _growthGrid.Columns.Add(ReadOnlyColumn("Records", 90, true));
            _growthGrid.Columns.Add(ReadOnlyColumn("Size / record", 95, true));

            var growth = new DataGridViewTextBoxColumn
            {
                HeaderText = "Growth / month",
                Width = 110,
                DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, BackColor = Color.FromArgb(255, 251, 230) }
            };
            _growthGrid.Columns.Add(growth);

            var unit = new DataGridViewComboBoxColumn
            {
                HeaderText = "Unit",
                Width = 95,
                FlatStyle = FlatStyle.Flat
            };
            unit.Items.Add("records");
            unit.Items.Add("% of records");
            _growthGrid.Columns.Add(unit);

            foreach (var table in _tables)
            {
                var measured = table.MonthlyGrowthRecords.HasValue && table.MonthlyGrowthRecords.Value > 0
                    ? Math.Round(table.MonthlyGrowthRecords.Value).ToString("0")
                    : "0";
                var index = _growthGrid.Rows.Add(
                    table.Label,
                    table.RecordCount.HasValue ? table.RecordCount.Value.ToString("N0") : "?",
                    StorageMath.FormatSize(table.BytesPerRecord),
                    measured,
                    "records");
                _growthGrid.Rows[index].Tag = table;
            }

            _growthGrid.CellValidating += (s, e) =>
            {
                if (e.ColumnIndex != 3) return;
                double value;
                var text = Convert.ToString(e.FormattedValue).Replace(",", "").Trim();
                if (text.Length == 0) return;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || value < 0)
                {
                    MessageBox.Show("Growth must be a non-negative number.", "Invalid value",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    e.Cancel = true;
                }
            };
        }

        private Button QuickUnitButton(string unit, Point location)
        {
            var button = new Button
            {
                Text = unit,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Accent,
                Location = location,
                Size = new Size(unit.Length > 8 ? 96 : 78, 26)
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            button.Click += (s, e) =>
            {
                _growthGrid.EndEdit();
                foreach (DataGridViewRow gridRow in _growthGrid.Rows)
                {
                    gridRow.Cells[4].Value = unit;
                }
            };
            return button;
        }

        private void BuildStep3(Panel page)
        {
            _summaryGrid = NewGrid(page);
            _summaryGrid.Height = page.Height - 30;
            _summaryGrid.Columns.Add(ReadOnlyColumn("Table", 220));
            _summaryGrid.Columns.Add(ReadOnlyColumn("Current size", 90, true));
            _summaryGrid.Columns.Add(ReadOnlyColumn("Projected records", 110, true));
            _summaryGrid.Columns.Add(ReadOnlyColumn("Predicted size", 100, true));
            _summaryGrid.Columns.Add(ReadOnlyColumn("Delta", 90, true));

            _summaryTotals = new Label
            {
                Font = new Font("Segoe UI Semibold", 9F),
                ForeColor = CellFore,
                Location = new Point(0, page.Height - 24),
                Size = new Size(620, 20)
            };
            page.Controls.Add(_summaryTotals);
        }

        private static DataGridView NewGrid(Panel page)
        {
            var grid = new DataGridView
            {
                Location = new Point(0, 0),
                Size = new Size(page.Width, page.Height),
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor = Color.FromArgb(233, 234, 238),
                EnableHeadersVisualStyles = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.White;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = SubtleFore;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9F);
            grid.DefaultCellStyle.ForeColor = CellFore;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(225, 240, 253);
            grid.DefaultCellStyle.SelectionForeColor = CellFore;
            page.Controls.Add(grid);
            return grid;
        }

        private static DataGridViewTextBoxColumn ReadOnlyColumn(string header, int width, bool rightAlign = false)
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = true,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            if (rightAlign) column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            return column;
        }

        private void ShowStep(int step)
        {
            _step = Math.Max(0, Math.Min(2, step));
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == _step;

            _stepTitle.Text = _step == 0
                ? "Step 1 of 3 — Baseline && horizon"
                : _step == 1
                    ? "Step 2 of 3 — Growth per table"
                    : "Step 3 of 3 — Review && apply";
            _back.Enabled = _step > 0;
            _next.Text = _step == 2 ? "Apply" : "Next >";

            if (_step == 2) PopulateSummary();
        }

        private void OnNext()
        {
            if (_step == 1)
            {
                _growthGrid.EndEdit();
            }
            if (_step < 2)
            {
                ShowStep(_step + 1);
                return;
            }

            Results = ComputeResults();
            DialogResult = DialogResult.OK;
        }

        private double MonthlyRecordsFor(DataGridViewRow gridRow, TableStorageRow table)
        {
            double value;
            var text = Convert.ToString(gridRow.Cells[3].Value ?? "").Replace(",", "").Trim();
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || value < 0)
            {
                return 0d;
            }
            var percent = Convert.ToString(gridRow.Cells[4].Value) == "% of records";
            return percent ? (table.RecordCount ?? 0) * value / 100d : value;
        }

        private List<GrowthWizardResult> ComputeResults()
        {
            var results = new List<GrowthWizardResult>();
            foreach (DataGridViewRow gridRow in _growthGrid.Rows)
            {
                var table = (TableStorageRow)gridRow.Tag;
                long baseRecords = NewOrganization ? 0 : table.RecordCount ?? 0;
                var projected = baseRecords + (long)Math.Round(MonthlyRecordsFor(gridRow, table) * Months);
                results.Add(new GrowthWizardResult { Row = table, ProjectedRecords = projected });
            }
            return results;
        }

        private void PopulateSummary()
        {
            _summaryGrid.Rows.Clear();
            double currentTotal = 0, predictedTotal = 0;

            foreach (DataGridViewRow gridRow in _growthGrid.Rows)
            {
                var table = (TableStorageRow)gridRow.Tag;
                long baseRecords = NewOrganization ? 0 : table.RecordCount ?? 0;
                var projected = baseRecords + (long)Math.Round(MonthlyRecordsFor(gridRow, table) * Months);

                double baseBytes = NewOrganization ? 0d : table.ConsumedBytes;
                double predicted = projected * (table.BytesPerRecord ?? 0d);
                double delta = predicted - baseBytes;

                currentTotal += baseBytes;
                predictedTotal += predicted;

                _summaryGrid.Rows.Add(
                    table.Label,
                    StorageMath.FormatSize(baseBytes),
                    projected.ToString("N0"),
                    StorageMath.FormatSize(predicted),
                    (delta >= 0 ? "+" : "-") + StorageMath.FormatSize(Math.Abs(delta)));
            }

            var totalDelta = predictedTotal - currentTotal;
            _summaryTotals.Text = string.Format(
                "Horizon: {0}   |   Current: {1}   |   Predicted: {2}   |   Delta: {3}{4}",
                _horizon.SelectedItem,
                StorageMath.FormatSize(currentTotal),
                StorageMath.FormatSize(predictedTotal),
                totalDelta >= 0 ? "+" : "-",
                StorageMath.FormatSize(Math.Abs(totalDelta)));
        }
    }
}
