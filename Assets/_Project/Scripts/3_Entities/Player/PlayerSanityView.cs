using UnityEngine;
using UnityEngine.UI;
using Unity.Netcode;
using TheLastSignal.Core.Audio;
using TheLastSignal.Systems.Sanity;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Purely visual reaction to this player's own replicated sanity (vignette/desaturation + a
    /// low-sanity hallucination flicker). Subscribes to PlayerSanityState.OnSanityChanged and never
    /// computes or writes sanity state itself, per ARCHITECTURE_RULES.md Rule 2. Only active for the
    /// local/owning player — a teammate's screen must not react to your sanity.
    ///
    /// The hallucination effect is client-only and purely cosmetic (a UI flicker/shake driven by
    /// Random/Time): it never reads the Shade's position, state, or any other hidden information, per
    /// the design brief's explicit constraint.
    /// </summary>
    [RequireComponent(typeof(PlayerSanityState))]
    public class PlayerSanityView : MonoBehaviour
    {
        [Header("Vignette (optional — safe to leave unassigned)")]
        [SerializeField] private Image vignetteImage;
        [SerializeField] private Color vignetteColor = new Color(0.4f, 0f, 0.05f, 1f);
        [SerializeField, Range(0f, 1f)] private float maxVignetteAlpha = 0.6f;

        [Header("Hallucination (Breaking level only)")]
        [SerializeField] private float hallucinationFlickerSpeed = 7f;
        [SerializeField, Range(0f, 0.3f)] private float hallucinationShakeAmount = 0.08f;

        private PlayerSanityState sanityState;
        private SanityConfigSO config;
        private float currentSanity = 100f;
        private float previousSanity = 100f;
        private Vector3 vignetteBasePosition;
        private bool wasBreakingState;
        private Texture2D runtimeVignetteTex;
        private Sprite runtimeVignetteSprite;
        private Image phantomShadowImage;
        private Image phantomEyesImage;
        private Texture2D runtimePhantomTex;
        private Sprite runtimePhantomSprite;
        private Texture2D runtimePhantomEyesTex;
        private Sprite runtimePhantomEyesSprite;
        private Sprite[] cachedShadeSilhouettes;
        private GameObject worldPhantomEyesGo;
        private SpriteRenderer worldPhantomEyesSr;
        private float worldEyesEndTime = -1f;
        private float worldEyesDuration = 0.45f;
        private float nextPhantomVisualTime = 8f;
        private float phantomFlashEndTime = -1f;
        private float phantomFlashDuration = 0.28f;
        private float phantomPeakAlpha = 0.68f;
        private bool phantomOnLeftEdge = true;
        private float nextPhantomAudioTime = 14f;
        private float nextHeartbeatTime = 3f;

        private void Awake()
        {
            sanityState = GetComponent<PlayerSanityState>();

            if (vignetteImage == null)
            {
                EnsureProceduralVignette();
            }

            if (phantomShadowImage == null)
            {
                EnsureProceduralPhantomShadow();
            }

            if (vignetteImage != null)
            {
                vignetteBasePosition = vignetteImage.rectTransform.localPosition;
                vignetteImage.enabled = false;
            }
        }

        private void EnsureProceduralPhantomShadow()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer) return;
            if (!IsLocallyOwned()) return;

            GameObject hudGo = GameObject.Find("HUD_Canvas");
            if (hudGo == null) return;

            Transform existing = hudGo.transform.Find("Screen_Sanity_Phantom");
            if (existing != null)
            {
                phantomShadowImage = existing.GetComponent<Image>();
                Transform eyesChild = existing.Find("PhantomEyes");
                if (eyesChild != null) phantomEyesImage = eyesChild.GetComponent<Image>();
                return;
            }

            // Load real Shade idle sprites for terrifying peripheral hallucinations (client-only, never leaks real Shade position)
            if (cachedShadeSilhouettes == null || cachedShadeSilhouettes.Length == 0)
            {
                cachedShadeSilhouettes = Resources.LoadAll<Sprite>("Monster/Shade_Idle_8Dir");
            }

            Sprite silhouetteSprite = (cachedShadeSilhouettes != null && cachedShadeSilhouettes.Length > 0)
                ? cachedShadeSilhouettes[0]
                : null;

            if (silhouetteSprite == null)
            {
                const int width = 32;
                const int height = 64;
                runtimePhantomTex = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };

                Vector2 center = new Vector2((width - 1) * 0.5f, (height - 1) * 0.5f);
                for (int y = 0; y < height; y++)
                {
                    float ny = (y - center.y) / Mathf.Max(1f, center.y);
                    for (int x = 0; x < width; x++)
                    {
                        float nx = (x - center.x) / Mathf.Max(1f, center.x);
                        float dist = Mathf.Sqrt(nx * nx * 1.35f + ny * ny * 0.55f);
                        float alpha = Mathf.Pow(Mathf.Clamp01(1f - dist), 1.6f);
                        runtimePhantomTex.SetPixel(x, y, new Color(0.03f, 0.01f, 0.04f, alpha));
                    }
                }
                runtimePhantomTex.Apply();
                runtimePhantomSprite = Sprite.Create(runtimePhantomTex, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f));
                silhouetteSprite = runtimePhantomSprite;
            }

            GameObject go = new GameObject("Screen_Sanity_Phantom", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(hudGo.transform, false);
            go.transform.SetAsFirstSibling();

            phantomShadowImage = go.GetComponent<Image>();
            phantomShadowImage.sprite = silhouetteSprite;
            phantomShadowImage.preserveAspect = true;
            phantomShadowImage.color = new Color(0.04f, 0.02f, 0.06f, 0f);
            phantomShadowImage.raycastTarget = false;
            phantomShadowImage.enabled = false;

            EnsurePhantomEyesSprite();
            GameObject eyesGo = new GameObject("PhantomEyes", typeof(RectTransform), typeof(Image));
            eyesGo.transform.SetParent(go.transform, false);
            RectTransform ert = eyesGo.GetComponent<RectTransform>();
            ert.anchorMin = new Vector2(0.32f, 0.62f);
            ert.anchorMax = new Vector2(0.68f, 0.74f);
            ert.offsetMin = Vector2.zero;
            ert.offsetMax = Vector2.zero;
            phantomEyesImage = eyesGo.GetComponent<Image>();
            phantomEyesImage.sprite = runtimePhantomEyesSprite;
            phantomEyesImage.preserveAspect = true;
            phantomEyesImage.color = new Color(1.0f, 0.16f, 0.22f, 0f);
            phantomEyesImage.raycastTarget = false;
            phantomEyesImage.enabled = false;
        }

        private static float SmoothStep01(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private void EnsurePhantomEyesSprite()
        {
            if (runtimePhantomEyesSprite != null) return;

            const int w = 64;
            const int h = 16;
            runtimePhantomEyesTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < h; y++)
            {
                float ny = (y + 0.5f) / h * 2f - 1f;
                for (int x = 0; x < w; x++)
                {
                    float nx = (x + 0.5f) / w * 2f - 1f;
                    float leftEye = Vector2.Distance(new Vector2(nx, ny * 0.65f), new Vector2(-0.34f, 0f));
                    float rightEye = Vector2.Distance(new Vector2(nx, ny * 0.65f), new Vector2(0.34f, 0f));
                    float a = Mathf.Clamp01(Mathf.Max(
                        SmoothStep01(0.18f, 0.03f, leftEye),
                        SmoothStep01(0.18f, 0.03f, rightEye)));
                    runtimePhantomEyesTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            runtimePhantomEyesTex.Apply();
            runtimePhantomEyesSprite = Sprite.Create(runtimePhantomEyesTex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 42f);
        }

        private void EnsureProceduralVignette()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer) return;
            if (!IsLocallyOwned()) return;

            GameObject hudGo = GameObject.Find("HUD_Canvas");
            if (hudGo == null) return;

            Transform existing = hudGo.transform.Find("Screen_Sanity_Vignette");
            if (existing != null)
            {
                vignetteImage = existing.GetComponent<Image>();
                return;
            }

            const int size = 64;
            runtimeVignetteTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            float maxDist = center.magnitude;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float normDist = Vector2.Distance(new Vector2(x, y), center) / maxDist;
                    float alpha = Mathf.Pow(Mathf.Clamp01((normDist - 0.32f) / 0.68f), 1.8f);
                    runtimeVignetteTex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            runtimeVignetteTex.Apply();
            runtimeVignetteSprite = Sprite.Create(runtimeVignetteTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));

            GameObject go = new GameObject("Screen_Sanity_Vignette", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(hudGo.transform, false);
            go.transform.SetAsFirstSibling();
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            vignetteImage = go.GetComponent<Image>();
            vignetteImage.sprite = runtimeVignetteSprite;
            vignetteImage.color = new Color(vignetteColor.r, vignetteColor.g, vignetteColor.b, 0f);
            vignetteImage.raycastTarget = false;
            vignetteImage.enabled = false;
        }

        private void OnDestroy()
        {
            if (worldPhantomEyesGo != null)
            {
                Destroy(worldPhantomEyesGo);
                worldPhantomEyesGo = null;
                worldPhantomEyesSr = null;
            }
            if (runtimePhantomEyesSprite != null)
            {
                Destroy(runtimePhantomEyesSprite);
                runtimePhantomEyesSprite = null;
            }
            if (runtimePhantomEyesTex != null)
            {
                Destroy(runtimePhantomEyesTex);
                runtimePhantomEyesTex = null;
            }
            if (runtimePhantomSprite != null)
            {
                Destroy(runtimePhantomSprite);
                runtimePhantomSprite = null;
            }
            if (runtimePhantomTex != null)
            {
                Destroy(runtimePhantomTex);
                runtimePhantomTex = null;
            }
            if (runtimeVignetteSprite != null)
            {
                Destroy(runtimeVignetteSprite);
                runtimeVignetteSprite = null;
            }
            if (runtimeVignetteTex != null)
            {
                Destroy(runtimeVignetteTex);
                runtimeVignetteTex = null;
            }
        }

        /// <summary>Lets GameManager/a HUD factory supply the thresholds this view classifies against,
        /// without this purely-visual class owning its own copy of balance data.</summary>
        public void SetConfig(SanityConfigSO sanityConfig)
        {
            config = sanityConfig;
        }

        private void OnEnable()
        {
            if (sanityState != null)
            {
                sanityState.OnSanityChanged += HandleSanityChanged;
            }
        }

        private void OnDisable()
        {
            if (sanityState != null)
            {
                sanityState.OnSanityChanged -= HandleSanityChanged;
            }

            if (vignetteImage != null)
            {
                vignetteImage.rectTransform.localPosition = vignetteBasePosition;
            }
            if (phantomShadowImage != null)
            {
                phantomShadowImage.enabled = false;
            }
            if (phantomEyesImage != null)
            {
                phantomEyesImage.enabled = false;
            }
            if (worldPhantomEyesGo != null)
            {
                worldPhantomEyesGo.SetActive(false);
            }
        }

        private void Update()
        {
            if (config == null && Core.GameManager.Instance != null)
            {
                config = Core.GameManager.Instance.SanityConfig;
            }

            if (!IsLocallyOwned() || config == null)
            {
                if (phantomShadowImage != null && phantomShadowImage.enabled) phantomShadowImage.enabled = false;
                return;
            }

            if (vignetteImage == null)
            {
                EnsureProceduralVignette();
                if (vignetteImage != null)
                {
                    vignetteBasePosition = vignetteImage.rectTransform.localPosition;
                }
            }

            if (phantomShadowImage == null)
            {
                EnsureProceduralPhantomShadow();
            }

            if (vignetteImage == null)
            {
                if (phantomShadowImage != null && phantomShadowImage.enabled) phantomShadowImage.enabled = false;
                return;
            }

            if (TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible ||
                TheLastSignal.UI.HUDManager.IsEndMatchVisible ||
                (Core.GameManager.Instance != null && !Core.GameManager.Instance.IsPlaying))
            {
                if (vignetteImage.enabled) vignetteImage.enabled = false;
                HideAllPhantomHallucinations();
                return;
            }

            SanityLevel level = config.LevelFor(currentSanity);
            if (level == SanityLevel.Breaking || level == SanityLevel.Distressed)
            {
                if (Time.time >= nextMurmurTime)
                {
                    nextMurmurTime = Time.time + Random.Range(15f, 25f);
                    GameAudioDirector.PlaySanityMurmur();
                }

                if (Time.time >= nextPhantomAudioTime)
                {
                    nextPhantomAudioTime = level == SanityLevel.Breaking
                        ? Time.time + Random.Range(7f, 13f)
                        : Time.time + Random.Range(13f, 21f);
                    GameAudioDirector.PlaySanityPhantomCue();
                }
            }

            if (level == SanityLevel.Breaking && Time.time >= nextHeartbeatTime)
            {
                nextHeartbeatTime = Time.time + Random.Range(2.0f, 2.8f);
                GameAudioDirector.PlaySanityHeartbeat();
            }

            UpdateHallucinations(level);

            if (level != SanityLevel.Breaking)
            {
                if (wasBreakingState)
                {
                    wasBreakingState = false;
                    vignetteImage.rectTransform.localPosition = vignetteBasePosition;
                }
                return;
            }
            wasBreakingState = true;

            // Cosmetic-only flicker/shake: derived purely from Time and Random, never from any
            // gameplay state (positions, Shade data, etc.) per the design's hidden-information rule.
            float flicker = 0.5f + 0.5f * Mathf.Sin(Time.time * hallucinationFlickerSpeed);
            Color c = vignetteColor;
            c.a = Mathf.Lerp(maxVignetteAlpha * 0.7f, maxVignetteAlpha, flicker);
            vignetteImage.color = c;

            Vector2 shakeOffset = Random.insideUnitCircle * hallucinationShakeAmount * 10f;
            vignetteImage.rectTransform.localPosition = vignetteBasePosition + (Vector3)shakeOffset;
        }

        private void HideAllPhantomHallucinations()
        {
            if (phantomShadowImage != null && phantomShadowImage.enabled) phantomShadowImage.enabled = false;
            if (phantomEyesImage != null && phantomEyesImage.enabled) phantomEyesImage.enabled = false;
            if (worldPhantomEyesGo != null && worldPhantomEyesGo.activeSelf) worldPhantomEyesGo.SetActive(false);
            phantomFlashEndTime = -1f;
            worldEyesEndTime = -1f;
        }

        private void UpdateHallucinations(SanityLevel level)
        {
            bool active = level == SanityLevel.Distressed || level == SanityLevel.Breaking;
            if (!active)
            {
                HideAllPhantomHallucinations();
                return;
            }

            bool isBreaking = level == SanityLevel.Breaking;
            float now = Time.time;

            if (phantomFlashEndTime < 0f && worldEyesEndTime < 0f && now >= nextPhantomVisualTime)
            {
                nextPhantomVisualTime = isBreaking
                    ? now + Random.Range(6f, 11f)
                    : now + Random.Range(16f, 26f);

                // Strictly Random/Time-driven (never reads real Shade state/position)
                if (Random.value < 0.55f)
                {
                    // Mode 1: Peripheral Shade silhouette dart across screen edge
                    phantomFlashDuration = Random.Range(0.20f, 0.32f);
                    phantomFlashEndTime = now + phantomFlashDuration;
                    phantomPeakAlpha = isBreaking ? 0.68f : 0.38f;
                    phantomOnLeftEdge = Random.value >= 0.5f;

                    if (phantomShadowImage != null && cachedShadeSilhouettes != null && cachedShadeSilhouettes.Length > 0)
                    {
                        phantomShadowImage.sprite = cachedShadeSilhouettes[Random.Range(0, cachedShadeSilhouettes.Length)];
                    }
                }
                else
                {
                    // Mode 2: World-space phantom eyes blinking in darkness around player
                    SpawnWorldPhantomEyes(isBreaking);
                }
            }

            // Update Mode 1: Peripheral Shade Silhouette
            if (phantomShadowImage != null)
            {
                if (now <= phantomFlashEndTime)
                {
                    float progress = 1f - Mathf.Clamp01((phantomFlashEndTime - now) / Mathf.Max(0.05f, phantomFlashDuration));
                    float alpha = Mathf.Sin(progress * Mathf.PI) * phantomPeakAlpha;
                    float edgeX = phantomOnLeftEdge
                        ? Mathf.Lerp(-0.02f, 0.14f, progress)
                        : Mathf.Lerp(0.86f, 1.02f, progress);

                    RectTransform rt = phantomShadowImage.rectTransform;
                    rt.anchorMin = new Vector2(edgeX - 0.08f, 0.10f);
                    rt.anchorMax = new Vector2(edgeX + 0.08f, 0.86f);
                    rt.offsetMin = Vector2.zero;
                    rt.offsetMax = Vector2.zero;
                    rt.localScale = new Vector3(phantomOnLeftEdge ? 1f : -1f, 1f, 1f);

                    phantomShadowImage.enabled = true;
                    phantomShadowImage.color = new Color(0.03f, 0.01f, 0.05f, alpha);
                    if (phantomEyesImage != null)
                    {
                        phantomEyesImage.enabled = true;
                        phantomEyesImage.color = new Color(1.0f, 0.16f, 0.24f, alpha * 1.15f);
                    }
                }
                else
                {
                    if (phantomShadowImage.enabled) phantomShadowImage.enabled = false;
                    if (phantomEyesImage != null && phantomEyesImage.enabled) phantomEyesImage.enabled = false;
                    phantomFlashEndTime = -1f;
                }
            }

            // Update Mode 2: World-space phantom eyes
            if (worldPhantomEyesGo != null && worldPhantomEyesSr != null)
            {
                if (now <= worldEyesEndTime)
                {
                    float progress = 1f - Mathf.Clamp01((worldEyesEndTime - now) / Mathf.Max(0.05f, worldEyesDuration));
                    // Sharp blink open & snap shut
                    float blink = Mathf.Sin(progress * Mathf.PI);
                    Color ec = worldPhantomEyesSr.color;
                    ec.a = Mathf.Pow(blink, 0.45f) * (isBreaking ? 0.92f : 0.62f);
                    worldPhantomEyesSr.color = ec;
                    worldPhantomEyesGo.transform.localScale = new Vector3(1.1f, Mathf.Lerp(0.15f, 1.0f, blink), 1f);
                }
                else
                {
                    if (worldPhantomEyesGo.activeSelf) worldPhantomEyesGo.SetActive(false);
                    worldEyesEndTime = -1f;
                }
            }
        }

        private void SpawnWorldPhantomEyes(bool isBreaking)
        {
            EnsurePhantomEyesSprite();
            if (worldPhantomEyesGo == null)
            {
                worldPhantomEyesGo = new GameObject("FX_Sanity_PhantomEyes");
                worldPhantomEyesSr = worldPhantomEyesGo.AddComponent<SpriteRenderer>();
                worldPhantomEyesSr.sprite = runtimePhantomEyesSprite;
                worldPhantomEyesSr.sortingLayerName = "Characters";
                worldPhantomEyesSr.sortingOrder = 32;
            }

            float angle = Random.Range(0f, Mathf.PI * 2f);
            float dist = Random.Range(4.2f, 5.8f);
            Vector2 offset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dist;
            worldPhantomEyesGo.transform.position = (Vector2)transform.position + offset;
            worldPhantomEyesSr.color = isBreaking
                ? new Color(1.0f, 0.14f, 0.22f, 0.85f)
                : new Color(0.24f, 0.92f, 1.0f, 0.60f);
            worldPhantomEyesGo.SetActive(true);

            worldEyesDuration = 0.45f;
            worldEyesEndTime = Time.time + worldEyesDuration;
        }

        private bool IsLocallyOwned()
        {
            bool networkSessionActive = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            return !networkSessionActive || (sanityState != null && sanityState.IsOwner);
        }

        private SanityLevel lastSanityLevel = SanityLevel.Normal;
        private bool sanityLevelInitialized = false;
        private float nextMurmurTime = 12f;

        private void HandleSanityChanged(float newSanity)
        {
            float prev = previousSanity;
            previousSanity = newSanity;
            currentSanity = newSanity;
            if (config == null && Core.GameManager.Instance != null)
            {
                config = Core.GameManager.Instance.SanityConfig;
            }

            if (IsLocallyOwned() && config != null)
            {
                if (sanityLevelInitialized &&
                    (Core.GameManager.Instance == null || Core.GameManager.Instance.IsPlaying) &&
                    newSanity - prev >= 8f)
                {
                    GameAudioDirector.PlaySanityRelief();
                }

                SanityLevel level = config.LevelFor(newSanity);
                if (sanityLevelInitialized && level > lastSanityLevel &&
                    (level == SanityLevel.Distressed || level == SanityLevel.Breaking))
                {
                    GameAudioDirector.PlaySanityThresholdCue(level == SanityLevel.Breaking);
                    nextMurmurTime = Time.time + Random.Range(12f, 20f);
                }
                lastSanityLevel = level;
                sanityLevelInitialized = true;
            }

            if (vignetteImage == null && IsLocallyOwned())
            {
                EnsureProceduralVignette();
                if (vignetteImage != null)
                {
                    vignetteBasePosition = vignetteImage.rectTransform.localPosition;
                }
            }

            if (vignetteImage == null)
            {
                return;
            }

            if (!IsLocallyOwned())
            {
                vignetteImage.enabled = false;
                return;
            }

            float maxSanity = config != null ? config.MaxSanity : 100f;
            float darkness = maxSanity > 0.01f ? 1f - Mathf.Clamp01(newSanity / maxSanity) : 0f;

            if (darkness <= 0.005f)
            {
                vignetteImage.enabled = false;
                return;
            }

            vignetteImage.enabled = true;
            Color c = vignetteColor;
            c.a = darkness * maxVignetteAlpha;
            vignetteImage.color = c;
        }
    }
}
