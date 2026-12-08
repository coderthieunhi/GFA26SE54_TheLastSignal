using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using TMPro;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems.Comms;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Tactical Sci-Fi In-Game Chat & Voice Comms HUD overlay.
    /// Features:
    /// - Text chat broadcast with role and slot-based color tags.
    /// - Push-to-Talk voice status indicator with live VU audio meters and speaker display.
    /// - Strict lockout feedback for The Shade role (Comms Blocked / No Transceiver).
    /// - Non-intrusive auto-fading background.
    /// - Pauses player WASD movement during typing to avoid walking into walls.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class SurvivorChatUI : MonoBehaviour
    {
        public static SurvivorChatUI Instance { get; private set; }

        [Header("UI References")]
        [SerializeField] private GameObject chatRoot;
        [SerializeField] private CanvasGroup chatCanvasGroup;
        [SerializeField] private TextMeshProUGUI headerTitleText;
        [SerializeField] private TextMeshProUGUI voiceStatusText;
        [SerializeField] private TextMeshProUGUI messagesLogText;
        [SerializeField] private ScrollRect scrollRect;
        [SerializeField] private TMP_InputField inputField;
        [SerializeField] private Image voiceMeterFill;

        public enum ChatChannelMode
        {
            Team = 0,
            Taunt = 1
        }

        private PlayerController localPlayer;
        private SurvivorCommsAgent localCommsAgent;
        private TMP_FontAsset runtimeUiFont;
        private Texture2D runtimeWhiteTex;
        private Sprite runtimeWhiteSprite;
        private bool wasTypingLocked = false;
        private bool isLocalSpeaking = false;
        private ChatChannelMode currentMode = ChatChannelMode.Team;
        private bool isTauntPickerOpen = false;
        private bool lastKnownMonsterState = false;
        private Button channelModeButton;
        private TextMeshProUGUI channelModeButtonText;
        private GameObject tauntPickerRoot;
        private readonly List<Button> tauntPresetButtons = new List<Button>();
        private readonly List<TextMeshProUGUI> tauntPresetTexts = new List<TextMeshProUGUI>();

        public static bool IsTyping =>
            Instance != null &&
            (Instance.isTauntPickerOpen ||
             (Instance.inputField != null &&
              Instance.inputField.gameObject.activeInHierarchy &&
              Instance.inputField.isFocused));

        private readonly List<string> messageHistory = new List<string>();
        private const int MaxMessagesHistory = 60;

        private float lastActivityTime = 0f;
        private const float FadeDelaySeconds = 6f;
        private float blockedAlertTimer = 0f;
        private string blockedAlertReason = string.Empty;
        private float submitCooldown = 0f;
        private bool ownsMovementLock = false;

        private static readonly Color[] SlotColors = new Color[]
        {
            new Color(0.2f, 0.8f, 1.0f, 1f),  // P1 Cyan
            new Color(1.0f, 0.65f, 0.2f, 1f), // P2 Orange
            new Color(0.35f, 0.95f, 0.45f, 1f),// P3 Green
            new Color(0.95f, 0.45f, 0.95f, 1f) // P4 Magenta
        };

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
            lastActivityTime = Time.time;
        }

        private void OnEnable()
        {
            SurvivorCommsAgent.OnGlobalChatMessageReceived += HandleGlobalChatMessageReceived;
            SurvivorCommsAgent.OnTauntReceived += HandleTauntReceived;
            SurvivorCommsAgent.OnGlobalVoiceStateChanged += HandleGlobalVoiceStateChanged;
            SurvivorCommsAgent.OnCommsBlocked += HandleCommsBlocked;
            TheLastSignal.Core.GameLocalization.OnLanguageChanged += HandleLanguageChanged;
            HandleLanguageChanged(TheLastSignal.Core.GameLocalization.CurrentLanguage);
        }

        private void OnDestroy()
        {
            ReleaseMovementLock();
            if (Instance == this)
            {
                Instance = null;
            }
            runtimeUiFont = null;
            if (runtimeWhiteSprite != null)
            {
                Destroy(runtimeWhiteSprite);
                runtimeWhiteSprite = null;
            }
            if (runtimeWhiteTex != null)
            {
                Destroy(runtimeWhiteTex);
                runtimeWhiteTex = null;
            }
        }

        private void OnDisable()
        {
            SurvivorCommsAgent.OnGlobalChatMessageReceived -= HandleGlobalChatMessageReceived;
            SurvivorCommsAgent.OnTauntReceived -= HandleTauntReceived;
            SurvivorCommsAgent.OnGlobalVoiceStateChanged -= HandleGlobalVoiceStateChanged;
            SurvivorCommsAgent.OnCommsBlocked -= HandleCommsBlocked;
            TheLastSignal.Core.GameLocalization.OnLanguageChanged -= HandleLanguageChanged;

            // Ensure player movement is unlocked only if Chat owned the lock
            ReleaseMovementLock();
            wasTypingLocked = false;
            isTauntPickerOpen = false;
        }

        private void AcquireMovementLock()
        {
            if (localPlayer == null) return;
            if (!localPlayer.IsMovementLocked)
            {
                localPlayer.IsMovementLocked = true;
                ownsMovementLock = true;
            }
        }

        private void ReleaseMovementLock()
        {
            if (!ownsMovementLock) return;
            ownsMovementLock = false;
            if (localPlayer == null) return;
            if (localPlayer.TryGetComponent(out ShadeStunState stun) && stun.IsStunned) return;
            localPlayer.IsMovementLocked = false;
        }

        public void ClearHistory()
        {
            if (inputField != null && inputField.isFocused) CancelChat();
            if (isTauntPickerOpen) CloseTauntPicker();
            ReleaseMovementLock();
            messageHistory.Clear();
            if (messagesLogText != null)
            {
                messagesLogText.text = string.Empty;
            }
            AddSystemMessage(TheLastSignal.Core.GameLocalization.Text(
                "Bộ đàm sẵn sàng. [ENTER] chat đội ([TAB] đổi Khiêu khích) • giữ [V] nói.",
                "Radio ready. [ENTER] team chat ([TAB] switch to Taunt) • hold [V] voice."));
        }

        private bool IsLocalMonster()
        {
            return (localCommsAgent != null && localCommsAgent.IsMonster) || (localPlayer != null && localPlayer.IsMonster);
        }

        private void HandleLanguageChanged(TheLastSignal.Core.GameLanguage _)
        {
            RefreshChannelModeUI();
            if (voiceStatusText != null && blockedAlertTimer <= 0f)
            {
                voiceStatusText.text = GetIdleHeaderText(IsLocalMonster());
            }
            if (messageHistory.Count == 1 &&
                (messageHistory[0].Contains("Radio ready.") || messageHistory[0].Contains("Bộ đàm sẵn sàng.")))
            {
                messageHistory.Clear();
                AddSystemMessage(TheLastSignal.Core.GameLocalization.Text(
                    "Bộ đàm sẵn sàng. [ENTER] chat đội ([TAB] đổi Khiêu khích) • giữ [V] nói.",
                    "Radio ready. [ENTER] team chat ([TAB] switch to Taunt) • hold [V] voice."));
            }
        }

        private void Start()
        {
            AddSystemMessage(TheLastSignal.Core.GameLocalization.Text(
                "Bộ đàm sẵn sàng. [ENTER] chat đội ([TAB] đổi Khiêu khích) • giữ [V] nói.",
                "Radio ready. [ENTER] team chat ([TAB] switch to Taunt) • hold [V] voice."));
        }

        private void Update()
        {
            // Refresh local player if null or stale offline scene instance
            PlayerController currentLocal = PlayerController.Local;
            if (localPlayer == null ||
                !localPlayer.gameObject.activeInHierarchy ||
                (currentLocal != null && localPlayer != currentLocal))
            {
                if (localPlayer != null && ownsMovementLock)
                {
                    ReleaseMovementLock();
                }
                localPlayer = currentLocal;
                localCommsAgent = null;
            }

            if (localPlayer != null && localCommsAgent == null)
            {
                localCommsAgent = localPlayer.GetComponent<SurvivorCommsAgent>();
                if (localCommsAgent == null)
                {
                    localCommsAgent = localPlayer.gameObject.AddComponent<SurvivorCommsAgent>();
                }
            }

            bool isMonster = IsLocalMonster();
            if (isMonster != lastKnownMonsterState)
            {
                lastKnownMonsterState = isMonster;
                currentMode = isMonster ? ChatChannelMode.Taunt : ChatChannelMode.Team;
                if (isMonster)
                {
                    CancelChat();
                    messageHistory.Clear();
                    if (messagesLogText != null) messagesLogText.text = string.Empty;
                }
                RefreshChannelModeUI();
                if (voiceStatusText != null && blockedAlertTimer <= 0f)
                {
                    voiceStatusText.text = GetIdleHeaderText(isMonster);
                }
            }

            bool hideOverlay =
                RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsEndMatchVisible ||
                DroneController.IsLocalOperatorFlying ||
                HUDManager.IsAnyGameplayModalOpen ||
                (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying);

            if (chatRoot != null)
            {
                bool shouldBeActive = !hideOverlay;
                if (chatRoot.activeSelf != shouldBeActive)
                {
                    chatRoot.SetActive(shouldBeActive);
                    if (!shouldBeActive)
                    {
                        if (inputField != null && inputField.isFocused) CancelChat();
                        if (isTauntPickerOpen) CloseTauntPicker();
                    }
                }
            }

            // Guarantee movement lock stays strictly synced with focus even if player clicks outside
            bool isTypingFocused = (isTauntPickerOpen || (inputField != null && inputField.isFocused)) && !hideOverlay;
            if (isTypingFocused)
            {
                AcquireMovementLock();
            }
            else if (wasTypingLocked)
            {
                ReleaseMovementLock();
            }
            wasTypingLocked = isTypingFocused;

            // Read keyboard input for Enter and Esc
            HandleKeyboardInput();

            // Handle HUD auto-fade and blocked warnings
            UpdateVisualFadeAndFeedback();
        }

        private void HandleKeyboardInput()
        {
            if (RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsEndMatchVisible ||
                DroneController.IsLocalOperatorFlying ||
                HUDManager.IsAnyGameplayModalOpen)
            {
                if (inputField != null && inputField.isFocused) CancelChat();
                return;
            }
            if (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying)
            {
                if (inputField != null && inputField.isFocused) CancelChat();
                return;
            }

            if (submitCooldown > 0f)
            {
                submitCooldown -= Time.deltaTime;
                return;
            }

            Keyboard kb = Keyboard.current;
            bool enterPressed = kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            bool escPressed = kb != null && kb.escapeKey.wasPressedThisFrame;
            bool tabPressed = kb != null && kb.tabKey.wasPressedThisFrame;

            bool isMonster = IsLocalMonster();

            if (isTauntPickerOpen)
            {
                if (localPlayer != null && !localPlayer.ControlEnabled)
                {
                    CloseTauntPicker();
                    return;
                }
                AcquireMovementLock();

                if (escPressed || enterPressed)
                {
                    CloseTauntPicker();
                    return;
                }
                if (!isMonster && tabPressed)
                {
                    SwitchChannelMode(ChatChannelMode.Team, focusAfter: true);
                    return;
                }

                if (kb != null)
                {
                    if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) { SubmitTaunt(0); return; }
                    if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) { SubmitTaunt(1); return; }
                    if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) { SubmitTaunt(2); return; }
                    if (kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame) { SubmitTaunt(3); return; }
                    if (kb.digit5Key.wasPressedThisFrame || kb.numpad5Key.wasPressedThisFrame) { SubmitTaunt(4); return; }
                }
                return;
            }

            if (isMonster)
            {
                if (enterPressed && (localPlayer == null || localPlayer.ControlEnabled))
                {
                    OpenTauntPicker();
                }
                return;
            }

            if (inputField == null) return;

            if (inputField.isFocused || wasTypingLocked)
            {
                // If another modal system (minigame, intermission, drone, tutorial) disabled player control, cancel chat cleanly
                if (localPlayer != null && !localPlayer.ControlEnabled)
                {
                    CancelChat();
                    return;
                }

                // Ensure player cannot move while typing
                AcquireMovementLock();

                if (escPressed)
                {
                    CancelChat();
                }
                else if (tabPressed)
                {
                    SwitchChannelMode(ChatChannelMode.Taunt, focusAfter: true);
                }
                else if (enterPressed)
                {
                    SubmitChat(inputField.text);
                }
            }
            else
            {
                // Do not steal [Enter] when player is inside a minigame, intermission, or drone feed
                if (enterPressed && (localPlayer == null || localPlayer.ControlEnabled))
                {
                    if (currentMode == ChatChannelMode.Taunt)
                    {
                        OpenTauntPicker();
                    }
                    else
                    {
                        OpenChatInput();
                    }
                }
            }
        }

        public void OpenChatInput()
        {
            if (inputField == null) return;

            inputField.gameObject.SetActive(true);
            inputField.Select();
            inputField.ActivateInputField();

            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(inputField.gameObject);
            }

            AcquireMovementLock();
            wasTypingLocked = true;

            submitCooldown = 0.15f;
            lastActivityTime = Time.time;
        }

        public void SubmitChat(string text = null)
        {
            if (inputField == null) return;

            if (text == null) text = inputField.text;

            inputField.text = string.Empty;
            inputField.DeactivateInputField(true);

            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }

            ReleaseMovementLock();
            wasTypingLocked = false;

            submitCooldown = 0.20f;
            lastActivityTime = Time.time;

            if (!string.IsNullOrWhiteSpace(text))
            {
                if (localCommsAgent != null)
                {
                    localCommsAgent.SendChatMessage(text);
                }
            }
        }

        public void CancelChat()
        {
            if (inputField == null) return;

            inputField.text = string.Empty;
            inputField.DeactivateInputField(true);

            if (UnityEngine.EventSystems.EventSystem.current != null)
            {
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }

            ReleaseMovementLock();
            wasTypingLocked = false;

            submitCooldown = 0.15f;
            lastActivityTime = Time.time;
        }

        private void HandleGlobalChatMessageReceived(string senderName, string message, int slotIndex)
        {
            if (IsLocalMonster()) return;

            int colorIdx = Mathf.Clamp(slotIndex, 0, SlotColors.Length - 1);
            string hexColor = ColorUtility.ToHtmlStringRGB(SlotColors[colorIdx]);
            string timestamp = DateTime.Now.ToString("HH:mm");
            string safeMessage = SanitizeForRichText(message);

            string formatted = $"<color=#778899>[{timestamp}]</color> <color=#{hexColor}><b><noparse>[{SurvivorCommsAgent.LocalizeSenderDisplay(senderName, slotIndex)}]</noparse></b></color>: <noparse>{safeMessage}</noparse>";
            AddMessage(formatted);
        }

        private void HandleTauntReceived(bool isFromMonster, int slotIndex, byte tauntIndex)
        {
            string timestamp = DateTime.Now.ToString("HH:mm");
            string badge = TheLastSignal.Core.GameLocalization.Text("[KHIÊU KHÍCH]", "[TAUNT]");
            string phrase = SurvivorCommsAgent.GetLocalizedTauntPhrase(isFromMonster, tauntIndex);

            string hexColor;
            string senderTag;
            if (isFromMonster)
            {
                hexColor = "FF4D6D";
                senderTag = "[THE SHADE]";
            }
            else
            {
                int colorIdx = Mathf.Clamp(slotIndex, 0, SlotColors.Length - 1);
                hexColor = ColorUtility.ToHtmlStringRGB(SlotColors[colorIdx]);
                senderTag = TheLastSignal.Core.GameLocalization.Text(
                    $"[PHI HÀNH ĐOÀN P{slotIndex + 1}]",
                    $"[CREW P{slotIndex + 1}]");
            }

            string formatted = $"<color=#778899>[{timestamp}]</color> <color=#FFD166><b>{badge}</b></color> <color=#{hexColor}><b>{senderTag}</b></color>: {phrase}";
            AddMessage(formatted);
        }

        private static string SanitizeForRichText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            return raw.Replace("</noparse>", string.Empty).Replace("<noparse>", string.Empty);
        }

        public void AddSystemMessage(string text)
        {
            string timestamp = DateTime.Now.ToString("HH:mm");
            string tag = TheLastSignal.Core.GameLocalization.Text("BỘ ĐÀM", "RADIO");
            string formatted = $"<color=#778899>[{timestamp}]</color> <color=#00E5FF><b>[{tag}]</b></color>: <i>{text}</i>";
            AddMessage(formatted);
        }

        private void AddMessage(string formattedMessage)
        {
            messageHistory.Add(formattedMessage);
            if (messageHistory.Count > MaxMessagesHistory)
            {
                messageHistory.RemoveAt(0);
            }

            if (messagesLogText != null)
            {
                messagesLogText.text = string.Join("\n", messageHistory);
            }

            lastActivityTime = Time.time;

            // Auto scroll to bottom
            if (scrollRect != null)
            {
                Canvas.ForceUpdateCanvases();
                scrollRect.verticalNormalizedPosition = 0f;
            }
        }

        private void HandleGlobalVoiceStateChanged(SurvivorCommsAgent agent, bool speaking, float level)
        {
            lastActivityTime = Time.time;

            if (voiceStatusText == null) return;
            if (IsLocalMonster())
            {
                isLocalSpeaking = false;
                voiceStatusText.text = GetIdleHeaderText(true);
                if (voiceMeterFill != null) voiceMeterFill.fillAmount = 0f;
                return;
            }

            if (speaking)
            {
                bool isLocal = (agent == localCommsAgent);
                if (isLocal)
                {
                    isLocalSpeaking = true;
                    int bars = Mathf.Clamp(Mathf.RoundToInt(level * 10f), 1, 10);
                    string meter = new string('|', bars);
                    voiceStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"<b><color=#00FFCC>[ĐANG NÓI]</color></b> <color=#FFFFFF>PHÁT TÍN HIỆU</color> <color=#00E5FF>[{meter}]</color>",
                        $"<b><color=#00FFCC>[PTT ACTIVE]</color></b> <color=#FFFFFF>TRANSMITTING</color> <color=#00E5FF>[{meter}]</color>");
                }
                else
                {
                    string name = agent != null ? agent.GetFormattedSenderName() : TheLastSignal.Core.GameLocalization.Text("Đồng đội", "Remote Crew");
                    voiceStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"<b><color=#FFAA33>[NHẬN TÍN HIỆU]</color></b> <color=#FFFFFF>{name}</color>",
                        $"<b><color=#FFAA33>[RADIO RX]</color></b> <color=#FFFFFF>{name}</color>");
                }

                if (voiceMeterFill != null)
                {
                    voiceMeterFill.fillAmount = Mathf.Clamp01(level);
                    voiceMeterFill.color = isLocal ? new Color(0f, 1f, 0.8f, 1f) : new Color(1f, 0.65f, 0.2f, 1f);
                }
            }
            else
            {
                if (agent == localCommsAgent) isLocalSpeaking = false;
                voiceStatusText.text = GetIdleHeaderText(false);
                if (voiceMeterFill != null) voiceMeterFill.fillAmount = 0f;
            }
        }

        private static string GetIdleHeaderText(bool isMonster)
        {
            if (isMonster)
            {
                return TheLastSignal.Core.GameLocalization.Text(
                    "<b><color=#FF4D6D>KÊNH THE SHADE</color></b> <color=#775566>// KHIÊU KHÍCH</color>",
                    "<b><color=#FF4D6D>THE SHADE</color></b> <color=#775566>// TAUNT CHANNEL</color>");
            }

            return TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#00E5FF>BỘ ĐÀM PHI HÀNH ĐOÀN</color></b> <color=#556677>// 142.8 MHz</color>",
                "<b><color=#00E5FF>CREW RADIO</color></b> <color=#556677>// 142.8 MHz</color>");
        }

        public void OpenTauntPicker()
        {
            if (tauntPickerRoot == null) return;

            if (inputField != null && inputField.isFocused)
            {
                inputField.DeactivateInputField(true);
            }

            RefreshChannelModeUI();
            isTauntPickerOpen = true;
            tauntPickerRoot.SetActive(true);
            lastActivityTime = Time.time;

            AcquireMovementLock();
        }

        public void CloseTauntPicker()
        {
            isTauntPickerOpen = false;
            if (tauntPickerRoot != null)
            {
                tauntPickerRoot.SetActive(false);
            }

            ReleaseMovementLock();
            wasTypingLocked = false;
            submitCooldown = 0.12f;
            lastActivityTime = Time.time;
        }

        public void SubmitTaunt(byte tauntIndex)
        {
            if (localCommsAgent == null)
            {
                CloseTauntPicker();
                return;
            }

            if (localCommsAgent.IsPlayerIncapacitated)
            {
                AddSystemMessage(TheLastSignal.Core.GameLocalization.Text(
                    "Không thể khiêu khích khi đang gục ngã hoặc đã hy sinh.",
                    "Cannot taunt while incapacitated or eliminated."));
                CloseTauntPicker();
                return;
            }

            float remaining = localCommsAgent.TauntCooldownRemaining;
            if (remaining > 0.05f)
            {
                int sec = Mathf.CeilToInt(remaining);
                AddSystemMessage(TheLastSignal.Core.GameLocalization.Text(
                    $"Đang hồi khiêu khích ({sec}s).",
                    $"Taunt cooldown ({sec}s)."));
                CloseTauntPicker();
                return;
            }

            localCommsAgent.SendTaunt(tauntIndex);
            CloseTauntPicker();
        }

        public void SwitchChannelMode(ChatChannelMode mode, bool focusAfter = false)
        {
            if (IsLocalMonster())
            {
                mode = ChatChannelMode.Taunt;
            }

            if (currentMode != mode)
            {
                if (inputField != null && inputField.isFocused)
                {
                    inputField.text = string.Empty;
                    inputField.DeactivateInputField(true);
                }
                CloseTauntPicker();
            }

            currentMode = mode;
            RefreshChannelModeUI();
            lastActivityTime = Time.time;

            if (focusAfter)
            {
                if (currentMode == ChatChannelMode.Taunt)
                {
                    OpenTauntPicker();
                }
                else
                {
                    OpenChatInput();
                }
            }
        }

        public void RefreshChannelModeUI()
        {
            bool isMonster = IsLocalMonster();
            if (isMonster)
            {
                currentMode = ChatChannelMode.Taunt;
            }

            if (chatRoot != null)
            {
                RectTransform rootRt = chatRoot.GetComponent<RectTransform>();
                if (rootRt != null && rootRt.anchorMin == Vector2.zero && rootRt.anchorMax == Vector2.zero)
                {
                    // Place Survivor chat cleanly above Health_HUD_Panel (22 + 134 = 156, +14px margin = 170)
                    rootRt.anchoredPosition = new Vector2(24f, isMonster ? 68f : 170f);
                }
            }

            if (voiceStatusText != null && !isLocalSpeaking)
            {
                voiceStatusText.text = GetIdleHeaderText(isMonster);
            }

            if (channelModeButton != null)
            {
                channelModeButton.interactable = !isMonster;
                Image btnImg = channelModeButton.GetComponent<Image>();
                if (btnImg != null)
                {
                    btnImg.color = (currentMode == ChatChannelMode.Taunt)
                        ? (isMonster ? new Color(0.45f, 0.12f, 0.20f, 0.95f) : new Color(0.42f, 0.30f, 0.08f, 0.95f))
                        : new Color(0.08f, 0.24f, 0.34f, 0.95f);
                }
            }

            if (channelModeButtonText != null)
            {
                channelModeButtonText.text = (currentMode == ChatChannelMode.Taunt)
                    ? TheLastSignal.Core.GameLocalization.Text("[KHIÊU KHÍCH]", "[TAUNT]")
                    : TheLastSignal.Core.GameLocalization.Text("[ĐỘI]", "[TEAM]");
                channelModeButtonText.color = (currentMode == ChatChannelMode.Taunt)
                    ? new Color(1f, 0.85f, 0.4f, 1f)
                    : new Color(0.45f, 0.92f, 1f, 1f);
            }

            if (inputField != null)
            {
                bool allowTyping = (currentMode == ChatChannelMode.Team) && !isMonster;
                inputField.interactable = allowTyping;
                if (!allowTyping && inputField.isFocused)
                {
                    inputField.text = string.Empty;
                    inputField.DeactivateInputField(true);
                }

                if (inputField.placeholder is TextMeshProUGUI phTmp)
                {
                    if (currentMode == ChatChannelMode.Taunt)
                    {
                        phTmp.text = isMonster
                            ? TheLastSignal.Core.GameLocalization.Text(
                                "[ENTER] Chọn câu khiêu khích [1-5]...",
                                "[ENTER] Pick taunt [1-5]...")
                            : TheLastSignal.Core.GameLocalization.Text(
                                "[ENTER] Chọn khiêu khích [1-5] | [TAB] Kênh đội",
                                "[ENTER] Pick taunt [1-5] | [TAB] Team chat");
                    }
                    else
                    {
                        phTmp.text = TheLastSignal.Core.GameLocalization.Text(
                            "[ENTER] Nhập tin nhắn đội | [TAB] Khiêu khích",
                            "[ENTER] Team chat | [TAB] Taunt");
                    }
                }
            }

            if (tauntPresetTexts.Count > 0)
            {
                for (int i = 0; i < tauntPresetTexts.Count; i++)
                {
                    if (tauntPresetTexts[i] == null) continue;
                    string phrase = SurvivorCommsAgent.GetLocalizedTauntPhrase(isMonster, (byte)i);
                    tauntPresetTexts[i].text = $"[{i + 1}] {phrase}";
                }
            }
        }

        private float lastCommsDeniedSfxTime = -10f;

        private void HandleCommsBlocked(string reason)
        {
            blockedAlertTimer = 2.5f;
            blockedAlertReason = reason;
            lastActivityTime = Time.time;

            // Play 2D electronic error audio with anti-spam cooldown
            if (Time.unscaledTime - lastCommsDeniedSfxTime >= 0.25f)
            {
                lastCommsDeniedSfxTime = Time.unscaledTime;
                TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayUiOneShot(
                    VoiceAudioSynthesizer.GetCommsDeniedClip(), 0.42f, 1f);
            }

            // Screen shake feedback
            TheLastSignal.Entities.Camera.CameraFollow.Shake(0.08f, 0.12f);
        }

        private void UpdateVisualFadeAndFeedback()
        {
            // Blocked alert display takes priority
            if (blockedAlertTimer > 0f)
            {
                blockedAlertTimer -= Time.deltaTime;
                if (voiceStatusText != null)
                {
                    float flash = Mathf.PingPong(Time.time * 8f, 1f);
                    string col = flash > 0.5f ? "#FF2233" : "#FFAAAA";
                    voiceStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"<b><color={col}>[LIÊN LẠC BỊ CHẶN] {blockedAlertReason}</color></b>",
                        $"<b><color={col}>[COMMS BLOCKED] {blockedAlertReason}</color></b>");
                }
            }

            // Auto-fade background when idle
            if (chatCanvasGroup != null)
            {
                bool isTyping = inputField != null && inputField.isFocused;
                bool isVoiceActive = (Time.time - lastActivityTime) < 1.0f;
                bool isRecent = (Time.time - lastActivityTime) < FadeDelaySeconds;

                float targetAlpha = (isTyping || isVoiceActive || isRecent) ? 1.0f : 0.35f;
                chatCanvasGroup.alpha = Mathf.MoveTowards(chatCanvasGroup.alpha, targetAlpha, Time.deltaTime * 3f);
            }
        }

        // =====================================================================
        // PROCEDURAL CANVAS AND UI BUILDER
        // =====================================================================

        public void EnsureCanvasAndHierarchy()
        {
            if (transform.parent != null)
            {
                transform.SetParent(null, false);
            }

            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 110; // Above base HUD (90) and Shade/Drone overlays (95-96), below Modals (150) & Pause (185)

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (GetComponent<GraphicRaycaster>() == null) gameObject.AddComponent<GraphicRaycaster>();

            if (chatRoot != null && chatRoot.transform.childCount > 0)
            {
                UpgradeAndBindExistingUi();
                VietnameseUiFontUtility.EnsureValidFonts(gameObject);
                return;
            }

            // Build Procedural Hierarchy
            BuildProceduralUI();
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
        }

        private void UpgradeAndBindExistingUi()
        {
            if (!VietnameseUiFontUtility.IsValid(runtimeUiFont))
            {
                runtimeUiFont = VietnameseUiFontUtility.GetSharedFont();
            }

            if (voiceStatusText == null)
            {
                Transform vst = chatRoot.transform.Find("HeaderBar/VoiceStatusText");
                if (vst != null) voiceStatusText = vst.GetComponent<TextMeshProUGUI>();
            }
            if (messagesLogText == null)
            {
                Transform ml = chatRoot.transform.Find("MessagesScrollView/ContentText");
                if (ml != null) messagesLogText = ml.GetComponent<TextMeshProUGUI>();
            }
            if (scrollRect == null) scrollRect = chatRoot.GetComponentInChildren<ScrollRect>(true);
            if (inputField == null) inputField = chatRoot.GetComponentInChildren<TMP_InputField>(true);

            // Apply Vietnamese-capable font across existing TMP texts
            if (runtimeUiFont != null)
            {
                if (voiceStatusText != null) voiceStatusText.font = runtimeUiFont;
                if (messagesLogText != null) messagesLogText.font = runtimeUiFont;
                if (inputField != null)
                {
                    inputField.fontAsset = runtimeUiFont;
                    if (inputField.textComponent != null) inputField.textComponent.font = runtimeUiFont;
                    if (inputField.placeholder is TextMeshProUGUI phTmp) phTmp.font = runtimeUiFont;
                }
            }

            if (inputField != null)
            {
                inputField.onSubmit.RemoveAllListeners();
                inputField.onSubmit.AddListener(submittedText =>
                {
                    if (submitCooldown <= 0f)
                    {
                        SubmitChat(submittedText);
                    }
                });
                if (inputField.textViewport != null && inputField.textViewport.GetComponent<RectMask2D>() == null)
                {
                    inputField.textViewport.gameObject.AddComponent<RectMask2D>();
                }
                if (inputField.placeholder is TextMeshProUGUI phTmp)
                {
                    phTmp.text = TheLastSignal.Core.GameLocalization.Text("Nhấn [ENTER] để nhập tin nhắn...", "Press [ENTER] to type a message...");
                }
            }

            // Upgrade ScrollView with RectMask2D and ContentSizeFitter so chat history scrolls cleanly
            if (scrollRect != null)
            {
                if (scrollRect.GetComponent<RectMask2D>() == null)
                {
                    scrollRect.gameObject.AddComponent<RectMask2D>();
                }
                scrollRect.horizontal = false;
                scrollRect.vertical = true;
                scrollRect.movementType = ScrollRect.MovementType.Clamped;
                scrollRect.scrollSensitivity = 20f;
            }

            if (messagesLogText != null)
            {
                RectTransform contentRt = messagesLogText.rectTransform;
                contentRt.anchorMin = new Vector2(0f, 1f);
                contentRt.anchorMax = new Vector2(1f, 1f);
                contentRt.pivot = new Vector2(0.5f, 1f);
                contentRt.anchoredPosition = Vector2.zero;
                contentRt.sizeDelta = Vector2.zero;

                ContentSizeFitter csf = messagesLogText.GetComponent<ContentSizeFitter>();
                if (csf == null) csf = messagesLogText.gameObject.AddComponent<ContentSizeFitter>();
                csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

                messagesLogText.alignment = TextAlignmentOptions.TopLeft;
                messagesLogText.textWrappingMode = TextWrappingModes.Normal;
                messagesLogText.overflowMode = TextOverflowModes.Overflow;
            }

            // Ensure real VU meter bar exists inside HeaderBar
            Transform headerBar = chatRoot.transform.Find("HeaderBar");
            if (headerBar != null && voiceMeterFill == null)
            {
                if (voiceStatusText != null)
                {
                    voiceStatusText.rectTransform.offsetMax = new Vector2(-106f, 0f);
                }

                Transform existingFill = headerBar.Find("VoiceMeterTrack/VoiceMeterFill");
                if (existingFill != null)
                {
                    voiceMeterFill = existingFill.GetComponent<Image>();
                }
                else
                {
                    GameObject meterTrackGo = new GameObject("VoiceMeterTrack", typeof(RectTransform), typeof(Image));
                    meterTrackGo.transform.SetParent(headerBar, false);
                    RectTransform trackRt = meterTrackGo.GetComponent<RectTransform>();
                    trackRt.anchorMin = new Vector2(1f, 0.5f);
                    trackRt.anchorMax = new Vector2(1f, 0.5f);
                    trackRt.pivot = new Vector2(1f, 0.5f);
                    trackRt.anchoredPosition = new Vector2(-10f, 0f);
                    trackRt.sizeDelta = new Vector2(86f, 8f);
                    meterTrackGo.GetComponent<Image>().color = new Color(0.03f, 0.06f, 0.10f, 1f);

                    GameObject meterFillGo = new GameObject("VoiceMeterFill", typeof(RectTransform), typeof(Image));
                    meterFillGo.transform.SetParent(meterTrackGo.transform, false);
                    RectTransform fillRt = meterFillGo.GetComponent<RectTransform>();
                    fillRt.anchorMin = Vector2.zero;
                    fillRt.anchorMax = Vector2.one;
                    fillRt.offsetMin = Vector2.zero;
                    fillRt.offsetMax = Vector2.zero;
                    voiceMeterFill = meterFillGo.GetComponent<Image>();
                    voiceMeterFill.sprite = GetOrCreateWhitePixelSprite();
                    voiceMeterFill.type = Image.Type.Filled;
                    voiceMeterFill.fillMethod = Image.FillMethod.Horizontal;
                    voiceMeterFill.fillOrigin = 0;
                    voiceMeterFill.fillAmount = 0f;
                    voiceMeterFill.color = new Color(0f, 1f, 0.8f, 1f);
                }
            }

            if (chatRoot != null && chatRoot.TryGetComponent(out RectTransform existingRootRt))
            {
                existingRootRt.anchoredPosition = new Vector2(24f, Mathf.Max(170f, existingRootRt.anchoredPosition.y));
            }
            EnsureTauntAndModeControls();
        }

        private void BuildProceduralUI()
        {
            if (!VietnameseUiFontUtility.IsValid(runtimeUiFont))
            {
                runtimeUiFont = VietnameseUiFontUtility.GetSharedFont();
            }
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            // 1. Root Container (Bottom Left, clear above Health_HUD_Panel)
            chatRoot = new GameObject("ChatRoot");
            chatRoot.transform.SetParent(transform, false);
            RectTransform rootRt = chatRoot.AddComponent<RectTransform>();
            rootRt.anchorMin = new Vector2(0f, 0f);
            rootRt.anchorMax = new Vector2(0f, 0f);
            rootRt.pivot = new Vector2(0f, 0f);
            rootRt.anchoredPosition = new Vector2(24f, 170f);
            rootRt.sizeDelta = new Vector2(416f, 214f);

            chatCanvasGroup = chatRoot.AddComponent<CanvasGroup>();

            // Panel Background
            chatRoot.AddComponent<Image>();
            SciFiUiTheme.ApplyChamferedCard(chatRoot, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 0f);

            // 2. Header Bar
            GameObject headerGo = new GameObject("HeaderBar");
            headerGo.transform.SetParent(chatRoot.transform, false);
            RectTransform headerRt = headerGo.AddComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.anchoredPosition = new Vector2(0f, 0f);
            headerRt.sizeDelta = new Vector2(0f, 28f);

            Image headerBg = headerGo.AddComponent<Image>();
            headerBg.color = new Color(0.055f, 0.088f, 0.135f, 0.94f);

            // Voice Status Text inside Header
            GameObject statusTextGo = new GameObject("VoiceStatusText");
            statusTextGo.transform.SetParent(headerGo.transform, false);
            RectTransform stRt = statusTextGo.AddComponent<RectTransform>();
            stRt.anchorMin = new Vector2(0f, 0f);
            stRt.anchorMax = new Vector2(1f, 1f);
            stRt.offsetMin = new Vector2(10f, 0f);
            stRt.offsetMax = new Vector2(-106f, 0f);

            voiceStatusText = statusTextGo.AddComponent<TextMeshProUGUI>();
            if (monoFont != null) voiceStatusText.font = monoFont;
            else if (runtimeUiFont != null) voiceStatusText.font = runtimeUiFont;
            voiceStatusText.fontSize = 12.5f;
            voiceStatusText.fontStyle = FontStyles.Bold;
            voiceStatusText.alignment = TextAlignmentOptions.MidlineLeft;
            voiceStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#00E5FF>BỘ ĐÀM PHI HÀNH ĐOÀN</color></b> <color=#556677>// 142.8 MHz</color>",
                "<b><color=#00E5FF>CREW TRANSCEIVER</color></b> <color=#556677>// 142.8 MHz</color>");

            // Real VU meter bar on right side of Header
            GameObject meterTrackGo = new GameObject("VoiceMeterTrack", typeof(RectTransform), typeof(Image));
            meterTrackGo.transform.SetParent(headerGo.transform, false);
            RectTransform trackRt = meterTrackGo.GetComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(1f, 0.5f);
            trackRt.anchorMax = new Vector2(1f, 0.5f);
            trackRt.pivot = new Vector2(1f, 0.5f);
            trackRt.anchoredPosition = new Vector2(-10f, 0f);
            trackRt.sizeDelta = new Vector2(86f, 8f);
            meterTrackGo.GetComponent<Image>().color = new Color(0.03f, 0.06f, 0.10f, 1f);

            GameObject meterFillGo = new GameObject("VoiceMeterFill", typeof(RectTransform), typeof(Image));
            meterFillGo.transform.SetParent(meterTrackGo.transform, false);
            RectTransform fillRt = meterFillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            voiceMeterFill = meterFillGo.GetComponent<Image>();
            voiceMeterFill.sprite = GetOrCreateWhitePixelSprite();
            voiceMeterFill.type = Image.Type.Filled;
            voiceMeterFill.fillMethod = Image.FillMethod.Horizontal;
            voiceMeterFill.fillOrigin = 0;
            voiceMeterFill.fillAmount = 0f;
            voiceMeterFill.color = new Color(0f, 1f, 0.8f, 1f);

            // 3. Scrollable Message View with RectMask2D + Auto-Sizing Content
            GameObject scrollGo = new GameObject("MessagesScrollView");
            scrollGo.transform.SetParent(chatRoot.transform, false);
            RectTransform scrollRt = scrollGo.AddComponent<RectTransform>();
            scrollRt.anchorMin = new Vector2(0f, 0f);
            scrollRt.anchorMax = new Vector2(1f, 1f);
            scrollRt.offsetMin = new Vector2(10f, 40f);
            scrollRt.offsetMax = new Vector2(-10f, -32f);

            scrollGo.AddComponent<RectMask2D>();
            scrollRect = scrollGo.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 20f;

            // Content Text anchored top-stretch with ContentSizeFitter so long chat logs scroll smoothly
            GameObject contentGo = new GameObject("ContentText");
            contentGo.transform.SetParent(scrollGo.transform, false);
            RectTransform contentRt = contentGo.AddComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0f, 1f);
            contentRt.anchorMax = new Vector2(1f, 1f);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = new Vector2(0f, 0f);

            ContentSizeFitter csf = contentGo.AddComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            messagesLogText = contentGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) messagesLogText.font = runtimeUiFont;
            messagesLogText.fontSize = 13.5f;
            messagesLogText.lineSpacing = 4f;
            messagesLogText.alignment = TextAlignmentOptions.TopLeft;
            messagesLogText.textWrappingMode = TextWrappingModes.Normal;
            messagesLogText.overflowMode = TextOverflowModes.Overflow;
            messagesLogText.text = string.Empty;

            scrollRect.content = contentRt;

            // 4. Input Field Container
            GameObject inputGo = new GameObject("ChatInputField");
            inputGo.transform.SetParent(chatRoot.transform, false);
            RectTransform inputRt = inputGo.AddComponent<RectTransform>();
            inputRt.anchorMin = new Vector2(0f, 0f);
            inputRt.anchorMax = new Vector2(1f, 0f);
            inputRt.pivot = new Vector2(0.5f, 0f);
            inputRt.anchoredPosition = new Vector2(0f, 5f);
            inputRt.sizeDelta = new Vector2(-16f, 30f);

            inputGo.AddComponent<Image>();
            SciFiUiTheme.ApplyBeveledControl(inputGo, SciFiUiTheme.InputBg, SciFiUiTheme.BorderSubtle);

            // Input Text Viewport
            GameObject textArea = new GameObject("TextArea");
            textArea.transform.SetParent(inputGo.transform, false);
            RectTransform textAreaRt = textArea.AddComponent<RectTransform>();
            textAreaRt.anchorMin = Vector2.zero;
            textAreaRt.anchorMax = Vector2.one;
            textAreaRt.offsetMin = new Vector2(8f, 2f);
            textAreaRt.offsetMax = new Vector2(-8f, -2f);
            textArea.AddComponent<RectMask2D>();

            // Input Text
            GameObject textGo = new GameObject("Text");
            textGo.transform.SetParent(textArea.transform, false);
            RectTransform textRt = textGo.AddComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;

            TextMeshProUGUI inputText = textGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) inputText.font = runtimeUiFont;
            inputText.fontSize = 13f;
            inputText.color = Color.white;
            inputText.alignment = TextAlignmentOptions.MidlineLeft;

            // Placeholder Text
            GameObject placeholderGo = new GameObject("Placeholder");
            placeholderGo.transform.SetParent(textArea.transform, false);
            RectTransform phRt = placeholderGo.AddComponent<RectTransform>();
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            phRt.offsetMin = Vector2.zero;
            phRt.offsetMax = Vector2.zero;

            TextMeshProUGUI placeholderText = placeholderGo.AddComponent<TextMeshProUGUI>();
            if (runtimeUiFont != null) placeholderText.font = runtimeUiFont;
            placeholderText.fontSize = 13f;
            placeholderText.fontStyle = FontStyles.Italic;
            placeholderText.color = new Color(0.45f, 0.55f, 0.65f, 0.8f);
            placeholderText.text = TheLastSignal.Core.GameLocalization.Text("Nhấn [ENTER] để nhập tin nhắn...", "Press [ENTER] to type a message...");
            placeholderText.alignment = TextAlignmentOptions.MidlineLeft;

            inputGo.SetActive(false);
            inputField = inputGo.AddComponent<TMP_InputField>();
            inputField.textViewport = textAreaRt;
            inputField.textComponent = inputText;
            inputField.placeholder = placeholderText;
            if (runtimeUiFont != null) inputField.fontAsset = runtimeUiFont;
            inputField.characterLimit = 120;
            inputField.lineType = TMP_InputField.LineType.SingleLine;
            inputGo.SetActive(true);

            if (chatRoot != null && chatRoot.TryGetComponent(out RectTransform existingRootRt))
            {
                existingRootRt.anchoredPosition = new Vector2(24f, Mathf.Max(170f, existingRootRt.anchoredPosition.y));
            }
            EnsureTauntAndModeControls();
        }

        private void EnsureTauntAndModeControls()
        {
            if (chatRoot == null) return;
            if (!VietnameseUiFontUtility.IsValid(runtimeUiFont))
            {
                runtimeUiFont = VietnameseUiFontUtility.GetSharedFont();
            }

            if (channelModeButton == null)
            {
                GameObject modeBtnGo = new GameObject("ChannelModeBtn");
                modeBtnGo.transform.SetParent(chatRoot.transform, false);
                RectTransform modeRt = modeBtnGo.AddComponent<RectTransform>();
                modeRt.anchorMin = new Vector2(0f, 0f);
                modeRt.anchorMax = new Vector2(0f, 0f);
                modeRt.pivot = new Vector2(0f, 0f);
                modeRt.anchoredPosition = new Vector2(8f, 5f);
                modeRt.sizeDelta = new Vector2(84f, 30f);

                Image modeBg = modeBtnGo.AddComponent<Image>();
                SciFiUiTheme.ApplyBeveledControl(modeBtnGo, new Color(0.08f, 0.24f, 0.34f, 0.95f), SciFiUiTheme.BorderCyan);

                channelModeButton = modeBtnGo.AddComponent<Button>();
                channelModeButton.targetGraphic = modeBg;
                channelModeButton.onClick.AddListener(() =>
                {
                    if (IsLocalMonster())
                    {
                        if (isTauntPickerOpen) CloseTauntPicker();
                        else OpenTauntPicker();
                        return;
                    }

                    ChatChannelMode next = currentMode == ChatChannelMode.Team ? ChatChannelMode.Taunt : ChatChannelMode.Team;
                    SwitchChannelMode(next, focusAfter: true);
                });

                GameObject modeTxtGo = new GameObject("Label");
                modeTxtGo.transform.SetParent(modeBtnGo.transform, false);
                RectTransform modeTxtRt = modeTxtGo.AddComponent<RectTransform>();
                modeTxtRt.anchorMin = Vector2.zero;
                modeTxtRt.anchorMax = Vector2.one;
                modeTxtRt.offsetMin = new Vector2(2f, 0f);
                modeTxtRt.offsetMax = new Vector2(-2f, 0f);

                channelModeButtonText = modeTxtGo.AddComponent<TextMeshProUGUI>();
                if (runtimeUiFont != null) channelModeButtonText.font = runtimeUiFont;
                channelModeButtonText.fontSize = 12.5f;
                channelModeButtonText.fontStyle = FontStyles.Bold;
                channelModeButtonText.alignment = TextAlignmentOptions.Center;
            }

            if (inputField != null)
            {
                RectTransform inputRt = inputField.GetComponent<RectTransform>();
                if (inputRt != null)
                {
                    inputRt.anchorMin = new Vector2(0f, 0f);
                    inputRt.anchorMax = new Vector2(1f, 0f);
                    inputRt.offsetMin = new Vector2(96f, 5f);
                    inputRt.offsetMax = new Vector2(-8f, 35f);
                }
            }

            if (tauntPickerRoot == null)
            {
                tauntPickerRoot = new GameObject("TauntPickerPanel");
                tauntPickerRoot.transform.SetParent(chatRoot.transform, false);
                RectTransform pickerRt = tauntPickerRoot.AddComponent<RectTransform>();
                pickerRt.anchorMin = new Vector2(0f, 0f);
                pickerRt.anchorMax = new Vector2(1f, 0f);
                pickerRt.offsetMin = new Vector2(8f, 40f);
                pickerRt.offsetMax = new Vector2(-8f, 200f);

                Image pickerBg = tauntPickerRoot.AddComponent<Image>();
                pickerBg.color = new Color(0.05f, 0.08f, 0.14f, 0.96f);

                VerticalLayoutGroup vlg = tauntPickerRoot.AddComponent<VerticalLayoutGroup>();
                vlg.padding = new RectOffset(6, 6, 6, 6);
                vlg.spacing = 4f;
                vlg.childControlWidth = true;
                vlg.childControlHeight = true;
                vlg.childForceExpandWidth = true;
                vlg.childForceExpandHeight = true;

                int count = SurvivorCommsAgent.TauntPresetCount;
                tauntPresetButtons.Clear();
                tauntPresetTexts.Clear();

                for (int i = 0; i < count; i++)
                {
                    byte idx = (byte)i;
                    GameObject btnGo = new GameObject($"TauntBtn_{i + 1}");
                    btnGo.transform.SetParent(tauntPickerRoot.transform, false);

                    Image btnImg = btnGo.AddComponent<Image>();
                    btnImg.color = new Color(0.11f, 0.16f, 0.25f, 0.95f);

                    Button btn = btnGo.AddComponent<Button>();
                    btn.targetGraphic = btnImg;
                    btn.onClick.AddListener(() => SubmitTaunt(idx));
                    tauntPresetButtons.Add(btn);

                    GameObject labelGo = new GameObject("Label");
                    labelGo.transform.SetParent(btnGo.transform, false);
                    RectTransform labelRt = labelGo.AddComponent<RectTransform>();
                    labelRt.anchorMin = Vector2.zero;
                    labelRt.anchorMax = Vector2.one;
                    labelRt.offsetMin = new Vector2(8f, 1f);
                    labelRt.offsetMax = new Vector2(-8f, -1f);

                    TextMeshProUGUI label = labelGo.AddComponent<TextMeshProUGUI>();
                    if (runtimeUiFont != null) label.font = runtimeUiFont;
                    label.fontSize = 12f;
                    label.color = new Color(0.92f, 0.95f, 1f, 1f);
                    label.alignment = TextAlignmentOptions.MidlineLeft;
                    label.overflowMode = TextOverflowModes.Ellipsis;
                    tauntPresetTexts.Add(label);
                }

                tauntPickerRoot.SetActive(false);
            }

            VietnameseUiFontUtility.EnsureValidFonts(chatRoot);
            RefreshChannelModeUI();
        }

        private Sprite GetOrCreateWhitePixelSprite()
        {
            if (runtimeWhiteSprite != null && runtimeWhiteTex != null)
            {
                return runtimeWhiteSprite;
            }
            if (runtimeWhiteTex == null)
            {
                runtimeWhiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                runtimeWhiteTex.SetPixel(0, 0, Color.white);
                runtimeWhiteTex.Apply();
            }
            runtimeWhiteSprite = Sprite.Create(runtimeWhiteTex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
            return runtimeWhiteSprite;
        }

        /// <summary>
        /// Global helper to spawn or fetch the SurvivorChatUI in the scene.
        /// </summary>
        public static SurvivorChatUI GetOrCreateInstance()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return null;
            }

            if (Instance != null) return Instance;

            SurvivorChatUI found = FindAnyObjectByType<SurvivorChatUI>();
            if (found != null)
            {
                Instance = found;
                return Instance;
            }

            GameObject uiGo = new GameObject("SurvivorChatUI");
            SurvivorChatUI created = uiGo.AddComponent<SurvivorChatUI>();
            if (created != null && created.chatRoot == null)
            {
                created.EnsureCanvasAndHierarchy();
            }
            return created;
        }
    }
}
