using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.Entities.Drone
{
    /// <summary>
    /// Visual and audio representation of the Recon Drone.
    /// Strictly decoupled from game logic, per ARCHITECTURE_RULES.md Rule 2.
    /// Handles:
    /// - Tactical drone chassis rendering & rotor animation.
    /// - Dynamic flight banking and sinusoidal hover float.
    /// - Steerable URP Light2D spotlight cone.
    /// - Looping rotor motor hum audio with velocity pitch modulation.
    /// - Radar sweep chirp and low-battery alert audio synthesis.
    /// </summary>
    [RequireComponent(typeof(DroneController))]
    public class DroneView : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private SpriteRenderer chassisRenderer;
        [SerializeField] private Transform visualRoot;
        [SerializeField] private Light2D spotlightLight2D;
        [SerializeField] private AudioSource motorAudioSource;
        [SerializeField] private AudioSource sfxAudioSource;

        [Header("Tactical Sprites")]
        [SerializeField] private Sprite chassisSprite;
        [SerializeField] private Sprite rotorBlurSprite;
        [SerializeField] private Sprite shadowSprite;

        [Header("Ground Shadow")]
        [SerializeField] private Transform shadowRoot;
        [SerializeField] private SpriteRenderer shadowRenderer;
        [SerializeField] private Vector3 shadowOffset = new Vector3(0f, -0.32f, 0f);

        [Header("Animation Settings")]
        [SerializeField] private float hoverFrequency = 3.5f;
        [SerializeField] private float hoverAmplitude = 0.06f;
        [SerializeField] private float maxBankAngle = 8.0f;
        [SerializeField] private float rotorSpinSpeed = 1440f;

        [Header("World-Space Battery Bar")]
        [SerializeField] private Transform batteryBarRoot;
        [SerializeField] private SpriteRenderer batteryBgRenderer;
        [SerializeField] private SpriteRenderer batteryFillRenderer;
        private static Sprite cachedSolidPixel;

        private DroneController controller;
        private Rigidbody2D rb;
        private Transform[] rotorProps;
        private SpriteRenderer[] rotorRenderers;
        private Vector3 baseVisualLocalPos;
        private float lastPingTime;
        private float lastLowBatteryWarnTime;
        private Sprite proceduralDroneSprite;
        private bool hasInitializedFlightAudio;
        private bool lastFlightAudioActive;
        private int lastDroneSortOrder = int.MinValue;
        private bool lastDroneFlightLayerState;

        private void Awake()
        {
            controller = GetComponent<DroneController>();
            rb = GetComponent<Rigidbody2D>();

            // Dedicated Server safety guard (ARCHITECTURE_RULES.md Rule 2 & 4)
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                enabled = false;
                if (chassisRenderer != null) chassisRenderer.enabled = false;
                if (spotlightLight2D != null) spotlightLight2D.enabled = false;
                return;
            }

            EnsureVisualHierarchy();
            EnsureShadowHierarchy();
            EnsureAudioSources();
            EnsureChassisSprite();
            EnsureBatteryBarHierarchy();
        }

        private void EnsureShadowHierarchy()
        {
            if (shadowRoot == null)
            {
                Transform found = transform.Find("ShadowRoot");
                if (found != null)
                {
                    shadowRoot = found;
                }
                else
                {
                    GameObject sGo = new GameObject("ShadowRoot");
                    sGo.transform.SetParent(transform, false);
                    shadowRoot = sGo.transform;
                }
            }

            shadowRoot.localPosition = shadowOffset;

            if (shadowRenderer == null)
            {
                shadowRenderer = shadowRoot.GetComponent<SpriteRenderer>();
                if (shadowRenderer == null)
                {
                    shadowRenderer = shadowRoot.gameObject.AddComponent<SpriteRenderer>();
                }
            }
            shadowRenderer.sortingLayerName = "Floor";
            shadowRenderer.sortingOrder = 14;

            if (shadowSprite == null)
            {
                shadowSprite = Resources.Load<Sprite>("Drone/ReconDrone_Shadow");
            }

            if (shadowRenderer.sprite == null && shadowSprite != null)
            {
                shadowRenderer.sprite = shadowSprite;
            }
        }

        private void EnsureVisualHierarchy()
        {
            if (visualRoot == null)
            {
                Transform found = transform.Find("VisualRoot");
                if (found != null)
                {
                    visualRoot = found;
                }
                else
                {
                    GameObject vGo = new GameObject("VisualRoot");
                    vGo.transform.SetParent(transform, false);
                    visualRoot = vGo.transform;
                }
            }
            baseVisualLocalPos = visualRoot.localPosition;

            if (chassisRenderer == null)
            {
                chassisRenderer = visualRoot.GetComponent<SpriteRenderer>();
                if (chassisRenderer == null)
                {
                    chassisRenderer = visualRoot.gameObject.AddComponent<SpriteRenderer>();
                    chassisRenderer.sortingLayerName = "Characters";
                    chassisRenderer.sortingOrder = 10;
                }
            }

            Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
            if (pixelSmoothMat != null)
            {
                chassisRenderer.sharedMaterial = pixelSmoothMat;
            }

            CreateRotorProps();
            EnsureSpotlightLight2D();
        }

        private void EnsureChassisSprite()
        {
            if (chassisRenderer != null && chassisRenderer.sprite == null)
            {
                if (chassisSprite == null)
                {
                    chassisSprite = Resources.Load<Sprite>("Drone/ReconDrone_Chassis");
                }

                if (chassisSprite != null)
                {
                    chassisRenderer.sprite = chassisSprite;
                }
                else
                {
                    proceduralDroneSprite = CreateTactileDroneSprite();
                    chassisRenderer.sprite = proceduralDroneSprite;
                }
            }
        }

        private void CreateRotorProps()
        {
            rotorProps = new Transform[4];
            rotorRenderers = new SpriteRenderer[4];
            Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
            Vector2[] rotorOffsets = new Vector2[]
            {
                new Vector2(-0.25f, 0.25f),  // Front Left (aligned with ducted fan shroud)
                new Vector2(0.25f, 0.25f),   // Front Right (aligned with ducted fan shroud)
                new Vector2(-0.25f, -0.22f), // Rear Left (aligned with ducted fan shroud)
                new Vector2(0.25f, -0.22f)   // Rear Right (aligned with ducted fan shroud)
            };

            if (rotorBlurSprite == null)
            {
                rotorBlurSprite = Resources.Load<Sprite>("Drone/ReconDrone_RotorBlur");
            }

            Sprite bladeSprite = rotorBlurSprite != null ? rotorBlurSprite : CreateRotorBladeSprite();

            for (int i = 0; i < 4; i++)
            {
                string rName = $"RotorProp_{i}";
                Transform existing = visualRoot.Find(rName);
                if (existing != null)
                {
                    rotorProps[i] = existing;
                    SpriteRenderer existingSr = existing.GetComponent<SpriteRenderer>();
                    if (existingSr != null && pixelSmoothMat != null) existingSr.sharedMaterial = pixelSmoothMat;
                    rotorRenderers[i] = existingSr;
                }
                else
                {
                    GameObject propGo = new GameObject(rName);
                    propGo.transform.SetParent(visualRoot, false);
                    propGo.transform.localPosition = new Vector3(rotorOffsets[i].x, rotorOffsets[i].y, -0.05f);
                    SpriteRenderer sr = propGo.AddComponent<SpriteRenderer>();
                    sr.sprite = bladeSprite;
                    if (pixelSmoothMat != null) sr.sharedMaterial = pixelSmoothMat;
                    sr.sortingLayerName = "Characters";
                    sr.sortingOrder = 11;
                    sr.color = new Color(1f, 1f, 1f, 0.90f);
                    rotorProps[i] = propGo.transform;
                    rotorRenderers[i] = sr;
                }
            }
        }

        private void EnsureSpotlightLight2D()
        {
            if (spotlightLight2D == null)
            {
                spotlightLight2D = GetComponentInChildren<Light2D>();
                if (spotlightLight2D == null)
                {
                    Transform pivot = transform.Find("SpotlightPivot");
                    if (pivot == null)
                    {
                        GameObject pivotGo = new GameObject("SpotlightPivot");
                        pivotGo.transform.SetParent(transform, false);
                        pivot = pivotGo.transform;
                    }

                    GameObject lightGo = new GameObject("Light2D_DroneSpotlight");
                    lightGo.transform.SetParent(pivot, false);
                    spotlightLight2D = lightGo.AddComponent<Light2D>();
                    spotlightLight2D.lightType = Light2D.LightType.Point;
                    spotlightLight2D.pointLightInnerAngle = 20f;
                    spotlightLight2D.pointLightOuterAngle = 48f;
                    spotlightLight2D.pointLightInnerRadius = 0.5f;
                    spotlightLight2D.pointLightOuterRadius = 8.5f;
                    spotlightLight2D.color = new Color(0.85f, 0.95f, 1.0f, 1.0f);
                    spotlightLight2D.intensity = 1.6f;
                    spotlightLight2D.shadowsEnabled = true;
                    spotlightLight2D.shadowIntensity = 0.85f;
                    TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(spotlightLight2D);
                }
            }

            if (spotlightLight2D != null)
            {
                spotlightLight2D.shadowsEnabled = true;
                spotlightLight2D.shadowIntensity = 0.85f;
                TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(spotlightLight2D);
                spotlightLight2D.enabled = false;
            }
        }

        private void EnsureAudioSources()
        {
            if (motorAudioSource == null)
            {
                GameObject motorGo = new GameObject("Audio_MotorHum");
                motorGo.transform.SetParent(transform, false);
                motorAudioSource = motorGo.AddComponent<AudioSource>();
            }
            TheLastSignal.Core.Audio.ProceduralAudioUtility.Configure3DSource(motorAudioSource, 2.0f, 16.0f);
            motorAudioSource.loop = true;
            motorAudioSource.volume = 0.28f;
            if (motorAudioSource.clip == null) motorAudioSource.clip = DroneAudioSynthesizer.GetMotorHumClip();

            if (sfxAudioSource == null)
            {
                GameObject sfxGo = new GameObject("Audio_SFX");
                sfxGo.transform.SetParent(transform, false);
                sfxAudioSource = sfxGo.AddComponent<AudioSource>();
            }
            TheLastSignal.Core.Audio.ProceduralAudioUtility.Configure3DSource(sfxAudioSource, 2.0f, 18.0f);
            sfxAudioSource.volume = 0.55f;
        }

        private void OnEnable()
        {
            if (controller != null)
            {
                controller.OnFlightStateChanged += HandleFlightStateChanged;
                controller.OnAimChanged += HandleAimChanged;
                controller.OnBatteryChanged += HandleBatteryChanged;
                controller.OnRadarSweep += HandleRadarSweep;
                HandleFlightStateChanged(controller.IsFlightActive);
            }
        }

        private void OnDisable()
        {
            if (controller != null)
            {
                controller.OnFlightStateChanged -= HandleFlightStateChanged;
                controller.OnAimChanged -= HandleAimChanged;
                controller.OnBatteryChanged -= HandleBatteryChanged;
                controller.OnRadarSweep -= HandleRadarSweep;
            }

            if (motorAudioSource != null && motorAudioSource.isPlaying)
            {
                motorAudioSource.Stop();
            }
        }

        private void HandleFlightStateChanged(bool active)
        {
            if (visualRoot != null)
            {
                visualRoot.gameObject.SetActive(true); // Drone remains physically visible on the map at all times
                if (!active)
                {
                    visualRoot.localPosition = baseVisualLocalPos;
                    visualRoot.localRotation = Quaternion.identity;
                }
            }

            if (shadowRoot != null)
            {
                shadowRoot.localScale = Vector3.one;
                if (shadowRenderer != null)
                {
                    shadowRenderer.color = new Color(1f, 1f, 1f, active ? 0.70f : 0.35f);
                }
            }

            if (spotlightLight2D != null)
            {
                spotlightLight2D.enabled = active;
            }

            bool playTransitionSfx = hasInitializedFlightAudio && lastFlightAudioActive != active;
            hasInitializedFlightAudio = true;
            lastFlightAudioActive = active;

            if (active)
            {
                if (motorAudioSource != null && !motorAudioSource.isPlaying)
                {
                    motorAudioSource.Play();
                }

                if (playTransitionSfx && sfxAudioSource != null)
                {
                    sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetTerminalEngageClip(), 0.55f);
                }
            }
            else
            {
                if (motorAudioSource != null && motorAudioSource.isPlaying)
                {
                    motorAudioSource.Stop();
                }

                if (playTransitionSfx && sfxAudioSource != null)
                {
                    sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetTerminalDisengageClip(), 0.48f);
                }
            }
        }

        private void HandleAimChanged(float angleDegrees)
        {
            // Spotlight orientation is handled by controller's spotlightPivot
        }

        private void HandleBatteryChanged(float battery)
        {
            if (controller != null && controller.IsFlightActive && battery <= 20f)
            {
                if (Time.time - lastLowBatteryWarnTime > 3.0f)
                {
                    lastLowBatteryWarnTime = Time.time;
                    if (sfxAudioSource != null)
                    {
                        sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetLowBatteryClip(), 0.5f);
                    }
                }
            }
        }

        private void HandleRadarSweep(IReadOnlyList<RadarPingData> targets)
        {
            if (targets != null && targets.Count > 0)
            {
                if (Time.time - lastPingTime > 1.2f)
                {
                    lastPingTime = Time.time;
                    if (sfxAudioSource != null)
                    {
                        sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetRadarPingClip(), 0.45f);
                    }
                }
            }
        }

        public void PlayCollisionBumpSFX()
        {
            if (sfxAudioSource != null)
            {
                sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetCollisionBumpClip(), 0.55f);
            }
        }

        public void PlayFlashBurstSFX()
        {
            if (sfxAudioSource != null)
            {
                sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetFlashBurstClip(), 0.72f);
            }
        }

        public void PlayDoorOverrideSFX()
        {
            if (sfxAudioSource != null)
            {
                sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetDoorOverrideClip(), 0.62f);
            }
        }

        public void PlayJamGlitchSFX()
        {
            if (sfxAudioSource != null)
            {
                sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetJamGlitchClip(), 0.78f);
            }
        }

        public void PlayAccessDeniedSFX()
        {
            if (sfxAudioSource != null)
            {
                sfxAudioSource.PlayOneShot(DroneAudioSynthesizer.GetAccessDeniedClip(), 0.52f);
            }
        }

        private static Sprite GetWhitePixelSprite()
        {
            if (cachedSolidPixel == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.filterMode = FilterMode.Point;
                tex.SetPixel(0, 0, Color.white);
                tex.SetPixel(0, 1, Color.white);
                tex.SetPixel(1, 0, Color.white);
                tex.SetPixel(1, 1, Color.white);
                tex.Apply();
                cachedSolidPixel = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 1f);
            }
            return cachedSolidPixel;
        }

        private void EnsureBatteryBarHierarchy()
        {
            if (batteryBarRoot == null)
            {
                Transform found = transform.Find("WorldBatteryBar");
                if (found != null)
                {
                    batteryBarRoot = found;
                }
                else
                {
                    GameObject barGo = new GameObject("WorldBatteryBar");
                    barGo.transform.SetParent(transform, false);
                    barGo.transform.localPosition = new Vector3(0f, 0.52f, 0f);
                    batteryBarRoot = barGo.transform;
                }
            }

            Sprite whiteSprite = GetWhitePixelSprite();
            Shader unlitShader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default");
            Material unlitMat = unlitShader != null ? new Material(unlitShader) : null;

            if (batteryBgRenderer == null)
            {
                Transform bg = batteryBarRoot.Find("BatteryBg");
                if (bg == null)
                {
                    GameObject bgGo = new GameObject("BatteryBg");
                    bgGo.transform.SetParent(batteryBarRoot, false);
                    batteryBgRenderer = bgGo.AddComponent<SpriteRenderer>();
                }
                else
                {
                    batteryBgRenderer = bg.GetComponent<SpriteRenderer>();
                }
                batteryBgRenderer.sprite = whiteSprite;
                if (unlitMat != null) batteryBgRenderer.sharedMaterial = unlitMat;
                batteryBgRenderer.color = new Color(0.06f, 0.10f, 0.14f, 0.90f);
                batteryBgRenderer.sortingLayerName = "Characters";
                batteryBgRenderer.sortingOrder = 500;
                batteryBgRenderer.transform.localScale = new Vector3(0.65f, 0.08f, 1f);
                batteryBgRenderer.transform.localPosition = Vector3.zero;
            }

            if (batteryFillRenderer == null)
            {
                Transform fill = batteryBarRoot.Find("BatteryFill");
                if (fill == null)
                {
                    GameObject fillGo = new GameObject("BatteryFill");
                    fillGo.transform.SetParent(batteryBarRoot, false);
                    batteryFillRenderer = fillGo.AddComponent<SpriteRenderer>();
                }
                else
                {
                    batteryFillRenderer = fill.GetComponent<SpriteRenderer>();
                }
                batteryFillRenderer.sprite = whiteSprite;
                if (unlitMat != null) batteryFillRenderer.sharedMaterial = unlitMat;
                batteryFillRenderer.color = new Color(0.0f, 0.95f, 0.85f, 1f);
                batteryFillRenderer.sortingLayerName = "Characters";
                batteryFillRenderer.sortingOrder = 501;
            }
        }

        private void UpdateBatteryBarVisuals()
        {
            if (batteryBarRoot == null || controller == null) return;

            float batteryPct = controller.BatteryPercent;
            bool isReturning = controller.IsReturningToDock;
            bool isFlight = controller.IsFlightActive;

            // Bar is visible whenever deployed or not fully charged
            bool shouldShow = isFlight || isReturning || batteryPct < 0.99f;
            batteryBarRoot.gameObject.SetActive(shouldShow);

            if (!shouldShow || batteryFillRenderer == null) return;

            // Keep battery bar facing straight up regardless of drone bank / tilt
            batteryBarRoot.rotation = Quaternion.identity;

            float totalWidth = 0.61f;
            float fillWidth = totalWidth * Mathf.Clamp01(batteryPct);
            batteryFillRenderer.transform.localScale = new Vector3(fillWidth, 0.055f, 1f);
            batteryFillRenderer.transform.localPosition = new Vector3((-totalWidth * 0.5f) + (fillWidth * 0.5f), 0f, -0.01f);

            // Recharging at dock
            if (controller.IsAtDockStation && !isFlight && !isReturning)
            {
                float chargePulse = (Mathf.Sin(Time.time * 4f) + 1f) * 0.5f;
                batteryFillRenderer.color = Color.Lerp(new Color(0f, 0.8f, 0.6f, 1f), new Color(0.3f, 1f, 0.9f, 1f), chargePulse);
                return;
            }

            // In-flight or returning color-coding
            if (batteryPct > 0.40f)
            {
                batteryFillRenderer.color = new Color(0.0f, 0.95f, 0.85f, 1f); // Vibrant Cyan
            }
            else if (batteryPct > 0.20f)
            {
                batteryFillRenderer.color = new Color(1.0f, 0.72f, 0.12f, 1f); // Warning Amber
            }
            else
            {
                // Critical low battery: Rapid pulsing red flash (12Hz)
                float flash = (Mathf.Sin(Time.time * 12f) + 1f) * 0.5f;
                Color redLow = new Color(1.0f, 0.15f, 0.15f, 1f);
                Color redHigh = new Color(1.0f, 0.7f, 0.7f, 1f);
                batteryFillRenderer.color = Color.Lerp(redLow, redHigh, flash);
            }
        }

        private void Update()
        {
            if (controller == null) return;

            // Update world-space battery bar at all times (flying, returning, or recharging at dock)
            UpdateBatteryBarVisuals();
            UpdateTacticalStatusVisuals();

            if (!controller.IsFlightActive) return;

            // 1. Sinusoidal hover float (with slight takeoff altitude boost)
            float hoverOffset = Mathf.Sin(Time.time * hoverFrequency) * hoverAmplitude;
            if (visualRoot != null)
            {
                visualRoot.localPosition = baseVisualLocalPos + new Vector3(0f, hoverOffset + 0.15f, 0f);

                // 2. Flight banking tilt based on velocity X
                if (rb != null)
                {
                    float vx = rb.linearVelocity.x;
                    float targetBank = Mathf.Clamp(-vx * 2.2f, -maxBankAngle, maxBankAngle);
                    visualRoot.localRotation = Quaternion.Euler(0f, 0f, targetBank);

                    // 3. Motor hum pitch modulation with speed
                    if (motorAudioSource != null)
                    {
                        float speed = rb.linearVelocity.magnitude;
                        motorAudioSource.pitch = Mathf.Lerp(1.0f, 1.22f, speed / 5.0f);
                    }
                }
            }

            // 3. Dynamic ground drop shadow response to flight altitude
            if (shadowRoot != null && shadowRenderer != null)
            {
                float shadowScale = 1.0f - (hoverOffset * 0.35f);
                shadowRoot.localScale = new Vector3(shadowScale, shadowScale, 1f);
                shadowRenderer.color = new Color(1f, 1f, 1f, Mathf.Clamp01(0.70f - (hoverOffset * 0.8f)));
            }

            // 4. Spin rotor blades
            float rotorDelta = rotorSpinSpeed * Time.deltaTime;
            if (rotorProps != null)
            {
                for (int i = 0; i < rotorProps.Length; i++)
                {
                    if (rotorProps[i] != null)
                    {
                        rotorProps[i].Rotate(0f, 0f, (i % 2 == 0 ? 1f : -1f) * rotorDelta);
                    }
                }
            }
        }

        private void LateUpdate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer || chassisRenderer == null) return;

            bool isFlying = controller != null && controller.IsFlightActive;
            int nextOrder = isFlying ? 180 : (Mathf.RoundToInt(-(transform.position.y - 0.30f) * 100f) + 20);
            bool firstInit = lastDroneSortOrder == int.MinValue;

            if (!firstInit && nextOrder == lastDroneSortOrder && isFlying == lastDroneFlightLayerState) return;

            lastDroneSortOrder = nextOrder;
            lastDroneFlightLayerState = isFlying;

            string targetLayer = isFlying && SortingLayer.NameToID("OverheadUI") != 0 ? "OverheadUI" : "Characters";
            chassisRenderer.sortingLayerName = targetLayer;
            chassisRenderer.sortingOrder = nextOrder;

            if (rotorRenderers != null)
            {
                for (int i = 0; i < rotorRenderers.Length; i++)
                {
                    if (rotorRenderers[i] != null)
                    {
                        rotorRenderers[i].sortingLayerName = targetLayer;
                        rotorRenderers[i].sortingOrder = nextOrder + 1;
                    }
                }
            }
        }

        private bool hasInitialStatus;
        private bool lastJammed;
        private bool lastUvBurst;
        private bool lastFlight;

        private void UpdateTacticalStatusVisuals()
        {
            if (controller == null) return;

            bool jammed = controller.IsJammed;
            bool uvBurst = controller.IsFlashBurstActive;
            bool flight = controller.IsFlightActive;

            if (!hasInitialStatus || jammed != lastJammed || uvBurst != lastUvBurst || flight != lastFlight)
            {
                hasInitialStatus = true;
                lastJammed = jammed;
                lastUvBurst = uvBurst;
                lastFlight = flight;

                if (spotlightLight2D != null)
                {
                    spotlightLight2D.enabled = flight && !jammed;
                    if (!uvBurst)
                    {
                        spotlightLight2D.intensity = 1.6f;
                        spotlightLight2D.pointLightOuterRadius = 8.5f;
                        spotlightLight2D.pointLightOuterAngle = 48f;
                        spotlightLight2D.pointLightInnerAngle = 20f;
                        spotlightLight2D.color = new Color(0.85f, 0.95f, 1.0f, 1f);
                    }
                    else
                    {
                        spotlightLight2D.pointLightOuterRadius = 11.2f;
                        spotlightLight2D.pointLightOuterAngle = 76f;
                        spotlightLight2D.pointLightInnerAngle = 40f;
                        spotlightLight2D.color = new Color(0.55f, 0.94f, 1.0f, 1f);
                    }
                }

                if (chassisRenderer != null && !jammed)
                {
                    chassisRenderer.color = uvBurst ? new Color(0.80f, 0.98f, 1.0f, 1f) : Color.white;
                }
            }

            if (uvBurst && spotlightLight2D != null && spotlightLight2D.enabled)
            {
                float pulse = 0.88f + 0.12f * Mathf.Sin(Time.time * 28f);
                spotlightLight2D.intensity = 3.25f * pulse;
            }

            if (jammed && chassisRenderer != null)
            {
                float spark = (Mathf.Sin(Time.time * 36f) + 1f) * 0.5f;
                chassisRenderer.color = Color.Lerp(new Color(1f, 0.25f, 0.25f, 1f), new Color(1f, 0.85f, 0.4f, 1f), spark);
            }
        }

        // =====================================================================
        // PROCEDURAL PIXEL-ART TACTILE ASSETS GENERATION
        // =====================================================================

        private static Sprite CreateTactileDroneSprite()
        {
            int size = 48;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            Color clear = new Color(0, 0, 0, 0);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    tex.SetPixel(x, y, clear);
                }
            }

            Vector2 center = new Vector2(size / 2f, size / 2f);
            Color darkHull = new Color(0.12f, 0.15f, 0.20f, 1f);
            Color armorPlate = new Color(0.22f, 0.28f, 0.36f, 1f);
            Color armorHighlight = new Color(0.38f, 0.46f, 0.58f, 1f);
            Color carbonStrut = new Color(0.08f, 0.10f, 0.12f, 1f);
            Color cyanSensor = new Color(0.0f, 0.95f, 1.0f, 1f);
            Color cyanGaze = new Color(0.5f, 1.0f, 1.0f, 1f);
            Color amberNav = new Color(1.0f, 0.65f, 0.1f, 1f);
            Color redNav = new Color(1.0f, 0.2f, 0.2f, 1f);

            // 1. Draw 4 diagonal carbon arms
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center.x;
                    float dy = y - center.y;
                    if (Mathf.Abs(Mathf.Abs(dx) - Mathf.Abs(dy)) <= 2.5f && (Mathf.Abs(dx) >= 6 && Mathf.Abs(dx) <= 18))
                    {
                        tex.SetPixel(x, y, carbonStrut);
                    }
                }
            }

            // 2. Draw 4 motor nacelle pods at strut ends
            Vector2[] podCenters = new Vector2[]
            {
                new Vector2(center.x - 14, center.y + 14),
                new Vector2(center.x + 14, center.y + 14),
                new Vector2(center.x - 14, center.y - 14),
                new Vector2(center.x + 14, center.y - 14)
            };

            foreach (var pc in podCenters)
            {
                for (int y = (int)pc.y - 4; y <= (int)pc.y + 4; y++)
                {
                    for (int x = (int)pc.x - 4; x <= (int)pc.x + 4; x++)
                    {
                        float d = Vector2.Distance(new Vector2(x, y), pc);
                        if (d <= 3.8f)
                        {
                            tex.SetPixel(x, y, d <= 2.2f ? armorPlate : darkHull);
                        }
                    }
                }
            }

            // Front Nav-lights (Amber) and Rear Nav-lights (Red)
            tex.SetPixel((int)podCenters[0].x, (int)podCenters[0].y + 2, amberNav);
            tex.SetPixel((int)podCenters[1].x, (int)podCenters[1].y + 2, amberNav);
            tex.SetPixel((int)podCenters[2].x, (int)podCenters[2].y - 2, redNav);
            tex.SetPixel((int)podCenters[3].x, (int)podCenters[3].y - 2, redNav);

            // 3. Central Hexagonal Hull
            for (int y = (int)center.y - 10; y <= (int)center.y + 10; y++)
            {
                for (int x = (int)center.x - 10; x <= (int)center.x + 10; x++)
                {
                    float dx = Mathf.Abs(x - center.x);
                    float dy = Mathf.Abs(y - center.y);
                    if (dx + (dy * 0.7f) <= 9.5f)
                    {
                        Color c = armorPlate;
                        if (dx + (dy * 0.7f) >= 8.2f) c = armorHighlight;
                        else if (dy > 6f) c = darkHull;
                        tex.SetPixel(x, y, c);
                    }
                }
            }

            // 4. Central Optical Sensor Eye (glowing cyan dome)
            for (int y = (int)center.y - 4; y <= (int)center.y + 4; y++)
            {
                for (int x = (int)center.x - 4; x <= (int)center.x + 4; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), center);
                    if (d <= 3.6f)
                    {
                        tex.SetPixel(x, y, d <= 1.5f ? cyanGaze : cyanSensor);
                    }
                }
            }

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
        }

        private static Sprite CreateRotorBladeSprite()
        {
            int w = 24;
            int h = 6;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            Color c = new Color(0.8f, 0.9f, 1f, 0.75f);
            Color clear = new Color(0, 0, 0, 0);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = Mathf.Abs(x - (w / 2f));
                    float dy = Mathf.Abs(y - (h / 2f));
                    if (dx <= 10f && dy <= 1.5f)
                    {
                        tex.SetPixel(x, y, c);
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 32f);
        }
    }
}
