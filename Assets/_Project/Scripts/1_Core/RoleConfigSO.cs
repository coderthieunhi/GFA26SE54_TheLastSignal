using System;
using UnityEngine;
using TheLastSignal.Core.Backend;

namespace TheLastSignal.Core
{
    [Serializable]
    public class RoleData
    {
        public SurvivorRole role;
        public string displayName;
        public float staminaCapacity = 100f;
        public float repairSpeedMultiplier = 1f;

        [Header("Drone Operator ability")]
        public float droneBatteryCapacity = 138f;
        public float droneBatteryDrainRate = 4.0f;
        public float droneBatteryRechargeRate = 0.8333f;
        public float droneMoveSpeed = 2.4f;
        public float droneSpotlightRange = 8.0f;
        public float droneSpotlightAngle = 45f;
        public float droneRadarRadius = 12f;
        public float droneRadarPingInterval = 1.5f;

        [Header("Logistics stun ability")]
        public float stunDuration = 3f;
        public float stunCooldown = 15f;
        public float stunRange = 4f;
    }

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

        public RoleData GetData(SurvivorRole role)
        {
            return role switch
            {
                SurvivorRole.Engineer => engineer,
                SurvivorRole.Logistics => logistics,
                _ => mechanic
            };
        }

        public void ApplyRuntimeValues(GameBalanceConfig cfg)
        {
            if (cfg == null) return;

            engineer.staminaCapacity = cfg.engineerStaminaCapacity;
            engineer.repairSpeedMultiplier = cfg.engineerRepairSpeedMultiplier;

            mechanic.staminaCapacity = cfg.droneOperatorStaminaCapacity;
            mechanic.droneBatteryCapacity = cfg.droneMaxBattery;
            mechanic.droneBatteryDrainRate = cfg.droneBatteryDrainPerSec;
            mechanic.droneBatteryRechargeRate = cfg.droneBatteryRechargePerSec;
            mechanic.droneMoveSpeed = cfg.droneFlightSpeed;
            mechanic.droneSpotlightRange = cfg.droneSpotlightRange;
            mechanic.droneSpotlightAngle = cfg.droneSpotlightAngle;
            mechanic.droneRadarRadius = cfg.droneRadarRadius;
            mechanic.droneRadarPingInterval = cfg.droneRadarPingIntervalSec;

            logistics.staminaCapacity = cfg.logisticsStaminaCapacity;
            logistics.stunDuration = cfg.logisticsStunDurationSec;
            logistics.stunCooldown = cfg.logisticsStunCooldownSec;
            logistics.stunRange = cfg.logisticsStunRange;
        }
    }
}
