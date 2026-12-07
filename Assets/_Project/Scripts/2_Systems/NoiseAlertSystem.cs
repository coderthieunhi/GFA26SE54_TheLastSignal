using System;
using System.Collections;
using UnityEngine;
using TheLastSignal.Entities.Monster;

namespace TheLastSignal.Systems
{
    /// <summary>
    /// Emits localized acoustic ripples (sprint footsteps, door toggles, minigame malfunctions)
    /// that alert nearby AI Shades and human Shade players to investigate.
    /// </summary>
    public static class NoiseAlertSystem
    {
        public static event Action<Vector2, float, string> OnFaultNoiseEmitted;

        private static Sprite cachedRingSprite;
        private static AudioClip cachedFaultClip;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticCache()
        {
            OnFaultNoiseEmitted = null;
            cachedRingSprite = null;
            cachedFaultClip = null;
        }

        /// <summary>
        /// Emits a localized minigame malfunction/fault noise:
        /// alerts offline AI Shades in range, spawns a visual ripple, plays 3D spatial alarm audio,
        /// and notifies human Shade HUD listeners with the fault position.
        /// </summary>
        public static void EmitMinigameFault(
            Vector2 worldPosition,
            float hearingRadius = 24f,
            string sourceLabel = null)
        {
            EmitNoise(
                worldPosition,
                hearingRadius,
                true,
                new Color(1.0f, 0.35f, 0.25f, 0.72f));

            PlayWorldFaultSound(worldPosition, hearingRadius);
            OnFaultNoiseEmitted?.Invoke(worldPosition, hearingRadius, sourceLabel);
        }

        /// <summary>
        /// Emits a noise event at <paramref name="worldPosition"/> with hearing radius <paramref name="hearingRadius"/>.
        /// Alerts Solo AI Shades within range and optionally spawns a subtle expanding ring ripple.
        /// </summary>
        public static void EmitNoise(
            Vector2 worldPosition,
            float hearingRadius,
            bool showVisualRipple = true,
            Color? rippleColor = null,
            float? visualMaxRadius = null)
        {
            if (hearingRadius <= 0.1f) return;

            AlertShadesInRange(worldPosition, hearingRadius);

            if (showVisualRipple)
            {
                float targetScale = visualMaxRadius.HasValue
                    ? Mathf.Max(0.4f, visualMaxRadius.Value)
                    : Mathf.Min(hearingRadius * 0.25f, 2.2f);

                SpawnRippleEffect(
                    worldPosition,
                    targetScale,
                    rippleColor ?? new Color(0.95f, 0.78f, 0.35f, 0.42f));
            }
        }

        private static void AlertShadesInRange(Vector2 worldPosition, float hearingRadius)
        {
            var shades = ShadeAIController.ActiveInstances;
            if (shades == null || shades.Count == 0) return;

            float radiusSqr = hearingRadius * hearingRadius;
            for (int i = 0; i < shades.Count; i++)
            {
                ShadeAIController shade = shades[i];
                if (shade == null || !shade.isActiveAndEnabled) continue;

                float distSqr = ((Vector2)shade.transform.position - worldPosition).sqrMagnitude;
                if (distSqr <= radiusSqr)
                {
                    shade.InvestigateNoise(worldPosition, 4.8f);
                }
            }
        }

        private static void SpawnRippleEffect(Vector2 worldPos, float targetRadius, Color color)
        {
            if (Application.isBatchMode || TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }

            Sprite ringSprite = GetOrCreateRingSprite();
            if (ringSprite == null) return;

            GameObject go = new GameObject("NoiseRippleFX");
            go.transform.position = new Vector3(worldPos.x, worldPos.y, 0f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = ringSprite;
            sr.sortingLayerName = "Characters";
            sr.sortingOrder = -998;
            sr.color = color;

            NoiseRippleBehaviour runner = go.AddComponent<NoiseRippleBehaviour>();
            runner.Play(Mathf.Max(0.8f, targetRadius), 0.55f, color);
        }

        private static Sprite GetOrCreateRingSprite()
        {
            if (cachedRingSprite != null) return cachedRingSprite;

            const int size = 96;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            float center = (size - 1) * 0.5f;
            float outerR = center - 2f;
            float innerR = outerR - 5f;
            Color32[] pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dy = y - center;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = 0f;

                    if (r >= innerR && r <= outerR)
                    {
                        float mid = (innerR + outerR) * 0.5f;
                        float halfBand = (outerR - innerR) * 0.5f;
                        alpha = 1f - Mathf.Clamp01(Mathf.Abs(r - mid) / halfBand);
                    }

                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[(y * size) + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply();

            cachedRingSprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                size * 0.5f);
            cachedRingSprite.name = "ProceduralNoiseRing";
            return cachedRingSprite;
        }

        private static void PlayWorldFaultSound(Vector2 worldPos, float hearingRadius)
        {
            if (Application.isBatchMode) return;
            AudioClip clip = GetOrCreateFaultAlertClip();
            if (clip == null) return;

            GameObject go = new GameObject("FaultNoiseAudio");
            go.transform.position = new Vector3(worldPos.x, worldPos.y, 0f);

            AudioSource src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.playOnAwake = false;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 2.5f;
            src.maxDistance = Mathf.Max(18f, hearingRadius * 1.35f);
            src.volume = 0.78f;
            src.Play();

            UnityEngine.Object.Destroy(go, clip.length + 0.1f);
        }

        private static AudioClip GetOrCreateFaultAlertClip()
        {
            if (cachedFaultClip != null) return cachedFaultClip;

            const int sampleRate = 22050;
            const float duration = 0.42f;
            int samples = (int)(sampleRate * duration);
            float[] data = new float[samples];
            System.Random rng = new System.Random(4099);

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float env = Mathf.Clamp01(1f - (t / duration));
                // Electrical arc burst + dual-tone mechanical klaxon pulse
                float pulseGate = (t < 0.16f || (t >= 0.21f && t < 0.39f)) ? 1f : 0.25f;
                float klaxon = Mathf.Sin(2f * Mathf.PI * 540f * t) * 0.45f
                             + Mathf.Sin(2f * Mathf.PI * 270f * t) * 0.35f;
                float spark = ((float)rng.NextDouble() * 2f - 1f) * Mathf.Exp(-t * 14f) * 0.45f;
                data[i] = Mathf.Clamp((klaxon * pulseGate + spark) * env * 0.85f, -1f, 1f);
            }

            cachedFaultClip = AudioClip.Create("MinigameFaultWorldAlert", samples, 1, sampleRate, false);
            cachedFaultClip.SetData(data, 0);
            return cachedFaultClip;
        }

        private sealed class NoiseRippleBehaviour : MonoBehaviour
        {
            private SpriteRenderer sr;
            private float maxScale;
            private float duration;
            private Color baseColor;
            private float elapsed;

            public void Play(float targetRadius, float durationSeconds, Color color)
            {
                sr = GetComponent<SpriteRenderer>();
                maxScale = targetRadius;
                duration = Mathf.Max(0.15f, durationSeconds);
                baseColor = color;
                elapsed = 0f;
                transform.localScale = Vector3.one * 0.25f;
                StartCoroutine(AnimateRoutine());
            }

            private IEnumerator AnimateRoutine()
            {
                while (elapsed < duration)
                {
                    elapsed += Time.deltaTime;
                    float t = Mathf.Clamp01(elapsed / duration);
                    float eased = 1f - Mathf.Pow(1f - t, 2f);
                    float scale = Mathf.Lerp(0.25f, maxScale, eased);
                    transform.localScale = new Vector3(scale, scale, 1f);

                    if (sr != null)
                    {
                        Color c = baseColor;
                        c.a = baseColor.a * (1f - t);
                        sr.color = c;
                    }

                    yield return null;
                }

                Destroy(gameObject);
            }
        }
    }
}
