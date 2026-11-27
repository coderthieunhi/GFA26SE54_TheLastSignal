using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Giao diện Phòng chờ (Lobby UI) kết nối trực tiếp với Spring Boot Backend:
    /// 1. Màn hình Menu: Nhập tên, Tạo phòng (nhận mã 6 ký tự), Nhập mã để Vào phòng.
    /// 2. Màn hình Phòng chờ: Hiển thị mã phòng, Copy mã, Danh sách người chơi, Ready toggle, Host Start, Rời phòng.
    /// 3. Xử lý ngoại lệ đầy đủ: Mã sai, phòng đầy, chưa ready, mất mạng, server timeout.
    /// 4. Chuyển tiếp tự động vào trận đấu khi Host bấm Start (kết nối Netcode vào Dedicated Server).
    /// </summary>
    public class RoomLobbyUI : MonoBehaviour
    {
        [Header("Backend & Network Wiring")]
        [SerializeField] private RoomManager roomManager;
        [SerializeField] private NetworkManagerExt networkManagerExt;

        [Header("Configuration")]
        [SerializeField] private bool autoBuildUiIfMissing = true;

        // UI references (tự động tạo qua code nếu để trống trong Inspector)
        private static RoomLobbyUI activeInstance;
        public static bool IsLobbyVisible => activeInstance != null && activeInstance.gameObject.activeInHierarchy;

        private GameObject menuPanel;
        private GameObject roomPanel;
        private GameObject errorBanner;
        private GameObject serverSettingsDrawer;

        private TMP_InputField nameInputField;
        private TMP_InputField serverUrlInputField;
        private TMP_InputField joinCodeInputField;
        private Button createRoomButton;
        private Button joinRoomButton;
        private TextMeshProUGUI serverSummaryText;
        private TextMeshProUGUI serverToggleBtnText;

        private TextMeshProUGUI roomCodeDisplay;
        private Button copyCodeButton;
        private TextMeshProUGUI copyButtonText;
        private TextMeshProUGUI playerCountText;
        private Transform playerListContainer;
        private Button readyButton;
        private Image readyButtonBg;
        private TextMeshProUGUI readyButtonText;
        private Button startMatchButton;
        private TextMeshProUGUI startButtonText;
        private Button leaveButton;

        private TextMeshProUGUI statusText;
        private TextMeshProUGUI roomStatusText;
        private TextMeshProUGUI errorBannerText;
        private TMP_FontAsset runtimeUiFont;

        private readonly List<GameObject> spawnedPlayerRows = new List<GameObject>();
        private Coroutine copyFeedbackCoroutine;
        private Coroutine errorBannerCoroutine;
        private bool isBusy = false;
        private bool hasStarted = false;
        private PlayerController lockedPlayer;

        private const string DisplayNamePrefKey = "TLS_PlayerDisplayName";
        private GameObject legacyLobbyPanel;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoEnsureInScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

#if UNITY_EDITOR
            // ARCHITECTURE_RULES.md Rule 7 (preserve legacy mode): lets a solo Play session skip the
            // backend-requiring RoomLobbyUI entirely and fall through to the legacy LobbyPanel +
            // GameManager.startSessionOnPlay, exactly like before RoomLobbyUI existed. See
            // "TheLastSignal/Launch Mode/Skip Online Lobby On Next Play".
            if (UnityEditor.SessionState.GetBool(EditorSkipLobbyKey, false))
            {
                Debug.Log("[RoomLobbyUI] Editor override active: skipping auto-spawn for this Play session " +
                          "(TheLastSignal/Launch Mode/Skip Online Lobby On Next Play).");
                return;
            }
#endif

            RoomLobbyUI existing = FindAnyObjectByType<RoomLobbyUI>(FindObjectsInactive.Include);
            if (existing != null) return;

            Canvas canvas = null;
            GameObject lobbyCanvasGo = GameObject.Find("LobbyCanvas");
            if (lobbyCanvasGo != null && lobbyCanvasGo.activeInHierarchy)
            {
                Canvas candidate = lobbyCanvasGo.GetComponent<Canvas>();
                if (candidate != null && candidate.isActiveAndEnabled && candidate.renderMode != RenderMode.WorldSpace)
                {
                    canvas = candidate;
                }
            }

            // Ensure an active EventSystem exists in the scene so UI buttons can receive mouse clicks and input
            if (FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>(FindObjectsInactive.Exclude) == null)
            {
                GameObject esGo = new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem));
                var inputModule = esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
                inputModule.AssignDefaultActions();
            }

            GameObject uiGo = new GameObject("RoomLobbyUI", typeof(RectTransform));
            if (canvas != null)
            {
                uiGo.transform.SetParent(canvas.transform, false);
            }
            // When no active ScreenSpace LobbyCanvas exists, BuildRuntimeUi() creates a dedicated
            // RoomLobbyCanvas cleanly instead of attaching to an arbitrary active/inactive scene Canvas.
            uiGo.AddComponent<RoomLobbyUI>();
        }

        private void Awake()
        {
            // Dedicated Server không hiển thị UI này
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            activeInstance = this;
            legacyLobbyPanel = GameObject.Find("LobbyPanel");

            if (roomManager == null)
            {
                roomManager = FindAnyObjectByType<RoomManager>();
                if (roomManager == null)
                {
                    GameObject rmGo = new GameObject("RoomManager");
                    roomManager = rmGo.AddComponent<RoomManager>();
                }
            }

            if (networkManagerExt == null)
            {
                networkManagerExt = FindAnyObjectByType<NetworkManagerExt>();
            }

            if (autoBuildUiIfMissing && menuPanel == null)
            {
                BuildRuntimeUi();
            }

            LoadSavedDisplayName();
            ShowMenuView();

            // Nếu có Legacy LobbyPanel, tạm ẩn để hiển thị RoomLobbyUI
            if (legacyLobbyPanel != null && legacyLobbyPanel.activeSelf)
            {
                legacyLobbyPanel.SetActive(false);
            }
        }

        private void OnEnable()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            activeInstance = this;
            if (hasStarted)
            {
                LockLocalPlayerControl();
            }
        }

        private void Start()
        {
            hasStarted = true;

            if (roomManager != null)
            {
                roomManager.OnRoomJoined += HandleRoomJoined;
                roomManager.OnRoomUpdated += HandleRoomUpdated;
                roomManager.OnMatchStarting += HandleMatchStarting;
                roomManager.OnRoomLeft += HandleRoomLeft;
                roomManager.OnError += HandleErrorReceived;
            }

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback += HandleNetcodeConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback += HandleNetcodeDisconnected;
            }

            if (gameObject.activeInHierarchy)
            {
                LockLocalPlayerControl();
            }
        }

        private void OnDisable()
        {
            UnlockLocalPlayerControl();
        }

        private void OnDestroy()
        {
            UnlockLocalPlayerControl();
            if (activeInstance == this)
            {
                activeInstance = null;
            }

            if (roomManager != null)
            {
                roomManager.OnRoomJoined -= HandleRoomJoined;
                roomManager.OnRoomUpdated -= HandleRoomUpdated;
                roomManager.OnMatchStarting -= HandleMatchStarting;
                roomManager.OnRoomLeft -= HandleRoomLeft;
                roomManager.OnError -= HandleErrorReceived;
            }

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= HandleNetcodeConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleNetcodeDisconnected;
            }

            if (runtimeUiFont != null)
            {
                Destroy(runtimeUiFont);
                runtimeUiFont = null;
            }
        }

        private void LockLocalPlayerControl()
        {
            if (lockedPlayer == null)
            {
                lockedPlayer = PlayerController.Local ?? FindAnyObjectByType<PlayerController>();
            }

            if (lockedPlayer != null)
            {
                lockedPlayer.SetControlEnabled(false);
            }
        }

        private void UnlockLocalPlayerControl()
        {
            if (lockedPlayer != null)
            {
                lockedPlayer.SetControlEnabled(true);
                lockedPlayer = null;
            }
        }

        // ---------------------------------------------------------------- Hành động người chơi

        /// <summary>
        /// When GameManager.startSessionOnPlay is on (the legacy default - ARCHITECTURE_RULES.md Rule 7),
        /// GameManager.Start() (DefaultExecutionOrder -100, runs before this component's own Start)
        /// already calls StartSession() locally whenever no NGO session is listening, so a playable
        /// single-player session is usually already running underneath this full-screen canvas the
        /// moment Play begins. This button also calls StartSession() itself if nothing is playing yet
        /// (GameManager.IsPlaying false) so solo play works even if that Inspector flag is off, with
        /// zero backend/room-code/network involvement either way.
        /// </summary>
        private void OnPlaySoloClicked()
        {
            Debug.Log("[RoomLobbyUI] Chơi một mình (Offline): ẩn Lobby để lộ ra session local.");
            gameObject.SetActive(false);

            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                Debug.Log("[RoomLobbyUI] Chơi một mình (Offline): chưa có session nào chạy, tự khởi động StartSession().");
                GameManager.Instance.StartSession();
            }
        }

        /// <summary>
        /// Returns from an active or finished match back to the main lobby menu cleanly,
        /// tearing down any network session if connected and locking survivor movement.
        /// </summary>
        public static void ReturnToMainMenu()
        {
            RoomLobbyUI lobby = activeInstance ?? FindAnyObjectByType<RoomLobbyUI>(FindObjectsInactive.Include);
            if (lobby == null)
            {
                return;
            }

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                NetworkManager.Singleton.Shutdown();
            }

            if (lobby.roomManager != null && lobby.roomManager.IsInRoom)
            {
                _ = lobby.roomManager.LeaveRoomAsync();
            }

            lobby.gameObject.SetActive(true);
            lobby.SetBusy(false);
            lobby.ShowMenuView();
            lobby.LockLocalPlayerControl();
        }

        private async void OnCreateRoomClicked()
        {
            if (isBusy) return;

            if (serverUrlInputField != null && !string.IsNullOrWhiteSpace(serverUrlInputField.text) && roomManager != null)
            {
                roomManager.BackendUrl = serverUrlInputField.text.Trim();
            }

            string displayName = nameInputField != null ? nameInputField.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(displayName))
            {
                ShowErrorMessage("Vui lòng nhập tên người chơi trước khi tạo phòng.");
                return;
            }

            SaveDisplayName(displayName);
            SetBusy(true, "Đang khởi tạo phòng mới...");

            bool success = await roomManager.CreateRoomAsync(displayName);
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnJoinRoomClicked()
        {
            if (isBusy) return;

            if (serverUrlInputField != null && !string.IsNullOrWhiteSpace(serverUrlInputField.text) && roomManager != null)
            {
                roomManager.BackendUrl = serverUrlInputField.text.Trim();
            }

            string displayName = nameInputField != null ? nameInputField.text.Trim() : string.Empty;
            string roomCode = joinCodeInputField != null ? joinCodeInputField.text.Trim().ToUpperInvariant() : string.Empty;

            if (string.IsNullOrEmpty(displayName))
            {
                ShowErrorMessage("Vui lòng nhập tên người chơi trước khi vào phòng.");
                return;
            }

            if (string.IsNullOrEmpty(roomCode) || roomCode.Length != 6)
            {
                ShowErrorMessage("Mã phòng phải gồm đúng 6 ký tự.");
                return;
            }

            SaveDisplayName(displayName);
            SetBusy(true, $"Đang tham gia phòng {roomCode}...");

            bool success = await roomManager.JoinRoomAsync(roomCode, displayName);
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnReadyToggleClicked()
        {
            if (isBusy || !roomManager.IsInRoom) return;

            SetBusy(true, "Đang cập nhật trạng thái...");
            await roomManager.ToggleReadyAsync();
            SetBusy(false);
        }

        private async void OnStartMatchClicked()
        {
            if (isBusy || !roomManager.IsInRoom || !roomManager.IsHost) return;

            SetBusy(true, "Đang khởi động trận đấu...");
            bool success = await roomManager.StartRoomAsync();
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnLeaveRoomClicked()
        {
            if (isBusy) return;

            SetBusy(true, "Đang rời phòng...");
            await roomManager.LeaveRoomAsync();
            SetBusy(false);
        }

        private void OnCopyCodeClicked()
        {
            string code = roomManager.CurrentRoomCode;
            if (string.IsNullOrEmpty(code)) return;

            GUIUtility.systemCopyBuffer = code;
            Debug.Log($"[RoomLobbyUI] Đã chép mã phòng vào clipboard: {code}");

            if (copyFeedbackCoroutine != null) StopCoroutine(copyFeedbackCoroutine);
            copyFeedbackCoroutine = StartCoroutine(CopyFeedbackRoutine());
        }

        private IEnumerator CopyFeedbackRoutine()
        {
            if (copyButtonText != null)
            {
                string original = copyButtonText.text;
                copyButtonText.text = "Đã chép!";
                yield return new WaitForSeconds(2f);
                copyButtonText.text = original;
            }
        }

        // ---------------------------------------------------------------- Callback từ RoomManager

        private void HandleRoomJoined(RoomDto room)
        {
            SetBusy(false);
            ShowRoomView();
            RefreshRoomView(room);
        }

        private void HandleRoomUpdated(RoomDto room)
        {
            RefreshRoomView(room);
        }

        private void HandleMatchStarting(RoomDto room)
        {
            SetBusy(true, "Trận đấu đang bắt đầu! Đang kết nối vào máy chủ...");

            string host = !string.IsNullOrEmpty(room.serverHost) ? room.serverHost : "127.0.0.1";
            ushort port = (ushort)(room.serverPort > 0 ? room.serverPort : 7777);

            Debug.Log($"[RoomLobbyUI] Kết nối vào Dedicated Game Server: {host}:{port}");

            if (string.IsNullOrEmpty(room.yourJoinToken))
            {
                Debug.LogError("[RoomLobbyUI] yourJoinToken is missing - cannot connect without a real join token.");
                ShowErrorMessage("Không nhận được mã kết nối (join token) từ máy chủ. Vui lòng thử lại.");
                SetBusy(false);
                return;
            }

            if (networkManagerExt != null)
            {
                byte[] tokenBytes = Encoding.UTF8.GetBytes(room.yourJoinToken);

                bool started = networkManagerExt.ConnectDirect(host, port, tokenBytes);
                if (!started)
                {
                    ShowErrorMessage($"Không thể kích hoạt kết nối tới {host}:{port}.");
                    SetBusy(false);
                }
            }
            else if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.StartClient();
            }
        }

        private void HandleRoomLeft()
        {
            SetBusy(false);
            ShowMenuView();
        }

        private void HandleErrorReceived(string errorMessage)
        {
            SetBusy(false);
            ShowErrorMessage(errorMessage);
        }

        private void HandleNetcodeConnected(ulong clientId)
        {
            Debug.Log($"[RoomLobbyUI] Netcode đã kết nối thành công! ClientId: {clientId}");
            // Khi đã kết nối thành công vào game, ẩn toàn bộ UI Lobby để vào game
            gameObject.SetActive(false);
        }

        private void HandleNetcodeDisconnected(ulong clientId)
        {
            Debug.LogWarning($"[RoomLobbyUI] Netcode ngắt kết nối: {clientId}");
            gameObject.SetActive(true);
            ShowErrorMessage("Đã mất kết nối tới máy chủ trận đấu.");
            SetBusy(false);
        }

        // ---------------------------------------------------------------- Quản lý giao diện

        private void ShowMenuView()
        {
            if (menuPanel != null) menuPanel.SetActive(true);
            if (roomPanel != null) roomPanel.SetActive(false);
            SetStatus(string.Empty);
        }

        private void ShowRoomView()
        {
            if (menuPanel != null) menuPanel.SetActive(false);
            if (roomPanel != null) roomPanel.SetActive(true);
            SetStatus(string.Empty);
        }

        private void RefreshRoomView(RoomDto room)
        {
            if (room == null) return;

            if (roomCodeDisplay != null)
            {
                roomCodeDisplay.text = room.roomCode;
            }

            int count = room.players != null ? room.players.Count : 0;
            if (playerCountText != null)
            {
                playerCountText.text = $"Thành viên trong phòng: {count}/{room.maxPlayers}";
            }

            // Cập nhật danh sách người chơi
            ClearSpawnedPlayerRows();
            if (playerListContainer != null && room.players != null)
            {
                string localId = roomManager.LocalPlayerId;
                for (int i = 0; i < room.players.Count; i++)
                {
                    PlayerDto p = room.players[i];
                    bool isLocal = string.Equals(p.playerId, localId, StringComparison.OrdinalIgnoreCase);
                    GameObject row = CreatePlayerRow(p, isLocal);
                    spawnedPlayerRows.Add(row);
                }
            }

            // Nút Ready
            if (readyButtonText != null)
            {
                bool isReady = roomManager.LocalPlayerIsReady;
                readyButtonText.text = isReady ? "HỦY SẴN SÀNG" : "SẴN SÀNG";
                if (readyButton != null && readyButtonBg != null)
                {
                    ApplyButtonTint(readyButton, readyButtonBg, isReady
                        ? new Color(0.56f, 0.38f, 0.12f, 1f)
                        : new Color(0.13f, 0.58f, 0.36f, 1f));
                }
            }

            // Nút Bắt đầu trận (Host)
            if (startMatchButton != null)
            {
                bool isHost = roomManager.IsHost;
                startMatchButton.gameObject.SetActive(isHost);

                if (isHost)
                {
                    bool allReady = room.players != null && room.players.Count >= 1 && room.players.TrueForAll(x => x.isReady);
                    startMatchButton.interactable = allReady && !isBusy;

                    if (startButtonText != null)
                    {
                        startButtonText.text = allReady ? "BẮT ĐẦU TRẬN" : "CHỜ SẴN SÀNG...";
                    }
                }
            }
        }

        private void ClearSpawnedPlayerRows()
        {
            for (int i = 0; i < spawnedPlayerRows.Count; i++)
            {
                if (spawnedPlayerRows[i] != null)
                {
                    Destroy(spawnedPlayerRows[i]);
                }
            }
            spawnedPlayerRows.Clear();
        }

        private GameObject CreatePlayerRow(PlayerDto p, bool isLocal)
        {
            GameObject row = new GameObject($"Row_{p.displayName}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            row.transform.SetParent(playerListContainer, false);

            LayoutElement rowLe = row.GetComponent<LayoutElement>();
            rowLe.minHeight = 40f;
            rowLe.preferredHeight = 40f;

            Image rowBg = row.GetComponent<Image>();
            rowBg.color = isLocal
                ? new Color(0.08f, 0.16f, 0.26f, 0.92f)
                : new Color(0.05f, 0.08f, 0.14f, 0.85f);

            AddOutline(row, isLocal
                ? new Color(0.22f, 0.74f, 0.97f, 0.55f)
                : new Color(0.16f, 0.25f, 0.36f, 0.45f), 1f);

            HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 4, 4);
            layout.spacing = 10f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleLeft;

            // Indicator chấm trạng thái (dùng Image thay ký tự Unicode để tránh lỗi font)
            GameObject dotGo = new GameObject("ReadyDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            dotGo.transform.SetParent(row.transform, false);
            LayoutElement dotLe = dotGo.GetComponent<LayoutElement>();
            dotLe.minWidth = 10f;
            dotLe.preferredWidth = 10f;
            dotLe.minHeight = 10f;
            dotLe.preferredHeight = 10f;
            dotGo.GetComponent<Image>().color = p.isReady
                ? new Color(0.20f, 0.85f, 0.48f, 1f)
                : new Color(0.42f, 0.49f, 0.58f, 1f);

            // Tên người chơi
            string nameStr = isLocal ? $"{p.displayName} (Bạn)" : p.displayName;
            TextMeshProUGUI nameLbl = CreateLabel(row.transform, nameStr, 0f,
                isLocal ? new Color(0.38f, 0.85f, 0.98f, 1f) : new Color(0.92f, 0.96f, 1f, 1f),
                15f, isLocal ? FontStyles.Bold : FontStyles.Normal);
            SetFlexibleWidth(nameLbl.gameObject, 1f);

            // Badge Host
            string hostBadge = p.isHost ? "[CHỦ PHÒNG]" : string.Empty;
            CreateLabel(row.transform, hostBadge, 108f, new Color(0.98f, 0.76f, 0.22f, 1f),
                12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 24f);

            // Trạng thái Ready
            string readyStr = p.isReady ? "SẴN SÀNG" : "CHỜ...";
            Color readyColor = p.isReady
                ? new Color(0.25f, 0.88f, 0.50f, 1f)
                : new Color(0.56f, 0.64f, 0.73f, 1f);
            CreateLabel(row.transform, readyStr, 92f, readyColor,
                13f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 24f);

            return row;
        }

        private void SetBusy(bool busy, string message = "")
        {
            isBusy = busy;
            if (createRoomButton != null) createRoomButton.interactable = !busy;
            if (joinRoomButton != null) joinRoomButton.interactable = !busy;
            if (readyButton != null) readyButton.interactable = !busy;
            if (leaveButton != null) leaveButton.interactable = !busy;
            if (startMatchButton != null)
            {
                bool allReady = roomManager.CurrentRoom != null &&
                                roomManager.CurrentRoom.players != null &&
                                roomManager.CurrentRoom.players.TrueForAll(x => x.isReady);
                startMatchButton.interactable = !busy && allReady;
            }

            SetStatus(busy ? message : string.Empty);
        }

        private void SetStatus(string message)
        {
            bool hasMessage = !string.IsNullOrEmpty(message);

            if (statusText != null)
            {
                statusText.text = message;
                statusText.gameObject.SetActive(hasMessage);
            }

            if (roomStatusText != null)
            {
                roomStatusText.text = message;
                roomStatusText.gameObject.SetActive(hasMessage);
            }

            if (menuPanel != null && menuPanel.activeInHierarchy)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(menuPanel.GetComponent<RectTransform>());
            }

            if (roomPanel != null && roomPanel.activeInHierarchy)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(roomPanel.GetComponent<RectTransform>());
            }
        }

        private void ShowErrorMessage(string errorMsg)
        {
            if (errorBanner == null || errorBannerText == null)
            {
                Debug.LogWarning($"[RoomLobbyUI] Lỗi: {errorMsg}");
                SetStatus($"<color=#F87171>{errorMsg}</color>");
                return;
            }

            errorBannerText.text = errorMsg;
            errorBanner.SetActive(true);

            if (errorBannerCoroutine != null) StopCoroutine(errorBannerCoroutine);
            errorBannerCoroutine = StartCoroutine(DismissErrorBannerAfterSeconds(4.5f));
        }

        private IEnumerator DismissErrorBannerAfterSeconds(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            if (errorBanner != null)
            {
                errorBanner.SetActive(false);
            }
        }

        private void SaveDisplayName(string name)
        {
            PlayerPrefs.SetString(DisplayNamePrefKey, name);
            PlayerPrefs.Save();
        }

        private void LoadSavedDisplayName()
        {
            string saved = PlayerPrefs.GetString(DisplayNamePrefKey, "Survivor_" + UnityEngine.Random.Range(100, 999));
            if (nameInputField != null)
            {
                nameInputField.text = saved;
            }

            if (serverUrlInputField != null && roomManager != null)
            {
                serverUrlInputField.text = roomManager.BackendUrl;
            }

            UpdateServerSummaryText();
        }

        private void UpdateServerSummaryText()
        {
            if (serverSummaryText == null) return;

            string currentUrl = serverUrlInputField != null && !string.IsNullOrWhiteSpace(serverUrlInputField.text)
                ? serverUrlInputField.text.Trim()
                : (roomManager != null ? roomManager.BackendUrl : "http://localhost:8080");

            serverSummaryText.text = $"Máy chủ: {currentUrl}";
        }

        private void ToggleServerSettingsDrawer()
        {
            if (serverSettingsDrawer == null) return;

            bool nextState = !serverSettingsDrawer.activeSelf;
            serverSettingsDrawer.SetActive(nextState);

            if (serverToggleBtnText != null)
            {
                serverToggleBtnText.text = nextState ? "Thu gọn" : "Đổi Server";
            }

            if (menuPanel != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(menuPanel.GetComponent<RectTransform>());
            }
        }

        // ---------------------------------------------------------------- Dựng UI bằng Code Runtime

        private void BuildRuntimeUi()
        {
            if (runtimeUiFont == null)
            {
                runtimeUiFont = ResolveVietnameseUiFont();
            }

            Canvas canvas = GetComponentInParent<Canvas>();
            if (canvas == null)
            {
                GameObject canvasGo = new GameObject("RoomLobbyCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                canvas = canvasGo.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                // Keep above HUD_Canvas (100), ShadeHUDOverlay (96), DroneHUDCanvas (95), etc.
                canvas.sortingOrder = 200;

                // Without this, CanvasScaler defaults to ConstantPixelSize (scale factor 1), so every
                // fixed-pixel size below renders tiny and blurry on anything above ~1080p/HiDPI.
                CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;

                transform.SetParent(canvasGo.transform, false);
            }

            RectTransform rootRect = GetComponent<RectTransform>();
            if (rootRect == null) rootRect = gameObject.AddComponent<RectTransform>();
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;

            // Modal full-screen backdrop scrim: tập trung thị giác và chặn click xuyên xuống game
            Image scrimImg = gameObject.GetComponent<Image>();
            if (scrimImg == null) scrimImg = gameObject.AddComponent<Image>();
            scrimImg.color = new Color(0.02f, 0.04f, 0.08f, 0.88f);
            scrimImg.raycastTarget = true;

            Color cardSurface = new Color(0.045f, 0.075f, 0.125f, 0.98f);
            Color subCardSurface = new Color(0.068f, 0.108f, 0.175f, 0.95f);
            Color borderCyan = new Color(0.22f, 0.74f, 0.97f, 0.60f);
            Color borderSubtle = new Color(0.18f, 0.34f, 0.50f, 0.65f);
            Color accentCyan = new Color(0.22f, 0.74f, 0.97f, 1f);
            Color textPrimary = new Color(0.92f, 0.96f, 1.0f, 1f);
            Color textMuted = new Color(0.58f, 0.68f, 0.79f, 1f);

            // ================= 1. MENU PANEL =================
            menuPanel = CreateModalCard("MenuPanel", transform, 560f, cardSurface, borderCyan);

            VerticalLayoutGroup menuLayout = ConfigureVerticalGroup(menuPanel, new RectOffset(28, 28, 24, 22), 12f);

            // Header
            GameObject headerBlock = CreateVerticalBlock("HeaderBlock", menuPanel.transform, 4f);
            CreateLabel(headerBlock.transform, "USS AETHELWULF  //  TRẠM ĐIỀU PHỐI PHI HÀNH ĐOÀN", 0f,
                accentCyan, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(headerBlock.transform, "THE LAST SIGNAL", 0f,
                textPrimary, 28f, FontStyles.Bold, TextAlignmentOptions.Center, 34f);
            CreateLabel(headerBlock.transform, "Chọn chế độ khởi hành trước khi tiến vào phân khu nghiên cứu", 0f,
                textMuted, 13f, FontStyles.Normal, TextAlignmentOptions.Center, 20f);

            // Thẻ 1: Chơi Đơn (Offline) - nổi bật, thao tác 1 lần bấm
            GameObject soloCard = CreateSubCard("SoloSectionCard", menuPanel.transform,
                new Color(0.055f, 0.115f, 0.145f, 0.95f), new Color(0.10f, 0.65f, 0.58f, 0.55f),
                new RectOffset(16, 16, 14, 14), 6f);

            Button soloButton = CreateStyledButton(soloCard.transform, "CHƠI MỘT MÌNH (OFFLINE)",
                new Color(0.06f, 0.56f, 0.50f, 1f), 0f, 46f, 16f);
            soloButton.onClick.AddListener(OnPlaySoloClicked);

            CreateLabel(soloCard.transform, "Vào ngay chế độ thử nghiệm cục bộ — không cần kết nối máy chủ", 0f,
                new Color(0.68f, 0.82f, 0.84f, 1f), 12f, FontStyles.Normal, TextAlignmentOptions.Center, 18f);

            // Ngăn cách Online
            CreateDividerWithLabel(menuPanel.transform, "HOẶC CHƠI CO-OP TRỰC TUYẾN", textMuted);

            // Thẻ 2: Chơi Online (Tên + Tạo phòng + Vào phòng)
            GameObject onlineCard = CreateSubCard("OnlineSectionCard", menuPanel.transform,
                subCardSurface, borderSubtle, new RectOffset(16, 16, 14, 14), 10f);

            CreateLabel(onlineCard.transform, "Tên hiển thị (Callsign):", 0f,
                textPrimary, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);

            nameInputField = CreateInputField(onlineCard.transform, "Nhập tên phi hành gia...", 24, 40f);

            createRoomButton = CreateStyledButton(onlineCard.transform, "TẠO PHÒNG MỚI (HOST)",
                new Color(0.16f, 0.44f, 0.86f, 1f), 0f, 42f, 15f);
            createRoomButton.onClick.AddListener(OnCreateRoomClicked);

            // Hàng Vào bằng mã phòng: Input 6 ký tự + nút VÀO PHÒNG cùng 1 hàng cân đối
            GameObject joinRow = new GameObject("JoinCodeRow", typeof(RectTransform), typeof(LayoutElement));
            joinRow.transform.SetParent(onlineCard.transform, false);
            LayoutElement joinRowLe = joinRow.GetComponent<LayoutElement>();
            joinRowLe.minHeight = 42f;
            joinRowLe.preferredHeight = 42f;

            HorizontalLayoutGroup joinLayout = joinRow.AddComponent<HorizontalLayoutGroup>();
            joinLayout.spacing = 10f;
            joinLayout.childControlWidth = true;
            joinLayout.childControlHeight = true;
            joinLayout.childForceExpandWidth = false;
            joinLayout.childForceExpandHeight = false;

            joinCodeInputField = CreateInputField(joinRow.transform, "MÃ PHÒNG (6 KÝ TỰ)", 6, 42f);
            SetFlexibleWidth(joinCodeInputField.gameObject, 1f);
            if (joinCodeInputField.textComponent != null)
            {
                joinCodeInputField.textComponent.alignment = TextAlignmentOptions.Center;
                joinCodeInputField.textComponent.fontStyle = FontStyles.Bold;
                joinCodeInputField.textComponent.fontSize = 16f;
            }
            if (joinCodeInputField.placeholder is TextMeshProUGUI joinPlaceholder)
            {
                joinPlaceholder.alignment = TextAlignmentOptions.Center;
                joinPlaceholder.fontSize = 14f;
            }
            joinCodeInputField.onValueChanged.AddListener(val =>
            {
                if (val == null) return;
                string upper = val.ToUpperInvariant();
                if (!string.Equals(joinCodeInputField.text, upper, StringComparison.Ordinal))
                {
                    joinCodeInputField.SetTextWithoutNotify(upper);
                }
            });
            joinCodeInputField.onSubmit.AddListener(_ => OnJoinRoomClicked());

            joinRoomButton = CreateStyledButton(joinRow.transform, "VÀO PHÒNG",
                new Color(0.13f, 0.58f, 0.36f, 1f), 175f, 42f, 15f);
            joinRoomButton.onClick.AddListener(OnJoinRoomClicked);

            // Thanh gọn hiển thị server hiện tại + nút mở cài đặt nâng cao (thu gọn mặc định)
            GameObject serverSummaryRow = new GameObject("ServerSummaryRow", typeof(RectTransform), typeof(LayoutElement));
            serverSummaryRow.transform.SetParent(menuPanel.transform, false);
            LayoutElement summaryRowLe = serverSummaryRow.GetComponent<LayoutElement>();
            summaryRowLe.minHeight = 30f;
            summaryRowLe.preferredHeight = 30f;

            HorizontalLayoutGroup summaryLayout = serverSummaryRow.AddComponent<HorizontalLayoutGroup>();
            summaryLayout.spacing = 8f;
            summaryLayout.childControlWidth = true;
            summaryLayout.childControlHeight = true;
            summaryLayout.childForceExpandWidth = false;
            summaryLayout.childForceExpandHeight = false;
            summaryLayout.childAlignment = TextAnchor.MiddleLeft;

            serverSummaryText = CreateLabel(serverSummaryRow.transform, "Máy chủ: http://localhost:8080", 0f,
                textMuted, 12f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 24f);
            SetFlexibleWidth(serverSummaryText.gameObject, 1f);

            Button toggleServerBtn = CreateStyledButton(serverSummaryRow.transform, "Đổi Server",
                new Color(0.15f, 0.21f, 0.31f, 1f), 115f, 28f, 12f);
            serverToggleBtnText = toggleServerBtn.GetComponentInChildren<TextMeshProUGUI>();
            toggleServerBtn.onClick.AddListener(ToggleServerSettingsDrawer);

            // Drawer cài đặt server (ẩn mặc định để màn hình sạch sẽ)
            serverSettingsDrawer = CreateSubCard("ServerSettingsDrawer", menuPanel.transform,
                new Color(0.04f, 0.065f, 0.11f, 0.95f), borderSubtle, new RectOffset(14, 14, 10, 10), 8f);

            CreateLabel(serverSettingsDrawer.transform, "Địa chỉ Máy chủ Backend (Spring Boot):", 0f,
                textMuted, 12f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 18f);

            serverUrlInputField = CreateInputField(serverSettingsDrawer.transform, "http://localhost:8080", 64, 36f);
            if (roomManager != null && !string.IsNullOrEmpty(roomManager.BackendUrl))
            {
                serverUrlInputField.text = roomManager.BackendUrl;
            }
            serverUrlInputField.onValueChanged.AddListener(_ => UpdateServerSummaryText());

            GameObject presetRow = new GameObject("PresetRow", typeof(RectTransform), typeof(LayoutElement));
            presetRow.transform.SetParent(serverSettingsDrawer.transform, false);
            LayoutElement presetRowLe = presetRow.GetComponent<LayoutElement>();
            presetRowLe.minHeight = 30f;
            presetRowLe.preferredHeight = 30f;

            HorizontalLayoutGroup presetLayout = presetRow.AddComponent<HorizontalLayoutGroup>();
            presetLayout.spacing = 8f;
            presetLayout.childControlWidth = true;
            presetLayout.childControlHeight = true;
            presetLayout.childForceExpandWidth = true;
            presetLayout.childForceExpandHeight = false;

            Button btnLocal = CreateStyledButton(presetRow.transform, "Local (localhost)",
                new Color(0.16f, 0.22f, 0.32f, 1f), 0f, 30f, 12f);
            btnLocal.onClick.AddListener(() =>
            {
                string url = "http://localhost:8080";
                if (serverUrlInputField != null) serverUrlInputField.text = url;
                if (roomManager != null) roomManager.BackendUrl = url;
                UpdateServerSummaryText();
            });

            Button btnTailscale = CreateStyledButton(presetRow.transform, "Tailscale (Online)",
                new Color(0.15f, 0.36f, 0.52f, 1f), 0f, 30f, 12f);
            btnTailscale.onClick.AddListener(() =>
            {
                string url = "http://100.124.99.89:8080";
                if (serverUrlInputField != null) serverUrlInputField.text = url;
                if (roomManager != null) roomManager.BackendUrl = url;
                UpdateServerSummaryText();
            });

            serverSettingsDrawer.SetActive(false);

            if (legacyLobbyPanel != null)
            {
                Button switchBtn = CreateStyledButton(menuPanel.transform, "Chuyển sang Direct / Relay Lobby",
                    new Color(0.16f, 0.20f, 0.28f, 1f), 0f, 34f, 13f);
                switchBtn.onClick.AddListener(() =>
                {
                    gameObject.SetActive(false);
                    legacyLobbyPanel.SetActive(true);
                });

                Button backBtn = CreateStyledButton(legacyLobbyPanel.transform, "Mở Phòng Chờ Backend (API Room)",
                    new Color(0.16f, 0.44f, 0.86f, 1f), 0f, 34f, 13f);
                backBtn.onClick.AddListener(() =>
                {
                    legacyLobbyPanel.SetActive(false);
                    gameObject.SetActive(true);
                });
            }

            statusText = CreateLabel(menuPanel.transform, string.Empty, 0f,
                new Color(1f, 0.82f, 0.32f, 1f), 13f, FontStyles.Normal, TextAlignmentOptions.Center, 20f);

            // ================= 2. ROOM LOBBY PANEL =================
            roomPanel = CreateModalCard("RoomLobbyPanel", transform, 580f, cardSurface, borderCyan);
            ConfigureVerticalGroup(roomPanel, new RectOffset(28, 28, 24, 22), 12f);

            GameObject roomHeader = CreateVerticalBlock("RoomHeader", roomPanel.transform, 4f);
            CreateLabel(roomHeader.transform, "USS AETHELWULF  //  PHÒNG CHỜ PHI HÀNH ĐOÀN", 0f,
                accentCyan, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(roomHeader.transform, "CHUẨN BỊ XUẤT KÍCH", 0f,
                textPrimary, 22f, FontStyles.Bold, TextAlignmentOptions.Center, 28f);

            // Thẻ mã phòng nổi bật + nút SAO CHÉP
            GameObject codeCard = new GameObject("RoomCodeCard", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            codeCard.transform.SetParent(roomPanel.transform, false);
            codeCard.GetComponent<Image>().color = subCardSurface;
            AddOutline(codeCard, borderSubtle, 1f);
            LayoutElement codeCardLe = codeCard.GetComponent<LayoutElement>();
            codeCardLe.minHeight = 56f;
            codeCardLe.preferredHeight = 56f;

            HorizontalLayoutGroup headerLayout = codeCard.AddComponent<HorizontalLayoutGroup>();
            headerLayout.padding = new RectOffset(16, 12, 8, 8);
            headerLayout.spacing = 12f;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;

            CreateLabel(codeCard.transform, "MÃ PHÒNG:", 95f, textMuted, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 28f);
            roomCodeDisplay = CreateLabel(codeCard.transform, "------", 0f, accentCyan, 24f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 34f);
            SetFlexibleWidth(roomCodeDisplay.gameObject, 1f);

            copyCodeButton = CreateStyledButton(codeCard.transform, "SAO CHÉP",
                new Color(0.18f, 0.30f, 0.46f, 1f), 115f, 36f, 13f);
            copyButtonText = copyCodeButton.GetComponentInChildren<TextMeshProUGUI>();
            copyCodeButton.onClick.AddListener(OnCopyCodeClicked);

            playerCountText = CreateLabel(roomPanel.transform, "Thành viên trong phòng: 1/4", 0f,
                textMuted, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);

            // Khung danh sách người chơi
            GameObject listContainer = new GameObject("PlayerListContainer", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            listContainer.transform.SetParent(roomPanel.transform, false);
            listContainer.GetComponent<Image>().color = new Color(0.025f, 0.045f, 0.085f, 0.95f);
            AddOutline(listContainer, borderSubtle, 1f);
            LayoutElement listLe = listContainer.GetComponent<LayoutElement>();
            listLe.minHeight = 185f;
            listLe.preferredHeight = 185f;

            VerticalLayoutGroup listLayout = listContainer.AddComponent<VerticalLayoutGroup>();
            listLayout.padding = new RectOffset(10, 10, 10, 10);
            listLayout.spacing = 8f;
            listLayout.childControlWidth = true;
            listLayout.childControlHeight = true;
            listLayout.childForceExpandWidth = true;
            listLayout.childForceExpandHeight = false;
            playerListContainer = listContainer.transform;

            // Thanh nút điều khiển chính
            GameObject actionsRow = new GameObject("ActionsRow", typeof(RectTransform), typeof(LayoutElement));
            actionsRow.transform.SetParent(roomPanel.transform, false);
            LayoutElement actionsLe = actionsRow.GetComponent<LayoutElement>();
            actionsLe.minHeight = 44f;
            actionsLe.preferredHeight = 44f;

            HorizontalLayoutGroup actionsLayout = actionsRow.AddComponent<HorizontalLayoutGroup>();
            actionsLayout.spacing = 12f;
            actionsLayout.childControlWidth = true;
            actionsLayout.childControlHeight = true;
            actionsLayout.childForceExpandWidth = true;
            actionsLayout.childForceExpandHeight = false;

            readyButton = CreateStyledButton(actionsRow.transform, "SẴN SÀNG",
                new Color(0.13f, 0.58f, 0.36f, 1f), 0f, 44f, 15f);
            readyButtonBg = readyButton.GetComponent<Image>();
            readyButtonText = readyButton.GetComponentInChildren<TextMeshProUGUI>();
            readyButton.onClick.AddListener(OnReadyToggleClicked);

            startMatchButton = CreateStyledButton(actionsRow.transform, "BẮT ĐẦU TRẬN",
                new Color(0.16f, 0.44f, 0.86f, 1f), 0f, 44f, 15f);
            startButtonText = startMatchButton.GetComponentInChildren<TextMeshProUGUI>();
            startMatchButton.onClick.AddListener(OnStartMatchClicked);

            leaveButton = CreateStyledButton(roomPanel.transform, "RỜI PHÒNG",
                new Color(0.58f, 0.16f, 0.18f, 1f), 0f, 38f, 14f);
            leaveButton.onClick.AddListener(OnLeaveRoomClicked);

            roomStatusText = CreateLabel(roomPanel.transform, string.Empty, 0f,
                new Color(1f, 0.82f, 0.32f, 1f), 13f, FontStyles.Normal, TextAlignmentOptions.Center, 20f);

            // ================= 3. ERROR BANNER =================
            errorBanner = new GameObject("ErrorBanner", typeof(RectTransform), typeof(Image));
            errorBanner.transform.SetParent(transform, false);
            RectTransform ebRect = errorBanner.GetComponent<RectTransform>();
            ebRect.anchorMin = new Vector2(0.5f, 1f);
            ebRect.anchorMax = new Vector2(0.5f, 1f);
            ebRect.pivot = new Vector2(0.5f, 1f);
            ebRect.anchoredPosition = new Vector2(0f, -24f);
            ebRect.sizeDelta = new Vector2(580f, 52f);
            errorBanner.GetComponent<Image>().color = new Color(0.45f, 0.08f, 0.11f, 0.96f);
            AddOutline(errorBanner, new Color(0.95f, 0.30f, 0.30f, 0.9f), 1.5f);

            HorizontalLayoutGroup ebLayout = errorBanner.AddComponent<HorizontalLayoutGroup>();
            ebLayout.padding = new RectOffset(18, 18, 8, 8);
            ebLayout.childControlWidth = true;
            ebLayout.childControlHeight = true;
            ebLayout.childAlignment = TextAnchor.MiddleCenter;

            errorBannerText = CreateLabel(errorBanner.transform, string.Empty, 0f,
                Color.white, 14f, FontStyles.Bold, TextAlignmentOptions.Center, 32f);
            SetFlexibleWidth(errorBannerText.gameObject, 1f);
            errorBanner.SetActive(false);
        }

        private static GameObject CreateModalCard(string name, Transform parent, float width, Color bgColor, Color borderColor)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            go.transform.SetParent(parent, false);

            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, 0f);

            go.GetComponent<Image>().color = bgColor;
            AddOutline(go, borderColor, 2f);

            ContentSizeFitter fitter = go.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            return go;
        }

        private static GameObject CreateSubCard(string name, Transform parent, Color bgColor, Color borderColor, RectOffset padding, float spacing)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = bgColor;
            AddOutline(go, borderColor, 1f);
            ConfigureVerticalGroup(go, padding, spacing);
            return go;
        }

        private static GameObject CreateVerticalBlock(string name, Transform parent, float spacing)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            ConfigureVerticalGroup(go, new RectOffset(0, 0, 0, 0), spacing);
            return go;
        }

        private static VerticalLayoutGroup ConfigureVerticalGroup(GameObject go, RectOffset padding, float spacing)
        {
            VerticalLayoutGroup layout = go.GetComponent<VerticalLayoutGroup>();
            if (layout == null) layout = go.AddComponent<VerticalLayoutGroup>();
            layout.padding = padding;
            layout.spacing = spacing;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return layout;
        }

        private static void AddOutline(GameObject go, Color color, float thickness)
        {
            Outline outline = go.GetComponent<Outline>();
            if (outline == null) outline = go.AddComponent<Outline>();
            outline.effectColor = color;
            outline.effectDistance = new Vector2(thickness, -thickness);
        }

        private static void SetFlexibleWidth(GameObject go, float flex)
        {
            LayoutElement le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.flexibleWidth = flex;
        }

        private static void ApplyButtonTint(Button btn, Image bg, Color bgColor)
        {
            bg.color = bgColor;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
            cb.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.55f);
            btn.colors = cb;
        }

        private void CreateDividerWithLabel(Transform parent, string labelText, Color textColor)
        {
            GameObject row = new GameObject("DividerRow", typeof(RectTransform), typeof(LayoutElement));
            row.transform.SetParent(parent, false);
            LayoutElement rowLe = row.GetComponent<LayoutElement>();
            rowLe.minHeight = 18f;
            rowLe.preferredHeight = 18f;

            HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 10f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleCenter;

            CreateLineImage(row.transform);
            TextMeshProUGUI lbl = CreateLabel(row.transform, labelText, 0f, textColor, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 18f);
            LayoutElement lblLe = lbl.GetComponent<LayoutElement>();
            lblLe.preferredWidth = -1f;
            lblLe.minWidth = 10f;
            CreateLineImage(row.transform);
        }

        private static void CreateLineImage(Transform parent)
        {
            GameObject line = new GameObject("Line", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            line.transform.SetParent(parent, false);
            line.GetComponent<Image>().color = new Color(0.22f, 0.52f, 0.74f, 0.80f);
            LayoutElement le = line.GetComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minHeight = 1f;
            le.preferredHeight = 1f;
        }

        private static TMP_FontAsset ResolveVietnameseUiFont()
        {
            const string probeText = "AÀÁẠộờưĐƠ";

            // Ưu tiên font hệ thống đa nền tảng có hỗ trợ đầy đủ Unicode tiếng Việt.
            string[] preferredFamilies = { "Segoe UI", "Arial", "Tahoma", "Helvetica Neue", "Helvetica", "Verdana" };
            HashSet<string> installed = new HashSet<string>(Font.GetOSInstalledFontNames(), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < preferredFamilies.Length; i++)
            {
                string family = preferredFamilies[i];
                if (!installed.Contains(family)) continue;

                TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(family, "Regular", 44);
                if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                {
                    candidate.hideFlags = HideFlags.DontSave;
                    return candidate;
                }

                if (candidate != null)
                {
                    Destroy(candidate);
                }
            }

            string[] osPaths = Font.GetPathsToOSFonts();
            string[] pathHints = { "segoeui.ttf", "arial.ttf", "tahoma.ttf", "helveticaneue", "sfns.ttf" };
            for (int h = 0; h < pathHints.Length; h++)
            {
                for (int p = 0; p < osPaths.Length; p++)
                {
                    string fontPath = osPaths[p];
                    if (fontPath.IndexOf(pathHints[h], StringComparison.OrdinalIgnoreCase) < 0) continue;

                    TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(
                        fontPath, 0, 44, 5,
                        UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                    if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                    {
                        candidate.hideFlags = HideFlags.DontSave;
                        return candidate;
                    }

                    if (candidate != null)
                    {
                        Destroy(candidate);
                    }
                }
            }

            return null;
        }

        private TextMeshProUGUI CreateLabel(Transform parent, string text, float width, Color color, float size = 16f, FontStyles style = FontStyles.Normal, TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft, float height = 22f)
        {
            GameObject go = new GameObject("Label", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) tmp.font = runtimeUiFont;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.raycastTarget = false;
            return tmp;
        }

        private TMP_InputField CreateInputField(Transform parent, string placeholder, int charLimit, float height = 40f)
        {
            GameObject go = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;

            go.GetComponent<Image>().color = new Color(0.025f, 0.045f, 0.08f, 1f);
            AddOutline(go, new Color(0.22f, 0.42f, 0.62f, 0.75f), 1f);

            TMP_InputField input = go.AddComponent<TMP_InputField>();
            input.characterLimit = charLimit;
            input.selectionColor = new Color(0.22f, 0.74f, 0.97f, 0.35f);
            input.customCaretColor = true;
            input.caretColor = new Color(0.22f, 0.74f, 0.97f, 1f);

            GameObject textArea = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            textArea.transform.SetParent(go.transform, false);
            RectTransform taRect = textArea.GetComponent<RectTransform>();
            taRect.anchorMin = Vector2.zero;
            taRect.anchorMax = Vector2.one;
            taRect.offsetMin = new Vector2(12f, 4f);
            taRect.offsetMax = new Vector2(-12f, -4f);

            GameObject textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(textArea.transform, false);
            RectTransform tRect = textGo.GetComponent<RectTransform>();
            tRect.anchorMin = Vector2.zero;
            tRect.anchorMax = Vector2.one;
            tRect.offsetMin = Vector2.zero;
            tRect.offsetMax = Vector2.zero;

            TextMeshProUGUI textComp = textGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) textComp.font = runtimeUiFont;
            textComp.fontSize = 15f;
            textComp.color = new Color(0.92f, 0.96f, 1.0f, 1f);
            textComp.alignment = TextAlignmentOptions.MidlineLeft;

            GameObject placeholderGo = new GameObject("Placeholder", typeof(RectTransform));
            placeholderGo.transform.SetParent(textArea.transform, false);
            RectTransform pRect = placeholderGo.GetComponent<RectTransform>();
            pRect.anchorMin = Vector2.zero;
            pRect.anchorMax = Vector2.one;
            pRect.offsetMin = Vector2.zero;
            pRect.offsetMax = Vector2.zero;

            TextMeshProUGUI placeholderComp = placeholderGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) placeholderComp.font = runtimeUiFont;
            placeholderComp.text = placeholder;
            placeholderComp.fontSize = 15f;
            placeholderComp.fontStyle = FontStyles.Italic;
            placeholderComp.color = new Color(0.45f, 0.55f, 0.66f, 0.75f);
            placeholderComp.alignment = TextAlignmentOptions.MidlineLeft;

            input.textViewport = taRect;
            input.textComponent = textComp;
            input.placeholder = placeholderComp;
            if (runtimeUiFont != null) input.fontAsset = runtimeUiFont;

            return input;
        }

        private Button CreateStyledButton(Transform parent, string label, Color bgColor, float width = 0f, float height = 40f, float fontSize = 15f)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }

            Image img = go.GetComponent<Image>();
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ApplyButtonTint(btn, img, bgColor);

            GameObject textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            RectTransform tRect = textGo.GetComponent<RectTransform>();
            tRect.anchorMin = Vector2.zero;
            tRect.anchorMax = Vector2.one;
            tRect.offsetMin = new Vector2(8f, 2f);
            tRect.offsetMax = new Vector2(-8f, -2f);

            TextMeshProUGUI tmp = textGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) tmp.font = runtimeUiFont;
            tmp.text = label;
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            return btn;
        }

#if UNITY_EDITOR
        private const string EditorSkipLobbyKey = "TheLastSignal.RoomLobbyUI.SkipOnlineLobby";

        [UnityEditor.MenuItem("TheLastSignal/Launch Mode/Skip Online Lobby On Next Play")]
        private static void EditorSkipOnlineLobbyNextPlay()
        {
            UnityEditor.SessionState.SetBool(EditorSkipLobbyKey, true);
            Debug.Log("[RoomLobbyUI] Will skip auto-spawning the online lobby on the next Play session in " +
                      "this Editor session, falling back to the legacy LobbyPanel + GameManager.startSessionOnPlay " +
                      "for quick solo testing. Use 'Restore Online Lobby' to go back, or just restart the Editor " +
                      "(this clears automatically).");
        }

        [UnityEditor.MenuItem("TheLastSignal/Launch Mode/Restore Online Lobby")]
        private static void EditorRestoreOnlineLobby()
        {
            UnityEditor.SessionState.SetBool(EditorSkipLobbyKey, false);
            Debug.Log("[RoomLobbyUI] Online lobby restored; next Play session shows RoomLobbyUI as normal.");
        }
#endif
    }
}
