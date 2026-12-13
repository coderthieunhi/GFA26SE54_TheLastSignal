using UnityEngine;

namespace TheLastSignal.Systems.Sanity
{
    /// <summary>
    /// Designer-tunable configuration for SanitySystem. Values are the Epic 5 design brief's defaults —
    /// no magic numbers in SanitySystem itself.
    /// </summary>
    [CreateAssetMenu(menuName = "TheLastSignal/Configs/Sanity Config", fileName = "SanityConfigSO")]
    public class SanityConfigSO : ScriptableObject
    {
        [Header("Range")]
        [SerializeField] private float maxSanity = 100f;
        [SerializeField] private float startingSanity = 100f;
        [SerializeField] private float tickIntervalSeconds = 0.5f;

        [Header("Drain / Recovery (per second)")]
        [SerializeField] private float darknessDrainPerSecond = 0.65f;
        [Tooltip("Multiplies darknessDrainPerSecond while the player's own flashlight is on and they " +
                 "are still in darkness (does not by itself count as 'in light').")]
        [SerializeField] private float flashlightDrainMultiplier = 0.5f;
        [Tooltip("Applies while in any lit zone or another player's flashlight cone.")]
        [SerializeField] private float lightRecoveryPerSecond = 1.0f;
        [SerializeField] private float teammateRecoveryPerSecond = 0.5f;
        [SerializeField] private float teammateRadius = 4f;
        [SerializeField] private float engineerAuraBonusPerSecond = 0.75f;

        [Header("Thresholds (crossing either direction raises an event)")]
        [SerializeField] private float uneasyThreshold = 70f;
        [SerializeField] private float distressedThreshold = 40f;
        [SerializeField] private float breakingThreshold = 15f;

        [Header("Gameplay Debuffs (F-09 — applied below low-Sanity thresholds)")]
        [Tooltip("Movement speed multiplier while Distressed (Sanity <= distressedThreshold).")]
        [SerializeField, Range(0.4f, 1f)] private float distressedMoveSpeedMultiplier = 0.88f;
        [Tooltip("Movement speed multiplier while Breaking (Sanity <= breakingThreshold).")]
        [SerializeField, Range(0.4f, 1f)] private float breakingMoveSpeedMultiplier = 0.76f;
        [Tooltip("Repair / revive speed multiplier while Distressed.")]
        [SerializeField, Range(0.4f, 1f)] private float distressedActionSpeedMultiplier = 0.80f;
        [Tooltip("Repair / revive speed multiplier while Breaking.")]
        [SerializeField, Range(0.4f, 1f)] private float breakingActionSpeedMultiplier = 0.65f;

        [Header("Sanity 2.0: Terror, Drone & Morale")]
        [Tooltip("Additional Sanity/s recovered when illuminated by the Drone's spotlight cone.")]
        [SerializeField] private float droneSpotlightBonusPerSecond = 0.60f;
        [Tooltip("Radius (m) around The Shade that triggers proximity terror Sanity drain.")]
        [SerializeField] private float shadeTerrorRadius = 8.0f;
        [Tooltip("Multiplies darkness Sanity drain while The Shade is within shadeTerrorRadius.")]
        [SerializeField] private float shadeProximityDrainMultiplier = 2.0f;
        [Tooltip("Direct Sanity/s terror pressure subtracted even in light while The Shade is within shadeTerrorRadius.")]
        [SerializeField] private float shadeProximityTerrorDrainPerSecond = 0.85f;
        [Tooltip("Immediate Sanity lost when struck by The Shade.")]
        [SerializeField] private float hitSanityLoss = 10f;
        [Tooltip("Immediate Sanity lost by nearby survivors witnessing a teammate get downed.")]
        [SerializeField] private float teammateDownedSanityLoss = 8f;
        [SerializeField] private float teammateDownedWitnessRadius = 14f;
        [Tooltip("Immediate Sanity restored to all living survivors when any station repair finishes.")]
        [SerializeField] private float stationCompleteTeamSanityBonus = 15f;
        [Tooltip("Extra Sanity restored to the survivor who finished the station repair.")]
        [SerializeField] private float stationCompleteRepairerExtraBonus = 5f;
        [Tooltip("Immediate Sanity restored to both victim and rescuer upon completing a revive.")]
        [SerializeField] private float reviveSanityBonus = 10f;
        [Tooltip("Seconds between panicked breathing noise pings emitted while Breaking.")]
        [SerializeField] private float breakingPanicNoiseInterval = 6.0f;
        [SerializeField] private float breakingPanicNoiseRadius = 8.5f;
        [Tooltip("Range (m) within which The Shade senses a Breaking survivor's panicked heartbeat.")]
        [SerializeField] private float shadePanicSenseRadius = 12.0f;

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
        public float DroneSpotlightBonusPerSecond => droneSpotlightBonusPerSecond;
        public float ShadeTerrorRadius => shadeTerrorRadius;
        public float ShadeProximityDrainMultiplier => shadeProximityDrainMultiplier;
        public float ShadeProximityTerrorDrainPerSecond => shadeProximityTerrorDrainPerSecond;
        public float HitSanityLoss => hitSanityLoss;
        public float TeammateDownedSanityLoss => teammateDownedSanityLoss;
        public float TeammateDownedWitnessRadius => teammateDownedWitnessRadius;
        public float StationCompleteTeamSanityBonus => stationCompleteTeamSanityBonus;
        public float StationCompleteRepairerExtraBonus => stationCompleteRepairerExtraBonus;
        public float ReviveSanityBonus => reviveSanityBonus;
        public float BreakingPanicNoiseInterval => breakingPanicNoiseInterval;
        public float BreakingPanicNoiseRadius => breakingPanicNoiseRadius;
        public float ShadePanicSenseRadius => shadePanicSenseRadius;

        public void ApplyBalanceOverrides(TheLastSignal.Core.Backend.MatchBalanceConfig cfg)
        {
            if (cfg == null) return;
            maxSanity = cfg.maxSanity;
            startingSanity = cfg.maxSanity;
            darknessDrainPerSecond = cfg.sanityDarknessDrainPerSec;
            flashlightDrainMultiplier = cfg.sanityFlashlightDrainMultiplier;
            lightRecoveryPerSecond = cfg.sanityLightRecoveryPerSec;
            teammateRadius = cfg.sanityTeammateRadius;
            teammateRecoveryPerSecond = cfg.sanityTeammateRecoveryPerSec;
            engineerAuraBonusPerSecond = cfg.engineerSanityAuraBonusPerSec;
            uneasyThreshold = cfg.sanityUneasyThreshold;
            distressedThreshold = cfg.sanityDistressedThreshold;
            breakingThreshold = cfg.sanityBreakingThreshold;
            distressedMoveSpeedMultiplier = cfg.sanityDistressedMoveMultiplier;
            breakingMoveSpeedMultiplier = cfg.sanityBreakingMoveMultiplier;
            distressedActionSpeedMultiplier = cfg.sanityDistressedActionMultiplier;
            breakingActionSpeedMultiplier = cfg.sanityBreakingActionMultiplier;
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

        /// <summary>Classifies a sanity value into its named band. Values are checked in descending
        /// order so exactly-on-a-threshold lands in the lower (more severe-leaning) band consistently.</summary>
        public SanityLevel LevelFor(float sanityValue)
        {
            if (sanityValue <= breakingThreshold)
            {
                return SanityLevel.Breaking;
            }

            if (sanityValue <= distressedThreshold)
            {
                return SanityLevel.Distressed;
            }

            if (sanityValue <= uneasyThreshold)
            {
                return SanityLevel.Uneasy;
            }

            return SanityLevel.Normal;
        }
    }
}
