using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Client-side survival horror cues on Survivors (strictly View layer):
    /// 1. Trailing blood droplets when Health < 40% or while Downed.
    /// 2. Cold breath puffs in chilled sectors (Xeno-Bio, MedBay, Airlock),
    ///    accelerating when Stamina is low or the Survivor is wounded.
    /// Zero execution on DedicatedServer / GraphicsDeviceType.Null; skipped for The Shade.
    /// </summary>
    public sealed class SurvivorHorrorFeedbackView : MonoBehaviour
    {
        private struct BloodDrop
        {
            public GameObject Go;
            public SpriteRenderer Renderer;
            public float SpawnTime;
            public float InitialAlpha;
        }

        private const int MaxDropletsPerPlayer = 20;
        private const float DropletLifetimeSeconds = 16.0f;
        private const float MoveDropSpacing = 0.65f;
        private const float DownedDropInterval = 2.0f;

        private PlayerController controller;
        private PlayerHealth health;
        private PlayerStamina stamina;
        private ParticleSystem coldBreathPs;

        private readonly List<BloodDrop> activeDroplets = new List<BloodDrop>(MaxDropletsPerPlayer);
        private Vector2 lastDropPos;
        private bool hasLastDropPos;
        private float nextDownedDropTime;
        private float nextBreathPuffTime;

        private static Sprite sharedDropletSprite;
        private static Texture2D sharedDropletTex;
        private static Material sharedBreathMat;
        private static Texture2D sharedBreathTex;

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

            controller = GetComponent<PlayerController>();
            health = GetComponent<PlayerHealth>();
            stamina = GetComponent<PlayerStamina>();
            nextBreathPuffTime = Time.time + Random.Range(0.4f, 1.4f);
            EnsureColdBreathParticles();
        }

        private void OnDestroy()
        {
            ClearDroplets();
        }

        private void EnsureColdBreathParticles()
        {
            Transform existing = transform.Find("Survivor_ColdBreathFX");
            if (existing != null)
            {
                coldBreathPs = existing.GetComponent<ParticleSystem>();
                return;
            }

            GameObject go = new GameObject("Survivor_ColdBreathFX");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 0.24f, 0f);

            coldBreathPs = go.AddComponent<ParticleSystem>();
            var main = coldBreathPs.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 10;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.65f, 1.15f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.10f, 0.20f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.18f, 0.34f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(0.76f, 0.88f, 0.96f, 0.16f),
                new Color(0.90f, 0.96f, 1.0f, 0.28f));

            var emission = coldBreathPs.emission;
            emission.enabled = false;

            var sizeOverLife = coldBreathPs.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.55f, 1f, 1.65f));

            var colorOverLife = coldBreathPs.colorOverLifetime;
            colorOverLife.enabled = true;
            Gradient g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(1f, 0.22f),
                    new GradientAlphaKey(0f, 1f)
                });
            colorOverLife.color = new ParticleSystem.MinMaxGradient(g);

            ParticleSystemRenderer psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = GetSharedBreathMaterial();
            psr.sortingLayerName = "Characters";
            psr.sortingOrder = 19;
        }

        private void Update()
        {
            if (IsDedicatedHeadless || !Application.isPlaying) return;

            UpdateDroplets();

            if (controller == null) controller = GetComponent<PlayerController>();
            if (health == null) health = GetComponent<PlayerHealth>();
            if (stamina == null) stamina = GetComponent<PlayerStamina>();

            if (controller == null || controller.IsMonster || health == null || !health.IsAlive)
            {
                hasLastDropPos = false;
                return;
            }

            UpdateBleedingTrail();
            UpdateColdBreath();
        }

        private void UpdateBleedingTrail()
        {
            bool isDowned = health.IsDowned;
            bool isSeverelyWounded = isDowned || health.HealthPercent < 0.40f;
            if (!isSeverelyWounded)
            {
                hasLastDropPos = false;
                return;
            }

            Vector2 pos = transform.position;
            if (!hasLastDropPos)
            {
                lastDropPos = pos;
                hasLastDropPos = true;
                SpawnBloodDroplet(pos);
                nextDownedDropTime = Time.time + DownedDropInterval;
                return;
            }

            if (Vector2.Distance(pos, lastDropPos) >= MoveDropSpacing)
            {
                lastDropPos = pos;
                SpawnBloodDroplet(pos);
                nextDownedDropTime = Time.time + DownedDropInterval;
            }
            else if (isDowned && Time.time >= nextDownedDropTime)
            {
                nextDownedDropTime = Time.time + DownedDropInterval;
                SpawnBloodDroplet(pos + Random.insideUnitCircle * 0.14f);
            }
        }

        private void SpawnBloodDroplet(Vector2 pos)
        {
            if (activeDroplets.Count >= MaxDropletsPerPlayer)
            {
                BloodDrop oldest = activeDroplets[0];
                activeDroplets.RemoveAt(0);
                if (oldest.Go != null) Destroy(oldest.Go);
            }

            GameObject go = new GameObject("FX_Survivor_BloodDrop");
            go.transform.position = pos + new Vector2(Random.Range(-0.10f, 0.10f), -0.22f + Random.Range(-0.08f, 0.08f));
            go.transform.rotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
            go.transform.localScale = Vector3.one * Random.Range(0.18f, 0.34f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = GetDropletSprite();
            sr.sortingLayerName = "Floor";
            sr.sortingOrder = 12;
            float initAlpha = Random.Range(0.62f, 0.85f);
            sr.color = new Color(Random.Range(0.32f, 0.48f), 0.02f, 0.03f, initAlpha);

            activeDroplets.Add(new BloodDrop
            {
                Go = go,
                Renderer = sr,
                SpawnTime = Time.time,
                InitialAlpha = initAlpha
            });
        }

        private void UpdateDroplets()
        {
            if (activeDroplets.Count == 0) return;
            float now = Time.time;
            for (int i = activeDroplets.Count - 1; i >= 0; i--)
            {
                BloodDrop drop = activeDroplets[i];
                if (drop.Go == null || drop.Renderer == null)
                {
                    activeDroplets.RemoveAt(i);
                    continue;
                }

                float age = now - drop.SpawnTime;
                if (age >= DropletLifetimeSeconds)
                {
                    Destroy(drop.Go);
                    activeDroplets.RemoveAt(i);
                    continue;
                }

                float fade = 1f - Mathf.Clamp01((age - DropletLifetimeSeconds * 0.45f) / (DropletLifetimeSeconds * 0.55f));
                Color c = drop.Renderer.color;
                c.a = drop.InitialAlpha * fade;
                drop.Renderer.color = c;
            }
        }

        private void ClearDroplets()
        {
            for (int i = 0; i < activeDroplets.Count; i++)
            {
                if (activeDroplets[i].Go != null) Destroy(activeDroplets[i].Go);
            }
            activeDroplets.Clear();
        }

        private void UpdateColdBreath()
        {
            if (coldBreathPs == null) return;
            if (Time.time < nextBreathPuffTime) return;

            Vector2 pos = transform.position;
            bool inColdSector =
                pos.y < -34f ||                                     // Xeno-Bio Archive
                (pos.x < -8f && pos.y > 19f) ||                     // MedBay
                (Mathf.Abs(pos.x) < 7f && pos.y > 8f && pos.y < 19f); // Airlock

            bool lowStamina = stamina != null && stamina.MaxStamina > 0.01f &&
                              (stamina.CurrentStamina / stamina.MaxStamina) < 0.35f;
            bool wounded = health.IsDowned || health.HealthPercent < 0.40f;

            if (!inColdSector && !lowStamina)
            {
                nextBreathPuffTime = Time.time + 0.8f;
                return;
            }

            Vector2 facing = controller.FacingDirection.sqrMagnitude > 0.001f
                ? controller.FacingDirection.normalized
                : Vector2.down;

            coldBreathPs.transform.localPosition = new Vector3(facing.x * 0.14f, 0.24f + facing.y * 0.08f, 0f);
            var emitParams = new ParticleSystem.EmitParams
            {
                velocity = new Vector3(facing.x * 0.22f, facing.y * 0.18f + 0.08f, 0f)
            };
            coldBreathPs.Emit(emitParams, lowStamina ? 2 : 1);

            nextBreathPuffTime = Time.time + ((lowStamina || wounded) ? Random.Range(0.55f, 0.78f) : Random.Range(1.45f, 2.05f));
        }

        private static float SmoothStep01(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Sprite GetDropletSprite()
        {
            if (sharedDropletSprite != null) return sharedDropletSprite;

            const int size = 32;
            sharedDropletTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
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
                    float n = Mathf.PerlinNoise(x * 0.22f + 2.3f, y * 0.22f + 7.1f);
                    float a = SmoothStep01(0.85f, 0.28f, d + (n - 0.5f) * 0.35f) * SmoothStep01(0.98f, 0.72f, d);
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            sharedDropletTex.SetPixels(px);
            sharedDropletTex.Apply(false, true);
            sharedDropletSprite = Sprite.Create(sharedDropletTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            sharedDropletSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedDropletSprite;
        }

        private static Material GetSharedBreathMaterial()
        {
            if (sharedBreathMat != null) return sharedBreathMat;

            if (sharedBreathTex == null)
            {
                const int size = 32;
                sharedBreathTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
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
                        float a = Mathf.SmoothStep(1f, 0f, d);
                        px[y * size + x] = new Color(1f, 1f, 1f, a * a);
                    }
                }
                sharedBreathTex.SetPixels(px);
                sharedBreathTex.Apply(false, true);
            }

            Material baseMat = Resources.Load<Material>("Materials/M_Sprite_Unlit_Runtime");
            Shader shader = baseMat != null
                ? baseMat.shader
                : (Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default"));
            sharedBreathMat = new Material(shader)
            {
                mainTexture = sharedBreathTex,
                hideFlags = HideFlags.HideAndDontSave
            };
            return sharedBreathMat;
        }
    }
}
