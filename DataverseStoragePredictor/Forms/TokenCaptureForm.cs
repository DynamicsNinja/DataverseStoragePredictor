using DataverseStoragePredictor.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Forms
{
    /// <summary>
    /// Hosts a WebView2 pointed at the per-environment Dataverse consumption page. The only app the
    /// licensing API accepts (065d9450-...) authenticates only from that web origin, so we obtain the
    /// bearer token two ways: (1) sniff the Authorization header the page sends to the licensing API,
    /// and (2) read the cached access token straight from PPAC's MSAL store in the page. The window is
    /// visible so the user can complete a sign-in if the persisted session isn't enough; it closes
    /// automatically the moment a token is captured.
    /// </summary>
    public class TokenCaptureForm : Form
    {
        private const string EnvViewUrlFormat =
            "https://admin.powerplatform.microsoft.com/billing/licenses/Dataverse/environmentview/{0}";
        private const string LicensingFilter = "https://licensing.powerplatform.microsoft.com/*";

        // Reads PPAC's MSAL cache for a licensing access token and returns its JWT (or empty string).
        private const string ScanJs = @"
(function(){
  function find(store){
    try{
      if(!store) return '';
      for(var i=0;i<store.length;i++){
        var v=store.getItem(store.key(i));
        if(!v || v.indexOf('licensing.powerplatform.microsoft.com')<0) continue;
        try{
          var o=JSON.parse(v);
          if(o && o.secret && String(o.credentialType).toLowerCase()==='accesstoken') return o.secret;
        }catch(e){}
      }
    }catch(e){}
    return '';
  }
  return find(window.localStorage) || find(window.sessionStorage) || '';
})();";

        private readonly string _startUrl;
        private readonly Guid _expectedTenantId;
        private readonly WebView2 _web;
        private readonly Label _status;
        private Timer _scanTimer;

        public string CapturedToken { get; private set; }

        public TokenCaptureForm(string environmentId, Guid expectedTenantId)
        {
            _startUrl = string.Format(EnvViewUrlFormat, environmentId);
            _expectedTenantId = expectedTenantId;

            Text = "Power Platform sign-in";
            Width = 1100;
            Height = 820;
            StartPosition = FormStartPosition.CenterScreen;

            var top = new Panel { Dock = DockStyle.Top, Height = 48 };
            _status = new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
                Text = "Loading your environment's storage… If a sign-in page appears, please complete it. " +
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
                // and persist cookies so a fresh sign-in isn't needed every time.
                var options = new CoreWebView2EnvironmentOptions
                {
                    AllowSingleSignOnUsingOSPrimaryAccount = true
                };
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
                await _web.EnsureCoreWebView2Async(env);

                _web.CoreWebView2.AddWebResourceRequestedFilter(
                    LicensingFilter, CoreWebView2WebResourceContext.All);
                _web.CoreWebView2.WebResourceRequested += OnWebResourceRequested;
                _web.CoreWebView2.NavigationCompleted += (s, ev) => StartScan();

                _web.CoreWebView2.Navigate(_startUrl);
            }
            catch (Exception ex)
            {
                _status.Text = "Browser could not start: " + ex.Message + "   Close and try again.";
            }
        }

        private void StartScan()
        {
            if (_scanTimer != null) return;
            _scanTimer = new Timer { Interval = 1500 };
            _scanTimer.Tick += async (s, e) => await ScanOnce();
            _scanTimer.Start();
        }

        private async Task ScanOnce()
        {
            if (CapturedToken != null || _web.CoreWebView2 == null) return;
            try
            {
                var raw = await _web.CoreWebView2.ExecuteScriptAsync(ScanJs);
                var token = Unwrap(raw);
                if (IsJwt(token)) Capture(token);
            }
            catch
            {
                // Page not ready or storage inaccessible: try again on the next tick.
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
                var token = auth.Trim();
                if (IsJwt(token)) Capture(token);
            }
            catch
            {
                // ignore malformed requests; keep listening
            }
        }

        private void Capture(string token)
        {
            if (CapturedToken != null) return;
            // The MSAL-cache scan (and a stale page session) can surface a token issued for a
            // previously used tenant; only accept one matching the connection we're loading.
            if (_expectedTenantId != Guid.Empty && TokenStore.GetTenantId(token) != _expectedTenantId) return;
            CapturedToken = token;
            BeginInvoke((Action)(() =>
            {
                DialogResult = DialogResult.OK;
                Close();
            }));
        }

        private static bool IsJwt(string token)
        {
            return !string.IsNullOrEmpty(token) && token.Split('.').Length == 3 && token.Length > 40;
        }

        private static string Unwrap(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw == "null") return "";
            var s = raw.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                s = s.Substring(1, s.Length - 2);
            }
            return s.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_scanTimer != null) { _scanTimer.Dispose(); _scanTimer = null; }
                if (_web != null) _web.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
