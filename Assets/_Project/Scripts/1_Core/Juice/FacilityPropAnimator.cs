using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core;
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

        private struct CorridorStrobe
        {
            public Light2D Light;
            public Vector2 WorldPos;
            public float NextBurstTime;
            public float FlashEndTime;
            public int FlashesRemaining;
            public bool InFlash;
        }

        private struct OverhaulFlickerLight
        {
            public Light2D Light;
            public float BaseIntensity;
            public Vector2 WorldPos;
            public int Mode; // 0=ballast, 1=dying battery, 2=malfunction pod, 3=short spark
            public float Seed;
        }

        private static Sprite sharedDotSprite;
        private static Sprite sharedGlowOrbSprite;
        private static Sprite sharedHoloRingSprite;

        private readonly List<BlinkLed> blinkLeds = new List<BlinkLed>(32);
        private readonly List<CrtLight> crtLights = new List<CrtLight>(4);
        private readonly List<ConduitPulse> conduitPulses = new List<ConduitPulse>(24);
        private readonly List<PulseLightEntry> pulseLights = new List<PulseLightEntry>(8);
        private readonly List<BreathingProp> breathingProps = new List<BreathingProp>(6);
        private readonly List<StationRing> stationRings = new List<StationRing>(18);
        private readonly List<CorridorStrobe> corridorStrobes = new List<CorridorStrobe>(4);
        private readonly List<OverhaulFlickerLight> overhaulFlickers = new List<OverhaulFlickerLight>(6);

        // Overhaul dynamic references
        private Transform ventFanBlades;
        private float ventFanBaseZ;
        private Vector2 ventFanWorldPos;

        private Transform airlockRadarSweep;
        private Vector2 airlockRadarPos;
        private readonly List<SpriteRenderer> airlockChevrons = new List<SpriteRenderer>(4);

        private Transform bedroomHoloRing;
        private Vector2 bedroomHoloPos;

        private SpriteRenderer medBayEkgWave;
        private Vector3 medBayEkgBaseScale = Vector3.one;
        private Vector2 medBayEkgPos;

        // Relay electric arc
        private LineRenderer relayArcLine;
        private Light2D relayArcFlashLight;
        private float relayNextArcTime = 2.5f;
        private float relayArcEndTime = -1f;
        private int relayArcBurstsLeft;
        private int relayArcTargetIndex;
        private float relayArcSeed;

        // Ship-wide Meltdown reactive lights
        private Light2D nodeBHubGuideLight;
        private Color nodeBHubBaseColor = new Color(0.55f, 0.78f, 1.0f, 1f);
        private Light2D nodeBMeltdownBeaconN;
        private Light2D nodeBMeltdownBeaconS;
        private readonly List<Light2D> reactorPodRimLights = new List<Light2D>(4);
        private Color reactorPodBaseColor = new Color(0.34f, 0.78f, 1.0f, 1f);
        private float meltdownBlend;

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
            SetupCorridorStrobeLights(fxRoot);
            SetupRoomOverhaulAnimations(fxRoot, unlitBaseMat);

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

                Vector2 cullCenter = cp.Path[0];
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(cullCenter, 11f)) continue;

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

            // 7. Stark cold-white corridor broken-neon strobe flashes (jumpscare tension)
            for (int i = 0; i < corridorStrobes.Count; i++)
            {
                CorridorStrobe st = corridorStrobes[i];
                if (st.Light == null) continue;

                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(st.WorldPos, 9f))
                {
                    if (st.Light.enabled)
                    {
                        st.Light.enabled = false;
                        st.Light.intensity = 0f;
                    }
                    st.InFlash = false;
                    st.FlashesRemaining = 0;
                    corridorStrobes[i] = st;
                    continue;
                }

                if (st.InFlash)
                {
                    if (animTime >= st.FlashEndTime)
                    {
                        st.InFlash = false;
                        st.Light.enabled = false;
                        st.Light.intensity = 0f;
                        if (st.FlashesRemaining > 0)
                        {
                            st.NextBurstTime = animTime + UnityEngine.Random.Range(0.06f, 0.14f);
                        }
                        else
                        {
                            st.NextBurstTime = animTime + UnityEngine.Random.Range(7.0f, 14.0f);
                        }
                    }
                }
                else if (!ignoreCulling && animTime >= st.NextBurstTime)
                {
                    if (st.FlashesRemaining <= 0)
                    {
                        st.FlashesRemaining = UnityEngine.Random.Range(1, 3);
                    }
                    st.FlashesRemaining--;
                    st.InFlash = true;
                    st.FlashEndTime = animTime + UnityEngine.Random.Range(0.07f, 0.11f);
                    st.Light.enabled = true;
                    st.Light.intensity = 1.65f;
                }

                corridorStrobes[i] = st;
            }

            // 8. Room Overhaul dynamic animations & ship-wide Meltdown reactive shift
            StepRoomOverhaulAnimations(dt, ignoreCulling);
        }

        private void SetupRoomOverhaulAnimations(Transform fxRoot, Material unlitBaseMat)
        {
            // Jammed Vent Shaft fan rotor
            GameObject fanGo = GameObject.Find("VP_Fan_Rotor_Blades");
            if (fanGo != null)
            {
                ventFanBlades = fanGo.transform;
                ventFanBaseZ = ventFanBlades.eulerAngles.z;
                ventFanWorldPos = ventFanBlades.position;
            }

            // Flickering overhaul lights
            RegisterOverhaulFlicker("Overhaul_Crew_VendingFlicker", 0, 1.3f);
            RegisterOverhaulFlicker("Overhaul_MessHall_BloodTableFlicker", 0, 3.7f);
            RegisterOverhaulFlicker("Overhaul_VentShaft_DroppedFlashlightLight", 1, 5.1f);
            RegisterOverhaulFlicker("Overhaul_Bedroom_DamagedPodPulse", 2, 7.4f);
            RegisterOverhaulFlicker("Overhaul_NodeC_BrokenRailSpark", 3, 9.2f);

            // Airlock radar sweep & chasing West exit chevrons
            GameObject radarGo = GameObject.Find("Overhaul_Airlock_RadarSweep");
            if (radarGo != null)
            {
                airlockRadarSweep = radarGo.transform;
                airlockRadarPos = airlockRadarSweep.position;
            }
            airlockChevrons.Clear();
            for (int i = 0; i < 4; i++)
            {
                GameObject ch = GameObject.Find($"Overhaul_Airlock_ExitChevron_{i}");
                if (ch != null && ch.TryGetComponent(out SpriteRenderer sr))
                {
                    airlockChevrons.Add(sr);
                }
            }

            // Safe Room holo table ring
            GameObject holoGo = GameObject.Find("Overhaul_Bedroom_HoloTableRing");
            if (holoGo != null)
            {
                bedroomHoloRing = holoGo.transform;
                bedroomHoloPos = bedroomHoloRing.position;
            }

            // MedBay EKG waveform
            GameObject ekgGo = GameObject.Find("Overhaul_MedBay_EkgWave");
            if (ekgGo != null && ekgGo.TryGetComponent(out SpriteRenderer ekgSr))
            {
                medBayEkgWave = ekgSr;
                medBayEkgBaseScale = ekgGo.transform.localScale;
                medBayEkgPos = ekgGo.transform.position;
            }

            // Relay Substation procedural electric arc LineRenderer
            GameObject arcFlashGo = GameObject.Find("Overhaul_Relay_ArcFlashLight");
            if (arcFlashGo != null)
            {
                relayArcFlashLight = arcFlashGo.GetComponent<Light2D>();
            }
            if (unlitBaseMat != null)
            {
                GameObject arcGo = new GameObject("FX_PowerRelay_ElectricArc");
                arcGo.transform.SetParent(fxRoot, false);
                relayArcLine = arcGo.AddComponent<LineRenderer>();
                Material arcMat = new Material(unlitBaseMat)
                {
                    mainTexture = Texture2D.whiteTexture,
                    hideFlags = HideFlags.HideAndDontSave
                };
                relayArcLine.sharedMaterial = arcMat;
                relayArcLine.sortingLayerName = "Characters";
                relayArcLine.sortingOrder = 26;
                relayArcLine.positionCount = 7;
                relayArcLine.startWidth = 0.08f;
                relayArcLine.endWidth = 0.05f;
                relayArcLine.startColor = new Color(0.65f, 0.90f, 1.0f, 0.95f);
                relayArcLine.endColor = new Color(0.58f, 0.62f, 1.0f, 0.90f);
                relayArcLine.useWorldSpace = true;
                relayArcLine.enabled = false;
            }

            // Meltdown reactive lights
            GameObject hubGo = GameObject.Find("Facility_NodeB_HubGuideLight");
            if (hubGo != null)
            {
                nodeBHubGuideLight = hubGo.GetComponent<Light2D>();
                if (nodeBHubGuideLight != null) nodeBHubBaseColor = nodeBHubGuideLight.color;
            }
            GameObject mbN = GameObject.Find("Overhaul_NodeB_MeltdownBeacon_N");
            if (mbN != null) nodeBMeltdownBeaconN = mbN.GetComponent<Light2D>();
            GameObject mbS = GameObject.Find("Overhaul_NodeB_MeltdownBeacon_S");
            if (mbS != null) nodeBMeltdownBeaconS = mbS.GetComponent<Light2D>();

            reactorPodRimLights.Clear();
            string[] podNames =
            {
                "Overhaul_Reactor_PodRim_NW",
                "Overhaul_Reactor_PodRim_NE",
                "Overhaul_Reactor_PodRim_SW",
                "Overhaul_Reactor_PodRim_SE"
            };
            for (int i = 0; i < podNames.Length; i++)
            {
                GameObject pGo = GameObject.Find(podNames[i]);
                if (pGo != null && pGo.TryGetComponent(out Light2D l2d))
                {
                    reactorPodRimLights.Add(l2d);
                    reactorPodBaseColor = l2d.color;
                }
            }
        }

        private void RegisterOverhaulFlicker(string objectName, int mode, float seed)
        {
            GameObject go = GameObject.Find(objectName);
            if (go == null || !go.TryGetComponent(out Light2D light)) return;

            overhaulFlickers.Add(new OverhaulFlickerLight
            {
                Light = light,
                BaseIntensity = light.intensity,
                WorldPos = go.transform.position,
                Mode = mode,
                Seed = seed
            });
        }

        private void StepRoomOverhaulAnimations(float dt, bool ignoreCulling)
        {
            bool meltdownActive = Application.isPlaying && GameManager.Instance != null && GameManager.Instance.IsReactorActivated;
            float targetMeltdown = meltdownActive ? 1f : 0f;
            meltdownBlend = ignoreCulling ? targetMeltdown : Mathf.MoveTowards(meltdownBlend, targetMeltdown, dt * 1.4f);

            // A. Jammed Vent Shaft fan stutter (~42 deg sweep then recoil-jam against biomass)
            if (ventFanBlades != null && (ignoreCulling || SceneLight2DCuller.IsNearMainCamera(ventFanWorldPos, 9f)))
            {
                float cycle = animTime % 3.4f;
                float offsetAngle;
                if (cycle < 1.35f)
                {
                    float t = cycle / 1.35f;
                    offsetAngle = Mathf.Lerp(0f, 42f, t * t * (3f - 2f * t));
                }
                else if (cycle < 1.75f)
                {
                    float vib = Mathf.Sin((cycle - 1.35f) * 58f) * (1f - (cycle - 1.35f) / 0.40f) * 3.8f;
                    offsetAngle = 42f + vib;
                }
                else if (cycle < 2.65f)
                {
                    float t = (cycle - 1.75f) / 0.90f;
                    offsetAngle = Mathf.Lerp(42f, 0f, t * t);
                }
                else
                {
                    offsetAngle = Mathf.Sin(cycle * 24f) * 0.6f;
                }
                ventFanBlades.rotation = Quaternion.Euler(0f, 0f, ventFanBaseZ - offsetAngle);
            }

            // B. Overhaul flickering lights (ballast hum, dying battery, broken pod, short sparks)
            for (int i = 0; i < overhaulFlickers.Count; i++)
            {
                OverhaulFlickerLight fl = overhaulFlickers[i];
                if (fl.Light == null || !fl.Light.enabled) continue;
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(fl.WorldPos, 8f)) continue;

                float mod = 1f;
                if (fl.Mode == 0) // Fluorescent ballast hum
                {
                    float n = Mathf.PerlinNoise(animTime * 11f, fl.Seed);
                    mod = 0.88f + 0.20f * n;
                    if (Mathf.Sin(animTime * 3.1f + fl.Seed) > 0.96f) mod = 0.42f;
                }
                else if (fl.Mode == 1) // Dying flashlight battery
                {
                    float n = Mathf.PerlinNoise(animTime * 7.5f, fl.Seed);
                    mod = 0.72f + 0.36f * n;
                    float dip = Mathf.Sin(animTime * 1.9f + fl.Seed * 2.2f);
                    if (dip > 0.93f) mod *= 0.28f;
                }
                else if (fl.Mode == 2) // Damaged cryo pod crimson alarm
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(animTime * 3.8f + fl.Seed);
                    mod = Mathf.Lerp(0.30f, 1.18f, pulse);
                    if (Mathf.PerlinNoise(animTime * 18f, fl.Seed) > 0.86f) mod *= 0.35f;
                }
                else // Broken rail electrical short
                {
                    float spike = Mathf.PerlinNoise(animTime * 22f, fl.Seed);
                    mod = spike > 0.72f ? 1.45f : (spike > 0.58f ? 0.85f : 0.22f);
                }
                fl.Light.intensity = fl.BaseIntensity * mod;
            }

            // C. Airlock radar sweep & chasing West exit chevrons
            if (airlockRadarSweep != null && (ignoreCulling || SceneLight2DCuller.IsNearMainCamera(airlockRadarPos, 8f)))
            {
                airlockRadarSweep.rotation = Quaternion.Euler(0f, 0f, -animTime * 95f);
            }
            if (airlockChevrons.Count > 0 && (ignoreCulling || SceneLight2DCuller.IsNearMainCamera(airlockRadarPos, 9f)))
            {
                Color baseChev = Color.Lerp(new Color(0.25f, 0.92f, 1.0f, 1f), new Color(0.20f, 1.0f, 0.48f, 1f), meltdownBlend);
                float chaseSpeed = Mathf.Lerp(3.2f, 6.4f, meltdownBlend);
                for (int i = 0; i < airlockChevrons.Count; i++)
                {
                    SpriteRenderer sr = airlockChevrons[i];
                    if (sr == null) continue;
                    float wave = Mathf.Max(0f, Mathf.Sin(animTime * chaseSpeed - i * 1.15f));
                    Color c = baseChev;
                    c.a = Mathf.Lerp(0.18f, meltdownBlend > 0.1f ? 0.96f : 0.80f, wave * wave);
                    sr.color = c;
                }
            }

            // D. Safe Room holo ring slow rotation
            if (bedroomHoloRing != null && (ignoreCulling || SceneLight2DCuller.IsNearMainCamera(bedroomHoloPos, 8f)))
            {
                bedroomHoloRing.rotation = Quaternion.Euler(0f, 0f, animTime * 14f);
            }

            // E. MedBay EKG double-beat pulse
            if (medBayEkgWave != null && (ignoreCulling || SceneLight2DCuller.IsNearMainCamera(medBayEkgPos, 8f)))
            {
                float p = (animTime * 1.15f) % 1f;
                float beat = Mathf.Clamp01(
                    Mathf.Exp(-Mathf.Pow((p - 0.18f) / 0.055f, 2f)) +
                    0.55f * Mathf.Exp(-Mathf.Pow((p - 0.34f) / 0.05f, 2f)));
                Color ec = medBayEkgWave.color;
                ec.a = Mathf.Lerp(0.42f, 1.0f, beat);
                medBayEkgWave.color = ec;
                medBayEkgWave.transform.localScale = medBayEkgBaseScale * (1f + beat * 0.06f);
            }

            // F. Relay Substation periodic electric arcs
            if (relayArcLine != null)
            {
                Vector2 relayCtr = new Vector2(12.5f, -46.5f);
                if (!ignoreCulling && !SceneLight2DCuller.IsNearMainCamera(relayCtr, 11f))
                {
                    if (relayArcLine.enabled) relayArcLine.enabled = false;
                    if (relayArcFlashLight != null) relayArcFlashLight.intensity = 0f;
                }
                else
                {
                    bool arcActive = animTime < relayArcEndTime;
                    if (!arcActive && !ignoreCulling && animTime >= relayNextArcTime)
                    {
                        if (relayArcBurstsLeft <= 0)
                        {
                            relayArcBurstsLeft = UnityEngine.Random.Range(1, 3);
                            relayArcTargetIndex = UnityEngine.Random.Range(0, 3);
                        }
                        relayArcBurstsLeft--;
                        relayArcEndTime = animTime + UnityEngine.Random.Range(0.09f, 0.14f);
                        relayArcSeed = UnityEngine.Random.Range(0f, 100f);
                        relayNextArcTime = relayArcBurstsLeft > 0
                            ? relayArcEndTime + UnityEngine.Random.Range(0.05f, 0.11f)
                            : relayArcEndTime + UnityEngine.Random.Range(2.6f, 5.2f);
                        arcActive = true;
                    }

                    relayArcLine.enabled = arcActive;
                    if (arcActive)
                    {
                        Vector2 endPt = relayArcTargetIndex == 0
                            ? new Vector2(10.2f, -49.0f)
                            : (relayArcTargetIndex == 1 ? new Vector2(9.5f, -42.7f) : new Vector2(15.5f, -42.7f));
                        for (int k = 0; k < relayArcLine.positionCount; k++)
                        {
                            float t = k / (float)(relayArcLine.positionCount - 1);
                            Vector2 pt = Vector2.Lerp(relayCtr, endPt, t);
                            if (k > 0 && k < relayArcLine.positionCount - 1)
                            {
                                float jitter = (Mathf.PerlinNoise(animTime * 45f + k * 2.1f, relayArcSeed) - 0.5f) * 0.72f;
                                Vector2 dir = (endPt - relayCtr).normalized;
                                Vector2 perp = new Vector2(-dir.y, dir.x);
                                pt += perp * jitter;
                            }
                            relayArcLine.SetPosition(k, new Vector3(pt.x, pt.y, 0f));
                        }
                        if (relayArcFlashLight != null) relayArcFlashLight.intensity = 1.25f;
                    }
                    else if (relayArcFlashLight != null)
                    {
                        relayArcFlashLight.intensity = 0f;
                    }
                }
            }

            // G. Ship-wide Meltdown crimson shift (Node B hub/beacons + Reactor pod rims)
            if (nodeBHubGuideLight != null)
            {
                nodeBHubGuideLight.color = Color.Lerp(nodeBHubBaseColor, new Color(1.0f, 0.16f, 0.18f, 1f), meltdownBlend);
            }
            float beaconPulse = 0.75f + 0.55f * (0.5f + 0.5f * Mathf.Sin(animTime * 5.2f));
            if (nodeBMeltdownBeaconN != null) nodeBMeltdownBeaconN.intensity = meltdownBlend * beaconPulse;
            if (nodeBMeltdownBeaconS != null) nodeBMeltdownBeaconS.intensity = meltdownBlend * (0.75f + 0.55f * (0.5f + 0.5f * Mathf.Sin(animTime * 5.2f + Mathf.PI)));

            Color podTarget = Color.Lerp(reactorPodBaseColor, new Color(1.0f, 0.36f, 0.16f, 1f), meltdownBlend);
            for (int i = 0; i < reactorPodRimLights.Count; i++)
            {
                if (reactorPodRimLights[i] != null)
                {
                    reactorPodRimLights[i].color = podTarget;
                }
            }
        }

        private void SetupCorridorStrobeLights(Transform fxRoot)
        {
            var anchors = new (string name, Vector2 pos)[]
            {
                ("HorrorStrobe_WestSpine", new Vector2(-23.2f, 12.0f)),
                ("HorrorStrobe_EastSpine", new Vector2(15.5f, 11.5f)),
                ("HorrorStrobe_SouthSpine", new Vector2(0.0f, -31.0f)),
                ("HorrorStrobe_NorthSpine", new Vector2(0.0f, 20.5f))
            };

            for (int i = 0; i < anchors.Length; i++)
            {
                GameObject go = new GameObject(anchors[i].name);
                go.transform.SetParent(fxRoot, false);
                go.transform.position = new Vector3(anchors[i].pos.x, anchors[i].pos.y, 0f);

                Light2D light = go.AddComponent<Light2D>();
                light.lightType = Light2D.LightType.Point;
                light.color = new Color(0.82f, 0.93f, 1.0f, 1f);
                light.intensity = 0f;
                light.pointLightInnerRadius = 0.8f;
                light.pointLightOuterRadius = 8.2f;
                light.falloffIntensity = 0.55f;
                light.shadowsEnabled = true;
                light.shadowIntensity = 0.85f;
                light.volumetricEnabled = false;
                TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);
                TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.EnableFastNormalMaps(light, 0.85f);
                light.enabled = false;

                corridorStrobes.Add(new CorridorStrobe
                {
                    Light = light,
                    WorldPos = anchors[i].pos,
                    NextBurstTime = UnityEngine.Random.Range(3.5f, 9.5f),
                    FlashEndTime = -1f,
                    FlashesRemaining = 0,
                    InFlash = false
                });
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

            // Control Alpha fiber-optic data packets streaming into Mainframe Console (15.5, 28.5)
            Sprite orb = GetGlowOrbSprite();
            Color fiberEmerald = new Color(0.26f, 1.0f, 0.68f, 1f);
            Color fiberCyan = new Color(0.24f, 0.90f, 1.0f, 1f);
            var dataPaths = new (Vector2[] pts, Color col, float speed, float offset)[]
            {
                (new[] { new Vector2(12.6f, 31.3f), new Vector2(15.5f, 31.3f), new Vector2(15.5f, 28.9f) }, fiberEmerald, 0.34f, 0.10f),
                (new[] { new Vector2(18.4f, 31.3f), new Vector2(15.5f, 31.3f), new Vector2(15.5f, 28.9f) }, fiberCyan, 0.32f, 0.55f),
                (new[] { new Vector2(13.0f, 25.5f), new Vector2(15.5f, 25.5f), new Vector2(15.5f, 28.1f) }, fiberEmerald, 0.30f, 0.25f),
                (new[] { new Vector2(19.6f, 28.1f), new Vector2(16.1f, 28.1f) }, fiberCyan, 0.38f, 0.40f)
            };
            for (int p = 0; p < dataPaths.Length; p++)
            {
                GameObject go = new GameObject($"FX_ConsoleAlpha_DataPulse_{p}");
                go.transform.SetParent(fxRoot, false);
                go.transform.localScale = new Vector3(0.20f, 0.20f, 1f);

                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = orb;
                sr.sortingLayerName = "Characters";
                sr.sortingOrder = 18;
                sr.color = dataPaths[p].col;

                conduitPulses.Add(new ConduitPulse
                {
                    Transform = go.transform,
                    Renderer = sr,
                    Path = dataPaths[p].pts,
                    Progress = dataPaths[p].offset,
                    Speed = dataPaths[p].speed,
                    Color = dataPaths[p].col
                });
            }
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
            TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);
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
