using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Flat Unity gameplay balance configuration matching Backend V7 config_definitions
    /// (`unity_field` keys returned by GET /api/v1/matches/{matchId}/config and
    /// GET /api/v1/config/active/unity). Defaults match baseline gameplay tunables.
    /// </summary>
    [Serializable]
    public class MatchBalanceConfig
    {
        public string versionCode = "local-default";

        // 1. MATCH_FLOW
        public int requiredRepairs = 6;
        public float evacuationDurationSec = 70.0f;
        public float maxMatchDurationSec = 1800.0f;
        public float emptyServerTimeoutSec = 60.0f;
        public float gameOverGraceDelaySec = 1.2f;
        public bool enableSoloAiShade = true;

        // 2. SURVIVOR_CORE
        public float survivorMoveSpeed = 3.0f;
        public float survivorSprintMultiplier = 1.24f;
        public float survivorInteractionRange = 1.4f;
        public float survivorMaxHealth = 100.0f;
        public float survivorBaseStamina = 100.0f;
        public float staminaDrainPerSec = 18.0f;
        public float staminaRegenPerSec = 14.0f;
        public float staminaNormalRegenDelaySec = 0.55f;
        public float staminaExhaustedRegenDelaySec = 1.05f;
        public float staminaExhaustedRecoverRatio = 0.22f;
        public float downedCrawlSpeedMultiplier = 0.35f;
        public bool enablePassiveBleedout = true;
        public float bleedoutDurationSec = 60.0f;
        public float reviveChannelDurationSec = 4.0f;
        public float reviveHealthRatio = 0.35f;
        public float sprintNoiseRadius = 6.5f;

        // 3. SANITY_LIGHTING
        public float maxSanity = 100.0f;
        public float sanityDarknessDrainPerSec = 0.50f;
        public float sanityFlashlightDrainMultiplier = 0.50f;
        public float sanityLightRecoveryPerSec = 1.00f;
        public float sanityTeammateRadius = 4.0f;
        public float sanityTeammateRecoveryPerSec = 0.50f;
        public float sanityUneasyThreshold = 70.0f;
        public float sanityDistressedThreshold = 40.0f;
        public float sanityBreakingThreshold = 15.0f;
        public float sanityDistressedMoveMultiplier = 0.88f;
        public float sanityBreakingMoveMultiplier = 0.76f;
        public float sanityDistressedActionMultiplier = 0.80f;
        public float sanityBreakingActionMultiplier = 0.65f;
        public int sanityDistressedExtraSubtasks = 1;
        public float flashlightRange = 6.0f;
        public float flashlightConeAngle = 40.0f;

        // 4. ROLE_ENGINEER
        public float engineerStaminaCapacity = 140.0f;
        public float engineerRepairSpeedMultiplier = 1.40f;
        public int engineerStationSubtasks = 3;
        public float engineerSanityAuraBonusPerSec = 0.75f;

        // 5. ROLE_DRONE_OPERATOR
        public float droneOperatorStaminaCapacity = 100.0f;
        public int droneOperatorStationSubtasks = 5;
        public float droneFlightSpeed = 2.4f;
        public float droneMaxBattery = 138.0f;
        public float droneBatteryDrainPerSec = 4.0f;
        public float droneBatteryRechargePerSec = 0.8333f;
        public float droneSpotlightRange = 8.0f;
        public float droneSpotlightAngle = 45.0f;
        public float droneRadarRadius = 12.0f;
        public float droneRadarPingIntervalSec = 1.5f;
        public float droneUvBurstCost = 18.0f;
        public float droneUvBurstCooldownSec = 10.0f;
        public float droneUvBurstDurationSec = 2.5f;
        public float droneUvBurstRange = 10.5f;
        public float droneUvBurstSlowMultiplier = 0.55f;
        public float droneDoorOverrideCost = 10.0f;
        public float droneDoorOverrideCooldownSec = 1.0f;
        public float droneDoorOverrideRange = 2.6f;
        public float droneShadeJamDurationSec = 8.0f;

        // 6. ROLE_LOGISTICS
        public float logisticsStaminaCapacity = 100.0f;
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
        public float minigameFaultNoiseScale = 1.00f;
        public float minigameLockoutCooldownScale = 1.00f;
        public float minigameToleranceScale = 1.00f;
        public float minigameValveRequiredHoldSec = 2.5f;
        public int minigameIsotopeMaxAttempts = 5;
    }

    /// <summary>
    /// Shared runtime holder for the active dynamic balance configuration fetched from Backend.
    /// Keeps Unity functional with safe baseline defaults when offline/unreachable.
    /// </summary>
    public static class GameBalanceRuntime
    {
        public static MatchBalanceConfig Active { get; private set; } = new MatchBalanceConfig();
        public static bool IsLoadedFromBackend { get; private set; }
        public static event Action<MatchBalanceConfig> OnBalanceConfigApplied;

        public static MatchBalanceConfig ParseJson(string json)
        {
            MatchBalanceConfig cfg = new MatchBalanceConfig();
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    JsonUtility.FromJsonOverwrite(json, cfg);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[GameBalanceRuntime] Failed to parse balance JSON ({ex.GetType().Name}); using defaults.");
                    return new MatchBalanceConfig();
                }
            }

            ClampBounds(cfg);
            return cfg;
        }

        public static void Apply(MatchBalanceConfig config, bool fromBackend)
        {
            MatchBalanceConfig next = config ?? new MatchBalanceConfig();
            ClampBounds(next);
            Active = next;
            IsLoadedFromBackend = fromBackend;

            Debug.Log($"[GameBalanceRuntime] Applied balance config version='{next.versionCode}' (fromBackend={fromBackend}, requiredRepairs={next.requiredRepairs}, bleedout={next.enablePassiveBleedout}).");
            OnBalanceConfigApplied?.Invoke(Active);
        }

        public static void ResetToDefaults()
        {
            Active = new MatchBalanceConfig();
            IsLoadedFromBackend = false;
            OnBalanceConfigApplied?.Invoke(Active);
        }

        public static async Task<bool> FetchActivePublicConfigAsync(string backendUrl, int timeoutSeconds = 4)
        {
            string normalized = NormalizeBaseUrl(backendUrl);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            string url = $"{normalized}/api/v1/config/active/unity";
            try
            {
                using UnityWebRequest req = UnityWebRequest.Get(url);
                req.timeout = Mathf.Max(1, timeoutSeconds);
                UnityWebRequestAsyncOperation op = req.SendWebRequest();
                while (!op.isDone)
                {
                    await Task.Yield();
                }

                if (req.result != UnityWebRequest.Result.Success || req.responseCode < 200 || req.responseCode >= 300)
                {
                    Debug.LogWarning($"[GameBalanceRuntime] GET {url} failed ({req.result}, HTTP {req.responseCode}); keeping current balance config.");
                    return false;
                }

                string body = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
                if (string.IsNullOrWhiteSpace(body))
                {
                    return false;
                }

                MatchBalanceConfig parsed = ParseJson(body);
                Apply(parsed, fromBackend: true);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GameBalanceRuntime] FetchActivePublicConfigAsync threw ({ex.GetType().Name}: {ex.Message}); keeping current balance config.");
                return false;
            }
        }

        public static string NormalizeBaseUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            string trimmed = url.Trim().TrimEnd('/');
            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "http://" + trimmed;
            }
            return trimmed;
        }

        private static void ClampBounds(MatchBalanceConfig c)
        {
            if (c == null) return;
            if (string.IsNullOrWhiteSpace(c.versionCode)) c.versionCode = "local-default";

            c.requiredRepairs = Mathf.Clamp(c.requiredRepairs, 1, 9);
            c.evacuationDurationSec = Mathf.Clamp(c.evacuationDurationSec, 15f, 300f);
            c.maxMatchDurationSec = Mathf.Clamp(c.maxMatchDurationSec, 180f, 3600f);
            c.emptyServerTimeoutSec = Mathf.Clamp(c.emptyServerTimeoutSec, 15f, 600f);
            c.gameOverGraceDelaySec = Mathf.Clamp(c.gameOverGraceDelaySec, 0.2f, 10f);

            c.survivorMoveSpeed = Mathf.Clamp(c.survivorMoveSpeed, 1f, 8f);
            c.survivorSprintMultiplier = Mathf.Clamp(c.survivorSprintMultiplier, 1.05f, 2.0f);
            c.survivorInteractionRange = Mathf.Clamp(c.survivorInteractionRange, 0.8f, 3.5f);
            c.survivorMaxHealth = Mathf.Clamp(c.survivorMaxHealth, 25f, 300f);
            c.survivorBaseStamina = Mathf.Clamp(c.survivorBaseStamina, 40f, 300f);
            c.staminaDrainPerSec = Mathf.Clamp(c.staminaDrainPerSec, 2f, 60f);
            c.staminaRegenPerSec = Mathf.Clamp(c.staminaRegenPerSec, 2f, 60f);
            c.staminaNormalRegenDelaySec = Mathf.Clamp(c.staminaNormalRegenDelaySec, 0f, 5f);
            c.staminaExhaustedRegenDelaySec = Mathf.Clamp(c.staminaExhaustedRegenDelaySec, 0.1f, 8f);
            c.staminaExhaustedRecoverRatio = Mathf.Clamp(c.staminaExhaustedRecoverRatio, 0.05f, 0.8f);
            c.downedCrawlSpeedMultiplier = Mathf.Clamp(c.downedCrawlSpeedMultiplier, 0.15f, 0.9f);
            c.bleedoutDurationSec = Mathf.Clamp(c.bleedoutDurationSec, 10f, 300f);
            c.reviveChannelDurationSec = Mathf.Clamp(c.reviveChannelDurationSec, 0.5f, 15f);
            c.reviveHealthRatio = Mathf.Clamp(c.reviveHealthRatio, 0.1f, 1f);
            c.sprintNoiseRadius = Mathf.Clamp(c.sprintNoiseRadius, 1f, 20f);

            c.maxSanity = Mathf.Clamp(c.maxSanity, 20f, 300f);
            c.sanityDarknessDrainPerSec = Mathf.Clamp(c.sanityDarknessDrainPerSec, 0f, 10f);
            c.sanityFlashlightDrainMultiplier = Mathf.Clamp(c.sanityFlashlightDrainMultiplier, 0.1f, 1f);
            c.sanityLightRecoveryPerSec = Mathf.Clamp(c.sanityLightRecoveryPerSec, 0f, 10f);
            c.sanityTeammateRadius = Mathf.Clamp(c.sanityTeammateRadius, 1f, 15f);
            c.sanityTeammateRecoveryPerSec = Mathf.Clamp(c.sanityTeammateRecoveryPerSec, 0f, 10f);
            c.sanityBreakingThreshold = Mathf.Clamp(c.sanityBreakingThreshold, 1f, c.maxSanity * 0.5f);
            c.sanityDistressedThreshold = Mathf.Clamp(c.sanityDistressedThreshold, c.sanityBreakingThreshold + 1f, c.maxSanity * 0.8f);
            c.sanityUneasyThreshold = Mathf.Clamp(c.sanityUneasyThreshold, c.sanityDistressedThreshold + 1f, c.maxSanity);
            c.sanityDistressedMoveMultiplier = Mathf.Clamp(c.sanityDistressedMoveMultiplier, 0.4f, 1f);
            c.sanityBreakingMoveMultiplier = Mathf.Clamp(c.sanityBreakingMoveMultiplier, 0.35f, 1f);
            c.sanityDistressedActionMultiplier = Mathf.Clamp(c.sanityDistressedActionMultiplier, 0.4f, 1f);
            c.sanityBreakingActionMultiplier = Mathf.Clamp(c.sanityBreakingActionMultiplier, 0.35f, 1f);
            c.sanityDistressedExtraSubtasks = Mathf.Clamp(c.sanityDistressedExtraSubtasks, 0, 3);
            c.flashlightRange = Mathf.Clamp(c.flashlightRange, 2f, 16f);
            c.flashlightConeAngle = Mathf.Clamp(c.flashlightConeAngle, 15f, 110f);

            c.engineerStaminaCapacity = Mathf.Clamp(c.engineerStaminaCapacity, 40f, 300f);
            c.engineerRepairSpeedMultiplier = Mathf.Clamp(c.engineerRepairSpeedMultiplier, 0.5f, 3f);
            c.engineerStationSubtasks = Mathf.Clamp(c.engineerStationSubtasks, 1, 8);
            c.engineerSanityAuraBonusPerSec = Mathf.Clamp(c.engineerSanityAuraBonusPerSec, 0f, 5f);

            c.droneOperatorStaminaCapacity = Mathf.Clamp(c.droneOperatorStaminaCapacity, 40f, 300f);
            c.droneOperatorStationSubtasks = Mathf.Clamp(c.droneOperatorStationSubtasks, 1, 8);
            c.droneFlightSpeed = Mathf.Clamp(c.droneFlightSpeed, 0.8f, 8f);
            c.droneMaxBattery = Mathf.Clamp(c.droneMaxBattery, 30f, 400f);
            c.droneBatteryDrainPerSec = Mathf.Clamp(c.droneBatteryDrainPerSec, 0.5f, 20f);
            c.droneBatteryRechargePerSec = Mathf.Clamp(c.droneBatteryRechargePerSec, 0.1f, 20f);
            c.droneSpotlightRange = Mathf.Clamp(c.droneSpotlightRange, 2f, 18f);
            c.droneSpotlightAngle = Mathf.Clamp(c.droneSpotlightAngle, 15f, 120f);
            c.droneRadarRadius = Mathf.Clamp(c.droneRadarRadius, 4f, 30f);
            c.droneRadarPingIntervalSec = Mathf.Clamp(c.droneRadarPingIntervalSec, 0.3f, 8f);
            c.droneUvBurstCost = Mathf.Clamp(c.droneUvBurstCost, 0f, 100f);
            c.droneUvBurstCooldownSec = Mathf.Clamp(c.droneUvBurstCooldownSec, 1f, 60f);
            c.droneUvBurstDurationSec = Mathf.Clamp(c.droneUvBurstDurationSec, 0.5f, 15f);
            c.droneUvBurstRange = Mathf.Clamp(c.droneUvBurstRange, 3f, 25f);
            c.droneUvBurstSlowMultiplier = Mathf.Clamp(c.droneUvBurstSlowMultiplier, 0.2f, 1f);
            c.droneDoorOverrideCost = Mathf.Clamp(c.droneDoorOverrideCost, 0f, 100f);
            c.droneDoorOverrideCooldownSec = Mathf.Clamp(c.droneDoorOverrideCooldownSec, 0.2f, 15f);
            c.droneDoorOverrideRange = Mathf.Clamp(c.droneDoorOverrideRange, 1f, 10f);
            c.droneShadeJamDurationSec = Mathf.Clamp(c.droneShadeJamDurationSec, 1f, 30f);

            c.logisticsStaminaCapacity = Mathf.Clamp(c.logisticsStaminaCapacity, 40f, 300f);
            c.logisticsStationSubtasks = Mathf.Clamp(c.logisticsStationSubtasks, 1, 8);
            c.logisticsReviveSpeedMultiplier = Mathf.Clamp(c.logisticsReviveSpeedMultiplier, 0.5f, 3f);
            c.logisticsStunDurationSec = Mathf.Clamp(c.logisticsStunDurationSec, 0.5f, 10f);
            c.logisticsStunCooldownSec = Mathf.Clamp(c.logisticsStunCooldownSec, 2f, 60f);
            c.logisticsStunRange = Mathf.Clamp(c.logisticsStunRange, 1.5f, 12f);

            c.shadePvpBaseSpeed = Mathf.Clamp(c.shadePvpBaseSpeed, 1f, 8f);
            c.shadePvpDarknessSpeedMultiplier = Mathf.Clamp(c.shadePvpDarknessSpeedMultiplier, 0.8f, 2f);
            c.shadePvpLightSlowMultiplier = Mathf.Clamp(c.shadePvpLightSlowMultiplier, 0.3f, 1f);
            c.shadePvpStrongLightSlowMultiplier = Mathf.Clamp(c.shadePvpStrongLightSlowMultiplier, 0.25f, 1f);
            c.shadePvpSlashDamage = Mathf.Clamp(c.shadePvpSlashDamage, 10f, 150f);
            c.shadePvpSlashCooldownSec = Mathf.Clamp(c.shadePvpSlashCooldownSec, 0.2f, 5f);
            c.shadePvpSlashRange = Mathf.Clamp(c.shadePvpSlashRange, 0.8f, 4f);
            c.shadePvpDownedBleedoutDamageSec = Mathf.Clamp(c.shadePvpDownedBleedoutDamageSec, 5f, 120f);
            c.shadePvpDashCooldownSec = Mathf.Clamp(c.shadePvpDashCooldownSec, 1f, 30f);
            c.shadePvpDashDistance = Mathf.Clamp(c.shadePvpDashDistance, 1.5f, 12f);
            c.shadePvpDashDurationSec = Mathf.Clamp(c.shadePvpDashDurationSec, 0.06f, 0.8f);

            c.shadeAiLurkSpeed = Mathf.Clamp(c.shadeAiLurkSpeed, 0.6f, 6f);
            c.shadeAiStalkSpeed = Mathf.Clamp(c.shadeAiStalkSpeed, 0.8f, 7f);
            c.shadeAiLightSlowMultiplier = Mathf.Clamp(c.shadeAiLightSlowMultiplier, 0.25f, 1f);
            c.shadeAiSafeZoneSlowMultiplier = Mathf.Clamp(c.shadeAiSafeZoneSlowMultiplier, 0.2f, 1f);
            c.shadeAiSafeZoneRepelDurationSec = Mathf.Clamp(c.shadeAiSafeZoneRepelDurationSec, 0.5f, 10f);
            c.shadeAiSightRange = Mathf.Clamp(c.shadeAiSightRange, 2f, 20f);
            c.shadeAiHearingMovingRange = Mathf.Clamp(c.shadeAiHearingMovingRange, 0.5f, 15f);
            c.shadeAiSlashDamage = Mathf.Clamp(c.shadeAiSlashDamage, 10f, 120f);
            c.shadeAiSlashCooldownSec = Mathf.Clamp(c.shadeAiSlashCooldownSec, 0.5f, 15f);
            c.shadeAiDashCooldownSec = Mathf.Clamp(c.shadeAiDashCooldownSec, 2f, 60f);
            c.shadeAiDashDistance = Mathf.Clamp(c.shadeAiDashDistance, 1.5f, 12f);
            c.shadeAiDoorBreachDurationSec = Mathf.Clamp(c.shadeAiDoorBreachDurationSec, 0.25f, 10f);

            c.doorToggleNoiseRadius = Mathf.Clamp(c.doorToggleNoiseRadius, 1f, 25f);
            c.minigameFaultNoiseScale = Mathf.Clamp(c.minigameFaultNoiseScale, 0.2f, 3f);
            c.minigameLockoutCooldownScale = Mathf.Clamp(c.minigameLockoutCooldownScale, 0.2f, 3f);
            c.minigameToleranceScale = Mathf.Clamp(c.minigameToleranceScale, 0.4f, 2.5f);
            c.minigameValveRequiredHoldSec = Mathf.Clamp(c.minigameValveRequiredHoldSec, 0.5f, 10f);
            c.minigameIsotopeMaxAttempts = Mathf.Clamp(c.minigameIsotopeMaxAttempts, 1, 15);
        }
    }
}
