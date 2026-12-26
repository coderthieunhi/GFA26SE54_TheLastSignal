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
using TheLastSignal.Entities.Stations;
using TheLastSignal.Juice;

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
        private const float GlobalLightMaxIntensity = 0.085f;
        private const float StaticFacilityLightMultiplier = 0.62f;
        private static readonly Color GlobalAmbientCoolTint = new Color(0.76f, 0.85f, 0.96f, 1f);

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

            bool addedDynamicFx = false;
            Light2D[] lights = Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            for (int i = 0; i < lights.Length; i++)
            {
                Light2D light = lights[i];
                if (light == null || !dimmedLights.Add(light)) continue;

                if (light.lightType == Light2D.LightType.Global)
                {
                    light.intensity = Mathf.Min(light.intensity, GlobalLightMaxIntensity);
                    light.color = GlobalAmbientCoolTint;
                    continue;
                }

                // Ensure no scene/facility light bleeds onto OverheadUI icons or floating labels
                RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);

                if (IsBedroomOrAirlockLight(light))
                {
                    if (EnableBedroomAndAirlockLightingFX(light))
                    {
                        addedDynamicFx = true;
                    }
                    continue;
                }

                if (ShouldPreserveIntensity(light))
                {
                    ApplyPreservedVolumetricHighlights(light);
                    continue;
                }

                if (ApplySectorVisualTuning(light, ref addedDynamicFx))
                {
                    continue;
                }

                light.intensity *= StaticFacilityLightMultiplier;
            }

            if (addedDynamicFx)
            {
                SceneLight2DCuller.RefreshIfActive();
            }
        }

        private static bool ShouldPreserveIntensity(Light2D light)
        {
            if (light.GetComponentInParent<PlayerController>(true) != null) return true;
            if (light.GetComponentInParent<PlayerFlashlightView>(true) != null) return true;
            if (light.GetComponentInParent<DroneController>(true) != null) return true;
            if (light.GetComponentInParent<DroneStation>(true) != null) return true;
            if (light.GetComponentInParent<DroneDockStation>(true) != null) return true;
            if (light.GetComponentInParent<DoorIndicatorLight>(true) != null) return true;
            if (light.GetComponentInParent<SafeLightJunction>(true) != null) return true;
            if (light.GetComponentInParent<ContestedPowerSubstation>(true) != null) return true;
            if (light.GetComponentInParent<NodeBJunctionTerminal>(true) != null) return true;
            if (light.GetComponentInParent<RepairStationLightZone>(true) != null) return true;
            if (light.GetComponentInParent<ShadeVisualView>(true) != null) return true;
            if (light.GetComponentInParent<TaskLocation>(true) != null) return true;

            if (IsBedroomOrAirlockLight(light)) return true;

            string n = light.name;
            if (n == "Light_NodeB_Junction_KeySpot" ||
                n == "Light_NodeB_Junction_CoreLED" ||
                n == "Light_NodeB_Junction_ConsoleFill" ||
                n == "Light_NodeB_Ambient_Core" ||
                n == "Light_NodeB_Junction_AmbientBounce")
            {
                return false;
            }
            if (n.StartsWith("Light_NodeA") || n.StartsWith("Light_NodeB") ||
                n.StartsWith("Light_Corridor_") || n.StartsWith("Light_Door_") || n.StartsWith("Light_Sign_"))
            {
                return true;
            }
            return false;
        }

        private static bool IsBedroomOrAirlockLight(Light2D light)
        {
            if (light == null) return false;

            if (IsUnderParentNamed(light.transform, "Bedroom_Props") ||
                IsUnderParentNamed(light.transform, "Airlock_Decorations"))
            {
                return true;
            }

            string n = light.name;
            return n.StartsWith("Light_Bedroom") ||
                   n.StartsWith("Light_Airlock") ||
                   n.StartsWith("Light_Pod_") ||
                   n.StartsWith("Light_Neon_") ||
                   n.StartsWith("Light_Lounge_") ||
                   n.StartsWith("Light_Malfunction_Alarm") ||
                   n.StartsWith("Light_Observation_Wall") ||
                   n.StartsWith("Light_Climate_Station") ||
                   n.StartsWith("Light_Console_Radar");
        }

        private static bool IsUnderParentNamed(Transform target, string parentName)
        {
            Transform cur = target;
            while (cur != null)
            {
                if (cur.name == parentName) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static bool EnableBedroomAndAirlockLightingFX(Light2D light)
        {
            if (light.gameObject.activeInHierarchy)
            {
                light.enabled = true;
            }

            switch (light.name)
            {
                case "Light_Bedroom_Ambient_Fill":
                case "Light_Bedroom_Corridor_Exit":
                    light.intensity = Mathf.Max(light.intensity, 0.85f);
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.045f;
                    return false;
                case "Light_Airlock_Ambient":
                    light.intensity = Mathf.Clamp(light.intensity, 0.65f, 0.70f);
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.045f;
                    return false;
                case "Light_Console_Radar":
                    light.intensity = Mathf.Min(light.intensity, 0.78f);
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.045f;
                    return false;
                case "Light_Malfunction_Alarm":
                    return EnsurePulse(light, 0.45f, 1.60f, 4.2f, 0.0f);
                case "Light_Pod_02_Ready":
                    return EnsurePulse(light, 0.75f, 1.10f, 1.5f, 0.0f);
                case "Light_Pod_03_Occupied":
                    return EnsurePulse(light, 0.75f, 1.10f, 1.5f, 2.1f);
                case "Light_Pod_04_Standby":
                    return EnsurePulse(light, 0.68f, 1.02f, 1.2f, 4.2f);
                case "Light_Lounge_Warm":
                    return EnsurePulse(light, 0.90f, 1.12f, 0.9f, 0.5f);
                case "Light_Observation_Wall":
                    return EnsurePulse(light, 0.60f, 0.90f, 1.1f, 1.2f);
                case "Light_Climate_Station":
                    return EnsurePulse(light, 0.40f, 0.70f, 2.4f, 3.1f);
                case "Light_Neon_North_Left":
                    return EnsurePulse(light, 0.78f, 1.15f, 1.8f, 0.0f);
                case "Light_Neon_North_Right":
                    return EnsurePulse(light, 0.78f, 1.15f, 1.8f, 1.57f);
                case "Light_Neon_South_Left":
                    return EnsurePulse(light, 0.78f, 1.15f, 1.8f, 3.14f);
                case "Light_Neon_South_Right":
                    return EnsurePulse(light, 0.78f, 1.15f, 1.8f, 4.71f);
                default:
                    return false;
            }
        }

        private static bool EnsurePulse(Light2D light, float minI, float maxI, float speed, float phase)
        {
            bool added = false;
            if (!light.TryGetComponent(out PulsingLight2D pulse))
            {
                pulse = light.gameObject.AddComponent<PulsingLight2D>();
                added = true;
            }
            pulse.minIntensity = minI;
            pulse.maxIntensity = maxI;
            pulse.pulseSpeed = speed;
            pulse.phaseOffset = phase;
            light.intensity = maxI;
            return added;
        }

        private static void ApplyPreservedVolumetricHighlights(Light2D light)
        {
            string n = light.name;
            if (n == "Light_NodeB_Datapad_LED" || n == "Light_NodeB_East_Cylinder_Bulkhead" || n == "Light_NodeB_RedNeonStrip_00")
            {
                light.volumetricEnabled = true;
                light.volumeIntensity = 0.04f;
            }
            else if (n == "Light_Corridor_North" || n == "Light_Corridor_South")
            {
                light.volumetricEnabled = true;
                light.volumeIntensity = 0.035f;
            }
        }

        private static bool ApplySectorVisualTuning(Light2D light, ref bool addedDynamicFx)
        {
            string n = light.name;

            // MedBay: high contrast surgical center spotlight vs moody perimeter
            if (n.StartsWith("Light_MedBay_"))
            {
                if (n == "Light_MedBay_Surgical_Lamp" || n == "Light_MedBay_Inspection_Surg" || n == "Light_MedBay_Inspection_Oper")
                {
                    light.intensity *= 0.72f;
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.045f;
                    light.volumetricShadowsEnabled = true;
                }
                else if (n == "Light_MedBay_Room_Ambient" || n == "Light_MedBay_Ceiling_West")
                {
                    light.intensity *= 0.40f;
                }
                else
                {
                    light.intensity *= 0.68f;
                }
                return true;
            }

            // Xeno-Bio Archive / Lab: preserve Cryo-Bio-Xeno accent contrast
            if (n.StartsWith("Light_Lab_"))
            {
                light.intensity *= 0.85f;
                if (n == "Light_Lab_Ambient_CeilingWash" || n == "Light_Lab_Workbench_Breach_Alert")
                {
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.04f;
                }
                return true;
            }

            // Cargo Hold: lift crushed bays slightly so DIV-4 & hazard tracks read cleanly
            if (n.StartsWith("Light_CargoHold_") || n.StartsWith("Light_MessCargo_") || IsUnderParentNamed(light.transform, "CargoHold_Decorations"))
            {
                light.intensity *= 0.76f;
                if (n == "Light_CargoHold_Bay_North")
                {
                    light.intensity = Mathf.Max(light.intensity, 0.40f);
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.045f;
                }
                else if (n == "Light_CargoHold_Bay_South")
                {
                    light.intensity = Mathf.Max(light.intensity, 0.36f);
                }
                return true;
            }

            // Mess Hall: warm amber readability without corridor doorway dominating interior
            if (n.StartsWith("Light_MH_"))
            {
                if (n == "Light_MH_Door_CorridorEnd")
                {
                    light.intensity *= 0.32f;
                    return true;
                }
                light.intensity *= 0.68f;
                if (n == "Light_MH_Dining_Fill")
                {
                    light.intensity = Mathf.Max(light.intensity, 0.36f);
                }
                else if (n == "Light_MH_Ceiling_West" || n == "Light_MH_West_Amber")
                {
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.04f;
                }
                return true;
            }

            // VentShaft: crisp shafts for dropped flashlight & fan spot
            if (n.StartsWith("Light_VS_") || n == "VP_Light_Flashlight_Beam" || n == "VP_Light_Fan_Spot" || n == "VP_Light_Fan_Blade_Projector")
            {
                light.intensity *= 0.60f;
                if (n == "VP_Light_Flashlight_Beam" || n == "VP_Light_Fan_Spot")
                {
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.055f;
                }
                return true;
            }

            // Node B center junction: tame stacked lights from ~4.02 down to balanced moody focal (~2.15)
            if (n == "Light_NodeB_Junction_KeySpot" || n == "Light_NodeB_Junction_CoreLED")
            {
                light.intensity *= 0.68f;
                return true;
            }
            if (n == "Light_NodeB_Junction_ConsoleFill")
            {
                light.intensity *= 0.60f;
                return true;
            }
            if (n == "Light_NodeB_Ambient_Core")
            {
                light.intensity *= 0.58f;
                return true;
            }
            if (n == "Light_NodeB_Junction_AmbientBounce")
            {
                light.intensity *= 0.55f;
                return true;
            }

            // Reactor Core & Power Relay: Cherenkov volumetric breathing glow (balanced center hotspot)
            if (n.StartsWith("Light_ReactorCore_") || n.StartsWith("Light_PowerRelay_"))
            {
                if (n == "Light_ReactorCore_Ambient")
                {
                    light.intensity *= 0.58f;
                    return true;
                }
                if (n == "Light_ReactorCore_Cerenkov_Spot")
                {
                    light.intensity *= 0.72f;
                    return true;
                }
                light.intensity *= 0.78f;
                if (n == "Light_ReactorCore_Abyss_Cherenkov")
                {
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.06f;
                    float baseI = Mathf.Max(0.45f, light.intensity);
                    if (EnsurePulse(light, baseI * 0.80f, baseI * 1.15f, 1.6f, 0.0f))
                    {
                        addedDynamicFx = true;
                    }
                }
                return true;
            }

            // Console Alpha
            if (n.StartsWith("Light_ConsoleAlpha_"))
            {
                light.intensity *= 0.60f;
                if (n == "Light_ConsoleAlpha_CRT_Glow")
                {
                    light.volumetricEnabled = true;
                    light.volumeIntensity = 0.04f;
                }
                return true;
            }

            // Crew Quarters
            if (n == "Light_CommunalTable" || n == "12_Prop_WallLight")
            {
                light.intensity *= 0.60f;
                return true;
            }

            return false;
        }
    }
}
