using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.EventBus;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems.Objectives;
using TheLastSignal.UI.Tasks;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Drives the in-match HUD. Strictly visual — subscribes to EventChannelSO events and never
    /// contains game rules, per ARCHITECTURE_RULES.md Rule 2.
    /// </summary>
    public class HUDManager : MonoBehaviour
    {
        public static HUDManager Instance { get; private set; }
        public static bool IsEndMatchVisible => Instance != null && Instance.endMatchOverlay != null && Instance.endMatchOverlay.activeSelf;

        public static bool IsAnyGameplayModalOpen
        {
            get
            {
                if (WireTaskUI.Instance != null && WireTaskUI.Instance.IsOpen) return true;
                if (ValveTaskUI.Instance != null && ValveTaskUI.Instance.IsOpen) return true;
                if (MemoryTaskUI.Instance != null && MemoryTaskUI.Instance.IsOpen) return true;
                if (WaveformTaskUI.Instance != null && WaveformTaskUI.Instance.IsOpen) return true;
                if (CalibrationTaskUI.Instance != null && CalibrationTaskUI.Instance.IsOpen) return true;
                if (PowerGridTaskUI.Instance != null && PowerGridTaskUI.Instance.IsOpen) return true;
                if (IsotopeTaskUI.Instance != null && IsotopeTaskUI.Instance.IsOpen) return true;
                if (CipherRingTaskUI.Instance != null && CipherRingTaskUI.Instance.IsOpen) return true;
                if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen) return true;
                if (BedroomMissionTerminalUI.Instance != null && BedroomMissionTerminalUI.Instance.IsOpen) return true;
                if (CrewOrientationTutorialUI.Instance != null && CrewOrientationTutorialUI.Instance.IsOpen) return true;
                if (NodeBPowerControlUI.Instance != null && NodeBPowerControlUI.Instance.IsOpen) return true;

                RoomInspectionConsole[] consoles = FindObjectsByType<RoomInspectionConsole>(FindObjectsInactive.Include);
                for (int i = 0; i < consoles.Length; i++)
                {
                    if (consoles[i] != null && consoles[i].IsTerminalOpen) return true;
                }
                return false;
            }
        }
        [Header("Events")]
        [SerializeField] private ObjectiveDataEventChannelSO onObjectiveChanged;
        [SerializeField] private GameSessionStateEventChannelSO onGameSessionStateChanged;
        [SerializeField] private FloatEventChannelSO onEvacuationTimerTicked;

        [Header("UI")]
        [SerializeField] private TextMeshProUGUI objectiveText;
        [SerializeField] private TextMeshProUGUI sessionStatusText;
        [SerializeField] private TextMeshProUGUI countdownText;
        [SerializeField] private bool showObjectiveText = true;
        [SerializeField] private Image explosionFlashOverlay;

        private ObjectiveData _lastObjective;
        private Coroutine _flashCoroutine;
        private Coroutine _toastCoroutine;
        private float _matchStartRealtime;
        private bool _hasTriggeredMeltdownFlash;

        // End-of-Match Win/Lose UI Panel (built dynamically if not wired in scene)
        private GameObject endMatchOverlay;
        private Image endMatchAccentBar;
        private TextMeshProUGUI endMatchBadgeText;
        private TextMeshProUGUI endMatchTitleText;
        private TextMeshProUGUI endMatchSubtitleText;
        private TextMeshProUGUI endMatchStatsText;
        private Button endMatchRestartButton;
        private Button endMatchMenuButton;
        private TMP_FontAsset runtimeEndUiFont;
        private GameObject toastBanner;
        private Image toastBannerBg;
        private TextMeshProUGUI toastBannerText;
        private GameObject objectiveCard;
        private TextMeshProUGUI objectivePhaseLabel;
        private TextMeshProUGUI objectiveDescLabel;
        private TextMeshProUGUI objectiveTimerLabel;
        private TextMeshProUGUI objectiveHintLabel;
        private GameObject controlsSheetPanel;
        private TextMeshProUGUI controlsSheetTitleText;
        private TextMeshProUGUI controlsSheetBodyText;
        private bool isControlsSheetOpen;

        public static TMP_FontAsset GetSharedVietnameseFont()
        {
            return VietnameseUiFontUtility.GetSharedFont();
        }

        private void Awake()
        {
            Instance = this;
            if (!VietnameseUiFontUtility.IsValid(runtimeEndUiFont))
            {
                runtimeEndUiFont = GetSharedVietnameseFont();
            }
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            if (sessionStatusText != null && runtimeEndUiFont != null)
            {
                sessionStatusText.font = runtimeEndUiFont;
            }

            if (GameBootstrap.CurrentMode != LaunchMode.DedicatedServer)
            {
                ShadeTerrorHUD.GetOrCreate();
                TacticalPingHUD.GetOrCreate();
            }
        }

        private void OnEnable()
        {
            // TLS-E03-S01: this entire Canvas is a client-only view (ARCHITECTURE_RULES.md Rule 2/4) —
            // a Dedicated Server has no local player's HUD to draw and must not run this UI at all.
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            VietnameseUiFontUtility.EnsureValidFonts(gameObject);

            if (onObjectiveChanged != null)
            {
                onObjectiveChanged.OnEventRaised += HandleObjectiveChanged;
            }

            if (onGameSessionStateChanged != null)
            {
                onGameSessionStateChanged.OnEventRaised += HandleSessionStateChanged;
            }

            if (onEvacuationTimerTicked != null)
            {
                onEvacuationTimerTicked.OnEventRaised += HandleTimerTicked;
            }

            if (GameManager.Instance != null)
            {
                GameManager.Instance.OnRepairProgressChanged += HandleRepairProgressChanged;
            }

            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (objectiveHintLabel != null)
            {
                objectiveHintLabel.text = GameLocalization.Text(
                    "[Esc] Tạm dừng  •  [M] Bản đồ  •  [F] Đèn pin  •  [H] Phím tắt",
                    "[Esc] Pause  •  [M] Map  •  [F] Flashlight  •  [H] Controls");
            }
            if (isControlsSheetOpen)
            {
                RefreshControlsSheet();
            }
            if (GameManager.Instance != null)
            {
                HandleObjectiveChanged(GameManager.Instance.CurrentObjective);
                if (GameManager.Instance.CurrentState == GameSessionState.HostDisconnected)
                {
                    HandleSessionStateChanged(GameSessionState.HostDisconnected);
                }
            }
            if (endMatchRestartButton != null)
            {
                TextMeshProUGUI rTxt = endMatchRestartButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (rTxt != null) rTxt.text = GameLocalization.Text("CHƠI LẠI", "PLAY AGAIN");
            }
            if (endMatchMenuButton != null)
            {
                TextMeshProUGUI mTxt = endMatchMenuButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (mTxt != null) mTxt.text = GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU");
            }
            if (endMatchOverlay != null && endMatchOverlay.activeSelf)
            {
                ShowEndMatchScreen(_lastEndIsVictory, _lastEndIsMeltdown, playAudio: false);
            }
        }

        private bool _lastEndIsVictory = false;
        private bool _lastEndIsMeltdown = false;

        private void Start()
        {
            if (objectiveText != null && !showObjectiveText)
            {
                objectiveText.gameObject.SetActive(false);
                objectiveText.text = string.Empty;
            }

            if (GameManager.Instance == null)
            {
                return;
            }

            GameManager.Instance.OnRepairProgressChanged -= HandleRepairProgressChanged;
            GameManager.Instance.OnRepairProgressChanged += HandleRepairProgressChanged;

            HandleObjectiveChanged(GameManager.Instance.CurrentObjective);
            HandleSessionStateChanged(GameManager.Instance.CurrentState);
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            if (objectiveCard != null)
            {
                bool shouldShowCard =
                    !RoomLobbyUI.IsLobbyVisible &&
                    !PauseMenuUI.IsPaused &&
                    !DroneController.IsLocalOperatorFlying &&
                    !IsEndMatchVisible &&
                    !IsAnyGameplayModalOpen &&
                    (PlayerController.Local == null || !PlayerController.Local.IsMonster) &&
                    (GameManager.Instance == null || GameManager.Instance.IsPlaying);

                if (objectiveCard.activeSelf != shouldShowCard)
                {
                    objectiveCard.SetActive(shouldShowCard);
                }
            }

            if (toastBanner != null && toastBanner.activeSelf && (RoomLobbyUI.IsLobbyVisible || PauseMenuUI.IsPaused))
            {
                toastBanner.SetActive(false);
            }

            bool canUseControlsSheet =
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !IsEndMatchVisible &&
                !IsAnyGameplayModalOpen &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying);

            if (!canUseControlsSheet)
            {
                if (isControlsSheetOpen) SetControlsSheetOpen(false);
                return;
            }

            if (!SurvivorChatUI.IsTyping &&
                UnityEngine.InputSystem.Keyboard.current != null &&
                UnityEngine.InputSystem.Keyboard.current.hKey.wasPressedThisFrame)
            {
                ToggleControlsSheet();
            }
        }

        public void ToggleControlsSheet()
        {
            SetControlsSheetOpen(!isControlsSheetOpen);
        }

        public void SetControlsSheetOpen(bool open)
        {
            isControlsSheetOpen = open;
            if (open)
            {
                EnsureControlsSheetPanel();
                RefreshControlsSheet();
            }
            if (controlsSheetPanel != null)
            {
                controlsSheetPanel.SetActive(open);
            }
        }

        private void EnsureControlsSheetPanel()
        {
            if (controlsSheetPanel != null) return;

            Canvas targetCanvas = GetComponentInParent<Canvas>();
            if (targetCanvas == null) targetCanvas = FindAnyObjectByType<Canvas>();
            Transform parentTransform = targetCanvas != null ? targetCanvas.transform : transform;

            controlsSheetPanel = new GameObject("QuickControlsCheatSheet", typeof(RectTransform), typeof(Image));
            controlsSheetPanel.transform.SetParent(parentTransform, false);
            RectTransform rt = controlsSheetPanel.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(440f, 300f);

            Image bg = controlsSheetPanel.GetComponent<Image>();
            bg.color = new Color(0.04f, 0.06f, 0.10f, 0.94f);
            bg.raycastTarget = false;

            GameObject titleGo = new GameObject("Title", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(controlsSheetPanel.transform, false);
            RectTransform trt = titleGo.GetComponent<RectTransform>();
            trt.anchorMin = new Vector2(0f, 1f);
            trt.anchorMax = new Vector2(1f, 1f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.anchoredPosition = new Vector2(0f, -14f);
            trt.sizeDelta = new Vector2(-32f, 28f);
            controlsSheetTitleText = titleGo.GetComponent<TextMeshProUGUI>();
            controlsSheetTitleText.fontSize = 16f;
            controlsSheetTitleText.fontStyle = FontStyles.Bold;
            controlsSheetTitleText.alignment = TextAlignmentOptions.Left;
            controlsSheetTitleText.raycastTarget = false;

            GameObject bodyGo = new GameObject("Body", typeof(RectTransform), typeof(TextMeshProUGUI));
            bodyGo.transform.SetParent(controlsSheetPanel.transform, false);
            RectTransform brt = bodyGo.GetComponent<RectTransform>();
            brt.anchorMin = new Vector2(0f, 0f);
            brt.anchorMax = new Vector2(1f, 1f);
            brt.offsetMin = new Vector2(16f, 14f);
            brt.offsetMax = new Vector2(-16f, -48f);
            controlsSheetBodyText = bodyGo.GetComponent<TextMeshProUGUI>();
            controlsSheetBodyText.fontSize = 13.5f;
            controlsSheetBodyText.lineSpacing = 5f;
            controlsSheetBodyText.alignment = TextAlignmentOptions.TopLeft;
            controlsSheetBodyText.raycastTarget = false;

            VietnameseUiFontUtility.EnsureValidFonts(controlsSheetPanel);
            controlsSheetPanel.SetActive(false);
        }

        private void RefreshControlsSheet()
        {
            if (controlsSheetTitleText == null || controlsSheetBodyText == null) return;

            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            if (isMonster)
            {
                controlsSheetTitleText.text = GameLocalization.Text(
                    "<color=#FF4D6D>PHÍM TẮT // THE SHADE</color>  <color=#8899AA>([H] Đóng)</color>",
                    "<color=#FF4D6D>CONTROLS // THE SHADE</color>  <color=#8899AA>([H] Close)</color>");
                controlsSheetBodyText.text = GameLocalization.Text(
                    "• <b>[WASD]</b> Di chuyển  •  <b>[Chuột]</b> Xoay góc nhìn\n" +
                    "• <b>[M1 / F]</b> Cào xé (50 sát thương / Kết liễu mục tiêu gục)\n" +
                    "• <b>[M2 / Space]</b> Lướt Bóng Tối (Hồi 6s)\n" +
                    "• <b>[Enter]</b> Mở bảng câu trêu chọc ([1-5])\n" +
                    "• <b>[Esc]</b> Tạm dừng / Cài đặt\n\n" +
                    "<color=#FFAA00>Mẹo:</color> Tránh vùng đèn sáng (-30% tốc độ) và EMP từ Logistics.",
                    "• <b>[WASD]</b> Move  •  <b>[Mouse]</b> Look\n" +
                    "• <b>[M1 / F]</b> Claw Slash (50 DMG / Execute downed)\n" +
                    "• <b>[M2 / Space]</b> Shadow Dash (6s CD)\n" +
                    "• <b>[Enter]</b> Open Taunt Picker ([1-5])\n" +
                    "• <b>[Esc]</b> Pause / Settings\n\n" +
                    "<color=#FFAA00>Tip:</color> Avoid bright light zones (-30% speed) and Logistics EMP.");
            }
            else
            {
                controlsSheetTitleText.text = GameLocalization.Text(
                    "<color=#00E5FF>PHÍM TẮT // PHI HÀNH ĐOÀN</color>  <color=#8899AA>([H] Đóng)</color>",
                    "<color=#00E5FF>CONTROLS // SURVIVOR</color>  <color=#8899AA>([H] Close)</color>");
                controlsSheetBodyText.text = GameLocalization.Text(
                    "• <b>[WASD]</b> Di chuyển  •  <b>[Shift]</b> Chạy nhanh\n" +
                    "• <b>[E]</b> Tương tác trạm / Cứu đồng đội / Lái Drone\n" +
                    "• <b>[F]</b> Bật / tắt đèn pin\n" +
                    "• <b>[Q]</b> Kỹ năng vai trò (EMP choáng The Shade)\n" +
                    "• <b>[M]</b> Mở / thu nhỏ Bản đồ  •  <b>[G / MMB]</b> Ping\n" +
                    "• <b>[V]</b> Giữ nói bộ đàm  •  <b>[Enter]</b> Chat  •  <b>[Tab]</b> Trêu\n" +
                    "• <b>[Esc]</b> Thoát máy / Tạm dừng",
                    "• <b>[WASD]</b> Move  •  <b>[Shift]</b> Sprint\n" +
                    "• <b>[E]</b> Interact / Revive / Pilot Drone\n" +
                    "• <b>[F]</b> Toggle Flashlight\n" +
                    "• <b>[Q]</b> Role Ability (EMP Stun)\n" +
                    "• <b>[M]</b> Toggle Minimap  •  <b>[G / MMB]</b> Tactical Ping\n" +
                    "• <b>[V]</b> Hold PTT Voice  •  <b>[Enter]</b> Chat  •  <b>[Tab]</b> Taunt\n" +
                    "• <b>[Esc]</b> Exit Task / Pause");
            }
        }

        private void OnDisable()
        {
            if (onObjectiveChanged != null)
            {
                onObjectiveChanged.OnEventRaised -= HandleObjectiveChanged;
            }

            if (onGameSessionStateChanged != null)
            {
                onGameSessionStateChanged.OnEventRaised -= HandleSessionStateChanged;
            }

            if (onEvacuationTimerTicked != null)
            {
                onEvacuationTimerTicked.OnEventRaised -= HandleTimerTicked;
            }

            if (GameManager.Instance != null)
            {
                GameManager.Instance.OnRepairProgressChanged -= HandleRepairProgressChanged;
            }

            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
        }

        private void HandleRepairProgressChanged(int repaired, int required)
        {
            if (string.IsNullOrEmpty(_lastObjective.Id)) return;
            RefreshObjectiveCardLabels(_lastObjective);
        }

        private void HandleObjectiveChanged(ObjectiveData objective)
        {
            _lastObjective = objective;
            EnsureObjectiveTrackerCard();

            if (objectiveText != null)
            {
                objectiveText.gameObject.SetActive(false);
                objectiveText.text = string.Empty;
            }

            if (objectiveCard == null) return;
            if (!showObjectiveText || string.IsNullOrEmpty(objective.Description))
            {
                objectiveCard.SetActive(false);
                return;
            }

            RefreshObjectiveCardLabels(objective);
        }

        private void RefreshObjectiveCardLabels(ObjectiveData objective)
        {
            bool isEvac = objective.Id == ObjectiveData.EvacuateObjectiveId;
            bool readyForLever = !isEvac
                && objective.Id == "activate_reactor"
                && GameManager.Instance != null
                && GameManager.Instance.RepairedMachinesCount >= GameManager.Instance.RequiredRepairs;

            if (objectivePhaseLabel != null)
            {
                if (isEvac)
                {
                    objectivePhaseLabel.text = GameLocalization.Text("KHẨN CẤP  //  GIAI ĐOẠN 3/3", "EMERGENCY  //  PHASE 3/3");
                    objectivePhaseLabel.color = new Color(1f, 0.36f, 0.32f, 1f);
                }
                else if (readyForLever)
                {
                    objectivePhaseLabel.text = GameLocalization.Text("MỤC TIÊU  //  GIAI ĐOẠN 2/3", "OBJECTIVE  //  PHASE 2/3");
                    objectivePhaseLabel.color = new Color(0.98f, 0.75f, 0.14f, 1f);
                }
                else
                {
                    objectivePhaseLabel.text = GameLocalization.Text("MỤC TIÊU  //  GIAI ĐOẠN 1/3", "OBJECTIVE  //  PHASE 1/3");
                    objectivePhaseLabel.color = new Color(0.22f, 0.74f, 0.97f, 1f);
                }
            }

            if (objectiveDescLabel != null)
            {
                objectiveDescLabel.text = LocalizeObjectiveDescription(objective);
            }
        }

        private static string LocalizeObjectiveDescription(ObjectiveData objective)
        {
            if (objective.Id == ObjectiveData.EvacuateObjectiveId)
            {
                return GameLocalization.Text("Lò phản ứng sắp nổ! Chạy về Phòng An Toàn (chỗ Spawn)!", "Reactor meltdown imminent! Run back to Safe Room (Spawn)!");
            }
            if (objective.Id == "activate_reactor")
            {
                bool readyForLever = GameManager.Instance != null
                    && GameManager.Instance.RepairedMachinesCount >= GameManager.Instance.RequiredRepairs;
                return readyForLever
                    ? GameLocalization.Text("Đã sửa đủ trạm! Gạt Lò Phản Ứng (Reactor Core) để mở lối thoát", "All repairs complete! Pull Reactor Core lever to unlock exit")
                    : GameLocalization.Text("Xuống SubLevel sửa đủ các trạm rồi gạt Lò Phản Ứng (Reactor Core)", "Repair stations in SubLevel, then activate the Reactor Core");
            }
            if (objective.Id == "reach_exit")
            {
                return GameLocalization.Text("Di chuyển tới khu vực thoát hiểm", "Proceed to the extraction zone");
            }
            return objective.Description;
        }

        private void EnsureObjectiveTrackerCard()
        {
            if (objectiveCard != null) return;
            if (runtimeEndUiFont == null) runtimeEndUiFont = GetSharedVietnameseFont();

            objectiveCard = new GameObject("ObjectiveTrackerCard", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            objectiveCard.transform.SetParent(transform, false);
            RectTransform rt = objectiveCard.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(24f, -20f);
            rt.sizeDelta = new Vector2(430f, 0f);

            objectiveCard.GetComponent<Image>().color = new Color(0.045f, 0.075f, 0.125f, 0.88f);
            Outline outline = objectiveCard.AddComponent<Outline>();
            outline.effectColor = new Color(0.22f, 0.74f, 0.97f, 0.50f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            ContentSizeFitter csf = objectiveCard.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup vlg = objectiveCard.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 10, 10);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            objectivePhaseLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("MỤC TIÊU  //  GIAI ĐOẠN 1/3", "OBJECTIVE  //  PHASE 1/3"), new Color(0.22f, 0.74f, 0.97f, 1f), 11.5f, FontStyles.Bold, 16f);
            objectiveDescLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("Xuống khu SubLevel & Kích hoạt Lò Phản Ứng", "Reach SubLevel & Activate Reactor Core"), new Color(0.95f, 0.98f, 1f, 1f), 14.5f, FontStyles.Bold, 0f);
            objectiveTimerLabel = CreateCardLabel(objectiveCard.transform, string.Empty, new Color(1f, 0.36f, 0.32f, 1f), 16f, FontStyles.Bold, 22f);
            objectiveTimerLabel.gameObject.SetActive(false);

            objectiveHintLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("[Esc] Tạm dừng  •  [M] Bản đồ  •  [F] Đèn pin  •  [H] Phím tắt", "[Esc] Pause  •  [M] Map  •  [F] Flashlight  •  [H] Controls"),
                new Color(0.58f, 0.69f, 0.80f, 0.92f), 11.5f, FontStyles.Normal, 16f);
        }

        private TextMeshProUGUI CreateCardLabel(Transform parent, string text, Color color, float fontSize, FontStyles style, float fixedHeight)
        {
            GameObject go = new GameObject("Label", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            if (fixedHeight > 0f)
            {
                le.minHeight = fixedHeight;
                le.preferredHeight = fixedHeight;
            }
            else
            {
                le.minHeight = 0f;
                le.preferredHeight = -1f;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.TopLeft;
            tmp.raycastTarget = false;
            return tmp;
        }

        private void HandleSessionStateChanged(GameSessionState state)
        {
            if (countdownText != null)
            {
                countdownText.gameObject.SetActive(false);
                countdownText.text = string.Empty;
            }
            if (objectiveTimerLabel != null)
            {
                bool showTimer = state == GameSessionState.Evacuation;
                objectiveTimerLabel.gameObject.SetActive(showTimer);
                if (!showTimer) objectiveTimerLabel.text = string.Empty;
            }

            if (state == GameSessionState.GameStart || state == GameSessionState.Gameplay)
            {
                _hasTriggeredMeltdownFlash = false;
                ResetExplosionFlash();
                HideEndMatchScreen();
                if (state == GameSessionState.GameStart)
                {
                    ProceduralAudioUtility.StopAllWorldOneShots();
                    CloseAllGameplayModals(keepControlLocked: false);
                }
                if (state == GameSessionState.Gameplay)
                {
                    _matchStartRealtime = Time.unscaledTime;
                }
            }

            if (state == GameSessionState.Win || state == GameSessionState.GameComplete)
            {
                CloseAllGameplayModals(keepControlLocked: true);
                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
                if (endMatchOverlay == null || !endMatchOverlay.activeSelf)
                {
                    ShowEndMatchScreen(isVictory: true, isMeltdown: false);
                }
                return;
            }

            if (state == GameSessionState.Lose || state == GameSessionState.GameOver)
            {
                CloseAllGameplayModals(keepControlLocked: true);
                bool isMeltdown = _lastObjective.Status == ObjectiveStatus.Failed
                    && _lastObjective.Id == ObjectiveData.EvacuateObjectiveId;
                if (isMeltdown && !_hasTriggeredMeltdownFlash)
                {
                    _hasTriggeredMeltdownFlash = true;
                    TriggerMeltdownExplosionFeedback();
                }

                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
                if (endMatchOverlay == null || !endMatchOverlay.activeSelf)
                {
                    ShowEndMatchScreen(isVictory: false, isMeltdown: isMeltdown);
                }
                return;
            }

            if (sessionStatusText == null)
            {
                return;
            }

            switch (state)
            {
                case GameSessionState.Gameplay:
                case GameSessionState.Evacuation:
                    sessionStatusText.text = string.Empty;
                    break;
                case GameSessionState.HostDisconnected:
                    CloseAllGameplayModals(keepControlLocked: true);
                    HideEndMatchScreen();
                    sessionStatusText.text = GameLocalization.Text(
                        "<b><color=#FFAA00>MẤT KẾT NỐI TỚI CHỦ PHÒNG</color></b>\n<size=24>Phiên đã kết thúc — Hãy quay về Menu chính để tạo hoặc vào phòng mới</size>",
                        "<b><color=#FFAA00>HOST CONNECTION LOST</color></b>\n<size=24>Session ended — Return to Main Menu to create or join a new room</size>");
                    break;
                default:
                    sessionStatusText.text = string.Empty;
                    break;
            }
        }

        private void ShowEndMatchScreen(bool isVictory, bool isMeltdown, bool playAudio = true)
        {
            if (RoomLobbyUI.IsLobbyVisible)
            {
                return;
            }

            _lastEndIsVictory = isVictory;
            _lastEndIsMeltdown = isMeltdown;

            EnsureEndMatchUi();
            if (endMatchOverlay == null)
            {
                return;
            }

            bool localIsMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            bool displayVictory = localIsMonster ? !isVictory : isVictory;

            Color accent = displayVictory
                ? new Color(0.20f, 0.85f, 0.56f, 1f)
                : new Color(0.95f, 0.28f, 0.28f, 1f);

            if (endMatchAccentBar != null) endMatchAccentBar.color = accent;
            if (endMatchBadgeText != null)
            {
                endMatchBadgeText.color = accent;
                if (localIsMonster)
                {
                    endMatchBadgeText.text = displayVictory
                        ? GameLocalization.Text("SĂN MỒI THÀNH CÔNG", "HUNT COMPLETE")
                        : GameLocalization.Text("CON MỒI ĐÃ THOÁT", "PREY ESCAPED");
                }
                else
                {
                    endMatchBadgeText.text = displayVictory
                        ? GameLocalization.Text("HOÀN THÀNH SỨ MỆNH", "MISSION ACCOMPLISHED")
                        : GameLocalization.Text("MẤT TÍN HIỆU", "SIGNAL LOST");
                }
            }

            if (endMatchTitleText != null)
            {
                endMatchTitleText.color = displayVictory ? new Color(0.32f, 0.94f, 0.66f, 1f) : new Color(1.0f, 0.36f, 0.36f, 1f);
                if (localIsMonster)
                {
                    endMatchTitleText.text = displayVictory
                        ? GameLocalization.Text("CHIẾN THẮNG", "VICTORY")
                        : GameLocalization.Text("THẤT BẠI", "DEFEAT");
                }
                else
                {
                    endMatchTitleText.text = displayVictory
                        ? GameLocalization.Text("CHIẾN THẮNG", "VICTORY")
                        : (isMeltdown
                            ? GameLocalization.Text("LÒ PHẢN ỨNG PHÁT NỔ", "REACTOR MELTDOWN")
                            : GameLocalization.Text("THẤT BẠI", "DEFEAT"));
                }
            }

            if (endMatchSubtitleText != null)
            {
                if (localIsMonster)
                {
                    endMatchSubtitleText.text = displayVictory
                        ? (isMeltdown
                            ? GameLocalization.Text("Lò phản ứng phát nổ trước khi phi hành đoàn kịp trốn thoát!", "The Reactor meltdown trapped the remaining crew inside the station!")
                            : GameLocalization.Text("Toàn bộ phi hành đoàn đã bị tiêu diệt. Bóng tối chiếm trọn trạm.", "All Survivors have been eliminated. Darkness claims the station."))
                        : GameLocalization.Text("Phi hành đoàn đã kích hoạt lò phản ứng và thoát khỏi trạm.", "The Survivors activated the Reactor Core and escaped the station.");
                }
                else
                {
                    endMatchSubtitleText.text = displayVictory
                        ? GameLocalization.Text("Bạn đã kích hoạt lò phản ứng và thoát về phòng an toàn thành công!", "You activated the Reactor Core and extracted to the Safe Room!")
                        : (isMeltdown
                            ? GameLocalization.Text("Không kịp quay về phòng an toàn trước khi lò phản ứng phát nổ.", "Failed to reach the Safe Room before Reactor Core meltdown.")
                            : GameLocalization.Text("Bạn đã bị The Shade hạ gục trong trạm nghiên cứu.", "You were eliminated by The Shade inside the research station."));
                }
            }

            if (endMatchStatsText != null)
            {
                float elapsed = _matchStartRealtime > 0f ? Mathf.Max(0f, Time.unscaledTime - _matchStartRealtime) : 0f;
                int mins = Mathf.FloorToInt(elapsed / 60f);
                int secs = Mathf.FloorToInt(elapsed % 60f);
                endMatchStatsText.text = localIsMonster
                    ? GameLocalization.Text($"Thời gian đi săn: {mins:00}:{secs:00}", $"Hunt Duration: {mins:00}:{secs:00}")
                    : GameLocalization.Text($"Thời gian sinh tồn: {mins:00}:{secs:00}", $"Time Survived: {mins:00}:{secs:00}");
            }

            if (endMatchRestartButton != null)
            {
                bool canHostRestart = GameManager.Instance == null || GameManager.Instance.IsHostAuthoritative;
                endMatchRestartButton.gameObject.SetActive(canHostRestart);
                endMatchRestartButton.interactable = canHostRestart;
            }

            endMatchOverlay.SetActive(true);
            endMatchOverlay.transform.SetAsLastSibling();
            if (playAudio && (displayVictory || !isMeltdown))
            {
                GameAudioDirector.PlayMatchResult(displayVictory);
            }
        }

        private void HideEndMatchScreen()
        {
            if (endMatchOverlay != null && endMatchOverlay.activeSelf)
            {
                endMatchOverlay.SetActive(false);
            }
        }

        private void OnEndMatchRestartClicked()
        {
            HideEndMatchScreen();
            if (sessionStatusText != null) sessionStatusText.text = string.Empty;
            GameManager.Instance?.RestartSession();
        }

        private void OnEndMatchMenuClicked()
        {
            HideEndMatchScreen();
            if (sessionStatusText != null) sessionStatusText.text = string.Empty;
            ResetExplosionFlash();
            GameManager.Instance?.ReturnToMenu();
            RoomLobbyUI.ReturnToMainMenu();
        }

        private void EnsureEndMatchUi()
        {
            if (endMatchOverlay != null)
            {
                VietnameseUiFontUtility.EnsureValidFonts(endMatchOverlay);
                return;
            }

            if (!VietnameseUiFontUtility.IsValid(runtimeEndUiFont))
            {
                runtimeEndUiFont = GetSharedVietnameseFont();
            }

            // Ensure EventSystem exists for button clicks
            if (FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>(FindObjectsInactive.Exclude) == null)
            {
                GameObject esGo = new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem));
                var inputModule = esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
                inputModule.AssignDefaultActions();
            }

            endMatchOverlay = new GameObject("EndMatchOverlay", typeof(RectTransform), typeof(Image));
            endMatchOverlay.transform.SetParent(transform, false);
            RectTransform overlayRt = endMatchOverlay.GetComponent<RectTransform>();
            overlayRt.anchorMin = Vector2.zero;
            overlayRt.anchorMax = Vector2.one;
            overlayRt.offsetMin = Vector2.zero;
            overlayRt.offsetMax = Vector2.zero;
            endMatchOverlay.GetComponent<Image>().color = new Color(0.02f, 0.03f, 0.06f, 0.80f);

            GameObject card = new GameObject("EndMatchCard", typeof(RectTransform), typeof(Image));
            card.transform.SetParent(endMatchOverlay.transform, false);
            RectTransform cardRt = card.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.sizeDelta = new Vector2(580f, 310f);
            card.GetComponent<Image>().color = new Color(0.055f, 0.082f, 0.135f, 0.98f);

            Outline outline = card.AddComponent<Outline>();
            outline.effectColor = new Color(0.22f, 0.55f, 0.82f, 0.65f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            GameObject accentGo = new GameObject("AccentBar", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(card.transform, false);
            RectTransform accRt = accentGo.GetComponent<RectTransform>();
            accRt.anchorMin = new Vector2(0f, 1f);
            accRt.anchorMax = new Vector2(1f, 1f);
            accRt.pivot = new Vector2(0.5f, 1f);
            accRt.sizeDelta = new Vector2(0f, 5f);
            accRt.anchoredPosition = Vector2.zero;
            endMatchAccentBar = accentGo.GetComponent<Image>();

            endMatchBadgeText = CreateModalLabel(card.transform, "Badge", new Vector2(0f, -24f), new Vector2(520f, 22f), 12f, FontStyles.Bold, new Color(0.55f, 0.78f, 0.95f, 1f));
            endMatchTitleText = CreateModalLabel(card.transform, "Title", new Vector2(0f, -66f), new Vector2(520f, 46f), 34f, FontStyles.Bold, Color.white);
            endMatchSubtitleText = CreateModalLabel(card.transform, "Subtitle", new Vector2(0f, -126f), new Vector2(510f, 52f), 16.5f, FontStyles.Normal, new Color(0.84f, 0.90f, 0.97f, 1f));
            endMatchSubtitleText.textWrappingMode = TextWrappingModes.Normal;
            endMatchStatsText = CreateModalLabel(card.transform, "Stats", new Vector2(0f, -184f), new Vector2(500f, 24f), 14f, FontStyles.Bold, new Color(0.60f, 0.72f, 0.84f, 1f));

            endMatchRestartButton = CreateModalButton(
                card.transform,
                "Btn_PlayAgain",
                GameLocalization.Text("CHƠI LẠI", "PLAY AGAIN"),
                new Vector2(-118f, -250f),
                new Vector2(210f, 48f),
                new Color(0.11f, 0.56f, 0.42f, 1f),
                OnEndMatchRestartClicked);

            endMatchMenuButton = CreateModalButton(
                card.transform,
                "Btn_MainMenu",
                GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU"),
                new Vector2(118f, -250f),
                new Vector2(210f, 48f),
                new Color(0.18f, 0.28f, 0.42f, 1f),
                OnEndMatchMenuClicked);

            endMatchOverlay.SetActive(false);
        }

        private TextMeshProUGUI CreateModalLabel(Transform parent, string name, Vector2 topAnchoredPos, Vector2 size, float fontSize, FontStyles style, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = topAnchoredPos;
            rt.sizeDelta = size;

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.raycastTarget = false;
            return tmp;
        }

        private Button CreateModalButton(Transform parent, string name, string label, Vector2 topAnchoredPos, Vector2 size, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = topAnchoredPos;
            rt.sizeDelta = size;

            Image img = go.GetComponent<Image>();
            img.color = bgColor;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.16f, 1.16f, 1.16f, 1f);
            cb.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            btn.colors = cb;
            btn.onClick.AddListener(onClick);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;

            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.text = label;
            tmp.fontSize = 16f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            return btn;
        }

        private void TriggerMeltdownExplosionFeedback()
        {
            CameraFollow.Shake(1.0f, 0.45f);
            GameAudioDirector.PlayMeltdownExplosion();
            EnsureFlashOverlay();
            if (explosionFlashOverlay == null)
            {
                return;
            }

            if (_flashCoroutine != null)
            {
                StopCoroutine(_flashCoroutine);
            }
            _flashCoroutine = StartCoroutine(PlayMeltdownFlashRoutine());
        }

        private void EnsureFlashOverlay()
        {
            if (explosionFlashOverlay != null)
            {
                return;
            }

            GameObject go = new GameObject("MeltdownExplosionFlash");
            go.transform.SetParent(transform, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            explosionFlashOverlay = go.AddComponent<Image>();
            explosionFlashOverlay.raycastTarget = false;
            explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
            explosionFlashOverlay.gameObject.SetActive(false);
        }

        private void ResetExplosionFlash()
        {
            if (_flashCoroutine != null)
            {
                StopCoroutine(_flashCoroutine);
                _flashCoroutine = null;
            }
            if (explosionFlashOverlay != null)
            {
                explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
                explosionFlashOverlay.gameObject.SetActive(false);
            }
        }

        private IEnumerator PlayMeltdownFlashRoutine()
        {
            explosionFlashOverlay.gameObject.SetActive(true);
            float duration = 1.15f;
            float elapsed = 0f;
            Color peakColor = new Color(1f, 0.82f, 0.42f, 0.92f);
            Color midColor = new Color(0.95f, 0.25f, 0.10f, 0.55f);

            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                Color c = t < 0.25f
                    ? Color.Lerp(peakColor, midColor, t / 0.25f)
                    : Color.Lerp(midColor, new Color(0.95f, 0.15f, 0.05f, 0f), (t - 0.25f) / 0.75f);
                explosionFlashOverlay.color = c;
                yield return null;
            }

            explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
            explosionFlashOverlay.gameObject.SetActive(false);
            _flashCoroutine = null;
        }

        private void HandleTimerTicked(float remainingSeconds)
        {
            if (countdownText != null && countdownText.gameObject.activeSelf)
            {
                countdownText.gameObject.SetActive(false);
            }

            if (objectiveTimerLabel == null) return;
            if (!objectiveTimerLabel.gameObject.activeSelf)
            {
                objectiveTimerLabel.gameObject.SetActive(true);
            }

            int minutes = Mathf.FloorToInt(remainingSeconds / 60f);
            int seconds = Mathf.FloorToInt(remainingSeconds % 60f);
            int tenths = Mathf.FloorToInt((remainingSeconds * 10f) % 10f);

            string colorHex = remainingSeconds <= 15f ? "#FF3333" : (remainingSeconds <= 30f ? "#FFAA00" : "#55FF55");
            objectiveTimerLabel.text = GameLocalization.Text(
                $"<color={colorHex}>THOÁT HIỂM TRƯỚC KHI NỔ: {minutes:00}:{seconds:00}.{tenths}</color>",
                $"<color={colorHex}>EVACUATE BEFORE MELTDOWN: {minutes:00}:{seconds:00}.{tenths}</color>");
            GameAudioDirector.PlayEvacTimerFeedback(Mathf.CeilToInt(remainingSeconds));
        }

        public static void ShowToast(string message, Color accentColor, float duration = 3.2f)
        {
            if (Instance != null)
            {
                Instance.ShowToastInternal(message, accentColor, duration);
            }
        }

        private void ShowToastInternal(string message, Color accentColor, float duration)
        {
            EnsureToastBanner();
            if (toastBanner == null || toastBannerText == null) return;

            if (_toastCoroutine != null)
            {
                StopCoroutine(_toastCoroutine);
            }

            toastBannerText.text = message;
            if (toastBannerBg != null)
            {
                toastBannerBg.color = new Color(0.05f, 0.08f, 0.13f, 0.92f);
            }
            toastBannerText.color = accentColor;
            toastBanner.SetActive(true);
            toastBanner.transform.SetAsLastSibling();
            if (endMatchOverlay != null && endMatchOverlay.activeSelf)
            {
                endMatchOverlay.transform.SetAsLastSibling();
            }

            _toastCoroutine = StartCoroutine(ToastLifetimeRoutine(duration));
        }

        private IEnumerator ToastLifetimeRoutine(float duration)
        {
            yield return new WaitForSecondsRealtime(Mathf.Max(0.5f, duration));
            if (toastBanner != null)
            {
                toastBanner.SetActive(false);
            }
            _toastCoroutine = null;
        }

        private void EnsureToastBanner()
        {
            if (toastBanner != null)
            {
                VietnameseUiFontUtility.EnsureValidFonts(toastBanner);
                return;
            }

            if (!VietnameseUiFontUtility.IsValid(runtimeEndUiFont))
            {
                runtimeEndUiFont = GetSharedVietnameseFont();
            }

            toastBanner = new GameObject("StatusToastBanner", typeof(RectTransform), typeof(Image));
            toastBanner.transform.SetParent(transform, false);
            RectTransform rt = toastBanner.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 158f);
            rt.sizeDelta = new Vector2(580f, 44f);

            toastBannerBg = toastBanner.GetComponent<Image>();
            toastBannerBg.color = new Color(0.05f, 0.08f, 0.13f, 0.92f);
            toastBannerBg.raycastTarget = false;

            GameObject txtGo = new GameObject("ToastText", typeof(RectTransform));
            txtGo.transform.SetParent(toastBanner.transform, false);
            RectTransform trt = txtGo.GetComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(16f, 4f);
            trt.offsetMax = new Vector2(-16f, -4f);

            toastBannerText = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) toastBannerText.font = runtimeEndUiFont;
            toastBannerText.fontSize = 15f;
            toastBannerText.enableAutoSizing = true;
            toastBannerText.fontSizeMin = 11.5f;
            toastBannerText.fontSizeMax = 15f;
            toastBannerText.fontStyle = FontStyles.Bold;
            toastBannerText.alignment = TextAlignmentOptions.Center;
            toastBannerText.raycastTarget = false;

            toastBanner.SetActive(false);
        }

        private static void CloseAllGameplayModals(bool keepControlLocked)
        {
            if (PauseMenuUI.Instance != null && PauseMenuUI.Instance.IsOpen) PauseMenuUI.Instance.ClosePauseMenu(restoreControl: false);
            if (WireTaskUI.Instance != null && WireTaskUI.Instance.IsOpen) WireTaskUI.Instance.CloseMinigame();
            if (ValveTaskUI.Instance != null && ValveTaskUI.Instance.IsOpen) ValveTaskUI.Instance.CloseMinigame();
            if (MemoryTaskUI.Instance != null && MemoryTaskUI.Instance.IsOpen) MemoryTaskUI.Instance.CloseMinigame();
            if (WaveformTaskUI.Instance != null && WaveformTaskUI.Instance.IsOpen) WaveformTaskUI.Instance.CloseMinigame();
            if (CalibrationTaskUI.Instance != null && CalibrationTaskUI.Instance.IsOpen) CalibrationTaskUI.Instance.CloseMinigame();
            if (PowerGridTaskUI.Instance != null && PowerGridTaskUI.Instance.IsOpen) PowerGridTaskUI.Instance.CloseMinigame();
            if (IsotopeTaskUI.Instance != null && IsotopeTaskUI.Instance.IsOpen) IsotopeTaskUI.Instance.CloseMinigame();
            if (CipherRingTaskUI.Instance != null && CipherRingTaskUI.Instance.IsOpen) CipherRingTaskUI.Instance.CloseMinigame();
            if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen) TaskIntermissionUI.Instance.TriggerExit();
            if (BedroomMissionTerminalUI.Instance != null && BedroomMissionTerminalUI.Instance.IsOpen) BedroomMissionTerminalUI.Instance.CloseTerminal();
            if (CrewOrientationTutorialUI.Instance != null && CrewOrientationTutorialUI.Instance.IsOpen) CrewOrientationTutorialUI.Instance.CloseTutorial();
            if (NodeBPowerControlUI.Instance != null && NodeBPowerControlUI.Instance.IsOpen) NodeBPowerControlUI.Instance.Close();
            if (DroneHUDOverlay.Instance != null && DroneHUDOverlay.Instance.IsOpen) DroneHUDOverlay.Instance.Close();

            RoomInspectionConsole[] consoles = FindObjectsByType<RoomInspectionConsole>(FindObjectsInactive.Include);
            for (int i = 0; i < consoles.Length; i++)
            {
                if (consoles[i] != null && consoles[i].IsTerminalOpen)
                {
                    consoles[i].CloseTerminal();
                }
            }

            if (keepControlLocked && PlayerController.Local != null)
            {
                PlayerController.Local.SetControlEnabled(false);
            }
        }
    }
}
