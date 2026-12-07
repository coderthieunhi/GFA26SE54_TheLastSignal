using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Core.Backend;

namespace TheLastSignal.Entities.Player
{
    [RequireComponent(typeof(PlayerRole))]
    public class PlayerStamina : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        private const float DefaultBaseStamina = 100f;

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

        private PlayerRole playerRole;

        public float MaxStamina => IsNetworkSessionActive && IsSpawned ? maxStamina.Value : offlineMax;
        public float CurrentStamina => IsNetworkSessionActive && IsSpawned ? currentStamina.Value : offlineCurrent;
        public bool IsExhausted => IsNetworkSessionActive && IsSpawned ? isExhausted.Value : offlineExhausted;
        public bool CanSprint => CurrentStamina > 0.5f && !IsExhausted;

        private void Awake()
        {
            playerRole = GetComponent<PlayerRole>();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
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
            if (!IsNetworkSessionActive)
            {
                ApplyCapacityForCurrentRole();
            }
        }

        private void HandleRoleChanged(TheLastSignal.Core.SurvivorRole role)
        {
            ApplyCapacityForCurrentRole();
        }

        public void ApplyCapacityForCurrentRole()
        {
            var cfg = GameBalanceConfig.Active;
            float fallbackCapacity = playerRole.Role == TheLastSignal.Core.SurvivorRole.Engineer
                ? cfg.engineerStaminaCapacity
                : cfg.survivorBaseStamina;

            float capacity = playerRole.Data != null
                ? playerRole.Data.staminaCapacity
                : fallbackCapacity;

            regenDelayTimer = 0f;

            if (IsNetworkSessionActive)
            {
                if (!IsServer) return;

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

        public void TickSprint(bool isSprinting, float deltaTime, float drainPerSec = 18f, float regenPerSec = 14f)
        {
            if (deltaTime <= 0f) return;

            var cfg = GameBalanceConfig.Active;
            float normalDelay = Mathf.Max(0f, cfg.staminaNormalRegenDelaySec);
            float exhaustedDelay = Mathf.Max(0.05f, cfg.staminaExhaustedRegenDelaySec);
            float recoverRatio = Mathf.Clamp(cfg.staminaExhaustedRecoverRatio, 0.05f, 0.95f);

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
                        regenDelayTimer = exhaustedDelay;
                    }
                    else
                    {
                        regenDelayTimer = normalDelay;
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
                        if (exhausted && cur >= maxVal * recoverRatio)
                        {
                            exhausted = false;
                        }
                    }
                }

                if (!Mathf.Approximately(cur, currentStamina.Value))
                {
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
                        regenDelayTimer = exhaustedDelay;
                    }
                    else
                    {
                        regenDelayTimer = normalDelay;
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
                        if (offlineExhausted && offlineCurrent >= maxVal * recoverRatio)
                        {
                            offlineExhausted = false;
                        }
                    }
                }
            }
        }
    }
}
