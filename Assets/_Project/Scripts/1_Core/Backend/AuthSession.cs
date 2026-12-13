using System;
using System.Globalization;
using System.Threading.Tasks;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-01 RF-01 + Refresh Token Support:
    /// Holds the active JWT + Refresh Token for the signed-in session and provides deduplicated
    /// silent token refresh when the access token nears expiry or encounters HTTP 401.
    /// </summary>
    public static class AuthSession
    {
        public static string Token { get; private set; }
        public static string RefreshToken { get; private set; }
        public static string PlayerId { get; private set; }
        public static string Username { get; private set; }
        public static DateTimeOffset? ExpiresAtUtc { get; private set; }

        private static Task<bool> activeRefreshTask;

        public static bool IsLoggedIn => !string.IsNullOrEmpty(Token) && !string.IsNullOrEmpty(PlayerId);

        public static void SetSession(AuthResponse response)
        {
            Token = response?.token;
            RefreshToken = response?.refreshToken;
            Username = response?.user != null ? response.user.username : Username;
            PlayerId = response?.user != null ? response.user.id : PlayerId;
            if (!string.IsNullOrEmpty(response?.expiresAt) &&
                DateTimeOffset.TryParse(response.expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
            {
                ExpiresAtUtc = parsed;
            }
            else
            {
                ExpiresAtUtc = null;
            }
        }

        public static void Clear()
        {
            Token = null;
            RefreshToken = null;
            PlayerId = null;
            Username = null;
            ExpiresAtUtc = null;
            activeRefreshTask = null;
        }

        public static bool NeedsProactiveRefresh()
        {
            return IsLoggedIn
                && !string.IsNullOrEmpty(RefreshToken)
                && ExpiresAtUtc.HasValue
                && DateTimeOffset.UtcNow.AddSeconds(60) >= ExpiresAtUtc.Value;
        }

        public static Task<bool> EnsureValidTokenAsync(string baseUrl)
        {
            if (!NeedsProactiveRefresh())
            {
                return Task.FromResult(IsLoggedIn);
            }
            return TryRefreshAsync(baseUrl);
        }

        public static Task<bool> TryRefreshAsync(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(RefreshToken) || string.IsNullOrWhiteSpace(baseUrl))
            {
                return Task.FromResult(false);
            }

            if (activeRefreshTask != null && !activeRefreshTask.IsCompleted)
            {
                return activeRefreshTask;
            }

            activeRefreshTask = RefreshInternalAsync(baseUrl, RefreshToken);
            return activeRefreshTask;
        }

        private static async Task<bool> RefreshInternalAsync(string baseUrl, string refreshToken)
        {
            try
            {
                AuthApiClient client = new AuthApiClient(baseUrl, 5);
                AuthResponse refreshed = await client.RefreshAsync(refreshToken);
                if (refreshed != null && !string.IsNullOrEmpty(refreshed.token))
                {
                    SetSession(refreshed);
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                activeRefreshTask = null;
            }
        }
    }
}
