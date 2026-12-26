using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Visual-first interactive slideshow modal ("Show, Don't Tell" — Phương án A).
    /// Cuts prose by ~70% using custom pixel-art mini-dioramas, Valorant-style role portrait
    /// + stat bars, survival infographic strips, geometric keyboard layout, and tactical diagrams.
    /// Online multiplayer uses ContextualOnboardingHUD non-blockingly; this auto-opens in Solo Offline
    /// or manually via Menu / Guide.
    /// </summary>
    public class MatchOnboardingSlideshowUI : MonoBehaviour
    {
        private const string PrefDisabledKey = "TheLastSignal.OnboardingSlideshow.Disabled";
        private const int SlideCount = 4;

        private static MatchOnboardingSlideshowUI _instance;
        public static MatchOnboardingSlideshowUI Instance => _instance;

        public static bool IsOpenStatic => _instance != null && _instance.isOpen;
        public static bool WasClosedThisFrame => _instance != null && _instance.lastClosedFrame == Time.frameCount;
        public static event Action OnPreferenceChanged;

        public bool IsOpen => isOpen;

        private Canvas slideCanvas;
        private GameObject backdrop;
        private GameObject cardRoot;
        private Image topAccentStripe;
        private TextMeshProUGUI headerBadgeText;
        private TextMeshProUGUI slideTitleText;
        private TextMeshProUGUI slideCounterText;
        private Button skipBtn;
        private TextMeshProUGUI skipBtnText;

        private readonly GameObject[] slidePanels = new GameObject[SlideCount];
        private readonly Button[] dotButtons = new Button[SlideCount];
        private readonly Image[] dotImages = new Image[SlideCount];
        private readonly LayoutElement[] dotLayouts = new LayoutElement[SlideCount];

        // Slide 1 (Illustrated 3-Step Flow)
        private readonly Image[] s1Dioramas = new Image[3];
        private readonly TextMeshProUGUI[] s1StepBadges = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s1Tags = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s1Titles = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s1Captions = new TextMeshProUGUI[3];
        private TextMeshProUGUI s1FooterText;

        // Slide 2 (Valorant-Style Split Role Card)
        private Image s2HeroBorder;
        private Image s2HeroTopStripe;
        private Image s2PortraitImg;
        private TextMeshProUGUI s2RoleTitleText;
        private TextMeshProUGUI s2RoleSubText;
        private readonly TextMeshProUGUI[] s2StatLabels = new TextMeshProUGUI[2];
        private readonly TextMeshProUGUI[] s2StatValues = new TextMeshProUGUI[2];
        private readonly Image[] s2StatFills = new Image[2];
        private readonly Image[] s2StripBorders = new Image[3];
        private readonly Image[] s2StripLeftBars = new Image[3];
        private readonly Image[] s2StripPillBgs = new Image[3];
        private readonly TextMeshProUGUI[] s2StripKeys = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s2StripTitles = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s2StripDescs = new TextMeshProUGUI[3];

        // Slide 3 (Survival Strips + Geometric Keyboard)
        private TextMeshProUGUI s3LeftTitle;
        private readonly TextMeshProUGUI[] s3StripTitles = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s3StripSubs = new TextMeshProUGUI[3];
        private TextMeshProUGUI s3RightTitle;
        private TextMeshProUGUI s3MoveHint;
        private readonly TextMeshProUGUI[] s3ActionLabels = new TextMeshProUGUI[4];
        private TextMeshProUGUI s3FooterKeys;

        // Slide 4 (2 Tactical Diagrams + 2 Signposts each)
        private TextMeshProUGUI s4LeftTitle;
        private readonly TextMeshProUGUI[] s4LeftSigns = new TextMeshProUGUI[2];
        private TextMeshProUGUI s4RightTitle;
        private readonly TextMeshProUGUI[] s4RightSigns = new TextMeshProUGUI[2];

        // Footer controls
        private Button dontShowToggleBtn;
        private Image dontShowBoxImg;
        private TextMeshProUGUI dontShowCheckText;
        private TextMeshProUGUI dontShowLabelText;
        private Button prevBtn;
        private CanvasGroup prevBtnCanvasGroup;
        private TextMeshProUGUI prevBtnText;
        private Button nextBtn;
        private TextMeshProUGUI nextBtnText;

        private Color currentRoleAccent = SciFiUiTheme.AccentCyan;
        private bool isOpen;
        private bool pausedSoloTimeScale;
        private bool isPreviewMode;
        private bool shownForCurrentMatch;
        private int currentSlideIndex;
        private int readyFrames;
        private int openedFrame = -1;
        private int lastClosedFrame = -1;
        private bool dontShowAgain;
        private PlayerController activePlayer;
        private SurvivorRole? previewRoleOverride;
        private string lastSkipLogReason;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            GetOrCreate();
        }

        public static MatchOnboardingSlideshowUI GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (_instance != null) return _instance;

            MatchOnboardingSlideshowUI existing = FindAnyObjectByType<MatchOnboardingSlideshowUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                _instance = existing;
                return existing;
            }

            GameObject go = new GameObject("MatchOnboardingSlideshowUI");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<MatchOnboardingSlideshowUI>();
            return _instance;
        }

        public static bool IsDisabledByPreference()
        {
            return PlayerPrefs.GetInt(PrefDisabledKey, 0) == 1;
        }

        public static void SetDisabledByPreference(bool disabled)
        {
            PlayerPrefs.SetInt(PrefDisabledKey, disabled ? 1 : 0);
            PlayerPrefs.Save();
            Debug.Log($"[MatchOnboardingSlideshowUI] Auto-show preference updated: autoShow={!disabled} ('{PrefDisabledKey}'={(disabled ? 1 : 0)}).");
            if (_instance != null)
            {
                _instance.dontShowAgain = disabled;
                _instance.RefreshToggleVisual();
                if (!disabled)
                {
                    _instance.lastSkipLogReason = null;
                }
            }
            OnPreferenceChanged?.Invoke();
        }

        public static void OpenPreview(SurvivorRole? preferredRole = null)
        {
            MatchOnboardingSlideshowUI inst = GetOrCreate();
            if (inst == null) return;
            inst.isPreviewMode = true;
            inst.previewRoleOverride = preferredRole;
            inst.lastSkipLogReason = null;
            Debug.Log("[MatchOnboardingSlideshowUI] Opening manual preview slideshow from menu.");
            inst.OpenSlideshow(null);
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
            if (isOpen)
            {
                RefreshCurrentContents();
            }
        }

        private void LogSkipOnce(string reasonKey, string message)
        {
            if (lastSkipLogReason == reasonKey) return;
            lastSkipLogReason = reasonKey;
            Debug.Log(message);
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            bool inLobby = RoomLobbyUI.IsLobbyVisible;
            bool isPlaying = GameManager.Instance != null && GameManager.Instance.IsPlaying;
            PlayerController local = PlayerController.Local;

            if (inLobby || !isPlaying)
            {
                shownForCurrentMatch = false;
                readyFrames = 0;
                lastSkipLogReason = null;
                if (isOpen && !isPreviewMode)
                {
                    CloseSlideshow(restoreControl: false);
                }
                if (!isOpen) return;
            }

            if (isOpen && isPreviewMode && !inLobby && isPlaying)
            {
                CloseSlideshow(restoreControl: false);
                return;
            }

            if (!isOpen)
            {
                if (shownForCurrentMatch) return;
                if (GameBootstrap.Config.HasAutoConnect) return;
                bool isOnlineMultiplayer = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
                if (isOnlineMultiplayer)
                {
                    shownForCurrentMatch = true;
                    LogSkipOnce("online_nonblocking", "[MatchOnboardingSlideshowUI] Skipped auto-open in online multiplayer; ContextualOnboardingHUD guides non-blockingly.");
                    return;
                }
                if (IsDisabledByPreference())
                {
                    LogSkipOnce("disabled", $"[MatchOnboardingSlideshowUI] Skipped auto-open: disabled by PlayerPrefs ('{PrefDisabledKey}' == 1). Re-enable in SETTINGS or GUIDE & ROLES.");
                    return;
                }
                if (local == null)
                {
                    LogSkipOnce("local_null", "[MatchOnboardingSlideshowUI] Waiting to open: PlayerController.Local is null.");
                    return;
                }
                if (PauseMenuUI.IsPaused || HUDManager.IsEndMatchVisible || HUDManager.IsAnyGameplayModalOpen)
                {
                    LogSkipOnce("modal_blocked", $"[MatchOnboardingSlideshowUI] Waiting to open: blocked (paused={PauseMenuUI.IsPaused}, endMatch={HUDManager.IsEndMatchVisible}, modalOpen={HUDManager.IsAnyGameplayModalOpen}).");
                    return;
                }
                if (local.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
                {
                    LogSkipOnce("dead", "[MatchOnboardingSlideshowUI] Waiting to open: local player is not alive.");
                    return;
                }

                readyFrames++;
                if (readyFrames < 3) return;

                shownForCurrentMatch = true;
                isPreviewMode = false;
                previewRoleOverride = null;
                lastSkipLogReason = null;
                Debug.Log("[MatchOnboardingSlideshowUI] Auto-opening match onboarding slideshow on match start.");
                OpenSlideshow(local);
                return;
            }

            if (!isPreviewMode && activePlayer != null && activePlayer.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive)
            {
                CloseSlideshow(restoreControl: ph.IsDowned);
                return;
            }
            if (PauseMenuUI.IsPaused || HUDManager.IsEndMatchVisible)
            {
                CloseSlideshow(restoreControl: false);
                return;
            }

            if (Time.frameCount <= openedFrame) return;
            if (SurvivorChatUI.IsTyping || BugReportUI.IsAnyOpen) return;

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (kb.escapeKey.wasPressedThisFrame)
            {
                CloseSlideshow(restoreControl: true);
                return;
            }
            if (kb.leftArrowKey.wasPressedThisFrame || kb.aKey.wasPressedThisFrame)
            {
                SetSlide(currentSlideIndex - 1);
                return;
            }
            if (kb.rightArrowKey.wasPressedThisFrame || kb.dKey.wasPressedThisFrame)
            {
                SetSlide(currentSlideIndex + 1);
                return;
            }
            if (kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
            {
                if (currentSlideIndex < SlideCount - 1)
                {
                    SetSlide(currentSlideIndex + 1);
                }
                else
                {
                    CloseSlideshow(restoreControl: true);
                }
            }
        }

        public void OpenSlideshow(PlayerController player)
        {
            EnsureUiBuilt();
            if (slideCanvas != null)
            {
                slideCanvas.sortingOrder = isPreviewMode ? 245 : 190;
            }

            activePlayer = isPreviewMode ? null : (player ?? PlayerController.Local);
            currentSlideIndex = 0;
            dontShowAgain = IsDisabledByPreference();
            isOpen = true;
            openedFrame = Time.frameCount;

            if (activePlayer != null)
            {
                activePlayer.SetControlEnabled(false);
            }

            bool isOfflineSolo = NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening;
            if (!isPreviewMode && isOfflineSolo && Time.timeScale > 0f)
            {
                Time.timeScale = 0f;
                pausedSoloTimeScale = true;
            }

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            RefreshCurrentContents();
            if (backdrop != null) backdrop.SetActive(true);
            if (cardRoot != null)
            {
                cardRoot.SetActive(true);
                VietnameseUiFontUtility.EnsureValidFonts(cardRoot);
            }

            SetSlide(0, playSound: false);
            GameAudioDirector.PlayTerminalOpen();
        }

        public void CloseSlideshow(bool restoreControl = true)
        {
            bool wasOpen = isOpen;
            bool wasPreview = isPreviewMode;
            isOpen = false;
            isPreviewMode = false;
            previewRoleOverride = null;
            lastClosedFrame = Time.frameCount;

            if (pausedSoloTimeScale)
            {
                pausedSoloTimeScale = false;
                if (!PauseMenuUI.IsPaused)
                {
                    Time.timeScale = 1f;
                }
            }

            if (backdrop != null) backdrop.SetActive(false);
            if (cardRoot != null) cardRoot.SetActive(false);

            if (wasOpen)
            {
                Debug.Log($"[MatchOnboardingSlideshowUI] Closed slideshow (preview={wasPreview}, restoreControl={restoreControl}).");
                GameAudioDirector.PlayTerminalClose();
            }

            PlayerController target = activePlayer ?? (wasPreview ? null : PlayerController.Local);
            activePlayer = null;

            if (restoreControl &&
                target != null &&
                (!target.TryGetComponent(out PlayerHealth ph) || ph.IsAlive || ph.IsDowned) &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying) &&
                !PauseMenuUI.IsPaused &&
                !RoomLobbyUI.IsLobbyVisible)
            {
                target.SetControlEnabled(true);
            }
        }

        private void SetSlide(int index, bool playSound = true)
        {
            int clamped = Mathf.Clamp(index, 0, SlideCount - 1);
            if (playSound && clamped != currentSlideIndex)
            {
                GameAudioDirector.PlayTerminalSwitch();
            }
            currentSlideIndex = clamped;

            Color slideAccent = currentSlideIndex == 1 ? currentRoleAccent : SciFiUiTheme.AccentCyan;
            if (topAccentStripe != null)
            {
                topAccentStripe.color = slideAccent;
            }

            for (int i = 0; i < SlideCount; i++)
            {
                bool active = i == currentSlideIndex;
                if (slidePanels[i] != null) slidePanels[i].SetActive(active);
                if (dotImages[i] != null)
                {
                    dotImages[i].color = active
                        ? slideAccent
                        : new Color(0.26f, 0.34f, 0.44f, 0.85f);
                }
                if (dotLayouts[i] != null)
                {
                    dotLayouts[i].preferredWidth = active ? 28f : 8f;
                    dotLayouts[i].preferredHeight = 8f;
                }
            }

            if (slideCounterText != null)
            {
                slideCounterText.text = $"{currentSlideIndex + 1} / {SlideCount}";
            }

            if (slideTitleText != null)
            {
                slideTitleText.text = currentSlideIndex switch
                {
                    0 => GameLocalization.Text("MỤC TIÊU TRẬN ĐẤU", "MATCH OBJECTIVE"),
                    1 => GameLocalization.Text("VAI TRÒ CỦA BẠN", "YOUR ROLE"),
                    2 => GameLocalization.Text("SINH TỒN & PHÍM BẤM", "SURVIVAL & CONTROLS"),
                    _ => GameLocalization.Text("TRẠM SỬA & CỬA NODE B", "MINIGAME & NODE B")
                };
            }

            bool canPrev = currentSlideIndex > 0;
            if (prevBtn != null) prevBtn.interactable = canPrev;
            if (prevBtnCanvasGroup != null) prevBtnCanvasGroup.alpha = canPrev ? 1f : 0.36f;
            if (prevBtnText != null) prevBtnText.text = GameLocalization.Text("← TRƯỚC", "← PREV");
            if (nextBtnText != null)
            {
                nextBtnText.text = currentSlideIndex < SlideCount - 1
                    ? GameLocalization.Text("TIẾP →", "NEXT →")
                    : (isPreviewMode
                        ? GameLocalization.Text("ĐÓNG [SPACE]", "CLOSE [SPACE]")
                        : GameLocalization.Text("VÀO TRẬN [SPACE]", "DEPLOY [SPACE]"));
            }
        }

        private void RefreshCurrentContents()
        {
            PlayerController target = isPreviewMode ? null : (activePlayer ?? PlayerController.Local);
            bool isMonster = target != null && target.IsMonster;
            SurvivorRole role = previewRoleOverride ?? GameManager.PreferredSoloRole ?? SurvivorRole.Logistics;
            if (!isMonster && target != null && target.TryGetComponent(out PlayerRole pr))
            {
                role = pr.Role;
            }
            bool isSoloOffline = NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening;

            if (headerBadgeText != null)
            {
                headerBadgeText.text = GameLocalization.Text(
                    "USS AETHELWULF  •  TÓM TẮT NHANH",
                    "USS AETHELWULF  •  QUICK BRIEFING");
            }
            if (skipBtnText != null)
            {
                skipBtnText.text = GameLocalization.Text("BỎ QUA [ESC]", "SKIP [ESC]");
            }
            if (dontShowLabelText != null)
            {
                dontShowLabelText.text = GameLocalization.Text(
                    "Không tự hiện lại khi vào trận",
                    "Don't show automatically on match start");
            }
            RefreshToggleVisual();

            // ---------- SLIDE 1: 3 MINI-DIORAMAS ----------
            if (isMonster)
            {
                SetSlide1Card(0, "Slide1_Shade_Hunt", "STEP 01", "[LMB / F]",
                    GameLocalization.Text("SĂN PHI HÀNH ĐOÀN", "HUNT THE CREW"),
                    GameLocalization.Text("5 nhát chém = gục", "5 slashes = down"));
                SetSlide1Card(1, "Slide1_Shade_Sabotage", "STEP 02", GameLocalization.Text("GIỮ [E]", "HOLD [E]"),
                    GameLocalization.Text("PHÁ TRẠM ĐIỆN", "SABOTAGE POWER"),
                    GameLocalization.Text("Trừ bước & phá Node B", "Regress stations & Node B"));
                SetSlide1Card(2, "Slide1_Shade_Deny", "STEP 03", GameLocalization.Text("CỬA TÂY", "WEST DOOR"),
                    GameLocalization.Text("CHẶN LỐI THOÁT", "DENY ESCAPE"),
                    GameLocalization.Text("Cạy cửa • Phục kích", "Pry doors • Ambush"));
                s1FooterText.text = GameLocalization.Text(
                    "Nghe còi báo lỗi minigame = định vị nhanh con mồi!",
                    "Minigame fault alarms reveal repairing Survivors!");
            }
            else
            {
                SetSlide1Card(0, "Slide1_Diorama_Repair", "STEP 01", GameLocalization.Text("[M] BẢN ĐỒ", "[M] MAP"),
                    GameLocalization.Text("SỬA 6 TRẠM", "REPAIR 6 STATIONS"),
                    GameLocalization.Text("Mở [M] tìm trạm vàng", "Open [M] for glowing nodes"));
                SetSlide1Card(1, "Slide1_Diorama_Reactor", "STEP 02", GameLocalization.Text("[E] GẠT", "[E] LEVER"),
                    GameLocalization.Text("GẠT LÒ PHẢN ỨNG", "ACTIVATE REACTOR"),
                    GameLocalization.Text("Xuống tầng sâu bấm [E]", "Deep deck • Pull lever"));
                SetSlide1Card(2, "Slide1_Diorama_Evac", "STEP 03", "08:00",
                    GameLocalization.Text("VỀ PHÒNG AN TOÀN", "EVACUATE SAFE ROOM"),
                    GameLocalization.Text("Cửa Tây Airlock", "West door of Airlock"));
                s1FooterText.text = GameLocalization.Text(
                    "08:00 sinh tồn  •  Sửa trạm = +thời gian  •  Gạt Lò = Meltdown!",
                    "08:00 survival  •  Repairs add time  •  Reactor starts Meltdown!");
            }

            // ---------- SLIDE 2: VALORANT-STYLE SPLIT ROLE CARD ----------
            if (isMonster)
            {
                Color c = SciFiUiTheme.AccentCrimson;
                ApplySlide2Hero(c, "Slide2_Portrait_Shade",
                    "THE SHADE",
                    GameLocalization.Text("KẺ SĂN BÓNG TỐI", "APEX STALKER"),
                    GameLocalization.Text("SÁT THƯƠNG", "LETHALITY"), "5 nhát", 1.00f,
                    GameLocalization.Text("ĐIỂM YẾU", "WEAKNESS"), GameLocalization.Text("Đèn [F]", "Beam [F]"), 0.85f);
                SetSlide2Strip(0, c, "[LMB / F]", GameLocalization.Text("Chém Bóng Tối", "Shadow Slash"),
                    GameLocalization.Text("20 sát thương / nhát", "20 DMG per slash"));
                SetSlide2Strip(1, c, "[RMB / SPACE]", GameLocalization.Text("Lướt Tốc Độ", "Shadow Dash"),
                    GameLocalization.Text("Áp sát nhanh qua hành lang", "Burst through corridors"));
                SetSlide2Strip(2, c, GameLocalization.Text("[E] GIỮ", "HOLD [E]"), GameLocalization.Text("Cạy Cửa & Phá Hoại", "Pry & Sabotage"),
                    GameLocalization.Text("Cạy cửa Node B (8s) / phá trạm", "Pry Node B (8s) / break power"));
            }
            else if (role == SurvivorRole.Engineer)
            {
                Color c = new Color(0.96f, 0.66f, 0.20f, 1f);
                ApplySlide2Hero(c, "Slide2_Portrait_Engineer",
                    GameLocalization.Text("KỸ SƯ (ENGINEER)", "ENGINEER"),
                    GameLocalization.Text("SỬA CHỮA TỐC ĐỘ", "REPAIR SPECIALIST"),
                    GameLocalization.Text("TỐC ĐỘ SỬA", "REPAIR SPEED"), GameLocalization.Text("3 bước", "3 steps"), 0.95f,
                    GameLocalization.Text("THỂ LỰC", "STAMINA"), "140", 1.00f);
                SetSlide2Strip(0, c, GameLocalization.Text("3 BƯỚC", "3 STEPS"), GameLocalization.Text("Sửa Nhanh Hơn", "Faster Repairs"),
                    GameLocalization.Text("3 bước thay vì 5 (-40%)", "3 steps instead of 5"));
                SetSlide2Strip(1, c, "140 STA", GameLocalization.Text("Chạy Bền Hơn", "Extended Sprint"),
                    GameLocalization.Text("Di chuyển linh hoạt tầng dưới", "Longer lower-deck runs"));
                SetSlide2Strip(2, c, GameLocalization.Text("HÀO QUANG", "AURA"), GameLocalization.Text("Trấn An Đồng Đội", "Sanity Aura"),
                    GameLocalization.Text("Đồng đội gần giảm tụt Sanity", "Allies drain Sanity slower"));
            }
            else if (role == SurvivorRole.DroneOperator)
            {
                Color c = SciFiUiTheme.AccentCyan;
                ApplySlide2Hero(c, "Slide2_Portrait_Drone",
                    GameLocalization.Text("ĐIỀU KHIỂN DRONE", "DRONE OPERATOR"),
                    GameLocalization.Text("TRINH SÁT & MỞ CỬA", "RECON & OVERRIDE"),
                    GameLocalization.Text("TRINH SÁT", "RECON"), GameLocalization.Text("Toàn tàu", "Full ship"), 1.00f,
                    GameLocalization.Text("ĐIỀU CỬA", "DOORS"), GameLocalization.Text("Từ xa 1.5s", "1.5s remote"), 0.90f);
                SetSlide2Strip(0, c, GameLocalization.Text("[E] AIRLOCK", "[E] AIRLOCK"), GameLocalization.Text("Lái Drone Trinh Sát", "Pilot Recon Drone"),
                    GameLocalization.Text("Bay soi bản đồ từ trạm Drone", "Scout ship from Drone Dock"));
                SetSlide2Strip(1, c, "[Q / LMB]", GameLocalization.Text("Tia UV Làm Chậm", "UV Flash Slow"),
                    GameLocalization.Text("Làm chậm Shade & hồi Sanity", "Slow Shade & aid allies"));
                SetSlide2Strip(2, c, GameLocalization.Text("[E] TỪ DRONE", "[E] REMOTE"), GameLocalization.Text("Mở Tạm Cửa 1.5s", "Door Override"),
                    GameLocalization.Text("Cứu đồng đội kẹt cửa Node B", "Temp-open Node B / Airlock"));
            }
            else // Logistics
            {
                Color c = new Color(0.26f, 0.88f, 0.60f, 1f);
                ApplySlide2Hero(c, "Slide2_Portrait_Logistics",
                    GameLocalization.Text("HẬU CẦN (EMP)", "LOGISTICS (EMP)"),
                    isSoloOffline
                        ? GameLocalization.Text("HỘ TỐNG • SOLO + DRONE", "ESCORT • SOLO + DRONE")
                        : GameLocalization.Text("HỘ TỐNG & CỨU THƯƠNG", "ESCORT & RESCUE"),
                    GameLocalization.Text("CHỐNG QUÁI", "DEFENSE"), "EMP 3s", 0.95f,
                    GameLocalization.Text("CỨU HỘ", "REVIVE"), "+25%", 0.90f);
                SetSlide2Strip(0, c, "[Q]", GameLocalization.Text("Xung EMP Choáng 3s", "EMP Shockwave"),
                    GameLocalization.Text("Tầm 4m • Hồi chiêu 15s", "4m stun • 15s cooldown"));
                SetSlide2Strip(1, c, GameLocalization.Text("[E] CỨU", "[E] REVIVE"), GameLocalization.Text("Cứu Dậy Nhanh +25%", "Faster Revive"),
                    GameLocalization.Text("Giữ [E] cạnh đồng đội gục", "Hold [E] on downed ally"));
                SetSlide2Strip(2, c, isSoloOffline ? "SOLO" : "[F]",
                    isSoloOffline ? GameLocalization.Text("Dùng Cả Drone", "Drone Access") : GameLocalization.Text("Soi Đèn Hộ Tống", "Escort Guard"),
                    isSoloOffline ? GameLocalization.Text("Lái thêm Drone tại Airlock", "Also pilot Drone at Airlock") : GameLocalization.Text("Đi cặp bảo vệ Kỹ Sư sửa máy", "Protect Engineer in dark"));
            }

            // ---------- SLIDE 3: SURVIVAL STRIPS + GEOMETRIC KEYBOARD ----------
            if (s3LeftTitle != null) s3LeftTitle.text = GameLocalization.Text("QUY TẮC SINH TỒN", "SURVIVAL RULES");
            if (s3StripTitles[0] != null) s3StripTitles[0].text = GameLocalization.Text("LÝ TRÍ (SANITY)", "SANITY");
            if (s3StripSubs[0] != null) s3StripSubs[0].text = GameLocalization.Text("Tối = tụt  •  Đèn / Đội = hồi", "Dark drains • Light heals");
            if (s3StripTitles[1] != null) s3StripTitles[1].text = GameLocalization.Text("ĐÈN PIN [F]", "FLASHLIGHT [F]");
            if (s3StripSubs[1] != null) s3StripSubs[1].text = GameLocalization.Text("Lộ diện & làm chậm Shade", "Exposes & slows Shade");
            if (s3StripTitles[2] != null) s3StripTitles[2].text = GameLocalization.Text("CHỊU 5 NHÁT → CỨU", "5 HITS → REVIVE");
            if (s3StripSubs[2] != null) s3StripSubs[2].text = GameLocalization.Text("Gục • Giữ [E] để cứu dậy", "Downed • Hold [E] to revive");

            if (s3RightTitle != null) s3RightTitle.text = GameLocalization.Text("PHÍM CỐT LÕI", "CORE KEYS");
            if (s3MoveHint != null) s3MoveHint.text = GameLocalization.Text("Di chuyển  •  Giữ Shift chạy nhanh", "Move  •  Hold Shift to sprint");
            if (s3ActionLabels[0] != null) s3ActionLabels[0].text = GameLocalization.Text("Đèn pin", "Flashlight");
            if (s3ActionLabels[1] != null) s3ActionLabels[1].text = GameLocalization.Text("Sửa / Cửa", "Use / Fix");
            if (s3ActionLabels[2] != null) s3ActionLabels[2].text = GameLocalization.Text("Kỹ năng", "Ability");
            if (s3ActionLabels[3] != null) s3ActionLabels[3].text = GameLocalization.Text("Bản đồ", "Map");
            if (s3FooterKeys != null) s3FooterKeys.text = GameLocalization.Text(
                "[G] Ping  •  [ENTER] Chat  •  [V] Voice  •  [H] Đủ phím",
                "[G] Ping  •  [ENTER] Chat  •  [V] Voice  •  [H] All Keys");

            // ---------- SLIDE 4: TACTICAL DIAGRAMS ----------
            if (s4LeftTitle != null) s4LeftTitle.text = GameLocalization.Text("MINIGAME SỬA TRẠM", "REPAIR MINIGAME");
            if (s4LeftSigns[0] != null) s4LeftSigns[0].text = GameLocalization.Text(
                "<color=#22C55E><b>✓</b></color> Tự lưu từng bước  •  <color=#38BDF8><b>[ESC]</b></color> thoát ngay",
                "<color=#22C55E><b>✓</b></color> Saves step-by-step  •  <color=#38BDF8><b>[ESC]</b></color> exit anytime");
            if (s4LeftSigns[1] != null) s4LeftSigns[1].text = GameLocalization.Text(
                "<color=#EF4444><b>!</b></color> Làm sai = Báo động cho The Shade",
                "<color=#EF4444><b>!</b></color> Fault = Loud alarm alerts The Shade");

            if (s4RightTitle != null) s4RightTitle.text = GameLocalization.Text("ĐIỀU PHỐI NODE B", "NODE B CONTROL");
            if (s4RightSigns[0] != null) s4RightSigns[0].text = GameLocalization.Text(
                "<color=#38BDF8><b>●</b></color> Khóa / mở tối đa 2 nhánh chặn quái",
                "<color=#38BDF8><b>●</b></color> Seal / open max 2 lanes vs Shade");
            if (s4RightSigns[1] != null) s4RightSigns[1].text = GameLocalization.Text(
                "<color=#22C55E><b>●</b></color> Drone mở tạm cửa từ xa trong <b>1.5s</b>",
                "<color=#22C55E><b>●</b></color> Drone temp-opens doors for <b>1.5s</b>");
        }

        private void SetSlide1Card(int idx, string artworkName, string stepLabel, string tagLabel, string title, string caption)
        {
            if (s1Dioramas[idx] != null)
            {
                Sprite sp = LoadSlideArtwork(artworkName);
                s1Dioramas[idx].sprite = sp;
                s1Dioramas[idx].enabled = sp != null;
            }
            if (s1StepBadges[idx] != null) s1StepBadges[idx].text = stepLabel;
            if (s1Tags[idx] != null) s1Tags[idx].text = tagLabel;
            if (s1Titles[idx] != null) s1Titles[idx].text = title;
            if (s1Captions[idx] != null) s1Captions[idx].text = caption;
        }

        private void ApplySlide2Hero(
            Color accent, string portraitName, string roleTitle, string roleSub,
            string stat0Label, string stat0Value, float stat0Fill,
            string stat1Label, string stat1Value, float stat1Fill)
        {
            currentRoleAccent = accent;
            if (s2HeroBorder != null) s2HeroBorder.color = new Color(accent.r, accent.g, accent.b, 0.45f);
            if (s2HeroTopStripe != null) s2HeroTopStripe.color = accent;
            if (s2PortraitImg != null)
            {
                Sprite sp = LoadSlideArtwork(portraitName);
                s2PortraitImg.sprite = sp;
                s2PortraitImg.enabled = sp != null;
            }
            if (s2RoleTitleText != null)
            {
                s2RoleTitleText.text = roleTitle;
                s2RoleTitleText.color = accent;
            }
            if (s2RoleSubText != null) s2RoleSubText.text = roleSub;

            SetStatBar(0, accent, stat0Label, stat0Value, stat0Fill);
            SetStatBar(1, accent, stat1Label, stat1Value, stat1Fill);
        }

        private void SetStatBar(int idx, Color accent, string label, string valText, float normFill)
        {
            if (s2StatLabels[idx] != null) s2StatLabels[idx].text = label;
            if (s2StatValues[idx] != null)
            {
                s2StatValues[idx].text = valText;
                s2StatValues[idx].color = accent;
            }
            if (s2StatFills[idx] != null)
            {
                s2StatFills[idx].color = accent;
                RectTransform rt = s2StatFills[idx].rectTransform;
                rt.anchorMax = new Vector2(Mathf.Clamp01(normFill), 1f);
            }
        }

        private void SetSlide2Strip(int idx, Color accent, string keyLabel, string title, string desc)
        {
            if (s2StripBorders[idx] != null) s2StripBorders[idx].color = new Color(accent.r, accent.g, accent.b, 0.34f);
            if (s2StripLeftBars[idx] != null) s2StripLeftBars[idx].color = accent;
            if (s2StripPillBgs[idx] != null) s2StripPillBgs[idx].color = new Color(accent.r * 0.22f, accent.g * 0.22f, accent.b * 0.22f, 1f);
            if (s2StripKeys[idx] != null)
            {
                s2StripKeys[idx].text = keyLabel;
                s2StripKeys[idx].color = accent;
            }
            if (s2StripTitles[idx] != null) s2StripTitles[idx].text = title;
            if (s2StripDescs[idx] != null) s2StripDescs[idx].text = desc;
        }

        private void RefreshToggleVisual()
        {
            if (dontShowBoxImg != null)
            {
                dontShowBoxImg.color = dontShowAgain ? SciFiUiTheme.HealthyBarColor : SciFiUiTheme.InputBg;
            }
            if (dontShowCheckText != null)
            {
                dontShowCheckText.text = dontShowAgain ? "✓" : string.Empty;
            }
        }

        private void ToggleDontShowPreference()
        {
            dontShowAgain = !dontShowAgain;
            SetDisabledByPreference(dontShowAgain);
            RefreshToggleVisual();
        }

        private void EnsureUiBuilt()
        {
            if (slideCanvas != null) return;

            GameObject canvasGo = new GameObject("MatchOnboardingSlideshowCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            slideCanvas = canvasGo.GetComponent<Canvas>();
            slideCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            slideCanvas.sortingOrder = 190;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            backdrop = CreateBackdrop(canvasGo.transform);
            cardRoot = CreatePanelCard("SlideshowCard", canvasGo.transform, 1020f, new Color(0.022f, 0.030f, 0.048f, 0.98f), SciFiUiTheme.BorderCyan);

            VerticalLayoutGroup vlg = cardRoot.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(28, 28, 18, 18);
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = cardRoot.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Top accent bar
            GameObject stripeGo = new GameObject("TopAccent", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            stripeGo.transform.SetParent(cardRoot.transform, false);
            topAccentStripe = stripeGo.GetComponent<Image>();
            topAccentStripe.color = SciFiUiTheme.AccentCyan;
            topAccentStripe.raycastTarget = false;
            stripeGo.GetComponent<LayoutElement>().preferredHeight = 3f;

            // Header row
            GameObject hdrRow = new GameObject("HeaderRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            hdrRow.transform.SetParent(cardRoot.transform, false);
            hdrRow.GetComponent<LayoutElement>().preferredHeight = 32f;
            HorizontalLayoutGroup hdrHlg = hdrRow.GetComponent<HorizontalLayoutGroup>();
            hdrHlg.spacing = 10f;
            hdrHlg.childAlignment = TextAnchor.MiddleLeft;
            hdrHlg.childControlWidth = true;
            hdrHlg.childControlHeight = true;
            hdrHlg.childForceExpandWidth = false;
            hdrHlg.childForceExpandHeight = false;

            headerBadgeText = CreateTmp(hdrRow.transform, "HeaderBadge", 12.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            LayoutElement badgeLe = headerBadgeText.gameObject.AddComponent<LayoutElement>();
            badgeLe.flexibleWidth = 1f;
            badgeLe.preferredHeight = 28f;

            GameObject counterPill = new GameObject("CounterPill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            counterPill.transform.SetParent(hdrRow.transform, false);
            LayoutElement cpLe = counterPill.GetComponent<LayoutElement>();
            cpLe.preferredWidth = 64f;
            cpLe.preferredHeight = 28f;
            Image cpImg = counterPill.GetComponent<Image>();
            cpImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
            cpImg.type = Image.Type.Sliced;
            cpImg.color = new Color(0.055f, 0.080f, 0.120f, 1f);
            AddHollowBorder(counterPill.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), SciFiUiTheme.BorderSubtle);

            slideCounterText = CreateTmp(counterPill.transform, "Counter", 13f, FontStyles.Bold, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);
            StretchFull(slideCounterText.rectTransform);

            skipBtn = CreateButton(hdrRow.transform, "SkipBtn", SciFiUiTheme.ButtonNeutral, SciFiUiTheme.BorderSubtle, 12.5f, out _, out skipBtnText);
            LayoutElement skipLe = skipBtn.gameObject.AddComponent<LayoutElement>();
            skipLe.preferredWidth = 130f;
            skipLe.preferredHeight = 30f;
            skipLe.flexibleWidth = 0f;
            skipBtn.onClick.AddListener(() => CloseSlideshow(restoreControl: true));

            // Title + hairline divider
            slideTitleText = CreateTmp(cardRoot.transform, "SlideTitle", 25f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);
            slideTitleText.gameObject.AddComponent<LayoutElement>().preferredHeight = 32f;

            GameObject divGo = new GameObject("TitleDivider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            divGo.transform.SetParent(cardRoot.transform, false);
            divGo.GetComponent<Image>().color = new Color(0.24f, 0.78f, 0.96f, 0.22f);
            divGo.GetComponent<Image>().raycastTarget = false;
            divGo.GetComponent<LayoutElement>().preferredHeight = 1f;

            // Slide Content Container (roomy for crisp visual dioramas & diagrams)
            GameObject contentHost = new GameObject("SlidesContainer", typeof(RectTransform), typeof(LayoutElement));
            contentHost.transform.SetParent(cardRoot.transform, false);
            LayoutElement chLe = contentHost.AddComponent<LayoutElement>();
            chLe.minHeight = 348f;
            chLe.preferredHeight = 348f;

            BuildSlide1(contentHost.transform);
            BuildSlide2(contentHost.transform);
            BuildSlide3(contentHost.transform);
            BuildSlide4(contentHost.transform);

            // Progress Dots Row
            GameObject dotsRow = new GameObject("DotsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            dotsRow.transform.SetParent(cardRoot.transform, false);
            dotsRow.GetComponent<LayoutElement>().preferredHeight = 14f;
            HorizontalLayoutGroup dHlg = dotsRow.GetComponent<HorizontalLayoutGroup>();
            dHlg.spacing = 8f;
            dHlg.childAlignment = TextAnchor.MiddleCenter;
            dHlg.childControlWidth = true;
            dHlg.childControlHeight = true;
            dHlg.childForceExpandWidth = false;
            dHlg.childForceExpandHeight = false;

            for (int i = 0; i < SlideCount; i++)
            {
                int idx = i;
                GameObject dGo = new GameObject($"Dot_{i}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
                dGo.transform.SetParent(dotsRow.transform, false);
                LayoutElement dLe = dGo.GetComponent<LayoutElement>();
                dLe.preferredWidth = 8f;
                dLe.preferredHeight = 8f;
                Image dImg = dGo.GetComponent<Image>();
                dImg.sprite = SciFiUiTheme.GetCapsuleSprite();
                dImg.type = Image.Type.Sliced;
                Button dBtn = dGo.GetComponent<Button>();
                dBtn.transition = Selectable.Transition.None;
                dBtn.onClick.AddListener(() => SetSlide(idx));
                dotButtons[i] = dBtn;
                dotImages[i] = dImg;
                dotLayouts[i] = dLe;
            }

            // Footer Row
            GameObject footerRow = new GameObject("FooterRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            footerRow.transform.SetParent(cardRoot.transform, false);
            footerRow.GetComponent<LayoutElement>().preferredHeight = 42f;
            HorizontalLayoutGroup fHlg = footerRow.GetComponent<HorizontalLayoutGroup>();
            fHlg.spacing = 12f;
            fHlg.childAlignment = TextAnchor.MiddleLeft;
            fHlg.childControlWidth = true;
            fHlg.childControlHeight = true;
            fHlg.childForceExpandWidth = false;
            fHlg.childForceExpandHeight = false;

            GameObject chkGroup = new GameObject("DontShowGroup", typeof(RectTransform), typeof(Image), typeof(Button), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            chkGroup.transform.SetParent(footerRow.transform, false);
            LayoutElement cgLe = chkGroup.GetComponent<LayoutElement>();
            cgLe.flexibleWidth = 1f;
            cgLe.preferredHeight = 32f;
            Image cgHit = chkGroup.GetComponent<Image>();
            cgHit.color = new Color(0f, 0f, 0f, 0f);
            cgHit.raycastTarget = true;
            Button chkGroupBtn = chkGroup.GetComponent<Button>();
            chkGroupBtn.transition = Selectable.Transition.None;
            chkGroupBtn.onClick.AddListener(ToggleDontShowPreference);
            HorizontalLayoutGroup cgHlg = chkGroup.GetComponent<HorizontalLayoutGroup>();
            cgHlg.spacing = 10f;
            cgHlg.childAlignment = TextAnchor.MiddleLeft;
            cgHlg.childControlWidth = true;
            cgHlg.childControlHeight = true;
            cgHlg.childForceExpandWidth = false;
            cgHlg.childForceExpandHeight = false;

            dontShowToggleBtn = CreateButton(chkGroup.transform, "DontShowToggle", SciFiUiTheme.InputBg, SciFiUiTheme.BorderCyan, 14f, out dontShowBoxImg, out dontShowCheckText);
            LayoutElement chkLe = dontShowToggleBtn.gameObject.AddComponent<LayoutElement>();
            chkLe.minWidth = 22f;
            chkLe.preferredWidth = 22f;
            chkLe.flexibleWidth = 0f;
            chkLe.minHeight = 22f;
            chkLe.preferredHeight = 22f;
            chkLe.flexibleHeight = 0f;
            dontShowToggleBtn.onClick.AddListener(ToggleDontShowPreference);

            dontShowLabelText = CreateTmp(chkGroup.transform, "DontShowLabel", 13.5f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            LayoutElement lblLe = dontShowLabelText.gameObject.AddComponent<LayoutElement>();
            lblLe.flexibleWidth = 1f;
            lblLe.preferredHeight = 24f;

            prevBtn = CreateButton(footerRow.transform, "PrevBtn", SciFiUiTheme.ButtonNeutral, SciFiUiTheme.BorderSubtle, 14f, out _, out prevBtnText);
            LayoutElement prevLe = prevBtn.gameObject.AddComponent<LayoutElement>();
            prevLe.preferredWidth = 138f;
            prevLe.preferredHeight = 40f;
            prevLe.flexibleWidth = 0f;
            prevBtnCanvasGroup = prevBtn.gameObject.AddComponent<CanvasGroup>();
            prevBtn.onClick.AddListener(() => SetSlide(currentSlideIndex - 1));

            nextBtn = CreateButton(footerRow.transform, "NextBtn", SciFiUiTheme.ButtonTeal, SciFiUiTheme.BorderCyan, 14.5f, out _, out nextBtnText);
            LayoutElement nextLe = nextBtn.gameObject.AddComponent<LayoutElement>();
            nextLe.preferredWidth = 198f;
            nextLe.preferredHeight = 40f;
            nextLe.flexibleWidth = 0f;
            nextBtn.onClick.AddListener(() =>
            {
                if (currentSlideIndex < SlideCount - 1) SetSlide(currentSlideIndex + 1);
                else CloseSlideshow(restoreControl: true);
            });

            backdrop.SetActive(false);
            cardRoot.SetActive(false);
        }

        // ==================== SLIDE 1: 3 MINI-DIORAMAS ====================

        private void BuildSlide1(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide1_Mission", parent);
            slidePanels[0] = slide;

            VerticalLayoutGroup vlg = slide.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            GameObject row = new GameObject("PhasesRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(slide.transform, false);
            row.GetComponent<LayoutElement>().flexibleHeight = 1f;
            HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            Color[] cardAccents = { SciFiUiTheme.AccentAmber, SciFiUiTheme.AccentCyan, SciFiUiTheme.HealthyBarColor };
            for (int i = 0; i < 3; i++)
            {
                Color accent = cardAccents[i];
                GameObject card = CreateSubBox($"PhaseCard_{i}", row.transform, 10f,
                    new Color(0.036f, 0.048f, 0.072f, 1f),
                    new Color(accent.r, accent.g, accent.b, 0.48f),
                    new RectOffset(12, 12, 12, 12));
                AddTopAccentBar(card.transform, accent, 3f);

                LayoutElement cardLe = card.AddComponent<LayoutElement>();
                cardLe.preferredWidth = 0f;
                cardLe.flexibleWidth = 1f;

                // Top meta row: STEP badge + action tag
                GameObject metaRow = new GameObject("MetaRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                metaRow.transform.SetParent(card.transform, false);
                metaRow.GetComponent<LayoutElement>().preferredHeight = 22f;
                HorizontalLayoutGroup mHlg = metaRow.GetComponent<HorizontalLayoutGroup>();
                mHlg.spacing = 6f;
                mHlg.childAlignment = TextAnchor.MiddleLeft;
                mHlg.childControlWidth = true;
                mHlg.childControlHeight = true;
                mHlg.childForceExpandWidth = false;
                mHlg.childForceExpandHeight = false;

                s1StepBadges[i] = CreateTmp(metaRow.transform, "StepBadge", 11.5f, FontStyles.Bold, accent, TextAlignmentOptions.MidlineLeft);
                s1StepBadges[i].gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                GameObject tagPill = new GameObject("ActionTag", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                tagPill.transform.SetParent(metaRow.transform, false);
                LayoutElement tLe = tagPill.GetComponent<LayoutElement>();
                tLe.preferredWidth = 86f;
                tLe.preferredHeight = 22f;
                Image tagImg = tagPill.GetComponent<Image>();
                tagImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
                tagImg.type = Image.Type.Sliced;
                tagImg.color = new Color(accent.r * 0.22f, accent.g * 0.22f, accent.b * 0.22f, 1f);
                AddHollowBorder(tagPill.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), new Color(accent.r, accent.g, accent.b, 0.55f));
                s1Tags[i] = CreateTmp(tagPill.transform, "TagText", 10.5f, FontStyles.Bold, accent, TextAlignmentOptions.Center);
                StretchFull(s1Tags[i].rectTransform);

                // Recessed pixel-art diorama frame
                GameObject frame = new GameObject("DioramaFrame", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                frame.transform.SetParent(card.transform, false);
                LayoutElement fLe = frame.AddComponent<LayoutElement>();
                fLe.preferredHeight = 148f;
                Image fImg = frame.GetComponent<Image>();
                fImg.color = new Color(0.015f, 0.022f, 0.036f, 1f);
                AddHollowBorder(frame.transform, SciFiUiTheme.GetChamferedBorderSprite(), new Color(accent.r, accent.g, accent.b, 0.30f));

                GameObject artGo = new GameObject("Artwork", typeof(RectTransform), typeof(Image));
                artGo.transform.SetParent(frame.transform, false);
                RectTransform artRt = artGo.GetComponent<RectTransform>();
                artRt.anchorMin = Vector2.zero;
                artRt.anchorMax = Vector2.one;
                artRt.offsetMin = new Vector2(4f, 4f);
                artRt.offsetMax = new Vector2(-4f, -4f);
                s1Dioramas[i] = artGo.GetComponent<Image>();
                s1Dioramas[i].preserveAspect = true;
                s1Dioramas[i].raycastTarget = false;

                s1Titles[i] = CreateTmp(card.transform, "Title", 16f, FontStyles.Bold, accent, TextAlignmentOptions.Center);
                s1Titles[i].gameObject.AddComponent<LayoutElement>().preferredHeight = 26f;

                s1Captions[i] = CreateTmp(card.transform, "Caption", 12.5f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Top);
                s1Captions[i].gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;

                if (i < 2)
                {
                    TextMeshProUGUI arrow = CreateTmp(row.transform, $"Arrow_{i}", 22f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
                    arrow.text = "→";
                    LayoutElement aLe = arrow.gameObject.AddComponent<LayoutElement>();
                    aLe.preferredWidth = 20f;
                    aLe.flexibleWidth = 0f;
                }
            }

            GameObject footBox = CreateSubBox("FooterTip", slide.transform, 0f,
                new Color(0.032f, 0.044f, 0.068f, 1f),
                SciFiUiTheme.BorderSubtle,
                new RectOffset(18, 16, 8, 8));
            AddLeftAccentBar(footBox.transform, SciFiUiTheme.AccentCyan, 4f);
            LayoutElement footLe = footBox.AddComponent<LayoutElement>();
            footLe.minHeight = 38f;
            footLe.preferredHeight = 38f;
            s1FooterText = CreateTmp(footBox.transform, "TipTxt", 13.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
        }

        // ==================== SLIDE 2: VALORANT-STYLE SPLIT ROLE CARD ====================

        private void BuildSlide2(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide2_Role", parent);
            slidePanels[1] = slide;

            HorizontalLayoutGroup hlg = slide.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Left Hero Portrait + 2 Stat Bars
            GameObject heroCard = CreateSubBox("RoleHeroCard", slide.transform, 10f,
                new Color(0.034f, 0.046f, 0.072f, 1f),
                SciFiUiTheme.BorderCyan,
                new RectOffset(18, 18, 18, 16),
                out s2HeroBorder);
            s2HeroTopStripe = AddTopAccentBar(heroCard.transform, SciFiUiTheme.AccentCyan, 3f);
            LayoutElement hcLe = heroCard.AddComponent<LayoutElement>();
            hcLe.preferredWidth = 310f;
            hcLe.flexibleWidth = 0f;

            // Portrait frame
            GameObject pHost = new GameObject("PortraitHost", typeof(RectTransform), typeof(LayoutElement));
            pHost.transform.SetParent(heroCard.transform, false);
            pHost.GetComponent<LayoutElement>().preferredHeight = 128f;
            GameObject pFrame = new GameObject("PortraitFrame", typeof(RectTransform), typeof(Image));
            pFrame.transform.SetParent(pHost.transform, false);
            RectTransform pfRt = pFrame.GetComponent<RectTransform>();
            pfRt.anchorMin = new Vector2(0.5f, 0.5f);
            pfRt.anchorMax = new Vector2(0.5f, 0.5f);
            pfRt.sizeDelta = new Vector2(124f, 124f);
            pFrame.GetComponent<Image>().color = new Color(0.015f, 0.022f, 0.036f, 1f);
            AddHollowBorder(pFrame.transform, SciFiUiTheme.GetChamferedBorderSprite(), SciFiUiTheme.BorderSubtle);

            GameObject pArt = new GameObject("PortraitArt", typeof(RectTransform), typeof(Image));
            pArt.transform.SetParent(pFrame.transform, false);
            RectTransform paRt = pArt.GetComponent<RectTransform>();
            paRt.anchorMin = Vector2.zero;
            paRt.anchorMax = Vector2.one;
            paRt.offsetMin = new Vector2(4f, 4f);
            paRt.offsetMax = new Vector2(-4f, -4f);
            s2PortraitImg = pArt.GetComponent<Image>();
            s2PortraitImg.preserveAspect = true;
            s2PortraitImg.raycastTarget = false;

            s2RoleTitleText = CreateTmp(heroCard.transform, "RoleTitle", 17.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
            s2RoleTitleText.gameObject.AddComponent<LayoutElement>().preferredHeight = 26f;

            s2RoleSubText = CreateTmp(heroCard.transform, "RoleSub", 12f, FontStyles.Bold, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);
            s2RoleSubText.gameObject.AddComponent<LayoutElement>().preferredHeight = 18f;

            // Hairline divider above stats
            GameObject div = new GameObject("StatDiv", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            div.transform.SetParent(heroCard.transform, false);
            div.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.08f);
            div.GetComponent<LayoutElement>().preferredHeight = 1f;

            // 2 Stat Bars
            for (int i = 0; i < 2; i++)
            {
                GameObject statBlock = new GameObject($"Stat_{i}", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                statBlock.transform.SetParent(heroCard.transform, false);
                statBlock.GetComponent<LayoutElement>().preferredHeight = 36f;
                VerticalLayoutGroup sbVlg = statBlock.GetComponent<VerticalLayoutGroup>();
                sbVlg.spacing = 4f;
                sbVlg.childControlWidth = true;
                sbVlg.childControlHeight = true;
                sbVlg.childForceExpandHeight = false;

                GameObject labelRow = new GameObject("LabelRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                labelRow.transform.SetParent(statBlock.transform, false);
                labelRow.GetComponent<LayoutElement>().preferredHeight = 18f;
                HorizontalLayoutGroup lrHlg = labelRow.GetComponent<HorizontalLayoutGroup>();
                lrHlg.childControlWidth = true;
                lrHlg.childControlHeight = true;
                lrHlg.childForceExpandWidth = false;

                s2StatLabels[i] = CreateTmp(labelRow.transform, "Lbl", 11.5f, FontStyles.Bold, SciFiUiTheme.TextMuted, TextAlignmentOptions.MidlineLeft);
                s2StatLabels[i].gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                s2StatValues[i] = CreateTmp(labelRow.transform, "Val", 12f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.MidlineRight);
                s2StatValues[i].gameObject.AddComponent<LayoutElement>().preferredWidth = 96f;

                GameObject track = new GameObject("Track", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                track.transform.SetParent(statBlock.transform, false);
                track.GetComponent<LayoutElement>().preferredHeight = 8f;
                Image tImg = track.GetComponent<Image>();
                tImg.sprite = SciFiUiTheme.GetCapsuleSprite();
                tImg.type = Image.Type.Sliced;
                tImg.color = new Color(0.08f, 0.11f, 0.16f, 1f);

                GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                fill.transform.SetParent(track.transform, false);
                RectTransform fRt = fill.GetComponent<RectTransform>();
                fRt.anchorMin = new Vector2(0f, 0f);
                fRt.anchorMax = new Vector2(0.8f, 1f);
                fRt.offsetMin = Vector2.zero;
                fRt.offsetMax = Vector2.zero;
                s2StatFills[i] = fill.GetComponent<Image>();
                s2StatFills[i].sprite = SciFiUiTheme.GetCapsuleSprite();
                s2StatFills[i].type = Image.Type.Sliced;
                s2StatFills[i].color = SciFiUiTheme.AccentCyan;
            }

            // Right Column: 3 Sleek Horizontal Ability Strips
            GameObject rightCol = new GameObject("AbilitiesCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            rightCol.transform.SetParent(slide.transform, false);
            rightCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
            VerticalLayoutGroup rcVlg = rightCol.GetComponent<VerticalLayoutGroup>();
            rcVlg.spacing = 12f;
            rcVlg.childControlWidth = true;
            rcVlg.childControlHeight = true;
            rcVlg.childForceExpandWidth = true;
            rcVlg.childForceExpandHeight = true;

            for (int i = 0; i < 3; i++)
            {
                GameObject strip = new GameObject($"AbilityStrip_{i}", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup));
                strip.transform.SetParent(rightCol.transform, false);
                Image stBg = strip.GetComponent<Image>();
                stBg.sprite = SciFiUiTheme.GetChamferedPanelSprite();
                stBg.type = Image.Type.Sliced;
                stBg.color = new Color(0.036f, 0.048f, 0.072f, 1f);
                s2StripBorders[i] = AddHollowBorder(strip.transform, SciFiUiTheme.GetChamferedBorderSprite(), SciFiUiTheme.BorderSubtle);
                s2StripLeftBars[i] = AddLeftAccentBar(strip.transform, SciFiUiTheme.AccentCyan, 4f);

                HorizontalLayoutGroup sHlg = strip.GetComponent<HorizontalLayoutGroup>();
                sHlg.padding = new RectOffset(18, 16, 12, 12);
                sHlg.spacing = 16f;
                sHlg.childAlignment = TextAnchor.MiddleLeft;
                sHlg.childControlWidth = true;
                sHlg.childControlHeight = true;
                sHlg.childForceExpandWidth = false;
                sHlg.childForceExpandHeight = false;

                GameObject pill = new GameObject("KeyPill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                pill.transform.SetParent(strip.transform, false);
                LayoutElement pLe = pill.GetComponent<LayoutElement>();
                pLe.preferredWidth = 128f;
                pLe.preferredHeight = 38f;
                s2StripPillBgs[i] = pill.GetComponent<Image>();
                s2StripPillBgs[i].sprite = SciFiUiTheme.GetBeveledPillSprite();
                s2StripPillBgs[i].type = Image.Type.Sliced;

                s2StripKeys[i] = CreateTmp(pill.transform, "Key", 12.5f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
                StretchFull(s2StripKeys[i].rectTransform);

                GameObject txtCol = new GameObject("TxtCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                txtCol.transform.SetParent(strip.transform, false);
                txtCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
                VerticalLayoutGroup tcVlg = txtCol.GetComponent<VerticalLayoutGroup>();
                tcVlg.spacing = 4f;
                tcVlg.childControlWidth = true;
                tcVlg.childControlHeight = true;
                tcVlg.childForceExpandHeight = false;

                s2StripTitles[i] = CreateTmp(txtCol.transform, "Title", 16.5f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
                s2StripDescs[i] = CreateTmp(txtCol.transform, "Desc", 13.5f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            }
        }

        // ==================== SLIDE 3: SURVIVAL STRIPS + GEOMETRIC KEYBOARD ====================

        private void BuildSlide3(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide3_SurvivalControls", parent);
            slidePanels[2] = slide;

            HorizontalLayoutGroup hlg = slide.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Left Card: 3 Survival Visual Strips
            GameObject leftCard = CreateSubBox("SurvivalCard", slide.transform, 10f,
                new Color(0.036f, 0.048f, 0.072f, 1f),
                new Color(SciFiUiTheme.AccentAmber.r, SciFiUiTheme.AccentAmber.g, SciFiUiTheme.AccentAmber.b, 0.42f),
                new RectOffset(16, 16, 14, 14));
            AddTopAccentBar(leftCard.transform, SciFiUiTheme.AccentAmber, 3f);
            leftCard.AddComponent<LayoutElement>().flexibleWidth = 1.08f;

            s3LeftTitle = CreateTmp(leftCard.transform, "Title", 15.5f, FontStyles.Bold, SciFiUiTheme.AccentAmber, TextAlignmentOptions.MidlineLeft);
            s3LeftTitle.gameObject.AddComponent<LayoutElement>().preferredHeight = 24f;

            string[] stripArts = { "Slide3_Strip_Sanity", "Slide3_Strip_Flashlight", "Slide3_Strip_Revive" };
            for (int i = 0; i < 3; i++)
            {
                GameObject row = new GameObject($"StripRow_{i}", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                row.transform.SetParent(leftCard.transform, false);
                row.GetComponent<LayoutElement>().flexibleHeight = 1f;
                Image rBg = row.GetComponent<Image>();
                rBg.sprite = SciFiUiTheme.GetChamferedPanelSprite();
                rBg.type = Image.Type.Sliced;
                rBg.color = new Color(0.020f, 0.028f, 0.044f, 1f);
                AddHollowBorder(row.transform, SciFiUiTheme.GetChamferedBorderSprite(), SciFiUiTheme.BorderSubtle);

                HorizontalLayoutGroup rHlg = row.GetComponent<HorizontalLayoutGroup>();
                rHlg.padding = new RectOffset(10, 12, 8, 8);
                rHlg.spacing = 12f;
                rHlg.childAlignment = TextAnchor.MiddleLeft;
                rHlg.childControlWidth = true;
                rHlg.childControlHeight = true;
                rHlg.childForceExpandWidth = false;
                rHlg.childForceExpandHeight = false;

                GameObject artGo = new GameObject("StripArt", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                artGo.transform.SetParent(row.transform, false);
                LayoutElement aLe = artGo.GetComponent<LayoutElement>();
                aLe.preferredWidth = 148f;
                aLe.preferredHeight = 54f;
                Image artImg = artGo.GetComponent<Image>();
                artImg.sprite = LoadSlideArtwork(stripArts[i]);
                artImg.preserveAspect = true;
                artImg.raycastTarget = false;

                GameObject txtCol = new GameObject("TxtCol", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                txtCol.transform.SetParent(row.transform, false);
                txtCol.GetComponent<LayoutElement>().flexibleWidth = 1f;
                VerticalLayoutGroup tVlg = txtCol.GetComponent<VerticalLayoutGroup>();
                tVlg.spacing = 3f;
                tVlg.childControlWidth = true;
                tVlg.childControlHeight = true;
                tVlg.childForceExpandHeight = false;

                s3StripTitles[i] = CreateTmp(txtCol.transform, "Headline", 14.5f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
                s3StripSubs[i] = CreateTmp(txtCol.transform, "Sub", 12.5f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            }

            // Right Card: Geometric Keyboard Layout
            GameObject rightCard = CreateSubBox("ControlsCard", slide.transform, 10f,
                new Color(0.036f, 0.048f, 0.072f, 1f),
                new Color(SciFiUiTheme.AccentCyan.r, SciFiUiTheme.AccentCyan.g, SciFiUiTheme.AccentCyan.b, 0.42f),
                new RectOffset(16, 16, 14, 14));
            AddTopAccentBar(rightCard.transform, SciFiUiTheme.AccentCyan, 3f);
            rightCard.AddComponent<LayoutElement>().flexibleWidth = 0.92f;

            s3RightTitle = CreateTmp(rightCard.transform, "Title", 15.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
            s3RightTitle.gameObject.AddComponent<LayoutElement>().preferredHeight = 24f;

            // WASD Inverted-T + SHIFT cluster
            GameObject kbCluster = new GameObject("WasdCluster", typeof(RectTransform), typeof(LayoutElement));
            kbCluster.transform.SetParent(rightCard.transform, false);
            kbCluster.GetComponent<LayoutElement>().preferredHeight = 118f;

            CreateGeoKeycap(kbCluster.transform, "W", new Vector2(0f, 38f), new Vector2(44f, 36f), SciFiUiTheme.AccentCyan);
            CreateGeoKeycap(kbCluster.transform, "A", new Vector2(-48f, -2f), new Vector2(44f, 36f), SciFiUiTheme.AccentCyan);
            CreateGeoKeycap(kbCluster.transform, "S", new Vector2(0f, -2f), new Vector2(44f, 36f), SciFiUiTheme.AccentCyan);
            CreateGeoKeycap(kbCluster.transform, "D", new Vector2(48f, -2f), new Vector2(44f, 36f), SciFiUiTheme.AccentCyan);
            CreateGeoKeycap(kbCluster.transform, "SHIFT", new Vector2(0f, -40f), new Vector2(140f, 30f), SciFiUiTheme.AccentAmber);

            s3MoveHint = CreateTmp(rightCard.transform, "MoveHint", 12f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);
            s3MoveHint.gameObject.AddComponent<LayoutElement>().preferredHeight = 18f;

            // 2x2 Grid of Core Action Tiles (F, E, Q, M)
            string[] keys = { "F", "E", "Q", "M" };
            Color[] keyCols = { SciFiUiTheme.AccentCyan, SciFiUiTheme.HealthyBarColor, SciFiUiTheme.AccentAmber, SciFiUiTheme.AccentCyan };
            for (int r = 0; r < 2; r++)
            {
                GameObject tileRow = new GameObject($"ActionRow_{r}", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                tileRow.transform.SetParent(rightCard.transform, false);
                tileRow.GetComponent<LayoutElement>().preferredHeight = 44f;
                HorizontalLayoutGroup trHlg = tileRow.GetComponent<HorizontalLayoutGroup>();
                trHlg.spacing = 10f;
                trHlg.childControlWidth = true;
                trHlg.childControlHeight = true;
                trHlg.childForceExpandWidth = true;

                for (int c = 0; c < 2; c++)
                {
                    int idx = r * 2 + c;
                    GameObject tile = new GameObject($"Tile_{keys[idx]}", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup));
                    tile.transform.SetParent(tileRow.transform, false);
                    Image tBg = tile.GetComponent<Image>();
                    tBg.sprite = SciFiUiTheme.GetChamferedPanelSprite();
                    tBg.type = Image.Type.Sliced;
                    tBg.color = new Color(0.020f, 0.028f, 0.044f, 1f);
                    AddHollowBorder(tile.transform, SciFiUiTheme.GetChamferedBorderSprite(), SciFiUiTheme.BorderSubtle);

                    HorizontalLayoutGroup tHlg = tile.GetComponent<HorizontalLayoutGroup>();
                    tHlg.padding = new RectOffset(8, 8, 6, 6);
                    tHlg.spacing = 8f;
                    tHlg.childAlignment = TextAnchor.MiddleLeft;
                    tHlg.childControlWidth = true;
                    tHlg.childControlHeight = true;
                    tHlg.childForceExpandWidth = false;

                    GameObject kBox = new GameObject($"Key_{keys[idx]}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                    kBox.transform.SetParent(tile.transform, false);
                    LayoutElement kbLe = kBox.GetComponent<LayoutElement>();
                    kbLe.preferredWidth = 34f;
                    kbLe.preferredHeight = 30f;
                    Image kbImg = kBox.GetComponent<Image>();
                    kbImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
                    kbImg.type = Image.Type.Sliced;
                    kbImg.color = new Color(keyCols[idx].r * 0.25f, keyCols[idx].g * 0.25f, keyCols[idx].b * 0.25f, 1f);
                    AddHollowBorder(kBox.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), keyCols[idx]);
                    TextMeshProUGUI kt = CreateTmp(kBox.transform, "K", 13.5f, FontStyles.Bold, keyCols[idx], TextAlignmentOptions.Center);
                    StretchFull(kt.rectTransform);
                    kt.text = keys[idx];

                    s3ActionLabels[idx] = CreateTmp(tile.transform, "Lbl", 13f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
                    s3ActionLabels[idx].gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                }
            }

            s3FooterKeys = CreateTmp(rightCard.transform, "FooterKeys", 11.5f, FontStyles.Normal, SciFiUiTheme.TextMuted, TextAlignmentOptions.Center);
            s3FooterKeys.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
        }

        // ==================== SLIDE 4: 2 TACTICAL DIAGRAMS ====================

        private void BuildSlide4(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide4_StationsNodeB", parent);
            slidePanels[3] = slide;

            HorizontalLayoutGroup hlg = slide.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;

            s4LeftTitle = BuildDiagramCard(slide.transform, "StationCard", "Slide4_Diagram_Minigame",
                SciFiUiTheme.HealthyBarColor, s4LeftSigns);
            s4RightTitle = BuildDiagramCard(slide.transform, "NodeBCard", "Slide4_Diagram_NodeB",
                SciFiUiTheme.AccentCyan, s4RightSigns);
        }

        private TextMeshProUGUI BuildDiagramCard(Transform parent, string name, string artName, Color accent, TextMeshProUGUI[] outSigns)
        {
            GameObject card = CreateSubBox(name, parent, 12f,
                new Color(0.036f, 0.048f, 0.072f, 1f),
                new Color(accent.r, accent.g, accent.b, 0.44f),
                new RectOffset(16, 16, 14, 14));
            AddTopAccentBar(card.transform, accent, 3f);
            LayoutElement cLe = card.AddComponent<LayoutElement>();
            cLe.preferredWidth = 0f;
            cLe.flexibleWidth = 1f;

            TextMeshProUGUI title = CreateTmp(card.transform, "Title", 16f, FontStyles.Bold, accent, TextAlignmentOptions.Center);
            title.gameObject.AddComponent<LayoutElement>().preferredHeight = 26f;

            GameObject frame = new GameObject("DiagramFrame", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            frame.transform.SetParent(card.transform, false);
            frame.GetComponent<LayoutElement>().preferredHeight = 156f;
            frame.GetComponent<Image>().color = new Color(0.015f, 0.022f, 0.036f, 1f);
            AddHollowBorder(frame.transform, SciFiUiTheme.GetChamferedBorderSprite(), new Color(accent.r, accent.g, accent.b, 0.30f));

            GameObject artGo = new GameObject("DiagramArt", typeof(RectTransform), typeof(Image));
            artGo.transform.SetParent(frame.transform, false);
            RectTransform aRt = artGo.GetComponent<RectTransform>();
            aRt.anchorMin = Vector2.zero;
            aRt.anchorMax = Vector2.one;
            aRt.offsetMin = new Vector2(6f, 6f);
            aRt.offsetMax = new Vector2(-6f, -6f);
            Image artImg = artGo.GetComponent<Image>();
            artImg.sprite = LoadSlideArtwork(artName);
            artImg.preserveAspect = true;
            artImg.raycastTarget = false;

            for (int i = 0; i < 2; i++)
            {
                GameObject sign = new GameObject($"Sign_{i}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                sign.transform.SetParent(card.transform, false);
                sign.GetComponent<LayoutElement>().preferredHeight = 40f;
                Image sImg = sign.GetComponent<Image>();
                sImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
                sImg.type = Image.Type.Sliced;
                sImg.color = new Color(0.020f, 0.028f, 0.044f, 1f);
                AddHollowBorder(sign.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), SciFiUiTheme.BorderSubtle);

                outSigns[i] = CreateTmp(sign.transform, "Txt", 13.5f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);
                StretchFull(outSigns[i].rectTransform);
                outSigns[i].rectTransform.offsetMin = new Vector2(10f, 2f);
                outSigns[i].rectTransform.offsetMax = new Vector2(-10f, -2f);
            }

            return title;
        }

        private static void CreateGeoKeycap(Transform parent, string label, Vector2 pos, Vector2 size, Color accent)
        {
            GameObject go = new GameObject($"GeoKey_{label}", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            Image img = go.GetComponent<Image>();
            img.sprite = SciFiUiTheme.GetBeveledPillSprite();
            img.type = Image.Type.Sliced;
            img.color = new Color(accent.r * 0.16f, accent.g * 0.16f, accent.b * 0.16f, 1f);
            AddHollowBorder(go.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), new Color(accent.r, accent.g, accent.b, 0.72f));

            TextMeshProUGUI txt = CreateTmp(go.transform, "Lbl", 13f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);
            StretchFull(txt.rectTransform);
            txt.text = label;
        }

        private static Sprite LoadSlideArtwork(string fileName)
        {
            Sprite sp = Resources.Load<Sprite>($"UI/Tutorial/Slides/{fileName}");
            if (sp != null) return sp;
#if UNITY_EDITOR
            sp = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>($"Assets/_Project/Resources/UI/Tutorial/Slides/{fileName}.png");
            if (sp != null) return sp;
#endif
            return null;
        }

        private static Image AddHollowBorder(Transform parent, Sprite borderSprite, Color color)
        {
            GameObject bGo = new GameObject("Border", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            bGo.transform.SetParent(parent, false);
            bGo.GetComponent<LayoutElement>().ignoreLayout = true;
            StretchFull(bGo.GetComponent<RectTransform>());
            Image img = bGo.GetComponent<Image>();
            img.sprite = borderSprite;
            img.type = Image.Type.Sliced;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static Image AddTopAccentBar(Transform parent, Color color, float height = 3f)
        {
            GameObject go = new GameObject("TopAccentBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(-16f, height);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static Image AddLeftAccentBar(Transform parent, Color color, float width = 4f)
        {
            GameObject go = new GameObject("LeftAccentBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(width, -12f);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static GameObject CreateSlideContainer(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            StretchFull(go.GetComponent<RectTransform>());
            return go;
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static GameObject CreateBackdrop(Transform parent)
        {
            GameObject go = new GameObject("SlideshowBackdrop", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            StretchFull(go.GetComponent<RectTransform>());
            Image img = go.GetComponent<Image>();
            img.color = new Color(0.01f, 0.015f, 0.03f, 0.82f);
            img.raycastTarget = true;
            return go;
        }

        private static GameObject CreatePanelCard(string name, Transform parent, float width, Color bgCol, Color borderCol)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(width, 100f);

            Image img = go.GetComponent<Image>();
            img.sprite = SciFiUiTheme.GetChamferedPanelSprite();
            img.type = Image.Type.Sliced;
            img.color = bgCol;

            AddHollowBorder(go.transform, SciFiUiTheme.GetChamferedBorderSprite(), borderCol);
            return go;
        }

        private static GameObject CreateSubBox(string name, Transform parent, float spacing, Color bgColor, Color borderColor, RectOffset padding)
        {
            return CreateSubBox(name, parent, spacing, bgColor, borderColor, padding, out _);
        }

        private static GameObject CreateSubBox(string name, Transform parent, float spacing, Color bgColor, Color borderColor, RectOffset padding, out Image borderImage)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            go.transform.SetParent(parent, false);

            Image img = go.GetComponent<Image>();
            img.sprite = SciFiUiTheme.GetChamferedPanelSprite();
            img.type = Image.Type.Sliced;
            img.color = bgColor;

            borderImage = AddHollowBorder(go.transform, SciFiUiTheme.GetChamferedBorderSprite(), borderColor);

            VerticalLayoutGroup vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.padding = padding;
            vlg.spacing = spacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            return go;
        }

        private static TextMeshProUGUI CreateTmp(Transform parent, string name, float size, FontStyles style, Color color, TextAlignmentOptions align)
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

        private static Button CreateButton(Transform parent, string name, Color bgColor, Color borderColor, float fontSize, out Image bgImage, out TextMeshProUGUI label)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);

            bgImage = go.GetComponent<Image>();
            bgImage.sprite = SciFiUiTheme.GetBeveledPillSprite();
            bgImage.type = Image.Type.Sliced;
            bgImage.color = bgColor;

            AddHollowBorder(go.transform, SciFiUiTheme.GetBeveledPillBorderSprite(), borderColor);

            Button btn = go.GetComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.16f, 1.16f, 1.16f, 1f);
            cb.pressedColor = new Color(0.84f, 0.84f, 0.84f, 1f);
            cb.disabledColor = new Color(1f, 1f, 1f, 1f);
            btn.colors = cb;

            GameObject txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(go.transform, false);
            StretchFull(txtGo.GetComponent<RectTransform>());
            txtGo.GetComponent<RectTransform>().offsetMin = new Vector2(4f, 1f);
            txtGo.GetComponent<RectTransform>().offsetMax = new Vector2(-4f, -1f);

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
