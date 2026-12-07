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
        public static bool IsPaused => Instance != null && Instance.IsOpen;

        public bool IsOpen => pauseOverlay != null && pauseOverlay.activeSelf;

        private GameObject pauseOverlay;
        private Slider volumeSlider;
        private TextMeshProUGUI volumeValueText;
        private Button restartButton;
        private TextMeshProUGUI modeBadgeText;
        private TMP_FontAsset runtimeFont;
        private int lastBlockedFrame = -10;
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
            ClosePauseMenu(restoreControl: false);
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

            pauseOverlay = new GameObject("PauseOverlay", typeof(RectTransform), typeof(Image));
            pauseOverlay.transform.SetParent(transform, false);
            RectTransform rt = pauseOverlay.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            Image scrim = pauseOverlay.GetComponent<Image>();
            scrim.color = new Color(0.015f, 0.025f, 0.055f, 0.78f);
            scrim.raycastTarget = true;

            GameObject card = new GameObject("PauseCard", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            card.transform.SetParent(pauseOverlay.transform, false);
            RectTransform cRt = card.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0.5f, 0.5f);
            cRt.anchorMax = new Vector2(0.5f, 0.5f);
            cRt.pivot = new Vector2(0.5f, 0.5f);
            cRt.sizeDelta = new Vector2(540f, 0f);
            card.GetComponent<Image>().color = new Color(0.045f, 0.075f, 0.125f, 0.98f);
            Outline cardOutline = card.AddComponent<Outline>();
            cardOutline.effectColor = new Color(0.22f, 0.74f, 0.97f, 0.65f);
            cardOutline.effectDistance = new Vector2(2f, -2f);

            ContentSizeFitter csf = card.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(28, 28, 24, 24);
            layout.spacing = 12f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            CreateText(card.transform, "USS AETHELWULF  //  SECTOR 04", new Color(0.22f, 0.74f, 0.97f, 1f), 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 18f);
            CreateText(card.transform, GameLocalization.Text("TẠM DỪNG", "PAUSED"), new Color(0.95f, 0.98f, 1f, 1f), 26f, FontStyles.Bold, TextAlignmentOptions.Center, 34f);
            modeBadgeText = CreateText(card.transform, string.Empty, new Color(0.62f, 0.74f, 0.86f, 1f), 12f, FontStyles.Normal, TextAlignmentOptions.Center, 20f);

            // Volume Control Card
            GameObject volBox = new GameObject("VolumeBox", typeof(RectTransform), typeof(Image));
            volBox.transform.SetParent(card.transform, false);
            volBox.GetComponent<Image>().color = new Color(0.07f, 0.11f, 0.18f, 0.95f);
            VerticalLayoutGroup vLayout = volBox.AddComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(14, 14, 10, 12);
            vLayout.spacing = 6f;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;

            GameObject volRow = new GameObject("VolRow", typeof(RectTransform), typeof(LayoutElement));
            volRow.transform.SetParent(volBox.transform, false);
            volRow.GetComponent<LayoutElement>().minHeight = 20f;
            volRow.GetComponent<LayoutElement>().preferredHeight = 20f;
            HorizontalLayoutGroup vrLayout = volRow.AddComponent<HorizontalLayoutGroup>();
            vrLayout.childControlWidth = true;
            vrLayout.childControlHeight = true;
            TextMeshProUGUI vLbl = CreateText(volRow.transform, GameLocalization.Text("Âm lượng tổng:", "Master Volume:"), Color.white, 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 20f);
            vLbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            volumeValueText = CreateText(volRow.transform, "85%", new Color(0.22f, 0.74f, 0.97f, 1f), 13.5f, FontStyles.Bold, TextAlignmentOptions.MidlineRight, 20f);
            LayoutElement vvLe = volumeValueText.gameObject.AddComponent<LayoutElement>();
            vvLe.minWidth = 60f;
            vvLe.preferredWidth = 60f;

            volumeSlider = CreateSlider(volBox.transform);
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
            hintBox.GetComponent<Image>().color = new Color(0.06f, 0.095f, 0.15f, 0.92f);
            VerticalLayoutGroup hLayout = hintBox.AddComponent<VerticalLayoutGroup>();
            hLayout.padding = new RectOffset(14, 14, 10, 10);
            hLayout.spacing = 4f;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = true;

            CreateText(hintBox.transform, GameLocalization.Text("PHÍM TẮT NHANH", "QUICK CONTROLS"), new Color(0.22f, 0.74f, 0.97f, 1f), 12f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            if (builtForMonster)
            {
                CreateText(hintBox.transform, GameLocalization.Text("WASD: Di chuyển  |  Chuột: Ngắm tấn công  |  Chuột Trái / F: Chém", "WASD: Move  |  Mouse: Aim  |  LMB / F: Claw Slash"), new Color(0.84f, 0.90f, 0.96f, 1f), 12.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                CreateText(hintBox.transform, GameLocalization.Text("Chuột Phải / Space: Lướt Bóng  |  Q: Cắt Điện  |  E: Phá trạm / Cửa  |  Enter: Khiêu khích", "RMB / Space: Shadow Dash  |  Q: Blackout  |  E: Sabotage / Break Door  |  Enter: Taunt"), new Color(0.84f, 0.90f, 0.96f, 1f), 12.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
            }
            else
            {
                CreateText(hintBox.transform, GameLocalization.Text("WASD: Di chuyển  |  Shift: Chạy  |  E: Tương tác  |  F: Đèn pin  |  M: Bản đồ", "WASD: Move  |  Shift: Sprint  |  E: Interact  |  F: Flashlight  |  M: Map"), new Color(0.84f, 0.90f, 0.96f, 1f), 12.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
                CreateText(hintBox.transform, GameLocalization.Text("Q: Xung EMP (Hậu Cần)  |  G: Đánh dấu  |  Enter: Nhắn đội  |  V: Bộ đàm", "Q: EMP Pulse (Logistics)  |  G: Ping  |  Enter: Team Chat  |  V: Radio"), new Color(0.84f, 0.90f, 0.96f, 1f), 12.5f, FontStyles.Normal, TextAlignmentOptions.MidlineLeft, -1f);
            }

            // Buttons
            CreateActionButton(card.transform, GameLocalization.Text("NGÔN NGỮ: TIẾNG VIỆT", "LANGUAGE: ENGLISH"), new Color(0.11f, 0.22f, 0.36f, 1f), OnLanguageToggleClicked);
            CreateActionButton(card.transform, GameLocalization.Text("TIẾP TỤC (ESC)", "RESUME (ESC)"), new Color(0.06f, 0.56f, 0.50f, 1f), OnResumeClicked);
            restartButton = CreateActionButton(card.transform, GameLocalization.Text("CHƠI LẠI", "RESTART MATCH"), new Color(0.16f, 0.44f, 0.86f, 1f), OnRestartClicked);
            CreateActionButton(card.transform, GameLocalization.Text("BÁO LỖI / PHẢN HỒI", "REPORT BUG"), new Color(0.40f, 0.24f, 0.10f, 1f), OnReportBugClicked);
            CreateActionButton(card.transform, GameLocalization.Text("VỀ MENU CHÍNH", "MAIN MENU"), new Color(0.28f, 0.14f, 0.17f, 1f), OnMainMenuClicked);

            pauseOverlay.SetActive(false);
        }

        private TextMeshProUGUI CreateText(Transform parent, string text, Color color, float size, FontStyles style, TextAlignmentOptions align, float height)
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
                le.minHeight = 18f;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            if (runtimeFont != null) tmp.font = runtimeFont;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.raycastTarget = false;
            return tmp;
        }

        private Button CreateActionButton(Transform parent, string label, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 44f;
            le.preferredHeight = 44f;

            Image img = go.GetComponent<Image>();
            img.color = Color.white;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = bgColor;
            cb.highlightedColor = Color.Lerp(bgColor, new Color(0.22f, 0.74f, 0.97f, 1f), 0.28f);
            cb.pressedColor = new Color(bgColor.r * 0.75f, bgColor.g * 0.75f, bgColor.b * 0.75f, 1f);
            cb.selectedColor = cb.highlightedColor;
            btn.colors = cb;
            btn.onClick.AddListener(onClick);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform tRt = txtGo.GetComponent<RectTransform>();
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = Vector2.zero;
            tRt.offsetMax = Vector2.zero;

            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeFont != null) tmp.font = runtimeFont;
            tmp.text = label;
            tmp.fontSize = 15f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            return btn;
        }

        private static Slider CreateSlider(Transform parent)
        {
            GameObject go = new GameObject("PauseVolumeSlider", typeof(RectTransform), typeof(Slider), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 22f;
            le.preferredHeight = 22f;

            GameObject bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(go.transform, false);
            RectTransform bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = new Vector2(0f, 0.25f);
            bgRt.anchorMax = new Vector2(1f, 0.75f);
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bg.GetComponent<Image>().color = new Color(0.02f, 0.04f, 0.08f, 1f);

            GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
            fillArea.transform.SetParent(go.transform, false);
            RectTransform faRt = fillArea.GetComponent<RectTransform>();
            faRt.anchorMin = new Vector2(0f, 0.25f);
            faRt.anchorMax = new Vector2(1f, 0.75f);
            faRt.offsetMin = Vector2.zero;
            faRt.offsetMax = Vector2.zero;

            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(fillArea.transform, false);
            fill.GetComponent<Image>().color = new Color(0.22f, 0.74f, 0.97f, 1f);
            RectTransform fRt = fill.GetComponent<RectTransform>();
            fRt.offsetMin = Vector2.zero;
            fRt.offsetMax = Vector2.zero;

            GameObject handleArea = new GameObject("Handle Area", typeof(RectTransform));
            handleArea.transform.SetParent(go.transform, false);
            RectTransform haRt = handleArea.GetComponent<RectTransform>();
            haRt.anchorMin = Vector2.zero;
            haRt.anchorMax = Vector2.one;
            haRt.offsetMin = new Vector2(8f, 0f);
            haRt.offsetMax = new Vector2(-8f, 0f);

            GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(handleArea.transform, false);
            handle.GetComponent<RectTransform>().sizeDelta = new Vector2(16f, 22f);
            handle.GetComponent<Image>().color = Color.white;

            Slider slider = go.GetComponent<Slider>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.fillRect = fRt;
            slider.handleRect = handle.GetComponent<RectTransform>();
            slider.targetGraphic = handle.GetComponent<Image>();
            return slider;
        }
    }
}
