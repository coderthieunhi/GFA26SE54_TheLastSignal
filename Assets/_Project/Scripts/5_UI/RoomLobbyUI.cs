using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI.Tasks;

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
        [SerializeField] private MatchmakingManager matchmakingManager;
        [SerializeField] private StoreManager storeManager;
        [SerializeField] private NetworkManagerExt networkManagerExt;

        [Header("Configuration")]
        [SerializeField] private bool autoBuildUiIfMissing = true;

        private enum MenuScreenView
        {
            MainMenu,
            SoloSetup,
            Auth,
            OnlineMenu,
            Queue,
            Store,
            RoomLobby,
            Guide,
            Settings,
            QuitConfirm
        }

        // UI references (tự động tạo qua code nếu để trống trong Inspector)
        private static RoomLobbyUI activeInstance;
        public static bool IsLobbyVisible =>
            activeInstance != null &&
            (activeInstance.gameObject.activeInHierarchy ||
             (activeInstance.legacyLobbyPanel != null &&
              activeInstance.legacyLobbyPanel.activeInHierarchy &&
              (GameManager.Instance == null || !GameManager.Instance.IsPlaying)));

        private MainMenuBackdropAudio backdropAudio;
        private Image backdropDimmer;
        private RectTransform backdropArtRect;
        private Image signalPulseDot;
        private TextMeshProUGUI mainTitleAfterimage;
        private TextMeshProUGUI mainFooterText;
        private TextMeshProUGUI soloBtnSubtitleText;
        private TextMeshProUGUI quickMuteBtnText;
        private Image quickMuteBar;
        private HorrorMenuButtonVisual quickMuteVisual;
        private GameObject[] audioWaveBars;
        private GameObject audioMuteSlash;
        private Image[] hudStatusPulseDots;
        private readonly List<Button> mainMenuNavButtons = new List<Button>();
        private int lastSelectedMainMenuIndex = 0;

        private GameObject mainMenuPanel;
        private GameObject soloSetupPanel;
        private GameObject authPanel;
        private GameObject menuPanel;
        private GameObject queuePanel;
        private GameObject storePanel;
        private GameObject roomPanel;
        private GameObject guidePanel;
        private GameObject settingsPanel;
        private GameObject quitConfirmPanel;
        private GameObject errorBanner;
        private MenuScreenView currentView = MenuScreenView.MainMenu;
        private SurvivorRole? selectedSoloRole = null;
        private SoloDifficulty selectedSoloDifficulty = SoloDifficulty.Normal;
        private readonly List<(Button btn, Image bg, SurvivorRole? role)> soloRoleButtons = new List<(Button, Image, SurvivorRole?)>();
        private readonly List<(Button btn, Image bg, SoloDifficulty diff)> soloDiffButtons = new List<(Button, Image, SoloDifficulty)>();
        private TextMeshProUGUI soloRoleDescText;
        private TextMeshProUGUI soloDiffDescText;

        private Button quickMatchButton;
        private TextMeshProUGUI queueStatusText;
        private Button cancelQueueButton;

        private Transform skinListContainer;
        private TextMeshProUGUI storeStatusText;
        private TextMeshProUGUI storeEmptyStateText;
        private TextMeshProUGUI storeCollectionText;
        private Button storeRefreshBtn;
        private GameObject storeGuestBanner;
        private GameObject storePaymentBanner;
        private TextMeshProUGUI storePaymentBannerText;
        private Button storeReopenPayBtn;
        private Button storeCancelPayBtn;
        private string lastStoreCheckoutUrl;
        private float storePaymentWaitSeconds;
        private float lastStorePaymentTick = -1f;
        private readonly List<GameObject> spawnedSkinRows = new List<GameObject>();
        private readonly List<(SkinDto skin, Image bg)> spawnedSkinCards = new List<(SkinDto, Image)>();
        private string selectedStoreRoleFilter = "ALL";
        private string selectedStoreSkinCode;
        private readonly List<(string roleKey, Button btn, Image bg, Image equippedDot)> storeFilterButtons = new List<(string, Button, Image, Image)>();
        private Image storeStageBgImage;
        private Image storeStageDarkOverlay;
        private Image storeEquipFlashOverlay;
        private TextMeshProUGUI storeStageDirBadge;
        private TextMeshProUGUI storeStageModeBadge;
        private Image storePreviewAuraImage;
        private Image storePreviewPedestalImage;
        private Image storePreviewSpriteImage;
        private TextMeshProUGUI storePreviewNameText;
        private TextMeshProUGUI storePreviewRoleText;
        private TextMeshProUGUI storePreviewDescText;
        private TextMeshProUGUI storePreviewEffectText;
        private TextMeshProUGUI storePreviewPriceText;
        private Button storePreviewActionBtn;
        private Image storePreviewActionBg;
        private TextMeshProUGUI storePreviewActionText;
        private Button storeWalkToggleBtn;
        private Image storeWalkToggleBg;
        private TextMeshProUGUI storeWalkToggleText;
        private Button storeCompareToggleBtn;
        private Image storeCompareToggleBg;
        private TextMeshProUGUI storeCompareToggleText;
        private Button storeDarkToggleBtn;
        private Image storeDarkToggleBg;
        private TextMeshProUGUI storeDarkToggleText;
        private SkinDto currentPreviewSkin;
        private int storePreviewDirIndex;
        private bool storePreviewWalkMode;
        private bool storePreviewCompareDefault;
        private bool storePreviewDarkMode;
        private float storePreviewAnimTimer;
        private int storePreviewWalkFrame;
        private float storeEquipFlashTimer;
        private string lastClickedSkinCode;
        private float lastClickedSkinTime = -10f;
        private Color currentPreviewBaseAura = new Color(0.32f, 0.74f, 0.92f, 0.45f);
        private static readonly string[] StoreDirNames = { "South", "SouthEast", "East", "NorthEast", "North", "NorthWest", "West", "SouthWest" };
        private readonly Dictionary<string, Sprite> rolePreviewSpriteCache = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, Sprite[]> roleIdleDirSpriteCache = new Dictionary<string, Sprite[]>();
        private readonly Dictionary<string, Sprite[]> roleRunDirFramesCache = new Dictionary<string, Sprite[]>();
        private Texture2D fallbackShadePreviewTex;
        private Sprite fallbackShadePreviewSprite;
        private int selectedGuideTabIndex = 0;
        private readonly List<(Button btn, Image bg)> guideTabButtons = new List<(Button, Image)>();
        private readonly List<GameObject> guideTabContents = new List<GameObject>();
        private TextMeshProUGUI guideMinigameProgressText;
        private TextMeshProUGUI guideMinigamePopupToggleText;
        private Image guideMinigamePopupToggleBg;
        private Image guideSlideshowToggleBg;
        private TextMeshProUGUI guideSlideshowToggleText;
        private Image settingsSlideshowToggleBg;
        private TextMeshProUGUI settingsSlideshowToggleText;
        private readonly List<(TaskMinigameType type, TextMeshProUGUI statusText, Image statusBg, Outline cardOutline)> guideMinigameCards
            = new List<(TaskMinigameType, TextMeshProUGUI, Image, Outline)>();
        private GameObject topUtilityLayer;

        private bool isRegisterMode;
        private GameObject authEmailBlock;
        private GameObject authConfirmPasswordBlock;
        private Button authLoginTabBtn;
        private Button authRegisterTabBtn;
        private Image authLoginTabBg;
        private Image authRegisterTabBg;
        private Image authLoginTabUnderline;
        private Image authRegisterTabUnderline;
        private TMP_InputField authUsernameField;
        private TMP_InputField authEmailField;
        private TMP_InputField authPasswordField;
        private TMP_InputField authConfirmPasswordField;
        private Button authShowPassBtn;
        private TextMeshProUGUI authShowPassBtnText;
        private bool showAuthPassword;
        private Button authSubmitButton;
        private TextMeshProUGUI authSubmitBtnText;
        private Button guestButton;
        private Button offlineSoloButton;
        private Button logoutButton;
        private TextMeshProUGUI mainFooterAccountBtnText;
        private Image mainAccountPillDot;
        private TextMeshProUGUI mainAccountPillText;
        private TextMeshProUGUI mainAccountPillBtnText;
        private TextMeshProUGUI onlineAccountLabel;
        private TextMeshProUGUI authStatusText;
        private AuthApiClient authApiClient;
        private bool authBusy;
        private MenuScreenView postAuthTargetView = MenuScreenView.MainMenu;

        private TMP_InputField nameInputField;
        private TMP_InputField settingsNameInputField;
        private TMP_InputField joinCodeInputField;
        private TextMeshProUGUI settingsMicValueText;
        private Slider volumeSlider;
        private TextMeshProUGUI volumeValueText;
        private Button fullscreenToggleButton;
        private TextMeshProUGUI fullscreenToggleText;
        private Button languageToggleButton;
        private TextMeshProUGUI languageToggleText;
        private GameLanguage languageBeforeSettings;
        private bool fullscreenBeforeSettings;
        private bool isRebuildingForLanguage;
        private Button createRoomButton;
        private Button joinRoomButton;
        private Texture2D runtimeGradientTex;
        private Sprite runtimeGradientSprite;
        private Texture2D runtimeVignetteTex;
        private Sprite runtimeVignetteSprite;
        private Texture2D runtimeScanlineTex;
        private Texture2D runtimeBtnPlateTex;
        private Sprite runtimeBtnPlateSprite;
        private Texture2D runtimeHoverSweepTex;
        private Sprite runtimeHoverSweepSprite;
        private Texture2D runtimeCorridorGlowTex;
        private Sprite runtimeCorridorGlowSprite;
        private Texture2D runtimeFogTex;
        private Sprite runtimeFogSprite;
        private Sprite runtimeFallbackKeyArtSprite;
        private float pendingVolume = 0.85f;
        private bool pendingFullscreen = true;

        private TextMeshProUGUI roomCodeDisplay;
        private Button roomPrivacyButton;
        private Image roomPrivacyButtonBg;
        private TextMeshProUGUI roomPrivacyButtonText;
        private GameObject mainRejoinCard;
        private TextMeshProUGUI mainRejoinDescText;
        private Button mainRejoinButton;
        private Button onlineRejoinButton;
        private TextMeshProUGUI onlineRejoinButtonText;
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
        private string lastRoomRenderSignature;
        private float queueWaitSeconds;
        private float lastQueueLabelTick = -1f;
        // WF-01 F-03 quick-match UX state: live "N/4 found" count, the auto-start launch flag + its
        // fallback watchdog, and a bounded auto-retry counter for search-timeouts.
        private int lastQueuedCount = 0;
        private bool isQuickMatchLaunch = false;
        private int quickMatchRetries = 0;
        private Coroutine quickMatchLaunchWatchdog;
        private const int MaxQuickMatchRetries = 2;
        private const int QuickMatchRequiredCrew = 4;
        private Coroutine copyFeedbackCoroutine;
        private Coroutine errorBannerCoroutine;
        private Coroutine panelFadeCoroutine;
        private bool isBusy = false;
        private bool hasStarted = false;
        private PlayerController lockedPlayer;

        private const string DisplayNamePrefKey = "TLS_PlayerDisplayName";
        private const string GuestUserPrefKey = "TLS_GuestUsername";
        private const string GuestPassPrefKey = "TLS_GuestPassword";
        private const string SoloRolePrefKey = "TLS_SoloRole";
        private const string SoloDifficultyPrefKey = "TLS_SoloDifficulty";
        private GameObject legacyLobbyPanel;

        private static bool sceneLoadedHooked;
        private static bool suppressShowOnNextAwake;
        private bool eventsSubscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoEnsureInScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer || GameBootstrap.Config.HasAutoConnect) return;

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

            if (!sceneLoadedHooked)
            {
                SceneManager.sceneLoaded -= HandleSceneLoaded;
                SceneManager.sceneLoaded += HandleSceneLoaded;
                sceneLoadedHooked = true;
            }

            EnsureInActiveScene(hideForActiveNetworkMatch: false);
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer || GameBootstrap.Config.HasAutoConnect) return;
#if UNITY_EDITOR
            if (UnityEditor.SessionState.GetBool(EditorSkipLobbyKey, false)) return;
#endif
            bool inActiveNetworkSession = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            EnsureInActiveScene(hideForActiveNetworkMatch: inActiveNetworkSession);
        }

        private static void EnsureInActiveScene(bool hideForActiveNetworkMatch)
        {
            HideLegacyLobbyPanel();

            RoomLobbyUI existing = FindAnyObjectByType<RoomLobbyUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                if (hideForActiveNetworkMatch)
                {
                    existing.gameObject.SetActive(false);
                }
                return;
            }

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

            suppressShowOnNextAwake = hideForActiveNetworkMatch;
            GameObject uiGo = new GameObject("RoomLobbyUI", typeof(RectTransform));
            if (canvas != null)
            {
                uiGo.transform.SetParent(canvas.transform, false);
            }
            // When no active ScreenSpace LobbyCanvas exists, BuildRuntimeUi() creates a dedicated
            // RoomLobbyCanvas cleanly instead of attaching to an arbitrary active/inactive scene Canvas.
            uiGo.AddComponent<RoomLobbyUI>();
            suppressShowOnNextAwake = false;
        }

        private static void HideLegacyLobbyPanel()
        {
            GameObject lp = GameObject.Find("LobbyPanel");
            if (lp != null && lp.activeSelf)
            {
                lp.SetActive(false);
            }
            DirectConnectUI[] dcs = FindObjectsByType<DirectConnectUI>(FindObjectsInactive.Include);
            for (int i = 0; i < dcs.Length; i++)
            {
                if (dcs[i] != null && dcs[i].gameObject.activeSelf && dcs[i].GetComponent<Canvas>() == null)
                {
                    dcs[i].gameObject.SetActive(false);
                }
            }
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

            if (matchmakingManager == null)
            {
                matchmakingManager = FindAnyObjectByType<MatchmakingManager>();
                if (matchmakingManager == null)
                {
                    GameObject mmGo = new GameObject("MatchmakingManager");
                    matchmakingManager = mmGo.AddComponent<MatchmakingManager>();
                }
            }

            if (storeManager == null)
            {
                storeManager = FindAnyObjectByType<StoreManager>();
                if (storeManager == null)
                {
                    GameObject storeGo = new GameObject("StoreManager");
                    storeManager = storeGo.AddComponent<StoreManager>();
                }
            }

            if (networkManagerExt == null)
            {
                networkManagerExt = FindAnyObjectByType<NetworkManagerExt>();
            }

            LoadSavedSoloPreferences();

            if (autoBuildUiIfMissing && mainMenuPanel == null)
            {
                BuildRuntimeUi();
            }

            MinigameTutorialUI.OnProgressChanged -= HandleMinigameTutorialProgressChanged;
            MinigameTutorialUI.OnProgressChanged += HandleMinigameTutorialProgressChanged;
            MatchOnboardingSlideshowUI.OnPreferenceChanged -= RefreshOnboardingSlideshowControls;
            MatchOnboardingSlideshowUI.OnPreferenceChanged += RefreshOnboardingSlideshowControls;

            LoadSavedDisplayName();

            if (!suppressShowOnNextAwake)
            {
                if (!AuthSession.IsLoggedIn)
                {
                    ShowAuthView(MenuScreenView.MainMenu);
                }
                else
                {
                    ShowMainMenuView();
                }
            }
            else
            {
                ShowMainMenuView();
            }

            // Nếu có Legacy LobbyPanel, tạm ẩn để hiển thị RoomLobbyUI (hoặc ẩn luôn trong trận online)
            HideLegacyLobbyPanel();
            if (legacyLobbyPanel != null && legacyLobbyPanel.activeSelf)
            {
                legacyLobbyPanel.SetActive(false);
            }

            SubscribeSessionEvents();

            if (suppressShowOnNextAwake)
            {
                suppressShowOnNextAwake = false;
                gameObject.SetActive(false);
                return;
            }
        }

        private void SubscribeSessionEvents()
        {
            if (eventsSubscribed) return;
            eventsSubscribed = true;

            if (roomManager != null)
            {
                roomManager.OnRoomJoined -= HandleRoomJoined;
                roomManager.OnRoomUpdated -= HandleRoomUpdated;
                roomManager.OnMatchStarting -= HandleMatchStarting;
                roomManager.OnRoomLeft -= HandleRoomLeft;
                roomManager.OnError -= HandleErrorReceived;
                roomManager.OnActiveMatchChanged -= HandleActiveMatchChanged;

                roomManager.OnRoomJoined += HandleRoomJoined;
                roomManager.OnRoomUpdated += HandleRoomUpdated;
                roomManager.OnMatchStarting += HandleMatchStarting;
                roomManager.OnRoomLeft += HandleRoomLeft;
                roomManager.OnError += HandleErrorReceived;
                roomManager.OnActiveMatchChanged += HandleActiveMatchChanged;
            }

            if (matchmakingManager != null)
            {
                matchmakingManager.OnTicketUpdated -= HandleTicketUpdated;
                matchmakingManager.OnMatched -= HandleMatchmakingMatched;
                matchmakingManager.OnCancelled -= HandleMatchmakingCancelled;
                matchmakingManager.OnTimedOut -= HandleMatchmakingTimedOut;
                matchmakingManager.OnError -= HandleMatchmakingError;

                matchmakingManager.OnTicketUpdated += HandleTicketUpdated;
                matchmakingManager.OnMatched += HandleMatchmakingMatched;
                matchmakingManager.OnCancelled += HandleMatchmakingCancelled;
                matchmakingManager.OnTimedOut += HandleMatchmakingTimedOut;
                matchmakingManager.OnError += HandleMatchmakingError;
            }

            if (storeManager != null)
            {
                storeManager.OnCatalogUpdated -= HandleStoreCatalogUpdated;
                storeManager.OnCheckoutStarted -= HandleStoreCheckoutStarted;
                storeManager.OnPurchaseCompleted -= HandleStorePurchaseCompleted;
                storeManager.OnPurchaseFailed -= HandleStorePurchaseFailed;
                storeManager.OnEquipped -= HandleStoreEquipped;
                storeManager.OnError -= HandleStoreError;

                storeManager.OnCatalogUpdated += HandleStoreCatalogUpdated;
                storeManager.OnCheckoutStarted += HandleStoreCheckoutStarted;
                storeManager.OnPurchaseCompleted += HandleStorePurchaseCompleted;
                storeManager.OnPurchaseFailed += HandleStorePurchaseFailed;
                storeManager.OnEquipped += HandleStoreEquipped;
                storeManager.OnError += HandleStoreError;
            }

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= HandleNetcodeConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleNetcodeDisconnected;
                NetworkManager.Singleton.OnClientConnectedCallback += HandleNetcodeConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback += HandleNetcodeDisconnected;
            }
        }

        private void OnEnable()
        {
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            activeInstance = this;
            if (backdropAudio != null)
            {
                backdropAudio.SetAmbienceActive(true);
            }
            if (hasStarted)
            {
                LockLocalPlayerControl();
            }
        }

        private void Start()
        {
            hasStarted = true;
            SubscribeSessionEvents();

            if (gameObject.activeInHierarchy)
            {
                LockLocalPlayerControl();
            }
        }

        private void OnDisable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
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
                roomManager.OnActiveMatchChanged -= HandleActiveMatchChanged;
            }

            if (matchmakingManager != null)
            {
                matchmakingManager.OnTicketUpdated -= HandleTicketUpdated;
                matchmakingManager.OnMatched -= HandleMatchmakingMatched;
                matchmakingManager.OnCancelled -= HandleMatchmakingCancelled;
                matchmakingManager.OnTimedOut -= HandleMatchmakingTimedOut;
                matchmakingManager.OnError -= HandleMatchmakingError;
            }

            if (storeManager != null)
            {
                storeManager.OnCatalogUpdated -= HandleStoreCatalogUpdated;
                storeManager.OnCheckoutStarted -= HandleStoreCheckoutStarted;
                storeManager.OnPurchaseCompleted -= HandleStorePurchaseCompleted;
                storeManager.OnPurchaseFailed -= HandleStorePurchaseFailed;
                storeManager.OnEquipped -= HandleStoreEquipped;
                storeManager.OnError -= HandleStoreError;
            }

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= HandleNetcodeConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleNetcodeDisconnected;
            }
            MinigameTutorialUI.OnProgressChanged -= HandleMinigameTutorialProgressChanged;
            MatchOnboardingSlideshowUI.OnPreferenceChanged -= RefreshOnboardingSlideshowControls;

            runtimeUiFont = null;
            if (runtimeGradientSprite != null)
            {
                Destroy(runtimeGradientSprite);
                runtimeGradientSprite = null;
            }
            if (runtimeGradientTex != null)
            {
                Destroy(runtimeGradientTex);
                runtimeGradientTex = null;
            }
            if (runtimeFallbackKeyArtSprite != null)
            {
                Destroy(runtimeFallbackKeyArtSprite);
                runtimeFallbackKeyArtSprite = null;
            }
            if (runtimeVignetteSprite != null)
            {
                Destroy(runtimeVignetteSprite);
                runtimeVignetteSprite = null;
            }
            if (runtimeVignetteTex != null)
            {
                Destroy(runtimeVignetteTex);
                runtimeVignetteTex = null;
            }
            if (runtimeScanlineTex != null)
            {
                Destroy(runtimeScanlineTex);
                runtimeScanlineTex = null;
            }
            if (runtimeBtnPlateSprite != null)
            {
                Destroy(runtimeBtnPlateSprite);
                runtimeBtnPlateSprite = null;
            }
            if (runtimeBtnPlateTex != null)
            {
                Destroy(runtimeBtnPlateTex);
                runtimeBtnPlateTex = null;
            }
            if (runtimeHoverSweepSprite != null)
            {
                Destroy(runtimeHoverSweepSprite);
                runtimeHoverSweepSprite = null;
            }
            if (runtimeHoverSweepTex != null)
            {
                Destroy(runtimeHoverSweepTex);
                runtimeHoverSweepTex = null;
            }
            if (runtimeCorridorGlowSprite != null)
            {
                Destroy(runtimeCorridorGlowSprite);
                runtimeCorridorGlowSprite = null;
            }
            if (runtimeCorridorGlowTex != null)
            {
                Destroy(runtimeCorridorGlowTex);
                runtimeCorridorGlowTex = null;
            }
            if (runtimeFogSprite != null)
            {
                Destroy(runtimeFogSprite);
                runtimeFogSprite = null;
            }
            if (runtimeFogTex != null)
            {
                Destroy(runtimeFogTex);
                runtimeFogTex = null;
            }
            if (fallbackShadePreviewSprite != null)
            {
                Destroy(fallbackShadePreviewSprite);
                fallbackShadePreviewSprite = null;
            }
            if (fallbackShadePreviewTex != null)
            {
                Destroy(fallbackShadePreviewTex);
                fallbackShadePreviewTex = null;
            }
            rolePreviewSpriteCache.Clear();
            roleIdleDirSpriteCache.Clear();
            roleRunDirFramesCache.Clear();
        }

        private void Update()
        {
            if (!gameObject.activeInHierarchy) return;

            if (currentView == MenuScreenView.Queue)
            {
                queueWaitSeconds += Time.unscaledDeltaTime;
                if (lastQueueLabelTick < 0f || queueWaitSeconds - lastQueueLabelTick >= 0.5f)
                {
                    lastQueueLabelTick = queueWaitSeconds;
                    RefreshQueueStatusLabel();
                }
            }
            else if (currentView == MenuScreenView.Store)
            {
                UpdateStorePreviewAnimation();
            }

            if (BugReportUI.IsAnyOpen || Time.frameCount == BugReportUI.LastCloseFrame) return;
            if (MinigameTutorialUI.IsAnyOverlayOpenStatic || MinigameTutorialUI.WasClosedThisFrame) return;
            if (MatchOnboardingSlideshowUI.IsOpenStatic || MatchOnboardingSlideshowUI.WasClosedThisFrame) return;
            if (isBusy) return;

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (currentView == MenuScreenView.Auth && kb.tabKey.wasPressedThisFrame)
            {
                CycleAuthFieldFocus();
                return;
            }

            if (currentView == MenuScreenView.Store && spawnedSkinCards.Count > 0)
            {
                if (HandleStoreKeyboardNavigation(kb))
                {
                    return;
                }
            }

            if (currentView == MenuScreenView.MainMenu && mainMenuNavButtons.Count > 0)
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null)
                {
                    GameObject cur = es.currentSelectedGameObject;
                    int curIdx = -1;
                    for (int i = 0; i < mainMenuNavButtons.Count; i++)
                    {
                        if (mainMenuNavButtons[i] != null && mainMenuNavButtons[i].gameObject == cur)
                        {
                            curIdx = i;
                            break;
                        }
                    }

                    if (curIdx >= 0)
                    {
                        lastSelectedMainMenuIndex = curIdx;
                    }
                    else if (kb.downArrowKey.wasPressedThisFrame || kb.upArrowKey.wasPressedThisFrame ||
                             kb.sKey.wasPressedThisFrame || kb.wKey.wasPressedThisFrame)
                    {
                        int fallbackIdx = (kb.upArrowKey.wasPressedThisFrame || kb.wKey.wasPressedThisFrame)
                            ? (lastSelectedMainMenuIndex >= 0 && lastSelectedMainMenuIndex < mainMenuNavButtons.Count
                                ? lastSelectedMainMenuIndex
                                : mainMenuNavButtons.Count - 1)
                            : Mathf.Clamp(lastSelectedMainMenuIndex, 0, mainMenuNavButtons.Count - 1);
                        if (mainMenuNavButtons[fallbackIdx] != null)
                        {
                            es.SetSelectedGameObject(mainMenuNavButtons[fallbackIdx].gameObject);
                        }
                    }
                }
            }

            if (kb.escapeKey.wasPressedThisFrame)
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && es.currentSelectedGameObject != null)
                {
                    TMP_InputField focusedInput = es.currentSelectedGameObject.GetComponent<TMP_InputField>();
                    if (focusedInput != null && focusedInput.isFocused)
                    {
                        focusedInput.DeactivateInputField();
                        es.SetSelectedGameObject(null);
                        return;
                    }
                }

                if (currentView == MenuScreenView.Settings)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    CancelSettingsAndReturn();
                }
                else if (currentView == MenuScreenView.Queue)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    OnCancelQueueClicked();
                }
                else if (currentView == MenuScreenView.Store)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    ShowMainMenuView();
                }
                else if (currentView == MenuScreenView.Guide ||
                         currentView == MenuScreenView.OnlineMenu ||
                         currentView == MenuScreenView.SoloSetup ||
                         currentView == MenuScreenView.QuitConfirm)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    ShowMainMenuView();
                }
                else if (currentView == MenuScreenView.RoomLobby)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    OnLeaveRoomClicked();
                }
                else if (currentView == MenuScreenView.Auth)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    ShowMainMenuView();
                }
                else if (currentView == MenuScreenView.MainMenu)
                {
                    backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
                    ShowQuitConfirmView();
                }
            }
        }

        private void LockLocalPlayerControl()
        {
            PlayerController target = PlayerController.Local ?? FindAnyObjectByType<PlayerController>();
            if (lockedPlayer != null && lockedPlayer != target)
            {
                lockedPlayer = null;
            }
            if (lockedPlayer == null)
            {
                lockedPlayer = target;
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
                bool netRunning = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
                if (!netRunning)
                {
                    lockedPlayer.SetControlEnabled(true);
                }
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
            Debug.Log("[RoomLobbyUI] Chơi một mình (Offline): ẩn Menu và khởi tạo ván mới sạch sẽ.");
            UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null);
            gameObject.SetActive(false);

            bool netListening = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (!netListening && GameManager.Instance != null)
            {
                GameManager.Instance.StartSession();
            }
        }

        private static bool isIntentionalShutdown;

        /// <summary>
        /// Returns from an active or finished match back to the main lobby menu cleanly,
        /// tearing down any network session if connected and locking survivor movement.
        /// </summary>
        public static void ReturnToMainMenu()
        {
            RoomLobbyUI lobby = activeInstance ?? FindAnyObjectByType<RoomLobbyUI>(FindObjectsInactive.Include);
            if (lobby == null)
            {
                EnsureInActiveScene(hideForActiveNetworkMatch: false);
                lobby = activeInstance ?? FindAnyObjectByType<RoomLobbyUI>(FindObjectsInactive.Include);
                if (lobby == null)
                {
                    return;
                }
            }

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                isIntentionalShutdown = true;
                try
                {
                    if (lobby.networkManagerExt != null)
                    {
                        lobby.networkManagerExt.Shutdown();
                    }
                    else
                    {
                        NetworkManager.Singleton.Shutdown();
                    }
                }
                finally
                {
                    isIntentionalShutdown = false;
                }
            }

            if (lobby.roomManager != null && lobby.roomManager.IsInRoom)
            {
                _ = lobby.roomManager.LeaveRoomAsync();
            }

            lobby.gameObject.SetActive(true);
            lobby.SetBusy(false);
            lobby.ClearErrorMessage();
            lobby.ShowMainMenuView();
            lobby.LockLocalPlayerControl();
        }

        private void OnQuitGameClicked()
        {
            Debug.Log("[RoomLobbyUI] Người chơi chọn Thoát Game.");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        /// <summary>Returns an AuthApiClient pointed at the active online backend server.</summary>
        private AuthApiClient ResolveAuthApiClient()
        {
            string url = roomManager != null && !string.IsNullOrWhiteSpace(roomManager.BackendUrl)
                ? roomManager.BackendUrl
                : RoomManager.DefaultOnlineBackendUrl;
            return new AuthApiClient(url, 8);
        }

        private void CycleAuthFieldFocus()
        {
            var fields = new List<TMP_InputField>(4);
            if (authUsernameField != null && authUsernameField.gameObject.activeInHierarchy) fields.Add(authUsernameField);
            if (isRegisterMode && authEmailField != null && authEmailField.gameObject.activeInHierarchy) fields.Add(authEmailField);
            if (authPasswordField != null && authPasswordField.gameObject.activeInHierarchy) fields.Add(authPasswordField);
            if (isRegisterMode && authConfirmPasswordField != null && authConfirmPasswordField.gameObject.activeInHierarchy) fields.Add(authConfirmPasswordField);
            if (fields.Count == 0) return;

            var es = UnityEngine.EventSystems.EventSystem.current;
            int idx = -1;
            if (es != null && es.currentSelectedGameObject != null)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    if (fields[i].gameObject == es.currentSelectedGameObject)
                    {
                        idx = i;
                        break;
                    }
                }
            }

            Keyboard kb = Keyboard.current;
            bool reverse = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            int nextIdx = idx < 0 ? 0 : (reverse ? (idx - 1 + fields.Count) % fields.Count : (idx + 1) % fields.Count);
            TMP_InputField target = fields[nextIdx];
            if (es != null) es.SetSelectedGameObject(target.gameObject);
            target.ActivateInputField();
        }

        private void SetAuthMode(bool registerMode)
        {
            isRegisterMode = registerMode;
            if (authEmailBlock != null)
            {
                authEmailBlock.SetActive(registerMode);
            }
            if (authConfirmPasswordBlock != null)
            {
                authConfirmPasswordBlock.SetActive(registerMode);
            }

            Color activeTab = new Color(0.58f, 0.09f, 0.11f, 1f);
            Color idleTab = new Color(0.06f, 0.08f, 0.13f, 1f);
            if (authLoginTabBtn != null && authLoginTabBg != null)
            {
                ApplyButtonTint(authLoginTabBtn, authLoginTabBg, !registerMode ? activeTab : idleTab);
                AddOutline(authLoginTabBtn.gameObject, !registerMode
                    ? new Color(0.95f, 0.34f, 0.36f, 0.90f)
                    : new Color(0.32f, 0.38f, 0.48f, 0.35f), !registerMode ? 1.4f : 1f);
            }
            if (authLoginTabUnderline != null)
            {
                authLoginTabUnderline.color = !registerMode
                    ? new Color(0.96f, 0.26f, 0.28f, 1f)
                    : new Color(0.96f, 0.26f, 0.28f, 0f);
            }
            if (authRegisterTabBtn != null && authRegisterTabBg != null)
            {
                ApplyButtonTint(authRegisterTabBtn, authRegisterTabBg, registerMode ? activeTab : idleTab);
                AddOutline(authRegisterTabBtn.gameObject, registerMode
                    ? new Color(0.95f, 0.34f, 0.36f, 0.90f)
                    : new Color(0.32f, 0.38f, 0.48f, 0.35f), registerMode ? 1.4f : 1f);
            }
            if (authRegisterTabUnderline != null)
            {
                authRegisterTabUnderline.color = registerMode
                    ? new Color(0.96f, 0.26f, 0.28f, 1f)
                    : new Color(0.96f, 0.26f, 0.28f, 0f);
            }
            if (authSubmitBtnText != null)
            {
                authSubmitBtnText.text = registerMode
                    ? L("TẠO TÀI KHOẢN & VÀO GAME", "CREATE ACCOUNT & ENTER")
                    : L("ĐĂNG NHẬP", "SIGN IN");
            }
            ShowAuthStatus(string.Empty);
        }

        private void OnToggleAuthPasswordVisibility()
        {
            showAuthPassword = !showAuthPassword;
            var contentType = showAuthPassword ? TMP_InputField.ContentType.Standard : TMP_InputField.ContentType.Password;
            if (authPasswordField != null)
            {
                authPasswordField.contentType = contentType;
                authPasswordField.ForceLabelUpdate();
            }
            if (authConfirmPasswordField != null)
            {
                authConfirmPasswordField.contentType = contentType;
                authConfirmPasswordField.ForceLabelUpdate();
            }
            if (authShowPassBtnText != null)
            {
                authShowPassBtnText.text = showAuthPassword ? L("ẨN", "HIDE") : L("HIỆN", "SHOW");
            }
        }

        private void OnAuthSubmitClicked()
        {
            if (isRegisterMode) OnRegisterClicked();
            else OnLoginClicked();
        }

        private void CompleteAuthNavigation()
        {
            if (!string.IsNullOrWhiteSpace(AuthSession.Username))
            {
                SaveDisplayName(AuthSession.Username);
                if (nameInputField != null)
                {
                    nameInputField.text = AuthSession.Username;
                }
            }
            RefreshAccountHeaderLabels();
            SyncPostAuthBackendData();

            if (postAuthTargetView == MenuScreenView.OnlineMenu) ShowMenuView();
            else if (postAuthTargetView == MenuScreenView.Store) ShowStoreView();
            else ShowMainMenuView();
        }

        private async void OnPlayAsGuestClicked()
        {
            if (authBusy) return;

            string guestUser = PlayerPrefs.GetString(GuestUserPrefKey, string.Empty);
            string guestPass = PlayerPrefs.GetString(GuestPassPrefKey, string.Empty);
            if (string.IsNullOrWhiteSpace(guestUser) || string.IsNullOrWhiteSpace(guestPass))
            {
                guestUser = "Guest_" + UnityEngine.Random.Range(100000, 999999);
                guestPass = "G!" + Guid.NewGuid().ToString("N").Substring(0, 14);
                PlayerPrefs.SetString(GuestUserPrefKey, guestUser);
                PlayerPrefs.SetString(GuestPassPrefKey, guestPass);
                PlayerPrefs.Save();
            }

            SetAuthBusy(true, L("Đang tạo phiên khách...", "Signing in as Guest..."));

            try
            {
                authApiClient = ResolveAuthApiClient();
                AuthResponse response;
                try
                {
                    response = await authApiClient.LoginAsync(guestUser, guestPass);
                }
                catch
                {
                    // Rotate once on registration conflict or missing account
                    try
                    {
                        await authApiClient.RegisterAsync(guestUser, $"{guestUser.ToLowerInvariant()}@guest.thelastsignal.local", guestPass);
                        response = await authApiClient.LoginAsync(guestUser, guestPass);
                    }
                    catch
                    {
                        guestUser = "Guest_" + UnityEngine.Random.Range(100000, 999999);
                        guestPass = "G!" + Guid.NewGuid().ToString("N").Substring(0, 14);
                        PlayerPrefs.SetString(GuestUserPrefKey, guestUser);
                        PlayerPrefs.SetString(GuestPassPrefKey, guestPass);
                        PlayerPrefs.Save();

                        await authApiClient.RegisterAsync(guestUser, $"{guestUser.ToLowerInvariant()}@guest.thelastsignal.local", guestPass);
                        response = await authApiClient.LoginAsync(guestUser, guestPass);
                    }
                }

                AuthSession.SetSession(response);
                Debug.Log($"[RoomLobbyUI] Guest session ready: {AuthSession.Username} (id={AuthSession.PlayerId})");
                SetAuthBusy(false);
                CompleteAuthNavigation();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomLobbyUI] Guest sign-in failed: {ex.Message}");
                SetAuthBusy(false);
                ShowAuthStatus(L(
                    "Không kết nối được máy chủ trực tuyến. Bạn có thể chọn Chơi đơn ngoại tuyến bên dưới.",
                    "Could not reach online server. You can still play Solo Offline below."));
            }
        }

        private void OnOfflineSoloEntryClicked()
        {
            if (authBusy) return;
            RefreshAccountHeaderLabels();
            ShowMainMenuView();
        }

        private void OnMainAccountActionClicked()
        {
            if (isBusy || authBusy) return;
            if (AuthSession.IsLoggedIn)
            {
                OnLogoutClicked();
                return;
            }
            SetAuthMode(false);
            ShowAuthView(MenuScreenView.MainMenu);
        }

        private void OnLogoutClicked()
        {
            if (isBusy || authBusy) return;
            string refreshToRevoke = AuthSession.RefreshToken;
            string backendUrl = roomManager != null ? roomManager.BackendUrl : null;
            if (!string.IsNullOrWhiteSpace(refreshToRevoke) && !string.IsNullOrWhiteSpace(backendUrl))
            {
                _ = RevokeRefreshTokenSafeAsync(backendUrl, refreshToRevoke);
            }
            if (roomManager != null && roomManager.IsInRoom && (roomManager.CurrentRoom == null || !roomManager.CurrentRoom.IsInMatch))
            {
                _ = roomManager.LeaveRoomAsync();
            }
            if (matchmakingManager != null && matchmakingManager.IsQueued)
            {
                _ = matchmakingManager.CancelQueueAsync();
            }
            AuthSession.Clear();
            roomManager?.ClearActiveRejoinSession();
            storeManager?.ClearCache();
            selectedStoreSkinCode = null;
            lastStoreCheckoutUrl = null;
            storePaymentWaitSeconds = 0f;
            lastStorePaymentTick = -1f;
            lastRoomRenderSignature = null;
            ClearSpawnedPlayerRows();
            if (authPasswordField != null) authPasswordField.text = string.Empty;
            if (authConfirmPasswordField != null) authConfirmPasswordField.text = string.Empty;
            RefreshAccountHeaderLabels();
            SetAuthMode(false);
            ShowAuthView(MenuScreenView.MainMenu);
        }

        private static async System.Threading.Tasks.Task RevokeRefreshTokenSafeAsync(string backendUrl, string refreshToken)
        {
            try
            {
                var authApi = new AuthApiClient(backendUrl, 3);
                await authApi.LogoutAsync(refreshToken);
            }
            catch
            {
                // Best-effort token revocation on logout; never block UI transition
            }
        }

        private async void OnLoginClicked()
        {
            if (authBusy) return;

            string username = authUsernameField != null ? authUsernameField.text.Trim() : string.Empty;
            string password = authPasswordField != null ? authPasswordField.text : string.Empty;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                ShowAuthStatus(L("Vui lòng nhập tên đăng nhập và mật khẩu.", "Please enter your username and password."));
                return;
            }
            if (username.Length < 3)
            {
                ShowAuthStatus(L("Tên đăng nhập phải có ít nhất 3 ký tự.", "Username must be at least 3 characters."));
                return;
            }

            SetAuthBusy(true, L("Đang đăng nhập...", "Signing in..."));

            try
            {
                authApiClient = ResolveAuthApiClient();
                AuthResponse response = await authApiClient.LoginAsync(username, password);
                AuthSession.SetSession(response);
                Debug.Log($"[RoomLobbyUI] Đăng nhập thành công: {AuthSession.Username} (id={AuthSession.PlayerId})");
                SetAuthBusy(false);
                CompleteAuthNavigation();
            }
            catch (RoomApiException ex)
            {
                SetAuthBusy(false);
                ShowAuthStatus(ex.Message);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomLobbyUI] Sign-in failed: {ex.Message}");
                SetAuthBusy(false);
                ShowAuthStatus(L("Đăng nhập thất bại. Vui lòng thử lại.", "Sign-in failed. Please try again."));
            }
        }

        private async void OnRegisterClicked()
        {
            if (authBusy) return;

            string username = authUsernameField != null ? authUsernameField.text.Trim() : string.Empty;
            string email = authEmailField != null ? authEmailField.text.Trim() : string.Empty;
            string password = authPasswordField != null ? authPasswordField.text : string.Empty;
            string confirmPassword = authConfirmPasswordField != null ? authConfirmPasswordField.text : string.Empty;

            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            {
                ShowAuthStatus(L("Vui lòng nhập đầy đủ Tên đăng nhập, Email và Mật khẩu.", "Please enter Username, Email, and Password."));
                return;
            }
            if (username.Length < 3 || username.Length > 64)
            {
                ShowAuthStatus(L("Tên đăng nhập phải từ 3 đến 64 ký tự.", "Username must be 3–64 characters."));
                return;
            }
            int atIdx = email.IndexOf('@');
            int dotIdx = atIdx > 0 ? email.IndexOf('.', atIdx) : -1;
            if (atIdx <= 0 || dotIdx <= atIdx + 1 || dotIdx >= email.Length - 1)
            {
                ShowAuthStatus(L("Địa chỉ Email không đúng định dạng.", "Invalid email format."));
                return;
            }
            if (password.Length < 8)
            {
                ShowAuthStatus(L("Mật khẩu phải có ít nhất 8 ký tự.", "Password must be at least 8 characters."));
                return;
            }
            if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
            {
                ShowAuthStatus(L("Mật khẩu xác nhận không khớp.", "Passwords do not match."));
                return;
            }

            SetAuthBusy(true, L("Đang đăng ký tài khoản...", "Creating account..."));

            try
            {
                authApiClient = ResolveAuthApiClient();
                await authApiClient.RegisterAsync(username, email, password);

                Debug.Log("[RoomLobbyUI] Đăng ký thành công, đang đăng nhập...");
                AuthResponse response = await authApiClient.LoginAsync(username, password);
                AuthSession.SetSession(response);
                Debug.Log($"[RoomLobbyUI] Đăng nhập thành công: {AuthSession.Username} (id={AuthSession.PlayerId})");
                SetAuthBusy(false);
                CompleteAuthNavigation();
            }
            catch (RoomApiException ex)
            {
                SetAuthBusy(false);
                ShowAuthStatus(ex.Message);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RoomLobbyUI] Registration failed: {ex.Message}");
                SetAuthBusy(false);
                ShowAuthStatus(L("Đăng ký thất bại. Vui lòng thử lại.", "Registration failed. Please try again."));
            }
        }

        private string ResolveDisplayNameInput()
        {
            string displayName = nameInputField != null ? nameInputField.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(displayName) && AuthSession.IsLoggedIn && !string.IsNullOrWhiteSpace(AuthSession.Username))
            {
                displayName = AuthSession.Username;
                if (nameInputField != null) nameInputField.text = displayName;
            }
            return displayName;
        }

        private async void OnCreateRoomClicked()
        {
            if (isBusy) return;

            string displayName = ResolveDisplayNameInput();
            if (string.IsNullOrEmpty(displayName))
            {
                ShowErrorMessage(L("Vui lòng nhập tên hiển thị trước khi tạo phòng.", "Please enter a display name before creating a room."));
                return;
            }

            SaveDisplayName(displayName);
            SetBusy(true, L("Đang khởi tạo phòng mới...", "Creating room..."));

            bool success = await roomManager.CreateRoomAsync(displayName);
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnJoinRoomClicked()
        {
            if (isBusy) return;

            string displayName = ResolveDisplayNameInput();
            string roomCode = joinCodeInputField != null ? joinCodeInputField.text.Trim().ToUpperInvariant() : string.Empty;

            if (string.IsNullOrEmpty(displayName))
            {
                ShowErrorMessage(L("Vui lòng nhập tên hiển thị trước khi vào phòng.", "Please enter a display name before joining."));
                return;
            }

            if (string.IsNullOrEmpty(roomCode) || roomCode.Length != 6)
            {
                ShowErrorMessage(L("Mã phòng phải gồm đúng 6 ký tự.", "Room code must be exactly 6 characters."));
                return;
            }

            SaveDisplayName(displayName);
            SetBusy(true, L($"Đang tham gia phòng {roomCode}...", $"Joining room {roomCode}..."));

            bool success = await roomManager.JoinRoomAsync(roomCode, displayName);
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnQuickMatchClicked()
        {
            if (isBusy) return;

            if (matchmakingManager == null || roomManager == null)
            {
                ShowErrorMessage(L("Dịch vụ ghép trận chưa sẵn sàng.", "Matchmaking service is not ready."));
                return;
            }

            string displayName = ResolveDisplayNameInput();
            if (string.IsNullOrEmpty(displayName))
            {
                ShowErrorMessage(L("Vui lòng nhập tên hiển thị trước khi tìm trận.", "Please enter a display name before matchmaking."));
                return;
            }

            SaveDisplayName(displayName);
            ClearErrorMessage();
            quickMatchRetries = 0;
            isQuickMatchLaunch = false;
            lastQueuedCount = 0;
            SetBusy(true, L("Đang tìm phòng chờ phù hợp...", "Finding an available crew lobby..."));
            ShowQueueView();

            await roomManager.LeaveStaleRoomIfAnyAsync();
            bool success = await matchmakingManager.JoinQueueAsync(roomManager.BackendUrl, displayName);

            // If the join matched instantly, OnMatched already ran HandleMatchmakingMatched, which set
            // isQuickMatchLaunch + its own "Launching..." overlay - leave that in place. Otherwise we're
            // QUEUED, so drop the overlay to make the queue view (with its Cancel button) interactive.
            if (!isQuickMatchLaunch)
            {
                SetBusy(false);
            }
            if (!success && currentView == MenuScreenView.Queue)
            {
                ShowMenuView();
            }
        }

        private async void OnCancelQueueClicked()
        {
            if (isBusy) return;

            SetBusy(true, L("Đang hủy tìm trận...", "Cancelling matchmaking..."));
            bool cancelled = true;
            try
            {
                if (matchmakingManager != null)
                {
                    cancelled = await matchmakingManager.CancelQueueAsync();
                }
            }
            finally
            {
                SetBusy(false);
                quickMatchRetries = 0;
                // Only leave the queue if the server actually confirmed the cancel. If it couldn't be
                // confirmed, the manager resumed polling and we stay here so a still-QUEUED ticket can't
                // silently match us after we "left" - the queue's own events then drive the UI.
                if (cancelled && currentView == MenuScreenView.Queue)
                {
                    ShowMenuView();
                }
                else if (!cancelled)
                {
                    RefreshQueueStatusLabel();
                }
            }
        }

        private async void OnReadyToggleClicked()
        {
            if (isBusy || !roomManager.IsInRoom) return;

            SetBusy(true, L("Đang cập nhật trạng thái...", "Updating ready status..."));
            await roomManager.ToggleReadyAsync();
            SetBusy(false);
        }

        private async void OnStartMatchClicked()
        {
            if (isBusy || !roomManager.IsInRoom || !roomManager.IsHost) return;

            SetBusy(true, L("Đang khởi động trận đấu...", "Starting match..."));
            bool success = await roomManager.StartRoomAsync();
            if (!success)
            {
                SetBusy(false);
            }
        }

        private async void OnToggleRoomPrivacyClicked()
        {
            if (isBusy || roomManager == null || !roomManager.IsInRoom || !roomManager.IsHost) return;

            SetBusy(true, L("Đang cập nhật chế độ phòng...", "Updating room privacy..."));
            await roomManager.ToggleRoomPrivacyAsync();
            SetBusy(false);
        }

        private async void OnLeaveRoomClicked()
        {
            if (isBusy) return;

            SetBusy(true, L("Đang rời phòng...", "Leaving room..."));
            await roomManager.LeaveRoomAsync();
            SetBusy(false);
        }

        private async void OnKickPlayerClicked(string targetPlayerId)
        {
            if (isBusy) return;

            SetBusy(true, L("Đang mời người chơi khỏi phòng...", "Removing player..."));
            try
            {
                await roomManager.KickPlayerAsync(targetPlayerId);
            }
            finally
            {
                SetBusy(false);
            }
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
                copyButtonText.text = L("Đã sao chép!", "Copied!");
                yield return new WaitForSeconds(2f);
                copyButtonText.text = original;
            }
        }

        // ---------------------------------------------------------------- Callback từ RoomManager

        private void HandleRoomJoined(RoomDto room)
        {
            ShowRoomView();
            RefreshRoomView(room);

            if (isQuickMatchLaunch)
            {
                // Quick-match: the backend auto-readies + auto-starts this room, so present a "launching"
                // overlay rather than an idle lobby. A watchdog reveals the (already all-ready) lobby for a
                // manual start if the auto-start never arrives (e.g. a server-launch failure left it WAITING).
                SetBusy(true, L("Đã ghép trận! Đang khởi chạy nhiệm vụ...", "Match found! Launching mission..."));
                ArmQuickMatchLaunchWatchdog();
            }
            else
            {
                SetBusy(false);
            }
        }

        private void HandleRoomUpdated(RoomDto room)
        {
            RefreshRoomView(room);
        }

        private Coroutine directConnectTimeoutCoroutine;

        private void HandleMatchStarting(RoomDto room)
        {
            // The (quick-match or manual) match is now launching for real - hand off to the connect flow
            // and retire the quick-match launch watchdog so it can't later tear down this overlay.
            isQuickMatchLaunch = false;
            ClearQuickMatchLaunchWatchdog();
            SetBusy(true, L("Trận đấu đang bắt đầu! Đang kết nối vào máy chủ...", "Match starting! Connecting to game server..."));

            string host = !string.IsNullOrEmpty(room.serverHost) ? room.serverHost : "127.0.0.1";
            ushort port = (ushort)(room.serverPort > 0 ? room.serverPort : 7777);

            Debug.Log($"[RoomLobbyUI] Kết nối vào Dedicated Game Server: {host}:{port}");

            if (string.IsNullOrEmpty(room.yourJoinToken))
            {
                Debug.LogError("[RoomLobbyUI] yourJoinToken is missing - cannot connect without a real join token.");
                ShowErrorMessage(L("Không thể xác thực kết nối tới máy chủ. Vui lòng thử lại.", "Could not authenticate server connection. Please try again."));
                SetBusy(false);
                return;
            }

            if (networkManagerExt != null)
            {
                byte[] tokenBytes = Encoding.UTF8.GetBytes(room.yourJoinToken);

                bool started = networkManagerExt.ConnectDirect(host, port, tokenBytes);
                if (!started)
                {
                    ShowErrorMessage(L($"Không thể kích hoạt kết nối tới {host}:{port}.", $"Failed to start connection to {host}:{port}."));
                    SetBusy(false);
                }
                else
                {
                    if (directConnectTimeoutCoroutine != null) StopCoroutine(directConnectTimeoutCoroutine);
                    directConnectTimeoutCoroutine = StartCoroutine(DirectConnectTimeoutRoutine());
                }
            }
            else
            {
                Debug.LogError("[RoomLobbyUI] NetworkManagerExt is missing in scene; cannot connect.");
                ShowErrorMessage(L("Lỗi hệ thống mạng. Vui lòng khởi động lại trò chơi.", "Network system error. Please restart the game."));
                SetBusy(false);
            }
        }

        private IEnumerator DirectConnectTimeoutRoutine()
        {
            yield return new WaitForSecondsRealtime(25f);
            directConnectTimeoutCoroutine = null;
            if (isBusy)
            {
                Debug.LogWarning("[RoomLobbyUI] Direct connect timed out after 25s.");
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                {
                    isIntentionalShutdown = true;
                    try { networkManagerExt?.Shutdown(); }
                    finally { isIntentionalShutdown = false; }
                }
                SetBusy(false);
                ShowErrorMessage(L("Hết thời gian kết nối tới máy chủ trận đấu.", "Connection to game server timed out."));
            }
        }

        private void HandleRoomLeft()
        {
            isQuickMatchLaunch = false;
            ClearQuickMatchLaunchWatchdog();
            if (directConnectTimeoutCoroutine != null)
            {
                StopCoroutine(directConnectTimeoutCoroutine);
                directConnectTimeoutCoroutine = null;
            }
            SetBusy(false);
            lastRoomRenderSignature = null;
            ShowMenuView();
        }

        private void HandleTicketUpdated(MatchmakingTicketDto ticket)
        {
            if (ticket != null && ticket.IsQueued)
            {
                lastQueuedCount = Mathf.Clamp(ticket.queuedCount, 0, QuickMatchRequiredCrew);
                RefreshQueueStatusLabel();
            }
        }

        private async void HandleMatchmakingMatched(string roomCode)
        {
            // Mark this as a quick-match launch so HandleRoomJoined presents the launching overlay (not an
            // idle lobby), and so OnQuickMatchClicked's post-join code leaves the overlay up for an instant match.
            isQuickMatchLaunch = true;
            quickMatchRetries = 0;
            SetBusy(true, L("Đã ghép trận! Đang vào phòng...", "Match found! Entering room..."));

            bool success = await roomManager.AttachToMatchedRoomAsync(roomCode);
            if (!success)
            {
                isQuickMatchLaunch = false;
                SetBusy(false);
                ShowMenuView();
            }
            // Thành công: roomManager.OnRoomJoined (đã subscribe ở trên) sẽ tự chuyển sang Room view.
        }

        private void HandleMatchmakingCancelled()
        {
            isQuickMatchLaunch = false;
            quickMatchRetries = 0;
            ClearQuickMatchLaunchWatchdog();
            SetBusy(false);
            if (currentView == MenuScreenView.Queue)
            {
                ShowMenuView();
            }
        }

        /// <summary>WF-01 F-03: the ticket EXPIRED without finding a crew. Rather than dumping the player
        /// straight to the menu, auto-retry the search a bounded number of times (the queue may just be
        /// thin), and only fall back to the menu with a clear message once retries are exhausted.</summary>
        private void HandleMatchmakingTimedOut()
        {
            if (currentView != MenuScreenView.Queue)
            {
                SetBusy(false);
                return;
            }

            if (quickMatchRetries < MaxQuickMatchRetries && matchmakingManager != null && roomManager != null)
            {
                quickMatchRetries++;
                if (queueStatusText != null)
                {
                    queueStatusText.text = L("Chưa tìm thấy phi hành đoàn — đang tìm lại...",
                        "No crew found yet — searching again...");
                }
                RequeueQuickMatch();
            }
            else
            {
                quickMatchRetries = 0;
                SetBusy(false);
                ShowMenuView();
                ShowErrorMessage(L("Chưa tìm được trận phù hợp. Vui lòng thử lại.",
                    "Couldn't find a match right now. Please try Quick Match again."));
            }
        }

        private async void RequeueQuickMatch()
        {
            string displayName = ResolveDisplayNameInput();
            if (string.IsNullOrEmpty(displayName) || matchmakingManager == null || roomManager == null)
            {
                SetBusy(false);
                ShowMenuView();
                return;
            }

            queueWaitSeconds = 0f;
            lastQueueLabelTick = -1f;
            lastQueuedCount = 0;
            bool success = await matchmakingManager.JoinQueueAsync(roomManager.BackendUrl, displayName);
            if (!success && currentView == MenuScreenView.Queue)
            {
                ShowMenuView();
            }
        }

        private void HandleMatchmakingError(string message)
        {
            isQuickMatchLaunch = false;
            quickMatchRetries = 0;
            ClearQuickMatchLaunchWatchdog();
            SetBusy(false);
            if (currentView == MenuScreenView.Queue)
            {
                ShowMenuView();
            }
            ShowErrorMessage(message);
        }

        private void ArmQuickMatchLaunchWatchdog()
        {
            ClearQuickMatchLaunchWatchdog();
            quickMatchLaunchWatchdog = StartCoroutine(QuickMatchLaunchWatchdogRoutine());
        }

        private void ClearQuickMatchLaunchWatchdog()
        {
            if (quickMatchLaunchWatchdog != null)
            {
                StopCoroutine(quickMatchLaunchWatchdog);
                quickMatchLaunchWatchdog = null;
            }
        }

        private IEnumerator QuickMatchLaunchWatchdogRoutine()
        {
            yield return new WaitForSecondsRealtime(18f);
            quickMatchLaunchWatchdog = null;

            // Still "launching" with no connect under way => the auto-start never happened (e.g. the
            // server launch failed and the room was left WAITING). Reveal the all-ready lobby so the host
            // can start it manually - a one-click fallback, not a dead end.
            if (isQuickMatchLaunch && isBusy && directConnectTimeoutCoroutine == null
                && currentView == MenuScreenView.RoomLobby)
            {
                isQuickMatchLaunch = false;
                SetBusy(false);
                ShowErrorMessage(L("Tự khởi chạy lâu hơn dự kiến — chủ phòng có thể bắt đầu thủ công.",
                    "Auto-start is taking longer than expected — the host can start the match manually."));
            }
        }

        private void HandleErrorReceived(string errorMessage)
        {
            SetBusy(false);
            ShowErrorMessage(errorMessage);
        }

        private void HandleNetcodeConnected(ulong clientId)
        {
            if (NetworkManager.Singleton != null &&
                clientId != NetworkManager.Singleton.LocalClientId &&
                !NetworkManager.Singleton.IsServer)
            {
                return;
            }

            if (directConnectTimeoutCoroutine != null)
            {
                StopCoroutine(directConnectTimeoutCoroutine);
                directConnectTimeoutCoroutine = null;
            }

            Debug.Log($"[RoomLobbyUI] Netcode đã kết nối thành công! ClientId: {clientId}");
            roomManager?.ClearActiveRejoinSession();
            SetBusy(false);
            lockedPlayer = null;
            gameObject.SetActive(false);

            var gm = TheLastSignal.Core.GameManager.Instance;
            var localCtrl = TheLastSignal.Entities.Player.PlayerController.Local;
            if (localCtrl != null &&
                gm != null &&
                gm.IsPlaying &&
                !PauseMenuUI.IsPaused &&
                !HUDManager.IsEndMatchVisible &&
                (!localCtrl.TryGetComponent(out TheLastSignal.Entities.Player.PlayerHealth localPh) || localPh.IsAlive || localPh.IsDowned))
            {
                localCtrl.SetControlEnabled(true);
            }
        }

        private void HandleNetcodeDisconnected(ulong clientId)
        {
            if (isIntentionalShutdown) return;
            if (NetworkManager.Singleton != null &&
                NetworkManager.Singleton.IsServer &&
                clientId != NetworkManager.Singleton.LocalClientId)
            {
                return;
            }
            if (NetworkManager.Singleton != null &&
                !NetworkManager.Singleton.IsServer &&
                clientId != NetworkManager.Singleton.LocalClientId &&
                clientId != 0)
            {
                return;
            }

            if (directConnectTimeoutCoroutine != null)
            {
                StopCoroutine(directConnectTimeoutCoroutine);
                directConnectTimeoutCoroutine = null;
            }

            var gm = TheLastSignal.Core.GameManager.Instance;
            bool matchAlreadyEnded = HUDManager.IsEndMatchVisible ||
                (gm != null && (gm.CurrentState == GameSessionState.Win ||
                                gm.CurrentState == GameSessionState.GameComplete ||
                                gm.CurrentState == GameSessionState.Lose ||
                                gm.CurrentState == GameSessionState.GameOver));

            if (matchAlreadyEnded)
            {
                isIntentionalShutdown = true;
                try { networkManagerExt?.Shutdown(); }
                finally { isIntentionalShutdown = false; }

                if (roomManager != null && roomManager.IsInRoom)
                {
                    _ = roomManager.LeaveRoomAsync();
                }
                SetBusy(false);
                return;
            }

            string reason = NetworkManager.Singleton != null ? NetworkManager.Singleton.DisconnectReason : string.Empty;
            Debug.LogWarning($"[RoomLobbyUI] Netcode ngắt kết nối: {clientId} ({reason})");

            isIntentionalShutdown = true;
            try { networkManagerExt?.Shutdown(); }
            finally { isIntentionalShutdown = false; }

            if (roomManager != null && roomManager.IsInRoom)
            {
                if (roomManager.CurrentRoom != null && roomManager.CurrentRoom.IsInMatch)
                {
                    // Giữ phiên trận đấu trên Backend để người chơi có thể bấm Quay lại trận (Rejoin).
                    _ = roomManager.RefreshActiveMatchAsync();
                }
                else
                {
                    _ = roomManager.LeaveRoomAsync();
                }
            }

            gameObject.SetActive(true);
            ShowOnlineMenuView();
            ShowErrorMessage(string.IsNullOrEmpty(reason)
                ? L("Đã mất kết nối tới máy chủ trận đấu.", "Disconnected from game server.")
                : GameLocalization.LocalizeDisconnectReason(reason));
            SetBusy(false);
        }

        // ---------------------------------------------------------------- Quản lý giao diện

        private void ShowMainMenuView()
        {
            RefreshMainMenuDynamicLabels();
            RefreshActiveMatchBannerVisuals(roomManager != null ? roomManager.ActiveRejoinSession : null);
            ShowView(MenuScreenView.MainMenu);
            if (AuthSession.IsLoggedIn && roomManager != null)
            {
                _ = roomManager.RefreshActiveMatchAsync();
            }
        }
        private void ShowSoloSetupView()
        {
            lastSelectedMainMenuIndex = 0;
            RefreshSoloSetupSelectionVisuals();
            ShowView(MenuScreenView.SoloSetup);
        }
        private void ShowMenuView()
        {
            lastSelectedMainMenuIndex = 1;
            RefreshActiveMatchBannerVisuals(roomManager != null ? roomManager.ActiveRejoinSession : null);
            ShowView(MenuScreenView.OnlineMenu);
            if (AuthSession.IsLoggedIn && roomManager != null)
            {
                _ = roomManager.RefreshActiveMatchAsync();
            }
        }

        /// <summary>WF-01 F-01 RF-01: room/matchmaking endpoints require a real account - gate entry
        /// into Online specifically (not app startup, since Solo never needs an account) here, where
        /// the MainMenu's "Online" button actually enters the multiplayer flow.</summary>
        private void ShowOnlineMenuView()
        {
            if (!AuthSession.IsLoggedIn)
            {
                ShowAuthView(MenuScreenView.OnlineMenu);
                return;
            }
            lastSelectedMainMenuIndex = 1;
            if (nameInputField != null && string.IsNullOrWhiteSpace(nameInputField.text) && !string.IsNullOrWhiteSpace(AuthSession.Username))
            {
                nameInputField.text = AuthSession.Username;
            }
            RefreshAccountHeaderLabels();
            RefreshActiveMatchBannerVisuals(roomManager != null ? roomManager.ActiveRejoinSession : null);
            ShowView(MenuScreenView.OnlineMenu);
            if (roomManager != null)
            {
                _ = roomManager.RefreshActiveMatchAsync();
            }
        }

        private void HandleActiveMatchChanged(GameSessionDto session)
        {
            RefreshActiveMatchBannerVisuals(session);
        }

        private void RefreshActiveMatchBannerVisuals(GameSessionDto session)
        {
            bool hasMatch = AuthSession.IsLoggedIn && session != null && session.IsValid;
            string roomCode = hasMatch && !string.IsNullOrWhiteSpace(session.roomCode)
                ? session.roomCode.Trim().ToUpperInvariant()
                : "------";

            if (mainRejoinCard != null)
            {
                mainRejoinCard.SetActive(hasMatch);
            }
            if (mainRejoinDescText != null && hasMatch)
            {
                mainRejoinDescText.text = L(
                    $"Trận đấu ở phòng {roomCode} vẫn đang diễn ra",
                    $"Match in room {roomCode} is still in progress");
            }
            if (onlineRejoinButton != null)
            {
                onlineRejoinButton.gameObject.SetActive(hasMatch);
            }
            if (onlineRejoinButtonText != null && hasMatch)
            {
                onlineRejoinButtonText.text = L(
                    $"QUAY LẠI TRẬN ĐANG CHƠI ({roomCode})",
                    $"REJOIN ACTIVE MATCH ({roomCode})");
            }
        }

        private async void OnRejoinActiveMatchClicked()
        {
            if (isBusy || roomManager == null) return;
            ClearErrorMessage();
            SetBusy(true, L("Đang kết nối lại trận đấu đang diễn ra...", "Reconnecting to ongoing match..."));
            bool success = await roomManager.RejoinActiveMatchAsync();
            if (!success)
            {
                SetBusy(false);
            }
        }

        private void ShowAuthView(MenuScreenView targetAfterAuth = MenuScreenView.MainMenu)
        {
            postAuthTargetView = targetAfterAuth;
            SetAuthMode(isRegisterMode);
            ShowView(MenuScreenView.Auth);
        }

        private void ShowQueueView()
        {
            queueWaitSeconds = 0f;
            lastQueueLabelTick = 0f;
            RefreshQueueStatusLabel();
            ShowView(MenuScreenView.Queue);
        }

        private void RefreshQueueStatusLabel()
        {
            if (queueStatusText == null) return;
            int totalSec = Mathf.Max(0, Mathf.FloorToInt(queueWaitSeconds));
            string timerText = $"{totalSec / 60:00}:{totalSec % 60:00}";
            int found = Mathf.Clamp(lastQueuedCount, 0, QuickMatchRequiredCrew);
            string crewText = L($"Phi hành đoàn: {found}/{QuickMatchRequiredCrew}", $"Crew found: {found}/{QuickMatchRequiredCrew}");
            string name = ResolveDisplayNameInput();
            queueStatusText.text = string.IsNullOrWhiteSpace(name)
                ? L($"Đang tìm & ghép vào phòng chờ cùng phi hành đoàn...\n{crewText} • Thời gian chờ: {timerText}", $"Finding & matching into a crew lobby...\n{crewText} • Elapsed: {timerText}")
                : L($"Đang tìm & ghép phòng chờ cho \"{name}\"...\n{crewText} • Thời gian chờ: {timerText}", $"Finding & matching a lobby for \"{name}\"...\n{crewText} • Elapsed: {timerText}");
        }

        /// <summary>WF-01 F-04: opens the skin store - requires login same as Online, and kicks off a
        /// catalog refresh so the list is never stale from a previous session/purchase.</summary>
        private void SyncPostAuthBackendData()
        {
            string url = roomManager != null && !string.IsNullOrWhiteSpace(roomManager.BackendUrl)
                ? roomManager.BackendUrl
                : RoomManager.DefaultOnlineBackendUrl;
            _ = GameBalanceRuntime.FetchActivePublicConfigAsync(url, 3);
            if (storeManager != null)
            {
                _ = storeManager.RefreshCatalogAsync(url);
            }
            if (roomManager != null)
            {
                _ = roomManager.RefreshActiveMatchAsync();
            }
        }

        private void ShowStoreView()
        {
            lastSelectedMainMenuIndex = 2;
            ShowView(MenuScreenView.Store);
            RefreshStoreHeaderAndBanners();
            if (!AuthSession.IsLoggedIn)
            {
                SetStoreStatus(string.Empty);
                RefreshStoreFilterTabVisuals();
                RebuildStoreList();
                return;
            }

            if (storeManager != null)
            {
                if (storeManager.Catalog == null || storeManager.Catalog.Count == 0)
                {
                    SetStoreStatus(L("Đang tải danh sách trang phục...", "Loading outfit catalog..."));
                    ShowStorePlaceholderRow(L("Đang kết nối kho trang bị USS Aethelwulf...", "Connecting to USS Aethelwulf Armory..."));
                }
                else
                {
                    SetStoreStatus(string.Empty);
                    RefreshStoreFilterTabVisuals();
                    RebuildStoreList();
                }
                _ = storeManager.RefreshCatalogAsync(roomManager != null ? roomManager.BackendUrl : RoomManager.DefaultOnlineBackendUrl);
            }
        }

        private void ShowRoomView() => ShowView(MenuScreenView.RoomLobby);
        private void ShowGuideView()
        {
            lastSelectedMainMenuIndex = 3;
            RefreshGuideMinigameTab();
            RefreshOnboardingSlideshowControls();
            ShowView(MenuScreenView.Guide);
        }
        private void ShowQuitConfirmView()
        {
            if (currentView == MenuScreenView.MainMenu) lastSelectedMainMenuIndex = 5;
            ShowView(MenuScreenView.QuitConfirm);
        }
        private static string L(string vi, string en) => GameLocalization.Text(vi, en);

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (isRebuildingForLanguage) return;
            RebuildUiForLanguageChange();
        }

        private void RebuildUiForLanguageChange()
        {
            isRebuildingForLanguage = true;
            try
            {
                MenuScreenView prevView = currentView;
                float savedVol = pendingVolume;
                bool savedFs = pendingFullscreen;
                bool savedRegisterMode = isRegisterMode;
                bool savedShowPass = showAuthPassword;
                string savedStoreFilter = selectedStoreRoleFilter;
                string savedStoreSkin = selectedStoreSkinCode;
                int savedGuideTab = selectedGuideTabIndex;
                MenuScreenView savedPostAuthTarget = postAuthTargetView;
                string savedAuthUser = authUsernameField != null ? authUsernameField.text : null;
                string savedAuthEmail = authEmailField != null ? authEmailField.text : null;
                string savedName = settingsNameInputField != null ? settingsNameInputField.text : null;
                string savedJoinCode = joinCodeInputField != null ? joinCodeInputField.text : null;

                mainMenuNavButtons.Clear();
                soloRoleButtons.Clear();
                soloDiffButtons.Clear();
                storeFilterButtons.Clear();
                guideTabButtons.Clear();
                guideTabContents.Clear();
                guideMinigameCards.Clear();
                spawnedPlayerRows.Clear();
                spawnedSkinRows.Clear();
                spawnedSkinCards.Clear();
                lastRoomRenderSignature = null;

                if (panelFadeCoroutine != null)
                {
                    StopCoroutine(panelFadeCoroutine);
                    panelFadeCoroutine = null;
                }
                if (errorBannerCoroutine != null)
                {
                    StopCoroutine(errorBannerCoroutine);
                    errorBannerCoroutine = null;
                }
                if (copyFeedbackCoroutine != null)
                {
                    StopCoroutine(copyFeedbackCoroutine);
                    copyFeedbackCoroutine = null;
                }

                for (int i = transform.childCount - 1; i >= 0; i--)
                {
                    DestroyImmediate(transform.GetChild(i).gameObject);
                }

                BuildRuntimeUi();
                pendingVolume = savedVol;
                pendingFullscreen = savedFs;
                if (prevView == MenuScreenView.Settings)
                {
                    AudioListener.volume = pendingVolume;
                }
                if (volumeSlider != null)
                {
                    volumeSlider.SetValueWithoutNotify(pendingVolume);
                    if (volumeValueText != null) volumeValueText.text = $"{Mathf.RoundToInt(pendingVolume * 100f)}%";
                }
                RefreshFullscreenLabel(pendingFullscreen);
                RefreshLanguageButtonLabel();
                postAuthTargetView = savedPostAuthTarget;
                selectedStoreRoleFilter = savedStoreFilter;
                selectedStoreSkinCode = savedStoreSkin;
                selectedGuideTabIndex = savedGuideTab;
                SetGuideTab(savedGuideTab);
                showAuthPassword = savedShowPass;
                if (showAuthPassword)
                {
                    showAuthPassword = false;
                    OnToggleAuthPasswordVisibility();
                }
                SetAuthMode(savedRegisterMode);
                if (authUsernameField != null && !string.IsNullOrEmpty(savedAuthUser)) authUsernameField.text = savedAuthUser;
                if (authEmailField != null && !string.IsNullOrEmpty(savedAuthEmail)) authEmailField.text = savedAuthEmail;
                if (settingsNameInputField != null && !string.IsNullOrEmpty(savedName)) settingsNameInputField.text = savedName;
                if (joinCodeInputField != null && !string.IsNullOrEmpty(savedJoinCode)) joinCodeInputField.text = savedJoinCode;
                RefreshSoloSetupSelectionVisuals();
                RefreshAccountHeaderLabels();
                RefreshActiveMatchBannerVisuals(roomManager != null ? roomManager.ActiveRejoinSession : null);
                ShowView(prevView);
                if (prevView == MenuScreenView.RoomLobby && roomManager != null && roomManager.CurrentRoom != null)
                {
                    RefreshRoomView(roomManager.CurrentRoom);
                }
                else if (prevView == MenuScreenView.Queue)
                {
                    RefreshQueueStatusLabel();
                }
                else if (prevView == MenuScreenView.Store)
                {
                    if (AuthSession.IsLoggedIn && storeManager != null && storeManager.Catalog != null)
                    {
                        HandleStoreCatalogUpdated(storeManager.Catalog);
                    }
                    else
                    {
                        ShowStoreView();
                    }
                    RefreshStoreHeaderAndBanners();
                }
            }
            finally
            {
                isRebuildingForLanguage = false;
            }
        }

        private void ShowSettingsView()
        {
            lastSelectedMainMenuIndex = 4;
            languageBeforeSettings = GameLocalization.CurrentLanguage;
            fullscreenBeforeSettings = backdropAudio != null ? backdropAudio.SavedFullscreen : Screen.fullScreen;
            SyncSettingsInputsFromState();
            ShowView(MenuScreenView.Settings);
        }

        private void ShowView(MenuScreenView view)
        {
            currentView = view;
            if (mainMenuPanel != null) mainMenuPanel.SetActive(view == MenuScreenView.MainMenu);
            if (soloSetupPanel != null) soloSetupPanel.SetActive(view == MenuScreenView.SoloSetup);
            if (authPanel != null) authPanel.SetActive(view == MenuScreenView.Auth);
            if (menuPanel != null) menuPanel.SetActive(view == MenuScreenView.OnlineMenu);
            if (queuePanel != null) queuePanel.SetActive(view == MenuScreenView.Queue);
            if (storePanel != null) storePanel.SetActive(view == MenuScreenView.Store);
            if (roomPanel != null) roomPanel.SetActive(view == MenuScreenView.RoomLobby);
            if (guidePanel != null) guidePanel.SetActive(view == MenuScreenView.Guide);
            if (settingsPanel != null) settingsPanel.SetActive(view == MenuScreenView.Settings);
            if (quitConfirmPanel != null) quitConfirmPanel.SetActive(view == MenuScreenView.QuitConfirm);
            if (topUtilityLayer != null) topUtilityLayer.SetActive(view == MenuScreenView.MainMenu || view == MenuScreenView.Auth);

            float startDimAlpha = backdropDimmer != null ? backdropDimmer.color.a : 0.04f;
            float targetDimAlpha = view == MenuScreenView.MainMenu ? 0.04f : 0.72f;

            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                if (view == MenuScreenView.MainMenu && mainMenuNavButtons.Count > 0)
                {
                    int targetIdx = Mathf.Clamp(lastSelectedMainMenuIndex, 0, mainMenuNavButtons.Count - 1);
                    Button focusBtn = mainMenuNavButtons[targetIdx] != null ? mainMenuNavButtons[targetIdx] : mainMenuNavButtons[0];
                    if (focusBtn != null)
                    {
                        backdropAudio?.SuppressSelectSfxForSeconds(0.12f);
                        UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(focusBtn.gameObject);
                    }
                }
                else if (view == MenuScreenView.Auth && authUsernameField != null)
                {
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(authUsernameField.gameObject);
                    authUsernameField.ActivateInputField();
                }
                else
                {
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
                }
            }

            if (backdropAudio != null)
            {
                backdropAudio.SetAmbienceActive(gameObject.activeInHierarchy);
            }

            GameObject activePanel = view switch
            {
                MenuScreenView.MainMenu => mainMenuPanel,
                MenuScreenView.SoloSetup => soloSetupPanel,
                MenuScreenView.Auth => authPanel,
                MenuScreenView.OnlineMenu => menuPanel,
                MenuScreenView.Queue => queuePanel,
                MenuScreenView.Store => storePanel,
                MenuScreenView.RoomLobby => roomPanel,
                MenuScreenView.Guide => guidePanel,
                MenuScreenView.Settings => settingsPanel,
                MenuScreenView.QuitConfirm => quitConfirmPanel,
                _ => null
            };
            StartPanelFadeIn(activePanel, subtleScale: view != MenuScreenView.MainMenu, startDimAlpha, targetDimAlpha);

            SetStatus(string.Empty);
        }

        private void StartPanelFadeIn(GameObject targetPanel, bool subtleScale, float startDimAlpha, float targetDimAlpha)
        {
            if (targetPanel == null || !gameObject.activeInHierarchy) return;

            CanvasGroup cg = targetPanel.GetComponent<CanvasGroup>();
            if (cg == null) cg = targetPanel.AddComponent<CanvasGroup>();

            if (panelFadeCoroutine != null)
            {
                StopCoroutine(panelFadeCoroutine);
            }
            panelFadeCoroutine = StartCoroutine(FadePanelRoutine(targetPanel.transform, cg, subtleScale, startDimAlpha, targetDimAlpha));
        }

        private float GetSafeModalScale(RectTransform rect)
        {
            if (rect == null) return ModalPanelScale;
            LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
            float prefHeight = rect.rect.height;
            if (prefHeight <= 1f) return ModalPanelScale;
            float maxHeightFitScale = 960f / prefHeight;
            return Mathf.Clamp(ModalPanelScale, 0.78f, Mathf.Min(ModalPanelScale, maxHeightFitScale));
        }

        private IEnumerator FadePanelRoutine(Transform targetTransform, CanvasGroup cg, bool subtleScale, float startDimAlpha, float targetDimAlpha)
        {
            const float duration = 0.18f;
            float targetScale = subtleScale ? GetSafeModalScale(targetTransform as RectTransform) : 1f;
            float elapsed = 0f;
            cg.alpha = 0f;
            if (subtleScale)
            {
                float startScale = targetScale * 0.955f;
                targetTransform.localScale = new Vector3(startScale, startScale, 1f);
            }

            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(elapsed / duration);
                float eased = 1f - Mathf.Pow(1f - u, 3f);
                cg.alpha = eased;
                if (subtleScale)
                {
                    float s = Mathf.Lerp(targetScale * 0.955f, targetScale, eased);
                    targetTransform.localScale = new Vector3(s, s, 1f);
                }
                if (backdropDimmer != null)
                {
                    Color dc = backdropDimmer.color;
                    dc.a = Mathf.Lerp(startDimAlpha, targetDimAlpha, eased);
                    backdropDimmer.color = dc;
                }
                yield return null;
            }

            cg.alpha = 1f;
            targetTransform.localScale = new Vector3(targetScale, targetScale, 1f);
            if (backdropDimmer != null)
            {
                Color dc = backdropDimmer.color;
                dc.a = targetDimAlpha;
                backdropDimmer.color = dc;
            }
            panelFadeCoroutine = null;
        }

        private void RefreshMainMenuDynamicLabels()
        {
            if (soloBtnSubtitleText != null)
            {
                string roleName = selectedSoloRole switch
                {
                    SurvivorRole.Engineer => L("Kỹ Sư", "Engineer"),
                    SurvivorRole.DroneOperator => L("Điều Khiển Drone", "Drone Operator"),
                    SurvivorRole.Logistics => L("Hậu Cần (EMP)", "Logistics (EMP)"),
                    _ => L("Ngẫu nhiên", "Random")
                };
                string diffName = selectedSoloDifficulty switch
                {
                    SoloDifficulty.Easy => L("Dễ", "Easy"),
                    SoloDifficulty.Hard => L("Khó", "Hard"),
                    _ => L("Trung bình", "Normal")
                };
                soloBtnSubtitleText.text = L($"Thiết lập: {roleName} • {diffName}  •  Xuất kích", $"Setup: {roleName} • {diffName}  •  Deploy");
            }

            RefreshQuickMuteUi();
            RefreshAccountHeaderLabels();
        }

        private void RefreshQuickMuteUi()
        {
            bool isMuted = backdropAudio != null && backdropAudio.IsMuted;
            if (quickMuteBtnText != null)
            {
                quickMuteBtnText.text = isMuted
                    ? L("ÂM THANH: TẮT", "AUDIO: OFF")
                    : L("ÂM THANH: BẬT", "AUDIO: ON");
                quickMuteBtnText.color = isMuted
                    ? new Color(0.94f, 0.44f, 0.46f, 0.96f)
                    : new Color(0.86f, 0.91f, 0.96f, 0.96f);
            }
            if (audioWaveBars != null)
            {
                for (int i = 0; i < audioWaveBars.Length; i++)
                {
                    if (audioWaveBars[i] != null) audioWaveBars[i].SetActive(!isMuted);
                }
            }
            if (audioMuteSlash != null)
            {
                audioMuteSlash.SetActive(isMuted);
            }
            Color barIdle = isMuted
                ? new Color(0.88f, 0.24f, 0.26f, 0.94f)
                : new Color(0.24f, 0.72f, 0.88f, 0.85f);
            Color plateHover = isMuted
                ? new Color(0.085f, 0.024f, 0.030f, 0.86f)
                : new Color(0.052f, 0.066f, 0.088f, 0.84f);
            Color barHover = isMuted
                ? new Color(0.96f, 0.28f, 0.30f, 1.0f)
                : new Color(0.40f, 0.82f, 0.94f, 0.96f);
            Color borderIdle = isMuted
                ? new Color(0.62f, 0.24f, 0.26f, 0.32f)
                : new Color(0.38f, 0.48f, 0.58f, 0.24f);
            Color borderHover = isMuted
                ? new Color(0.92f, 0.26f, 0.28f, 0.72f)
                : new Color(0.42f, 0.74f, 0.88f, 0.62f);

            if (quickMuteBar != null)
            {
                quickMuteBar.color = barIdle;
            }
            if (quickMuteVisual != null)
            {
                quickMuteVisual.SetDynamicAccentTheme(barIdle, plateHover, barHover, borderIdle, borderHover, barHover);
            }
        }

        private void LoadSavedSoloPreferences()
        {
            int roleVal = PlayerPrefs.GetInt(SoloRolePrefKey, -1);
            selectedSoloRole = Enum.IsDefined(typeof(SurvivorRole), roleVal)
                ? (SurvivorRole)roleVal
                : (SurvivorRole?)null;

            int diffVal = PlayerPrefs.GetInt(SoloDifficultyPrefKey, (int)SoloDifficulty.Normal);
            selectedSoloDifficulty = Enum.IsDefined(typeof(SoloDifficulty), diffVal)
                ? (SoloDifficulty)diffVal
                : SoloDifficulty.Normal;
        }

        private void SaveSoloPreferences()
        {
            PlayerPrefs.SetInt(SoloRolePrefKey, selectedSoloRole.HasValue ? (int)selectedSoloRole.Value : -1);
            PlayerPrefs.SetInt(SoloDifficultyPrefKey, (int)selectedSoloDifficulty);
            PlayerPrefs.Save();
            RefreshMainMenuDynamicLabels();
        }

        private void SetAuthBusy(bool busy, string message = "")
        {
            authBusy = busy;
            if (authSubmitButton != null) authSubmitButton.interactable = !busy;
            if (authLoginTabBtn != null) authLoginTabBtn.interactable = !busy;
            if (authRegisterTabBtn != null) authRegisterTabBtn.interactable = !busy;
            if (guestButton != null) guestButton.interactable = !busy;
            if (offlineSoloButton != null) offlineSoloButton.interactable = !busy;
            ShowAuthStatus(busy ? message : string.Empty);
        }

        private void ShowAuthStatus(string message)
        {
            if (authStatusText == null) return;
            bool hasMsg = !string.IsNullOrEmpty(message);
            authStatusText.text = message ?? string.Empty;
            authStatusText.gameObject.SetActive(hasMsg);
            if (authPanel != null && authPanel.activeInHierarchy)
            {
                RectTransform authRt = authPanel.GetComponent<RectTransform>();
                float safeScale = GetSafeModalScale(authRt);
                authRt.localScale = new Vector3(safeScale, safeScale, 1f);
            }
        }

        private void RefreshRoomView(RoomDto room)
        {
            if (room == null) return;

            if (roomCodeDisplay != null)
            {
                roomCodeDisplay.text = room.roomCode;
            }

            int count = room.players != null ? room.players.Count : 0;
            bool isHost = roomManager != null && roomManager.IsHost;
            if (playerCountText != null)
            {
                string visibilityTag = room.privateRoom
                    ? L("Riêng tư (Chỉ vào bằng mã)", "Private (Invite code only)")
                    : L("Công khai (Quick Match tự ghép vào)", "Public (Open for Quick Match)");
                playerCountText.text = L(
                    $"Thành viên trong phòng: {count}/{room.maxPlayers}  •  {visibilityTag}",
                    $"Crew in Room: {count}/{room.maxPlayers}  •  {visibilityTag}");
            }

            if (roomPrivacyButton != null)
            {
                roomPrivacyButton.interactable = isHost && !isBusy;
                if (roomPrivacyButtonText != null)
                {
                    roomPrivacyButtonText.text = room.privateRoom
                        ? L("RIÊNG TƯ", "PRIVATE")
                        : L("CÔNG KHAI", "PUBLIC");
                }
                if (roomPrivacyButtonBg != null)
                {
                    ApplyButtonTint(roomPrivacyButton, roomPrivacyButtonBg, room.privateRoom
                        ? new Color(0.28f, 0.22f, 0.14f, 1f)
                        : new Color(0.11f, 0.34f, 0.38f, 1f));
                }
            }
            var sigBuilder = new System.Text.StringBuilder(192);
            sigBuilder.Append(room.roomCode).Append('|')
                .Append(room.hostPlayerId).Append('|')
                .Append(room.status).Append('|')
                .Append(isHost).Append('|')
                .Append(room.maxPlayers);
            if (room.players != null)
            {
                for (int i = 0; i < room.players.Count; i++)
                {
                    PlayerDto p = room.players[i];
                    sigBuilder.Append(';').Append(p.playerId).Append(':')
                        .Append(p.displayName).Append(':')
                        .Append(p.isHost).Append(':')
                        .Append(p.isReady);
                }
            }
            string renderSig = sigBuilder.ToString();

            // Chỉ dựng lại danh sách dòng khi dữ liệu phòng thực sự thay đổi -> hết giật nút Kick
            if (!string.Equals(renderSig, lastRoomRenderSignature, StringComparison.Ordinal))
            {
                lastRoomRenderSignature = renderSig;
                ClearSpawnedPlayerRows();
                if (playerListContainer != null)
                {
                    string localId = roomManager != null ? roomManager.LocalPlayerId : string.Empty;
                    int maxSlots = Mathf.Max(4, room.maxPlayers);
                    int occupied = room.players != null ? room.players.Count : 0;

                    for (int i = 0; i < occupied; i++)
                    {
                        PlayerDto p = room.players[i];
                        bool isLocal = string.Equals(p.playerId, localId, StringComparison.OrdinalIgnoreCase);
                        GameObject row = CreatePlayerRow(p, isLocal);
                        spawnedPlayerRows.Add(row);
                    }
                    for (int s = occupied; s < maxSlots; s++)
                    {
                        spawnedPlayerRows.Add(CreateEmptyPlayerSlotRow(s + 1));
                    }
                }
            }

            // Nút Ready
            if (readyButtonText != null)
            {
                bool isReady = roomManager.LocalPlayerIsReady;
                readyButtonText.text = isReady ? L("HỦY SẴN SÀNG", "UNREADY") : L("SẴN SÀNG", "READY");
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
                startMatchButton.gameObject.SetActive(isHost);

                if (isHost)
                {
                    int readyCount = 0;
                    if (room.players != null)
                    {
                        for (int i = 0; i < room.players.Count; i++)
                        {
                            if (room.players[i].isReady) readyCount++;
                        }
                    }
                    bool allReady = room.players != null && room.players.Count >= 1 && readyCount == room.players.Count;
                    startMatchButton.interactable = allReady && !isBusy;

                    if (startButtonText != null)
                    {
                        if (allReady)
                        {
                            startButtonText.text = count < room.maxPlayers
                                ? L($"BẮT ĐẦU ({count}/{room.maxPlayers})", $"START ({count}/{room.maxPlayers})")
                                : L($"BẮT ĐẦU TRẬN ({count}/{room.maxPlayers})", $"START MATCH ({count}/{room.maxPlayers})");
                        }
                        else if (!roomManager.LocalPlayerIsReady)
                        {
                            startButtonText.text = L("BẠN CHƯA SẴN SÀNG", "MARK READY FIRST");
                        }
                        else
                        {
                            startButtonText.text = L($"CHỜ SẴN SÀNG ({readyCount}/{count})", $"WAITING ({readyCount}/{count})");
                        }
                    }

                    Image startBg = startMatchButton.GetComponent<Image>();
                    if (startBg != null)
                    {
                        ApplyButtonTint(startMatchButton, startBg, (allReady && count < room.maxPlayers)
                            ? new Color(0.50f, 0.30f, 0.08f, 1f)
                            : new Color(0.58f, 0.09f, 0.11f, 1f));
                    }
                }
            }
        }

        // ---------------------------------------------------------------- WF-01 F-04: Cửa hàng skin

        private void ClearSpawnedSkinRows()
        {
            for (int i = 0; i < spawnedSkinRows.Count; i++)
            {
                if (spawnedSkinRows[i] != null)
                {
                    Destroy(spawnedSkinRows[i]);
                }
            }
            spawnedSkinRows.Clear();
            spawnedSkinCards.Clear();
        }

        private static Color GetRoleBadgeColor(string roleKey)
        {
            if (string.IsNullOrEmpty(roleKey)) return new Color(0.62f, 0.70f, 0.80f, 1f);
            string upper = roleKey.ToUpperInvariant();
            if (upper.Contains("ENG")) return new Color(0.96f, 0.66f, 0.20f, 1f);
            if (upper.Contains("DRONE")) return new Color(0.24f, 0.80f, 0.96f, 1f);
            if (upper.Contains("LOG")) return new Color(0.26f, 0.88f, 0.60f, 1f);
            if (upper.Contains("SHADE")) return new Color(0.94f, 0.24f, 0.28f, 1f);
            return new Color(0.62f, 0.70f, 0.80f, 1f);
        }

        private static string NormalizePreviewCacheKey(string roleKey)
        {
            string upper = (roleKey ?? string.Empty).ToUpperInvariant();
            if (upper.Contains("SHADE")) return "SHADE";
            if (upper.Contains("DRONE")) return "DRONE";
            if (upper.Contains("LOG")) return "LOGISTICS";
            return "ENGINEER";
        }

        private Sprite GetPreviewIdleSprite(string roleKey, int dirIndex)
        {
            string cacheKey = NormalizePreviewCacheKey(roleKey);
            int safeDir = ((dirIndex % StoreDirNames.Length) + StoreDirNames.Length) % StoreDirNames.Length;

            if (!roleIdleDirSpriteCache.TryGetValue(cacheKey, out Sprite[] dirSprites) || dirSprites == null)
            {
                dirSprites = new Sprite[StoreDirNames.Length];
                string resourceName = cacheKey switch
                {
                    "SHADE" => "Monster/Shade_Idle_8Dir",
                    "DRONE" => "DroneOperator_Idle_8Dir",
                    "LOGISTICS" => "Logistics_Idle_8Dir",
                    _ => "Engineer_Idle_8Dir"
                };

                Sprite[] slices = Resources.LoadAll<Sprite>(resourceName);
                if (slices != null && slices.Length > 0)
                {
                    for (int d = 0; d < StoreDirNames.Length; d++)
                    {
                        string suffix = "_" + StoreDirNames[d];
                        for (int i = 0; i < slices.Length; i++)
                        {
                            if (slices[i] != null && slices[i].name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                            {
                                dirSprites[d] = slices[i];
                                break;
                            }
                        }
                    }
                }
                roleIdleDirSpriteCache[cacheKey] = dirSprites;
            }

            if (dirSprites != null && dirSprites[safeDir] != null)
            {
                return dirSprites[safeDir];
            }
            return GetPreviewSpriteForRole(roleKey);
        }

        private Sprite[] GetPreviewRunFrames(string roleKey, int dirIndex)
        {
            string cacheKey = NormalizePreviewCacheKey(roleKey);
            int safeDir = ((dirIndex % StoreDirNames.Length) + StoreDirNames.Length) % StoreDirNames.Length;
            string dirName = StoreDirNames[safeDir];
            string frameKey = $"{cacheKey}_{dirName}";

            if (roleRunDirFramesCache.TryGetValue(frameKey, out Sprite[] cachedFrames) && cachedFrames != null)
            {
                return cachedFrames;
            }

            string resourcePath = cacheKey switch
            {
                "SHADE" => $"Monster/Shade_Run_{dirName}",
                "DRONE" => $"DroneOperator_Run_{dirName}",
                "LOGISTICS" => $"Logistics_Run_{dirName}",
                _ => $"Engineer_Run_{dirName}"
            };

            Sprite[] loaded = Resources.LoadAll<Sprite>(resourcePath);
            if (loaded != null && loaded.Length > 1)
            {
                Array.Sort(loaded, (a, b) => ExtractTrailingFrameIndex(a != null ? a.name : null).CompareTo(ExtractTrailingFrameIndex(b != null ? b.name : null)));
            }
            roleRunDirFramesCache[frameKey] = loaded ?? Array.Empty<Sprite>();
            return roleRunDirFramesCache[frameKey];
        }

        private static int ExtractTrailingFrameIndex(string spriteName)
        {
            if (string.IsNullOrEmpty(spriteName)) return 0;
            int idx = spriteName.LastIndexOf('_');
            if (idx >= 0 && idx + 1 < spriteName.Length && int.TryParse(spriteName.Substring(idx + 1), out int parsed))
            {
                return parsed;
            }
            return 0;
        }

        private static string GetLocalizedDirectionName(int dirIndex)
        {
            int safeDir = ((dirIndex % StoreDirNames.Length) + StoreDirNames.Length) % StoreDirNames.Length;
            return safeDir switch
            {
                0 => L("NAM", "S"),
                1 => L("ĐÔNG NAM", "SE"),
                2 => L("ĐÔNG", "E"),
                3 => L("ĐÔNG BẮC", "NE"),
                4 => L("BẮC", "N"),
                5 => L("TÂY BẮC", "NW"),
                6 => L("TÂY", "W"),
                _ => L("TÂY NAM", "SW")
            };
        }

        private static void GetSkinTierAndEffect(string skinCode, string roleKey, out string tierLabel, out Color tierColor, out string effectSummary)
        {
            if (string.Equals(skinCode, "SKIN_SHADE_VOID_WRAITH", StringComparison.OrdinalIgnoreCase))
            {
                tierLabel = L("DỊ THƯỜNG", "ANOMALY");
                tierColor = new Color(0.84f, 0.42f, 1.0f, 1f);
                effectSummary = L(
                    "Hiệu ứng trận đấu: Ánh mắt Hư Không tím + Thân thể biến dị đồng bộ 4 người chơi",
                    "In-Match: Void violet eyes + spectral shroud synced for all 4 players");
                return;
            }
            if (string.Equals(skinCode, "SKIN_ENG_CYBER_RIG", StringComparison.OrdinalIgnoreCase))
            {
                tierLabel = L("TINH ANH", "ELITE");
                tierColor = new Color(1.0f, 0.78f, 0.28f, 1f);
                effectSummary = L(
                    "Hiệu ứng trận đấu: Sắc giáp vàng hổ phách + Hào quang kỹ sư hiển thị toàn đội",
                    "In-Match: Amber cyber-rig tint + reactor aura visible to entire crew");
                return;
            }
            if (string.Equals(skinCode, "SKIN_DRONE_NIGHT_HAWK", StringComparison.OrdinalIgnoreCase))
            {
                tierLabel = L("TINH ANH", "ELITE");
                tierColor = new Color(0.32f, 0.84f, 1.0f, 1f);
                effectSummary = L(
                    "Hiệu ứng trận đấu: Giáp xanh đêm + Hào quang cảm biến đồng bộ trong trận",
                    "In-Match: Midnight cyan suit + optic aura synced in match");
                return;
            }
            if (string.Equals(skinCode, "SKIN_LOG_BIOHAZARD_MEDIC", StringComparison.OrdinalIgnoreCase))
            {
                tierLabel = L("CHIẾN THUẬT", "TACTICAL");
                tierColor = new Color(0.28f, 0.94f, 0.56f, 1f);
                effectSummary = L(
                    "Hiệu ứng trận đấu: Phản quang xanh ngọc + Hào quang sinh học dễ nhận diện",
                    "In-Match: Bioluminescent emerald suit + hazard aura in dark halls");
                return;
            }

            tierLabel = L("TIÊU CHUẨN", "STANDARD");
            tierColor = SciFiUiTheme.TextMuted;
            effectSummary = L(
                "Hiệu ứng trận đấu: Đồng phục tiêu chuẩn tàu USS Aethelwulf",
                "In-Match: Standard USS Aethelwulf crew uniform");
        }

        private Sprite GetPreviewSpriteForRole(string roleKey)
        {
            string upper = (roleKey ?? string.Empty).ToUpperInvariant();
            string cacheKey = upper.Contains("SHADE") ? "SHADE"
                : (upper.Contains("DRONE") ? "DRONE"
                : (upper.Contains("LOG") ? "LOGISTICS" : "ENGINEER"));

            if (rolePreviewSpriteCache.TryGetValue(cacheKey, out Sprite cached) && cached != null)
            {
                return cached;
            }

            if (cacheKey == "SHADE")
            {
                Sprite[] monsterSlices = Resources.LoadAll<Sprite>("Monster/Shade_Idle_8Dir");
                if (monsterSlices != null && monsterSlices.Length > 0)
                {
                    Sprite shadeResolved = null;
                    for (int i = 0; i < monsterSlices.Length; i++)
                    {
                        if (monsterSlices[i] != null && monsterSlices[i].name.EndsWith("_South", StringComparison.OrdinalIgnoreCase))
                        {
                            shadeResolved = monsterSlices[i];
                            break;
                        }
                    }
                    if (shadeResolved == null) shadeResolved = monsterSlices[0];
                    if (shadeResolved != null)
                    {
                        rolePreviewSpriteCache[cacheKey] = shadeResolved;
                        return shadeResolved;
                    }
                }

                if (fallbackShadePreviewSprite == null)
                {
                    const int size = 64;
                    fallbackShadePreviewTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                    {
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Point
                    };
                    Vector2 c = new Vector2(size * 0.5f, size * 0.52f);
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++)
                        {
                            float dx = (x - c.x) / 18f;
                            float dy = (y - c.y) / 24f;
                            float silhouette = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                            float headDx = (x - c.x) / 9.5f;
                            float headDy = (y - 45f) / 9.5f;
                            float head = Mathf.Clamp01(1f - Mathf.Sqrt(headDx * headDx + headDy * headDy));
                            float eyeL = Vector2.Distance(new Vector2(x, y), new Vector2(28f, 45f)) <= 2.1f ? 1f : 0f;
                            float eyeR = Vector2.Distance(new Vector2(x, y), new Vector2(36f, 45f)) <= 2.1f ? 1f : 0f;
                            float mask = Mathf.Max(silhouette, head);
                            if (eyeL > 0.5f || eyeR > 0.5f)
                            {
                                fallbackShadePreviewTex.SetPixel(x, y, new Color(1f, 0.25f, 0.35f, 1f));
                            }
                            else if (mask > 0.28f)
                            {
                                float bodyShade = Mathf.Lerp(0.08f, 0.24f, mask);
                                fallbackShadePreviewTex.SetPixel(x, y, new Color(bodyShade * 1.4f, bodyShade * 0.6f, bodyShade * 1.8f, Mathf.Clamp01(mask * 1.6f)));
                            }
                            else
                            {
                                fallbackShadePreviewTex.SetPixel(x, y, Color.clear);
                            }
                        }
                    }
                    fallbackShadePreviewTex.Apply();
                    fallbackShadePreviewSprite = Sprite.Create(fallbackShadePreviewTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
                }
                rolePreviewSpriteCache[cacheKey] = fallbackShadePreviewSprite;
                return fallbackShadePreviewSprite;
            }

            string resourceName = cacheKey switch
            {
                "DRONE" => "DroneOperator_Idle_8Dir",
                "LOGISTICS" => "Logistics_Idle_8Dir",
                _ => "Engineer_Idle_8Dir"
            };

            Sprite resolved = null;
            Sprite[] slices = Resources.LoadAll<Sprite>(resourceName);
            if (slices != null && slices.Length > 0)
            {
                for (int i = 0; i < slices.Length; i++)
                {
                    if (slices[i] != null && slices[i].name.EndsWith("_South", StringComparison.OrdinalIgnoreCase))
                    {
                        resolved = slices[i];
                        break;
                    }
                }
                if (resolved == null) resolved = slices[0];
            }
            if (resolved == null)
            {
                resolved = Resources.Load<Sprite>(resourceName);
            }

            rolePreviewSpriteCache[cacheKey] = resolved;
            return resolved;
        }

        private static void GetSkinVisualStyle(string skinCode, string roleKey, out Color bodyTint, out Color auraColor, out string flavorDesc)
        {
            if (string.Equals(skinCode, "SKIN_ENG_CYBER_RIG", StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(1.0f, 0.90f, 0.68f, 1f);
                auraColor = new Color(1.0f, 0.72f, 0.14f, 0.58f);
                flavorDesc = L(
                    "Giáp kỹ sư gia cường mạ vàng công nghiệp với hào quang năng lượng hổ phách.",
                    "Reinforced industrial cyber-rig plating with an amber reactor aura.");
                return;
            }
            if (string.Equals(skinCode, "SKIN_DRONE_NIGHT_HAWK", StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(0.74f, 0.88f, 1f, 1f);
                auraColor = new Color(0.16f, 0.78f, 1.0f, 0.58f);
                flavorDesc = L(
                    "Bộ đồ trinh sát đêm phủ xanh lam lạnh cùng dải cảm biến quang học.",
                    "Midnight recon suit with cool cyan telemetry trim and optic aura.");
                return;
            }
            if (string.Equals(skinCode, "SKIN_LOG_BIOHAZARD_MEDIC", StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(0.76f, 1.0f, 0.82f, 1f);
                auraColor = new Color(0.20f, 0.95f, 0.52f, 0.58f);
                flavorDesc = L(
                    "Đồng phục ứng cứu sinh học phản quang xanh ngọc nổi bật trong bóng tối.",
                    "Bioluminescent emerald hazard response suit built for dark corridors.");
                return;
            }
            if (string.Equals(skinCode, "SKIN_SHADE_VOID_WRAITH", StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(0.86f, 0.42f, 1.0f, 1f);
                auraColor = new Color(0.64f, 0.18f, 0.95f, 0.65f);
                flavorDesc = L(
                    "Thực thể bóng tối biến dị Hư Không với luồng khí tím và ánh mắt đỏ thẫm.",
                    "Void-warped entity shroud pulsing with violet spectral energy.");
                return;
            }

            bodyTint = Color.white;
            Color roleCol = GetRoleBadgeColor(roleKey);
            auraColor = new Color(roleCol.r, roleCol.g, roleCol.b, 0.35f);
            flavorDesc = L("Trang phục chuẩn của phi hành đoàn tàu USS Aethelwulf.", "Standard-issue USS Aethelwulf crew uniform.");
        }

        private static List<SkinDto> BuildFallbackPreviewCatalog()
        {
            return new List<SkinDto>
            {
                new SkinDto { skinId = "preview-eng", code = "SKIN_ENG_CYBER_RIG", name = "Cyber Rig Engineer", characterRole = "ENGINEER", price = 49000, owned = false, equipped = false },
                new SkinDto { skinId = "preview-drone", code = "SKIN_DRONE_NIGHT_HAWK", name = "Night Hawk Pilot", characterRole = "DRONE", price = 49000, owned = false, equipped = false },
                new SkinDto { skinId = "preview-log", code = "SKIN_LOG_BIOHAZARD_MEDIC", name = "Biohazard Medic", characterRole = "LOGISTICS", price = 39000, owned = false, equipped = false },
                new SkinDto { skinId = "preview-shade", code = "SKIN_SHADE_VOID_WRAITH", name = "Void Wraith Shade", characterRole = "SHADE", price = 69000, owned = false, equipped = false }
            };
        }

        private GameObject CreateSkinRow(SkinDto skin)
        {
            GameObject card = new GameObject($"SkinCard_{skin.code}", typeof(RectTransform), typeof(Image), typeof(Button));
            card.transform.SetParent(skinListContainer, false);

            Image bgImg = card.GetComponent<Image>();
            Color cardFill = skin.equipped
                ? new Color(0.055f, 0.16f, 0.12f, 0.96f)
                : new Color(0.032f, 0.042f, 0.062f, 0.93f);
            bool isSelected = string.Equals(skin.code, selectedStoreSkinCode, StringComparison.OrdinalIgnoreCase);
            Color cardBorder = GetSkinCardOutlineColor(skin.owned, skin.equipped, isSelected);
            SciFiUiTheme.ApplyBeveledControl(card, cardFill, cardBorder);

            Button cardBtn = card.GetComponent<Button>();
            cardBtn.targetGraphic = bgImg;
            cardBtn.onClick.AddListener(() => OnSkinCardClicked(skin));

            // Top role accent bar (ignored by HorizontalLayoutGroup so it spans the top edge cleanly)
            GameObject topBar = new GameObject("TopRoleAccent", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            topBar.transform.SetParent(card.transform, false);
            topBar.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform tbRt = topBar.GetComponent<RectTransform>();
            tbRt.anchorMin = new Vector2(0f, 1f);
            tbRt.anchorMax = new Vector2(1f, 1f);
            tbRt.pivot = new Vector2(0.5f, 1f);
            tbRt.offsetMin = new Vector2(5f, -3f);
            tbRt.offsetMax = new Vector2(-5f, 0f);
            Image tbImg = topBar.GetComponent<Image>();
            tbImg.color = GetRoleBadgeColor(skin.characterRole);
            tbImg.raycastTarget = false;

            HorizontalLayoutGroup layout = card.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 10, 8);
            layout.spacing = 10f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.MiddleLeft;

            GetSkinVisualStyle(skin.code, skin.characterRole, out Color bodyTint, out Color auraColor, out _);

            // Framed sprite preview thumbnail with subtle skin-specific aura backdrop
            GameObject thumbBox = new GameObject("ThumbFrame", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            thumbBox.transform.SetParent(card.transform, false);
            LayoutElement tbLe = thumbBox.GetComponent<LayoutElement>();
            tbLe.minWidth = 64f;
            tbLe.preferredWidth = 64f;
            tbLe.minHeight = 72f;
            tbLe.preferredHeight = 72f;
            SciFiUiTheme.ApplyBeveledControl(thumbBox, new Color(0.018f, 0.024f, 0.038f, 0.98f), new Color(auraColor.r, auraColor.g, auraColor.b, 0.55f));

            GameObject thumbGlow = new GameObject("ThumbAura", typeof(RectTransform), typeof(Image));
            thumbGlow.transform.SetParent(thumbBox.transform, false);
            RectTransform tgRt = thumbGlow.GetComponent<RectTransform>();
            tgRt.anchorMin = new Vector2(0.06f, 0.06f);
            tgRt.anchorMax = new Vector2(0.94f, 0.94f);
            tgRt.offsetMin = Vector2.zero;
            tgRt.offsetMax = Vector2.zero;
            Image tgImg = thumbGlow.GetComponent<Image>();
            tgImg.sprite = CreateCorridorGlowSprite();
            tgImg.color = new Color(auraColor.r, auraColor.g, auraColor.b, Mathf.Max(0.45f, auraColor.a));
            tgImg.raycastTarget = false;

            GameObject spriteGo = new GameObject("ThumbSprite", typeof(RectTransform), typeof(Image));
            spriteGo.transform.SetParent(thumbBox.transform, false);
            RectTransform spRt = spriteGo.GetComponent<RectTransform>();
            spRt.anchorMin = new Vector2(0.08f, 0.08f);
            spRt.anchorMax = new Vector2(0.92f, 0.92f);
            spRt.offsetMin = Vector2.zero;
            spRt.offsetMax = Vector2.zero;
            Image spImg = spriteGo.GetComponent<Image>();
            spImg.sprite = GetPreviewSpriteForRole(skin.characterRole);
            spImg.color = bodyTint;
            spImg.preserveAspect = true;
            spImg.raycastTarget = false;

            // Info stack (Name, Role + Tier code, Price/Status pill)
            GameObject infoCol = CreateVerticalBlock("CardInfo", card.transform, 4f);
            SetFlexibleWidth(infoCol, 1f);

            TextMeshProUGUI nameLbl = CreateLabel(infoCol.transform, skin.name, 0f,
                SciFiUiTheme.TextPrimary, 14.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f, VietnameseUiFontUtility.GetDisplayFont());
            nameLbl.textWrappingMode = TextWrappingModes.NoWrap;
            nameLbl.overflowMode = TextOverflowModes.Ellipsis;

            string roleLabel = GameLocalization.LocalizeRoleKey(skin.characterRole);
            GetSkinTierAndEffect(skin.code, skin.characterRole, out string tierLabel, out Color tierColor, out _);
            string tierHex = ColorUtility.ToHtmlStringRGB(tierColor);
            string roleDisplay = $"{roleLabel.ToUpperInvariant()}  •  <color=#{tierHex}>{tierLabel}</color>";
            TextMeshProUGUI roleLbl = CreateLabel(infoCol.transform, roleDisplay, 0f,
                GetRoleBadgeColor(skin.characterRole), 11.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 17f, VietnameseUiFontUtility.GetMonoFont());
            roleLbl.richText = true;
            roleLbl.textWrappingMode = TextWrappingModes.NoWrap;
            roleLbl.overflowMode = TextOverflowModes.Ellipsis;

            string statusText;
            Color statusCol;
            if (skin.equipped)
            {
                statusText = L("● ĐANG MẶC", "● EQUIPPED");
                statusCol = new Color(0.28f, 0.94f, 0.56f, 1f);
            }
            else if (skin.owned)
            {
                statusText = L("✓ ĐÃ SỞ HỮU", "✓ OWNED");
                statusCol = new Color(0.38f, 0.82f, 0.98f, 1f);
            }
            else
            {
                statusText = L($"{skin.price:N0} đ", $"{skin.price:N0} VND");
                statusCol = new Color(0.98f, 0.78f, 0.28f, 1f);
            }

            CreateLabel(infoCol.transform, statusText, 0f, statusCol,
                13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f, VietnameseUiFontUtility.GetSharedFont());

            spawnedSkinCards.Add((skin, bgImg));
            return card;
        }

        private static Color GetSkinCardOutlineColor(bool owned, bool equipped, bool selected)
        {
            if (selected) return new Color(0.96f, 0.34f, 0.38f, 0.96f);
            if (equipped) return new Color(0.25f, 0.88f, 0.50f, 0.72f);
            if (owned) return new Color(0.32f, 0.68f, 0.86f, 0.52f);
            return new Color(0.30f, 0.36f, 0.44f, 0.40f);
        }

        private void OnSkinCardClicked(SkinDto skin)
        {
            if (skin == null) return;
            bool isDoubleClick = string.Equals(lastClickedSkinCode, skin.code, StringComparison.OrdinalIgnoreCase) &&
                                 (Time.unscaledTime - lastClickedSkinTime) <= 0.42f;
            lastClickedSkinCode = skin.code;
            lastClickedSkinTime = Time.unscaledTime;

            SelectStoreSkin(skin);

            if (isDoubleClick && AuthSession.IsLoggedIn && skin.owned && !skin.equipped &&
                (storeManager == null || !storeManager.IsAwaitingPayment))
            {
                backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
                OnEquipSkinClicked(skin.skinId);
            }
        }

        private void SelectStoreSkin(SkinDto skin)
        {
            if (skin == null) return;
            selectedStoreSkinCode = skin.code;
            for (int i = 0; i < spawnedSkinCards.Count; i++)
            {
                var entry = spawnedSkinCards[i];
                bool isSel = string.Equals(entry.skin.code, selectedStoreSkinCode, StringComparison.OrdinalIgnoreCase);
                if (entry.bg != null)
                {
                    SciFiUiTheme.UpdateBorderColor(entry.bg.gameObject, GetSkinCardOutlineColor(entry.skin.owned, entry.skin.equipped, isSel));
                    entry.bg.color = entry.skin.equipped
                        ? new Color(0.055f, 0.16f, 0.12f, 0.96f)
                        : (isSel ? new Color(0.055f, 0.068f, 0.100f, 0.96f) : new Color(0.032f, 0.042f, 0.062f, 0.93f));
                }
            }
            RefreshStorePreviewStage(skin);
        }

        private void RotateStorePreview(int delta)
        {
            storePreviewDirIndex = (storePreviewDirIndex + delta + StoreDirNames.Length) % StoreDirNames.Length;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.Standard);
            ApplyStorePreviewSpriteFrame();
            UpdateStorePreviewToggleVisuals();
        }

        private void ToggleStoreWalkMode()
        {
            storePreviewWalkMode = !storePreviewWalkMode;
            storePreviewAnimTimer = 0f;
            storePreviewWalkFrame = 0;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.Standard);
            ApplyStorePreviewSpriteFrame();
            UpdateStorePreviewToggleVisuals();
        }

        private void ToggleStoreCompareDefault()
        {
            storePreviewCompareDefault = !storePreviewCompareDefault;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.Standard);
            RefreshStorePreviewStage(currentPreviewSkin);
        }

        private void ToggleStoreDarkMode()
        {
            storePreviewDarkMode = !storePreviewDarkMode;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.Standard);
            RefreshStorePreviewStage(currentPreviewSkin);
        }

        private void ApplyStorePreviewSpriteFrame()
        {
            if (storePreviewSpriteImage == null || currentPreviewSkin == null) return;
            Sprite chosen = null;
            if (storePreviewWalkMode)
            {
                Sprite[] frames = GetPreviewRunFrames(currentPreviewSkin.characterRole, storePreviewDirIndex);
                if (frames != null && frames.Length > 0)
                {
                    chosen = frames[storePreviewWalkFrame % frames.Length];
                }
            }
            if (chosen == null)
            {
                chosen = GetPreviewIdleSprite(currentPreviewSkin.characterRole, storePreviewDirIndex);
            }
            if (chosen != null)
            {
                storePreviewSpriteImage.sprite = chosen;
            }
        }

        private void UpdateStorePreviewToggleVisuals()
        {
            Color activeFill = new Color(0.12f, 0.36f, 0.48f, 1f);
            Color compareActiveFill = new Color(0.48f, 0.30f, 0.10f, 1f);
            Color darkActiveFill = new Color(0.28f, 0.14f, 0.48f, 1f);
            Color idleFill = new Color(0.06f, 0.08f, 0.13f, 1f);
            Color activeBorder = new Color(0.32f, 0.86f, 0.96f, 0.88f);
            Color idleBorder = new Color(0.30f, 0.36f, 0.46f, 0.45f);

            if (storeWalkToggleBtn != null && storeWalkToggleBg != null)
            {
                ApplyButtonTint(storeWalkToggleBtn, storeWalkToggleBg, storePreviewWalkMode ? activeFill : idleFill);
                SciFiUiTheme.UpdateBorderColor(storeWalkToggleBtn.gameObject, storePreviewWalkMode ? activeBorder : idleBorder);
                if (storeWalkToggleText != null)
                {
                    storeWalkToggleText.text = storePreviewWalkMode ? L("ĐANG CHẠY", "RUNNING") : L("CHẠY THỬ", "RUN");
                    storeWalkToggleText.color = storePreviewWalkMode ? Color.white : new Color(0.84f, 0.90f, 0.96f, 0.92f);
                }
            }

            if (storeCompareToggleBtn != null && storeCompareToggleBg != null)
            {
                ApplyButtonTint(storeCompareToggleBtn, storeCompareToggleBg, storePreviewCompareDefault ? compareActiveFill : idleFill);
                SciFiUiTheme.UpdateBorderColor(storeCompareToggleBtn.gameObject, storePreviewCompareDefault ? new Color(0.98f, 0.72f, 0.24f, 0.88f) : idleBorder);
                if (storeCompareToggleText != null)
                {
                    storeCompareToggleText.text = storePreviewCompareDefault ? L("XEM SKIN", "VIEW SKIN") : L("SO SÁNH GỐC", "DEFAULT");
                    storeCompareToggleText.color = storePreviewCompareDefault ? Color.white : new Color(0.84f, 0.90f, 0.96f, 0.92f);
                }
            }

            if (storeDarkToggleBtn != null && storeDarkToggleBg != null)
            {
                ApplyButtonTint(storeDarkToggleBtn, storeDarkToggleBg, storePreviewDarkMode ? darkActiveFill : idleFill);
                SciFiUiTheme.UpdateBorderColor(storeDarkToggleBtn.gameObject, storePreviewDarkMode ? new Color(0.76f, 0.44f, 0.98f, 0.88f) : idleBorder);
                if (storeDarkToggleText != null)
                {
                    storeDarkToggleText.text = storePreviewDarkMode ? L("ĐÈN SÁNG", "LIGHTS ON") : L("BÓNG TỐI", "DARK");
                    storeDarkToggleText.color = storePreviewDarkMode ? Color.white : new Color(0.84f, 0.90f, 0.96f, 0.92f);
                }
            }

            if (storeStageDirBadge != null)
            {
                storeStageDirBadge.text = L($"HƯỚNG: {GetLocalizedDirectionName(storePreviewDirIndex)}", $"DIR: {GetLocalizedDirectionName(storePreviewDirIndex)}");
            }

            if (storeStageModeBadge != null)
            {
                if (storePreviewCompareDefault && storePreviewDarkMode)
                {
                    storeStageModeBadge.text = L("BẢN GỐC • TỐI", "DEFAULT • DARK");
                    storeStageModeBadge.gameObject.SetActive(true);
                }
                else if (storePreviewCompareDefault)
                {
                    storeStageModeBadge.text = L("ĐỒ MẶC ĐỊNH", "DEFAULT SUIT");
                    storeStageModeBadge.gameObject.SetActive(true);
                }
                else if (storePreviewDarkMode)
                {
                    storeStageModeBadge.text = L("CHẾ ĐỘ BÓNG TỐI", "DARK PREVIEW");
                    storeStageModeBadge.gameObject.SetActive(true);
                }
                else
                {
                    storeStageModeBadge.gameObject.SetActive(false);
                }
            }
        }

        private void UpdateStorePreviewAnimation()
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2.6f);

            if (storePreviewAuraImage != null && storePreviewAuraImage.enabled)
            {
                float alphaBoost = storePreviewDarkMode ? 1.40f : 1.0f;
                float a = Mathf.Clamp01(currentPreviewBaseAura.a * alphaBoost * Mathf.Lerp(0.82f, 1.18f, pulse));
                storePreviewAuraImage.color = new Color(currentPreviewBaseAura.r, currentPreviewBaseAura.g, currentPreviewBaseAura.b, a);
                float auraScale = Mathf.Lerp(0.95f, 1.05f, pulse);
                storePreviewAuraImage.rectTransform.localScale = new Vector3(auraScale, auraScale, 1f);
            }

            if (storePreviewPedestalImage != null && storePreviewPedestalImage.enabled)
            {
                float pedA = Mathf.Clamp01((storePreviewDarkMode ? 0.54f : 0.36f) * Mathf.Lerp(0.80f, 1.15f, pulse));
                storePreviewPedestalImage.color = new Color(currentPreviewBaseAura.r, currentPreviewBaseAura.g, currentPreviewBaseAura.b, pedA);
            }

            if (storePreviewSpriteImage != null && storePreviewSpriteImage.enabled && currentPreviewSkin != null)
            {
                RectTransform spRt = storePreviewSpriteImage.rectTransform;
                if (storePreviewWalkMode)
                {
                    storePreviewAnimTimer += Time.unscaledDeltaTime;
                    if (storePreviewAnimTimer >= 0.105f)
                    {
                        storePreviewAnimTimer -= 0.105f;
                        storePreviewWalkFrame = (storePreviewWalkFrame + 1) % 8;
                        ApplyStorePreviewSpriteFrame();
                    }
                    float bob = Mathf.Abs(Mathf.Sin(Time.unscaledTime * 9.5f)) * 4f;
                    spRt.anchoredPosition = new Vector2(0f, bob);
                    spRt.localScale = Vector3.one;
                }
                else
                {
                    float breath = 1f + 0.018f * Mathf.Sin(Time.unscaledTime * 2.4f);
                    spRt.anchoredPosition = Vector2.zero;
                    spRt.localScale = new Vector3(breath, breath, 1f);
                }
            }

            if (storeEquipFlashOverlay != null && storeEquipFlashTimer > 0f)
            {
                storeEquipFlashTimer = Mathf.Max(0f, storeEquipFlashTimer - Time.unscaledDeltaTime);
                float t = storeEquipFlashTimer / 0.45f;
                storeEquipFlashOverlay.color = new Color(0.24f, 0.96f, 0.62f, 0.42f * t);
            }

            if (storeManager != null && storeManager.IsAwaitingPayment)
            {
                storePaymentWaitSeconds += Time.unscaledDeltaTime;
                if (lastStorePaymentTick < 0f || storePaymentWaitSeconds - lastStorePaymentTick >= 0.5f)
                {
                    lastStorePaymentTick = storePaymentWaitSeconds;
                    int sec = Mathf.Max(0, Mathf.FloorToInt(storePaymentWaitSeconds));
                    if (storePaymentBanner != null && !storePaymentBanner.activeSelf)
                    {
                        storePaymentBanner.SetActive(true);
                    }
                    if (storePaymentBannerText != null)
                    {
                        storePaymentBannerText.text = L(
                            $"Đang chờ xác nhận PayOS ({sec / 60:00}:{sec % 60:00}) — Hoàn tất trên trình duyệt",
                            $"Awaiting PayOS confirmation ({sec / 60:00}:{sec % 60:00}) — Finish checkout in browser");
                    }
                }
            }
            else if (storePaymentBanner != null && storePaymentBanner.activeSelf)
            {
                storePaymentBanner.SetActive(false);
            }
        }

        private bool HandleStoreKeyboardNavigation(Keyboard kb)
        {
            int delta = 0;
            if (kb.leftArrowKey.wasPressedThisFrame || kb.aKey.wasPressedThisFrame) delta = -1;
            else if (kb.rightArrowKey.wasPressedThisFrame || kb.dKey.wasPressedThisFrame) delta = 1;
            else if (kb.upArrowKey.wasPressedThisFrame || kb.wKey.wasPressedThisFrame) delta = -2;
            else if (kb.downArrowKey.wasPressedThisFrame || kb.sKey.wasPressedThisFrame) delta = 2;

            if (delta != 0)
            {
                int curIdx = 0;
                for (int i = 0; i < spawnedSkinCards.Count; i++)
                {
                    if (string.Equals(spawnedSkinCards[i].skin.code, selectedStoreSkinCode, StringComparison.OrdinalIgnoreCase))
                    {
                        curIdx = i;
                        break;
                    }
                }
                int nextIdx = Mathf.Clamp(curIdx + delta, 0, spawnedSkinCards.Count - 1);
                if (nextIdx != curIdx || currentPreviewSkin == null)
                {
                    SelectStoreSkin(spawnedSkinCards[nextIdx].skin);
                    backdropAudio?.PlayHover();
                }
                return true;
            }

            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
            {
                if (storePreviewActionBtn != null && storePreviewActionBtn.gameObject.activeInHierarchy && storePreviewActionBtn.interactable)
                {
                    storePreviewActionBtn.onClick.Invoke();
                    return true;
                }
            }
            return false;
        }

        private void RefreshStoreHeaderAndBanners()
        {
            List<SkinDto> catalog = storeManager != null ? storeManager.Catalog : null;
            bool signedIn = AuthSession.IsLoggedIn;
            if ((!signedIn) && (catalog == null || catalog.Count == 0))
            {
                catalog = BuildFallbackPreviewCatalog();
            }

            int total = catalog != null ? catalog.Count : 0;
            int owned = 0;
            if (catalog != null && signedIn)
            {
                for (int i = 0; i < catalog.Count; i++)
                {
                    if (catalog[i] != null && catalog[i].owned) owned++;
                }
            }

            if (storeCollectionText != null)
            {
                storeCollectionText.text = signedIn
                    ? L($"ĐÃ SỞ HỮU: {owned}/{total}", $"OWNED: {owned}/{total}")
                    : L($"XEM TRƯỚC: {total} MẪU", $"PREVIEW: {total} OUTFITS");
            }

            if (storeGuestBanner != null)
            {
                storeGuestBanner.SetActive(!signedIn);
            }

            bool awaitingPay = storeManager != null && storeManager.IsAwaitingPayment;
            if (storePaymentBanner != null)
            {
                storePaymentBanner.SetActive(awaitingPay);
                if (awaitingPay && storePaymentBannerText != null)
                {
                    int sec = Mathf.Max(0, Mathf.FloorToInt(storePaymentWaitSeconds));
                    storePaymentBannerText.text = L(
                        $"Đang chờ xác nhận PayOS ({sec / 60:00}:{sec % 60:00}) — Hoàn tất trên trình duyệt",
                        $"Awaiting PayOS confirmation ({sec / 60:00}:{sec % 60:00}) — Finish checkout in browser");
                }
            }

            if (storeReopenPayBtn != null)
            {
                storeReopenPayBtn.gameObject.SetActive(!string.IsNullOrEmpty(lastStoreCheckoutUrl));
            }

            if (storeRefreshBtn != null)
            {
                storeRefreshBtn.interactable = signedIn && !awaitingPay;
            }
        }

        private void RefreshStorePreviewStage(SkinDto skin)
        {
            currentPreviewSkin = skin;
            if (storePreviewNameText == null) return;

            if (skin == null)
            {
                storePreviewNameText.text = L("CHỌN TRANG PHỤC", "SELECT AN OUTFIT");
                if (storePreviewRoleText != null) storePreviewRoleText.text = string.Empty;
                if (storePreviewDescText != null) storePreviewDescText.text = L("Nhấn vào một thẻ bên trái để xem chi tiết.", "Click any outfit card on the left to inspect.");
                if (storePreviewEffectText != null) storePreviewEffectText.text = string.Empty;
                if (storePreviewPriceText != null) storePreviewPriceText.text = string.Empty;
                if (storePreviewSpriteImage != null) storePreviewSpriteImage.enabled = false;
                if (storePreviewAuraImage != null) storePreviewAuraImage.enabled = false;
                if (storePreviewPedestalImage != null) storePreviewPedestalImage.enabled = false;
                if (storePreviewActionBtn != null) storePreviewActionBtn.gameObject.SetActive(false);
                if (storeStageDarkOverlay != null) storeStageDarkOverlay.color = new Color(0f, 0f, 0f, 0f);
                UpdateStorePreviewToggleVisuals();
                return;
            }

            GetSkinVisualStyle(skin.code, skin.characterRole, out Color bodyTint, out Color auraColor, out string flavorDesc);
            GetSkinTierAndEffect(skin.code, skin.characterRole, out string tierLabel, out Color tierColor, out string effectSummary);
            Color roleCol = GetRoleBadgeColor(skin.characterRole);

            if (storePreviewCompareDefault)
            {
                bodyTint = Color.white;
                auraColor = new Color(roleCol.r, roleCol.g, roleCol.b, 0.20f);
            }
            currentPreviewBaseAura = auraColor;

            if (storeStageDarkOverlay != null)
            {
                storeStageDarkOverlay.color = storePreviewDarkMode ? new Color(0.005f, 0.008f, 0.015f, 0.68f) : new Color(0f, 0f, 0f, 0f);
            }
            if (storeStageBgImage != null)
            {
                storeStageBgImage.color = storePreviewDarkMode
                    ? new Color(0.006f, 0.008f, 0.014f, 0.99f)
                    : new Color(0.015f, 0.020f, 0.032f, 0.98f);
            }

            if (storePreviewSpriteImage != null)
            {
                storePreviewSpriteImage.enabled = true;
                ApplyStorePreviewSpriteFrame();
                storePreviewSpriteImage.color = bodyTint;
            }
            if (storePreviewAuraImage != null)
            {
                storePreviewAuraImage.enabled = true;
                float a = storePreviewDarkMode ? Mathf.Clamp01(auraColor.a * 1.45f) : auraColor.a;
                storePreviewAuraImage.color = new Color(auraColor.r, auraColor.g, auraColor.b, a);
            }
            if (storePreviewPedestalImage != null)
            {
                storePreviewPedestalImage.enabled = true;
                storePreviewPedestalImage.color = new Color(auraColor.r, auraColor.g, auraColor.b, storePreviewDarkMode ? 0.52f : 0.36f);
            }

            if (storePreviewRoleText != null)
            {
                string tierHex = ColorUtility.ToHtmlStringRGB(tierColor);
                storePreviewRoleText.richText = true;
                storePreviewRoleText.text = $"{GameLocalization.LocalizeRoleKey(skin.characterRole).ToUpperInvariant()}  •  <color=#{tierHex}>{tierLabel}</color>";
                storePreviewRoleText.color = roleCol;
            }
            storePreviewNameText.text = storePreviewCompareDefault
                ? L($"{skin.name} (So sánh mặc định)", $"{skin.name} (Default)")
                : skin.name;
            if (storePreviewDescText != null) storePreviewDescText.text = flavorDesc;
            if (storePreviewEffectText != null) storePreviewEffectText.text = effectSummary;

            if (storePreviewPriceText != null)
            {
                if (skin.equipped)
                {
                    storePreviewPriceText.text = L("TRẠNG THÁI: ĐANG TRANG BỊ", "STATUS: EQUIPPED");
                    storePreviewPriceText.color = new Color(0.28f, 0.94f, 0.56f, 1f);
                }
                else if (skin.owned)
                {
                    storePreviewPriceText.text = L("TRẠNG THÁI: ĐÃ SỞ HỮU (NHẤN ĐÚP ĐỂ MẶC)", "STATUS: OWNED (DOUBLE-CLICK TO EQUIP)");
                    storePreviewPriceText.color = new Color(0.38f, 0.82f, 0.98f, 1f);
                }
                else
                {
                    storePreviewPriceText.text = L($"GIÁ: {skin.price:N0} VNĐ", $"PRICE: {skin.price:N0} VND");
                    storePreviewPriceText.color = new Color(0.98f, 0.78f, 0.28f, 1f);
                }
            }

            UpdateStorePreviewToggleVisuals();

            if (storePreviewActionBtn != null && storePreviewActionText != null && storePreviewActionBg != null)
            {
                storePreviewActionBtn.gameObject.SetActive(true);
                storePreviewActionBtn.onClick.RemoveAllListeners();
                bool awaitingPay = storeManager != null && storeManager.IsAwaitingPayment;

                if (!AuthSession.IsLoggedIn)
                {
                    storePreviewActionBtn.interactable = true;
                    storePreviewActionText.text = L("ĐĂNG NHẬP ĐỂ MỞ KHÓA", "SIGN IN TO UNLOCK");
                    ApplyButtonTint(storePreviewActionBtn, storePreviewActionBg, new Color(0.24f, 0.28f, 0.38f, 1f));
                    storePreviewActionBtn.onClick.AddListener(() => ShowAuthView(MenuScreenView.Store));
                }
                else if (skin.equipped)
                {
                    storePreviewActionBtn.interactable = false;
                    storePreviewActionText.text = L("ĐANG SỬ DỤNG", "CURRENTLY EQUIPPED");
                    ApplyButtonTint(storePreviewActionBtn, storePreviewActionBg, new Color(0.10f, 0.30f, 0.20f, 1f));
                }
                else if (skin.owned)
                {
                    string skinId = skin.skinId;
                    storePreviewActionBtn.interactable = !awaitingPay;
                    storePreviewActionText.text = L("TRANG BỊ NGAY", "EQUIP OUTFIT");
                    ApplyButtonTint(storePreviewActionBtn, storePreviewActionBg, new Color(0.14f, 0.42f, 0.62f, 1f));
                    storePreviewActionBtn.onClick.AddListener(() => OnEquipSkinClicked(skinId));
                }
                else if (awaitingPay)
                {
                    storePreviewActionBtn.interactable = false;
                    storePreviewActionText.text = L("ĐANG CHỜ THANH TOÁN...", "AWAITING PAYMENT...");
                    ApplyButtonTint(storePreviewActionBtn, storePreviewActionBg, new Color(0.38f, 0.24f, 0.12f, 1f));
                }
                else
                {
                    string skinId = skin.skinId;
                    storePreviewActionBtn.interactable = true;
                    storePreviewActionText.text = L("MUA NGAY", "PURCHASE NOW");
                    ApplyButtonTint(storePreviewActionBtn, storePreviewActionBg, new Color(0.62f, 0.12f, 0.14f, 1f));
                    storePreviewActionBtn.onClick.AddListener(() => OnBuySkinClicked(skinId));
                }
            }
        }

        private async void OnRefreshStoreClicked()
        {
            if (storeManager == null || !AuthSession.IsLoggedIn || storeManager.IsAwaitingPayment) return;
            SetStoreStatus(L("Đang đồng bộ lại kho trang phục...", "Syncing armory catalog..."));
            string url = roomManager != null ? roomManager.BackendUrl : RoomManager.DefaultOnlineBackendUrl;
            await storeManager.RefreshCatalogAsync(url);
            RefreshStoreHeaderAndBanners();
        }

        private void OnReopenStoreCheckoutClicked()
        {
            if (string.IsNullOrWhiteSpace(lastStoreCheckoutUrl)) return;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.Standard);
            Application.OpenURL(lastStoreCheckoutUrl);
        }

        private void OnCancelStorePaymentClicked()
        {
            if (storeManager == null) return;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            storeManager.CancelAwaitingPayment();
            lastStoreCheckoutUrl = null;
            storePaymentWaitSeconds = 0f;
            lastStorePaymentTick = -1f;
            RefreshStoreHeaderAndBanners();
            SetStoreStatus(L("Đã hủy chờ xác nhận thanh toán.", "Cancelled payment confirmation wait."));
            RebuildStoreList();
        }

        private async void OnBuySkinClicked(string skinId)
        {
            if (storeManager == null || storeManager.IsAwaitingPayment) return;
            SetStoreStatus(L("Đang tạo đơn thanh toán...", "Creating checkout order..."));
            string backendUrl = roomManager != null ? roomManager.BackendUrl : RoomManager.DefaultOnlineBackendUrl;
            await storeManager.CheckoutAsync(skinId, backendUrl);
            RefreshStoreHeaderAndBanners();
        }

        private async void OnEquipSkinClicked(string skinId)
        {
            if (storeManager == null) return;
            SetStoreStatus(L("Đang trang bị trang phục...", "Equipping outfit..."));
            await storeManager.EquipAsync(skinId);
        }

        private void SetStoreStatus(string message)
        {
            if (storeStatusText == null) return;
            bool hasMsg = !string.IsNullOrEmpty(message);
            storeStatusText.text = message ?? string.Empty;
            storeStatusText.gameObject.SetActive(hasMsg);
            if (storePanel != null && storePanel.activeInHierarchy)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(storePanel.GetComponent<RectTransform>());
            }
        }

        private void ShowStorePlaceholderRow(string text)
        {
            ClearSpawnedSkinRows();
            if (storeEmptyStateText != null)
            {
                storeEmptyStateText.text = text ?? string.Empty;
                storeEmptyStateText.gameObject.SetActive(!string.IsNullOrEmpty(text));
            }
            RefreshStoreHeaderAndBanners();
            RefreshStorePreviewStage(null);
        }

        private void SetStoreFilter(string roleKey)
        {
            selectedStoreRoleFilter = string.IsNullOrEmpty(roleKey) ? "ALL" : roleKey;
            RefreshStoreFilterTabVisuals();
            RebuildStoreList();
        }

        private void RefreshStoreFilterTabVisuals()
        {
            Color activeCol = new Color(0.58f, 0.09f, 0.11f, 1f);
            Color idleCol = new Color(0.06f, 0.08f, 0.13f, 1f);
            List<SkinDto> catalog = storeManager != null ? storeManager.Catalog : null;

            for (int i = 0; i < storeFilterButtons.Count; i++)
            {
                var item = storeFilterButtons[i];
                bool selected = string.Equals(item.roleKey, selectedStoreRoleFilter, StringComparison.OrdinalIgnoreCase);
                ApplyButtonTint(item.btn, item.bg, selected ? activeCol : idleCol);
                SciFiUiTheme.UpdateBorderColor(item.btn.gameObject, selected
                    ? new Color(0.95f, 0.34f, 0.36f, 0.92f)
                    : new Color(0.32f, 0.42f, 0.54f, 0.42f));

                if (item.equippedDot != null)
                {
                    bool hasEquipped = false;
                    if (AuthSession.IsLoggedIn && catalog != null && !string.Equals(item.roleKey, "ALL", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int c = 0; c < catalog.Count; c++)
                        {
                            SkinDto s = catalog[c];
                            if (s != null && s.equipped && (s.characterRole ?? string.Empty).ToUpperInvariant().Contains(item.roleKey))
                            {
                                hasEquipped = true;
                                break;
                            }
                        }
                    }
                    item.equippedDot.gameObject.SetActive(hasEquipped);
                }
            }
        }

        private void RebuildStoreList()
        {
            ClearSpawnedSkinRows();
            RefreshStoreHeaderAndBanners();
            if (skinListContainer == null) return;
            if (storeEmptyStateText != null) storeEmptyStateText.gameObject.SetActive(false);

            List<SkinDto> catalog = storeManager != null ? storeManager.Catalog : null;
            if ((catalog == null || catalog.Count == 0) && !AuthSession.IsLoggedIn)
            {
                catalog = BuildFallbackPreviewCatalog();
            }

            if (catalog == null || catalog.Count == 0)
            {
                ShowStorePlaceholderRow(L("Hiện chưa có trang phục khả dụng.", "No outfits available yet."));
                return;
            }

            SkinDto matchedSelected = null;
            SkinDto firstEquipped = null;
            SkinDto firstVisible = null;
            int shown = 0;
            for (int i = 0; i < catalog.Count; i++)
            {
                SkinDto skin = catalog[i];
                if (!string.Equals(selectedStoreRoleFilter, "ALL", StringComparison.OrdinalIgnoreCase))
                {
                    string roleUpper = (skin.characterRole ?? string.Empty).ToUpperInvariant();
                    if (!roleUpper.Contains(selectedStoreRoleFilter))
                    {
                        continue;
                    }
                }
                if (firstVisible == null) firstVisible = skin;
                if (firstEquipped == null && skin.equipped) firstEquipped = skin;
                if (matchedSelected == null && !string.IsNullOrEmpty(selectedStoreSkinCode) &&
                    string.Equals(skin.code, selectedStoreSkinCode, StringComparison.OrdinalIgnoreCase))
                {
                    matchedSelected = skin;
                }
                spawnedSkinRows.Add(CreateSkinRow(skin));
                shown++;
            }

            if (shown == 0)
            {
                ShowStorePlaceholderRow(L("Không có trang phục nào thuộc vai trò này.", "No outfits found for this role."));
                return;
            }

            SelectStoreSkin(matchedSelected ?? firstEquipped ?? firstVisible);
        }

        private void HandleStoreCatalogUpdated(List<SkinDto> catalog)
        {
            SetStoreStatus(string.Empty);
            RefreshStoreFilterTabVisuals();
            RefreshStoreHeaderAndBanners();
            RebuildStoreList();
        }

        private void HandleStoreCheckoutStarted(string checkoutUrl)
        {
            lastStoreCheckoutUrl = checkoutUrl;
            storePaymentWaitSeconds = 0f;
            lastStorePaymentTick = -1f;
            RefreshStoreHeaderAndBanners();
            SetStoreStatus(L(
                "Đã mở trang thanh toán PayOS trong trình duyệt. Đang chờ xác nhận...",
                "Opened PayOS checkout in browser. Waiting for confirmation..."));
            if (currentPreviewSkin != null)
            {
                RefreshStorePreviewStage(currentPreviewSkin);
            }
        }

        private void HandleStorePurchaseCompleted(string skinId)
        {
            lastStoreCheckoutUrl = null;
            storePaymentWaitSeconds = 0f;
            lastStorePaymentTick = -1f;
            storeEquipFlashTimer = 0.45f;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            RefreshStoreHeaderAndBanners();
            SetStoreStatus(L("Thanh toán thành công! Trang phục đã được mở khóa và trang bị.",
                "Payment successful! Outfit unlocked and equipped."));
        }

        private void HandleStorePurchaseFailed(string reason)
        {
            lastStoreCheckoutUrl = null;
            storePaymentWaitSeconds = 0f;
            lastStorePaymentTick = -1f;
            RefreshStoreHeaderAndBanners();
            RebuildStoreList();
            SetStoreStatus(reason);
        }

        private void HandleStoreEquipped(string skinId)
        {
            storeEquipFlashTimer = 0.45f;
            backdropAudio?.PlayClick(MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            SetStoreStatus(L("Đã trang bị trang phục.", "Outfit equipped."));
        }

        private void HandleStoreError(string message)
        {
            RefreshStoreHeaderAndBanners();
            SetStoreStatus(message);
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

        private GameObject CreateEmptyPlayerSlotRow(int slotNumber)
        {
            GameObject row = new GameObject($"EmptySlot_{slotNumber}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            row.transform.SetParent(playerListContainer, false);

            LayoutElement rowLe = row.GetComponent<LayoutElement>();
            rowLe.minHeight = 40f;
            rowLe.preferredHeight = 40f;

            row.GetComponent<Image>().color = new Color(0.020f, 0.025f, 0.036f, 0.65f);
            AddOutline(row, new Color(0.24f, 0.30f, 0.38f, 0.24f), 1f);

            HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 4, 4);
            layout.spacing = 10f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childAlignment = TextAnchor.MiddleLeft;

            CreateLabel(row.transform, L($"Vị trí {slotNumber}  •  Đang chờ thành viên...", $"Slot {slotNumber}  •  Waiting for crewmate..."), 0f,
                new Color(0.46f, 0.53f, 0.62f, 0.85f), 13.5f, FontStyles.Italic, TextAlignmentOptions.MidlineLeft, 24f);

            return row;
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
                ? new Color(0.14f, 0.045f, 0.060f, 0.92f)
                : new Color(0.032f, 0.038f, 0.055f, 0.88f);

            AddOutline(row, isLocal
                ? new Color(0.90f, 0.26f, 0.28f, 0.58f)
                : new Color(0.28f, 0.34f, 0.42f, 0.42f), 1f);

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
            string nameStr = isLocal ? L($"{p.displayName} (Bạn)", $"{p.displayName} (You)") : p.displayName;
            TextMeshProUGUI nameLbl = CreateLabel(row.transform, nameStr, 0f,
                isLocal ? new Color(0.98f, 0.68f, 0.70f, 1f) : new Color(0.92f, 0.95f, 0.98f, 1f),
                15f, isLocal ? FontStyles.Bold : FontStyles.Normal);
            nameLbl.textWrappingMode = TextWrappingModes.NoWrap;
            nameLbl.overflowMode = TextOverflowModes.Ellipsis;
            SetFlexibleWidth(nameLbl.gameObject, 1f);

            // Badge Host
            string hostBadge = p.isHost ? L("[CHỦ PHÒNG]", "[HOST]") : string.Empty;
            CreateLabel(row.transform, hostBadge, 120f, new Color(0.98f, 0.76f, 0.22f, 1f),
                12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 24f);

            // Trạng thái Ready
            string readyStr = p.isReady ? L("SẴN SÀNG", "READY") : L("CHƯA SẴN SÀNG", "NOT READY");
            Color readyColor = p.isReady
                ? new Color(0.25f, 0.88f, 0.50f, 1f)
                : new Color(0.56f, 0.64f, 0.73f, 1f);
            CreateLabel(row.transform, readyStr, 118f, readyColor,
                13f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 24f);

            // Nút Mời ra: WF-01 F-01, chỉ Host thấy, và không hiện trên dòng của chính Host
            if (roomManager != null && roomManager.IsHost && !p.isHost)
            {
                string targetId = p.playerId;
                Button kickBtn = CreateStyledButton(row.transform, L("MỜI RA", "KICK"), new Color(0.55f, 0.15f, 0.15f), 74f, 28f, 11f);
                kickBtn.onClick.AddListener(() => OnKickPlayerClicked(targetId));
            }

            return row;
        }

        private void SetBusy(bool busy, string message = "")
        {
            isBusy = busy;
            if (createRoomButton != null) createRoomButton.interactable = !busy;
            if (joinRoomButton != null) joinRoomButton.interactable = !busy;
            if (quickMatchButton != null) quickMatchButton.interactable = !busy;
            if (cancelQueueButton != null) cancelQueueButton.interactable = !busy;
            if (readyButton != null) readyButton.interactable = !busy;
            if (roomPrivacyButton != null) roomPrivacyButton.interactable = !busy && roomManager != null && roomManager.IsHost;
            if (mainRejoinButton != null) mainRejoinButton.interactable = !busy;
            if (onlineRejoinButton != null) onlineRejoinButton.interactable = !busy;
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

        private void ClearErrorMessage()
        {
            if (errorBannerCoroutine != null)
            {
                StopCoroutine(errorBannerCoroutine);
                errorBannerCoroutine = null;
            }
            if (errorBanner != null)
            {
                errorBanner.SetActive(false);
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
            errorBanner.transform.SetAsLastSibling();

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
            string saved = PlayerPrefs.GetString(DisplayNamePrefKey, string.Empty);
            if (string.IsNullOrWhiteSpace(saved))
            {
                saved = AuthSession.IsLoggedIn && !string.IsNullOrWhiteSpace(AuthSession.Username)
                    ? AuthSession.Username
                    : "Survivor_" + UnityEngine.Random.Range(100, 999);
            }
            if (nameInputField != null)
            {
                nameInputField.text = saved;
            }

            RefreshAccountHeaderLabels();
        }

        private void RefreshAccountHeaderLabels()
        {
            bool signedIn = AuthSession.IsLoggedIn;
            bool isGuest = signedIn && !string.IsNullOrWhiteSpace(AuthSession.Username) &&
                           AuthSession.Username.StartsWith("Guest_", StringComparison.OrdinalIgnoreCase);
            if (onlineAccountLabel != null)
            {
                if (!signedIn)
                {
                    onlineAccountLabel.text = L("Chế độ: Ngoại tuyến", "Mode: Offline");
                }
                else if (isGuest)
                {
                    onlineAccountLabel.text = L($"Khách: {AuthSession.Username}  (Tài khoản tạm)", $"Guest: {AuthSession.Username}  (Temporary)");
                }
                else
                {
                    onlineAccountLabel.text = L($"Tài khoản: {AuthSession.Username}", $"Account: {AuthSession.Username}");
                }
            }
            if (mainAccountPillDot != null)
            {
                mainAccountPillDot.color = !signedIn
                    ? new Color(0.95f, 0.68f, 0.24f, 0.96f)
                    : (isGuest ? new Color(0.32f, 0.84f, 0.96f, 0.96f) : SciFiUiTheme.HealthyBarColor);
            }
            if (mainAccountPillText != null)
            {
                if (!signedIn)
                {
                    mainAccountPillText.text = L("Ngoại tuyến  •  Chưa đăng nhập", "Offline  •  Not signed in");
                }
                else if (isGuest)
                {
                    mainAccountPillText.text = L($"Khách: {AuthSession.Username}", $"Guest: {AuthSession.Username}");
                }
                else
                {
                    mainAccountPillText.text = L($"Phi hành đoàn: {AuthSession.Username}", $"Crew: {AuthSession.Username}");
                }
            }
            if (mainAccountPillBtnText != null)
            {
                mainAccountPillBtnText.text = signedIn
                    ? L("ĐỔI TÀI KHOẢN", "SWITCH")
                    : L("ĐĂNG NHẬP", "SIGN IN");
            }
            if (mainFooterAccountBtnText != null)
            {
                mainFooterAccountBtnText.text = signedIn
                    ? L("ĐỔI TÀI KHOẢN", "SWITCH ACCOUNT")
                    : L("ĐĂNG NHẬP", "SIGN IN");
            }
            if (mainFooterText != null)
            {
                mainFooterText.text = signedIn
                    ? L("TRỰC TUYẾN SẴN SÀNG   •   PHIÊN BẢN v1.0", "ONLINE READY   •   VERSION v1.0")
                    : L("CHẾ ĐỘ NGOẠI TUYẾN   •   PHIÊN BẢN v1.0", "OFFLINE MODE   •   VERSION v1.0");
            }
        }

        // ---------------------------------------------------------------- Dựng UI bằng Code Runtime

        private void BuildRuntimeUi()
        {
            if (!VietnameseUiFontUtility.IsValid(runtimeUiFont))
            {
                runtimeUiFont = VietnameseUiFontUtility.GetSharedFont();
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

            // Root dark abyssal base so ultrawide/aspect transitions never show raw scene edges
            Image scrimImg = gameObject.GetComponent<Image>();
            if (scrimImg == null) scrimImg = gameObject.AddComponent<Image>();
            scrimImg.color = new Color(0.010f, 0.013f, 0.020f, 1f);
            scrimImg.raycastTarget = true;

            BuildBackdropLayer();

            // Shared Option 1 Horror Theme across Main Menu & all connected Modals
            Color cardSurface = new Color(0.024f, 0.028f, 0.042f, 0.96f);
            Color subCardSurface = new Color(0.038f, 0.046f, 0.066f, 0.94f);
            Color borderAlert = new Color(0.86f, 0.22f, 0.24f, 0.56f);
            Color borderSubtle = new Color(0.38f, 0.45f, 0.54f, 0.38f);
            Color accentHeader = new Color(0.92f, 0.30f, 0.32f, 1f);
            Color textPrimary = new Color(0.94f, 0.96f, 0.98f, 1f);
            Color textMuted = new Color(0.64f, 0.71f, 0.79f, 1f);

            BuildAuthPanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);
            BuildStorePanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);

            // ================= 0. MAIN MENU SCREEN =================
            BuildMainMenuPanel(accentHeader, textPrimary, textMuted);

            // ================= 1. ONLINE CO-OP MENU PANEL =================
            menuPanel = CreateModalCard("MenuPanel", transform, 650f, cardSurface, borderAlert);

            VerticalLayoutGroup menuLayout = ConfigureVerticalGroup(menuPanel, new RectOffset(24, 24, 20, 18), 10f);

            // Header + Account bar
            GameObject headerBlock = CreateVerticalBlock("HeaderBlock", menuPanel.transform, 3f);
            CreateLabel(headerBlock.transform, L("USS AETHELWULF  •  TRẠM ĐIỀU PHỐI PHI HÀNH ĐOÀN", "USS AETHELWULF  •  CREW DISPATCH TERMINAL"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(headerBlock.transform, L("CHƠI TRỰC TUYẾN (3 ĐẤU 1)", "ONLINE MULTIPLAYER (3V1)"), 0f,
                textPrimary, 23f, FontStyles.Bold, TextAlignmentOptions.Center, 30f);

            GameObject accountRow = new GameObject("OnlineAccountRow", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            accountRow.transform.SetParent(menuPanel.transform, false);
            SciFiUiTheme.ApplyChamferedCard(accountRow,
                new Color(0.032f, 0.044f, 0.068f, 0.94f),
                SciFiUiTheme.BorderCyan,
                2f,
                SciFiUiTheme.AccentCyan);
            LayoutElement accLe = accountRow.GetComponent<LayoutElement>();
            accLe.minHeight = 38f;
            accLe.preferredHeight = 38f;

            HorizontalLayoutGroup accLayout = accountRow.AddComponent<HorizontalLayoutGroup>();
            accLayout.padding = new RectOffset(14, 8, 4, 4);
            accLayout.spacing = 10f;
            accLayout.childControlWidth = true;
            accLayout.childControlHeight = true;
            accLayout.childForceExpandWidth = false;
            accLayout.childForceExpandHeight = false;
            accLayout.childAlignment = TextAnchor.MiddleLeft;

            onlineAccountLabel = CreateLabel(accountRow.transform, L("Tài khoản: ---", "Account: ---"), 0f,
                new Color(0.84f, 0.90f, 0.96f, 1f), 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 24f);
            SetFlexibleWidth(onlineAccountLabel.gameObject, 1f);

            logoutButton = CreateStyledButton(accountRow.transform, L("ĐĂNG XUẤT", "SIGN OUT"),
                new Color(0.24f, 0.08f, 0.10f, 1f), 115f, 28f, 11.5f);
            logoutButton.onClick.AddListener(OnLogoutClicked);

            // Thẻ Chơi Online (Tên + Tạo phòng + Vào phòng + Tìm trận nhanh)
            GameObject onlineCard = CreateSubCard("OnlineSectionCard", menuPanel.transform,
                subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 9f);

            CreateLabel(onlineCard.transform, L("Tên hiển thị trong phòng:", "In-Room Display Name:"), 0f,
                textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);

            nameInputField = CreateInputField(onlineCard.transform, L("Nhập tên hiển thị...", "Enter display name..."), 24, 38f);

            onlineRejoinButton = CreateStyledButton(onlineCard.transform, L("QUAY LẠI TRẬN ĐANG CHƠI", "REJOIN ACTIVE MATCH"),
                new Color(0.10f, 0.42f, 0.48f, 1f), 0f, 40f, 14f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            onlineRejoinButtonText = onlineRejoinButton.GetComponentInChildren<TextMeshProUGUI>();
            onlineRejoinButton.onClick.AddListener(OnRejoinActiveMatchClicked);
            onlineRejoinButton.gameObject.SetActive(false);

            createRoomButton = CreateStyledButton(onlineCard.transform, L("TẠO PHÒNG MỚI (CHỦ PHÒNG)", "CREATE ROOM (HOST)"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 40f, 14.5f);
            createRoomButton.onClick.AddListener(OnCreateRoomClicked);

            // Hàng Vào bằng mã phòng: Input 6 ký tự + nút VÀO PHÒNG cùng 1 hàng cân đối
            GameObject joinRow = new GameObject("JoinCodeRow", typeof(RectTransform), typeof(LayoutElement));
            joinRow.transform.SetParent(onlineCard.transform, false);
            LayoutElement joinRowLe = joinRow.GetComponent<LayoutElement>();
            joinRowLe.minHeight = 40f;
            joinRowLe.preferredHeight = 40f;

            HorizontalLayoutGroup joinLayout = joinRow.AddComponent<HorizontalLayoutGroup>();
            joinLayout.spacing = 10f;
            joinLayout.childControlWidth = true;
            joinLayout.childControlHeight = true;
            joinLayout.childForceExpandWidth = false;
            joinLayout.childForceExpandHeight = false;

            joinCodeInputField = CreateInputField(joinRow.transform, L("MÃ PHÒNG (6 KÝ TỰ)", "ROOM CODE (6 CHARS)"), 6, 40f);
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

            joinRoomButton = CreateStyledButton(joinRow.transform, L("VÀO PHÒNG", "JOIN ROOM"),
                new Color(0.14f, 0.36f, 0.28f, 1f), 145f, 40f, 14f);
            joinRoomButton.onClick.AddListener(OnJoinRoomClicked);

            Button pasteCodeBtn = CreateStyledButton(joinRow.transform, L("DÁN", "PASTE"),
                new Color(0.12f, 0.16f, 0.24f, 1f), 74f, 40f, 12.5f);
            pasteCodeBtn.onClick.AddListener(() =>
            {
                string clip = GUIUtility.systemCopyBuffer;
                if (string.IsNullOrWhiteSpace(clip) || joinCodeInputField == null) return;
                var sb = new System.Text.StringBuilder(6);
                for (int i = 0; i < clip.Length && sb.Length < 6; i++)
                {
                    char c = char.ToUpperInvariant(clip[i]);
                    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    {
                        sb.Append(c);
                    }
                }
                if (sb.Length > 0)
                {
                    joinCodeInputField.text = sb.ToString();
                }
            });

            // WF-01 F-03: ghép trận tự động
            quickMatchButton = CreateStyledButton(onlineCard.transform, L("TÌM TRẬN NHANH", "QUICK MATCH"),
                new Color(0.56f, 0.34f, 0.08f, 1f), 0f, 40f, 14.5f);
            quickMatchButton.onClick.AddListener(OnQuickMatchClicked);

            // Tiện ích báo lỗi nhanh
            Button reportBugButton = CreateStyledButton(onlineCard.transform, L("BÁO LỖI / PHẢN HỒI", "REPORT BUG / FEEDBACK"),
                new Color(0.24f, 0.18f, 0.12f, 1f), 0f, 36f, 13.5f);
            reportBugButton.onClick.AddListener(() =>
            {
                string url = roomManager != null && !string.IsNullOrWhiteSpace(roomManager.BackendUrl)
                    ? roomManager.BackendUrl
                    : RoomManager.DefaultOnlineBackendUrl;
                BugReportUI.Open(url);
            });

            statusText = CreateLabel(menuPanel.transform, string.Empty, 0f,
                new Color(1f, 0.82f, 0.32f, 1f), 13f, FontStyles.Normal, TextAlignmentOptions.Center, 20f);

            Button backToMainBtn = CreateStyledButton(menuPanel.transform, L("← QUAY LẠI MENU CHÍNH", "← BACK TO MAIN MENU"),
                new Color(0.08f, 0.10f, 0.15f, 1f), 0f, 38f, 14f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            backToMainBtn.onClick.AddListener(ShowMainMenuView);

            // ================= 1b. QUEUE PANEL (Tìm trận nhanh) =================
            queuePanel = CreateModalCard("QueuePanel", transform, 520f, cardSurface, borderAlert);
            ConfigureVerticalGroup(queuePanel, new RectOffset(28, 28, 24, 22), 14f);

            GameObject qHdr = CreateVerticalBlock("QueueHeader", queuePanel.transform, 4f);
            CreateLabel(qHdr.transform, L("USS AETHELWULF  •  HỆ THỐNG GHÉP ĐỘI", "USS AETHELWULF  •  MATCHMAKING ARRAY"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(qHdr.transform, L("TÌM TRẬN NHANH", "QUICK MATCH"), 0f,
                textPrimary, 23f, FontStyles.Bold, TextAlignmentOptions.Center, 30f);

            GameObject qCard = CreateSubCard("QueueStatusCard", queuePanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 16, 16), 8f);
            queueStatusText = CreateLabel(qCard.transform, L("Đang quét phi hành đoàn khả dụng...", "Scanning for available crewmates..."), 0f,
                textPrimary, 15f, FontStyles.Bold, TextAlignmentOptions.Center, 48f);

            cancelQueueButton = CreateStyledButton(queuePanel.transform, L("HỦY TÌM TRẬN (ESC)", "CANCEL QUEUE (ESC)"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 42f, 14.5f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            cancelQueueButton.onClick.AddListener(OnCancelQueueClicked);

            queuePanel.SetActive(false);

            // ================= 2. ROOM LOBBY PANEL =================
            roomPanel = CreateModalCard("RoomLobbyPanel", transform, 700f, cardSurface, borderAlert);
            ConfigureVerticalGroup(roomPanel, new RectOffset(22, 22, 18, 16), 9f);

            GameObject roomHeader = CreateVerticalBlock("RoomHeader", roomPanel.transform, 2f);
            CreateLabel(roomHeader.transform, L("USS AETHELWULF  •  PHÒNG CHỜ PHI HÀNH ĐOÀN", "USS AETHELWULF  •  CREW READY ROOM"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(roomHeader.transform, L("CHUẨN BỊ XUẤT KÍCH", "PREPARE FOR DEPLOYMENT"), 0f,
                textPrimary, 21f, FontStyles.Bold, TextAlignmentOptions.Center, 26f);

            // Thẻ mã phòng nổi bật + nút SAO CHÉP
            GameObject codeCard = new GameObject("RoomCodeCard", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            codeCard.transform.SetParent(roomPanel.transform, false);
            codeCard.GetComponent<Image>().color = subCardSurface;
            AddOutline(codeCard, borderSubtle, 1f);
            LayoutElement codeCardLe = codeCard.GetComponent<LayoutElement>();
            codeCardLe.minHeight = 50f;
            codeCardLe.preferredHeight = 50f;

            HorizontalLayoutGroup headerLayout = codeCard.AddComponent<HorizontalLayoutGroup>();
            headerLayout.padding = new RectOffset(14, 10, 6, 6);
            headerLayout.spacing = 10f;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;

            CreateLabel(codeCard.transform, L("MÃ PHÒNG:", "ROOM CODE:"), 110f, textMuted, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 26f);
            roomCodeDisplay = CreateLabel(codeCard.transform, "------", 0f, new Color(0.98f, 0.84f, 0.84f, 1f), 22f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 30f);
            SetFlexibleWidth(roomCodeDisplay.gameObject, 1f);

            roomPrivacyButton = CreateStyledButton(codeCard.transform, L("CÔNG KHAI", "PUBLIC"),
                new Color(0.11f, 0.34f, 0.38f, 1f), 124f, 34f, 11.5f);
            roomPrivacyButtonBg = roomPrivacyButton.GetComponent<Image>();
            roomPrivacyButtonText = roomPrivacyButton.GetComponentInChildren<TextMeshProUGUI>();
            roomPrivacyButton.onClick.AddListener(OnToggleRoomPrivacyClicked);

            copyCodeButton = CreateStyledButton(codeCard.transform, L("SAO CHÉP", "COPY"),
                new Color(0.11f, 0.14f, 0.20f, 1f), 106f, 34f, 12.5f);
            copyButtonText = copyCodeButton.GetComponentInChildren<TextMeshProUGUI>();
            copyCodeButton.onClick.AddListener(OnCopyCodeClicked);

            playerCountText = CreateLabel(roomPanel.transform, L("Thành viên trong phòng: 1/4", "Crew in Room: 1/4"), 0f,
                textMuted, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);

            // Khung danh sách người chơi (4 slot cố định 4x42 + 3x6 + 16 pad = 202px, không bị tràn ở 4 người)
            GameObject listContainer = new GameObject("PlayerListContainer", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            listContainer.transform.SetParent(roomPanel.transform, false);
            listContainer.GetComponent<Image>().color = new Color(0.018f, 0.022f, 0.032f, 0.95f);
            AddOutline(listContainer, borderSubtle, 1f);
            LayoutElement listLe = listContainer.GetComponent<LayoutElement>();
            listLe.minHeight = 204f;
            listLe.preferredHeight = 204f;

            VerticalLayoutGroup listLayout = listContainer.AddComponent<VerticalLayoutGroup>();
            listLayout.padding = new RectOffset(8, 8, 8, 8);
            listLayout.spacing = 6f;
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

            readyButton = CreateStyledButton(actionsRow.transform, L("SẴN SÀNG", "READY"),
                new Color(0.14f, 0.36f, 0.28f, 1f), 0f, 44f, 15f);
            readyButtonBg = readyButton.GetComponent<Image>();
            readyButtonText = readyButton.GetComponentInChildren<TextMeshProUGUI>();
            readyButton.onClick.AddListener(OnReadyToggleClicked);

            startMatchButton = CreateStyledButton(actionsRow.transform, L("BẮT ĐẦU TRẬN", "START MATCH"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 44f, 15f);
            startButtonText = startMatchButton.GetComponentInChildren<TextMeshProUGUI>();
            startMatchButton.onClick.AddListener(OnStartMatchClicked);

            leaveButton = CreateStyledButton(roomPanel.transform, L("RỜI PHÒNG (ESC)", "LEAVE ROOM (ESC)"),
                new Color(0.28f, 0.08f, 0.10f, 1f), 0f, 38f, 14f);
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

            // ================= 4. SOLO SETUP, GUIDE, SETTINGS & QUIT CONFIRM MODALS =================
            BuildSoloSetupPanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);
            BuildGuidePanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);
            BuildSettingsPanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);
            BuildQuitConfirmPanel(cardSurface, subCardSurface, borderAlert, borderSubtle, accentHeader, textPrimary, textMuted);

            // Top-right quick language & audio utility controls shared by Auth & Main Menu
            topUtilityLayer = new GameObject("TopUtilityLayer", typeof(RectTransform));
            topUtilityLayer.transform.SetParent(transform, false);
            RectTransform utilLayerRt = topUtilityLayer.GetComponent<RectTransform>();
            utilLayerRt.anchorMin = Vector2.zero;
            utilLayerRt.anchorMax = Vector2.one;
            utilLayerRt.offsetMin = Vector2.zero;
            utilLayerRt.offsetMax = Vector2.zero;
            BuildQuickLanguageControl(topUtilityLayer.transform);
            BuildQuickMuteControl(topUtilityLayer.transform);
        }

        private void BuildBackdropLayer()
        {
            GameObject artGo = new GameObject("BackdropKeyArt", typeof(RectTransform), typeof(Image), typeof(AspectRatioFitter));
            artGo.transform.SetParent(transform, false);
            backdropArtRect = artGo.GetComponent<RectTransform>();
            backdropArtRect.anchorMin = Vector2.zero;
            backdropArtRect.anchorMax = Vector2.one;
            backdropArtRect.offsetMin = Vector2.zero;
            backdropArtRect.offsetMax = Vector2.zero;

            Image artImg = artGo.GetComponent<Image>();
            Sprite keyArt = Resources.Load<Sprite>("UI/MainMenuKeyArt");
            if (keyArt == null)
            {
                Texture2D tex = Resources.Load<Texture2D>("UI/MainMenuKeyArt");
                if (tex != null)
                {
                    keyArt = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f));
                    runtimeFallbackKeyArtSprite = keyArt;
                }
            }
            artImg.sprite = keyArt;
            artImg.color = keyArt != null ? Color.white : new Color(0.03f, 0.04f, 0.06f, 1f);
            artImg.raycastTarget = false;

            AspectRatioFitter fitter = artGo.GetComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            fitter.aspectRatio = keyArt != null && keyArt.rect.height > 0f
                ? keyArt.rect.width / keyArt.rect.height
                : (16f / 9f);

            // Softened obsidian gradient on the left: retains industrial bulkhead texture while keeping labels crisp
            GameObject gradGo = CreateFullscreenOverlay("LeftReadabilityGradient");
            Image gradImg = gradGo.AddComponent<Image>();
            gradImg.sprite = CreateHorizontalGradientSprite();
            gradImg.type = Image.Type.Simple;
            gradImg.preserveAspect = false;
            gradImg.raycastTarget = false;

            // Radial dark vignette framing corridor + The Shade
            GameObject vigGo = CreateFullscreenOverlay("ScreenVignetteOverlay");
            Image vigImg = vigGo.AddComponent<Image>();
            vigImg.sprite = CreateVignetteSprite();
            vigImg.type = Image.Type.Simple;
            vigImg.preserveAspect = false;
            vigImg.raycastTarget = false;

            // Subtle aged-CRT monitor scanlines
            GameObject scanGo = CreateFullscreenOverlay("ScreenScanlineOverlay");
            RawImage scanImg = scanGo.AddComponent<RawImage>();
            scanImg.texture = CreateScanlineTexture();
            scanImg.color = new Color(0f, 0f, 0f, 0.055f);
            scanImg.uvRect = new Rect(0f, 0f, 1f, 270f);
            scanImg.raycastTarget = false;

            // Right-corridor living atmosphere: parented inside BackdropKeyArt so parallax & aspect scaling never detach glows/sparks/mist
            GameObject glowGo = new GameObject("CorridorThreatGlow", typeof(RectTransform), typeof(Image));
            glowGo.transform.SetParent(artGo.transform, false);
            RectTransform glowRt = glowGo.GetComponent<RectTransform>();
            glowRt.anchorMin = new Vector2(0.58f, 0.28f);
            glowRt.anchorMax = new Vector2(0.90f, 0.84f);
            glowRt.offsetMin = Vector2.zero;
            glowRt.offsetMax = Vector2.zero;
            Image corridorGlowImg = glowGo.GetComponent<Image>();
            corridorGlowImg.sprite = CreateCorridorGlowSprite();
            corridorGlowImg.color = new Color(0.86f, 0.14f, 0.16f, 0.03f);
            corridorGlowImg.raycastTarget = false;

            Sprite fogSprite = CreateCorridorFogSprite();
            RectTransform[] fogRects = new RectTransform[2];
            Image[] fogImgs = new Image[2];
            Vector2[] fogMin = { new Vector2(0.50f, 0.08f), new Vector2(0.58f, 0.14f) };
            Vector2[] fogMax = { new Vector2(0.94f, 0.42f), new Vector2(0.95f, 0.50f) };
            for (int f = 0; f < 2; f++)
            {
                GameObject fogGo = new GameObject($"CorridorFog_{f}", typeof(RectTransform), typeof(Image));
                fogGo.transform.SetParent(artGo.transform, false);
                RectTransform fRt = fogGo.GetComponent<RectTransform>();
                fRt.anchorMin = fogMin[f];
                fRt.anchorMax = fogMax[f];
                fRt.offsetMin = Vector2.zero;
                fRt.offsetMax = Vector2.zero;
                Image fImg = fogGo.GetComponent<Image>();
                fImg.sprite = fogSprite;
                fImg.color = new Color(0.58f, 0.72f, 0.80f, 0.045f);
                fImg.raycastTarget = false;
                fogRects[f] = fRt;
                fogImgs[f] = fImg;
            }

            // Faint electrical flicker matched to exact UV coordinates on MainMenuKeyArt.png
            GameObject wallFlickerGo = new GameObject("WallLightFlicker", typeof(RectTransform), typeof(Image));
            wallFlickerGo.transform.SetParent(artGo.transform, false);
            RectTransform wfRt = wallFlickerGo.GetComponent<RectTransform>();
            wfRt.anchorMin = new Vector2(0.525f, 0.57f);
            wfRt.anchorMax = new Vector2(0.630f, 0.76f);
            wfRt.offsetMin = Vector2.zero;
            wfRt.offsetMax = Vector2.zero;
            Image wallFlickerImg = wallFlickerGo.GetComponent<Image>();
            wallFlickerImg.sprite = corridorGlowImg.sprite;
            wallFlickerImg.color = new Color(0.24f, 0.74f, 0.88f, 0.025f);
            wallFlickerImg.raycastTarget = false;

            GameObject sparkFlickerGo = new GameObject("SparkLightFlicker", typeof(RectTransform), typeof(Image));
            sparkFlickerGo.transform.SetParent(artGo.transform, false);
            RectTransform sfRt = sparkFlickerGo.GetComponent<RectTransform>();
            sfRt.anchorMin = new Vector2(0.590f, 0.22f);
            sfRt.anchorMax = new Vector2(0.680f, 0.36f);
            sfRt.offsetMin = Vector2.zero;
            sfRt.offsetMax = Vector2.zero;
            Image sparkFlickerImg = sparkFlickerGo.GetComponent<Image>();
            sparkFlickerImg.sprite = corridorGlowImg.sprite;
            sparkFlickerImg.color = new Color(0.98f, 0.55f, 0.22f, 0.03f);
            sparkFlickerImg.raycastTarget = false;

            const int moteCount = 24;
            RectTransform[] moteRects = new RectTransform[moteCount];
            Image[] moteImgs = new Image[moteCount];
            float[] moteAlphas = new float[moteCount];
            float[] moteSpeeds = new float[moteCount];
            float[] moteDrifts = new float[moteCount];
            float[] motePhases = new float[moteCount];

            GameObject moteRoot = new GameObject("AmbientDustMotes", typeof(RectTransform));
            moteRoot.transform.SetParent(artGo.transform, false);
            RectTransform mrRt = moteRoot.GetComponent<RectTransform>();
            mrRt.anchorMin = Vector2.zero;
            mrRt.anchorMax = Vector2.one;
            mrRt.offsetMin = Vector2.zero;
            mrRt.offsetMax = Vector2.zero;
            for (int i = 0; i < moteCount; i++)
            {
                bool isWarmEmber = (i % 3 == 0);
                float size = 2.0f + ((i * 7) % 5) * 0.45f;
                GameObject mGo = new GameObject($"Mote_{i}", typeof(RectTransform), typeof(Image));
                mGo.transform.SetParent(moteRoot.transform, false);
                RectTransform mRt = mGo.GetComponent<RectTransform>();
                float ax = 0.46f + (((i * 37) % 100) / 100f) * 0.50f;
                float ay = 0.06f + (((i * 53) % 100) / 100f) * 0.88f;
                mRt.anchorMin = new Vector2(ax, ay);
                mRt.anchorMax = new Vector2(ax, ay);
                mRt.pivot = new Vector2(0.5f, 0.5f);
                mRt.sizeDelta = new Vector2(size, size);

                Image mImg = mGo.GetComponent<Image>();
                mImg.color = isWarmEmber
                    ? new Color(0.98f, 0.52f, 0.24f, 0.45f)
                    : new Color(0.68f, 0.82f, 0.92f, 0.28f);
                mImg.raycastTarget = false;

                moteRects[i] = mRt;
                moteImgs[i] = mImg;
                moteAlphas[i] = isWarmEmber ? 0.48f : 0.24f;
                moteSpeeds[i] = 0.012f + ((i * 19) % 10) * 0.0022f;
                moteDrifts[i] = ((i % 2 == 0) ? 1f : -1f) * (0.002f + (i % 4) * 0.0012f);
                motePhases[i] = i * 1.17f;
            }

            // Modal dimmer overlay (minimal on Main Menu, deeper obsidian when Online / Guide / Settings modal is open)
            GameObject dimGo = CreateFullscreenOverlay("ModalBackdropDimmer");
            backdropDimmer = dimGo.AddComponent<Image>();
            backdropDimmer.color = new Color(0.010f, 0.012f, 0.018f, 0.04f);
            backdropDimmer.raycastTarget = false;

            backdropAudio = GetComponent<MainMenuBackdropAudio>();
            if (backdropAudio == null)
            {
                backdropAudio = gameObject.AddComponent<MainMenuBackdropAudio>();
            }
            backdropAudio.RegisterAtmosphereParticles(moteRects, moteImgs, moteAlphas, moteSpeeds, moteDrifts, motePhases, corridorGlowImg);
            backdropAudio.RegisterEnvironmentMotion(fogRects, fogImgs, wallFlickerImg, sparkFlickerImg, hudStatusPulseDots);
        }

        private GameObject CreateFullscreenOverlay(string name)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return go;
        }

        private Sprite CreateHorizontalGradientSprite()
        {
            const int width = 64;
            runtimeGradientTex = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int x = 0; x < width; x++)
            {
                float t = (float)x / (width - 1);
                float alpha = t < 0.34f
                    ? Mathf.Lerp(0.76f, 0.44f, t / 0.34f)
                    : Mathf.Lerp(0.44f, 0.03f, (t - 0.34f) / 0.66f);
                runtimeGradientTex.SetPixel(x, 0, new Color(0.010f, 0.013f, 0.020f, alpha));
            }
            runtimeGradientTex.Apply();
            runtimeGradientSprite = Sprite.Create(runtimeGradientTex, new Rect(0f, 0f, width, 1f), new Vector2(0.5f, 0.5f));
            return runtimeGradientSprite;
        }

        private Sprite CreateVignetteSprite()
        {
            const int size = 128;
            runtimeVignetteTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            {
                float ny = ((float)y / (size - 1)) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((float)x / (size - 1)) * 2f - 1f;
                    // Slightly elongated horizontally for 16:9 screens
                    float dist = Mathf.Sqrt((nx * nx * 0.78f) + (ny * ny * 1.15f));
                    float edge = Mathf.Clamp01((dist - 0.56f) / 0.78f);
                    float alpha = edge * edge * 0.68f;
                    runtimeVignetteTex.SetPixel(x, y, new Color(0.008f, 0.010f, 0.016f, alpha));
                }
            }
            runtimeVignetteTex.Apply();
            runtimeVignetteSprite = Sprite.Create(runtimeVignetteTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            return runtimeVignetteSprite;
        }

        private Sprite CreateCorridorGlowSprite()
        {
            const int size = 64;
            runtimeCorridorGlowTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            {
                float ny = ((float)y / (size - 1)) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((float)x / (size - 1)) * 2f - 1f;
                    float d = Mathf.Clamp01(Mathf.Sqrt(nx * nx + ny * ny));
                    float alpha = Mathf.Pow(1f - d, 2.2f);
                    runtimeCorridorGlowTex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            runtimeCorridorGlowTex.Apply();
            runtimeCorridorGlowSprite = Sprite.Create(runtimeCorridorGlowTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            return runtimeCorridorGlowSprite;
        }

        private Sprite CreateCorridorFogSprite()
        {
            const int width = 96;
            const int height = 48;
            runtimeFogTex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < height; y++)
            {
                float ny = ((float)y / (height - 1)) * 2f - 1f;
                for (int x = 0; x < width; x++)
                {
                    float nx = ((float)x / (width - 1)) * 2f - 1f;
                    float dist = Mathf.Clamp01(Mathf.Sqrt(nx * nx * 0.9f + ny * ny * 1.15f));
                    float mask = Mathf.Pow(1f - dist, 2.0f);
                    float wisps = 0.72f + 0.28f * Mathf.PerlinNoise(x * 0.09f + 2.3f, y * 0.14f + 5.1f);
                    runtimeFogTex.SetPixel(x, y, new Color(1f, 1f, 1f, mask * wisps));
                }
            }
            runtimeFogTex.Apply();
            runtimeFogSprite = Sprite.Create(runtimeFogTex, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f));
            return runtimeFogSprite;
        }

        private Texture2D CreateScanlineTexture()
        {
            runtimeScanlineTex = new Texture2D(2, 4, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Point
            };
            for (int y = 0; y < 4; y++)
            {
                Color c = y == 0 ? new Color(1f, 1f, 1f, 1f) : new Color(0f, 0f, 0f, 0f);
                runtimeScanlineTex.SetPixel(0, y, c);
                runtimeScanlineTex.SetPixel(1, y, c);
            }
            runtimeScanlineTex.Apply();
            return runtimeScanlineTex;
        }

        private Sprite EnsureHorrorButtonPlateSprite()
        {
            if (runtimeBtnPlateSprite != null) return runtimeBtnPlateSprite;

            const int width = 64;
            runtimeBtnPlateTex = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int x = 0; x < width; x++)
            {
                float t = (float)x / (width - 1);
                float alpha = t < 0.52f
                    ? Mathf.Lerp(1.0f, 0.88f, t / 0.52f)
                    : Mathf.Lerp(0.88f, 0.42f, (t - 0.52f) / 0.48f);
                runtimeBtnPlateTex.SetPixel(x, 0, new Color(1f, 1f, 1f, alpha));
            }
            runtimeBtnPlateTex.Apply();
            runtimeBtnPlateSprite = Sprite.Create(runtimeBtnPlateTex, new Rect(0f, 0f, width, 1f), new Vector2(0.5f, 0.5f));
            return runtimeBtnPlateSprite;
        }

        private Sprite EnsureHorrorHoverSweepSprite()
        {
            if (runtimeHoverSweepSprite != null) return runtimeHoverSweepSprite;

            const int width = 64;
            runtimeHoverSweepTex = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int x = 0; x < width; x++)
            {
                float t = (float)x / (width - 1);
                float alpha = Mathf.Pow(1f - t, 1.55f);
                runtimeHoverSweepTex.SetPixel(x, 0, new Color(1f, 1f, 1f, alpha));
            }
            runtimeHoverSweepTex.Apply();
            runtimeHoverSweepSprite = Sprite.Create(runtimeHoverSweepTex, new Rect(0f, 0f, width, 1f), new Vector2(0.5f, 0.5f));
            return runtimeHoverSweepSprite;
        }

        /// <summary>WF-01 F-01 RF-01: Startup & On-Demand Authentication Screen with Login, Register, Guest & Offline Solo.</summary>
        private void BuildAuthPanel(Color cardSurface, Color subCardSurface, Color borderAlert, Color borderSubtle, Color accentHeader, Color textPrimary, Color textMuted)
        {
            authPanel = CreateModalCard("AuthPanel", transform, 520f, cardSurface, borderAlert);
            ConfigureVerticalGroup(authPanel, new RectOffset(26, 26, 20, 20), 9f);

            GameObject authHdr = CreateVerticalBlock("AuthHeader", authPanel.transform, 4f);
            GameObject authTopBar = new GameObject("AuthHeaderTopBar", typeof(RectTransform), typeof(LayoutElement));
            authTopBar.transform.SetParent(authHdr.transform, false);
            LayoutElement topBarLe = authTopBar.GetComponent<LayoutElement>();
            topBarLe.minHeight = 26f;
            topBarLe.preferredHeight = 26f;
            HorizontalLayoutGroup topBarHlg = authTopBar.AddComponent<HorizontalLayoutGroup>();
            topBarHlg.spacing = 8f;
            topBarHlg.childControlWidth = true;
            topBarHlg.childControlHeight = true;
            topBarHlg.childForceExpandWidth = false;
            topBarHlg.childForceExpandHeight = false;
            topBarHlg.childAlignment = TextAnchor.MiddleLeft;

            TextMeshProUGUI authEyebrow = CreateLabel(authTopBar.transform, L("USS AETHELWULF  •  XÁC THỰC PHI HÀNH ĐOÀN", "USS AETHELWULF  •  CREW AUTHENTICATION"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f, VietnameseUiFontUtility.GetMonoFont());
            SetFlexibleWidth(authEyebrow.gameObject, 1f);

            Button authSkipBtn = CreateStyledButton(authTopBar.transform, L("BỎ QUA [ESC]", "SKIP [ESC]"),
                new Color(0.11f, 0.14f, 0.21f, 0.95f), 116f, 26f, 11.5f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            authSkipBtn.onClick.AddListener(ShowMainMenuView);

            CreateLabel(authHdr.transform, "THE LAST SIGNAL", 0f,
                textPrimary, 25f, FontStyles.Bold, TextAlignmentOptions.Center, 32f);

            // Chuyển nhanh Đăng nhập / Đăng ký
            GameObject tabRow = new GameObject("AuthModeTabRow", typeof(RectTransform), typeof(LayoutElement));
            tabRow.transform.SetParent(authPanel.transform, false);
            LayoutElement tabLe = tabRow.GetComponent<LayoutElement>();
            tabLe.minHeight = 36f;
            tabLe.preferredHeight = 36f;
            HorizontalLayoutGroup tabLayout = tabRow.AddComponent<HorizontalLayoutGroup>();
            tabLayout.spacing = 8f;
            tabLayout.childControlWidth = true;
            tabLayout.childControlHeight = true;
            tabLayout.childForceExpandWidth = true;
            tabLayout.childForceExpandHeight = false;

            authLoginTabBtn = CreateStyledButton(tabRow.transform, L("ĐĂNG NHẬP", "SIGN IN"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 36f, 13.5f);
            authLoginTabBg = authLoginTabBtn.GetComponent<Image>();
            authLoginTabUnderline = CreateAuthTabUnderline(authLoginTabBtn.transform, "LoginUnderline");
            authLoginTabBtn.onClick.AddListener(() => SetAuthMode(false));

            authRegisterTabBtn = CreateStyledButton(tabRow.transform, L("ĐĂNG KÝ", "REGISTER"),
                new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 36f, 13.5f);
            authRegisterTabBg = authRegisterTabBtn.GetComponent<Image>();
            authRegisterTabUnderline = CreateAuthTabUnderline(authRegisterTabBtn.transform, "RegisterUnderline");
            authRegisterTabBtn.onClick.AddListener(() => SetAuthMode(true));

            GameObject formCard = CreateSubCard("AuthFormCard", authPanel.transform,
                SciFiUiTheme.SubCardBgDark, new Color(0.24f, 0.44f, 0.60f, 0.42f), new RectOffset(16, 16, 12, 12), 7f);
            SciFiUiTheme.ApplyChamferedCard(formCard,
                SciFiUiTheme.SubCardBgDark,
                new Color(0.24f, 0.44f, 0.60f, 0.44f),
                2f,
                new Color(0.24f, 0.80f, 0.96f, 0.85f));

            CreateLabel(formCard.transform, L("Tên đăng nhập:", "Username:"), 0f,
                textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            authUsernameField = CreateInputField(formCard.transform, L("Tên đăng nhập (3–64 ký tự)...", "Username (3–64 chars)..."), 64, 38f);
            authUsernameField.onSubmit.AddListener(_ => OnAuthSubmitClicked());

            authEmailBlock = CreateVerticalBlock("AuthEmailBlock", formCard.transform, 4f);
            CreateLabel(authEmailBlock.transform, L("Email:", "Email:"), 0f,
                textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            authEmailField = CreateInputField(authEmailBlock.transform, L("email@example.com", "you@example.com"), 255, 38f);
            authEmailField.onSubmit.AddListener(_ => OnAuthSubmitClicked());

            CreateLabel(formCard.transform, L("Mật khẩu:", "Password:"), 0f,
                textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            GameObject passRow = new GameObject("AuthPasswordRow", typeof(RectTransform), typeof(LayoutElement));
            passRow.transform.SetParent(formCard.transform, false);
            LayoutElement passRowLe = passRow.GetComponent<LayoutElement>();
            passRowLe.minHeight = 38f;
            passRowLe.preferredHeight = 38f;
            HorizontalLayoutGroup passLayout = passRow.AddComponent<HorizontalLayoutGroup>();
            passLayout.spacing = 8f;
            passLayout.childControlWidth = true;
            passLayout.childControlHeight = true;
            passLayout.childForceExpandWidth = false;
            passLayout.childForceExpandHeight = false;

            authPasswordField = CreateInputField(passRow.transform, L("Mật khẩu (tối thiểu 8 ký tự)...", "Password (min 8 chars)..."), 72, 38f, isPassword: true);
            SetFlexibleWidth(authPasswordField.gameObject, 1f);
            authPasswordField.onSubmit.AddListener(_ => OnAuthSubmitClicked());

            showAuthPassword = false;
            authShowPassBtn = CreateStyledButton(passRow.transform, L("HIỆN", "SHOW"),
                new Color(0.10f, 0.13f, 0.20f, 1f), 74f, 38f, 12f);
            authShowPassBtnText = authShowPassBtn.GetComponentInChildren<TextMeshProUGUI>();
            authShowPassBtn.onClick.AddListener(OnToggleAuthPasswordVisibility);

            authConfirmPasswordBlock = CreateVerticalBlock("AuthConfirmPassBlock", formCard.transform, 4f);
            CreateLabel(authConfirmPasswordBlock.transform, L("Xác nhận mật khẩu:", "Confirm Password:"), 0f,
                textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            authConfirmPasswordField = CreateInputField(authConfirmPasswordBlock.transform, L("Nhập lại mật khẩu...", "Re-enter password..."), 72, 38f, isPassword: true);
            authConfirmPasswordField.onSubmit.AddListener(_ => OnAuthSubmitClicked());

            authSubmitButton = CreateStyledButton(formCard.transform, L("ĐĂNG NHẬP", "SIGN IN"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 40f, 14.5f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            authSubmitBtnText = authSubmitButton.GetComponentInChildren<TextMeshProUGUI>();
            authSubmitButton.onClick.AddListener(OnAuthSubmitClicked);

            authStatusText = CreateLabel(authPanel.transform, string.Empty, 0f,
                new Color(1f, 0.72f, 0.34f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.Center, 0f);
            authStatusText.textWrappingMode = TextWrappingModes.Normal;
            authStatusText.gameObject.SetActive(false);

            CreateDividerWithLabel(authPanel.transform, L("HOẶC TIẾP TỤC NHANH", "OR QUICK CONTINUE"), textMuted);

            // Hàng 2 cột gọn gàng: Chơi ngay bằng Khách (Online tạm) | Chơi đơn Ngoại tuyến (Bỏ qua Auth)
            GameObject quickEntryRow = new GameObject("AuthQuickEntryRow", typeof(RectTransform), typeof(LayoutElement));
            quickEntryRow.transform.SetParent(authPanel.transform, false);
            LayoutElement qeLe = quickEntryRow.GetComponent<LayoutElement>();
            qeLe.minHeight = 42f;
            qeLe.preferredHeight = 42f;
            HorizontalLayoutGroup qeLayout = quickEntryRow.AddComponent<HorizontalLayoutGroup>();
            qeLayout.spacing = 10f;
            qeLayout.childControlWidth = true;
            qeLayout.childControlHeight = true;
            qeLayout.childForceExpandWidth = true;
            qeLayout.childForceExpandHeight = false;

            guestButton = CreateStyledButton(quickEntryRow.transform, L("KHÁCH (VÀO NHANH)", "GUEST (QUICK PLAY)"),
                new Color(0.11f, 0.38f, 0.34f, 1f), 0f, 42f, 13f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            guestButton.onClick.AddListener(OnPlayAsGuestClicked);

            offlineSoloButton = CreateStyledButton(quickEntryRow.transform, L("CHƠI ĐƠN NGOẠI TUYẾN →", "OFFLINE SOLO →"),
                new Color(0.11f, 0.15f, 0.22f, 1f), 0f, 42f, 13f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            offlineSoloButton.onClick.AddListener(OnOfflineSoloEntryClicked);

            CreateLabel(authPanel.transform,
                L("Khách tạo phiên tạm để chơi Online ngay • Ngoại tuyến vào thẳng chế độ đơn", "Guest creates an instant Online session • Offline jumps straight to Solo"),
                0f, textMuted, 11.5f, FontStyles.Italic, TextAlignmentOptions.Center, 17f);

            SetAuthMode(false);
            authPanel.SetActive(false);
        }

        private static Image CreateAuthTabUnderline(Transform parent, string name)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.08f, 0f);
            rt.anchorMax = new Vector2(0.92f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(0f, 3f);
            Image img = go.GetComponent<Image>();
            img.color = new Color(0.96f, 0.26f, 0.28f, 0f);
            img.raycastTarget = false;
            return img;
        }

        /// <summary>WF-01 F-04: skin catalog - dark horror 2-column armory with live interactive spotlight stage.</summary>
        private void BuildStorePanel(Color cardSurface, Color subCardSurface, Color borderAlert, Color borderSubtle, Color accentHeader, Color textPrimary, Color textMuted)
        {
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            storePanel = CreateModalCard("StorePanel", transform, 1012f, cardSurface, borderAlert);
            ConfigureVerticalGroup(storePanel, new RectOffset(24, 24, 18, 18), 8f);

            GameObject storeHdr = CreateVerticalBlock("StoreHeader", storePanel.transform, 2f);
            GameObject hdrTopRow = new GameObject("StoreHeaderTopRow", typeof(RectTransform), typeof(LayoutElement));
            hdrTopRow.transform.SetParent(storeHdr.transform, false);
            LayoutElement hdrTopLe = hdrTopRow.GetComponent<LayoutElement>();
            hdrTopLe.minHeight = 26f;
            hdrTopLe.preferredHeight = 26f;
            HorizontalLayoutGroup hdrTopHlg = hdrTopRow.AddComponent<HorizontalLayoutGroup>();
            hdrTopHlg.spacing = 10f;
            hdrTopHlg.childControlWidth = true;
            hdrTopHlg.childControlHeight = true;
            hdrTopHlg.childForceExpandWidth = false;
            hdrTopHlg.childForceExpandHeight = false;
            hdrTopHlg.childAlignment = TextAnchor.MiddleLeft;

            TextMeshProUGUI storeEyebrow = CreateLabel(hdrTopRow.transform, L("USS AETHELWULF  •  KHO TRANG BỊ PHI HÀNH ĐOÀN", "USS AETHELWULF  •  CREW ARMORY"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f, monoFont);
            storeEyebrow.characterSpacing = 1.1f;
            SetFlexibleWidth(storeEyebrow.gameObject, 1f);

            storeCollectionText = CreateLabel(hdrTopRow.transform, L("ĐÃ SỞ HỮU: 0/4", "OWNED: 0/4"), 0f,
                SciFiUiTheme.AccentCyan, 12f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 18f, monoFont);
            storeCollectionText.textWrappingMode = TextWrappingModes.NoWrap;

            storeRefreshBtn = CreateStyledButton(hdrTopRow.transform, L("↻ LÀM MỚI", "↻ REFRESH"),
                new Color(0.10f, 0.14f, 0.22f, 0.96f), 106f, 26f, 11.5f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            storeRefreshBtn.onClick.AddListener(OnRefreshStoreClicked);

            CreateLabel(storeHdr.transform, L("KHO TRANG PHỤC", "OUTFIT STORE"), 0f,
                textPrimary, 24f, FontStyles.Bold, TextAlignmentOptions.Center, 30f, displayFont);

            // Guest / Offline Preview Banner
            storeGuestBanner = new GameObject("StoreGuestBanner", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            storeGuestBanner.transform.SetParent(storePanel.transform, false);
            LayoutElement gbLe = storeGuestBanner.GetComponent<LayoutElement>();
            gbLe.minHeight = 34f;
            gbLe.preferredHeight = 34f;
            SciFiUiTheme.ApplyChamferedCard(storeGuestBanner,
                new Color(0.055f, 0.085f, 0.135f, 0.92f),
                SciFiUiTheme.BorderCyan,
                0f);
            HorizontalLayoutGroup gbHlg = storeGuestBanner.AddComponent<HorizontalLayoutGroup>();
            gbHlg.padding = new RectOffset(14, 10, 4, 4);
            gbHlg.spacing = 10f;
            gbHlg.childControlWidth = true;
            gbHlg.childControlHeight = true;
            gbHlg.childForceExpandWidth = false;
            gbHlg.childForceExpandHeight = false;
            gbHlg.childAlignment = TextAnchor.MiddleLeft;

            TextMeshProUGUI gbLabel = CreateLabel(storeGuestBanner.transform,
                L("Đang xem trước • Đăng nhập hoặc vào bằng Khách để sở hữu & trang bị.", "Preview Mode • Sign in or play as Guest to own & equip outfits."), 0f,
                new Color(0.84f, 0.92f, 0.98f, 0.96f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            SetFlexibleWidth(gbLabel.gameObject, 1f);
            Button gbLoginBtn = CreateStyledButton(storeGuestBanner.transform, L("ĐĂNG NHẬP", "SIGN IN"),
                new Color(0.14f, 0.42f, 0.58f, 1f), 116f, 26f, 11.5f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            gbLoginBtn.onClick.AddListener(() => ShowAuthView(MenuScreenView.Store));
            storeGuestBanner.SetActive(false);

            // Active PayOS Payment Status Banner (with Reopen + Cancel)
            storePaymentBanner = new GameObject("StorePaymentBanner", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            storePaymentBanner.transform.SetParent(storePanel.transform, false);
            LayoutElement pbLe = storePaymentBanner.GetComponent<LayoutElement>();
            pbLe.minHeight = 36f;
            pbLe.preferredHeight = 36f;
            SciFiUiTheme.ApplyChamferedCard(storePaymentBanner,
                new Color(0.14f, 0.095f, 0.032f, 0.95f),
                new Color(0.98f, 0.72f, 0.24f, 0.84f),
                2f,
                SciFiUiTheme.AccentAmber);
            HorizontalLayoutGroup pbHlg = storePaymentBanner.AddComponent<HorizontalLayoutGroup>();
            pbHlg.padding = new RectOffset(14, 10, 4, 4);
            pbHlg.spacing = 8f;
            pbHlg.childControlWidth = true;
            pbHlg.childControlHeight = true;
            pbHlg.childForceExpandWidth = false;
            pbHlg.childForceExpandHeight = false;
            pbHlg.childAlignment = TextAnchor.MiddleLeft;

            storePaymentBannerText = CreateLabel(storePaymentBanner.transform,
                L("Đang chờ xác nhận PayOS (00:00)...", "Awaiting PayOS confirmation (00:00)..."), 0f,
                new Color(1.0f, 0.88f, 0.56f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            SetFlexibleWidth(storePaymentBannerText.gameObject, 1f);

            storeReopenPayBtn = CreateStyledButton(storePaymentBanner.transform, L("MỞ LẠI PAYOS", "REOPEN PAYOS"),
                new Color(0.16f, 0.44f, 0.56f, 1f), 124f, 26f, 11f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            storeReopenPayBtn.onClick.AddListener(OnReopenStoreCheckoutClicked);

            storeCancelPayBtn = CreateStyledButton(storePaymentBanner.transform, L("HỦY CHỜ", "CANCEL"),
                new Color(0.46f, 0.11f, 0.14f, 1f), 88f, 26f, 11f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            storeCancelPayBtn.onClick.AddListener(OnCancelStorePaymentClicked);
            storePaymentBanner.SetActive(false);

            // Filter theo vai trò (viền vát SciFiUiTheme + chấm báo vai trò đang mặc skin)
            GameObject filterRow = new GameObject("StoreFilterRow", typeof(RectTransform), typeof(LayoutElement));
            filterRow.transform.SetParent(storePanel.transform, false);
            LayoutElement fLe = filterRow.GetComponent<LayoutElement>();
            fLe.minHeight = 34f;
            fLe.preferredHeight = 34f;
            HorizontalLayoutGroup fLayout = filterRow.AddComponent<HorizontalLayoutGroup>();
            fLayout.spacing = 6f;
            fLayout.childControlWidth = true;
            fLayout.childControlHeight = true;
            fLayout.childForceExpandWidth = true;

            storeFilterButtons.Clear();
            (string key, string vi, string en)[] filters =
            {
                ("ALL", "TẤT CẢ", "ALL"),
                ("ENGINEER", "KỸ SƯ", "ENGINEER"),
                ("DRONE", "DRONE", "DRONE"),
                ("LOGISTICS", "HẬU CẦN", "LOGISTICS"),
                ("SHADE", "THE SHADE", "THE SHADE")
            };
            for (int i = 0; i < filters.Length; i++)
            {
                string key = filters[i].key;
                Button fBtn = CreateStyledButton(filterRow.transform, L(filters[i].vi, filters[i].en),
                    new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 34f, 13f);
                TextMeshProUGUI fTxt = fBtn.GetComponentInChildren<TextMeshProUGUI>();
                if (fTxt != null)
                {
                    fTxt.enableAutoSizing = true;
                    fTxt.fontSizeMin = 11f;
                    fTxt.fontSizeMax = 13f;
                    fTxt.textWrappingMode = TextWrappingModes.NoWrap;
                }
                Image fBg = fBtn.GetComponent<Image>();
                SciFiUiTheme.ApplyBeveledControl(fBtn.gameObject, fBg.color, new Color(0.32f, 0.42f, 0.54f, 0.42f));

                GameObject eqDotGo = new GameObject("EquippedRoleDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                eqDotGo.transform.SetParent(fBtn.transform, false);
                eqDotGo.GetComponent<LayoutElement>().ignoreLayout = true;
                RectTransform eqDotRt = eqDotGo.GetComponent<RectTransform>();
                eqDotRt.anchorMin = new Vector2(1f, 1f);
                eqDotRt.anchorMax = new Vector2(1f, 1f);
                eqDotRt.pivot = new Vector2(1f, 1f);
                eqDotRt.anchoredPosition = new Vector2(-8f, -7f);
                eqDotRt.sizeDelta = new Vector2(7f, 7f);
                Image eqDotImg = eqDotGo.GetComponent<Image>();
                eqDotImg.color = SciFiUiTheme.HealthyBarColor;
                eqDotImg.raycastTarget = false;
                eqDotGo.SetActive(false);

                storeFilterButtons.Add((key, fBtn, fBg, eqDotImg));
                fBtn.onClick.AddListener(() => SetStoreFilter(key));
            }
            RefreshStoreFilterTabVisuals();

            storeStatusText = CreateLabel(storePanel.transform, string.Empty, 0f,
                new Color(1f, 0.82f, 0.32f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.Center, 0f);
            storeStatusText.textWrappingMode = TextWrappingModes.Normal;
            storeStatusText.gameObject.SetActive(false);

            // Two-column Armory layout: Grid Cards (Left) + Live Interactive Preview Stage (Right)
            GameObject storeBody = new GameObject("StoreBody", typeof(RectTransform), typeof(LayoutElement));
            storeBody.transform.SetParent(storePanel.transform, false);
            LayoutElement bodyLe = storeBody.GetComponent<LayoutElement>();
            bodyLe.minHeight = 432f;
            bodyLe.preferredHeight = 432f;
            HorizontalLayoutGroup bodyLayout = storeBody.AddComponent<HorizontalLayoutGroup>();
            bodyLayout.spacing = 14f;
            bodyLayout.childControlWidth = true;
            bodyLayout.childControlHeight = true;
            bodyLayout.childForceExpandWidth = false;
            bodyLayout.childForceExpandHeight = true;

            GameObject scrollGo = new GameObject("SkinScrollView", typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            scrollGo.transform.SetParent(storeBody.transform, false);
            SciFiUiTheme.ApplyChamferedCard(scrollGo, subCardSurface, borderSubtle, 0f);
            LayoutElement scrollLe = scrollGo.GetComponent<LayoutElement>();
            scrollLe.minWidth = 592f;
            scrollLe.preferredWidth = 592f;
            scrollLe.flexibleWidth = 1f;

            GameObject viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            RectTransform viewportRect = viewportGo.GetComponent<RectTransform>();
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.offsetMin = Vector2.zero;
            viewportRect.offsetMax = Vector2.zero;

            GameObject contentGo = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);
            RectTransform contentRect = contentGo.GetComponent<RectTransform>();
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(1f, 1f);
            contentRect.pivot = new Vector2(0.5f, 1f);
            contentRect.anchoredPosition = Vector2.zero;
            contentRect.sizeDelta = Vector2.zero;

            GridLayoutGroup contentGrid = contentGo.GetComponent<GridLayoutGroup>();
            contentGrid.padding = new RectOffset(10, 10, 10, 10);
            contentGrid.spacing = new Vector2(10f, 10f);
            contentGrid.cellSize = new Vector2(276f, 114f);
            contentGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            contentGrid.constraintCount = 2;
            contentGrid.startCorner = GridLayoutGroup.Corner.UpperLeft;
            contentGrid.startAxis = GridLayoutGroup.Axis.Horizontal;
            contentGrid.childAlignment = TextAnchor.UpperLeft;

            ContentSizeFitter contentFitter = contentGo.GetComponent<ContentSizeFitter>();
            contentFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect scrollRect = scrollGo.GetComponent<ScrollRect>();
            scrollRect.content = contentRect;
            scrollRect.viewport = viewportRect;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;

            skinListContainer = contentGo.transform;

            // Empty / Loading centered overlay inside SkinScrollView (avoids disturbing GridLayoutGroup)
            storeEmptyStateText = CreateLabel(scrollGo.transform, string.Empty, 0f,
                textMuted, 13.5f, FontStyles.Italic, TextAlignmentOptions.Center, 60f);
            RectTransform emptyRt = storeEmptyStateText.GetComponent<RectTransform>();
            emptyRt.anchorMin = new Vector2(0.08f, 0.25f);
            emptyRt.anchorMax = new Vector2(0.92f, 0.75f);
            emptyRt.offsetMin = Vector2.zero;
            emptyRt.offsetMax = Vector2.zero;
            storeEmptyStateText.textWrappingMode = TextWrappingModes.Normal;
            storeEmptyStateText.gameObject.SetActive(false);

            // Right Column: Live Interactive Character Spotlight Preview Stage
            GameObject previewCard = CreateSubCard("StorePreviewStage", storeBody.transform,
                subCardSurface, new Color(0.86f, 0.26f, 0.28f, 0.45f), new RectOffset(14, 14, 12, 12), 6f);
            LayoutElement prevLe = previewCard.GetComponent<LayoutElement>();
            if (prevLe == null) prevLe = previewCard.AddComponent<LayoutElement>();
            prevLe.minWidth = 358f;
            prevLe.preferredWidth = 358f;
            prevLe.flexibleWidth = 0f;

            CreateLabel(previewCard.transform, L("XEM TRƯỚC TRANG BỊ", "OUTFIT SPOTLIGHT"), 0f,
                accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f, monoFont);

            GameObject stageBox = new GameObject("SpotlightStageBox", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            stageBox.transform.SetParent(previewCard.transform, false);
            LayoutElement sbLe = stageBox.GetComponent<LayoutElement>();
            sbLe.minHeight = 172f;
            sbLe.preferredHeight = 172f;
            SciFiUiTheme.ApplyBeveledControl(stageBox, new Color(0.015f, 0.020f, 0.032f, 0.98f), borderSubtle);
            storeStageBgImage = stageBox.GetComponent<Image>();

            GameObject darkOvGo = new GameObject("StageDarkOverlay", typeof(RectTransform), typeof(Image));
            darkOvGo.transform.SetParent(stageBox.transform, false);
            RectTransform darkOvRt = darkOvGo.GetComponent<RectTransform>();
            darkOvRt.anchorMin = Vector2.zero;
            darkOvRt.anchorMax = Vector2.one;
            darkOvRt.offsetMin = Vector2.zero;
            darkOvRt.offsetMax = Vector2.zero;
            storeStageDarkOverlay = darkOvGo.GetComponent<Image>();
            storeStageDarkOverlay.color = new Color(0f, 0f, 0f, 0f);
            storeStageDarkOverlay.raycastTarget = false;

            GameObject auraGo = new GameObject("PreviewAura", typeof(RectTransform), typeof(Image));
            auraGo.transform.SetParent(stageBox.transform, false);
            RectTransform auraRt = auraGo.GetComponent<RectTransform>();
            auraRt.anchorMin = new Vector2(0.15f, 0.05f);
            auraRt.anchorMax = new Vector2(0.85f, 0.95f);
            auraRt.offsetMin = Vector2.zero;
            auraRt.offsetMax = Vector2.zero;
            storePreviewAuraImage = auraGo.GetComponent<Image>();
            storePreviewAuraImage.sprite = CreateCorridorGlowSprite();
            storePreviewAuraImage.color = new Color(0.32f, 0.74f, 0.92f, 0.45f);
            storePreviewAuraImage.raycastTarget = false;

            GameObject pedGo = new GameObject("SpotlightPedestal", typeof(RectTransform), typeof(Image));
            pedGo.transform.SetParent(stageBox.transform, false);
            RectTransform pedRt = pedGo.GetComponent<RectTransform>();
            pedRt.anchorMin = new Vector2(0.18f, 0.04f);
            pedRt.anchorMax = new Vector2(0.82f, 0.22f);
            pedRt.offsetMin = Vector2.zero;
            pedRt.offsetMax = Vector2.zero;
            storePreviewPedestalImage = pedGo.GetComponent<Image>();
            storePreviewPedestalImage.sprite = CreateCorridorGlowSprite();
            storePreviewPedestalImage.color = new Color(0.38f, 0.70f, 0.88f, 0.34f);
            storePreviewPedestalImage.raycastTarget = false;

            GameObject charGo = new GameObject("PreviewCharacterSprite", typeof(RectTransform), typeof(Image));
            charGo.transform.SetParent(stageBox.transform, false);
            RectTransform chRt = charGo.GetComponent<RectTransform>();
            chRt.anchorMin = new Vector2(0.5f, 0.52f);
            chRt.anchorMax = new Vector2(0.5f, 0.52f);
            chRt.pivot = new Vector2(0.5f, 0.5f);
            chRt.sizeDelta = new Vector2(132f, 132f);
            storePreviewSpriteImage = charGo.GetComponent<Image>();
            storePreviewSpriteImage.preserveAspect = true;
            storePreviewSpriteImage.raycastTarget = false;

            GameObject flashOvGo = new GameObject("EquipFlashOverlay", typeof(RectTransform), typeof(Image));
            flashOvGo.transform.SetParent(stageBox.transform, false);
            RectTransform flashRt = flashOvGo.GetComponent<RectTransform>();
            flashRt.anchorMin = Vector2.zero;
            flashRt.anchorMax = Vector2.one;
            flashRt.offsetMin = Vector2.zero;
            flashRt.offsetMax = Vector2.zero;
            storeEquipFlashOverlay = flashOvGo.GetComponent<Image>();
            storeEquipFlashOverlay.color = new Color(0.24f, 0.96f, 0.62f, 0f);
            storeEquipFlashOverlay.raycastTarget = false;

            // Corner badges on Stage
            storeStageDirBadge = CreateLabel(stageBox.transform, L("HƯỚNG: NAM", "DIR: S"), 0f,
                new Color(0.74f, 0.84f, 0.94f, 0.90f), 10.5f, FontStyles.Bold, TextAlignmentOptions.TopLeft, 16f, monoFont);
            RectTransform dirBadgeRt = storeStageDirBadge.GetComponent<RectTransform>();
            dirBadgeRt.anchorMin = new Vector2(0f, 1f);
            dirBadgeRt.anchorMax = new Vector2(0.55f, 1f);
            dirBadgeRt.pivot = new Vector2(0f, 1f);
            dirBadgeRt.anchoredPosition = new Vector2(8f, -6f);

            storeStageModeBadge = CreateLabel(stageBox.transform, string.Empty, 0f,
                new Color(0.84f, 0.58f, 1.0f, 0.96f), 10.5f, FontStyles.Bold, TextAlignmentOptions.TopRight, 16f, monoFont);
            RectTransform modeBadgeRt = storeStageModeBadge.GetComponent<RectTransform>();
            modeBadgeRt.anchorMin = new Vector2(0.45f, 1f);
            modeBadgeRt.anchorMax = new Vector2(1f, 1f);
            modeBadgeRt.pivot = new Vector2(1f, 1f);
            modeBadgeRt.anchoredPosition = new Vector2(-8f, -6f);
            storeStageModeBadge.gameObject.SetActive(false);

            // Rotate Left / Right buttons on stage edges
            Button rotLeftBtn = CreateStyledButton(stageBox.transform, "◄",
                new Color(0.06f, 0.09f, 0.14f, 0.88f), 28f, 36f, 13f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            RectTransform rlRt = rotLeftBtn.GetComponent<RectTransform>();
            rlRt.anchorMin = new Vector2(0f, 0.5f);
            rlRt.anchorMax = new Vector2(0f, 0.5f);
            rlRt.pivot = new Vector2(0f, 0.5f);
            rlRt.anchoredPosition = new Vector2(6f, 0f);
            rotLeftBtn.onClick.AddListener(() => RotateStorePreview(-1));

            Button rotRightBtn = CreateStyledButton(stageBox.transform, "►",
                new Color(0.06f, 0.09f, 0.14f, 0.88f), 28f, 36f, 13f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            RectTransform rrRt = rotRightBtn.GetComponent<RectTransform>();
            rrRt.anchorMin = new Vector2(1f, 0.5f);
            rrRt.anchorMax = new Vector2(1f, 0.5f);
            rrRt.pivot = new Vector2(1f, 0.5f);
            rrRt.anchoredPosition = new Vector2(-6f, 0f);
            rotRightBtn.onClick.AddListener(() => RotateStorePreview(1));

            // Interactive stage toggles: Chạy thử | So sánh gốc | Bóng tối
            GameObject stageControlsRow = new GameObject("StageControlsRow", typeof(RectTransform), typeof(LayoutElement));
            stageControlsRow.transform.SetParent(previewCard.transform, false);
            LayoutElement scLe = stageControlsRow.GetComponent<LayoutElement>();
            scLe.minHeight = 28f;
            scLe.preferredHeight = 28f;
            HorizontalLayoutGroup scHlg = stageControlsRow.AddComponent<HorizontalLayoutGroup>();
            scHlg.spacing = 6f;
            scHlg.childControlWidth = true;
            scHlg.childControlHeight = true;
            scHlg.childForceExpandWidth = true;

            storeWalkToggleBtn = CreateStyledButton(stageControlsRow.transform, L("CHẠY THỬ", "RUN"),
                new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 28f, 11.5f);
            storeWalkToggleBg = storeWalkToggleBtn.GetComponent<Image>();
            storeWalkToggleText = storeWalkToggleBtn.GetComponentInChildren<TextMeshProUGUI>();
            SciFiUiTheme.ApplyBeveledControl(storeWalkToggleBtn.gameObject, storeWalkToggleBg.color, new Color(0.30f, 0.36f, 0.46f, 0.45f));
            storeWalkToggleBtn.onClick.AddListener(ToggleStoreWalkMode);

            storeCompareToggleBtn = CreateStyledButton(stageControlsRow.transform, L("SO SÁNH GỐC", "DEFAULT"),
                new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 28f, 11.5f);
            storeCompareToggleBg = storeCompareToggleBtn.GetComponent<Image>();
            storeCompareToggleText = storeCompareToggleBtn.GetComponentInChildren<TextMeshProUGUI>();
            SciFiUiTheme.ApplyBeveledControl(storeCompareToggleBtn.gameObject, storeCompareToggleBg.color, new Color(0.30f, 0.36f, 0.46f, 0.45f));
            storeCompareToggleBtn.onClick.AddListener(ToggleStoreCompareDefault);

            storeDarkToggleBtn = CreateStyledButton(stageControlsRow.transform, L("BÓNG TỐI", "DARK"),
                new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 28f, 11.5f);
            storeDarkToggleBg = storeDarkToggleBtn.GetComponent<Image>();
            storeDarkToggleText = storeDarkToggleBtn.GetComponentInChildren<TextMeshProUGUI>();
            SciFiUiTheme.ApplyBeveledControl(storeDarkToggleBtn.gameObject, storeDarkToggleBg.color, new Color(0.30f, 0.36f, 0.46f, 0.45f));
            storeDarkToggleBtn.onClick.AddListener(ToggleStoreDarkMode);

            storePreviewRoleText = CreateLabel(previewCard.transform, string.Empty, 0f,
                accentHeader, 12f, FontStyles.Bold, TextAlignmentOptions.Center, 17f, monoFont);
            storePreviewNameText = CreateLabel(previewCard.transform, L("CHỌN TRANG PHỤC", "SELECT OUTFIT"), 0f,
                textPrimary, 17.5f, FontStyles.Bold, TextAlignmentOptions.Center, 24f, displayFont);
            storePreviewNameText.textWrappingMode = TextWrappingModes.NoWrap;
            storePreviewNameText.overflowMode = TextOverflowModes.Ellipsis;

            storePreviewDescText = CreateLabel(previewCard.transform, string.Empty, 0f,
                textMuted, 12f, FontStyles.Normal, TextAlignmentOptions.Center, 34f);
            storePreviewDescText.textWrappingMode = TextWrappingModes.Normal;

            storePreviewEffectText = CreateLabel(previewCard.transform, string.Empty, 0f,
                new Color(0.61f, 0.85f, 0.94f, 0.95f), 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 32f);
            storePreviewEffectText.textWrappingMode = TextWrappingModes.Normal;

            storePreviewPriceText = CreateLabel(previewCard.transform, string.Empty, 0f,
                new Color(0.98f, 0.78f, 0.28f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.Center, 20f, monoFont);

            storePreviewActionBtn = CreateStyledButton(previewCard.transform, L("CHỌN TRANG PHỤC", "SELECT OUTFIT"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 38f, 13.5f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            storePreviewActionBg = storePreviewActionBtn.GetComponent<Image>();
            storePreviewActionText = storePreviewActionBtn.GetComponentInChildren<TextMeshProUGUI>();
            storePreviewActionBtn.gameObject.SetActive(false);

            Button storeBackBtn = CreateStyledButton(storePanel.transform, L("← QUAY LẠI MENU CHÍNH (ESC)", "← BACK TO MAIN MENU (ESC)"),
                new Color(0.08f, 0.10f, 0.15f, 1f), 0f, 36f, 13.5f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            storeBackBtn.onClick.AddListener(ShowMainMenuView);

            storePanel.SetActive(false);
        }

        private void BuildMainMenuPanel(Color accentCyan, Color textPrimary, Color textMuted)
        {
            mainMenuNavButtons.Clear();
            mainMenuPanel = new GameObject("MainMenuPanel", typeof(RectTransform));
            mainMenuPanel.transform.SetParent(transform, false);
            RectTransform panelRt = mainMenuPanel.GetComponent<RectTransform>();
            panelRt.anchorMin = Vector2.zero;
            panelRt.anchorMax = Vector2.one;
            panelRt.offsetMin = Vector2.zero;
            panelRt.offsetMax = Vector2.zero;

            Color crimsonAlert = new Color(0.92f, 0.22f, 0.24f, 1f);
            Color crimsonGlow = new Color(0.96f, 0.26f, 0.28f, 1f);
            Color boneWhite = new Color(0.95f, 0.97f, 0.99f, 1f);
            Color steelIdle = new Color(0.76f, 0.82f, 0.89f, 0.94f);
            Color steelMuted = new Color(0.62f, 0.69f, 0.77f, 0.90f);

            // Far-left functional ship diagnostic monitor HUD framing the left edge subtly
            BuildLeftTelemetryRuler(mainMenuPanel.transform);

            // Unified Left Command Column (612px compact proportion so right key art & The Shade breathe cleanly)
            GameObject column = new GameObject("CommandColumn", typeof(RectTransform));
            column.transform.SetParent(mainMenuPanel.transform, false);
            RectTransform colRt = column.GetComponent<RectTransform>();
            colRt.anchorMin = new Vector2(0f, 0.5f);
            colRt.anchorMax = new Vector2(0f, 0.5f);
            colRt.pivot = new Vector2(0f, 0.5f);
            colRt.anchoredPosition = new Vector2(106f, 16f);
            colRt.sizeDelta = new Vector2(612f, 0f);

            ContentSizeFitter fitter = column.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            ConfigureVerticalGroup(column, new RectOffset(0, 0, 0, 0), 8f);

            // Beacon distress header row
            GameObject beaconRow = new GameObject("BeaconRow", typeof(RectTransform), typeof(LayoutElement));
            beaconRow.transform.SetParent(column.transform, false);
            LayoutElement brLe = beaconRow.GetComponent<LayoutElement>();
            brLe.minHeight = 22f;
            brLe.preferredHeight = 22f;

            HorizontalLayoutGroup brLayout = beaconRow.AddComponent<HorizontalLayoutGroup>();
            brLayout.spacing = 10f;
            brLayout.childAlignment = TextAnchor.MiddleLeft;
            brLayout.childControlWidth = true;
            brLayout.childControlHeight = true;
            brLayout.childForceExpandWidth = false;
            brLayout.childForceExpandHeight = false;

            GameObject dotGo = new GameObject("SignalDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            dotGo.transform.SetParent(beaconRow.transform, false);
            LayoutElement dotLe = dotGo.GetComponent<LayoutElement>();
            dotLe.minWidth = 10f;
            dotLe.preferredWidth = 10f;
            dotLe.minHeight = 10f;
            dotLe.preferredHeight = 10f;
            dotGo.GetComponent<RectTransform>().localRotation = Quaternion.Euler(0f, 0f, 45f);
            signalPulseDot = dotGo.GetComponent<Image>();
            signalPulseDot.color = crimsonAlert;
            signalPulseDot.raycastTarget = false;

            TextMeshProUGUI beaconLbl = CreateLabel(beaconRow.transform, L("USS AETHELWULF  •  TÍN HIỆU KHẨN 142.8 MHz", "USS AETHELWULF  •  DISTRESS SIGNAL 142.8 MHz"), 0f,
                new Color(0.88f, 0.34f, 0.36f, 0.92f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f, VietnameseUiFontUtility.GetMonoFont());
            beaconLbl.characterSpacing = 1.4f;
            SetFlexibleWidth(beaconLbl.gameObject, 1f);

            // Title with restrained chromatic crimson afterimage + crisp readable Tagline
            GameObject titleBlock = CreateVerticalBlock("TitleBlock", column.transform, 6f);
            GameObject titleStack = new GameObject("TitleStack", typeof(RectTransform), typeof(LayoutElement));
            titleStack.transform.SetParent(titleBlock.transform, false);
            LayoutElement tsLe = titleStack.GetComponent<LayoutElement>();
            tsLe.minHeight = 72f;
            tsLe.preferredHeight = 72f;

            mainTitleAfterimage = CreateStretchedTitleLabel(titleStack.transform, "TitleAfterimage", "THE LAST SIGNAL",
                new Color(0.88f, 0.16f, 0.20f, 0.20f), 62f, new Vector2(-1.5f, 1.0f));
            mainTitleAfterimage.font = VietnameseUiFontUtility.GetDisplayFont();
            mainTitleAfterimage.characterSpacing = 1.8f;
            TextMeshProUGUI titleMain = CreateStretchedTitleLabel(titleStack.transform, "TitleMain", "THE LAST SIGNAL",
                boneWhite, 62f, Vector2.zero);
            titleMain.font = VietnameseUiFontUtility.GetDisplayFont();
            titleMain.characterSpacing = 1.8f;

            CreateLabel(titleBlock.transform, L("Kích hoạt lò phản ứng. Giữ vững lý trí. Sống sót trở về.", "Restart the reactor. Hold your sanity. Survive and escape."), 0f,
                new Color(0.80f, 0.86f, 0.92f, 0.94f), 18f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 28f);

            // Segmented Distress Divider Bar
            GameObject distressBar = new GameObject("DistressDivider", typeof(RectTransform), typeof(LayoutElement));
            distressBar.transform.SetParent(column.transform, false);
            LayoutElement dbLe = distressBar.GetComponent<LayoutElement>();
            dbLe.minHeight = 6f;
            dbLe.preferredHeight = 6f;

            HorizontalLayoutGroup dbLayout = distressBar.AddComponent<HorizontalLayoutGroup>();
            dbLayout.spacing = 6f;
            dbLayout.childAlignment = TextAnchor.MiddleLeft;
            dbLayout.childControlWidth = true;
            dbLayout.childControlHeight = false;
            dbLayout.childForceExpandWidth = false;

            CreateBarSegment(distressBar.transform, "SegPrimary", 44f, 2.5f, crimsonAlert, null);
            CreateBarSegment(distressBar.transform, "SegPip", 10f, 1.5f, new Color(0.92f, 0.22f, 0.24f, 0.42f), null);
            GameObject trailSeg = CreateBarSegment(distressBar.transform, "SegTrail", 0f, 1.2f,
                new Color(0.92f, 0.22f, 0.24f, 0.38f), EnsureHorrorHoverSweepSprite());
            SetFlexibleWidth(trailSeg, 1f);

            GameObject spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            spacer.transform.SetParent(column.transform, false);
            LayoutElement spLe = spacer.GetComponent<LayoutElement>();
            spLe.minHeight = 6f;
            spLe.preferredHeight = 6f;

            // Restrained sci-fi horror palette: Graphite idle, Restrained red Selected, Cold cyan-slate Hover
            Color primaryPlateIdle = new Color(0.036f, 0.042f, 0.056f, 0.78f);
            Color primaryPlateSel = new Color(0.085f, 0.024f, 0.030f, 0.86f);
            Color primaryPlateHov = new Color(0.055f, 0.068f, 0.090f, 0.84f);

            Color primaryBorderIdle = new Color(0.36f, 0.44f, 0.54f, 0.22f);
            Color primaryBorderSel = new Color(0.90f, 0.26f, 0.28f, 0.72f);
            Color primaryBorderHov = new Color(0.42f, 0.72f, 0.84f, 0.56f);

            Color hoverCyanBar = new Color(0.36f, 0.74f, 0.88f, 0.94f);

            // Active Match Rejoin Banner (tự động hiện khi người chơi vừa thoát/rớt khỏi trận đang còn chạy)
            mainRejoinCard = new GameObject("ActiveMatchRejoinCard", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            mainRejoinCard.transform.SetParent(column.transform, false);
            LayoutElement rjLe = mainRejoinCard.GetComponent<LayoutElement>();
            rjLe.minHeight = 60f;
            rjLe.preferredHeight = 60f;
            SciFiUiTheme.ApplyChamferedCard(mainRejoinCard,
                new Color(0.042f, 0.118f, 0.152f, 0.95f),
                new Color(0.24f, 0.86f, 0.92f, 0.86f),
                2f,
                SciFiUiTheme.AccentCyan);

            HorizontalLayoutGroup rjHlg = mainRejoinCard.GetComponent<HorizontalLayoutGroup>();
            rjHlg.padding = new RectOffset(16, 12, 8, 8);
            rjHlg.spacing = 12f;
            rjHlg.childAlignment = TextAnchor.MiddleLeft;
            rjHlg.childControlWidth = true;
            rjHlg.childControlHeight = true;
            rjHlg.childForceExpandWidth = false;
            rjHlg.childForceExpandHeight = false;

            GameObject rjTextBlock = CreateVerticalBlock("RejoinTextBlock", mainRejoinCard.transform, 2f);
            SetFlexibleWidth(rjTextBlock, 1f);
            CreateLabel(rjTextBlock.transform, L("PHÁT HIỆN TRẬN ĐẤU ĐANG DIỄN RA", "ACTIVE MATCH IN PROGRESS"), 0f,
                new Color(0.32f, 0.94f, 0.88f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            mainRejoinDescText = CreateLabel(rjTextBlock.transform, L("Trận đấu vẫn đang tiếp diễn", "Match is still ongoing"), 0f,
                new Color(0.84f, 0.92f, 0.98f, 0.96f), 12f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 16f);

            mainRejoinButton = CreateStyledButton(mainRejoinCard.transform, L("QUAY LẠI TRẬN", "REJOIN MATCH"),
                new Color(0.10f, 0.50f, 0.44f, 1f), 170f, 40f, 13.5f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            mainRejoinButton.onClick.AddListener(OnRejoinActiveMatchClicked);
            mainRejoinCard.SetActive(false);

            // Tier 1: Primary Tactical Survival Actions (clean label hierarchy + right-aligned player tag)
            Button btnSolo = CreateHorrorMenuButton(
                column.transform,
                null,
                L("CHƠI ĐƠN (NGOẠI TUYẾN)", "SOLO PLAY (OFFLINE)"),
                L("Thiết lập: Ngẫu nhiên • Trung bình  •  Xuất kích", "Setup: Random • Normal  •  Deploy"),
                rightTag: L("[ 1 NGƯỜI ]", "[ 1P SOLO ]"),
                plateIdle: primaryPlateIdle,
                plateSelected: primaryPlateSel,
                plateHover: primaryPlateHov,
                barIdle: new Color(0.76f, 0.28f, 0.30f, 0.80f),
                barSelected: crimsonGlow,
                barHover: hoverCyanBar,
                borderIdle: primaryBorderIdle,
                borderSelected: primaryBorderSel,
                borderHover: primaryBorderHov,
                titleIdle: new Color(0.91f, 0.94f, 0.98f, 0.96f),
                titleActive: Color.white,
                subIdle: new Color(0.75f, 0.82f, 0.89f, 0.94f),
                subActive: new Color(0.95f, 0.92f, 0.93f, 1f),
                secondaryRow: false,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy,
                out soloBtnSubtitleText);
            btnSolo.onClick.AddListener(ShowSoloSetupView);

            Button btnOnline = CreateHorrorMenuButton(
                column.transform,
                null,
                L("CHƠI TRỰC TUYẾN (3 ĐẤU 1)", "ONLINE MULTIPLAYER (3V1)"),
                L("3 thành viên phi hành đoàn đối đầu 1 The Shade", "3 Crew Survivors vs 1 player-controlled Shade"),
                rightTag: L("[ 4 NGƯỜI • 3V1 ]", "[ 4P • 3V1 ]"),
                plateIdle: new Color(0.030f, 0.036f, 0.050f, 0.72f),
                plateSelected: primaryPlateSel,
                plateHover: primaryPlateHov,
                barIdle: new Color(0.48f, 0.58f, 0.68f, 0.58f),
                barSelected: crimsonGlow,
                barHover: hoverCyanBar,
                borderIdle: primaryBorderIdle,
                borderSelected: primaryBorderSel,
                borderHover: primaryBorderHov,
                titleIdle: new Color(0.88f, 0.92f, 0.97f, 0.95f),
                titleActive: Color.white,
                subIdle: new Color(0.72f, 0.79f, 0.87f, 0.92f),
                subActive: new Color(0.95f, 0.92f, 0.93f, 1f),
                secondaryRow: false,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy,
                out _);
            btnOnline.onClick.AddListener(ShowOnlineMenuView);

            Button btnStore = CreateHorrorMenuButton(
                column.transform,
                null,
                L("KHO TRANG PHỤC", "OUTFIT STORE"),
                L("Tùy biến trang phục phi hành đoàn & The Shade", "Customize crew & The Shade outfits"),
                rightTag: L("[ TRANG BỊ ]", "[ ARMORY ]"),
                plateIdle: new Color(0.030f, 0.034f, 0.052f, 0.72f),
                plateSelected: primaryPlateSel,
                plateHover: primaryPlateHov,
                barIdle: new Color(0.56f, 0.44f, 0.92f, 0.82f),
                barSelected: crimsonGlow,
                barHover: hoverCyanBar,
                borderIdle: primaryBorderIdle,
                borderSelected: primaryBorderSel,
                borderHover: primaryBorderHov,
                titleIdle: new Color(0.90f, 0.93f, 0.98f, 0.96f),
                titleActive: Color.white,
                subIdle: new Color(0.74f, 0.80f, 0.89f, 0.92f),
                subActive: new Color(0.95f, 0.92f, 0.96f, 1f),
                secondaryRow: false,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy,
                out _);
            btnStore.onClick.AddListener(ShowStoreView);

            // System category tag separating Primary missions from System rows
            GameObject tierRule = new GameObject("SystemSectionRow", typeof(RectTransform), typeof(LayoutElement));
            tierRule.transform.SetParent(column.transform, false);
            LayoutElement trLe = tierRule.GetComponent<LayoutElement>();
            trLe.minHeight = 32f;
            trLe.preferredHeight = 32f;

            HorizontalLayoutGroup trLayout = tierRule.AddComponent<HorizontalLayoutGroup>();
            trLayout.spacing = 10f;
            trLayout.padding = new RectOffset(0, 0, 8, 2);
            trLayout.childAlignment = TextAnchor.MiddleLeft;
            trLayout.childControlWidth = true;
            trLayout.childControlHeight = true;
            trLayout.childForceExpandWidth = false;
            trLayout.childForceExpandHeight = false;

            CreateBarSegment(tierRule.transform, "SecTick", 16f, 1.5f, new Color(0.92f, 0.22f, 0.24f, 0.58f), null);
            TextMeshProUGUI secLbl = CreateLabel(tierRule.transform, L("HỆ THỐNG TÀU  •  ĐIỀU KHIỂN", "SHIP SYSTEMS  •  CONTROLS"), 0f,
                new Color(0.64f, 0.72f, 0.80f, 0.82f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            secLbl.characterSpacing = 1.1f;
            secLbl.textWrappingMode = TextWrappingModes.NoWrap;
            GameObject secTrail = CreateBarSegment(tierRule.transform, "SecRule", 0f, 1f,
                new Color(0.62f, 0.70f, 0.78f, 0.24f), EnsureHorrorHoverSweepSprite());
            SetFlexibleWidth(secTrail, 1f);

            // Tier 2: Enlarged Consistent System Rows
            GameObject secondaryStack = CreateVerticalBlock("SecondaryNavStack", column.transform, 8f);

            Color secPlateIdle = new Color(0.022f, 0.028f, 0.040f, 0.46f);
            Color secPlateSel = new Color(0.078f, 0.022f, 0.028f, 0.78f);
            Color secPlateHov = new Color(0.045f, 0.058f, 0.078f, 0.72f);

            Color secBorderIdle = new Color(0.32f, 0.40f, 0.50f, 0.16f);
            Color secBorderSel = new Color(0.86f, 0.24f, 0.26f, 0.62f);
            Color secBorderHov = new Color(0.38f, 0.68f, 0.82f, 0.48f);

            Button btnGuide = CreateHorrorMenuButton(
                secondaryStack.transform,
                null,
                L("HƯỚNG DẪN & VAI TRÒ", "GUIDE & ROLES"),
                null,
                rightTag: null,
                plateIdle: secPlateIdle,
                plateSelected: secPlateSel,
                plateHover: secPlateHov,
                barIdle: new Color(0.48f, 0.56f, 0.66f, 0.44f),
                barSelected: crimsonGlow,
                barHover: hoverCyanBar,
                borderIdle: secBorderIdle,
                borderSelected: secBorderSel,
                borderHover: secBorderHov,
                titleIdle: steelIdle,
                titleActive: Color.white,
                subIdle: steelMuted,
                subActive: boneWhite,
                secondaryRow: true,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.Standard,
                out _);
            btnGuide.onClick.AddListener(ShowGuideView);

            Button btnSettings = CreateHorrorMenuButton(
                secondaryStack.transform,
                null,
                L("CÀI ĐẶT HỆ THỐNG", "SETTINGS"),
                null,
                rightTag: null,
                plateIdle: secPlateIdle,
                plateSelected: secPlateSel,
                plateHover: secPlateHov,
                barIdle: new Color(0.48f, 0.56f, 0.66f, 0.44f),
                barSelected: crimsonGlow,
                barHover: hoverCyanBar,
                borderIdle: secBorderIdle,
                borderSelected: secBorderSel,
                borderHover: secBorderHov,
                titleIdle: steelIdle,
                titleActive: Color.white,
                subIdle: steelMuted,
                subActive: boneWhite,
                secondaryRow: true,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.Standard,
                out _);
            btnSettings.onClick.AddListener(ShowSettingsView);

            GameObject bottomSystemRow = new GameObject("BottomSystemRow", typeof(RectTransform), typeof(LayoutElement));
            bottomSystemRow.transform.SetParent(secondaryStack.transform, false);
            LayoutElement bsrLe = bottomSystemRow.GetComponent<LayoutElement>();
            bsrLe.minHeight = 54f;
            bsrLe.preferredHeight = 54f;
            HorizontalLayoutGroup bsrLayout = bottomSystemRow.AddComponent<HorizontalLayoutGroup>();
            bsrLayout.spacing = 10f;
            bsrLayout.childControlWidth = true;
            bsrLayout.childControlHeight = true;
            bsrLayout.childForceExpandWidth = true;
            bsrLayout.childForceExpandHeight = false;

            Button btnBugReport = CreateHorrorMenuButton(
                bottomSystemRow.transform,
                null,
                L("BÁO LỖI / PHẢN HỒI", "REPORT BUG"),
                null,
                rightTag: null,
                plateIdle: new Color(0.036f, 0.032f, 0.022f, 0.50f),
                plateSelected: new Color(0.092f, 0.064f, 0.024f, 0.80f),
                plateHover: new Color(0.065f, 0.055f, 0.036f, 0.74f),
                barIdle: new Color(0.86f, 0.64f, 0.24f, 0.58f),
                barSelected: new Color(0.98f, 0.76f, 0.30f, 1f),
                barHover: new Color(0.94f, 0.74f, 0.36f, 0.90f),
                borderIdle: new Color(0.56f, 0.44f, 0.24f, 0.22f),
                borderSelected: new Color(0.96f, 0.72f, 0.26f, 0.72f),
                borderHover: new Color(0.88f, 0.68f, 0.32f, 0.50f),
                titleIdle: new Color(0.88f, 0.82f, 0.68f, 0.95f),
                titleActive: new Color(1.0f, 0.96f, 0.86f, 1f),
                subIdle: steelMuted,
                subActive: boneWhite,
                secondaryRow: true,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.Standard,
                out _);
            SetFlexibleWidth(btnBugReport.gameObject, 1f);
            btnBugReport.onClick.AddListener(() =>
            {
                string url = roomManager != null && !string.IsNullOrWhiteSpace(roomManager.BackendUrl)
                    ? roomManager.BackendUrl
                    : RoomManager.DefaultOnlineBackendUrl;
                BugReportUI.Open(url);
            });

            Button btnQuit = CreateHorrorMenuButton(
                bottomSystemRow.transform,
                null,
                L("THOÁT TRÒ CHƠI", "QUIT GAME"),
                null,
                rightTag: null,
                plateIdle: new Color(0.042f, 0.020f, 0.026f, 0.50f),
                plateSelected: new Color(0.105f, 0.024f, 0.030f, 0.82f),
                plateHover: new Color(0.075f, 0.032f, 0.040f, 0.76f),
                barIdle: new Color(0.76f, 0.26f, 0.28f, 0.60f),
                barSelected: new Color(0.98f, 0.28f, 0.30f, 1f),
                barHover: new Color(0.90f, 0.36f, 0.38f, 0.88f),
                borderIdle: new Color(0.56f, 0.24f, 0.26f, 0.20f),
                borderSelected: new Color(0.94f, 0.26f, 0.28f, 0.72f),
                borderHover: new Color(0.82f, 0.34f, 0.36f, 0.50f),
                titleIdle: new Color(0.88f, 0.64f, 0.66f, 0.95f),
                titleActive: new Color(1.0f, 0.94f, 0.94f, 1f),
                subIdle: steelMuted,
                subActive: boneWhite,
                secondaryRow: true,
                clickKind: MainMenuBackdropAudio.MenuSfxKind.AlertCancel,
                out _);
            SetFlexibleWidth(btnQuit.gameObject, 1f);
            btnQuit.onClick.AddListener(ShowQuitConfirmView);

            mainMenuNavButtons.Add(btnSolo);
            mainMenuNavButtons.Add(btnOnline);
            mainMenuNavButtons.Add(btnStore);
            mainMenuNavButtons.Add(btnGuide);
            mainMenuNavButtons.Add(btnSettings);
            mainMenuNavButtons.Add(btnBugReport);
            WireVerticalNavigation(mainMenuNavButtons);

            // Wire horizontal navigation between Báo lỗi (left) and Thoát trò chơi (right)
            Navigation bugNav = btnBugReport.navigation;
            bugNav.selectOnLeft = btnQuit;
            bugNav.selectOnRight = btnQuit;
            btnBugReport.navigation = bugNav;
            Navigation quitNav = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = btnSettings,
                selectOnDown = btnSolo,
                selectOnLeft = btnBugReport,
                selectOnRight = btnBugReport
            };
            btnQuit.navigation = quitNav;

            // Top-Right Account Status Card aligned flush directly under QuickLanguageToggle + QuickAudioToggle (442px span)
            GameObject accCard = new GameObject("MainMenuAccountCard", typeof(RectTransform), typeof(Image));
            accCard.transform.SetParent(mainMenuPanel.transform, false);
            RectTransform accCardRt = accCard.GetComponent<RectTransform>();
            accCardRt.anchorMin = new Vector2(1f, 1f);
            accCardRt.anchorMax = new Vector2(1f, 1f);
            accCardRt.pivot = new Vector2(1f, 1f);
            accCardRt.anchoredPosition = new Vector2(-106f, -98f);
            accCardRt.sizeDelta = new Vector2(442f, 44f);
            SciFiUiTheme.ApplyChamferedCard(accCard,
                new Color(0.028f, 0.036f, 0.052f, 0.88f),
                SciFiUiTheme.BorderCyan,
                2f,
                SciFiUiTheme.AccentCyan);

            HorizontalLayoutGroup accCardHlg = accCard.AddComponent<HorizontalLayoutGroup>();
            accCardHlg.padding = new RectOffset(14, 10, 6, 6);
            accCardHlg.spacing = 10f;
            accCardHlg.childAlignment = TextAnchor.MiddleLeft;
            accCardHlg.childControlWidth = true;
            accCardHlg.childControlHeight = true;
            accCardHlg.childForceExpandWidth = false;
            accCardHlg.childForceExpandHeight = false;

            GameObject accDotGo = new GameObject("AccountStatusDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            accDotGo.transform.SetParent(accCard.transform, false);
            LayoutElement accDotLe = accDotGo.GetComponent<LayoutElement>();
            accDotLe.minWidth = 9f;
            accDotLe.preferredWidth = 9f;
            accDotLe.minHeight = 9f;
            accDotLe.preferredHeight = 9f;
            mainAccountPillDot = accDotGo.GetComponent<Image>();
            mainAccountPillDot.color = SciFiUiTheme.HealthyBarColor;
            mainAccountPillDot.raycastTarget = false;

            mainAccountPillText = CreateLabel(accCard.transform, L("Ngoại tuyến  •  Chưa đăng nhập", "Offline  •  Not signed in"), 0f,
                new Color(0.88f, 0.93f, 0.98f, 0.96f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 24f);
            mainAccountPillText.textWrappingMode = TextWrappingModes.NoWrap;
            SetFlexibleWidth(mainAccountPillText.gameObject, 1f);

            Button accPillBtn = CreateStyledButton(accCard.transform, L("ĐĂNG NHẬP", "SIGN IN"),
                new Color(0.11f, 0.16f, 0.25f, 0.96f), 134f, 28f, 11.5f, MainMenuBackdropAudio.MenuSfxKind.Standard);
            mainAccountPillBtnText = accPillBtn.GetComponentInChildren<TextMeshProUGUI>();
            accPillBtn.onClick.AddListener(OnMainAccountActionClicked);

            // Diegetic Telemetry Footer aligned to 106px grid margins: prominent gameplay controls left, subdued metadata right
            GameObject footer = new GameObject("MainMenuFooter", typeof(RectTransform));
            footer.transform.SetParent(mainMenuPanel.transform, false);
            RectTransform fRt = footer.GetComponent<RectTransform>();
            fRt.anchorMin = new Vector2(0f, 0f);
            fRt.anchorMax = new Vector2(1f, 0f);
            fRt.pivot = new Vector2(0.5f, 0f);
            fRt.anchoredPosition = new Vector2(0f, 18f);
            fRt.sizeDelta = new Vector2(-212f, 38f);

            GameObject footerRule = new GameObject("FooterTopRule", typeof(RectTransform), typeof(Image));
            footerRule.transform.SetParent(footer.transform, false);
            RectTransform frRt = footerRule.GetComponent<RectTransform>();
            frRt.anchorMin = new Vector2(0f, 1f);
            frRt.anchorMax = new Vector2(1f, 1f);
            frRt.pivot = new Vector2(0.5f, 1f);
            frRt.anchoredPosition = Vector2.zero;
            frRt.sizeDelta = new Vector2(0f, 1f);
            Image frImg = footerRule.GetComponent<Image>();
            frImg.color = new Color(0.62f, 0.70f, 0.78f, 0.22f);
            frImg.raycastTarget = false;

            GameObject footerRow = new GameObject("FooterRow", typeof(RectTransform));
            footerRow.transform.SetParent(footer.transform, false);
            RectTransform rowRt = footerRow.GetComponent<RectTransform>();
            rowRt.anchorMin = Vector2.zero;
            rowRt.anchorMax = Vector2.one;
            rowRt.offsetMin = Vector2.zero;
            rowRt.offsetMax = new Vector2(0f, -4f);

            HorizontalLayoutGroup fLayout = footerRow.AddComponent<HorizontalLayoutGroup>();
            fLayout.childControlWidth = true;
            fLayout.childControlHeight = true;
            fLayout.childForceExpandWidth = false;
            fLayout.childForceExpandHeight = false;
            fLayout.childAlignment = TextAnchor.MiddleLeft;

            TextMeshProUGUI leftFooter = CreateLabel(footerRow.transform,
                L("[Mũi tên / WASD] Di chuyển   •   [Enter] Chọn   •   [Esc] Thoát", "[Arrows / WASD] Navigate   •   [Enter] Select   •   [Esc] Quit"), 0f,
                new Color(0.84f, 0.89f, 0.94f, 0.95f), 15.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 28f);
            SetFlexibleWidth(leftFooter.gameObject, 1f);

            mainFooterText = CreateLabel(footerRow.transform,
                L("CHẾ ĐỘ NGOẠI TUYẾN   •   PHIÊN BẢN v1.0", "OFFLINE MODE   •   VERSION v1.0"), 0f,
                new Color(0.62f, 0.70f, 0.78f, 0.78f), 14f, FontStyles.Normal, TextAlignmentOptions.MidlineRight, 28f);
            mainFooterText.textWrappingMode = TextWrappingModes.NoWrap;
            mainFooterAccountBtnText = null;

            if (backdropAudio != null)
            {
                backdropAudio.Initialize(backdropArtRect, signalPulseDot, mainTitleAfterimage, hudStatusPulseDots);
            }
            RefreshMainMenuDynamicLabels();
            RefreshAccountHeaderLabels();
        }

        private void BuildLeftTelemetryRuler(Transform parent)
        {
            GameObject ruler = new GameObject("LeftTelemetryRuler", typeof(RectTransform));
            ruler.transform.SetParent(parent, false);
            RectTransform rRt = ruler.GetComponent<RectTransform>();
            rRt.anchorMin = new Vector2(0f, 0f);
            rRt.anchorMax = new Vector2(0f, 1f);
            rRt.offsetMin = new Vector2(20f, 84f);
            rRt.offsetMax = new Vector2(102f, -80f);

            // Crisp 1.5px vertical spine anchoring spacecraft subsystem diagnostics
            GameObject spine = new GameObject("RulerSpine", typeof(RectTransform), typeof(Image));
            spine.transform.SetParent(ruler.transform, false);
            RectTransform sRt = spine.GetComponent<RectTransform>();
            sRt.anchorMin = new Vector2(0f, 0f);
            sRt.anchorMax = new Vector2(0f, 1f);
            sRt.pivot = new Vector2(0f, 0.5f);
            sRt.sizeDelta = new Vector2(1.5f, 0f);
            Image sImg = spine.GetComponent<Image>();
            sImg.color = new Color(0.54f, 0.64f, 0.74f, 0.28f);
            sImg.raycastTarget = false;

            const int tickCount = 19;
            string[] sectorCodes = { "CORE", "MED", "SEC", "SYS" };
            string[] sectorStates = { "ERR", "LOW", "02", "OK" };
            Color[] sectorColors =
            {
                new Color(0.94f, 0.24f, 0.26f, 0.94f),
                new Color(0.88f, 0.58f, 0.26f, 0.88f),
                new Color(0.90f, 0.34f, 0.36f, 0.88f),
                new Color(0.36f, 0.80f, 0.90f, 0.88f)
            };
            float[] sectorFillRatios = { 0.22f, 0.38f, 0.62f, 0.86f };

            Image coreDot = null;
            Image secDot = null;

            for (int i = 0; i < tickCount; i++)
            {
                float yAnchor = (float)i / (tickCount - 1);
                bool major = (i % 6 == 0);

                GameObject tick = new GameObject($"Tick_{i}", typeof(RectTransform), typeof(Image));
                tick.transform.SetParent(ruler.transform, false);
                RectTransform tRt = tick.GetComponent<RectTransform>();
                tRt.anchorMin = new Vector2(0f, yAnchor);
                tRt.anchorMax = new Vector2(0f, yAnchor);
                tRt.pivot = new Vector2(0f, 0.5f);
                tRt.anchoredPosition = new Vector2(1.5f, 0f);
                tRt.sizeDelta = new Vector2(major ? 9f : 5f, major ? 1.8f : 1.2f);
                Image tImg = tick.GetComponent<Image>();
                tImg.color = major
                    ? new Color(0.78f, 0.84f, 0.90f, 0.54f)
                    : new Color(0.56f, 0.64f, 0.74f, 0.26f);
                tImg.raycastTarget = false;

                if (major)
                {
                    int tagIdx = Mathf.Clamp(i / 6, 0, sectorCodes.Length - 1);
                    Color statusCol = sectorColors[tagIdx];

                    GameObject hudNode = new GameObject($"Hud_{sectorCodes[tagIdx]}", typeof(RectTransform));
                    hudNode.transform.SetParent(ruler.transform, false);
                    RectTransform nodeRt = hudNode.GetComponent<RectTransform>();
                    nodeRt.anchorMin = new Vector2(0f, yAnchor);
                    nodeRt.anchorMax = new Vector2(0f, yAnchor);
                    nodeRt.pivot = new Vector2(0f, 0.5f);
                    nodeRt.anchoredPosition = new Vector2(12f, 0f);
                    nodeRt.sizeDelta = new Vector2(72f, 22f);

                    GameObject dotObj = new GameObject("StatusDot", typeof(RectTransform), typeof(Image));
                    dotObj.transform.SetParent(hudNode.transform, false);
                    RectTransform dotRt = dotObj.GetComponent<RectTransform>();
                    dotRt.anchorMin = new Vector2(0f, 0.5f);
                    dotRt.anchorMax = new Vector2(0f, 0.5f);
                    dotRt.pivot = new Vector2(0f, 0.5f);
                    dotRt.anchoredPosition = new Vector2(0f, 4.5f);
                    dotRt.sizeDelta = new Vector2(5.5f, 5.5f);
                    Image dotImg = dotObj.GetComponent<Image>();
                    dotImg.color = statusCol;
                    dotImg.raycastTarget = false;
                    if (tagIdx == 0) coreDot = dotImg;
                    else if (tagIdx == 2) secDot = dotImg;

                    GameObject tagGo = new GameObject($"Tag_{sectorCodes[tagIdx]}", typeof(RectTransform), typeof(TextMeshProUGUI));
                    tagGo.transform.SetParent(hudNode.transform, false);
                    RectTransform tagRt = tagGo.GetComponent<RectTransform>();
                    tagRt.anchorMin = new Vector2(0f, 0.5f);
                    tagRt.anchorMax = new Vector2(1f, 0.5f);
                    tagRt.pivot = new Vector2(0f, 0.5f);
                    tagRt.offsetMin = new Vector2(9f, -3.5f);
                    tagRt.offsetMax = new Vector2(0f, 12.5f);
                    TextMeshProUGUI tagTmp = tagGo.GetComponent<TextMeshProUGUI>();
                    if (runtimeUiFont != null) tagTmp.font = runtimeUiFont;
                    tagTmp.text = $"{sectorCodes[tagIdx]}:{sectorStates[tagIdx]}";
                    tagTmp.fontSize = 11f;
                    tagTmp.fontStyle = FontStyles.Bold;
                    tagTmp.characterSpacing = 0.4f;
                    tagTmp.color = tagIdx == 0
                        ? new Color(0.96f, 0.52f, 0.54f, 0.94f)
                        : new Color(0.76f, 0.83f, 0.90f, 0.88f);
                    tagTmp.alignment = TextAlignmentOptions.MidlineLeft;
                    tagTmp.textWrappingMode = TextWrappingModes.NoWrap;
                    tagTmp.raycastTarget = false;

                    // Micro subsystem gauge bar under the readout
                    GameObject trackGo = new GameObject("GaugeTrack", typeof(RectTransform), typeof(Image));
                    trackGo.transform.SetParent(hudNode.transform, false);
                    RectTransform trkRt = trackGo.GetComponent<RectTransform>();
                    trkRt.anchorMin = new Vector2(0f, 0.5f);
                    trkRt.anchorMax = new Vector2(0f, 0.5f);
                    trkRt.pivot = new Vector2(0f, 0.5f);
                    trkRt.anchoredPosition = new Vector2(9f, -6.5f);
                    trkRt.sizeDelta = new Vector2(48f, 2.5f);
                    Image trkImg = trackGo.GetComponent<Image>();
                    trkImg.color = new Color(0.20f, 0.26f, 0.34f, 0.48f);
                    trkImg.raycastTarget = false;

                    GameObject fillGo = new GameObject("GaugeFill", typeof(RectTransform), typeof(Image));
                    fillGo.transform.SetParent(trackGo.transform, false);
                    RectTransform fillRt = fillGo.GetComponent<RectTransform>();
                    fillRt.anchorMin = new Vector2(0f, 0f);
                    fillRt.anchorMax = new Vector2(sectorFillRatios[tagIdx], 1f);
                    fillRt.offsetMin = Vector2.zero;
                    fillRt.offsetMax = Vector2.zero;
                    Image fillImg = fillGo.GetComponent<Image>();
                    fillImg.color = new Color(statusCol.r, statusCol.g, statusCol.b, 0.78f);
                    fillImg.raycastTarget = false;
                }
            }

            hudStatusPulseDots = new[] { secDot, coreDot };
        }

        private void BuildQuickLanguageControl(Transform parent)
        {
            GameObject go = new GameObject("QuickLanguageToggle", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-338f, -44f);
            rt.sizeDelta = new Vector2(210f, 44f);

            Color plateIdle = new Color(0.028f, 0.035f, 0.048f, 0.74f);
            Color plateHover = new Color(0.052f, 0.066f, 0.088f, 0.84f);
            Color barIdle = new Color(0.24f, 0.72f, 0.88f, 0.85f);
            Color barHover = new Color(0.40f, 0.82f, 0.94f, 0.96f);
            Color borderIdle = new Color(0.38f, 0.48f, 0.58f, 0.24f);
            Color borderHover = new Color(0.42f, 0.74f, 0.88f, 0.62f);

            Image basePlate = go.GetComponent<Image>();
            basePlate.sprite = EnsureHorrorButtonPlateSprite();
            basePlate.type = Image.Type.Simple;
            basePlate.color = plateIdle;

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = basePlate;
            btn.transition = Selectable.Transition.None;
            Navigation nav = btn.navigation;
            nav.mode = Navigation.Mode.None;
            btn.navigation = nav;

            GameObject sweepGo = new GameObject("HoverSweep", typeof(RectTransform), typeof(Image));
            sweepGo.transform.SetParent(go.transform, false);
            RectTransform swRt = sweepGo.GetComponent<RectTransform>();
            swRt.anchorMin = Vector2.zero;
            swRt.anchorMax = Vector2.one;
            swRt.offsetMin = Vector2.zero;
            swRt.offsetMax = Vector2.zero;
            Image sweepImg = sweepGo.GetComponent<Image>();
            sweepImg.sprite = EnsureHorrorHoverSweepSprite();
            sweepImg.type = Image.Type.Simple;
            sweepImg.color = new Color(barHover.r * 0.28f, barHover.g * 0.36f, barHover.b * 0.44f, 0f);
            sweepImg.raycastTarget = false;

            GameObject barGo = new GameObject("LangAccent", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(go.transform, false);
            RectTransform barRt = barGo.GetComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0f, 0f);
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.sizeDelta = new Vector2(3.5f, 0f);
            Image barImg = barGo.GetComponent<Image>();
            barImg.color = barIdle;
            barImg.raycastTarget = false;

            Image topHairline = CreateEdgeHairline(go.transform, "TopHairline", isTop: true, borderIdle);
            Image bottomHairline = CreateEdgeHairline(go.transform, "BottomHairline", isTop: false, borderIdle);
            Image rightHairline = CreateRightHairline(go.transform, borderIdle);

            Color bracketIdle = new Color(0.55f, 0.62f, 0.70f, 0.34f);
            Color bracketSelected = new Color(barHover.r, barHover.g, barHover.b, 0.90f);
            Image[] brackets = CreateCornerBrackets(go.transform, bracketIdle, omitLeftVerticalLegs: true);

            GameObject slideGo = new GameObject("SlideContainer", typeof(RectTransform));
            slideGo.transform.SetParent(go.transform, false);
            RectTransform slideRt = slideGo.GetComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = new Vector2(12f, 0f);
            slideRt.offsetMax = new Vector2(-10f, 0f);

            GameObject lblGo = new GameObject("LangLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            lblGo.transform.SetParent(slideGo.transform, false);
            RectTransform lblRt = lblGo.GetComponent<RectTransform>();
            lblRt.anchorMin = Vector2.zero;
            lblRt.anchorMax = Vector2.one;
            lblRt.offsetMin = Vector2.zero;
            lblRt.offsetMax = Vector2.zero;

            TextMeshProUGUI lblTxt = lblGo.GetComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) lblTxt.font = runtimeUiFont;
            lblTxt.text = GameLocalization.IsEnglish ? "LANGUAGE: EN" : "NGÔN NGỮ: VI";
            lblTxt.fontSize = 15f;
            lblTxt.fontStyle = FontStyles.Bold;
            lblTxt.color = new Color(0.88f, 0.92f, 0.97f, 0.96f);
            lblTxt.alignment = TextAlignmentOptions.Center;
            lblTxt.textWrappingMode = TextWrappingModes.NoWrap;
            lblTxt.raycastTarget = false;

            HorrorMenuButtonVisual langVisual = go.AddComponent<HorrorMenuButtonVisual>();
            langVisual.Configure(
                btn,
                basePlate,
                sweepImg,
                barImg,
                topHairline,
                bottomHairline,
                rightHairline,
                null,
                brackets,
                slideRt,
                lblTxt,
                null,
                null,
                null,
                plateIdle,
                plateIdle,
                plateHover,
                barIdle,
                barHover,
                barHover,
                borderIdle,
                borderHover,
                borderHover,
                bracketIdle,
                bracketSelected,
                lblTxt.color,
                Color.white,
                Color.white,
                Color.white,
                secondaryRow: true,
                barIdleWidth: 3.5f,
                barActiveWidth: 5.5f,
                barIdleHeight: 0f,
                barActiveHeight: 0f,
                contentSlideDistance: 4f);

            backdropAudio?.AttachButtonSfx(btn, includeSelectSfx: false, MainMenuBackdropAudio.MenuSfxKind.Standard);

            btn.onClick.AddListener(() =>
            {
                GameLanguage next = GameLocalization.IsEnglish ? GameLanguage.Vietnamese : GameLanguage.English;
                GameLocalization.SetLanguage(next);
            });
        }

        private void BuildQuickMuteControl(Transform parent)
        {
            GameObject go = new GameObject("QuickAudioToggle", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-106f, -44f);
            rt.sizeDelta = new Vector2(214f, 44f);

            Color plateIdle = new Color(0.028f, 0.035f, 0.048f, 0.74f);
            Color plateHover = new Color(0.052f, 0.066f, 0.088f, 0.84f);
            Color barIdle = new Color(0.24f, 0.72f, 0.88f, 0.85f);
            Color barHover = new Color(0.40f, 0.82f, 0.94f, 0.96f);
            Color borderIdle = new Color(0.38f, 0.48f, 0.58f, 0.24f);
            Color borderHover = new Color(0.42f, 0.74f, 0.88f, 0.62f);

            Image basePlate = go.GetComponent<Image>();
            basePlate.sprite = EnsureHorrorButtonPlateSprite();
            basePlate.type = Image.Type.Simple;
            basePlate.color = plateIdle;

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = basePlate;
            btn.transition = Selectable.Transition.None;
            Navigation muteNav = btn.navigation;
            muteNav.mode = Navigation.Mode.None;
            btn.navigation = muteNav;

            GameObject sweepGo = new GameObject("HoverSweep", typeof(RectTransform), typeof(Image));
            sweepGo.transform.SetParent(go.transform, false);
            RectTransform swRt = sweepGo.GetComponent<RectTransform>();
            swRt.anchorMin = Vector2.zero;
            swRt.anchorMax = Vector2.one;
            swRt.offsetMin = Vector2.zero;
            swRt.offsetMax = Vector2.zero;
            Image sweepImg = sweepGo.GetComponent<Image>();
            sweepImg.sprite = EnsureHorrorHoverSweepSprite();
            sweepImg.type = Image.Type.Simple;
            sweepImg.color = new Color(barHover.r * 0.28f, barHover.g * 0.36f, barHover.b * 0.44f, 0f);
            sweepImg.raycastTarget = false;

            GameObject barGo = new GameObject("MuteAccent", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(go.transform, false);
            RectTransform barRt = barGo.GetComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0f, 0f);
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.sizeDelta = new Vector2(3.5f, 0f);
            quickMuteBar = barGo.GetComponent<Image>();
            quickMuteBar.color = barIdle;
            quickMuteBar.raycastTarget = false;

            Image topHairline = CreateEdgeHairline(go.transform, "TopHairline", isTop: true, borderIdle);
            Image bottomHairline = CreateEdgeHairline(go.transform, "BottomHairline", isTop: false, borderIdle);
            Image rightHairline = CreateRightHairline(go.transform, borderIdle);

            Color bracketIdle = new Color(0.55f, 0.62f, 0.70f, 0.34f);
            Color bracketSelected = new Color(barHover.r, barHover.g, barHover.b, 0.90f);
            Image[] brackets = CreateCornerBrackets(go.transform, bracketIdle, omitLeftVerticalLegs: true);

            GameObject slideGo = new GameObject("SlideContainer", typeof(RectTransform));
            slideGo.transform.SetParent(go.transform, false);
            RectTransform slideRt = slideGo.GetComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = new Vector2(12f, 0f);
            slideRt.offsetMax = new Vector2(-10f, 0f);

            // Procedural industrial speaker icon + ON waves / OFF crimson slash
            GameObject iconGo = new GameObject("SpeakerIcon", typeof(RectTransform));
            iconGo.transform.SetParent(slideGo.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0f, 0.5f);
            iconRt.anchorMax = new Vector2(0f, 0.5f);
            iconRt.pivot = new Vector2(0f, 0.5f);
            iconRt.anchoredPosition = new Vector2(2f, 0f);
            iconRt.sizeDelta = new Vector2(22f, 20f);

            Color speakerTint = new Color(0.86f, 0.91f, 0.96f, 0.92f);
            CreateUiBox(iconGo.transform, "SpeakerBody", new Vector2(1f, 0f), new Vector2(4.5f, 6.5f), speakerTint);
            CreateUiBox(iconGo.transform, "SpeakerConeInner", new Vector2(5.5f, 0f), new Vector2(2.5f, 10.5f), speakerTint);
            CreateUiBox(iconGo.transform, "SpeakerConeRim", new Vector2(7.5f, 0f), new Vector2(2.2f, 14f), speakerTint);

            GameObject wave1 = CreateUiBox(iconGo.transform, "WaveBar1", new Vector2(12.5f, 0f), new Vector2(2f, 7.5f),
                new Color(0.34f, 0.78f, 0.90f, 0.92f));
            GameObject wave2 = CreateUiBox(iconGo.transform, "WaveBar2", new Vector2(16.5f, 0f), new Vector2(2f, 12.5f),
                new Color(0.34f, 0.78f, 0.90f, 0.80f));
            audioWaveBars = new[] { wave1, wave2 };

            GameObject slash = CreateUiBox(iconGo.transform, "MuteSlash", new Vector2(10f, 0f), new Vector2(17f, 2f),
                new Color(0.94f, 0.26f, 0.28f, 0.96f));
            slash.GetComponent<RectTransform>().localRotation = Quaternion.Euler(0f, 0f, -40f);
            slash.SetActive(false);
            audioMuteSlash = slash;

            GameObject lblGo = new GameObject("MuteLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            lblGo.transform.SetParent(slideGo.transform, false);
            RectTransform lblRt = lblGo.GetComponent<RectTransform>();
            lblRt.anchorMin = Vector2.zero;
            lblRt.anchorMax = Vector2.one;
            lblRt.offsetMin = new Vector2(28f, 0f);
            lblRt.offsetMax = Vector2.zero;

            quickMuteBtnText = lblGo.GetComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) quickMuteBtnText.font = runtimeUiFont;
            quickMuteBtnText.text = L("ÂM THANH: BẬT", "AUDIO: ON");
            quickMuteBtnText.fontSize = 15f;
            quickMuteBtnText.fontStyle = FontStyles.Bold;
            quickMuteBtnText.color = new Color(0.88f, 0.92f, 0.97f, 0.96f);
            quickMuteBtnText.alignment = TextAlignmentOptions.MidlineLeft;
            quickMuteBtnText.textWrappingMode = TextWrappingModes.NoWrap;
            quickMuteBtnText.raycastTarget = false;

            quickMuteVisual = go.AddComponent<HorrorMenuButtonVisual>();
            quickMuteVisual.Configure(
                btn,
                basePlate,
                sweepImg,
                quickMuteBar,
                topHairline,
                bottomHairline,
                rightHairline,
                null,
                brackets,
                slideRt,
                null,
                null,
                null,
                null,
                plateIdle,
                plateHover,
                plateHover,
                barIdle,
                barHover,
                barHover,
                borderIdle,
                borderHover,
                borderHover,
                bracketIdle,
                bracketSelected,
                new Color(0.88f, 0.92f, 0.97f, 0.96f),
                Color.white,
                Color.white,
                Color.white,
                secondaryRow: true,
                barIdleWidth: 3.5f,
                barActiveWidth: 5.5f,
                barIdleHeight: 0f,
                barActiveHeight: 0f,
                contentSlideDistance: 4f);

            backdropAudio?.AttachButtonSfx(btn, includeSelectSfx: false, MainMenuBackdropAudio.MenuSfxKind.Standard);
            btn.onClick.AddListener(() =>
            {
                if (backdropAudio != null)
                {
                    backdropAudio.ToggleMute();
                    RefreshQuickMuteUi();
                }

                // Return keyboard focus back to Main Menu navigation immediately so Arrow keys / Enter keep working
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && mainMenuNavButtons.Count > 0)
                {
                    int restoreIdx = Mathf.Clamp(lastSelectedMainMenuIndex, 0, mainMenuNavButtons.Count - 1);
                    Button restoreBtn = mainMenuNavButtons[restoreIdx];
                    if (restoreBtn != null)
                    {
                        backdropAudio?.SuppressSelectSfxForSeconds(0.12f);
                        es.SetSelectedGameObject(restoreBtn.gameObject);
                    }
                }
            });
        }

        private static GameObject CreateUiBox(Transform parent, string name, Vector2 pos, Vector2 size, Color color)
        {
            GameObject box = new GameObject(name, typeof(RectTransform), typeof(Image));
            box.transform.SetParent(parent, false);
            RectTransform rt = box.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Image img = box.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return box;
        }

        private Image CreateEdgeHairline(Transform parent, string name, bool isTop, Color color)
        {
            GameObject lineGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            lineGo.transform.SetParent(parent, false);
            RectTransform lineRt = lineGo.GetComponent<RectTransform>();
            float y = isTop ? 1f : 0f;
            lineRt.anchorMin = new Vector2(0f, y);
            lineRt.anchorMax = new Vector2(1f, y);
            lineRt.pivot = new Vector2(0.5f, y);
            lineRt.anchoredPosition = Vector2.zero;
            lineRt.sizeDelta = new Vector2(0f, 1f);
            Image img = lineGo.GetComponent<Image>();
            img.sprite = EnsureHorrorButtonPlateSprite();
            img.type = Image.Type.Simple;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private Image CreateRightHairline(Transform parent, Color color)
        {
            GameObject lineGo = new GameObject("RightHairline", typeof(RectTransform), typeof(Image));
            lineGo.transform.SetParent(parent, false);
            RectTransform lineRt = lineGo.GetComponent<RectTransform>();
            lineRt.anchorMin = new Vector2(1f, 0f);
            lineRt.anchorMax = new Vector2(1f, 1f);
            lineRt.pivot = new Vector2(1f, 0.5f);
            lineRt.anchoredPosition = Vector2.zero;
            lineRt.sizeDelta = new Vector2(1f, 0f);
            Image img = lineGo.GetComponent<Image>();
            img.sprite = EnsureHorrorButtonPlateSprite();
            img.type = Image.Type.Simple;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private TextMeshProUGUI CreateStretchedTitleLabel(Transform parent, string name, string text, Color color, float fontSize, Vector2 offset)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = offset;
            rt.offsetMax = offset;

            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) tmp.font = runtimeUiFont;
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static GameObject CreateBarSegment(Transform parent, string name, float width, float height, Color color, Sprite sprite)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            Image img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = Image.Type.Simple;
            }
            LayoutElement le = go.GetComponent<LayoutElement>();
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }
            le.minHeight = height;
            le.preferredHeight = height;
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(width, height);
            return go;
        }

        private Button CreateHorrorMenuButton(
            Transform parent,
            string indexCode,
            string title,
            string subtitle,
            string rightTag,
            Color plateIdle,
            Color plateSelected,
            Color plateHover,
            Color barIdle,
            Color barSelected,
            Color barHover,
            Color borderIdle,
            Color borderSelected,
            Color borderHover,
            Color titleIdle,
            Color titleActive,
            Color subIdle,
            Color subActive,
            bool secondaryRow,
            MainMenuBackdropAudio.MenuSfxKind clickKind,
            out TextMeshProUGUI subtitleOut)
        {
            float rowHeight = secondaryRow ? 54f : 88f;
            GameObject go = new GameObject($"MainBtn_{title}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = rowHeight;
            le.preferredHeight = rowHeight;

            Image basePlate = go.GetComponent<Image>();
            basePlate.sprite = EnsureHorrorButtonPlateSprite();
            basePlate.type = Image.Type.Simple;
            basePlate.color = plateIdle;

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = basePlate;
            btn.transition = Selectable.Transition.None;

            // Subtle left-to-right directional wash (cool slate on hover, restrained crimson on selected)
            GameObject sweepGo = new GameObject("HoverSweep", typeof(RectTransform), typeof(Image));
            sweepGo.transform.SetParent(go.transform, false);
            RectTransform swRt = sweepGo.GetComponent<RectTransform>();
            swRt.anchorMin = Vector2.zero;
            swRt.anchorMax = Vector2.one;
            swRt.offsetMin = Vector2.zero;
            swRt.offsetMax = Vector2.zero;
            Image sweepImg = sweepGo.GetComponent<Image>();
            sweepImg.sprite = EnsureHorrorHoverSweepSprite();
            sweepImg.type = Image.Type.Simple;
            sweepImg.color = new Color(barSelected.r * 0.42f, barSelected.g * 0.14f, barSelected.b * 0.16f, 0f);
            sweepImg.raycastTarget = false;

            // Left indicator bar (full height on primary cards, taller marker on secondary rows)
            GameObject barGo = new GameObject("LeftBar", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(go.transform, false);
            RectTransform barRt = barGo.GetComponent<RectTransform>();
            float idleBarW = secondaryRow ? 4f : 5f;
            float activeBarW = secondaryRow ? 6.5f : 8f;
            float idleBarH = secondaryRow ? 26f : 0f;
            float activeBarH = secondaryRow ? 40f : 0f;
            if (secondaryRow)
            {
                barRt.anchorMin = new Vector2(0f, 0.5f);
                barRt.anchorMax = new Vector2(0f, 0.5f);
                barRt.pivot = new Vector2(0f, 0.5f);
                barRt.anchoredPosition = Vector2.zero;
                barRt.sizeDelta = new Vector2(idleBarW, idleBarH);
            }
            else
            {
                barRt.anchorMin = new Vector2(0f, 0f);
                barRt.anchorMax = new Vector2(0f, 1f);
                barRt.pivot = new Vector2(0f, 0.5f);
                barRt.anchoredPosition = Vector2.zero;
                barRt.sizeDelta = new Vector2(idleBarW, 0f);
            }
            Image barImg = barGo.GetComponent<Image>();
            barImg.color = barIdle;
            barImg.raycastTarget = false;

            // Crisp perimeter hairlines (top, bottom, right) so selected/hover borders are unmistakable
            Image topLineImg = CreateEdgeHairline(go.transform, "TopHairline", isTop: true, borderIdle);
            Image bottomLineImg = CreateEdgeHairline(go.transform, "BottomHairline", isTop: false, borderIdle);
            Image rightLineImg = CreateRightHairline(go.transform, borderIdle);

            // Corner brackets on Primary tactical cards (omitting left vertical flanges cleanly)
            Color bracketIdle = new Color(borderIdle.r, borderIdle.g, borderIdle.b, 0.34f);
            Color bracketSelected = new Color(barSelected.r, barSelected.g, barSelected.b, 0.94f);
            Image[] brackets = secondaryRow ? null : CreateCornerBrackets(go.transform, bracketIdle, omitLeftVerticalLegs: true);

            // Sliding inner container (free from LayoutGroups for smooth transitions)
            GameObject slideGo = new GameObject("SlideContainer", typeof(RectTransform));
            slideGo.transform.SetParent(go.transform, false);
            RectTransform slideRt = slideGo.GetComponent<RectTransform>();
            slideRt.anchorMin = Vector2.zero;
            slideRt.anchorMax = Vector2.one;
            slideRt.offsetMin = new Vector2(18f, secondaryRow ? 5f : 10f);
            slideRt.offsetMax = new Vector2(-18f, secondaryRow ? -5f : -10f);

            bool hasIndexCode = !string.IsNullOrEmpty(indexCode);
            TextMeshProUGUI idxTmp = null;
            if (hasIndexCode)
            {
                GameObject idxGo = new GameObject("IndexTag", typeof(RectTransform), typeof(TextMeshProUGUI));
                idxGo.transform.SetParent(slideGo.transform, false);
                RectTransform idxRt = idxGo.GetComponent<RectTransform>();
                idxRt.anchorMin = new Vector2(0f, secondaryRow ? 0f : 0.48f);
                idxRt.anchorMax = new Vector2(0f, 1f);
                idxRt.pivot = new Vector2(0f, 0.5f);
                idxRt.anchoredPosition = Vector2.zero;
                idxRt.sizeDelta = new Vector2(40f, 0f);
                idxTmp = idxGo.GetComponent<TextMeshProUGUI>();
                TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();
                if (monoFont != null) idxTmp.font = monoFont;
                else if (runtimeUiFont != null) idxTmp.font = runtimeUiFont;
                idxTmp.text = $"{indexCode} •";
                idxTmp.fontSize = secondaryRow ? 13f : 14f;
                idxTmp.fontStyle = FontStyles.Bold;
                idxTmp.color = new Color(barIdle.r, barIdle.g, barIdle.b, secondaryRow ? 0.72f : 0.88f);
                idxTmp.alignment = TextAlignmentOptions.MidlineLeft;
                idxTmp.raycastTarget = false;
            }

            // Lock-on diamond indicator (prominent on Selected, subtle ghost on Hover)
            GameObject pGo = new GameObject("PointerDiamond", typeof(RectTransform), typeof(Image));
            pGo.transform.SetParent(slideGo.transform, false);
            RectTransform pRt = pGo.GetComponent<RectTransform>();
            float diamondYAnchor = secondaryRow ? 0.5f : 0.74f;
            pRt.anchorMin = new Vector2(0f, diamondYAnchor);
            pRt.anchorMax = new Vector2(0f, diamondYAnchor);
            pRt.pivot = new Vector2(0.5f, 0.5f);
            pRt.anchoredPosition = new Vector2(hasIndexCode ? 46f : 6f, 0f);
            pRt.sizeDelta = hasIndexCode ? new Vector2(7f, 7f) : new Vector2(8f, 8f);
            pRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            Image pointerImg = pGo.GetComponent<Image>();
            pointerImg.color = new Color(barSelected.r, barSelected.g, barSelected.b, 0f);
            pointerImg.raycastTarget = false;

            float textStartX = hasIndexCode ? 60f : 24f;
            float titleRightReserved = string.IsNullOrEmpty(rightTag) ? 0f : -136f;

            // Crisp Title text
            GameObject titleGo = new GameObject("TitleLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(slideGo.transform, false);
            RectTransform tRt = titleGo.GetComponent<RectTransform>();
            tRt.anchorMin = new Vector2(0f, secondaryRow ? 0f : 0.48f);
            tRt.anchorMax = new Vector2(1f, 1f);
            tRt.offsetMin = new Vector2(textStartX, 0f);
            tRt.offsetMax = new Vector2(titleRightReserved, 0f);
            TextMeshProUGUI titleTmp = titleGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            if (displayFont != null) titleTmp.font = displayFont;
            else if (runtimeUiFont != null) titleTmp.font = runtimeUiFont;
            titleTmp.text = title;
            titleTmp.fontSize = secondaryRow ? 21.5f : 25f;
            titleTmp.fontStyle = FontStyles.Bold;
            titleTmp.color = titleIdle;
            titleTmp.alignment = TextAlignmentOptions.MidlineLeft;
            titleTmp.textWrappingMode = TextWrappingModes.NoWrap;
            titleTmp.raycastTarget = false;

            TextMeshProUGUI subTmp = null;
            if (!secondaryRow && !string.IsNullOrEmpty(subtitle))
            {
                GameObject subGo = new GameObject("SubtitleLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
                subGo.transform.SetParent(slideGo.transform, false);
                RectTransform sRt = subGo.GetComponent<RectTransform>();
                sRt.anchorMin = new Vector2(0f, 0f);
                sRt.anchorMax = new Vector2(1f, 0.44f);
                sRt.offsetMin = new Vector2(textStartX, 0f);
                sRt.offsetMax = new Vector2(-8f, 0f);
                subTmp = subGo.GetComponent<TextMeshProUGUI>();
                if (runtimeUiFont != null) subTmp.font = runtimeUiFont;
                subTmp.text = subtitle;
                subTmp.fontSize = 17.5f;
                subTmp.fontStyle = FontStyles.Normal;
                subTmp.color = subIdle;
                subTmp.alignment = TextAlignmentOptions.MidlineLeft;
                subTmp.textWrappingMode = TextWrappingModes.NoWrap;
                subTmp.raycastTarget = false;
            }
            subtitleOut = subTmp;

            TextMeshProUGUI rightTmp = null;
            if (!string.IsNullOrEmpty(rightTag))
            {
                GameObject rGo = new GameObject("RightTag", typeof(RectTransform), typeof(TextMeshProUGUI));
                rGo.transform.SetParent(slideGo.transform, false);
                RectTransform rRt = rGo.GetComponent<RectTransform>();
                rRt.anchorMin = new Vector2(1f, secondaryRow ? 0f : 0.48f);
                rRt.anchorMax = new Vector2(1f, 1f);
                rRt.pivot = new Vector2(1f, 0.5f);
                rRt.anchoredPosition = new Vector2(-2f, 0f);
                rRt.sizeDelta = new Vector2(150f, 0f);
                rightTmp = rGo.GetComponent<TextMeshProUGUI>();
                TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();
                if (monoFont != null) rightTmp.font = monoFont;
                else if (runtimeUiFont != null) rightTmp.font = runtimeUiFont;
                rightTmp.text = rightTag;
                rightTmp.fontSize = 14f;
                rightTmp.fontStyle = FontStyles.Bold;
                rightTmp.color = new Color(subIdle.r, subIdle.g, subIdle.b, 0.86f);
                rightTmp.alignment = TextAlignmentOptions.MidlineRight;
                rightTmp.textWrappingMode = TextWrappingModes.NoWrap;
                rightTmp.raycastTarget = false;
            }

            HorrorMenuButtonVisual visual = go.AddComponent<HorrorMenuButtonVisual>();
            visual.Configure(
                btn,
                basePlate,
                sweepImg,
                barImg,
                topLineImg,
                bottomLineImg,
                rightLineImg,
                pointerImg,
                brackets,
                slideRt,
                titleTmp,
                subTmp,
                idxTmp,
                rightTmp,
                plateIdle,
                plateSelected,
                plateHover,
                barIdle,
                barSelected,
                barHover,
                borderIdle,
                borderSelected,
                borderHover,
                bracketIdle,
                bracketSelected,
                titleIdle,
                titleActive,
                subIdle,
                subActive,
                secondaryRow,
                idleBarW,
                activeBarW,
                idleBarH,
                activeBarH,
                contentSlideDistance: secondaryRow ? 6f : 8f);

            backdropAudio?.AttachButtonSfx(btn, includeSelectSfx: true, clickKind);
            return btn;
        }

        private static Image[] CreateCornerBrackets(Transform parent, Color initialColor, bool omitLeftVerticalLegs = false)
        {
            const float armLen = 10f;
            const float thickness = 1.5f;
            var imgs = new List<Image>(8);

            for (int i = 0; i < 4; i++)
            {
                bool isLeft = (i & 1) == 0;
                float ax = isLeft ? 0f : 1f;
                float ay = (i & 2) == 2 ? 0f : 1f;
                Vector2 anchor = new Vector2(ax, ay);

                GameObject hGo = new GameObject($"BracketH_{i}", typeof(RectTransform), typeof(Image));
                hGo.transform.SetParent(parent, false);
                RectTransform hRt = hGo.GetComponent<RectTransform>();
                hRt.anchorMin = anchor;
                hRt.anchorMax = anchor;
                hRt.pivot = anchor;
                hRt.anchoredPosition = Vector2.zero;
                hRt.sizeDelta = new Vector2(armLen, thickness);
                Image hImg = hGo.GetComponent<Image>();
                hImg.color = initialColor;
                hImg.raycastTarget = false;
                imgs.Add(hImg);

                if (!omitLeftVerticalLegs || !isLeft)
                {
                    GameObject vGo = new GameObject($"BracketV_{i}", typeof(RectTransform), typeof(Image));
                    vGo.transform.SetParent(parent, false);
                    RectTransform vRt = vGo.GetComponent<RectTransform>();
                    vRt.anchorMin = anchor;
                    vRt.anchorMax = anchor;
                    vRt.pivot = anchor;
                    vRt.anchoredPosition = Vector2.zero;
                    vRt.sizeDelta = new Vector2(thickness, armLen);
                    Image vImg = vGo.GetComponent<Image>();
                    vImg.color = initialColor;
                    vImg.raycastTarget = false;
                    imgs.Add(vImg);
                }
            }

            return imgs.ToArray();
        }

        private static void WireVerticalNavigation(List<Button> buttons)
        {
            int count = buttons.Count;
            if (count == 0) return;

            for (int i = 0; i < count; i++)
            {
                Button btn = buttons[i];
                if (btn == null) continue;
                Navigation nav = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = buttons[(i - 1 + count) % count],
                    selectOnDown = buttons[(i + 1) % count]
                };
                btn.navigation = nav;
            }
        }

        private void BuildGuidePanel(Color cardSurface, Color subCardSurface, Color borderCyan, Color borderSubtle, Color accentCyan, Color textPrimary, Color textMuted)
        {
            guidePanel = CreateModalCard("GuideModalPanel", transform, 960f, cardSurface, borderCyan);
            ConfigureVerticalGroup(guidePanel, new RectOffset(26, 26, 20, 18), 10f);

            GameObject hdr = CreateVerticalBlock("GuideHeader", guidePanel.transform, 3f);
            CreateLabel(hdr.transform, L("USS AETHELWULF  •  HỒ SƠ TÁC CHIẾN", "USS AETHELWULF  •  MISSION BRIEFING"), 0f, accentCyan, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            TextMeshProUGUI guideHdrTxt = CreateLabel(hdr.transform, L("HƯỚNG DẪN & VAI TRÒ PHI HÀNH ĐOÀN", "GUIDE & CREW ROLES"), 0f, textPrimary, 22f, FontStyles.Bold, TextAlignmentOptions.Center, 34f);
            guideHdrTxt.enableAutoSizing = true;
            guideHdrTxt.fontSizeMin = 15f;
            guideHdrTxt.fontSizeMax = 22f;

            // 4 Tabs
            GameObject tabRow = new GameObject("GuideTabRow", typeof(RectTransform), typeof(LayoutElement));
            tabRow.transform.SetParent(guidePanel.transform, false);
            tabRow.GetComponent<LayoutElement>().minHeight = 36f;
            tabRow.GetComponent<LayoutElement>().preferredHeight = 36f;
            HorizontalLayoutGroup tLayout = tabRow.AddComponent<HorizontalLayoutGroup>();
            tLayout.spacing = 8f;
            tLayout.childControlWidth = true;
            tLayout.childControlHeight = true;
            tLayout.childForceExpandWidth = true;

            guideTabButtons.Clear();
            guideTabContents.Clear();
            guideMinigameCards.Clear();
            string[] tabTitles =
            {
                L("1. MỤC TIÊU SINH TỒN", "1. OBJECTIVES"),
                L("2. ĐIỀU KHIỂN", "2. CONTROLS"),
                L("3. VAI TRÒ & THE SHADE", "3. ROLES & SHADE"),
                L("4. HỌC MINIGAME (8)", "4. MINIGAME LAB (8)")
            };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                Button tBtn = CreateStyledButton(tabRow.transform, tabTitles[i], new Color(0.06f, 0.08f, 0.13f, 1f), 0f, 36f, 12.5f);
                guideTabButtons.Add((tBtn, tBtn.GetComponent<Image>()));
                tBtn.onClick.AddListener(() => SetGuideTab(idx));
            }

            // Tab 1: Nhiệm vụ
            GameObject tab1 = CreateVerticalBlock("GuideTab1_Mission", guidePanel.transform, 8f);
            GameObject missionBox = CreateSubCard("MissionBox", tab1.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 14, 14), 8f);
            CreateLabel(missionBox.transform, L("QUY TRÌNH SINH TỒN 3 GIAI ĐOẠN", "3-PHASE SURVIVAL PROTOCOL"), 0f, accentCyan, 14f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            CreateLabel(missionBox.transform, L("• Giai đoạn 1 — Khôi phục Tầng Dưới: Tìm và sửa đủ các trạm máy (Node B điều phối tuyến điện & cửa hành lang).", "• Phase 1 — Lower Deck Repairs: Locate and repair required stations (Node B controls power & blast doors)."), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(missionBox.transform, L("• Giai đoạn 2 — Kích hoạt Lò Phản Ứng: Vào Reactor Core ở tầng sâu nhất để gạt cần khởi động lại lò.", "• Phase 2 — Reactor Activation: Head to the Reactor Core and pull the emergency activation lever."), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(missionBox.transform, L("• Giai đoạn 3 — Chạy Thoát về Phòng An Toàn: Chạy qua Airlock, rẽ cửa Tây về Phòng An Toàn trước khi đồng hồ Meltdown về 00:00.", "• Phase 3 — Evacuate to Safe Room: Sprint through Airlock into Safe Room (West door) before meltdown reaches 00:00."), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject sanityBox = CreateSubCard("SanityInfoBox", tab1.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 6f);
            CreateLabel(sanityBox.transform, L("SINH TỒN & LÝ TRÍ (SANITY)", "HEALTH & SANITY"), 0f, new Color(0.98f, 0.78f, 0.28f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(sanityBox.transform, L("• Bóng tối làm tụt Sanity liên tục; đèn pin [F] giảm 50% tụt & làm lộ The Shade — đứng dưới Đèn An Toàn / gần đồng đội / đèn Drone UV để hồi phục.", "• Darkness drains Sanity steadily; flashlight [F] halves drain & exposes The Shade — stay under Safe Lights, near allies, or Drone UV to recover."), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(sanityBox.transform, L("• Bạn chịu được tối đa 5 nhát chém từ The Shade trước khi gục (Downed) — giữ [E] bên đồng đội gục để cứu dậy.", "• Survivors withstand up to 5 Shade slashes before going Downed — hold [E] near downed allies to revive."), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject slideshowBox = CreateSubCard("OnboardingSlideshowBox", tab1.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 10, 10), 0f);
            CreateOnboardingSlideshowRow(
                slideshowBox.transform,
                L("Hướng dẫn tổng quan & vai trò khi vào trận:", "Match Overview & Role Briefing:"),
                13.5f,
                out guideSlideshowToggleBg,
                out guideSlideshowToggleText);
            guideTabContents.Add(tab1);

            // Tab 2: Điều khiển
            GameObject tab2 = CreateVerticalBlock("GuideTab2_Controls", guidePanel.transform, 8f);
            GameObject controlsBox = CreateSubCard("ControlsBox", tab2.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 14, 14), 8f);
            CreateLabel(controlsBox.transform, L("PHI HÀNH ĐOÀN (SURVIVOR)", "CREW SURVIVOR CONTROLS"), 0f, accentCyan, 14f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            CreateLabel(controlsBox.transform, L("• [WASD / Shift]: Di chuyển & Chạy nhanh   •   [E]: Tương tác / Sửa trạm / Đóng mở cửa / Cứu đồng đội", "• [WASD / Shift]: Move & Sprint   •   [E]: Interact / Repair / Toggle Doors / Revive"), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(controlsBox.transform, L("• [F]: Bật/Tắt đèn pin   •   [M]: Bản đồ   •   [G]: Đánh dấu chiến thuật   •   [H]: Bảng phím tắt", "• [F]: Flashlight   •   [M]: Tactical Map   •   [G]: Tactical Ping   •   [H]: Controls Help"), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(controlsBox.transform, L("• [Enter]: Nhắn tin đội   •   [V] (Giữ): Bộ đàm Voice toàn bản đồ   •   [Esc]: Tạm dừng / Cài đặt", "• [Enter]: Team Chat   •   [V] (Hold): Map-wide Radio Voice   •   [Esc]: Pause Menu"), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject droneCtrlBox = CreateSubCard("DroneControlsBox", tab2.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 6f);
            CreateLabel(droneCtrlBox.transform, L("ĐIỀU KHIỂN DRONE TRINH SÁT", "RECON DRONE CONTROLS"), 0f, new Color(0.24f, 0.80f, 0.96f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(droneCtrlBox.transform, L("• [WASD] + Chuột: Lái Drone & xoay đèn pin   •   [Q / Chuột Trái]: Chiếu tia UV làm chậm The Shade", "• [WASD] + Mouse: Steer Drone & Spotlight   •   [Q / LMB]: UV Flash Burst slows The Shade"), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            CreateLabel(droneCtrlBox.transform, L("• [E]: Đóng/mở cửa thường hoặc MỞ TẠM cửa Node B / Airlock 1.5s   •   [Esc / Space]: Tự bay về sạc", "• [E]: Toggle manual doors or TEMP OPEN Node B / Airlock 1.5s   •   [Esc / Space]: Auto-Return to Dock"), 0f, textPrimary, 13.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            guideTabContents.Add(tab2);

            // Tab 3: Vai trò & The Shade
            GameObject tab3 = CreateVerticalBlock("GuideTab3_Roles", guidePanel.transform, 8f);
            GameObject rEng = CreateSubCard("RoleCard_Eng", tab3.transform, subCardSurface, new Color(0.96f, 0.66f, 0.20f, 0.55f), new RectOffset(14, 14, 10, 10), 4f);
            CreateLabel(rEng.transform, L("KỸ SƯ (ENGINEER)", "ENGINEER"), 0f, new Color(0.96f, 0.66f, 0.20f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(rEng.transform, L("Chỉ cần 3 bước thay vì 5 (-40% số bước), 140 Thể lực và có hào quang trấn an Sanity đồng đội xung quanh.", "Repairs take only 3 steps vs 5 (-40% steps), 140 Stamina, and radiates a Sanity recovery aura."), 0f, textPrimary, 13f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject rDrone = CreateSubCard("RoleCard_Drone", tab3.transform, subCardSurface, new Color(0.24f, 0.80f, 0.96f, 0.55f), new RectOffset(14, 14, 10, 10), 4f);
            CreateLabel(rDrone.transform, L("ĐIỀU KHIỂN DRONE (DRONE OPERATOR)", "DRONE OPERATOR"), 0f, new Color(0.24f, 0.80f, 0.96f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(rDrone.transform, L("Lái Drone tại Khoang Khí Áp: radar quét toàn khu, chiếu UV làm chậm Shade và mở tạm cửa Node B / Airlock 1.5s.", "Pilots Recon Drone from Airlock: radar sweep, UV slow burst, and 1.5s remote Node B / Airlock door override."), 0f, textPrimary, 13f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject rLog = CreateSubCard("RoleCard_Log", tab3.transform, subCardSurface, new Color(0.26f, 0.88f, 0.60f, 0.55f), new RectOffset(14, 14, 10, 10), 4f);
            CreateLabel(rLog.transform, L("HẬU CẦN (LOGISTICS — EMP)", "LOGISTICS (EMP)"), 0f, new Color(0.26f, 0.88f, 0.60f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(rLog.transform, L("Phóng xung EMP [Q] làm choáng The Shade 3s để giải vây và cứu đồng đội nhanh hơn 25%.", "Triggers [Q] EMP shockwave stunning The Shade for 3s and revives downed allies 25% faster."), 0f, textPrimary, 13f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject rShade = CreateSubCard("RoleCard_Shade", tab3.transform, subCardSurface, new Color(0.94f, 0.24f, 0.28f, 0.65f), new RectOffset(14, 14, 10, 10), 4f);
            CreateLabel(rShade.transform, L("THE SHADE (QUÁI VẬT SĂN MỒI)", "THE SHADE (HUNTER)"), 0f, new Color(0.96f, 0.30f, 0.32f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            CreateLabel(rShade.transform, L("[Chuột Trái/F] Chém 20 HP (5 nhát gục) • [Chuột Phải/Space] Lướt • Giữ [E] ở cửa Node B đóng để cạy mở 8s hoặc đập trạm điện Node B.", "[LMB/F] 20 DMG Slash (5-hit down) • [RMB/Space] Shadow Dash • Hold [E] to pry closed Node B doors (8s) or sabotage Node B Power Hub."), 0f, textPrimary, 13f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);
            guideTabContents.Add(tab3);

            // Tab 4: Minigame Tutorial & Practice Lab
            GameObject tab4 = CreateVerticalBlock("GuideTab4_MinigameLab", guidePanel.transform, 8f);
            GameObject labHeaderCard = CreateSubCard("MinigameLabHeaderCard", tab4.transform, subCardSurface, borderSubtle, new RectOffset(14, 14, 10, 10), 6f);
            GameObject labTopRow = new GameObject("LabTopRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            labTopRow.transform.SetParent(labHeaderCard.transform, false);
            labTopRow.GetComponent<LayoutElement>().preferredHeight = 32f;
            HorizontalLayoutGroup labTopHlg = labTopRow.GetComponent<HorizontalLayoutGroup>();
            labTopHlg.spacing = 8f;
            labTopHlg.childControlWidth = true;
            labTopHlg.childControlHeight = true;

            guideMinigameProgressText = CreateLabel(labTopRow.transform, string.Empty, 0f, accentCyan, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 28f);
            SetFlexibleWidth(guideMinigameProgressText.gameObject, 1f);

            Button popupToggleBtn = CreateStyledButton(labTopRow.transform, L("Gợi ý trong trận: BẬT", "In-Match Popups: ON"), new Color(0.08f, 0.14f, 0.22f, 1f), 185f, 30f, 11.5f);
            guideMinigamePopupToggleBg = popupToggleBtn.GetComponent<Image>();
            guideMinigamePopupToggleText = popupToggleBtn.GetComponentInChildren<TextMeshProUGUI>();
            popupToggleBtn.onClick.AddListener(() =>
            {
                bool nextDisabled = !MinigameTutorialCatalog.AreInMatchPopupsDisabled();
                MinigameTutorialCatalog.SetInMatchPopupsDisabled(nextDisabled);
                RefreshGuideMinigameTab();
            });

            Button resetLabBtn = CreateStyledButton(labTopRow.transform, L("Đặt lại", "Reset"), new Color(0.14f, 0.12f, 0.16f, 1f), 82f, 30f, 11.5f);
            resetLabBtn.onClick.AddListener(() =>
            {
                MinigameTutorialCatalog.ResetAllProgress();
                ContextualOnboardingHUD.ResetProgress();
                RefreshGuideMinigameTab();
            });

            Button tourBtn = CreateStyledButton(labTopRow.transform, L("HỌC TUẦN TỰ (1→8)", "GUIDED TOUR (1→8)"), new Color(0.08f, 0.41f, 0.46f, 1f), 178f, 30f, 12f);
            tourBtn.onClick.AddListener(() =>
            {
                MinigameTutorialUI.OpenPracticeMinigame(MinigameTutorialCatalog.GetFirstUnlearnedOrFirst());
            });

            CreateLabel(labHeaderCard.transform,
                L("Chọn bất kỳ minigame nào bên dưới để thực hành trực tiếp với hướng dẫn từng bước (không sợ The Shade).",
                  "Launch any minigame below for hands-on interactive practice with step-by-step guidance (safe from The Shade)."),
                0f, textMuted, 12f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 18f);

            IReadOnlyList<MinigameTutorialCatalog.Entry> mgEntries = MinigameTutorialCatalog.Entries;
            for (int rowIdx = 0; rowIdx < mgEntries.Count; rowIdx += 2)
            {
                GameObject gridRow = new GameObject($"MinigameGridRow_{rowIdx / 2}", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                gridRow.transform.SetParent(tab4.transform, false);
                gridRow.GetComponent<LayoutElement>().preferredHeight = 76f;
                HorizontalLayoutGroup gHlg = gridRow.GetComponent<HorizontalLayoutGroup>();
                gHlg.spacing = 8f;
                gHlg.childControlWidth = true;
                gHlg.childControlHeight = true;
                gHlg.childForceExpandWidth = true;

                for (int col = 0; col < 2 && rowIdx + col < mgEntries.Count; col++)
                {
                    MinigameTutorialCatalog.Entry entry = mgEntries[rowIdx + col];
                    GameObject card = CreateSubCard($"MgCard_{entry.Type}", gridRow.transform, subCardSurface, borderSubtle, new RectOffset(12, 12, 8, 8), 4f);
                    Outline cardOl = card.GetComponent<Outline>();

                    GameObject topLine = new GameObject("TopLine", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                    topLine.transform.SetParent(card.transform, false);
                    topLine.GetComponent<LayoutElement>().preferredHeight = 24f;
                    HorizontalLayoutGroup topHlg = topLine.GetComponent<HorizontalLayoutGroup>();
                    topHlg.spacing = 6f;
                    topHlg.childControlWidth = true;
                    topHlg.childControlHeight = true;

                    TextMeshProUGUI titleLbl = CreateLabel(topLine.transform, entry.LocalizedTitle, 0f, textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
                    titleLbl.enableAutoSizing = true;
                    titleLbl.fontSizeMin = 11f;
                    titleLbl.fontSizeMax = 13f;
                    SetFlexibleWidth(titleLbl.gameObject, 1f);

                    GameObject badgeGo = new GameObject("StatusBadge", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                    badgeGo.transform.SetParent(topLine.transform, false);
                    badgeGo.GetComponent<LayoutElement>().preferredWidth = 98f;
                    badgeGo.GetComponent<LayoutElement>().preferredHeight = 20f;
                    Image badgeImg = badgeGo.GetComponent<Image>();
                    badgeImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
                    badgeImg.type = Image.Type.Sliced;
                    TextMeshProUGUI badgeTxt = CreateLabel(badgeGo.transform, string.Empty, 0f, Color.white, 10.5f, FontStyles.Bold, TextAlignmentOptions.Center, 20f);
                    RectTransform bTxtRt = badgeTxt.GetComponent<RectTransform>();
                    bTxtRt.anchorMin = Vector2.zero;
                    bTxtRt.anchorMax = Vector2.one;
                    bTxtRt.offsetMin = Vector2.zero;
                    bTxtRt.offsetMax = Vector2.zero;

                    GameObject botLine = new GameObject("BotLine", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                    botLine.transform.SetParent(card.transform, false);
                    botLine.GetComponent<LayoutElement>().preferredHeight = 32f;
                    HorizontalLayoutGroup botHlg = botLine.GetComponent<HorizontalLayoutGroup>();
                    botHlg.spacing = 8f;
                    botHlg.childControlWidth = true;
                    botHlg.childControlHeight = true;

                    TextMeshProUGUI descLbl = CreateLabel(botLine.transform, entry.LocalizedShortDesc, 0f, textMuted, 11.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, 30f);
                    descLbl.enableAutoSizing = true;
                    descLbl.fontSizeMin = 9.5f;
                    descLbl.fontSizeMax = 11.5f;
                    SetFlexibleWidth(descLbl.gameObject, 1f);

                    Button playBtn = CreateStyledButton(botLine.transform, L("THỰC HÀNH", "PRACTICE"), new Color(0.11f, 0.23f, 0.38f, 1f), 104f, 28f, 11.5f);
                    TaskMinigameType capturedType = entry.Type;
                    playBtn.onClick.AddListener(() => MinigameTutorialUI.OpenPracticeMinigame(capturedType));

                    guideMinigameCards.Add((capturedType, badgeTxt, badgeImg, cardOl));
                }
            }

            guideTabContents.Add(tab4);
            RefreshGuideMinigameTab();

            SetGuideTab(selectedGuideTabIndex);

            Button closeBtn = CreateStyledButton(guidePanel.transform, L("← QUAY LẠI MENU CHÍNH (ESC)", "← BACK TO MAIN MENU (ESC)"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 40f, 14.5f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            closeBtn.onClick.AddListener(ShowMainMenuView);
            LayoutRebuilder.ForceRebuildLayoutImmediate(guidePanel.GetComponent<RectTransform>());
        }

        private void SetGuideTab(int index)
        {
            if (guideTabContents.Count == 0) return;
            selectedGuideTabIndex = Mathf.Clamp(index, 0, guideTabContents.Count - 1);
            Color activeCol = SciFiUiTheme.ButtonTeal;
            Color idleCol = new Color(0.06f, 0.08f, 0.13f, 1f);

            for (int i = 0; i < guideTabContents.Count; i++)
            {
                if (guideTabContents[i] != null)
                {
                    guideTabContents[i].SetActive(i == selectedGuideTabIndex);
                }
            }
            for (int i = 0; i < guideTabButtons.Count; i++)
            {
                var item = guideTabButtons[i];
                bool selected = i == selectedGuideTabIndex;
                ApplyButtonTint(item.btn, item.bg, selected ? activeCol : idleCol);
                AddOutline(item.btn.gameObject, selected
                    ? SciFiUiTheme.BorderCyan
                    : new Color(0.32f, 0.38f, 0.48f, 0.35f), selected ? 1.4f : 1f);
            }
            if (guidePanel != null && guidePanel.activeInHierarchy)
            {
                RectTransform rt = guidePanel.GetComponent<RectTransform>();
                float safeScale = GetSafeModalScale(rt);
                rt.localScale = new Vector3(safeScale, safeScale, 1f);
            }
        }

        private void HandleMinigameTutorialProgressChanged()
        {
            RefreshGuideMinigameTab();
        }

        private void RefreshGuideMinigameTab()
        {
            if (guideMinigameProgressText != null)
            {
                int learned = MinigameTutorialCatalog.GetLearnedCount();
                int total = MinigameTutorialCatalog.TotalCount;
                guideMinigameProgressText.text = L(
                    $"PHÒNG TẬP MINIGAME  •  ĐÃ THÀNH THẠO: <color=#22C55E>{learned}/{total}</color>",
                    $"MINIGAME LAB  •  MASTERED: <color=#22C55E>{learned}/{total}</color>");
            }

            if (guideMinigamePopupToggleText != null)
            {
                bool popupsOn = !MinigameTutorialCatalog.AreInMatchPopupsDisabled();
                guideMinigamePopupToggleText.text = popupsOn
                    ? L("Gợi ý lần đầu: BẬT", "First-Time Popups: ON")
                    : L("Gợi ý lần đầu: TẮT", "First-Time Popups: OFF");
                if (guideMinigamePopupToggleBg != null)
                {
                    guideMinigamePopupToggleBg.color = popupsOn
                        ? new Color(0.08f, 0.34f, 0.28f, 1f)
                        : new Color(0.18f, 0.14f, 0.16f, 1f);
                }
            }

            for (int i = 0; i < guideMinigameCards.Count; i++)
            {
                var card = guideMinigameCards[i];
                bool learned = MinigameTutorialCatalog.IsMinigameLearned(card.type);
                if (card.statusText != null)
                {
                    card.statusText.text = learned
                        ? L("✓ ĐÃ HỌC", "✓ LEARNED")
                        : L("CHƯA HỌC", "NEW");
                    card.statusText.color = learned ? Color.white : new Color(0.96f, 0.78f, 0.32f, 1f);
                }
                if (card.statusBg != null)
                {
                    card.statusBg.color = learned
                        ? new Color(0.12f, 0.56f, 0.38f, 0.96f)
                        : new Color(0.18f, 0.16f, 0.10f, 0.90f);
                }
                if (card.cardOutline != null)
                {
                    card.cardOutline.effectColor = learned
                        ? new Color(0.18f, 0.76f, 0.52f, 0.55f)
                        : new Color(0.32f, 0.40f, 0.52f, 0.36f);
                }
            }
        }

        private void BuildSettingsPanel(Color cardSurface, Color subCardSurface, Color borderCyan, Color borderSubtle, Color accentCyan, Color textPrimary, Color textMuted)
        {
            settingsPanel = CreateModalCard("SettingsModalPanel", transform, 720f, cardSurface, borderCyan);
            ConfigureVerticalGroup(settingsPanel, new RectOffset(26, 26, 20, 20), 10f);

            GameObject hdr = CreateVerticalBlock("SettingsHeader", settingsPanel.transform, 4f);
            CreateLabel(hdr.transform, L("USS AETHELWULF  •  HỆ THỐNG CẤU HÌNH", "USS AETHELWULF  •  SYSTEM SETTINGS"), 0f, accentCyan, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 18f);
            TextMeshProUGUI setHdrTxt = CreateLabel(hdr.transform, L("CÀI ĐẶT TRÒ CHƠI", "GAME SETTINGS"), 0f, textPrimary, 22f, FontStyles.Bold, TextAlignmentOptions.Center, 38f);
            setHdrTxt.enableAutoSizing = true;
            setHdrTxt.fontSizeMin = 15f;
            setHdrTxt.fontSizeMax = 22f;

            GameObject avCard = CreateSubCard("AudioVideoCard", settingsPanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 10f);

            // Volume row
            GameObject volHdrRow = new GameObject("VolHdrRow", typeof(RectTransform), typeof(LayoutElement));
            volHdrRow.transform.SetParent(avCard.transform, false);
            volHdrRow.GetComponent<LayoutElement>().minHeight = 22f;
            volHdrRow.GetComponent<LayoutElement>().preferredHeight = 22f;
            HorizontalLayoutGroup vhl = volHdrRow.AddComponent<HorizontalLayoutGroup>();
            vhl.childControlWidth = true;
            vhl.childControlHeight = true;
            TextMeshProUGUI volLbl = CreateLabel(volHdrRow.transform, L("Âm lượng tổng:", "Master Audio Volume:"), 0f, textPrimary, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            SetFlexibleWidth(volLbl.gameObject, 1f);
            volumeValueText = CreateLabel(volHdrRow.transform, "85%", 70f, accentCyan, 14f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 22f);

            volumeSlider = CreateVolumeSlider(avCard.transform);
            volumeSlider.onValueChanged.AddListener(v =>
            {
                pendingVolume = Mathf.Clamp01(v);
                AudioListener.volume = pendingVolume;
                if (volumeValueText != null) volumeValueText.text = $"{Mathf.RoundToInt(pendingVolume * 100f)}%";
            });

            // Fullscreen row
            GameObject fsRow = new GameObject("FullscreenRow", typeof(RectTransform), typeof(LayoutElement));
            fsRow.transform.SetParent(avCard.transform, false);
            fsRow.GetComponent<LayoutElement>().minHeight = 36f;
            fsRow.GetComponent<LayoutElement>().preferredHeight = 36f;
            HorizontalLayoutGroup fsl = fsRow.AddComponent<HorizontalLayoutGroup>();
            fsl.spacing = 10f;
            fsl.childControlWidth = true;
            fsl.childControlHeight = true;
            fsl.childForceExpandWidth = false;
            fsl.childAlignment = TextAnchor.MiddleLeft;
            TextMeshProUGUI fsLbl = CreateLabel(fsRow.transform, L("Chế độ hiển thị màn hình:", "Display Mode:"), 0f, textPrimary, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 24f);
            SetFlexibleWidth(fsLbl.gameObject, 1f);

            fullscreenToggleButton = CreateStyledButton(fsRow.transform, L("TOÀN MÀN HÌNH", "FULLSCREEN"),
                new Color(0.10f, 0.13f, 0.19f, 1f), 210f, 34f, 13f);
            SetFlexibleWidth(fullscreenToggleButton.gameObject, 0f);
            fullscreenToggleText = fullscreenToggleButton.GetComponentInChildren<TextMeshProUGUI>();
            fullscreenToggleButton.onClick.AddListener(() =>
            {
                pendingFullscreen = !pendingFullscreen;
                backdropAudio?.SetFullscreen(pendingFullscreen);
                RefreshFullscreenLabel(pendingFullscreen);
            });

            // Language row
            GameObject langRow = new GameObject("LanguageRow", typeof(RectTransform), typeof(LayoutElement));
            langRow.transform.SetParent(avCard.transform, false);
            langRow.GetComponent<LayoutElement>().minHeight = 36f;
            langRow.GetComponent<LayoutElement>().preferredHeight = 36f;
            HorizontalLayoutGroup lgl = langRow.AddComponent<HorizontalLayoutGroup>();
            lgl.spacing = 10f;
            lgl.childControlWidth = true;
            lgl.childControlHeight = true;
            lgl.childForceExpandWidth = false;
            lgl.childAlignment = TextAnchor.MiddleLeft;
            TextMeshProUGUI langLbl = CreateLabel(langRow.transform, L("Ngôn ngữ:", "Language:"), 0f, textPrimary, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 24f);
            SetFlexibleWidth(langLbl.gameObject, 1f);

            languageToggleButton = CreateStyledButton(langRow.transform, GameLocalization.IsEnglish ? "ENGLISH" : "TIẾNG VIỆT",
                new Color(0.12f, 0.22f, 0.30f, 1f), 210f, 34f, 13f);
            SetFlexibleWidth(languageToggleButton.gameObject, 0f);
            languageToggleText = languageToggleButton.GetComponentInChildren<TextMeshProUGUI>();
            languageToggleButton.onClick.AddListener(() =>
            {
                GameLanguage nextLang = GameLocalization.IsEnglish ? GameLanguage.Vietnamese : GameLanguage.English;
                GameLocalization.SetLanguage(nextLang);
            });

            // Microphone & Radio info row
            GameObject micRow = new GameObject("MicInfoRow", typeof(RectTransform), typeof(LayoutElement));
            micRow.transform.SetParent(avCard.transform, false);
            micRow.GetComponent<LayoutElement>().minHeight = 26f;
            micRow.GetComponent<LayoutElement>().preferredHeight = 26f;
            HorizontalLayoutGroup mhl = micRow.AddComponent<HorizontalLayoutGroup>();
            mhl.spacing = 10f;
            mhl.childControlWidth = true;
            mhl.childControlHeight = true;
            mhl.childAlignment = TextAnchor.MiddleLeft;
            TextMeshProUGUI micLbl = CreateLabel(micRow.transform, L("Micro bộ đàm (Giữ [V] trong trận):", "Radio Mic (Hold [V] in-match):"), 0f, textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            SetFlexibleWidth(micLbl.gameObject, 1f);
            string micDeviceName = Microphone.devices != null && Microphone.devices.Length > 0
                ? Microphone.devices[0]
                : L("Chưa phát hiện Micro", "No Mic Detected");
            settingsMicValueText = CreateLabel(micRow.transform, micDeviceName, 240f,
                Microphone.devices != null && Microphone.devices.Length > 0 ? new Color(0.28f, 0.90f, 0.56f, 1f) : new Color(0.96f, 0.56f, 0.28f, 1f),
                12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 22f);
            settingsMicValueText.textWrappingMode = TextWrappingModes.NoWrap;
            settingsMicValueText.overflowMode = TextOverflowModes.Ellipsis;

            CreateOnboardingSlideshowRow(
                avCard.transform,
                L("Hướng dẫn tổng quan khi vào trận:", "Match Overview Briefing:"),
                13f,
                out settingsSlideshowToggleBg,
                out settingsSlideshowToggleText);
            RefreshOnboardingSlideshowControls();

            // Profile card
            GameObject netCard = CreateSubCard("ProfileNetCard", settingsPanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 8f);
            CreateLabel(netCard.transform, L("Tên hiển thị trong phòng (không đổi tên tài khoản):", "Room Display Name (does not change account username):"), 0f, textPrimary, 13f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            settingsNameInputField = CreateInputField(netCard.transform, L("Nhập tên hiển thị...", "Enter display name..."), 24, 38f);

            GameObject settingsActionsRow = new GameObject("SettingsActionsRow", typeof(RectTransform), typeof(LayoutElement));
            settingsActionsRow.transform.SetParent(settingsPanel.transform, false);
            LayoutElement sarLe = settingsActionsRow.GetComponent<LayoutElement>();
            sarLe.minHeight = 42f;
            sarLe.preferredHeight = 42f;
            HorizontalLayoutGroup sarLayout = settingsActionsRow.AddComponent<HorizontalLayoutGroup>();
            sarLayout.spacing = 12f;
            sarLayout.childControlWidth = true;
            sarLayout.childControlHeight = true;
            sarLayout.childForceExpandWidth = true;
            sarLayout.childForceExpandHeight = false;

            Button cancelBtn = CreateStyledButton(settingsActionsRow.transform, L("HỦY (ESC)", "CANCEL (ESC)"),
                new Color(0.08f, 0.10f, 0.15f, 1f), 0f, 42f, 14f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            cancelBtn.onClick.AddListener(CancelSettingsAndReturn);

            Button saveBackBtn = CreateStyledButton(settingsActionsRow.transform, L("LƯU & ĐÓNG", "SAVE & CLOSE"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 42f, 15f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            saveBackBtn.onClick.AddListener(ApplyAndCloseSettings);
        }

        private Slider CreateVolumeSlider(Transform parent)
        {
            GameObject go = new GameObject("VolumeSlider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 24f;
            le.preferredHeight = 24f;

            GameObject bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(go.transform, false);
            RectTransform bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.25f);
            bgRt.anchorMax = new Vector2(1f, 0.75f);
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bg.GetComponent<Image>().color = new Color(0.02f, 0.04f, 0.08f, 1f);

            GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
            fillArea.transform.SetParent(go.transform, false);
            RectTransform faRt = fillArea.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.25f);
            faRt.anchorMax = new Vector2(1f, 0.75f);
            faRt.offsetMin = Vector2.zero;
            faRt.offsetMax = Vector2.zero;

            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(fillArea.transform, false);
            fill.GetComponent<Image>().color = new Color(0.88f, 0.22f, 0.24f, 1f);
            RectTransform fillRt = fill.GetComponent<RectTransform>();
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;

            GameObject handleArea = new GameObject("Handle Slide Area", typeof(RectTransform));
            handleArea.transform.SetParent(go.transform, false);
            RectTransform haRt = handleArea.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero;
            haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(8f, 0f);
            haRt.offsetMax = new Vector2(-8f, 0f);

            GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(handleArea.transform, false);
            RectTransform hRt = handle.GetComponent<RectTransform>();
            hRt.sizeDelta = new Vector2(18f, 24f);
            handle.GetComponent<Image>().color = Color.white;

            Slider slider = go.GetComponent<Slider>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.fillRect = fillRt;
            slider.handleRect = hRt;
            slider.targetGraphic = handle.GetComponent<Image>();
            SciFiUiTheme.StyleSlider(slider, SciFiUiTheme.TrackBg, SciFiUiTheme.AccentCrimson, SciFiUiTheme.AccentCrimson);
            return slider;
        }

        private void SyncSettingsInputsFromState()
        {
            pendingVolume = backdropAudio != null ? backdropAudio.SavedVolume : AudioListener.volume;
            if (volumeSlider != null)
            {
                volumeSlider.SetValueWithoutNotify(pendingVolume);
                if (volumeValueText != null) volumeValueText.text = $"{Mathf.RoundToInt(pendingVolume * 100f)}%";
            }

            pendingFullscreen = backdropAudio != null ? backdropAudio.SavedFullscreen : Screen.fullScreen;
            RefreshFullscreenLabel(pendingFullscreen);

            if (settingsNameInputField != null && nameInputField != null)
            {
                settingsNameInputField.text = nameInputField.text;
            }
            RefreshOnboardingSlideshowControls();
        }

        private void CreateOnboardingSlideshowRow(
            Transform parent,
            string labelText,
            float labelFontSize,
            out Image toggleBg,
            out TextMeshProUGUI toggleText)
        {
            GameObject row = new GameObject("OnboardingSlideshowRow", typeof(RectTransform), typeof(LayoutElement));
            row.transform.SetParent(parent, false);
            row.GetComponent<LayoutElement>().minHeight = 36f;
            row.GetComponent<LayoutElement>().preferredHeight = 36f;
            HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childAlignment = TextAnchor.MiddleLeft;

            TextMeshProUGUI lbl = CreateLabel(row.transform, labelText, 0f, Color.white, labelFontSize, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 24f);
            SetFlexibleWidth(lbl.gameObject, 1f);

            Button toggleBtn = CreateStyledButton(row.transform, string.Empty,
                new Color(0.08f, 0.34f, 0.28f, 1f), 170f, 34f, 12f);
            SetFlexibleWidth(toggleBtn.gameObject, 0f);
            toggleBg = toggleBtn.GetComponent<Image>();
            toggleText = toggleBtn.GetComponentInChildren<TextMeshProUGUI>();
            toggleBtn.onClick.AddListener(() =>
            {
                bool nextDisabled = !MatchOnboardingSlideshowUI.IsDisabledByPreference();
                MatchOnboardingSlideshowUI.SetDisabledByPreference(nextDisabled);
                RefreshOnboardingSlideshowControls();
            });

            Button previewBtn = CreateStyledButton(row.transform, L("XEM HƯỚNG DẪN", "VIEW BRIEFING"),
                new Color(0.08f, 0.36f, 0.44f, 1f), 156f, 34f, 12f);
            SetFlexibleWidth(previewBtn.gameObject, 0f);
            previewBtn.onClick.AddListener(() =>
            {
                MatchOnboardingSlideshowUI.OpenPreview(selectedSoloRole);
            });
        }

        private void RefreshOnboardingSlideshowControls()
        {
            bool autoShow = !MatchOnboardingSlideshowUI.IsDisabledByPreference();
            string label = autoShow
                ? L("Tự hiện vào trận: BẬT", "Auto-Show: ON")
                : L("Tự hiện vào trận: TẮT", "Auto-Show: OFF");
            Color bgCol = autoShow
                ? new Color(0.08f, 0.34f, 0.28f, 1f)
                : new Color(0.22f, 0.14f, 0.16f, 1f);

            if (settingsSlideshowToggleText != null) settingsSlideshowToggleText.text = label;
            if (settingsSlideshowToggleBg != null) settingsSlideshowToggleBg.color = bgCol;
            if (guideSlideshowToggleText != null) guideSlideshowToggleText.text = label;
            if (guideSlideshowToggleBg != null) guideSlideshowToggleBg.color = bgCol;
        }

        private void RefreshFullscreenLabel(bool isFullscreen)
        {
            if (fullscreenToggleText != null)
            {
                fullscreenToggleText.text = isFullscreen
                    ? L("TOÀN MÀN HÌNH", "FULLSCREEN")
                    : L("CỬA SỔ", "WINDOWED");
            }
        }

        private void RefreshLanguageButtonLabel()
        {
            if (languageToggleText != null)
            {
                languageToggleText.text = GameLocalization.IsEnglish ? "ENGLISH" : "TIẾNG VIỆT";
            }
        }

        private void CancelSettingsAndReturn()
        {
            if (backdropAudio != null)
            {
                AudioListener.volume = backdropAudio.SavedVolume;
                if (pendingFullscreen != fullscreenBeforeSettings)
                {
                    backdropAudio.SetFullscreen(fullscreenBeforeSettings);
                }
            }
            if (GameLocalization.CurrentLanguage != languageBeforeSettings)
            {
                GameLocalization.SetLanguage(languageBeforeSettings);
            }
            ShowMainMenuView();
        }

        private void ApplyAndCloseSettings()
        {
            if (backdropAudio != null)
            {
                backdropAudio.SetMasterVolume(pendingVolume);
                backdropAudio.SetFullscreen(pendingFullscreen);
            }

            if (settingsNameInputField != null && !string.IsNullOrWhiteSpace(settingsNameInputField.text))
            {
                string trimmed = settingsNameInputField.text.Trim();
                SaveDisplayName(trimmed);
                if (nameInputField != null) nameInputField.text = trimmed;
            }

            ShowMainMenuView();
        }

        private void BuildSoloSetupPanel(Color cardSurface, Color subCardSurface, Color borderCyan, Color borderSubtle, Color accentCyan, Color textPrimary, Color textMuted)
        {
            soloSetupPanel = CreateModalCard("SoloSetupModalPanel", transform, 800f, cardSurface, borderCyan);
            ConfigureVerticalGroup(soloSetupPanel, new RectOffset(28, 28, 24, 24), 12f);

            GameObject hdr = CreateVerticalBlock("SoloHeader", soloSetupPanel.transform, 4f);
            CreateLabel(hdr.transform, L("USS AETHELWULF  •  NHIỆM VỤ ĐỘC LẬP", "USS AETHELWULF  •  SOLO DEPLOYMENT"), 0f, accentCyan, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(hdr.transform, L("CHUẨN BỊ XUẤT KÍCH (CHƠI ĐƠN)", "SOLO MISSION SETUP"), 0f, textPrimary, 23f, FontStyles.Bold, TextAlignmentOptions.Center, 30f);

            // Role / Skin selector card
            GameObject roleBox = CreateSubCard("SoloRoleBox", soloSetupPanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 8f);
            CreateLabel(roleBox.transform, L("1. CHỌN NHÂN VẬT", "1. SELECT CHARACTER"), 0f, accentCyan, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);

            GameObject roleRow = new GameObject("RoleChipsRow", typeof(RectTransform), typeof(LayoutElement));
            roleRow.transform.SetParent(roleBox.transform, false);
            roleRow.GetComponent<LayoutElement>().minHeight = 38f;
            roleRow.GetComponent<LayoutElement>().preferredHeight = 38f;
            HorizontalLayoutGroup rLayout = roleRow.AddComponent<HorizontalLayoutGroup>();
            rLayout.spacing = 8f;
            rLayout.childControlWidth = true;
            rLayout.childControlHeight = true;
            rLayout.childForceExpandWidth = true;

            soloRoleButtons.Clear();
            AddSoloRoleOption(roleRow.transform, L("Ngẫu nhiên", "Random"), null);
            AddSoloRoleOption(roleRow.transform, L("Kỹ Sư", "Engineer"), SurvivorRole.Engineer);
            AddSoloRoleOption(roleRow.transform, L("Điều Khiển Drone", "Drone Operator"), SurvivorRole.DroneOperator);
            AddSoloRoleOption(roleRow.transform, L("Hậu Cần (EMP)", "Logistics (EMP)"), SurvivorRole.Logistics);

            soloRoleDescText = CreateLabel(roleBox.transform, string.Empty, 0f, textMuted, 12.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            // Difficulty selector card
            GameObject diffBox = CreateSubCard("SoloDiffBox", soloSetupPanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 8f);
            CreateLabel(diffBox.transform, L("2. ĐỘ KHÓ AI THE SHADE", "2. THE SHADE AI DIFFICULTY"), 0f, accentCyan, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);

            GameObject diffRow = new GameObject("DiffChipsRow", typeof(RectTransform), typeof(LayoutElement));
            diffRow.transform.SetParent(diffBox.transform, false);
            diffRow.GetComponent<LayoutElement>().minHeight = 38f;
            diffRow.GetComponent<LayoutElement>().preferredHeight = 38f;
            HorizontalLayoutGroup dLayout = diffRow.AddComponent<HorizontalLayoutGroup>();
            dLayout.spacing = 8f;
            dLayout.childControlWidth = true;
            dLayout.childControlHeight = true;
            dLayout.childForceExpandWidth = true;

            soloDiffButtons.Clear();
            AddSoloDifficultyOption(diffRow.transform, L("Dễ", "Easy"), SoloDifficulty.Easy);
            AddSoloDifficultyOption(diffRow.transform, L("Trung bình", "Normal"), SoloDifficulty.Normal);
            AddSoloDifficultyOption(diffRow.transform, L("Khó", "Hard"), SoloDifficulty.Hard);

            soloDiffDescText = CreateLabel(diffBox.transform, string.Empty, 0f, textMuted, 12.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 0f);

            GameObject actions = new GameObject("SoloActionsRow", typeof(RectTransform), typeof(LayoutElement));
            actions.transform.SetParent(soloSetupPanel.transform, false);
            actions.GetComponent<LayoutElement>().minHeight = 44f;
            actions.GetComponent<LayoutElement>().preferredHeight = 44f;
            HorizontalLayoutGroup aLayout = actions.AddComponent<HorizontalLayoutGroup>();
            aLayout.spacing = 12f;
            aLayout.childControlWidth = true;
            aLayout.childControlHeight = true;
            aLayout.childForceExpandWidth = true;

            Button backBtn = CreateStyledButton(actions.transform, L("← QUAY LẠI", "← BACK"),
                new Color(0.08f, 0.10f, 0.15f, 1f), 0f, 44f, 14f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            backBtn.onClick.AddListener(ShowMainMenuView);

            Button launchBtn = CreateStyledButton(actions.transform, L("BẮT ĐẦU NHIỆM VỤ", "LAUNCH MISSION"),
                new Color(0.58f, 0.09f, 0.11f, 1f), 0f, 44f, 15.5f, MainMenuBackdropAudio.MenuSfxKind.ConfirmHeavy);
            launchBtn.onClick.AddListener(OnConfirmSoloLaunchClicked);

            RefreshSoloSetupSelectionVisuals();
        }

        private void AddSoloRoleOption(Transform parent, string label, SurvivorRole? role)
        {
            Button btn = CreateStyledButton(parent, label, new Color(0.06f, 0.08f, 0.12f, 1f), 0f, 38f, 13.5f);
            TextMeshProUGUI lbl = btn.GetComponentInChildren<TextMeshProUGUI>();
            if (lbl != null)
            {
                lbl.enableAutoSizing = true;
                lbl.fontSizeMin = 10.5f;
                lbl.fontSizeMax = 13.5f;
                lbl.textWrappingMode = TextWrappingModes.NoWrap;
            }
            Image bg = btn.GetComponent<Image>();
            soloRoleButtons.Add((btn, bg, role));
            btn.onClick.AddListener(() =>
            {
                selectedSoloRole = role;
                SaveSoloPreferences();
                RefreshSoloSetupSelectionVisuals();
            });
        }

        private void AddSoloDifficultyOption(Transform parent, string label, SoloDifficulty difficulty)
        {
            Button btn = CreateStyledButton(parent, label, new Color(0.06f, 0.08f, 0.12f, 1f), 0f, 38f, 13.5f);
            Image bg = btn.GetComponent<Image>();
            soloDiffButtons.Add((btn, bg, difficulty));
            btn.onClick.AddListener(() =>
            {
                selectedSoloDifficulty = difficulty;
                SaveSoloPreferences();
                RefreshSoloSetupSelectionVisuals();
            });
        }

        private void RefreshSoloSetupSelectionVisuals()
        {
            Color activeCol = new Color(0.52f, 0.09f, 0.11f, 1f);
            Color idleCol = new Color(0.06f, 0.08f, 0.12f, 1f);

            for (int i = 0; i < soloRoleButtons.Count; i++)
            {
                var item = soloRoleButtons[i];
                bool selected = item.role == selectedSoloRole;
                ApplyButtonTint(item.btn, item.bg, selected ? activeCol : idleCol);
                AddOutline(item.btn.gameObject, selected ? new Color(0.96f, 0.30f, 0.32f, 0.95f) : new Color(0.32f, 0.38f, 0.46f, 0.40f), selected ? 1.5f : 1f);
            }

            if (soloRoleDescText != null)
            {
                soloRoleDescText.text = selectedSoloRole switch
                {
                    SurvivorRole.Engineer => L("Kỹ Sư — Trang phục Kỹ Sư • Mở khóa toàn bộ kỹ năng Solo (Sửa +40%, Drone, EMP [Q]) • Tối đa 140 Thể lực (+40).", "Engineer — Engineer outfit • Solo unlocks all skills (+40% Repair, Drone, EMP [Q]) • 140 Max Stamina (+40 bonus)."),
                    SurvivorRole.DroneOperator => L("Điều Khiển Drone — Trang phục Trinh sát Drone • Mở khóa toàn bộ kỹ năng Solo (Sửa +40%, Drone, EMP [Q]) • 100 Thể lực.", "Drone Operator — Recon Pilot outfit • Solo unlocks all skills (+40% Repair, Drone, EMP [Q]) • 100 Stamina."),
                    SurvivorRole.Logistics => L("Hậu Cần — Trang phục Hậu Cần • Mở khóa toàn bộ kỹ năng Solo (Sửa +40%, Drone, EMP [Q]) • 100 Thể lực.", "Logistics — Logistics outfit • Solo unlocks all skills (+40% Repair, Drone, EMP [Q]) • 100 Stamina."),
                    _ => L("Ngẫu nhiên — Chọn ngẫu nhiên nhân vật mỗi trận • Mở khóa toàn bộ kỹ năng Solo (Kỹ Sư có 140 Thể lực).", "Random — Random crewmate each run • Solo unlocks all skills (Engineer gets 140 Stamina).")
                };
            }

            for (int i = 0; i < soloDiffButtons.Count; i++)
            {
                var item = soloDiffButtons[i];
                bool selected = item.diff == selectedSoloDifficulty;
                Color diffActive = item.diff == SoloDifficulty.Hard
                    ? new Color(0.62f, 0.09f, 0.11f, 1f)
                    : (item.diff == SoloDifficulty.Easy ? new Color(0.12f, 0.36f, 0.26f, 1f) : new Color(0.46f, 0.24f, 0.08f, 1f));
                ApplyButtonTint(item.btn, item.bg, selected ? diffActive : idleCol);
                AddOutline(item.btn.gameObject, selected ? new Color(0.96f, 0.84f, 0.84f, 0.90f) : new Color(0.32f, 0.38f, 0.46f, 0.40f), selected ? 1.5f : 1f);
            }

            if (soloDiffDescText != null)
            {
                soloDiffDescText.text = selectedSoloDifficulty switch
                {
                    SoloDifficulty.Easy => L("Dễ: The Shade di chuyển chậm hơn, tầm nhìn hẹp hơn & hồi chiêu lâu hơn.", "Easy: The Shade moves slower, has shorter sight range & longer cooldowns."),
                    SoloDifficulty.Hard => L("Khó: The Shade săn đuổi nhanh hơn, sát thương cao & tung kỹ năng liên tục.", "Hard: The Shade hunts faster, deals high damage & casts abilities aggressively."),
                    _ => L("Trung bình: Nhịp độ cân bằng giữa sinh tồn, trinh sát và chạy thoát.", "Normal: Balanced pace between survival, recon and escape.")
                };
            }
        }

        private void OnConfirmSoloLaunchClicked()
        {
            SaveSoloPreferences();
            GameManager.PreferredSoloRole = selectedSoloRole;
            GameManager.SelectedSoloDifficulty = selectedSoloDifficulty;
            OnPlaySoloClicked();
        }

        private void BuildQuitConfirmPanel(Color cardSurface, Color subCardSurface, Color borderAlert, Color borderSubtle, Color accentHeader, Color textPrimary, Color textMuted)
        {
            quitConfirmPanel = CreateModalCard("QuitConfirmModalPanel", transform, 560f, cardSurface, borderAlert);
            ConfigureVerticalGroup(quitConfirmPanel, new RectOffset(28, 28, 24, 24), 14f);

            GameObject hdr = CreateVerticalBlock("QuitHeader", quitConfirmPanel.transform, 4f);
            CreateLabel(hdr.transform, L("USS AETHELWULF  •  XÁC NHẬN NGẮT KẾT NỐI", "USS AETHELWULF  •  CONFIRM DISCONNECT"), 0f, accentHeader, 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateLabel(hdr.transform, L("RỜI KHỎI TÀU?", "ABANDON SHIP?"), 0f, textPrimary, 23f, FontStyles.Bold, TextAlignmentOptions.Center, 30f);

            GameObject infoBox = CreateSubCard("QuitInfoBox", quitConfirmPanel.transform, subCardSurface, borderSubtle, new RectOffset(16, 16, 12, 12), 4f);
            CreateLabel(infoBox.transform, L("Kết nối với trạm chỉ huy sẽ bị ngắt và trò chơi sẽ đóng lại.", "The command link will close and the game will exit."), 0f,
                textMuted, 13.5f, FontStyles.Normal, TextAlignmentOptions.Center, 0f);

            GameObject actions = new GameObject("QuitActionsRow", typeof(RectTransform), typeof(LayoutElement));
            actions.transform.SetParent(quitConfirmPanel.transform, false);
            actions.GetComponent<LayoutElement>().minHeight = 42f;
            actions.GetComponent<LayoutElement>().preferredHeight = 42f;
            HorizontalLayoutGroup aLayout = actions.AddComponent<HorizontalLayoutGroup>();
            aLayout.spacing = 12f;
            aLayout.childControlWidth = true;
            aLayout.childControlHeight = true;
            aLayout.childForceExpandWidth = true;

            Button cancelBtn = CreateStyledButton(actions.transform, L("HỦY BỎ (ESC)", "CANCEL (ESC)"),
                new Color(0.08f, 0.10f, 0.15f, 1f), 0f, 42f, 14f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            cancelBtn.onClick.AddListener(ShowMainMenuView);

            Button confirmQuitBtn = CreateStyledButton(actions.transform, L("XÁC NHẬN THOÁT", "CONFIRM QUIT"),
                new Color(0.62f, 0.09f, 0.11f, 1f), 0f, 42f, 14.5f, MainMenuBackdropAudio.MenuSfxKind.AlertCancel);
            confirmQuitBtn.onClick.AddListener(OnQuitGameClicked);
        }

        private const float ModalPanelScale = 1.06f;

        private static GameObject CreateModalCard(string name, Transform parent, float width, Color bgColor, Color borderColor)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            go.transform.SetParent(parent, false);

            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, 0f);
            rect.localScale = new Vector3(ModalPanelScale, ModalPanelScale, 1f);

            SciFiUiTheme.ApplyChamferedCard(go, bgColor, borderColor, 3f, borderColor);

            ContentSizeFitter fitter = go.GetComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            return go;
        }

        private static GameObject CreateSubCard(string name, Transform parent, Color bgColor, Color borderColor, RectOffset padding, float spacing)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            SciFiUiTheme.ApplyChamferedCard(go, bgColor, borderColor, 0f);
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
            bg.color = Color.white;
            ColorBlock cb = btn.colors;
            cb.normalColor = bgColor;
            Color hoverTarget = bgColor.r > bgColor.b + 0.06f
                ? new Color(0.94f, 0.24f, 0.26f, Mathf.Max(bgColor.a, 0.96f))
                : new Color(0.24f, 0.72f, 0.94f, Mathf.Max(bgColor.a, 0.96f));
            cb.highlightedColor = Color.Lerp(bgColor, hoverTarget, 0.30f);
            cb.pressedColor = new Color(bgColor.r * 0.74f, bgColor.g * 0.74f, bgColor.b * 0.74f, bgColor.a);
            cb.selectedColor = cb.highlightedColor;
            cb.disabledColor = new Color(0.38f, 0.42f, 0.48f, 0.55f);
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
            TextMeshProUGUI lbl = CreateLabel(row.transform, labelText, 0f, textColor, 12.5f, FontStyles.Bold, TextAlignmentOptions.Center, 18f, VietnameseUiFontUtility.GetMonoFont());
            LayoutElement lblLe = lbl.GetComponent<LayoutElement>();
            lblLe.preferredWidth = -1f;
            lblLe.minWidth = 10f;
            CreateLineImage(row.transform);
        }

        private static void CreateLineImage(Transform parent)
        {
            GameObject line = new GameObject("Line", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            line.transform.SetParent(parent, false);
            line.GetComponent<Image>().color = new Color(0.84f, 0.24f, 0.26f, 0.50f);
            LayoutElement le = line.GetComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minHeight = 1f;
            le.preferredHeight = 1f;
        }

        private TextMeshProUGUI CreateLabel(Transform parent, string text, float width, Color color, float size = 16f, FontStyles style = FontStyles.Normal, TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft, float height = 22f, TMP_FontAsset fontOverride = null)
        {
            GameObject go = new GameObject("Label", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            if (height > 0f)
            {
                le.minHeight = height;
                le.preferredHeight = height;
            }
            else
            {
                le.minHeight = 0f;
                le.preferredHeight = -1f;
            }
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset resolvedFont = fontOverride != null
                ? fontOverride
                : (size >= 19f && (style & FontStyles.Bold) != 0 ? VietnameseUiFontUtility.GetDisplayFont() : runtimeUiFont);
            if (resolvedFont != null) tmp.font = resolvedFont;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.raycastTarget = false;
            return tmp;
        }

        private TMP_InputField CreateInputField(Transform parent, string placeholder, int charLimit, float height = 40f, bool isPassword = false)
        {
            GameObject go = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;

            Color idleOutline = new Color(0.42f, 0.50f, 0.62f, 0.48f);
            Color focusOutline = new Color(0.92f, 0.30f, 0.32f, 0.94f);
            SciFiUiTheme.ApplyBeveledControl(go, SciFiUiTheme.InputBg, idleOutline);

            TMP_InputField input = go.AddComponent<TMP_InputField>();
            input.characterLimit = charLimit;
            input.selectionColor = new Color(0.92f, 0.24f, 0.26f, 0.35f);
            input.customCaretColor = true;
            input.caretColor = new Color(0.94f, 0.30f, 0.32f, 1f);
            input.onSelect.AddListener(_ => SciFiUiTheme.UpdateBorderColor(go, focusOutline));
            input.onDeselect.AddListener(_ => SciFiUiTheme.UpdateBorderColor(go, idleOutline));
            if (isPassword)
            {
                input.contentType = TMP_InputField.ContentType.Password;
            }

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

        private Button CreateStyledButton(Transform parent, string label, Color bgColor, float width = 0f, float height = 40f, float fontSize = 15f, MainMenuBackdropAudio.MenuSfxKind clickKind = MainMenuBackdropAudio.MenuSfxKind.Standard)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            LayoutElement le = go.GetComponent<LayoutElement>();
            if (height > 0f)
            {
                le.minHeight = height;
                le.preferredHeight = height;
            }
            else
            {
                le.minHeight = 0f;
                le.preferredHeight = -1f;
            }
            if (width > 0f)
            {
                le.minWidth = width;
                le.preferredWidth = width;
            }

            SciFiUiTheme.ApplyBeveledControl(go, bgColor, new Color(0.85f, 0.92f, 1.0f, 0.16f), preserveImageColorWhite: true);
            Image img = go.GetComponent<Image>();
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ApplyButtonTint(btn, img, bgColor);
            backdropAudio?.AttachButtonSfx(btn, includeSelectSfx: false, clickKind);

            GameObject textGo = new GameObject("Text", typeof(RectTransform));
            textGo.transform.SetParent(go.transform, false);
            RectTransform tRect = textGo.GetComponent<RectTransform>();
            tRect.anchorMin = Vector2.zero;
            tRect.anchorMax = Vector2.one;
            tRect.offsetMin = new Vector2(8f, 2f);
            tRect.offsetMax = new Vector2(-8f, -2f);

            TextMeshProUGUI tmp = textGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            if (displayFont != null) tmp.font = displayFont;
            else if (runtimeUiFont != null) tmp.font = runtimeUiFont;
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
