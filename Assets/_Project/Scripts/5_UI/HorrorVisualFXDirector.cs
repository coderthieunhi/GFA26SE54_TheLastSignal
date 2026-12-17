using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Client-side visual drama & URP Post-Processing director (strictly View layer, ARCHITECTURE_RULES.md Rule 2).
    /// Drives:
    /// 1. Global URP Volume (Vignette, Chromatic Aberration, Film Grain, Color Saturation) reacting to
    ///    The Shade's proximity, Sanity loss, Health criticality, Hit impacts, and Final Match Countdown.
    /// 2. Camera tension zoom-in around the baseline 3.3 orthographic size without fighting Drone flight.
    /// 3. World-snapped 2D URP Red Emergency Strobe Lights during Critical Power (<120s) and Phase 3 Evacuation.
    /// 4. Subtle Global Light 2D voltage flicker spikes when Station Power fluctuates (<=50% time remaining).
    /// </summary>
    public class HorrorVisualFXDirector : MonoBehaviour
    {
        public static HorrorVisualFXDirector Instance { get; private set; }

        private Volume postVolume;
        private VolumeProfile runtimeProfile;
        private Vignette vignette;
        private ChromaticAberration chromaticAberration;
        private FilmGrain filmGrain;
        private ColorAdjustments colorAdjustments;
        private Bloom bloom;
        private Tonemapping tonemapping;
        private SplitToning splitToning;

        private float terrorIntensity;
        private float terrorPulse;
        private float hitImpactTimer;
        private float hitImpactDuration = 0.42f;
        private float hitImpactPeak = 0.72f;

        private readonly List<Light2D> emergencyStrobes = new List<Light2D>(4);
        private float strobeFadeWeight;

        private Light2D globalLight2D;
        private float globalLightBaseIntensity = -1f;
        private float nextPowerFlickerTime = -1f;
        private float powerFlickerEndTime = -1f;

        private float smoothedVignette = 0.16f;
        private float smoothedChromatic = 0.02f;
        private float smoothedGrain = 0.08f;
        private float smoothedSaturation = 0f;
        private float smoothedBloom = 0.34f;
        private float zoomScaleApplied = 1f;
        private bool wasZoomActive;

        private PlayerHealth cachedLocalHealth;
        private PlayerSanityState cachedLocalSanity;
        private float nextCameraCheckTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            GetOrCreate();
        }

        public static HorrorVisualFXDirector GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null) return Instance;

            HorrorVisualFXDirector existing = FindAnyObjectByType<HorrorVisualFXDirector>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                return existing;
            }

            GameObject go = new GameObject("HorrorVisualFXDirector");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<HorrorVisualFXDirector>();
            return Instance;
        }

        public static void SetTerrorSignal(float intensity, float pulse)
        {
            if (Instance == null) return;
            Instance.terrorIntensity = Mathf.Clamp01(intensity);
            Instance.terrorPulse = Mathf.Clamp01(pulse);
        }

        public static void TriggerDamageImpact(bool enteredDowned = false)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            HorrorVisualFXDirector dir = GetOrCreate();
            if (dir == null) return;

            dir.hitImpactDuration = enteredDowned ? 0.65f : 0.40f;
            dir.hitImpactPeak = enteredDowned ? 0.92f : 0.70f;
            dir.hitImpactTimer = dir.hitImpactDuration;
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Destroy(gameObject);
                return;
            }

            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            EnsurePostProcessingVolume();
            EnsureEmergencyStrobes();
        }

        private void OnDestroy()
        {
            RestoreGlobalLight();
            if (runtimeProfile != null)
            {
                Destroy(runtimeProfile);
                runtimeProfile = null;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void EnsurePostProcessingVolume()
        {
            if (postVolume != null && runtimeProfile != null) return;

            GameObject volGo = new GameObject("HorrorPostFxVolume");
            volGo.transform.SetParent(transform, false);
            volGo.layer = 0;

            postVolume = volGo.AddComponent<Volume>();
            postVolume.isGlobal = true;
            postVolume.priority = 60f;
            postVolume.weight = 1f;

            runtimeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            runtimeProfile.name = "RuntimeHorrorPostFxProfile";

            vignette = runtimeProfile.Add<Vignette>(true);
            vignette.intensity.value = 0.16f;
            vignette.smoothness.value = 0.44f;
            vignette.color.value = Color.black;

            chromaticAberration = runtimeProfile.Add<ChromaticAberration>(true);
            chromaticAberration.intensity.value = 0.02f;

            filmGrain = runtimeProfile.Add<FilmGrain>(true);
            filmGrain.type.value = FilmGrainLookup.Medium1;
            filmGrain.intensity.value = 0.08f;
            filmGrain.response.value = 0.72f;

            colorAdjustments = runtimeProfile.Add<ColorAdjustments>(true);
            colorAdjustments.postExposure.value = 0.32f;
            colorAdjustments.saturation.value = 0f;
            colorAdjustments.contrast.value = 5f;

            tonemapping = runtimeProfile.Add<Tonemapping>(true);
            tonemapping.mode.value = TonemappingMode.ACES;

            bloom = runtimeProfile.Add<Bloom>(true);
            bloom.threshold.value = 0.92f;
            bloom.intensity.value = 0.34f;
            bloom.scatter.value = 0.62f;
            bloom.highQualityFiltering.value = true;

            splitToning = runtimeProfile.Add<SplitToning>(true);
            splitToning.shadows.value = new Color(0.44f, 0.49f, 0.55f, 1f);
            splitToning.highlights.value = new Color(0.53f, 0.51f, 0.48f, 1f);
            splitToning.balance.value = -8f;

            postVolume.sharedProfile = runtimeProfile;
        }

        private void EnsureEmergencyStrobes()
        {
            if (emergencyStrobes.Count > 0) return;

            for (int i = 0; i < 3; i++)
            {
                GameObject go = new GameObject($"EmergencyStrobeLight2D_{i}");
                go.transform.SetParent(transform, false);
                Light2D light = go.AddComponent<Light2D>();
                light.lightType = Light2D.LightType.Point;
                light.color = new Color(1.0f, 0.12f, 0.16f, 1f);
                light.intensity = 0f;
                light.pointLightOuterRadius = 8.8f;
                light.pointLightInnerRadius = 1.2f;
                light.falloffIntensity = 0.45f;
                light.volumetricEnabled = true;
                light.volumeIntensity = 0.06f;
                light.enabled = false;
                emergencyStrobes.Add(light);
            }
        }

        private void EnsureCameraPostProcessingEnabled()
        {
            if (Time.unscaledTime < nextCameraCheckTime) return;
            nextCameraCheckTime = Time.unscaledTime + 1.0f;

            UnityEngine.Camera mainCam = UnityEngine.Camera.main;
            if (mainCam != null && mainCam.TryGetComponent(out UniversalAdditionalCameraData camData))
            {
                if (!camData.renderPostProcessing)
                {
                    camData.renderPostProcessing = true;
                }
            }
        }

        private void BindLocalComponents()
        {
            PlayerController local = PlayerController.Local;
            if (local == null)
            {
                cachedLocalHealth = null;
                cachedLocalSanity = null;
                return;
            }

            if (cachedLocalHealth == null || cachedLocalHealth.gameObject != local.gameObject)
            {
                cachedLocalHealth = local.GetComponent<PlayerHealth>();
            }
            if (cachedLocalSanity == null || cachedLocalSanity.gameObject != local.gameObject)
            {
                cachedLocalSanity = local.GetComponent<PlayerSanityState>();
            }
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            EnsurePostProcessingVolume();
            EnsureCameraPostProcessingEnabled();
            BindLocalComponents();

            GameManager gm = GameManager.Instance;
            bool inMatch = gm != null
                && gm.IsPlaying
                && !RoomLobbyUI.IsLobbyVisible
                && !HUDManager.IsEndMatchVisible;

            if (hitImpactTimer > 0f)
            {
                hitImpactTimer = Mathf.Max(0f, hitImpactTimer - Time.unscaledDeltaTime);
            }
            float hitFrac = hitImpactDuration > 0.001f ? Mathf.Clamp01(hitImpactTimer / hitImpactDuration) : 0f;

            if (!inMatch || PauseMenuUI.IsPaused)
            {
                if (!inMatch)
                {
                    terrorIntensity = 0f;
                    terrorPulse = 0f;
                    hitImpactTimer = 0f;
                }

                ApplyPostFx(0.14f, 0.02f, 0.06f, 0f, Color.black, 0f);
                UpdateEmergencyStrobes(false, 0);
                UpdatePowerFlicker(false, 0);
                UpdateCameraTensionZoom(allowZoom: false, targetScale: 1f);
                return;
            }

            PlayerController local = PlayerController.Local;
            bool isMonster = local != null && local.IsMonster;
            bool isDrone = DroneController.IsLocalOperatorFlying;

            // Sanity tension (0..1)
            float sanityStress = 0f;
            if (!isMonster && cachedLocalSanity != null)
            {
                float s = Mathf.Clamp(cachedLocalSanity.Sanity, 0f, 100f);
                if (s < 70f)
                {
                    sanityStress = Mathf.Clamp01((70f - s) / 58f);
                }
            }

            // Health tension (0..1)
            float healthStress = 0f;
            bool isDowned = !isMonster && cachedLocalHealth != null && cachedLocalHealth.IsDowned;
            if (!isMonster && cachedLocalHealth != null)
            {
                if (isDowned)
                {
                    healthStress = 1f;
                }
                else
                {
                    float hpRatio = cachedLocalHealth.HealthPercent;
                    if (hpRatio < 0.55f)
                    {
                        healthStress = Mathf.Clamp01((0.55f - hpRatio) / 0.45f);
                    }
                }
            }

            // Survival clock / Evacuation escalation tier
            int tier = gm.IsEvacuating ? 3 : gm.SurvivalEscalationTier;
            float clockStress = gm.IsEvacuating ? 0.72f : (tier >= 3 ? 0.65f : (tier == 2 ? 0.42f : (tier == 1 ? 0.16f : 0f)));

            float combinedTerror = isMonster ? clockStress * 0.45f : Mathf.Max(terrorIntensity, healthStress * 0.75f, clockStress * 0.85f);
            float pulseFactor = isMonster ? 0f : terrorPulse;

            // 1. URP Post-FX targets
            float targetVig = 0.16f
                + Mathf.Clamp01(combinedTerror) * 0.24f
                + sanityStress * 0.14f
                + pulseFactor * 0.07f
                + hitFrac * 0.16f;
            targetVig = Mathf.Clamp(targetVig, 0.14f, 0.58f);

            Color vigColor = Color.Lerp(
                new Color(0.02f, 0.02f, 0.04f, 1f),
                new Color(0.28f, 0.01f, 0.03f, 1f),
                Mathf.Clamp01(Mathf.Max(healthStress, hitFrac, isDowned ? 0.9f : terrorIntensity * 0.7f)));

            float targetChroma = 0.02f
                + sanityStress * 0.26f
                + (isMonster ? 0f : terrorIntensity * 0.22f)
                + (tier >= 3 ? 0.08f : 0f)
                + hitFrac * hitImpactPeak;
            targetChroma = Mathf.Clamp(targetChroma, 0.02f, 0.92f);

            float targetGrain = Mathf.Clamp(0.08f + sanityStress * 0.24f + combinedTerror * 0.14f, 0.08f, 0.44f);
            float targetSat = -Mathf.Clamp(sanityStress * 18f + (isDowned ? 20f : healthStress * 10f), 0f, 30f);
            float targetContrast = 5f + hitFrac * 18f + (tier >= 2 ? 6f : 0f);
            bool strobesActive = gm.IsEvacuating || tier >= 2;
            float targetBloom = Mathf.Clamp(0.34f + hitFrac * 0.16f + (tier >= 3 ? 0.06f : (tier >= 2 ? 0.03f : 0f)) + (strobesActive ? 0.03f : 0f), 0.30f, 0.54f);
            Color splitShadow = Color.Lerp(
                new Color(0.44f, 0.49f, 0.55f, 1f),
                new Color(0.52f, 0.36f, 0.38f, 1f),
                Mathf.Clamp01(Mathf.Max(healthStress * 0.65f, hitFrac)));

            ApplyPostFx(targetVig, targetChroma, targetGrain, targetSat, vigColor, targetContrast, targetBloom, splitShadow);

            // 2. 2D URP Red Emergency Strobes & Power Flickers
            UpdateEmergencyStrobes(strobesActive, tier);
            UpdatePowerFlicker(tier >= 1, tier);

            // 3. Dynamic Camera Tension Zoom anchored from baseline 3.3
            bool allowZoom = !isDrone && !HUDManager.IsAnyGameplayModalOpen && local != null;
            float zoomPull = 0f;
            if (!isMonster)
            {
                zoomPull = Mathf.Max(
                    terrorIntensity * 0.065f + pulseFactor * 0.015f,
                    isDowned ? 0.06f : healthStress * 0.03f,
                    tier >= 3 ? 0.045f : (tier == 2 ? 0.025f : 0f));
                zoomPull += hitFrac * 0.045f;
            }
            else if (gm.IsEvacuating)
            {
                zoomPull = 0.025f;
            }
            float desiredZoomScale = Mathf.Clamp(1.0f - zoomPull, 0.90f, 1.0f);
            UpdateCameraTensionZoom(allowZoom, desiredZoomScale);
        }

        private void ApplyPostFx(float targetVig, float targetChroma, float targetGrain, float targetSat, Color vigColor, float targetContrast, float targetBloom = 0.34f, Color? targetSplitShadows = null)
        {
            float dt = Time.unscaledDeltaTime;
            smoothedVignette = Mathf.MoveTowards(smoothedVignette, targetVig, dt * 1.4f);
            smoothedChromatic = Mathf.MoveTowards(smoothedChromatic, targetChroma, dt * (targetChroma > smoothedChromatic ? 4.5f : 1.8f));
            smoothedGrain = Mathf.MoveTowards(smoothedGrain, targetGrain, dt * 1.1f);
            smoothedSaturation = Mathf.MoveTowards(smoothedSaturation, targetSat, dt * 32f);
            smoothedBloom = Mathf.MoveTowards(smoothedBloom, targetBloom, dt * 1.6f);

            if (vignette != null)
            {
                vignette.intensity.value = smoothedVignette;
                vignette.color.value = vigColor;
            }
            if (chromaticAberration != null)
            {
                chromaticAberration.intensity.value = smoothedChromatic;
            }
            if (filmGrain != null)
            {
                filmGrain.intensity.value = smoothedGrain;
            }
            if (colorAdjustments != null)
            {
                colorAdjustments.saturation.value = smoothedSaturation;
                colorAdjustments.contrast.value = Mathf.MoveTowards(colorAdjustments.contrast.value, targetContrast, dt * 40f);
            }
            if (bloom != null)
            {
                bloom.intensity.value = smoothedBloom;
            }
            if (splitToning != null)
            {
                splitToning.shadows.value = targetSplitShadows ?? new Color(0.44f, 0.49f, 0.55f, 1f);
            }
        }

        private void UpdateEmergencyStrobes(bool active, int tier)
        {
            EnsureEmergencyStrobes();
            strobeFadeWeight = Mathf.MoveTowards(strobeFadeWeight, active ? 1f : 0f, Time.unscaledDeltaTime * 2.2f);

            if (strobeFadeWeight <= 0.005f)
            {
                for (int i = 0; i < emergencyStrobes.Count; i++)
                {
                    if (emergencyStrobes[i] != null && emergencyStrobes[i].enabled)
                    {
                        emergencyStrobes[i].enabled = false;
                        emergencyStrobes[i].intensity = 0f;
                    }
                }
                return;
            }

            UnityEngine.Camera mainCam = UnityEngine.Camera.main;
            Vector2 centerPos = mainCam != null
                ? new Vector2(mainCam.transform.position.x, mainCam.transform.position.y)
                : Vector2.zero;

            // Snap alarm fixtures to 9m ceiling cells so red lights stay anchored in the station architecture
            float gx = Mathf.Round(centerPos.x / 9f) * 9f;
            float gy = Mathf.Round(centerPos.y / 9f) * 9f;

            Vector2[] offsets =
            {
                new Vector2(gx, gy),
                new Vector2(gx - 8.5f, gy + 4.5f),
                new Vector2(gx + 8.5f, gy - 4.5f)
            };

            float speed = tier >= 3 ? 5.2f : 3.8f;
            float peak = (tier >= 3 ? 1.18f : 0.85f) * strobeFadeWeight;

            for (int i = 0; i < emergencyStrobes.Count; i++)
            {
                Light2D light = emergencyStrobes[i];
                if (light == null) continue;

                if (!light.enabled) light.enabled = true;
                light.transform.position = new Vector3(offsets[i].x, offsets[i].y, 0f);
                float phase = Time.unscaledTime * speed + i * 2.1f;
                float wave = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(phase), 2.8f);
                light.intensity = Mathf.Lerp(0.05f, peak, wave);
            }
        }

        private void UpdatePowerFlicker(bool unstable, int tier)
        {
            if (globalLight2D == null)
            {
                Light2D[] lights = FindObjectsByType<Light2D>(FindObjectsInactive.Exclude);
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i] != null && lights[i].lightType == Light2D.LightType.Global)
                    {
                        globalLight2D = lights[i];
                        globalLightBaseIntensity = lights[i].intensity;
                        break;
                    }
                }
            }

            if (globalLight2D == null || globalLightBaseIntensity < 0f) return;

            if (!unstable)
            {
                RestoreGlobalLight();
                return;
            }

            float now = Time.unscaledTime;
            if (nextPowerFlickerTime < 0f)
            {
                nextPowerFlickerTime = now + Random.Range(4f, 9f);
            }

            if (now >= nextPowerFlickerTime)
            {
                powerFlickerEndTime = now + Random.Range(0.14f, 0.28f);
                float minInterval = tier >= 3 ? 4.5f : (tier == 2 ? 7.5f : 12.5f);
                nextPowerFlickerTime = now + Random.Range(minInterval, minInterval + 6f);
            }

            if (now < powerFlickerEndTime)
            {
                float dip = 0.74f + 0.20f * Mathf.PerlinNoise(now * 38f, 1.3f);
                globalLight2D.intensity = globalLightBaseIntensity * dip;
            }
            else if (!Mathf.Approximately(globalLight2D.intensity, globalLightBaseIntensity))
            {
                globalLight2D.intensity = globalLightBaseIntensity;
            }
        }

        private void RestoreGlobalLight()
        {
            if (globalLight2D != null && globalLightBaseIntensity >= 0f)
            {
                globalLight2D.intensity = globalLightBaseIntensity;
            }
            nextPowerFlickerTime = -1f;
            powerFlickerEndTime = -1f;
        }

        private void UpdateCameraTensionZoom(bool allowZoom, float targetScale)
        {
            CameraFollow camFollow = CameraFollow.Instance;
            if (camFollow == null) return;

            if (!allowZoom || targetScale >= 0.999f)
            {
                if (wasZoomActive)
                {
                    wasZoomActive = false;
                    zoomScaleApplied = 1f;
                    camFollow.ResetOrthoSize(0.50f);
                }
                return;
            }

            if (Mathf.Abs(zoomScaleApplied - targetScale) > 0.004f || !wasZoomActive)
            {
                wasZoomActive = true;
                zoomScaleApplied = targetScale;
                camFollow.SetZoomScale(targetScale, 0.42f);
            }
        }
    }
}
