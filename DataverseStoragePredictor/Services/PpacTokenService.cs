using DataverseStoragePredictor.Forms;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace DataverseStoragePredictor.Services
{
    /// <summary>
    /// Acquires licensing-API tokens as the Power Platform admin center app.
    /// The licensing API only accepts tokens issued to preauthorized first-party
    /// apps, and PPAC (a SPA client) is the one users are guaranteed to have.
    /// Interactive: auth-code + PKCE inside WebView2, intercepting the redirect
    /// to admin.powerplatform.microsoft.com. Redemption sends an Origin header
    /// matching the redirect URI, which Entra requires for SPA clients.
    /// </summary>
    public class PpacTokenService
    {
        private const string ClientId = "065d9450-1e87-434e-ac2f-69af271549ed";
        private const string RedirectUri = "https://admin.powerplatform.microsoft.com";
        private const string Scope = "https://licensing.powerplatform.microsoft.com/.default openid profile offline_access";
        private static readonly HttpClient Http = new HttpClient();

        private string _accessToken;
        private string _refreshToken;
        private DateTime _expiresUtc;

        /// <summary>Returns a token, refreshing or signing in as needed. Null if the user cancels sign-in.</summary>
        public string GetToken(Guid tenantId, IWin32Window owner)
        {
            if (_accessToken != null && DateTime.UtcNow < _expiresUtc.AddMinutes(-2))
            {
                return _accessToken;
            }

            if (_refreshToken != null)
            {
                try
                {
                    return Redeem(tenantId, new Dictionary<string, string>
                    {
                        { "client_id", ClientId },
                        { "grant_type", "refresh_token" },
                        { "refresh_token", _refreshToken },
                        { "scope", Scope }
                    });
                }
                catch
                {
                    _refreshToken = null;
                }
            }

            var verifier = CreateCodeVerifier();
            var authorizeUrl = string.Format(
                "https://login.microsoftonline.com/{0}/oauth2/v2.0/authorize" +
                "?client_id={1}&response_type=code&redirect_uri={2}&scope={3}" +
                "&code_challenge={4}&code_challenge_method=S256&response_mode=query&prompt=select_account",
                tenantId, ClientId,
                Uri.EscapeDataString(RedirectUri),
                Uri.EscapeDataString(Scope),
                CreateCodeChallenge(verifier));

            using (var form = new AuthCodeForm(authorizeUrl, RedirectUri))
            {
                form.ShowDialog(owner);
                if (form.AuthCode == null)
                {
                    if (form.Error != null) throw new Exception("Sign-in failed: " + form.Error);
                    return null;
                }

                return Redeem(tenantId, new Dictionary<string, string>
                {
                    { "client_id", ClientId },
                    { "grant_type", "authorization_code" },
                    { "code", form.AuthCode },
                    { "redirect_uri", RedirectUri },
                    { "code_verifier", verifier },
                    { "scope", Scope }
                });
            }
        }

        public void Invalidate()
        {
            _accessToken = null;
        }

        private string Redeem(Guid tenantId, Dictionary<string, string> fields)
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                string.Format("https://login.microsoftonline.com/{0}/oauth2/v2.0/token", tenantId))
            {
                Content = new FormUrlEncodedContent(fields)
            };
            request.Headers.Add("Origin", RedirectUri);

            var response = Http.SendAsync(request).GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var json = JObject.Parse(body);
            if (!response.IsSuccessStatusCode)
            {
                var description = (string)json["error_description"] ?? body;
                throw new Exception("Token endpoint error: " + description);
            }

            _accessToken = (string)json["access_token"];
            _refreshToken = (string)json["refresh