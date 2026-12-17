using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.EventBus;
using TheLastSignal.Core.Scoring;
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
        public static bool IsEndMatchReadyForHotkeys =>
            IsEndMatchVisible &&
            Instance._endMatchReadyForHotkeys &&
            !Instance._lastEndWasHostDisconnected;

        public struct EndMatchRosterRow
        {
            public string DisplayName;
            public string RoleLabel;
            public Color RoleColor;
            public string StatusLabel;
            public Color StatusColor;
            public bool IsLocalPlayer;
            public bool IsMonster;
            public int Score;
            public bool IsMvp;
            public string AwardCode;
            public string AwardLabel;
            public Color AwardColor;
            public string PerfSummary;
            public string Grade;
        }

        private sealed class EndMatchButtonFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
        {
            private Button targetButton;
            private Image targetImage;
            private Outline targetOutline;
            private Color baseBg;
            private Color baseOutline;
            private Vector3 baseScale = Vector3.one;

            public void Bind(Image img, Outline outline, Color bg, Color outlineColor)
            {
                if (targetButton == null) targetButton = GetComponent<Button>();
                targetImage = img;
                targetOutline = outline;
                baseBg = bg;
                baseOutline = outlineColor;
                baseScale = transform.localScale;
                if (targetImage != null) targetImage.color = bg;
                if (targetOutline != null) targetOutline.effectColor = outlineColor;
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (targetButton != null && !targetButton.interactable) return;
                transform.localScale = baseScale * 1.025f;
                if (targetImage != null)
                {
                    targetImage.color = Color.Lerp(baseBg, Color.white, 0.14f);
                }
                if (targetOutline != null)
                {
                    targetOutline.effectColor = new Color(
                        Mathf.Min(1f, baseOutline.r + 0.20f),
                        Mathf.Min(1f, baseOutline.g + 0.20f),
                        Mathf.Min(1f, baseOutline.b + 0.20f),
                        Mathf.Min(1f, baseOutline.a + 0.28f));
                }
                GameAudioDirector.PlayUiHover();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                transform.localScale = baseScale;
                if (targetImage != null) targetImage.color = baseBg;
                if (targetOutline != null) targetOutline.effectColor = baseOutline;
            }

            public void OnPointerClick(PointerEventData eventData)
            {
                if (targetButton != null && !targetButton.interactable) return;
                transform.localScale = baseScale;
                GameAudioDirector.PlayUiClick();
            }

            private void OnDisable()
            {
                transform.localScale = baseScale;
                if (targetImage != null) targetImage.color = baseBg;
                if (targetOutline != null) targetOutline.effectColor = baseOutline;
            }
        }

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
                if (TheLastSignal.UI.Tasks.MinigameTutorialUI.IsAnyOverlayOpenStatic || TheLastSignal.UI.Tasks.MinigameTutorialUI.WasClosedThisFrame) return true;
                if (MatchOnboardingSlideshowUI.IsOpenStatic || MatchOnboardingSlideshowUI.WasClosedThisFrame) return true;
                if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen) return true;
                if (BedroomMissionTerminalUI.Instance != null && BedroomMissionTerminalUI.Instance.IsOpen) return true;
                if (CrewOrientationTutorialUI.Instance != null && CrewOrientationTutorialUI.Instance.IsOpen) return true;
                if (NodeBPowerControlUI.Instance != null && NodeBPowerControlUI.Instance.IsOpen) return true;
                if (BugReportUI.Instance != null && BugReportUI.Instance.IsOpen) return true;

                RoomInspectionConsole[] unused_check = null;
                _ = unused_check;
                return RoomInspectionConsole.IsAnyOpen;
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
        private bool _lastEndIsCollapsed = false;
        private bool _subscribedSurvivalNotifications;
        public static float LatestEvacuationRemainingSeconds { get; private set; }

        // End-of-Match Win/Lose UI Panel (built dynamically if not wired in scene)
        private const int MaxEndMatchRosterRows = 4;

        private sealed class EndMatchRowWidgets
        {
            public GameObject Root;
            public Image RowBackground;
            public Outline RowOutline;
            public Image LocalMarker;
            public TextMeshProUGUI RankText;
            public TextMeshProUGUI NameText;
            public Image RolePillBg;
            public TextMeshProUGUI RoleText;
            public TextMeshProUGUI PerfText;
            public GameObject AwardPillGo;
            public Image AwardPillBg;
            public Outline AwardPillOutline;
            public TextMeshProUGUI AwardText;
            public Image StatusPillBg;
            public Outline StatusPillOutline;
            public TextMeshProUGUI StatusText;
            public TextMeshProUGUI ScoreText;
        }

        private sealed class EndMatchTelemetryWidgets
        {
            public Image BoxBg;
            public Outline BoxOutline;
            public Image TopStripe;
            public TextMeshProUGUI LabelText;
            public TextMeshProUGUI ValueText;
        }

        private GameObject endMatchOverlay;
        private CanvasGroup endMatchCardCanvasGroup;
        private RectTransform endMatchCardRect;
        private Image endMatchCardBg;
        private Outline endMatchCardOutline;
        private Image endMatchAccentBar;
        private Image[] endMatchCornerArms;
        private RawImage endMatchScanlineRaw;
        private Texture2D endMatchScanlineTexture;
        private Image endMatchAtmosphericGlow;
        private Image endMatchStatusDiamond;
        private TextMeshProUGUI endMatchTerminalCodeText;
        private TextMeshProUGUI endMatchModePillText;
        private Image endMatchBadgeBg;
        private Outline endMatchBadgeOutline;
        private TextMeshProUGUI endMatchBadgeText;
        private TextMeshProUGUI endMatchTitleText;
        private TextMeshProUGUI endMatchSubtitleText;
        private GameObject endMatchTelemetrySection;
        private EndMatchTelemetryWidgets[] endMatchTelemetryCards;
        private GameObject endMatchRosterSection;
        private TextMeshProUGUI endMatchRosterHeaderText;
        private EndMatchRowWidgets[] endMatchRosterRows;
        private TextMeshProUGUI endMatchClientNoticeText;
        private Button endMatchRestartButton;
        private EndMatchButtonFx endMatchRestartFx;
        private Image endMatchRestartImage;
        private Outline endMatchRestartOutline;
        private Button endMatchMenuButton;
        private EndMatchButtonFx endMatchMenuFx;
        private Image endMatchMenuImage;
        private Outline endMatchMenuOutline;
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
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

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

            ShadeTerrorHUD.GetOrCreate();
            TacticalPingHUD.GetOrCreate();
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
                GameManager.Instance.OnSurvivalNotification -= HandleSurvivalNotification;
                GameManager.Instance.OnSurvivalNotification += HandleSurvivalNotification;
                _subscribedSurvivalNotifications = true;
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
            }
            if (endMatchRestartButton != null)
            {
                TextMeshProUGUI rTxt = endMatchRestartButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (rTxt != null) rTxt.text = GameLocalization.Text("CHƠI LẠI [R]", "PLAY AGAIN [R]");
            }
            if (endMatchMenuButton != null)
            {
                TextMeshProUGUI mTxt = endMatchMenuButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (mTxt != null) mTxt.text = GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU");
            }
            if (endMatchOverlay != null && endMatchOverlay.activeSelf)
            {
                if (_lastEndWasHostDisconnected)
                {
                    ShowHostDisconnectedScreen(animate: false);
                }
                else
                {
                    ShowEndMatchScreen(_lastEndIsVictory, _lastEndIsMeltdown, playAudio: false, animate: false);
                }
            }
        }

        private bool _lastEndIsVictory = false;
        private bool _lastEndIsMeltdown = false;
        private bool _lastEndWasHostDisconnected = false;
        private bool _sessionClosedAfterEndMatch = false;
        private bool _endMatchReadyForHotkeys = false;
        private Coroutine _endMatchRevealCoroutine;

        private bool _hasEndMatchPreviewOverride;
        private bool _previewLocalIsMonster;
        private bool _previewIsMultiplayer;
        private bool _previewCanHostRestart;
        private float _previewDurationSec;
        private int _previewRepaired;
        private int _previewRequired;
        private bool _previewReactorOn;
        private bool _previewLocalIncapacitated;
        private EndMatchRosterRow[] _previewRoster;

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
            GameManager.Instance.OnSurvivalNotification -= HandleSurvivalNotification;
            GameManager.Instance.OnSurvivalNotification += HandleSurvivalNotification;
            _subscribedSurvivalNotifications = true;

            HandleObjectiveChanged(GameManager.Instance.CurrentObjective);
            HandleSessionStateChanged(GameManager.Instance.CurrentState);
        }

        private void OnDestroy()
        {
            CancelEndMatchRevealCoroutine();
            if (endMatchScanlineTexture != null)
            {
                Destroy(endMatchScanlineTexture);
                endMatchScanlineTexture = null;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            if (!_subscribedSurvivalNotifications && GameManager.Instance != null)
            {
                GameManager.Instance.OnSurvivalNotification -= HandleSurvivalNotification;
                GameManager.Instance.OnSurvivalNotification += HandleSurvivalNotification;
                _subscribedSurvivalNotifications = true;
            }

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
            rt.sizeDelta = new Vector2(460f, 308f);

            controlsSheetPanel.GetComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(controlsSheetPanel, SciFiUiTheme.PanelBgDark, SciFiUiTheme.BorderCyan, 2.5f, SciFiUiTheme.AccentCyan);

            GameObject titleGo = new GameObject("Title", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(controlsSheetPanel.transform, false);
            RectTransform trt = titleGo.GetComponent<RectTransform>();
            trt.anchorMin = new Vector2(0f, 1f);
            trt.anchorMax = new Vector2(1f, 1f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.anchoredPosition = new Vector2(0f, -16f);
            trt.sizeDelta = new Vector2(-32f, 28f);
            controlsSheetTitleText = titleGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset monoSheetFont = VietnameseUiFontUtility.GetMonoFont();
            if (monoSheetFont != null) controlsSheetTitleText.font = monoSheetFont;
            controlsSheetTitleText.fontSize = 15.5f;
            controlsSheetTitleText.fontStyle = FontStyles.Bold;
            controlsSheetTitleText.alignment = TextAlignmentOptions.Left;
            controlsSheetTitleText.raycastTarget = false;

            GameObject bodyGo = new GameObject("Body", typeof(RectTransform), typeof(TextMeshProUGUI));
            bodyGo.transform.SetParent(controlsSheetPanel.transform, false);
            RectTransform brt = bodyGo.GetComponent<RectTransform>();
            brt.anchorMin = new Vector2(0f, 0f);
            brt.anchorMax = new Vector2(1f, 1f);
            brt.offsetMin = new Vector2(18f, 16f);
            brt.offsetMax = new Vector2(-18f, -50f);
            controlsSheetBodyText = bodyGo.GetComponent<TextMeshProUGUI>();
            controlsSheetBodyText.fontSize = 14f;
            controlsSheetBodyText.lineSpacing = 5.5f;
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
                    "• <b>[WASD]</b> Di chuyển  •  <b>[Chuột]</b> Ngắm hướng tấn công & lướt\n" +
                    "• <b>[Chuột Trái / F]</b> Cào xé (50 sát thương / Kết liễu mục tiêu gục)\n" +
                    "• <b>[Chuột Phải / Space]</b> Lướt Bóng (Hồi 6 giây)\n" +
                    "• <b>[Enter]</b> Mở bảng khiêu khích ([1-5])\n" +
                    "• <b>[Esc]</b> Tạm dừng / Cài đặt\n\n" +
                    "<color=#FFAA00>Mẹo:</color> Tránh vùng đèn sáng (-30% tốc độ) và xung EMP của Hậu Cần.",
                    "• <b>[WASD]</b> Move  •  <b>[Mouse]</b> Aim Slash & Dash\n" +
                    "• <b>[LMB / F]</b> Claw Slash (50 damage / Execute downed)\n" +
                    "• <b>[RMB / Space]</b> Shadow Dash (6s cooldown)\n" +
                    "• <b>[Enter]</b> Open Taunt Picker ([1-5])\n" +
                    "• <b>[Esc]</b> Pause / Settings\n\n" +
                    "<color=#FFAA00>Tip:</color> Avoid bright light zones (-30% speed) and Logistics EMP Pulse.");
            }
            else
            {
                controlsSheetTitleText.text = GameLocalization.Text(
                    "<color=#00E5FF>PHÍM TẮT // PHI HÀNH ĐOÀN</color>  <color=#8899AA>([H] Đóng)</color>",
                    "<color=#00E5FF>CONTROLS // CREW</color>  <color=#8899AA>([H] Close)</color>");
                controlsSheetBodyText.text = GameLocalization.Text(
                    "• <b>[WASD]</b> Di chuyển  •  <b>[Shift]</b> Chạy nhanh\n" +
                    "• <b>[E]</b> Tương tác trạm / Cứu đồng đội / Lái Drone\n" +
                    "• <b>[F]</b> Bật / tắt đèn pin\n" +
                    "• <b>[Q]</b> Xung EMP làm choáng The Shade (Hậu Cần)\n" +
                    "• <b>[M]</b> Bản đồ  •  <b>[G / Chuột giữa]</b> Đánh dấu\n" +
                    "• <b>[V]</b> Giữ nói bộ đàm  •  <b>[Enter]</b> Nhắn đội (<b>[Tab]</b> đổi Khiêu khích)\n" +
                    "• <b>[Esc]</b> Thoát trạm / Tạm dừng",
                    "• <b>[WASD]</b> Move  •  <b>[Shift]</b> Sprint\n" +
                    "• <b>[E]</b> Interact / Revive / Pilot Drone\n" +
                    "• <b>[F]</b> Toggle Flashlight\n" +
                    "• <b>[Q]</b> EMP Pulse — Stun The Shade (Logistics)\n" +
                    "• <b>[M]</b> Toggle Map  •  <b>[G / MMB]</b> Tactical Ping\n" +
                    "• <b>[V]</b> Hold to Talk  •  <b>[Enter]</b> Team Chat (<b>[Tab]</b> switch to Taunt)\n" +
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
                GameManager.Instance.OnSurvivalNotification -= HandleSurvivalNotification;
                _subscribedSurvivalNotifications = false;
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
                return GameLocalization.Text("Lò phản ứng sắp nổ! Chạy về Phòng An Toàn (Khoang Khí Áp)!", "Reactor meltdown imminent! Run back to Safe Room (Airlock)!");
            }
            if (objective.Id == "activate_reactor")
            {
                bool readyForLever = GameManager.Instance != null
                    && GameManager.Instance.RepairedMachinesCount >= GameManager.Instance.RequiredRepairs;
                return readyForLever
                    ? GameLocalization.Text("Đã sửa đủ trạm! Gạt cần Lò Phản Ứng để mở lối thoát", "All repairs complete! Pull the Reactor Core lever to unlock exit")
                    : GameLocalization.Text("Xuống Tầng Dưới sửa đủ các trạm rồi kích hoạt Lò Phản Ứng", "Repair stations on the Lower Deck, then activate the Reactor Core");
            }
            if (objective.Id == "reach_exit")
            {
                return GameLocalization.Text("Di chuyển về Phòng An Toàn (Khoang Khí Áp)", "Proceed to the Safe Room (Airlock)");
            }
            return objective.Description;
        }

        private void EnsureObjectiveTrackerCard()
        {
            if (objectiveCard != null) return;
            if (runtimeEndUiFont == null) runtimeEndUiFont = GetSharedVietnameseFont();
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            objectiveCard = new GameObject("ObjectiveTrackerCard", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            objectiveCard.transform.SetParent(transform, false);
            RectTransform rt = objectiveCard.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(24f, -18f);
            rt.sizeDelta = new Vector2(416f, 0f);

            objectiveCard.GetComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(objectiveCard, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 2f, SciFiUiTheme.AccentCyan);

            ContentSizeFitter csf = objectiveCard.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup vlg = objectiveCard.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 12, 11);
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            objectivePhaseLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("MỤC TIÊU  //  GIAI ĐOẠN 1/3", "OBJECTIVE  //  PHASE 1/3"), SciFiUiTheme.AccentCyan, 12.5f, FontStyles.Bold, 17f, monoFont);
            objectiveDescLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("Xuống Tầng Dưới & Kích hoạt Lò Phản Ứng", "Reach Lower Deck & Activate Reactor Core"), SciFiUiTheme.TextPrimary, 15f, FontStyles.Bold, 0f, displayFont);
            objectiveTimerLabel = CreateCardLabel(objectiveCard.transform, string.Empty, SciFiUiTheme.AccentCrimson, 17f, FontStyles.Bold, 24f, monoFont);
            objectiveTimerLabel.gameObject.SetActive(false);

            objectiveHintLabel = CreateCardLabel(objectiveCard.transform, GameLocalization.Text("[Esc] Tạm dừng  •  [M] Bản đồ  •  [F] Đèn pin  •  [H] Phím tắt", "[Esc] Pause  •  [M] Map  •  [F] Flashlight  •  [H] Controls"),
                SciFiUiTheme.TextMuted, 12.5f, FontStyles.Normal, 17f);
        }

        private TextMeshProUGUI CreateCardLabel(Transform parent, string text, Color color, float fontSize, FontStyles style, float fixedHeight, TMP_FontAsset fontOverride = null)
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
            TMP_FontAsset resolved = fontOverride != null ? fontOverride : runtimeEndUiFont;
            if (resolved != null) tmp.font = resolved;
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
                LatestEvacuationRemainingSeconds = 0f;
                _hasTriggeredMeltdownFlash = false;
                _lastEndIsCollapsed = false;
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
                if (_endMatchRevealCoroutine == null && (endMatchOverlay == null || !endMatchOverlay.activeSelf))
                {
                    ShowEndMatchScreen(isVictory: true, isMeltdown: false, playAudio: true, animate: true);
                }
                return;
            }

            if (state == GameSessionState.Lose || state == GameSessionState.GameOver)
            {
                CloseAllGameplayModals(keepControlLocked: true);
                bool isMeltdown = _lastObjective.Status == ObjectiveStatus.Failed
                    && _lastObjective.Id == ObjectiveData.EvacuateObjectiveId;
                bool isCollapsed = !isMeltdown && GameManager.Instance != null && GameManager.Instance.IsStationCollapsed;
                if ((isMeltdown || isCollapsed) && !_hasTriggeredMeltdownFlash)
                {
                    _hasTriggeredMeltdownFlash = true;
                    TriggerMeltdownExplosionFeedback();
                }

                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
                if (_endMatchRevealCoroutine == null && (endMatchOverlay == null || !endMatchOverlay.activeSelf))
                {
                    ShowEndMatchScreen(isVictory: false, isMeltdown: isMeltdown, isCollapsed: isCollapsed, playAudio: true, animate: true);
                }
                return;
            }

            if (state == GameSessionState.HostDisconnected)
            {
                CloseAllGameplayModals(keepControlLocked: true);
                ShowHostDisconnectedScreen(animate: true);
                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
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
                default:
                    sessionStatusText.text = string.Empty;
                    break;
            }
        }

        public void RefreshEndMatchRosterIfVisible()
        {
            if (endMatchOverlay != null && endMatchOverlay.activeSelf && !_lastEndWasHostDisconnected && !_hasEndMatchPreviewOverride)
            {
                ShowEndMatchScreen(_lastEndIsVictory, _lastEndIsMeltdown, _lastEndIsCollapsed, playAudio: false, animate: false);
            }
        }

        public void NotifySessionClosedAfterEndMatch()
        {
            _sessionClosedAfterEndMatch = true;
            if (endMatchRestartButton != null)
            {
                endMatchRestartButton.gameObject.SetActive(false);
                endMatchRestartButton.interactable = false;
            }
            if (endMatchOverlay != null && endMatchOverlay.activeSelf && !_lastEndWasHostDisconnected)
            {
                RefreshEndMatchClientNotice(canHostRestart: false);
                ForceRebuildEndMatchLayout();
            }
        }

        public void ShowEndMatchPreview(
            bool isVictory,
            bool isMeltdown,
            bool isHostDisconnected,
            bool localIsMonster,
            bool isMultiplayer,
            bool canHostRestart,
            float durationSec,
            int repaired,
            int required,
            bool reactorOn,
            bool localIncapacitated,
            EndMatchRosterRow[] roster)
        {
            _hasEndMatchPreviewOverride = true;
            _previewLocalIsMonster = localIsMonster;
            _previewIsMultiplayer = isMultiplayer;
            _previewCanHostRestart = canHostRestart;
            _previewDurationSec = Mathf.Max(0f, durationSec);
            _previewRepaired = Mathf.Max(0, repaired);
            _previewRequired = Mathf.Max(1, required);
            _previewReactorOn = reactorOn;
            _previewLocalIncapacitated = localIncapacitated;
            _previewRoster = roster;
            _sessionClosedAfterEndMatch = false;

            if (isHostDisconnected)
            {
                ShowHostDisconnectedScreen(animate: false);
            }
            else
            {
                ShowEndMatchScreen(isVictory, isMeltdown, playAudio: false, animate: false);
            }
        }

        public void ClearEndMatchPreview()
        {
            _hasEndMatchPreviewOverride = false;
            _previewRoster = null;
            _sessionClosedAfterEndMatch = false;
        }

        private void CancelEndMatchRevealCoroutine()
        {
            if (_endMatchRevealCoroutine != null)
            {
                StopCoroutine(_endMatchRevealCoroutine);
                _endMatchRevealCoroutine = null;
            }
        }

        private void ShowEndMatchScreen(bool isVictory, bool isMeltdown, bool isCollapsed = false, bool playAudio = true, bool animate = true)
        {
            if (!_hasEndMatchPreviewOverride && RoomLobbyUI.IsLobbyVisible)
            {
                return;
            }

            CancelEndMatchRevealCoroutine();

            _lastEndIsVictory = isVictory;
            _lastEndIsMeltdown = isMeltdown;
            _lastEndIsCollapsed = isCollapsed && !isMeltdown && !isVictory;
            _lastEndWasHostDisconnected = false;
            bool cataclysmFailure = isMeltdown || _lastEndIsCollapsed;

            EnsureEndMatchUi();
            if (endMatchOverlay == null)
            {
                return;
            }

            bool localIsMonster = _hasEndMatchPreviewOverride
                ? _previewLocalIsMonster
                : (PlayerController.Local != null && PlayerController.Local.IsMonster);
            bool displayVictory = localIsMonster ? !isVictory : isVictory;

            GameManager gm = GameManager.Instance;
            EndMatchRosterRow[] roster = _hasEndMatchPreviewOverride
                ? _previewRoster
                : CollectLiveRoster(isVictory, cataclysmFailure);

            bool isMultiplayer = _hasEndMatchPreviewOverride
                ? _previewIsMultiplayer
                : (Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsListening)
                  || (roster != null && roster.Length >= 2);

            float elapsed = _hasEndMatchPreviewOverride
                ? _previewDurationSec
                : (gm != null && gm.MatchElapsedSeconds > 0f
                    ? gm.MatchElapsedSeconds
                    : (_matchStartRealtime > 0f ? Mathf.Max(0f, Time.unscaledTime - _matchStartRealtime) : 0f));

            int repaired = _hasEndMatchPreviewOverride ? _previewRepaired : (gm != null ? gm.RepairedMachinesCount : 0);
            int required = _hasEndMatchPreviewOverride ? _previewRequired : (gm != null ? gm.RequiredRepairs : 6);
            bool reactorOn = _hasEndMatchPreviewOverride ? _previewReactorOn : (gm != null && gm.IsReactorActivated) || isMeltdown || isVictory;

            bool localIncapacitated = _hasEndMatchPreviewOverride
                ? _previewLocalIncapacitated
                : (!localIsMonster && PlayerController.Local != null && PlayerController.Local.TryGetComponent(out PlayerHealth localPh) &&
                   (localPh.IsDowned || localPh.IsDead));

            bool canHostRestart = _hasEndMatchPreviewOverride
                ? (_previewCanHostRestart && !_sessionClosedAfterEndMatch)
                : (!_sessionClosedAfterEndMatch && (gm == null || gm.IsHostAuthoritative));

            Color accent = displayVictory
                ? new Color(0.18f, 0.88f, 0.58f, 1f)
                : (cataclysmFailure && !localIsMonster
                    ? new Color(1.00f, 0.42f, 0.16f, 1f)
                    : new Color(0.95f, 0.28f, 0.30f, 1f));

            ApplyCardTheme(accent);

            if (endMatchTerminalCodeText != null)
            {
                if (localIsMonster)
                {
                    endMatchTerminalCodeText.text = displayVictory
                        ? GameLocalization.Text("THE SHADE // SĂN MỒI THÀNH CÔNG", "THE SHADE // APEX HUNT")
                        : GameLocalization.Text("THE SHADE // CON MỒI ĐÃ THOÁT", "THE SHADE // PREY ESCAPED");
                }
                else
                {
                    endMatchTerminalCodeText.text = displayVictory
                        ? GameLocalization.Text("TÍN HIỆU // SƠ TÁN THÀNH CÔNG", "SIGNAL // EXTRACTION COMPLETE")
                        : (isMeltdown
                            ? GameLocalization.Text("CẢNH BÁO // LÒ PHẢN ỨNG NỔ", "ALERT // CORE MELTDOWN")
                            : (_lastEndIsCollapsed
                                ? GameLocalization.Text("CẢNH BÁO // CẠN DƯỠNG KHÍ", "ALERT // LIFE SUPPORT DEPLETED")
                                : GameLocalization.Text("TÍN HIỆU // THE SHADE HẠ GỤC", "SIGNAL // SHADE ELIMINATION")));
                }
            }

            if (endMatchModePillText != null)
            {
                if (isMultiplayer)
                {
                    endMatchModePillText.text = GameLocalization.Text("TRỰC TUYẾN • 3 ĐẤU 1", "ONLINE • 3V1");
                }
                else
                {
                    string diffLabel = GameManager.SelectedSoloDifficulty switch
                    {
                        SoloDifficulty.Easy => GameLocalization.Text("DỄ", "EASY"),
                        SoloDifficulty.Hard => GameLocalization.Text("KHÓ", "HARD"),
                        _ => GameLocalization.Text("TRUNG BÌNH", "NORMAL")
                    };
                    endMatchModePillText.text = GameLocalization.Text($"CHƠI ĐƠN • {diffLabel}", $"SOLO • {diffLabel}");
                }
            }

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
                    if (displayVictory)
                    {
                        endMatchBadgeText.text = isMultiplayer
                            ? GameLocalization.Text("ĐỘI SƠ TÁN THÀNH CÔNG", "CREW EXTRACTION COMPLETE")
                            : GameLocalization.Text("HOÀN THÀNH SỨ MỆNH", "MISSION ACCOMPLISHED");
                    }
                    else if (isMeltdown || _lastEndIsCollapsed)
                    {
                        endMatchBadgeText.text = GameLocalization.Text("MẤT TÍN HIỆU", "SIGNAL LOST");
                    }
                    else
                    {
                        endMatchBadgeText.text = isMultiplayer
                            ? GameLocalization.Text("PHI HÀNH ĐOÀN BỊ TIÊU DIỆT", "CREW ELIMINATED")
                            : GameLocalization.Text("BỊ THE SHADE HẠ GỤC", "KILLED BY THE SHADE");
                    }
                }
            }

            if (endMatchTitleText != null)
            {
                endMatchTitleText.color = displayVictory
                    ? new Color(0.32f, 0.96f, 0.68f, 1f)
                    : (cataclysmFailure && !localIsMonster
                        ? new Color(1.00f, 0.48f, 0.22f, 1f)
                        : new Color(1.00f, 0.36f, 0.38f, 1f));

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
                            : (_lastEndIsCollapsed
                                ? GameLocalization.Text("TRẠM SỤP ĐỔ", "STATION COLLAPSED")
                                : GameLocalization.Text("THẤT BẠI", "DEFEAT")));
                }
            }

            if (endMatchSubtitleText != null)
            {
                if (localIsMonster)
                {
                    endMatchSubtitleText.text = displayVictory
                        ? (isMeltdown
                            ? GameLocalization.Text(
                                "Lò phản ứng phát nổ trước khi phi hành đoàn kịp trốn thoát khỏi trạm!",
                                "The Reactor meltdown trapped the remaining crew inside the station!")
                            : (_lastEndIsCollapsed
                                ? GameLocalization.Text(
                                    "Hệ thống dưỡng khí của trạm đã cạn kiệt trước khi phi hành đoàn kịp thoát thân!",
                                    "Station life support failed before the crew could unlock the exit!")
                                : GameLocalization.Text(
                                    "Toàn bộ phi hành đoàn đã bị tiêu diệt. Bóng tối hoàn toàn nuốt trọn trạm.",
                                    "All Survivors have been eliminated. Darkness claims the station.")))
                        : GameLocalization.Text(
                            "Phi hành đoàn đã kích hoạt lò phản ứng và thoát khỏi trạm thành công.",
                            "The Survivors activated the Reactor Core and escaped the station.");
                }
                else if (isMultiplayer)
                {
                    if (displayVictory)
                    {
                        endMatchSubtitleText.text = localIncapacitated
                            ? GameLocalization.Text(
                                "Đồng đội của bạn đã kích hoạt lò phản ứng và thoát về Phòng An Toàn!",
                                "Your surviving crewmates activated the Reactor Core and extracted!")
                            : GameLocalization.Text(
                                "Phi hành đoàn đã kích hoạt lò phản ứng và thoát về Phòng An Toàn thành công!",
                                "Your crew activated the Reactor Core and extracted to the Safe Room!");
                    }
                    else
                    {
                        endMatchSubtitleText.text = isMeltdown
                            ? GameLocalization.Text(
                                "Không thành viên nào kịp về Phòng An Toàn trước khi lò phản ứng phát nổ.",
                                "No crewmember reached the Safe Room before Reactor Core meltdown.")
                            : (_lastEndIsCollapsed
                                ? GameLocalization.Text(
                                    "Hết thời gian sinh tồn — dưỡng khí và điện lực toàn trạm đã sụp đổ.",
                                    "Survival time expired — station life support collapsed before extraction.")
                                : GameLocalization.Text(
                                    "Toàn bộ phi hành đoàn đã bị The Shade hạ gục trong trạm nghiên cứu.",
                                    "The entire crew was eliminated by The Shade inside the research station."));
                    }
                }
                else
                {
                    endMatchSubtitleText.text = displayVictory
                        ? GameLocalization.Text(
                            "Bạn đã kích hoạt lò phản ứng và thoát về phòng an toàn thành công!",
                            "You activated the Reactor Core and extracted to the Safe Room!")
                        : (isMeltdown
                            ? GameLocalization.Text(
                                "Không kịp quay về phòng an toàn trước khi lò phản ứng phát nổ.",
                                "Failed to reach the Safe Room before Reactor Core meltdown.")
                            : (_lastEndIsCollapsed
                                ? GameLocalization.Text(
                                    "Hết thời gian sinh tồn — hệ thống dưỡng khí đã cạn trước khi bạn kích hoạt lò phản ứng.",
                                    "Survival time expired — life support depleted before reactor activation.")
                                : GameLocalization.Text(
                                    "Bạn đã bị The Shade hạ gục trong trạm nghiên cứu.",
                                    "You were eliminated by The Shade inside the research station.")));
                }
            }

            // Telemetry cards (3 columns)
            if (endMatchTelemetrySection != null)
            {
                endMatchTelemetrySection.SetActive(true);
            }
            PopulateTelemetryCards(accent, localIsMonster, displayVictory, cataclysmFailure, isMultiplayer, elapsed, repaired, required, reactorOn, roster);

            // Roster table (only for Multiplayer with >= 2 participants)
            PopulateRosterSection(roster);

            // Client waiting / server closed notice
            RefreshEndMatchClientNotice(canHostRestart);

            // Action buttons
            ApplyActionButtonStates(accent, displayVictory, canHostRestart, isHostDisconnected: false);

            ForceRebuildEndMatchLayout();

            float delaySeconds = (animate && cataclysmFailure) ? 0.85f : 0f;
            if (animate)
            {
                _endMatchRevealCoroutine = StartCoroutine(RevealEndMatchRoutine(delaySeconds, playAudio, displayVictory, cataclysmFailure));
            }
            else
            {
                endMatchOverlay.SetActive(true);
                endMatchOverlay.transform.SetAsLastSibling();
                if (endMatchCardCanvasGroup != null) endMatchCardCanvasGroup.alpha = 1f;
                if (endMatchCardRect != null) endMatchCardRect.localScale = Vector3.one;
                _endMatchReadyForHotkeys = true;
                if (playAudio && (displayVictory || !cataclysmFailure))
                {
                    GameAudioDirector.PlayMatchResult(displayVictory);
                }
            }
        }

        private void ShowHostDisconnectedScreen(bool animate = true)
        {
            if (!_hasEndMatchPreviewOverride && RoomLobbyUI.IsLobbyVisible) return;

            CancelEndMatchRevealCoroutine();
            _lastEndWasHostDisconnected = true;

            EnsureEndMatchUi();
            if (endMatchOverlay == null) return;

            Color warn = new Color(1.0f, 0.66f, 0.16f, 1f);
            ApplyCardTheme(warn);

            if (endMatchTerminalCodeText != null) endMatchTerminalCodeText.text = GameLocalization.Text("MẠNG // MẤT KẾT NỐI", "NETWORK // LINK LOST");
            if (endMatchModePillText != null) endMatchModePillText.text = GameLocalization.Text("TRỰC TUYẾN • MẤT KẾT NỐI", "ONLINE • DISCONNECTED");

            if (endMatchBadgeText != null)
            {
                endMatchBadgeText.color = warn;
                endMatchBadgeText.text = GameLocalization.Text("MẤT KẾT NỐI", "CONNECTION LOST");
            }
            if (endMatchTitleText != null)
            {
                endMatchTitleText.color = warn;
                endMatchTitleText.text = GameLocalization.Text("MẤT KẾT NỐI TỚI CHỦ PHÒNG", "HOST CONNECTION LOST");
            }
            if (endMatchSubtitleText != null)
            {
                endMatchSubtitleText.text = GameLocalization.Text(
                    "Phiên chơi đã kết thúc vì mất kết nối với chủ phòng.\nQuay về Menu chính để tạo hoặc vào phòng mới.",
                    "The session ended because the host disconnected.\nReturn to Main Menu to create or join a new room.");
            }

            if (endMatchTelemetrySection != null) endMatchTelemetrySection.SetActive(false);
            if (endMatchRosterSection != null) endMatchRosterSection.SetActive(false);
            if (endMatchClientNoticeText != null) endMatchClientNoticeText.transform.parent.gameObject.SetActive(false);

            ApplyActionButtonStates(warn, displayVictory: false, canHostRestart: false, isHostDisconnected: true);
            ForceRebuildEndMatchLayout();

            if (animate)
            {
                _endMatchRevealCoroutine = StartCoroutine(RevealEndMatchRoutine(0f, playAudio: false, displayVictory: false, isMeltdown: false));
            }
            else
            {
                endMatchOverlay.SetActive(true);
                endMatchOverlay.transform.SetAsLastSibling();
                if (endMatchCardCanvasGroup != null) endMatchCardCanvasGroup.alpha = 1f;
                if (endMatchCardRect != null) endMatchCardRect.localScale = Vector3.one;
                _endMatchReadyForHotkeys = false;
            }
        }

        private IEnumerator RevealEndMatchRoutine(float delaySeconds, bool playAudio, bool displayVictory, bool isMeltdown)
        {
            _endMatchReadyForHotkeys = false;

            if (delaySeconds > 0f)
            {
                yield return new WaitForSecondsRealtime(delaySeconds);
            }

            if (endMatchOverlay == null)
            {
                _endMatchRevealCoroutine = null;
                yield break;
            }

            endMatchOverlay.SetActive(true);
            endMatchOverlay.transform.SetAsLastSibling();
            if (endMatchCardCanvasGroup != null) endMatchCardCanvasGroup.alpha = 0f;
            if (endMatchCardRect != null) endMatchCardRect.localScale = new Vector3(0.94f, 0.94f, 1f);

            ForceRebuildEndMatchLayout();

            if (playAudio && (displayVictory || !isMeltdown))
            {
                GameAudioDirector.PlayMatchResult(displayVictory);
            }

            float animDuration = 0.34f;
            float t = 0f;
            while (t < animDuration)
            {
                t += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(t / animDuration);
                float ease = 1f - Mathf.Pow(1f - u, 3f);
                if (endMatchCardCanvasGroup != null) endMatchCardCanvasGroup.alpha = ease;
                if (endMatchCardRect != null)
                {
                    float s = Mathf.Lerp(0.94f, 1f, ease);
                    endMatchCardRect.localScale = new Vector3(s, s, 1f);
                }
                yield return null;
            }

            if (endMatchCardCanvasGroup != null) endMatchCardCanvasGroup.alpha = 1f;
            if (endMatchCardRect != null) endMatchCardRect.localScale = Vector3.one;

            yield return new WaitForSecondsRealtime(0.30f);
            _endMatchReadyForHotkeys = true;
            _endMatchRevealCoroutine = null;
        }

        private void ApplyCardTheme(Color accent)
        {
            if (endMatchAccentBar != null) endMatchAccentBar.color = accent;
            if (endMatchStatusDiamond != null) endMatchStatusDiamond.color = accent;
            if (endMatchCardOutline != null) endMatchCardOutline.effectColor = new Color(accent.r, accent.g, accent.b, 0.58f);
            if (endMatchAtmosphericGlow != null) endMatchAtmosphericGlow.color = new Color(accent.r, accent.g, accent.b, 0.036f);
            if (endMatchBadgeBg != null) endMatchBadgeBg.color = new Color(accent.r * 0.18f, accent.g * 0.18f, accent.b * 0.18f, 0.92f);
            if (endMatchBadgeOutline != null) endMatchBadgeOutline.effectColor = new Color(accent.r, accent.g, accent.b, 0.55f);

            if (endMatchCornerArms != null)
            {
                Color cornerColor = new Color(accent.r, accent.g, accent.b, 0.90f);
                for (int i = 0; i < endMatchCornerArms.Length; i++)
                {
                    if (endMatchCornerArms[i] != null) endMatchCornerArms[i].color = cornerColor;
                }
            }
        }

        private void PopulateTelemetryCards(
            Color accent,
            bool localIsMonster,
            bool displayVictory,
            bool isMeltdown,
            bool isMultiplayer,
            float elapsed,
            int repaired,
            int required,
            bool reactorOn,
            EndMatchRosterRow[] roster)
        {
            if (endMatchTelemetryCards == null || endMatchTelemetryCards.Length < 3) return;

            int mins = Mathf.FloorToInt(elapsed / 60f);
            int secs = Mathf.FloorToInt(elapsed % 60f);

            // Tile 0: Duration
            endMatchTelemetryCards[0].LabelText.text = localIsMonster
                ? GameLocalization.Text("THỜI GIAN ĐI SĂN", "HUNT DURATION")
                : GameLocalization.Text("THỜI GIAN SINH TỒN", "TIME SURVIVED");
            endMatchTelemetryCards[0].ValueText.text = $"{mins:00}:{secs:00}";
            endMatchTelemetryCards[0].ValueText.color = Color.white;
            endMatchTelemetryCards[0].TopStripe.color = accent;

            // Tile 1: Objectives / Reactor
            endMatchTelemetryCards[1].LabelText.text = GameLocalization.Text("TIẾN ĐỘ SỬA / LÒ PHẢN ỨNG", "REPAIRS / REACTOR");
            string reactorLabel = reactorOn
                ? GameLocalization.Text("ĐÃ BẬT", "ONLINE")
                : GameLocalization.Text("CHƯA BẬT", "OFFLINE");
            endMatchTelemetryCards[1].ValueText.text = $"{repaired}/{required}  •  {reactorLabel}";
            endMatchTelemetryCards[1].ValueText.color = reactorOn
                ? new Color(0.45f, 0.94f, 0.72f, 1f)
                : new Color(0.86f, 0.91f, 0.98f, 1f);
            endMatchTelemetryCards[1].TopStripe.color = reactorOn
                ? new Color(0.22f, 0.85f, 0.58f, 1f)
                : new Color(0.38f, 0.52f, 0.72f, 1f);

            // Tile 2: Extraction count (MP) or Local Status (Solo)
            if (isMultiplayer && roster != null && roster.Length > 0)
            {
                int totalSurvivors = 0;
                int escapedSurvivors = 0;
                string escapedTagVi = "ĐÃ THOÁT";
                string escapedTagEn = "ESCAPED";
                for (int i = 0; i < roster.Length; i++)
                {
                    if (roster[i].IsMonster) continue;
                    totalSurvivors++;
                    if (roster[i].StatusLabel == escapedTagVi || roster[i].StatusLabel == escapedTagEn)
                    {
                        escapedSurvivors++;
                    }
                }
                endMatchTelemetryCards[2].LabelText.text = GameLocalization.Text("SỐ NGƯỜI THOÁT", "CREW EXTRACTED");
                endMatchTelemetryCards[2].ValueText.text = $"{escapedSurvivors} / {Mathf.Max(1, totalSurvivors)}";
                endMatchTelemetryCards[2].ValueText.color = escapedSurvivors > 0
                    ? new Color(0.36f, 0.94f, 0.68f, 1f)
                    : new Color(0.98f, 0.44f, 0.44f, 1f);
                endMatchTelemetryCards[2].TopStripe.color = endMatchTelemetryCards[2].ValueText.color;
            }
            else
            {
                endMatchTelemetryCards[2].LabelText.text = GameLocalization.Text("TRẠNG THÁI", "FINAL STATUS");
                string soloStatus = displayVictory
                    ? GameLocalization.Text("ĐÃ THOÁT", "EXTRACTED")
                    : (isMeltdown
                        ? GameLocalization.Text("KHÔNG KỊP THOÁT", "LOST IN MELTDOWN")
                        : GameLocalization.Text("BỊ HẠ GỤC", "ELIMINATED"));
                endMatchTelemetryCards[2].ValueText.text = soloStatus;
                endMatchTelemetryCards[2].ValueText.color = accent;
                endMatchTelemetryCards[2].TopStripe.color = accent;
            }

            // Tile 3: Local Performance Score & MVP / Grade
            if (endMatchTelemetryCards.Length >= 4)
            {
                bool foundLocal = false;
                EndMatchRosterRow localRow = default;
                if (roster != null)
                {
                    for (int i = 0; i < roster.Length; i++)
                    {
                        if (roster[i].IsLocalPlayer)
                        {
                            foundLocal = true;
                            localRow = roster[i];
                            break;
                        }
                    }
                }

                Color mvpGold = new Color(1.00f, 0.78f, 0.22f, 1f);
                endMatchTelemetryCards[3].LabelText.text = GameLocalization.Text("ĐIỂM HIỆU SUẤT", "YOUR SCORE");
                if (foundLocal)
                {
                    string grade = string.IsNullOrEmpty(localRow.Grade) ? "C" : localRow.Grade;
                    string rankTag = localRow.IsMvp
                        ? "MVP"
                        : $"{GameLocalization.Text("HẠNG", "RANK")} {grade}";
                    endMatchTelemetryCards[3].ValueText.text = $"{localRow.Score:N0}  •  {rankTag}";

                    Color scoreTint = localRow.IsMvp
                        ? mvpGold
                        : (grade == "S"
                            ? new Color(0.36f, 0.96f, 0.76f, 1f)
                            : (grade == "A"
                                ? new Color(0.38f, 0.84f, 1.00f, 1f)
                                : new Color(0.86f, 0.91f, 0.98f, 1f)));
                    endMatchTelemetryCards[3].ValueText.color = scoreTint;
                    endMatchTelemetryCards[3].TopStripe.color = localRow.IsMvp ? mvpGold : scoreTint;
                }
                else
                {
                    endMatchTelemetryCards[3].ValueText.text = "--";
                    endMatchTelemetryCards[3].ValueText.color = new Color(0.70f, 0.78f, 0.88f, 1f);
                    endMatchTelemetryCards[3].TopStripe.color = accent;
                }
            }
        }

        private void PopulateRosterSection(EndMatchRosterRow[] roster)
        {
            if (endMatchRosterSection == null || endMatchRosterRows == null) return;

            bool showRoster = roster != null && roster.Length >= 2;
            endMatchRosterSection.SetActive(showRoster);
            if (!showRoster) return;

            if (endMatchRosterHeaderText != null)
            {
                endMatchRosterHeaderText.text = GameLocalization.Text(
                    "BẢNG XẾP HẠNG HIỆU SUẤT & MVP",
                    "PERFORMANCE LEADERBOARD & MVP");
            }

            Color mvpGold = new Color(1.00f, 0.78f, 0.22f, 1f);
            Color localCyan = new Color(0.28f, 0.88f, 0.96f, 1f);

            int count = Mathf.Min(roster.Length, endMatchRosterRows.Length);
            for (int i = 0; i < endMatchRosterRows.Length; i++)
            {
                EndMatchRowWidgets row = endMatchRosterRows[i];
                if (row == null || row.Root == null) continue;

                if (i >= count)
                {
                    row.Root.SetActive(false);
                    continue;
                }

                EndMatchRosterRow data = roster[i];
                row.Root.SetActive(true);
                row.RowBackground.color = data.IsMvp
                    ? (data.IsLocalPlayer
                        ? new Color(0.11f, 0.12f, 0.08f, 0.97f)
                        : new Color(0.10f, 0.085f, 0.042f, 0.96f))
                    : (data.IsLocalPlayer
                        ? new Color(0.06f, 0.13f, 0.21f, 0.96f)
                        : (i % 2 == 0
                            ? new Color(0.032f, 0.048f, 0.082f, 0.92f)
                            : new Color(0.040f, 0.058f, 0.095f, 0.92f)));

                if (row.RowOutline != null)
                {
                    row.RowOutline.effectColor = data.IsMvp
                        ? new Color(mvpGold.r, mvpGold.g, mvpGold.b, 0.65f)
                        : (data.IsLocalPlayer
                            ? new Color(localCyan.r, localCyan.g, localCyan.b, 0.36f)
                            : new Color(0f, 0f, 0f, 0f));
                }

                if (row.LocalMarker != null)
                {
                    row.LocalMarker.gameObject.SetActive(data.IsLocalPlayer || data.IsMvp);
                    row.LocalMarker.color = data.IsMvp && !data.IsLocalPlayer ? mvpGold : localCyan;
                }

                if (row.RankText != null)
                {
                    row.RankText.text = $"#{i + 1}";
                    row.RankText.color = data.IsMvp
                        ? mvpGold
                        : new Color(0.58f, 0.68f, 0.80f, 1f);
                }

                row.NameText.text = data.DisplayName;
                row.NameText.color = data.IsMvp
                    ? new Color(1.00f, 0.95f, 0.82f, 1f)
                    : (data.IsLocalPlayer
                        ? new Color(0.92f, 0.98f, 1f, 1f)
                        : new Color(0.78f, 0.85f, 0.94f, 1f));

                row.RoleText.text = data.RoleLabel;
                row.RoleText.color = data.RoleColor;
                row.RolePillBg.color = new Color(data.RoleColor.r * 0.14f, data.RoleColor.g * 0.14f, data.RoleColor.b * 0.14f, 0.92f);

                if (row.PerfText != null)
                {
                    row.PerfText.text = string.IsNullOrEmpty(data.PerfSummary) ? "-" : data.PerfSummary;
                    row.PerfText.color = data.IsMvp
                        ? new Color(0.92f, 0.90f, 0.80f, 1f)
                        : new Color(0.68f, 0.77f, 0.88f, 1f);
                }

                if (row.AwardPillGo != null)
                {
                    bool hasAward = !string.IsNullOrEmpty(data.AwardLabel);
                    row.AwardText.text = hasAward ? data.AwardLabel : string.Empty;
                    row.AwardText.color = hasAward ? data.AwardColor : Color.clear;
                    row.AwardPillBg.color = hasAward
                        ? new Color(data.AwardColor.r * 0.18f, data.AwardColor.g * 0.18f, data.AwardColor.b * 0.18f, 0.95f)
                        : new Color(0f, 0f, 0f, 0f);
                    if (row.AwardPillOutline != null)
                    {
                        row.AwardPillOutline.effectColor = hasAward
                            ? new Color(data.AwardColor.r, data.AwardColor.g, data.AwardColor.b, data.IsMvp ? 0.85f : 0.55f)
                            : new Color(0f, 0f, 0f, 0f);
                    }
                }

                row.StatusText.text = data.StatusLabel;
                row.StatusText.color = data.StatusColor;
                row.StatusPillBg.color = new Color(data.StatusColor.r * 0.16f, data.StatusColor.g * 0.16f, data.StatusColor.b * 0.16f, 0.95f);
                if (row.StatusPillOutline != null)
                {
                    row.StatusPillOutline.effectColor = new Color(data.StatusColor.r, data.StatusColor.g, data.StatusColor.b, 0.55f);
                }

                if (row.ScoreText != null)
                {
                    row.ScoreText.text = $"{data.Score:N0}";
                    row.ScoreText.color = data.IsMvp
                        ? mvpGold
                        : (data.IsLocalPlayer ? Color.white : new Color(0.84f, 0.90f, 0.98f, 1f));
                }
            }
        }

        private EndMatchRosterRow[] CollectLiveRoster(bool survivorsWon, bool isMeltdown)
        {
            NetworkGameState ngs = NetworkGameState.Instance;
            if (ngs != null && ngs.LatestEndMatchRoster != null && ngs.LatestEndMatchRoster.Count > 0)
            {
                var rep = ngs.LatestEndMatchRoster;
                ulong localCid = Unity.Netcode.NetworkManager.Singleton != null
                    ? Unity.Netcode.NetworkManager.Singleton.LocalClientId
                    : ulong.MaxValue;
                int repCount = Mathf.Min(rep.Count, MaxEndMatchRosterRows);
                EndMatchRosterRow[] repRows = new EndMatchRosterRow[repCount];
                for (int i = 0; i < repCount; i++)
                {
                    var e = rep[i];
                    bool isLocal = e.ClientId == localCid;
                    repRows[i] = BuildEndMatchRowFromStats(
                        e.SlotIndex,
                        e.ClientId,
                        e.RoleCode,
                        e.StatusCode,
                        e.IsMonster,
                        isLocal,
                        e.Score,
                        e.IsMvp,
                        e.AwardCode,
                        e.MetricA,
                        e.MetricB,
                        e.MetricC,
                        e.DownedCount,
                        e.ActivatedReactor,
                        e.Grade);
                }
                return repRows;
            }

            GameManager gm = GameManager.Instance;
            if (gm != null && gm.LatestScoredRoster != null && gm.LatestScoredRoster.Count > 0)
            {
                var scoredList = gm.LatestScoredRoster;
                ulong localStatKey = PlayerController.Local != null
                    ? GameManager.GetStatKey(PlayerController.Local)
                    : GameManager.OfflineLocalSurvivorKey;
                bool networkActive = Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsListening;
                int scoredCount = Mathf.Min(scoredList.Count, MaxEndMatchRosterRows);
                EndMatchRosterRow[] scoredRows = new EndMatchRosterRow[scoredCount];

                for (int i = 0; i < scoredCount; i++)
                {
                    MatchScoreCalculator.ScoredParticipant sp = scoredList[i];
                    MatchScoreCalculator.ParticipantInput p = sp.Input;
                    bool isLocal = networkActive
                        ? p.ClientId == localStatKey
                        : (!p.IsMonster && p.ClientId == GameManager.OfflineLocalSurvivorKey);

                    int mA = p.IsMonster ? p.ShadeHits : p.MachinesRepaired;
                    int mB = p.IsMonster ? p.ShadeDowns : p.TeammatesRevived;
                    int mC = p.IsMonster ? p.ShadeEliminations : p.ControlAssists;
                    scoredRows[i] = BuildEndMatchRowFromStats(
                        p.SlotIndex,
                        p.ClientId,
                        p.RoleCode,
                        p.StatusCode,
                        p.IsMonster,
                        isLocal,
                        sp.Score,
                        sp.IsMvp,
                        sp.AwardCode,
                        mA,
                        mB,
                        mC,
                        p.DownedCount,
                        p.ActivatedReactor,
                        sp.Grade);
                }
                return scoredRows;
            }

            var collected = new List<(int SortOrder, EndMatchRosterRow Row)>();
            var seenClients = new HashSet<ulong>();

            var active = PlayerHealth.ActivePlayers;
            for (int i = 0; i < active.Count; i++)
            {
                PlayerHealth ph = active[i];
                if (ph == null) continue;

                PlayerController pc = ph.GetComponent<PlayerController>();
                PlayerRole pr = ph.GetComponent<PlayerRole>();
                int slot = pc != null ? pc.SlotIndex : i;
                bool isMonster = pc != null && pc.IsMonster;
                bool isLocal = (PlayerController.Local != null && pc == PlayerController.Local) || (pc != null && pc.IsOwner);

                if (pc != null && pc.IsSpawned)
                {
                    seenClients.Add(pc.OwnerClientId);
                }

                string localTag = isLocal ? GameLocalization.Text(" (BẠN)", " (YOU)") : string.Empty;
                string nameText = isMonster
                    ? $"P{slot + 1} • The Shade{localTag}"
                    : $"P{slot + 1} • {GameLocalization.Text("Phi hành đoàn", "Crew")}{localTag}";

                (string roleLabel, Color roleColor) = ResolveRosterRole(isMonster, pr != null ? pr.Role : SurvivorRole.Engineer);

                string statusLabel;
                Color statusColor;
                if (isMonster)
                {
                    bool monsterWon = !survivorsWon;
                    statusLabel = monsterWon
                        ? GameLocalization.Text("THẮNG CUỘC", "VICTORY")
                        : GameLocalization.Text("BẠI TRẬN", "DEFEATED");
                    statusColor = monsterWon
                        ? new Color(0.24f, 0.92f, 0.62f, 1f)
                        : new Color(0.96f, 0.34f, 0.36f, 1f);
                }
                else
                {
                    bool escaped = ph.IsEscaped || (gm != null && pc != null && pc.IsSpawned && gm.HasClientEscaped(pc.OwnerClientId));
                    if (escaped)
                    {
                        statusLabel = GameLocalization.Text("ĐÃ THOÁT", "ESCAPED");
                        statusColor = new Color(0.24f, 0.92f, 0.62f, 1f);
                    }
                    else if (ph.IsDead)
                    {
                        statusLabel = GameLocalization.Text("BỊ HẠ GỤC", "ELIMINATED");
                        statusColor = new Color(0.96f, 0.34f, 0.36f, 1f);
                    }
                    else if (ph.IsDowned)
                    {
                        statusLabel = GameLocalization.Text("BỊ GỤC", "DOWNED");
                        statusColor = new Color(0.98f, 0.68f, 0.22f, 1f);
                    }
                    else if (survivorsWon)
                    {
                        statusLabel = GameLocalization.Text("SỐNG SÓT", "SURVIVED");
                        statusColor = new Color(0.36f, 0.86f, 0.98f, 1f);
                    }
                    else if (isMeltdown)
                    {
                        statusLabel = GameLocalization.Text("KHÔNG KỊP THOÁT", "LOST IN MELTDOWN");
                        statusColor = new Color(1.00f, 0.44f, 0.22f, 1f);
                    }
                    else
                    {
                        statusLabel = GameLocalization.Text("BỊ HẠ GỤC", "ELIMINATED");
                        statusColor = new Color(0.96f, 0.34f, 0.36f, 1f);
                    }
                }

                collected.Add((slot, new EndMatchRosterRow
                {
                    DisplayName = nameText,
                    RoleLabel = roleLabel,
                    RoleColor = roleColor,
                    StatusLabel = statusLabel,
                    StatusColor = statusColor,
                    IsLocalPlayer = isLocal,
                    IsMonster = isMonster,
                    PerfSummary = "-",
                    Grade = "C"
                }));
            }

            if (gm != null && gm.DisconnectedPlayerStatuses != null && gm.DisconnectedPlayerStatuses.Count > 0)
            {
                int fallbackIdx = 10;
                foreach (var kv in gm.DisconnectedPlayerStatuses)
                {
                    if (seenClients.Contains(kv.Key)) continue;
                    string rawRole = kv.Value.Role;
                    bool isDiscMonster = string.Equals(rawRole, "Shade", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(rawRole, "Monster", StringComparison.OrdinalIgnoreCase);

                    SurvivorRole parsedRole = SurvivorRole.Engineer;
                    if (!isDiscMonster)
                    {
                        Enum.TryParse(rawRole, true, out parsedRole);
                    }

                    (string roleLabel, Color roleColor) = ResolveRosterRole(isDiscMonster, parsedRole);
                    bool escapedDisc = string.Equals(kv.Value.FinalStatus, "Escaped", StringComparison.OrdinalIgnoreCase)
                        || gm.HasClientEscaped(kv.Key);

                    string statusLabel = escapedDisc
                        ? GameLocalization.Text("ĐÃ THOÁT", "ESCAPED")
                        : GameLocalization.Text("MẤT KẾT NỐI", "DISCONNECTED");
                    Color statusColor = escapedDisc
                        ? new Color(0.24f, 0.92f, 0.62f, 1f)
                        : new Color(0.62f, 0.68f, 0.78f, 1f);

                    collected.Add((fallbackIdx++, new EndMatchRosterRow
                    {
                        DisplayName = isDiscMonster
                            ? "The Shade"
                            : GameLocalization.Text("Thành viên", "Crewmember"),
                        RoleLabel = roleLabel,
                        RoleColor = roleColor,
                        StatusLabel = statusLabel,
                        StatusColor = statusColor,
                        IsLocalPlayer = false,
                        IsMonster = isDiscMonster,
                        PerfSummary = "-",
                        Grade = "C"
                    }));
                }
            }

            collected.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            int finalCount = Mathf.Min(collected.Count, MaxEndMatchRosterRows);
            EndMatchRosterRow[] result = new EndMatchRosterRow[finalCount];
            for (int i = 0; i < finalCount; i++)
            {
                result[i] = collected[i].Row;
            }
            return result;
        }

        private static EndMatchRosterRow BuildEndMatchRowFromStats(
            int slotIndex,
            ulong clientId,
            string roleCode,
            string statusCode,
            bool isMonster,
            bool isLocal,
            int score,
            bool isMvp,
            string awardCode,
            int metricA,
            int metricB,
            int metricC,
            int downedCount,
            bool activatedReactor,
            string grade)
        {
            string localTag = isLocal ? GameLocalization.Text(" (BẠN)", " (YOU)") : string.Empty;
            string nameText;
            if (isMonster && clientId == GameManager.OfflineShadeKey)
            {
                nameText = "The Shade [AI]";
            }
            else if (isMonster)
            {
                nameText = $"P{slotIndex + 1} • The Shade{localTag}";
            }
            else if (slotIndex >= 0 && slotIndex < 10)
            {
                nameText = $"P{slotIndex + 1} • {GameLocalization.Text("Phi hành đoàn", "Crew")}{localTag}";
            }
            else
            {
                nameText = $"{GameLocalization.Text("Thành viên", "Crewmember")}{localTag}";
            }

            SurvivorRole parsedRole = SurvivorRole.Engineer;
            if (!isMonster)
            {
                Enum.TryParse(roleCode, true, out parsedRole);
            }

            (string roleLabel, Color roleColor) = ResolveRosterRole(isMonster, parsedRole);
            (string statusLabel, Color statusColor) = ResolveReplicatedStatus(statusCode);
            (string awardLabel, Color awardColor) = ResolveAwardPill(awardCode);
            string perfSummary = FormatPerformanceSummary(isMonster, metricA, metricB, metricC, activatedReactor, downedCount);

            return new EndMatchRosterRow
            {
                DisplayName = nameText,
                RoleLabel = roleLabel,
                RoleColor = roleColor,
                StatusLabel = statusLabel,
                StatusColor = statusColor,
                IsLocalPlayer = isLocal,
                IsMonster = isMonster,
                Score = score,
                IsMvp = isMvp,
                AwardCode = awardCode,
                AwardLabel = awardLabel,
                AwardColor = awardColor,
                PerfSummary = perfSummary,
                Grade = string.IsNullOrEmpty(grade) ? "C" : grade
            };
        }

        private static (string Label, Color Color) ResolveAwardPill(string awardCode)
        {
            switch (awardCode)
            {
                case MatchScoreCalculator.AwardMvp:
                    return ("★ MVP", new Color(1.00f, 0.78f, 0.20f, 1f));
                case MatchScoreCalculator.AwardEngineer:
                    return (GameLocalization.Text("KỸ SƯ TRƯỞNG", "CHIEF ENG"), new Color(0.30f, 0.88f, 0.98f, 1f));
                case MatchScoreCalculator.AwardMedic:
                    return (GameLocalization.Text("CỨU THƯƠNG", "MEDIC"), new Color(0.32f, 0.94f, 0.64f, 1f));
                case MatchScoreCalculator.AwardProtector:
                    return (GameLocalization.Text("BẢO VỆ", "PROTECTOR"), new Color(0.98f, 0.72f, 0.28f, 1f));
                case MatchScoreCalculator.AwardHunter:
                    return (GameLocalization.Text("THỢ SĂN", "HUNTER"), new Color(0.98f, 0.34f, 0.38f, 1f));
                default:
                    return (string.Empty, Color.clear);
            }
        }

        private static string FormatPerformanceSummary(
            bool isMonster,
            int metricA,
            int metricB,
            int metricC,
            bool activatedReactor,
            int downedCount)
        {
            if (isMonster)
            {
                string hits = $"{metricA} {GameLocalization.Text("Chém", "Hits")}";
                string downs = $"{metricB} {GameLocalization.Text("Gục", "Downs")}";
                if (metricC > 0)
                {
                    return $"{hits} • {downs} • {metricC} {GameLocalization.Text("Hạ", "Elim")}";
                }
                return $"{hits} • {downs}";
            }

            var parts = new List<string>(4);
            parts.Add($"{metricA} {GameLocalization.Text("Máy", "Rep")}");
            if (metricB > 0)
            {
                parts.Add($"{metricB} {GameLocalization.Text("Cứu", "Rev")}");
            }
            if (metricC > 0)
            {
                parts.Add($"{metricC} {GameLocalization.Text("Choáng", "Stun")}");
            }
            if (activatedReactor && parts.Count < 3)
            {
                parts.Add(GameLocalization.Text("Lò PƯ", "Reactor"));
            }
            if (parts.Count == 1 && downedCount > 0)
            {
                parts.Add($"{downedCount} {GameLocalization.Text("Lần gục", "Downed")}");
            }
            return string.Join(" • ", parts);
        }

        private static (string Label, Color Color) ResolveReplicatedStatus(string statusCode)
        {
            switch (statusCode)
            {
                case "Victory":
                    return (GameLocalization.Text("THẮNG CUỘC", "VICTORY"), new Color(0.24f, 0.92f, 0.62f, 1f));
                case "Defeated":
                    return (GameLocalization.Text("BẠI TRẬN", "DEFEATED"), new Color(0.96f, 0.34f, 0.36f, 1f));
                case "Escaped":
                    return (GameLocalization.Text("ĐÃ THOÁT", "ESCAPED"), new Color(0.24f, 0.92f, 0.62f, 1f));
                case "Survived":
                    return (GameLocalization.Text("SỐNG SÓT", "SURVIVED"), new Color(0.36f, 0.86f, 0.98f, 1f));
                case "Downed":
                    return (GameLocalization.Text("BỊ GỤC", "DOWNED"), new Color(0.98f, 0.68f, 0.22f, 1f));
                case "Meltdown":
                    return (GameLocalization.Text("KHÔNG KỊP THOÁT", "LOST IN MELTDOWN"), new Color(1.00f, 0.44f, 0.22f, 1f));
                case "Disconnected":
                    return (GameLocalization.Text("MẤT KẾT NỐI", "DISCONNECTED"), new Color(0.62f, 0.68f, 0.78f, 1f));
                default:
                    return (GameLocalization.Text("BỊ HẠ GỤC", "ELIMINATED"), new Color(0.96f, 0.34f, 0.36f, 1f));
            }
        }

        private static (string Label, Color Color) ResolveRosterRole(bool isMonster, SurvivorRole role)
        {
            if (isMonster)
            {
                return ("THE SHADE", new Color(0.98f, 0.34f, 0.40f, 1f));
            }
            switch (role)
            {
                case SurvivorRole.DroneOperator:
                    return (GameLocalization.Text("ĐIỀU KHIỂN DRONE", "DRONE OP"), new Color(0.46f, 0.74f, 1.00f, 1f));
                case SurvivorRole.Logistics:
                    return (GameLocalization.Text("HẬU CẦN", "LOGISTICS"), new Color(0.98f, 0.74f, 0.28f, 1f));
                default:
                    return (GameLocalization.Text("KỸ SƯ", "ENGINEER"), new Color(0.32f, 0.86f, 0.96f, 1f));
            }
        }

        private void RefreshEndMatchClientNotice(bool canHostRestart)
        {
            if (endMatchClientNoticeText == null) return;
            GameObject container = endMatchClientNoticeText.transform.parent.gameObject;

            if (_sessionClosedAfterEndMatch)
            {
                container.SetActive(true);
                endMatchClientNoticeText.color = new Color(1.0f, 0.72f, 0.28f, 1f);
                endMatchClientNoticeText.text = GameLocalization.Text(
                    "Phiên chơi đã kết thúc. Nhấn Về Menu Chính để quay lại.",
                    "Session ended. Click Main Menu to return.");
            }
            else if (!canHostRestart)
            {
                container.SetActive(true);
                endMatchClientNoticeText.color = new Color(0.68f, 0.78f, 0.90f, 1f);
                endMatchClientNoticeText.text = GameLocalization.Text(
                    "Đang chờ Chủ phòng bắt đầu ván mới hoặc rời phòng...",
                    "Waiting for Host to start a rematch or leave...");
            }
            else
            {
                container.SetActive(false);
            }
        }

        private void ApplyActionButtonStates(Color accent, bool displayVictory, bool canHostRestart, bool isHostDisconnected)
        {
            if (endMatchRestartButton != null)
            {
                endMatchRestartButton.gameObject.SetActive(canHostRestart && !isHostDisconnected);
                endMatchRestartButton.interactable = canHostRestart && !isHostDisconnected;

                Color restartBg = displayVictory
                    ? new Color(0.11f, 0.56f, 0.42f, 1f)
                    : new Color(0.58f, 0.20f, 0.20f, 1f);
                Color restartOutline = displayVictory
                    ? new Color(0.28f, 0.92f, 0.64f, 0.65f)
                    : new Color(0.98f, 0.42f, 0.36f, 0.65f);

                if (endMatchRestartFx != null)
                {
                    endMatchRestartFx.Bind(endMatchRestartImage, endMatchRestartOutline, restartBg, restartOutline);
                }

                TextMeshProUGUI rTxt = endMatchRestartButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (rTxt != null) rTxt.text = GameLocalization.Text("CHƠI LẠI [R]", "PLAY AGAIN [R]");
            }

            if (endMatchMenuButton != null)
            {
                Color menuBg = new Color(0.14f, 0.22f, 0.34f, 1f);
                Color menuOutline = new Color(0.36f, 0.58f, 0.84f, 0.50f);
                if (endMatchMenuFx != null)
                {
                    endMatchMenuFx.Bind(endMatchMenuImage, endMatchMenuOutline, menuBg, menuOutline);
                }

                TextMeshProUGUI mTxt = endMatchMenuButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (mTxt != null) mTxt.text = GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU");
            }
        }

        private void ForceRebuildEndMatchLayout()
        {
            Canvas.ForceUpdateCanvases();
            if (endMatchCardRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(endMatchCardRect);
            }
        }

        private void HideEndMatchScreen()
        {
            CancelEndMatchRevealCoroutine();
            _endMatchReadyForHotkeys = false;
            _lastEndWasHostDisconnected = false;
            _sessionClosedAfterEndMatch = false;
            ClearEndMatchPreview();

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
            RoomLobbyUI.ReturnToMainMenu();
            GameManager.Instance?.ReturnToMenu();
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

            if (FindAnyObjectByType<EventSystem>(FindObjectsInactive.Exclude) == null)
            {
                GameObject esGo = new GameObject("EventSystem", typeof(EventSystem));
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
            endMatchOverlay.GetComponent<Image>().color = new Color(0.010f, 0.014f, 0.024f, 0.89f);

            // Subtle atmospheric glow overlay
            GameObject glowGo = new GameObject("AtmosphericGlow", typeof(RectTransform), typeof(Image));
            glowGo.transform.SetParent(endMatchOverlay.transform, false);
            RectTransform glowRt = glowGo.GetComponent<RectTransform>();
            glowRt.anchorMin = Vector2.zero;
            glowRt.anchorMax = Vector2.one;
            glowRt.offsetMin = Vector2.zero;
            glowRt.offsetMax = Vector2.zero;
            endMatchAtmosphericGlow = glowGo.GetComponent<Image>();
            endMatchAtmosphericGlow.color = new Color(0.20f, 0.85f, 0.56f, 0.036f);
            endMatchAtmosphericGlow.raycastTarget = false;

            // Procedural CRT scanlines across overlay
            if (endMatchScanlineTexture == null)
            {
                endMatchScanlineTexture = new Texture2D(2, 4, TextureFormat.RGBA32, false);
                endMatchScanlineTexture.filterMode = FilterMode.Point;
                endMatchScanlineTexture.wrapMode = TextureWrapMode.Repeat;
                for (int y = 0; y < 4; y++)
                {
                    Color sc = y == 0 ? new Color(0.60f, 0.88f, 1.0f, 0.018f) : Color.clear;
                    endMatchScanlineTexture.SetPixel(0, y, sc);
                    endMatchScanlineTexture.SetPixel(1, y, sc);
                }
                endMatchScanlineTexture.Apply();
            }

            GameObject scanGo = new GameObject("Scanlines", typeof(RectTransform), typeof(RawImage));
            scanGo.transform.SetParent(endMatchOverlay.transform, false);
            RectTransform scanRt = scanGo.GetComponent<RectTransform>();
            scanRt.anchorMin = Vector2.zero;
            scanRt.anchorMax = Vector2.one;
            scanRt.offsetMin = Vector2.zero;
            scanRt.offsetMax = Vector2.zero;
            endMatchScanlineRaw = scanGo.GetComponent<RawImage>();
            endMatchScanlineRaw.texture = endMatchScanlineTexture;
            endMatchScanlineRaw.uvRect = new Rect(0f, 0f, 1f, 180f);
            endMatchScanlineRaw.raycastTarget = false;

            // Central terminal card
            GameObject card = new GameObject("EndMatchCard", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            card.transform.SetParent(endMatchOverlay.transform, false);
            endMatchCardRect = card.GetComponent<RectTransform>();
            endMatchCardRect.anchorMin = new Vector2(0.5f, 0.5f);
            endMatchCardRect.anchorMax = new Vector2(0.5f, 0.5f);
            endMatchCardRect.pivot = new Vector2(0.5f, 0.5f);
            endMatchCardRect.sizeDelta = new Vector2(860f, 380f);

            endMatchCardCanvasGroup = card.GetComponent<CanvasGroup>();
            endMatchCardBg = card.GetComponent<Image>();
            endMatchCardBg.color = new Color(0.045f, 0.065f, 0.105f, 0.98f);

            endMatchCardOutline = card.AddComponent<Outline>();
            endMatchCardOutline.effectColor = new Color(0.22f, 0.55f, 0.82f, 0.60f);
            endMatchCardOutline.effectDistance = new Vector2(1.5f, -1.5f);

            VerticalLayoutGroup cardVlg = card.AddComponent<VerticalLayoutGroup>();
            cardVlg.padding = new RectOffset(0, 0, 0, 22);
            cardVlg.spacing = 12f;
            cardVlg.childAlignment = TextAnchor.UpperCenter;
            cardVlg.childControlWidth = true;
            cardVlg.childControlHeight = true;
            cardVlg.childForceExpandWidth = true;
            cardVlg.childForceExpandHeight = false;

            ContentSizeFitter cardFitter = card.AddComponent<ContentSizeFitter>();
            cardFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            cardFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Top accent bar (ignore layout so it anchors flush to top edge)
            GameObject accentGo = new GameObject("AccentBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            accentGo.transform.SetParent(card.transform, false);
            accentGo.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform accRt = accentGo.GetComponent<RectTransform>();
            accRt.anchorMin = new Vector2(0f, 1f);
            accRt.anchorMax = new Vector2(1f, 1f);
            accRt.pivot = new Vector2(0.5f, 1f);
            accRt.sizeDelta = new Vector2(0f, 4f);
            accRt.anchoredPosition = Vector2.zero;
            endMatchAccentBar = accentGo.GetComponent<Image>();
            endMatchAccentBar.raycastTarget = false;

            // 4 L-shaped Sci-Fi Corner Brackets (ignore layout)
            endMatchCornerArms = CreateCardCornerBrackets(card.transform);

            // 1. Header Strip
            BuildTerminalHeaderStrip(card.transform);

            // 2. Hero Section (Badge Pill + Auto-Sizing Title + Subtitle)
            BuildHeroOutcomeSection(card.transform);

            // 3. Telemetry 3-Column Strip
            BuildTelemetrySection(card.transform);

            // 4. Multiplayer Roster Panel
            BuildRosterSection(card.transform);

            // 5. Client Waiting / Server Closed Notice
            GameObject noticeWrap = new GameObject("ClientNoticeWrap", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            noticeWrap.transform.SetParent(card.transform, false);
            HorizontalLayoutGroup noticeHlg = noticeWrap.GetComponent<HorizontalLayoutGroup>();
            noticeHlg.padding = new RectOffset(28, 28, 0, 0);
            noticeHlg.childControlWidth = true;
            noticeHlg.childControlHeight = true;
            noticeHlg.childForceExpandWidth = true;
            noticeHlg.childForceExpandHeight = false;

            GameObject noticeTxtGo = new GameObject("ClientNoticeText", typeof(RectTransform));
            noticeTxtGo.transform.SetParent(noticeWrap.transform, false);
            endMatchClientNoticeText = noticeTxtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) endMatchClientNoticeText.font = runtimeEndUiFont;
            endMatchClientNoticeText.fontSize = 13.5f;
            endMatchClientNoticeText.fontStyle = FontStyles.Italic;
            endMatchClientNoticeText.alignment = TextAlignmentOptions.Center;
            endMatchClientNoticeText.textWrappingMode = TextWrappingModes.Normal;
            endMatchClientNoticeText.raycastTarget = false;
            noticeWrap.SetActive(false);

            // 6. Centered Action Buttons Row
            GameObject btnRow = new GameObject("ActionButtonsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            btnRow.transform.SetParent(card.transform, false);
            btnRow.GetComponent<LayoutElement>().preferredHeight = 50f;
            HorizontalLayoutGroup btnHlg = btnRow.GetComponent<HorizontalLayoutGroup>();
            btnHlg.padding = new RectOffset(28, 28, 4, 0);
            btnHlg.spacing = 16f;
            btnHlg.childAlignment = TextAnchor.MiddleCenter;
            btnHlg.childControlWidth = false;
            btnHlg.childControlHeight = false;
            btnHlg.childForceExpandWidth = false;
            btnHlg.childForceExpandHeight = false;

            endMatchRestartButton = CreateModalButton(
                btnRow.transform,
                "Btn_PlayAgain",
                GameLocalization.Text("CHƠI LẠI [R]", "PLAY AGAIN [R]"),
                new Vector2(228f, 46f),
                new Color(0.11f, 0.56f, 0.42f, 1f),
                new Color(0.28f, 0.92f, 0.64f, 0.65f),
                OnEndMatchRestartClicked,
                out endMatchRestartFx,
                out endMatchRestartImage,
                out endMatchRestartOutline);

            endMatchMenuButton = CreateModalButton(
                btnRow.transform,
                "Btn_MainMenu",
                GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU"),
                new Vector2(228f, 46f),
                new Color(0.14f, 0.22f, 0.34f, 1f),
                new Color(0.36f, 0.58f, 0.84f, 0.50f),
                OnEndMatchMenuClicked,
                out endMatchMenuFx,
                out endMatchMenuImage,
                out endMatchMenuOutline);

            // Ensure AccentBar & Corners stay visually above HeaderStrip background
            accentGo.transform.SetAsLastSibling();

            endMatchOverlay.SetActive(false);
        }

        private Image[] CreateCardCornerBrackets(Transform cardTransform)
        {
            var arms = new Image[8];
            Vector2[] anchors = new Vector2[]
            {
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 0f), new Vector2(1f, 0f)
            };
            Vector2[] signs = new Vector2[]
            {
                new Vector2(1f, -1f), new Vector2(-1f, -1f), new Vector2(1f, 1f), new Vector2(-1f, 1f)
            };

            for (int c = 0; c < 4; c++)
            {
                for (int axis = 0; axis < 2; axis++)
                {
                    GameObject arm = new GameObject($"Corner_{c}_{axis}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                    arm.transform.SetParent(cardTransform, false);
                    arm.GetComponent<LayoutElement>().ignoreLayout = true;

                    RectTransform rt = arm.GetComponent<RectTransform>();
                    rt.anchorMin = anchors[c];
                    rt.anchorMax = anchors[c];
                    rt.pivot = anchors[c];
                    rt.anchoredPosition = new Vector2(signs[c].x * 2f, signs[c].y * (c < 2 ? 4f : 2f));
                    rt.sizeDelta = axis == 0 ? new Vector2(18f, 2f) : new Vector2(2f, 18f);

                    Image img = arm.GetComponent<Image>();
                    img.raycastTarget = false;
                    arms[c * 2 + axis] = img;
                }
            }

            return arms;
        }

        private void BuildTerminalHeaderStrip(Transform cardTransform)
        {
            GameObject header = new GameObject("TerminalHeaderStrip", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            header.transform.SetParent(cardTransform, false);
            header.GetComponent<LayoutElement>().preferredHeight = 38f;
            header.GetComponent<Image>().color = new Color(0.022f, 0.036f, 0.062f, 0.98f);

            // Bottom separator line
            GameObject sep = new GameObject("Separator", typeof(RectTransform), typeof(Image));
            sep.transform.SetParent(header.transform, false);
            RectTransform sepRt = sep.GetComponent<RectTransform>();
            sepRt.anchorMin = new Vector2(0f, 0f);
            sepRt.anchorMax = new Vector2(1f, 0f);
            sepRt.pivot = new Vector2(0.5f, 0f);
            sepRt.sizeDelta = new Vector2(0f, 1f);
            Image sepImg = sep.GetComponent<Image>();
            sepImg.color = new Color(0.45f, 0.68f, 0.92f, 0.16f);
            sepImg.raycastTarget = false;

            // Left status diamond + terminal code
            GameObject leftGroup = new GameObject("LeftGroup", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            leftGroup.transform.SetParent(header.transform, false);
            RectTransform leftRt = leftGroup.GetComponent<RectTransform>();
            leftRt.anchorMin = new Vector2(0f, 0f);
            leftRt.anchorMax = new Vector2(0.62f, 1f);
            leftRt.offsetMin = new Vector2(24f, 0f);
            leftRt.offsetMax = new Vector2(0f, -2f);
            HorizontalLayoutGroup leftHlg = leftGroup.GetComponent<HorizontalLayoutGroup>();
            leftHlg.spacing = 10f;
            leftHlg.childAlignment = TextAnchor.MiddleLeft;
            leftHlg.childControlWidth = false;
            leftHlg.childControlHeight = false;

            GameObject diamond = new GameObject("StatusDiamond", typeof(RectTransform), typeof(Image));
            diamond.transform.SetParent(leftGroup.transform, false);
            RectTransform dRt = diamond.GetComponent<RectTransform>();
            dRt.sizeDelta = new Vector2(9f, 9f);
            dRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            endMatchStatusDiamond = diamond.GetComponent<Image>();
            endMatchStatusDiamond.raycastTarget = false;

            GameObject codeGo = new GameObject("TerminalCode", typeof(RectTransform));
            codeGo.transform.SetParent(leftGroup.transform, false);
            codeGo.GetComponent<RectTransform>().sizeDelta = new Vector2(320f, 24f);
            endMatchTerminalCodeText = codeGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset endMonoFont = VietnameseUiFontUtility.GetMonoFont();
            if (endMonoFont != null) endMatchTerminalCodeText.font = endMonoFont;
            else if (runtimeEndUiFont != null) endMatchTerminalCodeText.font = runtimeEndUiFont;
            endMatchTerminalCodeText.fontSize = 12.5f;
            endMatchTerminalCodeText.fontStyle = FontStyles.Bold;
            endMatchTerminalCodeText.color = new Color(0.68f, 0.80f, 0.94f, 0.92f);
            endMatchTerminalCodeText.alignment = TextAlignmentOptions.MidlineLeft;
            endMatchTerminalCodeText.raycastTarget = false;

            // Right mode pill label
            GameObject modeGo = new GameObject("ModePillText", typeof(RectTransform));
            modeGo.transform.SetParent(header.transform, false);
            RectTransform mRt = modeGo.GetComponent<RectTransform>();
            mRt.anchorMin = new Vector2(0.55f, 0f);
            mRt.anchorMax = new Vector2(1f, 1f);
            mRt.offsetMin = new Vector2(0f, 0f);
            mRt.offsetMax = new Vector2(-24f, -2f);
            endMatchModePillText = modeGo.AddComponent<TextMeshProUGUI>();
            if (endMonoFont != null) endMatchModePillText.font = endMonoFont;
            else if (runtimeEndUiFont != null) endMatchModePillText.font = runtimeEndUiFont;
            endMatchModePillText.fontSize = 12f;
            endMatchModePillText.fontStyle = FontStyles.Bold;
            endMatchModePillText.color = new Color(0.58f, 0.72f, 0.88f, 0.90f);
            endMatchModePillText.alignment = TextAlignmentOptions.MidlineRight;
            endMatchModePillText.raycastTarget = false;
        }

        private void BuildHeroOutcomeSection(Transform cardTransform)
        {
            GameObject hero = new GameObject("HeroSection", typeof(RectTransform), typeof(VerticalLayoutGroup));
            hero.transform.SetParent(cardTransform, false);
            VerticalLayoutGroup hVlg = hero.GetComponent<VerticalLayoutGroup>();
            hVlg.padding = new RectOffset(28, 28, 6, 2);
            hVlg.spacing = 8f;
            hVlg.childAlignment = TextAnchor.UpperCenter;
            hVlg.childControlWidth = true;
            hVlg.childControlHeight = true;
            hVlg.childForceExpandWidth = true;
            hVlg.childForceExpandHeight = false;

            // Centered Badge Pill
            GameObject badgeWrap = new GameObject("BadgeWrap", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            badgeWrap.transform.SetParent(hero.transform, false);
            HorizontalLayoutGroup bWrapHlg = badgeWrap.GetComponent<HorizontalLayoutGroup>();
            bWrapHlg.childAlignment = TextAnchor.MiddleCenter;
            bWrapHlg.childControlWidth = true;
            bWrapHlg.childControlHeight = true;
            bWrapHlg.childForceExpandWidth = false;
            bWrapHlg.childForceExpandHeight = false;

            GameObject badgePill = new GameObject("BadgePill", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            badgePill.transform.SetParent(badgeWrap.transform, false);
            endMatchBadgeBg = badgePill.GetComponent<Image>();
            endMatchBadgeBg.color = new Color(0.08f, 0.16f, 0.22f, 0.90f);
            endMatchBadgeBg.raycastTarget = false;
            endMatchBadgeOutline = badgePill.AddComponent<Outline>();
            endMatchBadgeOutline.effectDistance = new Vector2(1f, -1f);

            HorizontalLayoutGroup pillHlg = badgePill.GetComponent<HorizontalLayoutGroup>();
            pillHlg.padding = new RectOffset(16, 16, 4, 4);
            pillHlg.childControlWidth = true;
            pillHlg.childControlHeight = true;

            ContentSizeFitter pillFitter = badgePill.GetComponent<ContentSizeFitter>();
            pillFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            pillFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            GameObject badgeTxtGo = new GameObject("BadgeText", typeof(RectTransform));
            badgeTxtGo.transform.SetParent(badgePill.transform, false);
            endMatchBadgeText = badgeTxtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) endMatchBadgeText.font = runtimeEndUiFont;
            endMatchBadgeText.fontSize = 11.5f;
            endMatchBadgeText.fontStyle = FontStyles.Bold;
            endMatchBadgeText.alignment = TextAlignmentOptions.Center;
            endMatchBadgeText.textWrappingMode = TextWrappingModes.NoWrap;
            endMatchBadgeText.raycastTarget = false;

            // Auto-sizing 1-line Hero Title
            GameObject titleGo = new GameObject("Title", typeof(RectTransform), typeof(LayoutElement));
            titleGo.transform.SetParent(hero.transform, false);
            titleGo.GetComponent<LayoutElement>().preferredHeight = 46f;
            endMatchTitleText = titleGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) endMatchTitleText.font = runtimeEndUiFont;
            endMatchTitleText.fontSize = 36f;
            endMatchTitleText.enableAutoSizing = true;
            endMatchTitleText.fontSizeMin = 22f;
            endMatchTitleText.fontSizeMax = 38f;
            endMatchTitleText.fontStyle = FontStyles.Bold;
            endMatchTitleText.alignment = TextAlignmentOptions.Center;
            endMatchTitleText.textWrappingMode = TextWrappingModes.NoWrap;
            endMatchTitleText.overflowMode = TextOverflowModes.Ellipsis;
            endMatchTitleText.raycastTarget = false;

            // Context Subtitle
            GameObject subGo = new GameObject("Subtitle", typeof(RectTransform), typeof(LayoutElement));
            subGo.transform.SetParent(hero.transform, false);
            subGo.GetComponent<LayoutElement>().minHeight = 24f;
            endMatchSubtitleText = subGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) endMatchSubtitleText.font = runtimeEndUiFont;
            endMatchSubtitleText.fontSize = 15f;
            endMatchSubtitleText.lineSpacing = 4f;
            endMatchSubtitleText.color = new Color(0.84f, 0.90f, 0.97f, 1f);
            endMatchSubtitleText.alignment = TextAlignmentOptions.Center;
            endMatchSubtitleText.textWrappingMode = TextWrappingModes.Normal;
            endMatchSubtitleText.raycastTarget = false;
        }

        private void BuildTelemetrySection(Transform cardTransform)
        {
            endMatchTelemetrySection = new GameObject("TelemetryStrip", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            endMatchTelemetrySection.transform.SetParent(cardTransform, false);
            endMatchTelemetrySection.GetComponent<LayoutElement>().preferredHeight = 68f;

            HorizontalLayoutGroup hlg = endMatchTelemetrySection.GetComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(28, 28, 0, 0);
            hlg.spacing = 12f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = false;

            endMatchTelemetryCards = new EndMatchTelemetryWidgets[4];
            for (int i = 0; i < 4; i++)
            {
                GameObject tile = new GameObject($"StatTile_{i}", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                tile.transform.SetParent(endMatchTelemetrySection.transform, false);
                LayoutElement le = tile.GetComponent<LayoutElement>();
                le.flexibleWidth = 1f;
                le.preferredHeight = 66f;

                Image bg = tile.GetComponent<Image>();
                bg.color = new Color(0.025f, 0.040f, 0.070f, 0.96f);
                bg.raycastTarget = false;

                Outline ol = tile.AddComponent<Outline>();
                ol.effectColor = new Color(0.24f, 0.44f, 0.68f, 0.30f);
                ol.effectDistance = new Vector2(1f, -1f);

                VerticalLayoutGroup vlg = tile.GetComponent<VerticalLayoutGroup>();
                vlg.padding = new RectOffset(10, 10, 10, 8);
                vlg.spacing = 4f;
                vlg.childAlignment = TextAnchor.MiddleCenter;
                vlg.childControlWidth = true;
                vlg.childControlHeight = true;
                vlg.childForceExpandWidth = true;
                vlg.childForceExpandHeight = false;

                // Top 2px accent stripe (ignore layout)
                GameObject stripe = new GameObject("TopStripe", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                stripe.transform.SetParent(tile.transform, false);
                stripe.GetComponent<LayoutElement>().ignoreLayout = true;
                RectTransform sRt = stripe.GetComponent<RectTransform>();
                sRt.anchorMin = new Vector2(0f, 1f);
                sRt.anchorMax = new Vector2(1f, 1f);
                sRt.pivot = new Vector2(0.5f, 1f);
                sRt.sizeDelta = new Vector2(0f, 2f);
                Image sImg = stripe.GetComponent<Image>();
                sImg.raycastTarget = false;

                GameObject lblGo = new GameObject("Label", typeof(RectTransform), typeof(LayoutElement));
                lblGo.transform.SetParent(tile.transform, false);
                lblGo.GetComponent<LayoutElement>().preferredHeight = 16f;
                TextMeshProUGUI lbl = lblGo.AddComponent<TextMeshProUGUI>();
                TMP_FontAsset statMono = VietnameseUiFontUtility.GetMonoFont();
                if (statMono != null) lbl.font = statMono;
                else if (runtimeEndUiFont != null) lbl.font = runtimeEndUiFont;
                lbl.fontSize = 12f;
                lbl.enableAutoSizing = true;
                lbl.fontSizeMin = 10.5f;
                lbl.fontSizeMax = 12f;
                lbl.fontStyle = FontStyles.Bold;
                lbl.color = new Color(0.58f, 0.70f, 0.84f, 1f);
                lbl.alignment = TextAlignmentOptions.Center;
                lbl.textWrappingMode = TextWrappingModes.NoWrap;
                lbl.raycastTarget = false;

                GameObject valGo = new GameObject("Value", typeof(RectTransform), typeof(LayoutElement));
                valGo.transform.SetParent(tile.transform, false);
                valGo.GetComponent<LayoutElement>().preferredHeight = 26f;
                TextMeshProUGUI val = valGo.AddComponent<TextMeshProUGUI>();
                TMP_FontAsset valDisp = VietnameseUiFontUtility.GetDisplayFont();
                if (valDisp != null) val.font = valDisp;
                else if (runtimeEndUiFont != null) val.font = runtimeEndUiFont;
                val.fontSize = 18f;
                val.enableAutoSizing = true;
                val.fontSizeMin = 13f;
                val.fontSizeMax = 18f;
                val.fontStyle = FontStyles.Bold;
                val.color = Color.white;
                val.alignment = TextAlignmentOptions.Center;
                val.textWrappingMode = TextWrappingModes.NoWrap;
                val.raycastTarget = false;

                endMatchTelemetryCards[i] = new EndMatchTelemetryWidgets
                {
                    BoxBg = bg,
                    BoxOutline = ol,
                    TopStripe = sImg,
                    LabelText = lbl,
                    ValueText = val
                };
            }
        }

        private void BuildRosterSection(Transform cardTransform)
        {
            endMatchRosterSection = new GameObject("RosterSection", typeof(RectTransform), typeof(VerticalLayoutGroup));
            endMatchRosterSection.transform.SetParent(cardTransform, false);
            VerticalLayoutGroup vlg = endMatchRosterSection.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(28, 28, 2, 0);
            vlg.spacing = 5f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            GameObject hdrGo = new GameObject("RosterHeader", typeof(RectTransform), typeof(LayoutElement));
            hdrGo.transform.SetParent(endMatchRosterSection.transform, false);
            hdrGo.GetComponent<LayoutElement>().preferredHeight = 18f;
            endMatchRosterHeaderText = hdrGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) endMatchRosterHeaderText.font = runtimeEndUiFont;
            endMatchRosterHeaderText.fontSize = 11f;
            endMatchRosterHeaderText.fontStyle = FontStyles.Bold;
            endMatchRosterHeaderText.color = new Color(0.56f, 0.68f, 0.82f, 1f);
            endMatchRosterHeaderText.alignment = TextAlignmentOptions.MidlineLeft;
            endMatchRosterHeaderText.raycastTarget = false;

            // Column headers strip for aligned leaderboard columns
            GameObject colHdrGo = new GameObject("RosterColumns", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            colHdrGo.transform.SetParent(endMatchRosterSection.transform, false);
            colHdrGo.GetComponent<LayoutElement>().preferredHeight = 20f;
            Image colHdrBg = colHdrGo.GetComponent<Image>();
            colHdrBg.color = new Color(0.025f, 0.042f, 0.075f, 0.85f);
            colHdrBg.raycastTarget = false;
            HorizontalLayoutGroup cHlg = colHdrGo.GetComponent<HorizontalLayoutGroup>();
            cHlg.padding = new RectOffset(12, 12, 2, 2);
            cHlg.spacing = 8f;
            cHlg.childAlignment = TextAnchor.MiddleLeft;
            cHlg.childControlWidth = true;
            cHlg.childControlHeight = true;
            cHlg.childForceExpandWidth = false;
            cHlg.childForceExpandHeight = false;

            CreateLeaderboardHeaderLabel(colHdrGo.transform, "#", 28f, false, TextAlignmentOptions.Center);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("PHI HÀNH ĐOÀN", "PLAYER"), 140f, true, TextAlignmentOptions.MidlineLeft);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("VAI TRÒ", "ROLE"), 106f, false, TextAlignmentOptions.Center);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("ĐÓNG GÓP", "CONTRIBUTION"), 166f, false, TextAlignmentOptions.MidlineLeft);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("DANH HIỆU", "AWARD"), 98f, false, TextAlignmentOptions.Center);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("TRẠNG THÁI", "STATUS"), 108f, false, TextAlignmentOptions.Center);
            CreateLeaderboardHeaderLabel(colHdrGo.transform, GameLocalization.Text("ĐIỂM", "SCORE"), 70f, false, TextAlignmentOptions.MidlineRight);

            endMatchRosterRows = new EndMatchRowWidgets[MaxEndMatchRosterRows];
            for (int i = 0; i < MaxEndMatchRosterRows; i++)
            {
                GameObject rowGo = new GameObject($"RosterRow_{i}", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                rowGo.transform.SetParent(endMatchRosterSection.transform, false);
                rowGo.GetComponent<LayoutElement>().preferredHeight = 36f;

                Image rowBg = rowGo.GetComponent<Image>();
                rowBg.raycastTarget = false;
                Outline rowOutline = rowGo.AddComponent<Outline>();
                rowOutline.effectColor = new Color(0f, 0f, 0f, 0f);
                rowOutline.effectDistance = new Vector2(1f, -1f);

                HorizontalLayoutGroup rHlg = rowGo.GetComponent<HorizontalLayoutGroup>();
                rHlg.padding = new RectOffset(12, 12, 4, 4);
                rHlg.spacing = 8f;
                rHlg.childAlignment = TextAnchor.MiddleLeft;
                rHlg.childControlWidth = true;
                rHlg.childControlHeight = true;
                rHlg.childForceExpandWidth = false;
                rHlg.childForceExpandHeight = false;

                // Local / MVP left accent bar (ignore layout)
                GameObject markerGo = new GameObject("LocalMarker", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                markerGo.transform.SetParent(rowGo.transform, false);
                markerGo.GetComponent<LayoutElement>().ignoreLayout = true;
                RectTransform mRt = markerGo.GetComponent<RectTransform>();
                mRt.anchorMin = new Vector2(0f, 0f);
                mRt.anchorMax = new Vector2(0f, 1f);
                mRt.pivot = new Vector2(0f, 0.5f);
                mRt.sizeDelta = new Vector2(3f, 0f);
                Image mImg = markerGo.GetComponent<Image>();
                mImg.raycastTarget = false;

                // Rank (#1..#4)
                GameObject rankGo = new GameObject("Rank", typeof(RectTransform), typeof(LayoutElement));
                rankGo.transform.SetParent(rowGo.transform, false);
                rankGo.GetComponent<LayoutElement>().preferredWidth = 28f;
                TextMeshProUGUI rankTmp = rankGo.AddComponent<TextMeshProUGUI>();
                TMP_FontAsset rankMono = VietnameseUiFontUtility.GetMonoFont();
                if (rankMono != null) rankTmp.font = rankMono;
                else if (runtimeEndUiFont != null) rankTmp.font = runtimeEndUiFont;
                rankTmp.fontSize = 12.5f;
                rankTmp.fontStyle = FontStyles.Bold;
                rankTmp.alignment = TextAlignmentOptions.Center;
                rankTmp.textWrappingMode = TextWrappingModes.NoWrap;
                rankTmp.raycastTarget = false;

                // Player name
                GameObject nameGo = new GameObject("Name", typeof(RectTransform), typeof(LayoutElement));
                nameGo.transform.SetParent(rowGo.transform, false);
                LayoutElement nameLe = nameGo.GetComponent<LayoutElement>();
                nameLe.minWidth = 140f;
                nameLe.flexibleWidth = 1f;
                TextMeshProUGUI nameTmp = nameGo.AddComponent<TextMeshProUGUI>();
                if (runtimeEndUiFont != null) nameTmp.font = runtimeEndUiFont;
                nameTmp.fontSize = 13f;
                nameTmp.fontStyle = FontStyles.Bold;
                nameTmp.alignment = TextAlignmentOptions.MidlineLeft;
                nameTmp.textWrappingMode = TextWrappingModes.NoWrap;
                nameTmp.overflowMode = TextOverflowModes.Ellipsis;
                nameTmp.raycastTarget = false;

                // Role pill
                GameObject roleGo = new GameObject("RolePill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                roleGo.transform.SetParent(rowGo.transform, false);
                LayoutElement roleLe = roleGo.GetComponent<LayoutElement>();
                roleLe.preferredWidth = 106f;
                roleLe.preferredHeight = 22f;
                Image roleBg = roleGo.GetComponent<Image>();
                roleBg.raycastTarget = false;

                GameObject roleTxtGo = new GameObject("Text", typeof(RectTransform));
                roleTxtGo.transform.SetParent(roleGo.transform, false);
                RectTransform rTxtRt = roleTxtGo.GetComponent<RectTransform>();
                rTxtRt.anchorMin = Vector2.zero;
                rTxtRt.anchorMax = Vector2.one;
                rTxtRt.offsetMin = new Vector2(4f, 0f);
                rTxtRt.offsetMax = new Vector2(-4f, 0f);
                TextMeshProUGUI roleTmp = roleTxtGo.AddComponent<TextMeshProUGUI>();
                if (runtimeEndUiFont != null) roleTmp.font = runtimeEndUiFont;
                roleTmp.fontSize = 10.5f;
                roleTmp.enableAutoSizing = true;
                roleTmp.fontSizeMin = 9f;
                roleTmp.fontSizeMax = 10.5f;
                roleTmp.fontStyle = FontStyles.Bold;
                roleTmp.alignment = TextAlignmentOptions.Center;
                roleTmp.textWrappingMode = TextWrappingModes.NoWrap;
                roleTmp.raycastTarget = false;

                // Contribution metrics
                GameObject perfGo = new GameObject("Performance", typeof(RectTransform), typeof(LayoutElement));
                perfGo.transform.SetParent(rowGo.transform, false);
                perfGo.GetComponent<LayoutElement>().preferredWidth = 166f;
                TextMeshProUGUI perfTmp = perfGo.AddComponent<TextMeshProUGUI>();
                if (runtimeEndUiFont != null) perfTmp.font = runtimeEndUiFont;
                perfTmp.fontSize = 11.5f;
                perfTmp.enableAutoSizing = true;
                perfTmp.fontSizeMin = 9.5f;
                perfTmp.fontSizeMax = 11.5f;
                perfTmp.alignment = TextAlignmentOptions.MidlineLeft;
                perfTmp.textWrappingMode = TextWrappingModes.NoWrap;
                perfTmp.overflowMode = TextOverflowModes.Ellipsis;
                perfTmp.raycastTarget = false;

                // MVP / Specialty Award pill
                GameObject awardGo = new GameObject("AwardPill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                awardGo.transform.SetParent(rowGo.transform, false);
                LayoutElement awardLe = awardGo.GetComponent<LayoutElement>();
                awardLe.preferredWidth = 98f;
                awardLe.preferredHeight = 22f;
                Image awardBg = awardGo.GetComponent<Image>();
                awardBg.raycastTarget = false;
                Outline awardOutline = awardGo.AddComponent<Outline>();
                awardOutline.effectDistance = new Vector2(1f, -1f);

                GameObject awTxtGo = new GameObject("Text", typeof(RectTransform));
                awTxtGo.transform.SetParent(awardGo.transform, false);
                RectTransform awTxtRt = awTxtGo.GetComponent<RectTransform>();
                awTxtRt.anchorMin = Vector2.zero;
                awTxtRt.anchorMax = Vector2.one;
                awTxtRt.offsetMin = new Vector2(4f, 0f);
                awTxtRt.offsetMax = new Vector2(-4f, 0f);
                TextMeshProUGUI awardTmp = awTxtGo.AddComponent<TextMeshProUGUI>();
                if (runtimeEndUiFont != null) awardTmp.font = runtimeEndUiFont;
                awardTmp.fontSize = 10.5f;
                awardTmp.enableAutoSizing = true;
                awardTmp.fontSizeMin = 8.5f;
                awardTmp.fontSizeMax = 10.5f;
                awardTmp.fontStyle = FontStyles.Bold;
                awardTmp.alignment = TextAlignmentOptions.Center;
                awardTmp.textWrappingMode = TextWrappingModes.NoWrap;
                awardTmp.raycastTarget = false;

                // Status pill
                GameObject statusGo = new GameObject("StatusPill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                statusGo.transform.SetParent(rowGo.transform, false);
                LayoutElement stLe = statusGo.GetComponent<LayoutElement>();
                stLe.preferredWidth = 108f;
                stLe.preferredHeight = 22f;
                Image statusBg = statusGo.GetComponent<Image>();
                statusBg.raycastTarget = false;
                Outline statusOutline = statusGo.AddComponent<Outline>();
                statusOutline.effectDistance = new Vector2(1f, -1f);

                GameObject stTxtGo = new GameObject("Text", typeof(RectTransform));
                stTxtGo.transform.SetParent(statusGo.transform, false);
                RectTransform stTxtRt = stTxtGo.GetComponent<RectTransform>();
                stTxtRt.anchorMin = Vector2.zero;
                stTxtRt.anchorMax = Vector2.one;
                stTxtRt.offsetMin = new Vector2(4f, 0f);
                stTxtRt.offsetMax = new Vector2(-4f, 0f);
                TextMeshProUGUI stTmp = stTxtGo.AddComponent<TextMeshProUGUI>();
                if (runtimeEndUiFont != null) stTmp.font = runtimeEndUiFont;
                stTmp.fontSize = 10.5f;
                stTmp.enableAutoSizing = true;
                stTmp.fontSizeMin = 9f;
                stTmp.fontSizeMax = 10.5f;
                stTmp.fontStyle = FontStyles.Bold;
                stTmp.alignment = TextAlignmentOptions.Center;
                stTmp.textWrappingMode = TextWrappingModes.NoWrap;
                stTmp.raycastTarget = false;

                // Right-aligned score
                GameObject scoreGo = new GameObject("Score", typeof(RectTransform), typeof(LayoutElement));
                scoreGo.transform.SetParent(rowGo.transform, false);
                scoreGo.GetComponent<LayoutElement>().preferredWidth = 70f;
                TextMeshProUGUI scoreTmp = scoreGo.AddComponent<TextMeshProUGUI>();
                TMP_FontAsset scoreDisp = VietnameseUiFontUtility.GetDisplayFont();
                if (scoreDisp != null) scoreTmp.font = scoreDisp;
                else if (runtimeEndUiFont != null) scoreTmp.font = runtimeEndUiFont;
                scoreTmp.fontSize = 14f;
                scoreTmp.enableAutoSizing = true;
                scoreTmp.fontSizeMin = 11f;
                scoreTmp.fontSizeMax = 14f;
                scoreTmp.fontStyle = FontStyles.Bold;
                scoreTmp.alignment = TextAlignmentOptions.MidlineRight;
                scoreTmp.textWrappingMode = TextWrappingModes.NoWrap;
                scoreTmp.raycastTarget = false;

                endMatchRosterRows[i] = new EndMatchRowWidgets
                {
                    Root = rowGo,
                    RowBackground = rowBg,
                    RowOutline = rowOutline,
                    LocalMarker = mImg,
                    RankText = rankTmp,
                    NameText = nameTmp,
                    RolePillBg = roleBg,
                    RoleText = roleTmp,
                    PerfText = perfTmp,
                    AwardPillGo = awardGo,
                    AwardPillBg = awardBg,
                    AwardPillOutline = awardOutline,
                    AwardText = awardTmp,
                    StatusPillBg = statusBg,
                    StatusPillOutline = statusOutline,
                    StatusText = stTmp,
                    ScoreText = scoreTmp
                };
            }

            endMatchRosterSection.SetActive(false);
        }

        private void CreateLeaderboardHeaderLabel(
            Transform parent,
            string title,
            float width,
            bool flexible,
            TextAlignmentOptions alignment)
        {
            GameObject lblGo = new GameObject("Col_" + title, typeof(RectTransform), typeof(LayoutElement));
            lblGo.transform.SetParent(parent, false);
            LayoutElement le = lblGo.GetComponent<LayoutElement>();
            if (flexible)
            {
                le.minWidth = width;
                le.flexibleWidth = 1f;
            }
            else
            {
                le.preferredWidth = width;
            }
            TextMeshProUGUI tmp = lblGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset colMono = VietnameseUiFontUtility.GetMonoFont();
            if (colMono != null) tmp.font = colMono;
            else if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.text = title;
            tmp.fontSize = 9.5f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = new Color(0.52f, 0.65f, 0.80f, 0.92f);
            tmp.alignment = alignment;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.raycastTarget = false;
        }

        private Button CreateModalButton(
            Transform parent,
            string name,
            string label,
            Vector2 size,
            Color bgColor,
            Color outlineColor,
            UnityEngine.Events.UnityAction onClick,
            out EndMatchButtonFx fx,
            out Image img,
            out Outline outline)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = size;
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = size.x;
            le.preferredHeight = size.y;

            img = go.GetComponent<Image>();
            img.color = bgColor;
            outline = go.AddComponent<Outline>();
            outline.effectColor = outlineColor;
            outline.effectDistance = new Vector2(1.2f, -1.2f);

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
            cb.pressedColor = new Color(0.84f, 0.84f, 0.84f, 1f);
            btn.colors = cb;
            btn.onClick.AddListener(onClick);

            fx = go.AddComponent<EndMatchButtonFx>();
            fx.Bind(img, outline, bgColor, outlineColor);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(10f, 0f);
            txtRt.offsetMax = new Vector2(-10f, 0f);

            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.text = label;
            tmp.fontSize = 15.5f;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 12f;
            tmp.fontSizeMax = 15.5f;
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

            bool isEvacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;
            LatestEvacuationRemainingSeconds = isEvacuating ? Mathf.Max(0f, remainingSeconds) : 0f;
            if (!isEvacuating || remainingSeconds <= 0f)
            {
                if (objectiveTimerLabel.gameObject.activeSelf)
                {
                    objectiveTimerLabel.gameObject.SetActive(false);
                }
                return;
            }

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

        private void HandleSurvivalNotification(int eventKind, float valueSeconds)
        {
            if (IsEndMatchVisible || RoomLobbyUI.IsLobbyVisible) return;

            switch (eventKind)
            {
                case GameManager.SurvivalEventRepairBonus:
                {
                    int bonus = Mathf.Max(1, Mathf.RoundToInt(valueSeconds));
                    GameAudioDirector.PlaySurvivalTimeBonusCue();
                    ShowToastInternal(
                        GameLocalization.Text(
                            $"+{bonus}s DƯỠNG KHÍ ĐƯỢC BỔ SUNG SAU KHI SỬA TRẠM",
                            $"+{bonus}s LIFE SUPPORT RESTORED FROM STATION REPAIR"),
                        new Color(0.18f, 0.90f, 0.62f, 1f),
                        3.0f);
                    break;
                }
                case GameManager.SurvivalEventPowerFluctuation:
                    GameAudioDirector.PlaySurvivalEscalationCue(1);
                    ShowToastInternal(
                        GameLocalization.Text(
                            "CẢNH BÁO: NGUỒN ĐIỆN TRẠM BẮT ĐẦU CHẬP CHỜN!",
                            "WARNING: STATION POWER FLUCTUATING!"),
                        new Color(0.98f, 0.72f, 0.14f, 1f),
                        3.8f);
                    break;
                case GameManager.SurvivalEventCriticalPower:
                    GameAudioDirector.PlaySurvivalEscalationCue(2);
                    CameraFollow.Shake(0.32f, 0.16f);
                    ShowToastInternal(
                        GameLocalization.Text(
                            "KHẨN CẤP (02:00): DƯỠNG KHÍ CẠN DẦN — THE SHADE TĂNG TỐC!",
                            "CRITICAL (02:00): LIFE SUPPORT FAILING — THE SHADE FRENZY!"),
                        new Color(1.00f, 0.42f, 0.14f, 1f),
                        4.5f);
                    break;
                case GameManager.SurvivalEventFinalMinute:
                    GameAudioDirector.PlaySurvivalEscalationCue(3);
                    CameraFollow.Shake(0.45f, 0.22f);
                    ShowToastInternal(
                        GameLocalization.Text(
                            "60 GIÂY CUỐI: TRẠM SẮP SỤP ĐỔ — KÍCH HOẠT LÒ PHẢN ỨNG NGAY!",
                            "FINAL 60 SECONDS: STATION COLLAPSE IMMINENT!"),
                        new Color(1.00f, 0.20f, 0.24f, 1f),
                        4.8f);
                    break;
            }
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
                toastBannerBg.color = SciFiUiTheme.PanelBgDark;
            }
            toastBannerText.color = accentColor;
            SciFiUiTheme.UpdateBorderColor(toastBanner, new Color(accentColor.r, accentColor.g, accentColor.b, 0.65f));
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
            toastBannerBg.raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(toastBanner, SciFiUiTheme.PanelBgDark, SciFiUiTheme.BorderCyan, 2f, SciFiUiTheme.AccentCyan);

            GameObject txtGo = new GameObject("ToastText", typeof(RectTransform));
            txtGo.transform.SetParent(toastBanner.transform, false);
            RectTransform trt = txtGo.GetComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(16f, 4f);
            trt.offsetMax = new Vector2(-16f, -4f);

            toastBannerText = txtGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset dispToastFont = VietnameseUiFontUtility.GetDisplayFont();
            if (dispToastFont != null) toastBannerText.font = dispToastFont;
            else if (runtimeEndUiFont != null) toastBannerText.font = runtimeEndUiFont;
            toastBannerText.fontSize = 15f;
            toastBannerText.enableAutoSizing = true;
            toastBannerText.fontSizeMin = 11.5f;
            toastBannerText.fontSizeMax = 15f;
            toastBannerText.fontStyle = FontStyles.Bold;
            toastBannerText.alignment = TextAlignmentOptions.Center;
            toastBannerText.raycastTarget = false;

            toastBanner.SetActive(false);
        }

        public static void CloseAllGameplayModals(bool keepControlLocked = false)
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
            if (TheLastSignal.UI.Tasks.MinigameTutorialUI.Instance != null && TheLastSignal.UI.Tasks.MinigameTutorialUI.Instance.IsAnyOverlayOpen) TheLastSignal.UI.Tasks.MinigameTutorialUI.Instance.CloseAll();
            if (MatchOnboardingSlideshowUI.Instance != null && MatchOnboardingSlideshowUI.Instance.IsOpen) MatchOnboardingSlideshowUI.Instance.CloseSlideshow(restoreControl: false);
            if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen) TaskIntermissionUI.Instance.TriggerExit();
            if (BedroomMissionTerminalUI.Instance != null && BedroomMissionTerminalUI.Instance.IsOpen) BedroomMissionTerminalUI.Instance.CloseTerminal();
            if (CrewOrientationTutorialUI.Instance != null && CrewOrientationTutorialUI.Instance.IsOpen) CrewOrientationTutorialUI.Instance.CloseTutorial();
            if (NodeBPowerControlUI.Instance != null && NodeBPowerControlUI.Instance.IsOpen) NodeBPowerControlUI.Instance.Close();
            if (DroneHUDOverlay.Instance != null && DroneHUDOverlay.Instance.IsOpen) DroneHUDOverlay.Instance.Close();
            if (BugReportUI.Instance != null && BugReportUI.Instance.IsOpen) BugReportUI.Instance.Close();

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
