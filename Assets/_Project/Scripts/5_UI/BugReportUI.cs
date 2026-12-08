using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// In-game and Lobby Bug & Incident Report modal that submits directly to
    /// POST /api/v1/reports (AdminReportController / AdminReportsPage).
    /// </summary>
    public class BugReportUI : MonoBehaviour
    {
        public static BugReportUI Instance { get; private set; }
        public bool IsOpen => modalRoot != null && modalRoot.activeSelf;

        private static readonly string[] CategoryCodes = { "GAMEPLAY", "NETWORK", "CHEATING", "UI_AUDIO", "OTHER" };
        private static readonly string[] SeverityCodes = { "LOW", "MEDIUM", "HIGH", "CRITICAL" };

        private GameObject modalRoot;
        private TMP_InputField titleField;
        private TMP_InputField descriptionField;
        private TextMeshProUGUI telemetryPreviewText;
        private TextMeshProUGUI statusText;
        private Button submitButton;
        private TextMeshProUGUI submitButtonText;
        private TMP_FontAsset runtimeFont;
        private GameLanguage builtLanguage = GameLanguage.English;

        private readonly List<(string code, Button btn, Image bg)> categoryButtons = new List<(string, Button, Image)>();
        private readonly List<(string code, Button btn, Image bg)> severityButtons = new List<(string, Button, Image)>();

        private string selectedCategory = "GAMEPLAY";
        private string selectedSeverity = "MEDIUM";
        private string activeBackendUrl = "http://103.77.242.55:8080";
        private bool isSubmitting;
        private Coroutine autoCloseCoroutine;

        public static void Open(string backendUrlOverride = null)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            EnsureInstance();
            if (Instance != null)
            {
                Instance.OpenInternal(backendUrlOverride);
            }
        }

        private static void EnsureInstance()
        {
            if (Instance != null) return;
            BugReportUI existing = FindAnyObjectByType<BugReportUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                return;
            }

            GameObject go = new GameObject("BugReportCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            Canvas canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 195;

            CanvasScaler scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            Instance = go.AddComponent<BugReportUI>();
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

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            runtimeFont = null;
        }

        private void Update()
        {
            if (!IsOpen || isSubmitting) return;
            Keyboard kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame)
            {
                Close();
            }
        }

        private void OpenInternal(string backendUrlOverride)
        {
            if (!string.IsNullOrWhiteSpace(backendUrlOverride))
            {
                activeBackendUrl = backendUrlOverride.Trim();
            }
            else if (RoomManager.Instance != null && !string.IsNullOrWhiteSpace(RoomManager.Instance.BackendUrl))
            {
                activeBackendUrl = RoomManager.Instance.BackendUrl;
            }
            else
            {
                activeBackendUrl = RoomManager.DefaultOnlineBackendUrl;
            }

            if (modalRoot != null && builtLanguage != GameLocalization.CurrentLanguage)
            {
                modalRoot.SetActive(false);
                Destroy(modalRoot);
                modalRoot = null;
            }

            if (modalRoot == null) BuildUi();
            else if (!VietnameseUiFontUtility.IsValid(runtimeFont))
            {
                runtimeFont = VietnameseUiFontUtility.GetSharedFont();
                VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            }

            if (autoCloseCoroutine != null)
            {
                StopCoroutine(autoCloseCoroutine);
                autoCloseCoroutine = null;
            }

            isSubmitting = false;
            if (titleField != null) titleField.text = string.Empty;
            if (descriptionField != null) descriptionField.text = string.Empty;
            SetStatus(string.Empty, new Color(0.75f, 0.85f, 0.95f, 1f));
            UpdateSelectionVisuals();
            UpdateTelemetryPreview();
            SetSubmitInteractable(true);

            if (PlayerController.Local != null)
            {
                PlayerController.Local.SetControlEnabled(false);
            }

            modalRoot.SetActive(true);
            modalRoot.transform.SetAsLastSibling();
        }

        public void Close()
        {
            if (autoCloseCoroutine != null)
            {
                StopCoroutine(autoCloseCoroutine);
                autoCloseCoroutine = null;
            }

            if (modalRoot != null && modalRoot.activeSelf)
            {
                modalRoot.SetActive(false);
            }

            if (!RoomLobbyUI.IsLobbyVisible && !PauseMenuUI.IsPaused &&
                PlayerController.Local != null &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying) &&
                (!PlayerController.Local.TryGetComponent(out PlayerHealth ph) || (!ph.IsDead && !ph.IsEscaped)))
            {
                PlayerController.Local.SetControlEnabled(true);
            }
        }

        private string BuildClientDiagnosticLog()
        {
            string sceneName = SceneManager.GetActiveScene().name;
            string role = PlayerController.Local == null
                ? "None"
                : (PlayerController.Local.IsMonster
                    ? "Shade"
                    : (PlayerController.Local.TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor"));
            string sessionState = GameManager.Instance != null ? GameManager.Instance.CurrentState.ToString() : "Unknown";
            string balanceVer = GameBalanceRuntime.Active != null ? GameBalanceRuntime.Active.versionCode : "local-default";
            string repairs = GameManager.Instance != null ? $"{GameManager.Instance.RepairedMachinesCount}/{GameManager.Instance.RequiredRepairs}" : "n/a";
            string netInfo = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening
                ? (NetworkManager.Singleton.IsServer ? "NetHost" : "NetClient")
                : "Offline";

            return $"app={Application.version} unity={Application.unityVersion} os={SystemInfo.operatingSystem} " +
                   $"scene={sceneName} mode={GameBootstrap.CurrentMode} net={netInfo} state={sessionState} " +
                   $"role={role} repairs={repairs} balance={balanceVer} utc={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}";
        }

        private void UpdateTelemetryPreview()
        {
            if (telemetryPreviewText == null) return;
            string prefix = GameLocalization.Text("Nhật ký đính kèm: ", "Attached diagnostics: ");
            telemetryPreviewText.text = prefix + BuildClientDiagnosticLog();
        }

        private async void OnSubmitClicked()
        {
            if (isSubmitting) return;

            string title = titleField != null ? titleField.text : string.Empty;
            string desc = descriptionField != null ? descriptionField.text : string.Empty;

            isSubmitting = true;
            SetSubmitInteractable(false);
            SetStatus(GameLocalization.Text("Đang gửi báo lỗi...", "Submitting bug report..."), new Color(0.22f, 0.74f, 0.97f, 1f));

            BugReportApiClient client = new BugReportApiClient(activeBackendUrl);
            var result = await client.SubmitReportAsync(
                selectedCategory,
                selectedSeverity,
                title,
                desc,
                BuildClientDiagnosticLog());

            isSubmitting = false;
            SetSubmitInteractable(true);

            if (result.Success)
            {
                SetStatus(result.Message, new Color(0.22f, 0.85f, 0.50f, 1f));
                HUDManager.ShowToast(result.Message, new Color(0.20f, 0.85f, 0.50f, 1f), 3.0f);
                autoCloseCoroutine = StartCoroutine(AutoCloseAfterSuccess());
            }
            else
            {
                SetStatus(result.Message, new Color(0.95f, 0.35f, 0.35f, 1f));
            }
        }

        private IEnumerator AutoCloseAfterSuccess()
        {
            yield return new WaitForSecondsRealtime(1.0f);
            autoCloseCoroutine = null;
            Close();
        }

        private void SetSubmitInteractable(bool interactable)
        {
            if (submitButton != null) submitButton.interactable = interactable;
            if (submitButtonText != null)
            {
                submitButtonText.text = interactable
                    ? GameLocalization.Text("GỬI BÁO LỖI", "SUBMIT REPORT")
                    : GameLocalization.Text("ĐANG GỬI...", "SENDING...");
            }
        }

        private void SetStatus(string msg, Color color)
        {
            if (statusText == null) return;
            statusText.text = msg ?? string.Empty;
            statusText.color = color;
            statusText.gameObject.SetActive(!string.IsNullOrEmpty(msg));
        }

        private void BuildUi()
        {
            builtLanguage = GameLocalization.CurrentLanguage;
            runtimeFont = VietnameseUiFontUtility.GetSharedFont();
            categoryButtons.Clear();
            severityButtons.Clear();

            modalRoot = new GameObject("BugReportOverlay", typeof(RectTransform), typeof(Image));
            modalRoot.transform.SetParent(transform, false);
            RectTransform rootRt = modalRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            // Match dark horror / crimson terminal theme
            Image scrim = modalRoot.GetComponent<Image>();
            scrim.color = new Color(0.008f, 0.012f, 0.022f, 0.88f);
            scrim.raycastTarget = true;

            GameObject card = new GameObject("BugReportCard", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            card.transform.SetParent(modalRoot.transform, false);
            RectTransform cRt = card.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0.5f, 0.5f);
            cRt.anchorMax = new Vector2(0.5f, 0.5f);
            cRt.pivot = new Vector2(0.5f, 0.5f);
            cRt.sizeDelta = new Vector2(680f, 0f);
            cRt.localScale = new Vector3(1.14f, 1.14f, 1f);
            card.GetComponent<Image>().color = new Color(0.024f, 0.028f, 0.042f, 0.98f);

            Outline outline = card.AddComponent<Outline>();
            outline.effectColor = new Color(0.86f, 0.22f, 0.24f, 0.65f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            GameObject topBar = new GameObject("TopAccentBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            topBar.transform.SetParent(card.transform, false);
            topBar.GetComponent<LayoutElement>().ignoreLayout = true;
            RectTransform tbRt = topBar.GetComponent<RectTransform>();
            tbRt.anchorMin = new Vector2(0f, 1f);
            tbRt.anchorMax = new Vector2(1f, 1f);
            tbRt.pivot = new Vector2(0.5f, 1f);
            tbRt.anchoredPosition = Vector2.zero;
            tbRt.sizeDelta = new Vector2(0f, 3f);
            Image tbImg = topBar.GetComponent<Image>();
            tbImg.color = new Color(0.92f, 0.22f, 0.24f, 0.92f);
            tbImg.raycastTarget = false;

            ContentSizeFitter csf = card.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(28, 28, 22, 22);
            layout.spacing = 10f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            CreateText(card.transform, GameLocalization.Text("TRẠM HỖ TRỢ • BÁO CÁO SỰ CỐ", "SUPPORT TERMINAL • INCIDENT REPORT"), new Color(0.92f, 0.30f, 0.32f, 1f), 11.5f, FontStyles.Bold, TextAlignmentOptions.Center, 16f);
            CreateText(card.transform, GameLocalization.Text("BÁO LỖI & PHẢN HỒI HỆ THỐNG", "REPORT BUG / ISSUE"), new Color(0.95f, 0.97f, 0.99f, 1f), 22f, FontStyles.Bold, TextAlignmentOptions.Center, 30f);

            // Category Pills
            CreateText(card.transform, GameLocalization.Text("Danh mục sự cố:", "Issue Category:"), new Color(0.75f, 0.84f, 0.94f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            GameObject catRow = CreateHorizontalRow(card.transform, "CategoryRow", 32f, 6f);
            for (int i = 0; i < CategoryCodes.Length; i++)
            {
                string code = CategoryCodes[i];
                var pair = CreatePillButton(catRow.transform, GetLocalizedCategoryLabel(code), () =>
                {
                    selectedCategory = code;
                    UpdateSelectionVisuals();
                });
                categoryButtons.Add((code, pair.btn, pair.bg));
            }

            // Severity Pills
            CreateText(card.transform, GameLocalization.Text("Mức độ nghiêm trọng:", "Severity Level:"), new Color(0.75f, 0.84f, 0.94f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            GameObject sevRow = CreateHorizontalRow(card.transform, "SeverityRow", 32f, 6f);
            for (int i = 0; i < SeverityCodes.Length; i++)
            {
                string code = SeverityCodes[i];
                var pair = CreatePillButton(sevRow.transform, GetLocalizedSeverityLabel(code), () =>
                {
                    selectedSeverity = code;
                    UpdateSelectionVisuals();
                });
                severityButtons.Add((code, pair.btn, pair.bg));
            }

            // Title Input
            CreateText(card.transform, GameLocalization.Text("Tiêu đề ngắn gọn:", "Short Title:"), new Color(0.75f, 0.84f, 0.94f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            titleField = CreateInputField(card.transform, GameLocalization.Text("VD: Kẹt cửa Airlock khi kích hoạt...", "e.g., Stuck at Airlock door during evacuation..."), 180, 38f, false);

            // Description Input
            CreateText(card.transform, GameLocalization.Text("Mô tả chi tiết & các bước tái hiện:", "Description & Reproduction Steps:"), new Color(0.75f, 0.84f, 0.94f, 1f), 12.5f, FontStyles.Bold, TextAlignmentOptions.MidlineLeft, 18f);
            descriptionField = CreateInputField(card.transform, GameLocalization.Text("Mô tả điều gì đã xảy ra, thời điểm, vai trò của bạn...", "Describe what happened, when it occurred, your role..."), 800, 108f, true);

            // Auto-captured diagnostic info
            telemetryPreviewText = CreateText(card.transform, string.Empty, new Color(0.55f, 0.68f, 0.80f, 1f), 10.5f, FontStyles.Normal, TextAlignmentOptions.TopLeft, 34f);

            // Status message
            statusText = CreateText(card.transform, string.Empty, Color.white, 12.5f, FontStyles.Bold, TextAlignmentOptions.Center, 22f);
            statusText.gameObject.SetActive(false);

            // Bottom Actions
            GameObject btnRow = CreateHorizontalRow(card.transform, "ActionsRow", 42f, 10f);
            Button cancelBtn = CreateActionButton(btnRow.transform, GameLocalization.Text("ĐÓNG (ESC)", "CLOSE (ESC)"), new Color(0.10f, 0.12f, 0.18f, 1f), Close);
            cancelBtn.GetComponent<LayoutElement>().flexibleWidth = 1f;

            submitButton = CreateActionButton(btnRow.transform, GameLocalization.Text("GỬI BÁO LỖI", "SUBMIT REPORT"), new Color(0.58f, 0.09f, 0.11f, 1f), OnSubmitClicked);
            submitButton.GetComponent<LayoutElement>().flexibleWidth = 1.4f;
            submitButtonText = submitButton.GetComponentInChildren<TextMeshProUGUI>();

            UpdateSelectionVisuals();
            modalRoot.SetActive(false);
        }

        private void UpdateSelectionVisuals()
        {
            for (int i = 0; i < categoryButtons.Count; i++)
            {
                bool active = categoryButtons[i].code == selectedCategory;
                categoryButtons[i].bg.color = active
                    ? new Color(0.58f, 0.12f, 0.16f, 1f)
                    : new Color(0.045f, 0.055f, 0.082f, 1f);
                Outline pillOutline = categoryButtons[i].btn.GetComponent<Outline>();
                if (pillOutline != null)
                {
                    pillOutline.effectColor = active
                        ? new Color(0.95f, 0.34f, 0.36f, 0.95f)
                        : new Color(0.32f, 0.38f, 0.48f, 0.38f);
                }
            }

            for (int i = 0; i < severityButtons.Count; i++)
            {
                string code = severityButtons[i].code;
                bool active = code == selectedSeverity;
                Color activeColor = code switch
                {
                    "CRITICAL" => new Color(0.76f, 0.16f, 0.20f, 1f),
                    "HIGH" => new Color(0.78f, 0.40f, 0.12f, 1f),
                    "MEDIUM" => new Color(0.16f, 0.52f, 0.72f, 1f),
                    _ => new Color(0.14f, 0.50f, 0.36f, 1f)
                };
                severityButtons[i].bg.color = active ? activeColor : new Color(0.09f, 0.13f, 0.20f, 1f);
                Outline sevOutline = severityButtons[i].btn.GetComponent<Outline>();
                if (sevOutline != null)
                {
                    sevOutline.effectColor = active
                        ? new Color(0.96f, 0.88f, 0.88f, 0.90f)
                        : new Color(0.32f, 0.38f, 0.48f, 0.38f);
                }
            }
        }

        private static string GetLocalizedCategoryLabel(string code) => code switch
        {
            "GAMEPLAY" => GameLocalization.Text("Lối chơi", "Gameplay"),
            "NETWORK" => GameLocalization.Text("Mạng / Đồng bộ", "Network"),
            "CHEATING" => GameLocalization.Text("Gian lận", "Exploit / Cheat"),
            "UI_AUDIO" => GameLocalization.Text("Giao diện / Âm thanh", "UI / Audio"),
            _ => GameLocalization.Text("Khác", "Other")
        };

        private static string GetLocalizedSeverityLabel(string code) => code switch
        {
            "CRITICAL" => GameLocalization.Text("Nghiêm trọng", "Critical"),
            "HIGH" => GameLocalization.Text("Cao", "High"),
            "MEDIUM" => GameLocalization.Text("Trung bình", "Medium"),
            _ => GameLocalization.Text("Thấp", "Low")
        };

        private GameObject CreateHorizontalRow(Transform parent, string name, float height, float spacing)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            HorizontalLayoutGroup hl = go.AddComponent<HorizontalLayoutGroup>();
            hl.spacing = spacing;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = true;
            hl.childForceExpandHeight = true;
            return go;
        }

        private (Button btn, Image bg) CreatePillButton(Transform parent, string label, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject($"Pill_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().flexibleWidth = 1f;
            Image bg = go.GetComponent<Image>();
            bg.color = new Color(0.09f, 0.13f, 0.20f, 1f);
            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0.32f, 0.38f, 0.48f, 0.38f);
            outline.effectDistance = new Vector2(1f, -1f);
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(onClick);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform tRt = txtGo.GetComponent<RectTransform>();
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = new Vector2(6f, 0f);
            tRt.offsetMax = new Vector2(-6f, 0f);
            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeFont != null) tmp.font = runtimeFont;
            tmp.text = label;
            tmp.fontSize = 12f;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 9.5f;
            tmp.fontSizeMax = 12.5f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.raycastTarget = false;
            return (btn, bg);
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

        private TMP_InputField CreateInputField(Transform parent, string placeholderText, int charLimit, float height, bool multiline)
        {
            GameObject go = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(TMP_InputField), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;

            Image bg = go.GetComponent<Image>();
            bg.color = new Color(0.018f, 0.022f, 0.034f, 1f);
            Outline outline = go.AddComponent<Outline>();
            outline.effectColor = new Color(0.42f, 0.48f, 0.58f, 0.42f);
            outline.effectDistance = new Vector2(1f, -1f);

            GameObject viewport = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            viewport.transform.SetParent(go.transform, false);
            RectTransform vpRt = viewport.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = new Vector2(10f, 6f);
            vpRt.offsetMax = new Vector2(-10f, -6f);

            GameObject phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI));
            phGo.transform.SetParent(viewport.transform, false);
            RectTransform phRt = phGo.GetComponent<RectTransform>();
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            phRt.offsetMin = Vector2.zero;
            phRt.offsetMax = Vector2.zero;
            TextMeshProUGUI phTmp = phGo.GetComponent<TextMeshProUGUI>();
            if (runtimeFont != null) phTmp.font = runtimeFont;
            phTmp.text = placeholderText;
            phTmp.fontSize = 13f;
            phTmp.color = new Color(0.45f, 0.56f, 0.68f, 0.75f);
            phTmp.alignment = multiline ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            phTmp.textWrappingMode = TextWrappingModes.Normal;

            GameObject txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(viewport.transform, false);
            RectTransform tRt = txtGo.GetComponent<RectTransform>();
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = Vector2.zero;
            tRt.offsetMax = Vector2.zero;
            TextMeshProUGUI txtTmp = txtGo.GetComponent<TextMeshProUGUI>();
            if (runtimeFont != null) txtTmp.font = runtimeFont;
            txtTmp.fontSize = 13.5f;
            txtTmp.color = Color.white;
            txtTmp.alignment = multiline ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            txtTmp.textWrappingMode = TextWrappingModes.Normal;

            TMP_InputField field = go.GetComponent<TMP_InputField>();
            field.textViewport = vpRt;
            field.textComponent = txtTmp;
            field.placeholder = phTmp;
            field.characterLimit = charLimit;
            field.lineType = multiline ? TMP_InputField.LineType.MultiLineNewline : TMP_InputField.LineType.SingleLine;
            Color idleBorder = new Color(0.42f, 0.48f, 0.58f, 0.42f);
            Color focusBorder = new Color(0.92f, 0.30f, 0.32f, 0.92f);
            field.onSelect.AddListener(_ => { if (outline != null) outline.effectColor = focusBorder; });
            field.onDeselect.AddListener(_ => { if (outline != null) outline.effectColor = idleBorder; });
            return field;
        }

        private Button CreateActionButton(Transform parent, string label, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 42f;
            le.preferredHeight = 42f;

            Image img = go.GetComponent<Image>();
            img.color = Color.white;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = bgColor;
            cb.highlightedColor = Color.Lerp(bgColor, new Color(0.92f, 0.30f, 0.32f, 1f), 0.28f);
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
            tmp.fontSize = 14.5f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;
            return btn;
        }
    }
}
