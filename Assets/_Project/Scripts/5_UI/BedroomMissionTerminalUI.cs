using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using TMPro;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Tactical Command Terminal UI displayed when interacting with the Apex-IV Holo-Console in Bedroom.
    /// Provides detailed storyline objectives, step-by-step game completion instructions (win conditions),
    /// survival guidance, and key bindings.
    /// </summary>
    public class BedroomMissionTerminalUI : MonoBehaviour
    {
        private static BedroomMissionTerminalUI instance;
        public static BedroomMissionTerminalUI Instance => instance;

        [Header("UI Root")]
        [SerializeField] private GameObject terminalPanel;

        [Header("References")]
        [SerializeField] private Button btnClose;
        [SerializeField] private TextMeshProUGUI headerStatusText;

        private PlayerController activePlayer;
        private Coroutine pulseCoroutine;
        private Vector3 terminalWorldPosition;
        private bool hasWorldAnchor;
        private int openedFrame = -1;
        private TheLastSignal.Core.GameLanguage? builtLanguage = null;

        public bool IsOpen => terminalPanel != null && terminalPanel.activeSelf;

        private void Awake()
        {
            if (instance != null && instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            EnsureUIHierarchy();
        }

        private void Update()
        {
            if (!IsOpen) return;
            if (Time.frameCount <= openedFrame) return;

            if (!SurvivorChatUI.IsTyping && !PauseMenuUI.IsPaused)
            {
                // Close on Escape or E key
                Keyboard kb = Keyboard.current;
                if (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.eKey.wasPressedThisFrame))
                {
                    CloseTerminal();
                    return;
                }
            }

            // Close if player moves too far away from the physical holo-terminal
            if (activePlayer != null && hasWorldAnchor)
            {
                float sqrDist = (activePlayer.transform.position - terminalWorldPosition).sqrMagnitude;
                if (sqrDist > 9.0f) // > 3 meters
                {
                    CloseTerminal();
                }
            }
        }

        private void OnDisable()
        {
            if (IsOpen)
            {
                CloseTerminal();
            }
        }

        public void OpenTerminal(PlayerController player)
        {
            Vector3 anchor = player != null ? player.transform.position : transform.position;
            OpenTerminal(player, anchor);
        }

        public void OpenTerminal(PlayerController player, Vector3 worldAnchor)
        {
            activePlayer = player;
            terminalWorldPosition = worldAnchor;
            hasWorldAnchor = true;
            openedFrame = Time.frameCount;
            EnsureUIHierarchy();

            if (activePlayer != null)
            {
                activePlayer.SetControlEnabled(false);
            }

            if (terminalPanel != null)
            {
                terminalPanel.SetActive(true);
                terminalPanel.transform.SetAsLastSibling();
                VietnameseUiFontUtility.EnsureValidFonts(terminalPanel);
            }

            GameAudioDirector.PlayTerminalOpen();

            if (pulseCoroutine != null) StopCoroutine(pulseCoroutine);
            pulseCoroutine = StartCoroutine(PulseStatusIndicator());
        }

        public void CloseTerminal()
        {
            bool wasOpen = IsOpen;
            if (terminalPanel != null)
            {
                terminalPanel.SetActive(false);
            }
            if (wasOpen)
            {
                GameAudioDirector.PlayTerminalClose();
            }

            if (pulseCoroutine != null)
            {
                StopCoroutine(pulseCoroutine);
                pulseCoroutine = null;
            }

            if (activePlayer != null && (TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying))
            {
                activePlayer.SetControlEnabled(true);
            }

            activePlayer = null;
            hasWorldAnchor = false;
        }

        private IEnumerator PulseStatusIndicator()
        {
            while (true)
            {
                if (headerStatusText != null)
                {
                    headerStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        "<color=#EF4444>[BÁO ĐỘNG ĐỎ]</color> THẤT THOÁT NĂNG LƯỢNG - THỰC THỂ KHÔNG XÁC ĐỊNH XÂM NHẬP TRẠM",
                        "<color=#EF4444>[RED ALERT]</color> POWER LOSS DETECTED - UNIDENTIFIED ENTITY BREACH");
                }
                yield return new WaitForSeconds(0.7f);
                if (headerStatusText != null)
                {
                    headerStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        "<color=#F59E0B>[CẢNH BÁO]</color> THẤT THOÁT NĂNG LƯỢNG - THỰC THỂ KHÔNG XÁC ĐỊNH XÂM NHẬP TRẠM",
                        "<color=#F59E0B>[WARNING]</color> POWER LOSS DETECTED - UNIDENTIFIED ENTITY BREACH");
                }
                yield return new WaitForSeconds(0.7f);
            }
        }

        public void EnsureUIHierarchy()
        {
            if (terminalPanel == null)
            {
                Transform existing = transform.Find("Apex_Terminal_Panel");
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

            builtLanguage = TheLastSignal.Core.GameLocalization.CurrentLanguage;
            BuildTerminalUI();
            BindExistingComponents();
        }

        private void BindExistingComponents()
        {
            if (terminalPanel == null) return;
            btnClose = terminalPanel.GetComponentInChildren<Button>(true);
            if (btnClose != null)
            {
                btnClose.onClick.RemoveListener(CloseTerminal);
                btnClose.onClick.AddListener(CloseTerminal);
            }
            var texts = terminalPanel.GetComponentsInChildren<TextMeshProUGUI>(true);
            foreach (var t in texts)
            {
                if (t.name == "Text_HeaderStatus") headerStatusText = t;
            }
            VietnameseUiFontUtility.EnsureValidFonts(terminalPanel);
        }

        private void BuildTerminalUI()
        {
            Canvas parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas == null)
            {
                Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsSortMode.None);
                foreach (Canvas c in canvases)
                {
                    if (c.name.Contains("HUD"))
                    {
                        parentCanvas = c;
                        break;
                    }
                }
                if (parentCanvas == null && canvases.Length > 0)
                {
                    parentCanvas = canvases[0];
                }
            }

            if (parentCanvas == null) return;

            // 1. Root Modal Panel
            GameObject panelGo = new GameObject("Apex_Terminal_Panel");
            panelGo.layer = 5;
            panelGo.transform.SetParent(parentCanvas.transform, false);
            terminalPanel = panelGo;

            RectTransform rtPanel = panelGo.AddComponent<RectTransform>();
            rtPanel.anchorMin = new Vector2(0.5f, 0.5f);
            rtPanel.anchorMax = new Vector2(0.5f, 0.5f);
            rtPanel.pivot = new Vector2(0.5f, 0.5f);
            rtPanel.sizeDelta = new Vector2(1280, 720);

            // Dark semi-transparent sci-fi backdrop
            Image panelImg = panelGo.AddComponent<Image>();
            panelImg.color = new Color(0.04f, 0.07f, 0.11f, 0.95f);

            // Subtle border outline
            Outline outline = panelGo.AddComponent<Outline>();
            outline.effectColor = new Color(0.22f, 0.74f, 0.97f, 0.5f);
            outline.effectDistance = new Vector2(2, -2);

            // 2. Header Bar
            GameObject headerTitle = CreateText(panelGo.transform, "Text_MainTitle",
                TheLastSignal.Core.GameLocalization.Text(
                    "TRẠM CHỈ HUY CHIẾN LƯỢC APEX-IV // USS AETHELWULF",
                    "APEX-IV STRATEGIC COMMAND TERMINAL // USS AETHELWULF"),
                new Vector2(0, 315), new Vector2(1200, 36), 22, FontStyles.Bold, new Color(0.22f, 0.74f, 0.97f, 1f));

            GameObject statusGo = CreateText(panelGo.transform, "Text_HeaderStatus",
                TheLastSignal.Core.GameLocalization.Text(
                    "<color=#EF4444>[BÁO ĐỘNG ĐỎ]</color> THẤT THOÁT NĂNG LƯỢNG - THỰC THỂ KHÔNG XÁC ĐỊNH XÂM NHẬP TRẠM",
                    "<color=#EF4444>[RED ALERT]</color> POWER LOSS DETECTED - UNIDENTIFIED ENTITY BREACH"),
                new Vector2(0, 280), new Vector2(1200, 26), 15, FontStyles.Bold, new Color(0.96f, 0.62f, 0.04f, 1f));
            headerStatusText = statusGo.GetComponent<TextMeshProUGUI>();

            // Divider Line
            CreateDivider(panelGo.transform, new Vector2(0, 260), 1200, new Color(0.15f, 0.28f, 0.42f, 0.8f));

            // 3. Left Section: Game Objectives & Win Condition
            GameObject leftContainer = new GameObject("Section_Objectives");
            leftContainer.layer = 5;
            leftContainer.transform.SetParent(panelGo.transform, false);
            RectTransform rtLeft = leftContainer.AddComponent<RectTransform>();
            rtLeft.anchorMin = new Vector2(0.5f, 0.5f);
            rtLeft.anchorMax = new Vector2(0.5f, 0.5f);
            rtLeft.pivot = new Vector2(0.5f, 0.5f);
            rtLeft.anchoredPosition = new Vector2(-305, 0);
            rtLeft.sizeDelta = new Vector2(590, 480);

            CreateText(leftContainer.transform, "Title_Objectives",
                TheLastSignal.Core.GameLocalization.Text(
                    "// QUY TRÌNH THOÁT HIỂM & ĐIỀU KIỆN THẮNG",
                    "// EVACUATION PROTOCOL & WIN CONDITIONS"),
                new Vector2(0, 215), new Vector2(580, 34), 15, FontStyles.Bold, new Color(0.38f, 0.85f, 0.98f, 1f), TextAlignmentOptions.Left);

            string objectivesContent = TheLastSignal.Core.GameLocalization.Text(
                "<color=#22C55E><b>MỤC TIÊU SỐNG CÒN: SỬA TRẠM, KÍCH HOẠT LÒ PHẢN ỨNG & THOÁT HIỂM</b></color>\n\n" +
                "<b>1. SỬA CHỮA TRẠM MÁY & LƯỚI ĐIỆN (NODE A / NODE B / KHÍ ÁP):</b>\n" +
                "- Phối hợp các khu vực, cấp đèn an toàn và sửa đủ số trạm quy định.\n" +
                "- Khôi phục nút đèn an toàn tại các Trạm Phụ (Substation) khi mất điện khẩn cấp.\n\n" +
                "<b>2. KÍCH HOẠT LÒ PHẢN ỨNG (SUBLEVEL):</b>\n" +
                "- Tiến xuống tầng dưới (SubLevel) qua Khoang Hàng & Trạm Phụ tới buồng Lò Phản Ứng.\n" +
                "- Khi đã sửa đủ số trạm, gạt cần điều khiển chính để mở cửa thoát hiểm.\n" +
                "- <color=#EF4444><b>CẢNH BÁO:</b> Kích hoạt Lò Phản Ứng sẽ bắt đầu đếm ngược quá tải phát nổ!</color>\n\n" +
                "<b>3. RÚT VỀ KHU AN TOÀN (PHÒNG NGỦ / KHÍ ÁP) -> CHIẾN THẮNG:</b>\n" +
                "- Cửa thoát hiểm mở tại vùng sơ tán Phòng An Toàn / Khoang Khí Áp.\n" +
                "- Chạy về điểm tập kết trước khi đồng hồ đếm ngược chạm mức 0!",
                "<color=#22C55E><b>SURVIVAL OBJECTIVE: ACTIVATE REACTOR CORE & EXTRACT TO SAFE ROOM</b></color>\n\n" +
                "<b>1. REPAIR STATIONS & POWER GRID (NODE A / NODE B / AIRLOCK):</b>\n" +
                "- Coordinate across sectors, power Safe Lights, and repair required stations.\n" +
                "- Restore Safe-Light Junctions at Substations during emergency blackouts.\n\n" +
                "<b>2. ACTIVATE REACTOR CORE (SUBLEVEL):</b>\n" +
                "- Descend to SubLevel via Cargo & Relay into the Reactor Core chamber.\n" +
                "- Pull the main Reactor Core lever once repairs reach quota to open exits.\n" +
                "- <color=#EF4444><b>WARNING:</b> Activation starts the Reactor Meltdown countdown!</color>\n\n" +
                "<b>3. EXTRACT TO SAFE ROOM (BEDROOM EXIT ZONE) -> VICTORY:</b>\n" +
                "- Evacuation exits unlock at the Safe Room / Airlock extraction zones.\n" +
                "- Reach extraction before the meltdown timer hits zero!");

            CreateText(leftContainer.transform, "Text_ObjectivesBody",
                objectivesContent,
                new Vector2(0, -10), new Vector2(580, 410), 13.5f, FontStyles.Normal, new Color(0.85f, 0.90f, 0.95f, 1f), TextAlignmentOptions.TopLeft);

            // 4. Right Section: Survival Instructions & Controls
            GameObject rightContainer = new GameObject("Section_Survival");
            rightContainer.layer = 5;
            rightContainer.transform.SetParent(panelGo.transform, false);
            RectTransform rtRight = rightContainer.AddComponent<RectTransform>();
            rtRight.anchorMin = new Vector2(0.5f, 0.5f);
            rtRight.anchorMax = new Vector2(0.5f, 0.5f);
            rtRight.pivot = new Vector2(0.5f, 0.5f);
            rtRight.anchoredPosition = new Vector2(305, 0);
            rtRight.sizeDelta = new Vector2(590, 480);

            CreateText(rightContainer.transform, "Title_Survival",
                TheLastSignal.Core.GameLocalization.Text(
                    "// HƯỚNG DẪN SINH TỒN & PHÍM ĐIỀU KHIỂN",
                    "// SURVIVAL PROTOCOL & KEYBINDINGS"),
                new Vector2(0, 215), new Vector2(580, 34), 15, FontStyles.Bold, new Color(0.96f, 0.62f, 0.04f, 1f), TextAlignmentOptions.Left);

            string survivalContent = TheLastSignal.Core.GameLocalization.Text(
                "<b>BẢNG PHÍM ĐIỀU KHIỂN:</b>\n" +
                "- <b>[W / A / S / D]</b>: Di chuyển nhân vật\n" +
                "- <b>[Shift (Giữ)]</b>: Chạy nước rút\n" +
                "- <b>[F]</b>: Bật / Tắt Đèn pin\n" +
                "- <b>[E]</b>: Tương tác thiết bị / Bảng điều khiển / Mở cửa\n" +
                "- <b>[ESC] hoặc [E]</b>: Đóng giao diện chỉ huy này\n\n" +
                "<b>QUY TẮC SỐNG CÒN TRONG BÓNG TỐI:</b>\n" +
                "- <color=#F87171><b>THỰC THỂ BÓNG TỐI (THE SHADE):</b></color> Sinh vật lạ săn mồi trong bóng tối. Tuyệt đối không đối đầu đơn độc nơi tối tăm!\n" +
                "- <b>ÁNH SÁNG LÀ LÁ CHẮN:</b> Đèn trần an toàn giúp làm lộ diện và làm chậm Thực Thể. Luôn để ý pin đèn pin.\n" +
                "- <b>LỘ TRÌNH TRẠM VŨ TRỤ:</b>\n" +
                "  <color=#67E8F9>Phòng Ngủ -> Node A -> Khí Áp -> Kho Hàng -> Node C -> Trạm Phụ -> Lò Phản Ứng -> Rút về Khu An Toàn</color>",
                "<b>CONTROLS REFERENCE:</b>\n" +
                "- <b>[W / A / S / D]</b>: Move character\n" +
                "- <b>[Shift (Hold)]</b>: Sprint\n" +
                "- <b>[F]</b>: Toggle Flashlight\n" +
                "- <b>[E]</b>: Interact with consoles / terminals / doors\n" +
                "- <b>[ESC] or [E]</b>: Close this Command Terminal\n\n" +
                "<b>DARKNESS SURVIVAL RULES:</b>\n" +
                "- <color=#F87171><b>THE SHADE:</b></color> Stalks prey in total darkness. Never confront it alone in the dark!\n" +
                "- <b>LIGHT IS WEAPONIZED SAFETY:</b> Bright ceiling Safe Lights expose and slow The Shade. Watch your flashlight battery.\n" +
                "- <b>STATION ROUTE:</b>\n" +
                "  <color=#67E8F9>Bedroom -> Node A -> Airlock -> Cargo -> Node C -> Relay -> Reactor Core -> Extract back to Safe Room</color>");

            CreateText(rightContainer.transform, "Text_SurvivalBody",
                survivalContent,
                new Vector2(0, -10), new Vector2(580, 410), 13.5f, FontStyles.Normal, new Color(0.85f, 0.90f, 0.95f, 1f), TextAlignmentOptions.TopLeft);

            // Divider Line
            CreateDivider(panelGo.transform, new Vector2(0, -250), 1200, new Color(0.15f, 0.28f, 0.42f, 0.8f));

            // 5. Bottom Close Button
            btnClose = CreateButton(panelGo.transform, "Btn_CloseTerminal",
                TheLastSignal.Core.GameLocalization.Text(
                    "[ESC] / [E] ĐÓNG BẢNG CHỈ HUY & TIẾP TỤC SỨ MỆNH",
                    "[ESC] / [E] CLOSE COMMAND TERMINAL & CONTINUE"),
                new Vector2(0, -290), new Vector2(560, 45), new Color(0.10f, 0.35f, 0.48f, 1f));
            btnClose.onClick.AddListener(CloseTerminal);

            panelGo.SetActive(false);
        }

        private GameObject CreateText(Transform parent, string name, string content, Vector2 pos, Vector2 size, float fontSize, FontStyles style, Color color, TextAlignmentOptions alignment = TextAlignmentOptions.Center)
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
            tmp.text = content;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.textWrappingMode = TextWrappingModes.Normal;

            return go;
        }

        private void CreateDivider(Transform parent, Vector2 pos, float width, Color color)
        {
            GameObject go = new GameObject("Divider");
            go.layer = 5;
            go.transform.SetParent(parent, false);

            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(width, 2);

            Image img = go.AddComponent<Image>();
            img.color = color;
        }

        private Button CreateButton(Transform parent, string name, string label, Vector2 pos, Vector2 size, Color baseCol)
        {
            GameObject go = new GameObject(name);
            go.layer = 5;
            go.transform.SetParent(parent, false);

            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            Image img = go.AddComponent<Image>();
            img.color = baseCol;

            Button btn = go.AddComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = baseCol;
            cb.highlightedColor = new Color(baseCol.r + 0.15f, baseCol.g + 0.15f, baseCol.b + 0.15f, 1f);
            cb.pressedColor = new Color(baseCol.r - 0.08f, baseCol.g - 0.08f, baseCol.b - 0.08f, 1f);
            cb.selectedColor = cb.normalColor;
            btn.colors = cb;

            CreateText(go.transform, "Text_Label", label, Vector2.zero, size, 15, FontStyles.Bold, new Color(0.95f, 0.98f, 1f, 1f));

            return btn;
        }
    }
}
