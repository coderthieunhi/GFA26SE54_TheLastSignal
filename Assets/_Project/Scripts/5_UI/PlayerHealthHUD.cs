using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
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
        [SerializeField] private Image damageFlashOverlay;

        [Header("Color Tuning")]
        [SerializeField] private Color healthyColor = new Color(0.18f, 0.80f, 0.44f, 1f);   // #2ECC71
        [SerializeField] private Color warningColor = new Color(0.95f, 0.61f, 0.07f, 1f);   // #F39C12
        [SerializeField] private Color criticalColor = new Color(0.91f, 0.30f, 0.24f, 1f);  // #E74C3C
        [SerializeField] private Color downedColor = new Color(1.0f, 0.15f, 0.15f, 1f);

        [Header("Animation")]
        [SerializeField] private float ghostLagSpeed = 2.5f;

        private PlayerHealth boundPlayerHealth;
        private PlayerSanityState boundSanityState;
        private PlayerRole boundPlayerRole;
        private PlayerStamina boundPlayerStamina;
        private LogisticsStunAbility boundStunAbility;

        private Image sanityFillImage;
        private TextMeshProUGUI sanityText;
        private GameObject roleCardPanel;
        private Image roleAccentBar;
        private TextMeshProUGUI roleNameText;
        private TextMeshProUGUI roleDetailText;
        private Image skillCooldownFill;
        private GameObject skillCooldownTrack;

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
            ClearDamageFlash();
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

            // Pulsing badge when downed
            if (boundPlayerHealth != null && boundPlayerHealth.IsDowned && statusBadgeText != null)
            {
                float alpha = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
                statusBadgeText.color = new Color(downedColor.r, downedColor.g, downedColor.b, alpha);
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
                    tag = "BÌNH TĨNH";
                    barColor = new Color(0.22f, 0.74f, 0.97f, 1f);
                }
                else if (sanity >= 40f)
                {
                    tag = "BẤT AN";
                    barColor = new Color(0.95f, 0.65f, 0.12f, 1f);
                }
                else if (sanity >= 15f)
                {
                    tag = "HOẢNG LOẠN";
                    barColor = new Color(0.96f, 0.42f, 0.14f, 1f);
                }
                else
                {
                    tag = "SUY SỤP";
                    barColor = new Color(0.95f, 0.22f, 0.22f, 1f);
                }

                sanityFillImage.color = barColor;
                sanityText.text = $"LÝ TRÍ: {Mathf.CeilToInt(sanity)}% [{tag}]";
            }

            if (roleNameText != null && roleDetailText != null && boundPlayerRole != null)
            {
                SurvivorRole role = boundPlayerRole.Role;
                switch (role)
                {
                    case SurvivorRole.Engineer:
                        roleNameText.text = "VAI TRÒ: KỸ SƯ (ENGINEER)";
                        roleNameText.color = new Color(0.96f, 0.72f, 0.22f, 1f);
                        if (roleAccentBar != null) roleAccentBar.color = new Color(0.96f, 0.72f, 0.22f, 1f);
                        float stam = boundPlayerStamina != null ? boundPlayerStamina.MaxStamina : 140f;
                        roleDetailText.text = $"Sửa trạm nhanh +40%  •  Thể lực {Mathf.RoundToInt(stam)}";
                        if (skillCooldownTrack != null) skillCooldownTrack.SetActive(false);
                        break;

                    case SurvivorRole.Logistics:
                        roleNameText.text = "VAI TRÒ: HẬU CẦN (LOGISTICS)";
                        roleNameText.color = new Color(0.22f, 0.85f, 0.96f, 1f);
                        if (roleAccentBar != null) roleAccentBar.color = new Color(0.22f, 0.85f, 0.96f, 1f);
                        if (skillCooldownTrack != null) skillCooldownTrack.SetActive(true);
                        if (boundStunAbility != null && !boundStunAbility.IsReady)
                        {
                            float maxCd = boundPlayerRole.Data != null ? Mathf.Max(1f, boundPlayerRole.Data.stunCooldown) : 15f;
                            float rem = boundStunAbility.CooldownRemaining;
                            roleDetailText.text = $"[Q] Xung EMP: Hồi {Mathf.CeilToInt(rem)}s";
                            if (skillCooldownFill != null)
                            {
                                skillCooldownFill.fillAmount = Mathf.Clamp01(1f - (rem / maxCd));
                                skillCooldownFill.color = new Color(0.95f, 0.65f, 0.12f, 1f);
                            }
                        }
                        else
                        {
                            roleDetailText.text = "[Q] Xung EMP: <color=#2ECC71>SẴN SÀNG</color>";
                            if (skillCooldownFill != null)
                            {
                                skillCooldownFill.fillAmount = 1f;
                                skillCooldownFill.color = new Color(0.22f, 0.88f, 0.60f, 1f);
                            }
                        }
                        break;

                    case SurvivorRole.DroneOperator:
                    default:
                        roleNameText.text = "VAI TRÒ: ĐIỀU KHIỂN DRONE";
                        roleNameText.color = new Color(0.22f, 0.90f, 0.65f, 1f);
                        if (roleAccentBar != null) roleAccentBar.color = new Color(0.22f, 0.90f, 0.65f, 1f);
                        roleDetailText.text = "Lái Drone trinh sát radar tại trạm Airlock [E]";
                        if (skillCooldownTrack != null) skillCooldownTrack.SetActive(false);
                        break;
                }
            }
        }

        public void UnbindFromPlayer(PlayerHealth playerHealth)
        {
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
                    statusBadgeText.text = "<color=#2ECC71>[ỔN ĐỊNH]</color>";
                }
                else if (ratio > 0.25f)
                {
                    statusBadgeText.text = "<color=#F39C12>[CẢNH BÁO]</color>";
                }
                else if (ratio > 0f)
                {
                    statusBadgeText.text = "<color=#E74C3C>[NGUY KỊCH]</color>";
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
                    statusBadgeText.text = ratio > 0.5f ? "<color=#2ECC71>[ỔN ĐỊNH]</color>" :
                        (ratio > 0.25f ? "<color=#F39C12>[CẢNH BÁO]</color>" : "<color=#E74C3C>[NGUY KỊCH]</color>");
                    break;

                case PlayerLifeState.Downed:
                    statusBadgeText.text = "<b><color=#FF2222>[GỤC NGÃ - CẦN CỨU]</color></b>";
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
                    statusBadgeText.text = "<b><color=#7F8C8D>[TỬ NẠN]</color></b>";
                    if (healthFillImage != null) healthFillImage.fillAmount = 0f;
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

        private void EnsureUIElements()
        {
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
                panelRect.sizeDelta = new Vector2(300f, 112f);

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
                TextMeshProUGUI titleText = titleObj.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) titleText.font = sharedFont;
                titleText.text = "<color=#00E5FF>SINH TỒN</color> // TRẠNG THÁI";
                titleText.fontSize = 12.5f;
                titleText.fontStyle = FontStyles.Bold;
                titleText.alignment = TextAlignmentOptions.Left;
                RectTransform titleRect = titleObj.GetComponent<RectTransform>();
                titleRect.anchorMin = new Vector2(0f, 0f);
                titleRect.anchorMax = new Vector2(0.6f, 1f);
                titleRect.sizeDelta = Vector2.zero;

                // Status Badge Text
                GameObject badgeObj = new GameObject("Status_Badge");
                badgeObj.transform.SetParent(headerRow.transform, false);
                statusBadgeText = badgeObj.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) statusBadgeText.font = sharedFont;
                statusBadgeText.text = "<color=#2ECC71>[ỔN ĐỊNH]</color>";
                statusBadgeText.fontSize = 12f;
                statusBadgeText.fontStyle = FontStyles.Bold;
                statusBadgeText.alignment = TextAlignmentOptions.Right;
                RectTransform badgeRect = badgeObj.GetComponent<RectTransform>();
                badgeRect.anchorMin = new Vector2(0.6f, 0f);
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
                    if (sharedFont != null) hdrTitle.font = sharedFont;
                    hdrTitle.text = "<color=#00E5FF>SINH TỒN</color> // TRẠNG THÁI";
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
                    sanityText.text = "LÝ TRÍ: 100% [BÌNH TĨNH]";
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
                rRt.sizeDelta = new Vector2(270f, 82f);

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
