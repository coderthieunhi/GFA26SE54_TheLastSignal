using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.EventBus;
using TheLastSignal.Entities.Camera;
using TheLastSignal.Systems.Objectives;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Drives the in-match HUD. Strictly visual — subscribes to EventChannelSO events and never
    /// contains game rules, per ARCHITECTURE_RULES.md Rule 2.
    /// </summary>
    public class HUDManager : MonoBehaviour
    {
        [Header("Events")]
        [SerializeField] private ObjectiveDataEventChannelSO onObjectiveChanged;
        [SerializeField] private GameSessionStateEventChannelSO onGameSessionStateChanged;
        [SerializeField] private FloatEventChannelSO onEvacuationTimerTicked;

        [Header("UI")]
        [SerializeField] private TextMeshProUGUI objectiveText;
        [SerializeField] private TextMeshProUGUI sessionStatusText;
        [SerializeField] private TextMeshProUGUI countdownText;
        [SerializeField] private bool showObjectiveText = true;
        [SerializeField] private Image explosionFlashOverlay;

        private ObjectiveData _lastObjective;
        private Coroutine _flashCoroutine;
        private float _matchStartRealtime;

        // End-of-Match Win/Lose UI Panel (built dynamically if not wired in scene)
        private GameObject endMatchOverlay;
        private Image endMatchAccentBar;
        private TextMeshProUGUI endMatchBadgeText;
        private TextMeshProUGUI endMatchTitleText;
        private TextMeshProUGUI endMatchSubtitleText;
        private TextMeshProUGUI endMatchStatsText;
        private Button endMatchRestartButton;
        private Button endMatchMenuButton;
        private TMP_FontAsset runtimeEndUiFont;

        private void OnEnable()
        {
            // TLS-E03-S01: this entire Canvas is a client-only view (ARCHITECTURE_RULES.md Rule 2/4) —
            // a Dedicated Server has no local player's HUD to draw and must not run this UI at all.
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            if (onObjectiveChanged != null)
            {
                onObjectiveChanged.OnEventRaised += HandleObjectiveChanged;
            }

            if (onGameSessionStateChanged != null)
            {
                onGameSessionStateChanged.OnEventRaised += HandleSessionStateChanged;
            }

            if (onEvacuationTimerTicked != null)
            {
                onEvacuationTimerTicked.OnEventRaised += HandleTimerTicked;
            }
        }

        private void Start()
        {
            if (objectiveText != null && !showObjectiveText)
            {
                objectiveText.gameObject.SetActive(false);
                objectiveText.text = string.Empty;
            }

            if (GameManager.Instance == null)
            {
                return;
            }

            HandleObjectiveChanged(GameManager.Instance.CurrentObjective);
            HandleSessionStateChanged(GameManager.Instance.CurrentState);
        }

        private void OnDestroy()
        {
            if (runtimeEndUiFont != null)
            {
                Destroy(runtimeEndUiFont);
                runtimeEndUiFont = null;
            }
        }

        private void OnDisable()
        {
            if (onObjectiveChanged != null)
            {
                onObjectiveChanged.OnEventRaised -= HandleObjectiveChanged;
            }

            if (onGameSessionStateChanged != null)
            {
                onGameSessionStateChanged.OnEventRaised -= HandleSessionStateChanged;
            }

            if (onEvacuationTimerTicked != null)
            {
                onEvacuationTimerTicked.OnEventRaised -= HandleTimerTicked;
            }
        }

        private void HandleObjectiveChanged(ObjectiveData objective)
        {
            _lastObjective = objective;

            if (objectiveText == null)
            {
                return;
            }

            if (!showObjectiveText)
            {
                objectiveText.gameObject.SetActive(false);
                objectiveText.text = string.Empty;
                return;
            }

            if (!objectiveText.gameObject.activeSelf && !string.IsNullOrEmpty(objective.Description))
            {
                objectiveText.gameObject.SetActive(true);
            }

            objectiveText.text = string.IsNullOrEmpty(objective.Description)
                ? string.Empty
                : $"Objective: {objective.Description} ({objective.Status})";
        }

        private void HandleSessionStateChanged(GameSessionState state)
        {
            if (countdownText != null)
            {
                if (state == GameSessionState.Evacuation)
                {
                    countdownText.gameObject.SetActive(true);
                }
                else
                {
                    countdownText.gameObject.SetActive(false);
                    countdownText.text = string.Empty;
                }
            }

            if (state == GameSessionState.GameStart || state == GameSessionState.Gameplay)
            {
                ResetExplosionFlash();
                HideEndMatchScreen();
                if (state == GameSessionState.Gameplay)
                {
                    _matchStartRealtime = Time.unscaledTime;
                }
            }

            if (state == GameSessionState.Win || state == GameSessionState.GameComplete)
            {
                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
                ShowEndMatchScreen(isVictory: true, isMeltdown: false);
                return;
            }

            if (state == GameSessionState.Lose || state == GameSessionState.GameOver)
            {
                bool isMeltdown = _lastObjective.Status == ObjectiveStatus.Failed
                    && _lastObjective.Id == ObjectiveData.EvacuateObjectiveId;
                if (isMeltdown && state == GameSessionState.Lose)
                {
                    TriggerMeltdownExplosionFeedback();
                }

                if (sessionStatusText != null) sessionStatusText.text = string.Empty;
                ShowEndMatchScreen(isVictory: false, isMeltdown: isMeltdown);
                return;
            }

            if (sessionStatusText == null)
            {
                return;
            }

            switch (state)
            {
                case GameSessionState.Gameplay:
                case GameSessionState.Evacuation:
                    sessionStatusText.text = string.Empty;
                    break;
                case GameSessionState.HostDisconnected:
                    HideEndMatchScreen();
                    sessionStatusText.text = "<b><color=#FFAA00>HOST DISCONNECTED</color></b>\n<size=24>Session Ended — Return to the Lobby to Host or Join a New Game</size>";
                    break;
                default:
                    sessionStatusText.text = string.Empty;
                    break;
            }
        }

        private void ShowEndMatchScreen(bool isVictory, bool isMeltdown)
        {
            if (RoomLobbyUI.IsLobbyVisible)
            {
                return;
            }

            EnsureEndMatchUi();
            if (endMatchOverlay == null)
            {
                return;
            }

            Color accent = isVictory
                ? new Color(0.20f, 0.85f, 0.56f, 1f)
                : new Color(0.95f, 0.28f, 0.28f, 1f);

            if (endMatchAccentBar != null) endMatchAccentBar.color = accent;
            if (endMatchBadgeText != null)
            {
                endMatchBadgeText.color = accent;
                endMatchBadgeText.text = isVictory ? "MISSION ACCOMPLISHED" : "SIGNAL LOST";
            }

            if (endMatchTitleText != null)
            {
                endMatchTitleText.color = isVictory ? new Color(0.32f, 0.94f, 0.66f, 1f) : new Color(1.0f, 0.36f, 0.36f, 1f);
                endMatchTitleText.text = isVictory
                    ? "CHIẾN THẮNG"
                    : (isMeltdown ? "LÒ PHẢN ỨNG PHÁT NỔ" : "THẤT BẠI");
            }

            if (endMatchSubtitleText != null)
            {
                endMatchSubtitleText.text = isVictory
                    ? "Bạn đã kích hoạt lò phản ứng và thoát về phòng an toàn thành công!"
                    : (isMeltdown
                        ? "Không kịp quay về phòng an toàn trước khi lò phản ứng phát nổ."
                        : "Bạn đã bị The Shade hạ gục trong trạm nghiên cứu.");
            }

            if (endMatchStatsText != null)
            {
                float elapsed = _matchStartRealtime > 0f ? Mathf.Max(0f, Time.unscaledTime - _matchStartRealtime) : 0f;
                int mins = Mathf.FloorToInt(elapsed / 60f);
                int secs = Mathf.FloorToInt(elapsed % 60f);
                endMatchStatsText.text = $"Thời gian sinh tồn: {mins:00}:{secs:00}";
            }

            if (endMatchRestartButton != null)
            {
                bool canHostRestart = GameManager.Instance == null || GameManager.Instance.IsHostAuthoritative;
                endMatchRestartButton.gameObject.SetActive(canHostRestart);
                endMatchRestartButton.interactable = canHostRestart;
            }

            endMatchOverlay.SetActive(true);
            endMatchOverlay.transform.SetAsLastSibling();
        }

        private void HideEndMatchScreen()
        {
            if (endMatchOverlay != null && endMatchOverlay.activeSelf)
            {
                endMatchOverlay.SetActive(false);
            }
        }

        private void OnEndMatchRestartClicked()
        {
            HideEndMatchScreen();
            if (sessionStatusText != null) sessionStatusText.text = string.Empty;
            GameManager.Instance?.RestartSession();
        }

        private void OnEndMatchMenuClicked()
        {
            HideEndMatchScreen();
            if (sessionStatusText != null) sessionStatusText.text = string.Empty;
            ResetExplosionFlash();
            GameManager.Instance?.ReturnToMenu();
            RoomLobbyUI.ReturnToMainMenu();
        }

        private void EnsureEndMatchUi()
        {
            if (endMatchOverlay != null) return;

            if (runtimeEndUiFont == null)
            {
                runtimeEndUiFont = ResolveVietnameseUiFont();
            }

            // Ensure EventSystem exists for button clicks
            if (FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>(FindObjectsInactive.Exclude) == null)
            {
                GameObject esGo = new GameObject("EventSystem", typeof(UnityEngine.EventSystems.EventSystem));
                var inputModule = esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
                inputModule.AssignDefaultActions();
            }

            endMatchOverlay = new GameObject("EndMatchOverlay", typeof(RectTransform), typeof(Image));
            endMatchOverlay.transform.SetParent(transform, false);
            RectTransform overlayRt = endMatchOverlay.GetComponent<RectTransform>();
            overlayRt.anchorMin = Vector2.zero;
            overlayRt.anchorMax = Vector2.one;
            overlayRt.offsetMin = Vector2.zero;
            overlayRt.offsetMax = Vector2.zero;
            endMatchOverlay.GetComponent<Image>().color = new Color(0.02f, 0.03f, 0.06f, 0.80f);

            GameObject card = new GameObject("EndMatchCard", typeof(RectTransform), typeof(Image));
            card.transform.SetParent(endMatchOverlay.transform, false);
            RectTransform cardRt = card.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.sizeDelta = new Vector2(580f, 310f);
            card.GetComponent<Image>().color = new Color(0.055f, 0.082f, 0.135f, 0.98f);

            Outline outline = card.AddComponent<Outline>();
            outline.effectColor = new Color(0.22f, 0.55f, 0.82f, 0.65f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            GameObject accentGo = new GameObject("AccentBar", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(card.transform, false);
            RectTransform accRt = accentGo.GetComponent<RectTransform>();
            accRt.anchorMin = new Vector2(0f, 1f);
            accRt.anchorMax = new Vector2(1f, 1f);
            accRt.pivot = new Vector2(0.5f, 1f);
            accRt.sizeDelta = new Vector2(0f, 5f);
            accRt.anchoredPosition = Vector2.zero;
            endMatchAccentBar = accentGo.GetComponent<Image>();

            endMatchBadgeText = CreateModalLabel(card.transform, "Badge", new Vector2(0f, -24f), new Vector2(520f, 22f), 12f, FontStyles.Bold, new Color(0.55f, 0.78f, 0.95f, 1f));
            endMatchTitleText = CreateModalLabel(card.transform, "Title", new Vector2(0f, -66f), new Vector2(520f, 46f), 34f, FontStyles.Bold, Color.white);
            endMatchSubtitleText = CreateModalLabel(card.transform, "Subtitle", new Vector2(0f, -126f), new Vector2(510f, 52f), 16.5f, FontStyles.Normal, new Color(0.84f, 0.90f, 0.97f, 1f));
            endMatchSubtitleText.textWrappingMode = TextWrappingModes.Normal;
            endMatchStatsText = CreateModalLabel(card.transform, "Stats", new Vector2(0f, -184f), new Vector2(500f, 24f), 14f, FontStyles.Bold, new Color(0.60f, 0.72f, 0.84f, 1f));

            endMatchRestartButton = CreateModalButton(
                card.transform,
                "Btn_PlayAgain",
                "CHƠI LẠI",
                new Vector2(-118f, -250f),
                new Vector2(210f, 48f),
                new Color(0.11f, 0.56f, 0.42f, 1f),
                OnEndMatchRestartClicked);

            endMatchMenuButton = CreateModalButton(
                card.transform,
                "Btn_MainMenu",
                "VỀ MENU CHÍNH",
                new Vector2(118f, -250f),
                new Vector2(210f, 48f),
                new Color(0.18f, 0.28f, 0.42f, 1f),
                OnEndMatchMenuClicked);

            endMatchOverlay.SetActive(false);
        }

        private TextMeshProUGUI CreateModalLabel(Transform parent, string name, Vector2 topAnchoredPos, Vector2 size, float fontSize, FontStyles style, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = topAnchoredPos;
            rt.sizeDelta = size;

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.raycastTarget = false;
            return tmp;
        }

        private Button CreateModalButton(Transform parent, string name, string label, Vector2 topAnchoredPos, Vector2 size, Color bgColor, UnityEngine.Events.UnityAction onClick)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = topAnchoredPos;
            rt.sizeDelta = size;

            Image img = go.GetComponent<Image>();
            img.color = bgColor;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.16f, 1.16f, 1.16f, 1f);
            cb.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f);
            btn.colors = cb;
            btn.onClick.AddListener(onClick);

            GameObject txtGo = new GameObject("Text", typeof(RectTransform));
            txtGo.transform.SetParent(go.transform, false);
            RectTransform txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;

            TextMeshProUGUI tmp = txtGo.AddComponent<TextMeshProUGUI>();
            if (runtimeEndUiFont != null) tmp.font = runtimeEndUiFont;
            tmp.text = label;
            tmp.fontSize = 16f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            return btn;
        }

        private static TMP_FontAsset ResolveVietnameseUiFont()
        {
            const string probeText = "AÀÁẠộờưĐƠ";
            string[] preferredFamilies = { "Segoe UI", "Arial", "Tahoma", "Helvetica Neue", "Helvetica", "Verdana" };
            var installed = new System.Collections.Generic.HashSet<string>(Font.GetOSInstalledFontNames(), System.StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < preferredFamilies.Length; i++)
            {
                string family = preferredFamilies[i];
                if (!installed.Contains(family)) continue;

                TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(family, "Regular", 44);
                if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                {
                    candidate.hideFlags = HideFlags.DontSave;
                    return candidate;
                }
                if (candidate != null) Destroy(candidate);
            }

            string[] osPaths = Font.GetPathsToOSFonts();
            string[] pathHints = { "segoeui.ttf", "arial.ttf", "tahoma.ttf", "helveticaneue", "sfns.ttf" };
            for (int h = 0; h < pathHints.Length; h++)
            {
                for (int p = 0; p < osPaths.Length; p++)
                {
                    string fontPath = osPaths[p];
                    if (fontPath.IndexOf(pathHints[h], System.StringComparison.OrdinalIgnoreCase) < 0) continue;

                    TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(
                        fontPath, 0, 44, 5,
                        UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                    if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                    {
                        candidate.hideFlags = HideFlags.DontSave;
                        return candidate;
                    }
                    if (candidate != null) Destroy(candidate);
                }
            }

            return null;
        }

        private void TriggerMeltdownExplosionFeedback()
        {
            CameraFollow.Shake(1.0f, 0.45f);
            EnsureFlashOverlay();
            if (explosionFlashOverlay == null)
            {
                return;
            }

            if (_flashCoroutine != null)
            {
                StopCoroutine(_flashCoroutine);
            }
            _flashCoroutine = StartCoroutine(PlayMeltdownFlashRoutine());
        }

        private void EnsureFlashOverlay()
        {
            if (explosionFlashOverlay != null)
            {
                return;
            }

            GameObject go = new GameObject("MeltdownExplosionFlash");
            go.transform.SetParent(transform, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            explosionFlashOverlay = go.AddComponent<Image>();
            explosionFlashOverlay.raycastTarget = false;
            explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
            explosionFlashOverlay.gameObject.SetActive(false);
        }

        private void ResetExplosionFlash()
        {
            if (_flashCoroutine != null)
            {
                StopCoroutine(_flashCoroutine);
                _flashCoroutine = null;
            }
            if (explosionFlashOverlay != null)
            {
                explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
                explosionFlashOverlay.gameObject.SetActive(false);
            }
        }

        private IEnumerator PlayMeltdownFlashRoutine()
        {
            explosionFlashOverlay.gameObject.SetActive(true);
            float duration = 1.15f;
            float elapsed = 0f;
            Color peakColor = new Color(1f, 0.82f, 0.42f, 0.92f);
            Color midColor = new Color(0.95f, 0.25f, 0.10f, 0.55f);

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                Color c = t < 0.25f
                    ? Color.Lerp(peakColor, midColor, t / 0.25f)
                    : Color.Lerp(midColor, new Color(0.95f, 0.15f, 0.05f, 0f), (t - 0.25f) / 0.75f);
                explosionFlashOverlay.color = c;
                yield return null;
            }

            explosionFlashOverlay.color = new Color(1f, 0.55f, 0.15f, 0f);
            explosionFlashOverlay.gameObject.SetActive(false);
            _flashCoroutine = null;
        }

        private void HandleTimerTicked(float remainingSeconds)
        {
            if (countdownText == null)
            {
                return;
            }

            if (!countdownText.gameObject.activeSelf)
            {
                countdownText.gameObject.SetActive(true);
            }

            int minutes = Mathf.FloorToInt(remainingSeconds / 60f);
            int seconds = Mathf.FloorToInt(remainingSeconds % 60f);
            int tenths = Mathf.FloorToInt((remainingSeconds * 10f) % 10f);

            string colorHex = remainingSeconds <= 15f ? "#FF3333" : (remainingSeconds <= 30f ? "#FFAA00" : "#55FF55");
            countdownText.text = $"<color={colorHex}>EVACUATION: {minutes:00}:{seconds:00}.{tenths}</color>";
        }
    }
}
