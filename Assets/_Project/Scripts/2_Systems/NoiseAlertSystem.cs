using System.Collections;
using UnityEngine;
using TheLastSignal.Entities.Monster;

namespace TheLastSignal.Systems
{
    /// <summary>
    /// Emits localized acoustic ripples (sprint footsteps, door toggles, minigame malfunctions)
    /// that alert nearby AI Shades to investigate without adding noisy HUD meters.
    /// </summary>
    public static class NoiseAlertSystem
    {
        private static Sprite cachedRingSprite;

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
