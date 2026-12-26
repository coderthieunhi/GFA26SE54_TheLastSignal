using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems.Lighting;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Client-side visual drama & URP Post-Processing director (strictly View layer, ARCHITECTURE_RULES.md Rule 2).
    /// Drives:
    /// 1. Global URP Volume (Vignette, Chromatic Aberration, Film Grain, ACES, Bloom, Dynamic Sector SplitToning)
    ///    reacting to The Shade's proximity, Sanity loss, Health criticality, Hit impacts, Sector mood, and Evacuation.
    /// 2. Full-screen HorrorSignalOverlay shader canvas (VHS glitch, scanlines, corner veins, breath condensation, visor claw slash).
    /// 3. Rotating 360-degree shadow-casting 2D URP Red Emergency Beacons during Critical Power (<120s) and Phase 3 Evacuation.
    /// 4. Camera trauma roll, shake, solo-only micro hit-stop, and tension zoom around the baseline 3.3 orthographic size.
    /// </summary>
    public class HorrorVisualFXDirector : MonoBehaviour
    {
        public static HorrorVisualFXDirector Instance { get; private set; }

        private static readonly int PropGlitch = Shader.PropertyToID("_GlitchIntensity");
        private static readonly int PropScanlines = Shader.PropertyToID("_ScanlineIntensity");
        private static readonly int PropVeins = Shader.PropertyToID("_VeinIntensity");
        private static readonly int PropPulse = Shader.PropertyToID("_Pulse");
        private static readonly int PropBreathFog = Shader.PropertyToID("_BreathFog");
        private static readonly int PropSlashProgress = Shader.PropertyToID("_SlashProgress");
        private static readonly int PropSlashAngle = Shader.PropertyToID("_SlashAngle");
        private static readonly int PropUnscaledTime = Shader.PropertyToID("_UnscaledTime");

        private Volume postVolume;
        private VolumeProfile runtimeProfile;
        private Vignette vignette;
        private ChromaticAberration chromaticAberration;
        private FilmGrain filmGrain;
        private ColorAdjustments colorAdjustments;
        private Bloom bloom;
        private Tonemapping tonemapping;
        private SplitToning splitToning;

        private Canvas overlayCanvas;
        private RawImage overlayImage;
        private Material overlayMatInstance;

        private float terrorIntensity;
        private float terrorPulse;
        private float hitImpactTimer;
        private float hitImpactDuration = 0.42f;
        private float hitImpactPeak = 0.72f;
        private float slashTimer;
        private float slashDuration = 0.68f;
        private float slashAngleRad = -0.55f;

        private float hitStopRemaining;
        private bool hitStopActive;

        private readonly List<Light2D> emergencyStrobes = new List<Light2D>(4);
        private float strobeFadeWeight;

        private Light2D globalLight2D;
        private float globalLightBaseIntensity = -1f;
        private float nextPowerFlickerTime = -1f;
        private float powerFlickerEndTime = -1f;
        private bool isPowerFlickerActive;

        private float smoothedVignette = 0.16f;
        private float smoothedChromatic = 0.02f;
        private float smoothedGrain = 0.08f;
        private float smoothedSaturation = 0f;
        private float smoothedContrast = 10f;
        private float smoothedBloom = 0.34f;
        private Color smoothedSplitShadow = new Color(0.38f, 0.46f, 0.54f, 1f);
        private Color smoothedSplitHighlight = new Color(0.54f, 0.51f, 0.47f, 1f);
        private float zoomScaleApplied = 1f;
        private bool wasZoomActive;

        private PlayerHealth cachedLocalHealth;
        private PlayerSanityState cachedLocalSanity;
        private PlayerStamina cachedLocalStamina;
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

            dir.slashDuration = enteredDowned ? 0.85f : 0.68f;
            dir.slashTimer = dir.slashDuration;
            dir.slashAngleRad = Random.Range(-0.78f, -0.32f) * (Random.value >= 0.5f ? 1f : -1f);

            CameraFollow.Shake(enteredDowned ? 0.32f : 0.18f, enteredDowned ? 0.22f : 0.13f);
            CameraFollow.TraumaRoll(enteredDowned ? 6.2f : 3.8f, enteredDowned ? 0.55f : 0.36f);

            // Solo-only micro hit-stop (never pause Time.timeScale during active multiplayer sessions)
            bool isNetworkListening = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (!isNetworkListening && !PauseMenuUI.IsPaused)
            {
                dir.hitStopActive = true;
                dir.hitStopRemaining = 0.045f;
                Time.timeScale = 0.08f;
            }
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
            EnsureSignalOverlayCanvas();
            EnsureEmergencyStrobes();
        }

        private void OnDisable()
        {
            EndHitStopIfActive();
        }

        private void OnDestroy()
        {
            EndHitStopIfActive();
            RestoreGlobalLight();
            if (overlayMatInstance != null)
            {
                Destroy(overlayMatInstance);
                overlayMatInstance = null;
            }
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

        private void EndHitStopIfActive()
        {
            if (!hitStopActive) return;
            hitStopActive = false;
            hitStopRemaining = 0f;
            if (!PauseMenuUI.IsPaused && Mathf.Approximately(Time.timeScale, 0.08f))
            {
                Time.timeScale = 1f;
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
            colorAdjustments.postExposure.value = 0.24f;
            colorAdjustments.saturation.value = 0f;
            colorAdjustments.contrast.value = 10f;

            tonemapping = runtimeProfile.Add<Tonemapping>(true);
            tonemapping.mode.value = TonemappingMode.ACES;

            bloom = runtimeProfile.Add<Bloom>(true);
            bloom.threshold.value = 0.90f;
            bloom.intensity.value = 0.34f;
            bloom.scatter.value = 0.62f;
            bloom.highQualityFiltering.value = true;

            splitToning = runtimeProfile.Add<SplitToning>(true);
            splitToning.shadows.value = smoothedSplitShadow;
            splitToning.highlights.value = smoothedSplitHighlight;
            splitToning.balance.value = -10f;

            postVolume.sharedProfile = runtimeProfile;
        }

        private void EnsureSignalOverlayCanvas()
        {
            if (overlayCanvas != null) return;

            Material templateMat = Resources.Load<Material>("Materials/M_UI_HorrorSignalOverlay");
            if (templateMat == null || templateMat.shader == null || templateMat.shader.name == "Hidden/InternalErrorShader")
            {
                return;
            }

            overlayMatInstance = new Material(templateMat)
            {
                name = "Runtime_HorrorSignalOverlay_Mat",
                hideFlags = HideFlags.HideAndDontSave
            };

            GameObject canvasGo = new GameObject("HorrorSignalOverlayCanvas", typeof(Canvas), typeof(CanvasScaler));
            canvasGo.transform.SetParent(transform, false);
            overlayCanvas = canvasGo.GetComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = 175; // Below PauseMenuUI (185) and ShadeTerrorHUD (210)

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            GameObject imgGo = new GameObject("HorrorSignalRawImage", typeof(RectTransform), typeof(RawImage));
            imgGo.transform.SetParent(canvasGo.transform, false);
            RectTransform rt = imgGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            overlayImage = imgGo.GetComponent<RawImage>();
            overlayImage.color = Color.white;
            overlayImage.material = overlayMatInstance;
            overlayImage.raycastTarget = false;
            overlayImage.enabled = false;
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
                light.pointLightOuterRadius = 10.5f;
                light.pointLightInnerRadius = 0.8f;
                light.pointLightOuterAngle = 64f;
                light.pointLightInnerAngle = 22f;
                light.falloffIntensity = 0.52f;
                light.shadowsEnabled = true;
                light.shadowIntensity = 0.86f;
                light.volumetricEnabled = true;
                light.volumeIntensity = 0.095f;
                light.volumetricShadowsEnabled = true;
                light.shadowVolumeIntensity = 0.85f;
                RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);
                RuntimeLight2DUtility.EnableFastNormalMaps(light, 0.85f);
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
                cachedLocalStamina = null;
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
            if (cachedLocalStamina == null || cachedLocalStamina.gameObject != local.gameObject)
            {
                cachedLocalStamina = local.GetComponent<PlayerStamina>();
            }
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            if (hitStopActive)
            {
                hitStopRemaining -= Time.unscaledDeltaTime;
                if (hitStopRemaining <= 0f || PauseMenuUI.IsPaused)
                {
                    EndHitStopIfActive();
                }
            }

            EnsurePostProcessingVolume();
            if (overlayCanvas == null) EnsureSignalOverlayCanvas();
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

            if (slashTimer > 0f)
            {
                slashTimer = Mathf.Max(0f, slashTimer - Time.unscaledDeltaTime);
            }
            float slashFrac = slashDuration > 0.001f ? Mathf.Clamp01(slashTimer / slashDuration) : 0f;

            if (!inMatch || PauseMenuUI.IsPaused)
            {
                if (!inMatch)
                {
                    terrorIntensity = 0f;
                    terrorPulse = 0f;
                    hitImpactTimer = 0f;
                    slashTimer = 0f;
                    EndHitStopIfActive();
                }

                ApplyPostFx(0.14f, 0.02f, 0.06f, 0f, Color.black, 5f, 0.34f,
                    new Color(0.44f, 0.49f, 0.55f, 1f), new Color(0.53f, 0.51f, 0.48f, 1f));
                UpdateSignalOverlay(false, 0f, 0f, 0f, 0f, 0f, 0f);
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

            // Stamina fatigue for breath condensation
            float staminaStress = 0f;
            if (!isMonster && cachedLocalStamina != null && cachedLocalStamina.MaxStamina > 0.01f)
            {
                float stRatio = cachedLocalStamina.CurrentStamina / cachedLocalStamina.MaxStamina;
                if (stRatio < 0.35f)
                {
                    staminaStress = Mathf.Clamp01((0.35f - stRatio) / 0.35f);
                }
            }

            // Survival clock / Evacuation escalation tier
            int tier = gm.IsEvacuating ? 3 : gm.SurvivalEscalationTier;
            float clockStress = gm.IsEvacuating ? 0.72f : (tier >= 3 ? 0.65f : (tier == 2 ? 0.42f : (tier == 1 ? 0.16f : 0f)));

            float combinedTerror = isMonster ? clockStress * 0.45f : Mathf.Max(terrorIntensity, healthStress * 0.75f, clockStress * 0.85f);
            float pulseFactor = isMonster ? 0f : terrorPulse;

            // 1. Dynamic Sector Color Grading (chiaroscuro mood per wing + Evacuation bleach)
            UnityEngine.Camera mainCam = UnityEngine.Camera.main;
            Vector2 camPos = mainCam != null ? (Vector2)mainCam.transform.position : Vector2.zero;
            ResolveSectorMood(camPos, out Color sectorShadow, out Color sectorHighlight, out float sectorSat, out float sectorContrast);

            if (gm.IsEvacuating)
            {
                sectorSat -= 16f;
                sectorContrast += 6f;
                sectorShadow = Color.Lerp(sectorShadow, new Color(0.52f, 0.30f, 0.32f, 1f), 0.70f);
                sectorHighlight = Color.Lerp(sectorHighlight, new Color(0.62f, 0.38f, 0.36f, 1f), 0.55f);
            }

            // 2. URP Post-FX targets
            float targetVig = 0.18f
                + Mathf.Clamp01(combinedTerror) * 0.24f
                + sanityStress * 0.14f
                + pulseFactor * 0.07f
                + hitFrac * 0.16f;
            targetVig = Mathf.Clamp(targetVig, 0.16f, 0.60f);

            Color vigColor = Color.Lerp(
                new Color(0.01f, 0.015f, 0.025f, 1f),
                new Color(0.28f, 0.01f, 0.03f, 1f),
                Mathf.Clamp01(Mathf.Max(healthStress, hitFrac, isDowned ? 0.9f : terrorIntensity * 0.7f)));

            float targetChroma = 0.02f
                + sanityStress * 0.26f
                + (isMonster ? 0f : terrorIntensity * 0.22f)
                + (tier >= 3 ? 0.08f : 0f)
                + hitFrac * hitImpactPeak;
            targetChroma = Mathf.Clamp(targetChroma, 0.02f, 0.92f);

            float targetGrain = Mathf.Clamp(0.09f + sanityStress * 0.24f + combinedTerror * 0.14f, 0.09f, 0.44f);
            float targetSat = Mathf.Clamp(sectorSat - sanityStress * 18f - (isDowned ? 20f : healthStress * 10f), -48f, 15f);
            float targetContrast = Mathf.Clamp(sectorContrast + hitFrac * 18f + (tier >= 2 ? 4f : 0f), 6f, 34f);
            bool strobesActive = gm.IsEvacuating || tier >= 2;
            float targetBloom = Mathf.Clamp(0.36f + hitFrac * 0.16f + (tier >= 3 ? 0.06f : (tier >= 2 ? 0.03f : 0f)) + (strobesActive ? 0.03f : 0f), 0.30f, 0.56f);

            Color splitShadow = Color.Lerp(
                sectorShadow,
                new Color(0.54f, 0.32f, 0.34f, 1f),
                Mathf.Clamp01(Mathf.Max(healthStress * 0.65f, hitFrac)));

            ApplyPostFx(targetVig, targetChroma, targetGrain, targetSat, vigColor, targetContrast, targetBloom, splitShadow, sectorHighlight);

            // 3. Rotating 360-degree 2D URP Red Emergency Beacons & Power Flickers
            UpdatePowerFlicker(tier >= 1, tier);
            UpdateEmergencyStrobes(strobesActive, tier);

            // 4. Procedural Horror Signal / Visor / Veins / Claw Slash Shader Overlay
            float modalScale = HUDManager.IsAnyGameplayModalOpen ? 0.40f : 1.0f;
            float proxGlitch = (!isMonster && terrorIntensity > 0.45f) ? Mathf.Clamp01((terrorIntensity - 0.45f) / 0.55f) * 0.65f : 0f;
            float glitch = Mathf.Clamp01(hitFrac * 0.85f + proxGlitch + (isPowerFlickerActive ? 0.35f : 0f) + sanityStress * 0.45f) * modalScale;
            float scanlines = (0.025f + combinedTerror * 0.045f + sanityStress * 0.03f) * modalScale;
            float veins = isMonster ? 0f : Mathf.Clamp01(Mathf.Max(healthStress, isDowned ? 1f : 0f, hitFrac * 0.9f, sanityStress > 0.4f ? (sanityStress - 0.4f) * 1.1f : 0f));
            float breathFog = isMonster ? 0f : Mathf.Clamp01(Mathf.Max(staminaStress * 0.85f, combinedTerror * 0.45f)) * modalScale;
            UpdateSignalOverlay(true, glitch, scanlines, veins, pulseFactor, breathFog, slashFrac);

            // 5. Dynamic Camera Tension Zoom anchored from baseline 3.3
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

        private static void ResolveSectorMood(Vector2 pos, out Color shadowCol, out Color highlightCol, out float satOffset, out float contrast)
        {
            // Xeno-Bio Archive: bioluminescent teal/violet abyss
            if (pos.x < -4f && pos.y < -34f)
            {
                shadowCol = new Color(0.36f, 0.46f, 0.54f, 1f);
                highlightCol = new Color(0.49f, 0.54f, 0.56f, 1f);
                satOffset = 4f;
                contrast = 13f;
                return;
            }

            // Reactor Core / Power Relay: suffocating industrial rust/amber
            if (pos.x > 4f && pos.y < -34f)
            {
                shadowCol = new Color(0.44f, 0.40f, 0.36f, 1f);
                highlightCol = new Color(0.58f, 0.49f, 0.40f, 1f);
                satOffset = 2f;
                contrast = 14f;
                return;
            }

            // MedBay: cold sterile surgical cyan-slate
            if (pos.x < -8f && pos.y > 19f)
            {
                shadowCol = new Color(0.34f, 0.48f, 0.54f, 1f);
                highlightCol = new Color(0.50f, 0.56f, 0.58f, 1f);
                satOffset = -4f;
                contrast = 12f;
                return;
            }

            // Crew Quarters & Mess Hall: aged amber-teal contrast
            if (pos.y > 35f || (pos.x < -6f && pos.y > -10f && pos.y < 6f))
            {
                shadowCol = new Color(0.38f, 0.44f, 0.50f, 1f);
                highlightCol = new Color(0.56f, 0.51f, 0.44f, 1f);
                satOffset = 0f;
                contrast = 10f;
                return;
            }

            // Default Corridors / Node A / Node B / Airlock / Cargo Hold: Abyssal Teal-Black Chiaroscuro
            shadowCol = new Color(0.36f, 0.44f, 0.52f, 1f);
            highlightCol = new Color(0.53f, 0.51f, 0.48f, 1f);
            satOffset = -2f;
            contrast = 11f;
        }

        private void UpdateSignalOverlay(bool visible, float glitch, float scanlines, float veins, float pulse, float breathFog, float slash)
        {
            if (overlayImage == null || overlayMatInstance == null) return;

            if (overlayImage.enabled != visible)
            {
                overlayImage.enabled = visible;
            }
            if (!visible) return;

            overlayMatInstance.SetFloat(PropUnscaledTime, Time.unscaledTime);
            overlayMatInstance.SetFloat(PropGlitch, glitch);
            overlayMatInstance.SetFloat(PropScanlines, scanlines);
            overlayMatInstance.SetFloat(PropVeins, veins);
            overlayMatInstance.SetFloat(PropPulse, pulse);
            overlayMatInstance.SetFloat(PropBreathFog, breathFog);
            overlayMatInstance.SetFloat(PropSlashProgress, slash);
            overlayMatInstance.SetFloat(PropSlashAngle, slashAngleRad);
        }

        private void ApplyPostFx(
            float targetVig,
            float targetChroma,
            float targetGrain,
            float targetSat,
            Color vigColor,
            float targetContrast,
            float targetBloom,
            Color targetSplitShadows,
            Color targetSplitHighlights)
        {
            float dt = Time.unscaledDeltaTime;
            smoothedVignette = Mathf.MoveTowards(smoothedVignette, targetVig, dt * 1.4f);
            smoothedChromatic = Mathf.MoveTowards(smoothedChromatic, targetChroma, dt * (targetChroma > smoothedChromatic ? 4.5f : 1.8f));
            smoothedGrain = Mathf.MoveTowards(smoothedGrain, targetGrain, dt * 1.1f);
            smoothedSaturation = Mathf.MoveTowards(smoothedSaturation, targetSat, dt * 26f);
            smoothedContrast = Mathf.MoveTowards(smoothedContrast, targetContrast, dt * 32f);
            smoothedBloom = Mathf.MoveTowards(smoothedBloom, targetBloom, dt * 1.6f);
            smoothedSplitShadow = Color.Lerp(smoothedSplitShadow, targetSplitShadows, Mathf.Min(1f, dt * 2.2f));
            smoothedSplitHighlight = Color.Lerp(smoothedSplitHighlight, targetSplitHighlights, Mathf.Min(1f, dt * 2.2f));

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
                colorAdjustments.contrast.value = smoothedContrast;
            }
            if (bloom != null)
            {
                bloom.intensity.value = smoothedBloom;
            }
            if (splitToning != null)
            {
                splitToning.shadows.value = smoothedSplitShadow;
                splitToning.highlights.value = smoothedSplitHighlight;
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

            // Snap alarm fixtures to 9m ceiling cells so rotating beacons stay anchored in the architecture
            float gx = Mathf.Round(centerPos.x / 9f) * 9f;
            float gy = Mathf.Round(centerPos.y / 9f) * 9f;

            Vector2[] offsets =
            {
                new Vector2(gx, gy),
                new Vector2(gx - 8.5f, gy + 4.5f),
                new Vector2(gx + 8.5f, gy - 4.5f)
            };

            float rotSpeed = tier >= 3 ? 190f : 125f;
            float peak = (tier >= 3 ? 1.48f : 1.12f) * strobeFadeWeight;

            for (int i = 0; i < emergencyStrobes.Count; i++)
            {
                Light2D light = emergencyStrobes[i];
                if (light == null) continue;

                if (!light.enabled) light.enabled = true;
                light.transform.position = new Vector3(offsets[i].x, offsets[i].y, 0f);
                light.transform.rotation = Quaternion.Euler(0f, 0f, Time.unscaledTime * rotSpeed + i * 120f);
                float pulse = 0.72f + 0.28f * Mathf.Pow(0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5.2f + i * 1.8f), 2.0f);
                light.intensity = peak * pulse;
            }
        }

        private void UpdatePowerFlicker(bool unstable, int tier)
        {
            isPowerFlickerActive = false;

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
                isPowerFlickerActive = true;
                float dip = 0.72f + 0.20f * Mathf.PerlinNoise(now * 38f, 1.3f);
                globalLight2D.intensity = globalLightBaseIntensity * dip;
            }
            else if (!Mathf.Approximately(globalLight2D.intensity, globalLightBaseIntensity))
            {
                globalLight2D.intensity = globalLightBaseIntensity;
            }
        }

        private void RestoreGlobalLight()
        {
            isPowerFlickerActive = false;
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
