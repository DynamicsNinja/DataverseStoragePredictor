using Microsoft.Identity.Client;
using System;
using System.Linq;

namespace DataverseStoragePredictor.Services
{
    public class LicensingTokenProvider
    {
        // Azure CLI first-party public client: allows http://localhost redirects.
        // The PPAC client (065d9450-...) rejects localhost interactive redemption (AADSTS50011).
        private const string ClientId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";
        private static readonly string[] Scopes = { "https://licensing.powerplatform.microsoft.com/.default" };

        private IPublicClientApplication _app;
        private string _clientIdInUse;

        public string GetToken(Guid tenantId)
        {
            return Acquire(ClientId, tenantId);
        }

        public void Reset()
        {
            _app = null;
        }

        private string Acquire(string clientId, Guid tenantId)
        {
            if (_app == null || _clientIdInUse != clientId)
            {
                _app = PublicClientApplicationBuilder.Create(clientId)
                    .WithAuthority("https://login.microsoftonline.com/" + tenantId)
                    .WithRedirectUri("http://localhost")
                    .Build();
                _clientIdInUse = clientId;
            }

            var account = _app.GetAccountsAsync().GetAwaiter().GetResult().FirstOrDefault();
            if (account != null)
            {
                try
                {
                    return _app.AcquireTokenSilent(Scopes, account)
                        .ExecuteAsync().GetAwaiter().GetResult().AccessToken;
                }
                catch (MsalUiRequiredException)
                {
                    // fall through to interactive
                }
            }

            return _app.AcquireTokenInteractive(Scopes)
                .ExecuteAsync().GetAwaiter().GetResult().AccessToken;
        }
    }
}
