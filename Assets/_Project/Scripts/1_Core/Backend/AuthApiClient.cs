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
            this.baseUrl = (baseUrl ?? "http://localhost:8080").TrimEnd('/');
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
                throw new RoomApiException(0, request.error,
                    $"Không thể kết nối đến máy chủ Backend ({request.error}). Vui lòng kiểm tra server tại {baseUrl}.");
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
                        // Bỏ qua lỗi parse JSON lỗi
                    }
                }

                string friendlyMessage = !string.IsNullOrEmpty(backendMessage)
                    ? backendMessage
                    : $"Lỗi xác thực (HTTP {statusCode}).";
                throw new RoomApiException(statusCode, backendMessage, friendlyMessage);
            }

            try
            {
                T responseObj = JsonUtility.FromJson<T>(responseText);
                if (responseObj == null || !responseObj.success)
                {
                    string msg = responseObj != null ? responseObj.message : "Dữ liệu trả về không hợp lệ";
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
                throw new RoomApiException(statusCode, ex.Message, "Không thể giải mã phản hồi JSON từ máy chủ.");
            }
        }
    }
}
