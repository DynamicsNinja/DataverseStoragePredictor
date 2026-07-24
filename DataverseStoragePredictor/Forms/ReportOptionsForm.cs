using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>Report branding options: company name, author line and logo. Values persist
    /// in the tool settings, so they only need entering once.</summary>
    public class ReportOptionsForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color SubtleFore = Color.FromArgb(96, 96, 100);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);

        private readonly TextBox _company;
        private readonly TextBox _author;
        private readonly TextBox _logo;

        public string Company { get { return _company.Text.Trim(); } }
        public string Author { get { return _author.Text.Trim(); } }
        public string LogoPath { get { return _logo.Text.Trim(); } }

        public ReportOptionsForm(string company, string author, string logoPath)
        {
            Text = "Report options";
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(430, 218);

            Controls.Add(new Label
            {
                Text = "Shown in the report header. Leave blank to omit.",
                ForeColor = SubtleFore,
                Location = new Point(20, 14),
                AutoSize = true
            });

            _company = AddField("Company:", company, 48);
            _author = AddField("Prepared by:", author, 84);
            _logo = AddField("Logo image:", logoPath, 120);
            _logo.Width = 220;

            var browse = new Button
            {
                Text = "Browse…",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(330, 116),
                Size = new Size(80, 27)
            };
            browse.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            browse.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog
                {
                    Filter = "Images (*.png;*.jpg;*.jpeg;*.gif)|*.png;*.jpg;*.jpeg;*.gif"
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) _logo.Text = dialog.FileName;
                }
            };
            Controls.Add(browse);

            var ok = new Button
            {
                Text = "Continue",
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Location = new Point(220, 170),
                Size = new Size(100, 32),
                DialogResult = DialogResult.OK
            };
            ok.FlatAppearance.BorderSize = 0;
            ok.Click += (s, e) =>
            {
                if (LogoPath.Length > 0 && !File.Exists(LogoPath))
                {
                    MessageBox.Show("The logo file does not exist.", "Report options",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                }
            };
            Controls.Add(ok);

            var cancel = new Button
            {
                Text = "Cancel",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(330, 170),
                Size = new Size(80, 32),
                DialogResult = DialogResult.Cancel
            };
            cancel.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        private TextBox AddField(string caption, string value, int y)
        {
            Controls.Add(new Label
            {
                Text = caption,
                ForeColor = CellFore,
                Location = new Point(20, y + 4),
                AutoSize = true
            });
            var box = new TextBox
            {
                Text = value ?? "",
                Location = new Point(105, y),
                Size = new Size(305, 25)
            };
            Controls.Add(box);
            return box;
        }
    }
}
