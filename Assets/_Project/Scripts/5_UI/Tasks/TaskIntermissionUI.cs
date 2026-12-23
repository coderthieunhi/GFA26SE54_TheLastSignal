using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;

namespace TheLastSignal.UI.Tasks
{
    /// <summary>
    /// Tactile Sci-Fi Brutalist Intermission Screen displayed between multi-stage minigame steps.
    /// Provides clear feedback on current station progress, operator role quotas (3 for Engineer, 5 for others),
    /// and allows players to choose between proceeding immediately [SPACE] or disengaging to look around and save progress [ESC].
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class TaskIntermissionUI : MonoBehaviour
    {
        private static TaskIntermissionUI _instance;
        public static TaskIntermissionUI Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = UnityEngine.Object.FindAnyObjectByType<TaskIntermissionUI>(FindObjectsInactive.Include);
                }
                return _instance;
            }
            private set => _instance = value;
        }

        [Header("UI Panels")]
        [SerializeField] private GameObject rootPanel;
        [SerializeField] private TextMeshProUGUI stationTitleText;
        [SerializeField] private TextMeshProUGUI operatorRoleText;
        [SerializeField] private TextMeshProUGUI progressSummaryText;
        [SerializeField] private TextMeshProUGUI nextSubTaskText;
        [SerializeField] private Image[] pipelineLeds = new Image[6];
        [SerializeField] private TextMeshProUGUI[] pipelineLedLabels = new TextMeshProUGUI[6];
        [SerializeField] private Button continueButton;
        [SerializeField] private Button exitButton;

        [Header("Audio")]
        [SerializeField] private AudioSource audioSource;

        private Action onContinueCallback;
        private Action onExitCallback;
        private PlayerController activePlayer;
        private TaskLocation activeStation;
        private int lastCurrentSteps;
        private int lastTargetSteps;
        private string lastNextTaskName = string.Empty;
        private bool isDisplaying = false;

        private AudioClip intermissionBeepClip;
        private AudioClip clickClip;

        // Visual Colors
        private readonly Color LedCompleted = new Color(0f, 1f, 0.50f, 1f); // Neon Green
        private readonly Color LedCurrent = new Color(0f, 0.90f, 1f, 1f);   // Neon Cyan
        private readonly Color LedPending = new Color(0.18f, 0.22f, 0.28f, 1f); // Slate Inactive

        public bool IsOpen => rootPanel != null && rootPanel.activeSelf;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;

            EnsureCanvasSorting();
            EnsureAudio();
            GenerateProceduralAudio();

            if (continueButton != null)
            {
                continueButton.onClick.RemoveAllListeners();
                continueButton.onClick.AddListener(TriggerContinue);
            }

            if (exitButton != null)
            {
                exitButton.onClick.RemoveAllListeners();
                exitButton.onClick.AddListener(TriggerExit);
            }

            if (rootPanel != null)
            {
                rootPanel.SetActive(false);
            }
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (IsOpen && isDisplaying)
            {
                RefreshLocalizedText();
            }
        }

        private void OnDestroy()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            if (_instance == this)
            {
                _instance = null;
            }
            if (intermissionBeepClip != null) { Destroy(intermissionBeepClip); intermissionBeepClip = null; }
            if (clickClip != null) { Destroy(clickClip); clickClip = null; }
        }

        private void Update()
        {
            if (!IsOpen || !isDisplaying || TheLastSignal.UI.SurvivorChatUI.IsTyping) return;

            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null)
            {
                // Space or E or Enter: Continue to next sub-task (guard: don't fire while Pause/BugReport is open)
                if (!TheLastSignal.UI.PauseMenuUI.IsPaused && !TheLastSignal.UI.BugReportUI.IsAnyOpen &&
                    (kb.spaceKey.wasPressedThisFrame || kb.eKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame))
                {
                    TriggerContinue();
                    return;
                }

                // Escape: Disengage and save progress (guard: don't fire while Pause Menu is open)
                if (kb.escapeKey.wasPressedThisFrame && !TheLastSignal.UI.PauseMenuUI.IsPaused)
                {
                    TriggerExit();
                    return;
                }
            }
        }

        public void ShowIntermission(PlayerController player, TaskLocation taskLocation, int currentSteps, int targetSteps,
                                     string nextTaskName, Action onContinue, Action onExit)
        {
            if (player == null)
            {
                player = PlayerController.Local ?? UnityEngine.Object.FindAnyObjectByType<PlayerController>();
            }

            activePlayer = player;
            activeStation = taskLocation;
            lastCurrentSteps = currentSteps;
            lastTargetSteps = Mathf.Max(1, targetSteps);
            lastNextTaskName = nextTaskName ?? string.Empty;
            onContinueCallback = onContinue;
            onExitCallback = onExit;
            isDisplaying = true;

            EnsureCanvasSorting();

            if (activePlayer != null)
            {
                activePlayer.SetControlEnabled(false);
            }

            RefreshLocalizedText();

            if (rootPanel != null)
            {
                rootPanel.SetActive(true);
                TheLastSignal.UI.VietnameseUiFontUtility.EnsureValidFonts(rootPanel);
            }

            PlaySfx(intermissionBeepClip);
        }

        private void RefreshLocalizedText()
        {
            string roleName = activePlayer != null && activePlayer.TryGetComponent(out PlayerRole r)
                ? GameLocalization.LocalizeRole(r.Role).ToUpperInvariant()
                : GameLocalization.Text("HẬU CẦN", "LOGISTICS");

            if (rootPanel != null)
            {
                VietnameseUiFontUtility.EnsureValidFonts(rootPanel);
                Transform hT = rootPanel.transform.Find("TerminalBox/HeaderTitle");
                if (hT != null && hT.TryGetComponent(out TextMeshProUGUI hTmp))
                    hTmp.text = GameLocalization.Text("HOÀN THÀNH BƯỚC SỬA TRẠM", "STEP COMPLETED");
                Transform sT = rootPanel.transform.Find("TerminalBox/SubHeader");
                if (sT != null && sT.TryGetComponent(out TextMeshProUGUI sTmp))
                    sTmp.text = GameLocalization.Text("ĐÃ LƯU TIẾN ĐỘ — BẠN CÓ THỂ TIẾP TỤC HOẶC RỜI ĐI AN TOÀN", "PROGRESS SAVED — CONTINUE OR DISENGAGE ANYTIME");
            }

            if (stationTitleText != null)
            {
                string stationName = activeStation != null
                    ? activeStation.LocalizedStationName.ToUpperInvariant()
                    : GameLocalization.Text("TRẠM MÁY", "STATION");
                stationTitleText.text = GameLocalization.Text(
                    $"TRẠM: <color=#00E5FF>{stationName}</color>",
                    $"STATION: <color=#00E5FF>{stationName}</color>");
            }

            if (operatorRoleText != null)
            {
                operatorRoleText.text = GameLocalization.Text(
                    $"VAI TRÒ: <color=#FFA026><b>{roleName}</b></color> (YÊU CẦU: {lastTargetSteps} BƯỚC)",
                    $"OPERATOR ROLE: <color=#FFA026><b>{roleName}</b></color> ({lastTargetSteps} STEPS REQUIRED)");
            }

            if (progressSummaryText != null)
            {
                int percent = Mathf.RoundToInt(((float)lastCurrentSteps / lastTargetSteps) * 100f);
                progressSummaryText.text = GameLocalization.Text(
                    $"TIẾN ĐỘ: <color=#00FF7F><b>{lastCurrentSteps} / {lastTargetSteps}</b></color> ({percent}%)",
                    $"PROGRESS: <color=#00FF7F><b>{lastCurrentSteps} / {lastTargetSteps}</b></color> ({percent}%)");
            }

            if (nextSubTaskText != null)
            {
                string resolvedNext = activeStation != null
                    ? activeStation.GetMinigameDisplayName(activeStation.GetCurrentSubTaskType())
                    : lastNextTaskName;
                nextSubTaskText.text = GameLocalization.Text(
                    $"NHIỆM VỤ TIẾP: <color=#00E5FF><b>{resolvedNext}</b></color>",
                    $"NEXT TASK: <color=#00E5FF><b>{resolvedNext}</b></color>");
            }

            if (pipelineLeds != null)
            {
                int visibleLeds = Mathf.Clamp(lastTargetSteps, 1, pipelineLeds.Length);
                float spacing = visibleLeds >= 6 ? 105f : 120f;
                float startX = -((visibleLeds - 1) * spacing * 0.5f);

                for (int i = 0; i < pipelineLeds.Length; i++)
                {
                    if (pipelineLeds[i] == null) continue;

                    bool show = i < visibleLeds;
                    pipelineLeds[i].gameObject.SetActive(show);
                    if (!show) continue;

                    RectTransform ledRt = pipelineLeds[i].rectTransform;
                    ledRt.anchoredPosition = new Vector2(startX + i * spacing, -12);

                    if (i < lastCurrentSteps)
                    {
                        pipelineLeds[i].color = LedCompleted;
                        if (pipelineLedLabels != null && i < pipelineLedLabels.Length && pipelineLedLabels[i] != null)
                            pipelineLedLabels[i].text = GameLocalization.Text("XONG", "DONE");
                    }
                    else if (i == lastCurrentSteps)
                    {
                        pipelineLeds[i].color = LedCurrent;
                        if (pipelineLedLabels != null && i < pipelineLedLabels.Length && pipelineLedLabels[i] != null)
                            pipelineLedLabels[i].text = GameLocalization.Text("TIẾP", "NEXT");
                    }
                    else
                    {
                        pipelineLeds[i].color = LedPending;
                        if (pipelineLedLabels != null && i < pipelineLedLabels.Length && pipelineLedLabels[i] != null)
                            pipelineLedLabels[i].text = $"[{i + 1}]";
                    }
                }
            }

            if (continueButton != null)
            {
                continueButton.onClick.RemoveAllListeners();
                continueButton.onClick.AddListener(TriggerContinue);
                TextMeshProUGUI cTmp = continueButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (cTmp != null) cTmp.text = GameLocalization.Text("TIẾP TỤC [SPACE]", "CONTINUE [SPACE]");
            }

            if (exitButton != null)
            {
                exitButton.onClick.RemoveAllListeners();
                exitButton.onClick.AddListener(TriggerExit);
                TextMeshProUGUI eTmp = exitButton.GetComponentInChildren<TextMeshProUGUI>(true);
                if (eTmp != null) eTmp.text = GameLocalization.Text("RỜI & LƯU TIẾN ĐỘ [ESC]", "DISENGAGE & SAVE [ESC]");
            }
        }

        public void TriggerContinue()
        {
            if (!isDisplaying) return;
            isDisplaying = false;

            ProceduralAudioUtility.PlayUiOneShot(clickClip, 0.72f);

            if (rootPanel != null)
            {
                rootPanel.SetActive(false);
            }

            Action continueAction = onContinueCallback;
            onContinueCallback = null;
            onExitCallback = null;

            continueAction?.Invoke();
        }

        public void TriggerExit()
        {
            if (!isDisplaying) return;
            isDisplaying = false;

            ProceduralAudioUtility.PlayUiOneShot(clickClip, 0.72f);

            if (rootPanel != null)
            {
                rootPanel.SetActive(false);
            }

            if (activePlayer != null &&
                (!activePlayer.TryGetComponent(out TheLastSignal.Entities.Player.PlayerHealth ph) || ph.IsAlive || ph.IsDowned) &&
                (TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying) &&
                !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible)
            {
                activePlayer.SetControlEnabled(true);
            }
            activePlayer = null;
            activeStation = null;

            Action exitAction = onExitCallback;
            onContinueCallback = null;
            onExitCallback = null;

            exitAction?.Invoke();
        }

        #region Audio & Hierarchy Builder

        private void EnsureAudio()
        {
            if (audioSource == null)
            {
                audioSource = GetComponent<AudioSource>();
                if (audioSource == null)
                {
                    audioSource = gameObject.AddComponent<AudioSource>();
                }
            }
            ProceduralAudioUtility.Configure2DSource(audioSource, false);
        }

        private void GenerateProceduralAudio()
        {
            if (intermissionBeepClip == null)
            {
                intermissionBeepClip = CreateChordTone();
            }
            if (clickClip == null)
            {
                clickClip = CreateTickTone();
            }
        }

        private void PlaySfx(AudioClip clip)
        {
            if (audioSource != null && clip != null)
            {
                audioSource.PlayOneShot(clip, 0.72f);
            }
        }

        private static AudioClip CreateChordTone()
        {
            const int sampleRate = 44100;
            const float duration = 0.45f;
            int samples = (int)(sampleRate * duration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float env = Mathf.Clamp01((duration - t) / duration);
                data[i] = (Mathf.Sin(2f * Mathf.PI * 523.25f * t) * 0.28f +
                           Mathf.Sin(2f * Mathf.PI * 659.25f * t) * 0.27f +
                           Mathf.Sin(2f * Mathf.PI * 783.99f * t) * 0.25f) * env;
            }
            return ProceduralAudioUtility.BuildClip("IntermissionChord", data, sampleRate, 0.005f, 0.045f, 0.80f);
        }

        private static AudioClip CreateTickTone()
        {
            const int sampleRate = 44100;
            const float duration = 0.04f;
            int samples = (int)(sampleRate * duration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float env = 1f - (t / duration);
                data[i] = Mathf.Sin(2f * Mathf.PI * 1200f * t) * 0.35f * env;
            }
            return ProceduralAudioUtility.BuildClip("IntermissionTick", data, sampleRate, 0.002f, 0.008f, 0.68f);
        }

        public void EnsureCanvasSorting()
        {
            if (rootPanel != null)
            {
                Canvas panelCanvas = rootPanel.GetComponent<Canvas>();
                if (panelCanvas == null) panelCanvas = rootPanel.AddComponent<Canvas>();
                panelCanvas.overrideSorting = true;
                panelCanvas.sortingOrder = 150;

                if (rootPanel.GetComponent<GraphicRaycaster>() == null)
                {
                    rootPanel.AddComponent<GraphicRaycaster>();
                }
            }
        }

        public static TaskIntermissionUI GetOrCreateInstance()
        {
            if (Instance != null) return Instance;

            Canvas canvas = null;
            GameObject hudCanvas = GameObject.Find("HUD_Canvas");
            if (hudCanvas != null)
            {
                canvas = hudCanvas.GetComponent<Canvas>();
            }
            if (canvas == null)
            {
                canvas = UnityEngine.Object.FindAnyObjectByType<Canvas>();
            }

            if (canvas == null)
            {
                Debug.LogWarning("[TaskIntermissionUI] No Canvas found in scene.");
                return null;
            }

            _instance = CreateIntermissionUIHierarchy(canvas);
            return _instance;
        }

        public static TaskIntermissionUI CreateIntermissionUIHierarchy(Canvas canvas)
        {
            Sprite bezelSprite = Resources.Load<Sprite>("UI/Tasks/TerminalBezel");

            // Fullscreen dark overlay
            GameObject root = new GameObject("TaskIntermissionPanel", typeof(RectTransform), typeof(AudioSource));
            root.transform.SetParent(canvas.transform, false);
            RectTransform rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;

            // Enforce top-level canvas sorting order below PauseMenuUI (185) and ShadeTerrorHUD (210)
            Canvas panelCanvas = root.AddComponent<Canvas>();
            panelCanvas.overrideSorting = true;
            panelCanvas.sortingOrder = 150;
            root.AddComponent<GraphicRaycaster>();

            Image bgOverlay = root.AddComponent<Image>();
            bgOverlay.color = new Color(0.02f, 0.04f, 0.06f, 0.90f);
            bgOverlay.raycastTarget = true;

            // Center Chassis
            GameObject box = new GameObject("TerminalBox", typeof(RectTransform), typeof(Image));
            box.transform.SetParent(root.transform, false);
            RectTransform boxRect = box.GetComponent<RectTransform>();
            boxRect.sizeDelta = new Vector2(860, 520);
            boxRect.anchoredPosition = Vector2.zero;

            Image boxImg = box.GetComponent<Image>();
            if (bezelSprite != null)
            {
                boxImg.sprite = bezelSprite;
                boxImg.color = Color.white;
            }
            else
            {
                SciFiUiTheme.ApplyChamferedCard(box, SciFiUiTheme.PanelBgDark, SciFiUiTheme.BorderCyan, 2.5f, SciFiUiTheme.AccentCyan);
            }

            // Header Title
            GameObject headerGo = new GameObject("HeaderTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            headerGo.transform.SetParent(box.transform, false);
            RectTransform headerRect = headerGo.GetComponent<RectTransform>();
            headerRect.anchoredPosition = new Vector2(0, 195);
            headerRect.sizeDelta = new Vector2(760, 36);
            TextMeshProUGUI headerTxt = headerGo.GetComponent<TextMeshProUGUI>();
            headerTxt.text = GameLocalization.Text("HOÀN THÀNH BƯỚC SỬA TRẠM", "STEP COMPLETED");
            headerTxt.fontSize = 20;
            headerTxt.alignment = TextAlignmentOptions.Center;
            headerTxt.fontStyle = FontStyles.Bold;
            headerTxt.color = new Color(0.92f, 0.96f, 1f, 1f);

            // Subheader Tagline
            GameObject subHeadGo = new GameObject("SubHeader", typeof(RectTransform), typeof(TextMeshProUGUI));
            subHeadGo.transform.SetParent(box.transform, false);
            RectTransform shr = subHeadGo.GetComponent<RectTransform>();
            shr.anchoredPosition = new Vector2(0, 160);
            shr.sizeDelta = new Vector2(760, 24);
            TextMeshProUGUI sht = subHeadGo.GetComponent<TextMeshProUGUI>();
            sht.text = GameLocalization.Text("ĐÃ LƯU TIẾN ĐỘ — BẠN CÓ THỂ TIẾP TỤC HOẶC RỜI ĐI AN TOÀN", "PROGRESS SAVED — CONTINUE OR DISENGAGE ANYTIME");
            sht.fontSize = 12;
            sht.alignment = TextAlignmentOptions.Center;
            sht.color = new Color(0.4f, 0.7f, 0.95f, 1f);

            // Central Status Housing
            GameObject centerHousing = new GameObject("StatusHousing", typeof(RectTransform), typeof(Image));
            centerHousing.transform.SetParent(box.transform, false);
            RectTransform chRect = centerHousing.GetComponent<RectTransform>();
            chRect.sizeDelta = new Vector2(760, 200);
            chRect.anchoredPosition = new Vector2(0, 30);
            SciFiUiTheme.ApplyChamferedCard(centerHousing, SciFiUiTheme.SubCardBgDark, SciFiUiTheme.BorderSubtle, 0f);

            // Station Title Text
            GameObject stnGo = new GameObject("StationTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            stnGo.transform.SetParent(centerHousing.transform, false);
            RectTransform stnr = stnGo.GetComponent<RectTransform>();
            stnr.anchoredPosition = new Vector2(0, 68);
            stnr.sizeDelta = new Vector2(700, 26);
            TextMeshProUGUI stnt = stnGo.GetComponent<TextMeshProUGUI>();
            stnt.text = "STATION: <color=#00E5FF>GENERATOR A-01</color>";
            stnt.fontSize = 17;
            stnt.fontStyle = FontStyles.Bold;
            stnt.alignment = TextAlignmentOptions.Center;
            stnt.textWrappingMode = TextWrappingModes.NoWrap;
            stnt.enableAutoSizing = true;
            stnt.fontSizeMin = 11f;
            stnt.fontSizeMax = 17f;
            stnt.color = Color.white;

            // Operator Role Text
            GameObject roleGo = new GameObject("OperatorRole", typeof(RectTransform), typeof(TextMeshProUGUI));
            roleGo.transform.SetParent(centerHousing.transform, false);
            RectTransform roler = roleGo.GetComponent<RectTransform>();
            roler.anchoredPosition = new Vector2(0, 38);
            roler.sizeDelta = new Vector2(700, 22);
            TextMeshProUGUI rolet = roleGo.GetComponent<TextMeshProUGUI>();
            rolet.text = "OPERATOR: <color=#FFA026><b>LOGISTICS</b></color> (QUOTA: 5 SUB-TASKS)";
            rolet.fontSize = 13;
            rolet.alignment = TextAlignmentOptions.Center;
            rolet.color = new Color(0.85f, 0.90f, 0.95f, 1f);

            // 6-Stage Pipeline Indicator Box
            Image[] leds = new Image[6];
            TextMeshProUGUI[] ledLabels = new TextMeshProUGUI[6];
            float spacing = 120f;
            float startX = -240f;

            for (int i = 0; i < 6; i++)
            {
                GameObject ledGo = new GameObject($"PipelineLed_{i}", typeof(RectTransform), typeof(Image));
                ledGo.transform.SetParent(centerHousing.transform, false);
                RectTransform lr = ledGo.GetComponent<RectTransform>();
                lr.anchoredPosition = new Vector2(startX + i * spacing, -12);
                lr.sizeDelta = new Vector2(90, 34);
                Image li = ledGo.GetComponent<Image>();
                li.color = new Color(0.18f, 0.22f, 0.28f, 1f);

                Outline lOutline = ledGo.AddComponent<Outline>();
                lOutline.effectColor = new Color(0.25f, 0.35f, 0.45f, 1f);
                lOutline.effectDistance = new Vector2(1, -1);
                leds[i] = li;

                GameObject ltxtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                ltxtGo.transform.SetParent(ledGo.transform, false);
                RectTransform ltr = ltxtGo.GetComponent<RectTransform>();
                ltr.anchorMin = Vector2.zero;
                ltr.anchorMax = Vector2.one;
                ltr.offsetMin = Vector2.zero;
                ltr.offsetMax = Vector2.zero;
                TextMeshProUGUI ltt = ltxtGo.GetComponent<TextMeshProUGUI>();
                ltt.text = $"[{i + 1}]";
                ltt.fontSize = 12;
                ltt.fontStyle = FontStyles.Bold;
                ltt.alignment = TextAlignmentOptions.Center;
                ltt.color = Color.white;
                ledLabels[i] = ltt;
            }

            // Progress Summary Text
            GameObject progGo = new GameObject("ProgressSummary", typeof(RectTransform), typeof(TextMeshProUGUI));
            progGo.transform.SetParent(centerHousing.transform, false);
            RectTransform progr = progGo.GetComponent<RectTransform>();
            progr.anchoredPosition = new Vector2(0, -60);
            progr.sizeDelta = new Vector2(700, 22);
            TextMeshProUGUI progt = progGo.GetComponent<TextMeshProUGUI>();
            progt.text = "PROGRESS: <color=#00FF7F><b>1 / 5</b></color> (20%)";
            progt.fontSize = 14;
            progt.fontStyle = FontStyles.Bold;
            progt.alignment = TextAlignmentOptions.Center;
            progt.color = new Color(0.85f, 0.95f, 1f, 1f);

            // Next Subtask Hint
            GameObject nextGo = new GameObject("NextSubTask", typeof(RectTransform), typeof(TextMeshProUGUI));
            nextGo.transform.SetParent(box.transform, false);
            RectTransform nextr = nextGo.GetComponent<RectTransform>();
            nextr.anchoredPosition = new Vector2(0, -95);
            nextr.sizeDelta = new Vector2(760, 24);
            TextMeshProUGUI nextt = nextGo.GetComponent<TextMeshProUGUI>();
            nextt.text = "NEXT SUB-TASK: <color=#00E5FF><b>VALVE BALANCING</b></color>";
            nextt.fontSize = 13;
            nextt.alignment = TextAlignmentOptions.Center;
            nextt.color = new Color(0.70f, 0.85f, 0.95f, 1f);

            // Button 1: Continue [SPACE]
            GameObject contGo = new GameObject("ContinueButton", typeof(RectTransform), typeof(Image), typeof(Button));
            contGo.transform.SetParent(box.transform, false);
            RectTransform contRect = contGo.GetComponent<RectTransform>();
            contRect.anchoredPosition = new Vector2(180, -165);
            contRect.sizeDelta = new Vector2(340, 52);
            Image contImg = contGo.GetComponent<Image>();
            contImg.color = new Color(0.08f, 0.28f, 0.20f, 1f);

            Outline conto = contGo.AddComponent<Outline>();
            conto.effectColor = new Color(0f, 1f, 0.5f, 0.85f);
            conto.effectDistance = new Vector2(2, -2);
            Button contBtn = contGo.GetComponent<Button>();

            GameObject contTxtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            contTxtGo.transform.SetParent(contGo.transform, false);
            RectTransform ctr = contTxtGo.GetComponent<RectTransform>();
            ctr.anchorMin = Vector2.zero;
            ctr.anchorMax = Vector2.one;
            ctr.offsetMin = Vector2.zero;
            ctr.offsetMax = Vector2.zero;
            TextMeshProUGUI ctt = contTxtGo.GetComponent<TextMeshProUGUI>();
            ctt.text = GameLocalization.Text("TIẾP TỤC [SPACE]", "CONTINUE [SPACE]");
            ctt.fontSize = 15;
            ctt.fontStyle = FontStyles.Bold;
            ctt.alignment = TextAlignmentOptions.Center;
            ctt.color = Color.white;
            ctt.raycastTarget = false;

            // Button 2: Exit & Save [ESC]
            GameObject exitGo = new GameObject("ExitButton", typeof(RectTransform), typeof(Image), typeof(Button));
            exitGo.transform.SetParent(box.transform, false);
            RectTransform exitRect = exitGo.GetComponent<RectTransform>();
            exitRect.anchoredPosition = new Vector2(-180, -165);
            exitRect.sizeDelta = new Vector2(340, 52);
            Image exitImg = exitGo.GetComponent<Image>();
            exitImg.color = new Color(0.18f, 0.12f, 0.12f, 1f);

            Outline exito = exitGo.AddComponent<Outline>();
            exito.effectColor = new Color(0.85f, 0.35f, 0.35f, 0.8f);
            exito.effectDistance = new Vector2(2, -2);
            Button exitBtn = exitGo.GetComponent<Button>();

            GameObject exitTxtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            exitTxtGo.transform.SetParent(exitGo.transform, false);
            RectTransform etr = exitTxtGo.GetComponent<RectTransform>();
            etr.anchorMin = Vector2.zero;
            etr.anchorMax = Vector2.one;
            etr.offsetMin = Vector2.zero;
            etr.offsetMax = Vector2.zero;
            TextMeshProUGUI ett = exitTxtGo.GetComponent<TextMeshProUGUI>();
            ett.text = GameLocalization.Text("RỜI & LƯU TIẾN ĐỘ [ESC]", "DISENGAGE & SAVE [ESC]");
            ett.fontSize = 15;
            ett.fontStyle = FontStyles.Bold;
            ett.alignment = TextAlignmentOptions.Center;
            ett.color = Color.white;
            ett.raycastTarget = false;

            TaskIntermissionUI ui = root.AddComponent<TaskIntermissionUI>();
            ui.rootPanel = root;
            ui.stationTitleText = stnt;
            ui.operatorRoleText = rolet;
            ui.progressSummaryText = progt;
            ui.nextSubTaskText = nextt;
            ui.pipelineLeds = leds;
            ui.pipelineLedLabels = ledLabels;
            ui.continueButton = contBtn;
            ui.exitButton = exitBtn;
            ui.audioSource = root.GetComponent<AudioSource>();

            if (contBtn != null)
            {
                contBtn.onClick.RemoveAllListeners();
                contBtn.onClick.AddListener(ui.TriggerContinue);
            }
            if (exitBtn != null)
            {
                exitBtn.onClick.RemoveAllListeners();
                exitBtn.onClick.AddListener(ui.TriggerExit);
            }

            TheLastSignal.UI.VietnameseUiFontUtility.EnsureValidFonts(root);
            return ui;
        }

        #endregion
    }
}
