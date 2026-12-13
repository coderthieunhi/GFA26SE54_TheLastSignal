using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-01 RF-01: client HTTP cho /api/v1/auth/register và /login. Cùng pattern với
    /// RoomApiClient (UnityWebRequest + async/await, JsonUtility) nhưng tách riêng vì đây là một
    /// resource hoàn toàn khác (tài khoản, không phải phòng) với vòng đời khác (gọi một lần khi vào
    /// game, không polling).
    /// </summary>
    public class AuthApiClient
    {
        private readonly string baseUrl;
        private readonly int timeoutSeconds;

        public AuthApiClient(string baseUrl = "http://localhost:8080", int timeoutSeconds = 5)
        {
            string trimmed = string.IsNullOrWhiteSpace(baseUrl) ? "http://localhost:8080" : baseUrl.Trim();
            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "http://" + trimmed;
            }
            this.baseUrl = trimmed.TrimEnd('/');
            this.timeoutSeconds = Mathf.Max(1, timeoutSeconds);
        }

        /// <summary>POST /api/v1/auth/register</summary>
        public async Task<UserDto> RegisterAsync(string username, string email, string password)
        {
            string url = $"{baseUrl}/api/v1/auth/register";
            string body = JsonUtility.ToJson(new RegisterRequest { username = username, email = email, password = password });
            UserApiResponse response = await SendRequestAsync<UserApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>POST /api/v1/auth/login</summary>
        public async Task<AuthResponse> LoginAsync(string username, string password)
        {
            string url = $"{baseUrl}/api/v1/auth/login";
            string body = JsonUtility.ToJson(new LoginRequest { username = username, password = password });
            AuthApiResponse response = await SendRequestAsync<AuthApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>POST /api/v1/auth/refresh</summary>
        public async Task<AuthResponse> RefreshAsync(string refreshToken)
        {
            string url = $"{baseUrl}/api/v1/auth/refresh";
            string body = JsonUtility.ToJson(new RefreshTokenRequest { refreshToken = refreshToken });
            AuthApiResponse response = await SendRequestAsync<AuthApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>POST /api/v1/auth/logout</summary>
        public async Task LogoutAsync(string refreshToken)
        {
            string url = $"{baseUrl}/api/v1/auth/logout";
            string body = string.IsNullOrWhiteSpace(refreshToken)
                ? "{}"
                : JsonUtility.ToJson(new RefreshTokenRequest { refreshToken = refreshToken });
            await SendRequestAsync<BaseApiResponse>(url, "POST", body);
        }

        private async Task<T> SendRequestAsync<T>(string url, string method, string jsonBody) where T : BaseApiResponse
        {
            using UnityWebRequest request = new UnityWebRequest(url, method);
            if (!string.IsNullOrEmpty(jsonBody))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            }
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.timeout = timeoutSeconds;

            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                await Task.Yield();
            }

            string responseText = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;
            long statusCode = request.responseCode;

            if (request.result == UnityWebRequest.Result.ConnectionError)
            {
                Debug.LogWarning($"[AuthApiClient] Connection error to {baseUrl}: {request.error}");
                throw new RoomApiException(0, request.error,
                    GameLocalization.LocalizeFriendlyServerError(0,
                        "Không thể kết nối tới máy chủ. Vui lòng kiểm tra kết nối mạng.",
                        "Could not connect to the server. Please check your connection."));
            }

            if (request.result == UnityWebRequest.Result.ProtocolError || statusCode >= 400)
            {
                string backendMessage = string.Empty;
                if (!string.IsNullOrEmpty(responseText))
                {
                    try
                    {
                        BaseApiResponse errObj = JsonUtility.FromJson<BaseApiResponse>(responseText);
                        if (errObj != null && !string.IsNullOrEmpty(errObj.message))
                        {
                            backendMessage = errObj.message;
                        }
                    }
                    catch
                    {
                        // Ignore malformed error body
                    }
                }

                string friendlyMessage = !string.IsNullOrEmpty(backendMessage)
                    ? backendMessage
                    : GameLocalization.LocalizeFriendlyServerError((int)statusCode,
                        "Xác thực tài khoản thất bại. Vui lòng thử lại.",
                        "Authentication failed. Please try again.");
                throw new RoomApiException(statusCode, backendMessage, friendlyMessage);
            }

            try
            {
                T responseObj = JsonUtility.FromJson<T>(responseText);
                if (responseObj == null || !responseObj.success)
                {
                    string msg = responseObj != null ? responseObj.message : GameLocalization.Text("Phản hồi từ máy chủ không hợp lệ.", "Invalid response from server.");
                    throw new RoomApiException(statusCode, msg, msg);
                }
                return responseObj;
            }
            catch (RoomApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AuthApiClient] Failed to parse server response: {ex.Message}");
                throw new RoomApiException(statusCode, ex.Message,
                    GameLocalization.Text("Phản hồi từ máy chủ không hợp lệ.", "Invalid response from server."));
            }
        }
    }
}
