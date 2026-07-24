using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>Renders an HTML file to PDF with the WebView2 (Edge) print engine.
    /// Shown modally; closes with OK on success, Abort (with <see cref="Error"/>) on failure.</summary>
    public class PdfExportForm : Form
    {
        private readonly string _htmlPath;
        private readonly string _pdfPath;
        private readonly WebView2 _web;

        public string Error { get; private set; }

        public PdfExportForm(string htmlPath, string pdfPath)
        {
            _htmlPath = htmlPath;
            _pdfPath = pdfPath;

            Text = "Capacity report";
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(280, 76);

            Controls.Add(new Label
            {
                Text = "Rendering report to PDF…",
                ForeColor = Color.FromArgb(32, 32, 32),
                Location = new Point(20, 16),
                AutoSize = true
            });
            var progress = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Location = new Point(20, 42),
                Size = new Size(240, 16)
            };
            Controls.Add(progress);

            _web = new WebView2 { Location = new Point(0, 0), Size = new Size(10, 10), Visible = false };
            Controls.Add(_web);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null,
                    Path.Combine(Path.GetTempPath(), "DataverseStoragePredictor.WebView2"));
                await _web.EnsureCoreWebView2Async(environment);

                _web.CoreWebView2.NavigationCompleted += async (s, args) =>
                {
                    try
                    {
                        var ok = await _web.CoreWebView2.PrintToPdfAsync(_pdfPath, null);
                        Error = ok ? null : "The PDF engine reported a failure.";
                        DialogResult = ok ? DialogResult.OK : DialogResult.Abort;
                    }
                    catch (Exception ex)
                    {
                        Error = ex.Message;
                        DialogResult = DialogResult.Abort;
                    }
                };
                _web.CoreWebView2.Navigate(new Uri(_htmlPath).AbsoluteUri);
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                DialogResult = DialogResult.Abort;
            }
        }
    }
}
