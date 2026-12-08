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
        private Texture2D runtimePhantomTex;
        private Sprite runtimePhantomSprite;
        private float nextPhantomVisualTime = 8f;
        private float phantomFlashEndTime = -1f;
        private float phantomFlashDuration = 0.3f;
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
                return;
            }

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

            GameObject go = new GameObject("Screen_Sanity_Phantom", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(hudGo.transform, false);
            go.transform.SetAsFirstSibling();

            phantomShadowImage = go.GetComponent<Image>();
            phantomShadowImage.sprite = runtimePhantomSprite;
            phantomShadowImage.color = new Color(0.05f, 0.02f, 0.06f, 0f);
            phantomShadowImage.raycastTarget = false;
            phantomShadowImage.enabled = false;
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
                if (phantomShadowImage != null && phantomShadowImage.enabled) phantomShadowImage.enabled = false;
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

            UpdatePeripheralPhantomFlash(level == SanityLevel.Breaking);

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

        private void UpdatePeripheralPhantomFlash(bool isBreaking)
        {
            if (phantomShadowImage == null) return;

            if (!isBreaking)
            {
                if (phantomShadowImage.enabled) phantomShadowImage.enabled = false;
                phantomFlashEndTime = -1f;
                return;
            }

            float now = Time.time;
            if (phantomFlashEndTime < 0f && now >= nextPhantomVisualTime)
            {
                phantomFlashDuration = Random.Range(0.25f, 0.38f);
                phantomFlashEndTime = now + phantomFlashDuration;
                nextPhantomVisualTime = now + Random.Range(6f, 11f);
                phantomOnLeftEdge = Random.value >= 0.5f;
            }

            if (now <= phantomFlashEndTime)
            {
                float progress = 1f - Mathf.Clamp01((phantomFlashEndTime - now) / Mathf.Max(0.05f, phantomFlashDuration));
                float alpha = Mathf.Sin(progress * Mathf.PI) * 0.62f;
                float edgeX = phantomOnLeftEdge
                    ? Mathf.Lerp(0.02f, 0.14f, progress)
                    : Mathf.Lerp(0.86f, 0.98f, progress);

                RectTransform rt = phantomShadowImage.rectTransform;
                rt.anchorMin = new Vector2(edgeX - 0.05f, 0.12f);
                rt.anchorMax = new Vector2(edgeX + 0.05f, 0.88f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;

                phantomShadowImage.enabled = true;
                phantomShadowImage.color = new Color(0.06f, 0.02f, 0.08f, alpha);
            }
            else
            {
                if (phantomShadowImage.enabled) phantomShadowImage.enabled = false;
                phantomFlashEndTime = -1f;
            }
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
