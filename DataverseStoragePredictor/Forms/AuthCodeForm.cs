using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.IO;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>
    /// Hosts the Entra ID authorize page in WebView2 and captures the
    /// authorization code when Entra redirects to the registered redirect URI.
    /// </summary>
    public class AuthCodeForm : Form
    {
        private readonly string _authorizeUrl;
        private readonly string _redirectUri;
        private readonly WebView2 _webView;

        public string AuthCode { get; private set; }
        public string Error { get; private set; }

        public AuthCodeForm(string authorizeUrl, string redirectUri)
        {
            _authorizeUrl = authorizeUrl;
            _redirectUri = redirectUri;

            Text = "Sign in to Power Platform admin center";
            Width = 560;
            Height = 720;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;

            _webView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(_webView);
            Load += OnFormLoad;
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            try
            {
                var dataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DataverseStoragePredictor", "WebView2");
                var environment = await CoreWebView2Environment.CreateAsync(null, dataFolder);
                await _webView.EnsureCoreWebView2Async(environment);
                _webView.CoreWebView2.NavigationStarting += OnNavigationStarting;
                _webView.CoreWebView2.Navigate(_authorizeUrl);
            }
            catch (Exception ex)
            {
                Error = "WebView2 initialization failed: " + ex.Message;
                DialogResult = DialogResult.Abort;
                Close();
            }
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!e.Uri.StartsWith(_redirectUri, StringComparison.OrdinalIgnoreCase)) return;

            e.Cancel = true;
            var uri = new Uri(e.Uri);
            var query = uri.Query.TrimStart('?');
            if (query.Length == 0 && uri.Fragment.Length > 0) query = uri.Fragment.TrimStart('#');

            foreach (var pair in query.Split('&'))
            {
                var idx = pair.IndexOf('=');
                if (idx <= 0) continue;
                var key = pair.Substring(0, idx);
                var value = Uri.UnescapeDataString(pair.Substring(idx + 1));
                if (key == "code") AuthCode = value;
                if (key == "error_description") Error = value;
                if (key == "error" && Error == null) Error = value;
            }

            DialogResult = AuthCode != null ? DialogResult.OK : DialogResult.Abort;
            Close();
        }
    }
}
