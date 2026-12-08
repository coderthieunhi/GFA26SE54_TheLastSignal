using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Services.Authentication;
using Unity.Services.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.EventBus;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.Systems.Monster;
using TheLastSignal.Systems.Objectives;
using TheLastSignal.Systems.Sanity;

namespace TheLastSignal.Core
{
    /// <summary>
    /// Top-level orchestrator for a game session:
    /// Game Start -> Initialize Game -> Spawn Player -> Initialize Objective -> Gameplay -> Win/Lose.
    /// Host-side 2_Systems/ are created here. This story does not start Sanity, Task tickets, or The Shade.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class GameManager : MonoBehaviour
    {
        public static GameManager Instance { get; private set; }
        public static SurvivorRole? PreferredSoloRole { get; set; } = null;
        public static SoloDifficulty SelectedSoloDifficulty { get; set; } = SoloDifficulty.Normal;

        [Header("Session")]
        [SerializeField] private bool startSessionOnPlay = true;
        [SerializeField] private float evacuationDuration = 70f;
        [SerializeField] private int requiredRepairs = 6;
        [SerializeField] private PlayerSpawner playerSpawner;

        [Header("Events")]
        [SerializeField] private GameSessionStateEventChannelSO onGameSessionStateChanged;
        [SerializeField] private ObjectiveDataEventChannelSO onObjectiveChanged;
        [SerializeField] private FloatEventChannelSO onEvacuationTimerTicked;
        [SerializeField] private SanityThresholdEventChannelSO onSanityThresholdCrossed;

        [Header("Epic 5: Lighting & Sanity")]
        [SerializeField] private LightingConfigSO lightingConfig;
        [SerializeField] private SanityConfigSO sanityConfig;

        [Header("Solo AI The Shade")]
        [SerializeField] private MonsterConfigSO monsterConfig;
        [SerializeField] private bool enableSoloAIShade = true;
        [SerializeField] private Vector2 soloShadeSpawnPosition = new Vector2(0f, -18.5f);

        /// <summary>Lifecycle of the Unity Gaming Services bring-up (Story 3.1).</summary>
        public enum ServicesStatus
        {
            Uninitialized,
            Initializing,
            SignedIn,
            Failed
        }

        private GameSessionState currentState = GameSessionState.GameStart;
        private SimpleObjectiveSystem objectiveSystem;
        private LightingController lightingController;
        private SanitySystem sanitySystem;
        private IGameSystem[] activeSystems = System.Array.Empty<IGameSystem>();
        private ServicesStatus servicesStatus = ServicesStatus.Uninitialized;
        private ShadeAIController soloAiShade;

        // TLS-E03-S02/S03: DedicatedServer-only state. Null in LegacyClientHost/Client modes.
        private IBackendClient currentBackendClient;
        private ServerConnectionApproval serverConnectionApproval;
        private ServerHeartbeatLoop serverHeartbeatLoop;
        private ServerMatchLifecycle serverMatchLifecycle;
        private bool matchResultReported;
        private bool shuttingDownForQuit;
        private GameSessionState lastCachedState = (GameSessionState)(-1);
        private string cachedStateName = string.Empty;

        /// <summary>
        /// Client-side mirror of the replicated objective, used only when objectiveSystem is null (a
        /// pure client never runs InitializeGame/StartSession locally — see IsHostAuthoritative).
        /// </summary>
        private ObjectiveData replicatedObjective;
        private int repairedMachinesCount = 0;
        private int replicatedRepairedMachines = 0;
        private int replicatedRequiredRepairs = 6;
        private int activeRequiredRepairs = -1;
        private SanityConfigSO runtimeSanityConfig;
        private readonly HashSet<StationRepair> repairedStations = new HashSet<StationRepair>();
        private readonly HashSet<ulong> escapedSurvivorClientIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, (string Role, string FinalStatus, bool Incapacitated)> disconnectedPlayerStatuses =
            new Dictionary<ulong, (string, string, bool)>();
        private readonly Dictionary<ulong, int> machinesRepairedByClient = new Dictionary<ulong, int>();
        private readonly Dictionary<ulong, int> teammatesRevivedByClient = new Dictionary<ulong, int>();
        private readonly List<MatchChatLogEntry> matchChatLogs = new List<MatchChatLogEntry>();
        private string lastEndedReason = string.Empty;
        private bool hadSurvivorInMatch;
        private float matchActiveElapsedSeconds;
        private bool reactorActivatedThisMatch;

        public event Action<int, int> OnRepairProgressChanged;

        /// <summary>True when an NGO session is actually running (mirrors PlayerController's own gate).</summary>
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        /// <summary>
        /// True when this peer is allowed to actually drive session/objective/countdown transitions:
        /// either there is no network session at all (Epic 1 single-player), or this peer is the Host.
        /// A non-Host client must never call StartSession/RestartSession or tick the objective system —
        /// it only mirrors what NetworkGameState replicates (see ApplyReplicated* below).
        /// </summary>
        public bool IsHostAuthoritative =>
            !IsNetworkSessionActive || (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer);

        /// <summary>Current state of Unity Services init + anonymous sign-in.</summary>
        public ServicesStatus ServicesState => servicesStatus;

        /// <summary>True once anonymous sign-in has completed and Relay calls are allowed.</summary>
        public bool IsSignedIn => servicesStatus == ServicesStatus.SignedIn;

        public GameSessionState CurrentState => currentState;
        public bool IsPlaying => currentState == GameSessionState.Gameplay || currentState == GameSessionState.Evacuation;
        public float MatchActiveElapsedSeconds => matchActiveElapsedSeconds;
        public float MatchElapsedSeconds =>
            (IsNetworkSessionActive && !IsHostAuthoritative && NetworkGameState.Instance != null && NetworkGameState.Instance.MatchDurationSeconds > 0f)
                ? NetworkGameState.Instance.MatchDurationSeconds
                : matchActiveElapsedSeconds;
        public bool IsReactorActivated =>
            (IsNetworkSessionActive && !IsHostAuthoritative && NetworkGameState.Instance != null)
                ? NetworkGameState.Instance.IsReactorActivated
                : reactorActivatedThisMatch;
        public IReadOnlyDictionary<ulong, (string Role, string FinalStatus, bool Incapacitated)> DisconnectedPlayerStatuses => disconnectedPlayerStatuses;
        public bool HasClientEscaped(ulong clientId) => escapedSurvivorClientIds.Contains(clientId);
        public bool IsEvacuating => currentState == GameSessionState.Evacuation;
        public float EvacuationDuration => evacuationDuration;
        public int RepairedMachinesCount => IsHostAuthoritative ? repairedMachinesCount : replicatedRepairedMachines;
        public int RequiredRepairs => IsHostAuthoritative
            ? Mathf.Max(1, activeRequiredRepairs > 0 ? activeRequiredRepairs : requiredRepairs)
            : Mathf.Max(1, replicatedRequiredRepairs);
        public bool AreEmergencyExitsUnlocked => IsEvacuating;
        public SanityConfigSO SanityConfig => runtimeSanityConfig != null ? runtimeSanityConfig : sanityConfig;

        public int EscapedSurvivorCount => escapedSurvivorClientIds.Count;
        public bool HadSurvivorInMatch => hadSurvivorInMatch;

        public void RecordSurvivorJoined()
        {
            hadSurvivorInMatch = true;
        }

        public void RecordSurvivorEscaped(ulong clientId)
        {
            escapedSurvivorClientIds.Add(clientId);
        }

        public void RecordPlayerDisconnected(ulong clientId, string role, string finalStatus, bool incapacitated)
        {
            disconnectedPlayerStatuses[clientId] = (role, finalStatus, incapacitated);
        }

        public void RecordMachineRepaired(ulong clientId)
        {
            if (clientId == ulong.MaxValue) return;
            machinesRepairedByClient.TryGetValue(clientId, out int count);
            machinesRepairedByClient[clientId] = count + 1;
        }

        public void RecordTeammateRevived(ulong rescuerClientId)
        {
            if (rescuerClientId == ulong.MaxValue) return;
            teammatesRevivedByClient.TryGetValue(rescuerClientId, out int count);
            teammatesRevivedByClient[rescuerClientId] = count + 1;
        }

        public void RecordMatchChatLog(string channel, string sender, string characterRole, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (matchChatLogs.Count >= 200) return;

            int totalSeconds = Mathf.Max(0, Mathf.FloorToInt(matchActiveElapsedSeconds));
            int mins = totalSeconds / 60;
            int secs = totalSeconds % 60;
            matchChatLogs.Add(new MatchChatLogEntry
            {
                Id = $"msg-{matchChatLogs.Count + 1}",
                Timestamp = $"{mins:00}:{secs:00}",
                Channel = string.IsNullOrWhiteSpace(channel) ? "TEAM" : channel.Trim().ToUpperInvariant(),
                Sender = string.IsNullOrWhiteSpace(sender) ? "Survivor" : sender.Trim(),
                CharacterRole = string.IsNullOrWhiteSpace(characterRole) ? "Survivor" : characterRole.Trim(),
                Message = message.Trim()
            });
        }

        public ObjectiveData CurrentObjective =>
            objectiveSystem != null ? objectiveSystem.CurrentObjective : replicatedObjective;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            GameBalanceRuntime.OnBalanceConfigApplied += HandleBalanceConfigApplied;
            ApplyActiveBalanceConfig();

            if (playerSpawner == null)
            {
                playerSpawner = GetComponent<PlayerSpawner>();
            }
        }

        private void OnDestroy()
        {
            GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            if (runtimeSanityConfig != null)
            {
                Destroy(runtimeSanityConfig);
                runtimeSanityConfig = null;
            }
            if (serverConnectionApproval != null)
            {
                serverConnectionApproval.Detach();
                serverConnectionApproval = null;
            }
            if (serverHeartbeatLoop != null)
            {
                serverHeartbeatLoop.ShutdownRequested -= HandleBackendShutdownRequested;
            }
            if (serverMatchLifecycle != null)
            {
                serverMatchLifecycle.Aborted -= HandleMatchAborted;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Start()
        {
            // TLS-E03-S01: a Dedicated Server never touches Unity Services/Relay (Rule 6) and never
            // waits on startSessionOnPlay/Keyboard — it binds Unity Transport directly and starts the
            // match itself. LegacyClientHost and Client both fall through unchanged below; Client mode
            // has no distinct behavior yet (DirectConnectUI arrives in TLS-E03-S02) so for now it behaves
            // identically to today's LegacyClientHost Client role.
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                StartDedicatedServer();
                return;
            }

            ApplyActiveBalanceConfig();
            _ = FetchPublicBalanceConfigSafeAsync();

            // Story 3.1: kicked off without awaiting so the Epic 1 single-player session start is not
            // delayed behind a network round-trip. Relay calls gate on IsSignedIn instead.
            _ = InitializeUnityServicesAsync();

            if (GameBootstrap.Config.HasAutoConnect)
            {
                if (GetComponent<TheLastSignal.Core.Bootstrap.AutoConnectBotRunner>() == null)
                {
                    gameObject.AddComponent<TheLastSignal.Core.Bootstrap.AutoConnectBotRunner>();
                }
                return;
            }

            if (startSessionOnPlay && GameBootstrap.CurrentMode != LaunchMode.Client)
            {
                StartSession();
            }
        }

        private async Task FetchPublicBalanceConfigSafeAsync()
        {
            string baseUrl = !string.IsNullOrEmpty(GameBootstrap.Config.BackendUrl)
                ? GameBootstrap.Config.BackendUrl
                : (RoomManager.Instance != null && !string.IsNullOrEmpty(RoomManager.Instance.BackendUrl)
                    ? RoomManager.Instance.BackendUrl
                    : PlayerPrefs.GetString("TLS_LastBackendUrl", "http://localhost:8080"));
            await GameBalanceRuntime.FetchActivePublicConfigAsync(baseUrl, 3);
        }

        private void HandleBalanceConfigApplied(MatchBalanceConfig _)
        {
            ApplyActiveBalanceConfig();
        }

        private void ApplyActiveBalanceConfig()
        {
            MatchBalanceConfig cfg = GameBalanceRuntime.Active;
            if (cfg == null) return;

            requiredRepairs = cfg.requiredRepairs;
            evacuationDuration = cfg.evacuationDurationSec;
            enableSoloAIShade = cfg.enableSoloAiShade;
            objectiveSystem?.SetEvacuationDuration(evacuationDuration);

            if (runtimeSanityConfig == null)
            {
                runtimeSanityConfig = sanityConfig != null
                    ? Instantiate(sanityConfig)
                    : ScriptableObject.CreateInstance<SanityConfigSO>();
                runtimeSanityConfig.name = "RuntimeSanityConfig";
            }
            runtimeSanityConfig.ApplyBalanceOverrides(cfg);
        }

        /// <summary>
        /// TLS-E03-S01: binds Unity Transport directly (no Relay) via NetworkManagerExt, then starts the
        /// match with no button press. If either step fails, exits the process (Application.Quit is a
        /// no-op in the Editor, so this is a deliberate no-op there — real behavior only applies to a
        /// built Dedicated Server) rather than idling forever doing nothing an orchestrator can observe.
        /// TLS-E03-S02 will replace the "start immediately" step with "start once the backend/stub has
        /// approved the expected players" — until then NGO's default ConnectionApproval=false means any
        /// connecting client is accepted and spawned, which is expected and temporary for this phase.
        /// </summary>
        private void StartDedicatedServer()
        {
            _ = StartDedicatedServerAsync();
        }

        private async Task StartDedicatedServerAsync()
        {
            const int DedicatedServerTargetFrameRate = 60;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = DedicatedServerTargetFrameRate;

            NetworkManagerExt networkManagerExt = FindAnyObjectByType<NetworkManagerExt>();
            if (networkManagerExt == null || NetworkManager.Singleton == null)
            {
                Debug.LogError("[GameManager] DedicatedServer mode: no NetworkManagerExt/NetworkManager found in the scene. Exiting.");
                Application.Quit(1);
                return;
            }

            currentBackendClient = string.IsNullOrEmpty(GameBootstrap.Config.BackendUrl)
                ? new StubBackendClient(GameBootstrap.Config.TestJoinToken, GameBootstrap.Config.StubAcceptAnyToken)
                : new HttpBackendClient(GameBootstrap.Config.BackendUrl, GameBootstrap.Config.MatchId, GameBootstrap.Config.ServerSecret);

            if (!(currentBackendClient is StubBackendClient))
            {
                MatchBalanceConfig fetchedConfig = await currentBackendClient.FetchMatchConfigAsync();
                if (fetchedConfig != null)
                {
                    GameBalanceRuntime.Apply(fetchedConfig, fromBackend: true);
                }
            }
            ApplyActiveBalanceConfig();

            Debug.Log($"[GameManager] DedicatedServer using {currentBackendClient.GetType().Name} for join-token validation.");
            bool allowSharedToken = currentBackendClient is StubBackendClient;
            serverConnectionApproval = new ServerConnectionApproval(
                NetworkManager.Singleton,
                currentBackendClient,
                GameBootstrap.Config.MaxPlayers,
                allowSharedToken);
            serverConnectionApproval.Attach();

            serverHeartbeatLoop = new ServerHeartbeatLoop(currentBackendClient);
            serverHeartbeatLoop.ShutdownRequested += HandleBackendShutdownRequested;

            float emptyTimeout = GameBalanceRuntime.IsLoadedFromBackend
                ? GameBalanceRuntime.Active.emptyServerTimeoutSec
                : GameBootstrap.Config.EmptyTimeoutSeconds;
            float matchTimeout = GameBalanceRuntime.IsLoadedFromBackend
                ? GameBalanceRuntime.Active.maxMatchDurationSec
                : GameBootstrap.Config.MatchTimeoutSeconds;
            serverMatchLifecycle = new ServerMatchLifecycle(NetworkManager.Singleton, emptyTimeout, matchTimeout);
            serverMatchLifecycle.Aborted += HandleMatchAborted;

            bool listening = networkManagerExt.StartServerDirect(GameBootstrap.Config.BindAddress, GameBootstrap.Config.Port);
            if (!listening)
            {
                Debug.LogError($"[GameManager] DedicatedServer mode: failed to start listening on " +
                                $"{GameBootstrap.Config.BindAddress}:{GameBootstrap.Config.Port}. Exiting.");
                Application.Quit(1);
                return;
            }

            Debug.Log($"[GameManager] DedicatedServer listening on {GameBootstrap.Config.BindAddress}:{GameBootstrap.Config.Port} (targetFrameRate={Application.targetFrameRate}). Starting match.");
            ServerStartMatch();
        }

        /// <summary>
        /// TLS-E03-S01: headless, keyboard-free entry point that starts a match. Equivalent to the Host
        /// pressing [R] today (StartSession()/RestartSession()), but callable without any input device —
        /// the server has no local player and very likely no keyboard at all (Rule 4).
        /// </summary>
        public void ServerStartMatch()
        {
            if (!IsHostAuthoritative)
            {
                Debug.LogWarning("[GameManager] ServerStartMatch ignored: not Host-authoritative.");
                return;
            }

            StartSession();
        }

        /// <summary>
        /// Story 3.1: brings up Unity Gaming Services and signs in anonymously so Relay can allocate.
        /// Runs once. On failure it logs and stops — it deliberately does not retry in a loop, because
        /// the usual causes (project not linked, Relay/Authentication service not enabled on the Unity
        /// Dashboard) are configuration problems a retry cannot fix.
        /// </summary>
        public Task EnsureUnityServicesReadyAsync()
        {
            if (servicesStatus == ServicesStatus.Failed)
            {
                servicesStatus = ServicesStatus.Uninitialized;
            }
            return InitializeUnityServicesAsync();
        }

        private async Task InitializeUnityServicesAsync()
        {
            if (servicesStatus != ServicesStatus.Uninitialized)
            {
                return;
            }

            servicesStatus = ServicesStatus.Initializing;

            try
            {
                if (UnityServices.State != ServicesInitializationState.Initialized)
                {
                    await UnityServices.InitializeAsync();
                }

                if (!AuthenticationService.Instance.IsSignedIn)
                {
                    await AuthenticationService.Instance.SignInAnonymouslyAsync();
                }

                servicesStatus = ServicesStatus.SignedIn;
                Debug.Log($"[GameManager] Unity Services ready. Signed in anonymously as PlayerId: {AuthenticationService.Instance.PlayerId}");
            }
            catch (Exception ex)
            {
                servicesStatus = ServicesStatus.Failed;
                Debug.LogError(
                    $"[GameManager] Unity Services init / anonymous sign-in FAILED ({ex.GetType().Name}): {ex.Message}\n" +
                    "Hosting and joining are disabled. Check that the project is linked to a Unity Dashboard " +
                    "project and that Authentication + Relay are enabled for it.");
            }
        }

        private void Update()
        {
            if (shuttingDownForQuit)
            {
                return;
            }

            // Story 3.5: a non-Host client never drives its own session — it only ever displays what
            // NetworkGameState replicates (see ApplyReplicated* below). Ticking, restarting, or the
            // debug fail-key locally on a client would silently desync it from the Host.
            if (!IsHostAuthoritative)
            {
                return;
            }

            // TLS-E03-S03: heartbeat + empty-server/match-timeout watchdog, DedicatedServer mode only.
            int connectedCount = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count : 0;
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                if (lastCachedState != currentState)
                {
                    lastCachedState = currentState;
                    cachedStateName = currentState.ToString();
                }
                serverHeartbeatLoop?.Tick(Time.deltaTime, connectedCount, cachedStateName);
                serverMatchLifecycle?.Tick(Time.deltaTime);
            }

            Keyboard keyboard = Keyboard.current;
            if (!TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible)
            {
                bool allowRestartKey =
                    IsHostAuthoritative &&
                    TheLastSignal.UI.HUDManager.IsEndMatchReadyForHotkeys &&
                    !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                    !TheLastSignal.UI.HUDManager.IsAnyGameplayModalOpen &&
                    !DroneController.IsLocalOperatorFlying &&
                    !TheLastSignal.UI.SurvivorChatUI.IsTyping &&
                    !IsTypingInUiInput();

                if (allowRestartKey && keyboard != null && keyboard.rKey.wasPressedThisFrame)
                {
                    RestartSession();
                    return;
                }

                // Online Co-op must stay live even if the Listen-Server Host opens the pause overlay.
                // DedicatedServer holds match timer & system ticking until at least 1 client is connected.
                bool hasMatchParticipants = GameBootstrap.CurrentMode != LaunchMode.DedicatedServer || connectedCount > 0;
                if (IsPlaying && hasMatchParticipants && (IsNetworkSessionActive || !TheLastSignal.UI.PauseMenuUI.IsPaused))
                {
                    matchActiveElapsedSeconds += Time.deltaTime;
                    for (int i = 0; i < activeSystems.Length; i++)
                    {
                        activeSystems[i].Tick(Time.deltaTime);
                    }
                }
            }
        }

        private static bool IsTypingInUiInput()
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es == null || es.currentSelectedGameObject == null) return false;
            return es.currentSelectedGameObject.GetComponent<TMPro.TMP_InputField>() != null;
        }

        public void StartSession()
        {
            if (!IsHostAuthoritative)
            {
                Debug.LogWarning("[GameManager] StartSession ignored: only the Host may start/restart a networked session.");
                return;
            }

            activeRequiredRepairs = -1;
            repairedMachinesCount = 0;
            repairedStations.Clear();
            machinesRepairedByClient.Clear();
            teammatesRevivedByClient.Clear();
            matchChatLogs.Clear();
            lastEndedReason = string.Empty;
            matchActiveElapsedSeconds = 0f;
            reactorActivatedThisMatch = false;
            SetState(GameSessionState.GameStart);
            ResetTriggerZones();
            ResetMatchEnvironment();
            InitializeGame();
            SpawnPlayer();
            SpawnOrCleanupSoloAIShade();
            InitializeObjective();
            SetState(GameSessionState.Gameplay);
            playerSpawner?.SetControlEnabled(true);
        }

        private void ResetMatchEnvironment()
        {
            ShadeVisualView.ClearAllBloodDecals();
            TheLastSignal.UI.TacticalPingHUD.Instance?.ClearAllPings();
            TheLastSignal.UI.SurvivorChatUI.Instance?.ClearHistory();
            TheLastSignal.UI.NodeBPowerControlUI.Instance?.Close();

            DroneController.Instance?.ResetForMatch();

            var doorControllers = FindObjectsByType<TheLastSignal.Entities.Environment.DoorController>(FindObjectsInactive.Include);
            for (int i = 0; i < doorControllers.Length; i++)
            {
                doorControllers[i]?.ResetDoorState();
            }

            var legacyDoors = FindObjectsByType<TheLastSignal.Entities.Environment.Door>(FindObjectsInactive.Include);
            for (int i = 0; i < legacyDoors.Length; i++)
            {
                legacyDoors[i]?.ResetDoorState();
            }

            var junctions = FindObjectsByType<TheLastSignal.Entities.Environment.Interactables.SafeLightJunction>(FindObjectsInactive.Include);
            for (int i = 0; i < junctions.Length; i++)
            {
                junctions[i]?.ResetJunction();
            }

            var terminals = FindObjectsByType<TheLastSignal.Entities.Environment.NodeBJunctionTerminal>(FindObjectsInactive.Include);
            for (int i = 0; i < terminals.Length; i++)
            {
                terminals[i]?.ResetTerminal();
            }

            var loreTerminals = FindObjectsByType<NodeBCommandLoreTerminal>(FindObjectsInactive.Include);
            for (int i = 0; i < loreTerminals.Length; i++)
            {
                loreTerminals[i]?.ResetTerminal();
            }

            var substations = FindObjectsByType<ContestedPowerSubstation>(FindObjectsInactive.Include);
            for (int i = 0; i < substations.Length; i++)
            {
                substations[i]?.ResetSubstation();
            }

            var consoles = FindObjectsByType<ReactorCoreConsole>(FindObjectsInactive.Include);
            for (int i = 0; i < consoles.Length; i++)
            {
                consoles[i]?.ResetConsole();
            }

            var tasks = FindObjectsByType<TaskLocation>(FindObjectsInactive.Include);
            for (int i = 0; i < tasks.Length; i++)
            {
                tasks[i]?.ResetTask();
            }

            var lockers = FindObjectsByType<NodeBLockerContainer>(FindObjectsInactive.Include);
            for (int i = 0; i < lockers.Length; i++)
            {
                lockers[i]?.ResetLocker();
            }

            var datapads = FindObjectsByType<NodeBTechDatapad>(FindObjectsInactive.Include);
            for (int i = 0; i < datapads.Length; i++)
            {
                datapads[i]?.ResetDatapad();
            }

            var orientationStations = FindObjectsByType<CrewOrientationStation>(FindObjectsInactive.Include);
            for (int i = 0; i < orientationStations.Length; i++)
            {
                orientationStations[i]?.ResetStation();
            }

            SpawnManager.Instance?.ResetSpawnOccupancy();
        }

        private void SpawnOrCleanupSoloAIShade()
        {
            ShadeAIController[] strayAis = FindObjectsByType<ShadeAIController>(FindObjectsInactive.Include);
            for (int i = 0; i < strayAis.Length; i++)
            {
                if (strayAis[i] != null)
                {
                    strayAis[i].gameObject.SetActive(false);
                    Destroy(strayAis[i].gameObject);
                }
            }
            soloAiShade = null;

            if (IsNetworkSessionActive || !enableSoloAIShade)
            {
                return;
            }

            IReadOnlyList<PlayerController> players = playerSpawner != null ? playerSpawner.SpawnedPlayers : null;
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    if (players[i] != null && players[i].IsMonster)
                    {
                        return;
                    }
                }
            }

            ShadeNavMeshWorld.EnsureInSceneRuntime();
            GameObject aiGo = new GameObject("TheShade_AI");
            soloAiShade = aiGo.AddComponent<ShadeAIController>();
            soloAiShade.Initialize(monsterConfig, soloShadeSpawnPosition);
            soloAiShade.ApplySoloDifficulty(SelectedSoloDifficulty);
            Debug.Log($"[GameManager] Solo AI The Shade ({SelectedSoloDifficulty}) spawned at {soloShadeSpawnPosition}.");
        }

        public void RestartSession()
        {
            StartSession();
        }

        /// <summary>
        /// Per-Survivor Dead-by-Daylight extraction: transitions an Alive Survivor to Escaped
        /// while keeping the match active for remaining crew members until everyone has Escaped
        /// or is incapacitated/dead.
        /// </summary>
        public void NotifySurvivorEscaped(PlayerController survivor)
        {
            if (!IsHostAuthoritative || currentState != GameSessionState.Evacuation)
            {
                return;
            }

            if (survivor == null || survivor.IsMonster)
            {
                return;
            }

            if (!survivor.TryGetComponent(out PlayerHealth health) || !health.IsAlive)
            {
                return;
            }

            Debug.Log($"<color=lime>[GameManager]</color> Survivor '{survivor.name}' extracted safely through Emergency Exit!");
            health.MarkEscaped();
        }

        /// <summary>
        /// Called when all Survivors have finished extracting (or no living Survivors remain outside after ≥1 escape).
        /// </summary>
        public void NotifySurvivorsEscapedVictory()
        {
            if (!IsHostAuthoritative || !IsPlaying)
            {
                return;
            }

            objectiveSystem?.TryComplete();
            Debug.Log("<color=lime>[GameManager]</color> Extraction complete! Awarding Survivor Victory.");
            HandleWin();
        }

        public void NotifyExitReached()
        {
            NotifySurvivorEscaped(PlayerController.Local);
        }

        /// <summary>
        /// Called ONLY by NetworkGameState.RequestActivateReactorRpc after it has already validated the
        /// request server-side (not already activated, in Gameplay phase, requester in range) — by the
        /// time this runs we are guaranteed to be on the Host, since Rpc(SendTo.Server) method bodies
        /// only ever execute there. The IsHostAuthoritative guard below is defense-in-depth in case this
        /// is ever called from somewhere else in the future.
        /// </summary>
        public void NotifyReactorActivated()
        {
            if (!IsHostAuthoritative)
            {
                return;
            }

            if (currentState != GameSessionState.Gameplay)
            {
                Debug.LogWarning($"[GameManager] NotifyReactorActivated ignored because currentState is {currentState} (expected Gameplay).");
                return;
            }

            if (repairedMachinesCount < RequiredRepairs)
            {
                Debug.LogWarning($"[GameManager] NotifyReactorActivated rejected: repairs {repairedMachinesCount}/{RequiredRepairs} incomplete.");
                return;
            }

            reactorActivatedThisMatch = true;
            UnlockEmergencyExits();

            if (objectiveSystem != null)
            {
                objectiveSystem.TryComplete();
            }

            Debug.Log("[GameManager] Reactor Core activated! Initiating emergency evacuation countdown.");
            SetState(GameSessionState.Evacuation);
        }

        /// <summary>
        /// Server-authoritative (and offline) hook called by StationRepair when a machine reaches 100%.
        /// Increments shared repair progress and unlocks all Emergency Exits once RequiredRepairs is met (F-08).
        /// </summary>
        public void NotifyMachineRepaired(StationRepair station)
        {
            if (!IsHostAuthoritative || station == null)
            {
                return;
            }

            if (!repairedStations.Add(station))
            {
                return;
            }

            repairedMachinesCount++;
            int targetRepairs = RequiredRepairs;

            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetRepairProgress(repairedMachinesCount, targetRepairs);
            }

            OnRepairProgressChanged?.Invoke(repairedMachinesCount, targetRepairs);
            Debug.Log($"<color=green>[GameManager]</color> Machine repaired! Shared Progress: {repairedMachinesCount} / {targetRepairs}");

            if (repairedMachinesCount >= targetRepairs)
            {
                Debug.Log($"<color=cyan>[GameManager]</color> All required machines repaired ({repairedMachinesCount}/{targetRepairs})! Pull the Reactor Core lever to unlock Emergency Exits.");
            }
        }

        private void UnlockEmergencyExits()
        {
            ExitZone[] exitZones = FindObjectsByType<ExitZone>(FindObjectsInactive.Include);
            for (int i = 0; i < exitZones.Length; i++)
            {
                if (exitZones[i] != null)
                {
                    exitZones[i].SetUnlocked(true);
                }
            }
        }

        public void NotifyAllPlayersDowned()
        {
            if (!IsPlaying)
            {
                return;
            }

            Debug.Log("[GameManager] All survivors are downed! The Shade claims victory.");
            NotifyPlayerDied("All Survivors Downed");
        }

        public void NotifyPlayerDied(string reason = "Hazard")
        {
            if (!IsPlaying)
            {
                return;
            }

            Debug.Log($"[GameManager] Player failed due to: {reason}");
            HandleLose();
        }

        public void NotifyPlayerFailed()
        {
            NotifyPlayerDied("Player Failed");
        }

        public void ReturnToMenu()
        {
            Debug.Log("[GameManager] Return to menu requested.");

            for (int i = 0; i < activeSystems.Length; i++)
            {
                activeSystems[i].Shutdown();
            }
            activeSystems = System.Array.Empty<IGameSystem>();

            ShadeAIController[] strayAis = FindObjectsByType<ShadeAIController>(FindObjectsInactive.Include);
            for (int i = 0; i < strayAis.Length; i++)
            {
                if (strayAis[i] != null)
                {
                    strayAis[i].gameObject.SetActive(false);
                    Destroy(strayAis[i].gameObject);
                }
            }
            soloAiShade = null;

            ResetTriggerZones();
            if (IsHostAuthoritative || !IsNetworkSessionActive)
            {
                ResetMatchEnvironment();
            }

            repairedMachinesCount = 0;
            replicatedRepairedMachines = 0;
            repairedStations.Clear();
            activeRequiredRepairs = -1;
            replicatedObjective = default;
            objectiveSystem?.ResetObjective();
            escapedSurvivorClientIds.Clear();
            disconnectedPlayerStatuses.Clear();
            hadSurvivorInMatch = false;
            matchActiveElapsedSeconds = 0f;
            reactorActivatedThisMatch = false;

            currentState = GameSessionState.GameStart;
            onGameSessionStateChanged?.Raise(currentState);
            onObjectiveChanged?.Raise(default);
            OnRepairProgressChanged?.Invoke(0, RequiredRepairs);
            onEvacuationTimerTicked?.Raise(0f);
            playerSpawner?.SetControlEnabled(false);
        }

        /// <summary>
        /// Story 3.6: called by LobbyUI on a Client when NGO reports this peer's own connection was
        /// lost while it had an active roster entry. This project has no Host Migration
        /// (ARCHITECTURE_RULES.md), so the Host disconnecting ends the session for everyone else.
        /// Sets <see cref="currentState"/> directly and raises the same EventChannelSOs HUDManager
        /// already listens to (NOT via SetState(), which would try to push to NetworkGameState with
        /// Server write permission this client no longer has) so the HUD shows a clear "session
        /// ended" message instead of freezing on a now-ownerless session, and does not throw.
        /// </summary>
        public void HandleHostDisconnected()
        {
            if (currentState == GameSessionState.Win ||
                currentState == GameSessionState.GameComplete ||
                currentState == GameSessionState.Lose ||
                currentState == GameSessionState.GameOver)
            {
                playerSpawner?.SetControlEnabled(false);
                TheLastSignal.UI.HUDManager.Instance?.NotifySessionClosedAfterEndMatch();
                return;
            }

            playerSpawner?.SetControlEnabled(false);

            currentState = GameSessionState.HostDisconnected;
            onGameSessionStateChanged?.Raise(currentState);
            onObjectiveChanged?.Raise(default);
            onEvacuationTimerTicked?.Raise(0f);
        }

        private void ResetTriggerZones()
        {
            if (!IsHostAuthoritative && IsNetworkSessionActive)
            {
                return;
            }

            ExitZone[] exitZones = FindObjectsByType<ExitZone>(FindObjectsInactive.Include);
            for (int i = 0; i < exitZones.Length; i++)
            {
                exitZones[i].ResetTrigger();
            }

            HazardZone[] hazardZones = FindObjectsByType<HazardZone>(FindObjectsInactive.Include);
            for (int i = 0; i < hazardZones.Length; i++)
            {
                hazardZones[i].ResetTrigger();
            }

            if (IsHostAuthoritative)
            {
                SelectRandomRepairStationsForMatch();
            }
        }

        /// <summary>
        /// Randomly selects up to RequiredRepairs (default 6) active repair stations for this match
        /// and assigns each active station a fresh random seed for its minigame sequence.
        /// Remaining stations enter standby (un-interactable, marker hidden).
        /// </summary>
        private void SelectRandomRepairStationsForMatch()
        {
            StationRepair[] allStations = FindObjectsByType<StationRepair>(FindObjectsInactive.Include);
            if (allStations == null || allStations.Length == 0)
            {
                return;
            }

            // Reactor Core is the Phase-1 activation lever, never a minigame repair station.
            List<StationRepair> stations = new List<StationRepair>(allStations.Length);
            for (int i = 0; i < allStations.Length; i++)
            {
                StationRepair st = allStations[i];
                if (st == null) continue;

                bool isReactorStation = st.GetComponent<ReactorCoreConsole>() != null
                    || st.name.IndexOf("ReactorCore", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isReactorStation && st.TryGetComponent(out TaskLocation candidateLoc))
                {
                    isReactorStation = !string.IsNullOrEmpty(candidateLoc.StationId)
                        && candidateLoc.StationId.IndexOf("ReactorCore", StringComparison.OrdinalIgnoreCase) >= 0;
                }

                if (isReactorStation)
                {
                    st.ServerConfigureForMatch(false, 0);
                }
                else
                {
                    stations.Add(st);
                }
            }

            if (stations.Count == 0)
            {
                activeRequiredRepairs = -1;
                return;
            }

            System.Random rng = new System.Random(unchecked(Environment.TickCount ^ Guid.NewGuid().GetHashCode()));

            // Fisher-Yates shuffle across all repair stations on the map
            for (int i = stations.Count - 1; i > 0; i--)
            {
                int swapIdx = rng.Next(0, i + 1);
                (stations[i], stations[swapIdx]) = (stations[swapIdx], stations[i]);
            }

            int activeTargetCount = Mathf.Min(stations.Count, Mathf.Max(1, requiredRepairs));
            activeRequiredRepairs = activeTargetCount;
            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetRepairProgress(repairedMachinesCount, RequiredRepairs);
            }
            OnRepairProgressChanged?.Invoke(repairedMachinesCount, RequiredRepairs);
            List<string> activeNames = new List<string>(activeTargetCount);

            for (int i = 0; i < stations.Count; i++)
            {
                bool isActive = i < activeTargetCount;
                int randomSeed = rng.Next(1, int.MaxValue);
                stations[i].ServerConfigureForMatch(isActive, randomSeed);

                if (isActive && stations[i].TryGetComponent(out TaskLocation tl))
                {
                    activeNames.Add(tl.StationDisplayName);
                }
            }

            Debug.Log($"<color=cyan>[GameManager]</color> Selected {activeNames.Count} random repair stations for this match: {string.Join(", ", activeNames)}");
        }

        private void InitializeGame()
        {
            SetState(GameSessionState.InitializeGame);

            repairedMachinesCount = 0;
            repairedStations.Clear();
            escapedSurvivorClientIds.Clear();
            disconnectedPlayerStatuses.Clear();
            hadSurvivorInMatch = false;
            matchActiveElapsedSeconds = 0f;
            reactorActivatedThisMatch = false;
            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetRepairProgress(0, RequiredRepairs);
            }
            OnRepairProgressChanged?.Invoke(0, RequiredRepairs);

            for (int i = 0; i < activeSystems.Length; i++)
            {
                activeSystems[i].Shutdown();
            }

            objectiveSystem = new SimpleObjectiveSystem(
                PublishObjective,
                PublishTimer,
                HandleTimeout,
                evacuationDuration);
            objectiveSystem.Initialize();

            // Epic 5: lightingController must Tick (and so refresh its source cache) before sanitySystem
            // reads IsLit each step — array order below is load-bearing, see LightingController.Tick.
            lightingController = new LightingController(lightingConfig);
            sanitySystem = new SanitySystem(SanityConfig, lightingController, PublishSanityThresholdCrossed);
            lightingController.Initialize();
            sanitySystem.Initialize();

            activeSystems = new IGameSystem[] { objectiveSystem, lightingController, sanitySystem };

            PrepareMap();
        }

        private void PrepareMap()
        {
            // Ensure prototype map grid is present and active
            GameObject grid = GameObject.Find("Facility_Grid");
            if (grid != null && !grid.activeSelf)
            {
                grid.SetActive(true);
            }
        }

        private void SpawnPlayer()
        {
            SetState(GameSessionState.SpawnPlayer);

            if (playerSpawner == null)
            {
                Debug.LogError("[GameManager] PlayerSpawner is missing.");
                return;
            }

            playerSpawner.SpawnPlayers();

            // Epic 5: hand each spawned player's purely-visual sanity view the threshold config it needs
            // to classify its own replicated value — PlayerSanityView never owns balance data itself.
            IReadOnlyList<PlayerController> spawned = playerSpawner.SpawnedPlayers;
            for (int i = 0; i < spawned.Count; i++)
            {
                if (spawned[i] != null && spawned[i].TryGetComponent(out PlayerSanityView sanityView))
                {
                    sanityView.SetConfig(sanityConfig);
                }
            }

            AssignRoles(spawned);
        }

        /// <summary>
        /// TLS-E05-S02: server-side, random, unique role assignment for the three Survivor slots
        /// (0-2) — slot 3 is always the Shade and never receives one (design brief). Host-authoritative
        /// only (guarded by the IsHostAuthoritative check in SpawnPlayer's own call chain); clients
        /// never choose or influence this — they only ever read the replicated PlayerRole.Role.
        /// </summary>
        private void AssignRoles(IReadOnlyList<PlayerController> spawnedPlayers)
        {
            List<PlayerController> survivors = new List<PlayerController>();
            for (int i = 0; i < spawnedPlayers.Count; i++)
            {
                if (spawnedPlayers[i] != null && spawnedPlayers[i].SlotIndex != 3)
                {
                    survivors.Add(spawnedPlayers[i]);
                }
            }

            survivors.Sort((a, b) => a.SlotIndex.CompareTo(b.SlotIndex));

            if (!IsNetworkSessionActive && survivors.Count == 1 && PreferredSoloRole.HasValue)
            {
                if (survivors[0].TryGetComponent(out PlayerRole soloRole))
                {
                    soloRole.ServerAssignRole(PreferredSoloRole.Value);
                }
                return;
            }

            SurvivorRole[] roles = RoleAssignmentUtility.AssignRandomRoles(survivors.Count, new System.Random());
            for (int i = 0; i < survivors.Count && i < roles.Length; i++)
            {
                if (survivors[i].TryGetComponent(out PlayerRole playerRole))
                {
                    playerRole.ServerAssignRole(roles[i]);
                }
            }
        }

        public bool TryGetApprovedPlayerInfo(ulong clientId, out int slotIndex, out string roleName)
        {
            if (serverConnectionApproval != null && serverConnectionApproval.TryGetApprovedPlayer(clientId, out var approved))
            {
                slotIndex = approved.SlotIndex;
                roleName = approved.Role;
                return true;
            }

            slotIndex = -1;
            roleName = null;
            return false;
        }

        public void NotifyNetworkPlayerSpawned(PlayerController player)
        {
            if (player == null) return;

            if (player.TryGetComponent(out PlayerSanityView sanityView))
            {
                sanityView.SetConfig(sanityConfig);
            }

            if (!IsHostAuthoritative) return;

            playerSpawner?.DisableUnspawnedOfflinePlayers();

            if (player.SlotIndex != 3 && !player.IsMonster)
            {
                hadSurvivorInMatch = true;
            }

            if (player.SlotIndex != 3 && !player.IsMonster && player.TryGetComponent(out PlayerRole playerRole))
            {
                // Apply backend-specified role if valid and not already assigned to another Survivor;
                // otherwise assign next unique Survivor role so 3 Survivors don't stack 3 Engineers.
                if (TryGetApprovedPlayerInfo(player.OwnerClientId, out _, out string roleName) &&
                    TryMapBackendSurvivorRole(roleName, out SurvivorRole backendRole) &&
                    !IsSurvivorRoleTaken(player, backendRole))
                {
                    playerRole.ServerAssignRole(backendRole);
                }
                else
                {
                    SurvivorRole chosen = PickNextAvailableSurvivorRole(player);
                    playerRole.ServerAssignRole(chosen);
                }
            }
        }

        private static bool TryMapBackendSurvivorRole(string roleName, out SurvivorRole role)
        {
            role = SurvivorRole.Engineer;
            if (string.IsNullOrWhiteSpace(roleName))
            {
                return false;
            }

            string normalized = roleName.Trim();
            if (string.Equals(normalized, "Mechanic", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "Logistics", StringComparison.OrdinalIgnoreCase))
            {
                role = SurvivorRole.Logistics;
                return true;
            }

            if (string.Equals(normalized, "LeadEngineer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, "Engineer", StringComparison.OrdinalIgnoreCase))
            {
                role = SurvivorRole.Engineer;
                return true;
            }

            if (string.Equals(normalized, "DroneOperator", StringComparison.OrdinalIgnoreCase))
            {
                role = SurvivorRole.DroneOperator;
                return true;
            }

            return false;
        }

        private bool IsSurvivorRoleTaken(PlayerController target, SurvivorRole candidate)
        {
            PlayerController[] all = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
            for (int i = 0; i < all.Length; i++)
            {
                PlayerController other = all[i];
                if (other == null || other == target || !other.IsSpawned || other.SlotIndex == 3 || other.IsMonster) continue;
                if (other.TryGetComponent(out PlayerRole r) && r.Role == candidate)
                {
                    return true;
                }
            }
            return false;
        }

        private SurvivorRole PickNextAvailableSurvivorRole(PlayerController target)
        {
            bool hasEngineer = false;
            bool hasDrone = false;
            bool hasLogistics = false;

            PlayerController[] all = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
            for (int i = 0; i < all.Length; i++)
            {
                PlayerController other = all[i];
                if (other == null || other == target || !other.IsSpawned || other.SlotIndex == 3 || other.IsMonster) continue;
                if (other.TryGetComponent(out PlayerRole r))
                {
                    if (r.Role == SurvivorRole.Engineer) hasEngineer = true;
                    else if (r.Role == SurvivorRole.DroneOperator) hasDrone = true;
                    else if (r.Role == SurvivorRole.Logistics) hasLogistics = true;
                }
            }

            // Prefer deterministic slot-based role if free so slots 0/1/2 cleanly get distinct roles.
            int slot = target != null ? Mathf.Abs(target.SlotIndex) % 3 : 0;
            SurvivorRole slotPreferred = slot == 0
                ? SurvivorRole.Engineer
                : (slot == 1 ? SurvivorRole.Logistics : SurvivorRole.DroneOperator);

            if (slotPreferred == SurvivorRole.Engineer && !hasEngineer) return SurvivorRole.Engineer;
            if (slotPreferred == SurvivorRole.Logistics && !hasLogistics) return SurvivorRole.Logistics;
            if (slotPreferred == SurvivorRole.DroneOperator && !hasDrone) return SurvivorRole.DroneOperator;

            if (!hasEngineer) return SurvivorRole.Engineer;
            if (!hasLogistics) return SurvivorRole.Logistics;
            if (!hasDrone) return SurvivorRole.DroneOperator;
            return slotPreferred;
        }

        private void InitializeObjective()
        {
            SetState(GameSessionState.InitializeObjective);
            objectiveSystem.ResetObjective();
            objectiveSystem.Begin(ObjectiveData.ActivateReactor());
        }

        private void HandleTimeout()
        {
            if (currentState != GameSessionState.Evacuation)
            {
                return;
            }

            bool anyEscaped = escapedSurvivorClientIds.Count > 0;
            if (!anyEscaped)
            {
                var players = PlayerHealth.ActivePlayers;
                for (int i = 0; i < players.Count; i++)
                {
                    PlayerHealth ph = players[i];
                    if (ph != null && ph.IsEscaped && (!ph.TryGetComponent(out PlayerController pc) || !pc.IsMonster))
                    {
                        anyEscaped = true;
                        break;
                    }
                }
            }

            if (anyEscaped)
            {
                Debug.Log("[GameManager] Evacuation countdown reached 0 with escaped Survivors — awarding Survivor Victory.");
                NotifySurvivorsEscapedVictory();
            }
            else
            {
                Debug.Log("[GameManager] Evacuation countdown reached 0! Reactor meltdown.");
                lastEndedReason = "ReactorMeltdown";
                objectiveSystem?.FailCurrentObjective();
                NotifyPlayerDied("Reactor Meltdown");
            }
        }

        /// <summary>SanitySystem's threshold-crossed callback. Raises the session-wide EventChannelSO —
        /// this is "any player's sanity crossed a band," unlike per-player sanity itself (which replicates
        /// via each player's own PlayerSanityState, not an EventChannelSO — see that class's docs).</summary>
        private void PublishSanityThresholdCrossed(ulong playerId, SanityLevel level)
        {
            onSanityThresholdCrossed?.Raise(new SanityThresholdEvent(playerId, level));
        }

        private void PublishTimer(float seconds)
        {
            if (onEvacuationTimerTicked != null)
            {
                onEvacuationTimerTicked.Raise(seconds);
            }

            // Only reached when IsHostAuthoritative (Update() won't tick activeSystems otherwise), so
            // pushing here is always the Host's own countdown, never a client's.
            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetEvacuationSeconds(seconds);
            }
        }

        private void HandleWin()
        {
            lastEndedReason = "AllSurvivorsEscaped";
            SetState(GameSessionState.Win);
            playerSpawner?.SetControlEnabled(false);
            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetMatchDuration(matchActiveElapsedSeconds);
                NetworkGameState.Instance?.ServerBroadcastEndMatchRoster(BuildSerializedEndMatchRoster(true, false));
            }
            SetState(GameSessionState.GameComplete);

            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                ReportResultAndShutdown(MatchOutcome.SurvivorVictory);
            }
        }

        private void HandleLose()
        {
            bool isMeltdown = objectiveSystem != null
                && objectiveSystem.CurrentObjective.Id == ObjectiveData.EvacuateObjectiveId
                && objectiveSystem.CurrentObjective.Status == ObjectiveStatus.Failed;
            if (string.IsNullOrEmpty(lastEndedReason))
            {
                lastEndedReason = isMeltdown ? "ReactorMeltdown" : "AllSurvivorsEliminated";
            }
            SetState(GameSessionState.Lose);
            playerSpawner?.SetControlEnabled(false);
            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetMatchDuration(matchActiveElapsedSeconds);
                NetworkGameState.Instance?.ServerBroadcastEndMatchRoster(BuildSerializedEndMatchRoster(false, isMeltdown));
            }
            SetState(GameSessionState.GameOver);

            // No Shade entity exists yet (no AI/human Shade implemented) — every current lose condition
            // (hazard, reactor meltdown) is mapped onto ShadeVictory, the closest fit in the result
            // contract's vocabulary, without inventing new gameplay (per the brief's scope limits).
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                ReportResultAndShutdown(MatchOutcome.ShadeVictory);
            }
        }

        private string BuildSerializedEndMatchRoster(bool survivorsWon, bool isMeltdown)
        {
            var rows = new List<(int SortOrder, ulong ClientId, string RoleCode, string StatusCode, bool IsMonster)>();
            var seenClients = new HashSet<ulong>();

            var active = PlayerHealth.ActivePlayers;
            for (int i = 0; i < active.Count; i++)
            {
                PlayerHealth ph = active[i];
                if (ph == null) continue;

                PlayerController pc = ph.GetComponent<PlayerController>();
                PlayerRole pr = ph.GetComponent<PlayerRole>();
                int slot = pc != null ? pc.SlotIndex : i;
                ulong cid = (pc != null && pc.IsSpawned) ? pc.OwnerClientId : ulong.MaxValue - (ulong)i;
                if (pc != null && pc.IsSpawned)
                {
                    seenClients.Add(cid);
                }

                bool isMonster = pc != null && pc.IsMonster;
                string roleCode = isMonster
                    ? "Shade"
                    : (pr != null ? pr.Role.ToString() : "Engineer");

                string statusCode;
                if (isMonster)
                {
                    statusCode = !survivorsWon ? "Victory" : "Defeated";
                }
                else
                {
                    bool escaped = ph.IsEscaped || (pc != null && pc.IsSpawned && escapedSurvivorClientIds.Contains(cid));
                    if (escaped) statusCode = "Escaped";
                    else if (ph.IsDead) statusCode = "Dead";
                    else if (ph.IsDowned) statusCode = "Downed";
                    else if (survivorsWon) statusCode = "Survived";
                    else if (isMeltdown) statusCode = "Meltdown";
                    else statusCode = "Dead";
                }

                rows.Add((slot, cid, roleCode, statusCode, isMonster));
            }

            int discOrder = 10;
            foreach (var kv in disconnectedPlayerStatuses)
            {
                if (seenClients.Contains(kv.Key)) continue;
                string rawRole = kv.Value.Role ?? "Engineer";
                bool isDiscMonster = string.Equals(rawRole, "Shade", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(rawRole, "Monster", StringComparison.OrdinalIgnoreCase);
                string roleCode = isDiscMonster ? "Shade" : rawRole;
                bool escapedDisc = string.Equals(kv.Value.FinalStatus, "Escaped", StringComparison.OrdinalIgnoreCase)
                    || escapedSurvivorClientIds.Contains(kv.Key);
                string statusCode = escapedDisc ? "Escaped" : "Disconnected";

                rows.Add((discOrder++, kv.Key, roleCode, statusCode, isDiscMonster));
            }

            rows.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0) sb.Append(';');
                var r = rows[i];
                sb.Append(r.SortOrder).Append('|')
                  .Append(r.ClientId).Append('|')
                  .Append(r.RoleCode).Append('|')
                  .Append(r.StatusCode).Append('|')
                  .Append(r.IsMonster ? '1' : '0');
            }
            return sb.ToString();
        }

        /// <summary>TLS-E03-S03: the heartbeat loop's backend-requested-shutdown directive.</summary>
        private void HandleBackendShutdownRequested()
        {
            Debug.Log("[GameManager] Backend requested shutdown via heartbeat directive.");
            lastEndedReason = "BackendShutdown";
            ReportResultAndShutdown(MatchOutcome.Aborted);
        }

        /// <summary>TLS-E03-S03: the empty-server-timeout / match-timeout watchdog firing.</summary>
        private void HandleMatchAborted(ServerMatchLifecycle.AbortCause cause)
        {
            Debug.Log($"[GameManager] Match aborted: {cause}.");
            lastEndedReason = cause.ToString();
            ReportResultAndShutdown(MatchOutcome.Aborted);
        }

        /// <summary>
        /// TLS-E03-S03: builds and sends the match result exactly once — guarded by
        /// <see cref="matchResultReported"/> so a normal Win/Lose racing against the watchdog (or the
        /// watchdog firing twice) can never send a second result — then shuts the process down cleanly.
        /// Per the brief: "send exactly one result per match" and "shut the process down cleanly after
        /// the result."
        /// </summary>
        private void ReportResultAndShutdown(MatchOutcome outcome)
        {
            if (matchResultReported)
            {
                return;
            }

            matchResultReported = true;
            MatchResult result = new MatchResult
            {
                Outcome = outcome,
                DurationSeconds = serverMatchLifecycle != null ? serverMatchLifecycle.MatchElapsedSeconds : matchActiveElapsedSeconds,
                MapName = "Sector-7 Research Facility",
                EndedReason = string.IsNullOrEmpty(lastEndedReason) ? outcome.ToString() : lastEndedReason,
                Players = BuildPlayerResults(outcome),
                ChatLogs = matchChatLogs.ToArray()
            };

            _ = PostResultThenQuitAsync(result);
        }

        private MatchPlayerResult[] BuildPlayerResults(MatchOutcome outcome)
        {
            if (serverConnectionApproval == null || serverConnectionApproval.AllRecordedPlayers.Count == 0)
            {
                return System.Array.Empty<MatchPlayerResult>();
            }

            var recorded = serverConnectionApproval.AllRecordedPlayers;
            MatchPlayerResult[] players = new MatchPlayerResult[recorded.Count];
            int i = 0;

            foreach (ServerConnectionApproval.ApprovedPlayer player in recorded)
            {
                bool incapacitated = outcome != MatchOutcome.SurvivorVictory;
                string finalStatus = outcome == MatchOutcome.SurvivorVictory ? "Escaped" : "Incapacitated";
                string resolvedRole = player.Role;

                if (NetworkManager.Singleton != null &&
                    NetworkManager.Singleton.ConnectedClients.TryGetValue(player.ClientId, out NetworkClient netClient) &&
                    netClient.PlayerObject != null)
                {
                    PlayerController ctrl = netClient.PlayerObject.GetComponent<PlayerController>();
                    PlayerHealth health = netClient.PlayerObject.GetComponent<PlayerHealth>();
                    PlayerRole playerRole = netClient.PlayerObject.GetComponent<PlayerRole>();

                    if (ctrl != null && ctrl.IsMonster)
                    {
                        resolvedRole = "Shade";
                        incapacitated = false;
                        finalStatus = outcome == MatchOutcome.ShadeVictory ? "Victory" : "Defeated";
                    }
                    else
                    {
                        if (playerRole != null)
                        {
                            resolvedRole = playerRole.Role.ToString();
                        }
                        if (health != null)
                        {
                            if (health.IsEscaped || escapedSurvivorClientIds.Contains(player.ClientId))
                            {
                                incapacitated = false;
                                finalStatus = "Escaped";
                            }
                            else if (health.IsDowned || health.IsDead)
                            {
                                incapacitated = true;
                                finalStatus = health.IsDead ? "Dead" : "Downed";
                            }
                            else
                            {
                                incapacitated = outcome != MatchOutcome.SurvivorVictory;
                                finalStatus = outcome == MatchOutcome.SurvivorVictory ? "Survived" : "Incapacitated";
                            }
                        }
                    }
                }
                else if (string.Equals(player.Role, "Shade", StringComparison.OrdinalIgnoreCase) || player.SlotIndex == 3)
                {
                    resolvedRole = "Shade";
                    incapacitated = false;
                    finalStatus = outcome == MatchOutcome.ShadeVictory ? "Victory" : "Defeated";
                }
                else if (disconnectedPlayerStatuses.TryGetValue(player.ClientId, out var disc))
                {
                    if (!string.IsNullOrEmpty(disc.Role)) resolvedRole = disc.Role;
                    incapacitated = disc.Incapacitated;
                    finalStatus = disc.FinalStatus;
                }
                else if (escapedSurvivorClientIds.Contains(player.ClientId))
                {
                    incapacitated = false;
                    finalStatus = "Escaped";
                }

                machinesRepairedByClient.TryGetValue(player.ClientId, out int repairedCount);
                teammatesRevivedByClient.TryGetValue(player.ClientId, out int revivedCount);
                players[i++] = new MatchPlayerResult
                {
                    AccountId = player.AccountId,
                    Role = resolvedRole,
                    Incapacitated = incapacitated,
                    FinalStatus = finalStatus,
                    MachinesRepaired = repairedCount,
                    TeammatesRevived = revivedCount
                };
            }

            return players;
        }

        private async Task PostResultThenQuitAsync(MatchResult result)
        {
            shuttingDownForQuit = true;
            if (result.Outcome != MatchOutcome.Aborted &&
                NetworkManager.Singleton != null &&
                NetworkManager.Singleton.IsListening)
            {
                // Yield briefly so NGO flushes the GameComplete/GameOver NetworkVariable delta to clients before shutdown
                await Task.Delay(1200);
            }
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                NetworkManager.Singleton.Shutdown();
            }

            bool reported = false;

            if (currentBackendClient != null)
            {
                try
                {
                    reported = await currentBackendClient.PostResultAsync(result);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[GameManager] PostResultAsync threw ({ex.GetType().Name}: {ex.Message}) — result may be lost.");
                }
            }

            Debug.Log($"[GameManager] Match result ({result.Outcome}) reporting {(reported ? "succeeded" : "did NOT succeed")}. Shutting down.");

            // Application.Quit is a no-op in the Editor (by design, same as StartDedicatedServer's own
            // Quit calls) — only a built Dedicated Server actually exits here.
            int exitCode = result.Outcome == MatchOutcome.Aborted ? 2 : 0;
            Application.Quit(exitCode);
        }

        /// <summary>
        /// Sets the local session phase and raises the HUD-facing event exactly as before Story 3.5.
        /// Additionally, when this peer is Host-authoritative in a live network session, pushes the new
        /// phase into NetworkGameState so every client observes the same phase at the same time — the
        /// Host is the only peer that ever reaches this push (see IsHostAuthoritative call sites: this
        /// method is only invoked from Host-gated code paths).
        /// </summary>
        private void SetState(GameSessionState newState)
        {
            currentState = newState;
            if (onGameSessionStateChanged != null)
            {
                onGameSessionStateChanged.Raise(newState);
            }

            if (IsNetworkSessionActive)
            {
                NetworkGameState.Instance?.ServerSetSessionState(newState);
            }

            Debug.Log($"[GameManager] State -> {newState}");
        }

        private void PublishObjective(ObjectiveData objective)
        {
            if (onObjectiveChanged != null)
            {
                onObjectiveChanged.Raise(objective);
            }

            if (IsNetworkSessionActive && objectiveSystem != null)
            {
                NetworkGameState.Instance?.ServerSetObjective(objectiveSystem.CurrentPhase, objective.Status);
            }
        }

        /// <summary>
        /// Called only by NetworkGameState's session-state NetworkVariable callback, only on non-Host
        /// peers. Mirrors the replicated phase into local display state (for HUDManager, via the same
        /// EventChannelSO it already listens to) WITHOUT re-running any Host-only transition side
        /// effects (spawning, zone resets, etc.) and WITHOUT pushing back to the network.
        /// </summary>
        /// <summary>
        /// Called on non-Host peers whenever NetworkGameState.networkMatchGeneration increments
        /// (including same-frame GameStart -> Gameplay restarts where session-state NetworkVariable alone would miss GameStart).
        /// </summary>
        public void ApplyMatchResetFromNetwork()
        {
            for (int i = 0; i < activeSystems.Length; i++)
            {
                activeSystems[i].Shutdown();
            }
            activeSystems = System.Array.Empty<IGameSystem>();

            ShadeAIController[] strayAis = FindObjectsByType<ShadeAIController>(FindObjectsInactive.Include);
            for (int i = 0; i < strayAis.Length; i++)
            {
                if (strayAis[i] != null)
                {
                    strayAis[i].gameObject.SetActive(false);
                    Destroy(strayAis[i].gameObject);
                }
            }
            soloAiShade = null;

            playerSpawner?.DisableUnspawnedOfflinePlayers();
            ShadeVisualView.ClearAllBloodDecals();
            TheLastSignal.UI.TacticalPingHUD.Instance?.ClearAllPings();
            TheLastSignal.UI.SurvivorChatUI.Instance?.ClearHistory();
            TheLastSignal.UI.NodeBPowerControlUI.Instance?.Close();
            DroneController.Instance?.ResetForMatch();

            ExitZone[] exitZones = FindObjectsByType<ExitZone>(FindObjectsInactive.Include);
            for (int i = 0; i < exitZones.Length; i++)
            {
                exitZones[i]?.ResetTrigger();
            }
        }

        public void ApplyReplicatedSessionState(GameSessionState state)
        {
            currentState = state;
            if (state == GameSessionState.Evacuation)
            {
                reactorActivatedThisMatch = true;
            UnlockEmergencyExits();
            }
            else if (state == GameSessionState.GameStart)
            {
                ExitZone[] exitZones = FindObjectsByType<ExitZone>(FindObjectsInactive.Include);
                for (int i = 0; i < exitZones.Length; i++)
                {
                    exitZones[i]?.ResetTrigger();
                }
            }

            if (PlayerController.Local != null)
            {
                if (state == GameSessionState.GameStart)
                {
                    PlayerController.Local.ResetStateForNewMatch();
                }
                else if (state == GameSessionState.Gameplay)
                {
                    PlayerController.Local.SetControlEnabled(!TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible);
                }
                else if (state == GameSessionState.Win || state == GameSessionState.GameComplete ||
                         state == GameSessionState.Lose || state == GameSessionState.GameOver)
                {
                    PlayerController.Local.SetControlEnabled(false);
                }
            }
            onGameSessionStateChanged?.Raise(state);
        }

        /// <summary>
        /// Called only by NetworkGameState's objective NetworkVariable callbacks, only on non-Host
        /// peers. Reconstructs the display ObjectiveData from the replicated phase index + status
        /// (only the phase/status are replicated, not the description text — see NetworkGameState.cs).
        /// </summary>
        public void ApplyReplicatedObjective(int phase, ObjectiveStatus status)
        {
            replicatedObjective = phase == 0 ? ObjectiveData.ActivateReactor() : ObjectiveData.EvacuateAirlock();
            replicatedObjective.Status = status;
            onObjectiveChanged?.Raise(replicatedObjective);
        }

        /// <summary>
        /// Called only by NetworkGameState's evacuation-countdown NetworkVariable callback, only on
        /// non-Host peers, once per Host tick.
        /// </summary>
        public void ApplyReplicatedEvacuationSeconds(float seconds)
        {
            onEvacuationTimerTicked?.Raise(seconds);
        }

        /// <summary>
        /// Called only by NetworkGameState's shared repair progress callback on non-Host peers.
        /// Mirrors repaired machine count without unlocking Emergency Exits (exits unlock on Reactor activation).
        /// </summary>
        public void ApplyReplicatedRepairProgress(int repaired, int required)
        {
            replicatedRepairedMachines = repaired;
            replicatedRequiredRepairs = Mathf.Max(1, required);
            OnRepairProgressChanged?.Invoke(replicatedRepairedMachines, replicatedRequiredRepairs);
        }
    }
}
