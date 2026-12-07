using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Intuitive schematic junction panel for Node B (Prop_NodeB_Center_Pedestal).
    /// Lets players visually inspect which cardinal corridor currently has power,
    /// check remaining fuse durability, and click a direction directly to shunt power.
    /// </summary>
    public class NodeBPowerControlUI : MonoBehaviour
    {
        public static NodeBPowerControlUI Instance { get; private set; }

        private const float RouteSwitchDuration = 1.4f;
        private const float BlackoutResetDuration = 4.0f;

        private GameObject panelRoot;
        private TextMeshProUGUI subtitleText;
        private TextMeshProUGUI coreTitleText;
        private TextMeshProUGUI coreSubText;
        private Image coreBoxImage;

        private Button btnNorth;
        private Button btnSouth;
        private Button btnWest;
        private Button btnEast;
        private TextMeshProUGUI txtNorthState;
        private TextMeshProUGUI txtSouthState;
        private TextMeshProUGUI txtWestState;
        private TextMeshProUGUI txtEastState;

        private Button btnBlackoutReset;
        private TextMeshProUGUI txtBlackoutReset;

        private GameObject progressBox;
        private Slider progressSlider;
        private Image progressFill;
        private TextMeshProUGUI progressLabel;

        private NodeBJunctionTerminal activeTerminal;
        private PlayerController activePlayer;
        private int openedFrame = -1;

        private bool isChanneling;
        private bool isResetChannel;
        private NodeBPowerRoute pendingRoute;
        private float channelElapsed;
        private float channelDuration;
        private float autoCloseTimer = -1f;

        private GameLanguage? builtLanguage = null;

        public bool IsOpen => panelRoot != null && panelRoot.activeSelf;

        public static NodeBPowerControlUI GetOrCreate()
        {
            if (Instance != null) return Instance;

            NodeBPowerControlUI existing = FindAnyObjectByType<NodeBPowerControlUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.EnsureUIHierarchy();
                return existing;
            }

            GameObject go = new GameObject("NodeBPowerControlUI");
            NodeBPowerControlUI ui = go.AddComponent<NodeBPowerControlUI>();
            ui.EnsureUIHierarchy();
            return ui;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            EnsureUIHierarchy();
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            bool wasOpen = IsOpen;
            if (panelRoot != null && (!builtLanguage.HasValue || builtLanguage.Value != GameLocalization.CurrentLanguage))
            {
                panelRoot.SetActive(false);
                Destroy(panelRoot);
                panelRoot = null;
            }
            EnsureUIHierarchy();
            if (wasOpen && panelRoot != null)
            {
                panelRoot.SetActive(true);
                panelRoot.transform.SetAsLastSibling();
                VietnameseUiFontUtility.EnsureValidFonts(panelRoot);
                RefreshView();
            }
        }

        private void OnDestroy()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            if (Instance == this)
            {
                Instance = null;
            }
        }

        public void Open(NodeBJunctionTerminal terminal, PlayerController player)
        {
            if (terminal == null || player == null) return;

            if (panelRoot != null && (!builtLanguage.HasValue || builtLanguage.Value != GameLocalization.CurrentLanguage))
            {
                panelRoot.SetActive(false);
                Destroy(panelRoot);
                panelRoot = null;
            }

            EnsureUIHierarchy();
            if (activeTerminal != null)
            {
                activeTerminal.OnHubStateChanged -= HandleTerminalHubStateChanged;
            }
            activeTerminal = terminal;
            activeTerminal.OnHubStateChanged += HandleTerminalHubStateChanged;
            activePlayer = player;
            openedFrame = Time.frameCount;
            isChanneling = false;
            isResetChannel = false;
            channelElapsed = 0f;
            autoCloseTimer = -1f;

            activePlayer.SetControlEnabled(false);

            if (panelRoot != null)
            {
                panelRoot.SetActive(true);
                panelRoot.transform.SetAsLastSibling();
                VietnameseUiFontUtility.EnsureValidFonts(panelRoot);
            }

            GameAudioDirector.PlayTerminalOpen();
            RefreshView();
        }

        public void Close()
        {
            bool wasOpen = IsOpen;
            isChanneling = false;
            isResetChannel = false;
            channelElapsed = 0f;
            autoCloseTimer = -1f;

            if (panelRoot != null)
            {
                panelRoot.SetActive(false);
            }
            if (wasOpen)
            {
                GameAudioDirector.PlayTerminalClose();
            }

            if (activePlayer != null)
            {
                bool isAlive = !activePlayer.TryGetComponent(out PlayerHealth ph) || ph.IsAlive;
                bool isPlaying = GameManager.Instance == null || GameManager.Instance.IsPlaying;
                if (isAlive && isPlaying && !PauseMenuUI.IsPaused && !RoomLobbyUI.IsLobbyVisible && !HUDManager.IsEndMatchVisible)
                {
                    activePlayer.SetControlEnabled(true);
                }
                activePlayer = null;
            }

            if (activeTerminal != null)
            {
                activeTerminal.OnHubStateChanged -= HandleTerminalHubStateChanged;
                activeTerminal = null;
            }
        }

        private void HandleTerminalHubStateChanged()
        {
            if (!IsOpen) return;
            if (isChanneling && activeTerminal != null)
            {
                if ((!isResetChannel && (activeTerminal.IsBlackout || activeTerminal.ActiveRoute == pendingRoute)) ||
                    (isResetChannel && !activeTerminal.IsBlackout))
                {
                    isChanneling = false;
                }
            }
            RefreshView();
        }

        private void Update()
        {
            if (!IsOpen) return;

            if (activeTerminal == null || activePlayer == null ||
                (activePlayer.TryGetComponent(out PlayerHealth health) && !health.IsAlive) ||
                RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying))
            {
                Close();
                return;
            }

            // Auto-close if player moved away
            if (((Vector2)activePlayer.transform.position - (Vector2)activeTerminal.transform.position).sqrMagnitude > 11.5f)
            {
                Close();
                return;
            }

            if (autoCloseTimer > 0f)
            {
                autoCloseTimer -= Time.deltaTime;
                if (autoCloseTimer <= 0f)
                {
                    Close();
                    return;
                }
            }

            if (Time.frameCount > openedFrame && !SurvivorChatUI.IsTyping)
            {
                Keyboard kb = Keyboard.current;
                if (kb != null && (kb.escapeKey.wasPressedThisFrame || (!isChanneling && kb.eKey.wasPressedThisFrame)))
                {
                    Close();
                    return;
                }
            }

            if (isChanneling)
            {
                channelElapsed += Time.deltaTime;
                float pct = Mathf.Clamp01(channelElapsed / Mathf.Max(0.1f, channelDuration));
                if (progressSlider != null) progressSlider.value = pct;
                if (progressLabel != null)
                {
                    int p = Mathf.RoundToInt(pct * 100f);
                    progressLabel.text = isResetChannel
                        ? GameLocalization.Text($"ĐANG KHỞI ĐỘNG LẠI NGUỒN ĐIỆN... {p}%", $"CRANKING POWER RESET... {p}%")
                        : GameLocalization.Text($"ĐANG CHUYỂN MẠCH SANG {GetRouteShortName(pendingRoute)}... {p}%", $"REROUTING POWER TO {GetRouteShortName(pendingRoute)}... {p}%");
                }

                if (channelElapsed >= channelDuration)
                {
                    CompleteChannel();
                }
            }
        }

        private void BeginRouteSwitch(NodeBPowerRoute targetRoute)
        {
            if (activeTerminal == null || activeTerminal.IsBlackout) return;
            if (activeTerminal.ActiveRoute == targetRoute || isChanneling) return;

            if (activeTerminal.RemainingFuseSwitches <= 0)
            {
                // Last switch triggers overload immediately via short channel
                isChanneling = true;
                isResetChannel = false;
                pendingRoute = targetRoute;
                channelElapsed = 0f;
                channelDuration = 0.8f;
            }
            else
            {
                isChanneling = true;
                isResetChannel = false;
                pendingRoute = targetRoute;
                channelElapsed = 0f;
                channelDuration = RouteSwitchDuration;
            }

            activeTerminal.PlayClickAudio();
            RefreshView();
        }

        private void BeginBlackoutReset()
        {
            if (activeTerminal == null || !activeTerminal.IsBlackout || isChanneling) return;

            isChanneling = true;
            isResetChannel = true;
            channelElapsed = 0f;
            channelDuration = BlackoutResetDuration;

            activeTerminal.PlayClickAudio();
            RefreshView();
        }

        private void CompleteChannel()
        {
            isChanneling = false;
            if (activeTerminal == null)
            {
                Close();
                return;
            }

            if (isResetChannel)
            {
                activeTerminal.ResetFromBlackoutFromUI();
                HUDManager.ShowToast(
                    GameLocalization.Text("Node B: Đã khôi phục cầu chì dự phòng (BẮC - Khoang Khí Áp).", "Node B: Backup fuse restored (NORTH - Airlock)."),
                    new Color(0.28f, 0.92f, 0.62f, 1f), 3.2f);
            }
            else
            {
                bool willOverload = activeTerminal.RemainingFuseSwitches <= 0;
                activeTerminal.SelectRouteFromUI(pendingRoute);
                if (willOverload || activeTerminal.IsBlackout)
                {
                    HUDManager.ShowToast(
                        GameLocalization.Text("CẦU CHÌ QUÁ TẢI! Node B mất điện toàn khu!", "FUSE OVERLOAD! Node B sector blackout!"),
                        new Color(1.0f, 0.30f, 0.25f, 1f), 3.6f);
                }
                else
                {
                    bool isClientOnly = Unity.Netcode.NetworkManager.Singleton != null &&
                                        Unity.Netcode.NetworkManager.Singleton.IsListening &&
                                        !Unity.Netcode.NetworkManager.Singleton.IsServer;
                    int shownFuses = isClientOnly
                        ? Mathf.Max(0, activeTerminal.RemainingFuseSwitches - 1)
                        : activeTerminal.RemainingFuseSwitches;
                    string enFuseWord = shownFuses == 1 ? "fuse" : "fuses";
                    HUDManager.ShowToast(
                        GameLocalization.Text(
                            $"Node B: Đã cấp điện hành lang {GetRouteShortName(pendingRoute)} (còn {shownFuses} cầu chì).",
                            $"Node B: Powered corridor {GetRouteShortName(pendingRoute)} ({shownFuses} {enFuseWord} left)."),
                        new Color(0.25f, 0.88f, 1.0f, 1f),
                        3.0f);
                }
            }

            RefreshView();
            autoCloseTimer = 0.45f;
        }

        private void RefreshView()
        {
            if (activeTerminal == null) return;

            bool blackout = activeTerminal.IsBlackout;
            NodeBPowerRoute route = activeTerminal.ActiveRoute;
            int fuses = activeTerminal.RemainingFuseSwitches;

            if (subtitleText != null)
            {
                subtitleText.text = blackout
                    ? GameLocalization.Text("<color=#FF6B6B>Cầu dao quá tải! Hãy xoay cần khôi phục nguồn để mở lại hành lang.</color>", "<color=#FF6B6B>Breakers overloaded! Crank manual reset to restore power.</color>")
                    : GameLocalization.Text("Chọn 1 hành lang muốn cấp điện (mở cửa & bật đèn hướng đó, tắt 3 hướng còn lại).", "Select 1 corridor to power (opens its door & lights, seals the other 3).");
            }

            if (coreTitleText != null)
            {
                coreTitleText.text = blackout
                    ? GameLocalization.Text("MẤT ĐIỆN", "BLACKOUT")
                    : GameLocalization.Text($"CẦU CHÌ: {fuses}/{activeTerminal.MaxFuseSwitches}", $"FUSES: {fuses}/{activeTerminal.MaxFuseSwitches}");
                coreTitleText.color = blackout
                    ? new Color(1f, 0.35f, 0.30f, 1f)
                    : (fuses <= 1 ? new Color(1f, 0.72f, 0.25f, 1f) : new Color(0.25f, 0.92f, 1f, 1f));
            }

            if (coreSubText != null)
            {
                coreSubText.text = blackout
                    ? GameLocalization.Text("QUÁ TẢI", "OVERLOAD")
                    : GameLocalization.Text($"ĐANG BẬT:\n{GetRouteShortName(route)}", $"POWERED:\n{GetRouteShortName(route)}");
            }

            if (coreBoxImage != null)
            {
                coreBoxImage.color = blackout
                    ? new Color(0.24f, 0.06f, 0.06f, 0.95f)
                    : new Color(0.06f, 0.14f, 0.20f, 0.95f);
            }

            UpdateDirectionButton(btnNorth, txtNorthState, NodeBPowerRoute.North_Airlock, route, blackout, new Color(0.14f, 0.78f, 0.95f, 1f));
            UpdateDirectionButton(btnSouth, txtSouthState, NodeBPowerRoute.South_CargoHold, route, blackout, new Color(0.95f, 0.62f, 0.16f, 1f));
            UpdateDirectionButton(btnWest, txtWestState, NodeBPowerRoute.West_MessHall, route, blackout, new Color(0.95f, 0.82f, 0.28f, 1f));
            UpdateDirectionButton(btnEast, txtEastState, NodeBPowerRoute.East_VentShaft, route, blackout, new Color(0.18f, 0.88f, 0.68f, 1f));

            if (btnBlackoutReset != null)
            {
                btnBlackoutReset.gameObject.SetActive(blackout);
                btnBlackoutReset.interactable = blackout && !isChanneling;
            }
            if (txtBlackoutReset != null)
            {
                txtBlackoutReset.text = isChanneling && isResetChannel
                    ? GameLocalization.Text("ĐANG KHỞI ĐỘNG LẠI...", "REBOOTING...")
                    : GameLocalization.Text($"KHỞI ĐỘNG LẠI NGUỒN THỦ CÔNG ({BlackoutResetDuration:0.0}s)", $"CRANK POWER RESET ({BlackoutResetDuration:0.0}s)");
            }

            if (progressBox != null)
            {
                progressBox.SetActive(isChanneling);
                if (isChanneling && progressFill != null)
                {
                    progressFill.color = isResetChannel
                        ? new Color(0.98f, 0.78f, 0.20f, 1f)
                        : new Color(0.20f, 0.86f, 1.0f, 1f);
                }
            }
        }

        private void UpdateDirectionButton(Button btn, TextMeshProUGUI stateText, NodeBPowerRoute target, NodeBPowerRoute current, bool blackout, Color activeAccent)
        {
            if (btn == null) return;

            bool isActive = !blackout && current == target;
            bool isTargetPending = isChanneling && !isResetChannel && pendingRoute == target;
            btn.interactable = !blackout && !isActive && !isChanneling;

            Image bg = btn.GetComponent<Image>();
            if (bg != null)
            {
                if (blackout)
                {
                    bg.color = new Color(0.11f, 0.08f, 0.09f, 0.9f);
                }
                else if (isActive)
                {
                    bg.color = Color.Lerp(new Color(0.08f, 0.12f, 0.16f, 1f), activeAccent, 0.30f);
                }
                else if (isTargetPending)
                {
                    bg.color = new Color(0.12f, 0.24f, 0.34f, 0.95f);
                }
                else
                {
                    bg.color = new Color(0.08f, 0.11f, 0.15f, 0.95f);
                }
            }

            Outline outline = btn.GetComponent<Outline>();
            if (outline != null)
            {
                outline.effectColor = isActive
                    ? activeAccent
                    : (blackout ? new Color(0.5f, 0.15f, 0.15f, 0.45f) : new Color(0.32f, 0.42f, 0.54f, 0.55f));
                outline.effectDistance = isActive ? new Vector2(2f, -2f) : new Vector2(1f, -1f);
            }

            if (stateText != null)
            {
                if (blackout) stateText.text = GameLocalization.Text("<color=#FF6B6B>MẤT ĐIỆN</color>", "<color=#FF6B6B>NO POWER</color>");
                else if (isActive) stateText.text = GameLocalization.Text("<color=#4ADE80>[*] ĐANG CẤP ĐIỆN</color>", "<color=#4ADE80>[*] POWERED</color>");
                else if (isTargetPending) stateText.text = GameLocalization.Text("<color=#38BDF8>ĐANG CHUYỂN...</color>", "<color=#38BDF8>SWITCHING...</color>");
                else stateText.text = GameLocalization.Text("<color=#94A3B8>Bấm để cấp điện</color>", "<color=#94A3B8>Click to power</color>");
            }
        }

        private static string GetRouteShortName(NodeBPowerRoute route)
        {
            return route switch
            {
                NodeBPowerRoute.North_Airlock => GameLocalization.Text("BẮC (KHOANG KHÍ ÁP)", "NORTH (AIRLOCK)"),
                NodeBPowerRoute.South_CargoHold => GameLocalization.Text("NAM (KHO HÀNG)", "SOUTH (CARGO HOLD)"),
                NodeBPowerRoute.West_MessHall => GameLocalization.Text("TÂY (NHÀ ĂN)", "WEST (MESS HALL)"),
                NodeBPowerRoute.East_VentShaft => GameLocalization.Text("ĐÔNG (HÀNH LANG GIÓ)", "EAST (VENT SHAFT)"),
                _ => GameLocalization.Text("MẤT ĐIỆN", "NO POWER")
            };
        }

        private void EnsureUIHierarchy()
        {
            if (panelRoot != null) return;
            builtLanguage = GameLocalization.CurrentLanguage;

            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 140;

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (GetComponent<GraphicRaycaster>() == null)
            {
                gameObject.AddComponent<GraphicRaycaster>();
            }

            // Dim backdrop
            panelRoot = new GameObject("NodeBPowerPanel", typeof(RectTransform), typeof(Image));
            panelRoot.transform.SetParent(transform, false);
            RectTransform rootRt = panelRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            panelRoot.GetComponent<Image>().color = new Color(0.01f, 0.02f, 0.04f, 0.72f);

            // Card container
            GameObject card = new GameObject("Card", typeof(RectTransform), typeof(Image), typeof(Outline));
            card.transform.SetParent(panelRoot.transform, false);
            RectTransform cardRt = card.GetComponent<RectTransform>();
            cardRt.sizeDelta = new Vector2(720f, 560f);
            card.GetComponent<Image>().color = new Color(0.05f, 0.07f, 0.11f, 0.97f);
            Outline cardOutline = card.GetComponent<Outline>();
            cardOutline.effectColor = new Color(0.18f, 0.75f, 0.95f, 0.65f);
            cardOutline.effectDistance = new Vector2(1.5f, -1.5f);

            // Header (centered symmetrically over the schematic, no top cyan eyebrow line)
            TextMeshProUGUI titleText = CreateText(card.transform, "Title", GameLocalization.Text("BẢNG ĐIỀU KHIỂN ĐIỆN NODE B", "NODE B POWER CONTROL"), new Vector2(0f, 232f), new Vector2(440f, 36f), 24f, FontStyles.Bold, Color.white);
            titleText.textWrappingMode = TextWrappingModes.NoWrap;
            titleText.enableAutoSizing = true;
            titleText.fontSizeMin = 18f;
            titleText.fontSizeMax = 24f;
            subtitleText = CreateText(card.transform, "Subtitle", string.Empty, new Vector2(0f, 196f), new Vector2(640f, 34f), 14f, FontStyles.Normal, new Color(0.75f, 0.82f, 0.90f, 1f));

            // Close button (top-right, aligned vertically with Title)
            Button btnClose = CreateButton(card.transform, "BtnClose", GameLocalization.Text("ĐÓNG [ESC]", "CLOSE [ESC]"), new Vector2(286f, 232f), new Vector2(108f, 34f), 12.5f, new Color(0.14f, 0.16f, 0.22f, 1f), new Color(0.45f, 0.52f, 0.62f, 0.5f));
            btnClose.onClick.AddListener(Close);

            // Cross schematic lines (symmetric around center y = -16)
            CreateBar(card.transform, "CrossV", new Vector2(0f, -16f), new Vector2(6f, 240f), new Color(0.20f, 0.45f, 0.60f, 0.45f));
            CreateBar(card.transform, "CrossH", new Vector2(0f, -16f), new Vector2(440f, 6f), new Color(0.20f, 0.45f, 0.60f, 0.45f));

            // Center Junction Core
            GameObject coreGo = new GameObject("CenterCore", typeof(RectTransform), typeof(Image), typeof(Outline));
            coreGo.transform.SetParent(card.transform, false);
            RectTransform coreRt = coreGo.GetComponent<RectTransform>();
            coreRt.anchoredPosition = new Vector2(0f, -16f);
            coreRt.sizeDelta = new Vector2(176f, 104f);
            coreBoxImage = coreGo.GetComponent<Image>();
            coreBoxImage.color = new Color(0.06f, 0.14f, 0.20f, 0.95f);
            Outline coreOut = coreGo.GetComponent<Outline>();
            coreOut.effectColor = new Color(0.28f, 0.85f, 1f, 0.75f);

            coreTitleText = CreateText(coreGo.transform, "CoreTitle", GameLocalization.Text("CẦU CHÌ: 3/3", "FUSES: 3/3"), new Vector2(0f, 22f), new Vector2(164f, 26f), 15f, FontStyles.Bold, Color.white);
            coreSubText = CreateText(coreGo.transform, "CoreSub", GameLocalization.Text("ĐANG BẬT:\nBẮC", "ACTIVE:\nNORTH"), new Vector2(0f, -14f), new Vector2(164f, 48f), 12.5f, FontStyles.Bold, new Color(0.85f, 0.92f, 0.98f, 1f));

            // 4 Cardinal Direction Buttons (equal 28px vertical & 24px horizontal gaps around CenterCore)
            (btnNorth, txtNorthState) = CreateDirectionButton(card.transform, "BtnNorth", GameLocalization.Text("BẮC — KHOANG KHÍ ÁP", "NORTH — AIRLOCK"), new Vector2(0f, 102f), () => BeginRouteSwitch(NodeBPowerRoute.North_Airlock));
            (btnSouth, txtSouthState) = CreateDirectionButton(card.transform, "BtnSouth", GameLocalization.Text("NAM — KHO HÀNG", "SOUTH — CARGO HOLD"), new Vector2(0f, -134f), () => BeginRouteSwitch(NodeBPowerRoute.South_CargoHold));
            (btnWest, txtWestState) = CreateDirectionButton(card.transform, "BtnWest", GameLocalization.Text("TÂY — NHÀ ĂN", "WEST — MESS HALL"), new Vector2(-220f, -16f), () => BeginRouteSwitch(NodeBPowerRoute.West_MessHall));
            (btnEast, txtEastState) = CreateDirectionButton(card.transform, "BtnEast", GameLocalization.Text("ĐÔNG — HÀNH LANG GIÓ", "EAST — VENT SHAFT"), new Vector2(220f, -16f), () => BeginRouteSwitch(NodeBPowerRoute.East_VentShaft));

            // Emergency Blackout Reset Button
            btnBlackoutReset = CreateButton(card.transform, "BtnBlackoutReset", GameLocalization.Text("KHỞI ĐỘNG LẠI NGUỒN THỦ CÔNG (4.0s)", "CRANK POWER RESET (4.0s)"), new Vector2(0f, -212f), new Vector2(380f, 44f), 14.5f, new Color(0.55f, 0.14f, 0.12f, 1f), new Color(1f, 0.40f, 0.32f, 0.9f));
            txtBlackoutReset = btnBlackoutReset.GetComponentInChildren<TextMeshProUGUI>();
            btnBlackoutReset.onClick.AddListener(BeginBlackoutReset);
            btnBlackoutReset.gameObject.SetActive(false);

            // Progress Bar
            progressBox = new GameObject("ProgressBox", typeof(RectTransform));
            progressBox.transform.SetParent(card.transform, false);
            RectTransform pbRt = progressBox.GetComponent<RectTransform>();
            pbRt.anchoredPosition = new Vector2(0f, -214f);
            pbRt.sizeDelta = new Vector2(460f, 44f);

            progressLabel = CreateText(progressBox.transform, "Label", GameLocalization.Text("ĐANG CHUYỂN MẠCH...", "REROUTING POWER..."), new Vector2(0f, 14f), new Vector2(460f, 20f), 13.5f, FontStyles.Bold, new Color(0.35f, 0.92f, 1f, 1f));

            GameObject sliderGo = new GameObject("Slider", typeof(RectTransform), typeof(Image), typeof(Slider));
            sliderGo.transform.SetParent(progressBox.transform, false);
            RectTransform sRt = sliderGo.GetComponent<RectTransform>();
            sRt.anchoredPosition = new Vector2(0f, -10f);
            sRt.sizeDelta = new Vector2(440f, 14f);
            sliderGo.GetComponent<Image>().color = new Color(0.10f, 0.14f, 0.20f, 1f);

            GameObject fillArea = new GameObject("FillArea", typeof(RectTransform));
            fillArea.transform.SetParent(sliderGo.transform, false);
            RectTransform faRt = fillArea.GetComponent<RectTransform>();
            faRt.anchorMin = Vector2.zero;
            faRt.anchorMax = Vector2.one;
            faRt.offsetMin = new Vector2(2f, 2f);
            faRt.offsetMax = new Vector2(-2f, -2f);

            GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fill.transform.SetParent(fillArea.transform, false);
            RectTransform fRt = fill.GetComponent<RectTransform>();
            fRt.anchorMin = Vector2.zero;
            fRt.anchorMax = Vector2.one;
            fRt.offsetMin = Vector2.zero;
            fRt.offsetMax = Vector2.zero;
            progressFill = fill.GetComponent<Image>();
            progressFill.color = new Color(0.20f, 0.86f, 1.0f, 1f);

            progressSlider = sliderGo.GetComponent<Slider>();
            progressSlider.minValue = 0f;
            progressSlider.maxValue = 1f;
            progressSlider.value = 0f;
            progressSlider.fillRect = fRt;

            progressBox.SetActive(false);

            // Footer tip
            CreateText(card.transform, "Footer", GameLocalization.Text("Nhấn hướng muốn bật trên sơ đồ  |  [ESC] Đóng bảng", "Click sector to power  |  [ESC] Close console"), new Vector2(0f, -256f), new Vector2(640f, 20f), 12.5f, FontStyles.Normal, new Color(0.55f, 0.62f, 0.72f, 1f));

            panelRoot.SetActive(false);
            VietnameseUiFontUtility.EnsureValidFonts(panelRoot);
        }

        private (Button, TextMeshProUGUI) CreateDirectionButton(Transform parent, string name, string title, Vector2 pos, Action onClick)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(216f, 76f);

            Button btn = go.GetComponent<Button>();
            btn.onClick.AddListener(() => onClick?.Invoke());

            TextMeshProUGUI dirTitle = CreateText(go.transform, "DirTitle", title, new Vector2(0f, 14f), new Vector2(204f, 28f), 14.5f, FontStyles.Bold, Color.white);
            dirTitle.textWrappingMode = TextWrappingModes.NoWrap;
            dirTitle.enableAutoSizing = true;
            dirTitle.fontSizeMin = 11f;
            dirTitle.fontSizeMax = 14.5f;
            TextMeshProUGUI stateText = CreateText(go.transform, "DirState", string.Empty, new Vector2(0f, -15f), new Vector2(200f, 24f), 12.5f, FontStyles.Bold, Color.white);
            return (btn, stateText);
        }

        private Button CreateButton(Transform parent, string name, string label, Vector2 pos, Vector2 size, float fontSize, Color bgColor, Color outlineColor)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            go.GetComponent<Image>().color = bgColor;
            Outline outline = go.GetComponent<Outline>();
            outline.effectColor = outlineColor;

            CreateText(go.transform, "Label", label, Vector2.zero, size - new Vector2(12f, 4f), fontSize, FontStyles.Bold, Color.white);
            return go.GetComponent<Button>();
        }

        private void CreateBar(Transform parent, string name, Vector2 pos, Vector2 size, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            go.GetComponent<Image>().color = color;
        }

        private TextMeshProUGUI CreateText(Transform parent, string name, string text, Vector2 pos, Vector2 size, float fontSize, FontStyles style, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset sharedFont = VietnameseUiFontUtility.GetSharedFont();
            if (sharedFont != null) tmp.font = sharedFont;
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.raycastTarget = false;
            return tmp;
        }
    }
}
