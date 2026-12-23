using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Interaction;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Server-authoritative health and life-state component for Survivors.
    /// Manages:
    /// 1. Health points (0 - maxHealth), synchronized via NetworkVariable.
    /// 2. Life state: Alive, Downed (when HP reaches 0), Dead (eliminated).
    /// 3. Server-authoritative damage, healing, and revive mechanics.
    /// 4. Events for HUD, overhead UI, and gameplay systems.
    /// Adheres to ARCHITECTURE_RULES.md Rule 1 (Server owns state) and Rule 3 (Input goes up, state comes down).
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class PlayerHealth : NetworkBehaviour, IInteractable
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        /// <summary>All currently active PlayerHealth instances in the session.</summary>
        private static readonly List<PlayerHealth> activePlayers = new List<PlayerHealth>();
        public static IReadOnlyList<PlayerHealth> ActivePlayers => activePlayers;

        /// <summary>Static reference to the local client's PlayerHealth instance (null if not spawned).</summary>
        public static PlayerHealth Local { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            activePlayers.Clear();
            Local = null;
            OnLocalPlayerHealthSpawned = null;
            OnLocalPlayerHealthDespawned = null;
            gameOverCoroutine = null;
            gameOverRunner = null;
        }

        public static event Action<PlayerHealth> OnLocalPlayerHealthSpawned;
        public static event Action<PlayerHealth> OnLocalPlayerHealthDespawned;

        [Header("Health Settings")]
        [SerializeField] private float maxHealth = 100f;
        [SerializeField, Range(0.1f, 1f)] private float reviveHealthPercent = 0.35f;
        [SerializeField, Range(0.1f, 1f)] private float downedCrawlSpeedMultiplier = 0.35f;
        [SerializeField] private bool enableBleedout = true;
        [SerializeField] private float bleedoutDuration = 60f;
        [SerializeField] private float reviveChannelDuration = 4.0f;

        [Header("Debug Controls")]
        [SerializeField] private bool enableDebugKeys = false;

        // Server-authoritative synchronized network state
        private readonly NetworkVariable<float> currentHealth = new NetworkVariable<float>(
            100f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<PlayerLifeState> lifeState = new NetworkVariable<PlayerLifeState>(
            PlayerLifeState.Alive, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> bleedoutRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> reviveProgress = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Offline / Single-player fallback state
        private float offlineHealth = 100f;
        private PlayerLifeState offlineLifeState = PlayerLifeState.Alive;
        private float offlineBleedout = 60f;
        private float offlineReviveProgress = 0f;

        // Server/client revive channeling tracking
        private ulong activeRescuerClientId = ulong.MaxValue;
        private float reviveElapsed = 0f;
        private float lastReviveServerTickTime = -10f;
        private bool localChannelSent = false;
        private float lastClientReviveSendTime = -10f;
        private bool disconnectRecorded = false;
        private bool hasPendingReconnectRestore = false;
        private float serverBleedoutRemaining = 0f;

        public float BleedoutRemainingSeconds =>
            IsNetworkSessionActive && IsSpawned ? bleedoutRemaining.Value : offlineBleedout;
        private float bleedoutNetSyncTimer = 0f;
        private float reviveNetSyncTimer = 0f;

        /// <summary>Invoked on all clients whenever health value changes (currentHealth, maxHealth).</summary>
        public event Action<float, float> OnHealthChanged;

        /// <summary>Invoked on all clients whenever the life state changes (newState).</summary>
        public event Action<PlayerLifeState> OnLifeStateChanged;

        /// <summary>Current health points (0 to MaxHealth).</summary>
        public float CurrentHealth => IsNetworkSessionActive && IsSpawned ? currentHealth.Value : offlineHealth;

        /// <summary>Maximum health points.</summary>
        public float MaxHealth => maxHealth;

        /// <summary>Normalized health ratio between 0 and 1.</summary>
        public float HealthPercent => maxHealth > 0.001f ? Mathf.Clamp01(CurrentHealth / maxHealth) : 0f;

        /// <summary>Current life state: Alive, Downed, Dead, or Escaped.</summary>
        public PlayerLifeState LifeState => IsNetworkSessionActive && IsSpawned ? lifeState.Value : offlineLifeState;

        public bool IsAlive => LifeState == PlayerLifeState.Alive;
        public bool IsDowned => LifeState == PlayerLifeState.Downed;
        public bool IsDead => LifeState == PlayerLifeState.Dead;
        public bool IsEscaped => LifeState == PlayerLifeState.Escaped;
        public float DownedCrawlSpeedMultiplier => downedCrawlSpeedMultiplier;
        public bool IsBleedoutEnabled => enableBleedout;
        public float BleedoutRemaining => IsNetworkSessionActive && IsSpawned ? bleedoutRemaining.Value : offlineBleedout;

        /// <summary>
        /// Anti-camp protection: returns true when an active Shade AI or Monster player
        /// is within <paramref name="radius"/> units of this Survivor, pausing bleedout.
        /// </summary>
        public bool IsShadeNearbyForBleedoutProtection(float radius = 8.0f)
        {
            float radiusSqr = radius * radius;
            Vector2 selfPos = transform.position;

            var aiShades = TheLastSignal.Entities.Monster.ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                var shade = aiShades[i];
                if (shade == null || !shade.isActiveAndEnabled) continue;
                Vector2 delta = (Vector2)shade.transform.position - selfPos;
                if (delta.sqrMagnitude <= radiusSqr)
                {
                    return true;
                }
            }

            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth ph = activePlayers[i];
                if (ph == null || ph == this || !ph.IsAlive) continue;
                if (ph.TryGetComponent(out PlayerController pc) && pc.IsMonster)
                {
                    Vector2 delta = (Vector2)ph.transform.position - selfPos;
                    if (delta.sqrMagnitude <= radiusSqr)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        public float ReviveProgress => IsNetworkSessionActive && IsSpawned ? reviveProgress.Value : offlineReviveProgress;
        public bool IsBeingRevived => IsDowned && ReviveProgress > 0.001f;
        public float ReviveChannelDuration => reviveChannelDuration;

        private void Awake()
        {
            ApplyBalanceConfigValues();
            offlineHealth = maxHealth;
            offlineLifeState = PlayerLifeState.Alive;
            offlineBleedout = bleedoutDuration;
            offlineReviveProgress = 0f;
        }

        private void ApplyBalanceConfigValues()
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
            if (cfg == null) return;

            maxHealth = cfg.survivorMaxHealth;
            reviveHealthPercent = cfg.reviveHealthRatio;
            downedCrawlSpeedMultiplier = cfg.downedCrawlSpeedMultiplier;
            bleedoutDuration = cfg.bleedoutDurationSec;
            reviveChannelDuration = cfg.reviveChannelDurationSec;
            // Always keep downed bleedout active when bleedoutDuration > 0 so downed players have a real countdown
            // and can transition to spectating teammates upon bleedout, regardless of legacy baseline flag.
            enableBleedout = cfg.enablePassiveBleedout && bleedoutDuration > 0f;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            disconnectRecorded = false;

            currentHealth.OnValueChanged += HandleNetworkHealthChanged;
            lifeState.OnValueChanged += HandleNetworkLifeStateChanged;

            if (IsServer && !hasPendingReconnectRestore)
            {
                ApplyBalanceConfigValues();
                currentHealth.Value = maxHealth;
                lifeState.Value = PlayerLifeState.Alive;
                serverBleedoutRemaining = bleedoutDuration;
                bleedoutRemaining.Value = bleedoutDuration;
                reviveProgress.Value = 0f;
                activeRescuerClientId = ulong.MaxValue;
                reviveElapsed = 0f;
                bleedoutNetSyncTimer = 0f;
                reviveNetSyncTimer = 0f;
            }

            if (IsOwner)
            {
                Local = this;
                OnLocalPlayerHealthSpawned?.Invoke(this);
            }

            // Trigger initial UI sync
            OnHealthChanged?.Invoke(CurrentHealth, maxHealth);
            OnLifeStateChanged?.Invoke(LifeState);
        }

        public override void OnNetworkDespawn()
        {
            hasPendingReconnectRestore = false;
            if (IsServer && !disconnectRecorded)
            {
                disconnectRecorded = true;
                var gm = TheLastSignal.Core.GameManager.Instance;
                if (gm != null && gm.IsPlaying && TryGetComponent(out PlayerController pc))
                {
                    gm.RecordPlayerDisconnectSnapshot(this);
                    if (!pc.IsMonster)
                    {
                        string roleName = TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor";
                        if (IsEscaped)
                        {
                            gm.RecordSurvivorEscaped(OwnerClientId);
                            gm.RecordPlayerDisconnected(OwnerClientId, roleName, "Escaped", false);
                        }
                        else
                        {
                            string status = IsDead ? "Dead" : (IsDowned ? "Downed" : "Disconnected");
                            gm.RecordPlayerDisconnected(OwnerClientId, roleName, status, true);
                        }
                    }
                }
            }

            currentHealth.OnValueChanged -= HandleNetworkHealthChanged;
            lifeState.OnValueChanged -= HandleNetworkLifeStateChanged;

            if (IsOwner)
            {
                if (Local == this) Local = null;
                OnLocalPlayerHealthDespawned?.Invoke(this);
            }

            base.OnNetworkDespawn();
        }

        private void Start()
        {
            if (!IsNetworkSessionActive)
            {
                if (Local == null)
                {
                    Local = this;
                    OnLocalPlayerHealthSpawned?.Invoke(this);
                }
                OnHealthChanged?.Invoke(offlineHealth, maxHealth);
                OnLifeStateChanged?.Invoke(offlineLifeState);
                if (TryGetComponent(out PlayerController pc) && !pc.IsMonster)
                {
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorJoined();
                }
            }
        }

        private void OnEnable()
        {
            if (!activePlayers.Contains(this))
            {
                activePlayers.Add(this);
            }

            if (!IsNetworkSessionActive)
            {
                if (Local == null)
                {
                    Local = this;
                    OnLocalPlayerHealthSpawned?.Invoke(this);
                }
                if (TryGetComponent(out PlayerController pc) && !pc.IsMonster && IsAlive)
                {
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorJoined();
                }
            }
        }

        private void OnDisable()
        {
            if (!IsNetworkSessionActive)
            {
                var gm = TheLastSignal.Core.GameManager.Instance;
                if (gm != null && gm.IsPlaying && TryGetComponent(out PlayerController pc) && !pc.IsMonster)
                {
                    string roleName = TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor";
                    if (IsEscaped)
                    {
                        gm.RecordSurvivorEscaped(OwnerClientId);
                        gm.RecordPlayerDisconnected(OwnerClientId, roleName, "Escaped", false);
                    }
                    else
                    {
                        string status = IsDead ? "Dead" : (IsDowned ? "Downed" : "Disconnected");
                        gm.RecordPlayerDisconnected(OwnerClientId, roleName, status, true);
                    }
                }
            }

            activePlayers.Remove(this);
            if (gameOverRunner == this)
            {
                if (gameOverCoroutine != null)
                {
                    StopCoroutine(gameOverCoroutine);
                }
                gameOverCoroutine = null;
                gameOverRunner = null;
            }
            CheckAllPlayersDownedCondition();
        }

        public override void OnDestroy()
        {
            activePlayers.Remove(this);
            base.OnDestroy();
        }

        private void Update()
        {
            // Server-authoritative channeled revive progress tick (F-06)
            if (IsNetworkSessionActive && IsServer && activeRescuerClientId != ulong.MaxValue)
            {
                if (lifeState.Value == PlayerLifeState.Downed && TryValidateRescuer(activeRescuerClientId, out PlayerController rescuer))
                {
                    lastReviveServerTickTime = Time.time;
                    float rate = GetSanityActionRate(rescuer);
                    reviveElapsed += Time.deltaTime * rate;
                    float duration = Mathf.Max(0.5f, reviveChannelDuration);
                    float nextRevive = Mathf.Clamp01(reviveElapsed / duration);
                    reviveNetSyncTimer += Time.deltaTime;
                    if (nextRevive >= 1f || reviveNetSyncTimer >= 0.05f)
                    {
                        reviveNetSyncTimer = 0f;
                        reviveProgress.Value = nextRevive;
                    }

                    if (reviveElapsed >= duration)
                    {
                        ulong completedRescuerId = activeRescuerClientId;
                        ResetReviveChannelServer();
                        Revive();
                        ApplyReviveSanityBonus(rescuer);
                        GameManager.Instance?.RecordTeammateRevived(completedRescuerId);
                    }
                }
                else
                {
                    ResetReviveChannelServer();
                }
            }

            // Bleedout countdown on server when downed (paused if Shade is camping nearby)
            if (IsServer && enableBleedout && lifeState.Value == PlayerLifeState.Downed)
            {
                bool shadeCamping = IsShadeNearbyForBleedoutProtection();
                if (!shadeCamping)
                {
                    serverBleedoutRemaining -= Time.deltaTime;
                }

                if (serverBleedoutRemaining <= 0f)
                {
                    serverBleedoutRemaining = 0f;
                    bleedoutNetSyncTimer = 0f;
                    bleedoutRemaining.Value = 0f;
                    lifeState.Value = PlayerLifeState.Dead;
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorEliminated(GetPerformanceStatKey());
                    CheckAllPlayersDownedCondition();
                }
                else
                {
                    bleedoutNetSyncTimer += Time.deltaTime;
                    if (bleedoutNetSyncTimer >= 0.2f)
                    {
                        bleedoutNetSyncTimer = 0f;
                        bleedoutRemaining.Value = serverBleedoutRemaining;
                    }
                }
            }
            else if (!IsNetworkSessionActive && enableBleedout && offlineLifeState == PlayerLifeState.Downed)
            {
                if (!IsShadeNearbyForBleedoutProtection())
                {
                    offlineBleedout -= Time.deltaTime;
                }

                if (offlineBleedout <= 0f)
                {
                    offlineBleedout = 0f;
                    offlineLifeState = PlayerLifeState.Dead;
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorEliminated(GetPerformanceStatKey());
                    OnLifeStateChanged?.Invoke(offlineLifeState);
                    Debug.Log($"<color=red>[PlayerHealth]</color> Offline player bled out and DIED!");
                    CheckAllPlayersDownedCondition();
                }
            }

            // Development / test shortcuts for local player (Editor only, unpaused)
#if UNITY_EDITOR
            if (enableDebugKeys && (IsOwner || !IsNetworkSessionActive) &&
                !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible && !TheLastSignal.UI.PauseMenuUI.IsPaused)
            {
                CheckDebugInputs();
            }
#endif
        }

        private void CheckDebugInputs()
        {
            if (TheLastSignal.UI.SurvivorChatUI.IsTyping) return;
            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            // 'H' key damage hotkey removed per user request
            if (kb.jKey.wasPressedThisFrame)
            {
                HealFromClient(25f);
            }
            if (kb.kKey.wasPressedThisFrame)
            {
                ReviveFromClient();
            }
        }

        private void HandleNetworkHealthChanged(float previous, float current)
        {
            OnHealthChanged?.Invoke(current, maxHealth);
            if (!IsSpawned) return;

            bool isLocal = IsOwner;
            if (current < previous - 0.01f && lifeState.Value == PlayerLifeState.Alive)
            {
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Hurt, transform.position, isLocal);
            }
            else if (current > previous + 0.01f && lifeState.Value == PlayerLifeState.Alive && !justRevivedThisFrame)
            {
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Heal, transform.position, isLocal);
            }
            justRevivedThisFrame = false;
        }

        private bool justRevivedThisFrame = false;

        private void HandleNetworkLifeStateChanged(PlayerLifeState previous, PlayerLifeState current)
        {
            if (current != PlayerLifeState.Downed)
            {
                localChannelSent = false;
            }
            OnLifeStateChanged?.Invoke(current);
            if (!IsSpawned || previous == current) return;

            bool isLocal = IsOwner;
            if (current == PlayerLifeState.Downed || current == PlayerLifeState.Dead)
            {
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Downed, transform.position, isLocal);
            }
            else if (current == PlayerLifeState.Alive && previous == PlayerLifeState.Downed)
            {
                justRevivedThisFrame = true;
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.ReviveComplete, transform.position, isLocal);
            }
            else if (current == PlayerLifeState.Escaped)
            {
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Escaped, transform.position, isLocal);
            }
        }

        // =====================================================================
        // DAMAGE / HEAL / REVIVE API
        // =====================================================================

        /// <summary>
        /// Applies damage to the player. Server-authoritative.
        /// When HP reaches 0, enters Downed state as required by Capstone specification.
        /// </summary>
        public void TakeDamage(float amount)
        {
            if (amount <= 0f) return;

            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    Debug.LogWarning("[PlayerHealth] TakeDamage called on client directly. Route via ServerRpc.");
                    return;
                }

                if (lifeState.Value != PlayerLifeState.Alive)
                {
                    return; // Already downed or dead
                }

                float newHealth = Mathf.Max(0f, currentHealth.Value - amount);
                currentHealth.Value = newHealth;

                if (newHealth <= 0f)
                {
                    lifeState.Value = PlayerLifeState.Downed;
                    serverBleedoutRemaining = bleedoutDuration;
                    bleedoutNetSyncTimer = 0f;
                    bleedoutRemaining.Value = bleedoutDuration;
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorDowned(GetPerformanceStatKey());
                    Debug.Log($"<color=red>[PlayerHealth]</color> Player {gameObject.name} entered DOWNED state!");
                    ApplySanityHitShock(enteredDowned: true);
                    CheckAllPlayersDownedCondition();
                }
                else
                {
                    ApplySanityHitShock(enteredDowned: false);
                }
            }
            else
            {
                // Offline fallback
                if (offlineLifeState != PlayerLifeState.Alive) return;

                offlineHealth = Mathf.Max(0f, offlineHealth - amount);
                if (offlineHealth <= 0f)
                {
                    offlineLifeState = PlayerLifeState.Downed;
                    offlineBleedout = bleedoutDuration;
                    TheLastSignal.Core.GameManager.Instance?.RecordSurvivorDowned(GetPerformanceStatKey());
                    Debug.Log($"<color=red>[PlayerHealth]</color> Offline player entered DOWNED state!");
                    GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Downed, transform.position, true);
                    ApplySanityHitShock(enteredDowned: true);
                    CheckAllPlayersDownedCondition();
                }
                else
                {
                    GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Hurt, transform.position, true);
                    ApplySanityHitShock(enteredDowned: false);
                }

                OnHealthChanged?.Invoke(offlineHealth, maxHealth);
                OnLifeStateChanged?.Invoke(offlineLifeState);
            }
        }

        /// <summary>
        /// Slashing a Downed player no longer drains their bleedout timer or eliminates them;
        /// Downed players only bleed out over time when The Shade is not camping nearby.
        /// </summary>
        public void DamageDowned(float bleedoutDrain = 30f)
        {
            // Intentionally do not reduce bleedout or transition Downed -> Dead from claw slashes.
        }

        /// <summary>
        /// Restores health up to MaxHealth. Can only heal while Alive.
        /// </summary>
        public void Heal(float amount)
        {
            if (amount <= 0f) return;

            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    Debug.LogWarning("[PlayerHealth] Heal called on client directly. Route via ServerRpc.");
                    return;
                }

                if (lifeState.Value != PlayerLifeState.Alive) return;

                currentHealth.Value = Mathf.Min(maxHealth, currentHealth.Value + amount);
            }
            else
            {
                if (offlineLifeState != PlayerLifeState.Alive) return;

                offlineHealth = Mathf.Min(maxHealth, offlineHealth + amount);
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Heal, transform.position, true);
                OnHealthChanged?.Invoke(offlineHealth, maxHealth);
            }
        }

        /// <summary>
        /// Revives a downed teammate back to the Alive state.
        /// </summary>
        public void Revive(float restoredHp = -1f)
        {
            float targetHp = restoredHp > 0f ? restoredHp : (maxHealth * reviveHealthPercent);

            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    Debug.LogWarning("[PlayerHealth] Revive called on client directly. Route via ServerRpc.");
                    return;
                }

                if (lifeState.Value != PlayerLifeState.Downed) return;

                currentHealth.Value = Mathf.Clamp(targetHp, 1f, maxHealth);
                lifeState.Value = PlayerLifeState.Alive;
                Debug.Log($"<color=green>[PlayerHealth]</color> Player {gameObject.name} was REVIVED with {currentHealth.Value} HP!");
                CheckAllPlayersDownedCondition();
            }
            else
            {
                if (offlineLifeState != PlayerLifeState.Downed) return;

                offlineHealth = Mathf.Clamp(targetHp, 1f, maxHealth);
                offlineLifeState = PlayerLifeState.Alive;
                offlineBleedout = bleedoutDuration;
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.ReviveComplete, transform.position, true);
                OnHealthChanged?.Invoke(offlineHealth, maxHealth);
                OnLifeStateChanged?.Invoke(offlineLifeState);
                Debug.Log($"<color=green>[PlayerHealth]</color> Offline player was REVIVED with {offlineHealth} HP!");
                CheckAllPlayersDownedCondition();
            }
        }

        // =====================================================================
        // CLIENT REQUESTS (ServerRpc)
        // =====================================================================

        public void TakeDamageFromClient(float amount)
        {
            if (IsNetworkSessionActive)
            {
                RequestTakeDamageServerRpc(amount);
            }
            else
            {
                TakeDamage(amount);
            }
        }

        public void HealFromClient(float amount)
        {
            if (IsNetworkSessionActive)
            {
                RequestHealServerRpc(amount);
            }
            else
            {
                Heal(amount);
            }
        }

        /// <summary>
        /// Server-authoritative (or offline) transition to Escaped once a living Survivor extracts through an unlocked ExitZone.
        /// </summary>
        private ulong GetPerformanceStatKey()
        {
            return TryGetComponent(out PlayerController selfCtrl)
                ? TheLastSignal.Core.GameManager.GetStatKey(selfCtrl)
                : TheLastSignal.Core.GameManager.OfflineLocalSurvivorKey;
        }

        public void MarkEscaped()
        {
            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    Debug.LogWarning("[PlayerHealth] MarkEscaped called on client directly.");
                    return;
                }

                if (lifeState.Value != PlayerLifeState.Alive) return;

                ResetReviveChannelServer();
                lifeState.Value = PlayerLifeState.Escaped;
                TheLastSignal.Core.GameManager.Instance?.RecordSurvivorEscaped(OwnerClientId);
                TheLastSignal.Core.GameManager.Instance?.RecordSurvivalTimeSnapshot(OwnerClientId);
                Debug.Log($"<color=lime>[PlayerHealth]</color> Survivor {gameObject.name} transitioned to ESCAPED!");
                CheckAllPlayersDownedCondition();
            }
            else
            {
                if (offlineLifeState != PlayerLifeState.Alive) return;

                offlineReviveProgress = 0f;
                offlineLifeState = PlayerLifeState.Escaped;
                TheLastSignal.Core.GameManager.Instance?.RecordSurvivorEscaped(0UL);
                TheLastSignal.Core.GameManager.Instance?.RecordSurvivalTimeSnapshot(0UL);
                GameAudioDirector.PlayHealthEvent(GameAudioDirector.HealthCue.Escaped, transform.position, true);
                OnLifeStateChanged?.Invoke(offlineLifeState);
                Debug.Log($"<color=lime>[PlayerHealth]</color> Offline Survivor {gameObject.name} transitioned to ESCAPED!");
                CheckAllPlayersDownedCondition();
            }
        }

        public void ReviveFromClient(float restoredHp = -1f)
        {
            if (IsNetworkSessionActive)
            {
                RequestReviveServerRpc(restoredHp);
            }
            else
            {
                Revive(restoredHp);
            }
        }

        /// <summary>
        /// Starts or continues a channeled revive interaction from <paramref name="rescuer"/> (F-06).
        /// In networked games, notifies the Server once on start while the Server itself ticks progress and re-validates every frame.
        /// </summary>
        public void BeginOrTickRevive(PlayerController rescuer, float deltaTime)
        {
            if (!CanInteract(rescuer))
            {
                CancelReviveChannel(rescuer);
                return;
            }

            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    ulong hostId = rescuer.IsSpawned ? rescuer.OwnerClientId : NetworkManager.ServerClientId;
                    bool otherActiveFresh = activeRescuerClientId != ulong.MaxValue &&
                                            activeRescuerClientId != hostId &&
                                            (Time.time - lastReviveServerTickTime) <= 0.5f;
                    if (!otherActiveFresh && activeRescuerClientId != hostId)
                    {
                        activeRescuerClientId = hostId;
                        reviveElapsed = 0f;
                        lastReviveServerTickTime = Time.time;
                    }
                    else if (activeRescuerClientId == hostId)
                    {
                        lastReviveServerTickTime = Time.time;
                    }
                }
                else if (!localChannelSent || (Time.time - lastClientReviveSendTime) >= 0.25f)
                {
                    localChannelSent = true;
                    lastClientReviveSendTime = Time.time;
                    SetReviveChannelingServerRpc(true);
                }
            }
            else
            {
                float rate = GetSanityActionRate(rescuer);
                float duration = Mathf.Max(0.5f, reviveChannelDuration);
                offlineReviveProgress = Mathf.Clamp01(offlineReviveProgress + ((deltaTime * rate) / duration));
                if (offlineReviveProgress >= 1f)
                {
                    offlineReviveProgress = 0f;
                    Revive();
                    ApplyReviveSanityBonus(rescuer);
                }
            }
        }

        public void CancelReviveChannel(PlayerController rescuer = null)
        {
            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    if (rescuer == null || !rescuer.IsSpawned || activeRescuerClientId == rescuer.OwnerClientId)
                    {
                        ResetReviveChannelServer();
                    }
                }
                else if (localChannelSent)
                {
                    localChannelSent = false;
                    SetReviveChannelingServerRpc(false);
                }
            }
            else
            {
                offlineReviveProgress = 0f;
            }
        }

        private void ResetReviveChannelServer()
        {
            activeRescuerClientId = ulong.MaxValue;
            reviveElapsed = 0f;
            if (IsSpawned)
            {
                reviveProgress.Value = 0f;
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void SetReviveChannelingServerRpc(bool active, RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (!active)
            {
                if (activeRescuerClientId == senderId)
                {
                    ResetReviveChannelServer();
                }
                return;
            }

            if (lifeState.Value != PlayerLifeState.Downed)
            {
                return;
            }

            if (!TryValidateRescuer(senderId, out _))
            {
                Debug.LogWarning($"[PlayerHealth] Rejected revive channel start from client {senderId} on {name}: invalid role, life state, or distance.");
                return;
            }

            // Do not hijack if another rescuer is already actively channeling on this victim
            if (activeRescuerClientId == ulong.MaxValue || activeRescuerClientId == senderId)
            {
                if (activeRescuerClientId != senderId)
                {
                    reviveElapsed = 0f;
                    reviveProgress.Value = 0f;
                }
                activeRescuerClientId = senderId;
                lastReviveServerTickTime = Time.time;
            }
        }

        private bool TryValidateRescuer(ulong rescuerClientId, out PlayerController rescuer)
        {
            rescuer = null;
            if (NetworkManager == null || !NetworkManager.ConnectedClients.TryGetValue(rescuerClientId, out NetworkClient client)
                || client.PlayerObject == null)
            {
                return false;
            }

            if (!client.PlayerObject.TryGetComponent(out rescuer) || rescuer == null)
            {
                return false;
            }

            if (rescuer.gameObject == gameObject || rescuer.IsMonster)
            {
                return false;
            }

            if (rescuer.TryGetComponent(out PlayerHealth rescuerHealth) && !rescuerHealth.IsAlive)
            {
                return false;
            }

            float maxRange = Mathf.Max(rescuer.InteractionRange + 0.8f, 2.5f);
            return ((Vector2)rescuer.transform.position - (Vector2)transform.position).sqrMagnitude <= (maxRange * maxRange);
        }

        private static float GetSanityActionRate(PlayerController rescuer)
        {
            if (rescuer == null || rescuer.IsMonster) return 1f;

            float rate = 1f;
            if (rescuer.TryGetComponent(out PlayerSanityState sanity))
            {
                var config = TheLastSignal.Core.GameManager.Instance != null ? TheLastSignal.Core.GameManager.Instance.SanityConfig : null;
                if (config != null) rate = config.GetActionSpeedMultiplier(sanity.Sanity);
                else if (sanity.Sanity <= 15f) rate = 0.65f;
                else if (sanity.Sanity <= 40f) rate = 0.80f;
            }

            // Passive Team Synergy: Logistics acts as Squad Medic (+25% channeled revive speed)
            if (rescuer.TryGetComponent(out PlayerRole playerRole) && playerRole.Role == SurvivorRole.Logistics)
            {
                float logisticsMult = TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                    ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.logisticsReviveSpeedMultiplier
                    : 1.25f;
                rate *= logisticsMult;
            }

            return rate;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestTakeDamageServerRpc(float amount, RpcParams rpcParams = default)
        {
            Debug.LogWarning("[PlayerHealth] Rejected RequestTakeDamageServerRpc: client self-damage is disabled in networked sessions.");
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestHealServerRpc(float amount, RpcParams rpcParams = default)
        {
            Debug.LogWarning("[PlayerHealth] Rejected RequestHealServerRpc: client self-heal is disabled in networked sessions.");
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        public void RequestSearchLockerHealServerRpc(Unity.Collections.FixedString64Bytes lockerName, RpcParams rpcParams = default)
        {
            if (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying) return;
            if (!IsAlive) return;
            if (TryGetComponent(out PlayerController pc) && pc.IsMonster) return;

            string targetName = lockerName.ToString();
            var lockers = FindObjectsByType<TheLastSignal.Entities.Environment.NodeBLockerContainer>(FindObjectsInactive.Exclude);
            TheLastSignal.Entities.Environment.NodeBLockerContainer found = null;
            for (int i = 0; i < lockers.Length; i++)
            {
                if (lockers[i] != null && lockers[i].gameObject.name == targetName)
                {
                    found = lockers[i];
                    break;
                }
            }

            if (found == null || found.IsSearched) return;
            if (Vector2.Distance(transform.position, found.transform.position) > 3.5f) return;

            found.MarkSearchedLocal();
            float lockerHeal = TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.nodeBLockerHealAmount
                : 20f;
            Heal(lockerHeal);
            NotifyLockerSearchedClientRpc(lockerName);
        }

        [ClientRpc]
        private void NotifyLockerSearchedClientRpc(Unity.Collections.FixedString64Bytes lockerName)
        {
            string targetName = lockerName.ToString();
            var lockers = FindObjectsByType<TheLastSignal.Entities.Environment.NodeBLockerContainer>(FindObjectsInactive.Exclude);
            for (int i = 0; i < lockers.Length; i++)
            {
                if (lockers[i] != null && lockers[i].gameObject.name == targetName)
                {
                    lockers[i].MarkSearchedLocal();
                    break;
                }
            }

            if (IsOwner)
            {
                bool isFull = CurrentHealth >= MaxHealth - 0.01f;
                TheLastSignal.UI.HUDManager.ShowToast(
                    isFull
                        ? TheLastSignal.Core.GameLocalization.Text(
                            "Tủ vật tư Node B: Đã kiểm tra (Máu đang đầy).",
                            "Node B Supply Locker: Searched (Health already full).")
                        : TheLastSignal.Core.GameLocalization.Text(
                            "Tủ vật tư Node B: Dùng Băng Gạc Vô Trùng (+20 HP).",
                            "Node B Supply Locker: Sterile Bandage applied (+20 HP)."),
                    new Color(0.3f, 1f, 0.5f, 1f),
                    3.0f);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestReviveServerRpc(float restoredHp, RpcParams rpcParams = default)
        {
            Debug.LogWarning("[PlayerHealth] Rejected RequestReviveServerRpc: use channeled revive ([E] hold) in networked sessions.");
        }

        // =====================================================================
        // IINTERACTABLE IMPLEMENTATION (Channeled Revive downed teammate)
        // =====================================================================

        public string InteractionPrompt => IsBeingRevived
            ? TheLastSignal.Core.GameLocalization.Text($"[E] Đang cứu đồng đội... {(ReviveProgress * 100f):0}%", $"[E] Reviving teammate... {(ReviveProgress * 100f):0}%")
            : TheLastSignal.Core.GameLocalization.Text("[E] Giữ để Cứu Đồng Đội", "[E] Hold to Revive Teammate");

        public string GetInteractionPrompt() => InteractionPrompt;

        public bool CanInteract(PlayerController rescuer)
        {
            if (!IsDowned) return false;
            if (rescuer == null || rescuer.gameObject == gameObject || rescuer.IsMonster) return false;
            if (rescuer.TryGetComponent(out PlayerHealth rescuerHealth) && !rescuerHealth.IsAlive) return false;

            float maxRange = Mathf.Max(rescuer.InteractionRange + 0.8f, 2.5f);
            if (((Vector2)rescuer.transform.position - (Vector2)transform.position).sqrMagnitude > maxRange * maxRange)
            {
                return false;
            }
            return true;
        }

        public void Interact(PlayerController rescuer)
        {
            if (!CanInteract(rescuer)) return;
            BeginOrTickRevive(rescuer, Time.deltaTime);
        }

        // =====================================================================
        // SESSION STATE & GAME OVER / EXTRACTION EVALUATION
        // =====================================================================

        /// <summary>
        /// Resets health to full and restores Alive state on session start/restart.
        /// </summary>
        public void ResetHealth()
        {
            hasPendingReconnectRestore = false;
            localChannelSent = false;
            lastClientReviveSendTime = -10f;
            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    currentHealth.Value = maxHealth;
                    lifeState.Value = PlayerLifeState.Alive;
                    serverBleedoutRemaining = bleedoutDuration;
                    bleedoutNetSyncTimer = 0f;
                    bleedoutRemaining.Value = bleedoutDuration;
                    ResetReviveChannelServer();
                }
            }
            else
            {
                if (Local == null)
                {
                    Local = this;
                    OnLocalPlayerHealthSpawned?.Invoke(this);
                }
                offlineHealth = maxHealth;
                offlineLifeState = PlayerLifeState.Alive;
                offlineBleedout = bleedoutDuration;
                offlineReviveProgress = 0f;
                OnHealthChanged?.Invoke(offlineHealth, maxHealth);
                OnLifeStateChanged?.Invoke(offlineLifeState);
            }

            CheckAllPlayersDownedCondition();
        }

        public void ServerRestoreSnapshot(float savedHealth, PlayerLifeState savedLifeState, float savedBleedout)
        {
            if (IsNetworkSessionActive && !IsServer) return;

            hasPendingReconnectRestore = true;
            ApplyBalanceConfigValues();
            float clampedHp = Mathf.Clamp(savedHealth, 0f, maxHealth);
            float clampedBleedout = Mathf.Clamp(savedBleedout, 0f, Mathf.Max(1f, bleedoutDuration));

            if (IsNetworkSessionActive)
            {
                currentHealth.Value = clampedHp;
                lifeState.Value = savedLifeState;
                serverBleedoutRemaining = clampedBleedout;
                bleedoutRemaining.Value = clampedBleedout;
                reviveProgress.Value = 0f;
                ResetReviveChannelServer();
            }
            else
            {
                offlineHealth = clampedHp;
                offlineLifeState = savedLifeState;
                offlineBleedout = clampedBleedout;
                offlineReviveProgress = 0f;
            }

            OnHealthChanged?.Invoke(CurrentHealth, maxHealth);
            OnLifeStateChanged?.Invoke(LifeState);
        }

        private static Coroutine gameOverCoroutine;
        private static PlayerHealth gameOverRunner;

        /// <summary>
        /// Server-authoritative evaluation of match termination across all non-Monster Survivors:
        /// - Any Survivor still Alive -> match continues.
        /// - 0 Alive Survivors & >= 1 Escaped (immediate when 0 Downed remain, or after 1.2s grace if remaining downed cannot self-revive) -> Survivor Victory.
        /// - 0 Alive Survivors & 0 Escaped -> Shade Victory after 1.2s grace.
        /// </summary>
        public static void CheckAllPlayersDownedCondition()
        {
            if (IsNetworkSessionActive && NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer)
            {
                return;
            }

            if (TheLastSignal.Core.GameManager.Instance == null || !TheLastSignal.Core.GameManager.Instance.IsPlaying)
            {
                return;
            }

            if (activePlayers.Count == 0)
            {
                return;
            }

            bool anySurvivorFound = false;
            int aliveCount = 0;
            int downedCount = 0;
            int activeEscapedCount = 0;

            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth p = activePlayers[i];
                if (p == null) continue;

                if (p.TryGetComponent(out PlayerController ctrl) && ctrl.IsMonster)
                {
                    continue;
                }

                anySurvivorFound = true;
                if (p.IsAlive) aliveCount++;
                else if (p.IsDowned) downedCount++;
                else if (p.IsEscaped) activeEscapedCount++;
            }

            var gm = TheLastSignal.Core.GameManager.Instance;
            int escapedCount = gm != null ? Mathf.Max(activeEscapedCount, gm.EscapedSurvivorCount) : activeEscapedCount;

            if (!anySurvivorFound)
            {
                if (gm != null && gm.HadSurvivorInMatch)
                {
                    if (escapedCount > 0)
                    {
                        gm.NotifySurvivorsEscapedVictory();
                    }
                    else
                    {
                        if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
                        {
                            int connectedClients = NetworkManager.Singleton != null ? NetworkManager.Singleton.ConnectedClientsIds.Count : 0;
                            if (connectedClients == 0 || gm.MatchActiveElapsedSeconds < 10f || gm.HasPendingReconnectSnapshots)
                            {
                                return;
                            }
                        }
                        gm.NotifyAllPlayersDowned();
                    }
                }
                return;
            }

            if (aliveCount > 0)
            {
                if (gameOverCoroutine != null && gameOverRunner != null)
                {
                    gameOverRunner.StopCoroutine(gameOverCoroutine);
                    gameOverCoroutine = null;
                    gameOverRunner = null;
                }
                return;
            }

            // All living survivors have extracted with nobody left Downed -> immediate Survivor Victory
            if (escapedCount > 0 && downedCount == 0)
            {
                if (gameOverCoroutine != null && gameOverRunner != null)
                {
                    gameOverRunner.StopCoroutine(gameOverCoroutine);
                    gameOverCoroutine = null;
                    gameOverRunner = null;
                }
                TheLastSignal.Core.GameManager.Instance.NotifySurvivorsEscapedVictory();
                return;
            }

            PlayerHealth runner = null;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                if (activePlayers[i] != null && activePlayers[i].gameObject.activeInHierarchy)
                {
                    runner = activePlayers[i];
                    break;
                }
            }

            if (runner != null && gameOverCoroutine == null)
            {
                gameOverRunner = runner;
                gameOverCoroutine = runner.StartCoroutine(DelayedGameOverRoutine());
            }
        }

        private static IEnumerator DelayedGameOverRoutine()
        {
            yield return new WaitForSeconds(1.2f);
            gameOverCoroutine = null;
            gameOverRunner = null;

            if (TheLastSignal.Core.GameManager.Instance == null || !TheLastSignal.Core.GameManager.Instance.IsPlaying)
            {
                yield break;
            }

            bool anySurvivorFound = false;
            int aliveCount = 0;
            int activeEscapedCount = 0;

            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth p = activePlayers[i];
                if (p == null) continue;
                if (p.TryGetComponent(out PlayerController ctrl) && ctrl.IsMonster) continue;

                anySurvivorFound = true;
                if (p.IsAlive) aliveCount++;
                else if (p.IsEscaped) activeEscapedCount++;
            }

            var gm = TheLastSignal.Core.GameManager.Instance;
            int escapedCount = gm != null ? Mathf.Max(activeEscapedCount, gm.EscapedSurvivorCount) : activeEscapedCount;

            if ((!anySurvivorFound && (gm == null || !gm.HadSurvivorInMatch)) || aliveCount > 0)
            {
                yield break;
            }

            if (escapedCount > 0)
            {
                Debug.Log($"<color=lime>[PlayerHealth]</color> Match ended with {escapedCount} escaped Survivor(s) and no remaining living crew. Awarding Survivor Victory.");
                TheLastSignal.Core.GameManager.Instance.NotifySurvivorsEscapedVictory();
            }
            else
            {
                Debug.Log("<color=red>[PlayerHealth]</color> ALL SURVIVORS ARE DOWNED! Triggering Game Over.");
                TheLastSignal.Core.GameManager.Instance.NotifyAllPlayersDowned();
            }
        }

        private void ApplySanityHitShock(bool enteredDowned)
        {
            if (IsNetworkSessionActive && !IsServer) return;
            if (TryGetComponent(out PlayerController selfCtrl) && selfCtrl.IsMonster) return;

            var cfg = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            float maxSanity = cfg != null ? cfg.MaxSanity : 100f;
            float hitLoss = cfg != null ? cfg.HitSanityLoss : 10f;

            if (hitLoss > 0f && TryGetComponent(out PlayerSanityState selfSanity))
            {
                selfSanity.ServerAdjustSanity(-hitLoss, maxSanity);
            }

            if (!enteredDowned) return;

            float witnessLoss = cfg != null ? cfg.TeammateDownedSanityLoss : 8f;
            float witnessRadius = cfg != null ? cfg.TeammateDownedWitnessRadius : 14f;
            if (witnessLoss <= 0f || witnessRadius <= 0.1f) return;

            float radiusSqr = witnessRadius * witnessRadius;
            Vector2 downedPos = transform.position;
            var allSanities = PlayerSanityState.ActiveStates;
            for (int i = 0; i < allSanities.Count; i++)
            {
                PlayerSanityState otherSanity = allSanities[i];
                if (otherSanity == null || otherSanity.gameObject == gameObject) continue;
                if (otherSanity.TryGetComponent(out PlayerController otherCtrl) && otherCtrl.IsMonster) continue;
                if (otherSanity.TryGetComponent(out PlayerHealth otherHealth) && !otherHealth.IsAlive) continue;

                if (((Vector2)otherSanity.transform.position - downedPos).sqrMagnitude <= radiusSqr)
                {
                    otherSanity.ServerAdjustSanity(-witnessLoss, maxSanity);
                }
            }
        }

        private void ApplyReviveSanityBonus(PlayerController rescuer)
        {
            if (IsNetworkSessionActive && !IsServer) return;

            var cfg = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            float maxSanity = cfg != null ? cfg.MaxSanity : 100f;
            float bonus = cfg != null ? cfg.ReviveSanityBonus : 10f;
            if (bonus <= 0f) return;

            if (TryGetComponent(out PlayerSanityState victimSanity))
            {
                victimSanity.ServerAdjustSanity(bonus, maxSanity);
            }

            if (rescuer != null && rescuer.gameObject != gameObject &&
                !rescuer.IsMonster &&
                rescuer.TryGetComponent(out PlayerSanityState rescuerSanity))
            {
                rescuerSanity.ServerAdjustSanity(bonus, maxSanity);
            }
        }
    }
}
