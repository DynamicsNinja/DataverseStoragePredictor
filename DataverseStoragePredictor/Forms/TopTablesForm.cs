using DataverseStoragePredictor.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>Modal "where is my storage going" panel: the top 10 tables of the active
    /// capacity category by consumed size, each with its share of the category total.</summary>
    public class TopTablesForm : Form
    {
        private static readonly Color Accent = Color.FromArgb(0, 120, 212);
        private static readonly Color SubtleFore = Color.FromArgb(96, 96, 100);
        private static readonly Color CellFore = Color.FromArgb(32, 32, 32);
        private static readonly Color BarBack = Color.FromArgb(233, 234, 238);

        public TopTablesForm(IList<TableStorageRow> rows, string category)
        {
            double total = rows.Sum(r => r.ConsumedBytes);
            var top = rows.OrderByDescending(r => r.ConsumedBytes).Take(10).ToList();

            Text = "Top storage consumers — " + category;
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 96 + top.Count * 32);

            var header = new Label
            {
                Text = string.Format("Top {0} of {1} tables   |   category total: {2}",
                    top.Count, rows.Count, StorageMath.FormatSize(total)),
                Font = new Font("Segoe UI Semibold", 10F),
                ForeColor = CellFore,
                Location = new Point(20, 16),
                Size = new Size(520, 22)
            };
            Controls.Add(header);

            int y = 52;
            foreach (var row in top)
            {
                var share = total > 0 ? row.ConsumedBytes / total : 0d;

                var name = new Label
                {
                    Text = row.Label,
                    ForeColor = CellFore,
                    AutoEllipsis = true,
                    Location = new Point(20, y + 2),
                    Size = new Size(240, 18)
                };
                Controls.Add(name);

                var barBack = new Panel
                {
                    BackColor = BarBack,
                    Location = new Point(268, y + 4),
                    Size = new Size(150, 14)
                };
                var barFill = new Panel
                {
                    BackColor = Accent,
                    Location = new Point(0, 0),
                    Size = new Size(Math.Max(share > 0 ? 2 : 0, (int)Math.Round(150 * share)), 14)
                };
                barBack.Controls.Add(barFill);
                Controls.Add(barBack);

                var value = new Label
                {
                    Text = string.Format("{0}   ·   {1:P1}", StorageMath.FormatSize(row.ConsumedBytes), share),
                    ForeColor = SubtleFore,
                    TextAlign = ContentAlignment.MiddleRight,
                    Location = new Point(424, y + 2),
                    Size = new Size(116, 18)
                };
                Controls.Add(value);

                y += 32;
            }

            var close = new Button
            {
                Text = "Close",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = CellFore,
                Location = new Point(450, y + 6),
                Size = new Size(90, 30),
                DialogResult = DialogResult.Cancel
            };
            close.FlatAppearance.BorderColor = Color.FromArgb(200, 201, 206);
            Controls.Add(close);
            CancelButton = close;
        }
    }
}
