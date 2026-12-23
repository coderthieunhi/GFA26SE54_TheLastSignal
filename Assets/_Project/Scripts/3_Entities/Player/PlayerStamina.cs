using Unity.Netcode;
using UnityEngine;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Replicated stamina capacity, set once from the player's assigned role (Engineer: larger
    /// capacity). No drain/regen loop exists yet — there is no sprint/exertion mechanic anywhere in
    /// this project to consume it — so this is deliberately a capacity-only scaffold: it replicates
    /// Max/Current (current starts full) so the role's effect is visible and testable, and gives a
    /// future stamina-consuming system (sprinting, repair effort, ...) a ready server-authoritative
    /// value to drain rather than inventing one then. See the task's own report for this call-out.
    /// </summary>
    [RequireComponent(typeof(PlayerRole))]
    public class PlayerStamina : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        private const float DefaultBaseStamina = 100f;
        private const float EngineerBonusStamina = 40f;
        private const float NormalRegenDelay = 0.55f;
        private const float ExhaustedRegenDelay = 1.05f;
        private const float ExhaustedRecoverRatio = 0.22f;

        private readonly NetworkVariable<float> maxStamina = new NetworkVariable<float>(
            DefaultBaseStamina, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> currentStamina = new NetworkVariable<float>(
            DefaultBaseStamina, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> isExhausted = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private float offlineMax = DefaultBaseStamina;
        private float offlineCurrent = DefaultBaseStamina;
        private bool offlineExhausted = false;
        private float regenDelayTimer = 0f;
        private float netSyncTimer = 0f;

        private PlayerRole playerRole;

        private float GetRoleDefaultCapacity()
        {
            float baseFallback = TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.survivorBaseStamina
                : DefaultBaseStamina;
            if (playerRole == null) return Mathf.Max(40f, baseFallback);
            if (playerRole.Data != null && playerRole.Data.staminaCapacity > 1f)
            {
                return playerRole.Data.staminaCapacity;
            }
            return playerRole.Role == TheLastSignal.Core.SurvivorRole.Engineer
                ? baseFallback + EngineerBonusStamina
                : baseFallback;
        }

        public float MaxStamina
        {
            get
            {
                if (IsNetworkSessionActive && IsSpawned)
                {
                    return maxStamina.Value > 1f ? maxStamina.Value : GetRoleDefaultCapacity();
                }
                return offlineMax > 1f ? offlineMax : GetRoleDefaultCapacity();
            }
        }

        public float CurrentStamina
        {
            get
            {
                float maxCap = MaxStamina;
                if (IsNetworkSessionActive && IsSpawned)
                {
                    float raw = maxStamina.Value > 1f ? currentStamina.Value : maxCap;
                    return Mathf.Clamp(raw, 0f, maxCap);
                }
                return Mathf.Clamp(offlineCurrent, 0f, maxCap);
            }
        }

        public bool IsExhausted => IsNetworkSessionActive && IsSpawned ? isExhausted.Value : offlineExhausted;
        public bool CanSprint => CurrentStamina > 0.5f && !IsExhausted;

        private void Awake()
        {
            playerRole = GetComponent<PlayerRole>();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            netSyncTimer = 0f;
            playerRole.OnRoleChanged += HandleRoleChanged;
            ApplyCapacityForCurrentRole();
        }

        public override void OnNetworkDespawn()
        {
            playerRole.OnRoleChanged -= HandleRoleChanged;
            base.OnNetworkDespawn();
        }

        private void Start()
        {
            if (playerRole != null)
            {
                playerRole.OnRoleChanged -= HandleRoleChanged;
                playerRole.OnRoleChanged += HandleRoleChanged;
            }
            if (!IsNetworkSessionActive)
            {
                ApplyCapacityForCurrentRole();
            }
        }

        public override void OnDestroy()
        {
            if (playerRole != null)
            {
                playerRole.OnRoleChanged -= HandleRoleChanged;
            }
            base.OnDestroy();
        }

        public void ResetForNewMatch()
        {
            ApplyCapacityForCurrentRole();
        }

        public void ServerRestoreStamina(float savedStamina)
        {
            float maxCap = IsNetworkSessionActive ? maxStamina.Value : offlineMax;
            if (maxCap <= 0f) maxCap = DefaultBaseStamina;
            float clamped = Mathf.Clamp(savedStamina, 0f, maxCap);
            regenDelayTimer = 0f;

            if (IsNetworkSessionActive)
            {
                if (!IsServer) return;
                currentStamina.Value = clamped;
                isExhausted.Value = clamped <= 0.5f;
            }
            else
            {
                offlineCurrent = clamped;
                offlineExhausted = clamped <= 0.5f;
            }
        }

        private void HandleRoleChanged(TheLastSignal.Core.SurvivorRole role)
        {
            ApplyCapacityForCurrentRole();
        }

        private static float GetNormalRegenDelay() =>
            TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.staminaNormalRegenDelaySec
                : NormalRegenDelay;

        private static float GetExhaustedRegenDelay() =>
            TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.staminaExhaustedRegenDelaySec
                : ExhaustedRegenDelay;

        private static float GetExhaustedRecoverRatio() =>
            TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.staminaExhaustedRecoverRatio
                : ExhaustedRecoverRatio;

        /// <summary>Server-only (and the offline-fallback writer). Resets capacity to the role's
        /// configured value (Engineer gets +40 stamina over other roles: 140 vs 100) and refills current to full.</summary>
        private void ApplyCapacityForCurrentRole()
        {
            float baseFallback = TheLastSignal.Core.Backend.GameBalanceRuntime.Active != null
                ? TheLastSignal.Core.Backend.GameBalanceRuntime.Active.survivorBaseStamina
                : DefaultBaseStamina;
            float capacity = playerRole.Data != null
                ? playerRole.Data.staminaCapacity
                : (playerRole.Role == TheLastSignal.Core.SurvivorRole.Engineer
                    ? baseFallback + EngineerBonusStamina
                    : baseFallback);

            regenDelayTimer = 0f;

            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    return;
                }

                maxStamina.Value = capacity;
                currentStamina.Value = capacity;
                isExhausted.Value = false;
            }
            else
            {
                offlineMax = capacity;
                offlineCurrent = capacity;
                offlineExhausted = false;
            }
        }

        /// <summary>
        /// Server-authoritative (and offline fallback) stamina consumption/regeneration tick for sprinting.
        /// Enforces a regen delay after sprinting and an exhaustion lockout until 22% stamina recovers.
        /// </summary>
        public void TickSprint(bool isSprinting, float deltaTime, float drainPerSec = 18f, float regenPerSec = 14f)
        {
            if (deltaTime <= 0f) return;

            if (IsNetworkSessionActive)
            {
                if (!IsServer) return;

                float maxVal = Mathf.Max(1f, maxStamina.Value);
                float cur = currentStamina.Value;
                bool exhausted = isExhausted.Value;

                if (isSprinting && !exhausted)
                {
                    cur = Mathf.Max(0f, cur - (drainPerSec * deltaTime));
                    if (cur <= 0.01f)
                    {
                        cur = 0f;
                        exhausted = true;
                        regenDelayTimer = GetExhaustedRegenDelay();
                    }
                    else
                    {
                        regenDelayTimer = GetNormalRegenDelay();
                    }
                }
                else
                {
                    if (regenDelayTimer > 0f)
                    {
                        regenDelayTimer = Mathf.Max(0f, regenDelayTimer - deltaTime);
                    }
                    else if (cur < maxVal)
                    {
                        cur = Mathf.Min(maxVal, cur + (regenPerSec * deltaTime));
                        if (exhausted && cur >= maxVal * GetExhaustedRecoverRatio())
                        {
                            exhausted = false;
                        }
                    }
                }

                netSyncTimer += deltaTime;
                bool edgeOrLargeDelta = cur <= 0f || cur >= maxVal || isExhausted.Value != exhausted || Mathf.Abs(cur - currentStamina.Value) >= 2f;
                if (!Mathf.Approximately(cur, currentStamina.Value) && (edgeOrLargeDelta || netSyncTimer >= 0.1f))
                {
                    netSyncTimer = 0f;
                    currentStamina.Value = cur;
                }
                if (isExhausted.Value != exhausted)
                {
                    isExhausted.Value = exhausted;
                }
            }
            else
            {
                float maxVal = Mathf.Max(1f, offlineMax);
                if (isSprinting && !offlineExhausted)
                {
                    offlineCurrent = Mathf.Max(0f, offlineCurrent - (drainPerSec * deltaTime));
                    if (offlineCurrent <= 0.01f)
                    {
                        offlineCurrent = 0f;
                        offlineExhausted = true;
                        regenDelayTimer = GetExhaustedRegenDelay();
                    }
                    else
                    {
                        regenDelayTimer = GetNormalRegenDelay();
                    }
                }
                else
                {
                    if (regenDelayTimer > 0f)
                    {
                        regenDelayTimer = Mathf.Max(0f, regenDelayTimer - deltaTime);
                    }
                    else if (offlineCurrent < maxVal)
                    {
                        offlineCurrent = Mathf.Min(maxVal, offlineCurrent + (regenPerSec * deltaTime));
                        if (offlineExhausted && offlineCurrent >= maxVal * GetExhaustedRecoverRatio())
                        {
                            offlineExhausted = false;
                        }
                    }
                }
            }
        }
    }
}
