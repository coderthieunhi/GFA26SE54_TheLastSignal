using System.Collections;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Player controller supporting both single-player and multiplayer:
    /// - Local owner reads input, applies 8-directional physics movement, and detects interactables (Client-Side Prediction).
    /// - Continuous NetworkTransform and NetworkVariables synchronize position, movement state, and facing direction across all peers.
    /// - Remote instances run as kinematic bodies with smooth interpolation, avoiding physics fighting.
    /// - Authoritative interactions (doors, consoles) are routed via ServerRpc and replicated down to all clients.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(CapsuleCollider2D))]
    public class PlayerController : NetworkBehaviour
    {
        private static readonly Color[] SlotColors = new Color[]
        {
            new Color(0.2f, 0.8f, 1.0f, 1f),  // P1 Cyan
            new Color(1.0f, 0.55f, 0.2f, 1f), // P2 Orange
            new Color(0.35f, 0.9f, 0.45f, 1f),// P3 Green
            new Color(0.9f, 0.4f, 0.9f, 1f)   // P4 Magenta
        };

        /// <summary>
        /// True when an NGO session is actually running. Used so every ownership check degrades
        /// cleanly to single-player behaviour in the Epic 1 scene, which has no NetworkManager.
        /// </summary>
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        private static PlayerController _local;

        /// <summary>
        /// Static reference to the local client's active PlayerController.
        /// Degrades cleanly to FindObjectOfType when NGO session is not active.
        /// </summary>
        public static PlayerController Local
        {
            get => _local;
            private set => _local = value;
        }

        [Header("Movement")]
        [SerializeField] private float moveSpeed = 3f;
        [SerializeField] private float acceleration = 15.5f;
        [SerializeField] private float deceleration = 21.5f;

        [Header("Corner Assist")]
        [SerializeField] private bool enableCornerAssist = true;
        [SerializeField] private float cornerRayDistance = 0.45f;
        [SerializeField] private float cornerSideOffset = 0.35f;
        [SerializeField] private float cornerNudgeSpeed = 2.6f;
        [SerializeField] private LayerMask collisionLayers;

        [Header("Interaction Detection")]
        [SerializeField] private float interactionRange = 1.4f;
        [SerializeField] private LayerMask interactableLayer;
        [SerializeField, Range(0f, 1f)] private float facingDotThreshold = 0.2f;

        private Rigidbody2D rb;
        private CapsuleCollider2D capsuleCollider;
        private int effectiveInteractionMask;
        private ContactFilter2D interactionFilter;
        private readonly Collider2D[] interactionHitBuffer = new Collider2D[16];
        private float nextInteractionScanTime;
        private Collider2D lastCachedReviveCollider;
        private PlayerHealth cachedReviveTargetHealth;

        private Vector2 moveInput;
        private Vector2 currentVelocity;
        private Vector2 facingDirection = Vector2.down;
        private PlayerDirection facing = PlayerDirection.Down;
        private bool controlEnabled = false;
        private int slotIndex;
        private Vector3 lastRemotePosition;
        private bool isRemoteMoving;
        private PlayerHealth playerHealth;
        private ShadeStunState shadeStunState;

        [SerializeField] private bool isMonster = false;
        private bool hasMonsterTag = false;
        private float speedMultiplier = 1.0f;
        private bool botInputOverrideActive = false;
        private Vector2 botMoveDirection = Vector2.zero;
        private bool botSprintHeld = false;

        public void SetBotMovement(Vector2 direction, bool sprint)
        {
            botInputOverrideActive = true;
            botMoveDirection = Vector2.ClampMagnitude(direction, 1f);
            botSprintHeld = sprint;
        }

        public void ClearBotMovement()
        {
            botInputOverrideActive = false;
            botMoveDirection = Vector2.zero;
            botSprintHeld = false;
        }

        public bool IsMonster
        {
            get => isMonster || hasMonsterTag || slotIndex == 3;
            set => isMonster = value;
        }

        public float SpeedMultiplier
        {
            get => speedMultiplier;
            set => speedMultiplier = Mathf.Clamp(value, 0f, 3.0f);
        }

        // Network synchronization variables (Owner writable, replicated to all peers)
        private readonly NetworkVariable<int> netSlotIndex = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<Vector2> netFacingDirection = new NetworkVariable<Vector2>(
            Vector2.down, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<bool> netIsMoving = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<bool> netIsSprinting = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<PlayerDirection> netFacing = new NetworkVariable<PlayerDirection>(
            PlayerDirection.Down, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<FixedString64Bytes> netEquippedSkinCode = new NetworkVariable<FixedString64Bytes>(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private string offlineEquippedSkinCode = string.Empty;
        private PlayerRole cachedPlayerRole;
        private SpriteRenderer skinAuraRenderer;
        private static Sprite cachedSkinAuraSprite;

        public string EquippedSkinCode => IsSpawned ? netEquippedSkinCode.Value.ToString() : offlineEquippedSkinCode;

        private PlayerStamina playerStamina;
        private bool isSprintHeld = false;
        private float sprintNoiseTimer = 0f;
        private float footstepTimer = 0.2f;
        private float lastPingServerTime = -10f;
        private readonly TheLastSignal.Core.Bootstrap.ServerRpcRateLimiter sprintNoiseRateLimiter =
            new TheLastSignal.Core.Bootstrap.ServerRpcRateLimiter(0.30f);
        private const float SprintSpeedMultiplier = 1.24f;
        private const float SprintNoiseInterval = 0.65f;
        private const float SprintNoiseRadius = 6.5f;

        private bool isMovementLocked = false;
        private bool hasReceivedReconnectRestore = false;
        private Vector2 knockbackVelocity;
        private Coroutine staggerCoroutine;
        private float preStaggerSpeedMultiplier = 1.0f;

        /// <summary>
        /// When true, movement input from WASD is ignored (e.g. during Shadow Dash).
        /// </summary>
        public bool IsMovementLocked
        {
            get => isMovementLocked;
            set
            {
                isMovementLocked = value;
                if (isMovementLocked)
                {
                    currentVelocity = Vector2.zero;
                }
            }
        }

        /// <summary>
        /// Manually sets the facing direction of the player (e.g. when aiming an attack or dash).
        /// </summary>
        public void SetFacingDirection(Vector2 direction)
        {
            if (direction.sqrMagnitude < 0.0001f) return;
            facingDirection = direction.normalized;
            facing = ResolveCardinalDirection(facingDirection);
            if (IsSpawned && IsOwner)
            {
                netFacingDirection.Value = facingDirection;
                netFacing.Value = facing;
            }
        }

        /// <summary>
        /// Applies an impulse knockback and brief stagger slow to this player.
        /// </summary>
        public void ApplyHitImpulse(Vector2 impulseDirection, float force = 2.5f, float staggerDuration = 0.25f, float slowMultiplier = 0.4f)
        {
            if (staggerCoroutine != null)
            {
                StopCoroutine(staggerCoroutine);
            }
            else
            {
                preStaggerSpeedMultiplier = speedMultiplier;
            }
            staggerCoroutine = StartCoroutine(HitStaggerRoutine(impulseDirection.normalized * force, staggerDuration, slowMultiplier));
        }

        [ClientRpc]
        public void ApplyHitImpulseClientRpc(Vector2 impulseDirection, float force, float staggerDuration, float slowMultiplier, ClientRpcParams rpcParams = default)
        {
            ApplyHitImpulse(impulseDirection, force, staggerDuration, slowMultiplier);
        }

        [ClientRpc]
        public void ResetForNewMatchClientRpc(Vector2 spawnPos)
        {
            if (IsOwner || !IsSpawned)
            {
                TheLastSignal.UI.HUDManager.CloseAllGameplayModals();
                ResetState(spawnPos);
                if (TheLastSignal.Core.GameManager.Instance != null &&
                    TheLastSignal.Core.GameManager.Instance.IsPlaying &&
                    !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible &&
                    !TheLastSignal.UI.PauseMenuUI.IsPaused)
                {
                    SetControlEnabled(true);
                }
            }
        }

        private IEnumerator HitStaggerRoutine(Vector2 initialKnockback, float duration, float slowFactor)
        {
            knockbackVelocity = initialKnockback;
            float elapsed = 0f;
            speedMultiplier = Mathf.Min(preStaggerSpeedMultiplier, slowFactor);

            while (elapsed < duration)
            {
                elapsed += Time.fixedDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                knockbackVelocity = Vector2.Lerp(initialKnockback, Vector2.zero, t * t);
                yield return new WaitForFixedUpdate();
            }

            knockbackVelocity = Vector2.zero;
            speedMultiplier = preStaggerSpeedMultiplier;
            staggerCoroutine = null;
        }

        /// <summary>Raw (already clamped to length 1) movement input for this frame.</summary>
        public Vector2 MoveInput => moveInput;

        /// <summary>Current actual velocity after acceleration and deceleration smoothing.</summary>
        public Vector2 CurrentVelocity => currentVelocity;

        /// <summary>The last non-zero movement direction; persists while idle so the player keeps facing it.</summary>
        public Vector2 FacingDirection => (IsSpawned && !IsOwner) ? netFacingDirection.Value : facingDirection;

        /// <summary>
        /// The last non-zero movement direction collapsed to one of 4 cardinal directions. Persists while idle.
        /// </summary>
        public PlayerDirection Facing => (IsSpawned && !IsOwner) ? netFacing.Value : facing;

        /// <summary>True while the player has non-zero movement input or is decelerating to a stop.</summary>
        public bool IsMoving => (IsSpawned && !IsOwner)
            ? (netIsMoving.Value || isRemoteMoving)
            : (!isMovementLocked && controlEnabled && speedMultiplier > 0.001f && (currentVelocity.sqrMagnitude > 0.01f || moveInput.sqrMagnitude > 0.0001f));

        /// <summary>True while a living Survivor is actively sprinting with Shift and has stamina.</summary>
        public bool IsSprinting => (IsSpawned && !IsOwner)
            ? netIsSprinting.Value
            : (isSprintHeld &&
               controlEnabled &&
               !isMovementLocked &&
               !IsMonster &&
               (playerHealth == null || playerHealth.IsAlive) &&
               moveInput.sqrMagnitude > 0.0001f &&
               (playerStamina == null || playerStamina.CanSprint));

        /// <summary>Spawn slot this instance occupies (0 = P1 … 3 = P4).</summary>
        public int SlotIndex => slotIndex;

        private float SprintMultiplierValue => TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
            ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.survivorSprintMultiplier
            : SprintSpeedMultiplier;

        private float SprintNoiseRadiusValue => TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
            ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.sprintNoiseRadius
            : SprintNoiseRadius;

        public float MoveSpeed
        {
            get
            {
                var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
                if (cfg != null)
                {
                    if (IsMonster)
                    {
                        float shadeSpeed = cfg.shadePvpBaseSpeed;
                        if (GameManager.Instance != null && GameManager.Instance.IsShadeFrenzyActive)
                        {
                            shadeSpeed *= 1.12f;
                        }
                        return shadeSpeed;
                    }
                    return cfg.survivorMoveSpeed;
                }
                return moveSpeed;
            }
        }

        public float InteractionRange => TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
            ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.survivorInteractionRange
            : interactionRange;

        public bool ControlEnabled => controlEnabled;

        /// <summary>
        /// The interactable collider the player should be able to interact with right now, or null if none is in range.
        /// </summary>
        public Collider2D CurrentInteractable { get; private set; }

        private Vector2 lockedAnchorPosition;
        private bool isPositionLocked;
        private PlayerHealth activeReviveChannelTarget;
        private int spectateTargetIndex = 0;

        private void Awake()
        {
            if (!IsNetworkSessionActive && _local == null)
            {
                Local = this;
            }
            hasMonsterTag = CompareTag("Monster");
            shadeStunState = GetComponent<ShadeStunState>();

            rb = GetComponent<Rigidbody2D>();
            rb.gravityScale = 0f;
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;
            rb.mass = 1000f; // High mass prevents dynamic objects/physics from pushing the player
            rb.linearDamping = 10f; // High linear damping neutralizes unwanted drifting

            playerHealth = GetComponent<PlayerHealth>();
            if (playerHealth == null)
            {
                playerHealth = gameObject.AddComponent<PlayerHealth>();
            }
            playerHealth.OnLifeStateChanged += HandlePlayerLifeStateChanged;
            playerStamina = GetComponent<PlayerStamina>();
            cachedPlayerRole = GetComponent<PlayerRole>();
            if (cachedPlayerRole != null)
            {
                cachedPlayerRole.OnRoleChanged += HandleRoleChangedForSkin;
            }

            if (GetComponent<PlayerOverheadUI>() == null)
            {
                gameObject.AddComponent<PlayerOverheadUI>();
            }

            if (GetComponent<TheLastSignal.Entities.Monster.ShadeCombatController>() == null)
            {
                gameObject.AddComponent<TheLastSignal.Entities.Monster.ShadeCombatController>();
            }

            if (GetComponent<TheLastSignal.Systems.Comms.SurvivorCommsAgent>() == null)
            {
                gameObject.AddComponent<TheLastSignal.Systems.Comms.SurvivorCommsAgent>();
            }

            capsuleCollider = GetComponent<CapsuleCollider2D>();
            if (capsuleCollider != null)
            {
                // Frictionless material eliminates sticking against wall colliders on diagonal contact
                PhysicsMaterial2D zeroFriction = new PhysicsMaterial2D("Player_ZeroFriction")
                {
                    friction = 0f,
                    bounciness = 0f
                };
                capsuleCollider.sharedMaterial = zeroFriction;
            }

            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
            {
                gameObject.layer = playerLayer;
                interactableLayer |= (1 << playerLayer);
            }

            // Cached once: LayerMask.GetMask() resolves layer names via a native string lookup each call,
            // and interactableLayer never changes after Awake, so recomputing this every Update() frame
            // (as UpdateInteractionDetection() used to) is a pure per-frame cost with no benefit.
            int extraInteractionMask = LayerMask.GetMask("Interactable", "Default", "Obstacle", "Obstacles");
            effectiveInteractionMask = interactableLayer.value != 0 ? (interactableLayer.value | extraInteractionMask) : extraInteractionMask;
            interactionFilter = new ContactFilter2D
            {
                useTriggers = true,
                useLayerMask = true,
                layerMask = effectiveInteractionMask
            };

            if (collisionLayers.value == 0)
            {
                int obstacleLayer = LayerMask.NameToLayer("Obstacle");
                if (obstacleLayer >= 0)
                {
                    collisionLayers |= (1 << obstacleLayer);
                }
                int defaultLayer = LayerMask.NameToLayer("Default");
                if (defaultLayer >= 0)
                {
                    collisionLayers |= (1 << defaultLayer);
                }
            }

            bool isHeadlessServer = TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer
                || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;
            if (!isHeadlessServer)
            {
                EnsureSpriteRenderer();
                TryGetComponent(out cachedBodyRenderer);
            }
        }

        private SpriteRenderer cachedBodyRenderer;
        private int lastDepthSortOrder = int.MinValue;

        private void LateUpdate()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer) return;
            if (cachedBodyRenderer == null)
            {
                if (!TryGetComponent(out cachedBodyRenderer)) return;
            }
            // Foot anchor ~ (transform.position.y - 0.46f) matches measured sprite feet (-0.49m..-0.50m) for crisp 2.5D occlusion
            int nextOrder = Mathf.RoundToInt(-(transform.position.y - 0.46f) * 100f);
            if (nextOrder != lastDepthSortOrder)
            {
                lastDepthSortOrder = nextOrder;
                cachedBodyRenderer.sortingOrder = nextOrder;
                if (skinAuraRenderer != null)
                {
                    skinAuraRenderer.sortingOrder = nextOrder - 5;
                }
            }
        }

        private void EnsureSpriteRenderer()
        {
            if (TryGetComponent(out SpriteRenderer sr) && sr.sprite == null)
            {
                if (TryGetComponent(out PlayerAnimator anim) && anim.IdleSouth != null)
                {
                    sr.sprite = anim.IdleSouth;
                    return;
                }
                Texture2D tex = Texture2D.whiteTexture;
                Sprite placeholder = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 16f);
                placeholder.name = "Placeholder_Square";
                sr.sprite = placeholder;
            }
        }

        private void Start()
        {
            TheLastSignal.UI.ShadeHUDOverlay.GetOrCreate();
            TheLastSignal.UI.SurvivorRoleHUD.GetOrCreate();

            // When NGO is running, ownership is not known yet at Start — OnNetworkSpawn binds the camera instead.
            if (IsNetworkSessionActive)
            {
                return;
            }

            SyncLocalEquippedSkin();
            BindLocalCamera();
        }

        private void OnEnable()
        {
            TheLastSignal.Core.Backend.StoreManager store = TheLastSignal.Core.Backend.StoreManager.Instance;
            if (store != null)
            {
                store.OnEquipped -= HandleStoreEquippedForSkin;
                store.OnEquipped += HandleStoreEquippedForSkin;
                store.OnCatalogUpdated -= HandleStoreCatalogUpdatedForSkin;
                store.OnCatalogUpdated += HandleStoreCatalogUpdatedForSkin;
            }
        }

        private void OnDisable()
        {
            if (!IsNetworkSessionActive || IsOwner)
            {
                GameAudioDirector.StopLocalMovementAudio();
            }
            TheLastSignal.Core.Backend.StoreManager store = TheLastSignal.Core.Backend.StoreManager.Instance;
            if (store != null)
            {
                store.OnEquipped -= HandleStoreEquippedForSkin;
                store.OnCatalogUpdated -= HandleStoreCatalogUpdatedForSkin;
            }
        }

        /// <summary>
        /// Initializes player slot, visuals, physics authority, and network synchronization.
        /// </summary>
        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsServer)
            {
                int slot;
                if (GameManager.Instance != null &&
                    GameManager.Instance.TryGetApprovedPlayerInfo(OwnerClientId, out int approvedSlot, out _) &&
                    approvedSlot >= 0 && approvedSlot < PlayerSpawnPoint.MaxSlots &&
                    !IsSlotInUse(approvedSlot))
                {
                    slot = approvedSlot;
                }
                else
                {
                    slot = ResolveUniqueNetworkSlot();
                }

                netSlotIndex.Value = slot;
                BindSlot(slot);
                GameManager.Instance?.NotifyNetworkPlayerSpawned(this);
            }
            else
            {
                netSlotIndex.OnValueChanged += HandleNetSlotIndexChanged;
                BindSlot(netSlotIndex.Value);
                GameManager.Instance?.NotifyNetworkPlayerSpawned(this);
            }

            if (!IsOwner)
            {
                netEquippedSkinCode.OnValueChanged += HandleNetEquippedSkinChanged;
                ApplyEquippedSkinVisuals();

                // Remote proxy: switch to Kinematic so local physics simulation doesn't fight NetworkTransform
                if (rb != null)
                {
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.linearVelocity = Vector2.zero;
                }

                // Place initial position at spawn point to prevent jump from default prefab position
                Vector2 initialSpawnPos = ResolveNetworkSpawnPosition(slotIndex);
                transform.position = new Vector3(initialSpawnPos.x, initialSpawnPos.y, transform.position.z);
                lastRemotePosition = transform.position;
                return;
            }

            netEquippedSkinCode.OnValueChanged += HandleNetEquippedSkinChanged;

            // Local owner: place body on own spawn slot and enable controls (unless restored mid-match from reconnect)
            Local = this;
            if (!hasReceivedReconnectRestore)
            {
                ResetState(ResolveNetworkSpawnPosition(slotIndex));
                SetControlEnabled(true);
            }
            SyncLocalEquippedSkin();
            TheLastSignal.UI.ShadeHUDOverlay.GetOrCreate();
            TheLastSignal.UI.SurvivorRoleHUD.GetOrCreate();
        }

        public void ServerRestoreReconnectedState(
            int savedSlotIndex,
            Vector2 savedPos,
            float savedHealth,
            PlayerLifeState savedLifeState,
            float savedBleedout,
            float savedSanity,
            float savedStamina,
            bool flashlightOn)
        {
            if (!IsServer) return;

            if (savedSlotIndex >= 0 && slotIndex != savedSlotIndex)
            {
                BindSlot(savedSlotIndex);
                if (IsSpawned)
                {
                    netSlotIndex.Value = savedSlotIndex;
                }
            }
            if (TryGetComponent(out PlayerHealth ph))
            {
                ph.ServerRestoreSnapshot(savedHealth, savedLifeState, savedBleedout);
            }
            if (!IsMonster && TryGetComponent(out PlayerSanityState ps))
            {
                ps.ServerRestoreSanity(savedSanity);
            }
            if (!IsMonster && TryGetComponent(out PlayerStamina pst))
            {
                pst.ServerRestoreStamina(savedStamina);
            }
            if (TryGetComponent(out PlayerFlashlight fl))
            {
                fl.ServerForceSetEnabled(flashlightOn);
            }

            var sendParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { OwnerClientId } }
            };
            ApplyReconnectRestoreClientRpc(savedPos, savedLifeState, sendParams);
        }

        [ClientRpc]
        private void ApplyReconnectRestoreClientRpc(Vector2 savedPos, PlayerLifeState restoredLifeState, ClientRpcParams clientRpcParams = default)
        {
            if (!IsOwner) return;
            hasReceivedReconnectRestore = true;

            if (rb == null)
            {
                rb = GetComponent<Rigidbody2D>();
            }
            if (rb != null)
            {
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
                rb.position = savedPos;
            }
            if (TryGetComponent(out Unity.Netcode.Components.NetworkTransform netTransform) && IsSpawned)
            {
                netTransform.Teleport(new Vector3(savedPos.x, savedPos.y, transform.position.z), transform.rotation, transform.localScale);
            }
            else
            {
                transform.position = new Vector3(savedPos.x, savedPos.y, transform.position.z);
            }
            lastRemotePosition = transform.position;
            lockedAnchorPosition = savedPos;

            HandlePlayerLifeStateChanged(restoredLifeState);
            bool canControl = (restoredLifeState == PlayerLifeState.Alive || restoredLifeState == PlayerLifeState.Downed)
                && !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible
                && !TheLastSignal.UI.PauseMenuUI.IsPaused
                && !TheLastSignal.UI.HUDManager.IsEndMatchVisible;
            SetControlEnabled(canControl);
        }

        private void HandleNetSlotIndexChanged(int previousSlot, int newSlot)
        {
            BindSlot(newSlot);
            if (!IsOwner && !IsServer && previousSlot == -1)
            {
                Vector2 spawnPos = ResolveNetworkSpawnPosition(slotIndex);
                transform.position = new Vector3(spawnPos.x, spawnPos.y, transform.position.z);
                lastRemotePosition = transform.position;
            }
        }

        /// <summary>
        /// Story 3.6: NGO despawns/destroys this NetworkObject on every machine automatically when its
        /// owner disconnects (Player.prefab has DontDestroyWithOwner = false), so there is no "ghost
        /// player" to clean up here. This override exists only to mark the TODO below at the one place
        /// a held item would actually need to be dropped.
        /// </summary>
        public override void OnNetworkDespawn()
        {
            hasReceivedReconnectRestore = false;
            netSlotIndex.OnValueChanged -= HandleNetSlotIndexChanged;
            netEquippedSkinCode.OnValueChanged -= HandleNetEquippedSkinChanged;
            if (Local == this)
            {
                Local = null;
            }

            // TODO: drop/clear this player's held item once the Inventory/Pin system exists. No such
            // system exists yet (out of scope for Story 3.6), so there is nothing to drop right now.
            base.OnNetworkDespawn();
        }

        private bool IsSlotInUse(int candidateSlot)
        {
            PlayerController[] all = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                PlayerController other = all[i];
                if (other == null || other == this || !other.IsSpawned) continue;
                if (other.SlotIndex == candidateSlot)
                {
                    return true;
                }
            }
            return false;
        }

        public override void OnDestroy()
        {
            if (!IsNetworkSessionActive || IsOwner)
            {
                GameAudioDirector.StopLocalMovementAudio();
            }
            CancelActiveReviveChannel();
            if (playerHealth != null)
            {
                playerHealth.OnLifeStateChanged -= HandlePlayerLifeStateChanged;
            }
            if (cachedPlayerRole != null)
            {
                cachedPlayerRole.OnRoleChanged -= HandleRoleChangedForSkin;
            }
            if (Local == this)
            {
                Local = null;
            }
            base.OnDestroy();
        }

        private int ResolveUniqueNetworkSlot()
        {
            var usedSlots = new System.Collections.Generic.HashSet<int>();
            PlayerController[] all = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                PlayerController other = all[i];
                if (other == null || other == this || !other.IsSpawned) continue;
                usedSlots.Add(other.SlotIndex);
            }

            int preferred = (int)(OwnerClientId % (ulong)PlayerSpawnPoint.MaxSlots);
            if (!usedSlots.Contains(preferred))
            {
                return preferred;
            }

            for (int s = 0; s < PlayerSpawnPoint.MaxSlots; s++)
            {
                if (!usedSlots.Contains(s))
                {
                    return s;
                }
            }

            return preferred;
        }

        public void ResetStateForNewMatch()
        {
            ResetState(ResolveNetworkSpawnPosition(slotIndex));
        }

        private void HandlePlayerLifeStateChanged(PlayerLifeState newState)
        {
            if (newState != PlayerLifeState.Alive)
            {
                CancelActiveReviveChannel();
                if ((!IsNetworkSessionActive || IsServer) && TryGetComponent(out PlayerFlashlight pf))
                {
                    pf.ServerForceSetEnabled(false);
                }
            }

            if (newState == PlayerLifeState.Escaped || newState == PlayerLifeState.Dead)
            {
                if (newState == PlayerLifeState.Escaped)
                {
                    SetEscapedVisualsHidden(true);
                }
                moveInput = Vector2.zero;
                currentVelocity = Vector2.zero;
                CurrentInteractable = null;

                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                    rb.constraints = RigidbodyConstraints2D.FreezeAll;
                }

                if (!IsNetworkSessionActive || IsOwner)
                {
                    UpdateSpectateCamera(advance: false);
                }
            }
            else if (newState == PlayerLifeState.Alive)
            {
                SetEscapedVisualsHidden(false);
                CurrentSpectateTargetName = null;
                if (rb != null)
                {
                    rb.constraints = RigidbodyConstraints2D.FreezeRotation;
                }
                if (!IsNetworkSessionActive || IsOwner)
                {
                    BindLocalCamera();
                }
            }
        }

        private void SetEscapedVisualsHidden(bool hidden)
        {
            if (capsuleCollider != null)
            {
                capsuleCollider.enabled = !hidden;
            }

            SpriteRenderer[] renderers = GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].enabled = !hidden;
                }
            }

            if (TryGetComponent(out PlayerFlashlight flashlight))
            {
                flashlight.enabled = !hidden;
            }

            PlayerFlashlightView flashlightView = GetComponentInChildren<PlayerFlashlightView>(true);
            if (flashlightView != null)
            {
                flashlightView.enabled = !hidden;
            }
        }

        public static string CurrentSpectateTargetName { get; private set; }

        private void UpdateSpectateCamera(bool advance)
        {
            CameraFollow cam = CameraFollow.Instance;
            if (cam == null) return;

            var candidates = new System.Collections.Generic.List<Transform>();
            var active = PlayerHealth.ActivePlayers;
            for (int i = 0; i < active.Count; i++)
            {
                PlayerHealth ph = active[i];
                if (ph == null || ph.gameObject == gameObject || ph.IsEscaped || ph.IsDead) continue;
                if (ph.TryGetComponent(out PlayerController pc) && pc.IsMonster) continue;
                candidates.Add(ph.transform);
            }

            if (candidates.Count == 0)
            {
                for (int i = 0; i < active.Count; i++)
                {
                    PlayerHealth ph = active[i];
                    if (ph != null && ph.gameObject != gameObject && !ph.IsEscaped && !ph.IsDead)
                    {
                        candidates.Add(ph.transform);
                    }
                }
            }

            if (candidates.Count == 0)
            {
                CurrentSpectateTargetName = null;
                return;
            }

            if (advance)
            {
                spectateTargetIndex = (spectateTargetIndex + 1) % candidates.Count;
            }
            else if (spectateTargetIndex >= candidates.Count)
            {
                spectateTargetIndex = 0;
            }

            Transform target = candidates[spectateTargetIndex];
            if (target.TryGetComponent(out PlayerRole pr))
            {
                CurrentSpectateTargetName = (pr.Data != null && !string.IsNullOrEmpty(pr.Data.displayName))
                    ? pr.Data.displayName
                    : pr.Role.ToString();
            }
            else
            {
                CurrentSpectateTargetName = target.name;
            }

            cam.SetTarget(target);
        }

        private void CancelActiveReviveChannel()
        {
            if (activeReviveChannelTarget != null)
            {
                activeReviveChannelTarget.CancelReviveChannel(this);
                activeReviveChannelTarget = null;
            }
        }

        private float GetSanityMoveSpeedMultiplier()
        {
            if (IsMonster) return 1f;
            if (!TryGetComponent(out PlayerSanityState sanity)) return 1f;

            var config = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            if (config != null)
            {
                return config.GetMoveSpeedMultiplier(sanity.Sanity);
            }

            if (sanity.Sanity <= 15f) return 0.76f;
            if (sanity.Sanity <= 40f) return 0.88f;
            return 1f;
        }

        /// <summary>
        /// Finds this slot's spawn point in the loaded scene. Supports both PlayerSpawnPoint and legacy SpawnPoint.
        /// </summary>
        private Vector2 ResolveNetworkSpawnPosition(int slot)
        {
            PlayerSpawnPoint[] points = FindObjectsByType<PlayerSpawnPoint>(FindObjectsInactive.Exclude);
            for (int i = 0; i < points.Length; i++)
            {
                if (points[i] != null && points[i].SlotIndex == slot)
                {
                    return points[i].Position;
                }
            }

            SpawnPoint[] legacyPoints = FindObjectsByType<SpawnPoint>(FindObjectsInactive.Exclude);
            for (int i = 0; i < legacyPoints.Length; i++)
            {
                if (legacyPoints[i] != null && legacyPoints[i].PlayerIndex == slot)
                {
                    return legacyPoints[i].Position;
                }
            }

            return transform.position;
        }

        /// <summary>Assigns this instance to a spawn slot so co-op can address P1–P4.</summary>
        public void BindSlot(int slot)
        {
            slotIndex = Mathf.Clamp(slot, 0, PlayerSpawnPoint.MaxSlots - 1);
            gameObject.name = slotIndex == 0 ? "Player" : $"Player_P{slotIndex + 1}";
            ApplySlotVisuals(slotIndex);
        }

        public void ApplySlotVisuals(int slot)
        {
            if (TryGetComponent(out SpriteRenderer sr))
            {
                bool isPlaceholder = sr.sprite == null
                    || sr.sprite.name.Contains("Placeholder")
                    || (sr.sprite.texture != null && sr.sprite.texture.width <= 16);

                if (isPlaceholder)
                {
                    int colorIndex = Mathf.Clamp(slot, 0, SlotColors.Length - 1);
                    sr.color = SlotColors[colorIndex];
                }
                else
                {
                    sr.color = Color.white;
                }
            }
            ApplyEquippedSkinVisuals();
        }

        private void HandleRoleChangedForSkin(SurvivorRole _)
        {
            if (!IsNetworkSessionActive || IsOwner)
            {
                SyncLocalEquippedSkin();
            }
            else
            {
                ApplyEquippedSkinVisuals();
            }
        }

        private void HandleStoreEquippedForSkin(string _) => SyncLocalEquippedSkin();
        private void HandleStoreCatalogUpdatedForSkin(System.Collections.Generic.List<TheLastSignal.Core.Backend.SkinDto> _) => SyncLocalEquippedSkin();

        private void HandleNetEquippedSkinChanged(FixedString64Bytes _, FixedString64Bytes __)
        {
            ApplyEquippedSkinVisuals();
        }

        public void SyncLocalEquippedSkin()
        {
            if (IsSpawned && !IsOwner) return;

            string roleKey = IsMonster
                ? "Shade"
                : (cachedPlayerRole != null ? cachedPlayerRole.Role.ToString() : "Engineer");
            string skinCode = TheLastSignal.Core.Backend.StoreManager.GetEquippedSkinCode(roleKey);
            if (skinCode.Length > 48) skinCode = skinCode.Substring(0, 48);

            if (IsNetworkSessionActive && IsSpawned)
            {
                if (IsServer)
                {
                    netEquippedSkinCode.Value = new FixedString64Bytes(skinCode);
                }
                else
                {
                    SetEquippedSkinServerRpc(new FixedString64Bytes(skinCode));
                }
            }
            else
            {
                offlineEquippedSkinCode = skinCode;
            }

            ApplyEquippedSkinVisuals();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void SetEquippedSkinServerRpc(FixedString64Bytes skinCode)
        {
            string val = skinCode.ToString();
            if (!string.IsNullOrEmpty(val) && !val.StartsWith("SKIN_", System.StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            netEquippedSkinCode.Value = new FixedString64Bytes(val.Length > 48 ? val.Substring(0, 48) : val);
        }

        private void ApplyEquippedSkinVisuals()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
                TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }

            string code = EquippedSkinCode;
            if (TryGetComponent(out TheLastSignal.Entities.Monster.ShadeVisualView shadeView))
            {
                shadeView.SetSkinCode(IsMonster ? code : string.Empty);
            }

            if (IsMonster)
            {
                if (skinAuraRenderer != null) skinAuraRenderer.enabled = false;
                return;
            }

            Color bodyTint = Color.white;
            Color auraColor = Color.clear;
            if (string.Equals(code, "SKIN_ENG_CYBER_RIG", System.StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(1.0f, 0.90f, 0.68f, 1f);
                auraColor = new Color(1.0f, 0.72f, 0.14f, 0.58f);
            }
            else if (string.Equals(code, "SKIN_DRONE_NIGHT_HAWK", System.StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(0.74f, 0.88f, 1.0f, 1f);
                auraColor = new Color(0.16f, 0.78f, 1.0f, 0.58f);
            }
            else if (string.Equals(code, "SKIN_LOG_BIOHAZARD_MEDIC", System.StringComparison.OrdinalIgnoreCase))
            {
                bodyTint = new Color(0.76f, 1.0f, 0.82f, 1f);
                auraColor = new Color(0.20f, 0.95f, 0.52f, 0.58f);
            }

            if (TryGetComponent(out SpriteRenderer sr))
            {
                bool isPlaceholder = sr.sprite == null
                    || sr.sprite.name.Contains("Placeholder")
                    || (sr.sprite.texture != null && sr.sprite.texture.width <= 16);
                if (!isPlaceholder)
                {
                    sr.color = bodyTint;
                }
            }

            if (auraColor.a > 0.01f)
            {
                EnsureSkinAuraRenderer();
                if (skinAuraRenderer != null)
                {
                    skinAuraRenderer.color = auraColor;
                    skinAuraRenderer.enabled = true;
                }
            }
            else if (skinAuraRenderer != null)
            {
                skinAuraRenderer.enabled = false;
            }
        }

        private void EnsureSkinAuraRenderer()
        {
            if (skinAuraRenderer != null) return;
            GameObject go = new GameObject("SkinCosmeticAura");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, -0.26f, 0f);
            go.transform.localScale = new Vector3(1.15f, 0.58f, 1f);
            skinAuraRenderer = go.AddComponent<SpriteRenderer>();
            skinAuraRenderer.sprite = GetOrCreateSkinAuraSprite();
            skinAuraRenderer.sortingLayerName = SortingLayer.NameToID("Characters") != 0 ? "Characters" : "Default";
            skinAuraRenderer.sortingOrder = -5;
        }

        private static Sprite GetOrCreateSkinAuraSprite()
        {
            if (cachedSkinAuraSprite != null) return cachedSkinAuraSprite;
            int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ring = Mathf.Exp(-Mathf.Pow((r - 0.78f) / 0.14f, 2f));
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(ring)));
                }
            }
            tex.Apply();
            cachedSkinAuraSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 64f);
            return cachedSkinAuraSprite;
        }

        public void SetControlEnabled(bool enabled)
        {
            controlEnabled = enabled;
            if (!enabled)
            {
                if (!IsNetworkSessionActive || IsOwner)
                {
                    GameAudioDirector.StopLocalMovementAudio();
                }
                CancelActiveReviveChannel();
                isSprintHeld = false;
                moveInput = Vector2.zero;
                currentVelocity = Vector2.zero;
                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.constraints = RigidbodyConstraints2D.FreezeAll;
                    lockedAnchorPosition = rb.position;
                    isPositionLocked = true;
                }
            }
            else
            {
                if (rb != null)
                {
                    rb.constraints = RigidbodyConstraints2D.FreezeRotation;
                    rb.linearVelocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                }
                isPositionLocked = false;
                if (!TryGetComponent(out ShadeStunState stun) || !stun.IsStunned)
                {
                    isMovementLocked = false;
                }
                if (!IsMonster && speedMultiplier <= 0.001f)
                {
                    speedMultiplier = 1.0f;
                }
            }
        }

        /// <summary>
        /// Teleports the player to <paramref name="worldPosition"/> and clears movement / interactable state.
        /// </summary>
        public void ResetState(Vector2 worldPosition)
        {
            hasReceivedReconnectRestore = false;
            if (rb == null)
            {
                rb = GetComponent<Rigidbody2D>();
            }

            if (staggerCoroutine != null)
            {
                StopCoroutine(staggerCoroutine);
                staggerCoroutine = null;
            }
            knockbackVelocity = Vector2.zero;
            speedMultiplier = 1.0f;
            preStaggerSpeedMultiplier = 1.0f;
            isMovementLocked = false;
            CancelActiveReviveChannel();
            SetEscapedVisualsHidden(false);
            moveInput = Vector2.zero;
            currentVelocity = Vector2.zero;
            facingDirection = Vector2.down;
            facing = PlayerDirection.Down;
            CurrentInteractable = null;
            controlEnabled = false;

            rb.linearVelocity = Vector2.zero;
            rb.angularVelocity = 0f;
            rb.position = worldPosition;
            transform.position = new Vector3(worldPosition.x, worldPosition.y, transform.position.z);
            lastRemotePosition = transform.position;
            lockedAnchorPosition = worldPosition;
            isPositionLocked = true;
            rb.constraints = RigidbodyConstraints2D.FreezeAll;

            if (playerHealth != null)
            {
                playerHealth.ResetHealth();
            }

            if (TryGetComponent(out PlayerSanityState sanityState))
            {
                sanityState.ResetSanity();
            }

            if (TryGetComponent(out PlayerStamina stamina))
            {
                stamina.ResetForNewMatch();
            }

            if (TryGetComponent(out LogisticsStunAbility stunAbility))
            {
                stunAbility.ResetCooldown();
            }

            if (TryGetComponent(out PlayerFlashlight pf))
            {
                pf.ResetSyncState();
                if (!IsNetworkSessionActive)
                {
                    pf.ServerForceSetEnabled(!IsMonster);
                }
            }

            if (IsSpawned && IsOwner)
            {
                if (netIsMoving.Value) netIsMoving.Value = false;
                if (netIsSprinting.Value) netIsSprinting.Value = false;
            }

            BindLocalCamera();
        }

        private void BindLocalCamera()
        {
            if (IsSpawned)
            {
                if (!IsOwner)
                {
                    return;
                }
            }
            else if (slotIndex != 0)
            {
                return;
            }

            UnityEngine.Camera mainCamera = UnityEngine.Camera.main;
            if (mainCamera != null && mainCamera.TryGetComponent(out CameraFollow cameraFollow))
            {
                cameraFollow.SetTarget(transform);
            }

            // Ensure Survivor Chat & tactical/terror HUDs are instantiated on local client
            TheLastSignal.UI.SurvivorChatUI.GetOrCreateInstance();
            TheLastSignal.UI.ShadeTerrorHUD.GetOrCreate();
            TheLastSignal.UI.TacticalPingHUD.GetOrCreate();
        }

        private void Update()
        {
            if ((!IsNetworkSessionActive || IsServer) && playerStamina != null && !IsMonster &&
                !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible && !TheLastSignal.UI.PauseMenuUI.IsPaused)
            {
                var bal = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
                float drain = bal != null ? bal.staminaDrainPerSec : 18f;
                float regen = bal != null ? bal.staminaRegenPerSec : 14f;
                playerStamina.TickSprint(IsSprinting, Time.deltaTime, drain, regen);
            }

            if (IsSpawned && !IsOwner)
            {
                // Remote proxy: derive displacement speed for smooth animation fallback
                Vector3 currentPos = transform.position;
                float dt = Time.deltaTime > 0f ? Time.deltaTime : 0.02f;
                float speedSqr = (currentPos - lastRemotePosition).sqrMagnitude / (dt * dt);
                isRemoteMoving = speedSqr > 0.01f;
                lastRemotePosition = currentPos;
                UpdateFootstepAudio(dt, false);
                return;
            }

            if (playerHealth != null && playerHealth.IsEscaped)
            {
                GameAudioDirector.StopLocalMovementAudio();
                CancelActiveReviveChannel();
                isSprintHeld = false;
                moveInput = Vector2.zero;
                currentVelocity = Vector2.zero;
                CurrentInteractable = null;

                Keyboard kb = Keyboard.current;
                if (kb != null &&
                    !TheLastSignal.UI.SurvivorChatUI.IsTyping &&
                    !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                    !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible &&
                    !TheLastSignal.UI.HUDManager.IsEndMatchVisible &&
                    (kb.tabKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame))
                {
                    UpdateSpectateCamera(advance: true);
                }

                if (IsSpawned && IsOwner)
                {
                    if (netIsMoving.Value) netIsMoving.Value = false;
                    if (netIsSprinting.Value) netIsSprinting.Value = false;
                }
                return;
            }

            if (!controlEnabled || (playerHealth != null && playerHealth.IsDead))
            {
                GameAudioDirector.StopLocalMovementAudio();
                CancelActiveReviveChannel();
                isSprintHeld = false;
                moveInput = Vector2.zero;
                currentVelocity = Vector2.zero;
                CurrentInteractable = null;
                if (IsSpawned && IsOwner)
                {
                    if (netIsMoving.Value) netIsMoving.Value = false;
                    if (netIsSprinting.Value) netIsSprinting.Value = false;
                }

                if (playerHealth != null && playerHealth.IsDead && (!IsNetworkSessionActive || IsOwner))
                {
                    Keyboard kb = Keyboard.current;
                    Mouse mouse = Mouse.current;
                    bool switchKeyPressed = (kb != null && (kb.tabKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame)) ||
                                            (mouse != null && mouse.leftButton.wasPressedThisFrame);
                    if (switchKeyPressed &&
                        !TheLastSignal.UI.SurvivorChatUI.IsTyping &&
                        !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                        !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible &&
                        !TheLastSignal.UI.HUDManager.IsEndMatchVisible)
                    {
                        UpdateSpectateCamera(advance: true);
                    }
                }
                return;
            }

            ReadMovementInput();
            bool isStunned = shadeStunState != null && shadeStunState.IsStunned;
            if (!isMovementLocked && !isStunned)
            {
                UpdateInteractionDetection();
                HandleInteractionInput();
            }
            else
            {
                CancelActiveReviveChannel();
                CurrentInteractable = null;
            }
            UpdateFootstepAudio(Time.deltaTime, true);

            bool canPlayMovementAudio = !IsMonster &&
                (playerHealth == null || playerHealth.IsAlive) &&
                IsMoving &&
                !UI.RoomLobbyUI.IsLobbyVisible &&
                !UI.PauseMenuUI.IsPaused &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying);
            GameAudioDirector.SetLocalSprintAudioActive(canPlayMovementAudio && IsSprinting);
            GameAudioDirector.SetLocalWalkAudioActive(canPlayMovementAudio && !IsSprinting);

            if (IsSprinting)
            {
                sprintNoiseTimer -= Time.deltaTime;
                if (sprintNoiseTimer <= 0f)
                {
                    sprintNoiseTimer = SprintNoiseInterval;
                    Vector2 noisePos = rb != null ? rb.position : (Vector2)transform.position;
                    float sprintRadius = SprintNoiseRadiusValue;
                    TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(
                        noisePos,
                        sprintRadius,
                        false,
                        new Color(0.55f, 0.85f, 1.0f, 0.40f));
                    if (IsNetworkSessionActive && IsOwner && !IsMonster)
                    {
                        RequestSprintNoiseServerRpc(noisePos, sprintRadius);
                    }
                }
            }
            else
            {
                sprintNoiseTimer = 0.15f;
            }

            // Replicate movement state for other clients to read
            if (IsSpawned && IsOwner)
            {
                bool moving = IsMoving;
                if (netIsMoving.Value != moving)
                {
                    netIsMoving.Value = moving;
                }

                bool sprinting = IsSprinting;
                if (netIsSprinting.Value != sprinting)
                {
                    netIsSprinting.Value = sprinting;
                }

                if ((netFacingDirection.Value - facingDirection).sqrMagnitude > 0.001f)
                {
                    netFacingDirection.Value = facingDirection;
                    netFacing.Value = facing;
                }
            }
        }

        private void UpdateFootstepAudio(float dt, bool isLocalPlayer)
        {
            if (IsMonster) return;
            if (playerHealth != null && !playerHealth.IsAlive) return;
            if (isLocalPlayer && (UI.RoomLobbyUI.IsLobbyVisible || UI.PauseMenuUI.IsPaused || (GameManager.Instance != null && !GameManager.Instance.IsPlaying)))
            {
                return;
            }

            bool moving = IsMoving;
            if (!moving)
            {
                footstepTimer = Mathf.Min(footstepTimer, 0.14f);
                return;
            }

            bool sprinting = IsSprinting;
            bool usingCustomLoop = isLocalPlayer &&
                (sprinting ? GameAudioDirector.HasCustomSprintLoop() : GameAudioDirector.HasCustomWalkLoop());
            if (usingCustomLoop)
            {
                footstepTimer = 0.1f;
                return;
            }
            footstepTimer -= dt;
            if (footstepTimer <= 0f)
            {
                footstepTimer = sprinting
                    ? UnityEngine.Random.Range(0.28f, 0.34f)
                    : UnityEngine.Random.Range(0.43f, 0.50f);
                GameAudioDirector.PlayFootstep(transform.position, isLocalPlayer, sprinting);
            }
        }

        private void HandleInteractionInput()
        {
            if (TheLastSignal.UI.SurvivorChatUI.IsTyping)
            {
                CancelActiveReviveChannel();
                return;
            }
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                CancelActiveReviveChannel();
                return;
            }

            // F-06: Channeled [E] hold for reviving a downed teammate
            PlayerHealth reviveTarget = null;
            if ((playerHealth == null || playerHealth.IsAlive) && !IsMonster && CurrentInteractable != null)
            {
                if (CurrentInteractable != lastCachedReviveCollider)
                {
                    lastCachedReviveCollider = CurrentInteractable;
                    cachedReviveTargetHealth = CurrentInteractable.GetComponent<PlayerHealth>();
                    if (cachedReviveTargetHealth == null)
                    {
                        cachedReviveTargetHealth = CurrentInteractable.GetComponentInParent<PlayerHealth>();
                    }
                }
                reviveTarget = cachedReviveTargetHealth;
                if (reviveTarget != null && !reviveTarget.CanInteract(this))
                {
                    reviveTarget = null;
                }
            }
            else
            {
                lastCachedReviveCollider = null;
                cachedReviveTargetHealth = null;
            }

            if (reviveTarget != null && keyboard.eKey.isPressed)
            {
                if (activeReviveChannelTarget != null && activeReviveChannelTarget != reviveTarget)
                {
                    activeReviveChannelTarget.CancelReviveChannel(this);
                }

                activeReviveChannelTarget = reviveTarget;
                reviveTarget.BeginOrTickRevive(this, Time.deltaTime);
                return;
            }

            CancelActiveReviveChannel();

            if (keyboard.eKey.wasPressedThisFrame && reviveTarget == null)
            {
                TriggerInteraction();
            }
        }

        /// <summary>
        /// Attempts to interact with <see cref="CurrentInteractable"/>.
        /// Story 3.5: Door and ReactorCoreConsole are Host-authoritative — Door routes through its own
        /// NetworkVariable-backed ServerRpc internally (see DoorController.Interact), and
        /// ReactorCoreConsole is special-cased here to route through NetworkGameState's ServerRpc, since
        /// its authoritative bool lives there (a console can't itself be a NetworkBehaviour — see
        /// ReactorCoreConsole.ApplyNetworkActivation). Everything else (TaskLocation, StationView, ...)
        /// still resolves purely locally per peer.
        /// // TODO: Task Ticket System synchronization not yet implemented.
        /// </summary>
        public void TriggerInteraction()
        {
            if (playerHealth != null && !playerHealth.IsAlive)
            {
                return;
            }

            if (CurrentInteractable == null)
            {
                return;
            }

            // If this object is an active TaskLocation repair station (e.g. TaskLoc_ReactorCore also carrying a legacy ReactorCoreConsole),
            // prioritize TaskLocation minigame repair over instant reactor activation.
            TaskLocation taskLoc = CurrentInteractable.GetComponent<TaskLocation>();
            if (taskLoc == null) taskLoc = CurrentInteractable.GetComponentInParent<TaskLocation>();
            if (taskLoc != null && taskLoc.CanInteract(this))
            {
                taskLoc.Interact(this);
                return;
            }

            if (TryResolveReactorInteractable(CurrentInteractable, out _, out IInteractable reactorTarget))
            {
                if (!reactorTarget.CanInteract(this))
                {
                    return;
                }

                if (IsSpawned && NetworkGameState.Instance != null)
                {
                    NetworkGameState.Instance.RequestActivateReactorRpc();
                }
                else
                {
                    reactorTarget.Interact(this);
                }
                return;
            }

            // Unified IInteractable (check all components on target/parents so one locked component doesn't mask an active one)
            IInteractable[] directInteractables = CurrentInteractable.GetComponents<IInteractable>();
            for (int i = 0; i < directInteractables.Length; i++)
            {
                if (directInteractables[i] != null && directInteractables[i].CanInteract(this))
                {
                    directInteractables[i].Interact(this);
                    return;
                }
            }

            IInteractable[] parentInteractables = CurrentInteractable.GetComponentsInParent<IInteractable>();
            for (int i = 0; i < parentInteractables.Length; i++)
            {
                if (parentInteractables[i] != null && parentInteractables[i].CanInteract(this))
                {
                    parentInteractables[i].Interact(this);
                    return;
                }
            }
        }

        private static bool TryResolveReactorInteractable(
            Collider2D hit,
            out ReactorCoreConsole console,
            out IInteractable interactable)
        {
            if (hit.TryGetComponent(out console) ||
                hit.GetComponentInParent<ReactorCoreConsole>() is { } parentConsole && (console = parentConsole) != null)
            {
                interactable = console;
                return true;
            }

            if (hit.TryGetComponent(out ReactorCoreInteractionProxy proxy) ||
                hit.GetComponentInParent<ReactorCoreInteractionProxy>() is { } parentProxy && (proxy = parentProxy) != null)
            {
                console = proxy.TargetReactor;
                interactable = proxy;
                return console != null;
            }

            interactable = null;
            return false;
        }


        private void FixedUpdate()
        {
            if (IsSpawned && !IsOwner)
            {
                return;
            }

            if (playerHealth != null && playerHealth.IsEscaped)
            {
                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                }
                return;
            }

            if (!controlEnabled || isMovementLocked || (playerHealth != null && playerHealth.IsDead))
            {
                if (isPositionLocked && rb != null)
                {
                    rb.position = lockedAnchorPosition;
                    rb.linearVelocity = Vector2.zero;
                }
                else if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                }
                return;
            }

            ApplyMovement(moveInput);
            if (rb != null)
            {
                rb.linearVelocity = Vector2.zero;
            }
        }

        public void SyncLockedAnchor(Vector2 worldPosition)
        {
            lockedAnchorPosition = worldPosition;
            if (rb != null)
            {
                rb.position = worldPosition;
            }
        }

        /// <summary>
        /// Reads raw keyboard state via the new Input System.
        /// </summary>
        private void ReadMovementInput()
        {
            if (IsSpawned && !IsOwner)
            {
                return;
            }

            bool isStunned = shadeStunState != null && shadeStunState.IsStunned;
            if (TheLastSignal.UI.SurvivorChatUI.IsTyping || isMovementLocked || isStunned)
            {
                isSprintHeld = false;
                moveInput = Vector2.zero;
                return;
            }

            if (botInputOverrideActive)
            {
                isSprintHeld = botSprintHeld;
                moveInput = botMoveDirection;
                if (moveInput.sqrMagnitude > 0.0001f)
                {
                    facingDirection = moveInput.normalized;
                    facing = ResolveCardinalDirection(moveInput);
                }
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                isSprintHeld = false;
                moveInput = Vector2.zero;
                return;
            }

            isSprintHeld = !TheLastSignal.UI.SurvivorChatUI.IsTyping &&
                (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);

            float x = 0f;
            float y = 0f;

            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed)
            {
                x -= 1f;
            }
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed)
            {
                x += 1f;
            }
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed)
            {
                y -= 1f;
            }
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed)
            {
                y += 1f;
            }

            moveInput = Vector2.ClampMagnitude(new Vector2(x, y), 1f);

            if (moveInput.sqrMagnitude > 0.0001f)
            {
                facingDirection = moveInput.normalized;
                facing = ResolveCardinalDirection(moveInput);
            }
        }

        private static PlayerDirection ResolveCardinalDirection(Vector2 input)
        {
            if (Mathf.Abs(input.x) >= Mathf.Abs(input.y))
            {
                return input.x >= 0f ? PlayerDirection.Right : PlayerDirection.Left;
            }

            return input.y >= 0f ? PlayerDirection.Up : PlayerDirection.Down;
        }

        private void ApplyMovement(Vector2 direction)
        {
            if (speedMultiplier <= 0.001f)
            {
                currentVelocity = Vector2.zero;
                if (knockbackVelocity.sqrMagnitude > 0.0001f)
                {
                    rb.MovePosition(rb.position + (knockbackVelocity * Time.fixedDeltaTime));
                }
                return;
            }

            float speed = MoveSpeed * speedMultiplier * GetSanityMoveSpeedMultiplier();
            if (IsSprinting)
            {
                speed *= SprintMultiplierValue;
            }
            if (playerHealth != null && playerHealth.IsDowned)
            {
                speed *= playerHealth.DownedCrawlSpeedMultiplier;
            }

            Vector2 targetVelocity = direction * speed;
            float rate = direction.sqrMagnitude > 0.0001f ? acceleration : deceleration;
            currentVelocity = Vector2.MoveTowards(currentVelocity, targetVelocity, rate * Time.fixedDeltaTime);

            Vector2 moveDelta = currentVelocity * Time.fixedDeltaTime;

            if (enableCornerAssist && currentVelocity.sqrMagnitude > 0.01f)
            {
                Vector2 nudge = CalculateCornerNudge(currentVelocity.normalized);
                if (nudge != Vector2.zero)
                {
                    float originalMagnitude = moveDelta.magnitude;
                    moveDelta = (moveDelta + nudge).normalized * originalMagnitude;
                }
            }

            Vector2 targetPosition = rb.position + moveDelta + (knockbackVelocity * Time.fixedDeltaTime);
            if (IsMonster && TheLastSignal.Systems.Monster.ShadeNavMeshWorld.IsPositionInAirlock(targetPosition, 0.28f))
            {
                targetPosition = TheLastSignal.Systems.Monster.ShadeNavMeshWorld.ClampOutsideAirlock(targetPosition, rb.position, 0.28f);
            }
            rb.MovePosition(targetPosition);
        }

        private readonly RaycastHit2D[] cornerRaycastBuffer = new RaycastHit2D[8];

        private RaycastHit2D RaycastSolid(Vector2 origin, Vector2 direction, float distance, LayerMask layerMask)
        {
            ContactFilter2D filter = new ContactFilter2D();
            filter.useTriggers = false;
            filter.SetLayerMask(layerMask);

            int count = Physics2D.Raycast(origin, direction, filter, cornerRaycastBuffer, distance);
            RaycastHit2D closestHit = default;
            float minDistance = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                RaycastHit2D hit = cornerRaycastBuffer[i];
                if (hit.collider != null && !hit.collider.isTrigger && hit.collider != capsuleCollider)
                {
                    if (hit.distance < minDistance)
                    {
                        minDistance = hit.distance;
                        closestHit = hit;
                    }
                }
            }

            return closestHit;
        }

        private Vector2 CalculateCornerNudge(Vector2 moveDir)
        {
            Vector2 pos = rb.position;
            Vector2 perp = new Vector2(-moveDir.y, moveDir.x);

            RaycastHit2D leftHit = RaycastSolid(pos - perp * cornerSideOffset, moveDir, cornerRayDistance, collisionLayers);
            RaycastHit2D rightHit = RaycastSolid(pos + perp * cornerSideOffset, moveDir, cornerRayDistance, collisionLayers);

            if (leftHit.collider != null && rightHit.collider != null)
            {
                return Vector2.zero;
            }

            if (leftHit.collider != null && rightHit.collider == null)
            {
                if (RaycastSolid(pos, perp, cornerSideOffset + 0.1f, collisionLayers).collider == null)
                {
                    return perp * (cornerNudgeSpeed * Time.fixedDeltaTime);
                }
            }
            else if (rightHit.collider != null && leftHit.collider == null)
            {
                if (RaycastSolid(pos, -perp, cornerSideOffset + 0.1f, collisionLayers).collider == null)
                {
                    return -perp * (cornerNudgeSpeed * Time.fixedDeltaTime);
                }
            }

            return Vector2.zero;
        }

        private void UpdateInteractionDetection()
        {
            if (Time.unscaledTime < nextInteractionScanTime)
            {
                return;
            }
            nextInteractionScanTime = Time.unscaledTime + 0.08f;

            Vector2 playerPos = rb != null ? rb.position : (Vector2)transform.position;
            int hitCount = Physics2D.OverlapCircle(playerPos, interactionRange, interactionFilter, interactionHitBuffer);

            if (hitCount == 0)
            {
                CurrentInteractable = null;
                return;
            }

            Collider2D facedHit = null;
            float facedBestDot = facingDotThreshold;
            Collider2D closestHit = null;
            float closestSqrDistance = float.MaxValue;

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D hit = interactionHitBuffer[i];
                if (hit == null || hit == capsuleCollider || hit.gameObject == gameObject)
                {
                    continue;
                }

                var coreInteractable = hit.GetComponent<IInteractable>();
                if (coreInteractable == null) coreInteractable = hit.GetComponentInParent<IInteractable>();
                var entityInteractable = hit.GetComponent<TheLastSignal.Entities.Interaction.IInteractable>();
                if (entityInteractable == null) entityInteractable = hit.GetComponentInParent<TheLastSignal.Entities.Interaction.IInteractable>();
                bool isDoor = hit.TryGetComponent(out DoorController door) || (door = hit.GetComponentInParent<DoorController>()) != null;

                if (coreInteractable == null && entityInteractable == null && !isDoor)
                {
                    continue;
                }

                bool canInteract = (coreInteractable != null && coreInteractable.CanInteract(this))
                    || (entityInteractable != null && entityInteractable.CanInteract(this))
                    || (door != null && door.CanInteract(this));
                if (!canInteract)
                {
                    continue;
                }

                Vector2 closestPoint = hit.ClosestPoint(playerPos);
                Vector2 toHit = closestPoint - playerPos;
                float sqrDistance = toHit.sqrMagnitude;

                if (sqrDistance < closestSqrDistance)
                {
                    closestSqrDistance = sqrDistance;
                    closestHit = hit;
                }

                // If player is directly inside or overlapping the collider (e.g. passing through open door), treat as faced
                if (sqrDistance <= 0.04f)
                {
                    facedHit = hit;
                }
                else
                {
                    float dot = Vector2.Dot(toHit.normalized, facingDirection);
                    if (dot > facedBestDot)
                    {
                        facedBestDot = dot;
                        facedHit = hit;
                    }
                }
            }

            // Prefer object faced directly; otherwise pick closest interactable within range
            CurrentInteractable = facedHit != null ? facedHit : (closestSqrDistance <= (interactionRange * interactionRange) ? closestHit : null);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(transform.position, interactionRange);

            if (enableCornerAssist)
            {
                Vector2 pos = Application.isPlaying && rb != null ? rb.position : (Vector2)transform.position;
                Vector2 dir = facingDirection.sqrMagnitude > 0.001f ? facingDirection : Vector2.down;
                Vector2 perp = new Vector2(-dir.y, dir.x);

                Gizmos.color = Color.cyan;
                Gizmos.DrawRay(pos - perp * cornerSideOffset, dir * cornerRayDistance);
                Gizmos.DrawRay(pos + perp * cornerSideOffset, dir * cornerRayDistance);
            }
        }

        // =====================================================================
        // TACTICAL PING REPLICATION (1-key [G] & Drone Radar Share)
        // =====================================================================

        public void SendTacticalPing(Vector2 worldPos, TheLastSignal.UI.TacticalPingType pingType, string senderLabel, float duration = 5.5f)
        {
            if (IsMonster) return;
            string safeLabel = string.IsNullOrEmpty(senderLabel) ? "Survivor" : senderLabel;
            if (safeLabel.Length > 24) safeLabel = safeLabel.Substring(0, 24);

            if (IsNetworkSessionActive && IsSpawned)
            {
                if (!IsOwner) return;
                RequestTacticalPingServerRpc(worldPos, (byte)pingType, new FixedString64Bytes(safeLabel), duration);
            }
            else
            {
                TheLastSignal.UI.TacticalPingHUD.SpawnPing(worldPos, pingType, safeLabel, duration);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestTacticalPingServerRpc(Vector2 worldPos, byte pingTypeRaw, FixedString64Bytes senderLabel, float duration)
        {
            if (IsMonster) return;
            if (playerHealth != null && (playerHealth.IsDead || playerHealth.IsEscaped)) return;
            if (float.IsNaN(worldPos.x) || float.IsNaN(worldPos.y) || float.IsInfinity(worldPos.x) || float.IsInfinity(worldPos.y)) return;
            if (!System.Enum.IsDefined(typeof(TheLastSignal.UI.TacticalPingType), pingTypeRaw)) return;
            if (Time.unscaledTime - lastPingServerTime < 1.0f) return;

            lastPingServerTime = Time.unscaledTime;
            GameManager.Instance?.NotifyServerPlayerActivity(OwnerClientId);
            float clampedDuration = Mathf.Clamp(duration, 1.5f, 8.0f);

            if (NetworkManager.Singleton == null) return;
            var targets = new System.Collections.Generic.List<ulong>();
            var clients = NetworkManager.Singleton.ConnectedClientsList;
            for (int i = 0; i < clients.Count; i++)
            {
                NetworkClient client = clients[i];
                if (client.PlayerObject == null) continue;
                if (client.PlayerObject.TryGetComponent(out PlayerController pc) && pc.IsMonster) continue;
                targets.Add(client.ClientId);
            }
            if (targets.Count == 0) return;

            ClientRpcParams rpcParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = targets }
            };
            BroadcastTacticalPingClientRpc(worldPos, pingTypeRaw, senderLabel, clampedDuration, rpcParams);
        }

        [ClientRpc]
        private void BroadcastTacticalPingClientRpc(Vector2 worldPos, byte pingTypeRaw, FixedString64Bytes senderLabel, float duration, ClientRpcParams rpcParams = default)
        {
            if (Local != null && Local.IsMonster) return;
            var pingType = (TheLastSignal.UI.TacticalPingType)pingTypeRaw;
            TheLastSignal.UI.TacticalPingHUD.SpawnPing(worldPos, pingType, senderLabel.ToString(), duration);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestSprintNoiseServerRpc(Vector2 noisePos, float radius)
        {
            if (IsMonster) return;
            if (playerHealth != null && !playerHealth.IsAlive) return;
            if (float.IsNaN(noisePos.x) || float.IsNaN(noisePos.y) || float.IsInfinity(noisePos.x) || float.IsInfinity(noisePos.y)) return;
            if (((Vector2)transform.position - noisePos).sqrMagnitude > 6.25f) return;
            if (!sprintNoiseRateLimiter.TryConsume(OwnerClientId, Time.unscaledTime)) return;
            GameManager.Instance?.NotifyServerPlayerActivity(OwnerClientId);
            float clampedRadius = Mathf.Clamp(radius, 1f, 14f);
            BroadcastSprintNoiseClientRpc(noisePos, clampedRadius);
        }

        [ClientRpc]
        private void BroadcastSprintNoiseClientRpc(Vector2 noisePos, float radius)
        {
            if (IsOwner) return;
            if (Local == null || !Local.IsMonster) return;
            TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(
                noisePos,
                radius,
                false,
                new Color(0.55f, 0.85f, 1.0f, 0.40f));
        }
    }
}
