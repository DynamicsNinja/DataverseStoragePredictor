using System;
using System.Drawing;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>Small modal asking which rows to export: everything visible, or only predicted.</summary>
    public class ExportOptionsForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);

        private readonly RadioButton _all;
        private readonly RadioButton _predicted;

        public bool OnlyPredicted
        {
            get { return _predicted.Checked; }
        }

        public ExportOptionsForm()
        {
            Text = "Export";
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(360, 160);

            var prompt = new Label
            {
                Text = "Which tables do you want to export?",
                ForeColor = CellFore,
                Location = new Point(20, 18),
                AutoSize = true
            };
            Controls.Add(prompt);

            _all = new RadioButton
            {
                Text = "Whole list (currently visible rows)",
                Checked = true,
                Location = new Point(24, 48),
                AutoSize = true
            };
            Controls.Add(_all);

            _predicted = new RadioButton
            {
                Text = "Only tables with a prediction",
                Location = new Point(24, 74),
                AutoSize = true
            };
            Controls.Add(_predicted);

            var ok = new Button
            {
                Text = "Export…",
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Location = new Point(150, 114),
                Size = new Size(100, 30),
                DialogResult = DialogResult.OK
            };
            ok.FlatAppearance.BorderSize = 0;
            Controls.Add(ok);

            var cancel = new Button
            {
                Text = "Cancel",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(260, 114),
                Size = new Size(80, 30),
                DialogResult = DialogResult.Cancel
            };
            cancel.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
