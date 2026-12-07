using TMPro;
using UnityEngine;
using UnityEngine.UI;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Renders a diegetic Terror Radius heartbeat pulse + edge vignette when The Shade approaches
    /// the local Survivor (including a crisp escape warning while inside minigame modals), and plays
    /// an evacuation klaxon cue + banner when emergency exits unlock.
    /// Zero extra controls required — strictly passive horror feedback.
    /// </summary>
    public class ShadeTerrorHUD : MonoBehaviour
    {
        public static ShadeTerrorHUD Instance { get; private set; }

        private const float TerrorMaxDistance = 14.5f;
        private const float TerrorMinDistance = 3.2f;
        private const float MinigameAlertDistance = 7.8f;

        private Canvas overlayCanvas;
        private Image topEdge;
        private Image bottomEdge;
        private Image leftEdge;
        private Image rightEdge;
        private GameObject minigameWarningBanner;
        private TextMeshProUGUI minigameWarningText;

        private Texture2D edgeGradientTex;
        private Sprite edgeGradientSprite;
        private AudioSource audioSource;
        private AudioClip heartbeatLubClip;
        private AudioClip heartbeatDubClip;
        private AudioClip evacSirenClip;

        private float beatTimer;
        private bool dubPending;
        private float dubCountdown;
        private float visualPulse;
        private bool wasEvacuatingLastFrame;

        public static ShadeTerrorHUD GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null) return Instance;

            ShadeTerrorHUD existing = FindAnyObjectByType<ShadeTerrorHUD>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.EnsureUI();
                return existing;
            }

            GameObject go = new GameObject("ShadeTerrorHUD");
            DontDestroyOnLoad(go);
            ShadeTerrorHUD created = go.AddComponent<ShadeTerrorHUD>();
            created.EnsureUI();
            return created;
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
            EnsureUI();
        }

        private void OnEnable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            if (minigameWarningText != null)
            {
                minigameWarningText.text = GameLocalization.Text(
                    "[!] THE SHADE ĐANG TIẾN SÁT — BẤM [ESC] ĐỂ CHẠY TRỐN!",
                    "[!] THE SHADE APPROACHING — PRESS [ESC] TO FLEE!");
                VietnameseUiFontUtility.EnsureValidFonts(minigameWarningBanner);
            }
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (edgeGradientSprite != null) Destroy(edgeGradientSprite);
            if (edgeGradientTex != null) Destroy(edgeGradientTex);
            if (heartbeatLubClip != null) Destroy(heartbeatLubClip);
            if (heartbeatDubClip != null) Destroy(heartbeatDubClip);
            if (evacSirenClip != null) Destroy(evacSirenClip);
        }

        private void Update()
        {
            EnsureUI();

            bool isPlaying = GameManager.Instance == null || GameManager.Instance.IsPlaying;
            bool isEvacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;

            PlayerController local = PlayerController.Local;
            PlayerHealth localHealth = local != null ? local.GetComponent<PlayerHealth>() : null;

            bool isLivingSurvivor =
                local != null &&
                !local.IsMonster &&
                (localHealth == null || localHealth.IsAlive) &&
                isPlaying &&
                !RoomLobbyUI.IsLobbyVisible &&
                !HUDManager.IsEndMatchVisible;

            if (isEvacuating && !wasEvacuatingLastFrame && isLivingSurvivor)
            {
                wasEvacuatingLastFrame = true;
                TriggerEvacuationAlert();
            }
            else if (!isEvacuating)
            {
                wasEvacuatingLastFrame = false;
            }

            bool activeSurvivor = isLivingSurvivor && !PauseMenuUI.IsPaused;

            if (!activeSurvivor)
            {
                SetEdgeAlpha(0f);
                SetWarningBannerVisible(false);
                dubPending = false;
                visualPulse = 0f;
                return;
            }

            float nearestDist = FindNearestShadeDistance(local.transform.position);
            float intensity = nearestDist <= TerrorMaxDistance
                ? Mathf.Clamp01(1f - ((nearestDist - TerrorMinDistance) / (TerrorMaxDistance - TerrorMinDistance)))
                : 0f;

            if (intensity <= 0.01f)
            {
                visualPulse = Mathf.MoveTowards(visualPulse, 0f, Time.unscaledDeltaTime * 3.5f);
                SetEdgeAlpha(visualPulse * 0.15f);
                SetWarningBannerVisible(false);
                dubPending = false;
                beatTimer = Mathf.MoveTowards(beatTimer, 0f, Time.unscaledDeltaTime * 2f);
                return;
            }

            // Heartbeat cadence (62 BPM at edge -> 152 BPM at point-blank)
            float bpm = Mathf.Lerp(62f, 152f, intensity);
            float beatPeriod = 60f / bpm;
            beatTimer += Time.unscaledDeltaTime;

            if (beatTimer >= beatPeriod)
            {
                beatTimer = 0f;
                visualPulse = 1f;
                PlayHeartbeatClip(heartbeatLubClip, Mathf.Lerp(0.14f, 0.52f, intensity));
                dubPending = true;
                dubCountdown = Mathf.Clamp(beatPeriod * 0.24f, 0.10f, 0.22f);
            }

            if (dubPending)
            {
                dubCountdown -= Time.unscaledDeltaTime;
                if (dubCountdown <= 0f)
                {
                    dubPending = false;
                    visualPulse = Mathf.Max(visualPulse, 0.72f);
                    PlayHeartbeatClip(heartbeatDubClip, Mathf.Lerp(0.10f, 0.38f, intensity));
                }
            }

            visualPulse = Mathf.MoveTowards(visualPulse, 0f, Time.unscaledDeltaTime * 2.8f);

            // Subtle vignette alpha so it never blocks minigame readability
            float modalScale = HUDManager.IsAnyGameplayModalOpen ? 0.65f : 1.0f;
            float baseRedAlpha = Mathf.Lerp(0.05f, 0.34f, intensity);
            float pulseBoost = visualPulse * Mathf.Lerp(0.08f, 0.24f, intensity);
            SetEdgeAlpha((baseRedAlpha + pulseBoost) * modalScale);

            bool showModalWarning = HUDManager.IsAnyGameplayModalOpen && nearestDist <= MinigameAlertDistance;
            SetWarningBannerVisible(showModalWarning);
            if (showModalWarning && minigameWarningText != null)
            {
                float flash = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 11f);
                minigameWarningText.color = Color.Lerp(
                    new Color(1f, 0.72f, 0.22f, 1f),
                    new Color(1f, 0.24f, 0.24f, 1f),
                    flash);
            }
        }

        private void TriggerEvacuationAlert()
        {
            if (audioSource != null && evacSirenClip != null && !AudioListener.pause)
            {
                audioSource.PlayOneShot(evacSirenClip, 0.36f);
            }

            HUDManager.ShowToast(
                TheLastSignal.Core.GameLocalization.Text(
                    "[!] CẢNH BÁO SƠ TÁN: CỬA THOÁT HIỂM ĐÃ MỞ! HÃY CHẠY TỚI LỐI THOÁT NGAY!",
                    "[!] EVACUATION ALERT: EXITS UNLOCKED! RUN TO BEDROOM EXIT NOW!"),
                new Color(0.28f, 1.0f, 0.55f),
                5.2f);
        }

        private float FindNearestShadeDistance(Vector2 playerPos)
        {
            float best = float.MaxValue;

            var aiShades = ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                ShadeAIController ai = aiShades[i];
                if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                float d = Vector2.Distance(playerPos, ai.transform.position);
                if (d < best) best = d;
            }

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth ph = players[i];
                if (ph == null || !ph.IsAlive) continue;
                if (!ph.TryGetComponent(out PlayerController pc) || !pc.IsMonster) continue;
                float d = Vector2.Distance(playerPos, pc.transform.position);
                if (d < best) best = d;
            }

            return best;
        }

        private void EnsureUI()
        {
            if (overlayCanvas != null) return;

            overlayCanvas = GetComponent<Canvas>();
            if (overlayCanvas == null) overlayCanvas = gameObject.AddComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = 210; // Above minigames (150), non-blocking

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            CreateGradientEdgeSprite();

            topEdge = CreateEdgeBar("TopTerrorEdge", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), 95f, 180f);
            bottomEdge = CreateEdgeBar("BottomTerrorEdge", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), 95f, 0f);
            leftEdge = CreateSideBar("LeftTerrorEdge", isLeft: true);
            rightEdge = CreateSideBar("RightTerrorEdge", isLeft: false);
            SetEdgeAlpha(0f);

            BuildMinigameWarningBanner();
            BuildAudioAssets();
        }

        private Image CreateEdgeBar(string objName, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, float height, float zRotation)
        {
            GameObject go = new GameObject(objName, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(0f, height);
            rt.localEulerAngles = new Vector3(0f, 0f, zRotation);

            Image img = go.GetComponent<Image>();
            img.sprite = edgeGradientSprite;
            img.type = Image.Type.Simple;
            img.raycastTarget = false;
            img.color = new Color(0.75f, 0.04f, 0.06f, 0f);
            return img;
        }

        private Image CreateSideBar(string objName, bool isLeft)
        {
            GameObject go = new GameObject(objName, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(isLeft ? 0f : 1f, 0f);
            rt.anchorMax = new Vector2(isLeft ? 0f : 1f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(isLeft ? 48f : -48f, 0f);
            rt.sizeDelta = new Vector2(1080f, 96f);
            rt.localEulerAngles = new Vector3(0f, 0f, isLeft ? -90f : 90f);

            Image img = go.GetComponent<Image>();
            img.sprite = edgeGradientSprite;
            img.type = Image.Type.Simple;
            img.raycastTarget = false;
            img.color = new Color(0.75f, 0.04f, 0.06f, 0f);
            return img;
        }

        private void BuildMinigameWarningBanner()
        {
            minigameWarningBanner = new GameObject("MinigameTerrorWarning", typeof(RectTransform), typeof(Image));
            minigameWarningBanner.transform.SetParent(transform, false);

            RectTransform rt = minigameWarningBanner.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -96f);
            rt.sizeDelta = new Vector2(680f, 44f);

            Image bg = minigameWarningBanner.GetComponent<Image>();
            bg.color = new Color(0.18f, 0.02f, 0.03f, 0.90f);
            bg.raycastTarget = false;

            GameObject txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(minigameWarningBanner.transform, false);
            RectTransform trt = txtGo.GetComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(12f, 4f);
            trt.offsetMax = new Vector2(-12f, -4f);

            minigameWarningText = txtGo.GetComponent<TextMeshProUGUI>();
            minigameWarningText.text = TheLastSignal.Core.GameLocalization.Text(
                "[!] THE SHADE ĐANG TIẾN SÁT — BẤM [ESC] ĐỂ CHẠY TRỐN!",
                "[!] THE SHADE APPROACHING — PRESS [ESC] TO FLEE!");
            minigameWarningText.fontSize = 18f;
            minigameWarningText.fontStyle = FontStyles.Bold;
            minigameWarningText.alignment = TextAlignmentOptions.Center;
            minigameWarningText.raycastTarget = false;

            VietnameseUiFontUtility.EnsureValidFonts(minigameWarningBanner);
            minigameWarningBanner.SetActive(false);
        }

        private void SetEdgeAlpha(float alpha)
        {
            Color c = new Color(0.80f, 0.04f, 0.06f, Mathf.Clamp01(alpha));
            if (topEdge != null) topEdge.color = c;
            if (bottomEdge != null) bottomEdge.color = c;
            if (leftEdge != null) leftEdge.color = c;
            if (rightEdge != null) rightEdge.color = c;
        }

        private void SetWarningBannerVisible(bool visible)
        {
            if (minigameWarningBanner != null && minigameWarningBanner.activeSelf != visible)
            {
                minigameWarningBanner.SetActive(visible);
            }
        }

        private void CreateGradientEdgeSprite()
        {
            if (edgeGradientSprite != null) return;

            const int w = 4;
            const int h = 64;
            edgeGradientTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            edgeGradientTex.wrapMode = TextureWrapMode.Clamp;

            Color32[] pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                // y=0 is bottom (edge of screen), y=h-1 fades to transparent
                float t = 1f - (y / (float)(h - 1));
                byte a = (byte)Mathf.RoundToInt(Mathf.Pow(t, 1.8f) * 255f);
                for (int x = 0; x < w; x++)
                {
                    pixels[(y * w) + x] = new Color32(255, 255, 255, a);
                }
            }
            edgeGradientTex.SetPixels32(pixels);
            edgeGradientTex.Apply();

            edgeGradientSprite = Sprite.Create(edgeGradientTex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f));
        }

        private void BuildAudioAssets()
        {
            audioSource = GetComponent<AudioSource>();
            if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;

            heartbeatLubClip = CreateThumpClip("Terror_Lub", 58f, 34f, 0.14f);
            heartbeatDubClip = CreateThumpClip("Terror_Dub", 48f, 28f, 0.12f);
            evacSirenClip = CreateEvacKlaxonClip();
        }

        private void PlayHeartbeatClip(AudioClip clip, float volume)
        {
            if (audioSource != null && clip != null && !AudioListener.pause)
            {
                audioSource.PlayOneShot(clip, Mathf.Clamp01(volume));
            }
        }

        private static AudioClip CreateThumpClip(string name, float startFreq, float endFreq, float duration)
        {
            const int sampleRate = 22050;
            int samples = Mathf.Max(256, Mathf.RoundToInt(sampleRate * duration));
            float[] data = new float[samples];
            float phase = 0f;
            float overtonePhase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float freq = Mathf.Lerp(startFreq, endFreq, t);
                phase += (2f * Mathf.PI * freq) / sampleRate;
                overtonePhase += (2f * Mathf.PI * (freq * 1.85f)) / sampleRate;
                float env = Mathf.Sin(Mathf.Min(1f, t * 8f) * Mathf.PI * 0.5f) * Mathf.Pow(1f - t, 2.2f);
                data[i] = (Mathf.Sin(phase) * 0.78f + Mathf.Sin(overtonePhase) * 0.22f) * env;
            }

            return ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.005f, 0.015f, 0.80f);
        }

        private static AudioClip CreateEvacKlaxonClip()
        {
            const int sampleRate = 22050;
            const float duration = 1.65f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            float p1 = 0f;
            float p2 = 0f;

            for (int i = 0; i < samples; i++)
            {
                float sec = i / (float)sampleRate;
                // 3 short urgent pulses across 1.65s with smooth frequency glide (zero phase click)
                float cyclePos = sec % 0.55f;
                float env = cyclePos < 0.34f
                    ? Mathf.Sin(Mathf.Clamp01(cyclePos / 0.34f) * Mathf.PI)
                    : 0f;
                float glide = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((cyclePos - 0.14f) / 0.06f));
                float freq = Mathf.Lerp(620f, 490f, glide);
                p1 += 2f * Mathf.PI * freq / sampleRate;
                p2 += 2f * Mathf.PI * (freq * 1.5f) / sampleRate;
                float s = Mathf.Sin(p1) * 0.50f + Mathf.Sin(p2) * 0.22f;
                data[i] = s * env * 0.55f;
            }

            return ProceduralAudioUtility.BuildClip("Evac_Klaxon", data, sampleRate, 0.008f, 0.02f, 0.78f);
        }
    }
}
