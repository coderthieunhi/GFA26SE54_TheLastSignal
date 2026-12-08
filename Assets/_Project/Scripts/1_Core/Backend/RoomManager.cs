using System;
using System.Collections;
using System.Threading.Tasks;
using UnityEngine;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Điều phối phiên phòng chờ (Lobby Session Manager):
    /// - Quản lý trạng thái phòng hiện tại, thông tin người chơi cục bộ.
    /// - Thực hiện Polling định kỳ để đồng bộ trạng thái phòng từ Backend.
    /// - Phát các sự kiện cho UI lắng nghe và cập nhật.
    /// - Tự động dọn dẹp khi thoát phòng hoặc tắt ứng dụng.
    /// </summary>
    public class RoomManager : MonoBehaviour
    {
        public static RoomManager Instance { get; private set; }

        public const string DefaultOnlineBackendUrl = "https://103-77-242-55.nip.io";

        [Header("Backend Connection")]
        [SerializeField] private string backendUrl = DefaultOnlineBackendUrl;
        [SerializeField] private float pollIntervalSeconds = 1.5f;
        [SerializeField] private int requestTimeoutSeconds = 5;

        public const string BackendUrlPrefKey = "TLS_BackendUrl";

        public string BackendUrl
        {
            get => backendUrl;
            set
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    string formatted = value.Trim();
                    if (!formatted.StartsWith("http://") && !formatted.StartsWith("https://"))
                    {
                        formatted = "http://" + formatted;
                    }
                    backendUrl = formatted.TrimEnd('/');
                    PlayerPrefs.SetString(BackendUrlPrefKey, backendUrl);
                    PlayerPrefs.Save();
                    apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
                }
            }
        }

        public RoomDto CurrentRoom { get; private set; }
        public string CurrentRoomCode => CurrentRoom != null ? CurrentRoom.roomCode : string.Empty;
        public string LocalPlayerId { get; private set; }
        public string LocalDisplayName { get; private set; }
        public bool IsInRoom => CurrentRoom != null && !CurrentRoom.IsClosed;
        public bool IsHost => CurrentRoom != null && string.Equals(CurrentRoom.hostPlayerId, LocalPlayerId, StringComparison.OrdinalIgnoreCase);

        public bool LocalPlayerIsReady
        {
            get
            {
                if (CurrentRoom == null || CurrentRoom.players == null) return false;
                PlayerDto p = CurrentRoom.players.Find(x => string.Equals(x.playerId, LocalPlayerId, StringComparison.OrdinalIgnoreCase));
                return p != null && p.isReady;
            }
        }

        // Sự kiện thông báo cho UI và các hệ thống khác
        public event Action<RoomDto> OnRoomJoined;
        public event Action<RoomDto> OnRoomUpdated;
        public event Action<RoomDto> OnMatchStarting;
        public event Action OnRoomLeft;
        public event Action<string> OnError;

        private RoomApiClient apiClient;
        private Coroutine pollCoroutine;
        private bool isStartingMatch = false;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            if (PlayerPrefs.HasKey(BackendUrlPrefKey))
            {
                string savedUrl = PlayerPrefs.GetString(BackendUrlPrefKey);
                if (!string.IsNullOrWhiteSpace(savedUrl) &&
                    savedUrl.IndexOf("localhost", StringComparison.OrdinalIgnoreCase) < 0 &&
                    savedUrl.IndexOf("127.0.0.1", StringComparison.OrdinalIgnoreCase) < 0 &&
                    savedUrl.IndexOf("100.124.99.89", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    backendUrl = savedUrl;
                }
            }
            if (string.IsNullOrWhiteSpace(backendUrl))
            {
                backendUrl = DefaultOnlineBackendUrl;
            }
            PlayerPrefs.SetString(BackendUrlPrefKey, backendUrl);
            PlayerPrefs.SetString("TLS_LastBackendUrl", backendUrl);
            PlayerPrefs.Save();

            apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
        }

        private void OnDestroy()
        {
            StopPolling();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnApplicationQuit()
        {
            if (IsInRoom)
            {
                // Đồng bộ hủy phòng nhanh khi tắt game
                _ = apiClient.LeaveRoomAsync(CurrentRoomCode);
            }
        }

        /// <summary>
        /// WF-01 F-01 RF-01: must be logged in (AuthSession.IsLoggedIn) before any room call - every
        /// /api/rooms/** endpoint now requires a JWT (see RoomApiClient's Authorization header).
        /// </summary>
        private bool RequireLoggedIn()
        {
            if (AuthSession.IsLoggedIn) return true;
            OnError?.Invoke(GameLocalization.Text("Vui lòng đăng nhập để tạo hoặc tham gia phòng.", "Please sign in before creating or joining a room."));
            return false;
        }

        /// <summary>
        /// Tạo phòng mới với tên hiển thị của Host.
        /// </summary>
        public async Task<bool> CreateRoomAsync(string displayName)
        {
            if (!RequireLoggedIn()) return false;

            if (string.IsNullOrWhiteSpace(displayName))
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng nhập tên hiển thị.", "Please enter a display name."));
                return false;
            }

            try
            {
                LocalDisplayName = displayName.Trim();
                RoomDto room = await apiClient.CreateRoomAsync(LocalDisplayName);

                CurrentRoom = room;
                LocalPlayerId = AuthSession.PlayerId;
                isStartingMatch = false;
                SaveLastRoomCode(CurrentRoomCode);

                Debug.Log($"[RoomManager] Tạo phòng thành công! Mã phòng: {CurrentRoomCode}, HostPlayerId: {LocalPlayerId}");
                OnRoomJoined?.Invoke(CurrentRoom);

                StartPolling();
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[RoomManager] Tạo phòng thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RoomManager] Lỗi hệ thống khi tạo phòng: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể tạo phòng. Vui lòng thử lại.", "Could not create room. Please try again."));
                return false;
            }
        }

        /// <summary>
        /// Tham gia vào phòng có sẵn bằng mã phòng.
        /// </summary>
        public async Task<bool> JoinRoomAsync(string roomCode, string displayName)
        {
            if (!RequireLoggedIn()) return false;

            if (string.IsNullOrWhiteSpace(displayName))
            {
                OnError?.Invoke(GameLocalization.Text("Vui lòng nhập tên hiển thị.", "Please enter a display name."));
                return false;
            }

            if (string.IsNullOrWhiteSpace(roomCode) || roomCode.Trim().Length != 6)
            {
                OnError?.Invoke(GameLocalization.Text("Mã phòng phải gồm 6 ký tự.", "Room code must be 6 characters."));
                return false;
            }

            try
            {
                LocalDisplayName = displayName.Trim();
                string cleanCode = roomCode.Trim().ToUpperInvariant();

                RoomDto room = await apiClient.JoinRoomAsync(cleanCode, LocalDisplayName);

                CurrentRoom = room;
                LocalPlayerId = AuthSession.PlayerId;

                isStartingMatch = false;
                SaveLastRoomCode(CurrentRoomCode);
                Debug.Log($"[RoomManager] Tham gia phòng {cleanCode} thành công! PlayerId: {LocalPlayerId}");
                OnRoomJoined?.Invoke(CurrentRoom);

                StartPolling();
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[RoomManager] Tham gia phòng thất bại: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RoomManager] Lỗi khi tham gia phòng: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể tham gia phòng. Vui lòng kiểm tra kết nối.", "Could not join room. Please check your connection."));
                return false;
            }
        }

        /// <summary>
        /// WF-01 F-03: matchmaking auto-forms a room server-side (all 4 players already joined) and
        /// just hands the client a roomCode - this attaches the EXISTING room-lobby flow (same polling,
        /// same RoomLobbyUI room panel, same ready/start) to that room, since the player is already a
        /// member and doesn't call CreateRoom/JoinRoom at all.
        /// </summary>
        public async Task<bool> AttachToMatchedRoomAsync(string roomCode)
        {
            if (!RequireLoggedIn()) return false;

            try
            {
                LocalPlayerId = AuthSession.PlayerId;
                RoomDto room = await apiClient.GetRoomAsync(roomCode);

                CurrentRoom = room;
                PlayerDto matchedSelf = room?.players != null
                    ? room.players.Find(x => string.Equals(x.playerId, LocalPlayerId, StringComparison.OrdinalIgnoreCase))
                    : null;
                LocalDisplayName = matchedSelf != null && !string.IsNullOrWhiteSpace(matchedSelf.displayName)
                    ? matchedSelf.displayName.Trim()
                    : (!string.IsNullOrWhiteSpace(AuthSession.Username) ? AuthSession.Username : LocalDisplayName);
                isStartingMatch = false;
                SaveLastRoomCode(CurrentRoomCode);

                Debug.Log($"[RoomManager] Đã vào phòng ghép trận {roomCode} thành công!");
                OnRoomJoined?.Invoke(CurrentRoom);

                StartPolling();
                return true;
            }
            catch (RoomApiException ex)
            {
                Debug.LogWarning($"[RoomManager] Không thể vào phòng ghép trận: {ex.Message}");
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RoomManager] Lỗi hệ thống khi vào phòng ghép trận: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể vào phòng ghép trận. Vui lòng thử lại.", "Could not enter matched room. Please try again."));
                return false;
            }
        }

        /// <summary>
        /// Bật/Tắt trạng thái Sẵn sàng của người chơi cục bộ.
        /// </summary>
        public async Task<bool> ToggleReadyAsync()
        {
            if (!IsInRoom)
            {
                OnError?.Invoke(GameLocalization.Text("Bạn hiện chưa ở trong phòng.", "You are not currently in a room."));
                return false;
            }

            bool newReadyState = !LocalPlayerIsReady;

            try
            {
                RoomDto updated = await apiClient.ToggleReadyAsync(CurrentRoomCode, newReadyState);
                CurrentRoom = updated;
                OnRoomUpdated?.Invoke(CurrentRoom);
                return true;
            }
            catch (RoomApiException ex)
            {
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomManager] Không thể cập nhật trạng thái sẵn sàng: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể cập nhật trạng thái sẵn sàng. Vui lòng thử lại.", "Could not update ready state. Please try again."));
                return false;
            }
        }

        private const string LastRoomCodePrefKey = "TLS_LastRoomCode";

        private static void SaveLastRoomCode(string roomCode)
        {
            if (string.IsNullOrWhiteSpace(roomCode)) return;
            PlayerPrefs.SetString(LastRoomCodePrefKey, roomCode.Trim().ToUpperInvariant());
            PlayerPrefs.Save();
        }

        private static void ClearLastRoomCode()
        {
            if (PlayerPrefs.HasKey(LastRoomCodePrefKey))
            {
                PlayerPrefs.DeleteKey(LastRoomCodePrefKey);
                PlayerPrefs.Save();
            }
        }

        /// <summary>
        /// Rời phòng hiện tại (hoặc phòng cũ còn sót trong PlayerPrefs trước khi xếp hàng Quick Match).
        /// </summary>
        public async Task<bool> LeaveStaleRoomIfAnyAsync()
        {
            if (IsInRoom)
            {
                return await LeaveRoomAsync();
            }

            string staleCode = PlayerPrefs.GetString(LastRoomCodePrefKey, string.Empty);
            if (string.IsNullOrWhiteSpace(staleCode))
            {
                return true;
            }

            ClearLastRoomCode();
            if (!AuthSession.IsLoggedIn) return true;

            try
            {
                if (apiClient == null) apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
                await apiClient.LeaveRoomAsync(staleCode);
            }
            catch (Exception ex)
            {
                Debug.Log($"[RoomManager] Bỏ qua lỗi dọn phòng cũ {staleCode}: {ex.Message}");
            }
            return true;
        }

        /// <summary>
        /// Rời phòng hiện tại.
        /// </summary>
        public async Task<bool> LeaveRoomAsync()
        {
            if (!IsInRoom)
            {
                ClearLastRoomCode();
                return true;
            }

            StopPolling();
            string codeToLeave = CurrentRoomCode;

            CurrentRoom = null;
            LocalPlayerId = null;
            ClearLastRoomCode();
            OnRoomLeft?.Invoke();

            try
            {
                if (!string.IsNullOrEmpty(codeToLeave))
                {
                    await apiClient.LeaveRoomAsync(codeToLeave);
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomManager] Lỗi khi rời phòng: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Kick một người chơi khác khỏi phòng (Chỉ dành cho Host).
        /// </summary>
        public async Task<bool> KickPlayerAsync(string targetPlayerId)
        {
            if (!IsInRoom || !IsHost)
            {
                OnError?.Invoke(GameLocalization.Text("Chỉ chủ phòng mới có quyền mời người chơi khỏi phòng.", "Only the host can remove players from the room."));
                return false;
            }

            try
            {
                RoomDto updated = await apiClient.KickPlayerAsync(CurrentRoomCode, targetPlayerId);
                CurrentRoom = updated;
                OnRoomUpdated?.Invoke(CurrentRoom);
                return true;
            }
            catch (RoomApiException ex)
            {
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomManager] KickPlayerAsync error: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể thực hiện thao tác này. Vui lòng thử lại.", "Could not remove player. Please try again."));
                return false;
            }
        }

        /// <summary>
        /// Bắt đầu trận đấu (Chỉ dành cho Host).
        /// </summary>
        public async Task<bool> StartRoomAsync()
        {
            if (!IsInRoom || !IsHost)
            {
                OnError?.Invoke(GameLocalization.Text("Chỉ chủ phòng mới có thể bắt đầu trận đấu.", "Only the host can start the match."));
                return false;
            }

            try
            {
                isStartingMatch = true;
                GameSessionDto session = await apiClient.StartRoomAsync(CurrentRoomCode);

                if (CurrentRoom != null)
                {
                    CurrentRoom.status = "IN_MATCH";
                    CurrentRoom.serverHost = session.serverHost;
                    CurrentRoom.serverPort = session.serverPort;
                    CurrentRoom.sessionId = session.sessionId;
                    CurrentRoom.yourJoinToken = session.yourJoinToken;
                }

                StopPolling();
                Debug.Log($"[RoomManager] Trận đấu đã bắt đầu! Máy chủ: {session.serverHost}:{session.serverPort}");
                OnMatchStarting?.Invoke(CurrentRoom);
                return true;
            }
            catch (RoomApiException ex)
            {
                isStartingMatch = false;
                OnError?.Invoke(ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                isStartingMatch = false;
                Debug.LogWarning($"[RoomManager] StartRoomAsync error: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể bắt đầu trận đấu. Vui lòng thử lại.", "Could not start match. Please try again."));
                return false;
            }
        }

        private void StartPolling()
        {
            StopPolling();
            pollCoroutine = StartCoroutine(PollRoomRoutine());
        }

        private void StopPolling()
        {
            if (pollCoroutine != null)
            {
                StopCoroutine(pollCoroutine);
                pollCoroutine = null;
            }
        }

        private IEnumerator PollRoomRoutine()
        {
            WaitForSeconds wait = new WaitForSeconds(pollIntervalSeconds);
            int consecutiveErrors = 0;

            while (IsInRoom && !isStartingMatch)
            {
                yield return wait;

                if (!IsInRoom || isStartingMatch) break;

                Task<RoomDto> task = apiClient.GetRoomAsync(CurrentRoomCode);
                while (!task.IsCompleted)
                {
                    yield return null;
                }

                if (!IsInRoom || isStartingMatch)
                {
                    yield break;
                }

                if (task.IsFaulted)
                {
                    consecutiveErrors++;
                    Debug.LogWarning($"[RoomManager] Polling lỗi ({consecutiveErrors} lần liên tiếp): {task.Exception?.GetBaseException().Message}");

                    if (consecutiveErrors >= 4)
                    {
                        OnError?.Invoke(GameLocalization.Text("Mất kết nối với máy chủ phòng chờ sau nhiều lần thử.", "Lost connection to lobby server after multiple retries."));
                        yield return new WaitForSeconds(3f);
                    }
                    continue;
                }

                consecutiveErrors = 0;
                RoomDto freshRoom = task.Result;

                if (freshRoom == null) continue;

                CurrentRoom = freshRoom;

                // Kiểm tra nếu phòng bị đóng
                if (freshRoom.IsClosed)
                {
                    Debug.LogWarning("[RoomManager] Phòng đã bị đóng bởi máy chủ.");
                    StopPolling();
                    CurrentRoom = null;
                    OnError?.Invoke(GameLocalization.Text("Phòng đã đóng hoặc chủ phòng đã giải tán phòng.", "The room was closed or disbanded by the host."));
                    OnRoomLeft?.Invoke();
                    yield break;
                }

                // Kiểm tra nếu trận đấu đã bắt đầu (nhận diện cho các máy Khách)
                if (freshRoom.IsInMatch)
                {
                    Debug.Log($"[RoomManager] Phát hiện trận đấu đã bắt đầu! Máy chủ: {freshRoom.serverHost}:{freshRoom.serverPort}");
                    isStartingMatch = true;
                    StopPolling();
                    OnMatchStarting?.Invoke(freshRoom);
                    yield break;
                }

                // WF-01 F-01: nếu mình không còn trong danh sách người chơi của phòng (còn WAITING,
                // nên không phải do trận đấu kết thúc) - Host đã kick mình.
                bool stillInRoom = freshRoom.players != null &&
                    freshRoom.players.Exists(p => string.Equals(p.playerId, LocalPlayerId, StringComparison.OrdinalIgnoreCase));
                if (!stillInRoom)
                {
                    Debug.LogWarning("[RoomManager] Bạn đã bị kick khỏi phòng.");
                    StopPolling();
                    CurrentRoom = null;
                    LocalPlayerId = null;
                    OnError?.Invoke(GameLocalization.Text("Chủ phòng đã mời bạn rời khỏi phòng.", "You were removed from the room by the host."));
                    OnRoomLeft?.Invoke();
                    yield break;
                }

                OnRoomUpdated?.Invoke(CurrentRoom);
            }
        }
    }
}
