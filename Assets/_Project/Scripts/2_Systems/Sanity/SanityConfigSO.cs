using UnityEngine;
using TheLastSignal.Core.Backend;

namespace TheLastSignal.Systems.Sanity
{
    [CreateAssetMenu(menuName = "TheLastSignal/Configs/Sanity Config", fileName = "SanityConfigSO")]
    public class SanityConfigSO : ScriptableObject
    {
        [Header("Range")]
        [SerializeField] private float maxSanity = 100f;
        [SerializeField] private float startingSanity = 100f;
        [SerializeField] private float tickIntervalSeconds = 0.5f;

        [Header("Drain / Recovery (per second)")]
        [SerializeField] private float darknessDrainPerSecond = 0.5f;
        [SerializeField] private float flashlightDrainMultiplier = 0.5f;
        [SerializeField] private float lightRecoveryPerSecond = 1.0f;
        [SerializeField] private float teammateRecoveryPerSecond = 0.5f;
        [SerializeField] private float teammateRadius = 4f;
        [SerializeField] private float engineerAuraBonusPerSecond = 0.75f;

        [Header("Thresholds")]
        [SerializeField] private float uneasyThreshold = 70f;
        [SerializeField] private float distressedThreshold = 40f;
        [SerializeField] private float breakingThreshold = 15f;

        [Header("Gameplay Debuffs")]
        [SerializeField, Range(0.3f, 1f)] private float distressedMoveSpeedMultiplier = 0.88f;
        [SerializeField, Range(0.3f, 1f)] private float breakingMoveSpeedMultiplier = 0.76f;
        [SerializeField, Range(0.25f, 1f)] private float distressedActionSpeedMultiplier = 0.80f;
        [SerializeField, Range(0.25f, 1f)] private float breakingActionSpeedMultiplier = 0.65f;

        public float MaxSanity => maxSanity;
        public float StartingSanity => startingSanity;
        public float TickIntervalSeconds => tickIntervalSeconds;
        public float DarknessDrainPerSecond => darknessDrainPerSecond;
        public float FlashlightDrainMultiplier => flashlightDrainMultiplier;
        public float LightRecoveryPerSecond => lightRecoveryPerSecond;
        public float TeammateRecoveryPerSecond => teammateRecoveryPerSecond;
        public float TeammateRadius => teammateRadius;
        public float EngineerAuraBonusPerSecond => engineerAuraBonusPerSecond;
        public float UneasyThreshold => uneasyThreshold;
        public float DistressedThreshold => distressedThreshold;
        public float BreakingThreshold => breakingThreshold;
        public float DistressedMoveSpeedMultiplier => distressedMoveSpeedMultiplier;
        public float BreakingMoveSpeedMultiplier => breakingMoveSpeedMultiplier;
        public float DistressedActionSpeedMultiplier => distressedActionSpeedMultiplier;
        public float BreakingActionSpeedMultiplier => breakingActionSpeedMultiplier;

        public void ApplyRuntimeValues(GameBalanceConfig cfg)
        {
            if (cfg == null) return;
            maxSanity = Mathf.Max(10f, cfg.maxSanity);
            startingSanity = maxSanity;
            darknessDrainPerSecond = Mathf.Max(0f, cfg.sanityDarknessDrainPerSec);
            flashlightDrainMultiplier = Mathf.Clamp01(cfg.sanityFlashlightDrainMultiplier);
            lightRecoveryPerSecond = Mathf.Max(0f, cfg.sanityLightRecoveryPerSec);
            teammateRadius = Mathf.Max(0.5f, cfg.sanityTeammateRadius);
            teammateRecoveryPerSecond = Mathf.Max(0f, cfg.sanityTeammateRecoveryPerSec);
            engineerAuraBonusPerSecond = Mathf.Max(0f, cfg.engineerSanityAuraBonusPerSec);
            uneasyThreshold = Mathf.Clamp(cfg.sanityUneasyThreshold, 1f, maxSanity);
            distressedThreshold = Mathf.Clamp(cfg.sanityDistressedThreshold, 1f, uneasyThreshold);
            breakingThreshold = Mathf.Clamp(cfg.sanityBreakingThreshold, 0f, distressedThreshold);
            distressedMoveSpeedMultiplier = Mathf.Clamp(cfg.sanityDistressedMoveMultiplier, 0.25f, 1f);
            breakingMoveSpeedMultiplier = Mathf.Clamp(cfg.sanityBreakingMoveMultiplier, 0.25f, 1f);
            distressedActionSpeedMultiplier = Mathf.Clamp(cfg.sanityDistressedActionMultiplier, 0.2f, 1f);
            breakingActionSpeedMultiplier = Mathf.Clamp(cfg.sanityBreakingActionMultiplier, 0.2f, 1f);
        }

        public float GetMoveSpeedMultiplier(float sanityValue)
        {
            SanityLevel level = LevelFor(sanityValue);
            return level switch
            {
                SanityLevel.Breaking => breakingMoveSpeedMultiplier,
                SanityLevel.Distressed => distressedMoveSpeedMultiplier,
                _ => 1f
            };
        }

        public float GetActionSpeedMultiplier(float sanityValue)
        {
            SanityLevel level = LevelFor(sanityValue);
            return level switch
            {
                SanityLevel.Breaking => breakingActionSpeedMultiplier,
                SanityLevel.Distressed => distressedActionSpeedMultiplier,
                _ => 1f
            };
        }

        public SanityLevel LevelFor(float sanityValue)
        {
            if (sanityValue <= breakingThreshold) return SanityLevel.Breaking;
            if (sanityValue <= distressedThreshold) return SanityLevel.Distressed;
            if (sanityValue <= uneasyThreshold) return SanityLevel.Uneasy;
            return SanityLevel.Normal;
        }
    }
}
