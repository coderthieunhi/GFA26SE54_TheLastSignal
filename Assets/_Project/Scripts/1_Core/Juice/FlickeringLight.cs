using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace TheLastSignal.Juice
{
    [RequireComponent(typeof(Light2D))]
    public class FlickeringLight : MonoBehaviour
    {
        public float minIntensity = 0.1f;
        public float maxIntensity = 1.0f;
        public float flickerChance = 0.1f;

        [Header("Broken Fluorescent Guide Mode")]
        public bool brokenFluorescentMode = false;
        public float steadyMinDuration = 2.4f;
        public float steadyMaxDuration = 6.2f;

        private Light2D light2d;
        private float targetIntensity;
        private float baseIntensity;
        private float stateTimer;
        private int burstDipsRemaining;
        private bool inDip;
        private float humPhase;

        void Awake()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }
            light2d = GetComponent<Light2D>();
            baseIntensity = light2d.intensity;
            targetIntensity = baseIntensity;
            humPhase = Random.Range(0f, 100f);
            stateTimer = Random.Range(0.6f, Mathf.Max(1f, steadyMaxDuration));
            if (brokenFluorescentMode && light2d != null)
            {
                light2d.intensity = maxIntensity;
            }
        }

        void Update()
        {
            if (!SceneLight2DCuller.IsNearMainCamera(transform.position, 8f))
            {
                if (light2d != null && light2d.enabled) light2d.enabled = false;
                return;
            }
            if (light2d != null && !light2d.enabled) light2d.enabled = true;

            if (brokenFluorescentMode)
            {
                stateTimer -= Time.deltaTime;
                if (stateTimer <= 0f)
                {
                    if (inDip)
                    {
                        inDip = false;
                        stateTimer = burstDipsRemaining > 0
                            ? Random.Range(0.05f, 0.14f)
                            : Random.Range(steadyMinDuration, Mathf.Max(steadyMinDuration, steadyMaxDuration));
                    }
                    else
                    {
                        if (burstDipsRemaining <= 0)
                        {
                            burstDipsRemaining = Random.Range(1, 4);
                        }
                        inDip = true;
                        burstDipsRemaining--;
                        stateTimer = Random.Range(0.06f, 0.13f);
                    }
                }

                float desired = inDip
                    ? minIntensity
                    : maxIntensity * (0.97f + 0.03f * Mathf.Sin(Time.time * 7.5f + humPhase));
                light2d.intensity = Mathf.Lerp(light2d.intensity, desired, Time.deltaTime * (inDip ? 32f : 22f));
                return;
            }

            if (Random.value < flickerChance)
            {
                targetIntensity = Random.Range(minIntensity, maxIntensity);
            }
            light2d.intensity = Mathf.Lerp(light2d.intensity, targetIntensity, Time.deltaTime * 15f);
        }
    }
}
