using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DataverseStoragePredictor.Services
{
    /// <summary>
    /// Caches the licensing bearer token on disk (DPAPI-protected, per Windows user) and reuses it
    /// while still valid. When it expires, the caller re-captures via the persisted PPAC session,
    /// which silently mints a fresh token from that session's refresh token.
    /// </summary>
    public class TokenStore
    {
        private const int ExpirySkewSeconds = 120;
        private readonly string _path;
        private string _token;

        public TokenStore()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DataverseStoragePredictor");
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, "token.bin");
        }

        /// <summary>Returns a cached token that is still valid (memory, then disk) and was issued
        /// for <paramref name="tenantId"/>, or null. The tenant check matters when the user switches
        /// connections: a licensing token is tenant-scoped, so reusing the previous tenant's token
        /// makes every size fetch fail with 401/403.</summary>
        public string GetValidToken(Guid tenantId)
        {
            if (IsValidFor(_token, tenantId)) return _token;
            _token = LoadFromDisk();
            return IsValidFor(_token, tenantId) ? _token : null;
        }

        private static bool IsValidFor(string token, Guid tenantId)
        {
            return IsValid(token) && GetTenantId(token) == tenantId;
        }

        public void Save(string token)
        {
            _token = token;
            try
            {
                var bytes = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(token ?? ""), null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(_path, bytes);
            }
            catch
            {
                // Disk cache is best-effort; the in-memory copy still works for this session.
            }
        }

        public void Clear()
        {
            _token = null;
            try { if (File.Exists(_path)) File.Delete(_path); }
            catch { }
        }

        private string LoadFromDisk()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                var bytes = ProtectedData.Unprotect(
                    File.ReadAllBytes(_path), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsValid(string token)
        {
            var expiry = GetExpiry(token);
            return expiry.HasValue && expiry.Value > DateTime.UtcNow.AddSeconds(ExpirySkewSeconds);
        }

        /// <summary>The tenant the token was issued for (its "tid" claim), or Guid.Empty.</summary>
        public static Guid GetTenantId(string token)
        {
            var tid = (string)GetClaim(token, "tid");
            Guid parsed;
            return tid != null && Guid.TryParse(tid, out parsed) ? parsed : Guid.Empty;
        }

        public static DateTime? GetExpiry(string token)
        {
            var exp = GetClaim(token, "exp");
            if (exp == null) return null;
            try
            {
                return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds((long)exp);
            }
            catch
            {
                return null;
            }
        }

        private static JToken GetClaim(string token, string name)
        {
            try
            {
                if (string.IsNullOrEmpty(token)) return null;
                var parts = token.Split('.');
                if (parts.Length < 2) return null;
                var payload = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
                return JObject.Parse(payload)[name];
            }
            catch
            {
                return null;
            }
        }

        private static byte[] Base64UrlDecode(string input)
        {
            var s = input.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            return Convert.FromBase64String(s);
        }
    }
}
