using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Stations;

namespace TheLastSignal.Juice
{
    /// <summary>
    /// Single-Update client/host manager for facility prop micro-animations, traveling power-conduit
    /// pulses, reactor tower beacons, Xeno specimen breathing, and interactive station floor rings.
    /// Zero execution on DedicatedServer / GraphicsDeviceType.Null, and viewport-culled offscreen.
    /// </summary>
    public sealed class FacilityPropAnimator : MonoBehaviour
    {
        private struct BlinkLed
        {
            public SpriteRenderer Renderer;
            public Color BaseColor;
            public Vector2 WorldPos;
            public float Speed;
            public float Phase;
            public bool SharpToggle;
        }

        private struct CrtLight
        {
            public Light2D Light;
            public float BaseIntensity;
            public Vector2 WorldPos;
            public float Seed;
        }

        private struct ConduitPulse
        {
            public Transform Transform;
            public SpriteRenderer Renderer;
            public Vector2[] Path;
            public float Progress;
            public float Speed;
            public Color Color;
        }

        private struct PulseLightEntry
        {
            public Light2D Light;
            public SpriteRenderer Orb;
            public Vector2 WorldPos;
            public float MinIntensity;
            public float MaxIntensity;
            public float Speed;
            public float Phase;
        }

        private struct BreathingProp
        {
            public Transform Transform;
            public Vector3 BaseScale;
            public Vector2 WorldPos;
            public float Speed;
            public float Phase;
        }

        private struct StationRing
        {
            public Transform Transform;
            public SpriteRenderer Renderer;
            public Vector2 WorldPos;
            public TaskLocation Task;
            public StationRepair Repair;
            public Color BaseColor;
            public Color CompletedColor;
            public float BaseScale;
            public float RotSpeed;
            public float BaseAlpha;
        }

        private static Sprite sharedDotSprite;
        private static Sprite sharedGlowOrbSprite;
        private static Sprite sharedHoloRingSprite;

        private readonly List<BlinkLed> blinkLeds = new List<BlinkLed>(32);
        private readonly List<CrtLight> crtLights = new List<CrtLight>(4);
        private readonly List<ConduitPulse> conduitPulses = new List<ConduitPulse>(16);
        private readonly List<PulseLightEntry> pulseLights = new List<PulseLightEntry>(8);
        private readonly List<BreathingProp> breathingProps = new List<BreathingProp>(6);
        private readonly List<StationRing> stationRings = new List<StationRing>(18);

        private float animTime;

        private static bool IsDedicatedHeadless =>
            GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;

        public static FacilityPropAnimator AttachToRoot(GameObject sceneRoot, Material unlitBaseMat)
        {
            if (IsDedicatedHeadless || sceneRoot == null) return null;

            FacilityPropAnimator anim = sceneRoot.GetComponent<FacilityPropAnimator>();
            if (anim != null) return anim;

            anim = sceneRoot.AddComponent<FacilityPropAnimator>();
            anim.Build(sceneRoot.transform, unlitBaseMat);
            return anim;
        }

        public void PrewarmForPreview(float previewSeconds = 1.75f)
        {
            if (IsDedicatedHeadless) return;
            animTime = previewSeconds;
            StepAnimations(0f, ignoreCulling: true);
        }

        private void Build(Transform root, Material unlitBaseMat)
        {
            if (IsDedicatedHeadless) return;

            GameObject container = new GameObject("FacilityPropAnimator_FX");
            container.transform.SetParent(root, false);
            Transform fxRoot = container.transform;

            SetupConsoleAlphaServerLedsAndCrt(fxRoot);
            SetupPowerRelayConduitFlow(fxRoot, unlitBaseMat);
            SetupReactorCoreBeacons(fxRoot);
            SetupXenoSpecimenBreathing(fxRoot);
            SetupInteractiveFloorRings(fxRoot);

            StepAnimations(0f, ignoreCulling: true);
        }

        private void Update()
        {
            if (IsDedicatedHeadless || !Application.isPlaying) return;
            animTime += Time.deltaTime;
            StepAnimations(Time.deltaTime, ignoreCulling: false);
        }

        private void StepAnimations(float dt, bool ignoreCulling)
        {
            // 1. Server rack blinking LEDs
            for (int i = 0; i < blinkLeds.Count; i++)
            {
                BlinkLed led = blinkLeds[i];
                if (led.Renderer == null) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(led.WorldPos, 7f)) continue;

                float wave = Mathf.Sin(animTime * led.Speed + led.Phase);
                float alpha = led.SharpToggle
                    ? (wave > -0.15f ? 0.96f : 0.14f)
                    : Mathf.Lerp(0.22f, 0.95f, 0.5f + 0.5f * wave);
                Color c = led.BaseColor;
                c.a = alpha;
                led.Renderer.color = c;
            }

            // 2. CRT monitor subtle flicker
            for (int i = 0; i < crtLights.Count; i++)
            {
                CrtLight crt = crtLights[i];
                if (crt.Light == null || !crt.Light.enabled) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(crt.WorldPos, 7f)) continue;

                float n = Mathf.PerlinNoise(animTime * 9.5f, crt.Seed);
                float mod = 0.93f + 0.14f * n;
                if (Mathf.Sin(animTime * 2.3f + crt.Seed * 3.1f) > 0.985f)
                {
                    mod *= 0.72f;
                }
                crt.Light.intensity = crt.BaseIntensity * mod;
            }

            // 3. Power Relay traveling conduit pulses
            for (int i = 0; i < conduitPulses.Count; i++)
            {
                ConduitPulse cp = conduitPulses[i];
                if (cp.Transform == null || cp.Path == null || cp.Path.Length < 2) continue;

                cp.Progress = (cp.Progress + dt * cp.Speed) % 1f;
                conduitPulses[i] = cp;

                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(new Vector3(12.5f, -46.5f, 0f), 11f)) continue;

                Vector2 pos = EvaluatePolyline(cp.Path, cp.Progress);
                cp.Transform.position = new Vector3(pos.x, pos.y, 0f);
                if (cp.Renderer != null)
                {
                    float edgeFade = Mathf.Sin(cp.Progress * Mathf.PI);
                    Color c = cp.Color;
                    c.a = Mathf.Clamp01(0.25f + 0.75f * edgeFade);
                    cp.Renderer.color = c;
                }
            }

            // 4. Pulsing beacons & Xeno chamber shimmer lights
            for (int i = 0; i < pulseLights.Count; i++)
            {
                PulseLightEntry pl = pulseLights[i];
                if (pl.Light == null) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(pl.WorldPos, 8f)) continue;

                float t = 0.5f + 0.5f * Mathf.Sin(animTime * pl.Speed + pl.Phase);
                float eased = t * t * (3f - 2f * t);
                pl.Light.intensity = Mathf.Lerp(pl.MinIntensity, pl.MaxIntensity, eased);
                if (pl.Orb != null)
                {
                    Color oc = pl.Orb.color;
                    oc.a = Mathf.Lerp(0.18f, 0.95f, eased);
                    pl.Orb.color = oc;
                }
            }

            // 5. Xeno-Bio Archive specimen organic breathing
            for (int i = 0; i < breathingProps.Count; i++)
            {
                BreathingProp bp = breathingProps[i];
                if (bp.Transform == null) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(bp.WorldPos, 8f)) continue;

                float s = Mathf.Sin(animTime * bp.Speed + bp.Phase);
                bp.Transform.localScale = new Vector3(
                    bp.BaseScale.x * (1f - s * 0.007f),
                    bp.BaseScale.y * (1f + s * 0.014f),
                    bp.BaseScale.z);
            }

            // 6. Interactive Station Holographic Floor Rings
            Vector2 playerPos = Vector2.zero;
            bool hasPlayer = Application.isPlaying && PlayerController.Local != null;
            bool isLocalMonster = hasPlayer && PlayerController.Local.IsMonster;
            if (hasPlayer)
            {
                playerPos = PlayerController.Local.transform.position;
            }

            for (int i = 0; i < stationRings.Count; i++)
            {
                StationRing ring = stationRings[i];
                if (ring.Transform == null || ring.Renderer == null) continue;

                bool monsterCanSabotage = isLocalMonster && ring.Task != null && ring.Task.gameObject.activeInHierarchy &&
                                          ring.Task.IsActiveForMatch && !ring.Task.IsCompleted &&
                                          ring.Repair != null && ring.Repair.CompletedSteps > 0;
                bool show = ring.Task == null ||
                            (isLocalMonster
                                ? monsterCanSabotage
                                : (ring.Task.gameObject.activeInHierarchy && ring.Task.IsActiveForMatch));
                if (ring.Renderer.enabled != show)
                {
                    ring.Renderer.enabled = show;
                }
                if (!show) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(ring.WorldPos, 7f)) continue;

                ring.Transform.Rotate(0f, 0f, ring.RotSpeed * dt);
                float pulse = 0.5f + 0.5f * Mathf.Sin(animTime * 2.4f + i * 0.85f);
                float scaleMul = 1f + 0.045f * pulse;
                ring.Transform.localScale = new Vector3(ring.BaseScale * scaleMul, ring.BaseScale * scaleMul, 1f);

                bool completed = ring.Task != null && ring.Task.IsCompleted;
                Color targetCol = monsterCanSabotage
                    ? new Color(1.0f, 0.28f, 0.24f, 1f)
                    : (completed ? ring.CompletedColor : ring.BaseColor);
                float proxBoost = 0f;
                if (hasPlayer)
                {
                    float distSqr = (playerPos - ring.WorldPos).sqrMagnitude;
                    if (distSqr <= 13f)
                    {
                        proxBoost = (1f - Mathf.Clamp01(Mathf.Sqrt(distSqr) / 3.6f)) * 0.14f;
                    }
                }
                targetCol.a = Mathf.Clamp01(ring.BaseAlpha + pulse * 0.05f + proxBoost);
                ring.Renderer.color = targetCol;
            }
        }

        private void SetupConsoleAlphaServerLedsAndCrt(Transform fxRoot)
        {
            Sprite dot = GetDotSprite();
            Color[] ledPalette =
            {
                new Color(0.22f, 0.96f, 0.84f, 1f),
                new Color(0.32f, 1.00f, 0.45f, 1f),
                new Color(1.00f, 0.72f, 0.20f, 1f),
                new Color(1.00f, 0.28f, 0.24f, 1f)
            };

            SpriteRenderer[] sprites = FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Exclude);
            int rackIdx = 0;
            for (int i = 0; i < sprites.Length; i++)
            {
                SpriteRenderer sr = sprites[i];
                if (sr == null) continue;
                string n = sr.gameObject.name;
                if (n != "Prop_ConsoleAlpha_Server_Rack" && n != "Prop_ConsoleAlpha_Aux_Terminal") continue;

                Vector3 rackPos = sr.transform.position;
                int ledCount = n == "Prop_ConsoleAlpha_Aux_Terminal" ? 2 : 4;
                for (int k = 0; k < ledCount; k++)
                {
                    GameObject go = new GameObject($"FX_ServerLed_{rackIdx}_{k}");
                    go.transform.SetParent(fxRoot, false);
                    float ox = -0.22f + k * 0.145f;
                    float oy = (k % 2 == 0) ? 0.24f : -0.14f;
                    go.transform.position = new Vector3(rackPos.x + ox, rackPos.y + oy, 0f);
                    go.transform.localScale = new Vector3(0.042f, 0.042f, 1f);

                    SpriteRenderer ledSr = go.AddComponent<SpriteRenderer>();
                    ledSr.sprite = dot;
                    ledSr.sortingLayerName = sr.sortingLayerName;
                    ledSr.sortingOrder = sr.sortingOrder + 12;

                    Color baseCol = ledPalette[(rackIdx + k) % ledPalette.Length];
                    ledSr.color = baseCol;

                    blinkLeds.Add(new BlinkLed
                    {
                        Renderer = ledSr,
                        BaseColor = baseCol,
                        WorldPos = go.transform.position,
                        Speed = 2.8f + ((rackIdx * 3 + k) % 5) * 1.45f,
                        Phase = (rackIdx * 1.7f) + k * 1.1f,
                        SharpToggle = (k % 2 == 1)
                    });
                }
                rackIdx++;
            }

            RegisterCrtLight("Light_ConsoleAlpha_CRT_Glow", 1.1f);
            RegisterCrtLight("Light_MedBay_EKG_Screen", 2.7f);
        }

        private void RegisterCrtLight(string objectName, float seed)
        {
            GameObject go = GameObject.Find(objectName);
            if (go == null) return;
            Light2D light = go.GetComponent<Light2D>();
            if (light == null) return;

            crtLights.Add(new CrtLight
            {
                Light = light,
                BaseIntensity = light.intensity,
                WorldPos = go.transform.position,
                Seed = seed
            });
        }

        private void SetupPowerRelayConduitFlow(Transform fxRoot, Material unlitBaseMat)
        {
            Sprite orb = GetGlowOrbSprite();
            Color cyanPulse = new Color(0.28f, 0.92f, 1.0f, 1f);
            Color amberPulse = new Color(1.0f, 0.68f, 0.22f, 1f);

            var paths = new (Vector2[] pts, Color col, float speed, float[] offsets)[]
            {
                (new[] { new Vector2(9.50f, -42.65f), new Vector2(9.50f, -44.50f), new Vector2(12.50f, -44.50f), new Vector2(12.50f, -46.50f) },
                    cyanPulse, 0.28f, new[] { 0.10f, 0.60f }),
                (new[] { new Vector2(15.50f, -42.65f), new Vector2(15.50f, -44.50f), new Vector2(12.50f, -44.50f), new Vector2(12.50f, -46.50f) },
                    cyanPulse, 0.28f, new[] { 0.35f, 0.85f }),
                (new[] { new Vector2(12.50f, -42.50f), new Vector2(12.50f, -46.50f) },
                    cyanPulse, 0.35f, new[] { 0.20f, 0.70f }),
                (new[] { new Vector2(10.22f, -48.92f), new Vector2(10.22f, -46.50f), new Vector2(12.50f, -46.50f) },
                    amberPulse, 0.32f, new[] { 0.15f, 0.65f }),
                (new[] { new Vector2(12.50f, -46.50f), new Vector2(15.50f, -46.50f), new Vector2(17.50f, -46.50f), new Vector2(17.50f, -51.00f) },
                    amberPulse, 0.26f, new[] { 0.05f, 0.55f })
            };

            for (int p = 0; p < paths.Length; p++)
            {
                for (int o = 0; o < paths[p].offsets.Length; o++)
                {
                    GameObject go = new GameObject($"FX_PowerRelay_Pulse_{p}_{o}");
                    go.transform.SetParent(fxRoot, false);
                    go.transform.localScale = new Vector3(0.24f, 0.24f, 1f);

                    SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                    sr.sprite = orb;
                    sr.sortingLayerName = "Characters";
                    sr.sortingOrder = 18;
                    sr.color = paths[p].col;

                    conduitPulses.Add(new ConduitPulse
                    {
                        Transform = go.transform,
                        Renderer = sr,
                        Path = paths[p].pts,
                        Progress = paths[p].offsets[o],
                        Speed = paths[p].speed,
                        Color = paths[p].col
                    });
                }
            }

            // Dynamo 2 subtle arc sparks
            if (unlitBaseMat != null)
            {
                GameObject sparkGo = new GameObject("VFX_PowerRelay_Dynamo2_Sparks");
                sparkGo.transform.SetParent(fxRoot, false);
                sparkGo.transform.position = new Vector3(15.50f, -42.65f, 0f);

                ParticleSystem ps = sparkGo.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.loop = true;
                main.playOnAwake = true;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.cullingMode = ParticleSystemCullingMode.Automatic;
                main.maxParticles = 14;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.22f, 0.45f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.065f);
                main.startSpeed = 0f;
                main.startColor = new ParticleSystem.MinMaxGradient(
                    new Color(0.35f, 0.92f, 1f, 0.70f),
                    new Color(1f, 0.95f, 0.65f, 0.98f));

                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = 3.2f;

                var shape = ps.shape;
                shape.enabled = true;
                shape.shapeType = ParticleSystemShapeType.Box;
                shape.scale = new Vector3(0.55f, 0.45f, 0f);

                var vel = ps.velocityOverLifetime;
                vel.enabled = true;
                vel.space = ParticleSystemSimulationSpace.World;
                vel.x = new ParticleSystem.MinMaxCurve(-0.75f, 0.75f);
                vel.y = new ParticleSystem.MinMaxCurve(-0.45f, 0.85f);
                vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

                ParticleSystemRenderer psr = sparkGo.GetComponent<ParticleSystemRenderer>();
                Material sparkMat = new Material(unlitBaseMat)
                {
                    mainTexture = orb.texture,
                    hideFlags = HideFlags.HideAndDontSave
                };
                psr.sharedMaterial = sparkMat;
                psr.sortingLayerName = "Characters";
                psr.sortingOrder = 22;
                ps.Play();
            }
        }

        private void SetupReactorCoreBeacons(Transform fxRoot)
        {
            Color crimson = new Color(1.0f, 0.16f, 0.20f, 1f);
            Color consoleCyan = new Color(0.25f, 0.92f, 0.88f, 1f);

            AddPulsingBeacon(fxRoot, "FX_ReactorTower_Beacon_L", new Vector3(9.00f, -63.15f, 0f),
                crimson, 0.12f, 0.85f, 2.2f, 3.2f, 0f, addOrb: true, volumetric: 0.03f);
            AddPulsingBeacon(fxRoot, "FX_ReactorTower_Beacon_R", new Vector3(17.00f, -63.15f, 0f),
                crimson, 0.12f, 0.85f, 2.2f, 3.2f, Mathf.PI, addOrb: true, volumetric: 0.03f);
            AddPulsingBeacon(fxRoot, "FX_ReactorSiren_Beacon", new Vector3(14.45f, -58.28f, 0f),
                crimson, 0.18f, 0.92f, 2.4f, 4.4f, 0.8f, addOrb: true, volumetric: 0.03f);
            AddPulsingBeacon(fxRoot, "FX_ReactorConsole_Glow", new Vector3(13.00f, -67.50f, 0f),
                consoleCyan, 0.42f, 0.68f, 2.8f, 1.8f, 0.2f, addOrb: false, volumetric: 0.03f);
        }

        private void SetupXenoSpecimenBreathing(Transform fxRoot)
        {
            string[] podNames =
            {
                "Prop_Lab_Concept_Mega_Containment_Chamber",
                "Prop_Lab_Xeno_Pod_Intact",
                "Prop_Lab_Xeno_Pod_Dissolved"
            };

            for (int i = 0; i < podNames.Length; i++)
            {
                GameObject go = GameObject.Find(podNames[i]);
                if (go == null) continue;
                breathingProps.Add(new BreathingProp
                {
                    Transform = go.transform,
                    BaseScale = go.transform.localScale,
                    WorldPos = go.transform.position,
                    Speed = 1.9f + i * 0.35f,
                    Phase = i * 1.4f
                });
            }

            AddPulsingBeacon(fxRoot, "FX_XenoLab_Chamber_VioletPulse", new Vector3(-10.50f, -48.75f, 0f),
                new Color(0.76f, 0.25f, 1.0f, 1f), 0.72f, 1.05f, 3.6f, 2.0f, 0f, addOrb: false, volumetric: 0.035f);
            AddPulsingBeacon(fxRoot, "FX_XenoLab_Pods_BioPulse", new Vector3(-16.51f, -48.62f, 0f),
                new Color(0.20f, 0.92f, 0.65f, 1f), 0.65f, 0.98f, 3.4f, 2.2f, 1.6f, addOrb: false, volumetric: 0.035f);
        }

        private void AddPulsingBeacon(
            Transform fxRoot,
            string name,
            Vector3 position,
            Color color,
            float minI,
            float maxI,
            float outerRadius,
            float speed,
            float phase,
            bool addOrb,
            float volumetric = 0.06f)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(fxRoot, false);
            go.transform.position = position;

            Light2D light = go.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = color;
            light.intensity = maxI;
            light.pointLightInnerRadius = 0.25f;
            light.pointLightOuterRadius = outerRadius;
            light.falloffIntensity = 0.60f;
            if (volumetric > 0.001f)
            {
                light.volumetricEnabled = true;
                light.volumeIntensity = volumetric;
            }

            SpriteRenderer orbSr = null;
            if (addOrb)
            {
                GameObject orbGo = new GameObject(name + "_Orb");
                orbGo.transform.SetParent(go.transform, false);
                orbGo.transform.localScale = new Vector3(0.22f, 0.22f, 1f);
                orbSr = orbGo.AddComponent<SpriteRenderer>();
                orbSr.sprite = GetGlowOrbSprite();
                orbSr.sortingLayerName = "Characters";
                orbSr.sortingOrder = 25;
                orbSr.color = color;
            }

            pulseLights.Add(new PulseLightEntry
            {
                Light = light,
                Orb = orbSr,
                WorldPos = position,
                MinIntensity = minI,
                MaxIntensity = maxI,
                Speed = speed,
                Phase = phase
            });
        }

        private void SetupInteractiveFloorRings(Transform fxRoot)
        {
            Sprite ringSprite = GetHoloRingSprite();
            Color pendingAmber = new Color(1.0f, 0.74f, 0.24f, 0.12f);
            Color completedGreen = new Color(0.22f, 0.92f, 0.56f, 0.10f);
            Color stationCyan = new Color(0.22f, 0.88f, 1.0f, 0.15f);

            TaskLocation[] tasks = FindObjectsByType<TaskLocation>(FindObjectsInactive.Exclude);
            for (int i = 0; i < tasks.Length; i++)
            {
                TaskLocation t = tasks[i];
                if (t == null) continue;
                CreateRing(fxRoot, $"HoloRing_Task_{t.gameObject.name}", t.transform.position + new Vector3(0f, -0.15f, 0f),
                    ringSprite, pendingAmber, completedGreen, scale: 1.70f, rotSpeed: 16f, baseAlpha: 0.12f, task: t);
            }

            CrewOrientationStation orient = FindAnyObjectByType<CrewOrientationStation>(FindObjectsInactive.Exclude);
            if (orient != null)
            {
                CreateRing(fxRoot, "HoloRing_Orientation", orient.transform.position,
                    ringSprite, stationCyan, stationCyan, scale: 2.55f, rotSpeed: 12f, baseAlpha: 0.15f, task: null);
            }

            GameObject nodeA = GameObject.Find("Prop_NodeA_Power_Console");
            if (nodeA != null)
            {
                CreateRing(fxRoot, "HoloRing_NodeA", nodeA.transform.position,
                    ringSprite, stationCyan, stationCyan, scale: 2.25f, rotSpeed: -14f, baseAlpha: 0.15f, task: null);
            }

            GameObject nodeB = GameObject.Find("Prop_NodeB_Center_Pedestal");
            if (nodeB != null)
            {
                CreateRing(fxRoot, "HoloRing_NodeB", nodeB.transform.position,
                    ringSprite, stationCyan, stationCyan, scale: 2.25f, rotSpeed: 14f, baseAlpha: 0.15f, task: null);
            }

            SafeLightJunction[] junctions = FindObjectsByType<SafeLightJunction>(FindObjectsInactive.Exclude);
            for (int i = 0; i < junctions.Length; i++)
            {
                if (junctions[i] == null) continue;
                CreateRing(fxRoot, $"HoloRing_SafeLight_{i}", junctions[i].transform.position + new Vector3(0f, -0.12f, 0f),
                    ringSprite, stationCyan, stationCyan, scale: 1.55f, rotSpeed: -16f, baseAlpha: 0.12f, task: null);
            }

            DroneStation[] droneStations = FindObjectsByType<DroneStation>(FindObjectsInactive.Exclude);
            for (int i = 0; i < droneStations.Length; i++)
            {
                if (droneStations[i] == null) continue;
                CreateRing(fxRoot, $"HoloRing_DroneStation_{i}", droneStations[i].transform.position + new Vector3(0f, -0.12f, 0f),
                    ringSprite, stationCyan, stationCyan, scale: 1.55f, rotSpeed: 16f, baseAlpha: 0.12f, task: null);
            }
        }

        private void CreateRing(
            Transform fxRoot,
            string name,
            Vector3 position,
            Sprite ringSprite,
            Color baseCol,
            Color completedCol,
            float scale,
            float rotSpeed,
            float baseAlpha,
            TaskLocation task)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(fxRoot, false);
            go.transform.position = new Vector3(position.x, position.y, 0f);
            go.transform.localScale = new Vector3(scale, scale, 1f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = ringSprite;
            sr.sortingLayerName = "Floor";
            sr.sortingOrder = 10;
            sr.color = baseCol;

            stationRings.Add(new StationRing
            {
                Transform = go.transform,
                Renderer = sr,
                WorldPos = position,
                Task = task,
                Repair = task != null ? task.GetComponent<StationRepair>() : null,
                BaseColor = baseCol,
                CompletedColor = completedCol,
                BaseScale = scale,
                RotSpeed = rotSpeed,
                BaseAlpha = baseAlpha
            });
        }

        private static Vector2 EvaluatePolyline(Vector2[] pts, float t)
        {
            float totalLen = 0f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                totalLen += Vector2.Distance(pts[i], pts[i + 1]);
            }
            if (totalLen <= 0.0001f) return pts[0];

            float target = Mathf.Clamp01(t) * totalLen;
            float accum = 0f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                float seg = Vector2.Distance(pts[i], pts[i + 1]);
                if (accum + seg >= target || i == pts.Length - 2)
                {
                    float localT = seg > 0.0001f ? Mathf.Clamp01((target - accum) / seg) : 0f;
                    return Vector2.Lerp(pts[i], pts[i + 1], localT);
                }
                accum += seg;
            }
            return pts[pts.Length - 1];
        }

        private static Sprite GetDotSprite()
        {
            if (sharedDotSprite != null) return sharedDotSprite;

            const int size = 8;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float a = Mathf.SmoothStep(1f, 0.25f, Mathf.Clamp01(d));
                    px[y * size + x] = new Color(1f, 1f, 1f, d <= 1f ? a : 0f);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedDotSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            sharedDotSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedDotSprite;
        }

        private static Sprite GetGlowOrbSprite()
        {
            if (sharedGlowOrbSprite != null) return sharedGlowOrbSprite;

            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float d = Mathf.Clamp01(Mathf.Sqrt(nx * nx + ny * ny));
                    float a = Mathf.Pow(1f - d, 2.2f);
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedGlowOrbSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            sharedGlowOrbSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedGlowOrbSprite;
        }

        private static Sprite GetHoloRingSprite()
        {
            if (sharedHoloRingSprite != null) return sharedHoloRingSprite;

            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float ang = Mathf.Atan2(ny, nx);
                    if (ang < 0f) ang += Mathf.PI * 2f;

                    // Sleek thin dashed outer ring (r ~ 0.86) + hairline inner ring (r ~ 0.78), no chunky blocks
                    float outerDist = Mathf.Abs(r - 0.86f);
                    float outerRing = Mathf.SmoothStep(0.022f, 0.005f, outerDist);
                    float dashMask = Mathf.Sin(ang * 12f) > -0.25f ? 1f : 0.12f;

                    float innerDist = Mathf.Abs(r - 0.78f);
                    float innerRing = Mathf.SmoothStep(0.012f, 0.003f, innerDist) * 0.30f;

                    float a = Mathf.Clamp01(Mathf.Max(outerRing * dashMask, innerRing));
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedHoloRingSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            sharedHoloRingSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedHoloRingSprite;
        }
    }
}
