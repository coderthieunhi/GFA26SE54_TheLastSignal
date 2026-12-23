using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Stations;
using TheLastSignal.Systems;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Drone
{
    public struct RadarPingData
    {
        public Vector2 WorldPosition;
        public Vector2 RelativeOffset;
        public float Distance;
        public bool IsHostile;
        public string EntityName;
    }

    /// <summary>
    /// Recon Drone Controller (FR-SUR-06, BR-17, F-07).
    /// Steered exclusively by the Drone Operator from the Airlock Console terminal.
    /// Features:
    /// - 8-directional smooth flight vector.
    /// - Mouse-steered directional spotlight cone integrated with GameplayLightSource & Light2D.
    /// - Active motion radar scanning for The Shade (Hunter) and friendly Survivors.
    /// - Drone battery consumption and emergency auto-recall at 0%.
    /// - Pilot vulnerability monitoring: auto-aborts feed if operator body is attacked.
    /// - Replicated over Netcode for GameObjects (NGO) with single-player offline fallback.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public class DroneController : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        public static DroneController Instance { get; private set; }

        [Header("Flight Parameters")]
        [SerializeField] private float flightSpeed = 2.4f; // Reduced by 50% from 4.8f for tactical control
        [SerializeField] private float acceleration = 12f;
        [SerializeField] private float deceleration = 16f;

        [Header("Spotlight Configuration")]
        [SerializeField] private float spotlightRange = 8.0f;
        [SerializeField] private float spotlightAngle = 45f;
        [SerializeField] private Transform spotlightPivot;
        [SerializeField] private GameplayLightSource gameplayLightSource;

        [Header("Battery & Radar Tunables")]
        [SerializeField] private float maxBattery = 138f;
        [SerializeField] private float batteryDrainRate = 4.0f;     // ~28.75 seconds of continuous flight (+15% capacity)
        [SerializeField] private float batteryRechargeRate = 0.8333f; // Full recharge while docked
        [SerializeField] private float radarRadius = 12.0f;
        [SerializeField] private float radarPingInterval = 1.5f;

        [Header("Tactical Modules (UV Flash / Remote Door / Shade Interference)")]
        [SerializeField] private float flashBurstCost = 18f;
        [SerializeField] private float flashBurstDuration = 2.5f;
        [SerializeField] private float flashBurstCooldown = 10.0f;
        [SerializeField] private float flashBurstRange = 10.5f;
        [SerializeField] private float flashBurstHalfAngle = 38f;
        [SerializeField] private float flashBurstSlowMultiplier = 0.55f;
        [SerializeField] private float doorOverrideCost = 10f;
        [SerializeField] private float doorOverrideCooldown = 1.0f;
        [SerializeField] private float doorOverrideRange = 2.6f;
        [SerializeField] private float shadeJamDuration = 8.0f;

        [Header("Collision Layers")]
        [SerializeField] private LayerMask obstacleLayers;

        [Header("Dock Settings")]
        [SerializeField] private float dockRechargeRadius = 1.6f;

        // Replicated Netcode state (Server authoring, everyone reading)
        private readonly NetworkVariable<Vector2> netPosition = new NetworkVariable<Vector2>(
            Vector2.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> netAimAngle = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> netIsActive = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> netIsReturningToDock = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> netBattery = new NetworkVariable<float>(
            138f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ulong> netOperatorClientId = new NetworkVariable<ulong>(
            ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> netFlashBurstRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> netFlashCooldownRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> netJamRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Local state
        private Rigidbody2D rb;
        private CircleCollider2D circleCollider;
        private PlayerController currentOperator;
        private Rigidbody2D currentOperatorRb;
        private PlayerHealth operatorHealth;
        private UnityEngine.Camera cachedMainCam;
        private CameraFollow cachedCameraFollow;
        private float nextRthShortcutCheckTime;
        private readonly Collider2D[] radarOverlapBuffer = new Collider2D[24];
        private readonly RaycastHit2D[] flashLinecastBuffer = new RaycastHit2D[8];
        private readonly Collider2D[] rthObstacleBuffer = new Collider2D[16];
        private readonly RaycastHit2D[] rthRayBuffer = new RaycastHit2D[16];
        private ContactFilter2D radarFilter;
        private ContactFilter2D flashConeObstacleFilter;
        private Vector2 moveInput;
        private Vector2 currentVelocity;
        private float aimAngleDegrees;
        private float currentBattery = 138f;
        private bool isFlightActive = false;
        private bool isReturningToDock = false;
        private float flashBurstTimer = 0f;
        private bool recordedUvAssistThisBurst = false;
        private float flashCooldownTimer = 0f;
        private float doorOverrideCooldownTimer = 0f;
        private float jamTimer = 0f;
        private float lastServerBatteryDeductTime = -10f;
        private float abilitySyncTimer = 0f;

        // Autonomous Return-to-Home (2D Grid A* + LOS Smoothing)
        private readonly List<Vector2> rthPathWaypoints = new List<Vector2>();
        private readonly List<Collider2D> rthIgnoredDoorColliders = new List<Collider2D>();
        private int rthWaypointIndex = 0;
        private float rthBestDistToWp = float.MaxValue;
        private float rthNoProgressTimer = 0f;
        private float rthTotalElapsed = 0f;
        private int rthRecomputeCount = 0;
        private const float RTH_CRUISE_SPEED = 3.8f;
        private const float RTH_GRID_CELL = 0.5f;
        private const float RTH_GRID_MIN_X = -28.0f;
        private const float RTH_GRID_MIN_Y = -72.0f;
        private const int RTH_GRID_COLS = 112;
        private const int RTH_GRID_ROWS = 252;
        private const float RTH_CLEARANCE_RADIUS = 0.22f;
        private float radarTimer = 0f;
        private readonly List<RadarPingData> detectedEntities = new List<RadarPingData>();
        private float previousOperatorHealth = -1f;
        private float networkSyncTimer = 0f;
        private float lastTeamHostileRevealTime = -10f;
        private const float TEAM_HOSTILE_REVEAL_COOLDOWN = 3.6f;
        private const float NETWORK_SYNC_INTERVAL = 0.05f; // 20 Hz sync rate

        // Offline / client prediction tracking
        private Vector2 dockAnchorPosition;
        private Vector2 pilotAnchorPosition;

        private bool IsLocalDriver =>
            isFlightActive && currentOperator != null && (!IsNetworkSessionActive || currentOperator.IsOwner);

        private PlayerController FindPlayerByClientId(ulong clientId)
        {
            if (clientId == ulong.MaxValue) return null;
            PlayerController[] players = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] != null && players[i].IsSpawned && players[i].OwnerClientId == clientId)
                {
                    return players[i];
                }
            }
            return null;
        }

        // Public accessors
        public bool IsFlightActive => ((IsNetworkSessionActive && IsSpawned ? (netIsActive.Value || netIsReturningToDock.Value) : (isFlightActive || isReturningToDock)));
        public bool IsOperatorControlled => isFlightActive && currentOperator != null;
        public static bool IsLocalOperatorFlying =>
            Instance != null &&
            Instance.IsOperatorControlled &&
            (!IsNetworkSessionActive || (Instance.currentOperator != null && Instance.currentOperator.IsOwner));
        public bool IsReturningToDock => IsNetworkSessionActive && IsSpawned ? netIsReturningToDock.Value : isReturningToDock;
        public Vector2 DockPosition => dockAnchorPosition;
        public float CurrentBattery => IsNetworkSessionActive && IsSpawned ? netBattery.Value : currentBattery;
        public float MaxBattery => maxBattery;
        public float BatteryPercent => maxBattery > 0.001f ? Mathf.Clamp01(CurrentBattery / maxBattery) : 0f;
        public float BatteryRechargeRate => batteryRechargeRate;
        public float BatteryDrainRate => batteryDrainRate;
        public float RadarRadius => radarRadius;
        public float AimAngle => IsNetworkSessionActive && IsSpawned ? netAimAngle.Value : aimAngleDegrees;
        public PlayerController CurrentOperator => currentOperator;
        public IReadOnlyList<RadarPingData> DetectedEntities => detectedEntities;
        public bool IsAtDockStation => Vector2.Distance(transform.position, dockAnchorPosition) <= dockRechargeRadius;
        public bool IsFlashBurstActive => FlashBurstRemaining > 0.001f;
        public float FlashBurstRemaining => IsNetworkSessionActive && IsSpawned ? netFlashBurstRemaining.Value : flashBurstTimer;
        public float FlashCooldownRemaining => IsNetworkSessionActive && IsSpawned ? netFlashCooldownRemaining.Value : flashCooldownTimer;
        public float FlashBurstCost => flashBurstCost;
        public float FlashBurstDuration => flashBurstDuration;
        public float FlashBurstCooldown => flashBurstCooldown;
        public float FlashBurstRange => flashBurstRange;
        public float DoorOverrideCost => doorOverrideCost;
        public float DoorOverrideRange => doorOverrideRange;
        public float DoorOverrideCooldownRemaining => doorOverrideCooldownTimer;
        public bool IsJammed => JamRemaining > 0.001f;
        public float JamRemaining => IsNetworkSessionActive && IsSpawned ? netJamRemaining.Value : jamTimer;

        // Events
        public event Action<float> OnBatteryChanged;
        public event Action<bool> OnFlightStateChanged;
        public event Action<bool> OnAutoReturnStateChanged;
        public event Action<float> OnAimChanged;
        public event Action<IReadOnlyList<RadarPingData>> OnRadarSweep;
        public event Action<string> OnEmergencyDisengage;
        public event Action OnFlashBurstStarted;
        public event Action<string, bool, float> OnDoorOverrideResult;
        public event Action<string> OnDroneStatusAlert;
        public event Action<float> OnDroneJammed;

        private void Awake()
        {
            Instance = this;

            // Reduce drone size by 1/4 (25% reduction -> 0.75x scale) for tight corridor navigation
            transform.localScale = new Vector3(0.75f, 0.75f, 1f);

            rb = GetComponent<Rigidbody2D>();
            rb.gravityScale = 0f;
            rb.constraints = RigidbodyConstraints2D.FreezeAll; // Parked firmly on the map while unpiloted
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;

            circleCollider = GetComponent<CircleCollider2D>();
            if (circleCollider == null)
            {
                circleCollider = gameObject.AddComponent<CircleCollider2D>();
            }
            circleCollider.radius = 0.25f; // Proportional 0.25m navigation radius (reduced by 1/4)

            PhysicsMaterial2D zeroFriction = new PhysicsMaterial2D("Drone_ZeroFriction")
            {
                friction = 0f,
                bounciness = 0f
            };
            circleCollider.sharedMaterial = zeroFriction;

            if (obstacleLayers.value == 0)
            {
                int obstacleLayer = LayerMask.NameToLayer("Obstacle");
                if (obstacleLayer >= 0) obstacleLayers |= (1 << obstacleLayer);
                int defaultLayer = LayerMask.NameToLayer("Default");
                if (defaultLayer >= 0) obstacleLayers |= (1 << defaultLayer);
            }
            int interactableLayer = LayerMask.NameToLayer("Interactable");
            if (interactableLayer >= 0) obstacleLayers |= (1 << interactableLayer);

            radarFilter = new ContactFilter2D
            {
                useTriggers = true,
                useLayerMask = false
            };
            flashConeObstacleFilter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = obstacleLayers
            };

            dockAnchorPosition = transform.position;
            ApplyDynamicBalanceConfig();
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied += HandleBalanceConfigApplied;
            ConfigureSpotlightSource();
        }

        private void HandleBalanceConfigApplied(TheLastSignal.Core.Backend.MatchBalanceConfig _)
        {
            if (this == null) return;
            ApplyDynamicBalanceConfig();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRthCache()
        {
            cachedRthWalkable = null;
            cachedRthSceneKey = null;
        }

        private static bool[] cachedRthWalkable;
        private static string cachedRthSceneKey;

        private void ApplyDynamicBalanceConfig()
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
            if (cfg == null) return;

            flightSpeed = cfg.droneFlightSpeed;
            maxBattery = cfg.droneMaxBattery;
            batteryDrainRate = cfg.droneBatteryDrainPerSec;
            batteryRechargeRate = cfg.droneBatteryRechargePerSec;
            spotlightRange = cfg.droneSpotlightRange;
            spotlightAngle = cfg.droneSpotlightAngle;
            radarRadius = cfg.droneRadarRadius;
            radarPingInterval = cfg.droneRadarPingIntervalSec;
            flashBurstCost = cfg.droneUvBurstCost;
            flashBurstCooldown = cfg.droneUvBurstCooldownSec;
            flashBurstDuration = cfg.droneUvBurstDurationSec;
            flashBurstRange = cfg.droneUvBurstRange;
            flashBurstSlowMultiplier = cfg.droneUvBurstSlowMultiplier;
            doorOverrideCost = cfg.droneDoorOverrideCost;
            doorOverrideCooldown = cfg.droneDoorOverrideCooldownSec;
            doorOverrideRange = cfg.droneDoorOverrideRange;
            shadeJamDuration = cfg.droneShadeJamDurationSec;
            currentBattery = Mathf.Min(currentBattery, maxBattery);
        }

        private void ConfigureSpotlightSource()
        {
            if (spotlightPivot == null)
            {
                Transform foundPivot = transform.Find("SpotlightPivot");
                if (foundPivot != null)
                {
                    spotlightPivot = foundPivot;
                }
                else
                {
                    GameObject pivotGo = new GameObject("SpotlightPivot");
                    pivotGo.transform.SetParent(transform, false);
                    spotlightPivot = pivotGo.transform;
                }
            }

            if (gameplayLightSource == null)
            {
                gameplayLightSource = spotlightPivot.GetComponentInChildren<GameplayLightSource>();
                if (gameplayLightSource == null)
                {
                    GameObject lightGo = new GameObject("GameplayLightSource_DroneCone");
                    lightGo.transform.SetParent(spotlightPivot, false);
                    gameplayLightSource = lightGo.AddComponent<GameplayLightSource>();
                }
            }

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ConfigureCone(spotlightRange, spotlightAngle);
                gameplayLightSource.ServerSetEnabled(false);
            }
        }

        private void Start()
        {
            IgnoreAllPlayerCollisions();
        }

        /// <summary>
        /// Prevents the drone from physically colliding with or pushing player bodies,
        /// and allows smooth landing on the physical dock station.
        /// </summary>
        public void IgnoreAllPlayerCollisions()
        {
            if (circleCollider == null) circleCollider = GetComponent<CircleCollider2D>();
            if (circleCollider == null) return;

            PlayerController[] players = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] != null && players[i].TryGetComponent(out Collider2D col))
                {
                    Physics2D.IgnoreCollision(circleCollider, col, true);
                }
            }

            // Ignore collision with dock station pad so drone can rest/land on it cleanly
            DroneDockStation dock = FindAnyObjectByType<DroneDockStation>();
            if (dock != null && dock.TryGetComponent(out Collider2D dockCol))
            {
                Physics2D.IgnoreCollision(circleCollider, dockCol, true);
            }
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            netPosition.OnValueChanged += HandleNetPositionChanged;
            netAimAngle.OnValueChanged += HandleNetAimAngleChanged;
            netIsActive.OnValueChanged += HandleNetIsActiveChanged;
            netIsReturningToDock.OnValueChanged += HandleNetReturningChanged;
            netOperatorClientId.OnValueChanged += HandleNetOperatorChanged;
            netBattery.OnValueChanged += HandleNetBatteryChanged;
            netFlashBurstRemaining.OnValueChanged += HandleNetFlashBurstChanged;

            if (IsServer)
            {
                if (NetworkManager.Singleton != null)
                {
                    NetworkManager.Singleton.OnClientDisconnectCallback += HandleServerClientDisconnected;
                }
                netBattery.Value = maxBattery;
                currentBattery = maxBattery;
                netIsActive.Value = false;
                netIsReturningToDock.Value = false;
                netOperatorClientId.Value = ulong.MaxValue;
                netPosition.Value = transform.position;
                netFlashBurstRemaining.Value = 0f;
                netFlashCooldownRemaining.Value = 0f;
                netJamRemaining.Value = 0f;
            }
            else
            {
                isFlightActive = netIsActive.Value;
                isReturningToDock = netIsReturningToDock.Value;
                currentBattery = netBattery.Value;
                currentOperator = FindPlayerByClientId(netOperatorClientId.Value);
                transform.position = netPosition.Value;
                if (rb != null) rb.position = netPosition.Value;
                RefreshSpotlightConeForFlash(netFlashBurstRemaining.Value > 0.001f);
            }
        }

        public override void OnNetworkDespawn()
        {
            netPosition.OnValueChanged -= HandleNetPositionChanged;
            netAimAngle.OnValueChanged -= HandleNetAimAngleChanged;
            netIsActive.OnValueChanged -= HandleNetIsActiveChanged;
            netIsReturningToDock.OnValueChanged -= HandleNetReturningChanged;
            netOperatorClientId.OnValueChanged -= HandleNetOperatorChanged;
            netBattery.OnValueChanged -= HandleNetBatteryChanged;
            netFlashBurstRemaining.OnValueChanged -= HandleNetFlashBurstChanged;

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleServerClientDisconnected;
            }
            base.OnNetworkDespawn();
        }

        public override void OnDestroy()
        {
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            SetRthDoorPassThrough(false);
            if (Instance == this)
            {
                Instance = null;
            }
            base.OnDestroy();
        }

        private void HandleNetPositionChanged(Vector2 prev, Vector2 curr)
        {
            if (!IsLocalDriver)
            {
                transform.position = curr;
                if (rb != null) rb.position = curr;
            }
        }

        private void HandleNetAimAngleChanged(float prev, float curr)
        {
            if (!IsLocalDriver)
            {
                aimAngleDegrees = curr;
                UpdateSpotlightRotation(curr);
                OnAimChanged?.Invoke(curr);
                if (gameplayLightSource != null)
                {
                    gameplayLightSource.ServerSetAimAngle(curr);
                }
            }
        }

        private void HandleNetIsActiveChanged(bool prev, bool curr)
        {
            isFlightActive = curr;
            if (!curr && currentOperator != null && currentOperator.IsOwner)
            {
                ReleaseOperatorControl();
            }
            OnFlightStateChanged?.Invoke(curr || netIsReturningToDock.Value);
            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetEnabled(curr || netIsReturningToDock.Value);
            }
        }

        private void HandleNetReturningChanged(bool prev, bool curr)
        {
            isReturningToDock = curr;
            OnAutoReturnStateChanged?.Invoke(curr);
            OnFlightStateChanged?.Invoke(curr || netIsActive.Value);
            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetEnabled(curr || netIsActive.Value);
            }
        }

        private void HandleNetOperatorChanged(ulong prev, ulong curr)
        {
            if (curr == ulong.MaxValue)
            {
                if (currentOperator != null && currentOperator.IsOwner)
                {
                    ReleaseOperatorControl();
                }
                currentOperator = null;
            }
            else
            {
                currentOperator = FindPlayerByClientId(curr);
            }
        }

        private void HandleNetBatteryChanged(float prev, float curr)
        {
            if (IsServer)
            {
                currentBattery = curr;
                OnBatteryChanged?.Invoke(curr);
                return;
            }

            // If client is locally draining during flight, accept major server deductions (UV flash / door override)
            // or non-driving state (docked recharge / passive view) immediately.
            if (!IsLocalDriver || curr < currentBattery - 1.2f)
            {
                currentBattery = curr;
            }
            OnBatteryChanged?.Invoke(currentBattery);
        }

        private void HandleNetFlashBurstChanged(float prev, float curr)
        {
            bool wasActive = prev > 0.001f;
            bool isActive = curr > 0.001f;
            if (wasActive != isActive)
            {
                RefreshSpotlightConeForFlash(isActive);
            }
        }

        private void RefreshSpotlightConeForFlash(bool flashActive)
        {
            if (gameplayLightSource == null) return;
            if (flashActive)
            {
                gameplayLightSource.ConfigureCone(flashBurstRange, flashBurstHalfAngle * 2f);
            }
            else
            {
                gameplayLightSource.ConfigureCone(spotlightRange, spotlightAngle);
            }
        }

        private void HandleServerClientDisconnected(ulong clientId)
        {
            if (!IsServer || netOperatorClientId.Value != clientId) return;

            netOperatorClientId.Value = ulong.MaxValue;
            currentOperator = null;
            StartAutoReturnFlight();
        }

        public void SetDockPosition(Vector2 position)
        {
            dockAnchorPosition = position;
        }

        /// <summary>
        /// Applies role tunables from RoleConfigSO if available.
        /// </summary>
        public void ApplyRoleConfig(RoleData data)
        {
            if (data == null) return;
            if (data.droneBatteryCapacity > 0f) maxBattery = data.droneBatteryCapacity;
            if (data.droneBatteryDrainRate > 0f) batteryDrainRate = data.droneBatteryDrainRate;
            if (data.droneBatteryRechargeRate > 0f) batteryRechargeRate = data.droneBatteryRechargeRate;
            if (data.droneMoveSpeed > 0f) flightSpeed = data.droneMoveSpeed;
            if (data.droneSpotlightRange > 0f) spotlightRange = data.droneSpotlightRange;
            if (data.droneSpotlightAngle > 0f) spotlightAngle = data.droneSpotlightAngle;
            if (data.droneRadarRadius > 0f) radarRadius = data.droneRadarRadius;
            if (data.droneRadarPingInterval > 0f) radarPingInterval = data.droneRadarPingInterval;

            var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
            if (cfg != null)
            {
                flashBurstCost = cfg.droneUvBurstCost;
                flashBurstCooldown = cfg.droneUvBurstCooldownSec;
                flashBurstDuration = cfg.droneUvBurstDurationSec;
                flashBurstRange = cfg.droneUvBurstRange;
                flashBurstSlowMultiplier = cfg.droneUvBurstSlowMultiplier;
                doorOverrideCost = cfg.droneDoorOverrideCost;
                doorOverrideCooldown = cfg.droneDoorOverrideCooldownSec;
                doorOverrideRange = cfg.droneDoorOverrideRange;
                shadeJamDuration = cfg.droneShadeJamDurationSec;
            }

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ConfigureCone(spotlightRange, spotlightAngle);
            }
        }

        /// <summary>
        /// Engages drone flight feed for the given operator.
        /// Activates the drone at its current persistent map position (like real-life drone).
        /// </summary>
        public void EngageFlight(PlayerController pilot, Vector2? initialLaunchPos = null)
        {
            if (pilot == null) return;
            if (CurrentBattery <= 0.5f)
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    "PIN DRONE CẠN KIỆT — CẦN SẠC TẠI TRẠM",
                    "DRONE BATTERY DEPLETED — RECHARGE AT DOCK"));
                if (TryGetComponent(out DroneView lowBatView)) lowBatView.PlayAccessDeniedSFX();
                return;
            }
            if (IsJammed)
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    $"DRONE ĐANG BỊ PHÁ NHIỄU ({Mathf.CeilToInt(JamRemaining)}s)",
                    $"DRONE SIGNAL JAMMED ({Mathf.CeilToInt(JamRemaining)}s)"));
                if (TryGetComponent(out DroneView jammedView)) jammedView.PlayAccessDeniedSFX();
                return;
            }
            if (IsNetworkSessionActive && IsSpawned && netOperatorClientId.Value != ulong.MaxValue && netOperatorClientId.Value != pilot.OwnerClientId)
            {
                return;
            }

            currentOperator = pilot;
            pilotAnchorPosition = pilot.transform.position;
            IgnoreAllPlayerCollisions();

            // Retain the drone's current physical position on the map
            Vector2 activePos = (Vector2)transform.position;
            if (activePos == Vector2.zero && initialLaunchPos.HasValue)
            {
                activePos = initialLaunchPos.Value;
                transform.position = activePos;
            }

            if (rb != null)
            {
                rb.position = activePos;
                rb.linearVelocity = Vector2.zero;
                rb.constraints = RigidbodyConstraints2D.FreezeRotation; // Unlock position for flight
            }

            isFlightActive = true;
            isReturningToDock = false;
            SetRthDoorPassThrough(false);
            rthPathWaypoints.Clear();
            currentVelocity = Vector2.zero;

            // Lock the pilot's physical body in place (vulnerable at the terminal)
            currentOperator.SetControlEnabled(false);

            // Subscribe to pilot damage & downed events for emergency disengage (avoid duplicate bindings)
            if (currentOperator.TryGetComponent(out operatorHealth))
            {
                previousOperatorHealth = operatorHealth.CurrentHealth;
                operatorHealth.OnLifeStateChanged -= HandleOperatorLifeStateChanged;
                operatorHealth.OnHealthChanged -= HandleOperatorHealthChanged;
                operatorHealth.OnLifeStateChanged += HandleOperatorLifeStateChanged;
                operatorHealth.OnHealthChanged += HandleOperatorHealthChanged;
            }

            // Bind Camera to the Drone (Local pilot only)
            bool isLocalPilot = !IsNetworkSessionActive || pilot.IsOwner;
            if (isLocalPilot)
            {
                UnityEngine.Camera mainCam = UnityEngine.Camera.main;
                if (mainCam != null && mainCam.TryGetComponent(out CameraFollow cameraFollow))
                {
                    cameraFollow.SetTarget(transform);
                }
            }

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetEnabled(true);
            }

            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    netIsReturningToDock.Value = false;
                    netIsActive.Value = true;
                    netOperatorClientId.Value = pilot.IsSpawned ? pilot.OwnerClientId : 0UL;
                    netPosition.Value = activePos;
                }
                else
                {
                    RequestEngageFlightRpc();
                }
            }

            OnFlightStateChanged?.Invoke(true);
            Debug.Log($"<color=#00FFCC>[DroneController]</color> Operator {pilot.name} engaged recon drone flight at persistent position {activePos}.");
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestEngageFlightRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                SendEngageFlightRejected(sender, "match_inactive");
                return;
            }
            if (netBattery.Value <= 0.5f)
            {
                SendEngageFlightRejected(sender, "battery_depleted");
                return;
            }
            if (IsJammed)
            {
                SendEngageFlightRejected(sender, "jammed");
                return;
            }
            if (netOperatorClientId.Value != ulong.MaxValue && netOperatorClientId.Value != sender)
            {
                SendEngageFlightRejected(sender, "terminal_busy");
                return;
            }

            PlayerController pilot = FindPlayerByClientId(sender);
            if (pilot == null || pilot.IsMonster)
            {
                SendEngageFlightRejected(sender, "invalid_pilot");
                return;
            }
            if (pilot.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                SendEngageFlightRejected(sender, "incapacitated");
                return;
            }
            if (pilot.TryGetComponent(out PlayerRole role) && !RoleAbilityValidator.CanUseDroneAbility(role.Role, allowSoloAllRoles: true))
            {
                SendEngageFlightRejected(sender, "access_denied");
                return;
            }

            DroneStation station = FindAnyObjectByType<DroneStation>();
            if (station != null && !station.CanInteract(pilot))
            {
                SendEngageFlightRejected(sender, "too_far");
                return;
            }

            Vector2 authPos = rb != null ? rb.position : (Vector2)transform.position;
            isFlightActive = true;
            isReturningToDock = false;
            SetRthDoorPassThrough(false);
            rthPathWaypoints.Clear();
            netIsReturningToDock.Value = false;
            netIsActive.Value = true;
            netOperatorClientId.Value = sender;
            currentOperator = pilot;
            pilotAnchorPosition = pilot.transform.position;

            if (operatorHealth != null)
            {
                operatorHealth.OnLifeStateChanged -= HandleOperatorLifeStateChanged;
                operatorHealth.OnHealthChanged -= HandleOperatorHealthChanged;
            }
            if (pilot.TryGetComponent(out operatorHealth))
            {
                previousOperatorHealth = operatorHealth.CurrentHealth;
                operatorHealth.OnLifeStateChanged += HandleOperatorLifeStateChanged;
                operatorHealth.OnHealthChanged += HandleOperatorHealthChanged;
            }

            netPosition.Value = authPos;
            transform.position = authPos;
            if (rb != null)
            {
                rb.position = authPos;
                rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            }
            if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(true);
        }

        private void SendEngageFlightRejected(ulong clientId, string reason)
        {
            var rpcParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            };
            RejectEngageFlightClientRpc(reason, rpcParams);
        }

        [ClientRpc]
        private void RejectEngageFlightClientRpc(string reason, ClientRpcParams rpcParams = default)
        {
            if (currentOperator != null && currentOperator.IsOwner)
            {
                ReleaseOperatorControl();
                OnFlightStateChanged?.Invoke(false);
                if (!string.IsNullOrEmpty(reason))
                {
                    HUDManager.ShowToast(LocalizeEngageRejection(reason), new Color(1f, 0.35f, 0.25f, 1f), 2.5f);
                }
            }
        }

        private static string LocalizeEngageRejection(string reason)
        {
            return reason switch
            {
                "match_inactive" => GameLocalization.Text("Trận đấu chưa bắt đầu.", "Match is not active."),
                "battery_depleted" => GameLocalization.Text("Pin Drone đã cạn.", "Drone battery depleted."),
                "jammed" => GameLocalization.Text("Tín hiệu Drone đang bị phá nhiễu.", "Drone signal jammed."),
                "terminal_busy" => GameLocalization.Text("Thiết bị đang có người điều khiển.", "Drone terminal is occupied."),
                "invalid_pilot" => GameLocalization.Text("Không thể điều khiển Drone lúc này.", "Cannot pilot Drone right now."),
                "incapacitated" => GameLocalization.Text("Không thể lái Drone khi đang gục ngã.", "Cannot pilot Drone while incapacitated."),
                "access_denied" => GameLocalization.Text("Chỉ Điều Khiển Drone mới có quyền truy cập.", "Access denied: Drone Operator required."),
                "too_far" => GameLocalization.Text("Bạn đứng quá xa trạm điều khiển Drone.", "Too far from Drone Terminal."),
                _ => reason
            };
        }

        /// <summary>
        /// Disengages operator control and handles parking or docking the drone.
        /// </summary>
        public void DisengageFlight(string reason = "Operator Disengaged")
        {
            if (!isFlightActive && !isReturningToDock && !netIsActive.Value) return;

            ReleaseOperatorControl();
            if (isReturningToDock)
            {
                FinishDocking();
            }
            else
            {
                ExitFlightAndReturnToDock(reason);
            }
        }

        /// <summary>
        /// Immediately releases operator control (frees player & restores camera)
        /// while commanding the drone to autonomously navigate back to the docking station.
        /// </summary>
        public void ExitFlightAndReturnToDock(string reason = "Operator Disengaged")
        {
            ReleaseOperatorControl();
            if (IsNetworkSessionActive && !IsServer)
            {
                RequestStartAutoReturnRpc(transform.position);
            }
            else
            {
                StartAutoReturnFlight();
            }
            Debug.Log($"<color=#00FFCC>[DroneController]</color> {reason} -> Operator control released, Recon Drone autonomously returning to dock.");
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestStartAutoReturnRpc(Vector2 currentPos, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (netOperatorClientId.Value != sender) return;
            if (float.IsNaN(currentPos.x) || float.IsNaN(currentPos.y) || float.IsInfinity(currentPos.x) || float.IsInfinity(currentPos.y))
            {
                currentPos = transform.position;
            }
            netOperatorClientId.Value = ulong.MaxValue;
            currentOperator = null;
            transform.position = currentPos;
            if (rb != null) rb.position = currentPos;
            StartAutoReturnFlight();
        }

        private void ReleaseOperatorControl()
        {
            isFlightActive = false;

            // Close CRT HUD Overlay immediately
            if (DroneHUDOverlay.Instance != null && DroneHUDOverlay.Instance.IsOpen)
            {
                DroneHUDOverlay.Instance.Close();
            }

            // Unsubscribe from operator health events
            if (operatorHealth != null)
            {
                operatorHealth.OnLifeStateChanged -= HandleOperatorLifeStateChanged;
                operatorHealth.OnHealthChanged -= HandleOperatorHealthChanged;
                operatorHealth = null;
            }
            previousOperatorHealth = -1f;

            // Restore pilot body movement and Camera
            if (currentOperator != null)
            {
                bool isLocalPilot = !IsNetworkSessionActive || currentOperator.IsOwner;
                if (isLocalPilot)
                {
                    currentOperator.transform.position = pilotAnchorPosition;
                    if (currentOperator.TryGetComponent(out Rigidbody2D pilotRb))
                    {
                        pilotRb.position = pilotAnchorPosition;
                        pilotRb.linearVelocity = Vector2.zero;
                    }
                    if (GameManager.Instance == null || GameManager.Instance.IsPlaying)
                    {
                        currentOperator.SetControlEnabled(true);
                    }

                    UnityEngine.Camera mainCam = cachedMainCam != null ? cachedMainCam : (cachedMainCam = UnityEngine.Camera.main);
                    if (mainCam != null)
                    {
                        if (cachedCameraFollow == null)
                        {
                            mainCam.TryGetComponent(out cachedCameraFollow);
                        }
                        if (cachedCameraFollow != null)
                        {
                            cachedCameraFollow.SetTarget(currentOperator.transform);
                            cachedCameraFollow.SetLookaheadOffset(Vector2.zero, 0.25f);
                        }
                    }
                }
            }

            currentOperator = null;
        }

        public void FinishDocking()
        {
            isReturningToDock = false;
            isFlightActive = false;
            SetRthDoorPassThrough(false);
            rthPathWaypoints.Clear();
            rthWaypointIndex = 0;
            currentVelocity = Vector2.zero;

            if (rb != null)
            {
                rb.position = dockAnchorPosition;
                rb.linearVelocity = Vector2.zero;
                rb.constraints = RigidbodyConstraints2D.FreezeAll;
            }
            transform.position = dockAnchorPosition;

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetEnabled(false);
            }

            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    netIsReturningToDock.Value = false;
                    netIsActive.Value = false;
                    netOperatorClientId.Value = ulong.MaxValue;
                    netPosition.Value = dockAnchorPosition;
                }
                else
                {
                    RequestDisengageFlightRpc(dockAnchorPosition);
                }
            }

            OnFlightStateChanged?.Invoke(false);
            OnAutoReturnStateChanged?.Invoke(false);
            Debug.Log("<color=#00FFCC>[DroneController]</color> Recon Drone safely docked and locked on station cradle. Charging initiated.");
        }

        /// <summary>
        /// Immediately returns the drone to dock, closes flight HUD/controls, and optionally resets battery for a fresh match.
        /// </summary>
        public void ResetForMatch()
        {
            ApplyDynamicBalanceConfig();
            ForceDockImmediate(resetBattery: true);
        }

        public void ForceDockImmediate(bool resetBattery = false)
        {
            ReleaseOperatorControl();
            isReturningToDock = false;
            isFlightActive = false;
            moveInput = Vector2.zero;
            if (resetBattery)
            {
                currentBattery = maxBattery;
                flashBurstTimer = 0f;
                recordedUvAssistThisBurst = false;
                flashCooldownTimer = 0f;
                doorOverrideCooldownTimer = 0f;
                jamTimer = 0f;
                RefreshSpotlightConeForFlash(false);
                OnBatteryChanged?.Invoke(currentBattery);
                if (IsNetworkSessionActive && IsServer && IsSpawned)
                {
                    netBattery.Value = maxBattery;
                    netFlashBurstRemaining.Value = 0f;
                    netFlashCooldownRemaining.Value = 0f;
                    netJamRemaining.Value = 0f;
                }
            }
            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                netIsReturningToDock.Value = false;
                netIsActive.Value = false;
                netOperatorClientId.Value = ulong.MaxValue;
                netPosition.Value = dockAnchorPosition;
            }
            if (!IsNetworkSessionActive || IsServer)
            {
                FinishDocking();
            }
            else
            {
                isFlightActive = false;
                isReturningToDock = false;
                SetRthDoorPassThrough(false);
                rthPathWaypoints.Clear();
                currentVelocity = Vector2.zero;
                if (rb != null)
                {
                    rb.position = dockAnchorPosition;
                    rb.linearVelocity = Vector2.zero;
                    rb.constraints = RigidbodyConstraints2D.FreezeAll;
                }
                transform.position = dockAnchorPosition;
                OnFlightStateChanged?.Invoke(false);
                OnAutoReturnStateChanged?.Invoke(false);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestDisengageFlightRpc(Vector2 landedPos, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (netOperatorClientId.Value != sender) return;
            isFlightActive = false;
            isReturningToDock = false;
            netIsReturningToDock.Value = false;
            netIsActive.Value = false;
            netOperatorClientId.Value = ulong.MaxValue;
            currentOperator = null;
            netPosition.Value = dockAnchorPosition;
            if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(false);
        }

        private void HandleOperatorLifeStateChanged(PlayerLifeState newState)
        {
            if (newState == PlayerLifeState.Downed || newState == PlayerLifeState.Dead)
            {
                ExitFlightAndReturnToDock("PILOT INCAPACITATED!");
            }
        }

        private void HandleOperatorHealthChanged(float current, float max)
        {
            if (previousOperatorHealth > 0f && current < previousOperatorHealth - 0.05f)
            {
                // Operator actually took new damage while at the console!
                ExitFlightAndReturnToDock("WARNING: OPERATOR BODY UNDER ATTACK!");
            }
            previousOperatorHealth = current;
        }

        private void Update()
        {
            if ((isFlightActive || isReturningToDock) && GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                ForceDockImmediate(resetBattery: false);
                return;
            }

            TickTacticalTimers(Time.deltaTime);

            if (isFlightActive && currentOperator != null)
            {
                bool isLocallyControlled = !IsNetworkSessionActive || currentOperator.IsOwner;
                if (isLocallyControlled)
                {
                    ReadFlightInput();
                    UpdateSpotlightAim();
                    UpdateCameraLookahead();
                    HandleFlightHotkeys();
                    UpdateBatteryDrain(Time.deltaTime);
                    UpdateRadarSweep(Time.deltaTime);
                    SyncNetworkState();
                }
            }
            else if (isReturningToDock && (!IsNetworkSessionActive || IsServer))
            {
                // Autonomous return cruise: minimal battery consumption, synced to network
                UpdateBatteryDrain(Time.deltaTime * 0.4f);
                SyncNetworkState();
            }
            else if (!IsFlightActive && (!IsNetworkSessionActive || IsServer))
            {
                // Recharging at dock (Server-authoritative or offline)
                float prevBattery = currentBattery;
                UpdateBatteryRecharge(Time.deltaTime);
                if (IsNetworkSessionActive && IsServer && IsSpawned && Mathf.Abs(currentBattery - prevBattery) > 0.001f)
                {
                    networkSyncTimer += Time.deltaTime;
                    if (networkSyncTimer >= NETWORK_SYNC_INTERVAL * 4f || currentBattery >= maxBattery)
                    {
                        networkSyncTimer = 0f;
                        netBattery.Value = currentBattery;
                    }
                }
            }
        }

        private void FixedUpdate()
        {
            if (IsLocalDriver)
            {
                currentOperator.transform.position = pilotAnchorPosition;
                if (currentOperatorRb == null && currentOperator != null)
                {
                    currentOperator.TryGetComponent(out currentOperatorRb);
                }
                if (currentOperatorRb != null)
                {
                    currentOperatorRb.position = pilotAnchorPosition;
                    currentOperatorRb.linearVelocity = Vector2.zero;
                }
            }

            if (isReturningToDock && (!IsNetworkSessionActive || IsServer))
            {
                ExecuteAutoReturnFlightPhysics();
            }
            else if (isFlightActive)
            {
                bool isLocallyControlled = currentOperator != null && (!IsNetworkSessionActive || currentOperator.IsOwner);
                if (isLocallyControlled)
                {
                    ApplyFlightPhysics(moveInput);
                }
            }
        }

        private void SetRthDoorPassThrough(bool enable)
        {
            if (circleCollider == null) circleCollider = GetComponent<CircleCollider2D>();
            for (int i = 0; i < rthIgnoredDoorColliders.Count; i++)
            {
                Collider2D prev = rthIgnoredDoorColliders[i];
                if (prev != null && circleCollider != null)
                {
                    Physics2D.IgnoreCollision(circleCollider, prev, false);
                }
            }
            rthIgnoredDoorColliders.Clear();

            if (!enable || circleCollider == null) return;

            foreach (var kvp in DoorController.AllDoors)
            {
                DoorController door = kvp.Value;
                if (door == null) continue;
                Collider2D[] cols = door.GetComponentsInChildren<Collider2D>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D col = cols[i];
                    if (col == null) continue;
                    Physics2D.IgnoreCollision(circleCollider, col, true);
                    rthIgnoredDoorColliders.Add(col);
                }
            }
        }

        /// <summary>
        /// Engages autonomous return-to-base flight, computing a 2D A* corridor path back to dock.
        /// </summary>
        public void StartAutoReturnFlight()
        {
            Vector2 currentPos = rb != null ? rb.position : (Vector2)transform.position;
            if (Vector2.Distance(currentPos, dockAnchorPosition) <= 0.45f)
            {
                FinishDocking();
                return;
            }

            isReturningToDock = true;
            isFlightActive = false;
            SetRthDoorPassThrough(true);
            BuildRthAStarPath(currentPos, dockAnchorPosition);

            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                netIsActive.Value = false;
                netIsReturningToDock.Value = true;
                netOperatorClientId.Value = ulong.MaxValue;
            }

            rthBestDistToWp = float.MaxValue;
            rthNoProgressTimer = 0f;
            rthTotalElapsed = 0f;
            rthRecomputeCount = 0;
            nextRthShortcutCheckTime = 0f;

            if (rb != null)
            {
                rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            }

            OnFlightStateChanged?.Invoke(true);
            OnAutoReturnStateChanged?.Invoke(true);

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetEnabled(true);
            }

            Debug.Log($"<color=#00FFCC>[DroneController]</color> Autonomous A* Return-to-Home engaged ({rthPathWaypoints.Count} waypoints).");
        }

        private bool IsRthObstacleCollider(Collider2D col)
        {
            if (col == null || col.isTrigger || col.gameObject == gameObject) return false;
            if (col.GetComponentInParent<PlayerController>() != null) return false;
            if (col.GetComponentInParent<DroneDockStation>() != null) return false;
            if (col.GetComponentInParent<DoorController>() != null) return false;
            return true;
        }

        private bool IsRthCellWalkable(Vector2 worldPos)
        {
            int hitCount = Physics2D.OverlapCircle(worldPos, RTH_CLEARANCE_RADIUS, flashConeObstacleFilter, rthObstacleBuffer);
            for (int i = 0; i < hitCount; i++)
            {
                if (IsRthObstacleCollider(rthObstacleBuffer[i])) return false;
            }
            return true;
        }

        private bool IsRthSegmentClear(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            float dist = delta.magnitude;
            if (dist <= 0.05f) return true;
            int hitCount = Physics2D.CircleCast(from, RTH_CLEARANCE_RADIUS, delta / dist, flashConeObstacleFilter, rthRayBuffer, dist);
            for (int i = 0; i < hitCount; i++)
            {
                if (IsRthObstacleCollider(rthRayBuffer[i].collider)) return false;
            }
            return true;
        }

        private static Vector2 CellToWorld(int gx, int gy)
        {
            return new Vector2(
                RTH_GRID_MIN_X + (gx + 0.5f) * RTH_GRID_CELL,
                RTH_GRID_MIN_Y + (gy + 0.5f) * RTH_GRID_CELL);
        }

        private static void WorldToCell(Vector2 pos, out int gx, out int gy)
        {
            gx = Mathf.Clamp(Mathf.FloorToInt((pos.x - RTH_GRID_MIN_X) / RTH_GRID_CELL), 0, RTH_GRID_COLS - 1);
            gy = Mathf.Clamp(Mathf.FloorToInt((pos.y - RTH_GRID_MIN_Y) / RTH_GRID_CELL), 0, RTH_GRID_ROWS - 1);
        }

        private void FindNearestWalkableCell(ref int gx, ref int gy, bool[] walkableGrid)
        {
            if (walkableGrid[gy * RTH_GRID_COLS + gx]) return;
            for (int radius = 1; radius <= 5; radius++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int nx = gx + dx;
                        int ny = gy + dy;
                        if (nx < 0 || nx >= RTH_GRID_COLS || ny < 0 || ny >= RTH_GRID_ROWS) continue;
                        if (walkableGrid[ny * RTH_GRID_COLS + nx])
                        {
                            gx = nx;
                            gy = ny;
                            return;
                        }
                    }
                }
            }
        }

        private void BuildRthAStarPath(Vector2 start, Vector2 goal)
        {
            rthPathWaypoints.Clear();
            rthWaypointIndex = 0;
            rthBestDistToWp = float.MaxValue;

            if (IsRthSegmentClear(start, goal))
            {
                rthPathWaypoints.Add(goal);
                return;
            }

            int totalCells = RTH_GRID_COLS * RTH_GRID_ROWS;
            string activeSceneKey = $"{gameObject.scene.path}|{gameObject.scene.name}";
            if (cachedRthWalkable == null || cachedRthWalkable.Length != totalCells || !string.Equals(cachedRthSceneKey, activeSceneKey, System.StringComparison.Ordinal))
            {
                bool[] baked = new bool[totalCells];
                for (int gy = 0; gy < RTH_GRID_ROWS; gy++)
                {
                    for (int gx = 0; gx < RTH_GRID_COLS; gx++)
                    {
                        baked[gy * RTH_GRID_COLS + gx] = IsRthCellWalkable(CellToWorld(gx, gy));
                    }
                }
                cachedRthWalkable = baked;
                cachedRthSceneKey = activeSceneKey;
            }
            bool[] walkable = cachedRthWalkable;

            WorldToCell(start, out int sx, out int sy);
            WorldToCell(goal, out int tx, out int ty);
            FindNearestWalkableCell(ref sx, ref sy, walkable);
            FindNearestWalkableCell(ref tx, ref ty, walkable);

            int startIdx = sy * RTH_GRID_COLS + sx;
            int goalIdx = ty * RTH_GRID_COLS + tx;

            float[] gScore = new float[totalCells];
            int[] parent = new int[totalCells];
            bool[] closed = new bool[totalCells];
            for (int i = 0; i < totalCells; i++)
            {
                gScore[i] = float.MaxValue;
                parent[i] = -1;
            }

            gScore[startIdx] = 0f;
            var heap = new List<(int idx, float f)>(256) { (startIdx, Vector2.Distance(start, goal)) };

            int[] dxs = { 1, -1, 0, 0, 1, 1, -1, -1 };
            int[] dys = { 0, 0, 1, -1, 1, -1, 1, -1 };
            bool found = false;

            while (heap.Count > 0)
            {
                // Pop lowest f from min-heap
                int curIdx = heap[0].idx;
                int last = heap.Count - 1;
                heap[0] = heap[last];
                heap.RemoveAt(last);
                if (heap.Count > 0)
                {
                    int p = 0;
                    while (true)
                    {
                        int l = 2 * p + 1;
                        if (l >= heap.Count) break;
                        int r = l + 1;
                        int minC = (r < heap.Count && heap[r].f < heap[l].f) ? r : l;
                        if (heap[p].f <= heap[minC].f) break;
                        (heap[p], heap[minC]) = (heap[minC], heap[p]);
                        p = minC;
                    }
                }

                if (closed[curIdx]) continue;
                closed[curIdx] = true;

                if (curIdx == goalIdx)
                {
                    found = true;
                    break;
                }

                int cx = curIdx % RTH_GRID_COLS;
                int cy = curIdx / RTH_GRID_COLS;
                float curG = gScore[curIdx];

                for (int dir = 0; dir < 8; dir++)
                {
                    int nx = cx + dxs[dir];
                    int ny = cy + dys[dir];
                    if (nx < 0 || nx >= RTH_GRID_COLS || ny < 0 || ny >= RTH_GRID_ROWS) continue;
                    int nIdx = ny * RTH_GRID_COLS + nx;
                    if (closed[nIdx] || !walkable[nIdx]) continue;

                    // Prevent corner cutting on diagonal steps
                    if (dxs[dir] != 0 && dys[dir] != 0)
                    {
                        if (!walkable[cy * RTH_GRID_COLS + nx] || !walkable[ny * RTH_GRID_COLS + cx])
                        {
                            continue;
                        }
                    }

                    float stepCost = (dir < 4) ? RTH_GRID_CELL : (RTH_GRID_CELL * 1.4142f);
                    float nextG = curG + stepCost;
                    if (nextG < gScore[nIdx])
                    {
                        gScore[nIdx] = nextG;
                        parent[nIdx] = curIdx;
                        float h = Mathf.Sqrt((tx - nx) * (tx - nx) + (ty - ny) * (ty - ny)) * RTH_GRID_CELL;
                        heap.Add((nIdx, nextG + h));
                        int c = heap.Count - 1;
                        while (c > 0)
                        {
                            int up = (c - 1) >> 1;
                            if (heap[up].f <= heap[c].f) break;
                            (heap[up], heap[c]) = (heap[c], heap[up]);
                            c = up;
                        }
                    }
                }
            }

            if (!found)
            {
                rthPathWaypoints.Add(goal);
                return;
            }

            var rawPts = new List<Vector2>();
            int trace = goalIdx;
            while (trace != -1 && trace != startIdx)
            {
                rawPts.Add(CellToWorld(trace % RTH_GRID_COLS, trace / RTH_GRID_COLS));
                trace = parent[trace];
            }
            rawPts.Reverse();
            rawPts.Add(goal);

            // Line-of-Sight string-pulling so the drone flies straight down corridors
            Vector2 anchor = start;
            int cursor = 0;
            while (cursor < rawPts.Count)
            {
                int furthest = cursor;
                for (int probe = rawPts.Count - 1; probe > cursor; probe--)
                {
                    if (IsRthSegmentClear(anchor, rawPts[probe]))
                    {
                        furthest = probe;
                        break;
                    }
                }
                anchor = rawPts[furthest];
                rthPathWaypoints.Add(anchor);
                cursor = furthest + 1;
            }
        }

        private void ExecuteAutoReturnFlightPhysics()
        {
            Vector2 currentPos = rb != null ? rb.position : (Vector2)transform.position;
            rthTotalElapsed += Time.fixedDeltaTime;

            // 1. Magnetic cradle capture
            float distToDock = Vector2.Distance(currentPos, dockAnchorPosition);
            if (distToDock <= 0.45f)
            {
                Vector2 snapPos = Vector2.MoveTowards(currentPos, dockAnchorPosition, RTH_CRUISE_SPEED * Time.fixedDeltaTime);
                if (rb != null)
                {
                    rb.position = snapPos;
                    rb.linearVelocity = Vector2.zero;
                }
                transform.position = snapPos;
                currentVelocity = Vector2.zero;

                if (distToDock <= 0.08f)
                {
                    FinishDocking();
                }
                return;
            }

            if (rthPathWaypoints.Count == 0)
            {
                BuildRthAStarPath(currentPos, dockAnchorPosition);
            }

            // 2. Throttled direct-to-dock Line-of-Sight shortcut
            if (Time.fixedTime >= nextRthShortcutCheckTime)
            {
                nextRthShortcutCheckTime = Time.fixedTime + 0.25f;
                if (IsRthSegmentClear(currentPos, dockAnchorPosition))
                {
                    rthPathWaypoints.Clear();
                    rthPathWaypoints.Add(dockAnchorPosition);
                    rthWaypointIndex = 0;
                    rthBestDistToWp = float.MaxValue;
                }
            }

            // 3. Advance through waypoints cleanly
            while (rthWaypointIndex < rthPathWaypoints.Count - 1 &&
                   Vector2.Distance(currentPos, rthPathWaypoints[rthWaypointIndex]) <= 0.35f)
            {
                rthWaypointIndex++;
                rthBestDistToWp = float.MaxValue;
                rthNoProgressTimer = 0f;
            }

            Vector2 targetNavPos = rthWaypointIndex < rthPathWaypoints.Count
                ? rthPathWaypoints[rthWaypointIndex]
                : dockAnchorPosition;
            float distToWp = Vector2.Distance(currentPos, targetNavPos);

            // 4. Net-progress watchdog (recompute A* if wedged, failsafe dock after hard limit)
            if (distToWp < rthBestDistToWp - 0.10f)
            {
                rthBestDistToWp = distToWp;
                rthNoProgressTimer = 0f;
            }
            else
            {
                rthNoProgressTimer += Time.fixedDeltaTime;
                if (rthNoProgressTimer >= 1.4f && rthRecomputeCount < 2)
                {
                    rthRecomputeCount++;
                    rthNoProgressTimer = 0f;
                    BuildRthAStarPath(currentPos, dockAnchorPosition);
                }
                else if (rthNoProgressTimer >= 3.2f || rthTotalElapsed >= 22.0f)
                {
                    FinishDocking();
                    return;
                }
            }

            if (rthTotalElapsed >= 22.0f)
            {
                FinishDocking();
                return;
            }

            // 5. Crisp straight steering along planned waypoint without random deflection jitter
            Vector2 moveDir = (targetNavPos - currentPos).normalized;
            Vector2 targetVelocity = moveDir * RTH_CRUISE_SPEED;
            currentVelocity = Vector2.MoveTowards(currentVelocity, targetVelocity, 24f * Time.fixedDeltaTime);
            if (rb != null)
            {
                rb.linearVelocity = currentVelocity;
            }

            if (moveDir.sqrMagnitude > 0.01f)
            {
                aimAngleDegrees = Mathf.Atan2(moveDir.y, moveDir.x) * Mathf.Rad2Deg;
                UpdateSpotlightRotation(aimAngleDegrees);
                OnAimChanged?.Invoke(aimAngleDegrees);
                if (gameplayLightSource != null)
                {
                    gameplayLightSource.ServerSetAimAngle(aimAngleDegrees);
                }
            }
        }

        private void ReadFlightInput()
        {
            if (SurvivorChatUI.IsTyping)
            {
                moveInput = Vector2.zero;
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            float x = 0f;
            float y = 0f;

            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) y += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) y -= 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) x -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) x += 1f;

            moveInput = Vector2.ClampMagnitude(new Vector2(x, y), 1f);
        }

        private void ApplyFlightPhysics(Vector2 direction)
        {
            Vector2 targetVelocity = direction * flightSpeed;
            float rate = direction.sqrMagnitude > 0.0001f ? acceleration : deceleration;
            currentVelocity = Vector2.MoveTowards(currentVelocity, targetVelocity, rate * Time.fixedDeltaTime);

            if (rb != null)
            {
                rb.linearVelocity = currentVelocity;
            }
        }

        private const float GIMBAL_TURN_SPEED = 480f; // degrees per second
        private float lastBumpSoundTime = 0f;

        private void UpdateSpotlightAim()
        {
            Mouse mouse = Mouse.current;
            UnityEngine.Camera cam = cachedMainCam != null ? cachedMainCam : (cachedMainCam = UnityEngine.Camera.main);
            float targetAngle = aimAngleDegrees;

            if (mouse != null && cam != null)
            {
                Vector2 mouseScreen = mouse.position.ReadValue();
                float camDistance = Mathf.Abs(cam.transform.position.z - transform.position.z);
                Vector3 mouseWorld = cam.ScreenToWorldPoint(new Vector3(mouseScreen.x, mouseScreen.y, camDistance));
                mouseWorld.z = 0f;

                Vector2 dir = (Vector2)mouseWorld - (Vector2)transform.position;
                if (dir.sqrMagnitude > 0.09f) // 0.3m minimum deadzone to prevent erratic spinning
                {
                    targetAngle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
                }
            }
            else if (moveInput.sqrMagnitude > 0.01f)
            {
                targetAngle = Mathf.Atan2(moveInput.y, moveInput.x) * Mathf.Rad2Deg;
            }

            // Smooth motorized gimbal rotation
            aimAngleDegrees = Mathf.MoveTowardsAngle(aimAngleDegrees, targetAngle, GIMBAL_TURN_SPEED * Time.deltaTime);

            UpdateSpotlightRotation(aimAngleDegrees);
            OnAimChanged?.Invoke(aimAngleDegrees);

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ServerSetAimAngle(aimAngleDegrees);
            }
        }

        private void UpdateCameraLookahead()
        {
            UnityEngine.Camera mainCam = cachedMainCam != null ? cachedMainCam : (cachedMainCam = UnityEngine.Camera.main);
            if (mainCam != null)
            {
                if (cachedCameraFollow == null)
                {
                    mainCam.TryGetComponent(out cachedCameraFollow);
                }
                if (cachedCameraFollow != null)
                {
                    CameraFollow camFollow = cachedCameraFollow;
                    Vector2 aimDir = new Vector2(Mathf.Cos(aimAngleDegrees * Mathf.Deg2Rad), Mathf.Sin(aimAngleDegrees * Mathf.Deg2Rad));
                    Vector2 lookahead = (aimDir * 1.6f) + (currentVelocity * 0.35f);
                    camFollow.SetLookaheadOffset(lookahead, 0.30f);
                }
            }
        }

        private void UpdateSpotlightRotation(float angle)
        {
            if (spotlightPivot != null)
            {
                // URP 2D Point/Spot Light faces +Y at 0 deg rotation, while math aim angle 0 deg is +X
                spotlightPivot.rotation = Quaternion.Euler(0f, 0f, angle - 90f);
            }
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            if (Time.time - lastBumpSoundTime > 0.18f)
            {
                lastBumpSoundTime = Time.time;
                if (TryGetComponent(out DroneView view))
                {
                    view.PlayCollisionBumpSFX();
                }
            }
        }

        private void HandleFlightHotkeys()
        {
            if (SurvivorChatUI.IsTyping || PauseMenuUI.IsPaused || HUDManager.IsAnyGameplayModalOpen || RoomLobbyUI.IsLobbyVisible)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            // [ESC] or [Space] immediately exits operator control and commands drone to fly back to dock
            if (keyboard.escapeKey.wasPressedThisFrame || keyboard.spaceKey.wasPressedThisFrame)
            {
                ExitFlightAndReturnToDock("Operator Pressed ESC - Returning to Dock");
                return;
            }

            // [Q] or Left Mouse Button: UV / Flash Burst
            Mouse mouse = Mouse.current;
            if (keyboard.qKey.wasPressedThisFrame || (mouse != null && mouse.leftButton.wasPressedThisFrame))
            {
                TryTriggerUVFlashBurst();
            }

            // [E]: Remote Door Override (manual doors only, excludes Node B locked doors)
            if (keyboard.eKey.wasPressedThisFrame)
            {
                TryTriggerRemoteDoorOverride();
            }
        }

        private void UpdateBatteryDrain(float dt)
        {
            if (currentBattery <= 0f) return; // Prevent repeated triggers while on autopilot

            currentBattery = Mathf.Max(0f, currentBattery - (batteryDrainRate * dt));
            OnBatteryChanged?.Invoke(currentBattery);

            if (currentBattery <= 0f && !isReturningToDock)
            {
                ExitFlightAndReturnToDock("BATTERY DEPLETED // AUTO-RECALL TRIGGERED");
            }
        }

        private void UpdateBatteryRecharge(float dt)
        {
            // Physical restriction: Drone must be physically rested on or beside the dock cradle in Airlock
            if (!IsAtDockStation) return;

            if (currentBattery < maxBattery)
            {
                currentBattery = Mathf.Min(maxBattery, currentBattery + (batteryRechargeRate * dt));
                OnBatteryChanged?.Invoke(currentBattery);
            }
        }

        private void UpdateRadarSweep(float dt)
        {
            radarTimer += dt;
            if (radarTimer < radarPingInterval) return;
            radarTimer = 0f;

            ExecuteRadarSweep();
        }

        public void ExecuteRadarSweep()
        {
            detectedEntities.Clear();
            Vector2 dronePos = transform.position;

            // 1. Check all registered player health entries
            var activePlayers = PlayerHealth.ActivePlayers;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth pHealth = activePlayers[i];
                if (pHealth == null || !pHealth.IsAlive) continue;

                if (pHealth.TryGetComponent(out PlayerController pCtrl))
                {
                    if (pCtrl == currentOperator) continue; // Don't ping self as remote target

                    Vector2 targetPos = pCtrl.transform.position;
                    float dist = Vector2.Distance(dronePos, targetPos);
                    if (dist <= radarRadius)
                    {
                        bool isHunter = pCtrl.IsMonster || pCtrl.SlotIndex == 3;
                        string allyTag = pCtrl.TryGetComponent(out PlayerRole allyRole)
                            ? GameLocalization.LocalizeRole(allyRole.Role)
                            : $"P{Mathf.Max(0, pCtrl.SlotIndex) + 1}";
                        detectedEntities.Add(new RadarPingData
                        {
                            WorldPosition = targetPos,
                            RelativeOffset = targetPos - dronePos,
                            Distance = dist,
                            IsHostile = isHunter,
                            EntityName = isHunter
                                ? TheLastSignal.Core.GameLocalization.Text("THE SHADE [MỐI ĐE DỌA]", "THE SHADE [THREAT]")
                                : TheLastSignal.Core.GameLocalization.Text($"PHI HÀNH ĐOÀN ({allyTag})", $"CREW ({allyTag})")
                        });
                    }
                }
            }

            // 1.5 Check active Solo AI Shades
            var aiShades = ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                ShadeAIController ai = aiShades[i];
                if (ai == null || !ai.gameObject.activeInHierarchy) continue;

                Vector2 targetPos = ai.transform.position;
                float dist = Vector2.Distance(dronePos, targetPos);
                if (dist <= radarRadius)
                {
                    detectedEntities.Add(new RadarPingData
                    {
                        WorldPosition = targetPos,
                        RelativeOffset = targetPos - dronePos,
                        Distance = dist,
                        IsHostile = true,
                        EntityName = TheLastSignal.Core.GameLocalization.Text("THE SHADE [MỐI ĐE DỌA]", "THE SHADE [THREAT]")
                    });
                }
            }

            // 2. Physics overlap for any standalone monsters (NonAlloc)
            int hitCount = Physics2D.OverlapCircle(dronePos, radarRadius, radarFilter, radarOverlapBuffer);
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = radarOverlapBuffer[i];
                if (col == null || col.gameObject == gameObject) continue;
                if (currentOperator != null && (col.gameObject == currentOperator.gameObject || col.transform.IsChildOf(currentOperator.transform))) continue;

                if (col.CompareTag("Monster"))
                {
                    Vector2 targetPos = col.transform.position;
                    float dist = Vector2.Distance(dronePos, targetPos);
                    bool alreadyListed = false;
                    for (int k = 0; k < detectedEntities.Count; k++)
                    {
                        if (Vector2.Distance(detectedEntities[k].WorldPosition, targetPos) < 0.5f)
                        {
                            alreadyListed = true;
                            break;
                        }
                    }

                    if (!alreadyListed)
                    {
                        detectedEntities.Add(new RadarPingData
                        {
                            WorldPosition = targetPos,
                            RelativeOffset = targetPos - dronePos,
                            Distance = dist,
                            IsHostile = true,
                            EntityName = TheLastSignal.Core.GameLocalization.Text("THE SHADE [MỐI ĐE DỌA]", "THE SHADE [THREAT]")
                        });
                    }
                }
            }

            OnRadarSweep?.Invoke(detectedEntities);

            // Passive Team Synergy: Drone Operator automatically shares detected Shade location with the whole squad
            if (currentOperator != null && (!IsNetworkSessionActive || currentOperator.IsOwner) &&
                Time.unscaledTime - lastTeamHostileRevealTime >= TEAM_HOSTILE_REVEAL_COOLDOWN)
            {
                for (int i = 0; i < detectedEntities.Count; i++)
                {
                    if (detectedEntities[i].IsHostile)
                    {
                        lastTeamHostileRevealTime = Time.unscaledTime;
                        currentOperator.SendTacticalPing(
                            detectedEntities[i].WorldPosition,
                            TacticalPingType.Threat,
                            "DRONE",
                            3.5f);
                        break;
                    }
                }
            }
        }

        private void SyncNetworkState()
        {
            if (!IsNetworkSessionActive) return;

            // Throttle network replication to 20 Hz (50ms) to prevent network congestion
            networkSyncTimer += Time.deltaTime;
            if (networkSyncTimer < NETWORK_SYNC_INTERVAL) return;
            networkSyncTimer = 0f;

            if (IsServer)
            {
                netPosition.Value = transform.position;
                netAimAngle.Value = aimAngleDegrees;
                netBattery.Value = currentBattery;
            }
            else
            {
                RequestSyncDroneStateRpc(transform.position, aimAngleDegrees, currentBattery);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone, Delivery = RpcDelivery.Unreliable)]
        private void RequestSyncDroneStateRpc(Vector2 pos, float aimAngle, float battery, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (netOperatorClientId.Value != sender || !netIsActive.Value) return;
            if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y)) return;
            if (float.IsNaN(aimAngle) || float.IsInfinity(aimAngle)) aimAngle = netAimAngle.Value;

            netPosition.Value = pos;
            netAimAngle.Value = aimAngle;

            // Preserve server-authoritative ability battery deductions (UV flash / door override) against stale client snapshots
            if (Time.unscaledTime - lastServerBatteryDeductTime >= 0.35f)
            {
                float clampedBattery = float.IsNaN(battery) || float.IsInfinity(battery)
                    ? netBattery.Value
                    : Mathf.Clamp(battery, 0f, netBattery.Value);
                netBattery.Value = clampedBattery;
            }
        }

        // =====================================================================
        // TACTICAL MODULES: UV FLASH BURST, REMOTE DOOR OVERRIDE, SHADE JAM
        // =====================================================================

        private void TickTacticalTimers(float dt)
        {
            if (doorOverrideCooldownTimer > 0f)
            {
                doorOverrideCooldownTimer = Mathf.Max(0f, doorOverrideCooldownTimer - dt);
            }

            if (IsNetworkSessionActive && !IsServer) return;

            bool hadFlash = flashBurstTimer > 0.001f;
            if (flashBurstTimer > 0f)
            {
                CheckFlashBurstAssistHitAuthoritative();
                flashBurstTimer = Mathf.Max(0f, flashBurstTimer - dt);
                if (flashBurstTimer <= 0.001f)
                {
                    flashBurstTimer = 0f;
                    recordedUvAssistThisBurst = false;
                    RefreshSpotlightConeForFlash(false);
                }
            }

            if (flashCooldownTimer > 0f)
            {
                flashCooldownTimer = Mathf.Max(0f, flashCooldownTimer - dt);
            }

            if (jamTimer > 0f)
            {
                jamTimer = Mathf.Max(0f, jamTimer - dt);
            }

            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                bool urgentZero =
                    (hadFlash && flashBurstTimer <= 0f) ||
                    (netFlashCooldownRemaining.Value > 0f && flashCooldownTimer <= 0f) ||
                    (netJamRemaining.Value > 0f && jamTimer <= 0f);

                abilitySyncTimer += dt;
                if (urgentZero || abilitySyncTimer >= 0.1f)
                {
                    abilitySyncTimer = 0f;
                    if (!Mathf.Approximately(netFlashBurstRemaining.Value, flashBurstTimer))
                        netFlashBurstRemaining.Value = flashBurstTimer;
                    if (!Mathf.Approximately(netFlashCooldownRemaining.Value, flashCooldownTimer))
                        netFlashCooldownRemaining.Value = flashCooldownTimer;
                    if (!Mathf.Approximately(netJamRemaining.Value, jamTimer))
                        netJamRemaining.Value = jamTimer;
                }
            }
        }

        private void CheckFlashBurstAssistHitAuthoritative()
        {
            if (recordedUvAssistThisBurst || !isFlightActive || flashBurstTimer <= 0f) return;
            if (GameManager.Instance != null && !GameManager.Instance.IsHostAuthoritative) return;

            ulong operatorId = (IsNetworkSessionActive && IsSpawned)
                ? netOperatorClientId.Value
                : GameManager.GetStatKey(currentOperator);
            if (operatorId == ulong.MaxValue) return;

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth sh = players[i];
                if (sh == null || sh.IsDead || sh.IsEscaped) continue;
                if (!sh.TryGetComponent(out PlayerController pc) || !pc.IsMonster) continue;
                if (IsPositionInFlashCone(pc.transform.position, out _))
                {
                    recordedUvAssistThisBurst = true;
                    GameManager.Instance?.RecordUtilityControlAssist(operatorId);
                    return;
                }
            }

            ShadeAIController aiShade = GameManager.Instance?.ActiveSoloAiShade;
            if (aiShade != null && IsPositionInFlashCone(aiShade.transform.position, out _))
            {
                recordedUvAssistThisBurst = true;
                GameManager.Instance?.RecordUtilityControlAssist(operatorId);
            }
        }

        public static bool IsFlashBurstHittingPosition(Vector2 worldPos, out float slowMultiplier)
        {
            slowMultiplier = 1f;
            DroneController drone = Instance;
            if (drone == null || !drone.IsFlightActive || !drone.IsFlashBurstActive)
            {
                return false;
            }

            return drone.IsPositionInFlashCone(worldPos, out slowMultiplier);
        }

        public bool IsPositionInFlashCone(Vector2 worldPos, out float slowMultiplier)
        {
            slowMultiplier = 1f;
            if (!IsFlightActive || !IsFlashBurstActive) return false;

            Vector2 origin = transform.position;
            Vector2 toTarget = worldPos - origin;
            float dist = toTarget.magnitude;
            if (dist > flashBurstRange) return false;

            if (dist > 0.25f)
            {
                float angleRad = AimAngle * Mathf.Deg2Rad;
                Vector2 aimDir = new Vector2(Mathf.Cos(angleRad), Mathf.Sin(angleRad));
                float angle = Vector2.Angle(aimDir, toTarget / dist);
                if (angle > flashBurstHalfAngle) return false;

                int hitCount = Physics2D.Linecast(origin, worldPos, flashConeObstacleFilter, flashLinecastBuffer);
                for (int i = 0; i < hitCount; i++)
                {
                    Collider2D col = flashLinecastBuffer[i].collider;
                    if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                    if (col.GetComponent<PlayerController>() != null || col.GetComponentInParent<PlayerController>() != null) continue;

                    DoorController door = col.GetComponentInParent<DoorController>();
                    if (door != null)
                    {
                        if (!door.IsOpen) return false;
                        continue;
                    }
                    return false;
                }
            }

            slowMultiplier = flashBurstSlowMultiplier;
            return true;
        }

        public bool TryGetNearestDoorTarget(out DoorController door, out bool isTempOverrideDoor)
        {
            door = null;
            isTempOverrideDoor = false;

            Vector2 dronePos = transform.position;
            float bestDistSqr = doorOverrideRange * doorOverrideRange;

            foreach (var kvp in DoorController.AllDoors)
            {
                DoorController candidate = kvp.Value;
                if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;

                float distSqr = ((Vector2)candidate.transform.position - dronePos).sqrMagnitude;
                if (distSqr <= bestDistSqr)
                {
                    bestDistSqr = distSqr;
                    door = candidate;
                }
            }

            if (door != null)
            {
                isTempOverrideDoor = door.IsDroneTemporaryOpenDoor && (!door.IsOpen || door.HasTemporaryOpenActive);
            }

            return door != null;
        }

        public bool TryTriggerUVFlashBurst()
        {
            if (!isFlightActive || isReturningToDock || IsJammed) return false;

            if (FlashCooldownRemaining > 0.05f || IsFlashBurstActive)
            {
                return false;
            }

            if (CurrentBattery < flashBurstCost)
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    $"KHÔNG ĐỦ PIN BẬT ĐÈN UV (CẦN {flashBurstCost:0})",
                    $"INSUFFICIENT BATTERY FOR UV FLASH ({flashBurstCost:0} REQ)"));
                if (TryGetComponent(out DroneView deniedView)) deniedView.PlayAccessDeniedSFX();
                return false;
            }

            if (IsNetworkSessionActive && !IsServer)
            {
                RequestTriggerFlashBurstRpc();
                return true;
            }

            return ExecuteFlashBurstAuthoritative();
        }

        private bool ExecuteFlashBurstAuthoritative()
        {
            float available = IsNetworkSessionActive && IsSpawned ? netBattery.Value : currentBattery;
            if (available < flashBurstCost || flashCooldownTimer > 0.05f || IsJammed)
            {
                return false;
            }

            currentBattery = Mathf.Max(0f, available - flashBurstCost);
            flashBurstTimer = flashBurstDuration;
            recordedUvAssistThisBurst = false;
            flashCooldownTimer = flashBurstCooldown;
            lastServerBatteryDeductTime = Time.unscaledTime;
            RefreshSpotlightConeForFlash(true);

            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                netBattery.Value = currentBattery;
                netFlashBurstRemaining.Value = flashBurstTimer;
                netFlashCooldownRemaining.Value = flashCooldownTimer;
                NotifyFlashBurstClientRpc();
            }
            else
            {
                PlayFlashBurstEffects();
            }

            OnBatteryChanged?.Invoke(currentBattery);
            NoiseAlertSystem.EmitNoise(transform.position, 6.0f, true, new Color(0.35f, 0.92f, 1.0f, 0.35f), 0.9f);

            if (currentBattery <= 0.01f)
            {
                ExitFlightAndReturnToDock("BATTERY DEPLETED AFTER UV BURST");
            }
            return true;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestTriggerFlashBurstRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (netOperatorClientId.Value != sender || !netIsActive.Value) return;
            ExecuteFlashBurstAuthoritative();
        }

        [ClientRpc]
        private void NotifyFlashBurstClientRpc()
        {
            PlayFlashBurstEffects();
        }

        private void PlayFlashBurstEffects()
        {
            OnFlashBurstStarted?.Invoke();
            if (TryGetComponent(out DroneView view))
            {
                view.PlayFlashBurstSFX();
            }
        }

        public bool TryTriggerRemoteDoorOverride()
        {
            if (!isFlightActive || isReturningToDock || IsJammed) return false;
            if (doorOverrideCooldownTimer > 0f) return false;

            if (!TryGetNearestDoorTarget(out DoorController targetDoor, out _))
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    "KHÔNG CÓ CỬA TRONG TẦM CAN THIỆP",
                    "NO DOOR WITHIN OVERRIDE RANGE"));
                return false;
            }

            if (targetDoor.IsNodeBControlledDoor && targetDoor.IsOpen && !targetDoor.HasTemporaryOpenActive)
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    "CỬA NODE B ĐANG MỞ SẴN",
                    "NODE B DOOR IS ALREADY OPEN"));
                return false;
            }

            if (CurrentBattery < doorOverrideCost)
            {
                OnDroneStatusAlert?.Invoke(GameLocalization.Text(
                    $"KHÔNG ĐỦ PIN ĐÓNG/MỞ CỬA (CẦN {doorOverrideCost:0})",
                    $"INSUFFICIENT BATTERY FOR DOOR OVERRIDE ({doorOverrideCost:0} REQ)"));
                if (TryGetComponent(out DroneView deniedView)) deniedView.PlayAccessDeniedSFX();
                return false;
            }

            doorOverrideCooldownTimer = doorOverrideCooldown;

            if (IsNetworkSessionActive && !IsServer)
            {
                string doorKey = string.IsNullOrEmpty(targetDoor.DoorName) ? targetDoor.gameObject.name : targetDoor.DoorName;
                RequestRemoteDoorOverrideRpc(doorKey);
                return true;
            }

            return ExecuteDoorOverrideAuthoritative(targetDoor);
        }

        private bool ExecuteDoorOverrideAuthoritative(DoorController targetDoor)
        {
            if (targetDoor == null) return false;
            float available = IsNetworkSessionActive && IsSpawned ? netBattery.Value : currentBattery;
            if (available < doorOverrideCost || IsJammed) return false;

            if (!targetDoor.ServerToggleFromDrone(out _, out float tempDurationSeconds)) return false;

            currentBattery = Mathf.Max(0f, available - doorOverrideCost);
            lastServerBatteryDeductTime = Time.unscaledTime;

            string doorKey = string.IsNullOrEmpty(targetDoor.DoorName) ? targetDoor.DisplayName : targetDoor.DoorName;
            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                netBattery.Value = currentBattery;
                NotifyDoorOverrideClientRpc(doorKey, targetDoor.IsOpen, tempDurationSeconds);
            }
            else
            {
                PlayDoorOverrideEffects(doorKey, targetDoor.IsOpen, tempDurationSeconds);
            }

            OnBatteryChanged?.Invoke(currentBattery);

            if (currentBattery <= 0.01f)
            {
                ExitFlightAndReturnToDock("BATTERY DEPLETED AFTER DOOR OVERRIDE");
            }
            return true;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestRemoteDoorOverrideRpc(string doorKey, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (netOperatorClientId.Value != sender || !netIsActive.Value) return;
            if (string.IsNullOrEmpty(doorKey)) return;

            DoorController targetDoor = DoorController.GetDoor(doorKey);
            if (targetDoor == null) return;
            if (targetDoor.IsNodeBControlledDoor && targetDoor.IsOpen && !targetDoor.HasTemporaryOpenActive) return;

            float maxAllowedDist = doorOverrideRange + 0.9f;
            if (((Vector2)targetDoor.transform.position - (Vector2)transform.position).sqrMagnitude > maxAllowedDist * maxAllowedDist)
            {
                return;
            }

            ExecuteDoorOverrideAuthoritative(targetDoor);
        }

        [ClientRpc]
        private void NotifyDoorOverrideClientRpc(string doorDisplayName, bool isNowOpen, float tempDurationSeconds)
        {
            PlayDoorOverrideEffects(doorDisplayName, isNowOpen, tempDurationSeconds);
        }

        private void PlayDoorOverrideEffects(string doorDisplayName, bool isNowOpen, float tempDurationSeconds)
        {
            OnDoorOverrideResult?.Invoke(doorDisplayName, isNowOpen, tempDurationSeconds);
            if (TryGetComponent(out DroneView view))
            {
                view.PlayDoorOverrideSFX();
            }
        }

        /// <summary>
        /// Server/Solo entry point called when The Shade hits the deployed Recon Drone with Claw Slash.
        /// Immediately cancels UV burst, jams uplinks for 8 seconds, and recalls Drone back to dock.
        /// </summary>
        public void ApplyShadeJam(float durationOverride = -1f)
        {
            if (IsNetworkSessionActive && !IsServer) return;
            if (!IsFlightActive && !IsReturningToDock && IsAtDockStation) return;

            float duration = durationOverride > 0f ? durationOverride : shadeJamDuration;
            jamTimer = Mathf.Max(jamTimer, duration);
            flashBurstTimer = 0f;
            recordedUvAssistThisBurst = false;
            RefreshSpotlightConeForFlash(false);

            ulong previousOpId = IsNetworkSessionActive && IsSpawned
                ? netOperatorClientId.Value
                : (currentOperator != null ? 0UL : ulong.MaxValue);

            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                netJamRemaining.Value = jamTimer;
                netFlashBurstRemaining.Value = 0f;
                netOperatorClientId.Value = ulong.MaxValue;
                NotifyDroneJammedClientRpc(jamTimer, previousOpId);
            }
            else
            {
                HandleJamFeedbackLocal(jamTimer, wasLocalPilot: currentOperator != null);
            }

            ReleaseOperatorControl();
            StartAutoReturnFlight();
            Debug.Log($"<color=#FF4444>[DroneController]</color> Recon Drone JAMMED by The Shade for {duration:0.0}s! Recalling to dock.");
        }

        [ClientRpc]
        private void NotifyDroneJammedClientRpc(float duration, ulong previousOperatorClientId)
        {
            bool wasLocalPilot = NetworkManager.Singleton != null &&
                                 previousOperatorClientId != ulong.MaxValue &&
                                 NetworkManager.Singleton.LocalClientId == previousOperatorClientId;
            HandleJamFeedbackLocal(duration, wasLocalPilot);
        }

        private void HandleJamFeedbackLocal(float duration, bool wasLocalPilot)
        {
            OnDroneJammed?.Invoke(duration);
            if (TryGetComponent(out DroneView view))
            {
                view.PlayJamGlitchSFX();
            }

            if (wasLocalPilot)
            {
                HUDManager.ShowToast(
                    GameLocalization.Text(
                        $"CẢNH BÁO: THE SHADE PHÁ NHIỄU DRONE ({duration:0}s)! ĐANG TỰ QUAY VỀ TRẠM",
                        $"WARNING: THE SHADE JAMMED DRONE ({duration:0}s)! EMERGENCY RECALL"),
                    new Color(1f, 0.25f, 0.25f, 1f),
                    4.0f);
            }
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(transform.position, radarRadius);

            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(transform.position, spotlightRange);
        }
    }
}
