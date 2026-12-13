using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Drone;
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
        [SerializeField] private Image staminaFillImage;
        [SerializeField] private TextMeshProUGUI staminaText;
        [SerializeField] private Image damageFlashOverlay;

        [Header("Color Tuning")]
        [SerializeField] private Color healthyColor = new Color(0.11f, 0.54f, 0.38f, 1f);   // Rich Restrained Tactical Emerald-Teal
        [SerializeField] private Color warningColor = new Color(0.86f, 0.54f, 0.10f, 1f);   // Amber
        [SerializeField] private Color criticalColor = new Color(0.86f, 0.24f, 0.20f, 1f);  // Crimson
        [SerializeField] private Color downedColor = new Color(1.0f, 0.15f, 0.15f, 1f);
        [SerializeField] private Color sanityNormalColor = new Color(0.12f, 0.48f, 0.72f, 1f);
        [SerializeField] private Color sanityUneasyColor = new Color(0.42f, 0.38f, 0.78f, 1f);
        [SerializeField] private Color sanityDistressedColor = new Color(0.82f, 0.48f, 0.06f, 1f);
        [SerializeField] private Color sanityBreakingColor = new Color(0.82f, 0.18f, 0.38f, 1f);

        [Header("Animation")]
        [SerializeField] private float ghostLagSpeed = 2.5f;

        private static Sprite cachedWhiteFillSprite;
        private PlayerHealth boundPlayerHealth;
        private PlayerController boundPlayerController;
        private PlayerSanityState boundSanityState;
        private PlayerStamina boundPlayerStamina;

        private string cachedStatusBadgeText;
        private string cachedHpDownedHint;
        private string cachedSanityText;
        private string cachedStaminaText;

        private TextMeshProUGUI hudHeaderTitleText;
        private GameObject centerStaminaTrack;
        private Image centerStaminaFill;

        private Coroutine flashCoroutine;
        private float lastKnownHealth = 100f;
        private float displayedSanityRatio = 1f;
        private bool hasDisplayedSanity = false;

        private void OnEnable()
        {
            PlayerHealth.OnLocalPlayerHealthSpawned += BindToPlayer;
            PlayerHealth.OnLocalPlayerHealthDespawned += UnbindFromPlayer;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;

            if (PlayerHealth.Local != null)
            {
                BindToPlayer(PlayerHealth.Local);
            }
        }

        private void OnDisable()
        {
            PlayerHealth.OnLocalPlayerHealthSpawned -= BindToPlayer;
            PlayerHealth.OnLocalPlayerHealthDespawned -= UnbindFromPlayer;
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;

            if (boundPlayerHealth != null)
            {
                UnbindFromPlayer(boundPlayerHealth);
            }
            ClearDamageFlash();
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            cachedStatusBadgeText = null;
            cachedHpDownedHint = null;
            cachedSanityText = null;
            if (hudHeaderTitleText != null)
            {
                hudHeaderTitleText.text = GameLocalization.Text("<color=#00E5FF>PHI HÀNH ĐOÀN</color> // SINH HIỆU", "<color=#00E5FF>CREW</color> // VITALS");
            }
            if (boundPlayerHealth != null)
            {
                UpdateLifeStateVisuals(boundPlayerHealth.LifeState);
            }
            UpdateSanityAndRoleHud();
        }

        private void Start()
        {
            EnsureUIElements();

            if (boundPlayerHealth == null && PlayerHealth.Local != null)
            {
                BindToPlayer(PlayerHealth.Local);
            }
        }

        private bool ShouldShowHealthHud()
        {
            if (RoomLobbyUI.IsLobbyVisible) return false;
            if (PauseMenuUI.IsPaused) return false;
            if (HUDManager.IsEndMatchVisible) return false;
            if (HUDManager.IsAnyGameplayModalOpen) return false;
            if (DroneController.IsLocalOperatorFlying) return false;
            if (PlayerController.Local != null && PlayerController.Local.IsMonster) return false;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return false;
            return true;
        }

        private void Update()
        {
            // Hide Survivor Health HUD when in Lobby, piloting Drone, ended match, or playing The Shade
            bool shouldShow = ShouldShowHealthHud();
            if (hudPanel != null && hudPanel.activeSelf != shouldShow)
            {
                hudPanel.SetActive(shouldShow);
            }

            RefreshLocalComponentBindings();
            if (!shouldShow)
            {
                if (centerStaminaTrack != null && centerStaminaTrack.activeSelf)
                {
                    centerStaminaTrack.SetActive(false);
                }
                return;
            }

            UpdateSanityAndRoleHud();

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

            // Pulsing badge when downed with live bleedout timer, or Health status badge while Alive
            if (boundPlayerHealth != null && statusBadgeText != null)
            {
                if (boundPlayerHealth.IsDowned)
                {
                    float alpha = 0.55f + 0.45f * Mathf.Sin(Time.time * 6f);
                    statusBadgeText.color = new Color(downedColor.r, downedColor.g, downedColor.b, alpha);
                    bool shadeCamping = boundPlayerHealth.IsShadeNearbyForBleedoutProtection();
                    string nextBadge;
                    if (boundPlayerHealth.IsBleedoutEnabled)
                    {
                        int bleedSec = Mathf.CeilToInt(Mathf.Max(0f, boundPlayerHealth.BleedoutRemaining));
                        if (shadeCamping)
                        {
                            nextBadge = GameLocalization.IsEnglish
                                ? $"<b><color=#00E5FF>[DOWNED • PROTECTED {bleedSec}s]</color></b>"
                                : $"<b><color=#00E5FF>[GỤC NGÃ • BẢO HIỂM {bleedSec}s]</color></b>";
                        }
                        else
                        {
                            nextBadge = GameLocalization.IsEnglish
                                ? $"<b><color=#FF2222>[DOWNED • {bleedSec}s]</color></b>"
                                : $"<b><color=#FF2222>[GỤC NGÃ • {bleedSec}s]</color></b>";
                        }
                    }
                    else
                    {
                        nextBadge = GameLocalization.IsEnglish
                            ? "<b><color=#FF2222>[DOWNED]</color></b>"
                            : "<b><color=#FF2222>[GỤC NGÃ]</color></b>";
                    }
                    if (!string.Equals(cachedStatusBadgeText, nextBadge, System.StringComparison.Ordinal))
                    {
                        cachedStatusBadgeText = nextBadge;
                        statusBadgeText.text = nextBadge;
                    }
                    if (hpText != null)
                    {
                        string nextHint = shadeCamping
                            ? (GameLocalization.IsEnglish ? "SHADE NEARBY — BLEEDOUT PAUSED" : "SHADE Ở GẦN — TẠM DỪNG ĐẾM NGƯỢC")
                            : (GameLocalization.IsEnglish ? "WAIT FOR TEAMMATE [E] TO REVIVE" : "CHỜ ĐỒNG ĐỘI GIỮ [E] CỨU");
                        if (!string.Equals(cachedHpDownedHint, nextHint, System.StringComparison.Ordinal))
                        {
                            cachedHpDownedHint = nextHint;
                            hpText.text = nextHint;
                        }
                    }
                }
                else if (boundPlayerHealth.IsDead)
                {
                    statusBadgeText.color = Color.white;
                    string targetName = PlayerController.CurrentSpectateTargetName;
                    string nextBadge = string.IsNullOrEmpty(targetName)
                        ? GameLocalization.Text("<b><color=#95A5A6>[ĐÃ HY SINH]</color></b>", "<b><color=#95A5A6>[ELIMINATED]</color></b>")
                        : GameLocalization.Text($"<b><color=#00E5FF>[QUAN SÁT: {targetName}]</color></b>", $"<b><color=#00E5FF>[SPECTATING: {targetName}]</color></b>");
                    if (!string.Equals(cachedStatusBadgeText, nextBadge, System.StringComparison.Ordinal))
                    {
                        cachedStatusBadgeText = nextBadge;
                        statusBadgeText.text = nextBadge;
                    }
                    if (hpText != null)
                    {
                        string nextHint = string.IsNullOrEmpty(targetName)
                            ? GameLocalization.Text("KHÔNG CÒN ĐỒNG ĐỘI", "NO SURVIVORS REMAINING")
                            : GameLocalization.Text("[SPACE / TAB / CLICK] ĐỔI GÓC NHÌN", "[SPACE / TAB / CLICK] SWITCH VIEW");
                        if (!string.Equals(cachedHpDownedHint, nextHint, System.StringComparison.Ordinal))
                        {
                            cachedHpDownedHint = nextHint;
                            hpText.text = nextHint;
                        }
                    }
                }
                else if (boundPlayerHealth.IsAlive)
                {
                    cachedHpDownedHint = null;
                    statusBadgeText.color = Color.white;
                    float ratio = boundPlayerHealth.HealthPercent;
                    string nextBadge = ratio > 0.5f
                        ? (GameLocalization.IsEnglish ? "<color=#29B885>[NOMINAL]</color>" : "<color=#29B885>[KHỎE MẠNH]</color>")
                        : (ratio > 0.25f
                            ? (GameLocalization.IsEnglish ? "<color=#F39C12>[CAUTION]</color>" : "<color=#F39C12>[CẢNH BÁO]</color>")
                            : (GameLocalization.IsEnglish ? "<color=#E74C3C>[CRITICAL]</color>" : "<color=#E74C3C>[NGUY KỊCH]</color>"));
                    if (!string.Equals(cachedStatusBadgeText, nextBadge, System.StringComparison.Ordinal))
                    {
                        cachedStatusBadgeText = nextBadge;
                        statusBadgeText.text = nextBadge;
                    }
                }
            }

            UpdateCenterLowStaminaCue();
        }

        private bool wasCriticalStamina = false;
        private float lastStaminaGaspTime = -10f;

        private void UpdateCenterLowStaminaCue()
        {
            if (centerStaminaTrack == null || centerStaminaFill == null) return;

            if (!ShouldShowHealthHud())
            {
                if (centerStaminaTrack.activeSelf)
                {
                    centerStaminaTrack.SetActive(false);
                }
                return;
            }

            bool shouldShow = false;
            bool isExhausted = false;
            float ratio = 1f;
            if (boundPlayerStamina != null && boundPlayerHealth != null && boundPlayerHealth.IsAlive && !boundPlayerHealth.IsDowned)
            {
                if (boundPlayerController == null || boundPlayerController.gameObject != boundPlayerHealth.gameObject)
                {
                    boundPlayerController = boundPlayerHealth.GetComponent<PlayerController>();
                }
                bool isMonster = boundPlayerController != null && boundPlayerController.IsMonster;
                if (!isMonster && boundPlayerStamina.MaxStamina > 0f)
                {
                    ratio = Mathf.Clamp01(boundPlayerStamina.CurrentStamina / boundPlayerStamina.MaxStamina);
                    isExhausted = boundPlayerStamina.IsExhausted;
                    shouldShow = isExhausted || ratio < 0.35f;
                }
            }

            if (centerStaminaTrack.activeSelf != shouldShow)
            {
                centerStaminaTrack.SetActive(shouldShow);
            }

            bool isCritical = shouldShow && ratio <= 0.12f;
            if (isCritical && !wasCriticalStamina && Time.unscaledTime - lastStaminaGaspTime >= 2.6f)
            {
                lastStaminaGaspTime = Time.unscaledTime;
                GameAudioDirector.PlayStaminaGasp();
            }
            wasCriticalStamina = isCritical;

            if (shouldShow)
            {
                centerStaminaFill.fillAmount = ratio;
                if (isExhausted || ratio <= 0.12f)
                {
                    float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 10f);
                    centerStaminaFill.color = new Color(0.95f, 0.25f, 0.25f, pulse);
                }
                else
                {
                    centerStaminaFill.color = new Color(0.96f, 0.62f, 0.04f, 0.90f);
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
            boundPlayerStamina = boundPlayerHealth.GetComponent<PlayerStamina>();

            lastKnownHealth = boundPlayerHealth.CurrentHealth;
            hasDisplayedSanity = false;

            EnsureUIElements();
            bool shouldShow = ShouldShowHealthHud();
            if (hudPanel != null) hudPanel.SetActive(shouldShow);

            RefreshLocalComponentBindings();
            UpdateHealthVisuals(boundPlayerHealth.CurrentHealth, boundPlayerHealth.MaxHealth, false);
            UpdateLifeStateVisuals(boundPlayerHealth.LifeState);
            UpdateSanityAndRoleHud();
        }

        private void RefreshLocalComponentBindings()
        {
            if (boundPlayerHealth == null && PlayerHealth.Local != null)
            {
                BindToPlayer(PlayerHealth.Local);
                return;
            }

            PlayerController local = PlayerController.Local;
            if (local == null) return;

            if (boundSanityState == null || boundSanityState.gameObject != local.gameObject)
            {
                if (boundSanityState != null)
                {
                    boundSanityState.OnSanityChanged -= HandleSanityChanged;
                }
                boundSanityState = local.GetComponent<PlayerSanityState>();
                if (boundSanityState != null)
                {
                    boundSanityState.OnSanityChanged -= HandleSanityChanged;
                    boundSanityState.OnSanityChanged += HandleSanityChanged;
                }
            }
            if (boundPlayerStamina == null || boundPlayerStamina.gameObject != local.gameObject)
            {
                boundPlayerStamina = local.GetComponent<PlayerStamina>();
            }
        }

        private void UpdateSanityAndRoleHud()
        {
            if (sanityFillImage != null && sanityText != null)
            {
                float sanity = boundSanityState != null ? boundSanityState.Sanity : 100f;
                UpdateSanityVisuals(sanity);
            }

            if (staminaFillImage != null && staminaText != null)
            {
                float maxStam = boundPlayerStamina != null && boundPlayerStamina.MaxStamina > 1f
                    ? boundPlayerStamina.MaxStamina
                    : 100f;
                float curStam = boundPlayerStamina != null
                    ? Mathf.Clamp(boundPlayerStamina.CurrentStamina, 0f, maxStam)
                    : maxStam;
                bool exhausted = boundPlayerStamina != null && boundPlayerStamina.IsExhausted;
                float stamPct = Mathf.Clamp01(curStam / maxStam);
                staminaFillImage.fillAmount = stamPct;

                if (exhausted || stamPct <= 0.20f)
                {
                    float pulse = 0.65f + 0.35f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 8f));
                    staminaFillImage.color = new Color(0.95f, 0.22f, 0.22f, pulse);
                }
                else if (stamPct <= 0.45f)
                {
                    staminaFillImage.color = new Color(0.96f, 0.46f, 0.10f, 1f);
                }
                else
                {
                    staminaFillImage.color = new Color(0.66f, 0.44f, 0.09f, 1f);
                }

                int curStamInt = Mathf.RoundToInt(curStam);
                int maxStamInt = Mathf.RoundToInt(maxStam);
                string nextStamText = exhausted
                    ? (GameLocalization.IsEnglish
                        ? $"STAMINA <b>{curStamInt}</b> / {maxStamInt} <color=#EF4444>[EXHAUSTED]</color>"
                        : $"THỂ LỰC <b>{curStamInt}</b> / {maxStamInt} <color=#EF4444>[KIỆT SỨC]</color>")
                    : (GameLocalization.IsEnglish
                        ? $"STAMINA <b>{curStamInt}</b> / {maxStamInt}"
                        : $"THỂ LỰC <b>{curStamInt}</b> / {maxStamInt}");
                if (!string.Equals(cachedStaminaText, nextStamText, System.StringComparison.Ordinal))
                {
                    cachedStaminaText = nextStamText;
                    staminaText.text = nextStamText;
                }
            }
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
                boundSanityState = null;
                boundPlayerStamina = null;
                hasDisplayedSanity = false;
                ClearDamageFlash();
            }
        }

        private void ClearDamageFlash()
        {
            if (flashCoroutine != null)
            {
                StopCoroutine(flashCoroutine);
                flashCoroutine = null;
            }
            if (damageFlashOverlay != null)
            {
                damageFlashOverlay.color = Color.clear;
                damageFlashOverlay.gameObject.SetActive(false);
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
                stateLabel = GameLocalization.Text("SUY SỤP", "BREAKING");
            }
            else if (sanityValue <= distressed)
            {
                barColor = sanityDistressedColor;
                stateLabel = GameLocalization.Text("HOẢNG LOẠN", "DISTRESSED");
            }
            else if (sanityValue <= uneasy)
            {
                barColor = sanityUneasyColor;
                stateLabel = GameLocalization.Text("BẤT AN", "UNEASY");
            }
            else
            {
                barColor = sanityNormalColor;
                stateLabel = GameLocalization.Text("ỔN ĐỊNH", "STEADY");
            }

            sbyte trend = boundSanityState != null ? boundSanityState.SanityTrend : (sbyte)0;
            string trendBadge = trend switch
            {
                >= 2 => " <color=#38BDF8>▲▲</color>",
                1 => " <color=#4ADE80>▲</color>",
                -1 => " <color=#F59E0B>▼</color>",
                <= -2 => " <color=#FF3344>▼▼</color>",
                _ => string.Empty
            };

            if (sanityFillImage != null)
            {
                if (!hasDisplayedSanity)
                {
                    displayedSanityRatio = ratio;
                    hasDisplayedSanity = true;
                }
                else
                {
                    displayedSanityRatio = Mathf.MoveTowards(displayedSanityRatio, ratio, Time.unscaledDeltaTime * 0.9f);
                }
                sanityFillImage.fillAmount = displayedSanityRatio;
                sanityFillImage.color = barColor;
            }

            if (sanityText != null)
            {
                int curInt = Mathf.CeilToInt(sanityValue);
                int maxInt = Mathf.CeilToInt(maxSanity);
                string nextSanity = $"{(GameLocalization.IsEnglish ? "SANITY" : "LÝ TRÍ")} <b>{curInt}</b> / {maxInt}  [{stateLabel}]{trendBadge}";
                if (!string.Equals(cachedSanityText, nextSanity, System.StringComparison.Ordinal))
                {
                    cachedSanityText = nextSanity;
                    sanityText.text = nextSanity;
                }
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
                    statusBadgeText.text = GameLocalization.Text("<color=#29B885>[KHỎE MẠNH]</color>", "<color=#29B885>[NOMINAL]</color>");
                }
                else if (ratio > 0.25f)
                {
                    statusBadgeText.text = GameLocalization.Text("<color=#F39C12>[CẢNH BÁO]</color>", "<color=#F39C12>[CAUTION]</color>");
                }
                else if (ratio > 0f)
                {
                    statusBadgeText.text = GameLocalization.Text("<color=#E74C3C>[NGUY KỊCH]</color>", "<color=#E74C3C>[CRITICAL]</color>");
                }
            }

            if (tookDamage)
            {
                TriggerDamageFlash();
                HorrorVisualFXDirector.TriggerDamageImpact(enteredDowned: false);
                TheLastSignal.Entities.Camera.CameraFollow.Shake(0.24f, 0.25f);
            }
        }

        private void UpdateLifeStateVisuals(PlayerLifeState state)
        {
            if (statusBadgeText == null) return;

            switch (state)
            {
                case PlayerLifeState.Alive:
                    float ratio = boundPlayerHealth != null ? boundPlayerHealth.HealthPercent : 1f;
                    statusBadgeText.text = ratio > 0.5f ? GameLocalization.Text("<color=#29B885>[KHỎE MẠNH]</color>", "<color=#29B885>[NOMINAL]</color>") :
                        (ratio > 0.25f ? GameLocalization.Text("<color=#F39C12>[CẢNH BÁO]</color>", "<color=#F39C12>[CAUTION]</color>") : GameLocalization.Text("<color=#E74C3C>[NGUY KỊCH]</color>", "<color=#E74C3C>[CRITICAL]</color>"));
                    break;

                case PlayerLifeState.Downed:
                    statusBadgeText.text = GameLocalization.Text("<b><color=#FF2222>[GỤC NGÃ - CẦN CỨU]</color></b>", "<b><color=#FF2222>[DOWNED - NEED REVIVE]</color></b>");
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
                    HorrorVisualFXDirector.TriggerDamageImpact(enteredDowned: true);
                    TheLastSignal.Entities.Camera.CameraFollow.Shake(0.38f, 0.32f);
                    break;

                case PlayerLifeState.Dead:
                    statusBadgeText.text = GameLocalization.Text("<b><color=#7F8C8D>[ĐÃ HY SINH]</color></b>", "<b><color=#7F8C8D>[ELIMINATED]</color></b>");
                    if (healthFillImage != null) healthFillImage.fillAmount = 0f;
                    break;

                case PlayerLifeState.Escaped:
                    statusBadgeText.text = GameLocalization.Text("<b><color=#29B885>[ĐÃ THOÁT — QUAN SÁT]</color></b>", "<b><color=#29B885>[ESCAPED — SPECTATING]</color></b>");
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
            if (hudPanel != null &&
                healthFillImage != null &&
                hpText != null &&
                sanityFillImage != null &&
                sanityText != null &&
                staminaFillImage != null &&
                staminaText != null &&
                hudPanel.GetComponent<RectTransform>() != null &&
                hudPanel.GetComponent<RectTransform>().sizeDelta.y >= 126f)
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

            if (parentCanvas.renderMode == RenderMode.ScreenSpaceOverlay && (parentCanvas.sortingOrder < 96 || parentCanvas.sortingOrder == 100))
            {
                parentCanvas.sortingOrder = 96;
            }

            Transform targetParent = parentCanvas.transform;
            TMP_FontAsset sharedFont = HUDManager.GetSharedVietnameseFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();
            VietnameseUiFontUtility.EnsureValidFonts(parentCanvas.gameObject);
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

            // Main Health & Sanity Panel (Bottom-Left)
            if (hudPanel == null)
            {
                hudPanel = new GameObject("Health_HUD_Panel");
                hudPanel.transform.SetParent(targetParent, false);

                RectTransform panelRect = hudPanel.AddComponent<RectTransform>();
                panelRect.anchorMin = new Vector2(0f, 0f);
                panelRect.anchorMax = new Vector2(0f, 0f);
                panelRect.pivot = new Vector2(0f, 0f);
                panelRect.anchoredPosition = new Vector2(24f, 22f);
                panelRect.sizeDelta = new Vector2(330f, 134f);

                Image panelBg = hudPanel.AddComponent<Image>();
                panelBg.raycastTarget = false;
                SciFiUiTheme.ApplyChamferedCard(hudPanel, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 2f, SciFiUiTheme.AccentCyan);

                // Top Header Row: "SINH HIỆU // CREW" + Status Badge (strict single-line!)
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
                hudHeaderTitleText = titleObj.AddComponent<TextMeshProUGUI>();
                if (monoFont != null) hudHeaderTitleText.font = monoFont;
                else if (sharedFont != null) hudHeaderTitleText.font = sharedFont;
                hudHeaderTitleText.text = GameLocalization.Text("<color=#38BDF8>SINH HIỆU</color> // CREW", "<color=#38BDF8>VITALS</color> // CREW");
                hudHeaderTitleText.fontSize = 12f;
                hudHeaderTitleText.enableAutoSizing = true;
                hudHeaderTitleText.fontSizeMin = 10f;
                hudHeaderTitleText.fontSizeMax = 12f;
                hudHeaderTitleText.textWrappingMode = TextWrappingModes.NoWrap;
                hudHeaderTitleText.fontStyle = FontStyles.Bold;
                hudHeaderTitleText.alignment = TextAlignmentOptions.Left;
                RectTransform titleRect = titleObj.GetComponent<RectTransform>();
                titleRect.anchorMin = new Vector2(0f, 0f);
                titleRect.anchorMax = new Vector2(0.54f, 1f);
                titleRect.sizeDelta = Vector2.zero;

                // Status Badge Text
                GameObject badgeObj = new GameObject("Status_Badge");
                badgeObj.transform.SetParent(headerRow.transform, false);
                statusBadgeText = badgeObj.AddComponent<TextMeshProUGUI>();
                if (monoFont != null) statusBadgeText.font = monoFont;
                else if (sharedFont != null) statusBadgeText.font = sharedFont;
                statusBadgeText.text = GameLocalization.Text("<color=#29B885>[KHỎE MẠNH]</color>", "<color=#29B885>[NOMINAL]</color>");
                statusBadgeText.fontSize = 12.5f;
                statusBadgeText.fontStyle = FontStyles.Bold;
                statusBadgeText.alignment = TextAlignmentOptions.Right;
                statusBadgeText.enableAutoSizing = true;
                statusBadgeText.fontSizeMin = 11f;
                statusBadgeText.fontSizeMax = 12.5f;
                RectTransform badgeRect = badgeObj.GetComponent<RectTransform>();
                badgeRect.anchorMin = new Vector2(0.54f, 0f);
                badgeRect.anchorMax = new Vector2(1f, 1f);
                badgeRect.sizeDelta = Vector2.zero;

                // Bar Background Track (HP)
                GameObject barTrackObj = new GameObject("Health_Bar_Track");
                barTrackObj.transform.SetParent(hudPanel.transform, false);
                barTrackObj.AddComponent<Image>();
                SciFiUiTheme.ApplyBeveledControl(barTrackObj, new Color(0.08f, 0.05f, 0.06f, 0.95f), SciFiUiTheme.BorderSubtle);
                RectTransform trackRect = barTrackObj.GetComponent<RectTransform>();
                trackRect.anchorMin = new Vector2(0f, 0f);
                trackRect.anchorMax = new Vector2(1f, 0f);
                trackRect.pivot = new Vector2(0.5f, 0f);
                trackRect.anchoredPosition = new Vector2(0f, 52f);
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
                if (monoFont != null) hpText.font = monoFont;
                else if (sharedFont != null) hpText.font = sharedFont;
                hpText.text = "<b>100</b> / 100";
                hpText.fontSize = 13.5f;
                hpText.fontStyle = FontStyles.Bold;
                hpText.alignment = TextAlignmentOptions.Center;
                hpText.color = Color.white;
                Shadow hpShadow = hpTextObj.AddComponent<Shadow>();
                hpShadow.effectColor = new Color(0.01f, 0.02f, 0.05f, 0.92f);
                hpShadow.effectDistance = new Vector2(1f, -1f);
                RectTransform hpTextRect = hpTextObj.GetComponent<RectTransform>();
                hpTextRect.anchorMin = Vector2.zero;
                hpTextRect.anchorMax = Vector2.one;
                hpTextRect.sizeDelta = Vector2.zero;
            }

            // Ensure existing or pre-wired Health_HUD_Panel has room, uniform top-down tracks (HP -> Sanity -> Stamina), and valid fonts
            if (hudPanel != null)
            {
                RectTransform pRt = hudPanel.GetComponent<RectTransform>();
                if (pRt != null)
                {
                    pRt.anchorMin = new Vector2(0f, 0f);
                    pRt.anchorMax = new Vector2(0f, 0f);
                    pRt.pivot = new Vector2(0f, 0f);
                    pRt.anchoredPosition = new Vector2(24f, 22f);
                    pRt.sizeDelta = new Vector2(330f, 134f);
                }
                SciFiUiTheme.ApplyChamferedCard(hudPanel, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 2f, SciFiUiTheme.AccentCyan);

                Transform trackTf = hudPanel.transform.Find("Health_Bar_Track");
                if (trackTf != null && trackTf.TryGetComponent(out RectTransform tRt))
                {
                    tRt.anchorMin = new Vector2(0f, 1f);
                    tRt.anchorMax = new Vector2(1f, 1f);
                    tRt.pivot = new Vector2(0.5f, 1f);
                    tRt.anchoredPosition = new Vector2(0f, -34f);
                    tRt.sizeDelta = new Vector2(-24f, 24f);
                }

                Transform titleTf = hudPanel.transform.Find("Header_Row/Title_Text");
                if (titleTf != null && titleTf.TryGetComponent(out TextMeshProUGUI hdrTitle))
                {
                    hudHeaderTitleText = hdrTitle;
                    if (monoFont != null) hdrTitle.font = monoFont;
                    else if (sharedFont != null) hdrTitle.font = sharedFont;
                    hdrTitle.text = GameLocalization.Text("<color=#38BDF8>SINH HIỆU</color> // CREW", "<color=#38BDF8>VITALS</color> // CREW");
                    hdrTitle.textWrappingMode = TextWrappingModes.NoWrap;
                }

                if (statusBadgeText != null)
                {
                    statusBadgeText.font = monoFont ?? sharedFont;
                }
                if (hpText != null)
                {
                    hpText.font = monoFont ?? sharedFont;
                }

                Transform legacySanityText = hudPanel.transform.Find("Sanity_Text");
                if (legacySanityText != null)
                {
                    if (sanityText != null && sanityText.transform == legacySanityText) sanityText = null;
                    Destroy(legacySanityText.gameObject);
                }

                if (sanityFillImage == null || sanityText == null)
                {
                    (sanityFillImage, sanityText) = CreateOrReplaceVitalsTrack(
                        hudPanel.transform,
                        "Sanity_Bar_Track",
                        "Sanity_Fill",
                        "Sanity_Text",
                        -64f,
                        new Color(0.08f, 0.10f, 0.18f, 0.95f),
                        sanityNormalColor,
                        GameLocalization.Text("LÝ TRÍ <b>100</b> / 100  [ỔN ĐỊNH]", "SANITY <b>100</b> / 100  [STEADY]"),
                        whiteSprite,
                        sharedFont);
                }
                else
                {
                    AlignVitalsTrack(hudPanel.transform.Find("Sanity_Bar_Track"), -64f);
                }

                if (staminaFillImage == null || staminaText == null)
                {
                    (staminaFillImage, staminaText) = CreateOrReplaceVitalsTrack(
                        hudPanel.transform,
                        "Stamina_Bar_Track",
                        "Stamina_Fill",
                        "Stamina_Text",
                        -92f,
                        new Color(0.10f, 0.09f, 0.06f, 0.95f),
                        new Color(0.66f, 0.44f, 0.09f, 1f),
                        GameLocalization.Text("THỂ LỰC <b>100</b> / 100", "STAMINA <b>100</b> / 100"),
                        whiteSprite,
                        monoFont ?? sharedFont);
                }
                else
                {
                    AlignVitalsTrack(hudPanel.transform.Find("Stamina_Bar_Track"), -92f);
                }
            }

            // Cleanup any duplicate RoleSkill_HUD_Card (Role_HUD_Panel in SurvivorRoleHUD is the canonical Role card)
            Transform orphanRoleCard = targetParent != null ? targetParent.Find("RoleSkill_HUD_Card") : null;
            if (orphanRoleCard != null)
            {
                Destroy(orphanRoleCard.gameObject);
            }

            if (centerStaminaTrack == null && hudPanel != null && hudPanel.transform.parent != null)
            {
                centerStaminaTrack = new GameObject("CenterLowStaminaCue");
                centerStaminaTrack.transform.SetParent(hudPanel.transform.parent, false);
                Image trackImg = centerStaminaTrack.AddComponent<Image>();
                trackImg.color = new Color(0.05f, 0.08f, 0.12f, 0.72f);
                trackImg.raycastTarget = false;
                RectTransform cstRt = centerStaminaTrack.GetComponent<RectTransform>();
                cstRt.anchorMin = new Vector2(0.5f, 0.5f);
                cstRt.anchorMax = new Vector2(0.5f, 0.5f);
                cstRt.pivot = new Vector2(0.5f, 0.5f);
                cstRt.anchoredPosition = new Vector2(0f, -64f);
                cstRt.sizeDelta = new Vector2(160f, 5f);

                GameObject fillGo = new GameObject("Fill");
                fillGo.transform.SetParent(centerStaminaTrack.transform, false);
                centerStaminaFill = fillGo.AddComponent<Image>();
                centerStaminaFill.sprite = GetWhiteFillSprite();
                centerStaminaFill.type = Image.Type.Filled;
                centerStaminaFill.fillMethod = Image.FillMethod.Horizontal;
                centerStaminaFill.fillOrigin = (int)Image.OriginHorizontal.Left;
                centerStaminaFill.fillAmount = 1f;
                centerStaminaFill.color = new Color(0.96f, 0.62f, 0.04f, 0.90f);
                centerStaminaFill.raycastTarget = false;
                RectTransform csfRt = fillGo.GetComponent<RectTransform>();
                csfRt.anchorMin = Vector2.zero;
                csfRt.anchorMax = Vector2.one;
                csfRt.sizeDelta = Vector2.zero;

                centerStaminaTrack.SetActive(false);
            }
        }

        private static (Image fillImage, TextMeshProUGUI labelText) CreateOrReplaceVitalsTrack(
            Transform panelTransform,
            string trackName,
            string fillName,
            string textName,
            float topOffsetY,
            Color trackColor,
            Color fillColor,
            string defaultLabel,
            Sprite whiteSprite,
            TMP_FontAsset preferredFont)
        {
            Transform existing = panelTransform.Find(trackName);
            if (existing != null) Destroy(existing.gameObject);

            GameObject trackObj = new GameObject(trackName);
            trackObj.transform.SetParent(panelTransform, false);
            Image trackBg = trackObj.AddComponent<Image>();
            trackBg.raycastTarget = false;
            SciFiUiTheme.ApplyBeveledControl(trackObj, trackColor, SciFiUiTheme.BorderSubtle);
            AlignVitalsTrack(trackObj.transform, topOffsetY);

            GameObject fillObj = new GameObject(fillName);
            fillObj.transform.SetParent(trackObj.transform, false);
            Image fillImg = fillObj.AddComponent<Image>();
            fillImg.sprite = whiteSprite;
            fillImg.type = Image.Type.Filled;
            fillImg.fillMethod = Image.FillMethod.Horizontal;
            fillImg.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillImg.fillAmount = 1f;
            fillImg.color = fillColor;
            fillImg.raycastTarget = false;
            RectTransform fillRt = fillObj.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.sizeDelta = Vector2.zero;

            GameObject txtObj = new GameObject(textName);
            txtObj.transform.SetParent(trackObj.transform, false);
            TextMeshProUGUI labelTmp = txtObj.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset resolvedFont = preferredFont ?? VietnameseUiFontUtility.GetMonoFont() ?? VietnameseUiFontUtility.GetSharedFont();
            if (resolvedFont != null) labelTmp.font = resolvedFont;
            labelTmp.text = defaultLabel;
            labelTmp.fontSize = 12.5f;
            labelTmp.fontStyle = FontStyles.Bold;
            labelTmp.alignment = TextAlignmentOptions.Center;
            labelTmp.textWrappingMode = TextWrappingModes.NoWrap;
            labelTmp.color = SciFiUiTheme.TextPrimary;
            labelTmp.raycastTarget = false;
            Shadow lblShadow = txtObj.AddComponent<Shadow>();
            lblShadow.effectColor = new Color(0.01f, 0.02f, 0.05f, 0.92f);
            lblShadow.effectDistance = new Vector2(1f, -1f);
            RectTransform txtRt = txtObj.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.sizeDelta = Vector2.zero;

            return (fillImg, labelTmp);
        }

        private static void AlignVitalsTrack(Transform trackTransform, float topOffsetY)
        {
            if (trackTransform == null || !trackTransform.TryGetComponent(out RectTransform rt)) return;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, topOffsetY);
            rt.sizeDelta = new Vector2(-24f, 22f);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitializeBootstrap()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= HandleSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += HandleSceneLoaded;
            EnsureHUDInActiveScene();
        }

        private static void HandleSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            EnsureHUDInActiveScene();
        }

        private static void EnsureHUDInActiveScene()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }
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
