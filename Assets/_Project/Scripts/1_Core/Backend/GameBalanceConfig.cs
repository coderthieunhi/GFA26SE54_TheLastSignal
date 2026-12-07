using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Flat, JsonUtility-compatible runtime gameplay configuration snapshot compiled dynamically
    /// from PostgreSQL's metadata-driven config_definitions + balance_config_values tables.
    /// Field names match config_definitions.unity_field 1:1.
    /// </summary>
    [Serializable]
    public class GameBalanceConfig
    {
        public static GameBalanceConfig Active { get; private set; } = new GameBalanceConfig();

        public static event Action<GameBalanceConfig> OnActiveConfigUpdated;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Active = new GameBalanceConfig();
            OnActiveConfigUpdated = null;
        }

        public static void SetActive(GameBalanceConfig nextConfig)
        {
            Active = nextConfig ?? new GameBalanceConfig();
            OnActiveConfigUpdated?.Invoke(Active);
        }

        // Metadata
        public string versionCode = "v2.0.0-baseline";

        // 1. MATCH_FLOW
        public int requiredRepairs = 6;
        public float evacuationDurationSec = 70f;
        public float maxMatchDurationSec = 1800f;
        public float emptyServerTimeoutSec = 60f;
        public float gameOverGraceDelaySec = 1.2f;
        public bool enableSoloAiShade = true;

        // 2. SURVIVOR_CORE
        public float survivorMoveSpeed = 3.0f;
        public float survivorSprintMultiplier = 1.24f;
        public float survivorInteractionRange = 1.4f;
        public float survivorMaxHealth = 100f;
        public float survivorBaseStamina = 100f;
        public float staminaDrainPerSec = 18f;
        public float staminaRegenPerSec = 14f;
        public float staminaNormalRegenDelaySec = 0.55f;
        public float staminaExhaustedRegenDelaySec = 1.05f;
        public float staminaExhaustedRecoverRatio = 0.22f;
        public float downedCrawlSpeedMultiplier = 0.35f;
        public bool enablePassiveBleedout = false;
        public float bleedoutDurationSec = 60f;
        public float reviveChannelDurationSec = 4.0f;
        public float reviveHealthRatio = 0.35f;
        public float sprintNoiseRadius = 6.5f;

        // 3. SANITY_LIGHTING
        public float maxSanity = 100f;
        public float sanityDarknessDrainPerSec = 0.50f;
        public float sanityFlashlightDrainMultiplier = 0.50f;
        public float sanityLightRecoveryPerSec = 1.00f;
        public float sanityTeammateRadius = 4.0f;
        public float sanityTeammateRecoveryPerSec = 0.50f;
        public float sanityUneasyThreshold = 70f;
        public float sanityDistressedThreshold = 40f;
        public float sanityBreakingThreshold = 15f;
        public float sanityDistressedMoveMultiplier = 0.88f;
        public float sanityBreakingMoveMultiplier = 0.76f;
        public float sanityDistressedActionMultiplier = 0.80f;
        public float sanityBreakingActionMultiplier = 0.65f;
        public int sanityDistressedExtraSubtasks = 1;
        public float flashlightRange = 6.0f;
        public float flashlightConeAngle = 40f;

        // 4. ROLE_ENGINEER
        public float engineerStaminaCapacity = 140f;
        public float engineerRepairSpeedMultiplier = 1.40f;
        public int engineerStationSubtasks = 3;
        public float engineerSanityAuraBonusPerSec = 0.75f;

        // 5. ROLE_DRONE_OPERATOR
        public float droneOperatorStaminaCapacity = 100f;
        public int droneOperatorStationSubtasks = 5;
        public float droneFlightSpeed = 2.4f;
        public float droneMaxBattery = 138f;
        public float droneBatteryDrainPerSec = 4.0f;
        public float droneBatteryRechargePerSec = 0.8333f;
        public float droneSpotlightRange = 8.0f;
        public float droneSpotlightAngle = 45f;
        public float droneRadarRadius = 12.0f;
        public float droneRadarPingIntervalSec = 1.5f;
        public float droneUvBurstCost = 18f;
        public float droneUvBurstCooldownSec = 10.0f;
        public float droneUvBurstDurationSec = 2.5f;
        public float droneUvBurstRange = 10.5f;
        public float droneUvBurstSlowMultiplier = 0.55f;
        public float droneDoorOverrideCost = 10f;
        public float droneDoorOverrideCooldownSec = 1.0f;
        public float droneDoorOverrideRange = 2.6f;
        public float droneShadeJamDurationSec = 8.0f;

        // 6. ROLE_LOGISTICS
        public float logisticsStaminaCapacity = 100f;
        public int logisticsStationSubtasks = 5;
        public float logisticsReviveSpeedMultiplier = 1.25f;
        public float logisticsStunDurationSec = 3.0f;
        public float logisticsStunCooldownSec = 15.0f;
        public float logisticsStunRange = 4.0f;

        // 7. SHADE_PVP
        public float shadePvpBaseSpeed = 3.0f;
        public float shadePvpDarknessSpeedMultiplier = 1.15f;
        public float shadePvpLightSlowMultiplier = 0.72f;
        public float shadePvpStrongLightSlowMultiplier = 0.60f;
        public float shadePvpSlashDamage = 50.0f;
        public float shadePvpSlashCooldownSec = 0.70f;
        public float shadePvpSlashRange = 1.80f;
        public float shadePvpDownedBleedoutDamageSec = 30.0f;
        public float shadePvpDashCooldownSec = 6.0f;
        public float shadePvpDashDistance = 4.5f;
        public float shadePvpDashDurationSec = 0.18f;

        // 8. SHADE_AI
        public float shadeAiLurkSpeed = 1.85f;
        public float shadeAiStalkSpeed = 2.85f;
        public float shadeAiLightSlowMultiplier = 0.64f;
        public float shadeAiSafeZoneSlowMultiplier = 0.50f;
        public float shadeAiSafeZoneRepelDurationSec = 3.0f;
        public float shadeAiSightRange = 8.5f;
        public float shadeAiHearingMovingRange = 3.4f;
        public float shadeAiSlashDamage = 34.0f;
        public float shadeAiSlashCooldownSec = 4.95f;
        public float shadeAiDashCooldownSec = 25.5f;
        public float shadeAiDashDistance = 4.2f;
        public float shadeAiDoorBreachDurationSec = 1.25f;

        // 9. MAP_AND_MINIGAMES
        public float nodeAPowerDurationSec = 8.0f;
        public float nodeASurvivorChannelSec = 3.0f;
        public float nodeAMonsterChannelSec = 0.8f;
        public float nodeAShadeSlowMultiplier = 0.80f;
        public int nodeBMaxFuseSwitches = 3;
        public float nodeBEmergencyResetSec = 5.0f;
        public float nodeBBreakerNoiseRadius = 24.0f;
        public float nodeBLockerHealAmount = 20.0f;
        public float nodeCActiveDurationSec = 5.0f;
        public float nodeCCooldownDurationSec = 15.0f;
        public float nodeCSafeRadius = 6.0f;
        public float nodeCShadeSlowMultiplier = 0.80f;
        public float doorToggleNoiseRadius = 7.2f;
        public float minigameFaultNoiseScale = 1.0f;
        public float minigameLockoutCooldownScale = 1.0f;
        public float minigameToleranceScale = 1.0f;
        public float minigameValveRequiredHoldSec = 2.5f;
        public int minigameIsotopeMaxAttempts = 5;

        public string ToJson() => JsonUtility.ToJson(this);

        public static GameBalanceConfig FromJsonOrDefault(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new GameBalanceConfig();
            }

            try
            {
                GameBalanceConfig parsed = new GameBalanceConfig();
                JsonUtility.FromJsonOverwrite(json, parsed);
                return parsed;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GameBalanceConfig] Failed to parse JSON ({ex.GetType().Name}); falling back to baseline defaults.");
                return new GameBalanceConfig();
            }
        }

        /// <summary>
        /// Public read-only fetch for Solo / LegacyClientHost sessions when a Backend URL is reachable.
        /// Fails gracefully to local defaults within 2 seconds if offline.
        /// </summary>
        public static async Task<GameBalanceConfig> FetchPublicActiveAsync(string backendUrl, int timeoutSeconds = 2)
        {
            string resolvedUrl = string.IsNullOrWhiteSpace(backendUrl)
                ? PlayerPrefs.GetString("TLS_BackendUrl", "http://localhost:8080")
                : backendUrl;

            if (string.IsNullOrWhiteSpace(resolvedUrl))
            {
                return null;
            }

            string endpoint = $"{resolvedUrl.TrimEnd('/')}/api/v1/config/active/unity";
            using UnityWebRequest req = UnityWebRequest.Get(endpoint);
            req.timeout = Mathf.Max(1, timeoutSeconds);

            try
            {
                UnityWebRequestAsyncOperation op = req.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                if (req.result == UnityWebRequest.Result.Success && !string.IsNullOrWhiteSpace(req.downloadHandler.text))
                {
                    return FromJsonOrDefault(req.downloadHandler.text);
                }
            }
            catch
            {
                // Offline practice mode expectedly continues with baseline defaults.
            }

            return null;
        }
    }
}
