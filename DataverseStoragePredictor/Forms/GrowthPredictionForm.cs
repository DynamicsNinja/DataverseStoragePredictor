using DataverseStoragePredictor.Models;
using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>
    /// Modal dialog for a selected table: enter the expected monthly growth (as a record count
    /// or a percentage) and see the predicted storage increase per month and per year.
    /// </summary>
    public class GrowthPredictionForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color SubtleFore = Color.FromArgb(96, 96, 100);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);

        private readonly TableStorageRow _row;
        private TextBox _value;
        private ComboBox _unit;
        private ComboBox _baseline;
        private Label _note;
        private Label _lblMonthly;
        private Label _lblYearly;
        private Label _lblTotal1Y;
        private Label _lblTotal3Y;
        private Label _lblTotal5Y;
        private ComboBox _applyHorizon;
        private Button _apply;
        private double _monthlyRecords;
        private double _lastInput;

        /// <summary>Record count projected at the chosen horizon; set when the user clicks Apply.</summary>
        public long? ProjectedRecords { get; private set; }

        /// <summary>Raw growth input as applied (records or percent per month).</summary>
        public double InputValue { get; private set; }

        /// <summary>Months in the applied horizon (12 / 36 / 60).</summary>
        public int Months { get; private set; }

        /// <summary>True when the applied growth was entered as % of records.</summary>
        public bool PercentMode { get { return _unit.SelectedIndex == 1; } }

        /// <summary>True when predicting for a new organization (from 0 records).</summary>
        public bool NewOrganizationBaseline { get { return _baseline.SelectedIndex == 1; } }

        public GrowthPredictionForm(TableStorageRow row)
        {
            _row = row;
            BuildUi();

            // Prefill with the measured monthly growth from snapshot history, when available.
            if (row.MonthlyGrowthRecords.HasValue && row.MonthlyGrowthRecords.Value > 0)
            {
                _value.Text = Math.Round(row.MonthlyGrowthRecords.Value).ToString("0");
            }
            Recompute();
        }

        private void BuildUi()
        {
            Text = "Predict growth";
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(440, 432);

            var title = new Label
            {
                Text = _row.Label,
                Font = new Font("Segoe UI Semibold", 11F),
                ForeColor = CellFore,
                AutoEllipsis = true,
                Location = new Point(20, 18),
                Size = new Size(400, 24)
            };
            Controls.Add(title);

            var current = new Label
            {
                Text = string.Format("Current: {0} records   |   {1}   |   {2} / record",
                    _row.RecordCount.HasValue ? _row.RecordCount.Value.ToString("N0") : "?",
                    StorageMath.FormatSize(_row.ConsumedBytes),
                    _row.BytesPerRecord.HasValue ? StorageMath.FormatSize(_row.BytesPerRecord) : "?"),
                ForeColor = SubtleFore,
                Location = new Point(20, 46),
                Size = new Size(400, 18)
            };
            Controls.Add(current);

            var prompt = new Label
            {
                Text = "Expected monthly growth:",
                ForeColor = CellFore,
                Location = new Point(20, 84),
                AutoSize = true
            };
            Controls.Add(prompt);

            _value = new TextBox
            {
                Location = new Point(185, 81),
                Size = new Size(110, 25),
                TextAlign = HorizontalAlignment.Right
            };
            _value.TextChanged += (s, e) => Recompute();
            Controls.Add(_value);

            _unit = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(303, 81),
                Size = new Size(110, 25)
            };
            _unit.Items.Add("records");
            _unit.Items.Add("% of records");
            _unit.SelectedIndex = 0;
            _unit.SelectedIndexChanged += (s, e) => Recompute();
            Controls.Add(_unit);

            var baselineLabel = new Label
            {
                Text = "Predict for:",
                ForeColor = CellFore,
                Location = new Point(20, 120),
                AutoSize = true
            };
            Controls.Add(baselineLabel);

            _baseline = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(185, 116),
                Size = new Size(228, 25)
            };
            _baseline.Items.Add("This organization (from current data)");
            _baseline.Items.Add("New organization (from 0 records)");
            _baseline.SelectedIndex = 0;
            _baseline.SelectedIndexChanged += (s, e) => Recompute();
            Controls.Add(_baseline);

            var divider = new Label
            {
                BorderStyle = BorderStyle.Fixed3D,
                Location = new Point(20, 158),
                Size = new Size(400, 2)
            };
            Controls.Add(divider);

            _lblMonthly = AddResultRow("Per month", 176);
            _lblYearly = AddResultRow("Per year", 208);
            _lblTotal1Y = AddResultRow("Size in 1 year", 240);
            _lblTotal3Y = AddResultRow("Size in 3 years", 272);
            _lblTotal5Y = AddResultRow("Size in 5 years", 304);

            _note = new Label
            {
                Text = "Assumes constant monthly growth.",
                ForeColor = SubtleFore,
                Location = new Point(20, 338),
                Size = new Size(400, 18)
            };
            Controls.Add(_note);

            var applyLabel = new Label
            {
                Text = "Apply to grid:",
                ForeColor = SubtleFore,
                Location = new Point(20, 391),
                AutoSize = true
            };
            Controls.Add(applyLabel);

            _applyHorizon = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(100, 387),
                Size = new Size(80, 25)
            };
            _applyHorizon.Items.Add("1 year");
            _applyHorizon.Items.Add("3 years");
            _applyHorizon.Items.Add("5 years");
            _applyHorizon.SelectedIndex = 0;
            Controls.Add(_applyHorizon);

            _apply = new Button
            {
                Text = "Apply projection",
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Location = new Point(190, 384),
                Size = new Size(130, 32),
                Enabled = false
            };
            _apply.FlatAppearance.BorderSize = 0;
            _apply.Click += (s, e) =>
            {
                Months = _applyHorizon.SelectedIndex == 2 ? 60 : _applyHorizon.SelectedIndex == 1 ? 36 : 12;
                InputValue = _lastInput;
                ProjectedRecords = BaseRecords() + (long)Math.Round(_monthlyRecords * Months);
                DialogResult = DialogResult.OK;
            };
            Controls.Add(_apply);

            var close = new Button
            {
                Text = "Close",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(330, 384),
                Size = new Size(90, 32),
                DialogResult = DialogResult.Cancel
            };
            close.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            Controls.Add(close);

            AcceptButton = _apply;
            CancelButton = close;
        }

        private Label AddResultRow(string caption, int y)
        {
            var label = new Label
            {
                Text = caption,
                ForeColor = SubtleFore,
                Location = new Point(20, y),
                Size = new Size(130, 20)
            };
            Controls.Add(label);

            var value = new Label
            {
                Text = "—",
                Font = new Font("Segoe UI Semibold", 9.5F),
                ForeColor = CellFore,
                Location = new Point(160, y - 1),
                Size = new Size(260, 20)
            };
            Controls.Add(value);
            return value;
        }

        /// <summary>Starting record count: the table's current count, or 0 for a new organization.</summary>
        private long BaseRecords()
        {
            return _baseline.SelectedIndex == 1 ? 0L : _row.RecordCount ?? 0;
        }

        /// <summary>Starting storage: the table's consumed bytes, or 0 for a new organization.</summary>
        private double BaseBytes()
        {
            return _baseline.SelectedIndex == 1 ? 0d : _row.ConsumedBytes;
        }

        private void Recompute()
        {
            bool newOrg = _baseline.SelectedIndex == 1;
            _note.Text = newOrg
                ? "Starts from 0 records; uses this table's bytes/record. % is of this org's current records."
                : "Assumes constant monthly growth.";

            double input;
            var text = (_value.Text ?? "").Replace(",", "").Trim();
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out input) || input < 0)
            {
                _lblMonthly.Text = _lblYearly.Text = "—";
                _lblTotal1Y.Text = _lblTotal3Y.Text = _lblTotal5Y.Text = "—";
                _apply.Enabled = false;
                return;
            }

            // The % unit always references this org's current count — the only meaningful
            // reference when a new organization starts from zero.
            long currentRecords = _row.RecordCount ?? 0;
            double bytesPerRecord = _row.BytesPerRecord ?? 0d;

            _lastInput = input;
            _monthlyRecords = _unit.SelectedIndex == 1 ? currentRecords * input / 100d : input;
            double monthlyBytes = _monthlyRecords * bytesPerRecord;

            _lblMonthly.Text = string.Format("+{0:N0} records   +{1}",
                _monthlyRecords, StorageMath.FormatSize(monthlyBytes));
            _lblYearly.Text = string.Format("+{0:N0} records   +{1}",
                _monthlyRecords * 12d, StorageMath.FormatSize(monthlyBytes * 12d));
            _lblTotal1Y.Text = HorizonText(monthlyBytes, 12);
            _lblTotal3Y.Text = HorizonText(monthlyBytes, 36);
            _lblTotal5Y.Text = HorizonText(monthlyBytes, 60);
            _apply.Enabled = true;
        }

        private string HorizonText(double monthlyBytes, int months)
        {
            return string.Format("{0}   ({1:N0} records)",
                StorageMath.FormatSize(BaseBytes() + monthlyBytes * months),
                BaseRecords() + _monthlyRecords * months);
        }
    }
}
