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
    /// Visual interactive slideshow modal automatically presented when a player enters gameplay.
    /// Tailors Slide 2 directly to the local player's assigned role (Engineer, Drone Operator,
    /// Logistics, or The Shade) and explains core match objectives, survival mechanics, and controls.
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

        // Slide 1 (Mission) dynamic refs
        private readonly TextMeshProUGUI[] s1Titles = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s1Bodies = new TextMeshProUGUI[3];
        private TextMeshProUGUI s1FooterText;

        // Slide 2 (Your Role) dynamic refs
        private Image s2RoleBadgeBg;
        private TextMeshProUGUI s2RoleTitleText;
        private TextMeshProUGUI s2RoleSubText;
        private readonly Image[] s2CardBorders = new Image[3];
        private readonly TextMeshProUGUI[] s2CardKeys = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s2CardTitles = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] s2CardDescs = new TextMeshProUGUI[3];

        // Slide 3 (Survival & Controls) dynamic refs
        private TextMeshProUGUI s3LeftTitle;
        private TextMeshProUGUI s3LeftBody;
        private TextMeshProUGUI s3RightTitle;
        private TextMeshProUGUI s3RightBody;

        // Slide 4 (Stations & Node B) dynamic refs
        private TextMeshProUGUI s4LeftTitle;
        private TextMeshProUGUI s4LeftBody;
        private TextMeshProUGUI s4RightTitle;
        private TextMeshProUGUI s4RightBody;

        // Footer controls
        private Button dontShowToggleBtn;
        private Image dontShowBoxImg;
        private TextMeshProUGUI dontShowCheckText;
        private TextMeshProUGUI dontShowLabelText;
        private Button prevBtn;
        private TextMeshProUGUI prevBtnText;
        private Button nextBtn;
        private TextMeshProUGUI nextBtnText;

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

            // Close immediately if in-match player gets downed/dead, or pause/end-match opens
            if (!isPreviewMode && activePlayer != null && activePlayer.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive)
            {
                // Downed Survivors must keep control so they can crawl to cover/teammates.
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
                // Above RoomLobbyCanvas (200) when previewing from menu; above HUD (100) / below Pause & Lobby in-match.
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

            bool isOfflineSolo = Unity.Netcode.NetworkManager.Singleton == null || !Unity.Netcode.NetworkManager.Singleton.IsListening;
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

            for (int i = 0; i < SlideCount; i++)
            {
                if (slidePanels[i] != null) slidePanels[i].SetActive(i == currentSlideIndex);
                if (dotImages[i] != null)
                {
                    dotImages[i].color = i == currentSlideIndex
                        ? SciFiUiTheme.AccentCyan
                        : new Color(0.24f, 0.30f, 0.40f, 0.85f);
                }
                if (dotButtons[i] != null)
                {
                    dotButtons[i].transform.localScale = i == currentSlideIndex
                        ? new Vector3(1.25f, 1.25f, 1f)
                        : Vector3.one;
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
                    1 => GameLocalization.Text("VAI TRÒ & KỸ NĂNG CỦA BẠN", "YOUR ROLE & ABILITIES"),
                    2 => GameLocalization.Text("SINH TỒN & ĐIỀU KHIỂN", "SURVIVAL & CONTROLS"),
                    _ => GameLocalization.Text("SỬA TRẠM & CỬA NODE B", "STATIONS & NODE B POWER")
                };
            }

            if (prevBtn != null) prevBtn.interactable = currentSlideIndex > 0;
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
                    "USS AETHELWULF  •  HƯỚNG DẪN TÁC CHIẾN",
                    "USS AETHELWULF  •  MISSION BRIEFING");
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

            // Slide 1: Mission Overview
            if (isMonster)
            {
                SetSlide1Card(0, GameLocalization.Text("1. SĂN PHI HÀNH ĐOÀN", "1. HUNT THE CREW"),
                    GameLocalization.Text("Truy tìm Survivors trong bóng tối, chém 5 nhát để hạ gục và loại bỏ toàn bộ.", "Track Survivors in the dark, land 5 slashes to down and eliminate all."));
                SetSlide1Card(1, GameLocalization.Text("2. PHÁ HOẠI TRẠM & NODE B", "2. SABOTAGE STATIONS"),
                    GameLocalization.Text("Giữ [E] ở trạm đã sửa để trừ bước hoặc đập trạm điện Node B.", "Hold [E] at repaired stations to regress steps or break Node B."));
                SetSlide1Card(2, GameLocalization.Text("3. CHẶN CỬA THOÁT", "3. DENY EXTRACTION"),
                    GameLocalization.Text("Cạy mở cửa Node B [E] và ngăn không cho ai chạy kịp về Airlock.", "Pry closed Node B doors [E] and stop Survivors reaching Airlock."));
                s1FooterText.text = GameLocalization.Text("Mẹo: Lắng nghe tiếng chuông báo lỗi minigame để phục kích nhanh!", "Tip: Listen for minigame fault alarms to ambush repairing crew!");
            }
            else
            {
                SetSlide1Card(0, GameLocalization.Text("1. SỬA 6 TRẠM MÁY", "1. REPAIR 6 STATIONS"),
                    GameLocalization.Text("Tìm các trạm phát sáng vàng trên bản đồ [M] và hoàn thành sửa chữa.", "Locate active stations on your map [M] and complete repairs."));
                SetSlide1Card(1, GameLocalization.Text("2. BẬT LÒ PHẢN ỨNG", "2. ACTIVATE REACTOR"),
                    GameLocalization.Text("Xuống tầng sâu nhất Reactor Core và gạt cần khởi động lại lò.", "Descend to the Reactor Core and pull the emergency activation lever."));
                SetSlide1Card(2, GameLocalization.Text("3. THOÁT VỀ AIRLOCK", "3. EVACUATE AIRLOCK"),
                    GameLocalization.Text("Chạy về Khoang Khí Áp (Airlock) an toàn trước khi đồng hồ về 00:00.", "Sprint back to the Airlock Safe Room before the timer hits 00:00."));
                s1FooterText.text = GameLocalization.Text("Giới hạn thời gian sống sót: 08:00 — sửa mỗi trạm giúp cộng thêm thời gian!", "Match survival limit: 08:00 — each repaired station buys extra time!");
            }

            // Slide 2: Role-Specific Briefing
            if (isMonster)
            {
                Color shadeCol = SciFiUiTheme.AccentCrimson;
                ApplySlide2Header(shadeCol, GameLocalization.Text("THE SHADE (QUÁI VẬT SĂN MỒI)", "THE SHADE (HUNTER)"),
                    GameLocalization.Text("Áp đảo trong bóng tối • Săn theo tiếng động", "Apex stalker • Hunts by sight & sound"));
                    SetSlide2Card(0, shadeCol, GameLocalization.Text("[CHUỘT TRÁI / F]", "[LMB / F]"),
                        GameLocalization.Text("Cú Chém Bóng Tối", "Shadow Slash"),
                        GameLocalization.Text("Gây 20 sát thương (5 nhát hạ gục Survivor).", "Deals 20 DMG (5 slashes to down a Survivor)."));
                    SetSlide2Card(1, shadeCol, GameLocalization.Text("[CHUỘT PHẢI / SPACE]", "[RMB / SPACE]"),
                        GameLocalization.Text("Lướt Tốc Độ (Dash)", "Shadow Dash"),
                        GameLocalization.Text("Lướt nhanh qua hành lang để rút ngắn khoảng cách.", "Burst forward through corridors to close distance."));
                    SetSlide2Card(2, shadeCol, GameLocalization.Text("[E] TƯƠNG TÁC", "[E] INTERACT"),
                        GameLocalization.Text("Cạy Cửa & Phá Hoại", "Pry & Sabotage"),
                        GameLocalization.Text("Giữ [E] cạy cửa Node B (8s) hoặc phá trạm điện / máy sửa.", "Hold [E] to pry Node B doors (8s) or sabotage stations."));
                }
                else if (role == SurvivorRole.Engineer)
                {
                    Color engCol = new Color(0.96f, 0.66f, 0.20f, 1f);
                    ApplySlide2Header(engCol, GameLocalization.Text("KỸ SƯ (ENGINEER)", "ENGINEER"),
                        GameLocalization.Text("Chuyên gia sửa chữa nhanh & ổn định tinh thần", "Rapid repair specialist & morale anchor"));
                    SetSlide2Card(0, engCol, GameLocalization.Text("3 BƯỚC / TRẠM", "3 STEPS / STATION"),
                        GameLocalization.Text("Sửa Nhanh +40%", "+40% Repair Speed"),
                        GameLocalization.Text("Chỉ cần 3 bước minigame mỗi trạm (các vai trò khác cần 5).", "Stations take only 3 minigame steps instead of 5."));
                    SetSlide2Card(1, engCol, "140 STAMINA",
                        GameLocalization.Text("Thể Lực Dồi Dào", "140 Max Stamina"),
                        GameLocalization.Text("Chạy bền bỉ hơn khi di chuyển giữa các trạm tầng dưới.", "Sprint longer across lower-deck corridors."));
                    SetSlide2Card(2, engCol, GameLocalization.Text("HÀO QUANG", "SANITY AURA"),
                        GameLocalization.Text("Trấn An Đồng Đội", "Sanity Aura"),
                        GameLocalization.Text("Đứng gần đồng đội giúp hồi phục Sanity nhanh hơn trong bóng tối.", "Nearby teammates recover Sanity faster in dark zones."));
                }
                else if (role == SurvivorRole.DroneOperator)
                {
                    Color droneCol = SciFiUiTheme.AccentCyan;
                    ApplySlide2Header(droneCol, GameLocalization.Text("ĐIỀU KHIỂN DRONE (DRONE OPERATOR)", "DRONE OPERATOR"),
                        GameLocalization.Text("Trinh sát từ xa, soi sáng & mở cửa khẩn cấp", "Remote recon, UV defense & door override"));
                    SetSlide2Card(0, droneCol, GameLocalization.Text("[E] TRẠM DRONE", "[E] DRONE DOCK"),
                        GameLocalization.Text("Lái Drone Trinh Sát", "Pilot Recon Drone"),
                        GameLocalization.Text("Đứng tại Khoang Airlock, bấm [E] vào trạm Drone để bay toàn bản đồ.", "Interact [E] at the Airlock Drone Dock to scout the ship."));
                    SetSlide2Card(1, droneCol, GameLocalization.Text("[Q / CHUỘT TRÁI]", "[Q / LMB]"),
                        GameLocalization.Text("Tia UV Làm Chậm", "UV Flash Slow"),
                        GameLocalization.Text("Chiếu đèn UV làm chậm The Shade & soi sáng hồi Sanity đồng đội.", "Flash UV to slow The Shade and light up dark areas for allies."));
                    SetSlide2Card(2, droneCol, GameLocalization.Text("[E] TỪ DRONE", "[E] FROM DRONE"),
                        GameLocalization.Text("Mở Tạm Cửa 1.5s", "Remote Door Override"),
                        GameLocalization.Text("Đóng/mở cửa thường hoặc mở tạm cửa Node B / Airlock trong 1.5s.", "Toggle doors or temp-open Node B / Airlock doors for 1.5s."));
                }
                else // Logistics
                {
                    Color logCol = new Color(0.26f, 0.88f, 0.60f, 1f);
                    string sub = isSoloOffline
                        ? GameLocalization.Text("Chống quái khẩn cấp & cứu đồng đội (Solo: dùng được cả Drone!)", "Anti-Shade EMP & fast rescue (Solo: also has Drone access!)")
                        : GameLocalization.Text("Bảo vệ đội hình, giải vây & cứu thương", "Crowd-control defense & rapid field rescue");
                    ApplySlide2Header(logCol, GameLocalization.Text("HẬU CẦN (LOGISTICS — EMP)", "LOGISTICS (EMP)"), sub);
                    SetSlide2Card(0, logCol, "[Q]",
                        GameLocalization.Text("Xung EMP Choáng 3s", "EMP Shockwave (3s)"),
                        GameLocalization.Text("Bấm [Q] phóng xung tầm 4m làm choáng The Shade (hồi 15s).", "Press [Q] to stun The Shade within 4m for 3s (15s CD)."));
                    SetSlide2Card(1, logCol, GameLocalization.Text("[E] CỨU ĐỒNG ĐỘI", "[E] REVIVE ALLY"),
                        GameLocalization.Text("Cứu Dậy Nhanh +25%", "+25% Faster Revive"),
                        GameLocalization.Text("Giữ [E] cạnh đồng đội bị gục (Downed) để hồi sinh nhanh hơn.", "Hold [E] near downed teammates to revive them 25% faster."));
                    SetSlide2Card(2, logCol, isSoloOffline ? "SOLO ALL-ROLES" : GameLocalization.Text("5 BƯỚC / TRẠM", "5 STEPS / STATION"),
                        isSoloOffline
                            ? GameLocalization.Text("Hỗ Trợ Chơi Đơn", "Solo Flexibility")
                            : GameLocalization.Text("Đi Cặp Giải Vây", "Escort & Support"),
                        isSoloOffline
                            ? GameLocalization.Text("Trong Solo Play, bạn có thể dùng cả [Q] EMP và lái Drone ở Airlock!", "In Solo Play, you can use both [Q] EMP and the Airlock Drone!")
                            : GameLocalization.Text("Đi cùng Engineer để bảo kê khi họ sửa trạm ở vùng tối.", "Escort the Engineer in dark sectors and stun The Shade on ambush."));
                }

                // Slide 3: Survival & Controls
                if (s3LeftTitle != null) s3LeftTitle.text = GameLocalization.Text("SINH TỒN & LÝ TRÍ (SANITY)", "HEALTH & SANITY");
                if (s3LeftBody != null)
                {
                    s3LeftBody.text = GameLocalization.Text(
                        "• <b>Máu (HP):</b> Hiển thị chỉ số sinh tồn của người chơi — giữ <b>[E]</b> cạnh đồng đội gục để cứu.\n" +
                        "• <b>Lý trí (Sanity):</b> Trong bóng tối làm hao hụt Sanity và kích hoạt debuff.\n" +
                        "• <b>Đèn pin [F]:</b> Mở rộng tầm nhìn, làm chậm và khiến The Shade hiện nguyên hình.\n" +
                        "• <b>Chạy nhanh [SHIFT]:</b> Tốn Thể lực và tạo tiếng động thu hút The Shade ở gần.",
                        "• <b>Health (HP):</b> Displays player survival status — hold <b>[E]</b> near downed allies to revive.\n" +
                        "• <b>Sanity:</b> Darkness drains Sanity and triggers debuffs.\n" +
                        "• <b>Flashlight [F]:</b> Expands vision range, slows The Shade, and forces it to reveal its true form.\n" +
                        "• <b>Sprint [SHIFT]:</b> Drains Stamina and emits noise that alerts nearby Shades.");
                }
                if (s3RightTitle != null) s3RightTitle.text = GameLocalization.Text("PHÍM ĐIỀU KHIỂN", "KEY CONTROLS");
                if (s3RightBody != null)
                {
                    s3RightBody.text = GameLocalization.Text(
                        "<b>[W A S D]</b> Di chuyển<pos=52%><b>[SHIFT]</b> Chạy nhanh\n" +
                        "<b>[E]</b> Tương tác / Sửa<pos=52%><b>[F]</b> Đèn pin\n" +
                        "<b>[Q]</b> Kỹ năng vai trò<pos=52%><b>[M]</b> Bản đồ\n" +
                        "<b>[G]</b> Ping vị trí<pos=52%><b>[H]</b> Bảng phím tắt\n" +
                        "<b>[ENTER]</b> Chat đội<pos=52%><b>[V]</b> Giữ nói Voice",
                        "<b>[W A S D]</b> Move<pos=52%><b>[SHIFT]</b> Sprint\n" +
                        "<b>[E]</b> Interact / Repair<pos=52%><b>[F]</b> Flashlight\n" +
                        "<b>[Q]</b> Role Ability<pos=52%><b>[M]</b> Tactical Map\n" +
                        "<b>[G]</b> Tactical Ping<pos=52%><b>[H]</b> Controls Help\n" +
                        "<b>[ENTER]</b> Team Chat<pos=52%><b>[V]</b> Hold Voice Radio");
                }

            // Slide 4: Stations & Node B
            if (s4LeftTitle != null) s4LeftTitle.text = GameLocalization.Text("SỬA TRẠM & MINIGAME", "STATIONS & MINIGAMES");
            if (s4LeftBody != null)
            {
                s4LeftBody.text = GameLocalization.Text(
                    "• Tiến độ mỗi bước được <b>lưu tự động</b> — bạn có thể bấm <b>[ESC]</b> rời trạm ngay nếu thấy nguy hiểm.\n" +
                    "• Gặp minigame lần đầu sẽ có <b>mô phỏng động</b> hướng dẫn trực tiếp ngay trước khi sửa.\n" +
                    "• Cẩn thận: Làm sai minigame sẽ phát tiếng báo động cho The Shade!",
                    "• Station progress saves <b>step-by-step</b> — press <b>[ESC]</b> anytime to disengage if threatened.\n" +
                    "• First encounter with each minigame shows a <b>live visual demo</b> before starting.\n" +
                    "• Careful: Minigame faults emit loud alarms that alert The Shade!");
            }
            if (s4RightTitle != null) s4RightTitle.text = GameLocalization.Text("ĐIỀU PHỐI ĐIỆN NODE B", "NODE B POWER CONTROL");
            if (s4RightBody != null)
            {
                s4RightBody.text = GameLocalization.Text(
                    "• Trạm <b>Node B</b> ở tầng giữa cho phép đóng/mở cửa hành lang và bật đèn khu vực.\n" +
                    "• Chỉ cần mở khóa tối đa 2 nhánh cùng lúc để cắt đuôi quái vật.\n" +
                    "• Drone Operator có thể mở tạm cửa từ xa trong 1.5s để cứu đồng đội bị kẹt!",
                    "• <b>Node B</b> on the mid-deck routes power to corridor blast doors and room lights.\n" +
                    "• Route power selectively (max branches) to seal corridors against The Shade.\n" +
                    "• Drone Operator can remotely override Node B / Airlock doors for 1.5s!");
            }
        }

        private void SetSlide1Card(int idx, string title, string body)
        {
            if (s1Titles[idx] != null) s1Titles[idx].text = title;
            if (s1Bodies[idx] != null) s1Bodies[idx].text = body;
        }

        private void ApplySlide2Header(Color accent, string title, string subtitle)
        {
            if (topAccentStripe != null) topAccentStripe.color = accent;
            if (s2RoleBadgeBg != null) s2RoleBadgeBg.color = new Color(accent.r * 0.25f, accent.g * 0.25f, accent.b * 0.25f, 0.92f);
            if (s2RoleTitleText != null)
            {
                s2RoleTitleText.text = title;
                s2RoleTitleText.color = accent;
            }
            if (s2RoleSubText != null) s2RoleSubText.text = subtitle;
        }

        private void SetSlide2Card(int idx, Color accent, string keyText, string title, string desc)
        {
            if (s2CardBorders[idx] != null) s2CardBorders[idx].color = new Color(accent.r, accent.g, accent.b, 0.20f);
            if (s2CardKeys[idx] != null)
            {
                s2CardKeys[idx].text = keyText;
                s2CardKeys[idx].color = accent;
            }
            if (s2CardTitles[idx] != null) s2CardTitles[idx].text = title;
            if (s2CardDescs[idx] != null) s2CardDescs[idx].text = desc;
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

        private void EnsureUiBuilt()
        {
            if (slideCanvas != null) return;

            GameObject canvasGo = new GameObject("MatchOnboardingSlideshowCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            slideCanvas = canvasGo.GetComponent<Canvas>();
            slideCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            slideCanvas.sortingOrder = 190; // Above HUD (100) & Minigames (150), below RoomLobbyCanvas (200) & Tutorial (260)

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            backdrop = CreateBackdrop(canvasGo.transform);
            cardRoot = CreatePanelCard("SlideshowCard", canvasGo.transform, 1040f, SciFiUiTheme.PanelBgDark, SciFiUiTheme.BorderCyan);

            VerticalLayoutGroup vlg = cardRoot.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(28, 28, 22, 22);
            vlg.spacing = 14f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;

            ContentSizeFitter csf = cardRoot.AddComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Accent bar
            GameObject stripeGo = new GameObject("TopAccent", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            stripeGo.transform.SetParent(cardRoot.transform, false);
            topAccentStripe = stripeGo.GetComponent<Image>();
            topAccentStripe.color = SciFiUiTheme.AccentCyan;
            stripeGo.GetComponent<LayoutElement>().preferredHeight = 4f;

            // Header row
            GameObject hdrRow = new GameObject("HeaderRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            hdrRow.transform.SetParent(cardRoot.transform, false);
            hdrRow.GetComponent<LayoutElement>().preferredHeight = 36f;
            HorizontalLayoutGroup hdrHlg = hdrRow.GetComponent<HorizontalLayoutGroup>();
            hdrHlg.spacing = 10f;
            hdrHlg.childControlWidth = true;
            hdrHlg.childControlHeight = true;

            headerBadgeText = CreateTmp(hdrRow.transform, "HeaderBadge", 13f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            headerBadgeText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            slideCounterText = CreateTmp(hdrRow.transform, "Counter", 14f, FontStyles.Bold, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);
            slideCounterText.gameObject.AddComponent<LayoutElement>().preferredWidth = 68f;

            skipBtn = CreateButton(hdrRow.transform, "SkipBtn", SciFiUiTheme.ButtonNeutral, 13f, out _, out skipBtnText);
            skipBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 144f;
            skipBtn.onClick.AddListener(() => CloseSlideshow(restoreControl: true));

            slideTitleText = CreateTmp(cardRoot.transform, "SlideTitle", 27f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.Center);

            // Slide Content Container
            GameObject contentHost = new GameObject("SlidesContainer", typeof(RectTransform), typeof(LayoutElement));
            contentHost.transform.SetParent(cardRoot.transform, false);
            LayoutElement chLe = contentHost.AddComponent<LayoutElement>();
            chLe.minHeight = 330f;
            chLe.preferredHeight = 330f;

            BuildSlide1(contentHost.transform);
            BuildSlide2(contentHost.transform);
            BuildSlide3(contentHost.transform);
            BuildSlide4(contentHost.transform);

            // Progress Dots Row
            GameObject dotsRow = new GameObject("DotsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            dotsRow.transform.SetParent(cardRoot.transform, false);
            dotsRow.GetComponent<LayoutElement>().preferredHeight = 22f;
            HorizontalLayoutGroup dHlg = dotsRow.GetComponent<HorizontalLayoutGroup>();
            dHlg.spacing = 12f;
            dHlg.childAlignment = TextAnchor.MiddleCenter;
            dHlg.childControlWidth = true;
            dHlg.childControlHeight = true;
            dHlg.childForceExpandWidth = false;

            for (int i = 0; i < SlideCount; i++)
            {
                int idx = i;
                GameObject dGo = new GameObject($"Dot_{i}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
                dGo.transform.SetParent(dotsRow.transform, false);
                LayoutElement dLe = dGo.GetComponent<LayoutElement>();
                dLe.preferredWidth = 15f;
                dLe.preferredHeight = 15f;
                Image dImg = dGo.GetComponent<Image>();
                dImg.sprite = SciFiUiTheme.GetCapsuleSprite();
                dImg.type = Image.Type.Sliced;
                Button dBtn = dGo.GetComponent<Button>();
                dBtn.onClick.AddListener(() => SetSlide(idx));
                dotButtons[i] = dBtn;
                dotImages[i] = dImg;
            }

            // Footer Row: checkbox + Prev / Next
            GameObject footerRow = new GameObject("FooterRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            footerRow.transform.SetParent(cardRoot.transform, false);
            footerRow.GetComponent<LayoutElement>().preferredHeight = 46f;
            HorizontalLayoutGroup fHlg = footerRow.GetComponent<HorizontalLayoutGroup>();
            fHlg.spacing = 12f;
            fHlg.childControlWidth = true;
            fHlg.childControlHeight = true;
            fHlg.childAlignment = TextAnchor.MiddleLeft;

            dontShowToggleBtn = CreateButton(footerRow.transform, "DontShowToggle", SciFiUiTheme.InputBg, 14f, out dontShowBoxImg, out dontShowCheckText);
            LayoutElement chkLe = dontShowToggleBtn.gameObject.AddComponent<LayoutElement>();
            chkLe.minWidth = 26f;
            chkLe.preferredWidth = 26f;
            chkLe.flexibleWidth = 0f;
            chkLe.minHeight = 26f;
            chkLe.preferredHeight = 26f;
            dontShowToggleBtn.onClick.AddListener(() =>
            {
                dontShowAgain = !dontShowAgain;
                SetDisabledByPreference(dontShowAgain);
                RefreshToggleVisual();
            });

            dontShowLabelText = CreateTmp(footerRow.transform, "DontShowLabel", 14f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            dontShowLabelText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            prevBtn = CreateButton(footerRow.transform, "PrevBtn", SciFiUiTheme.ButtonNeutral, 14.5f, out _, out prevBtnText);
            prevBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 156f;
            prevBtn.onClick.AddListener(() => SetSlide(currentSlideIndex - 1));

            nextBtn = CreateButton(footerRow.transform, "NextBtn", SciFiUiTheme.ButtonTeal, 15f, out _, out nextBtnText);
            nextBtn.gameObject.AddComponent<LayoutElement>().preferredWidth = 228f;
            nextBtn.onClick.AddListener(() =>
            {
                if (currentSlideIndex < SlideCount - 1) SetSlide(currentSlideIndex + 1);
                else CloseSlideshow(restoreControl: true);
            });

            backdrop.SetActive(false);
            cardRoot.SetActive(false);
        }

        private void BuildSlide1(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide1_Mission", parent);
            slidePanels[0] = slide;

            VerticalLayoutGroup vlg = slide.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;

            GameObject row = new GameObject("PhasesRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(slide.transform, false);
            row.GetComponent<LayoutElement>().flexibleHeight = 1f;
            HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;

            Color[] cardAccents = { SciFiUiTheme.AccentAmber, SciFiUiTheme.AccentCyan, SciFiUiTheme.HealthyBarColor };
            for (int i = 0; i < 3; i++)
            {
                GameObject card = CreateSubBox($"PhaseCard_{i}", row.transform, 10f, SciFiUiTheme.SubCardBgDark, cardAccents[i]);
                LayoutElement cardLe = card.AddComponent<LayoutElement>();
                cardLe.preferredWidth = 0f;
                cardLe.flexibleWidth = 1f;
                s1Titles[i] = CreateTmp(card.transform, "Title", 16.5f, FontStyles.Bold, cardAccents[i], TextAlignmentOptions.TopLeft);
                s1Bodies[i] = CreateTmp(card.transform, "Body", 15f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
                s1Bodies[i].lineSpacing = 4f;
            }

            GameObject footBox = CreateSubBox("FooterTip", slide.transform, 0f);
            footBox.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(14, 14, 6, 6);
            LayoutElement footLe = footBox.AddComponent<LayoutElement>();
            footLe.minHeight = 34f;
            footLe.preferredHeight = 34f;
            footLe.flexibleHeight = 0f;
            s1FooterText = CreateTmp(footBox.transform, "TipTxt", 12.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
        }

        private void BuildSlide2(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide2_Role", parent);
            slidePanels[1] = slide;

            VerticalLayoutGroup vlg = slide.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandHeight = false;

            GameObject roleBanner = CreateSubBox("RoleBanner", slide.transform, 2f);
            roleBanner.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(14, 14, 7, 7);
            LayoutElement bannerLe = roleBanner.AddComponent<LayoutElement>();
            bannerLe.minHeight = 52f;
            bannerLe.preferredHeight = 52f;
            bannerLe.flexibleHeight = 0f;
            s2RoleBadgeBg = roleBanner.GetComponent<Image>();
            s2RoleTitleText = CreateTmp(roleBanner.transform, "RoleTitle", 16.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.Center);
            s2RoleSubText = CreateTmp(roleBanner.transform, "RoleSub", 12f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.Center);

            GameObject cardsRow = new GameObject("SkillCardsRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            cardsRow.transform.SetParent(slide.transform, false);
            cardsRow.GetComponent<LayoutElement>().flexibleHeight = 1f;
            HorizontalLayoutGroup hlg = cardsRow.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;

            for (int i = 0; i < 3; i++)
            {
                GameObject card = CreateSubBox($"SkillCard_{i}", cardsRow.transform, 10f);
                LayoutElement cardLe = card.AddComponent<LayoutElement>();
                cardLe.preferredWidth = 0f;
                cardLe.flexibleWidth = 1f;

                GameObject pill = new GameObject("KeyPill", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                pill.transform.SetParent(card.transform, false);
                pill.GetComponent<LayoutElement>().preferredHeight = 26f;
                s2CardBorders[i] = pill.GetComponent<Image>();
                s2CardBorders[i].sprite = SciFiUiTheme.GetBeveledPillSprite();
                s2CardBorders[i].type = Image.Type.Sliced;

                s2CardKeys[i] = CreateTmp(pill.transform, "Key", 12.5f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
                StretchFull(s2CardKeys[i].rectTransform);

                s2CardTitles[i] = CreateTmp(card.transform, "SkillTitle", 18f, FontStyles.Bold, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
                s2CardTitles[i].enableAutoSizing = true;
                s2CardTitles[i].fontSizeMin = 15f;
                s2CardTitles[i].fontSizeMax = 18f;
                s2CardDescs[i] = CreateTmp(card.transform, "SkillDesc", 14.5f, FontStyles.Normal, SciFiUiTheme.TextSecondary, TextAlignmentOptions.TopLeft);
                s2CardDescs[i].lineSpacing = 4f;
            }
        }

        private void BuildSlide3(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide3_SurvivalControls", parent);
            slidePanels[2] = slide;

            HorizontalLayoutGroup hlg = slide.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;

            GameObject leftCard = CreateSubBox("SurvivalCard", slide.transform, 10f);
            LayoutElement leftLe = leftCard.AddComponent<LayoutElement>();
            leftLe.preferredWidth = 0f;
            leftLe.flexibleWidth = 1f;
            s3LeftTitle = CreateTmp(leftCard.transform, "Title", 16.5f, FontStyles.Bold, SciFiUiTheme.AccentAmber, TextAlignmentOptions.TopLeft);
            s3LeftBody = CreateTmp(leftCard.transform, "Body", 14.5f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
            s3LeftBody.lineSpacing = 6f;

            GameObject rightCard = CreateSubBox("ControlsCard", slide.transform, 10f);
            LayoutElement rightLe = rightCard.AddComponent<LayoutElement>();
            rightLe.preferredWidth = 0f;
            rightLe.flexibleWidth = 1f;
            s3RightTitle = CreateTmp(rightCard.transform, "Title", 16.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.TopLeft);
            s3RightBody = CreateTmp(rightCard.transform, "Body", 14.5f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
            s3RightBody.lineSpacing = 12f;
        }

        private void BuildSlide4(Transform parent)
        {
            GameObject slide = CreateSlideContainer("Slide4_StationsNodeB", parent);
            slidePanels[3] = slide;

            HorizontalLayoutGroup hlg = slide.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;

            GameObject leftCard = CreateSubBox("StationCard", slide.transform, 10f);
            LayoutElement leftLe = leftCard.AddComponent<LayoutElement>();
            leftLe.preferredWidth = 0f;
            leftLe.flexibleWidth = 1f;
            s4LeftTitle = CreateTmp(leftCard.transform, "Title", 16.5f, FontStyles.Bold, SciFiUiTheme.HealthyBarColor, TextAlignmentOptions.TopLeft);
            s4LeftBody = CreateTmp(leftCard.transform, "Body", 15f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
            s4LeftBody.lineSpacing = 7f;

            GameObject rightCard = CreateSubBox("NodeBCard", slide.transform, 10f);
            LayoutElement rightLe = rightCard.AddComponent<LayoutElement>();
            rightLe.preferredWidth = 0f;
            rightLe.flexibleWidth = 1f;
            s4RightTitle = CreateTmp(rightCard.transform, "Title", 16.5f, FontStyles.Bold, SciFiUiTheme.AccentCyan, TextAlignmentOptions.TopLeft);
            s4RightBody = CreateTmp(rightCard.transform, "Body", 15f, FontStyles.Normal, SciFiUiTheme.TextPrimary, TextAlignmentOptions.TopLeft);
            s4RightBody.lineSpacing = 7f;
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
            img.color = new Color(0.01f, 0.02f, 0.04f, 0.78f);
            img.raycastTarget = true;
            return go;
        }

        private static GameObject CreatePanelCard(string name, Transform parent, float width, Color bgCol, Color borderCol)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Outline));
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

            Outline ol = go.GetComponent<Outline>();
            ol.effectColor = borderCol;
            ol.effectDistance = new Vector2(1.4f, -1.4f);
            return go;
        }

        private static GameObject CreateSubBox(string name, Transform parent, float spacing, Color? bgOverride = null, Color? borderOverride = null)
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
            vlg.padding = new RectOffset(14, 14, 12, 12);
            vlg.spacing = spacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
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

        private static Button CreateButton(Transform parent, string name, Color bgColor, float fontSize, out Image bgImage, out TextMeshProUGUI label)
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
            StretchFull(txtGo.GetComponent<RectTransform>());
            txtGo.GetComponent<RectTransform>().offsetMin = new Vector2(6f, 2f);
            txtGo.GetComponent<RectTransform>().offsetMax = new Vector2(-6f, -2f);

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
