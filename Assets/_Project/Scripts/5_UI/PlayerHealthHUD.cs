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
        private PlayerRole boundPlayerRole;
        private PlayerStamina boundPlayerStamina;
        private LogisticsStunAbility boundStunAbility;

        private GameObject roleCardPanel;
        private Image roleAccentBar;
        private TextMeshProUGUI roleNameText;
        private TextMeshProUGUI roleDetailText;
        private Image skillCooldownFill;
        private GameObject skillCooldownTrack;
        private TextMeshProUGUI hudHeaderTitleText;
        private GameObject centerStaminaTrack;
        private Image centerStaminaFill;

        private Coroutine flashCoroutine;
        private float lastKnownHealth = 100f;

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
            if (hudHeaderTitleText != null)
            {
                hudHeaderTitleText.text = GameLocalization.Text("<color=#00E5FF>SINH TỒN</color> // CHỈ SỐ", "<color=#00E5FF>SURVIVOR</color> // VITALS");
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
            if (roleCardPanel != null && roleCardPanel.activeSelf != shouldShow)
            {
                roleCardPanel.SetActive(shouldShow);
            }

            RefreshLocalComponentBindings();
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
                        statusBadgeText.text = GameLocalization.Text(
                            $"<b><color=#EF4444>[SUY SỤP: -{slowPct}% TỐC ĐỘ]</color></b>",
                            $"<b><color=#EF4444>[BREAKING: -{slowPct}% SPD]</color></b>");
                    }
                    else if (sanity.Sanity <= distressed)
                    {
                        float spdMult = cfg != null ? cfg.DistressedMoveSpeedMultiplier : 0.88f;
                        int slowPct = Mathf.RoundToInt((1f - spdMult) * 100f);
                        statusBadgeText.text = GameLocalization.Text(
                            $"<b><color=#F59E0B>[HOẢNG LOẠN: -{slowPct}% TỐC ĐỘ]</color></b>",
                            $"<b><color=#F59E0B>[DISTRESSED: -{slowPct}% SPD]</color></b>");
                    }
                    else
                    {
                        float ratio = boundPlayerHealth.HealthPercent;
                        statusBadgeText.text = ratio > 0.5f
                            ? GameLocalization.Text("<color=#2ECC71>[ỔN ĐỊNH]</color>", "<color=#2ECC71>[NOMINAL]</color>")
                            : (ratio > 0.25f
                                ? GameLocalization.Text("<color=#F39C12>[CẢNH BÁO]</color>", "<color=#F39C12>[CAUTION]</color>")
                                : GameLocalization.Text("<color=#E74C3C>[NGUY KỊCH]</color>", "<color=#E74C3C>[CRITICAL]</color>"));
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

            bool shouldShow = false;
            float ratio = 1f;
            if (boundPlayerStamina != null && boundPlayerHealth != null && boundPlayerHealth.IsAlive && !boundPlayerHealth.IsDowned)
            {
                var ctrl = boundPlayerHealth.GetComponent<PlayerController>();
                bool isMonster = ctrl != null && ctrl.IsMonster;
                if (!isMonster && boundPlayerStamina.MaxStamina > 0f)
                {
                    ratio = Mathf.Clamp01(boundPlayerStamina.CurrentStamina / boundPlayerStamina.MaxStamina);
                    shouldShow = ratio < 0.35f;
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
                if (ratio <= 0.12f)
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

            lastKnownHealth = boundPlayerHealth.CurrentHealth;

            EnsureUIElements();
            bool shouldShow = ShouldShowHealthHud();
            if (hudPanel != null) hudPanel.SetActive(shouldShow);
            if (roleCardPanel != null) roleCardPanel.SetActive(shouldShow);

            RefreshLocalComponentBindings();
            UpdateHealthVisuals(boundPlayerHealth.CurrentHealth, boundPlayerHealth.MaxHealth, false);
            UpdateLifeStateVisuals(boundPlayerHealth.LifeState);
            UpdateSanityAndRoleHud();
        }

        private void RefreshLocalComponentBindings()
        {
            PlayerController local = PlayerController.Local;
            if (local == null) return;

            if (boundSanityState == null || boundSanityState.gameObject != local.gameObject)
            {
                boundSanityState = local.GetComponent<PlayerSanityState>();
                boundPlayerRole = local.GetComponent<PlayerRole>();
                boundPlayerStamina = local.GetComponent<PlayerStamina>();
                boundStunAbility = local.GetComponent<LogisticsStunAbility>();
            }
        }

        private void UpdateSanityAndRoleHud()
        {
            if (sanityFillImage != null && sanityText != null)
            {
                float sanity = boundSanityState != null ? boundSanityState.Sanity : 100f;
                float pct = Mathf.Clamp01(sanity / 100f);
                sanityFillImage.fillAmount = pct;

                string tag;
                Color barColor;
                if (sanity >= 70f)
                {
                    tag = GameLocalization.Text("ỔN ĐỊNH", "STEADY");
                    barColor = new Color(0.22f, 0.74f, 0.97f, 1f);
                }
                else if (sanity >= 40f)
                {
                    tag = GameLocalization.Text("BẤT AN", "UNEASY");
                    barColor = new Color(0.95f, 0.65f, 0.12f, 1f);
                }
                else if (sanity >= 15f)
                {
                    tag = GameLocalization.Text("HOẢNG LOẠN", "DISTRESSED");
                    barColor = new Color(0.96f, 0.42f, 0.14f, 1f);
                }
                else
                {
                    tag = GameLocalization.Text("SUY SỤP", "BREAKING");
                    barColor = new Color(0.95f, 0.22f, 0.22f, 1f);
                }

                sanityFillImage.color = barColor;
                sanityText.text = GameLocalization.Text($"LÝ TRÍ: {Mathf.CeilToInt(sanity)}% [{tag}]", $"SANITY: {Mathf.CeilToInt(sanity)}% [{tag}]");
            }

            if (staminaFillImage != null && staminaText != null)
            {
                float maxStam = boundPlayerStamina != null ? boundPlayerStamina.MaxStamina : 100f;
                float curStam = boundPlayerStamina != null ? boundPlayerStamina.CurrentStamina : maxStam;
                float stamPct = maxStam > 0.01f ? Mathf.Clamp01(curStam / maxStam) : 1f;
                staminaFillImage.fillAmount = stamPct;

                if (stamPct > 0.45f)
                {
                    staminaFillImage.color = new Color(0.96f, 0.72f, 0.12f, 1f);
                }
                else if (stamPct > 0.20f)
                {
                    staminaFillImage.color = new Color(0.96f, 0.46f, 0.10f, 1f);
                }
                else
                {
                    float pulse = 0.65f + 0.35f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 8f));
                    staminaFillImage.color = new Color(0.95f, 0.22f, 0.22f, pulse);
                }

                staminaText.text = GameLocalization.Text(
                    $"THỂ LỰC <b>{curStam:0}</b> / {maxStam:0}",
                    $"STAMINA <b>{curStam:0}</b> / {maxStam:0}");
            }

            if (roleNameText != null && roleDetailText != null && boundPlayerRole != null)
            {
                if (RoleAbilityValidator.IsSoloAllRolesActive)
                {
                    roleNameText.text = GameLocalization.Text("CHẾ ĐỘ ĐƠN: TOÀN NĂNG (3 VAI TRÒ)", "SOLO MODE: ALL-ROLES UNLOCKED");
                    roleNameText.color = new Color(0.22f, 0.90f, 0.96f, 1f);
                    if (roleAccentBar != null) roleAccentBar.color = new Color(0.22f, 0.90f, 0.96f, 1f);
                    if (skillCooldownTrack != null) skillCooldownTrack.SetActive(true);
                    float stam = boundPlayerStamina != null ? boundPlayerStamina.MaxStamina : 140f;
                    if (boundStunAbility != null && !boundStunAbility.IsReady)
                    {
                        float maxCd = boundPlayerRole.Data != null ? Mathf.Max(1f, boundPlayerRole.Data.stunCooldown) : 15f;
                        float rem = boundStunAbility.CooldownRemaining;
                        roleDetailText.text = GameLocalization.Text(
                            $"[Q] EMP: Hồi {Mathf.CeilToInt(rem)}s  •  Sửa +40%  •  Thể lực {Mathf.RoundToInt(stam)}  •  Drone [E]",
                            $"[Q] EMP: {Mathf.CeilToInt(rem)}s  •  Repair +40%  •  Stamina {Mathf.RoundToInt(stam)}  •  Drone [E]");
                        if (skillCooldownFill != null)
                        {
                            skillCooldownFill.fillAmount = Mathf.Clamp01(1f - (rem / maxCd));
                            skillCooldownFill.color = new Color(0.95f, 0.65f, 0.12f, 1f);
                        }
                    }
                    else
                    {
                        roleDetailText.text = GameLocalization.Text(
                            $"[Q] EMP: <color=#2ECC71>SẴN SÀNG</color>  •  Sửa +40%  •  Thể lực {Mathf.RoundToInt(stam)}  •  Drone [E]",
                            $"[Q] EMP: <color=#2ECC71>READY</color>  •  Repair +40%  •  Stamina {Mathf.RoundToInt(stam)}  •  Drone [E]");
                        if (skillCooldownFill != null)
                        {
                            skillCooldownFill.fillAmount = 1f;
                            skillCooldownFill.color = new Color(0.22f, 0.88f, 0.60f, 1f);
                        }
                    }
                }
                else
                {
                    SurvivorRole role = boundPlayerRole.Role;
                    switch (role)
                    {
                        case SurvivorRole.Engineer:
                            roleNameText.text = GameLocalization.Text("VAI TRÒ: KỸ SƯ", "ROLE: ENGINEER");
                            roleNameText.color = new Color(0.96f, 0.72f, 0.22f, 1f);
                            if (roleAccentBar != null) roleAccentBar.color = new Color(0.96f, 0.72f, 0.22f, 1f);
                            float stam = boundPlayerStamina != null ? boundPlayerStamina.MaxStamina : 140f;
                            roleDetailText.text = GameLocalization.Text($"Sửa trạm nhanh +40%  •  Thể lực {Mathf.RoundToInt(stam)}", $"Repair +40%  •  Stamina {Mathf.RoundToInt(stam)}");
                            if (skillCooldownTrack != null) skillCooldownTrack.SetActive(false);
                            break;

                        case SurvivorRole.Logistics:
                            roleNameText.text = GameLocalization.Text("VAI TRÒ: HẬU CẦN", "ROLE: LOGISTICS");
                            roleNameText.color = new Color(0.22f, 0.85f, 0.96f, 1f);
                            if (roleAccentBar != null) roleAccentBar.color = new Color(0.22f, 0.85f, 0.96f, 1f);
                            if (skillCooldownTrack != null) skillCooldownTrack.SetActive(true);
                            if (boundStunAbility != null && !boundStunAbility.IsReady)
                            {
                                float maxCd = boundPlayerRole.Data != null ? Mathf.Max(1f, boundPlayerRole.Data.stunCooldown) : 15f;
                                float rem = boundStunAbility.CooldownRemaining;
                                roleDetailText.text = GameLocalization.Text($"[Q] Xung EMP: Hồi {Mathf.CeilToInt(rem)}s", $"[Q] EMP Pulse: {Mathf.CeilToInt(rem)}s");
                                if (skillCooldownFill != null)
                                {
                                    skillCooldownFill.fillAmount = Mathf.Clamp01(1f - (rem / maxCd));
                                    skillCooldownFill.color = new Color(0.95f, 0.65f, 0.12f, 1f);
                                }
                            }
                            else
                            {
                                roleDetailText.text = GameLocalization.Text("[Q] Xung EMP: <color=#2ECC71>SẴN SÀNG</color>", "[Q] EMP Pulse: <color=#2ECC71>READY</color>");
                                if (skillCooldownFill != null)
                                {
                                    skillCooldownFill.fillAmount = 1f;
                                    skillCooldownFill.color = new Color(0.22f, 0.88f, 0.60f, 1f);
                                }
                            }
                            break;

                        case SurvivorRole.DroneOperator:
                        default:
                            roleNameText.text = GameLocalization.Text("VAI TRÒ: ĐIỀU KHIỂN DRONE", "ROLE: DRONE OPERATOR");
                            roleNameText.color = new Color(0.22f, 0.90f, 0.65f, 1f);
                            if (roleAccentBar != null) roleAccentBar.color = new Color(0.22f, 0.90f, 0.65f, 1f);
                            roleDetailText.text = GameLocalization.Text("Lái Drone trinh sát radar tại trạm Airlock [E]", "Pilot Recon Drone at Airlock Station [E]");
                            if (skillCooldownTrack != null) skillCooldownTrack.SetActive(false);
                            break;
                    }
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
                boundPlayerRole = null;
                boundPlayerStamina = null;
                boundStunAbility = null;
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
                sanityText.text = $"{GameLocalization.Text("LÝ TRÍ", "SANITY")} <b>{curInt}</b> / {maxInt}  [{stateLabel}]";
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
                    statusBadgeText.text = GameLocalization.Text("<color=#2ECC71>[ỔN ĐỊNH]</color>", "<color=#2ECC71>[NOMINAL]</color>");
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
            }
        }

        private void UpdateLifeStateVisuals(PlayerLifeState state)
        {
            if (statusBadgeText == null) return;

            switch (state)
            {
                case PlayerLifeState.Alive:
                    float ratio = boundPlayerHealth != null ? boundPlayerHealth.HealthPercent : 1f;
                    statusBadgeText.text = ratio > 0.5f ? GameLocalization.Text("<color=#2ECC71>[ỔN ĐỊNH]</color>", "<color=#2ECC71>[NOMINAL]</color>") :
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
                    break;

                case PlayerLifeState.Dead:
                    statusBadgeText.text = GameLocalization.Text("<b><color=#7F8C8D>[ĐÃ HY SINH]</color></b>", "<b><color=#7F8C8D>[ELIMINATED]</color></b>");
                    if (healthFillImage != null) healthFillImage.fillAmount = 0f;
                    break;

                case PlayerLifeState.Escaped:
                    statusBadgeText.text = GameLocalization.Text("<b><color=#2ECC71>[ĐÃ THOÁT — QUAN SÁT]</color></b>", "<b><color=#2ECC71>[ESCAPED — SPECTATING]</color></b>");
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

            if (parentCanvas.renderMode == RenderMode.ScreenSpaceOverlay && (parentCanvas.sortingOrder < 90 || parentCanvas.sortingOrder == 100))
            {
                parentCanvas.sortingOrder = 90;
            }

            Transform targetParent = parentCanvas.transform;
            TMP_FontAsset sharedFont = HUDManager.GetSharedVietnameseFont();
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
                panelRect.anchoredPosition = new Vector2(30f, 26f);
                panelRect.sizeDelta = new Vector2(300f, 138f);

                Image panelBg = hudPanel.AddComponent<Image>();
                panelBg.color = new Color(0.05f, 0.08f, 0.12f, 0.90f);

                // Top Header Row: Icon + "SINH TỒN // TRẠNG THÁI" + Status Badge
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
                if (sharedFont != null) hudHeaderTitleText.font = sharedFont;
                hudHeaderTitleText.text = GameLocalization.Text("<color=#00E5FF>SINH TỒN</color> // CHỈ SỐ", "<color=#00E5FF>SURVIVOR</color> // VITALS");
                hudHeaderTitleText.fontSize = 12.5f;
                hudHeaderTitleText.fontStyle = FontStyles.Bold;
                hudHeaderTitleText.alignment = TextAlignmentOptions.Left;
                RectTransform titleRect = titleObj.GetComponent<RectTransform>();
                titleRect.anchorMin = new Vector2(0f, 0f);
                titleRect.anchorMax = new Vector2(0.44f, 1f);
                titleRect.sizeDelta = Vector2.zero;

                // Status Badge Text
                GameObject badgeObj = new GameObject("Status_Badge");
                badgeObj.transform.SetParent(headerRow.transform, false);
                statusBadgeText = badgeObj.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) statusBadgeText.font = sharedFont;
                statusBadgeText.text = GameLocalization.Text("<color=#2ECC71>[ỔN ĐỊNH]</color>", "<color=#2ECC71>[NOMINAL]</color>");
                statusBadgeText.fontSize = 12f;
                statusBadgeText.fontStyle = FontStyles.Bold;
                statusBadgeText.alignment = TextAlignmentOptions.Right;
                statusBadgeText.enableAutoSizing = true;
                statusBadgeText.fontSizeMin = 10.5f;
                statusBadgeText.fontSizeMax = 12f;
                RectTransform badgeRect = badgeObj.GetComponent<RectTransform>();
                badgeRect.anchorMin = new Vector2(0.45f, 0f);
                badgeRect.anchorMax = new Vector2(1f, 1f);
                badgeRect.sizeDelta = Vector2.zero;

                // Bar Background Track (HP)
                GameObject barTrackObj = new GameObject("Health_Bar_Track");
                barTrackObj.transform.SetParent(hudPanel.transform, false);
                Image trackImage = barTrackObj.AddComponent<Image>();
                trackImage.color = new Color(0.15f, 0.08f, 0.08f, 0.95f);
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
                if (sharedFont != null) hpText.font = sharedFont;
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
                sanityText.text = GameLocalization.Text("LÝ TRÍ <b>100</b> / 100  [ỔN ĐỊNH]", "SANITY <b>100</b> / 100  [STEADY]");
                sanityText.fontSize = 11.5f;
                sanityText.fontStyle = FontStyles.Bold;
                sanityText.alignment = TextAlignmentOptions.Center;
                sanityText.color = Color.white;
                RectTransform sanityTextRect = sanityTextObj.GetComponent<RectTransform>();
                sanityTextRect.anchorMin = Vector2.zero;
                sanityTextRect.anchorMax = Vector2.one;
                sanityTextRect.sizeDelta = Vector2.zero;

                // Stamina Bar Track (Below Sanity Bar)
                GameObject staminaTrackObj = new GameObject("Stamina_Bar_Track");
                staminaTrackObj.transform.SetParent(hudPanel.transform, false);
                Image staminaTrackBg = staminaTrackObj.AddComponent<Image>();
                staminaTrackBg.color = new Color(0.10f, 0.09f, 0.06f, 0.95f);
                RectTransform staminaTrackRect = staminaTrackObj.GetComponent<RectTransform>();
                staminaTrackRect.anchorMin = new Vector2(0f, 1f);
                staminaTrackRect.anchorMax = new Vector2(1f, 1f);
                staminaTrackRect.pivot = new Vector2(0.5f, 1f);
                staminaTrackRect.anchoredPosition = new Vector2(0f, -94f);
                staminaTrackRect.sizeDelta = new Vector2(-24f, 20f);

                // Stamina Fill Bar
                GameObject staminaFillObj = new GameObject("Stamina_Fill");
                staminaFillObj.transform.SetParent(staminaTrackObj.transform, false);
                staminaFillImage = staminaFillObj.AddComponent<Image>();
                staminaFillImage.sprite = whiteSprite;
                staminaFillImage.type = Image.Type.Filled;
                staminaFillImage.fillMethod = Image.FillMethod.Horizontal;
                staminaFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
                staminaFillImage.fillAmount = 1f;
                staminaFillImage.color = new Color(0.96f, 0.72f, 0.12f, 1f);
                RectTransform staminaFillRect = staminaFillObj.GetComponent<RectTransform>();
                staminaFillRect.anchorMin = Vector2.zero;
                staminaFillRect.anchorMax = Vector2.one;
                staminaFillRect.sizeDelta = Vector2.zero;

                // Stamina Text Overlay
                GameObject staminaTextObj = new GameObject("Stamina_Text");
                staminaTextObj.transform.SetParent(staminaTrackObj.transform, false);
                staminaText = staminaTextObj.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) staminaText.font = sharedFont;
                staminaText.text = GameLocalization.Text("THỂ LỰC <b>100</b> / 100", "STAMINA <b>100</b> / 100");
                staminaText.fontSize = 11f;
                staminaText.fontStyle = FontStyles.Bold;
                staminaText.alignment = TextAlignmentOptions.Center;
                staminaText.color = Color.white;
                RectTransform staminaTextRect = staminaTextObj.GetComponent<RectTransform>();
                staminaTextRect.anchorMin = Vector2.zero;
                staminaTextRect.anchorMax = Vector2.one;
                staminaTextRect.sizeDelta = Vector2.zero;
            }

            // Ensure existing or pre-wired Health_HUD_Panel has room, Vietnamese font, and Sanity bar
            if (hudPanel != null)
            {
                RectTransform pRt = hudPanel.GetComponent<RectTransform>();
                if (pRt != null)
                {
                    pRt.anchoredPosition = new Vector2(30f, 26f);
                    pRt.sizeDelta = new Vector2(300f, 112f);
                }

                Transform trackTf = hudPanel.transform.Find("Health_Bar_Track");
                if (trackTf != null)
                {
                    RectTransform tRt = trackTf.GetComponent<RectTransform>();
                    if (tRt != null) tRt.anchoredPosition = new Vector2(0f, 52f);
                }

                Transform titleTf = hudPanel.transform.Find("Header_Row/Title_Text");
                if (titleTf != null && titleTf.TryGetComponent(out TextMeshProUGUI hdrTitle))
                {
                    hudHeaderTitleText = hdrTitle;
                    if (sharedFont != null) hdrTitle.font = sharedFont;
                    hdrTitle.text = GameLocalization.Text("<color=#00E5FF>SINH TỒN</color> // CHỈ SỐ", "<color=#00E5FF>SURVIVOR</color> // VITALS");
                }

                if (statusBadgeText != null && sharedFont != null) statusBadgeText.font = sharedFont;
                if (hpText != null && sharedFont != null) hpText.font = sharedFont;

                if (sanityFillImage == null)
                {
                    // Sanity Bar inside Health_HUD_Panel
                    GameObject sanityTrack = new GameObject("Sanity_Bar_Track");
                    sanityTrack.transform.SetParent(hudPanel.transform, false);
                    sanityTrack.AddComponent<Image>().color = new Color(0.06f, 0.09f, 0.14f, 0.95f);
                    RectTransform stRt = sanityTrack.GetComponent<RectTransform>();
                    stRt.anchorMin = new Vector2(0f, 0f);
                    stRt.anchorMax = new Vector2(1f, 0f);
                    stRt.pivot = new Vector2(0.5f, 0f);
                    stRt.anchoredPosition = new Vector2(0f, 10f);
                    stRt.sizeDelta = new Vector2(-24f, 12f);

                    GameObject sanityFillObj = new GameObject("Sanity_Fill");
                    sanityFillObj.transform.SetParent(sanityTrack.transform, false);
                    sanityFillImage = sanityFillObj.AddComponent<Image>();
                    sanityFillImage.type = Image.Type.Filled;
                    sanityFillImage.fillMethod = Image.FillMethod.Horizontal;
                    sanityFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
                    sanityFillImage.fillAmount = 1f;
                    sanityFillImage.color = new Color(0.22f, 0.74f, 0.97f, 1f);
                    RectTransform sfRt = sanityFillObj.GetComponent<RectTransform>();
                    sfRt.anchorMin = Vector2.zero;
                    sfRt.anchorMax = Vector2.one;
                    sfRt.sizeDelta = Vector2.zero;

                    GameObject sanityTxtGo = new GameObject("Sanity_Text");
                    sanityTxtGo.transform.SetParent(hudPanel.transform, false);
                    sanityText = sanityTxtGo.AddComponent<TextMeshProUGUI>();
                    if (sharedFont != null) sanityText.font = sharedFont;
                    sanityText.text = GameLocalization.Text("LÝ TRÍ: 100% [ỔN ĐỊNH]", "SANITY: 100% [STEADY]");
                    sanityText.fontSize = 11.5f;
                    sanityText.fontStyle = FontStyles.Bold;
                    sanityText.alignment = TextAlignmentOptions.Left;
                    sanityText.color = new Color(0.75f, 0.88f, 0.98f, 1f);
                    RectTransform stxtRt = sanityTxtGo.GetComponent<RectTransform>();
                    stxtRt.anchorMin = new Vector2(0f, 0f);
                    stxtRt.anchorMax = new Vector2(1f, 0f);
                    stxtRt.pivot = new Vector2(0.5f, 0f);
                    stxtRt.anchoredPosition = new Vector2(0f, 25f);
                    stxtRt.sizeDelta = new Vector2(-24f, 18f);
                }
            }

            // Role & Skill HUD Card beside Vital Signs
            if (roleCardPanel == null)
            {
                roleCardPanel = new GameObject("RoleSkill_HUD_Card");
                roleCardPanel.transform.SetParent(targetParent, false);
                RectTransform rRt = roleCardPanel.AddComponent<RectTransform>();
                rRt.anchorMin = new Vector2(0f, 0f);
                rRt.anchorMax = new Vector2(0f, 0f);
                rRt.pivot = new Vector2(0f, 0f);
                rRt.anchoredPosition = new Vector2(344f, 26f);
                rRt.sizeDelta = new Vector2(310f, 82f);

                roleCardPanel.AddComponent<Image>().color = new Color(0.05f, 0.08f, 0.12f, 0.90f);

                GameObject accentGo = new GameObject("AccentBar");
                accentGo.transform.SetParent(roleCardPanel.transform, false);
                roleAccentBar = accentGo.AddComponent<Image>();
                roleAccentBar.color = new Color(0.22f, 0.74f, 0.97f, 1f);
                RectTransform aRt = accentGo.GetComponent<RectTransform>();
                aRt.anchorMin = new Vector2(0f, 0f);
                aRt.anchorMax = new Vector2(0f, 1f);
                aRt.pivot = new Vector2(0f, 0.5f);
                aRt.sizeDelta = new Vector2(4f, 0f);

                GameObject rNameGo = new GameObject("RoleName");
                rNameGo.transform.SetParent(roleCardPanel.transform, false);
                roleNameText = rNameGo.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) roleNameText.font = sharedFont;
                roleNameText.fontSize = 13f;
                roleNameText.fontStyle = FontStyles.Bold;
                roleNameText.alignment = TextAlignmentOptions.Left;
                roleNameText.color = new Color(0.22f, 0.74f, 0.97f, 1f);
                RectTransform rnRt = rNameGo.GetComponent<RectTransform>();
                rnRt.anchorMin = new Vector2(0f, 1f);
                rnRt.anchorMax = new Vector2(1f, 1f);
                rnRt.pivot = new Vector2(0.5f, 1f);
                rnRt.anchoredPosition = new Vector2(4f, -8f);
                rnRt.sizeDelta = new Vector2(-24f, 20f);

                GameObject rDetailGo = new GameObject("RoleDetail");
                rDetailGo.transform.SetParent(roleCardPanel.transform, false);
                roleDetailText = rDetailGo.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) roleDetailText.font = sharedFont;
                roleDetailText.fontSize = 12f;
                roleDetailText.alignment = TextAlignmentOptions.Left;
                roleDetailText.color = new Color(0.84f, 0.91f, 0.97f, 1f);
                RectTransform rdRt = rDetailGo.GetComponent<RectTransform>();
                rdRt.anchorMin = new Vector2(0f, 0f);
                rdRt.anchorMax = new Vector2(1f, 0f);
                rdRt.pivot = new Vector2(0.5f, 0f);
                rdRt.anchoredPosition = new Vector2(4f, 22f);
                rdRt.sizeDelta = new Vector2(-24f, 28f);

                skillCooldownTrack = new GameObject("SkillCooldownTrack");
                skillCooldownTrack.transform.SetParent(roleCardPanel.transform, false);
                skillCooldownTrack.AddComponent<Image>().color = new Color(0.08f, 0.12f, 0.18f, 0.95f);
                RectTransform sktRt = skillCooldownTrack.GetComponent<RectTransform>();
                sktRt.anchorMin = new Vector2(0f, 0f);
                sktRt.anchorMax = new Vector2(1f, 0f);
                sktRt.pivot = new Vector2(0.5f, 0f);
                sktRt.anchoredPosition = new Vector2(4f, 10f);
                sktRt.sizeDelta = new Vector2(-24f, 8f);

                GameObject skillFillGo = new GameObject("SkillCooldownFill");
                skillFillGo.transform.SetParent(skillCooldownTrack.transform, false);
                skillCooldownFill = skillFillGo.AddComponent<Image>();
                skillCooldownFill.type = Image.Type.Filled;
                skillCooldownFill.fillMethod = Image.FillMethod.Horizontal;
                skillCooldownFill.fillOrigin = (int)Image.OriginHorizontal.Left;
                skillCooldownFill.fillAmount = 1f;
                skillCooldownFill.color = new Color(0.22f, 0.88f, 0.60f, 1f);
                RectTransform skfRt = skillFillGo.GetComponent<RectTransform>();
                skfRt.anchorMin = Vector2.zero;
                skfRt.anchorMax = Vector2.one;
                skfRt.sizeDelta = Vector2.zero;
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
