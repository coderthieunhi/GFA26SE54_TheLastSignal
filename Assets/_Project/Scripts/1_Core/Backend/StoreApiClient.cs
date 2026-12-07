using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// WF-01 F-04: client HTTP cho /api/store/**. Cùng pattern UnityWebRequest + async/await như
    /// RoomApiClient/MatchmakingApiClient, và cũng tự gắn "Authorization: Bearer ..." từ
    /// AuthSession.Token - mọi endpoint store đều yêu cầu JWT (xem StoreController).
    /// </summary>
    public class StoreApiClient
    {
        private readonly string baseUrl;
        private readonly int timeoutSeconds;

        public StoreApiClient(string baseUrl = "http://localhost:8080", int timeoutSeconds = 10)
        {
            this.baseUrl = (baseUrl ?? "http://localhost:8080").TrimEnd('/');
            this.timeoutSeconds = Mathf.Max(1, timeoutSeconds);
        }

        /// <summary>GET /api/store/skins</summary>
        public async Task<System.Collections.Generic.List<SkinDto>> GetCatalogAsync()
        {
            string url = $"{baseUrl}/api/store/skins";
            SkinListApiResponse response = await SendRequestAsync<SkinListApiResponse>(url, "GET", null);
            return response.data ?? new System.Collections.Generic.List<SkinDto>();
        }

        /// <summary>POST /api/store/checkout</summary>
        public async Task<CheckoutResponseDto> CheckoutAsync(string skinId)
        {
            string url = $"{baseUrl}/api/store/checkout";
            string body = JsonUtility.ToJson(new CheckoutRequest { skinId = skinId });
            CheckoutApiResponse response = await SendRequestAsync<CheckoutApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>GET /api/store/transactions/{transactionId}</summary>
        public async Task<PaymentTransactionDto> GetTransactionAsync(string transactionId)
        {
            string url = $"{baseUrl}/api/store/transactions/{Uri.EscapeDataString(transactionId)}";
            PaymentTransactionApiResponse response = await SendRequestAsync<PaymentTransactionApiResponse>(url, "GET", null);
            return response.data;
        }

        /// <summary>POST /api/store/skins/{skinId}/equip</summary>
        public async Task EquipAsync(string skinId)
        {
            string url = $"{baseUrl}/api/store/skins/{Uri.EscapeDataString(skinId)}/equip";
            await SendRequestAsync<BaseApiResponse>(url, "POST", null);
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
                Debug.LogWarning($"[StoreApiClient] Connection error to {baseUrl}: {request.error}");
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
                        ? GameLocalization.Text("Vui lòng đăng nhập để mở cửa hàng.", "Please sign in to access the store.")
                        : GameLocalization.LocalizeFriendlyServerError((int)statusCode,
                            "Không thể xử lý yêu cầu cửa hàng. Vui lòng thử lại.",
                            "Store request failed. Please try again."));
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
                Debug.LogWarning($"[StoreApiClient] Failed to parse server response: {ex.Message}");
                throw new RoomApiException(statusCode, ex.Message,
                    GameLocalization.Text("Phản hồi từ máy chủ không hợp lệ.", "Invalid response from server."));
            }
        }
    }
}
