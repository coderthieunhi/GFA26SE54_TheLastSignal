using System;
using System.Globalization;
using System.Threading.Tasks;
using UnityEngine;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-01 RF-01 + Refresh Token Support:
    /// Holds the active JWT + Refresh Token for the signed-in session and provides deduplicated
    /// silent token refresh when the access token nears expiry or encounters HTTP 401.
    /// The session is also persisted to PlayerPrefs so it survives an app restart (no re-login just to
    /// browse/buy in the store). NOTE: PlayerPrefs is plaintext on disk - acceptable for this game
    /// client (the token is short-lived and refreshable, and this is not a secrets vault), but it is a
    /// deliberate tradeoff, not an oversight.
    /// </summary>
    public static class AuthSession
    {
        public static string Token { get; private set; }
        public static string RefreshToken { get; private set; }
        public static string PlayerId { get; private set; }
        public static string Username { get; private set; }
        public static DateTimeOffset? ExpiresAtUtc { get; private set; }

        private const string PrefToken = "TLS_Auth_Token";
        private const string PrefRefresh = "TLS_Auth_Refresh";
        private const string PrefPlayerId = "TLS_Auth_PlayerId";
        private const string PrefUsername = "TLS_Auth_Username";
        private const string PrefExpiresAt = "TLS_Auth_ExpiresAt";

        private static Task<bool> activeRefreshTask;
        private static int sessionGeneration;

        /// <summary>Reload a persisted session before any scene loads, so IsLoggedIn is already true
        /// on the main menu if the player signed in during a previous run.</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RestoreFromDisk()
        {
            string token = PlayerPrefs.GetString(PrefToken, string.Empty);
            string playerId = PlayerPrefs.GetString(PrefPlayerId, string.Empty);
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(playerId))
            {
                return;
            }
            Token = token;
            PlayerId = playerId;
            RefreshToken = PlayerPrefs.GetString(PrefRefresh, string.Empty);
            Username = PlayerPrefs.GetString(PrefUsername, string.Empty);
            string expiresRaw = PlayerPrefs.GetString(PrefExpiresAt, string.Empty);
            ExpiresAtUtc = !string.IsNullOrEmpty(expiresRaw) &&
                DateTimeOffset.TryParse(expiresRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed)
                ? parsed
                : (DateTimeOffset?)null;
        }

        private static void PersistToDisk()
        {
            PlayerPrefs.SetString(PrefToken, Token ?? string.Empty);
            PlayerPrefs.SetString(PrefRefresh, RefreshToken ?? string.Empty);
            PlayerPrefs.SetString(PrefPlayerId, PlayerId ?? string.Empty);
            PlayerPrefs.SetString(PrefUsername, Username ?? string.Empty);
            PlayerPrefs.SetString(PrefExpiresAt, ExpiresAtUtc.HasValue
                ? ExpiresAtUtc.Value.ToString("o", CultureInfo.InvariantCulture)
                : string.Empty);
            PlayerPrefs.Save();
        }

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
            PersistToDisk();
        }

        public static void Clear()
        {
            sessionGeneration++;
            Token = null;
            RefreshToken = null;
            PlayerId = null;
            Username = null;
            ExpiresAtUtc = null;
            activeRefreshTask = null;
            PlayerPrefs.DeleteKey(PrefToken);
            PlayerPrefs.DeleteKey(PrefRefresh);
            PlayerPrefs.DeleteKey(PrefPlayerId);
            PlayerPrefs.DeleteKey(PrefUsername);
            PlayerPrefs.DeleteKey(PrefExpiresAt);
            PlayerPrefs.Save();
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

            int gen = sessionGeneration;
            activeRefreshTask = RefreshInternalAsync(baseUrl, RefreshToken, gen);
            return activeRefreshTask;
        }

        private static async Task<bool> RefreshInternalAsync(string baseUrl, string refreshToken, int expectedGeneration)
        {
            try
            {
                AuthApiClient client = new AuthApiClient(baseUrl, 5);
                AuthResponse refreshed = await client.RefreshAsync(refreshToken);
                if (sessionGeneration != expectedGeneration)
                {
                    return false;
                }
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
                if (sessionGeneration == expectedGeneration)
                {
                    activeRefreshTask = null;
                }
            }
        }
    }
}
