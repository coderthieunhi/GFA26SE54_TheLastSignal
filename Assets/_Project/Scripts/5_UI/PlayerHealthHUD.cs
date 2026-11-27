using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// In-game Screen HUD for Survivor Health & Vital Signs.
    /// Features:
    /// - Smooth health bar with delayed ghost damage-drop animation.
    /// - Color grading (Healthy Green -> Warning Orange -> Critical Red -> Downed Pulsing Red).
    /// - Numerical HP counter (Current / Max).
    /// - Status badge (STABLE, INJURED, CRITICAL, DOWNED).
    /// - Screen edge damage flash effect when hurt.
    /// - Auto-builds its UI inside HUD_Canvas if not manually wired in inspector.
    /// Strictly visual, adheres to ARCHITECTURE_RULES.md Rule 2.
    /// </summary>
    public class PlayerHealthHUD : MonoBehaviour
    {
        [Header("Manual UI Bindings (Optional - Auto-generates if empty)")]
        [SerializeField] private GameObject hudPanel;
        [SerializeField] private Image healthFillImage;
        [SerializeField] private Image ghostFillImage;
        [SerializeField] private TextMeshProUGUI hpText;
        [SerializeField] private TextMeshProUGUI statusBadgeText;
        [SerializeField] private Image sanityFillImage;
        [SerializeField] private TextMeshProUGUI sanityText;
        [SerializeField] private Image damageFlashOverlay;

        [Header("Color Tuning")]
        [SerializeField] private Color healthyColor = new Color(0.18f, 0.80f, 0.44f, 1f);   // #2ECC71
        [SerializeField] private Color warningColor = new Color(0.95f, 0.61f, 0.07f, 1f);   // #F39C12
        [SerializeField] private Color criticalColor = new Color(0.91f, 0.30f, 0.24f, 1f);  // #E74C3C
        [SerializeField] private Color downedColor = new Color(1.0f, 0.15f, 0.15f, 1f);
        [SerializeField] private Color sanityNormalColor = new Color(0.22f, 0.74f, 0.97f, 1f);
        [SerializeField] private Color sanityUneasyColor = new Color(0.55f, 0.50f, 0.96f, 1f);
        [SerializeField] private Color sanityDistressedColor = new Color(0.96f, 0.62f, 0.04f, 1f);
        [SerializeField] private Color sanityBreakingColor = new Color(0.92f, 0.22f, 0.45f, 1f);

        [Header("Animation")]
        [SerializeField] private float ghostLagSpeed = 2.5f;

        private static Sprite cachedWhiteFillSprite;
        private PlayerHealth boundPlayerHealth;
        private PlayerSanityState boundSanityState;
        private Coroutine flashCoroutine;
        private float lastKnownHealth = 100f;

        private void OnEnable()
        {
            PlayerHealth.OnLocalPlayerHealthSpawned += BindToPlayer;
            PlayerHealth.OnLocalPlayerHealthDespawned += UnbindFromPlayer;

            if (PlayerHealth.Local != null)
            {
                BindToPlayer(PlayerHealth.Local);
            }
        }

        private void OnDisable()
        {
            PlayerHealth.OnLocalPlayerHealthSpawned -= BindToPlayer;
            PlayerHealth.OnLocalPlayerHealthDespawned -= UnbindFromPlayer;

            if (boundPlayerHealth != null)
            {
                UnbindFromPlayer(boundPlayerHealth);
            }
        }

        private void Start()
        {
            EnsureUIElements();

            if (boundPlayerHealth == null && PlayerHealth.Local != null)
            {
                BindToPlayer(PlayerHealth.Local);
            }
        }

        private void Update()
        {
            // Hide Survivor Health HUD when local player is acting as The Shade
            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            if (hudPanel != null && hudPanel.activeSelf == isMonster)
            {
                hudPanel.SetActive(!isMonster);
            }

            // Smoothly animate ghost fill bar toward current fill
            if (healthFillImage != null && ghostFillImage != null)
            {
                if (ghostFillImage.fillAmount > healthFillImage.fillAmount)
                {
                    ghostFillImage.fillAmount = Mathf.MoveTowards(
                        ghostFillImage.fillAmount,
                        healthFillImage.fillAmount,
                        ghostLagSpeed * Time.deltaTime
                    );
                }
                else
                {
                    ghostFillImage.fillAmount = healthFillImage.fillAmount;
                }
            }

            // Pulsing badge when downed, or low-Sanity debuff warning while Alive (F-09)
            if (boundPlayerHealth != null && statusBadgeText != null)
            {
                if (boundPlayerHealth.IsDowned)
                {
                    float alpha = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
                    statusBadgeText.color = new Color(downedColor.r, downedColor.g, downedColor.b, alpha);
                }
                else if (boundPlayerHealth.IsAlive && boundPlayerHealth.TryGetComponent(out PlayerSanityState sanity))
                {
                    statusBadgeText.color = Color.white;
                    var cfg = TheLastSignal.Core.GameManager.Instance != null ? TheLastSignal.Core.GameManager.Instance.SanityConfig : null;
                    float distressed = cfg != null ? cfg.DistressedThreshold : 40f;
                    float breaking = cfg != null ? cfg.BreakingThreshold : 15f;

                    if (sanity.Sanity <= breaking)
                    {
                        float spdMult = cfg != null ? cfg.BreakingMoveSpeedMultiplier : 0.76f;
                        int slowPct = Mathf.RoundToInt((1f - spdMult) * 100f);
                        statusBadgeText.text = $"<b><color=#EF4444>[BREAKING: -{slowPct}% SPD | +1 STAGE]</color></b>";
                    }
                    else if (sanity.Sanity <= distressed)
                    {
                        float spdMult = cfg != null ? cfg.DistressedMoveSpeedMultiplier : 0.88f;
                        int slowPct = Mathf.RoundToInt((1f - spdMult) * 100f);
                        statusBadgeText.text = $"<b><color=#F59E0B>[DISTRESSED: -{slowPct}% SPD]</color></b>";
                    }
                    else
                    {
                        float ratio = boundPlayerHealth.HealthPercent;
                        statusBadgeText.text = ratio > 0.5f ? "<color=#2ECC71>[STABLE]</color>" :
                            (ratio > 0.25f ? "<color=#F39C12>[WARNING]</color>" : "<color=#E74C3C>[CRITICAL]</color>");
                    }
                }
            }
        }

        public void BindToPlayer(PlayerHealth playerHealth)
        {
            if (playerHealth == null || boundPlayerHealth == playerHealth) return;

            if (boundPlayerHealth != null)
            {
                UnbindFromPlayer(boundPlayerHealth);
            }

            boundPlayerHealth = playerHealth;
            boundPlayerHealth.OnHealthChanged += HandleHealthChanged;
            boundPlayerHealth.OnLifeStateChanged += HandleLifeStateChanged;

            boundSanityState = boundPlayerHealth.GetComponent<PlayerSanityState>();
            if (boundSanityState != null)
            {
                boundSanityState.OnSanityChanged += HandleSanityChanged;
            }

            lastKnownHealth = boundPlayerHealth.CurrentHealth;

            EnsureUIElements();
            if (hudPanel != null) hudPanel.SetActive(true);

            UpdateHealthVisuals(boundPlayerHealth.CurrentHealth, boundPlayerHealth.MaxHealth, false);
            UpdateLifeStateVisuals(boundPlayerHealth.LifeState);
            UpdateSanityVisuals(boundSanityState != null ? boundSanityState.Sanity : 100f);
        }

        public void UnbindFromPlayer(PlayerHealth playerHealth)
        {
            if (boundSanityState != null)
            {
                boundSanityState.OnSanityChanged -= HandleSanityChanged;
                boundSanityState = null;
            }

            if (boundPlayerHealth == playerHealth && boundPlayerHealth != null)
            {
                boundPlayerHealth.OnHealthChanged -= HandleHealthChanged;
                boundPlayerHealth.OnLifeStateChanged -= HandleLifeStateChanged;
                boundPlayerHealth = null;
            }
        }

        private void HandleHealthChanged(float current, float max)
        {
            bool tookDamage = current < lastKnownHealth;
            lastKnownHealth = current;

            UpdateHealthVisuals(current, max, tookDamage);
        }

        private void HandleLifeStateChanged(PlayerLifeState state)
        {
            UpdateLifeStateVisuals(state);
        }

        private void HandleSanityChanged(float sanityValue)
        {
            UpdateSanityVisuals(sanityValue);
        }

        private void UpdateSanityVisuals(float sanityValue)
        {
            var cfg = TheLastSignal.Core.GameManager.Instance != null ? TheLastSignal.Core.GameManager.Instance.SanityConfig : null;
            float maxSanity = cfg != null && cfg.MaxSanity > 0.01f ? cfg.MaxSanity : 100f;
            float ratio = Mathf.Clamp01(sanityValue / maxSanity);

            float uneasy = cfg != null ? cfg.UneasyThreshold : 70f;
            float distressed = cfg != null ? cfg.DistressedThreshold : 40f;
            float breaking = cfg != null ? cfg.BreakingThreshold : 15f;

            Color barColor;
            string stateLabel;
            if (sanityValue <= breaking)
            {
                barColor = sanityBreakingColor;
                stateLabel = "BREAKING";
            }
            else if (sanityValue <= distressed)
            {
                barColor = sanityDistressedColor;
                stateLabel = "DISTRESSED";
            }
            else if (sanityValue <= uneasy)
            {
                barColor = sanityUneasyColor;
                stateLabel = "UNEASY";
            }
            else
            {
                barColor = sanityNormalColor;
                stateLabel = "CALM";
            }

            if (sanityFillImage != null)
            {
                sanityFillImage.fillAmount = ratio;
                sanityFillImage.color = barColor;
                RectTransform rt = sanityFillImage.rectTransform;
                if (rt != null)
                {
                    rt.anchorMax = new Vector2(ratio, 1f);
                }
            }

            if (sanityText != null)
            {
                int curInt = Mathf.CeilToInt(sanityValue);
                int maxInt = Mathf.CeilToInt(maxSanity);
                sanityText.text = $"SANITY <b>{curInt}</b> / {maxInt}  [{stateLabel}]";
            }
        }

        private void UpdateHealthVisuals(float current, float max, bool tookDamage)
        {
            float ratio = max > 0.001f ? Mathf.Clamp01(current / max) : 0f;

            if (healthFillImage != null)
            {
                healthFillImage.fillAmount = ratio;

                if (boundPlayerHealth != null && boundPlayerHealth.IsDowned)
                {
                    healthFillImage.color = downedColor;
                }
                else
                {
                    healthFillImage.color = ratio > 0.5f ? healthyColor : (ratio > 0.25f ? warningColor : criticalColor);
                }
            }

            if (hpText != null)
            {
                int curInt = Mathf.CeilToInt(current);
                int maxInt = Mathf.CeilToInt(max);
                hpText.text = $"<b>{curInt}</b> / {maxInt}";
            }

            if (statusBadgeText != null && (boundPlayerHealth == null || !boundPlayerHealth.IsDowned))
            {
                if (ratio > 0.5f)
                {
                    statusBadgeText.text = "<color=#2ECC71>[STABLE]</color>";
                }
                else if (ratio > 0.25f)
                {
                    statusBadgeText.text = "<color=#F39C12>[WARNING]</color>";
                }
                else if (ratio > 0f)
                {
                    statusBadgeText.text = "<color=#E74C3C>[CRITICAL]</color>";
                }
            }

            if (tookDamage)
            {
                TriggerDamageFlash();
            }
        }

        private void UpdateLifeStateVisuals(PlayerLifeState state)
        {
            if (statusBadgeText == null) return;

            switch (state)
            {
                case PlayerLifeState.Alive:
                    float ratio = boundPlayerHealth != null ? boundPlayerHealth.HealthPercent : 1f;
                    statusBadgeText.text = ratio > 0.5f ? "<color=#2ECC71>[STABLE]</color>" :
                        (ratio > 0.25f ? "<color=#F39C12>[WARNING]</color>" : "<color=#E74C3C>[CRITICAL]</color>");
                    break;

                case PlayerLifeState.Downed:
                    statusBadgeText.text = "<b><color=#FF2222>[DOWNED - NEED REVIVE]</color></b>";
                    if (healthFillImage != null)
                    {
                        healthFillImage.fillAmount = 0f;
                        healthFillImage.color = downedColor;
                    }
                    if (hpText != null)
                    {
                        hpText.text = $"<b>0</b> / {(boundPlayerHealth != null ? (int)boundPlayerHealth.MaxHealth : 100)}";
                    }
                    TriggerDamageFlash(0.6f);
                    break;

                case PlayerLifeState.Dead:
                    statusBadgeText.text = "<b><color=#7F8C8D>[ELIMINATED]</color></b>";
                    if (healthFillImage != null) healthFillImage.fillAmount = 0f;
                    break;

                case PlayerLifeState.Escaped:
                    statusBadgeText.text = "<b><color=#2ECC71>[ESCAPED — SPECTATING]</color></b>";
                    if (healthFillImage != null)
                    {
                        healthFillImage.fillAmount = 1f;
                        healthFillImage.color = healthyColor;
                    }
                    break;
            }
        }

        private void TriggerDamageFlash(float peakAlpha = 0.35f)
        {
            if (damageFlashOverlay == null) return;

            if (flashCoroutine != null) StopCoroutine(flashCoroutine);
            flashCoroutine = StartCoroutine(DamageFlashRoutine(peakAlpha));
        }

        private IEnumerator DamageFlashRoutine(float peakAlpha)
        {
            damageFlashOverlay.gameObject.SetActive(true);
            damageFlashOverlay.color = new Color(0.8f, 0.05f, 0.05f, peakAlpha);

            float elapsed = 0f;
            float duration = 0.35f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float alpha = Mathf.Lerp(peakAlpha, 0f, elapsed / duration);
                damageFlashOverlay.color = new Color(0.8f, 0.05f, 0.05f, alpha);
                yield return null;
            }

            damageFlashOverlay.color = Color.clear;
            damageFlashOverlay.gameObject.SetActive(false);
        }

        // =====================================================================
        // AUTO-GENERATION OF HUD UI
        // =====================================================================

        private static Sprite GetWhiteFillSprite()
        {
            if (cachedWhiteFillSprite != null) return cachedWhiteFillSprite;
            Texture2D tex = Texture2D.whiteTexture;
            cachedWhiteFillSprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            return cachedWhiteFillSprite;
        }

        private void EnsureUIElements()
        {
            if (hudPanel != null && healthFillImage != null && hpText != null && sanityFillImage != null && sanityText != null)
            {
                return;
            }

            // Find parent Canvas (preferably HUD_Canvas or any active Canvas)
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas == null)
            {
                GameObject canvasObj = GameObject.Find("HUD_Canvas");
                if (canvasObj != null) parentCanvas = canvasObj.GetComponent<Canvas>();
            }

            if (parentCanvas == null)
            {
                parentCanvas = FindAnyObjectByType<Canvas>();
            }

            if (parentCanvas == null) return;

            if (parentCanvas.renderMode == RenderMode.ScreenSpaceOverlay && parentCanvas.sortingOrder < 100)
            {
                parentCanvas.sortingOrder = 100;
            }

            Transform targetParent = parentCanvas.transform;
            Sprite whiteSprite = GetWhiteFillSprite();

            // Damage Flash Overlay (Full Screen)
            if (damageFlashOverlay == null)
            {
                GameObject flashObj = new GameObject("Screen_Damage_Flash");
                flashObj.transform.SetParent(targetParent, false);
                flashObj.transform.SetAsFirstSibling(); // Underneath text
                damageFlashOverlay = flashObj.AddComponent<Image>();
                damageFlashOverlay.color = Color.clear;
                damageFlashOverlay.raycastTarget = false;

                RectTransform flashRect = flashObj.GetComponent<RectTransform>();
                flashRect.anchorMin = Vector2.zero;
                flashRect.anchorMax = Vector2.one;
                flashRect.sizeDelta = Vector2.zero;
                flashObj.SetActive(false);
            }

            // Main Health + Sanity Panel (Bottom-Left)
            if (hudPanel == null)
            {
                hudPanel = new GameObject("Health_HUD_Panel");
                hudPanel.transform.SetParent(targetParent, false);

                RectTransform panelRect = hudPanel.AddComponent<RectTransform>();
                panelRect.anchorMin = new Vector2(0f, 0f);
                panelRect.anchorMax = new Vector2(0f, 0f);
                panelRect.pivot = new Vector2(0f, 0f);
                panelRect.anchoredPosition = new Vector2(30f, 30f);
                panelRect.sizeDelta = new Vector2(310f, 108f);

                Image panelBg = hudPanel.AddComponent<Image>();
                panelBg.color = new Color(0.06f, 0.08f, 0.11f, 0.88f);

                // Top Header Row: "SURVIVOR // VITAL SIGNS" + Status Badge
                GameObject headerRow = new GameObject("Header_Row");
                headerRow.transform.SetParent(hudPanel.transform, false);
                RectTransform headerRect = headerRow.AddComponent<RectTransform>();
                headerRect.anchorMin = new Vector2(0f, 1f);
                headerRect.anchorMax = new Vector2(1f, 1f);
                headerRect.pivot = new Vector2(0.5f, 1f);
                headerRect.anchoredPosition = new Vector2(0f, -8f);
                headerRect.sizeDelta = new Vector2(-24f, 20f);

                // Header Title
                GameObject titleObj = new GameObject("Title_Text");
                titleObj.transform.SetParent(headerRow.transform, false);
                TextMeshProUGUI titleText = titleObj.AddComponent<TextMeshProUGUI>();
                titleText.text = "<color=#00E5FF>SURVIVOR</color> // VITAL SIGNS";
                titleText.fontSize = 12.5f;
                titleText.fontStyle = FontStyles.Bold;
                titleText.alignment = TextAlignmentOptions.Left;
                RectTransform titleRect = titleObj.GetComponent<RectTransform>();
                titleRect.anchorMin = new Vector2(0f, 0f);
                titleRect.anchorMax = new Vector2(0.50f, 1f);
                titleRect.sizeDelta = Vector2.zero;

                // Status Badge Text
                GameObject badgeObj = new GameObject("Status_Badge");
                badgeObj.transform.SetParent(headerRow.transform, false);
                statusBadgeText = badgeObj.AddComponent<TextMeshProUGUI>();
                statusBadgeText.text = "<color=#2ECC71>[STABLE]</color>";
                statusBadgeText.fontSize = 11.5f;
                statusBadgeText.fontStyle = FontStyles.Bold;
                statusBadgeText.alignment = TextAlignmentOptions.Right;
                RectTransform badgeRect = badgeObj.GetComponent<RectTransform>();
                badgeRect.anchorMin = new Vector2(0.45f, 0f);
                badgeRect.anchorMax = new Vector2(1f, 1f);
                badgeRect.sizeDelta = Vector2.zero;

                // Health Bar Track
                GameObject barTrackObj = new GameObject("Health_Bar_Track");
                barTrackObj.transform.SetParent(hudPanel.transform, false);
                Image trackImage = barTrackObj.AddComponent<Image>();
                trackImage.color = new Color(0.15f, 0.08f, 0.08f, 0.95f);
                RectTransform trackRect = barTrackObj.GetComponent<RectTransform>();
                trackRect.anchorMin = new Vector2(0f, 1f);
                trackRect.anchorMax = new Vector2(1f, 1f);
                trackRect.pivot = new Vector2(0.5f, 1f);
                trackRect.anchoredPosition = new Vector2(0f, -34f);
                trackRect.sizeDelta = new Vector2(-24f, 24f);

                // Ghost Damage Fill Bar
                GameObject ghostObj = new GameObject("Ghost_Fill");
                ghostObj.transform.SetParent(barTrackObj.transform, false);
                ghostFillImage = ghostObj.AddComponent<Image>();
                ghostFillImage.sprite = whiteSprite;
                ghostFillImage.type = Image.Type.Filled;
                ghostFillImage.fillMethod = Image.FillMethod.Horizontal;
                ghostFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
                ghostFillImage.fillAmount = 1f;
                ghostFillImage.color = new Color(0.9f, 0.2f, 0.2f, 0.5f);
                RectTransform ghostRect = ghostObj.GetComponent<RectTransform>();
                ghostRect.anchorMin = Vector2.zero;
                ghostRect.anchorMax = Vector2.one;
                ghostRect.sizeDelta = Vector2.zero;

                // Main Health Fill Bar
                GameObject fillObj = new GameObject("Health_Fill");
                fillObj.transform.SetParent(barTrackObj.transform, false);
                healthFillImage = fillObj.AddComponent<Image>();
                healthFillImage.sprite = whiteSprite;
                healthFillImage.type = Image.Type.Filled;
                healthFillImage.fillMethod = Image.FillMethod.Horizontal;
                healthFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
                healthFillImage.fillAmount = 1f;
                healthFillImage.color = healthyColor;
                RectTransform fillRect = fillObj.GetComponent<RectTransform>();
                fillRect.anchorMin = Vector2.zero;
                fillRect.anchorMax = Vector2.one;
                fillRect.sizeDelta = Vector2.zero;

                // HP Number Text Overlay
                GameObject hpTextObj = new GameObject("HP_Text");
                hpTextObj.transform.SetParent(barTrackObj.transform, false);
                hpText = hpTextObj.AddComponent<TextMeshProUGUI>();
                hpText.text = "<b>100</b> / 100";
                hpText.fontSize = 13.5f;
                hpText.fontStyle = FontStyles.Bold;
                hpText.alignment = TextAlignmentOptions.Center;
                hpText.color = Color.white;
                RectTransform hpTextRect = hpTextObj.GetComponent<RectTransform>();
                hpTextRect.anchorMin = Vector2.zero;
                hpTextRect.anchorMax = Vector2.one;
                hpTextRect.sizeDelta = Vector2.zero;

                // Sanity Bar Track (Below HP Bar)
                GameObject sanityTrackObj = new GameObject("Sanity_Bar_Track");
                sanityTrackObj.transform.SetParent(hudPanel.transform, false);
                Image sanityTrackBg = sanityTrackObj.AddComponent<Image>();
                sanityTrackBg.color = new Color(0.08f, 0.10f, 0.18f, 0.95f);
                RectTransform sanityTrackRect = sanityTrackObj.GetComponent<RectTransform>();
                sanityTrackRect.anchorMin = new Vector2(0f, 1f);
                sanityTrackRect.anchorMax = new Vector2(1f, 1f);
                sanityTrackRect.pivot = new Vector2(0.5f, 1f);
                sanityTrackRect.anchoredPosition = new Vector2(0f, -66f);
                sanityTrackRect.sizeDelta = new Vector2(-24f, 22f);

                // Sanity Fill Bar
                GameObject sanityFillObj = new GameObject("Sanity_Fill");
                sanityFillObj.transform.SetParent(sanityTrackObj.transform, false);
                sanityFillImage = sanityFillObj.AddComponent<Image>();
                sanityFillImage.sprite = whiteSprite;
                sanityFillImage.type = Image.Type.Filled;
                sanityFillImage.fillMethod = Image.FillMethod.Horizontal;
                sanityFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
                sanityFillImage.fillAmount = 1f;
                sanityFillImage.color = sanityNormalColor;
                RectTransform sanityFillRect = sanityFillObj.GetComponent<RectTransform>();
                sanityFillRect.anchorMin = Vector2.zero;
                sanityFillRect.anchorMax = Vector2.one;
                sanityFillRect.sizeDelta = Vector2.zero;

                // Sanity Text Overlay
                GameObject sanityTextObj = new GameObject("Sanity_Text");
                sanityTextObj.transform.SetParent(sanityTrackObj.transform, false);
                sanityText = sanityTextObj.AddComponent<TextMeshProUGUI>();
                sanityText.text = "SANITY <b>100</b> / 100  [CALM]";
                sanityText.fontSize = 11.5f;
                sanityText.fontStyle = FontStyles.Bold;
                sanityText.alignment = TextAlignmentOptions.Center;
                sanityText.color = Color.white;
                RectTransform sanityTextRect = sanityTextObj.GetComponent<RectTransform>();
                sanityTextRect.anchorMin = Vector2.zero;
                sanityTextRect.anchorMax = Vector2.one;
                sanityTextRect.sizeDelta = Vector2.zero;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitializeBootstrap()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
            {
                EnsureHUDInActiveScene();
            };
            EnsureHUDInActiveScene();
        }

        private static void EnsureHUDInActiveScene()
        {
            if (FindAnyObjectByType<PlayerHealthHUD>() == null)
            {
                GameObject canvasObj = GameObject.Find("HUD_Canvas");
                if (canvasObj == null)
                {
                    Canvas c = FindAnyObjectByType<Canvas>();
                    if (c != null) canvasObj = c.gameObject;
                }

                if (canvasObj != null)
                {
                    canvasObj.AddComponent<PlayerHealthHUD>();
                }
            }
        }
    }
}
