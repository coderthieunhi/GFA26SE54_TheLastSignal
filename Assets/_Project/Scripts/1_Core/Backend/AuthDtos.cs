using System;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-01 RF-01: mirrors the backend's RegisterRequest/LoginRequest/AuthResponse/UserDto
    /// exactly (field names matter - JsonUtility matches by name, unlike Newtonsoft). Dates/UUIDs/enums
    /// stay plain strings here for the same reason RoomDto.status/createdAt already do - JsonUtility
    /// doesn't deserialize DateTime/enum fields reliably from Jackson's ISO-string/name output.
    /// </summary>
    [Serializable]
    public class RegisterRequest
    {
        public string username;
        public string email;
        public string password;
    }

    [Serializable]
    public class LoginRequest
    {
        public string username;
        public string password;
    }

    [Serializable]
    public class UserDto
    {
        public string id;
        public string username;
        public string email;
        public string role;
        public bool enabled;
        public string createdAt;
    }

    [Serializable]
    public class AuthResponse
    {
        public string token;
        public string tokenType;
        public string expiresAt;
        public string refreshToken;
        public string refreshExpiresAt;
        public UserDto user;
    }

    [Serializable]
    public class RefreshTokenRequest
    {
        public string refreshToken;
    }

    [Serializable]
    public class AuthApiResponse : BaseApiResponse
    {
        public AuthResponse data;
    }

    [Serializable]
    public class UserApiResponse : BaseApiResponse
    {
        public UserDto data;
    }
}
