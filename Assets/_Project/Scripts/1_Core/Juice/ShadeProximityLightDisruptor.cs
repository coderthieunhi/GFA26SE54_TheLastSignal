using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Environment.VisualPass;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Juice
{
    /// <summary>
    /// View-layer EMP environmental disruption around The Shade.
    /// As The Shade stalks near station lighting fixtures (within 7.8m), nearby lights
    /// violently flicker, shift slightly cold/sickly, and drop into brief blackout dips —
    /// letting Survivors read danger in the world itself before seeing The Shade.
    /// Zero execution on DedicatedServer / GraphicsDeviceType.Null.
    /// </summary>
    public sealed class ShadeProximityLightDisruptor : MonoBehaviour
    {
        private struct FixtureEntry
        {
            public Light2D Light;
            public Vector2 Position;
            public bool IsFlickerControlled;
            public bool Disrupted;
            public float SavedIntensity;
            public Color SavedColor;
            public float Seed;
            public float NextDipTime;
            public float DipEndTime;
        }

        private const float DisruptRadius = 7.8f;
        private const float BlackoutRadius = 3.8f;
        private const float RescanInterval = 3.0f;

        private readonly List<FixtureEntry> fixtures = new List<FixtureEntry>(160);
        private readonly HashSet<Light2D> brownoutLights = new HashSet<Light2D>();
        private readonly List<Vector2> shadePositions = new List<Vector2>(4);
        private float nextRescanTime;

        private static bool IsDedicatedHeadless =>
            GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;

        private void Awake()
        {
            if (IsDedicatedHeadless)
            {
                enabled = false;
                return;
            }
            RebuildFixtures();
        }

        private void OnDisable()
        {
            RestoreAllFixtures();
        }

        private void OnDestroy()
        {
            RestoreAllFixtures();
        }

        public void RebuildFixtures()
        {
            if (IsDedicatedHeadless) return;

            RestoreAllFixtures();
            fixtures.Clear();
            brownoutLights.Clear();
            nextRescanTime = Time.unscaledTime + RescanInterval;

            RefreshBrownoutLightSet();

            Light2D[] allLights = FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            for (int i = 0; i < allLights.Length; i++)
            {
                Light2D l = allLights[i];
                if (l == null || l.lightType == Light2D.LightType.Global) continue;
                if (ShouldExclude(l)) continue;

                bool isFlickerControlled = IsScriptDrivenIntensityLight(l);

                fixtures.Add(new FixtureEntry
                {
                    Light = l,
                    Position = l.transform.position,
                    IsFlickerControlled = isFlickerControlled,
                    Disrupted = false,
                    SavedIntensity = l.intensity,
                    SavedColor = l.color,
                    Seed = UnityEngine.Random.Range(0f, 100f),
                    NextDipTime = 0f,
                    DipEndTime = -1f
                });
            }
        }

        private void RefreshBrownoutLightSet()
        {
            brownoutLights.Clear();
            FacilityPowerBrownout[] brownouts = FindObjectsByType<FacilityPowerBrownout>(FindObjectsInactive.Include);
            for (int i = 0; i < brownouts.Length; i++)
            {
                if (brownouts[i] == null || brownouts[i].bayLights == null) continue;
                for (int j = 0; j < brownouts[i].bayLights.Count; j++)
                {
                    if (brownouts[i].bayLights[j] != null)
                    {
                        brownoutLights.Add(brownouts[i].bayLights[j]);
                    }
                }
            }
        }

        private bool IsScriptDrivenIntensityLight(Light2D l)
        {
            return l.GetComponent<FlickeringLight>() != null ||
                   l.GetComponent<VP_FlickerLight>() != null ||
                   l.GetComponent<PulsingLight2D>() != null ||
                   l.GetComponent<VP3_DoorLightPulse>() != null ||
                   brownoutLights.Contains(l) ||
                   l.gameObject.name.IndexOf("CRT_Glow", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool ShouldExclude(Light2D l)
        {
            string n = l.gameObject.name;
            if (n.StartsWith("EmergencyStrobeLight2D_", StringComparison.Ordinal) ||
                n.StartsWith("HorrorStrobe_", StringComparison.Ordinal))
            {
                return true;
            }

            return l.GetComponentInParent<PlayerController>(true) != null ||
                   l.GetComponentInParent<ShadeVisualView>(true) != null ||
                   l.GetComponentInParent<DroneController>(true) != null ||
                   l.GetComponentInParent<SafeLightJunction>(true) != null;
        }

        private void LateUpdate()
        {
            if (IsDedicatedHeadless || !Application.isPlaying) return;

            float now = Time.unscaledTime;
            if (now >= nextRescanTime)
            {
                nextRescanTime = now + RescanInterval;
                DiscoverMissingFixtures();
            }

            CollectShadePositions();

            bool anyShade = shadePositions.Count > 0;
            float disruptSqr = DisruptRadius * DisruptRadius;

            for (int i = 0; i < fixtures.Count; i++)
            {
                FixtureEntry entry = fixtures[i];
                if (entry.Light == null) continue;

                float nearestDistSqr = float.MaxValue;
                if (anyShade)
                {
                    for (int s = 0; s < shadePositions.Count; s++)
                    {
                        float dSqr = (entry.Position - shadePositions[s]).sqrMagnitude;
                        if (dSqr < nearestDistSqr) nearestDistSqr = dSqr;
                    }
                }

                bool shouldDisrupt = anyShade && nearestDistSqr <= disruptSqr && entry.Light.enabled &&
                                     SceneLight2DCuller.IsNearMainCamera(entry.Position, 8f);

                if (!shouldDisrupt)
                {
                    if (entry.Disrupted)
                    {
                        if (!entry.IsFlickerControlled)
                        {
                            entry.Light.intensity = entry.SavedIntensity;
                            entry.Light.color = entry.SavedColor;
                        }
                        entry.Disrupted = false;
                        entry.DipEndTime = -1f;
                        fixtures[i] = entry;
                    }
                    continue;
                }

                float dist = Mathf.Sqrt(nearestDistSqr);
                float proximity = Mathf.Clamp01(1f - (dist / DisruptRadius));

                if (!entry.Disrupted)
                {
                    entry.Disrupted = true;
                    entry.SavedIntensity = entry.Light.intensity;
                    entry.SavedColor = entry.Light.color;
                    entry.NextDipTime = now + UnityEngine.Random.Range(0.05f, 0.35f);
                }

                if (now >= entry.NextDipTime)
                {
                    float dipChance = Mathf.Lerp(0.30f, 0.85f, proximity);
                    if (UnityEngine.Random.value < dipChance)
                    {
                        entry.DipEndTime = now + UnityEngine.Random.Range(0.06f, 0.14f + proximity * 0.16f);
                    }
                    entry.NextDipTime = now + Mathf.Lerp(0.55f, 0.18f, proximity) + UnityEngine.Random.Range(0.02f, 0.14f);
                }

                float noise = Mathf.PerlinNoise(now * Mathf.Lerp(18f, 38f, proximity), entry.Seed);
                float mult = Mathf.Lerp(1.0f, 0.52f + noise * 0.58f, proximity);

                if (now < entry.DipEndTime)
                {
                    mult = dist <= BlackoutRadius
                        ? UnityEngine.Random.Range(0.03f, 0.18f)
                        : UnityEngine.Random.Range(0.22f, 0.45f);
                }

                if (entry.IsFlickerControlled)
                {
                    // Avoid locking or disturbing lights currently driven to near-zero by brownouts
                    if (entry.Light.intensity > 0.05f)
                    {
                        entry.Light.intensity *= mult;
                    }
                }
                else
                {
                    entry.Light.intensity = entry.SavedIntensity * mult;
                    Color sickly = new Color(
                        entry.SavedColor.r * 0.72f,
                        Mathf.Min(1f, entry.SavedColor.g * 0.96f),
                        Mathf.Min(1f, entry.SavedColor.b * 1.08f),
                        entry.SavedColor.a);
                    entry.Light.color = Color.Lerp(entry.SavedColor, sickly, proximity * 0.55f);
                }

                fixtures[i] = entry;
            }
        }

        private void CollectShadePositions()
        {
            shadePositions.Clear();

            var aiShades = ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                ShadeAIController ai = aiShades[i];
                if (ai != null && ai.gameObject.activeInHierarchy)
                {
                    shadePositions.Add(ai.transform.position);
                }
            }

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth ph = players[i];
                if (ph == null || !ph.IsAlive) continue;
                if (ph.TryGetComponent(out PlayerController pc) && pc.IsMonster)
                {
                    shadePositions.Add(pc.transform.position);
                }
            }
        }

        private void DiscoverMissingFixtures()
        {
            RefreshBrownoutLightSet();
            Light2D[] allLights = FindObjectsByType<Light2D>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allLights.Length; i++)
            {
                Light2D l = allLights[i];
                if (l == null || l.lightType == Light2D.LightType.Global) continue;
                if (ShouldExclude(l)) continue;

                bool exists = false;
                for (int j = 0; j < fixtures.Count; j++)
                {
                    if (fixtures[j].Light == l)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists) continue;

                bool isFlickerControlled = IsScriptDrivenIntensityLight(l);

                fixtures.Add(new FixtureEntry
                {
                    Light = l,
                    Position = l.transform.position,
                    IsFlickerControlled = isFlickerControlled,
                    Disrupted = false,
                    SavedIntensity = l.intensity,
                    SavedColor = l.color,
                    Seed = UnityEngine.Random.Range(0f, 100f),
                    NextDipTime = 0f,
                    DipEndTime = -1f
                });
            }
        }

        private void RestoreAllFixtures()
        {
            for (int i = 0; i < fixtures.Count; i++)
            {
                FixtureEntry entry = fixtures[i];
                if (entry.Light == null || !entry.Disrupted) continue;
                if (!entry.IsFlickerControlled)
                {
                    entry.Light.intensity = entry.SavedIntensity;
                    entry.Light.color = entry.SavedColor;
                }
                entry.Disrupted = false;
                fixtures[i] = entry;
            }
        }
    }
}
