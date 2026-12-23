using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// In-match Pause Menu triggered by [Esc] during active Gameplay/Evacuation.
    /// Freezes simulation via Time.timeScale = 0 in Offline Solo, and locks local controls in Online Co-op.
    /// Provides Resume, Master Audio Volume adjustment, Controls cheat-sheet, Host Restart, and Return to Main Menu.
    /// </summary>
    public class PauseMenuUI : MonoBehaviour
    {
        public static PauseMenuUI Instance { get; private set; }
        public static bool IsPaused => Instance != null && (Instance.IsOpen || Instance.awaitingBugReportClose);

        public bool IsOpen => pauseOverlay != null && pauseOverlay.activeSelf;

        private GameObject pauseOverlay;
        private Slider volumeSlider;
        private TextMeshProUGUI volumeValueText;
        private Button restartButton;
        private TextMeshProUGUI modeBadgeText;
        private TMP_FontAsset runtimeFont;
        private int lastBlockedFrame = -10;
        private bool awaitingBugReportClose;
        private GameLanguage builtLanguage = GameLanguage.English;
        private bool builtForMonster;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            if (Instance != null || FindAnyObjectByType<PauseMenuUI>(FindObjectsInactive.Include) != null) return;

            GameObject go = new GameObject("PauseMenuCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            Canvas canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 185;

            CanvasScaler scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            go.AddComponent<PauseMenuUI>();
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Destroy(gameObject);
                return;
            }

            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            BuildUi();
        }

        private void OnDisable()
        {
            RestoreTimeScale();
            AudioListener.pause = false;
            PlayerPrefs.Save();
        }

        private void OnDestroy()
        {
            RestoreTimeScale();
            AudioListener.pause = false;
            PlayerPrefs.Save();
            if (Instance == this)
            {
                Instance = null;
            }
            runtimeFont = null;
        }

        private void Update()
        {
            bool isHostDisconnected = GameManager.Instance != null && GameManager.Instance.CurrentState == GameSessionState.HostDisconnected;
            bool hasGameState = GameManager.Instance == null || GameManager.Instance.IsPlaying || isHostDisconnected;
            bool blockedByOtherUi =
                RoomLobbyUI.IsLobbyVisible ||
                HUDManager.IsEndMatchVisible ||
                !hasGameState ||
                SurvivorChatUI.IsTyping ||
                DroneController.IsLocalOperatorFlying ||
                HUDManager.IsAnyGameplayModalOpen;

            if (blockedByOtherUi)
            {
                if (IsOpen)
                {
                    ClosePauseMenu(restoreControl: false);
                }
                lastBlockedFrame = Time.frameCount;
                return;
            }

            if (BugReportUI.IsAnyOpen || Time.frameCount - BugReportUI.LastCloseFrame <= 1)
            {
                lastBlockedFrame = Time.frameCount;
                return;
            }

            if (awaitingBugReportClose)
            {
                awaitingBugReportClose = false;
                if (pauseOverlay != null)
                {
                    pauseOverlay.SetActive(true);
                    pauseOverlay.transform.SetAsLastSibling();
                }
                return;
            }

            Keyboard kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame)
            {
                if (IsOpen)
                {
                    ClosePauseMenu(restoreControl: true);
                }
                else if (Time.frameCount - lastBlockedFrame > 1)
                {
                    OpenPauseMenu();
                }
            }
        }

        public void OpenPauseMenu()
        {
            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            if (pauseOverlay != null && (builtLanguage != GameLocalization.CurrentLanguage || builtForMonster != isMonster))
            {
                pauseOverlay.SetActive(false);
                Destroy(pauseOverlay);
                pauseOverlay = null;
            }
            if (pauseOverlay == null) BuildUi();
            else if (!VietnameseUiFontUtility.IsValid(runtimeFont))
            {
                runtimeFont = VietnameseUiFontUtility.GetSharedFont();
                VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            }

            bool isOnline = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (!isOnline)
            {
                Time.timeScale = 0f;
                AudioListener.pause = true;
            }

            if (PlayerController.Local != null)
            {
                PlayerController.Local.SetControlEnabled(false);
            }

            float savedVol = Mathf.Clamp01(PlayerPrefs.GetFloat(MainMenuBackdropAudio.VolumePrefKey, AudioListener.volume));
            AudioListener.volume = savedVol;
            if (volumeSlider != null) volumeSlider.SetValueWithoutNotify(savedVol);
            if (volumeValueText != null) volumeValueText.text = $"{Mathf.RoundToInt(savedVol * 100f)}%";

            if (restartButton != null)
            {
                bool canRestart = GameManager.Instance == null || GameManager.Instance.IsHostAuthoritative;
                restartButton.gameObject.SetActive(canRestart);
            }

            if (modeBadgeText != null)
            {
                modeBadgeText.text = isOnline
                    ? GameLocalization.Text("TRỰC TUYẾN // TRẬN ĐẤU KHÔNG TẠM DỪNG", "ONLINE // LIVE MATCH")
                    : GameLocalization.Text("CHƠI ĐƠN // ĐÃ TẠM DỪNG", "SOLO // PAUSED");
            }

            pauseOverlay.SetActive(true);
            pauseOverlay.transform.SetAsLastSibling();
        }

        public void ClosePauseMenu(bool restoreControl = true)
        {
            awaitingBugReportClose = false;
            if (pauseOverlay != null && pauseOverlay.activeSelf)
            {
                pauseOverlay.SetActive(false);
            }

            RestoreTimeScale();
            AudioListener.pause = false;
            PlayerPrefs.Save();

            if (restoreControl && PlayerController.Local != null &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying) &&
                (!PlayerController.Local.TryGetComponent(out PlayerHealth health) || (!health.IsDead && !health.IsEscaped)))
            {
                PlayerController.Local.SetControlEnabled(true);
            }
        }

        private static void RestoreTimeScale()
        {
            if (Time.timeScale != 1f)
            {
                Time.timeScale = 1f;
            }
        }

        private void OnLanguageToggleClicked()
        {
            GameLanguage next = GameLocalization.IsEnglish ? GameLanguage.Vietnamese : GameLanguage.English;
            GameLocalization.SetLanguage(next);
            if (pauseOverlay != null)
            {
                pauseOverlay.SetActive(false);
                Destroy(pauseOverlay);
                pauseOverlay = null;
            }
            OpenPauseMenu();
        }

        private void OnResumeClicked()
        {
            ClosePauseMenu(restoreControl: true);
        }

        private void OnRestartClicked()
        {
            ClosePauseMenu(restoreControl: false);
            GameManager.Instance?.RestartSession();
        }

        private void OnReportBugClicked()
        {
            // Keep Solo Time.timeScale = 0 and player locked while filing a bug report; restore Pause overlay when it closes.
            if (pauseOverlay != null)
            {
                pauseOverlay.SetActive(false);
            }
            awaitingBugReportClose = true;
            string url = TheLastSignal.Core.Backend.RoomManager.Instance != null &&
                         !string.IsNullOrWhiteSpace(TheLastSignal.Core.Backend.RoomManager.Instance.BackendUrl)
                ? TheLastSignal.Core.Backend.RoomManager.Instance.BackendUrl
                : PlayerPrefs.GetString("TLS_LastBackendUrl", "http://localhost:8080");
            BugReportUI.Open(url);
        }

        private void OnMainMenuClicked()
        {
            ClosePauseMenu(restoreControl: false);
            RoomLobbyUI.ReturnToMainMenu();
            GameManager.Instance?.ReturnToMenu();
        }

        private void BuildUi()
        {
            if (pauseOverlay != null) return;
            builtLanguage = GameLocalization.CurrentLanguage;
            builtForMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            runtimeFont = VietnameseUiFontUtility.GetSharedFont();
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();
            Color accentColor = builtForMonster ? SciFiUiTheme.AccentCrimson : SciFiUiTheme.AccentCyan;
            Color cardBorder = builtForMonster ? SciFiUiTheme.BorderCrimson : SciFiUiTheme.BorderCyan;

            pauseOverlay = new GameObject("PauseOverlay", typeof(RectTransform), typeof(Image));
            pauseOverlay.transform.SetParent(transform, false);
            RectTransform rt = pauseOverlay.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Image scrim = pauseOverlay.GetComponent<Image>();
            scrim.color = new Color(0.008f, 0.012f, 0.022f, 0.86f);
            scrim.raycastTarget = true;

            GameObject card = new GameObject("PauseCard", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            card.transform.SetParent(pauseOverlay.transform, false);
            RectTransform cRt = card.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0.5f, 0.5f);
            cRt.anchorMax = new Vector2(0.5f, 0.5f);
            cRt.pivot = new Vector2(0.5f, 0.5f);
            cRt.sizeDelta = new Vector2(560f, 0f);
            SciFiUiTheme.ApplyChamferedCard(card, SciFiUiTheme.PanelBgDark, cardBorder, 3f, accentColor);

            ContentSizeFitter csf = card.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(30, 30, 26, 26);
            layout.spacing = 12f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            TextMeshProUGUI eyebrow = CreateText(card.transform, "USS AETHELWULF  //  SECTOR 04", accentColor, 12.5f, FontStyles.Bold, TextAlignmentOptions.Center, 18f, monoFont);
            eyebrow.characterSpacing = 1.4f;
            CreateText(card.transform, GameLocalization.Text("TẠM DỪNG", "PAUSED"), SciFiUiTheme.TextPrimary, 28f, FontStyles.Bold, TextAlignmentOptions.Center, 36f, displayFont);
            modeBadgeText = CreateText(card.transform, string.Empty, SciFiUiTheme.TextMuted, 13f, FontStyles.Normal, TextAlignmentOptions.Center, 20f, monoFont);

            // Volume Control Card
            GameObject volBox = new GameObject("VolumeBox", typeof(RectTransform), typeof(Image));
            volBox.transform.SetParent(card.transform, false);
            SciFiUiTheme.ApplyChamferedCard(volBox, SciFiUiTheme.SubCardBgDark, SciFiUiTheme.BorderSubtle, 0f);
            VerticalLayoutGroup vLayout = volBox.AddComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(16, 16, 12, 14);
            vLayout.spacing = 8f;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;

            GameObject volRow = new GameObject("VolRow", typeof(RectTransform), typeof(LayoutElement));
            volRow.transform.SetParent(volBox.transform, false);
            volRow.GetComponent<LayoutElement>().minHeight = 22f;
            volRow.GetComponent<LayoutElement>().preferredHeight = 22f;
            HorizontalLayoutGroup vrLayout = volRow.AddComponent<HorizontalLayoutGroup>();
            vrLayout.childControlWidth = true;
            vrLayout.childControlHeight = true;
            TextMeshProUGUI vLbl = CreateText(volRow.transform, GameLocalization.Text("Âm lượng tổng", "Master Volume"), SciFiUiTheme.TextPrimary, 14f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 22f);
            vLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            volumeValueText = CreateText(volRow.transform, "85%", accentColor, 14.5f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 22f, monoFont);
            LayoutElement vvLe = volumeValueText.gameObject.AddComponent<LayoutElement>();
            vvLe.minWidth = 64f;
            vvLe.preferredWidth = 64f;

            volumeSlider = CreateSlider(volBox.transform, accentColor);
            volumeSlider.onValueChanged.AddListener(v =>
            {
                float clamped = Mathf.Clamp01(v);
                AudioListener.volume = clamped;
                PlayerPrefs.SetFloat(MainMenuBackdropAudio.VolumePrefKey, clamped);
                if (clamped > 0.01f)
                {
                    PlayerPrefs.SetFloat(MainMenuBackdropAudio.UnmutedVolumePrefKey, clamped);
                }
                if (volumeValueText != null) volumeValueText.text = $"{Mathf.RoundToInt(clamped * 100f)}%";
            });

            // Quick Controls Box
            GameObject hintBox = new GameObject("ControlsSummary", typeof(RectTransform), typeof(Image));
            hintBox.transform.SetParent(card.transform, false);
            SciFiUiTheme.ApplyChamferedCard(hintBox, SciFiUiTheme.SubCardBgDark, SciFiUiTheme.BorderSubtle, 0f);
            VerticalLayoutGroup hLayout = hintBox.AddComponent<VerticalLayoutGroup>();
            hLayout.padding = new RectOffset(16, 16, 12, 12);
            hLayout.spacing = 6f;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = true;

            TextMeshProUGUI ctrlHdr = CreateText(hintBox.transform, GameLocalization.Text("PHÍM TẮT NHANH", "QUICK CONTROLS"), accentColor, 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f, monoFont);
            ctrlHdr.characterSpacing = 1.0f;
            if (builtForMonster)
            {
                TextMeshProUGUI l1 = CreateText(hintBox.transform, GameLocalization.Text("WASD: Di chuyển  •  Chuột: Ngắm  •  Chuột Trái / F: Chém", "WASD: Move  •  Mouse: Aim  •  LMB / F: Claw Slash"), SciFiUiTheme.TextSecondary, 13.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                l1.lineSpacing = 4f;
                TextMeshProUGUI l2 = CreateText(hintBox.transform, GameLocalization.Text("Chuột Phải / Space: Lướt Bóng  •  Q: Cắt Điện  •  E: Phá hoại", "RMB / Space: Shadow Dash  •  Q: Blackout  •  E: Sabotage"), SciFiUiTheme.TextSecondary, 13.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                l2.lineSpacing = 4f;
            }
            else
            {
                TextMeshProUGUI l1 = CreateText(hintBox.transform, GameLocalization.Text("WASD: Di chuyển  •  Shift: Chạy  •  E: Tương tác  •  F: Đèn pin", "WASD: Move  •  Shift: Sprint  •  E: Interact  •  F: Flashlight"), SciFiUiTheme.TextSecondary, 13.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                l1.lineSpacing = 4f;
                TextMeshProUGUI l2 = CreateText(hintBox.transform, GameLocalization.Text("Q: Kỹ năng  •  M: Bản đồ  •  G: Đánh dấu  •  Enter: Chat  •  V: Radio", "Q: Ability  •  M: Map  •  G: Ping  •  Enter: Chat  •  V: Radio"), SciFiUiTheme.TextSecondary, 13.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                l2.lineSpacing = 4f;
            }

            // Unified Dark Sci-Fi Action Buttons
            CreateActionButton(card.transform, GameLocalization.Text("TIẾP TỤC (ESC)", "RESUME (ESC)"), SciFiUiTheme.ButtonTeal, cardBorder, OnResumeClicked, displayFont);
            CreateActionButton(card.transform, GameLocalization.Text("NGÔN NGỮ: TIẾNG VIỆT", "LANGUAGE: ENGLISH"), SciFiUiTheme.ButtonNeutral, SciFiUiTheme.BorderSubtle, OnLanguageToggleClicked, displayFont);
            restartButton = CreateActionButton(card.transform, GameLocalization.Text("CHƠI LẠI", "RESTART MATCH"), SciFiUiTheme.ButtonSteel, SciFiUiTheme.BorderSubtle, OnRestartClicked, displayFont);
            CreateActionButton(card.transform, GameLocalization.Text("BÁO LỖI / PHẢN HỒI", "REPORT BUG"), SciFiUiTheme.ButtonAmber, new Color(0.90f, 0.58f, 0.16f, 0.45f), OnReportBugClicked, displayFont);
            CreateActionButton(card.transform, GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU"), SciFiUiTheme.ButtonCrimson, SciFiUiTheme.BorderCrimson, OnMainMenuClicked, displayFont);

            pauseOverlay.SetActive(false);
        }

        private TextMeshProUGUI CreateText(Transform parent, string text, Color color, float size, FontStyles style, TextAlignmentOptions align, float height, TMP_FontAsset fontOverride = null)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            if (height > 0f)
            {
                le.minHeight = height;
                le.preferredHeight = height;
            }
            else
            {
                le.minHeight = 20f;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset resolvedFont = fontOverride != null ? fontOverride : runtimeFont;
            if (resolvedFont != null) tmp.font = resolvedFont;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.raycastTarget = false;
            return tmp;
        }

        private Button CreateActionButton(Transform parent, string label, Color bgColor, Color borderColor, UnityEngine.Events.UnityAction onClick, TMP_FontAsset displayFont = null)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 44f;
            le.preferredHeight = 44f;

            SciFiUiTheme.ApplyBeveledControl(go, bgColor, borderColor, preserveImageColorWhite: true);
            Image img = go.GetComponent<Image>();
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = bgColor;
            cb.highlightedColor = Color.Lerp(bgColor, builtForMonster ? SciFiUiTheme.AccentCrimson : SciFiUiTheme.AccentCyan, 0.24f);
            cb.pressedColor = new Color(bgColor.r * 0.75f, bgColor.g * 0.75f, bgColor.b * 0.75f, 1f);
            cb.selectedColor = cb.highlightedColor;
            btn.colors = cb;
            btn.onClick.AddListener(onClick);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform tRt = txtGo.GetComponent<RectTransform>();
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = new Vector2(12f, 0f);
            tRt.offsetMax = new Vector2(-12f, 0f);

            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset fontToUse = displayFont != null ? displayFont : runtimeFont;
            if (fontToUse != null) tmp.font = fontToUse;
            tmp.text = label;
            tmp.fontSize = 15.5f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = SciFiUiTheme.TextPrimary;
            tmp.raycastTarget = false;

            return btn;
        }

        private static Slider CreateSlider(Transform parent, Color accentColor)
        {
            GameObject go = new GameObject("PauseVolumeSlider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 24f;
            le.preferredHeight = 24f;

            GameObject bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(go.transform, false);
            RectTransform bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.28f);
            bgRt.anchorMax = new Vector2(1f, 0.72f);
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bg.GetComponent<Image>().color = SciFiUiTheme.TrackBg;

            GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
            fillArea.transform.SetParent(go.transform, false);
            RectTransform faRt = fillArea.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.28f);
            faRt.anchorMax = new Vector2(1f, 0.72f);
            faRt.offsetMin = Vector2.zero;
            faRt.offsetMax = Vector2.zero;

            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(fillArea.transform, false);
            fill.GetComponent<Image>().color = accentColor;
            RectTransform fRt = fill.GetComponent<RectTransform>();
            fRt.offsetMin = Vector2.zero;
            fRt.offsetMax = Vector2.zero;

            GameObject handleArea = new GameObject("Handle Area", typeof(RectTransform));
            handleArea.transform.SetParent(go.transform, false);
            RectTransform haRt = handleArea.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero;
            haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(7f, 0f);
            haRt.offsetMax = new Vector2(-7f, 0f);

            GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(handleArea.transform, false);
            handle.GetComponent<RectTransform>().sizeDelta = new Vector2(14f, 22f);
            handle.GetComponent<Image>().color = Color.white;

            Slider slider = go.GetComponent<Slider>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.fillRect = fRt;
            slider.handleRect = handle.GetComponent<RectTransform>();
            slider.targetGraphic = handle.GetComponent<Image>();
            SciFiUiTheme.StyleSlider(slider, SciFiUiTheme.TrackBg, accentColor, accentColor);
            return slider;
        }
    }
}
