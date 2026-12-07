using System;
using UnityEngine;

namespace TheLastSignal.Core
{
    /// <summary>Per-role tunables. Fields beyond staminaCapacity/repairSpeedMultiplier are only
    /// meaningful for the role that actually uses them (currently Logistics' stun) — kept on every
    /// entry rather than role-specific subclasses so a future role's ability can reuse them without a
    /// data-shape change, per the design brief's "keep the config fields ready" note.</summary>
    [Serializable]
    public class RoleData
    {
        public SurvivorRole role;
        public string displayName;
        [Tooltip("Replicated to every Survivor's PlayerStamina at role assignment.")]
        public float staminaCapacity = 100f;
        [Tooltip("Multiplies StationRepair's progress-per-interact for whoever is repairing.")]
        public float repairSpeedMultiplier = 1f;

        [Header("Drone Operator ability (FR-SUR-06, BR-17)")]
        public float droneBatteryCapacity = 138f;
        public float droneBatteryDrainRate = 4.0f;
        public float droneBatteryRechargeRate = 0.8333f; // 115 units in ~138s (~0.8333/s)
        public float droneMoveSpeed = 2.4f;
        public float droneSpotlightRange = 8.0f;
        public float droneSpotlightAngle = 45f;
        public float droneRadarRadius = 12f;
        public float droneRadarPingInterval = 1.5f;

        [Header("Logistics stun ability (unused by other roles)")]
        public float stunDuration = 3f;
        public float stunCooldown = 15f;
        public float stunRange = 4f;
    }

    /// <summary>
    /// Designer-tunable per-role data: name, stamina capacity, repair speed multiplier, and ability
    /// parameters. Consumed by PlayerRole/PlayerStamina/LogisticsStunAbility/StationRepair — no magic
    /// numbers in those classes.
    /// </summary>
    [CreateAssetMenu(menuName = "TheLastSignal/Configs/Role Config", fileName = "RoleConfigSO")]
    public class RoleConfigSO : ScriptableObject
    {
        [SerializeField] private RoleData engineer = new RoleData
        {
            role = SurvivorRole.Engineer,
            displayName = "Engineer",
            staminaCapacity = 140f,
            repairSpeedMultiplier = 1.4f
        };

        [SerializeField] private RoleData mechanic = new RoleData
        {
            role = SurvivorRole.DroneOperator,
            displayName = "Drone Operator",
            staminaCapacity = 100f,
            repairSpeedMultiplier = 1f,
            droneBatteryCapacity = 138f,
            droneBatteryDrainRate = 4.0f,
            droneBatteryRechargeRate = 0.8333f,
            droneMoveSpeed = 2.4f,
            droneSpotlightRange = 8.0f,
            droneSpotlightAngle = 45f,
            droneRadarRadius = 12f,
            droneRadarPingInterval = 1.5f
        };

        [SerializeField] private RoleData logistics = new RoleData
        {
            role = SurvivorRole.Logistics,
            displayName = "Logistics",
            staminaCapacity = 100f,
            repairSpeedMultiplier = 1f,
            stunDuration = 3f,
            stunCooldown = 15f,
            stunRange = 4f
        };

        [NonSerialized] private string cachedEffectiveVersion;
        [NonSerialized] private RoleData cachedEffectiveEngineer;
        [NonSerialized] private RoleData cachedEffectiveDrone;
        [NonSerialized] private RoleData cachedEffectiveLogistics;

        public RoleData GetData(SurvivorRole role)
        {
            return role switch
            {
                SurvivorRole.Engineer => engineer,
                SurvivorRole.Logistics => logistics,
                _ => mechanic
            };
        }

        /// <summary>
        /// Returns effective per-role tunables merged with <see cref="Backend.GameBalanceRuntime.Active"/>
        /// without mutating the underlying ScriptableObject asset on disk.
        /// </summary>
        public RoleData GetEffectiveData(SurvivorRole role)
        {
            Backend.MatchBalanceConfig cfg = Backend.GameBalanceRuntime.Active;
            if (cfg == null)
            {
                return GetData(role);
            }

            string ver = cfg.versionCode ?? string.Empty;
            if (!string.Equals(cachedEffectiveVersion, ver, StringComparison.Ordinal) ||
                cachedEffectiveEngineer == null || cachedEffectiveDrone == null || cachedEffectiveLogistics == null)
            {
                cachedEffectiveVersion = ver;
                cachedEffectiveEngineer = CloneRoleData(engineer);
                cachedEffectiveEngineer.staminaCapacity = cfg.engineerStaminaCapacity;
                cachedEffectiveEngineer.repairSpeedMultiplier = cfg.engineerRepairSpeedMultiplier;

                cachedEffectiveDrone = CloneRoleData(mechanic);
                cachedEffectiveDrone.staminaCapacity = cfg.droneOperatorStaminaCapacity;
                cachedEffectiveDrone.droneMoveSpeed = cfg.droneFlightSpeed;
                cachedEffectiveDrone.droneBatteryCapacity = cfg.droneMaxBattery;
                cachedEffectiveDrone.droneBatteryDrainRate = cfg.droneBatteryDrainPerSec;
                cachedEffectiveDrone.droneBatteryRechargeRate = cfg.droneBatteryRechargePerSec;
                cachedEffectiveDrone.droneSpotlightRange = cfg.droneSpotlightRange;
                cachedEffectiveDrone.droneSpotlightAngle = cfg.droneSpotlightAngle;
                cachedEffectiveDrone.droneRadarRadius = cfg.droneRadarRadius;
                cachedEffectiveDrone.droneRadarPingInterval = cfg.droneRadarPingIntervalSec;

                cachedEffectiveLogistics = CloneRoleData(logistics);
                cachedEffectiveLogistics.staminaCapacity = cfg.logisticsStaminaCapacity;
                cachedEffectiveLogistics.stunDuration = cfg.logisticsStunDurationSec;
                cachedEffectiveLogistics.stunCooldown = cfg.logisticsStunCooldownSec;
                cachedEffectiveLogistics.stunRange = cfg.logisticsStunRange;
            }

            return role switch
            {
                SurvivorRole.Engineer => cachedEffectiveEngineer,
                SurvivorRole.Logistics => cachedEffectiveLogistics,
                _ => cachedEffectiveDrone
            };
        }

        private static RoleData CloneRoleData(RoleData src)
        {
            if (src == null) return new RoleData();
            return new RoleData
            {
                role = src.role,
                displayName = src.displayName,
                staminaCapacity = src.staminaCapacity,
                repairSpeedMultiplier = src.repairSpeedMultiplier,
                droneBatteryCapacity = src.droneBatteryCapacity,
                droneBatteryDrainRate = src.droneBatteryDrainRate,
                droneBatteryRechargeRate = src.droneBatteryRechargeRate,
                droneMoveSpeed = src.droneMoveSpeed,
                droneSpotlightRange = src.droneSpotlightRange,
                droneSpotlightAngle = src.droneSpotlightAngle,
                droneRadarRadius = src.droneRadarRadius,
                droneRadarPingInterval = src.droneRadarPingInterval,
                stunDuration = src.stunDuration,
                stunCooldown = src.stunCooldown,
                stunRange = src.stunRange
            };
        }

        public string GetLocalizedDisplayName(SurvivorRole role)
        {
            return GameLocalization.LocalizeRole(role);
        }
    }
}
