using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Systems.Lighting;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Purely visual reaction to PlayerFlashlight's replicated state (enabled, aim angle). Never
    /// computes or decides anything — reads PlayerFlashlight's NetworkVariable-backed events and drives
    /// a two-layer URP Light2D cone (narrow core + wide spill halo), subtle breath sway, local dust
    /// motes, and progressive flicker under low Sanity or Shade proximity EMP interference.
    /// </summary>
    [RequireComponent(typeof(Light2D))]
    public class PlayerFlashlightView : MonoBehaviour
    {
        private const float ShadeEmpStartDistance = 8.0f;
        private const float ShadeEmpMaxDistance = 3.0f;
        private const float ShadeScanInterval = 0.12f;

        [SerializeField] private PlayerFlashlight flashlight;
        private PlayerSanityState sanityState;
        private Light2D light2D;
        private Light2D spillHaloLight;
        private ParticleSystem coneDustParticles;

        private float baseIntensity = 1.22f;
        private float spillBaseIntensity = 0.39f;
        private float nextSanityFlickerTime = 4f;
        private float sanityFlickerEndTime = -1f;
        private float nextShadeFlickerTime = 0.5f;
        private float shadeFlickerEndTime = -1f;
        private float nextShadeScanTime;
        private float cachedNearestShadeDist = float.MaxValue;
        private float swaySeed;

        private float currentAngleDegrees;
        private float targetAngleDegrees;
        private bool hasInitialAngle;

        private static Texture2D sharedDustTex;
        private static Material sharedDustMat;

        private void Awake()
        {
            light2D = GetComponent<Light2D>();

            if (flashlight == null)
            {
                flashlight = GetComponentInParent<PlayerFlashlight>();
            }
            sanityState = GetComponentInParent<PlayerSanityState>();
            swaySeed = Random.Range(0f, 100f);

            // Headless: a Dedicated Server never renders (ARCHITECTURE_RULES.md Rule 2/4) — strip this
            // cone's Light2D so the server never carries render-only state.
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Light2DStripper.StripVisuals(gameObject);
                enabled = false;
                return;
            }

            SyncLight2DWithConfig();
            baseIntensity = light2D != null ? light2D.intensity : 0.85f;
            spillBaseIntensity = baseIntensity * 0.28f;

            EnsureSpillHaloLight();
            EnsureConeDustParticles();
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
            light2D.intensity = Mathf.Clamp(light2D.intensity > 0.05f ? light2D.intensity : 0.88f, 0.78f, 0.98f);
            light2D.falloffIntensity = 0.62f;
            light2D.shadowsEnabled = true;
            light2D.shadowIntensity = 0.80f;
            light2D.volumetricEnabled = true;
            light2D.volumeIntensity = 0.045f;
            light2D.volumetricShadowsEnabled = true;
            light2D.shadowVolumeIntensity = 0.85f;
        }

        private void EnsureSpillHaloLight()
        {
            Transform existing = transform.Find("Flashlight_SpillHalo");
            GameObject go = existing != null ? existing.gameObject : new GameObject("Flashlight_SpillHalo");
            if (existing == null)
            {
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
            }

            spillHaloLight = go.GetComponent<Light2D>();
            if (spillHaloLight == null)
            {
                spillHaloLight = go.AddComponent<Light2D>();
            }

            float range = (flashlight != null && flashlight.Config != null) ? flashlight.Config.Range : 6.0f;
            float angle = (flashlight != null && flashlight.Config != null) ? flashlight.Config.ConeAngleDegrees : 40.0f;

            spillHaloLight.lightType = Light2D.LightType.Point;
            spillHaloLight.color = light2D != null ? light2D.color : new Color(0.95f, 0.94f, 0.86f, 1f);
            spillHaloLight.pointLightOuterRadius = range * 0.56f;
            spillHaloLight.pointLightInnerRadius = 0.35f;
            spillHaloLight.pointLightOuterAngle = Mathf.Min(160f, angle + 44f);
            spillHaloLight.pointLightInnerAngle = Mathf.Max(18f, angle * 0.65f);
            spillHaloLight.intensity = spillBaseIntensity;
            spillHaloLight.falloffIntensity = 0.72f;
            spillHaloLight.shadowsEnabled = false; // Keep shadow render texture slots for primary flashlight cones & emergency beacons
            spillHaloLight.volumetricEnabled = false;
            RuntimeLight2DUtility.ConfigureGameplaySortingLayers(spillHaloLight);
            spillHaloLight.enabled = light2D != null && light2D.enabled;
        }

        private void EnsureConeDustParticles()
        {
            bool isLocalOwner = flashlight == null || !flashlight.IsSpawned || flashlight.IsOwner;
            if (!isLocalOwner) return;

            Transform existing = transform.Find("Flashlight_ConeDust");
            if (existing != null)
            {
                coneDustParticles = existing.GetComponent<ParticleSystem>();
                return;
            }

            GameObject go = new GameObject("Flashlight_ConeDust");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 1.35f, 0f);
            go.transform.localRotation = Quaternion.identity;

            coneDustParticles = go.AddComponent<ParticleSystem>();
            var main = coneDustParticles.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 14;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.1f, 2.1f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.022f, 0.044f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.16f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.96f, 0.84f, 0.22f),
                new Color(0.90f, 0.95f, 1.0f, 0.42f));

            var emission = coneDustParticles.emission;
            emission.enabled = true;
            emission.rateOverTime = 7.5f;

            var shape = coneDustParticles.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 19f;
            shape.radius = 0.28f;
            shape.length = 3.2f;
            shape.rotation = new Vector3(-90f, 0f, 0f);

            var colorOverLife = coneDustParticles.colorOverLifetime;
            colorOverLife.enabled = true;
            Gradient g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, 0.22f),
                    new GradientAlphaKey(0.85f, 0.72f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLife.color = new ParticleSystem.MinMaxGradient(g);

            ParticleSystemRenderer psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = GetSharedDustMaterial();
            psr.sortingLayerName = "Characters";
            psr.sortingOrder = 25;

            if (light2D != null && light2D.enabled)
            {
                coneDustParticles.Play();
            }
        }

        private static Material GetSharedDustMaterial()
        {
            if (sharedDustMat != null) return sharedDustMat;

            if (sharedDustTex == null)
            {
                const int size = 16;
                sharedDustTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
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
                        px[y * size + x] = new Color(1f, 1f, 1f, (1f - d) * (1f - d));
                    }
                }
                sharedDustTex.SetPixels(px);
                sharedDustTex.Apply(false, true);
            }

            Material baseMat = Resources.Load<Material>("Materials/M_Sprite_Unlit_Runtime");
            Shader shader = baseMat != null
                ? baseMat.shader
                : (Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default"));
            sharedDustMat = new Material(shader)
            {
                mainTexture = sharedDustTex,
                hideFlags = HideFlags.HideAndDontSave
            };
            return sharedDustMat;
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
            }

            float shadeEmp = EvaluateShadeProximity();
            float swayDeg = ComputeHandheldSway(shadeEmp);

            if (hasInitialAngle)
            {
                // URP 2D Point/Spot Light faces +Y at 0 deg rotation, while math aim angle 0 deg is +X
                transform.rotation = Quaternion.Euler(0f, 0f, currentAngleDegrees + swayDeg - 90f);
            }

            UpdateFlicker(shadeEmp);
        }

        private float EvaluateShadeProximity()
        {
            if (flashlight == null || !flashlight.IsOn)
            {
                cachedNearestShadeDist = float.MaxValue;
                return 0f;
            }

            float now = Time.unscaledTime;
            if (now >= nextShadeScanTime)
            {
                nextShadeScanTime = now + ShadeScanInterval;
                cachedNearestShadeDist = FindNearestShadeDistance(transform.position);
            }

            if (cachedNearestShadeDist > ShadeEmpStartDistance) return 0f;
            return Mathf.Clamp01(1f - ((cachedNearestShadeDist - ShadeEmpMaxDistance) / (ShadeEmpStartDistance - ShadeEmpMaxDistance)));
        }

        private static float FindNearestShadeDistance(Vector2 pos)
        {
            float best = float.MaxValue;

            var aiShades = ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                ShadeAIController ai = aiShades[i];
                if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                float d = Vector2.Distance(pos, ai.transform.position);
                if (d < best) best = d;
            }

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth ph = players[i];
                if (ph == null || !ph.IsAlive) continue;
                if (!ph.TryGetComponent(out PlayerController pc) || !pc.IsMonster) continue;
                float d = Vector2.Distance(pos, pc.transform.position);
                if (d < best) best = d;
            }

            return best;
        }

        private float ComputeHandheldSway(float shadeEmp)
        {
            if (flashlight == null || !flashlight.IsOn) return 0f;

            float sanityStress = 0f;
            if (sanityState != null)
            {
                sanityStress = Mathf.Clamp01((65f - sanityState.Sanity) / 55f);
            }

            float amp = Mathf.Lerp(0.75f, 1.90f, Mathf.Clamp01(Mathf.Max(shadeEmp, sanityStress)));
            float speed = Mathf.Lerp(1.65f, 4.8f, Mathf.Clamp01(Mathf.Max(shadeEmp, sanityStress)));
            float wave = (Mathf.PerlinNoise(Time.time * speed, swaySeed) - 0.5f) * 2f;
            return wave * amp;
        }

        private void UpdateFlicker(float shadeEmp)
        {
            if (light2D == null) return;

            if (!flashlight.IsOn)
            {
                ApplyIntensityMultiplier(1f);
                sanityFlickerEndTime = -1f;
                shadeFlickerEndTime = -1f;
                return;
            }

            float now = Time.time;
            float mult = 1f;

            // 1. Low-Sanity flicker (existing behavior)
            if (sanityState != null)
            {
                var cfg = Core.GameManager.Instance != null
                    ? Core.GameManager.Instance.SanityConfig
                    : null;
                float breakingThreshold = cfg != null ? cfg.BreakingThreshold : 15f;

                if (sanityState.Sanity <= breakingThreshold)
                {
                    if (sanityFlickerEndTime < 0f && now >= nextSanityFlickerTime)
                    {
                        sanityFlickerEndTime = now + Random.Range(0.22f, 0.38f);
                        nextSanityFlickerTime = now + Random.Range(3.5f, 7.0f);
                    }

                    if (now <= sanityFlickerEndTime)
                    {
                        mult *= Random.Range(0.10f, 0.85f);
                    }
                    else
                    {
                        sanityFlickerEndTime = -1f;
                    }
                }
                else
                {
                    sanityFlickerEndTime = -1f;
                }
            }

            // 2. Shade proximity EMP interference flicker (< 8m)
            if (shadeEmp > 0.02f)
            {
                if (shadeFlickerEndTime < 0f && now >= nextShadeFlickerTime)
                {
                    float burstChance = Mathf.Lerp(0.30f, 0.90f, shadeEmp);
                    if (Random.value < burstChance)
                    {
                        shadeFlickerEndTime = now + Random.Range(0.08f, 0.22f + shadeEmp * 0.14f);
                    }
                    nextShadeFlickerTime = now + Mathf.Lerp(1.6f, 0.32f, shadeEmp) + Random.Range(0.05f, 0.35f);
                }

                if (now <= shadeFlickerEndTime)
                {
                    float minDip = Mathf.Lerp(0.45f, 0.08f, shadeEmp);
                    mult *= Random.Range(minDip, 0.90f);
                }
                else
                {
                    shadeFlickerEndTime = -1f;
                    float subtleJitter = 1f - shadeEmp * 0.10f * Mathf.PerlinNoise(now * 24f, swaySeed + 5f);
                    mult *= subtleJitter;
                }
            }
            else
            {
                shadeFlickerEndTime = -1f;
            }

            ApplyIntensityMultiplier(mult);
        }

        private void ApplyIntensityMultiplier(float mult)
        {
            float targetMain = baseIntensity * mult;
            if (!Mathf.Approximately(light2D.intensity, targetMain))
            {
                light2D.intensity = targetMain;
            }

            if (spillHaloLight != null)
            {
                float targetSpill = spillBaseIntensity * mult;
                if (!Mathf.Approximately(spillHaloLight.intensity, targetSpill))
                {
                    spillHaloLight.intensity = targetSpill;
                }
            }
        }

        private void HandleToggled(bool isOn)
        {
            if (light2D != null)
            {
                light2D.enabled = isOn;
            }
            if (spillHaloLight != null)
            {
                spillHaloLight.enabled = isOn;
            }
            if (coneDustParticles != null)
            {
                if (isOn) coneDustParticles.Play();
                else coneDustParticles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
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
