using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.Juice
{
    /// <summary>
    /// Animates the Nuclear Gyro-Reactor v2 centerpiece: counter-rotating heavy rings,
    /// dual-layer fissile bomb core heartbeat, expanding shockwaves, Cherenkov pit illumination,
    /// and overdrive surge when ReactorCoreConsole activates.
    /// </summary>
    public class ReactorCoreVisualController : MonoBehaviour
    {
        [Header("Gyro & Bomb Layers")]
        [SerializeField] private Transform outerRing;
        [SerializeField] private Transform innerRing;
        [SerializeField] private Transform coreSphere;
        [SerializeField] private Transform coreSingularity;
        [SerializeField] private Transform arcOverlay;
        [SerializeField] private Transform shockwaveRing;

        [Header("Renderers & Linked Systems")]
        [SerializeField] private SpriteRenderer coreRenderer;
        [SerializeField] private SpriteRenderer singularityRenderer;
        [SerializeField] private SpriteRenderer arcRenderer;
        [SerializeField] private SpriteRenderer shockwaveRenderer;
        [SerializeField] private ReactorCoreConsole reactorConsole;
        [SerializeField] private PulsingLight2D corePulseLight;
        [SerializeField] private FlickeringLight arcFlickerLight;
        [SerializeField] private Light2D abyssCherenkovLight;
        [SerializeField] private ParticleSystem coreSparks;
        [SerializeField] private ParticleSystem[] steamVentNozzles;

        [Header("Room Spotlight & Overdrive Sync")]
        [SerializeField] private Light2D roomAmbientLight;
        [SerializeField] private Light2D wallAlarmBeaconLight;
        [SerializeField] private Light2D[] towerLights;
        [SerializeField] private float idleAmbientIntensity = 0.28f;
        [SerializeField] private float activatedAmbientIntensity = 0.38f;
        [SerializeField] private Color idleAmbientColor = new Color(0.12f, 0.20f, 0.34f, 1f);
        [SerializeField] private Color activatedAmbientColor = new Color(0.28f, 0.14f, 0.18f, 1f);
        [SerializeField] private float idleBeaconMin = 0.28f;
        [SerializeField] private float idleBeaconMax = 0.48f;
        [SerializeField] private float activatedBeaconMin = 0.45f;
        [SerializeField] private float activatedBeaconMax = 1.65f;
        [SerializeField] private float idleTowerIntensity = 0.30f;
        [SerializeField] private float activatedTowerIntensity = 0.22f;

        [Header("Rotation Speeds (deg/s)")]
        [SerializeField] private float outerIdleSpeed = -22f;
        [SerializeField] private float outerActivatedSpeed = -110f;
        [SerializeField] private float innerIdleSpeed = 48f;
        [SerializeField] private float innerActivatedSpeed = 195f;
        [SerializeField] private float coreIdleSpinSpeed = 28f;
        [SerializeField] private float coreActivatedSpinSpeed = 145f;
        [SerializeField] private float singularityIdleSpinSpeed = -58f;
        [SerializeField] private float singularityActivatedSpinSpeed = -260f;
        [SerializeField] private float arcIdleSpinSpeed = -48f;
        [SerializeField] private float arcActivatedSpinSpeed = -215f;

        [Header("Nuclear Heartbeat & Shockwave")]
        [SerializeField] private float smoothBlendSpeed = 2.6f;
        [SerializeField] private float heartbeatHzIdle = 0.85f;
        [SerializeField] private float heartbeatHzActivated = 2.15f;
        [SerializeField] private float coreScaleAmplitudeIdle = 0.055f;
        [SerializeField] private float coreScaleAmplitudeActivated = 0.145f;
        [SerializeField] private float wobbleAmplitudeIdle = 0.012f;
        [SerializeField] private float wobbleAmplitudeActivated = 0.042f;
        [SerializeField] private float shockwaveMinScale = 0.28f;
        [SerializeField] private float shockwaveMaxScale = 1.48f;

        [Header("Light & Particle Overdrive")]
        [SerializeField] private float idlePulseMin = 0.90f;
        [SerializeField] private float idlePulseMax = 1.65f;
        [SerializeField] private float idlePulseSpeed = 4.5f;
        [SerializeField] private float activatedPulseMin = 1.25f;
        [SerializeField] private float activatedPulseMax = 2.55f;
        [SerializeField] private float activatedPulseSpeed = 11.5f;
        [SerializeField] private float idleSparkRate = 9f;
        [SerializeField] private float activatedSparkRate = 36f;
        [SerializeField] private float idleSteamRate = 3f;
        [SerializeField] private float activatedSteamRate = 12f;
        [SerializeField] private float idleFlickerChance = 0.18f;
        [SerializeField] private float activatedFlickerChance = 0.48f;
        [SerializeField] private float idleFlickerMin = 0.25f;
        [SerializeField] private float idleFlickerMax = 1.05f;
        [SerializeField] private float activatedFlickerMin = 0.55f;
        [SerializeField] private float activatedFlickerMax = 1.85f;

        [Header("Color Grading")]
        [SerializeField] private Color idleCoreColor = Color.white;
        [SerializeField] private Color activatedCoreColor = new Color(1f, 0.88f, 0.76f, 1f);
        [SerializeField] private Color idleSingularityColor = Color.white;
        [SerializeField] private Color activatedSingularityColor = new Color(0.86f, 0.99f, 1f, 1f);
        [SerializeField] private Color activatedLightColor = new Color(1f, 0.52f, 0.20f, 1f);
        [SerializeField] private Color idleArcColor = new Color(0.70f, 0.95f, 1f, 0.84f);
        [SerializeField] private Color activatedArcColor = new Color(0.92f, 1f, 1f, 1f);

        private float _activationBlend;
        private float _beatPhase;
        private bool _wasActivated;
        private bool _meltdownBurstTriggered;
        private Vector3 _coreBaseLocalPos;
        private Vector3 _coreBaseLocalScale = Vector3.one;
        private Vector3 _singularityBaseLocalPos;
        private Vector3 _singularityBaseLocalScale = Vector3.one;
        private bool _hasCachedTransforms;
        private Light2D _coreLight2D;
        private Color _coreLightBaseColor = new Color(1f, 0.54f, 0.22f, 1f);
        private float _abyssLightBaseIntensity = 0.95f;

        private void Awake()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }
            CacheReferences();
        }

        private void OnEnable()
        {
            CacheReferences();
            ApplyOverdriveState(0f, 0f);
        }

        private void Update()
        {
            bool isActivated = reactorConsole != null && reactorConsole.IsActivated;
            HandleActivationTransitions(isActivated);

            float targetBlend = isActivated ? 1f : 0f;
            _activationBlend = Mathf.MoveTowards(_activationBlend, targetBlend, Time.deltaTime * smoothBlendSpeed);

            float beatHz = Mathf.Lerp(heartbeatHzIdle, heartbeatHzActivated, _activationBlend);
            _beatPhase = Mathf.Repeat(_beatPhase + Time.deltaTime * beatHz, 1f);
            float beatPulse = EvaluateNuclearHeartbeat(_beatPhase);

            UpdateRotations(Time.deltaTime, _activationBlend);
            UpdateCoreHeartbeat(Time.time, beatPulse, _activationBlend);
            UpdateShockwave(_beatPhase, _activationBlend);
            ApplyOverdriveState(_activationBlend, beatPulse);
        }

        private void HandleActivationTransitions(bool isActivated)
        {
            if (isActivated && !_wasActivated)
            {
                CameraFollow.Shake(0.45f, 0.16f);
                if (coreSparks != null)
                {
                    coreSparks.Emit(18);
                }
            }
            else if (!isActivated)
            {
                _meltdownBurstTriggered = false;
            }
            _wasActivated = isActivated;

            if (isActivated && !_meltdownBurstTriggered && GameManager.Instance != null)
            {
                GameSessionState state = GameManager.Instance.CurrentState;
                if (state == GameSessionState.Lose || state == GameSessionState.GameOver)
                {
                    _meltdownBurstTriggered = true;
                    CameraFollow.Shake(1.10f, 0.48f);
                    if (coreSparks != null)
                    {
                        coreSparks.Emit(48);
                    }
                }
            }
        }

        private void CacheReferences()
        {
            if (reactorConsole == null)
            {
                reactorConsole = FindAnyObjectByType<ReactorCoreConsole>();
            }

            if (coreSphere != null && !_hasCachedTransforms)
            {
                _coreBaseLocalPos = coreSphere.localPosition;
                _coreBaseLocalScale = coreSphere.localScale;
                if (coreSingularity != null)
                {
                    _singularityBaseLocalPos = coreSingularity.localPosition;
                    _singularityBaseLocalScale = coreSingularity.localScale;
                }
                _hasCachedTransforms = true;
            }

            if (corePulseLight != null && _coreLight2D == null)
            {
                _coreLight2D = corePulseLight.GetComponent<Light2D>();
                if (_coreLight2D != null)
                {
                    _coreLightBaseColor = _coreLight2D.color;
                }
            }

            if (abyssCherenkovLight != null)
            {
                _abyssLightBaseIntensity = abyssCherenkovLight.intensity;
            }
        }

        /// <summary>
        /// Produces a sharp double-thump nuclear fission pulse per cycle (lub-DUB... pause).
        /// </summary>
        private static float EvaluateNuclearHeartbeat(float phase)
        {
            float primary = Mathf.Exp(-Mathf.Pow((phase - 0.14f) / 0.065f, 2f));
            float secondary = 0.65f * Mathf.Exp(-Mathf.Pow((phase - 0.30f) / 0.055f, 2f));
            return Mathf.Clamp01(primary + secondary);
        }

        private void UpdateRotations(float dt, float blend)
        {
            if (outerRing != null)
            {
                outerRing.Rotate(0f, 0f, Mathf.Lerp(outerIdleSpeed, outerActivatedSpeed, blend) * dt);
            }

            if (innerRing != null)
            {
                innerRing.Rotate(0f, 0f, Mathf.Lerp(innerIdleSpeed, innerActivatedSpeed, blend) * dt);
            }

            if (coreSphere != null)
            {
                coreSphere.Rotate(0f, 0f, Mathf.Lerp(coreIdleSpinSpeed, coreActivatedSpinSpeed, blend) * dt);
            }

            if (coreSingularity != null)
            {
                coreSingularity.Rotate(0f, 0f, Mathf.Lerp(singularityIdleSpinSpeed, singularityActivatedSpinSpeed, blend) * dt);
            }

            if (arcOverlay != null)
            {
                arcOverlay.Rotate(0f, 0f, Mathf.Lerp(arcIdleSpinSpeed, arcActivatedSpinSpeed, blend) * dt);
            }
        }

        private void UpdateCoreHeartbeat(float time, float beatPulse, float blend)
        {
            if (!_hasCachedTransforms)
            {
                return;
            }

            float scaleAmp = Mathf.Lerp(coreScaleAmplitudeIdle, coreScaleAmplitudeActivated, blend);
            float wobbleAmp = Mathf.Lerp(wobbleAmplitudeIdle, wobbleAmplitudeActivated, blend);
            float tremorFreq = Mathf.Lerp(14f, 34f, blend);

            float wx = Mathf.Sin(time * tremorFreq * 1.7f) * wobbleAmp * (0.4f + beatPulse);
            float wy = Mathf.Cos(time * tremorFreq * 2.3f) * wobbleAmp * (0.4f + beatPulse);
            Vector3 tremorOffset = new Vector3(wx, wy, 0f);

            if (coreSphere != null)
            {
                coreSphere.localScale = _coreBaseLocalScale * (1f + beatPulse * scaleAmp);
                coreSphere.localPosition = _coreBaseLocalPos + tremorOffset;
            }

            if (coreSingularity != null)
            {
                coreSingularity.localScale = _singularityBaseLocalScale * (1f + beatPulse * scaleAmp * 1.45f);
                coreSingularity.localPosition = _singularityBaseLocalPos - tremorOffset * 0.5f;
            }
        }

        private void UpdateShockwave(float phase, float blend)
        {
            if (shockwaveRing == null || shockwaveRenderer == null)
            {
                return;
            }

            float waveT = Mathf.Clamp01((phase - 0.08f) / 0.68f);
            float eased = 1f - Mathf.Pow(1f - waveT, 2.2f);
            float scale = Mathf.Lerp(shockwaveMinScale, shockwaveMaxScale, eased);
            shockwaveRing.localScale = new Vector3(scale, scale, 1f);

            float alphaEnvelope = (phase > 0.08f && phase < 0.76f)
                ? Mathf.Sin(waveT * Mathf.PI) * Mathf.Lerp(0.28f, 0.72f, blend)
                : 0f;
            Color c = Color.Lerp(new Color(0.25f, 0.90f, 1f, alphaEnvelope), new Color(1f, 0.58f, 0.25f, alphaEnvelope), blend * waveT);
            shockwaveRenderer.color = c;
        }

        private void ApplyOverdriveState(float blend, float beatPulse)
        {
            if (coreRenderer != null)
            {
                coreRenderer.color = Color.Lerp(idleCoreColor, activatedCoreColor, blend);
            }

            if (singularityRenderer != null)
            {
                float flash = 0.92f + 0.08f * beatPulse;
                Color sCol = Color.Lerp(idleSingularityColor, activatedSingularityColor, blend) * flash;
                sCol.a = 1f;
                singularityRenderer.color = sCol;
            }

            if (arcRenderer != null)
            {
                float arcFlicker = 0.80f + 0.20f * Mathf.Sin(Time.time * Mathf.Lerp(15f, 34f, blend));
                Color arcCol = Color.Lerp(idleArcColor, activatedArcColor, blend);
                arcCol.a *= arcFlicker;
                arcRenderer.color = arcCol;
            }

            if (corePulseLight != null)
            {
                corePulseLight.minIntensity = Mathf.Lerp(idlePulseMin, activatedPulseMin, blend);
                corePulseLight.maxIntensity = Mathf.Lerp(idlePulseMax, activatedPulseMax, blend);
                corePulseLight.pulseSpeed = Mathf.Lerp(idlePulseSpeed, activatedPulseSpeed, blend);
            }

            if (_coreLight2D != null)
            {
                _coreLight2D.color = Color.Lerp(_coreLightBaseColor, activatedLightColor, blend);
            }

            if (abyssCherenkovLight != null)
            {
                abyssCherenkovLight.intensity = _abyssLightBaseIntensity * Mathf.Lerp(1f, 1.55f, blend) * (0.9f + 0.25f * beatPulse);
            }

            if (arcFlickerLight != null)
            {
                arcFlickerLight.flickerChance = Mathf.Lerp(idleFlickerChance, activatedFlickerChance, blend);
                arcFlickerLight.minIntensity = Mathf.Lerp(idleFlickerMin, activatedFlickerMin, blend);
                arcFlickerLight.maxIntensity = Mathf.Lerp(idleFlickerMax, activatedFlickerMax, blend);
            }

            if (coreSparks != null)
            {
                var emission = coreSparks.emission;
                emission.rateOverTime = Mathf.Lerp(idleSparkRate, activatedSparkRate, blend);
            }

            if (steamVentNozzles != null)
            {
                float rate = Mathf.Lerp(idleSteamRate, activatedSteamRate, blend);
                for (int i = 0; i < steamVentNozzles.Length; i++)
                {
                    if (steamVentNozzles[i] == null)
                    {
                        continue;
                    }
                    var steamEmission = steamVentNozzles[i].emission;
                    steamEmission.rateOverTime = rate;
                }
            }

            ApplyRoomLightingSync(blend);
        }

        private void ApplyRoomLightingSync(float blend)
        {
            if (roomAmbientLight != null)
            {
                roomAmbientLight.intensity = Mathf.Lerp(idleAmbientIntensity, activatedAmbientIntensity, blend);
                roomAmbientLight.color = Color.Lerp(idleAmbientColor, activatedAmbientColor, blend);
            }

            if (wallAlarmBeaconLight != null)
            {
                float beaconHz = Mathf.Lerp(1.6f, 5.2f, blend);
                float wave = 0.5f + 0.5f * Mathf.Sin(Time.time * beaconHz * Mathf.PI * 2f);
                float minB = Mathf.Lerp(idleBeaconMin, activatedBeaconMin, blend);
                float maxB = Mathf.Lerp(idleBeaconMax, activatedBeaconMax, blend);
                wallAlarmBeaconLight.intensity = Mathf.Lerp(minB, maxB, wave);
            }

            if (towerLights != null)
            {
                float towerInt = Mathf.Lerp(idleTowerIntensity, activatedTowerIntensity, blend);
                for (int i = 0; i < towerLights.Length; i++)
                {
                    if (towerLights[i] != null)
                    {
                        towerLights[i].intensity = towerInt;
                    }
                }
            }
        }
    }
}
