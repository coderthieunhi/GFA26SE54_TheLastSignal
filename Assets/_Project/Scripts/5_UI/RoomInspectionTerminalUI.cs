using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Retro CRT surveillance and power grid terminal UI.
    /// Shows live camera feed of the inspected room and biometric/monster threat readouts.
    /// </summary>
    public class RoomInspectionTerminalUI : MonoBehaviour
    {
        [Header("UI Roots")]
        [SerializeField] private GameObject terminalPanel;
        [SerializeField] private RawImage cameraFeedImage;

        [Header("Readout Texts")]
        [SerializeField] private TextMeshProUGUI headerText;
        [SerializeField] private TextMeshProUGUI camIdText;
        [SerializeField] private TextMeshProUGUI sectorInfoText;
        [SerializeField] private TextMeshProUGUI personnelText;
        [SerializeField] private TextMeshProUGUI threatStatusText;
        [SerializeField] private TextMeshProUGUI liveIndicatorText;

        [Header("Sector Buttons")]
        [SerializeField] private Button btnNorth;
        [SerializeField] private Button btnWest;
        [SerializeField] private Button btnEast;
        [SerializeField] private Button btnSouth;
        [SerializeField] private Button btnClose;

        private RoomInspectionConsole console;
        private Coroutine blinkCoroutine;
        private RenderTexture cachedRenderTexture;
        private TheLastSignal.Core.GameLanguage? builtLanguage = null;

        public bool IsVisible => terminalPanel != null && terminalPanel.activeSelf;

        private void Awake()
        {
            EnsureUIHierarchy();
        }

        public void Initialize(RoomInspectionConsole consoleRef, RenderTexture rt)
        {
            console = consoleRef;
            cachedRenderTexture = rt;

            EnsureUIHierarchy();

            if (cameraFeedImage != null && rt != null)
            {
                cameraFeedImage.texture = rt;
            }

            // Hook up buttons
            if (btnNorth != null) { btnNorth.onClick.RemoveAllListeners(); btnNorth.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.North_CrewQuarters); }); }
            if (btnWest != null) { btnWest.onClick.RemoveAllListeners(); btnWest.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.West_MedBay); }); }
            if (btnEast != null) { btnEast.onClick.RemoveAllListeners(); btnEast.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.East_ConsoleAlpha); }); }
            if (btnSouth != null) { btnSouth.onClick.RemoveAllListeners(); btnSouth.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.South_Airlock); }); }
            if (btnClose != null) { btnClose.onClick.RemoveAllListeners(); btnClose.onClick.AddListener(() => console.CloseTerminal()); }
        }

        private bool wasMonsterDetected = false;

        public void Show()
        {
            if (terminalPanel != null && (!builtLanguage.HasValue || builtLanguage.Value != TheLastSignal.Core.GameLocalization.CurrentLanguage))
            {
                terminalPanel.SetActive(false);
                Destroy(terminalPanel);
                terminalPanel = null;
                EnsureUIHierarchy();
                if (console != null)
                {
                    if (btnNorth != null) { btnNorth.onClick.RemoveAllListeners(); btnNorth.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.North_CrewQuarters); }); }
                    if (btnWest != null) { btnWest.onClick.RemoveAllListeners(); btnWest.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.West_MedBay); }); }
                    if (btnEast != null) { btnEast.onClick.RemoveAllListeners(); btnEast.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.East_ConsoleAlpha); }); }
                    if (btnSouth != null) { btnSouth.onClick.RemoveAllListeners(); btnSouth.onClick.AddListener(() => { GameAudioDirector.PlayTerminalSwitch(); console.InspectSector(RoomSector.South_Airlock); }); }
                    if (btnClose != null) { btnClose.onClick.RemoveAllListeners(); btnClose.onClick.AddListener(() => console.CloseTerminal()); }
                    if (cameraFeedImage != null && cachedRenderTexture != null) cameraFeedImage.texture = cachedRenderTexture;
                }
            }
            wasMonsterDetected = false;
            if (terminalPanel != null)
            {
                terminalPanel.SetActive(true);
                terminalPanel.transform.SetAsLastSibling();
                VietnameseUiFontUtility.EnsureValidFonts(terminalPanel);
            }

            GameAudioDirector.PlayTerminalOpen();

            if (blinkCoroutine != null) StopCoroutine(blinkCoroutine);
            blinkCoroutine = StartCoroutine(BlinkLiveIndicator());
        }

        public void Hide()
        {
            bool wasVisible = IsVisible;
            wasMonsterDetected = false;
            if (terminalPanel != null)
            {
                terminalPanel.SetActive(false);
            }
            if (wasVisible)
            {
                GameAudioDirector.PlayTerminalClose();
            }

            if (blinkCoroutine != null)
            {
                StopCoroutine(blinkCoroutine);
                blinkCoroutine = null;
            }
        }

        private static string LocalizeSectorCode(string sectorCode)
        {
            if (string.IsNullOrEmpty(sectorCode)) return string.Empty;
            return sectorCode
                .Replace("SECTOR", "KHU")
                .Replace("NORTH", "BẮC")
                .Replace("WEST", "TÂY")
                .Replace("EAST", "ĐÔNG")
                .Replace("SOUTH", "NAM");
        }

        public void UpdateFeed(SectorData sectorData, bool monsterDetected, string monsterInfo, int crewCount)
        {
            if (camIdText != null)
            {
                camIdText.text = TheLastSignal.Core.GameLocalization.Text(
                    $"CAM TRỰC TIẾP: {LocalizeSectorCode(sectorData.sectorCode)}",
                    $"LIVE CAM: {sectorData.sectorCode}");
            }

            if (sectorInfoText != null)
            {
                string sectorTitle = sectorData.GetLocalizedDisplayName().ToUpper();
                sectorInfoText.text = TheLastSignal.Core.GameLocalization.Text(
                    $"KHU VỰC: <color=#66DDFF>{sectorTitle}</color> | CẤP ĐIỆN: <color=#FFDD44>NGUỒN PHỤ [100%]</color>",
                    $"SECTOR: <color=#66DDFF>{sectorTitle}</color> | POWER: <color=#FFDD44>AUX OVERRIDE [100%]</color>");
            }

            if (personnelText != null)
            {
                if (crewCount > 0)
                {
                    personnelText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"NHÂN SỰ PHÁT HIỆN: <color=#55FF88>{crewCount} THÀNH VIÊN ĐANG Ở TRONG PHÒNG</color>",
                        $"PERSONNEL DETECTED: <color=#55FF88>{crewCount} CREW INSIDE SECTOR</color>");
                }
                else
                {
                    personnelText.text = TheLastSignal.Core.GameLocalization.Text(
                        "NHÂN SỰ PHÁT HIỆN: <color=#AAAAAA>0 (PHÒNG TRỐNG)</color>",
                        "PERSONNEL DETECTED: <color=#AAAAAA>0 (SECTOR CLEAR)</color>");
                }
            }

            if (threatStatusText != null)
            {
                if (monsterDetected)
                {
                    threatStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"<color=#FF2222>[!] CẢNH BÁO NGUY HIỂM: PHÁT HIỆN THỰC THỂ LẠ ({monsterInfo.ToUpper()})!</color>",
                        $"<color=#FF2222>[!] DANGER ALERT: HOSTILE ENTITY DETECTED ({monsterInfo.ToUpper()})!</color>");
                }
                else
                {
                    threatStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        "<color=#22FF66>[*] TÌNH TRẠNG: AN TOÀN - KHÔNG PHÁT HIỆN MỐI ĐE DỌA</color>",
                        "<color=#22FF66>[*] STATUS: SAFE - NO HOSTILE THREATS DETECTED</color>");
                }
            }

            if (monsterDetected && !wasMonsterDetected)
            {
                GameAudioDirector.PlayTerminalThreatAlert();
            }
            wasMonsterDetected = monsterDetected;

            UpdateButtonVisuals(sectorData.sector);
        }

        private void UpdateButtonVisuals(RoomSector activeSector)
        {
            SetButtonHighlight(btnNorth, activeSector == RoomSector.North_CrewQuarters);
            SetButtonHighlight(btnWest, activeSector == RoomSector.West_MedBay);
            SetButtonHighlight(btnEast, activeSector == RoomSector.East_ConsoleAlpha);
            SetButtonHighlight(btnSouth, activeSector == RoomSector.South_Airlock);
        }

        private void SetButtonHighlight(Button btn, bool isActive)
        {
            if (btn == null) return;
            var cb = btn.colors;
            Color baseColor = isActive ? new Color(0.1f, 0.45f, 0.6f, 1f) : new Color(0.12f, 0.16f, 0.22f, 1f);
            cb.normalColor = baseColor;
            cb.selectedColor = baseColor;
            btn.colors = cb;

            var txt = btn.GetComponentInChildren<TextMeshProUGUI>();
            if (txt != null)
            {
                txt.color = isActive ? new Color(0.4f, 1f, 0.9f, 1f) : new Color(0.75f, 0.8f, 0.88f, 1f);
            }
        }

        private IEnumerator BlinkLiveIndicator()
        {
            while (true)
            {
                if (liveIndicatorText != null)
                {
                    liveIndicatorText.text = TheLastSignal.Core.GameLocalization.Text(
                        "<color=#22FF44>[*] ĐANG PHÁT</color> 24FPS",
                        "<color=#22FF44>[*] LIVE FEED</color> 24FPS");
                }
                yield return new WaitForSeconds(0.6f);
                if (liveIndicatorText != null)
                {
                    liveIndicatorText.text = TheLastSignal.Core.GameLocalization.Text(
                        "<color=#116622>[ ] ĐANG PHÁT</color> 24FPS",
                        "<color=#116622>[ ] LIVE FEED</color> 24FPS");
                }
                yield return new WaitForSeconds(0.6f);
            }
        }

        public void EnsureUIHierarchy()
        {
            if (terminalPanel == null)
            {
                // Search under own transform or parent canvas
                Transform existing = transform.Find("Terminal_Panel");
                if (existing == null)
                {
                    Canvas parentCanvas = GetComponentInParent<Canvas>();
                    if (parentCanvas == null) parentCanvas = FindAnyObjectByType<Canvas>();
                    if (parentCanvas != null)
                    {
                        existing = parentCanvas.transform.Find("Terminal_Panel");
                    }
                }
                if (existing != null)
                {
                    terminalPanel = existing.gameObject;
                }
            }

            if (terminalPanel != null)
            {
                if (!builtLanguage.HasValue || builtLanguage.Value != TheLastSignal.Core.GameLocalization.CurrentLanguage)
                {
                    terminalPanel.SetActive(false);
                    Destroy(terminalPanel);
                    terminalPanel = null;
                }
                else
                {
                    BindExistingComponents();
                    return;
                }
            }

            // Build dynamic retro UI hierarchy
            BuildTerminalHierarchy();
        }

        private void BindExistingComponents()
        {
            if (terminalPanel == null) return;
            cameraFeedImage = terminalPanel.GetComponentInChildren<RawImage>(true);

            var texts = terminalPanel.GetComponentsInChildren<TextMeshProUGUI>(true);
            foreach (var t in texts)
            {
                if (t.name == "Text_Header") headerText = t;
                else if (t.name == "Text_CamId") camIdText = t;
                else if (t.name == "Text_SectorInfo") sectorInfoText = t;
                else if (t.name == "Text_Personnel") personnelText = t;
                else if (t.name == "Text_ThreatStatus") threatStatusText = t;
                else if (t.name == "Text_LiveIndicator") liveIndicatorText = t;
            }

            var buttons = terminalPanel.GetComponentsInChildren<Button>(true);
            foreach (var b in buttons)
            {
                if (b.name == "Btn_North") btnNorth = b;
                else if (b.name == "Btn_West") btnWest = b;
                else if (b.name == "Btn_East") btnEast = b;
                else if (b.name == "Btn_South") btnSouth = b;
                else if (b.name == "Btn_Close") btnClose = b;
            }
        }

        public void BuildTerminalHierarchy()
        {
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas == null)
            {
                parentCanvas = FindAnyObjectByType<Canvas>();
            }

            if (parentCanvas == null) return;

            // 1. Root Panel (must live inside Canvas so UI renders cleanly even if this component is standalone)
            builtLanguage = TheLastSignal.Core.GameLocalization.CurrentLanguage;
            GameObject panelGo = new GameObject("Terminal_Panel");
            panelGo.layer = 5;
            panelGo.transform.SetParent(parentCanvas.transform, false);
            terminalPanel = panelGo;

            RectTransform rtPanel = panelGo.AddComponent<RectTransform>();
            rtPanel.anchorMin = new Vector2(0.5f, 0.5f);
            rtPanel.anchorMax = new Vector2(0.5f, 0.5f);
            rtPanel.pivot = new Vector2(0.5f, 0.5f);
            rtPanel.sizeDelta = new Vector2(1340, 780);

            Image panelImg = panelGo.AddComponent<Image>();
            panelImg.color = new Color(0.05f, 0.08f, 0.12f, 0.96f);

            // 2. Header Bar
            GameObject headerGo = CreateTextObject(panelGo.transform, "Text_Header", 
                TheLastSignal.Core.GameLocalization.Text(
                    "[ BẢNG ĐIỀU KHIỂN LƯỚI ĐIỆN & HỆ THỐNG GIÁM SÁT NODE A ]",
                    "[ NODE A POWER GRID & SURVEILLANCE CONSOLE ]"), 
                new Vector2(0, 350), new Vector2(1280, 50), 22, FontStyles.Bold, new Color(0.3f, 0.9f, 1f, 1f));
            headerText = headerGo.GetComponent<TextMeshProUGUI>();

            // 3. Left Panel (Control Buttons)
            GameObject leftPanelGo = new GameObject("Left_Controls");
            leftPanelGo.transform.SetParent(panelGo.transform, false);
            RectTransform rtLeft = leftPanelGo.AddComponent<RectTransform>();
            rtLeft.anchorMin = new Vector2(0.5f, 0.5f);
            rtLeft.anchorMax = new Vector2(0.5f, 0.5f);
            rtLeft.pivot = new Vector2(0.5f, 0.5f);
            rtLeft.anchoredPosition = new Vector2(-420, -10);
            rtLeft.sizeDelta = new Vector2(440, 660);

            CreateTextObject(leftPanelGo.transform, "Title_Left", TheLastSignal.Core.GameLocalization.Text(
                    "CHỌN KHU VỰC CẤP ĐIỆN & CAMERA:",
                    "SELECT SECTOR FOR POWER & CAMERA FEED:"),
                new Vector2(0, 270), new Vector2(420, 40), 16, FontStyles.Bold, new Color(0.9f, 0.85f, 0.4f, 1f));

            btnNorth = CreateButton(leftPanelGo.transform, "Btn_North", TheLastSignal.Core.GameLocalization.Text("[1] BẮC: KHU THỦY THỦ", "[1] NORTH: CREW QUARTERS"), new Vector2(0, 180), new Vector2(400, 65));
            btnWest = CreateButton(leftPanelGo.transform, "Btn_West", TheLastSignal.Core.GameLocalization.Text("[2] TÂY: PHÒNG Y TẾ", "[2] WEST: MED BAY"), new Vector2(0, 95), new Vector2(400, 65));
            btnEast = CreateButton(leftPanelGo.transform, "Btn_East", TheLastSignal.Core.GameLocalization.Text("[3] ĐÔNG: TRẠM ĐIỀU KHIỂN ALPHA", "[3] EAST: CONSOLE ALPHA"), new Vector2(0, 10), new Vector2(400, 65));
            btnSouth = CreateButton(leftPanelGo.transform, "Btn_South", TheLastSignal.Core.GameLocalization.Text("[4] NAM: KHOANG KHÍ ÁP", "[4] SOUTH: AIR LOCK"), new Vector2(0, -75), new Vector2(400, 65));

            CreateTextObject(leftPanelGo.transform, "Text_Shortcuts", 
                TheLastSignal.Core.GameLocalization.Text(
                    "- Phím tắt: [1] [2] [3] [4] để chọn phòng\n- Bấm [ESC] hoặc [E] để thoát về nhân vật",
                    "- Hotkeys: [1] [2] [3] [4] to inspect room\n- Press [ESC] or [E] to exit terminal"), 
                new Vector2(0, -165), new Vector2(400, 55), 14, FontStyles.Italic, new Color(0.7f, 0.75f, 0.8f, 1f));

            btnClose = CreateButton(leftPanelGo.transform, "Btn_Close", TheLastSignal.Core.GameLocalization.Text("[ESC] ĐÓNG BẢNG ĐIỀU KHIỂN", "[ESC] CLOSE CONSOLE"), new Vector2(0, -250), new Vector2(400, 65), new Color(0.45f, 0.15f, 0.15f, 1f));

            // 4. Right Panel (Monitor Feed & Diagnostics)
            GameObject rightPanelGo = new GameObject("Right_Monitor");
            rightPanelGo.transform.SetParent(panelGo.transform, false);
            RectTransform rtRight = rightPanelGo.AddComponent<RectTransform>();
            rtRight.anchorMin = new Vector2(0.5f, 0.5f);
            rtRight.anchorMax = new Vector2(0.5f, 0.5f);
            rtRight.pivot = new Vector2(0.5f, 0.5f);
            rtRight.anchoredPosition = new Vector2(230, -10);
            rtRight.sizeDelta = new Vector2(800, 660);

            // Monitor Frame
            GameObject frameGo = new GameObject("Monitor_Frame");
            frameGo.transform.SetParent(rightPanelGo.transform, false);
            RectTransform rtFrame = frameGo.AddComponent<RectTransform>();
            rtFrame.anchoredPosition = new Vector2(0, 80);
            rtFrame.sizeDelta = new Vector2(740, 480);
            Image frameImg = frameGo.AddComponent<Image>();
            frameImg.color = new Color(0.02f, 0.04f, 0.06f, 1f);

            // Monitor RawImage (Camera Feed)
            GameObject feedGo = new GameObject("Camera_Feed_Image");
            feedGo.transform.SetParent(frameGo.transform, false);
            RectTransform rtFeed = feedGo.AddComponent<RectTransform>();
            rtFeed.anchoredPosition = Vector2.zero;
            rtFeed.sizeDelta = new Vector2(720, 460);
            cameraFeedImage = feedGo.AddComponent<RawImage>();
            cameraFeedImage.color = Color.white;

            // Overlays on Monitor
            GameObject liveGo = CreateTextObject(frameGo.transform, "Text_LiveIndicator",
                TheLastSignal.Core.GameLocalization.Text("[*] ĐANG PHÁT 24FPS", "[*] LIVE FEED 24FPS"),
                new Vector2(-230, 205), new Vector2(240, 30), 14, FontStyles.Bold, new Color(0.2f, 1f, 0.4f, 1f));
            liveIndicatorText = liveGo.GetComponent<TextMeshProUGUI>();

            GameObject camIdGo = CreateTextObject(frameGo.transform, "Text_CamId",
                TheLastSignal.Core.GameLocalization.Text("CAM TRỰC TIẾP: KHU 01 - BẮC", "LIVE CAM: SECTOR 01 - NORTH"),
                new Vector2(200, 205), new Vector2(300, 30), 14, FontStyles.Bold, new Color(0.4f, 0.9f, 1f, 1f));
            camIdText = camIdGo.GetComponent<TextMeshProUGUI>();

            // Diagnostics Box below monitor
            GameObject diagBoxGo = new GameObject("Diag_Box");
            diagBoxGo.transform.SetParent(rightPanelGo.transform, false);
            RectTransform rtDiag = diagBoxGo.AddComponent<RectTransform>();
            rtDiag.anchoredPosition = new Vector2(0, -220);
            rtDiag.sizeDelta = new Vector2(740, 100);
            Image diagImg = diagBoxGo.AddComponent<Image>();
            diagImg.color = new Color(0.04f, 0.07f, 0.1f, 0.9f);

            GameObject infoGo = CreateTextObject(diagBoxGo.transform, "Text_SectorInfo", TheLastSignal.Core.GameLocalization.Text("KHU VỰC: KHU THỦY THỦ | CẤP ĐIỆN: NGUỒN PHỤ", "SECTOR: CREW QUARTERS | POWER: AUX OVERRIDE"),
                new Vector2(0, 28), new Vector2(700, 25), 15, FontStyles.Bold, Color.white);
            sectorInfoText = infoGo.GetComponent<TextMeshProUGUI>();

            GameObject personGo = CreateTextObject(diagBoxGo.transform, "Text_Personnel", TheLastSignal.Core.GameLocalization.Text("NHÂN SỰ PHÁT HIỆN: 0 (PHÒNG TRỐNG)", "PERSONNEL DETECTED: 0 (SECTOR CLEAR)"),
                new Vector2(0, 2), new Vector2(700, 25), 14, FontStyles.Normal, new Color(0.8f, 0.85f, 0.9f, 1f));
            personnelText = personGo.GetComponent<TextMeshProUGUI>();

            GameObject threatGo = CreateTextObject(diagBoxGo.transform, "Text_ThreatStatus", TheLastSignal.Core.GameLocalization.Text("[*] TÌNH TRẠNG: AN TOÀN - KHÔNG PHÁT HIỆN MỐI ĐE DỌA", "[*] STATUS: SAFE - NO HOSTILE THREATS DETECTED"),
                new Vector2(0, -24), new Vector2(700, 25), 16, FontStyles.Bold, new Color(0.2f, 1f, 0.4f, 1f));
            threatStatusText = threatGo.GetComponent<TextMeshProUGUI>();

            panelGo.SetActive(false);
        }

        private GameObject CreateTextObject(Transform parent, string name, string text, Vector2 pos, Vector2 size, float fontSize, FontStyles style, Color color)
        {
            GameObject go = new GameObject(name);
            go.layer = 5;
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset sharedFont = VietnameseUiFontUtility.GetSharedFont();
            if (sharedFont != null) tmp.font = sharedFont;
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;

            return go;
        }

        private Button CreateButton(Transform parent, string name, string label, Vector2 pos, Vector2 size, Color? normalCol = null)
        {
            GameObject go = new GameObject(name);
            go.layer = 5;
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = normalCol ?? new Color(0.12f, 0.16f, 0.22f, 1f);

            Button btn = go.AddComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = normalCol ?? new Color(0.12f, 0.16f, 0.22f, 1f);
            cb.highlightedColor = new Color(0.2f, 0.35f, 0.5f, 1f);
            cb.pressedColor = new Color(0.08f, 0.25f, 0.4f, 1f);
            cb.selectedColor = cb.normalColor;
            btn.colors = cb;

            CreateTextObject(go.transform, "Text_Label", label, Vector2.zero, size, 16, FontStyles.Bold, new Color(0.85f, 0.9f, 0.95f, 1f));

            return btn;
        }
    }
}
