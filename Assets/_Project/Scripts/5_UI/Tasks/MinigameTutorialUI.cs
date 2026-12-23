using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI.Tasks
{
    /// <summary>
    /// Visual-first Interactive Minigame Tutorial & Practice Lab Overlay (View layer only).
    /// Displays live animated miniature demos + ultra-concise step chips and keycap badges.
    /// </summary>
    public class MinigameTutorialUI : MonoBehaviour
    {
        private enum SessionMode
        {
            None,
            PreMinigameBriefing,
            PracticeActive,
            PracticeCompleted
        }

        private static MinigameTutorialUI _instance;
        public static MinigameTutorialUI Instance
        {
            get
            {
                if (_instance == null && GameBootstrap.CurrentMode != LaunchMode.DedicatedServer)
                {
                    _instance = FindAnyObjectByType<MinigameTutorialUI>(FindObjectsInactive.Include);
                }
                return _instance;
            }
        }

        public static event Action OnProgressChanged;

        public static bool IsPracticeSessionActive =>
            _instance != null &&
            (_instance.mode == SessionMode.PracticeActive || _instance.mode == SessionMode.PracticeCompleted);

        public static bool IsAnyOverlayOpenStatic =>
            _instance != null &&
            (_instance.mode == SessionMode.PreMinigameBriefing ||
             _instance.mode == SessionMode.PracticeActive ||
             _instance.mode == SessionMode.PracticeCompleted);

        public static bool WasClosedThisFrame =>
            _instance != null && _instance.lastClosedFrame == Time.frameCount;

        public bool IsPreMinigamePromptOpen => mode == SessionMode.PreMinigameBriefing;
        public bool IsAnyOverlayOpen => IsAnyOverlayOpenStatic;

        private Canvas tutorialCanvas;

        // Visual-first Pre-minigame briefing modal
        private GameObject briefingBackdrop;
        private GameObject briefingCard;
        private Image briefingAccentStripe;
        private TextMeshProUGUI briefingTitleText;
        private MinigameVisualDemoPanel briefingDemoPanel;
        private TextMeshProUGUI briefingGoalText;
        private Button briefingDontShowToggleBtn;
        private Image briefingDontShowBoxImg;
        private TextMeshProUGUI briefingDontShowCheckText;
        private TextMeshProUGUI briefingDontShowLabelText;
        private Button briefingCancelBtn;
        private TextMeshProUGUI briefingCancelText;
        private Button briefingDisableAllBtn;
        private TextMeshProUGUI briefingDisableAllText;
        private Button briefingStartBtn;
        private TextMeshProUGUI briefingStartText;

        // Compact top toolbar (Practice Lab only)
        private GameObject practiceDockRoot;
        private Image practiceDockAccent;
        private TextMeshProUGUI practiceDockTitleText;
        private Button practiceResetBtn;
        private TextMeshProUGUI practiceResetText;
        private Button practiceNextBtn;
        private TextMeshProUGUI practiceNextText;
        private Button practiceExitBtn;
        private TextMeshProUGUI practiceExitText;

        // Practice completion celebration modal
        private GameObject completeBackdrop;
        private GameObject completeCard;
        private TextMeshProUGUI completeBadgeText;
        private TextMeshProUGUI completeTitleText;
        private TextMeshProUGUI completeProgressText;
        private Button completeRetryBtn;
        private TextMeshProUGUI completeRetryText;
        private Button completeNextBtn;
        private TextMeshProUGUI completeNextText;
        private Button completeBackBtn;
        private TextMeshProUGUI completeBackText;

        // Runtime state
        private SessionMode mode = SessionMode.None;
        private bool pausedSoloTimeScale;
        private TaskMinigameType activeType = TaskMinigameType.WireBridging;
        private bool dontShowAgainChecked = true;
        private bool suppressMinigameCloseNotification;
        private int openedFrame = -1;
        private int lastClosedFrame = -1;

        private PlayerController pendingPlayer;
        private Action pendingProceedCallback;
        private Action pendingCancelCallback;
        private MonoBehaviour activePracticeMinigameUi;

        public static MinigameTutorialUI GetOrCreateInstance()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (_instance != null) return _instance;

            MinigameTutorialUI existing = FindAnyObjectByType<MinigameTutorialUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                _instance = existing;
                existing.EnsureUiBuilt();
                return existing;
            }

            GameObject go = new GameObject("MinigameTutorialUI");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<MinigameTutorialUI>();
            _instance.EnsureUiBuilt();
            return _instance;
        }

        public static bool ShouldShowPreMinigamePrompt(TaskMinigameType type)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return false;
            if (MinigameTutorialCatalog.AreInMatchPopupsDisabled()) return false;
            return !MinigameTutorialCatalog.IsMinigameLearned(type);
        }

        public static void ConfigureMinigameCanvasForSession(GameObject rootPanel)
        {
            if (rootPanel == null) return;
            Canvas panelCanvas = rootPanel.GetComponent<Canvas>();
            if (panelCanvas == null) panelCanvas = rootPanel.AddComponent<Canvas>();
            panelCanvas.overrideSorting = true;
            panelCanvas.sortingOrder = IsPracticeSessionActive ? 245 : 150;
            if (rootPanel.GetComponent<GraphicRaycaster>() == null)
            {
                rootPanel.AddComponent<GraphicRaycaster>();
            }
        }

        public static MonoBehaviour OpenMinigameUi(TaskMinigameType type, PlayerController player, TaskLocation station)
        {
            TaskMinigameType normalized = MinigameTutorialCatalog.NormalizeType(type);
            switch (normalized)
            {
                case TaskMinigameType.TimingCalibration:
                    var calib = CalibrationTaskUI.Instance ?? CalibrationTaskUI.GetOrCreateInstance();
                    calib?.Open(player, station);
                    return calib;

                case TaskMinigameType.WaveformTuning:
                    var wave = WaveformTaskUI.Instance ?? WaveformTaskUI.GetOrCreateInstance();
                    wave?.Open(player, station);
                    return wave;

                case TaskMinigameType.MemorySequence:
                    var mem = MemoryTaskUI.Instance ?? MemoryTaskUI.GetOrCreateInstance();
                    mem?.Open(player, station);
                    return mem;

                case TaskMinigameType.ValveBalancing:
                    var valve = ValveTaskUI.Instance ?? ValveTaskUI.GetOrCreateInstance();
                    valve?.Open(player, station);
                    return valve;

                case TaskMinigameType.PowerGridRouting:
                    var grid = PowerGridTaskUI.GetOrCreateInstance();
                    grid?.Open(player, station);
                    return grid;

                case TaskMinigameType.IsotopeDecryption:
                    var iso = IsotopeTaskUI.GetOrCreateInstance();
                    iso?.Open(player, station);
                    return iso;

                case TaskMinigameType.CipherRingAlignment:
                    var cipher = CipherRingTaskUI.GetOrCreateInstance();
                    cipher?.Open(player, station);
                    return cipher;

                case TaskMinigameType.WireBridging:
                default:
                    var wire = WireTaskUI.Instance ?? WireTaskUI.GetOrCreateInstance();
                    wire?.Open(player, station);
                    return wire;
            }
        }

        public static void CloseMinigameUi(MonoBehaviour minigameUi)
        {
            if (minigameUi == null) return;
            if (minigameUi is WireTaskUI wire) wire.CloseMinigame();
            else if (minigameUi is ValveTaskUI valve) valve.CloseMinigame();
            else if (minigameUi is MemoryTaskUI mem) mem.CloseMinigame();
            else if (minigameUi is WaveformTaskUI wave) wave.CloseMinigame();
            else if (minigameUi is CalibrationTaskUI calib) calib.CloseMinigame();
            else if (minigameUi is PowerGridTaskUI grid) grid.CloseMinigame();
            else if (minigameUi is IsotopeTaskUI iso) iso.CloseMinigame();
            else if (minigameUi is CipherRingTaskUI cipher) cipher.CloseMinigame();
        }

        public static void ShowPreMinigameBriefing(
            TaskMinigameType type,
            PlayerController player,
            Action onProceed,
            Action onCancel)
        {
            MinigameTutorialUI ui = GetOrCreateInstance();
            if (ui == null)
            {
                onProceed?.Invoke();
                return;
            }
            ui.ShowPreMinigameBriefingInternal(type, player, onProceed, onCancel);
        }

        public static void OpenPracticeMinigame(TaskMinigameType type)
        {
            MinigameTutorialUI ui = GetOrCreateInstance();
            if (ui == null) return;
            ui.OpenPracticeInternal(type);
        }

        public static void NotifyPracticeMinigameCompleted(TaskMinigameType type)
        {
            if (_instance == null || !IsPracticeSessionActive) return;
            _instance.HandlePracticeCompletedInternal(type);
        }

        public static void NotifyMinigameClosedFromUi(MonoBehaviour minigameUi)
        {
            if (_instance == null) return;
            if (_instance.suppressMinigameCloseNotification) return;

            if (_instance.mode == SessionMode.PracticeActive &&
                (_instance.activePracticeMinigameUi == null || _instance.activePracticeMinigameUi == minigameUi))
            {
                _instance.activePracticeMinigameUi = null;
                _instance.HidePracticeDock();
                _instance.mode = SessionMode.None;
                _instance.lastClosedFrame = Time.frameCount;
                OnProgressChanged?.Invoke();
            }
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Destroy(gameObject);
                return;
            }
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            DontDestroyOnLoad(gameObject);
            EnsureUiBuilt();
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDestroy()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (mode == SessionMode.None) return;
            RefreshActiveViews();
        }

        private void Update()
        {
            if (mode == SessionMode.None) return;

            if ((mode == SessionMode.PracticeActive || mode == SessionMode.PracticeCompleted) &&
                !RoomLobbyUI.IsLobbyVisible &&
                GameManager.Instance != null &&
                GameManager.Instance.IsPlaying)
            {
                CloseAll();
                return;
            }

            if (Time.frameCount <= openedFrame) return;
            if (SurvivorChatUI.IsTyping || PauseMenuUI.IsPaused || BugReportUI.IsAnyOpen) return;

            if (mode == SessionMode.PreMinigameBriefing)
            {
                if ((pendingPlayer != null && pendingPlayer.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) ||
                    (GameManager.Instance != null && !GameManager.Instance.IsPlaying) ||
                    RoomLobbyUI.IsLobbyVisible)
                {
                    CancelPreMinigameBriefing();
                    return;
                }

                Keyboard kb = Keyboard.current;
                if (kb == null) return;

                if (kb.escapeKey.wasPressedThisFrame)
                {
                    CancelPreMinigameBriefing();
                    return;
                }
                if (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
                {
                    ConfirmPreMinigameBriefing();
                    return;
                }
                return;
            }

            if (mode == SessionMode.PracticeCompleted)
            {
                Keyboard kb = Keyboard.current;
                if (kb == null) return;

                if (kb.escapeKey.wasPressedThisFrame)
                {
                    ExitPracticeToList();
                    return;
                }
                if (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
                {
                    StartNextPracticeMinigame();
                    return;
                }
                if (kb.rKey.wasPressedThisFrame)
                {
                    RetryPracticeMinigame();
                    return;
                }
                return;
            }
        }

        private void RestoreSoloBriefingTimeScale()
        {
            if (pausedSoloTimeScale)
            {
                pausedSoloTimeScale = false;
                if (!PauseMenuUI.IsPaused)
                {
                    Time.timeScale = 1f;
                }
            }
        }

        public void CloseAll()
        {
            RestoreSoloBriefingTimeScale();
            CloseActivePracticeMinigameInternal();
            HideAllPanels();
            pendingPlayer = null;
            pendingProceedCallback = null;
            pendingCancelCallback = null;
            mode = SessionMode.None;
            lastClosedFrame = Time.frameCount;
        }

        private void ShowPreMinigameBriefingInternal(
            TaskMinigameType type,
            PlayerController player,
            Action onProceed,
            Action onCancel)
        {
            EnsureUiBuilt();
            CloseActivePracticeMinigameInternal();
            HideAllPanels();

            activeType = MinigameTutorialCatalog.NormalizeType(type);
            dontShowAgainChecked = true;
            pendingPlayer = player;
            pendingProceedCallback = onProceed;
            pendingCancelCallback = onCancel;
            mode = SessionMode.PreMinigameBriefing;
            openedFrame = Time.frameCount;

            if (pendingPlayer != null)
            {
                pendingPlayer.SetControlEnabled(false);
            }

            bool isOfflineSolo = Unity.Netcode.NetworkManager.Singleton == null || !Unity.Netcode.NetworkManager.Singleton.IsListening;
            if (isOfflineSolo && Time.timeScale > 0f)
            {
                Time.timeScale = 0f;
                pausedSoloTimeScale = true;
            }

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            RefreshBriefingView();
            if (briefingBackdrop != null) briefingBackdrop.SetActive(true);
            if (briefingCard != null)
            {
                briefingCard.SetActive(true);
                VietnameseUiFontUtility.EnsureValidFonts(briefingCard);
            }
            if (briefingDemoPanel != null)
            {
                briefingDemoPanel.ShowMinigame(activeType, 0);
                VietnameseUiFontUtility.EnsureValidFonts(briefingDemoPanel.gameObject);
            }
        }

        private void ConfirmPreMinigameBriefing()
        {
            if (mode != SessionMode.PreMinigameBriefing) return;

            if (dontShowAgainChecked)
            {
                MinigameTutorialCatalog.SetMinigameLearned(activeType, true);
                OnProgressChanged?.Invoke();
            }

            Action proceed = pendingProceedCallback;
            pendingProceedCallback = null;
            pendingCancelCallback = null;
            pendingPlayer = null;

            if (briefingBackdrop != null) briefingBackdrop.SetActive(false);
            if (briefingCard != null) briefingCard.SetActive(false);

            mode = SessionMode.None;
            openedFrame = Time.frameCount;
            RestoreSoloBriefingTimeScale();

            proceed?.Invoke();
        }

        private void DisableAllPreMinigameBriefingsAndStart()
        {
            MinigameTutorialCatalog.SetInMatchPopupsDisabled(true);
            dontShowAgainChecked = true;
            OnProgressChanged?.Invoke();
            ConfirmPreMinigameBriefing();
        }

        private void CancelPreMinigameBriefing()
        {
            if (mode != SessionMode.PreMinigameBriefing) return;

            Action cancel = pendingCancelCallback;
            PlayerController player = pendingPlayer;
            pendingProceedCallback = null;
            pendingCancelCallback = null;
            pendingPlayer = null;

            HideAllPanels();
            mode = SessionMode.None;
            lastClosedFrame = Time.frameCount;
            RestoreSoloBriefingTimeScale();

            if (player != null &&
                (!player.TryGetComponent(out PlayerHealth ph) || ph.IsAlive || ph.IsDowned) &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying) &&
                !PauseMenuUI.IsPaused &&
                !RoomLobbyUI.IsLobbyVisible)
            {
                player.SetControlEnabled(true);
            }

            cancel?.Invoke();
        }

        private void OpenPracticeInternal(TaskMinigameType type)
        {
            EnsureUiBuilt();
            CloseActivePracticeMinigameInternal();
            HideAllPanels();

            activeType = MinigameTutorialCatalog.NormalizeType(type);
            mode = SessionMode.PracticeActive;
            openedFrame = Time.frameCount;

            RefreshPracticeDockView();
            if (practiceDockRoot != null)
            {
                practiceDockRoot.SetActive(true);
                VietnameseUiFontUtility.EnsureValidFonts(practiceDockRoot);
            }

            activePracticeMinigameUi = OpenMinigameUi(activeType, null, null);
        }

        private void HandlePracticeCompletedInternal(TaskMinigameType type)
        {
            activeType = MinigameTutorialCatalog.NormalizeType(type);
            MinigameTutorialCatalog.SetMinigameLearned(activeType, true);
            OnProgressChanged?.Invoke();

            CloseActivePracticeMinigameInternal();
            HidePracticeDock();

            mode = SessionMode.PracticeCompleted;
            openedFrame = Time.frameCount;

            GameAudioDirector.PlaySurvivalTimeBonusCue();

            RefreshCompletionView();
            if (completeBackdrop != null) completeBackdrop.SetActive(true);
            if (completeCard != null)
            {
                completeCard.SetActive(true);
                VietnameseUiFontUtility.EnsureValidFonts(completeCard);
            }
        }

        private void RetryPracticeMinigame()
        {
            OpenPracticeInternal(activeType);
        }

        private void StartNextPracticeMinigame()
        {
            TaskMinigameType next = MinigameTutorialCatalog.GetNextMinigame(activeType);
            OpenPracticeInternal(next);
        }

        private void ExitPracticeToList()
        {
            CloseActivePracticeMinigameInternal();
            HideAllPanels();
            mode = SessionMode.None;
            lastClosedFrame = Time.frameCount;
            OnProgressChanged?.Invoke();
        }

        private void CloseActivePracticeMinigameInternal()
        {
            if (activePracticeMinigameUi == null) return;
            suppressMinigameCloseNotification = true;
            try
            {
                CloseMinigameUi(activePracticeMinigameUi);
            }
            finally
            {
                suppressMinigameCloseNotification = false;
                activePracticeMinigameUi = null;
            }
        }

        private void HidePracticeDock()
        {
            if (practiceDockRoot != null) practiceDockRoot.SetActive(false);
        }

        private void HideAllPanels()
        {
            if (briefingBackdrop != null) briefingBackdrop.SetActive(false);
            if (briefingCard != null) briefingCard.SetActive(false);
            if (practiceDockRoot != null) practiceDockRoot.SetActive(false);
            if (completeBackdrop != null) completeBackdrop.SetActive(false);
            if (completeCard != null) completeCard.SetActive(false);
        }

        private void RefreshActiveViews()
        {
            if (mode == SessionMode.PreMinigameBriefing) RefreshBriefingView();
            else if (mode == SessionMode.PracticeActive) RefreshPracticeDockView();
            else if (mode == SessionMode.PracticeCompleted) RefreshCompletionView();
        }

        private void RefreshBriefingView()
        {
            MinigameTutorialCatalog.TryGetEntry(activeType, out var entry);

            if (briefingAccentStripe != null) briefingAccentStripe.color = entry.AccentColor;
            if (briefingTitleText != null)
            {
                briefingTitleText.text = entry.LocalizedTitle.ToUpperInvariant();
            }
            if (briefingGoalText != null)
            {
                briefingGoalText.text = entry.LocalizedGoal;
            }
            if (briefingDontShowLabelText != null)
            {
                briefingDontShowLabelText.text = GameLocalization.Text(
                    "Không hiện lại cho trò này",
                    "Don't show again for this minigame");
            }
            if (briefingCancelText != null) briefingCancelText.text = GameLocalization.Text("HỦY [ESC]", "CANCEL [ESC]");
            if (briefingDisableAllText != null) briefingDisableAllText.text = GameLocalization.Text("TẮT GỢI Ý", "DISABLE ALL");
            if (briefingStartText != null) briefingStartText.text = GameLocalization.Text("BẮT ĐẦU [SPACE]", "START [SPACE]");

            RefreshDontShowToggleVisual();
        }

        private void RefreshDontShowToggleVisual()
        {
            if (briefingDontShowBoxImg != null)
            {
                briefingDontShowBoxImg.color = dontShowAgainChecked ? SciFiUiTheme.HealthyBarColor : SciFiUiTheme.InputBg;
            }
            if (briefingDontShowCheckText != null)
            {
                briefingDontShowCheckText.text = dontShowAgainChecked ? "✓" : string.Empty;
            }
        }

        private void RefreshPracticeDockView()
        {
            MinigameTutorialCatalog.TryGetEntry(activeType, out var entry);

            if (practiceDockAccent != null) practiceDockAccent.color = entry.AccentColor;
            if (practiceDockTitleText != null)
            {
                string tag = GameLocalization.Text("LUYỆN TẬP", "PRACTICE");
                practiceDockTitleText.text = $"<color=#38BDF8>[{tag}]</color>  <b>{entry.LocalizedTitle.ToUpperInvariant()}</b>";
            }

            if (practiceResetText != null) practiceResetText.text = GameLocalization.Text("LÀM LẠI", "RESET");
            if (practiceNextText != null) practiceNextText.text = GameLocalization.Text("TIẾP →", "NEXT →");
            if (practiceExitText != null) practiceExitText.text = GameLocalization.Text("THOÁT [ESC]", "EXIT [ESC]");
        }

        private void RefreshCompletionView()
        {
            MinigameTutorialCatalog.TryGetEntry(activeType, out var entry);
            int learned = MinigameTutorialCatalog.GetLearnedCount();
            int total = MinigameTutorialCatalog.TotalCount;

            if (completeBadgeText != null)
            {
                completeBadgeText.text = GameLocalization.Text("✓ ĐÃ THÀNH THẠO", "✓ MODULE MASTERED");
            }
            if (completeTitleText != null)
            {
                completeTitleText.text = $"<b><color=#38BDF8>{entry.LocalizedTitle}</color></b>";
            }
            if (completeProgressText != null)
            {
                completeProgressText.text = GameLocalization.Text(
                    $"Tiến độ: <b><color=#22C55E>{learned} / {total}</color></b>",
                    $"Progress: <b><color=#22C55E>{learned} / {total}</color></b>");
            }
            if (completeRetryText != null) completeRetryText.text = GameLocalization.Text("LÀM LẠI [R]", "RETRY [R]");
            if (completeNextText != null) completeNextText.text = GameLocalization.Text("TIẾP THEO [SPACE] →", "NEXT [SPACE] →");
            if (completeBackText != null) completeBackText.text = GameLocalization.Text("DANH SÁCH [ESC]", "LIST [ESC]");
        }

        private void EnsureUiBuilt()
        {
            if (tutorialCanvas != null) return;

            GameObject canvasGo = new GameObject("MinigameTutorialCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            tutorialCanvas = canvasGo.GetComponent<Canvas>();
            tutorialCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            tutorialCanvas.sortingOrder = 240;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            BuildBriefingModal(canvasGo.transform);
            BuildPracticeDock(canvasGo.transform);
            BuildCompletionModal(canvasGo.transform);

            HideAllPanels();
        }

        private void BuildBriefingModal(Transform parent)
        {
            briefingBackdrop = CreateBackdrop("PreMinigameBackdrop", parent, new Color(0.01f, 0.02f, 0.04f, 0.80f));
            briefingCard = CreatePanelCard("PreMinigameCard", parent, 680f, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, SciFiUiTheme.PanelBgDark, SciFiUiTheme.BorderCyan);

            VerticalLayoutGroup vlg = briefingCard.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(22, 22, 16, 18);
            vlg.spacing = 10f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = briefingCard.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            GameObject stripeGo = new GameObject("AccentStripe", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            stripeGo.transform.SetParent(briefingCard.transform, false);
            briefingAccentStripe = stripeGo.GetComponent<Image>();
            briefingAccentStripe.color = SciFiUiTheme.AccentCyan;
            stripeGo.GetComponent<LayoutElement>().preferredHeight = 3f;

            briefingTitleText = CreateTmp(briefingCard.transform, "Title", 21f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);

            // Live 60fps Animated Visual Demo Box (no VerticalLayoutGroup so demos animate freely)
            GameObject demoBox = CreatePanelCard(
                "VisualDemoStage",
                briefingCard.transform,
                636f,
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                Vector2.zero,
                new Color(0.018f, 0.025f, 0.040f, 1f),
                SciFiUiTheme.BorderCyan);
            LayoutElement demoLe = demoBox.AddComponent<LayoutElement>();
            demoLe.minHeight = 204f;
            demoLe.preferredHeight = 204f;
            briefingDemoPanel = demoBox.AddComponent<MinigameVisualDemoPanel>();

            // Single concise 1-line summary
            GameObject summaryRow = CreateSubBox("SummaryBar", briefingCard.transform, 0f);
            briefingGoalText = CreateTmp(summaryRow.transform, "Goal", 14f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);

            // Clean crisp 24x24 checkbox row (childControlWidth = true + fixed LayoutElement on checkbox)
            GameObject toggleRow = new GameObject("DontShowRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            toggleRow.transform.SetParent(briefingCard.transform, false);
            toggleRow.GetComponent<LayoutElement>().preferredHeight = 26f;
            HorizontalLayoutGroup tHlg = toggleRow.GetComponent<HorizontalLayoutGroup>();
            tHlg.spacing = 10f;
            tHlg.childControlWidth = true;
            tHlg.childControlHeight = true;
            tHlg.childForceExpandWidth = false;
            tHlg.childForceExpandHeight = false;
            tHlg.childAlignment = TextAnchor.MiddleLeft;

            briefingDontShowToggleBtn = CreateButton(toggleRow.transform, "DontShowToggle", SciFiUiTheme.HealthyBarColor, 14f, out briefingDontShowBoxImg, out briefingDontShowCheckText);
            LayoutElement chkLe = briefingDontShowToggleBtn.gameObject.AddComponent<LayoutElement>();
            chkLe.minWidth = 24f;
            chkLe.preferredWidth = 24f;
            chkLe.flexibleWidth = 0f;
            chkLe.minHeight = 24f;
            chkLe.preferredHeight = 24f;
            briefingDontShowToggleBtn.onClick.AddListener(() =>
            {
                dontShowAgainChecked = !dontShowAgainChecked;
                RefreshDontShowToggleVisual();
            });

            briefingDontShowLabelText = CreateTmp(toggleRow.transform, "DontShowLabel", 13f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            LayoutElement lblLe = briefingDontShowLabelText.gameObject.AddComponent<LayoutElement>();
            lblLe.flexibleWidth = 1f;
            lblLe.preferredHeight = 24f;

            // Footer buttons
            GameObject btnRow = new GameObject("ActionRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            btnRow.transform.SetParent(briefingCard.transform, false);
            btnRow.GetComponent<LayoutElement>().preferredHeight = 42f;
            HorizontalLayoutGroup bHlg = btnRow.GetComponent<HorizontalLayoutGroup>();
            bHlg.spacing = 10f;
            bHlg.childControlWidth = true;
            bHlg.childControlHeight = true;

            briefingCancelBtn = CreateButton(btnRow.transform, "CancelBtn", SciFiUiTheme.ButtonCrimson, 13f, out _, out briefingCancelText);
            briefingCancelBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0.8f;
            briefingCancelBtn.onClick.AddListener(CancelPreMinigameBriefing);

            briefingDisableAllBtn = CreateButton(btnRow.transform, "DisableAllBtn", SciFiUiTheme.ButtonNeutral, 12.5f, out _, out briefingDisableAllText);
            briefingDisableAllBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0.9f;
            briefingDisableAllBtn.onClick.AddListener(DisableAllPreMinigameBriefingsAndStart);

            briefingStartBtn = CreateButton(btnRow.transform, "StartBtn", SciFiUiTheme.ButtonTeal, 14f, out _, out briefingStartText);
            briefingStartBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1.4f;
            briefingStartBtn.onClick.AddListener(ConfirmPreMinigameBriefing);
        }

        private void BuildPracticeDock(Transform parent)
        {
            practiceDockRoot = CreatePanelCard(
                "PracticeLabDock",
                parent,
                720f,
                new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f),
                new Vector2(0f, -10f),
                new Color(0.02f, 0.03f, 0.055f, 0.96f),
                SciFiUiTheme.BorderCyan);

            RectTransform rt = practiceDockRoot.GetComponent<RectTransform>();
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(720f, 52f);

            GameObject accentGo = new GameObject("DockAccent", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            accentGo.transform.SetParent(practiceDockRoot.transform, false);
            accentGo.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform accentRt = accentGo.GetComponent<RectTransform>();
            accentRt.anchorMin = new Vector2(0f, 0f);
            accentRt.anchorMax = new Vector2(0f, 1f);
            accentRt.pivot = new Vector2(0f, 0.5f);
            accentRt.anchoredPosition = Vector2.zero;
            accentRt.sizeDelta = new Vector2(4f, 0f);
            practiceDockAccent = accentGo.GetComponent<Image>();
            practiceDockAccent.color = SciFiUiTheme.AccentCyan;

            HorizontalLayoutGroup hlg = practiceDockRoot.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(16, 12, 8, 8);
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childAlignment = TextAnchor.MiddleLeft;

            practiceDockTitleText = CreateTmp(practiceDockRoot.transform, "DockTitle", 14f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
            practiceDockTitleText.textWrappingMode = TextWrappingModes.NoWrap;
            practiceDockTitleText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            practiceResetBtn = CreateButton(practiceDockRoot.transform, "ResetBtn", SciFiUiTheme.ButtonSteel, 12f, out _, out practiceResetText);
            practiceResetBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 82f;
            practiceResetBtn.onClick.AddListener(RetryPracticeMinigame);

            practiceNextBtn = CreateButton(practiceDockRoot.transform, "NextBtn", SciFiUiTheme.ButtonTeal, 12f, out _, out practiceNextText);
            practiceNextBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 88f;
            practiceNextBtn.onClick.AddListener(StartNextPracticeMinigame);

            practiceExitBtn = CreateButton(practiceDockRoot.transform, "ExitBtn", SciFiUiTheme.ButtonCrimson, 12f, out _, out practiceExitText);
            practiceExitBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 104f;
            practiceExitBtn.onClick.AddListener(ExitPracticeToList);
        }

        private void BuildCompletionModal(Transform parent)
        {
            completeBackdrop = CreateBackdrop("PracticeCompleteBackdrop", parent, new Color(0.01f, 0.02f, 0.04f, 0.78f));
            completeCard = CreatePanelCard("PracticeCompleteCard", parent, 540f, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, SciFiUiTheme.PanelBgDark, new Color(0.16f, 0.78f, 0.54f, 0.85f));

            VerticalLayoutGroup vlg = completeCard.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(26, 26, 22, 22);
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = completeCard.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            completeBadgeText = CreateTmp(completeCard.transform, "CompleteBadge", 13.5f, FontStyles.Bold, SciFiUiTheme.HealthyBarColor, TextAlignmentOptions.Center);
            completeTitleText = CreateTmp(completeCard.transform, "CompleteTitle", 21f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);

            GameObject progBox = CreateSubBox("ProgressBox", completeCard.transform, 4f);
            completeProgressText = CreateTmp(progBox.transform, "CompleteProgress", 14f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);

            GameObject row = new GameObject("CompleteActions", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(completeCard.transform, false);
            row.GetComponent<LayoutElement>().preferredHeight = 42f;
            HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 10f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;

            completeRetryBtn = CreateButton(row.transform, "RetryBtn", SciFiUiTheme.ButtonSteel, 13f, out _, out completeRetryText);
            completeRetryBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0.9f;
            completeRetryBtn.onClick.AddListener(RetryPracticeMinigame);

            completeBackBtn = CreateButton(row.transform, "BackBtn", SciFiUiTheme.ButtonNeutral, 13f, out _, out completeBackText);
            completeBackBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1.0f;
            completeBackBtn.onClick.AddListener(ExitPracticeToList);

            completeNextBtn = CreateButton(row.transform, "NextBtn", SciFiUiTheme.ButtonTeal, 13.5f, out _, out completeNextText);
            completeNextBtn.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1.3f;
            completeNextBtn.onClick.AddListener(StartNextPracticeMinigame);
        }

        private static GameObject CreateBackdrop(string name, Transform parent, Color col)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Image img = go.GetComponent<Image>();
            img.color = col;
            img.raycastTarget = true;
            return go;
        }

        private static GameObject CreatePanelCard(
            string name,
            Transform parent,
            float width,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPos,
            Color bgCol,
            Color borderCol)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Outline));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(width, 100f);

            Image img = go.GetComponent<Image>();
            img.sprite = SciFiUiTheme.GetChamferedPanelSprite();
            img.type = Image.Type.Sliced;
            img.color = bgCol;

            Outline ol = go.GetComponent<Outline>();
            ol.effectColor = borderCol;
            ol.effectDistance = new Vector2(1.4f, -1.4f);
            return go;
        }

        private static GameObject CreateSubBox(
            string name,
            Transform parent,
            float spacing,
            Color? bgOverride = null,
            Color? borderOverride = null)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Outline), typeof(VerticalLayoutGroup));
            go.transform.SetParent(parent, false);

            Image img = go.GetComponent<Image>();
            img.sprite = SciFiUiTheme.GetChamferedPanelSprite();
            img.type = Image.Type.Sliced;
            img.color = bgOverride ?? SciFiUiTheme.SubCardBgDark;

            Outline ol = go.GetComponent<Outline>();
            ol.effectColor = borderOverride ?? SciFiUiTheme.BorderSubtle;
            ol.effectDistance = new Vector2(1f, -1f);

            VerticalLayoutGroup vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(12, 12, 8, 8);
            vlg.spacing = spacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;
            return go;
        }

        private static TextMeshProUGUI CreateTmp(
            Transform parent,
            string name,
            float size,
            FontStyles style,
            Color color,
            TextAlignmentOptions align)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.richText = true;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static Button CreateButton(
            Transform parent,
            string name,
            Color bgColor,
            float fontSize,
            out Image bgImage,
            out TextMeshProUGUI label)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            go.transform.SetParent(parent, false);

            bgImage = go.GetComponent<Image>();
            bgImage.sprite = SciFiUiTheme.GetBeveledPillSprite();
            bgImage.type = Image.Type.Sliced;
            bgImage.color = bgColor;

            Outline ol = go.GetComponent<Outline>();
            ol.effectColor = SciFiUiTheme.BorderSubtle;
            ol.effectDistance = new Vector2(1f, -1f);

            Button btn = go.GetComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.16f, 1.16f, 1.16f, 1f);
            cb.pressedColor = new Color(0.84f, 0.84f, 0.84f, 1f);
            btn.colors = cb;

            GameObject txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(6f, 2f);
            txtRt.offsetMax = new Vector2(-6f, -2f);

            label = txtGo.GetComponent<TextMeshProUGUI>();
            label.fontSize = fontSize;
            label.fontStyle = FontStyles.Bold;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 9.5f;
            label.fontSizeMax = fontSize;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.raycastTarget = false;
            return btn;
        }
    }
}
