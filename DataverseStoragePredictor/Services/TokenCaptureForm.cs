using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.Drawing;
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
        // Per-environment Dataverse consumption page; loading it fires the licensing "resources" call.
        private const string EnvViewUrlFormat =
            "https://admin.powerplatform.microsoft.com/billing/licenses/Dataverse/environmentview/{0}";
        private const string LicensingFilter = "https://licensing.powerplatform.microsoft.com/*";

        private const int SilentTimeoutMs = 12000;

        private readonly string _startUrl;
        private readonly WebView2 _web;
        private readonly Label _status;
        private Timer _revealTimer;
        private bool _revealed;

        public string CapturedToken { get; private set; }

        public TokenCaptureForm(string environmentId)
        {
            _startUrl = string.Format(EnvViewUrlFormat, environmentId);
            Text = "Sign in to Power Platform admin center";
            Width = 1100;
            Height = 820;

            // Start off-screen (not transparent) so WebView2 still renders and can capture the
            // token silently from the persisted session; only move on-screen if a login is needed.
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            ShowInTaskbar = false;

            var top = new Panel { Dock = DockStyle.Top, Height = 60 };
            _status = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
                Text = "Sign in, then open your environment's Capacity / Storage page. " +
                       "This window closes automatically once the storage token is captured."
            };
            top.Controls.Add(_status);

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

                // If the site bounces to a Microsoft login page, an interactive sign-in is needed:
                // show the window. Otherwise stay hidden and capture silently.
                _web.CoreWebView2.NavigationStarting += (s, ev) =>
                {
                    try
                    {
                        var host = new Uri(ev.Uri).Host;
                        if (host.IndexOf("login.microsoft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            host.IndexOf("login.microsoftonline", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            host.IndexOf("login.live", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Reveal("Sign in to continue. This window closes automatically once the token is captured.");
                        }
                    }
                    catch { }
                };

                _web.CoreWebView2.Navigate(_startUrl);

                // Safety net: if nothing captured and no login shown within the timeout, reveal.
                _revealTimer = new Timer { Interval = SilentTimeoutMs };
                _revealTimer.Tick += (s, ev) =>
                    Reveal("Open your environment's Capacity / Storage page. " +
                           "This window closes automatically once the token is captured.");
                _revealTimer.Start();
            }
            catch (Exception ex)
            {
                Reveal("Browser could not start: " + ex.Message + "   Close and try again.");
            }
        }

        private void Reveal(string message)
        {
            if (_status != null) _status.Text = message;
            if (_revealed) return;
            _revealed = true;
            if (_revealTimer != null) { _revealTimer.Stop(); _revealTimer.Dispose(); _revealTimer = null; }

            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            ShowInTaskbar = true;
            BringToFront();
            Activate();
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_revealTimer != null) { _revealTimer.Dispose(); _revealTimer = null; }
                if (_web != null) _web.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
