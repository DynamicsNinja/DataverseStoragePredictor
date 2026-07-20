using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.IO;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Services
{
    /// <summary>
    /// Hosts a WebView2 pointed at the Power Platform admin center. The only app the
    /// licensing API accepts (065d9450-...) can authenticate only from that web origin,
    /// so instead of acquiring a token ourselves we sniff the Authorization header the
    /// PPAC SPA sends to licensing.powerplatform.microsoft.com and reuse that bearer token.
    /// </summary>
    public class TokenCaptureForm : Form
    {
        private const string StartUrl = "https://admin.powerplatform.microsoft.com/resources/capacity";
        private const string LicensingFilter = "https://licensing.powerplatform.microsoft.com/*";

        private readonly WebView2 _web;
        private readonly Label _status;

        public string CapturedToken { get; private set; }

        public TokenCaptureForm()
        {
            Text = "Sign in to Power Platform admin center";
            Width = 1100;
            Height = 820;
            StartPosition = FormStartPosition.CenterParent;

            var top = new Panel { Dock = DockStyle.Top, Height = 60 };
            _status = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
                Text = "Sign in, then open your environment's Capacity / Storage page. " +
                       "This window closes automatically once the storage token is captured."
            };
            var paste = new Button { Text = "Paste token instead", Dock = DockStyle.Right, Width = 160 };
            paste.Click += (s, e) =>
            {
                var manual = ManualPaste();
                if (!string.IsNullOrEmpty(manual))
                {
                    CapturedToken = manual;
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
            top.Controls.Add(_status);
            top.Controls.Add(paste);

            _web = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(_web);
            Controls.Add(top);

            Load += OnLoad;
        }

        private async void OnLoad(object sender, EventArgs e)
        {
            try
            {
                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DataverseStoragePredictor", "WebView2");

                // Reuse the Windows/Entra account already signed in on this device (device SSO via PRT),
                // and persist cookies in the user-data folder, so the user isn't prompted every time.
                var options = new CoreWebView2EnvironmentOptions
                {
                    AllowSingleSignOnUsingOSPrimaryAccount = true
                };
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
                await _web.EnsureCoreWebView2Async(env);

                _web.CoreWebView2.AddWebResourceRequestedFilter(
                    LicensingFilter, CoreWebView2WebResourceContext.All);
                _web.CoreWebView2.WebResourceRequested += OnWebResourceRequested;

                _web.CoreWebView2.Navigate(StartUrl);
            }
            catch (Exception ex)
            {
                _status.Text = "Browser could not start: " + ex.Message +
                               "   Use 'Paste token instead'.";
            }
        }

        private void OnWebResourceRequested(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                if (CapturedToken != null) return;
                if (!e.Request.Headers.Contains("Authorization")) return;

                var auth = e.Request.Headers.GetHeader("Authorization");
                if (string.IsNullOrEmpty(auth)) return;
                if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    auth = auth.Substring(7);
                }
                CapturedToken = auth.Trim();

                BeginInvoke((Action)(() =>
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }));
            }
            catch
            {
                // ignore malformed requests; keep listening
            }
        }

        private string ManualPaste()
        {
            using (var form = new Form
            {
                Text = "Paste licensing API bearer token",
                Width = 640,
                Height = 320,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false
            })
            {
                var label = new Label
                {
                    Dock = DockStyle.Top,
                    Height = 70,
                    Padding = new Padding(8),
                    Text = "Press F12 in this window > Network, find a request to " +
                           "licensing.powerplatform.microsoft.com and copy the Authorization " +
                           "header value (with or without the 'Bearer ' prefix)."
                };
                var textBox = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
                var buttons = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    FlowDirection = FlowDirection.RightToLeft,
                    Height = 44,
                    Padding = new Padding(8)
                };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(ok);
                buttons.Controls.Add(cancel);
                form.Controls.Add(textBox);
                form.Controls.Add(buttons);
                form.Controls.Add(label);
                form.AcceptButton = ok;
                form.CancelButton = cancel;

                if (form.ShowDialog(this) != DialogResult.OK) return null;

                var token = (textBox.Text ?? "").Trim().Trim('"');
                if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    token = token.Substring(7).Trim();
                }
                return token.Length == 0 ? null : token;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _web != null)
            {
                _web.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
