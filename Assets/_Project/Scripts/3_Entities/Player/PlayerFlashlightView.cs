using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Systems.Lighting;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Purely visual reaction to PlayerFlashlight's replicated state (enabled, aim angle). Never
    /// computes or decides anything — reads PlayerFlashlight's NetworkVariable-backed events and drives
    /// a URP Light2D "Spot" (point light with outer angle) to match, per ARCHITECTURE_RULES.md Rule 2.
    /// Subscribes to PlayerFlashlight's own events (which it re-fires from OnValueChanged on every
    /// peer, including a late joiner once the initial NetworkVariable sync completes) rather than a
    /// one-shot RPC, so a late joiner sees the correct cone immediately.
    /// </summary>
    [RequireComponent(typeof(Light2D))]
    public class PlayerFlashlightView : MonoBehaviour
    {
        [SerializeField] private PlayerFlashlight flashlight;
        private PlayerSanityState sanityState;
        private Light2D light2D;
        private float baseIntensity = 1.22f;
        private float nextFlickerTime = 4f;
        private float flickerEndTime = -1f;
        private float currentAngleDegrees;
        private float targetAngleDegrees;
        private bool hasInitialAngle;

        private void Awake()
        {
            light2D = GetComponent<Light2D>();

            if (flashlight == null)
            {
                flashlight = GetComponentInParent<PlayerFlashlight>();
            }
            sanityState = GetComponentInParent<PlayerSanityState>();

            // Headless: a Dedicated Server never renders (ARCHITECTURE_RULES.md Rule 2/4) — strip this
            // cone's Light2D so the server never carries render-only state.
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Light2DStripper.StripVisuals(gameObject);
                enabled = false;
                return;
            }

            SyncLight2DWithConfig();
            baseIntensity = light2D != null ? light2D.intensity : 1.22f;
        }

        private void SyncLight2DWithConfig()
        {
            if (light2D == null) return;

            float range = (flashlight != null && flashlight.Config != null) ? flashlight.Config.Range : 6.0f;
            float angle = (flashlight != null && flashlight.Config != null) ? flashlight.Config.ConeAngleDegrees : 40.0f;

            light2D.lightType = Light2D.LightType.Point;
            light2D.pointLightOuterRadius = range + 0.4f;
            light2D.pointLightInnerRadius = 0.45f;
            light2D.pointLightOuterAngle = angle + 2.0f;
            light2D.pointLightInnerAngle = Mathf.Max(14f, angle * 0.55f);
            light2D.intensity = Mathf.Max(light2D.intensity, 1.22f);
            light2D.falloffIntensity = 0.62f;
            light2D.shadowsEnabled = true;
            light2D.shadowIntensity = 0.80f;
            light2D.volumetricEnabled = true;
            light2D.volumeIntensity = 0.045f;
            light2D.volumetricShadowsEnabled = true;
            light2D.shadowVolumeIntensity = 0.85f;
        }

        private void OnEnable()
        {
            if (flashlight != null)
            {
                flashlight.OnFlashlightToggled += HandleToggled;
                flashlight.OnAimChanged += HandleAimChanged;
                HandleToggled(flashlight.IsOn);
                HandleAimChanged(flashlight.AimAngleDegrees);
            }
        }

        private void OnDisable()
        {
            if (flashlight != null)
            {
                flashlight.OnFlashlightToggled -= HandleToggled;
                flashlight.OnAimChanged -= HandleAimChanged;
            }
        }

        private void Update()
        {
            if (flashlight == null) return;

            if (flashlight.IsSpawned && !flashlight.IsOwner && hasInitialAngle &&
                !Mathf.Approximately(currentAngleDegrees, targetAngleDegrees))
            {
                currentAngleDegrees = Mathf.LerpAngle(currentAngleDegrees, targetAngleDegrees, Mathf.Min(1f, Time.deltaTime * 18f));
                transform.rotation = Quaternion.Euler(0f, 0f, currentAngleDegrees - 90f);
            }

            UpdateLowSanityFlicker();
        }

        private void UpdateLowSanityFlicker()
        {
            if (light2D == null) return;

            if (!flashlight.IsOn || sanityState == null)
            {
                if (!Mathf.Approximately(light2D.intensity, baseIntensity))
                {
                    light2D.intensity = baseIntensity;
                }
                flickerEndTime = -1f;
                return;
            }

            var cfg = TheLastSignal.Core.GameManager.Instance != null
                ? TheLastSignal.Core.GameManager.Instance.SanityConfig
                : null;
            float breakingThreshold = cfg != null ? cfg.BreakingThreshold : 15f;

            if (sanityState.Sanity > breakingThreshold)
            {
                if (!Mathf.Approximately(light2D.intensity, baseIntensity))
                {
                    light2D.intensity = baseIntensity;
                }
                flickerEndTime = -1f;
                return;
            }

            float now = Time.time;
            if (flickerEndTime < 0f && now >= nextFlickerTime)
            {
                flickerEndTime = now + Random.Range(0.22f, 0.38f);
                nextFlickerTime = now + Random.Range(3.5f, 7.0f);
            }

            if (now <= flickerEndTime)
            {
                light2D.intensity = baseIntensity * Random.Range(0.10f, 0.85f);
            }
            else
            {
                flickerEndTime = -1f;
                if (!Mathf.Approximately(light2D.intensity, baseIntensity))
                {
                    light2D.intensity = baseIntensity;
                }
            }
        }

        private void HandleToggled(bool isOn)
        {
            if (light2D != null)
            {
                light2D.enabled = isOn;
            }
        }

        private void HandleAimChanged(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return;
            targetAngleDegrees = degrees;
            bool snap = flashlight == null || !flashlight.IsSpawned || flashlight.IsOwner || !hasInitialAngle;
            if (snap)
            {
                hasInitialAngle = true;
                currentAngleDegrees = degrees;
                // URP 2D Point/Spot Light faces +Y at 0 deg rotation, while math aim angle 0 deg is +X
                transform.rotation = Quaternion.Euler(0f, 0f, degrees - 90f);
            }
        }
    }
}
