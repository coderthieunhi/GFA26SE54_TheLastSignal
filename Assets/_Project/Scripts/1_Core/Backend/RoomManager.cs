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
        public event Action<GameSessionDto> OnActiveMatchChanged;

        public GameSessionDto ActiveRejoinSession { get; private set; }

        private RoomApiClient apiClient;
        private RoomSseClient sseClient;
        private Coroutine pollCoroutine;
        private bool isStartingMatch = false;
        private float nextSseReconnectTime = 0f;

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
            sseClient = new RoomSseClient();
            sseClient.OnRoomUpdated += HandleSseRoomUpdated;
            sseClient.OnRoomClosed += HandleSseRoomClosed;
            sseClient.OnDisconnected += HandleSseDisconnected;
        }

        private void Update()
        {
            if (sseClient == null) return;
            sseClient.PumpEvents();

            if (IsInRoom && !isStartingMatch && !sseClient.IsConnected && Time.unscaledTime >= nextSseReconnectTime)
            {
                nextSseReconnectTime = Time.unscaledTime + 10f;
                _ = ReconnectSseWithFreshTokenAsync(CurrentRoomCode);
            }
        }

        private async Task ReconnectSseWithFreshTokenAsync(string roomCode)
        {
            await AuthSession.EnsureValidTokenAsync(backendUrl);
            if (this == null || !IsInRoom || isStartingMatch || !string.Equals(CurrentRoomCode, roomCode, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            sseClient?.Connect(backendUrl, roomCode);
        }

        private void OnDestroy()
        {
            StopPolling();
            if (sseClient != null)
            {
                sseClient.OnRoomUpdated -= HandleSseRoomUpdated;
                sseClient.OnRoomClosed -= HandleSseRoomClosed;
                sseClient.OnDisconnected -= HandleSseDisconnected;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnApplicationQuit()
        {
            if (apiClient != null && IsInRoom && CurrentRoom != null && !CurrentRoom.IsInMatch && !isStartingMatch)
            {
                // Chỉ rời phòng chờ WAITING khi tắt game; giữ nguyên trận IN_MATCH để có thể Rejoin.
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

        private const string LastRoomCodePrefKeyPrefix = "TLS_LastRoomCode";

        private static string GetLastRoomCodePrefKey()
        {
            string playerId = AuthSession.PlayerId;
            return string.IsNullOrWhiteSpace(playerId)
                ? LastRoomCodePrefKeyPrefix
                : $"{LastRoomCodePrefKeyPrefix}_{playerId}";
        }

        private static void SaveLastRoomCode(string roomCode)
        {
            if (string.IsNullOrWhiteSpace(roomCode)) return;
            PlayerPrefs.SetString(GetLastRoomCodePrefKey(), roomCode.Trim().ToUpperInvariant());
            PlayerPrefs.Save();
        }

        private static void ClearLastRoomCode()
        {
            string key = GetLastRoomCodePrefKey();
            if (PlayerPrefs.HasKey(key))
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        /// <summary>
        /// Rời phòng hiện tại (hoặc phòng cũ còn sót trên server/PlayerPrefs trước khi Quick Match).
        /// </summary>
        public async Task<bool> LeaveStaleRoomIfAnyAsync()
        {
            if (IsInRoom)
            {
                return await LeaveRoomAsync();
            }

            if (AuthSession.IsLoggedIn)
            {
                if (apiClient == null) apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
                try
                {
                    await apiClient.LeaveCurrentRoomAsync();
                }
                catch (Exception ex)
                {
                    Debug.Log($"[RoomManager] Bỏ qua lỗi leave-current: {ex.Message}");
                }
            }

            string key = GetLastRoomCodePrefKey();
            string staleCode = PlayerPrefs.GetString(key, string.Empty);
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
        /// Chuyển đổi chế độ Công khai (Quick Match có thể ghép vào) / Riêng tư (chỉ vào bằng mã).
        /// </summary>
        public async Task<bool> ToggleRoomPrivacyAsync()
        {
            if (!IsInRoom || !IsHost)
            {
                OnError?.Invoke(GameLocalization.Text("Chỉ chủ phòng mới có thể đổi chế độ phòng.", "Only the host can change room privacy."));
                return false;
            }

            bool targetPrivate = !CurrentRoom.privateRoom;
            try
            {
                RoomDto updated = await apiClient.SetRoomPrivacyAsync(CurrentRoomCode, targetPrivate);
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
                Debug.LogWarning($"[RoomManager] ToggleRoomPrivacyAsync error: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể đổi chế độ phòng. Vui lòng thử lại.", "Could not change room privacy. Please try again."));
                return false;
            }
        }

        public void ClearActiveRejoinSession()
        {
            if (ActiveRejoinSession == null) return;
            ActiveRejoinSession = null;
            OnActiveMatchChanged?.Invoke(null);
        }

        /// <summary>
        /// Kiểm tra trận đấu đang diễn ra mà tài khoản này có thể quay lại (silent khi không có hoặc server chưa hỗ trợ).
        /// </summary>
        public async Task<GameSessionDto> RefreshActiveMatchAsync()
        {
            if (!AuthSession.IsLoggedIn)
            {
                ClearActiveRejoinSession();
                return null;
            }

            if (apiClient == null)
            {
                apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
            }

            try
            {
                GameSessionDto active = await apiClient.GetActiveMatchAsync();
                ActiveRejoinSession = (active != null && active.IsValid) ? active : null;
                OnActiveMatchChanged?.Invoke(ActiveRejoinSession);
                return ActiveRejoinSession;
            }
            catch (Exception ex)
            {
                Debug.Log($"[RoomManager] Bỏ qua kiểm tra trận đang chạy: {ex.Message}");
                return ActiveRejoinSession;
            }
        }

        /// <summary>
        /// Xin token kết nối lại và kích hoạt OnMatchStarting để vào lại Dedicated Server đang chạy.
        /// </summary>
        public async Task<bool> RejoinActiveMatchAsync()
        {
            if (!RequireLoggedIn()) return false;

            if (apiClient == null)
            {
                apiClient = new RoomApiClient(backendUrl, requestTimeoutSeconds);
            }

            StopPolling();
            if (IsInRoom && CurrentRoom != null && CurrentRoom.IsWaiting)
            {
                await LeaveRoomAsync();
            }

            try
            {
                GameSessionDto session = await apiClient.RejoinActiveMatchAsync();
                if (session == null || !session.IsValid || string.IsNullOrEmpty(session.yourJoinToken))
                {
                    ClearActiveRejoinSession();
                    OnError?.Invoke(GameLocalization.Text("Không tìm thấy trận đấu đang diễn ra để quay lại.", "No active match found to rejoin."));
                    return false;
                }

                LocalPlayerId = AuthSession.PlayerId;
                LocalDisplayName = !string.IsNullOrWhiteSpace(AuthSession.Username) ? AuthSession.Username : LocalDisplayName;
                isStartingMatch = true;
                CurrentRoom = new RoomDto
                {
                    roomCode = session.roomCode,
                    status = "IN_MATCH",
                    serverHost = session.serverHost,
                    serverPort = session.serverPort,
                    sessionId = session.sessionId,
                    yourJoinToken = session.yourJoinToken
                };

                ClearActiveRejoinSession();
                Debug.Log($"[RoomManager] Rejoin trận đang chạy thành công! Phòng {session.roomCode} -> {session.serverHost}:{session.serverPort}");
                OnMatchStarting?.Invoke(CurrentRoom);
                return true;
            }
            catch (RoomApiException ex)
            {
                isStartingMatch = false;
                if (ex.StatusCode == 404)
                {
                    ClearActiveRejoinSession();
                }
                OnError?.Invoke(ex.StatusCode == 404
                    ? GameLocalization.Text("Trận đấu trước đó đã kết thúc.", "The previous match has already ended.")
                    : ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                isStartingMatch = false;
                Debug.LogWarning($"[RoomManager] RejoinActiveMatchAsync error: {ex.Message}");
                OnError?.Invoke(GameLocalization.Text("Không thể kết nối lại trận đấu. Vui lòng thử lại.", "Could not reconnect to match. Please try again."));
                return false;
            }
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
            if (sseClient != null && !string.IsNullOrEmpty(CurrentRoomCode))
            {
                nextSseReconnectTime = Time.unscaledTime + 10f;
                sseClient.Connect(backendUrl, CurrentRoomCode);
            }
            pollCoroutine = StartCoroutine(PollRoomRoutine());
        }

        private void StopPolling()
        {
            sseClient?.Disconnect();
            if (pollCoroutine != null)
            {
                StopCoroutine(pollCoroutine);
                pollCoroutine = null;
            }
        }

        private void HandleSseRoomUpdated(RoomDto freshRoom)
        {
            if (!IsInRoom || isStartingMatch) return;
            ApplyIncomingRoomState(freshRoom);
        }

        private void HandleSseRoomClosed()
        {
            if (!IsInRoom || isStartingMatch) return;
            Debug.LogWarning("[RoomManager] Phòng đã bị đóng bởi máy chủ (SSE).");
            StopPolling();
            ClearLastRoomCode();
            CurrentRoom = null;
            LocalPlayerId = null;
            OnError?.Invoke(GameLocalization.Text("Phòng đã đóng hoặc chủ phòng đã giải tán phòng.", "The room was closed or disbanded by the host."));
            OnRoomLeft?.Invoke();
        }

        private void HandleSseDisconnected()
        {
            nextSseReconnectTime = Time.unscaledTime + 8f;
        }

        private bool ApplyIncomingRoomState(RoomDto freshRoom)
        {
            if (freshRoom == null) return true;

            CurrentRoom = freshRoom;

            if (freshRoom.IsClosed)
            {
                Debug.LogWarning("[RoomManager] Phòng đã bị đóng bởi máy chủ.");
                StopPolling();
                ClearLastRoomCode();
                CurrentRoom = null;
                LocalPlayerId = null;
                OnError?.Invoke(GameLocalization.Text("Phòng đã đóng hoặc chủ phòng đã giải tán phòng.", "The room was closed or disbanded by the host."));
                OnRoomLeft?.Invoke();
                return false;
            }

            if (freshRoom.IsInMatch)
            {
                if (string.IsNullOrWhiteSpace(freshRoom.yourJoinToken) && apiClient != null && !string.IsNullOrWhiteSpace(freshRoom.roomCode))
                {
                    Debug.Log("[RoomManager] SSE báo IN_MATCH nhưng thiếu yourJoinToken — đang lấy token riêng từ REST.");
                    _ = FetchTokenizedRoomAndStartAsync(freshRoom.roomCode);
                    return true;
                }
                Debug.Log($"[RoomManager] Phát hiện trận đấu đã bắt đầu! Máy chủ: {freshRoom.serverHost}:{freshRoom.serverPort}");
                isStartingMatch = true;
                StopPolling();
                OnMatchStarting?.Invoke(freshRoom);
                return false;
            }

            bool stillInRoom = freshRoom.players != null &&
                freshRoom.players.Exists(p => string.Equals(p.playerId, LocalPlayerId, StringComparison.OrdinalIgnoreCase));
            if (!stillInRoom)
            {
                Debug.LogWarning("[RoomManager] Bạn đã bị kick khỏi phòng.");
                StopPolling();
                ClearLastRoomCode();
                CurrentRoom = null;
                LocalPlayerId = null;
                OnError?.Invoke(GameLocalization.Text("Chủ phòng đã mời bạn rời khỏi phòng.", "You were removed from the room by the host."));
                OnRoomLeft?.Invoke();
                return false;
            }

            OnRoomUpdated?.Invoke(CurrentRoom);
            return true;
        }

        private async Task FetchTokenizedRoomAndStartAsync(string roomCode)
        {
            if (isStartingMatch || apiClient == null) return;
            try
            {
                RoomDto tokenized = await apiClient.GetRoomAsync(roomCode);
                if (this == null || isStartingMatch || !IsInRoom || tokenized == null) return;
                if (tokenized.IsInMatch && !string.IsNullOrWhiteSpace(tokenized.yourJoinToken))
                {
                    CurrentRoom = tokenized;
                    isStartingMatch = true;
                    StopPolling();
                    OnMatchStarting?.Invoke(tokenized);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomManager] Không thể lấy token trận đấu sau SSE IN_MATCH: {ex.Message}");
            }
        }

        private IEnumerator PollRoomRoutine()
        {
            int consecutiveErrors = 0;

            while (IsInRoom && !isStartingMatch)
            {
                // Relax periodic HTTP keepalive polling when SSE real-time push is actively streaming
                float waitDuration = (sseClient != null && sseClient.IsConnected)
                    ? Mathf.Max(5f, pollIntervalSeconds * 3f)
                    : pollIntervalSeconds;
                yield return new WaitForSeconds(waitDuration);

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
                if (!ApplyIncomingRoomState(task.Result))
                {
                    yield break;
                }
            }
        }
    }
}
