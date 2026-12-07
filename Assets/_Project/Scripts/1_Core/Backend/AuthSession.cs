namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-01 RF-01: holds the current JWT + the authenticated account's own id/username for this
    /// Play session. In-memory only (not persisted to PlayerPrefs) - re-login is expected every time
    /// the game starts, matching JWT_EXPIRATION_MINUTES's own short-lived-token intent. RoomApiClient
    /// reads Token to attach "Authorization: Bearer ..." to every room call; RoomManager reads PlayerId
    /// as its own stable identity instead of whatever a room-create/join response used to assign.
    /// </summary>
    public static class AuthSession
    {
        public static string Token { get; private set; }
        public static string PlayerId { get; private set; }
        public static string Username { get; private set; }

        public static bool IsLoggedIn => !string.IsNullOrEmpty(Token) && !string.IsNullOrEmpty(PlayerId);

        public static void SetSession(AuthResponse response)
        {
            Token = response?.token;
            Username = response?.user != null ? response.user.username : null;
            PlayerId = response?.user != null ? response.user.id : null;
        }

        public static void Clear()
        {
            Token = null;
            PlayerId = null;
            Username = null;
        }
    }
}
