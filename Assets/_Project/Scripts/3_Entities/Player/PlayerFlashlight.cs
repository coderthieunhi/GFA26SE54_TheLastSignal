using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Server-authoritative per-Survivor flashlight. Owns the two replicated values (on/aim) and the
    /// server-only GameplayLightSource describing the cone for LightingController. Mirrors
    /// PlayerHealth's shape: NetworkVariable&lt;T&gt; (Server write, Everyone read), a ServerRpc entry
    /// point per input, and an offline/local fallback when there is no NetworkManager at all.
    ///
    /// Aim direction: the cone aims from the player's position toward the mouse cursor's world
    /// position (standard top-down mouse-look), computed locally by the owner each frame via
    /// Camera.main.ScreenToWorldPoint and sent through the same quantized RequestAim path as before.
    /// Falls back to the player's movement-facing direction (PlayerController.FacingDirection) if no
    /// Mouse device or Camera.main is available (e.g. controller-only input).
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class PlayerFlashlight : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        [Header("Config")]
        [SerializeField] private FlashlightConfigSO config;

        [Header("Cone Source (child GameObject so its visuals strip independently of the player sprite)")]
        [SerializeField] private GameplayLightSource coneSource;

        private readonly NetworkVariable<bool> flashlightOn = new NetworkVariable<bool>(
            true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> aimAngleDegrees = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private PlayerController playerController;
        private PlayerHealth playerHealth;
        private UnityEngine.Camera cachedCamera;
        private float lastSentAngle;
        private bool hasSentNetworkAngle;
        private float sendCooldownRemaining;
        private float resyncTimer;

        // Offline fallback (no NetworkManager at all — Epic 1 single-player/solo practice).
        private bool offlineOn = true;

        public FlashlightConfigSO Config => config;
        public bool IsOn => IsNetworkSessionActive && IsSpawned ? flashlightOn.Value : offlineOn;
        public float AimAngleDegrees => IsNetworkSessionActive && IsSpawned ? aimAngleDegrees.Value : lastSentAngle;

        /// <summary>The id GameplayLightSource.OwnerId was set to for this flashlight's cone — SanitySystem
        /// reads this so its "exclude my own cone" check (LightingController.IsLitExcludingOwner) uses the
        /// exact same string the cone itself was registered under.</summary>
        public string OwnerIdString => coneSource != null ? coneSource.OwnerId : string.Empty;

        public event System.Action<bool> OnFlashlightToggled;
        public event System.Action<float> OnAimChanged;

        private void Awake()
        {
            playerController = GetComponent<PlayerController>();
            playerHealth = GetComponent<PlayerHealth>();

            if (coneSource == null)
            {
                coneSource = GetComponentInChildren<GameplayLightSource>();
            }

            if (coneSource != null && config != null)
            {
                coneSource.ConfigureCone(config.Range, config.ConeAngleDegrees);
            }
        }

        public void ResetSyncState()
        {
            hasSentNetworkAngle = false;
            lastSentAngle = 0f;
            sendCooldownRemaining = 0f;
            resyncTimer = 0f;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            ResetSyncState();

            flashlightOn.OnValueChanged += HandleOnChanged;
            aimAngleDegrees.OnValueChanged += HandleAimChanged;

            bool isMonsterRole = playerController != null && playerController.IsMonster;

            if (IsServer)
            {
                flashlightOn.Value = !isMonsterRole;
            }

            if (coneSource != null)
            {
                coneSource.SetOwnerId(OwnerClientId.ToString());
                coneSource.ServerSetEnabled(!isMonsterRole && flashlightOn.Value);
                coneSource.ServerSetAimAngle(aimAngleDegrees.Value);
            }

            OnFlashlightToggled?.Invoke(IsOn);
            OnAimChanged?.Invoke(AimAngleDegrees);
        }

        public override void OnNetworkDespawn()
        {
            flashlightOn.OnValueChanged -= HandleOnChanged;
            aimAngleDegrees.OnValueChanged -= HandleAimChanged;
            base.OnNetworkDespawn();
        }

        private void Start()
        {
            if (!IsNetworkSessionActive && coneSource != null && config != null)
            {
                bool isMonsterRole = playerController != null && playerController.IsMonster;
                if (isMonsterRole) offlineOn = false;
                coneSource.SetOwnerId("offline");
                coneSource.ServerSetEnabled(offlineOn);
                OnFlashlightToggled?.Invoke(offlineOn);
            }
        }

        private void Update()
        {
            if (playerController != null && playerController.IsMonster)
            {
                if (offlineOn || (coneSource != null && coneSource.IsEnabled))
                {
                    offlineOn = false;
                    coneSource?.ServerSetEnabled(false);
                    OnFlashlightToggled?.Invoke(false);
                }
                if (IsNetworkSessionActive && IsSpawned && IsServer && flashlightOn.Value)
                {
                    flashlightOn.Value = false;
                }
                return;
            }

            bool isLocalOwner = (IsNetworkSessionActive && IsSpawned) ? IsOwner : !IsNetworkSessionActive;
            if (!isLocalOwner ||
                RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsEndMatchVisible ||
                HUDManager.IsAnyGameplayModalOpen ||
                DroneController.IsLocalOperatorFlying ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying))
            {
                return;
            }

            if (playerHealth != null && !playerHealth.IsAlive)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (!SurvivorChatUI.IsTyping && keyboard != null && keyboard.fKey.wasPressedThisFrame)
            {
                RequestToggle();
            }

            // Smooth local visual aim for owning player every frame
            float rawAngle = MouseAimAngle();
            OnAimChanged?.Invoke(rawAngle);
            if (!IsNetworkSessionActive && coneSource != null)
            {
                coneSource.ServerSetAimAngle(rawAngle);
            }

            if (IsNetworkSessionActive && IsSpawned)
            {
                // Rate-limited, quantized unreliable network sync (~12.5 Hz max when changed, plus 1 Hz drift check).
                sendCooldownRemaining -= Time.deltaTime;
                resyncTimer -= Time.deltaTime;
                float currentAngle = QuantizeAngle(rawAngle);
                bool angleChanged = !hasSentNetworkAngle || !Mathf.Approximately(currentAngle, lastSentAngle);
                bool needsResync = resyncTimer <= 0f && !Mathf.Approximately(currentAngle, aimAngleDegrees.Value);
                if (sendCooldownRemaining <= 0f && (angleChanged || needsResync))
                {
                    hasSentNetworkAngle = true;
                    lastSentAngle = currentAngle;
                    sendCooldownRemaining = config != null ? config.AimSendIntervalSeconds : 0.08f;
                    resyncTimer = 1.0f;
                    RequestAim(currentAngle);
                }
            }
        }

        /// <summary>Angle from the player's position to the mouse cursor's world position. Orthographic
        /// 2D camera: ScreenToWorldPoint needs a z equal to the camera's distance from the world's z=0
        /// plane (the player's own plane), not the mouse's screen z (which Mouse.position has none of).</summary>
        private float MouseAimAngle()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                return FacingToAngle();
            }

            if (cachedCamera == null)
            {
                cachedCamera = UnityEngine.Camera.main;
            }

            if (cachedCamera == null)
            {
                return FacingToAngle();
            }

            Vector3 screenPos = mouse.position.ReadValue();
            screenPos.z = -cachedCamera.transform.position.z;
            Vector3 worldPos = cachedCamera.ScreenToWorldPoint(screenPos);

            Vector2 direction = (Vector2)worldPos - (Vector2)transform.position;
            if (direction.sqrMagnitude < 0.0001f)
            {
                return FacingToAngle();
            }

            return Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
        }

        private float FacingToAngle()
        {
            Vector2 facing = playerController != null ? playerController.FacingDirection : Vector2.down;
            if (facing.sqrMagnitude < 0.0001f)
            {
                facing = Vector2.down;
            }

            return Mathf.Atan2(facing.y, facing.x) * Mathf.Rad2Deg;
        }

        private static float QuantizeAngle(float degrees)
        {
            const float step = 5f;
            return Mathf.Round(degrees / step) * step;
        }

        public void ServerForceSetEnabled(bool enabled)
        {
            if (IsNetworkSessionActive)
            {
                if (IsServer && IsSpawned)
                {
                    flashlightOn.Value = enabled;
                }
            }
            else
            {
                offlineOn = enabled;
                coneSource?.ServerSetEnabled(offlineOn);
                OnFlashlightToggled?.Invoke(offlineOn);
            }
        }

        public void RequestToggle()
        {
            if (playerHealth != null && !playerHealth.IsAlive) return;

            if (IsNetworkSessionActive)
            {
                RequestToggleRpc();
            }
            else
            {
                offlineOn = !offlineOn;
                coneSource?.ServerSetEnabled(offlineOn);
                OnFlashlightToggled?.Invoke(offlineOn);
                PlayFlashlightClick(offlineOn);
            }
        }

        public void RequestAim(float degrees)
        {
            if (IsNetworkSessionActive)
            {
                RequestAimRpc(degrees);
            }
            else
            {
                coneSource?.ServerSetAimAngle(degrees);
                OnAimChanged?.Invoke(degrees);
            }
        }

        /// <summary>Rejects toggles from anyone but the owner: SendTo.Server + RpcInvokePermission.Owner
        /// means only the owning client's invocation is ever delivered to this method at all.</summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestToggleRpc()
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (playerController != null && playerController.IsMonster) return;
            if (playerHealth != null && !playerHealth.IsAlive) return;
            flashlightOn.Value = !flashlightOn.Value;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner, Delivery = RpcDelivery.Unreliable)]
        private void RequestAimRpc(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (playerController != null && playerController.IsMonster) return;
            if (playerHealth != null && !playerHealth.IsAlive) return;
            aimAngleDegrees.Value = QuantizeAngle(degrees);
        }

        private void HandleOnChanged(bool previous, bool current)
        {
            if (coneSource != null)
            {
                coneSource.ServerSetEnabled(current);
            }

            OnFlashlightToggled?.Invoke(current);

            if (previous != current && (playerController == null || !playerController.IsMonster))
            {
                PlayFlashlightClick(current);
            }
        }

        private void PlayFlashlightClick(bool isOn)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            bool isLocal = !IsNetworkSessionActive || IsOwner;
            if (!isLocal && PlayerController.Local != null)
            {
                float sqrDist = ((Vector2)PlayerController.Local.transform.position - (Vector2)transform.position).sqrMagnitude;
                if (sqrDist > 12f * 12f) return;
            }
            GameAudioDirector.PlayFlashlightSwitch(isOn);
        }

        private void HandleAimChanged(float previous, float current)
        {
            if (coneSource != null)
            {
                coneSource.ServerSetAimAngle(current);
            }

            // Local owner already receives smooth per-frame MouseAimAngle() in Update()
            if (!IsNetworkSessionActive || !IsOwner)
            {
                OnAimChanged?.Invoke(current);
            }
        }
    }
}
