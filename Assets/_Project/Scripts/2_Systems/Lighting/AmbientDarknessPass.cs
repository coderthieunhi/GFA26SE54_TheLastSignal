using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Systems.Lighting
{
    /// <summary>
    /// Tunes static facility ambient lights downward at runtime so corridors fall into deep,
    /// tense horror darkness while preserving key player tools (Flashlight, Recon Drone, SafeLightJunction,
    /// ContestedPowerSubstation, Station markers, and Shade eyes).
    /// Idempotent per scene load without altering authored scene asset files directly.
    /// </summary>
    public static class AmbientDarknessPass
    {
        private const float GlobalLightMaxIntensity = 0.015f;
        private const float StaticFacilityLightMultiplier = 0.30f;

        private static readonly HashSet<Light2D> dimmedLights = new HashSet<Light2D>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState()
        {
            dimmedLights.Clear();
            SceneManager.sceneLoaded -= HandleSceneLoaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitAfterFirstScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            SceneManager.sceneLoaded -= HandleSceneLoaded;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            ApplyToCurrentScene();
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            dimmedLights.Clear();
            ApplyToCurrentScene();
        }

        public static void ApplyToCurrentScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            Light2D[] lights = Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            for (int i = 0; i < lights.Length; i++)
            {
                Light2D light = lights[i];
                if (light == null || !dimmedLights.Add(light)) continue;

                if (light.lightType == Light2D.LightType.Global)
                {
                    light.intensity = Mathf.Min(light.intensity, GlobalLightMaxIntensity);
                    continue;
                }

                if (ShouldPreserveIntensity(light))
                {
                    continue;
                }

                light.intensity *= StaticFacilityLightMultiplier;
            }
        }

        private static bool ShouldPreserveIntensity(Light2D light)
        {
            if (light.GetComponentInParent<PlayerController>(true) != null) return true;
            if (light.GetComponentInParent<PlayerFlashlightView>(true) != null) return true;
            if (light.GetComponentInParent<DroneController>(true) != null) return true;
            if (light.GetComponentInParent<SafeLightJunction>(true) != null) return true;
            if (light.GetComponentInParent<ContestedPowerSubstation>(true) != null) return true;
            if (light.GetComponentInParent<NodeBJunctionTerminal>(true) != null) return true;
            if (light.GetComponentInParent<RepairStationLightZone>(true) != null) return true;
            if (light.GetComponentInParent<ShadeVisualView>(true) != null) return true;
            if (light.GetComponentInParent<TaskLocation>(true) != null) return true;

            string n = light.name;
            if (n.StartsWith("Light_NodeA") || n.StartsWith("Light_NodeB") ||
                n.StartsWith("Light_Corridor_") || n.StartsWith("Light_Door_") || n.StartsWith("Light_Sign_"))
            {
                return true;
            }
            return false;
        }
    }
}
