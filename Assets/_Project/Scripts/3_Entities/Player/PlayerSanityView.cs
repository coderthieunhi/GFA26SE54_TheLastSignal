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
        private Vector3 vignetteBasePosition;
        private bool wasBreakingState;
        private Texture2D runtimeVignetteTex;
        private Sprite runtimeVignetteSprite;

        private void Awake()
        {
            sanityState = GetComponent<PlayerSanityState>();

            if (vignetteImage == null)
            {
                EnsureProceduralVignette();
            }

            if (vignetteImage != null)
            {
                vignetteBasePosition = vignetteImage.rectTransform.localPosition;
                vignetteImage.enabled = false;
            }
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
        }

        private void Update()
        {
            if (config == null && Core.GameManager.Instance != null)
            {
                config = Core.GameManager.Instance.SanityConfig;
            }

            if (!IsLocallyOwned() || vignetteImage == null || config == null)
            {
                return;
            }

            if (TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible ||
                TheLastSignal.UI.HUDManager.IsEndMatchVisible ||
                (Core.GameManager.Instance != null && !Core.GameManager.Instance.IsPlaying))
            {
                if (vignetteImage.enabled) vignetteImage.enabled = false;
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
            }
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
            currentSanity = newSanity;
            if (config == null && Core.GameManager.Instance != null)
            {
                config = Core.GameManager.Instance.SanityConfig;
            }

            if (IsLocallyOwned() && config != null)
            {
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
