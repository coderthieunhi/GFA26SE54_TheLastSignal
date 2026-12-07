using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-03: client HTTP cho /api/matchmaking/queue/**. Cùng pattern UnityWebRequest +
    /// async/await như RoomApiClient/AuthApiClient, và cũng tự gắn "Authorization: Bearer ..." từ
    /// AuthSession.Token - mọi endpoint matchmaking đều yêu cầu JWT (xem MatchmakingController).
    /// </summary>
    public class MatchmakingApiClient
    {
        private readonly string baseUrl;
        private readonly int timeoutSeconds;

        public MatchmakingApiClient(string baseUrl = "http://localhost:8080", int timeoutSeconds = 5)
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

        /// <summary>POST /api/matchmaking/queue</summary>
        public async Task<MatchmakingTicketDto> JoinQueueAsync(string displayName)
        {
            string url = $"{baseUrl}/api/matchmaking/queue";
            string body = JsonUtility.ToJson(new JoinQueueRequest { displayName = displayName });
            MatchmakingTicketApiResponse response = await SendRequestAsync<MatchmakingTicketApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>GET /api/matchmaking/queue/{ticketId}</summary>
        public async Task<MatchmakingTicketDto> GetTicketAsync(string ticketId)
        {
            string url = $"{baseUrl}/api/matchmaking/queue/{Uri.EscapeDataString(ticketId)}";
            MatchmakingTicketApiResponse response = await SendRequestAsync<MatchmakingTicketApiResponse>(url, "GET", null);
            return response.data;
        }

        /// <summary>POST /api/matchmaking/queue/{ticketId}/cancel</summary>
        public async Task<MatchmakingTicketDto> CancelTicketAsync(string ticketId)
        {
            string url = $"{baseUrl}/api/matchmaking/queue/{Uri.EscapeDataString(ticketId)}/cancel";
            MatchmakingTicketApiResponse response = await SendRequestAsync<MatchmakingTicketApiResponse>(url, "POST", null);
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
            if (!string.IsNullOrEmpty(AuthSession.Token))
            {
                request.SetRequestHeader("Authorization", "Bearer " + AuthSession.Token);
            }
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
                Debug.LogWarning($"[MatchmakingApiClient] Connection error to {baseUrl}: {request.error}");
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
                    : (statusCode == 401
                        ? GameLocalization.Text("Vui lòng đăng nhập để tìm trận.", "Please sign in to join matchmaking.")
                        : GameLocalization.LocalizeFriendlyServerError((int)statusCode,
                            "Không thể tìm trận lúc này. Vui lòng thử lại.",
                            "Unable to join matchmaking right now. Please try again."));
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
                Debug.LogWarning($"[MatchmakingApiClient] Failed to parse server response: {ex.Message}");
                throw new RoomApiException(statusCode, ex.Message,
                    GameLocalization.Text("Phản hồi từ máy chủ không hợp lệ.", "Invalid response from server."));
            }
        }
    }
}
