using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Non-blocking, learning-by-doing action checklist bar docked at Bottom-Center during gameplay.
    /// Replaces intrusive full-screen onboarding popups in online multiplayer so players learn
    /// core controls organically without locking movement or obstructing threats.
    /// </summary>
    public class ContextualOnboardingHUD : MonoBehaviour
    {
        private const string PrefCompletedKey = "TheLastSignal.OnboardingChecklist.Completed";
        private const int SurvivorStepCount = 4;
        private const int MonsterStepCount = 3;
        private const float StepDoneFlashDuration = 0.95f;

        private static ContextualOnboardingHUD _instance;
        public static ContextualOnboardingHUD Instance => _instance;
        public static bool IsCompleted => PlayerPrefs.GetInt(PrefCompletedKey, 0) == 1;

        private Canvas hudCanvas;
        private GameObject barRoot;
        private Image leftAccentStripe;
        private Image badgeBg;
        private TextMeshProUGUI badgeText;
        private TextMeshProUGUI promptText;
        private readonly Image[] stepDots = new Image[SurvivorStepCount];
        private Button dismissBtn;

        private bool isCompleted;
        private bool isDismissed;
        private bool trackingMonster;
        private bool hasSpawnRef;
        private Vector2 spawnRefPos;
        private int currentStepIndex;
        private float stepFlashTimer;
        private float eHoldTimer;
        private bool ePressedRecently;
        private float ePressedCooldown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            GetOrCreate();
        }

        public static ContextualOnboardingHUD GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return null;
            }
            if (_instance != null) return _instance;

            ContextualOnboardingHUD existing = FindAnyObjectByType<ContextualOnboardingHUD>(FindObjectsInactive.Include);
            if (existing != null)
            {
                _instance = existing;
                return existing;
            }

            GameObject go = new GameObject("ContextualOnboardingHUD");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<ContextualOnboardingHUD>();
            return _instance;
        }

        public static void ResetProgress()
        {
            PlayerPrefs.SetInt(PrefCompletedKey, 0);
            PlayerPrefs.Save();
            if (_instance != null)
            {
                _instance.isCompleted = false;
                _instance.isDismissed = false;
                _instance.currentStepIndex = 0;
                _instance.stepFlashTimer = 0f;
                _instance.hasSpawnRef = false;
                _instance.eHoldTimer = 0f;
                _instance.RefreshVisuals();
            }
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Destroy(gameObject);
                return;
            }
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            DontDestroyOnLoad(gameObject);
            isCompleted = IsCompleted;
            EnsureUiBuilt();
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDestroy()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            RefreshVisuals();
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            bool isPlaying = GameManager.Instance != null && GameManager.Instance.IsPlaying;
            PlayerController local = PlayerController.Local;

            if (!isPlaying || local == null)
            {
                hasSpawnRef = false;
                eHoldTimer = 0f;
                ePressedRecently = false;
                SetBarVisible(false);
                return;
            }

            // Detect role switch cleanly
            if (trackingMonster != local.IsMonster)
            {
                trackingMonster = local.IsMonster;
                currentStepIndex = 0;
                stepFlashTimer = 0f;
                hasSpawnRef = false;
                eHoldTimer = 0f;
                RefreshVisuals();
            }

            if (!hasSpawnRef)
            {
                hasSpawnRef = true;
                spawnRefPos = local.transform.position;
            }

            // Keep tracking [E] -> modal transition even while modal opens so Step 3 finishes cleanly!
            if (ePressedCooldown > 0f)
            {
                ePressedCooldown -= Time.unscaledDeltaTime;
                if (ePressedCooldown <= 0f) ePressedRecently = false;
            }

            if (!isCompleted && !isDismissed && !trackingMonster && currentStepIndex == 3 && stepFlashTimer <= 0f)
            {
                if (ePressedRecently && HUDManager.IsAnyGameplayModalOpen)
                {
                    TriggerStepComplete();
                }
            }

            bool shouldShow =
                !isCompleted &&
                !isDismissed &&
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !HUDManager.IsAnyGameplayModalOpen &&
                !HUDManager.IsEndMatchVisible &&
                !DroneController.IsLocalOperatorFlying;

            SetBarVisible(shouldShow);
            if (!shouldShow) return;

            if (stepFlashTimer > 0f)
            {
                stepFlashTimer -= Time.unscaledDeltaTime;
                if (stepFlashTimer <= 0f)
                {
                    int totalSteps = trackingMonster ? MonsterStepCount : SurvivorStepCount;
                    currentStepIndex++;
                    if (currentStepIndex >= totalSteps)
                    {
                        MarkCompletedAndHide();
                        return;
                    }
                    RefreshVisuals();
                }
                return;
            }

            if (SurvivorChatUI.IsTyping || BugReportUI.IsAnyOpen) return;

            EvaluateCurrentStep(local);
        }

        private void EvaluateCurrentStep(PlayerController local)
        {
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (trackingMonster)
            {
                switch (currentStepIndex)
                {
                    case 0: // Dash (RMB / Space)
                        if ((mouse != null && mouse.rightButton.wasPressedThisFrame) ||
                            (kb != null && kb.spaceKey.wasPressedThisFrame))
                        {
                            TriggerStepComplete();
                        }
                        break;

                    case 1: // Slash (LMB / F)
                        if ((mouse != null && mouse.leftButton.wasPressedThisFrame) ||
                            (kb != null && kb.fKey.wasPressedThisFrame))
                        {
                            TriggerStepComplete();
                        }
                        break;

                    case 2: // Sabotage / Pry (Hold E >= 0.4s)
                        if (kb != null && kb.eKey.isPressed)
                        {
                            eHoldTimer += Time.unscaledDeltaTime;
                            if (eHoldTimer >= 0.4f)
                            {
                                eHoldTimer = 0f;
                                TriggerStepComplete();
                            }
                        }
                        else
                        {
                            eHoldTimer = 0f;
                        }
                        break;
                }
            }
            else
            {
                switch (currentStepIndex)
                {
                    case 0: // Move >= 1.5u OR press Shift while moving
                        float dist = Vector2.Distance(local.transform.position, spawnRefPos);
                        bool shifting = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
                        if (dist >= 1.5f || (shifting && dist >= 0.35f))
                        {
                            TriggerStepComplete();
                        }
                        break;

                    case 1: // Toggle flashlight [F]
                        if (kb != null && kb.fKey.wasPressedThisFrame)
                        {
                            TriggerStepComplete();
                        }
                        break;

                    case 2: // Toggle tactical map [M]
                        if (kb != null && kb.mKey.wasPressedThisFrame)
                        {
                            TriggerStepComplete();
                        }
                        break;

                    case 3: // Interact with a station [E]
                        if (kb != null && kb.eKey.wasPressedThisFrame)
                        {
                            ePressedRecently = true;
                            ePressedCooldown = 0.6f;
                        }
                        break;
                }
            }
        }

        private void TriggerStepComplete()
        {
            stepFlashTimer = StepDoneFlashDuration;
            GameAudioDirector.PlayTerminalSwitch();
            RefreshVisuals();
        }

        private void MarkCompletedAndHide()
        {
            isCompleted = true;
            PlayerPrefs.SetInt(PrefCompletedKey, 1);
            PlayerPrefs.Save();
            SetBarVisible(false);
        }

        private void DismissChecklist()
        {
            isDismissed = true;
            MarkCompletedAndHide();
            GameAudioDirector.PlayTerminalClose();
        }

        private void SetBarVisible(bool visible)
        {
            if (barRoot != null && barRoot.activeSelf != visible)
            {
                barRoot.SetActive(visible);
                if (visible)
                {
                    VietnameseUiFontUtility.EnsureValidFonts(barRoot);
                    RefreshVisuals();
                }
            }
        }

        private void RefreshVisuals()
        {
            if (barRoot == null) return;

            int totalSteps = trackingMonster ? MonsterStepCount : SurvivorStepCount;
            int displayIdx = Mathf.Clamp(currentStepIndex, 0, totalSteps - 1);
            bool flashingDone = stepFlashTimer > 0f;

            Color accent = flashingDone ? SciFiUiTheme.HealthyBarColor : (trackingMonster ? SciFiUiTheme.AccentCrimson : SciFiUiTheme.AccentCyan);
            if (leftAccentStripe != null) leftAccentStripe.color = accent;
            if (badgeBg != null) badgeBg.color = new Color(accent.r * 0.25f, accent.g * 0.25f, accent.b * 0.25f, 0.92f);
            if (badgeText != null)
            {
                badgeText.text = flashingDone ? "✓" : $"{displayIdx + 1}/{totalSteps}";
                badgeText.color = accent;
            }

            if (promptText != null)
            {
                if (flashingDone)
                {
                    promptText.text = GameLocalization.Text(
                        "<color=#22C55E><b>✓ HOÀN THÀNH!</b></color>",
                        "<color=#22C55E><b>✓ STEP COMPLETE!</b></color>");
                }
                else
                {
                    promptText.text = GetStepPrompt(trackingMonster, displayIdx);
                }
            }

            for (int i = 0; i < stepDots.Length; i++)
            {
                if (stepDots[i] == null) continue;
                bool activeDot = i < totalSteps;
                stepDots[i].gameObject.SetActive(activeDot);
                if (!activeDot) continue;

                if (i < displayIdx || (i == displayIdx && flashingDone))
                {
                    stepDots[i].color = SciFiUiTheme.HealthyBarColor;
                }
                else if (i == displayIdx)
                {
                    stepDots[i].color = accent;
                }
                else
                {
                    stepDots[i].color = new Color(0.24f, 0.30f, 0.40f, 0.85f);
                }
            }
        }

        private static string GetStepPrompt(bool isMonster, int stepIdx)
        {
            if (isMonster)
            {
                return stepIdx switch
                {
                    0 => GameLocalization.Text(
                        "Bấm <color=#F87171><b>[Chuột Phải / SPACE]</b></color> lướt tốc độ cao (Shadow Dash)",
                        "Press <color=#F87171><b>[RMB / SPACE]</b></color> for Shadow Dash"),
                    1 => GameLocalization.Text(
                        "Bấm <color=#F87171><b>[Chuột Trái / F]</b></color> chém Survivor (5 nhát hạ gục)",
                        "Press <color=#F87171><b>[LMB / F]</b></color> to Slash Survivors (5 hits to down)"),
                    _ => GameLocalization.Text(
                        "Giữ <color=#F87171><b>[E]</b></color> ở cửa Node B đóng hoặc trạm đã sửa để phá hoại",
                        "Hold <color=#F87171><b>[E]</b></color> at closed Node B doors or repaired stations to sabotage")
                };
            }

            return stepIdx switch
            {
                0 => GameLocalization.Text(
                    "Bấm <color=#38BDF8><b>[W A S D]</b></color> di chuyển & giữ <color=#F59E0B><b>[SHIFT]</b></color> chạy nhanh",
                    "Move with <color=#38BDF8><b>[W A S D]</b></color> & hold <color=#F59E0B><b>[SHIFT]</b></color> to sprint"),
                1 => GameLocalization.Text(
                    "Bấm <color=#38BDF8><b>[F]</b></color> bật/tắt đèn pin (giảm tụt Lý Trí & làm lộ The Shade)",
                    "Press <color=#38BDF8><b>[F]</b></color> to toggle Flashlight (slows Sanity drain & exposes The Shade)"),
                2 => GameLocalization.Text(
                    "Bấm <color=#38BDF8><b>[M]</b></color> xem Bản đồ chiến thuật để định vị trạm hỏng",
                    "Press <color=#38BDF8><b>[M]</b></color> to toggle Tactical Map & locate broken stations"),
                _ => GameLocalization.Text(
                    "Lại gần trạm phát sáng vàng & bấm <color=#22C55E><b>[E]</b></color> sửa chữa",
                    "Approach a glowing station & press <color=#22C55E><b>[E]</b></color> to repair")
            };
        }

        private void EnsureUiBuilt()
        {
            if (hudCanvas != null) return;

            GameObject canvasGo = new GameObject("ContextualOnboardingCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            hudCanvas = canvasGo.GetComponent<Canvas>();
            hudCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            hudCanvas.sortingOrder = 105;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            // Sleek chamfered bar anchored Bottom-Center (width 620, height 54, y=22)
            barRoot = new GameObject("OnboardingChecklistBar", typeof(RectTransform), typeof(Image), typeof(Outline));
            barRoot.transform.SetParent(canvasGo.transform, false);
            RectTransform rt = barRoot.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 22f);
            rt.sizeDelta = new Vector2(620f, 54f);

            Image bg = barRoot.GetComponent<Image>();
            bg.sprite = SciFiUiTheme.GetChamferedPanelSprite();
            bg.type = Image.Type.Sliced;
            bg.color = SciFiUiTheme.PanelBgDark;

            Outline ol = barRoot.GetComponent<Outline>();
            ol.effectColor = SciFiUiTheme.BorderCyan;
            ol.effectDistance = new Vector2(1.2f, -1.2f);

            // Left 4px accent stripe
            GameObject stripeGo = new GameObject("AccentStripe", typeof(RectTransform), typeof(Image));
            stripeGo.transform.SetParent(barRoot.transform, false);
            RectTransform sRt = stripeGo.GetComponent<RectTransform>();
            sRt.anchorMin = new Vector2(0f, 0f);
            sRt.anchorMax = new Vector2(0f, 1f);
            sRt.pivot = new Vector2(0f, 0.5f);
            sRt.anchoredPosition = Vector2.zero;
            sRt.sizeDelta = new Vector2(4f, 0f);
            leftAccentStripe = stripeGo.GetComponent<Image>();
            leftAccentStripe.color = SciFiUiTheme.AccentCyan;

            // Horizontal layout inside bar
            GameObject row = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(barRoot.transform, false);
            RectTransform rowRt = row.GetComponent<RectTransform>();
            rowRt.anchorMin = Vector2.zero;
            rowRt.anchorMax = Vector2.one;
            rowRt.offsetMin = new Vector2(14f, 6f);
            rowRt.offsetMax = new Vector2(-10f, -6f);

            HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 10f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            // Step pill badge (1/4 .. 4/4)
            GameObject badgeGo = new GameObject("StepBadge", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            badgeGo.transform.SetParent(row.transform, false);
            LayoutElement bLe = badgeGo.GetComponent<LayoutElement>();
            bLe.preferredWidth = 44f;
            bLe.preferredHeight = 28f;
            badgeBg = badgeGo.GetComponent<Image>();
            badgeBg.sprite = SciFiUiTheme.GetBeveledPillSprite();
            badgeBg.type = Image.Type.Sliced;

            GameObject bTxtGo = new GameObject("BadgeText", typeof(RectTransform), typeof(TextMeshProUGUI));
            bTxtGo.transform.SetParent(badgeGo.transform, false);
            RectTransform btRt = bTxtGo.GetComponent<RectTransform>();
            btRt.anchorMin = Vector2.zero;
            btRt.anchorMax = Vector2.one;
            btRt.offsetMin = Vector2.zero;
            btRt.offsetMax = Vector2.zero;
            badgeText = bTxtGo.GetComponent<TextMeshProUGUI>();
            badgeText.fontSize = 12.5f;
            badgeText.fontStyle = FontStyles.Bold;
            badgeText.alignment = TextAlignmentOptions.Center;
            badgeText.raycastTarget = false;

            // Main prompt text
            GameObject pGo = new GameObject("PromptText", typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
            pGo.transform.SetParent(row.transform, false);
            LayoutElement pLe = pGo.GetComponent<LayoutElement>();
            pLe.flexibleWidth = 1f;
            pLe.preferredHeight = 36f;
            promptText = pGo.GetComponent<TextMeshProUGUI>();
            promptText.fontSize = 14f;
            promptText.color = SciFiUiTheme.TextPrimary;
            promptText.alignment = TextAlignmentOptions.MidlineLeft;
            promptText.enableAutoSizing = true;
            promptText.fontSizeMin = 11f;
            promptText.fontSizeMax = 14.5f;
            promptText.textWrappingMode = TextWrappingModes.Normal;
            promptText.richText = true;
            promptText.raycastTarget = false;

            // Progress dots container
            GameObject dotsGo = new GameObject("Dots", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            dotsGo.transform.SetParent(row.transform, false);
            LayoutElement dLe = dotsGo.GetComponent<LayoutElement>();
            dLe.preferredWidth = 48f;
            dLe.preferredHeight = 12f;
            HorizontalLayoutGroup dHlg = dotsGo.GetComponent<HorizontalLayoutGroup>();
            dHlg.spacing = 4f;
            dHlg.childAlignment = TextAnchor.MiddleCenter;
            dHlg.childControlWidth = true;
            dHlg.childControlHeight = true;
            dHlg.childForceExpandWidth = false;

            for (int i = 0; i < SurvivorStepCount; i++)
            {
                GameObject dot = new GameObject($"Dot_{i}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                dot.transform.SetParent(dotsGo.transform, false);
                LayoutElement dotLe = dot.GetComponent<LayoutElement>();
                dotLe.preferredWidth = 8f;
                dotLe.preferredHeight = 8f;
                Image dImg = dot.GetComponent<Image>();
                dImg.sprite = SciFiUiTheme.GetCapsuleSprite();
                dImg.type = Image.Type.Sliced;
                stepDots[i] = dImg;
            }

            // Dismiss button (×)
            GameObject closeGo = new GameObject("DismissBtn", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            closeGo.transform.SetParent(row.transform, false);
            LayoutElement cLe = closeGo.GetComponent<LayoutElement>();
            cLe.preferredWidth = 26f;
            cLe.preferredHeight = 26f;
            Image cImg = closeGo.GetComponent<Image>();
            cImg.sprite = SciFiUiTheme.GetBeveledPillSprite();
            cImg.type = Image.Type.Sliced;
            cImg.color = new Color(0.14f, 0.20f, 0.28f, 0.85f);
            dismissBtn = closeGo.GetComponent<Button>();
            dismissBtn.onClick.AddListener(DismissChecklist);

            GameObject cTxtGo = new GameObject("X", typeof(RectTransform), typeof(TextMeshProUGUI));
            cTxtGo.transform.SetParent(closeGo.transform, false);
            RectTransform ctRt = cTxtGo.GetComponent<RectTransform>();
            ctRt.anchorMin = Vector2.zero;
            ctRt.anchorMax = Vector2.one;
            ctRt.offsetMin = Vector2.zero;
            ctRt.offsetMax = Vector2.zero;
            TextMeshProUGUI cTmp = cTxtGo.GetComponent<TextMeshProUGUI>();
            cTmp.text = "×";
            cTmp.fontSize = 15f;
            cTmp.fontStyle = FontStyles.Bold;
            cTmp.color = SciFiUiTheme.TextSecondary;
            cTmp.alignment = TextAlignmentOptions.Center;
            cTmp.raycastTarget = false;

            VietnameseUiFontUtility.EnsureValidFonts(barRoot);
            barRoot.SetActive(false);
        }
    }
}
