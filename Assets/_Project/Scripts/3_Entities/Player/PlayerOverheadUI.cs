using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Displays an overhead world-space mini health bar and status indicator above each Survivor.
    /// Visible to all players in the room, showing teammate health and downed status.
    /// Purely visual view component, adheres to ARCHITECTURE_RULES.md Rule 2.
    /// </summary>
    [RequireComponent(typeof(PlayerHealth))]
    public class PlayerOverheadUI : MonoBehaviour
    {
        [Header("Overhead Positioning")]
        [SerializeField] private Vector3 offset = new Vector3(0f, 0.90f, 0f);

        [Header("Colors")]
        [SerializeField] private Color healthyColor = new Color(0.16f, 0.72f, 0.52f, 0.92f);   // Muted Emerald-Teal
        [SerializeField] private Color injuredColor = new Color(0.94f, 0.62f, 0.14f, 1f);     // Amber
        [SerializeField] private Color criticalColor = new Color(0.90f, 0.28f, 0.24f, 1f);    // Crimson
        [SerializeField] private Color downedColor = new Color(1.0f, 0.15f, 0.15f, 1f);       // Bright Pulsing Red

        private PlayerHealth playerHealth;
        private PlayerController playerController;
        private PlayerRole playerRole;
        private ShadeStunState stunState;

        private GameObject canvasObj;
        private CanvasGroup canvasGroup;
        private Image fillBarImage;
        private TextMeshProUGUI statusLabel;
        private RectTransform barRect;
        private string cachedStatusText;
        private Color cachedStatusColor = new Color(-1f, -1f, -1f, -1f);
        private float cachedFillAmount = -1f;
        private Color cachedFillColor = new Color(-1f, -1f, -1f, -1f);
        private bool wasMonsterOverhead;

        private void Awake()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }

            playerHealth = GetComponent<PlayerHealth>();
            playerController = GetComponent<PlayerController>();
            playerRole = GetComponent<PlayerRole>();
            stunState = GetComponent<ShadeStunState>();

            BuildOverheadUI();
        }

        private void OnEnable()
        {
            if (playerHealth != null)
            {
                playerHealth.OnHealthChanged += HandleHealthChanged;
                playerHealth.OnLifeStateChanged += HandleLifeStateChanged;
            }
            if (playerRole != null)
            {
                playerRole.OnRoleChanged += HandleRoleChanged;
            }
            TheLastSignal.Core.GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            TheLastSignal.Core.GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            TheLastSignal.Core.GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            if (canvasObj != null && canvasObj.activeSelf)
            {
                canvasObj.SetActive(false);
            }
            if (playerHealth != null)
            {
                playerHealth.OnHealthChanged -= HandleHealthChanged;
                playerHealth.OnLifeStateChanged -= HandleLifeStateChanged;
            }
            if (playerRole != null)
            {
                playerRole.OnRoleChanged -= HandleRoleChanged;
            }
        }

        private void HandleRoleChanged(TheLastSignal.Core.SurvivorRole _)
        {
            cachedStatusText = null;
            if (playerHealth != null)
            {
                HandleLifeStateChanged(playerHealth.LifeState);
            }
            else if (statusLabel != null)
            {
                SetOverheadLabel(GetCrewDisplayLabel(), Color.white);
            }
        }

        private void HandleLanguageChanged(TheLastSignal.Core.GameLanguage _)
        {
            cachedStatusText = null;
            if (statusLabel != null)
            {
                TheLastSignal.UI.VietnameseUiFontUtility.EnsureValidFonts(canvasObj);
            }
            if (playerHealth != null)
            {
                HandleLifeStateChanged(playerHealth.LifeState);
            }
        }

        private string GetCrewDisplayLabel()
        {
            if (playerController != null && playerController.TryGetComponent(out PlayerRole roleComp))
            {
                return TheLastSignal.Core.GameLocalization.LocalizeRole(roleComp.Role);
            }
            int slot = playerController != null ? Mathf.Max(0, playerController.SlotIndex) : 0;
            return $"P{slot + 1}";
        }

        private void SetOverheadLabel(string text, Color color)
        {
            if (statusLabel == null) return;
            if (!string.Equals(cachedStatusText, text, System.StringComparison.Ordinal))
            {
                cachedStatusText = text;
                statusLabel.text = text;
            }
            if (cachedStatusColor != color)
            {
                cachedStatusColor = color;
                statusLabel.color = color;
            }
        }

        private void SetOverheadBar(float fill, Color color)
        {
            if (fillBarImage == null) return;
            if (!Mathf.Approximately(cachedFillAmount, fill))
            {
                cachedFillAmount = fill;
                fillBarImage.fillAmount = fill;
            }
            if (cachedFillColor != color)
            {
                cachedFillColor = color;
                fillBarImage.color = color;
            }
        }

        private void LateUpdate()
        {
            if (canvasObj == null) return;

            bool isMonster = playerController != null && playerController.IsMonster;
            bool isEscaped = playerHealth != null && playerHealth.IsEscaped;
            if (isEscaped || TheLastSignal.UI.HUDManager.IsEndMatchVisible)
            {
                if (canvasObj.activeSelf) canvasObj.SetActive(false);
                return;
            }

            if (!canvasObj.activeSelf)
            {
                canvasObj.SetActive(true);
            }

            // Adjust offset height (The Shade sprite is taller: 92px vs survivor 64px)
            Vector3 currentOffset = isMonster ? new Vector3(0f, 1.22f, 0f) : offset;
            canvasObj.transform.position = transform.position + currentOffset;
            canvasObj.transform.rotation = Quaternion.identity;

            if (canvasGroup != null)
            {
                bool injuredOrDowned = playerHealth != null && (playerHealth.IsDowned || playerHealth.IsDead || playerHealth.HealthPercent < 0.99f);
                float targetAlpha = (isMonster || injuredOrDowned) ? 1f : 0.56f;
                if (!Mathf.Approximately(canvasGroup.alpha, targetAlpha))
                {
                    canvasGroup.alpha = targetAlpha;
                }
            }

            if (isMonster)
            {
                wasMonsterOverhead = true;
                bool isStunned = stunState != null && stunState.IsStunned;
                if (statusLabel != null)
                {
                    if (playerHealth != null && playerHealth.IsDead)
                    {
                        SetOverheadLabel(
                            TheLastSignal.Core.GameLocalization.IsEnglish ? "<b><color=#888888>[ELIMINATED]</color></b>" : "<b><color=#888888>[ĐÃ HY SINH]</color></b>",
                            new Color(0.6f, 0.6f, 0.6f, 0.8f));
                    }
                    else if (isStunned)
                    {
                        float flash = 0.65f + 0.35f * Mathf.Sin(Time.time * 18f);
                        string stunText = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<b><color=#00E5FF>[EMP STUNNED {stunState.StunRemaining:0.0}s]</color></b>"
                            : $"<b><color=#00E5FF>[CHOÁNG EMP {stunState.StunRemaining:0.0}s]</color></b>";
                        SetOverheadLabel(stunText, new Color(0.1f, 0.9f, 1f, flash));
                    }
                    else
                    {
                        SetOverheadLabel("<b><color=#FF2233>[THE SHADE]</color></b>", new Color(1f, 0.2f, 0.25f, 1f));
                    }
                }
                if (fillBarImage != null && playerHealth != null)
                {
                    SetOverheadBar(
                        playerHealth.IsDead ? 0f : playerHealth.HealthPercent,
                        isStunned ? new Color(0.05f, 0.85f, 1.0f, 1f) : new Color(0.95f, 0.15f, 0.20f, 1f));
                }
                return;
            }
            else if (wasMonsterOverhead)
            {
                wasMonsterOverhead = false;
                // Revert to survivor appearance
                HandleLifeStateChanged(playerHealth != null ? playerHealth.LifeState : PlayerLifeState.Alive);
                if (playerHealth != null) HandleHealthChanged(playerHealth.CurrentHealth, playerHealth.MaxHealth);
            }

            // Pulse effect when downed or show Channeled Revive progress bar
            if (playerHealth != null && playerHealth.IsDowned)
            {
                if (playerHealth.IsBeingRevived)
                {
                    float p = playerHealth.ReviveProgress;
                    string revText = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b><color=#44FF99>[REVIVING {(p * 100f):0}%]</color></b>"
                        : $"<b><color=#44FF99>[ĐANG CỨU {(p * 100f):0}%]</color></b>";
                    SetOverheadLabel(revText, new Color(0.25f, 1.0f, 0.65f, 1f));
                    SetOverheadBar(p, new Color(0.20f, 0.95f, 0.55f, 1f));
                }
                else
                {
                    float alpha = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
                    string downedText = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#FF2222>[DOWNED]</color></b>"
                        : "<b><color=#FF2222>[GỤC NGÃ]</color></b>";
                    SetOverheadLabel(downedText, new Color(downedColor.r, downedColor.g, downedColor.b, alpha));
                    SetOverheadBar(0f, downedColor);
                }
            }
            else if (playerHealth == null || playerHealth.IsAlive)
            {
                SetOverheadLabel(GetCrewDisplayLabel(), new Color(0.86f, 0.92f, 0.98f, 0.90f));
            }
        }

        private void HandleHealthChanged(float current, float max)
        {
            if (fillBarImage == null) return;

            float ratio = max > 0.001f ? Mathf.Clamp01(current / max) : 0f;
            fillBarImage.fillAmount = ratio;

            if (playerController != null && playerController.IsMonster)
            {
                fillBarImage.color = new Color(0.95f, 0.15f, 0.20f, 1f);
            }
            else if (playerHealth != null && playerHealth.IsDowned)
            {
                fillBarImage.color = downedColor;
            }
            else
            {
                fillBarImage.color = ratio > 0.5f ? healthyColor : (ratio > 0.25f ? injuredColor : criticalColor);
            }
        }

        private void HandleLifeStateChanged(PlayerLifeState state)
        {
            if (statusLabel == null) return;

            if (playerController != null && playerController.IsMonster)
            {
                statusLabel.text = "<b><color=#FF2233>[THE SHADE]</color></b>";
                statusLabel.color = new Color(1f, 0.2f, 0.25f, 1f);
                if (fillBarImage != null)
                {
                    fillBarImage.color = new Color(0.95f, 0.15f, 0.20f, 1f);
                    fillBarImage.fillAmount = playerHealth != null ? playerHealth.HealthPercent : 1f;
                }
                return;
            }

            switch (state)
            {
                case PlayerLifeState.Alive:
                    string nameLabel = GetCrewDisplayLabel();
                    statusLabel.text = nameLabel;
                    cachedStatusText = nameLabel;
                    statusLabel.color = Color.white;
                    if (fillBarImage != null)
                    {
                        float ratio = playerHealth != null ? playerHealth.HealthPercent : 1f;
                        fillBarImage.color = ratio > 0.5f ? healthyColor : (ratio > 0.25f ? injuredColor : criticalColor);
                    }
                    break;

                case PlayerLifeState.Downed:
                    statusLabel.text = TheLastSignal.Core.GameLocalization.Text("<b><color=#FF2222>[GỤC NGÃ]</color></b>", "<b><color=#FF2222>[DOWNED]</color></b>");
                    cachedStatusText = statusLabel.text;
                    if (fillBarImage != null)
                    {
                        fillBarImage.fillAmount = 0f;
                        fillBarImage.color = downedColor;
                    }
                    break;

                case PlayerLifeState.Dead:
                    statusLabel.text = TheLastSignal.Core.GameLocalization.Text("<b><color=#888888>[ĐÃ HY SINH]</color></b>", "<b><color=#888888>[ELIMINATED]</color></b>");
                    cachedStatusText = statusLabel.text;
                    if (fillBarImage != null) fillBarImage.fillAmount = 0f;
                    break;

                case PlayerLifeState.Escaped:
                    statusLabel.text = TheLastSignal.Core.GameLocalization.Text("<b><color=#2ECC71>[ĐÃ THOÁT]</color></b>", "<b><color=#2ECC71>[ESCAPED]</color></b>");
                    if (canvasObj != null) canvasObj.SetActive(false);
                    break;
            }
        }

        private void BuildOverheadUI()
        {
            // Create root World-Space Canvas
            canvasObj = new GameObject("Overhead_Health_Canvas");
            canvasObj.transform.SetParent(null); // Keep at root to decouple rotation/scale
            canvasObj.transform.position = transform.position + offset;
            canvasObj.transform.localScale = Vector3.one * 0.014f; // Subtle world-space footprint

            Canvas canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            // Always render on top of map, obstacles, walls, and character sprites
            canvas.sortingLayerName = SortingLayer.NameToID("OverheadUI") != 0 ? "OverheadUI" : "Characters";
            canvas.sortingOrder = 500;
            canvasGroup = canvasObj.AddComponent<CanvasGroup>();
            canvasGroup.interactable = false;
            canvasGroup.blocksRaycasts = false;
            canvasGroup.alpha = 0.56f;

            RectTransform canvasRect = canvasObj.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(76f, 20f);

            // Background Bar
            GameObject bgObj = new GameObject("Bar_BG");
            bgObj.transform.SetParent(canvasObj.transform, false);
            Image bgImage = bgObj.AddComponent<Image>();
            bgImage.color = new Color(0.03f, 0.045f, 0.075f, 0.88f);
            bgImage.raycastTarget = false;
            Outline barOutline = bgObj.AddComponent<Outline>();
            barOutline.effectColor = new Color(0.28f, 0.36f, 0.48f, 0.55f);
            barOutline.effectDistance = new Vector2(0.75f, -0.75f);
            RectTransform bgRect = bgObj.GetComponent<RectTransform>();
            bgRect.anchorMin = new Vector2(0.5f, 0.5f);
            bgRect.anchorMax = new Vector2(0.5f, 0.5f);
            bgRect.anchoredPosition = new Vector2(0f, -3.5f);
            bgRect.sizeDelta = new Vector2(54f, 4.5f);

            // Fill Bar
            GameObject fillObj = new GameObject("Bar_Fill");
            fillObj.transform.SetParent(bgObj.transform, false);
            fillBarImage = fillObj.AddComponent<Image>();
            fillBarImage.sprite = TheLastSignal.UI.VietnameseUiFontUtility.GetSolidWhiteSprite();
            fillBarImage.type = Image.Type.Filled;
            fillBarImage.fillMethod = Image.FillMethod.Horizontal;
            fillBarImage.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillBarImage.fillAmount = 1f;
            fillBarImage.color = healthyColor;
            fillBarImage.raycastTarget = false;

            RectTransform fillRect = fillObj.GetComponent<RectTransform>();
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = Vector2.one;
            fillRect.sizeDelta = Vector2.zero;

            // Status Label
            GameObject labelObj = new GameObject("Status_Label");
            labelObj.transform.SetParent(canvasObj.transform, false);
            statusLabel = labelObj.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset viFont = TheLastSignal.UI.VietnameseUiFontUtility.GetMonoFont()
                ?? TheLastSignal.UI.VietnameseUiFontUtility.GetSharedFont();
            if (viFont != null) statusLabel.font = viFont;
            statusLabel.alignment = TextAlignmentOptions.Center;
            statusLabel.fontSize = 9f;
            statusLabel.fontStyle = FontStyles.Bold;
            statusLabel.text = GetCrewDisplayLabel();
            statusLabel.color = new Color(0.86f, 0.92f, 0.98f, 0.90f);
            statusLabel.raycastTarget = false;

            RectTransform labelRect = labelObj.GetComponent<RectTransform>();
            labelRect.anchorMin = new Vector2(0.5f, 0.5f);
            labelRect.anchorMax = new Vector2(0.5f, 0.5f);
            labelRect.anchoredPosition = new Vector2(0f, 6.5f);
            labelRect.sizeDelta = new Vector2(140f, 16f);
        }

        private void OnDestroy()
        {
            if (canvasObj != null)
            {
                Destroy(canvasObj);
            }
        }
    }
}
