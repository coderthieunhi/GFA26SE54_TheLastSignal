using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Systems;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Brutalist Sci-Fi HUD Overlay for The Shade (Apex Predator role).
    /// Features:
    /// - Only visible when the local player is acting as The Shade.
    /// - Dynamic strike reticle: turns bright red with '[STRIKE RANGE]' when a Survivor is within 1.8m.
    /// - 2 Simple Skill cards: [M1/F] Claw Slash (50 DMG) & [M2/Space] Shadow Dash (6s cooldown).
    /// - Environmental light exposure and EMP stun status display.
    /// - F7/F8 toggle hotkey hint for instant editor testing.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class ShadeHUDOverlay : MonoBehaviour
    {
        public static ShadeHUDOverlay Instance { get; private set; }

        [Header("Telemetry Labels")]
        [SerializeField] private TextMeshProUGUI headerTitleText;
        [SerializeField] private TextMeshProUGUI statusText;

        [Header("The Shade Health Display")]
        [SerializeField] private Image shadeHealthFill;
        [SerializeField] private TextMeshProUGUI shadeHpText;

        [Header("Skill Displays")]
        [SerializeField] private TextMeshProUGUI slashSkillText;
        [SerializeField] private TextMeshProUGUI dashSkillText;
        [SerializeField] private TextMeshProUGUI blackoutSkillText;
        [SerializeField] private Image dashCooldownFill;

        [Header("Root")]
        [SerializeField] private GameObject overlayRoot;

        private Image strikeReticleImage;
        private RectTransform strikeReticleRect;
        private TextMeshProUGUI reticlePromptText;
        private Image statusEdgeTop;
        private Image statusEdgeBottom;
        private Image statusEdgeLeft;
        private Image statusEdgeRight;

        private struct FaultAlertEntry
        {
            public Vector2 WorldPosition;
            public string Label;
            public float ExpireTime;
            public float Duration;
        }

        private sealed class FaultAlertWidget
        {
            public GameObject Root;
            public RectTransform Rect;
            public Image BadgeBg;
            public Image DiamondCore;
            public TextMeshProUGUI LabelText;
        }

        private readonly List<FaultAlertEntry> activeFaultAlerts = new List<FaultAlertEntry>();
        private readonly List<FaultAlertWidget> faultWidgets = new List<FaultAlertWidget>();
        private readonly List<FaultAlertWidget> panicWidgets = new List<FaultAlertWidget>();
        private Transform faultMarkerContainer;
        private AudioSource faultAlertAudioSource;
        private AudioClip faultAlertClip;

        private PlayerController localPlayer;
        private PlayerHealth cachedLocalHealth;
        private ShadeCombatController combatController;
        private static Sprite cachedSolidWhite;
        private GameLanguage? builtLanguage = null;
        private string cachedShadeHpText;
        private string cachedStatusText;
        private string cachedSlashSkillText;
        private string cachedDashSkillText;
        private string cachedBlackoutSkillText;
        private string cachedReticlePromptText;
        private Color cachedEdgeColor = new Color(-1f, -1f, -1f, -1f);

        private void OnEnable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
            NoiseAlertSystem.OnFaultNoiseEmitted -= HandleFaultNoiseEmitted;
            NoiseAlertSystem.OnFaultNoiseEmitted += HandleFaultNoiseEmitted;
        }

        private void OnDisable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            NoiseAlertSystem.OnFaultNoiseEmitted -= HandleFaultNoiseEmitted;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (faultAlertClip != null) { Destroy(faultAlertClip); faultAlertClip = null; }
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            cachedShadeHpText = null;
            cachedStatusText = null;
            cachedSlashSkillText = null;
            cachedDashSkillText = null;
            cachedBlackoutSkillText = null;
            cachedReticlePromptText = null;
            bool wasVisible = overlayRoot != null && overlayRoot.activeSelf;
            EnsureCanvasAndHierarchy();
            if (overlayRoot != null)
            {
                overlayRoot.SetActive(wasVisible);
            }
        }

        private void Awake()
        {
            // Dedicated Server safety guard
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            EnsureCanvasAndHierarchy();
            if (overlayRoot != null) overlayRoot.SetActive(false);
        }

        private static void SetTmpIfChanged(TextMeshProUGUI tmp, ref string cached, string next)
        {
            if (tmp == null) return;
            if (!string.Equals(cached, next, System.StringComparison.Ordinal))
            {
                cached = next;
                tmp.text = next;
            }
        }

        private void Update()
        {
            // Refresh local player if null or stale offline scene instance
            PlayerController currentLocal = PlayerController.Local;
            if (localPlayer == null ||
                !localPlayer.gameObject.activeInHierarchy ||
                (currentLocal != null && localPlayer != currentLocal))
            {
                localPlayer = currentLocal;
                combatController = null;
                cachedLocalHealth = null;
            }

            if (localPlayer != null && combatController == null)
            {
                combatController = localPlayer.GetComponent<ShadeCombatController>();
                cachedLocalHealth = localPlayer.GetComponent<PlayerHealth>();
            }

            // Only show HUD if local player is The Shade during active unpaused gameplay
            bool isShade =
                localPlayer != null &&
                localPlayer.IsMonster &&
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !HUDManager.IsEndMatchVisible &&
                !DroneController.IsLocalOperatorFlying &&
                !HUDManager.IsAnyGameplayModalOpen &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying);
            if (overlayRoot != null && overlayRoot.activeSelf != isShade)
            {
                overlayRoot.SetActive(isShade);
            }

            RefreshFaultAlertMarkers(isShade);
            RefreshBreakingPanicMarkers(isShade);

            if (!isShade || combatController == null)
            {
                return;
            }

            // 1. Update The Shade Health Bar
            PlayerHealth localHealth = cachedLocalHealth;
            if (localHealth != null)
            {
                if (shadeHealthFill != null)
                {
                    shadeHealthFill.fillAmount = localHealth.HealthPercent;
                }
                if (shadeHpText != null)
                {
                    SetTmpIfChanged(shadeHpText, ref cachedShadeHpText,
                        $"<b>{(int)localHealth.CurrentHealth}</b> / {(int)localHealth.MaxHealth} HP");
                }
            }

            // 2. Strike Range Prompt in Center Reticle & Skill Card
            bool inStrikeRange = combatController.NearestSurvivorInRange != null;
            UpdateCenterReticleAndEdgeVignette(inStrikeRange);

            // 3. Update Environmental Status
            if (statusText != null)
            {
                string nextStatus;
                if (combatController.IsStunned)
                {
                    nextStatus = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b><color=#00D4FF>[EMP STUN] {combatController.StunRemaining:0.0}s — LOCKED</color></b>"
                        : $"<b><color=#00D4FF>[CHOÁNG EMP] {combatController.StunRemaining:0.0}s — BỊ KHÓA</color></b>";
                }
                else if (combatController.IsInStrongLight)
                {
                    nextStatus = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#FF4422>[SUPPRESSED] STRONG LIGHT • DASH BLOCKED</color></b>"
                        : "<b><color=#FF4422>[BỊ CHẾ ÁP] ÁNH SÁNG MẠNH • KHÓA LƯỚT</color></b>";
                }
                else if (combatController.IsExposedToLight)
                {
                    nextStatus = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#FFAA00>[EXPOSED] LIGHT • -28% SPEED</color></b>"
                        : "<b><color=#FFAA00>[LỘ DIỆN] ÁNH SÁNG • -28% TỐC ĐỘ</color></b>";
                }
                else
                {
                    nextStatus = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#FF2244>[SHADOWS] APEX PREDATOR • +15% SPEED</color></b>"
                        : "<b><color=#FF2244>[BÓNG TỐI] SĂN MỒI • +15% TỐC ĐỘ</color></b>";
                }
                SetTmpIfChanged(statusText, ref cachedStatusText, nextStatus);
            }

            // 3. Update Skill 1 (Claw Slash)
            if (slashSkillText != null)
            {
                string nextSlash;
                if (combatController.IsStunned)
                {
                    nextSlash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b>[LMB / F] CLAW SLASH</b>  <color=#00D4FF>[EMP {combatController.StunRemaining:0.0}s]</color>"
                        : $"<b>[Chuột Trái / F] CÀO XÉ</b>  <color=#00D4FF>[EMP {combatController.StunRemaining:0.0}s]</color>";
                }
                else if (combatController.SlashCooldownRemaining > 0f)
                {
                    nextSlash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b>[LMB / F] CLAW SLASH</b>  <color=#FFAA00>[{combatController.SlashCooldownRemaining:0.0}s]</color>"
                        : $"<b>[Chuột Trái / F] CÀO XÉ</b>  <color=#FFAA00>[{combatController.SlashCooldownRemaining:0.0}s]</color>";
                }
                else if (inStrikeRange)
                {
                    var target = combatController.NearestSurvivorInRange;
                    if (target != null && target.IsDowned)
                    {
                        nextSlash = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? "<b>[LMB / F] CLAW SLASH</b>  <color=#FF0044>[EXECUTE]</color>"
                            : "<b>[Chuột Trái / F] CÀO XÉ</b>  <color=#FF0044>[KẾT LIỄU]</color>";
                    }
                    else
                    {
                        nextSlash = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? "<b>[LMB / F] CLAW SLASH</b>  <color=#FF2233>[IN RANGE - 50 DMG]</color>"
                            : "<b>[Chuột Trái / F] CÀO XÉ</b>  <color=#FF2233>[TRONG TẦM - 50 ST]</color>";
                    }
                }
                else
                {
                    nextSlash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b>[LMB / F] CLAW SLASH</b>  <color=#FF2233>[READY - 50 DMG]</color>"
                        : "<b>[Chuột Trái / F] CÀO XÉ</b>  <color=#FF2233>[SẴN SÀNG - 50 ST]</color>";
                }
                SetTmpIfChanged(slashSkillText, ref cachedSlashSkillText, nextSlash);
            }

            // 4. Update Skill 2 (Shadow Dash)
            if (dashSkillText != null)
            {
                string nextDash;
                if (combatController.IsStunned)
                {
                    nextDash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b>[RMB / SPACE] SHADOW DASH</b>  <color=#00D4FF>[EMP {combatController.StunRemaining:0.0}s]</color>"
                        : $"<b>[Chuột Phải / SPACE] LƯỚT BÓNG</b>  <color=#00D4FF>[EMP {combatController.StunRemaining:0.0}s]</color>";
                }
                else if (combatController.DashCooldownRemaining > 0f)
                {
                    nextDash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<b>[RMB / SPACE] SHADOW DASH</b>  <color=#FFAA00>[{combatController.DashCooldownRemaining:0.0}s]</color>"
                        : $"<b>[Chuột Phải / SPACE] LƯỚT BÓNG</b>  <color=#FFAA00>[{combatController.DashCooldownRemaining:0.0}s]</color>";
                }
                else
                {
                    nextDash = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b>[RMB / SPACE] SHADOW DASH</b>  <color=#00FFCC>[READY - 4.5m]</color>"
                        : "<b>[Chuột Phải / SPACE] LƯỚT BÓNG</b>  <color=#00FFCC>[SẴN SÀNG - 4.5m]</color>";
                }
                SetTmpIfChanged(dashSkillText, ref cachedDashSkillText, nextDash);
            }

            if (dashCooldownFill != null)
            {
                dashCooldownFill.fillAmount = combatController.DashCooldownPercent;
            }

            // 5. Update Skill 3 ([Q] Shadow Blackout)
            if (blackoutSkillText != null)
            {
                string nextBlackout;
                if (combatController.IsStunned)
                {
                    nextBlackout = GameLocalization.IsEnglish
                        ? $"<b>[Q] BLACKOUT</b>  <color=#00D4FF>[EMP]</color>"
                        : $"<b>[Q] CẮT ĐIỆN</b>  <color=#00D4FF>[EMP]</color>";
                }
                else if (combatController.BlackoutActiveRemaining > 0.05f)
                {
                    nextBlackout = GameLocalization.IsEnglish
                        ? $"<b>[Q] BLACKOUT</b>  <color=#C084FC>[ACTIVE {combatController.BlackoutActiveRemaining:0.0}s]</color>"
                        : $"<b>[Q] CẮT ĐIỆN</b>  <color=#C084FC>[HIỆU LỰC {combatController.BlackoutActiveRemaining:0.0}s]</color>";
                }
                else if (combatController.BlackoutCooldownRemaining > 0.05f)
                {
                    nextBlackout = GameLocalization.IsEnglish
                        ? $"<b>[Q] BLACKOUT</b>  <color=#FFAA00>[{combatController.BlackoutCooldownRemaining:0.0}s]</color>"
                        : $"<b>[Q] CẮT ĐIỆN</b>  <color=#FFAA00>[{combatController.BlackoutCooldownRemaining:0.0}s]</color>";
                }
                else
                {
                    nextBlackout = GameLocalization.IsEnglish
                        ? "<b>[Q] BLACKOUT</b>  <color=#C084FC>[READY]</color>"
                        : "<b>[Q] CẮT ĐIỆN</b>  <color=#C084FC>[SẴN SÀNG]</color>";
                }
                SetTmpIfChanged(blackoutSkillText, ref cachedBlackoutSkillText, nextBlackout);
            }
        }

        private void UpdateCenterReticleAndEdgeVignette(bool inStrikeRange)
        {
            if (combatController == null) return;

            if (strikeReticleImage != null && strikeReticleRect != null)
            {
                if (combatController.IsStunned)
                {
                    strikeReticleImage.color = new Color(0f, 0.85f, 1f, 0.9f);
                    strikeReticleRect.sizeDelta = new Vector2(12f, 12f);
                    if (reticlePromptText != null)
                    {
                        if (!reticlePromptText.gameObject.activeSelf) reticlePromptText.gameObject.SetActive(true);
                        SetTmpIfChanged(reticlePromptText, ref cachedReticlePromptText,
                            GameLocalization.IsEnglish ? $"[EMP STUN {combatController.StunRemaining:0.0}s]" : $"[CHOÁNG EMP {combatController.StunRemaining:0.0}s]");
                        reticlePromptText.color = new Color(0f, 0.88f, 1f, 1f);
                    }
                }
                else if (inStrikeRange)
                {
                    var target = combatController.NearestSurvivorInRange;
                    bool isDowned = target != null && target.IsDowned;
                    float pulse = 13f + Mathf.Sin(Time.unscaledTime * 12f) * 2f;
                    strikeReticleRect.sizeDelta = new Vector2(pulse, pulse);
                    strikeReticleImage.color = isDowned
                        ? new Color(1f, 0.08f, 0.32f, 1f)
                        : new Color(1f, 0.18f, 0.22f, 1f);

                    if (reticlePromptText != null)
                    {
                        if (!reticlePromptText.gameObject.activeSelf) reticlePromptText.gameObject.SetActive(true);
                        SetTmpIfChanged(reticlePromptText, ref cachedReticlePromptText,
                            isDowned
                                ? (GameLocalization.IsEnglish ? "[M1] EXECUTE" : "[M1] KẾT LIỄU")
                                : (GameLocalization.IsEnglish ? "[M1] STRIKE RANGE" : "[M1] TRONG TẦM CÀO"));
                        reticlePromptText.color = new Color(1f, 0.28f, 0.34f, 1f);
                    }
                }
                else
                {
                    strikeReticleRect.sizeDelta = new Vector2(8f, 8f);
                    strikeReticleImage.color = new Color(1f, 1f, 1f, 0.42f);
                    if (reticlePromptText != null && reticlePromptText.gameObject.activeSelf)
                    {
                        reticlePromptText.gameObject.SetActive(false);
                    }
                }
            }

            Color edgeColor = new Color(0f, 0f, 0f, 0f);
            if (combatController.IsStunned)
            {
                float alpha = 0.28f + 0.14f * Mathf.Sin(Time.unscaledTime * 10f);
                edgeColor = new Color(0f, 0.85f, 1f, alpha);
            }
            else if (combatController.IsExposedToLight)
            {
                float alpha = 0.18f + 0.08f * Mathf.Sin(Time.unscaledTime * 5f);
                edgeColor = new Color(1f, 0.65f, 0.08f, alpha);
            }

            if (cachedEdgeColor != edgeColor)
            {
                cachedEdgeColor = edgeColor;
                if (statusEdgeTop != null) statusEdgeTop.color = edgeColor;
                if (statusEdgeBottom != null) statusEdgeBottom.color = edgeColor;
                if (statusEdgeLeft != null) statusEdgeLeft.color = edgeColor;
                if (statusEdgeRight != null) statusEdgeRight.color = edgeColor;
            }
        }

        // =====================================================================
        // FULLSCREEN PROCEDURAL UI LAYOUT
        // =====================================================================

        private void EnsureCanvasAndHierarchy()
        {
            if (transform.parent != null)
            {
                transform.SetParent(null, false);
            }

            // Ensure ScreenSpaceOverlay Canvas
            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 96; // Render just above Survivor HUD

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (GetComponent<GraphicRaycaster>() == null) gameObject.AddComponent<GraphicRaycaster>();

            // NOTE: Do not touch root RectTransform offsets/anchors. CanvasScaler manages it.

            // If overlayRoot already exists for the active language, preserve it
            if (overlayRoot != null &&
                overlayRoot.transform.childCount > 0 &&
                builtLanguage.HasValue &&
                builtLanguage.Value == GameLocalization.CurrentLanguage)
            {
                RectTransform rootRt = overlayRoot.GetComponent<RectTransform>();
                if (rootRt != null)
                {
                    rootRt.anchorMin = Vector2.zero;
                    rootRt.anchorMax = Vector2.one;
                    rootRt.offsetMin = Vector2.zero;
                    rootRt.offsetMax = Vector2.zero;
                    rootRt.pivot = new Vector2(0.5f, 0.5f);
                }

                // Bind references if not serialized
                if (shadeHealthFill == null)
                {
                    Transform t = overlayRoot.transform.Find("TopBar/Shade_Health_Bar_Container/HP_Track/HP_Fill");
                    if (t != null) shadeHealthFill = t.GetComponent<Image>();
                }
                if (shadeHpText == null)
                {
                    Transform t = overlayRoot.transform.Find("TopBar/Shade_Health_Bar_Container/HP_Text");
                    if (t != null) shadeHpText = t.GetComponent<TextMeshProUGUI>();
                }
                if (statusText == null)
                {
                    Transform t = overlayRoot.transform.Find("BottomBar/StatusText");
                    if (t != null) statusText = t.GetComponent<TextMeshProUGUI>();
                }
                if (slashSkillText == null)
                {
                    Transform t = overlayRoot.transform.Find("BottomBar/SlashSkillText");
                    if (t != null) slashSkillText = t.GetComponent<TextMeshProUGUI>();
                }
                if (dashSkillText == null)
                {
                    Transform t = overlayRoot.transform.Find("BottomBar/DashSkillText");
                    if (t != null) dashSkillText = t.GetComponent<TextMeshProUGUI>();
                }
                if (blackoutSkillText == null)
                {
                    Transform t = overlayRoot.transform.Find("BottomBar/BlackoutSkillText");
                    if (t != null) blackoutSkillText = t.GetComponent<TextMeshProUGUI>();
                }

                Canvas.ForceUpdateCanvases();
                VietnameseUiFontUtility.EnsureValidFonts(gameObject);
                return;
            }

            if (overlayRoot != null)
            {
                overlayRoot.SetActive(false);
                overlayRoot = null;
            }
            headerTitleText = null;
            statusText = null;
            shadeHealthFill = null;
            shadeHpText = null;
            slashSkillText = null;
            dashSkillText = null;
            blackoutSkillText = null;
            dashCooldownFill = null;
            faultMarkerContainer = null;
            faultWidgets.Clear();

            // Clear old or pre-baked children before building in current language
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                DestroyImmediate(transform.GetChild(i).gameObject);
            }

            BuildProceduralShadeHUD();
            builtLanguage = GameLocalization.CurrentLanguage;
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            Canvas.ForceUpdateCanvases();
        }

        private void BuildProceduralShadeHUD()
        {
            overlayRoot = new GameObject("ShadeOverlayRoot", typeof(RectTransform));
            overlayRoot.transform.SetParent(transform, false);
            RectTransform rootRt = overlayRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            Sprite white = GetSolidWhiteSprite();

            // 1. Top Header Bar
            GameObject topBar = new GameObject("TopBar", typeof(RectTransform), typeof(Image));
            topBar.transform.SetParent(overlayRoot.transform, false);
            RectTransform topRt = topBar.GetComponent<RectTransform>();
            topRt.anchorMin = new Vector2(0f, 1f);
            topRt.anchorMax = new Vector2(1f, 1f);
            topRt.pivot = new Vector2(0.5f, 1f);
            topRt.sizeDelta = new Vector2(0f, 58f);
            Image topBg = topBar.GetComponent<Image>();
            Color shadeBarBg = SciFiUiTheme.PanelBgDark;
            shadeBarBg.a = 0.88f;
            topBg.color = shadeBarBg;

            // Red accent border
            GameObject border = new GameObject("BorderLine", typeof(RectTransform), typeof(Image));
            border.transform.SetParent(topBar.transform, false);
            RectTransform bRt = border.GetComponent<RectTransform>();
            bRt.anchorMin = new Vector2(0f, 0f);
            bRt.anchorMax = new Vector2(1f, 0f);
            bRt.sizeDelta = new Vector2(0f, 1.5f);
            Image bImg = border.GetComponent<Image>();
            bImg.color = SciFiUiTheme.AccentCrimson;

            // Header Title
            GameObject titleGo = new GameObject("HeaderTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(topBar.transform, false);
            headerTitleText = titleGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset shadeMono = VietnameseUiFontUtility.GetMonoFont();
            if (shadeMono != null) headerTitleText.font = shadeMono;
            headerTitleText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#FF2233>THE SHADE</color></b>  <color=#888888>[KẺ SĂN MỒI]</color>",
                "<b><color=#FF2233>THE SHADE</color></b>  <color=#888888>[APEX PREDATOR]</color>");
            headerTitleText.fontSize = 15.5f;
            headerTitleText.alignment = TextAlignmentOptions.Left;
            RectTransform titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.5f);
            titleRt.anchorMax = new Vector2(0f, 0.5f);
            titleRt.pivot = new Vector2(0f, 0.5f);
            titleRt.anchoredPosition = new Vector2(30f, 0f);
            titleRt.sizeDelta = new Vector2(320f, 30f);

            // Center: The Shade Vitality Bar
            GameObject hpBarContainer = new GameObject("Shade_Health_Bar_Container", typeof(RectTransform));
            hpBarContainer.transform.SetParent(topBar.transform, false);
            RectTransform hpContainerRt = hpBarContainer.GetComponent<RectTransform>();
            hpContainerRt.anchorMin = new Vector2(0.5f, 0.5f);
            hpContainerRt.anchorMax = new Vector2(0.5f, 0.5f);
            hpContainerRt.pivot = new Vector2(0.5f, 0.5f);
            hpContainerRt.anchoredPosition = new Vector2(0f, 0f);
            hpContainerRt.sizeDelta = new Vector2(340f, 26f);

            // HP Bar Background Track
            GameObject hpTrackGo = new GameObject("HP_Track", typeof(RectTransform), typeof(Image));
            hpTrackGo.transform.SetParent(hpBarContainer.transform, false);
            RectTransform hpTrackRt = hpTrackGo.GetComponent<RectTransform>();
            hpTrackRt.anchorMin = Vector2.zero;
            hpTrackRt.anchorMax = Vector2.one;
            hpTrackRt.sizeDelta = Vector2.zero;
            Image hpTrackBg = hpTrackGo.GetComponent<Image>();
            hpTrackBg.color = new Color(0.12f, 0.04f, 0.06f, 0.95f);

            // Red border on HP track
            GameObject hpBorder = new GameObject("Border", typeof(RectTransform), typeof(Image));
            hpBorder.transform.SetParent(hpTrackGo.transform, false);
            RectTransform hpBorderRt = hpBorder.GetComponent<RectTransform>();
            hpBorderRt.anchorMin = new Vector2(0f, 0f);
            hpBorderRt.anchorMax = new Vector2(1f, 0f);
            hpBorderRt.sizeDelta = new Vector2(0f, 2f);
            Image hpBorderImg = hpBorder.GetComponent<Image>();
            hpBorderImg.color = new Color(1.0f, 0.15f, 0.20f, 0.85f);

            // Fill Bar
            GameObject hpFillGo = new GameObject("HP_Fill", typeof(RectTransform), typeof(Image));
            hpFillGo.transform.SetParent(hpTrackGo.transform, false);
            RectTransform hpFillRt = hpFillGo.GetComponent<RectTransform>();
            hpFillRt.anchorMin = Vector2.zero;
            hpFillRt.anchorMax = Vector2.one;
            hpFillRt.sizeDelta = new Vector2(-4f, -4f);
            shadeHealthFill = hpFillGo.GetComponent<Image>();
            shadeHealthFill.type = Image.Type.Filled;
            shadeHealthFill.fillMethod = Image.FillMethod.Horizontal;
            shadeHealthFill.fillOrigin = (int)Image.OriginHorizontal.Left;
            shadeHealthFill.fillAmount = 1f;
            shadeHealthFill.color = new Color(0.95f, 0.15f, 0.20f, 1f);

            // HP Text
            GameObject hpTextGo = new GameObject("HP_Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            hpTextGo.transform.SetParent(hpBarContainer.transform, false);
            shadeHpText = hpTextGo.GetComponent<TextMeshProUGUI>();
            if (shadeMono != null) shadeHpText.font = shadeMono;
            shadeHpText.text = "<b>100 / 100 HP</b>";
            shadeHpText.fontSize = 13f;
            shadeHpText.fontStyle = FontStyles.Bold;
            shadeHpText.alignment = TextAlignmentOptions.Center;
            shadeHpText.color = Color.white;
            RectTransform hpTextRt = hpTextGo.GetComponent<RectTransform>();
            hpTextRt.anchorMin = Vector2.zero;
            hpTextRt.anchorMax = Vector2.one;
            hpTextRt.sizeDelta = Vector2.zero;

            // Top Right: Clean role header (debug F7/F8 hint removed)

            // 2. Bottom Status & Skills Bar
            GameObject bottomBar = new GameObject("BottomBar", typeof(RectTransform), typeof(Image));
            bottomBar.transform.SetParent(overlayRoot.transform, false);
            RectTransform botRt = bottomBar.GetComponent<RectTransform>();
            botRt.anchorMin = new Vector2(0f, 0f);
            botRt.anchorMax = new Vector2(1f, 0f);
            botRt.pivot = new Vector2(0.5f, 0f);
            botRt.sizeDelta = new Vector2(0f, 54f);
            Image botBg = bottomBar.GetComponent<Image>();
            botBg.color = shadeBarBg;

            // Red accent top border
            GameObject botBorder = new GameObject("BorderLine", typeof(RectTransform), typeof(Image));
            botBorder.transform.SetParent(bottomBar.transform, false);
            RectTransform bbRt = botBorder.GetComponent<RectTransform>();
            bbRt.anchorMin = new Vector2(0f, 1f);
            bbRt.anchorMax = new Vector2(1f, 1f);
            bbRt.sizeDelta = new Vector2(0f, 1.5f);
            Image bbImg = botBorder.GetComponent<Image>();
            bbImg.color = SciFiUiTheme.AccentCrimson;

            // Left: Environmental Light & Stun Status
            GameObject statGo = new GameObject("StatusText", typeof(RectTransform), typeof(TextMeshProUGUI));
            statGo.transform.SetParent(bottomBar.transform, false);
            statusText = statGo.GetComponent<TextMeshProUGUI>();
            statusText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#FF2244>[BÓNG TỐI] SĂN MỒI • +15% TỐC ĐỘ</color></b>",
                "<b><color=#FF2244>[SHADOWS] APEX PREDATOR • +15% SPEED</color></b>");
            statusText.fontSize = 13;
            statusText.alignment = TextAlignmentOptions.MidlineLeft;
            RectTransform statRt = statGo.GetComponent<RectTransform>();
            statRt.anchorMin = new Vector2(0f, 0.5f);
            statRt.anchorMax = new Vector2(0f, 0.5f);
            statRt.pivot = new Vector2(0f, 0.5f);
            statRt.anchoredPosition = new Vector2(28f, 0f);
            statRt.sizeDelta = new Vector2(420f, 30f);

            // Right: Clean right-aligned HorizontalLayoutGroup for Combat Skills ([Q] Blackout, [M1] Slash, [M2] Dash)
            GameObject skillsGroupGo = new GameObject("SkillsGroup", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            skillsGroupGo.transform.SetParent(bottomBar.transform, false);
            RectTransform skillsRt = skillsGroupGo.GetComponent<RectTransform>();
            skillsRt.anchorMin = new Vector2(1f, 0.5f);
            skillsRt.anchorMax = new Vector2(1f, 0.5f);
            skillsRt.pivot = new Vector2(1f, 0.5f);
            skillsRt.anchoredPosition = new Vector2(-24f, 0f);
            skillsRt.sizeDelta = new Vector2(0f, 40f);

            HorizontalLayoutGroup skillsHlg = skillsGroupGo.GetComponent<HorizontalLayoutGroup>();
            skillsHlg.spacing = 16f;
            skillsHlg.childAlignment = TextAnchor.MiddleRight;
            skillsHlg.childControlWidth = true;
            skillsHlg.childControlHeight = false;
            skillsHlg.childForceExpandWidth = false;
            skillsHlg.childForceExpandHeight = false;

            ContentSizeFitter skillsFitter = skillsGroupGo.GetComponent<ContentSizeFitter>();
            skillsFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            skillsFitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            // Skill 0: [Q] Blackout Pulse
            GameObject blackoutGo = new GameObject("BlackoutSkillText", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            blackoutGo.transform.SetParent(skillsGroupGo.transform, false);
            blackoutSkillText = blackoutGo.GetComponent<TextMeshProUGUI>();
            blackoutSkillText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b>[Q] CẮT ĐIỆN</b> <color=#C084FC>[SẴN SÀNG]</color>",
                "<b>[Q] BLACKOUT</b> <color=#C084FC>[READY]</color>");
            blackoutSkillText.fontSize = 12.5f;
            blackoutSkillText.alignment = TextAlignmentOptions.MidlineRight;
            blackoutSkillText.textWrappingMode = TextWrappingModes.NoWrap;
            blackoutSkillText.color = Color.white;
            blackoutGo.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 30f);
            blackoutGo.GetComponent<LayoutElement>().preferredHeight = 30f;

            Sprite slashIconSprite = Resources.Load<Sprite>("Monster/Icon_Skill_ClawSlash");
            Sprite dashIconSprite = Resources.Load<Sprite>("Monster/Icon_Skill_ShadowDash");

            // Skill 1: Claw Slash
            GameObject slashPair = new GameObject("SlashPair", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            slashPair.transform.SetParent(skillsGroupGo.transform, false);
            HorizontalLayoutGroup slashPairHlg = slashPair.GetComponent<HorizontalLayoutGroup>();
            slashPairHlg.spacing = 6f;
            slashPairHlg.childAlignment = TextAnchor.MiddleRight;
            slashPairHlg.childControlWidth = true;
            slashPairHlg.childControlHeight = false;
            slashPairHlg.childForceExpandWidth = false;
            slashPair.GetComponent<LayoutElement>().preferredHeight = 36f;

            GameObject slashIconGo = new GameObject("SlashIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            slashIconGo.transform.SetParent(slashPair.transform, false);
            LayoutElement siLe = slashIconGo.GetComponent<LayoutElement>();
            siLe.minWidth = 32f; siLe.preferredWidth = 32f; siLe.minHeight = 32f; siLe.preferredHeight = 32f;
            slashIconGo.GetComponent<RectTransform>().sizeDelta = new Vector2(32f, 32f);
            Image siImg = slashIconGo.GetComponent<Image>();
            siImg.sprite = slashIconSprite;

            GameObject slashGo = new GameObject("SlashSkillText", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            slashGo.transform.SetParent(slashPair.transform, false);
            slashSkillText = slashGo.GetComponent<TextMeshProUGUI>();
            slashSkillText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b>[Chuột Trái / F] CÀO XÉ</b> <color=#FF2233>[50 ST]</color>",
                "<b>[LMB / F] CLAW SLASH</b> <color=#FF2233>[50 DMG]</color>");
            slashSkillText.fontSize = 12.5f;
            slashSkillText.alignment = TextAlignmentOptions.MidlineLeft;
            slashSkillText.textWrappingMode = TextWrappingModes.NoWrap;
            slashSkillText.color = Color.white;
            slashGo.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 30f);
            slashGo.GetComponent<LayoutElement>().preferredHeight = 30f;

            // Skill 2: Shadow Dash
            GameObject dashPair = new GameObject("DashPair", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            dashPair.transform.SetParent(skillsGroupGo.transform, false);
            HorizontalLayoutGroup dashPairHlg = dashPair.GetComponent<HorizontalLayoutGroup>();
            dashPairHlg.spacing = 6f;
            dashPairHlg.childAlignment = TextAnchor.MiddleRight;
            dashPairHlg.childControlWidth = true;
            dashPairHlg.childControlHeight = false;
            dashPairHlg.childForceExpandWidth = false;
            dashPair.GetComponent<LayoutElement>().preferredHeight = 36f;

            GameObject dashIconGo = new GameObject("DashIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            dashIconGo.transform.SetParent(dashPair.transform, false);
            LayoutElement diLe = dashIconGo.GetComponent<LayoutElement>();
            diLe.minWidth = 32f; diLe.preferredWidth = 32f; diLe.minHeight = 32f; diLe.preferredHeight = 32f;
            dashIconGo.GetComponent<RectTransform>().sizeDelta = new Vector2(32f, 32f);
            Image diImg = dashIconGo.GetComponent<Image>();
            diImg.sprite = dashIconSprite;

            // Cooldown overlay on Dash Icon
            GameObject cdFillGo = new GameObject("DashCooldownFill", typeof(RectTransform), typeof(Image));
            cdFillGo.transform.SetParent(dashIconGo.transform, false);
            RectTransform cdRt = cdFillGo.GetComponent<RectTransform>();
            cdRt.anchorMin = Vector2.zero;
            cdRt.anchorMax = Vector2.one;
            cdRt.offsetMin = Vector2.zero;
            cdRt.offsetMax = Vector2.zero;
            dashCooldownFill = cdFillGo.GetComponent<Image>();
            dashCooldownFill.sprite = white;
            dashCooldownFill.type = Image.Type.Filled;
            dashCooldownFill.fillMethod = Image.FillMethod.Radial360;
            dashCooldownFill.fillClockwise = false;
            dashCooldownFill.fillOrigin = 2; // Top
            dashCooldownFill.color = new Color(0f, 0f, 0f, 0.70f);

            GameObject dashGo = new GameObject("DashSkillText", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            dashGo.transform.SetParent(dashPair.transform, false);
            dashSkillText = dashGo.GetComponent<TextMeshProUGUI>();
            dashSkillText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b>[Chuột Phải / SPACE] LƯỚT BÓNG</b> <color=#00FFCC>[4.5m]</color>",
                "<b>[RMB / SPACE] SHADOW DASH</b> <color=#00FFCC>[4.5m]</color>");
            dashSkillText.fontSize = 12.5f;
            dashSkillText.alignment = TextAlignmentOptions.MidlineLeft;
            dashSkillText.textWrappingMode = TextWrappingModes.NoWrap;
            dashSkillText.color = Color.white;
            dashGo.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 30f);
            dashGo.GetComponent<LayoutElement>().preferredHeight = 30f;

            // 3. Center Strike Reticle
            GameObject reticleGo = new GameObject("StrikeReticle", typeof(RectTransform), typeof(Image));
            reticleGo.transform.SetParent(overlayRoot.transform, false);
            strikeReticleRect = reticleGo.GetComponent<RectTransform>();
            strikeReticleRect.anchorMin = new Vector2(0.5f, 0.5f);
            strikeReticleRect.anchorMax = new Vector2(0.5f, 0.5f);
            strikeReticleRect.pivot = new Vector2(0.5f, 0.5f);
            strikeReticleRect.anchoredPosition = Vector2.zero;
            strikeReticleRect.sizeDelta = new Vector2(8f, 8f);
            strikeReticleImage = reticleGo.GetComponent<Image>();
            strikeReticleImage.sprite = white;
            strikeReticleImage.color = new Color(1f, 1f, 1f, 0.42f);
            strikeReticleImage.raycastTarget = false;

            GameObject reticlePromptGo = new GameObject("StrikeReticlePrompt", typeof(RectTransform), typeof(TextMeshProUGUI));
            reticlePromptGo.transform.SetParent(overlayRoot.transform, false);
            RectTransform rpRt = reticlePromptGo.GetComponent<RectTransform>();
            rpRt.anchorMin = new Vector2(0.5f, 0.5f);
            rpRt.anchorMax = new Vector2(0.5f, 0.5f);
            rpRt.pivot = new Vector2(0.5f, 1f);
            rpRt.anchoredPosition = new Vector2(0f, -14f);
            rpRt.sizeDelta = new Vector2(260f, 24f);
            reticlePromptText = reticlePromptGo.GetComponent<TextMeshProUGUI>();
            reticlePromptText.fontSize = 13f;
            reticlePromptText.fontStyle = FontStyles.Bold;
            reticlePromptText.alignment = TextAlignmentOptions.Center;
            reticlePromptText.raycastTarget = false;
            reticlePromptGo.SetActive(false);

            // 4. Environmental Status Edge Vignette (EMP Stun / Light Exposure)
            statusEdgeTop = CreateStatusEdge("StatusEdgeTop", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 8f));
            statusEdgeBottom = CreateStatusEdge("StatusEdgeBottom", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 8f));
            statusEdgeLeft = CreateStatusEdge("StatusEdgeLeft", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(8f, 0f));
            statusEdgeRight = CreateStatusEdge("StatusEdgeRight", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(8f, 0f));

            VietnameseUiFontUtility.EnsureValidFonts(gameObject);

            // Default to inactive so it never obstructs scene view in editor or survivor gameplay
            if (overlayRoot != null)
            {
                overlayRoot.SetActive(false);
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (!Application.isPlaying && overlayRoot != null && overlayRoot.activeSelf)
            {
                overlayRoot.SetActive(false);
            }
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticCache()
        {
            cachedSolidWhite = null;
        }

        private Image CreateStatusEdge(string edgeName, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 sizeDelta)
        {
            GameObject go = new GameObject(edgeName, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(overlayRoot.transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = sizeDelta;
            Image img = go.GetComponent<Image>();
            img.sprite = GetSolidWhiteSprite();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = false;
            return img;
        }

        private static Sprite GetSolidWhiteSprite()
        {
            if (cachedSolidWhite == null || cachedSolidWhite.texture == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.filterMode = FilterMode.Point;
                tex.hideFlags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;
                tex.SetPixel(0, 0, Color.white);
                tex.SetPixel(0, 1, Color.white);
                tex.SetPixel(1, 0, Color.white);
                tex.SetPixel(1, 1, Color.white);
                tex.Apply();
                cachedSolidWhite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 100f);
                cachedSolidWhite.hideFlags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;
            }
            return cachedSolidWhite;
        }

        /// <summary>
        /// Ensures a persistent singleton ShadeHUDOverlay exists in the scene.
        /// </summary>
        public static ShadeHUDOverlay GetOrCreate()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return null;
            }
            if (Instance != null) return Instance;

            ShadeHUDOverlay existing = FindAnyObjectByType<ShadeHUDOverlay>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.gameObject.SetActive(true);
                existing.EnsureCanvasAndHierarchy();
                return existing;
            }

            GameObject go = new GameObject("ShadeHUDOverlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            go.transform.SetParent(null, false);

            Canvas canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 96;

            CanvasScaler scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            ShadeHUDOverlay overlay = go.AddComponent<ShadeHUDOverlay>();
            overlay.EnsureCanvasAndHierarchy();
            return overlay;
        }

        private void HandleFaultNoiseEmitted(Vector2 worldPos, float hearingRadius, string stationLabel)
        {
            PlayerController currentLocal = PlayerController.Local;
            if (localPlayer == null || !localPlayer.gameObject.activeInHierarchy || (currentLocal != null && localPlayer != currentLocal))
            {
                localPlayer = currentLocal;
            }
            if (localPlayer == null || !localPlayer.IsMonster) return;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            const float alertDuration = 5.0f;
            float now = Time.unscaledTime;

            for (int i = activeFaultAlerts.Count - 1; i >= 0; i--)
            {
                if ((activeFaultAlerts[i].WorldPosition - worldPos).sqrMagnitude <= 4f)
                {
                    activeFaultAlerts.RemoveAt(i);
                }
            }

            if (activeFaultAlerts.Count >= 4)
            {
                activeFaultAlerts.RemoveAt(0);
            }

            activeFaultAlerts.Add(new FaultAlertEntry
            {
                WorldPosition = worldPos,
                Label = stationLabel,
                ExpireTime = now + alertDuration,
                Duration = alertDuration
            });

            PlayShadeFaultSonarCue(worldPos);
        }

        private void PlayShadeFaultSonarCue(Vector2 worldPos)
        {
            if (Application.isBatchMode) return;

            if (faultAlertAudioSource == null)
            {
                faultAlertAudioSource = gameObject.GetComponent<AudioSource>();
                if (faultAlertAudioSource == null)
                {
                    faultAlertAudioSource = gameObject.AddComponent<AudioSource>();
                }
                faultAlertAudioSource.playOnAwake = false;
                faultAlertAudioSource.spatialBlend = 0f;
            }

            if (faultAlertClip == null)
            {
                const int sampleRate = 22050;
                const float duration = 0.34f;
                int samples = (int)(sampleRate * duration);
                float[] data = new float[samples];
                for (int i = 0; i < samples; i++)
                {
                    float t = (float)i / sampleRate;
                    float env = Mathf.Sin((t / duration) * Mathf.PI);
                    float tone = Mathf.Sin(2f * Mathf.PI * 390f * t) * 0.55f
                               + Mathf.Sin(2f * Mathf.PI * 585f * t) * 0.35f;
                    data[i] = tone * env * 0.6f;
                }
                faultAlertClip = AudioClip.Create("ShadeFaultSonarCue", samples, 1, sampleRate, false);
                faultAlertClip.SetData(data, 0);
            }

            float dist = localPlayer != null ? Vector2.Distance(localPlayer.transform.position, worldPos) : 0f;
            float vol = Mathf.Lerp(0.75f, 0.28f, Mathf.Clamp01(dist / 60f));
            faultAlertAudioSource.PlayOneShot(faultAlertClip, vol);
        }

        private void EnsureFaultMarkerContainer()
        {
            if (faultMarkerContainer != null || overlayRoot == null) return;
            Transform existing = overlayRoot.transform.Find("FaultAlertMarkers");
            if (existing != null)
            {
                faultMarkerContainer = existing;
                return;
            }

            GameObject go = new GameObject("FaultAlertMarkers", typeof(RectTransform));
            go.transform.SetParent(overlayRoot.transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            faultMarkerContainer = go.transform;
        }

        private FaultAlertWidget GetOrCreateMarkerWidget(List<FaultAlertWidget> pool, int index, string namePrefix)
        {
            EnsureFaultMarkerContainer();
            while (pool.Count <= index)
            {
                GameObject root = new GameObject($"{namePrefix}_{pool.Count}", typeof(RectTransform));
                root.transform.SetParent(faultMarkerContainer, false);
                RectTransform rt = root.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(180f, 54f);

                GameObject bgGo = new GameObject("BadgeBg", typeof(RectTransform), typeof(Image));
                bgGo.transform.SetParent(root.transform, false);
                RectTransform bgRt = bgGo.GetComponent<RectTransform>();
                bgRt.anchorMin = new Vector2(0.5f, 0.5f);
                bgRt.anchorMax = new Vector2(0.5f, 0.5f);
                bgRt.sizeDelta = new Vector2(170f, 38f);
                bgRt.anchoredPosition = new Vector2(0f, -14f);
                Image bgImg = bgGo.GetComponent<Image>();
                bgImg.sprite = GetSolidWhiteSprite();
                bgImg.color = new Color(0.14f, 0.03f, 0.04f, 0.88f);
                bgImg.raycastTarget = false;

                GameObject diaGo = new GameObject("Diamond", typeof(RectTransform), typeof(Image));
                diaGo.transform.SetParent(root.transform, false);
                RectTransform diaRt = diaGo.GetComponent<RectTransform>();
                diaRt.anchorMin = new Vector2(0.5f, 0.5f);
                diaRt.anchorMax = new Vector2(0.5f, 0.5f);
                diaRt.sizeDelta = new Vector2(14f, 14f);
                diaRt.anchoredPosition = new Vector2(0f, 14f);
                diaRt.localEulerAngles = new Vector3(0f, 0f, 45f);
                Image diaImg = diaGo.GetComponent<Image>();
                diaImg.sprite = GetSolidWhiteSprite();
                diaImg.color = new Color(1f, 0.22f, 0.22f, 1f);
                diaImg.raycastTarget = false;

                GameObject txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                txtGo.transform.SetParent(bgGo.transform, false);
                RectTransform txtRt = txtGo.GetComponent<RectTransform>();
                txtRt.anchorMin = Vector2.zero;
                txtRt.anchorMax = Vector2.one;
                txtRt.offsetMin = new Vector2(6f, 2f);
                txtRt.offsetMax = new Vector2(-6f, -2f);
                TextMeshProUGUI lbl = txtGo.GetComponent<TextMeshProUGUI>();
                TMP_FontAsset alertMono = VietnameseUiFontUtility.GetMonoFont();
                if (alertMono != null) lbl.font = alertMono;
                lbl.fontSize = 12.5f;
                lbl.fontStyle = FontStyles.Bold;
                lbl.alignment = TextAlignmentOptions.Center;
                lbl.color = new Color(1f, 0.35f, 0.35f, 1f);
                lbl.raycastTarget = false;
                VietnameseUiFontUtility.EnsureValidFonts(txtGo);

                root.SetActive(false);
                pool.Add(new FaultAlertWidget
                {
                    Root = root,
                    Rect = rt,
                    BadgeBg = bgImg,
                    DiamondCore = diaImg,
                    LabelText = lbl
                });
            }

            return pool[index];
        }

        private static void HideWidgetsFrom(List<FaultAlertWidget> pool, int startIndex)
        {
            for (int i = startIndex; i < pool.Count; i++)
            {
                if (pool[i].Root != null && pool[i].Root.activeSelf)
                {
                    pool[i].Root.SetActive(false);
                }
            }
        }

        private static void PositionMarkerWidget(RectTransform rect, Camera cam, Vector2 worldPosition)
        {
            Vector3 vp = cam.WorldToViewportPoint(new Vector3(worldPosition.x, worldPosition.y, 0f));
            bool inFront = vp.z > 0f;
            bool onScreen = inFront && vp.x >= 0.05f && vp.x <= 0.95f && vp.y >= 0.08f && vp.y <= 0.92f;

            if (onScreen)
            {
                rect.anchorMin = new Vector2(vp.x, vp.y);
                rect.anchorMax = new Vector2(vp.x, vp.y);
                rect.anchoredPosition = new Vector2(0f, 22f);
                return;
            }

            if (!inFront)
            {
                vp.x = 1f - vp.x;
                vp.y = 1f - vp.y;
            }

            Vector2 dir = new Vector2(vp.x - 0.5f, vp.y - 0.5f);
            if (dir.sqrMagnitude < 0.0001f) dir = Vector2.up;

            float scaleX = Mathf.Abs(dir.x) > 0.0001f ? 0.44f / Mathf.Abs(dir.x) : 99f;
            float scaleY = Mathf.Abs(dir.y) > 0.0001f ? 0.36f / Mathf.Abs(dir.y) : 99f;
            float scale = Mathf.Min(scaleX, scaleY);

            Vector2 clamped = new Vector2(
                Mathf.Clamp(0.5f + dir.x * scale, 0.06f, 0.94f),
                Mathf.Clamp(0.5f + dir.y * scale, 0.12f, 0.86f));

            rect.anchorMin = clamped;
            rect.anchorMax = clamped;
            rect.anchoredPosition = Vector2.zero;
        }

        private void RefreshFaultAlertMarkers(bool canDisplay)
        {
            float now = Time.unscaledTime;
            for (int i = activeFaultAlerts.Count - 1; i >= 0; i--)
            {
                if (now >= activeFaultAlerts[i].ExpireTime)
                {
                    activeFaultAlerts.RemoveAt(i);
                }
            }

            Camera cam = Camera.main;
            if (!canDisplay || cam == null || localPlayer == null || activeFaultAlerts.Count == 0)
            {
                HideWidgetsFrom(faultWidgets, 0);
                return;
            }

            Vector2 shadePos = localPlayer.transform.position;
            for (int i = 0; i < activeFaultAlerts.Count; i++)
            {
                FaultAlertEntry alert = activeFaultAlerts[i];
                FaultAlertWidget widget = GetOrCreateMarkerWidget(faultWidgets, i, "FaultAlert");
                if (widget == null || widget.Root == null) continue;
                widget.Root.SetActive(true);

                PositionMarkerWidget(widget.Rect, cam, alert.WorldPosition);

                float pulse = 0.72f + 0.28f * Mathf.Sin(now * 10f);
                float remain = Mathf.Clamp01((alert.ExpireTime - now) / Mathf.Max(0.1f, alert.Duration));
                float alpha = remain < 0.25f ? (remain / 0.25f) : 1f;

                widget.DiamondCore.color = new Color(1f, 0.22f, 0.22f, alpha * pulse);
                widget.BadgeBg.color = new Color(0.14f, 0.03f, 0.04f, 0.88f * alpha);

                float distMeters = Vector2.Distance(shadePos, alert.WorldPosition);
                string stationSuffix = string.IsNullOrEmpty(alert.Label)
                    ? string.Empty
                    : $" [{TheLastSignal.Core.GameLocalization.LocalizeStationName(alert.Label)}]";
                string title = GameLocalization.Text("[!] TIẾNG ĐỘNG", "[!] NOISE FAULT");
                widget.LabelText.text = $"{title}{stationSuffix}\n{distMeters:0}m";
                widget.LabelText.color = new Color(1f, 0.42f, 0.42f, alpha);
            }

            HideWidgetsFrom(faultWidgets, activeFaultAlerts.Count);
        }

        private void RefreshBreakingPanicMarkers(bool canDisplay)
        {
            Camera cam = Camera.main;
            if (!canDisplay || cam == null || localPlayer == null)
            {
                HideWidgetsFrom(panicWidgets, 0);
                return;
            }

            var sanityCfg = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            float breakingThreshold = sanityCfg != null ? sanityCfg.BreakingThreshold : 15f;
            float senseRadius = sanityCfg != null ? sanityCfg.ShadePanicSenseRadius : 12.0f;
            if (senseRadius <= 0.1f)
            {
                HideWidgetsFrom(panicWidgets, 0);
                return;
            }

            float senseRadiusSqr = senseRadius * senseRadius;
            Vector2 shadePos = localPlayer.transform.position;
            float now = Time.unscaledTime;
            float pulse = 0.62f + 0.38f * Mathf.Abs(Mathf.Sin(now * 6.5f));
            var states = PlayerSanityState.ActiveStates;

            int visibleCount = 0;
            for (int i = 0; i < states.Count; i++)
            {
                PlayerSanityState st = states[i];
                if (st == null || !st.isActiveAndEnabled || st.Sanity > breakingThreshold) continue;
                if (st.TryGetComponent(out PlayerController pc) && pc.IsMonster) continue;
                if (st.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) continue;

                Vector2 targetPos = st.transform.position;
                float distSqr = (targetPos - shadePos).sqrMagnitude;
                if (distSqr > senseRadiusSqr) continue;

                FaultAlertWidget widget = GetOrCreateMarkerWidget(panicWidgets, visibleCount, "PanicSense");
                visibleCount++;
                if (widget == null || widget.Root == null) continue;
                widget.Root.SetActive(true);

                PositionMarkerWidget(widget.Rect, cam, targetPos);
                widget.DiamondCore.color = new Color(0.95f, 0.12f, 0.36f, pulse);
                widget.BadgeBg.color = new Color(0.18f, 0.02f, 0.08f, 0.82f);

                float distMeters = Mathf.Sqrt(distSqr);
                string title = GameLocalization.Text("[♥] SUY SỤP", "[♥] BREAKING");
                widget.LabelText.text = $"{title}\n{distMeters:0}m";
                widget.LabelText.color = new Color(1f, 0.48f, 0.64f, 0.95f);
            }

            HideWidgetsFrom(panicWidgets, visibleCount);
        }
    }
}
