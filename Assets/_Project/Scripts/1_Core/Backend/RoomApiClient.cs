using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Exception chuyên biệt khi giao tiếp với Room API của Backend.
    /// Mang theo HTTP status code và thông điệp lỗi tiếng Việt thân thiện.
    /// </summary>
    public class RoomApiException : Exception
    {
        public long StatusCode { get; }
        public string BackendMessage { get; }

        public RoomApiException(long statusCode, string backendMessage, string friendlyMessage)
            : base(friendlyMessage)
        {
            StatusCode = statusCode;
            BackendMessage = backendMessage;
        }
    }

    /// <summary>
    /// Client HTTP chuyên trách kết nối tới các endpoint /api/rooms của Spring Boot Backend.
    /// Sử dụng UnityWebRequest và async/await.
    /// </summary>
    public class RoomApiClient
    {
        private readonly string baseUrl;
        private readonly int timeoutSeconds;

        public RoomApiClient(string baseUrl = "http://localhost:8080", int timeoutSeconds = 5)
        {
            this.baseUrl = (baseUrl ?? "http://localhost:8080").TrimEnd('/');
            this.timeoutSeconds = Mathf.Max(1, timeoutSeconds);
        }

        /// <summary>
        /// Tạo phòng mới với tên hiển thị của Host: POST /api/rooms
        /// </summary>
        public async Task<RoomDto> CreateRoomAsync(string hostDisplayName)
        {
            string url = $"{baseUrl}/api/rooms";
            string body = JsonUtility.ToJson(new CreateRoomRequest { hostDisplayName = hostDisplayName });
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>
        /// Tham gia phòng bằng mã: POST /api/rooms/{roomCode}/join
        /// </summary>
        public async Task<RoomDto> JoinRoomAsync(string roomCode, string displayName)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/join";
            string body = JsonUtility.ToJson(new JoinRoomRequest { displayName = displayName });
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "POST", body);
            return response.data;
        }

        /// <summary>
        /// Lấy chi tiết thông tin phòng: GET /api/rooms/{roomCode}
        /// WF-01 F-01 RF-01: the caller's own identity (and so their own yourJoinToken once the match
        /// has started) is now resolved server-side from the JWT (Authorization header), not a
        /// client-supplied playerId query param - that param used to let anyone read anyone else's
        /// join token by just passing a different id.
        /// </summary>
        public async Task<RoomDto> GetRoomAsync(string roomCode)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}";
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "GET", null);
            return response.data;
        }

        /// <summary>
        /// Bật/Tắt trạng thái Sẵn sàng: PUT /api/rooms/{roomCode}/ready?ready=true/false
        /// </summary>
        public async Task<RoomDto> ToggleReadyAsync(string roomCode, bool ready)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/ready?ready={(ready ? "true" : "false")}";
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "PUT", null);
            return response.data;
        }

        /// <summary>
        /// Rời khỏi phòng: POST /api/rooms/{roomCode}/leave
        /// </summary>
        public async Task<RoomDto> LeaveRoomAsync(string roomCode)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/leave";
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "POST", null);
            return response.data;
        }

        /// <summary>
        /// Rời toàn bộ phòng WAITING cũ của tài khoản hiện tại (dùng trước Quick Match / tạo phòng mới):
        /// POST /api/rooms/leave-current
        /// </summary>
        public async Task LeaveCurrentRoomAsync()
        {
            string url = $"{baseUrl}/api/rooms/leave-current";
            await SendRequestAsync<BaseApiResponse>(url, "POST", null);
        }

        /// <summary>
        /// Chuyển chế độ phòng Công khai / Riêng tư (chỉ Host): PUT /api/rooms/{roomCode}/privacy
        /// </summary>
        public async Task<RoomDto> SetRoomPrivacyAsync(string roomCode, bool privateRoom)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/privacy?privateRoom={(privateRoom ? "true" : "false")}";
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "PUT", null);
            return response.data;
        }

        /// <summary>
        /// Kiểm tra xem tài khoản hiện tại có đang thuộc trận đấu đang diễn ra không: GET /api/rooms/active-match
        /// </summary>
        public async Task<GameSessionDto> GetActiveMatchAsync()
        {
            string url = $"{baseUrl}/api/rooms/active-match";
            SessionApiResponse response = await SendRequestAsync<SessionApiResponse>(url, "GET", null);
            return (response.data != null && response.data.IsValid) ? response.data : null;
        }

        /// <summary>
        /// Xin cấp joinToken mới để kết nối lại trận đấu đang diễn ra: POST /api/rooms/active-match/rejoin
        /// </summary>
        public async Task<GameSessionDto> RejoinActiveMatchAsync()
        {
            string url = $"{baseUrl}/api/rooms/active-match/rejoin";
            SessionApiResponse response = await SendRequestAsync<SessionApiResponse>(url, "POST", null);
            return response.data;
        }

        /// <summary>
        /// Bắt đầu trận đấu (Chỉ Host): POST /api/rooms/{roomCode}/start
        /// </summary>
        public async Task<GameSessionDto> StartRoomAsync(string roomCode)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/start";
            SessionApiResponse response = await SendRequestAsync<SessionApiResponse>(url, "POST", null);
            return response.data;
        }

        /// <summary>
        /// Kick một người chơi khỏi phòng (Chỉ Host): POST /api/rooms/{roomCode}/kick/{targetPlayerId}
        /// </summary>
        public async Task<RoomDto> KickPlayerAsync(string roomCode, string targetPlayerId)
        {
            string url = $"{baseUrl}/api/rooms/{Uri.EscapeDataString(roomCode.Trim().ToUpperInvariant())}/kick/{Uri.EscapeDataString(targetPlayerId)}";
            RoomApiResponse response = await SendRequestAsync<RoomApiResponse>(url, "POST", null);
            return response.data;
        }

        private async Task<T> SendRequestAsync<T>(string url, string method, string jsonBody) where T : BaseApiResponse
        {
            AuthorizedHttpClient.Response httpResp =
                await AuthorizedHttpClient.SendJsonAsync(baseUrl, url, method, jsonBody, timeoutSeconds);

            string responseText = httpResp.Body ?? string.Empty;
            long statusCode = httpResp.StatusCode;

            if (httpResp.Result == UnityWebRequest.Result.ConnectionError)
            {
                Debug.LogWarning($"[RoomApiClient] Connection error to {baseUrl}: {httpResp.Error}");
                throw new RoomApiException(0, httpResp.Error,
                    GameLocalization.LocalizeFriendlyServerError(0,
                        "Không thể kết nối tới máy chủ. Vui lòng kiểm tra kết nối mạng.",
                        "Could not connect to the server. Please check your connection."));
            }

            if (httpResp.Result == UnityWebRequest.Result.ProtocolError || statusCode >= 400)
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

                string friendlyMessage = FormatErrorMessage(statusCode, backendMessage);
                throw new RoomApiException(statusCode, backendMessage, friendlyMessage);
            }

            try
            {
                T responseObj = JsonUtility.FromJson<T>(responseText);
                if (responseObj == null || !responseObj.success)
                {
                    string msg = responseObj != null ? responseObj.message : GameLocalization.Text("Dữ liệu trả về không hợp lệ", "Invalid server response");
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
                Debug.LogWarning($"[RoomApiClient] Failed to parse server response: {ex.Message}");
                throw new RoomApiException(statusCode, ex.Message, GameLocalization.Text("Phản hồi từ máy chủ không hợp lệ.", "Invalid response from server."));
            }
        }

        private static string FormatErrorMessage(long statusCode, string backendMessage)
        {
            if (!string.IsNullOrEmpty(backendMessage))
            {
                return backendMessage;
            }

            switch (statusCode)
            {
                case 401:
                    return GameLocalization.Text("Vui lòng đăng nhập để tiếp tục.", "Please sign in to continue.");
                case 404:
                    return GameLocalization.Text("Mã phòng không tồn tại hoặc phòng đã đóng.", "Room code does not exist or the room was closed.");
                case 409:
                    return GameLocalization.Text("Phòng đã đủ người chơi hoặc trận đấu đã bắt đầu.", "Room is full or the match has already started.");
                case 400:
                    return GameLocalization.Text("Yêu cầu không hợp lệ. Vui lòng kiểm tra lại thông tin.", "Invalid request. Please check your input.");
                case 403:
                    return GameLocalization.Text("Chỉ chủ phòng mới có quyền thực hiện thao tác này.", "Only the host can perform this action.");
                case 429:
                    return GameLocalization.Text("Bạn thao tác quá nhanh, vui lòng thử lại sau vài giây.", "Too many requests. Please try again in a few seconds.");
                case 500:
                    return GameLocalization.Text("Máy chủ đang gặp sự cố. Vui lòng thử lại sau.", "Server error occurred. Please try again later.");
                default:
                    return GameLocalization.LocalizeFriendlyServerError((int)statusCode,
                        "Yêu cầu tới máy chủ thất bại. Vui lòng thử lại.",
                        "Server request failed. Please try again.");
            }
        }
    }
}
