using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;
using TheLastSignal.Core;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.Systems.Monster;

namespace TheLastSignal.Entities.Environment.Interactables
{
    public enum SafeLightJunctionState
    {
        Inactive,
        Activating,
        Active,
        Brownout,
        Deactivating,
        Cooldown
    }

    /// <summary>
    /// Reusable, interactive Safe-Light Junction for top-down 2D survival horror.
    /// Emits warm amber safe-zone light at the intersection of four corridors connecting four rooms.
    /// Repels and weakens The Shade, creating a temporary safe zone for survivors.
    /// 
    /// Follows Host-authoritative Netcode for GameObjects architecture with seamless single-player fallback.
    /// </summary>
    [SelectionBase]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CircleCollider2D))]
    [RequireComponent(typeof(NetworkObject))]
    public class SafeLightJunction : NetworkBehaviour, IInteractable
    {
        #region Static Registry & Spatial Queries

        private static readonly List<SafeLightJunction> activeJunctions = new List<SafeLightJunction>();

        public static IReadOnlyList<SafeLightJunction> ActiveJunctions => activeJunctions;

        /// <summary>
        /// Checks whether a world position is inside any currently active Safe-Light Junction radius.
        /// Zero allocations.
        /// </summary>
        public static bool IsPositionInSafeZone(Vector2 worldPosition)
        {
            return IsPositionInSafeZone(worldPosition, out _);
        }

        /// <summary>
        /// Checks whether a world position is inside any currently active Safe-Light Junction radius,
        /// returning the configured monster speed debuff multiplier.
        /// </summary>
        public static bool IsPositionInSafeZone(Vector2 worldPosition, out float monsterDebuffMultiplier)
        {
            for (int i = 0; i < activeJunctions.Count; i++)
            {
                var j = activeJunctions[i];
                if (j != null && (j.CurrentState == SafeLightJunctionState.Active || j.CurrentState == SafeLightJunctionState.Brownout))
                {
                    float distSqr = (worldPosition - (Vector2)j.transform.position).sqrMagnitude;
                    if (distSqr <= j.safeRadius * j.safeRadius)
                    {
                        monsterDebuffMultiplier = j.monsterSpeedDebuff;
                        return true;
                    }
                }
            }
            monsterDebuffMultiplier = 1f;
            return false;
        }

        /// <summary>
        /// Checks whether a given player is currently protected within an active Safe-Light Junction.
        /// </summary>
        public static bool IsPlayerInSafeZone(PlayerController player)
        {
            if (player == null) return false;
            return IsPositionInSafeZone(player.transform.position);
        }

        #endregion

        #region Inspector Configuration

        [Header("Identification")]
        [SerializeField] private string junctionName = "Junction Node A";
        [SerializeField] private string interactionPromptText = "[E] Activate Safe-Light Junction";

        [Header("State & Durations")]
        [Tooltip("Starting state for the device.")]
        [SerializeField] private SafeLightJunctionState initialState = SafeLightJunctionState.Inactive;
        [Tooltip("Active duration in seconds. Set to 0 or negative for permanent until manual failure.")]
        [SerializeField] private float activeDuration = 25.0f;
        [Tooltip("Cooldown duration before the junction can be activated again.")]
        [SerializeField] private float cooldownDuration = 0f;
        [Tooltip("Interaction radius for the player pressing [E].")]
        [SerializeField] private float interactionRange = 1.6f;
        [Tooltip("Optional transform for where the player must stand to press [E] (e.g. West Console). If null, uses this GameObject's transform.")]
        [SerializeField] private Transform interactionAnchor;

        public Vector3 InteractionPosition => interactionAnchor != null ? interactionAnchor.position : transform.position;

        [Header("Safe Zone & Enemy Behavior (Gameplay Logic)")]
        [Tooltip("Radius of the safe zone protecting survivors against The Shade.")]
        [SerializeField] private float safeRadius = 6.0f;
        [Tooltip("Speed multiplier debuff applied to monster players inside the light (e.g. 0.6 = -40% speed).")]
        [SerializeField] [Range(0.1f, 1f)] private float monsterSpeedDebuff = 0.6f;

        public void ApplyRuntimeConfig(TheLastSignal.Core.Backend.GameBalanceConfig cfg)
        {
            if (cfg == null) return;
            activeDuration = Mathf.Max(1f, cfg.nodeCActiveDurationSec);
            cooldownDuration = Mathf.Max(0f, cfg.nodeCCooldownDurationSec);
            safeRadius = Mathf.Max(1f, cfg.nodeCSafeRadius);
            monsterSpeedDebuff = Mathf.Clamp(cfg.nodeCShadeSlowMultiplier, 0.1f, 1f);
            if (gameplayLightSource != null)
            {
                gameplayLightSource.ConfigureCircle(safeRadius);
            }
        }
        [Tooltip("How often to scan for players/enemies in the safe zone (seconds).")]
        [SerializeField] private float scanInterval = 0.2f;

        [Header("Visuals")]
        [SerializeField] private SpriteRenderer spriteRenderer;
        [SerializeField] private Sprite inactiveSprite;
        [SerializeField] private Sprite activatingSprite;
        [SerializeField] private Sprite activeSprite;
        [SerializeField] private Sprite brownoutSprite;

        [Header("Visuals - Core Animation (Active State)")]
        [Tooltip("Animated swirling core frames cycled when in Active state.")]
        [SerializeField] private Sprite[] activeCoreAnimationFrames;
        [Tooltip("Animation speed in frames per second for the swirling core.")]
        [SerializeField] private float coreAnimationFps = 6.0f;

        [Header("Lighting - Layered Rig")]
        [SerializeField] private GameplayLightSource gameplayLightSource;
        [SerializeField] private Light2D centerLight;
        [SerializeField] private Light2D floorLight;
        [SerializeField] private List<Light2D> corridorLights = new List<Light2D>();
        [SerializeField] private List<Light2D> lensLights = new List<Light2D>();

        [Header("Lighting - Intensity & Tuning")]
        [Tooltip("Central core point light intensity when fully active.")]
        [SerializeField] private float coreLightIntensity = 2.2f;
        [Tooltip("Ambient floor pool point light intensity when fully active.")]
        [SerializeField] private float localFloorLightIntensity = 1.6f;
        [Tooltip("Four directional corridor projector beams intensity when fully active.")]
        [SerializeField] private float emitterLightIntensity = 1.4f;
        [Tooltip("Optic lens glow intensity at emitter aperture.")]
        [SerializeField] private float lensLightIntensity = 1.35f;
        [Tooltip("Standby/inactive indicator light intensity.")]
        [SerializeField] private float inactiveLightIntensity = 0.35f;

        [Header("Lighting - Radius & Geometry")]
        [Tooltip("Visual outer radius of the local floor light pool illuminating the intersection.")]
        [SerializeField] private float visualLightRadius = 7.5f;
        [Tooltip("Visual inner radius of the local floor light pool.")]
        [SerializeField] private float floorInnerRadius = 2.2f;
        [Tooltip("Visual inner radius of the central core light.")]
        [SerializeField] private float coreInnerRadius = 0.3f;
        [Tooltip("Visual outer radius of the central core light.")]
        [SerializeField] private float coreOuterRadius = 2.0f;
        [Tooltip("Corridor projector beam reach / outer radius down the corridors.")]
        [SerializeField] private float emitterOuterRadius = 11.5f;
        [Tooltip("Corridor projector beam start / inner radius.")]
        [SerializeField] private float emitterInnerRadius = 0.5f;
        [Tooltip("Corridor projector beam focused inner spot angle.")]
        [SerializeField] private float emitterInnerAngle = 26.0f;
        [Tooltip("Corridor projector beam outer spot cone angle.")]
        [SerializeField] private float emitterOuterAngle = 52.0f;
        [Tooltip("Optic lens glow radius at emitter aperture.")]
        [SerializeField] private float lensLightRadius = 0.95f;

        [Header("Lighting - Colors & Timing")]
        [SerializeField] private Color warmAmberColor = new Color(1.0f, 0.75f, 0.32f, 1.0f);
        [SerializeField] private Color coreWhiteAmberColor = new Color(1.0f, 0.88f, 0.55f, 1.0f);
        [SerializeField] private Color inactiveIndicatorColor = new Color(0.95f, 0.18f, 0.12f, 1.0f);
        [SerializeField] private Color brownoutWarningColor = new Color(1.0f, 0.28f, 0.16f, 1.0f);
        [Tooltip("Duration of the activation transition sequence.")]
        [FormerlySerializedAs("activationDelay")]
        [SerializeField] private float activationTransitionDuration = 1.2f;

        [Header("Brownout Warning (Last 5s)")]
        [Tooltip("Time before deactivation when Brownout flicker & alarm begins.")]
        [SerializeField] private float brownoutDuration = 5.0f;

        [Header("Visual Effects (VFX)")]
        [Tooltip("Diagonal steam purge particle systems triggered upon activation startup.")]
        [SerializeField] private ParticleSystem steamPurgeParticles;

        [Header("Audio")]
        [SerializeField] private AudioSource audioSource;
        [Tooltip("Whether to play a background humming drone while the junction is active (set to false to silence humming).")]
        [SerializeField] private bool playActiveHum = false;
        [SerializeField] private AudioClip startupSound;
        [SerializeField] private AudioClip activeHumSound;
        [SerializeField] private AudioClip brownoutAlarmSound;
        [SerializeField] private AudioClip deactivateSound;
        [SerializeField] private AudioClip steamHissSound;

        #endregion

        #region Network State & Fallbacks

        /// <summary>Server-authoritative state replicated to all peers.</summary>
        private readonly NetworkVariable<SafeLightJunctionState> networkState = new NetworkVariable<SafeLightJunctionState>(
            SafeLightJunctionState.Inactive, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Replicated remaining duration timer.</summary>
        private readonly NetworkVariable<float> networkTimer = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Single-player non-networked fallback state.</summary>
        private SafeLightJunctionState localState = SafeLightJunctionState.Inactive;
        private float localTimer = 0f;

        public SafeLightJunctionState CurrentState => IsSpawned ? networkState.Value : localState;
        public float RemainingTime => IsSpawned ? networkTimer.Value : localTimer;
        public float SafeRadius => safeRadius;
        public float SafeZoneRadius => safeRadius;
        public float VisualLightRadius => visualLightRadius;
        public float CoreLightIntensity => coreLightIntensity;
        public float LocalFloorLightIntensity => localFloorLightIntensity;
        public float EmitterLightIntensity => emitterLightIntensity;
        public float ActivationTransitionDuration => activationTransitionDuration;
        public string JunctionName => junctionName;
        public Sprite[] ActiveCoreAnimationFrames => activeCoreAnimationFrames;
        public float CoreAnimationFps => coreAnimationFps;

        public event Action<SafeLightJunctionState> OnStateChanged;

        #endregion

        #region Internal Tracking

        private CircleCollider2D interactionTrigger;
        private Coroutine activationCoroutine;
        private Coroutine visualActivationCoroutine;
        private float nextScanTime = 0f;
        private readonly List<PlayerController> debuffedMonsters = new List<PlayerController>();

        #endregion

        #region IInteractable Implementation

        public string InteractionPrompt => GetInteractionPrompt();

        public string GetInteractionPrompt()
        {
            if (CurrentState == SafeLightJunctionState.Inactive)
            {
                if (string.IsNullOrEmpty(interactionPromptText) || interactionPromptText == "[E] Activate Safe-Light Junction")
                {
                    return TheLastSignal.Core.GameLocalization.Text(
                        "[E] Kích Hoạt Đèn An Toàn",
                        "[E] Activate Safe-Light Junction");
                }
                if (interactionPromptText == "[E] Bật Đèn Khẩn Cấp (5s)")
                {
                    return TheLastSignal.Core.GameLocalization.Text(
                        "[E] Bật Đèn Khẩn Cấp (5s)",
                        "[E] Activate Emergency Light (5s)");
                }
                return interactionPromptText;
            }
            else if (CurrentState == SafeLightJunctionState.Active && activeDuration > 0)
            {
                int sec = Mathf.CeilToInt(RemainingTime);
                return TheLastSignal.Core.GameLocalization.Text(
                    $"Đèn An Toàn Đang Bật ({sec}s)",
                    $"Safe-Light Active ({sec}s)");
            }
            else if (CurrentState == SafeLightJunctionState.Brownout && activeDuration > 0)
            {
                int sec = Mathf.CeilToInt(RemainingTime);
                return TheLastSignal.Core.GameLocalization.Text(
                    $"CẢNH BÁO: Sập Nguồn sau {sec}s!",
                    $"WARNING: Power Failure in {sec}s!");
            }
            else if (CurrentState == SafeLightJunctionState.Cooldown)
            {
                int sec = Mathf.CeilToInt(RemainingTime);
                return TheLastSignal.Core.GameLocalization.Text(
                    $"Đang Nạp Năng Lượng... ({sec}s)",
                    $"Recharging Power... ({sec}s)");
            }
            return "";
        }

        public bool CanInteract(PlayerController player)
        {
            if (player == null) return false;
            if (CurrentState != SafeLightJunctionState.Inactive) return false;
            if (player.IsMonster) return false; // Survivors activate safe light
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return false;

            float distSqr = ((Vector2)InteractionPosition - (Vector2)player.transform.position).sqrMagnitude;
            float maxRange = interactionRange + 0.6f;
            return distSqr <= maxRange * maxRange;
        }

        public void Interact(PlayerController player)
        {
            if (!CanInteract(player)) return;

            if (IsSpawned)
            {
                RequestActivateServerRpc();
            }
            else
            {
                // Single-player local flow
                StartActivationLocally();
            }
        }

        /// <summary>Restores the junction back to its initial standby state on session restart.</summary>
        public void ResetJunction()
        {
            if (activationCoroutine != null)
            {
                StopCoroutine(activationCoroutine);
                activationCoroutine = null;
            }
            if (visualActivationCoroutine != null)
            {
                StopCoroutine(visualActivationCoroutine);
                visualActivationCoroutine = null;
            }

            if (IsSpawned)
            {
                if (IsServer)
                {
                    networkTimer.Value = 0f;
                    networkState.Value = initialState;
                }
            }
            else
            {
                localTimer = 0f;
                localState = initialState;
            }

            activeJunctions.Remove(this);
            ApplyVisualState(initialState, playAudio: false);
            RevertAllMonsterDebuffs();
        }

        #endregion

        #region Unity Lifecycle

        private void Awake()
        {
            EnsureComponents();
            localState = initialState;
            ApplyVisualState(localState, playAudio: false);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            networkState.OnValueChanged += HandleNetworkStateChanged;

            if (IsServer)
            {
                networkState.Value = initialState;
            }
            else
            {
                // Client sync initial state silently
                ApplyVisualState(networkState.Value, playAudio: false);
            }
        }

        public override void OnNetworkDespawn()
        {
            networkState.OnValueChanged -= HandleNetworkStateChanged;
            base.OnNetworkDespawn();
        }

        private void OnEnable()
        {
            if ((CurrentState == SafeLightJunctionState.Active || CurrentState == SafeLightJunctionState.Brownout) && !activeJunctions.Contains(this))
            {
                activeJunctions.Add(this);
            }
        }

        private void OnDisable()
        {
            activeJunctions.Remove(this);
            RevertAllMonsterDebuffs();
        }

        private void Update()
        {
            // Dynamic visual flicker during Brownout warning for all peers
            if (CurrentState == SafeLightJunctionState.Brownout)
            {
                ApplyBrownoutFlicker();
            }
            else if (CurrentState == SafeLightJunctionState.Active)
            {
                ApplyActiveLightSubtleBreathing();
                UpdateActiveCoreAnimation();
            }

            // Authoritative Host or Local Single-Player timer update
            bool isAuthority = !IsSpawned || IsServer;
            if (!isAuthority) return;

            if (CurrentState == SafeLightJunctionState.Active || CurrentState == SafeLightJunctionState.Brownout)
            {
                if (activeDuration > 0)
                {
                    float currentTimer = IsSpawned ? networkTimer.Value : localTimer;
                    currentTimer -= Time.deltaTime;
                    if (!IsSpawned)
                    {
                        localTimer = Mathf.Max(0f, currentTimer);
                    }
                    else
                    {
                        localTimer = Mathf.Max(0f, currentTimer);
                        if (localTimer <= 0f || (networkTimer.Value - localTimer) >= 0.25f || CurrentState == SafeLightJunctionState.Brownout)
                        {
                            networkTimer.Value = localTimer;
                        }
                    }

                    // Transition to Brownout when remaining time drops below brownoutDuration
                    if (CurrentState == SafeLightJunctionState.Active && currentTimer <= brownoutDuration && currentTimer > 0f)
                    {
                        if (IsSpawned && IsServer) networkState.Value = SafeLightJunctionState.Brownout;
                        else if (!IsSpawned) SetLocalState(SafeLightJunctionState.Brownout);
                    }

                    if (currentTimer <= 0f)
                    {
                        DeactivateDevice();
                    }
                }

                // Periodic Safe-zone scanning
                if (Time.time >= nextScanTime)
                {
                    nextScanTime = Time.time + scanInterval;
                    TickSafeZoneEffects();
                }
            }
            else if (CurrentState == SafeLightJunctionState.Cooldown)
            {
                float currentTimer = IsSpawned ? networkTimer.Value : localTimer;
                currentTimer -= Time.deltaTime;
                localTimer = Mathf.Max(0f, currentTimer);

                if (IsSpawned)
                {
                    if (localTimer <= 0f || (networkTimer.Value - localTimer) >= 0.25f)
                    {
                        networkTimer.Value = localTimer;
                    }
                }

                if (currentTimer <= 0f)
                {
                    if (IsSpawned && IsServer) networkState.Value = SafeLightJunctionState.Inactive;
                    else if (!IsSpawned) SetLocalState(SafeLightJunctionState.Inactive);
                }
            }
        }

        #endregion

        #region State Flow & Activation

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestActivateServerRpc(RpcParams rpcParams = default)
        {
            if (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying) return;
            if (networkState.Value != SafeLightJunctionState.Inactive) return;

            // Host validates sender role, life state, and range
            ulong senderClientId = rpcParams.Receive.SenderClientId;
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.ConnectedClients.TryGetValue(senderClientId, out var client))
            {
                if (client.PlayerObject == null) return;
                PlayerController pc = client.PlayerObject.GetComponent<PlayerController>();
                if (pc == null || pc.IsMonster) return;
                if (pc.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return;

                float distSqr = (InteractionPosition - client.PlayerObject.transform.position).sqrMagnitude;
                float maxAllowed = (interactionRange + 1.2f) * (interactionRange + 1.2f);
                if (distSqr > maxAllowed) return;
            }

            StartActivationServer();
        }

        private void StartActivationServer()
        {
            if (activationCoroutine != null) StopCoroutine(activationCoroutine);
            activationCoroutine = StartCoroutine(ServerActivationSequence());
        }

        private IEnumerator ServerActivationSequence()
        {
            networkState.Value = SafeLightJunctionState.Activating;
            yield return new WaitForSeconds(activationTransitionDuration);

            networkState.Value = SafeLightJunctionState.Active;
            networkTimer.Value = activeDuration;
            activationCoroutine = null;
        }

        private void StartActivationLocally()
        {
            if (activationCoroutine != null) StopCoroutine(activationCoroutine);
            activationCoroutine = StartCoroutine(LocalActivationSequence());
        }

        private IEnumerator LocalActivationSequence()
        {
            SetLocalState(SafeLightJunctionState.Activating);
            yield return new WaitForSeconds(activationTransitionDuration);

            localTimer = activeDuration;
            SetLocalState(SafeLightJunctionState.Active);
            activationCoroutine = null;
        }

        private void DeactivateDevice()
        {
            if (cooldownDuration > 0f)
            {
                if (IsSpawned && IsServer)
                {
                    networkState.Value = SafeLightJunctionState.Cooldown;
                    networkTimer.Value = cooldownDuration;
                }
                else if (!IsSpawned)
                {
                    localTimer = cooldownDuration;
                    SetLocalState(SafeLightJunctionState.Cooldown);
                }
            }
            else
            {
                if (IsSpawned && IsServer)
                {
                    networkState.Value = SafeLightJunctionState.Inactive;
                    networkTimer.Value = 0f;
                }
                else if (!IsSpawned)
                {
                    SetLocalState(SafeLightJunctionState.Inactive);
                }
            }
        }

        private void HandleNetworkStateChanged(SafeLightJunctionState oldState, SafeLightJunctionState newState)
        {
            bool playAudio = oldState != newState && (TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying);
            ApplyVisualState(newState, playAudio);
            OnStateChanged?.Invoke(newState);
        }

        private void SetLocalState(SafeLightJunctionState newState)
        {
            if (localState == newState) return;
            localState = newState;
            ApplyVisualState(newState);
            OnStateChanged?.Invoke(newState);
        }

        #endregion

        #region Visuals, Lighting, VFX & Audio

        private void ApplyVisualState(SafeLightJunctionState state, bool playAudio = true)
        {
            if (visualActivationCoroutine != null)
            {
                StopCoroutine(visualActivationCoroutine);
                visualActivationCoroutine = null;
            }

            switch (state)
            {
                case SafeLightJunctionState.Inactive:
                case SafeLightJunctionState.Cooldown:
                    if (spriteRenderer != null && inactiveSprite != null) spriteRenderer.sprite = inactiveSprite;
                    ConfigureLights(active: false, warmGlow: false);
                    StopSteamPurge();
                    if (audioSource != null && audioSource.isPlaying)
                    {
                        audioSource.Stop();
                        audioSource.loop = false;
                    }
                    if (playAudio && deactivateSound != null)
                    {
                        TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayWorldOneShot(deactivateSound, transform.position, 0.45f, 1f, 2.5f, 18.0f);
                    }
                    activeJunctions.Remove(this);
                    if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(false);
                    RevertAllMonsterDebuffs();
                    break;

                case SafeLightJunctionState.Activating:
                    if (spriteRenderer != null && activatingSprite != null) spriteRenderer.sprite = activatingSprite;
                    if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(false);
                    PlaySteamPurge();
                    visualActivationCoroutine = StartCoroutine(AnimateActivationSequence());
                    if (playAudio) PlaySound(startupSound);
                    break;

                case SafeLightJunctionState.Active:
                    if (spriteRenderer != null)
                    {
                        if (activeCoreAnimationFrames != null && activeCoreAnimationFrames.Length > 0 && activeCoreAnimationFrames[0] != null)
                        {
                            spriteRenderer.sprite = activeCoreAnimationFrames[0];
                        }
                        else if (activeSprite != null)
                        {
                            spriteRenderer.sprite = activeSprite;
                        }
                    }
                    StopSteamPurge();
                    ConfigureLights(active: true, warmGlow: true, intensityMultiplier: 1.0f);
                    if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(true);
                    if (playActiveHum && activeHumSound != null)
                    {
                        PlaySound(activeHumSound, loop: true);
                    }
                    else if (audioSource != null && audioSource.isPlaying && audioSource.loop)
                    {
                        audioSource.Stop();
                        audioSource.loop = false;
                    }
                    if (!activeJunctions.Contains(this)) activeJunctions.Add(this);
                    break;

                case SafeLightJunctionState.Brownout:
                    if (spriteRenderer != null && brownoutSprite != null) spriteRenderer.sprite = brownoutSprite;
                    StopSteamPurge();
                    ConfigureLights(active: true, warmGlow: true, intensityMultiplier: 0.9f);
                    if (gameplayLightSource != null) gameplayLightSource.ServerSetEnabled(true);
                    if (playAudio && brownoutAlarmSound != null)
                    {
                        if (audioSource != null) audioSource.volume = 0.28f;
                        PlaySound(brownoutAlarmSound, loop: true);
                    }
                    if (!activeJunctions.Contains(this)) activeJunctions.Add(this);
                    break;
            }
        }

        private IEnumerator AnimateActivationSequence()
        {
            float duration = Mathf.Max(0.1f, activationTransitionDuration);
            float elapsed = 0f;

            // Base starting state for transition
            if (centerLight != null)
            {
                centerLight.enabled = true;
                centerLight.color = coreWhiteAmberColor;
                centerLight.intensity = inactiveLightIntensity;
                centerLight.pointLightInnerRadius = coreInnerRadius;
                centerLight.pointLightOuterRadius = coreOuterRadius;
            }

            if (floorLight != null)
            {
                floorLight.enabled = false;
                floorLight.intensity = 0f;
                floorLight.pointLightInnerRadius = floorInnerRadius;
                floorLight.pointLightOuterRadius = floorInnerRadius;
                floorLight.color = warmAmberColor;
            }

            for (int i = 0; i < corridorLights.Count; i++)
            {
                if (corridorLights[i] != null)
                {
                    corridorLights[i].enabled = false;
                    corridorLights[i].intensity = 0f;
                    corridorLights[i].color = warmAmberColor;
                    corridorLights[i].pointLightInnerRadius = emitterInnerRadius;
                    corridorLights[i].pointLightOuterRadius = emitterInnerRadius;
                    corridorLights[i].pointLightInnerAngle = emitterInnerAngle;
                    corridorLights[i].pointLightOuterAngle = emitterOuterAngle;
                }
            }

            for (int i = 0; i < lensLights.Count; i++)
            {
                if (lensLights[i] != null)
                {
                    lensLights[i].enabled = false;
                    lensLights[i].intensity = 0f;
                    lensLights[i].color = coreWhiteAmberColor;
                    lensLights[i].pointLightInnerRadius = 0.1f;
                    lensLights[i].pointLightOuterRadius = lensLightRadius;
                }
            }

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float progress = Mathf.Clamp01(elapsed / duration);

                // Phase 1: Core intensifies (0% -> 35%)
                if (centerLight != null)
                {
                    float coreT = Mathf.Clamp01(progress / 0.35f);
                    centerLight.intensity = Mathf.Lerp(inactiveLightIntensity, coreLightIntensity * 1.15f, coreT);
                }

                // Phase 2: Directional projector beams shoot down corridors & lenses ignite (35% -> 65%)
                if (progress >= 0.35f)
                {
                    for (int i = 0; i < corridorLights.Count; i++)
                    {
                        var cl = corridorLights[i];
                        if (cl == null) continue;

                        float staggerThreshold = 0.35f + (i * 0.07f);
                        if (progress >= staggerThreshold)
                        {
                            cl.enabled = true;
                            float singleT = Mathf.Clamp01((progress - staggerThreshold) / 0.15f);
                            float smoothT = Mathf.SmoothStep(0f, 1f, singleT);
                            cl.intensity = Mathf.Lerp(0f, emitterLightIntensity, smoothT);
                            cl.pointLightOuterRadius = Mathf.Lerp(emitterInnerRadius + 1.2f, emitterOuterRadius, smoothT);
                        }
                    }

                    for (int i = 0; i < lensLights.Count; i++)
                    {
                        var ll = lensLights[i];
                        if (ll == null) continue;

                        float staggerThreshold = 0.35f + (i * 0.07f);
                        if (progress >= staggerThreshold)
                        {
                            ll.enabled = true;
                            float singleT = Mathf.Clamp01((progress - staggerThreshold) / 0.15f);
                            ll.intensity = Mathf.Lerp(0f, lensLightIntensity, singleT);
                        }
                    }
                }

                // Phase 3: Local floor pool expands to configured radius (55% -> 100%)
                if (progress >= 0.55f && floorLight != null)
                {
                    floorLight.enabled = true;
                    float floorT = Mathf.Clamp01((progress - 0.55f) / 0.45f);
                    float smoothFloor = Mathf.SmoothStep(0f, 1f, floorT);
                    floorLight.intensity = Mathf.Lerp(0f, localFloorLightIntensity, smoothFloor);
                    floorLight.pointLightOuterRadius = Mathf.Lerp(floorInnerRadius, visualLightRadius, smoothFloor);
                }

                yield return null;
            }

            // Settle into full Active state
            ConfigureLights(active: true, warmGlow: true, intensityMultiplier: 1.0f);
            visualActivationCoroutine = null;
        }

        private void ApplyBrownoutFlicker()
        {
            float flicker = UnityEngine.Random.Range(0.45f, 1.05f);
            if (UnityEngine.Random.value < 0.14f) flicker = 0.18f; // sporadic brownout dip

            Color flickAmber = Color.Lerp(warmAmberColor, brownoutWarningColor, UnityEngine.Random.Range(0.4f, 0.95f));
            Color flickCore = Color.Lerp(coreWhiteAmberColor, brownoutWarningColor, UnityEngine.Random.Range(0.5f, 1.0f));

            if (centerLight != null)
            {
                centerLight.intensity = coreLightIntensity * flicker;
                centerLight.color = flickCore;
            }

            if (floorLight != null)
            {
                floorLight.intensity = localFloorLightIntensity * flicker;
                floorLight.color = flickAmber;
            }

            for (int i = 0; i < corridorLights.Count; i++)
            {
                if (corridorLights[i] != null)
                {
                    corridorLights[i].intensity = emitterLightIntensity * flicker;
                    corridorLights[i].color = flickAmber;
                }
            }

            for (int i = 0; i < lensLights.Count; i++)
            {
                if (lensLights[i] != null)
                {
                    lensLights[i].intensity = lensLightIntensity * flicker;
                    lensLights[i].color = flickCore;
                }
            }
        }

        public void PlaySteamPurge()
        {
            if (steamPurgeParticles != null)
            {
                steamPurgeParticles.Play(true);
            }
            if (steamHissSound != null && audioSource != null)
            {
                audioSource.PlayOneShot(steamHissSound, 0.85f);
            }
        }

        public void StopSteamPurge()
        {
            if (steamPurgeParticles != null)
            {
                steamPurgeParticles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        private void ApplyActiveLightSubtleBreathing()
        {
            // Restrained, subtle industrial hum fluctuation (+-2.5%)
            float breath = 1.0f + Mathf.Sin(Time.time * 3.5f) * 0.025f + (Mathf.PerlinNoise(Time.time * 8f, 0f) - 0.5f) * 0.02f;
            if (centerLight != null) centerLight.intensity = coreLightIntensity * breath;
            if (floorLight != null) floorLight.intensity = localFloorLightIntensity * breath;
            for (int i = 0; i < corridorLights.Count; i++)
            {
                if (corridorLights[i] != null) corridorLights[i].intensity = emitterLightIntensity * breath;
            }
            for (int i = 0; i < lensLights.Count; i++)
            {
                if (lensLights[i] != null) lensLights[i].intensity = lensLightIntensity * breath;
            }
        }

        private void UpdateActiveCoreAnimation()
        {
            if (spriteRenderer == null) return;
            if (activeCoreAnimationFrames == null || activeCoreAnimationFrames.Length == 0) return;

            int frameIndex = (int)(Time.time * coreAnimationFps) % activeCoreAnimationFrames.Length;
            if (frameIndex < 0) frameIndex = 0;
            Sprite targetFrame = activeCoreAnimationFrames[frameIndex];
            if (targetFrame != null && spriteRenderer.sprite != targetFrame)
            {
                spriteRenderer.sprite = targetFrame;
            }
        }

        private void ConfigureLights(bool active, bool warmGlow, float intensityMultiplier = 1.0f)
        {
            if (centerLight != null)
            {
                centerLight.enabled = true;
                centerLight.color = warmGlow ? coreWhiteAmberColor : inactiveIndicatorColor;
                centerLight.intensity = (warmGlow ? coreLightIntensity : inactiveLightIntensity) * intensityMultiplier;
                centerLight.pointLightInnerRadius = warmGlow ? coreInnerRadius : 0.2f;
                centerLight.pointLightOuterRadius = warmGlow ? coreOuterRadius : 1.2f;
            }

            if (floorLight != null)
            {
                floorLight.enabled = active;
                floorLight.color = warmAmberColor;
                floorLight.intensity = localFloorLightIntensity * intensityMultiplier;
                floorLight.pointLightInnerRadius = floorInnerRadius;
                floorLight.pointLightOuterRadius = visualLightRadius;
            }

            foreach (var light in corridorLights)
            {
                if (light != null)
                {
                    light.enabled = active;
                    light.color = warmAmberColor;
                    light.intensity = emitterLightIntensity * intensityMultiplier;
                    light.pointLightInnerRadius = emitterInnerRadius;
                    light.pointLightOuterRadius = emitterOuterRadius;
                    light.pointLightInnerAngle = emitterInnerAngle;
                    light.pointLightOuterAngle = emitterOuterAngle;
                }
            }

            foreach (var light in lensLights)
            {
                if (light != null)
                {
                    light.enabled = active;
                    light.color = warmGlow ? coreWhiteAmberColor : inactiveIndicatorColor;
                    light.intensity = (warmGlow ? lensLightIntensity : inactiveLightIntensity * 0.35f) * intensityMultiplier;
                    light.pointLightInnerRadius = 0.1f;
                    light.pointLightOuterRadius = lensLightRadius;
                }
            }
        }

        private void PlaySound(AudioClip clip, bool loop = false)
        {
            if (audioSource == null || clip == null) return;
            if (loop)
            {
                audioSource.loop = true;
                audioSource.clip = clip;
                audioSource.Play();
            }
            else
            {
                audioSource.PlayOneShot(clip);
            }
        }

        #endregion

        #region Safe Zone Logic & The Shade Integration

        private void TickSafeZoneEffects()
        {
            // Player Monster speed & dash suppression are evaluated cleanly each frame by ShadeCombatController
            // via SafeLightJunction.IsPositionInSafeZone to avoid multi-source SpeedMultiplier overwrites.
            // Solo AI Shade repel & debuff are handled directly by ShadeAIController.
        }

        private void RevertAllMonsterDebuffs()
        {
            for (int i = 0; i < debuffedMonsters.Count; i++)
            {
                if (debuffedMonsters[i] != null)
                {
                    debuffedMonsters[i].SpeedMultiplier = 1.0f;
                }
            }
            debuffedMonsters.Clear();
        }

        #endregion

        #region Setup Helpers & Gizmos

        private void EnsureComponents()
        {
            if (interactionTrigger == null)
            {
                interactionTrigger = GetComponent<CircleCollider2D>();
                if (interactionTrigger == null) interactionTrigger = gameObject.AddComponent<CircleCollider2D>();
            }
            interactionTrigger.isTrigger = true;
            interactionTrigger.radius = interactionRange;
            interactionTrigger.offset = (Vector2)(InteractionPosition - transform.position);

            if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();

#if UNITY_EDITOR
            if (activeCoreAnimationFrames == null || activeCoreAnimationFrames.Length == 0)
            {
                var frames = new List<Sprite>();
                for (int i = 0; i < 4; i++)
                {
                    var s = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>(
                        $"Assets/_Project/Art/Environment/Interactables/SafeLightJunction/SafeLightJunction_Active_F{i}.png");
                    if (s != null) frames.Add(s);
                }
                if (frames.Count > 0) activeCoreAnimationFrames = frames.ToArray();
            }
#endif

            if (audioSource == null) audioSource = GetComponent<AudioSource>();

            if (audioSource != null)
            {
                TheLastSignal.Core.Audio.ProceduralAudioUtility.Configure3DSource(audioSource, 2.5f, 18.0f);
                audioSource.volume = 0.50f;
            }

            if (gameplayLightSource == null)
            {
                gameplayLightSource = GetComponentInChildren<GameplayLightSource>();
                if (gameplayLightSource == null)
                {
                    GameObject lightGo = new GameObject("GameplayLightSource_SafeLight");
                    lightGo.transform.SetParent(transform, false);
                    gameplayLightSource = lightGo.AddComponent<GameplayLightSource>();
                }
            }

            if (gameplayLightSource != null)
            {
                gameplayLightSource.ConfigureCircle(safeRadius);
            }

            if (centerLight == null)
            {
                var tr = transform.Find("Light_Center_Amber");
                if (tr != null) centerLight = tr.GetComponent<Light2D>();
            }

            if (floorLight == null)
            {
                var tr = transform.Find("Light_LocalFloor");
                if (tr != null) floorLight = tr.GetComponent<Light2D>();
            }

            if (corridorLights == null || corridorLights.Count == 0)
            {
                corridorLights = new List<Light2D>();
                foreach (var dir in new[] { "North", "South", "West", "East" })
                {
                    var tr = transform.Find("CorridorLight_" + dir);
                    if (tr != null)
                    {
                        var l = tr.GetComponent<Light2D>();
                        if (l != null) corridorLights.Add(l);
                    }
                }
            }

            if (lensLights == null || lensLights.Count == 0)
            {
                lensLights = new List<Light2D>();
                foreach (var dir in new[] { "North", "South", "West", "East" })
                {
                    var tr = transform.Find("LensGlow_" + dir);
                    if (tr != null)
                    {
                        var l = tr.GetComponent<Light2D>();
                        if (l != null) lensLights.Add(l);
                    }
                }
            }

            if (steamPurgeParticles == null)
            {
                var tr = transform.Find("VFX_SteamPurge");
                if (tr != null) steamPurgeParticles = tr.GetComponent<ParticleSystem>();
            }

            // Ensure procedural clips if unassigned
            CreateDefaultAudioClips();
        }

        private void CreateDefaultAudioClips()
        {
            if (startupSound == null) startupSound = GenerateToneClip("SafeLight_Startup", 240, 0.4f, true, false);
            if (activeHumSound == null) activeHumSound = GenerateToneClip("SafeLight_Hum", 75, 1.2f, false, true);
            if (brownoutAlarmSound == null) brownoutAlarmSound = GenerateBrownoutAlarmClip("SafeLight_BrownoutAlarm", 0.8f);
            if (deactivateSound == null) deactivateSound = GenerateToneClip("SafeLight_PowerDown", 110, 0.5f, true, false);
            if (steamHissSound == null) steamHissSound = GenerateNoiseBurstClip("SafeLight_SteamHiss", 0.65f);
        }

        private static AudioClip GenerateBrownoutAlarmClip(string name, float length)
        {
            int sampleRate = 44100;
            int samples = (int)(sampleRate * length);
            float[] data = new float[samples];
            float phase = 0f;
            for (int i = 0; i < samples; i++)
            {
                float prog = (float)i / samples;
                float freq = Mathf.Lerp(420f, 310f, Mathf.Sin(prog * Mathf.PI));
                phase += 2f * Mathf.PI * freq / sampleRate;
                float env = Mathf.Sin(prog * Mathf.PI);
                data[i] = Mathf.Sin(phase) * env * 0.28f;
            }
            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.01f, 0.01f, 0.65f);
        }

        private static AudioClip GenerateToneClip(string name, float freq, float length, bool isPercussive, bool isLoop)
        {
            int sampleRate = 44100;
            int samples = (int)(sampleRate * length);
            float[] data = new float[samples];
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float env = isPercussive ? Mathf.Exp(-t * 6f) : 1f;
                float wave = Mathf.Sin(2f * Mathf.PI * freq * t) * 0.7f + Mathf.Sin(4f * Mathf.PI * freq * t) * 0.3f;
                if (isPercussive)
                {
                    lp = lp * 0.70f + TheLastSignal.Core.Audio.ProceduralAudioUtility.HashNoise(i, 533u) * 0.30f;
                    wave += lp * 0.2f;
                }
                data[i] = wave * env * 0.35f;
            }

            if (isLoop)
            {
                TheLastSignal.Core.Audio.ProceduralAudioUtility.NormalizePeak(data, 0.65f);
                AudioClip clip = AudioClip.Create(name, samples, 1, sampleRate, false);
                clip.SetData(data, 0);
                return clip;
            }
            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.005f, 0.02f, 0.75f);
        }

        private static AudioClip GenerateNoiseBurstClip(string name, float length)
        {
            int sampleRate = 44100;
            int samples = (int)(sampleRate * length);
            float[] data = new float[samples];
            float last = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float attack = Mathf.Clamp01(t / 0.12f);
                float env = attack * Mathf.Exp(-Mathf.Max(0f, t - 0.12f) * 3.8f);

                float white = TheLastSignal.Core.Audio.ProceduralAudioUtility.HashNoise(i, 887u);
                last = Mathf.Lerp(last, white, 0.32f);
                data[i] = last * env * 0.38f;
            }

            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.005f, 0.03f, 0.72f);
        }

        private void OnDrawGizmosSelected()
        {
            // 1. Interaction radius (Yellow)
            Gizmos.color = new Color(1f, 0.9f, 0.2f, 0.4f);
            Gizmos.DrawWireSphere(InteractionPosition, interactionRange);

            // 2. Safe zone gameplay protection radius (Amber)
            Gizmos.color = new Color(1f, 0.75f, 0.2f, 0.5f);
            Gizmos.DrawWireSphere(transform.position, safeRadius);

            // 3. Visual floor illumination radius (Soft Cyan)
            Gizmos.color = new Color(0.35f, 0.85f, 1f, 0.35f);
            Gizmos.DrawWireSphere(transform.position, visualLightRadius);
        }

        #endregion
    }
}
