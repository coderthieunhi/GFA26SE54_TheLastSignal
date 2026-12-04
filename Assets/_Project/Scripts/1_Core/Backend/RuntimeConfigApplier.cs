using UnityEngine;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI.Tasks;

namespace TheLastSignal.Core.Backend
{
    /// <summary>
    /// Applies a dynamic <see cref="GameBalanceConfig"/> snapshot fetched from Backend (or replicated
    /// from Dedicated Server) onto GameManager, runtime-cloned ScriptableObjects, and scene entities.
    /// Never mutates Editor .asset files on disk.
    /// </summary>
    public static class RuntimeConfigApplier
    {
        public static void ApplyToAll(GameBalanceConfig cfg)
        {
            if (cfg == null)
            {
                return;
            }

            GameBalanceConfig.SetActive(cfg);

            if (GameManager.Instance != null)
            {
                GameManager.Instance.ApplyRuntimeBalanceConfig(cfg);
            }

            PlayerController[] players = Object.FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < players.Length; i++)
            {
                ApplyToPlayer(players[i], cfg);
            }

            DroneController[] drones = Object.FindObjectsByType<DroneController>(FindObjectsInactive.Include);
            for (int i = 0; i < drones.Length; i++)
            {
                drones[i]?.ApplyRuntimeConfig(cfg);
            }

            ShadeAIController[] aiShades = Object.FindObjectsByType<ShadeAIController>(FindObjectsInactive.Include);
            for (int i = 0; i < aiShades.Length; i++)
            {
                aiShades[i]?.ApplyRuntimeConfig(cfg);
            }

            ContestedPowerSubstation[] substations = Object.FindObjectsByType<ContestedPowerSubstation>(FindObjectsInactive.Include);
            for (int i = 0; i < substations.Length; i++)
            {
                substations[i]?.ApplyRuntimeConfig(cfg);
            }

            NodeBJunctionTerminal[] nodeBs = Object.FindObjectsByType<NodeBJunctionTerminal>(FindObjectsInactive.Include);
            for (int i = 0; i < nodeBs.Length; i++)
            {
                nodeBs[i]?.ApplyRuntimeConfig(cfg);
            }

            NodeBLockerContainer[] lockers = Object.FindObjectsByType<NodeBLockerContainer>(FindObjectsInactive.Include);
            for (int i = 0; i < lockers.Length; i++)
            {
                lockers[i]?.ApplyRuntimeConfig(cfg);
            }

            SafeLightJunction[] safeJunctions = Object.FindObjectsByType<SafeLightJunction>(FindObjectsInactive.Include);
            for (int i = 0; i < safeJunctions.Length; i++)
            {
                safeJunctions[i]?.ApplyRuntimeConfig(cfg);
            }

            ValveTaskUI[] valveTasks = Object.FindObjectsByType<ValveTaskUI>(FindObjectsInactive.Include);
            for (int i = 0; i < valveTasks.Length; i++)
            {
                valveTasks[i]?.ApplyRuntimeConfig(cfg);
            }
        }

        public static void ApplyToPlayer(PlayerController player, GameBalanceConfig cfg)
        {
            if (player == null || cfg == null)
            {
                return;
            }

            player.ApplyRuntimeConfig(cfg);

            if (player.TryGetComponent(out PlayerRole role))
            {
                role.ApplyRuntimeRoleConfig(cfg);
            }

            if (player.TryGetComponent(out PlayerHealth health))
            {
                health.ApplyRuntimeConfig(cfg);
            }

            if (player.TryGetComponent(out PlayerStamina stamina))
            {
                stamina.ApplyCapacityForCurrentRole();
            }

            if (player.TryGetComponent(out PlayerFlashlight flashlight))
            {
                flashlight.ApplyRuntimeConfig(cfg);
            }

            if (player.TryGetComponent(out ShadeCombatController shadeCombat))
            {
                shadeCombat.ApplyRuntimeConfig(cfg);
            }
        }
    }
}
