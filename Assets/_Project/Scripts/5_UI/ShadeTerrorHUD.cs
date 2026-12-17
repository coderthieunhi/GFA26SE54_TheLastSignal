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
        private const float MusicMaxDistance = 19.5f;
        private const float MusicChaseStartDistance = 13.0f;
        private const float MinigameAlertDistance = 7.8f;

        private Canvas overlayCanvas;
        private Image topEdge;
        private Image bottomEdge;
        private Image leftEdge;
        private Image rightEdge;
        private GameObject minigameWarningBanner;
        private TextMeshProUGUI minigameWarningText;

        private const string ChaseMusicResourcePath = "Audio/sfx_shade_chase_music";

        private Texture2D edgeGradientTex;
        private Sprite edgeGradientSprite;
        private AudioSource audioSource;
        private AudioSource stationAmbientSource;
        private AudioSource evacMusicSource;
        private AudioSource tensionMusicSource;
        private AudioSource chaseMusicSource;
        private AudioClip heartbeatLubClip;
        private AudioClip heartbeatDubClip;
        private AudioClip evacSirenClip;
        private AudioClip stationAmbientClip;
        private AudioClip evacMusicClip;
        private AudioClip tensionMusicClip;
        private AudioClip chaseMusicClip;
        private bool chaseMusicIsResourceAsset;

        private float beatTimer;
        private bool dubPending;
        private float dubCountdown;
        private float visualPulse;
        private bool wasEvacuatingLastFrame;
        private float lastEdgeAlpha = -1f;
        private PlayerController cachedLocalPlayer;
        private PlayerHealth cachedLocalHealth;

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
            if (stationAmbientClip != null) Destroy(stationAmbientClip);
            if (evacMusicClip != null) Destroy(evacMusicClip);
            if (tensionMusicClip != null) Destroy(tensionMusicClip);
            if (chaseMusicClip != null && !chaseMusicIsResourceAsset) Destroy(chaseMusicClip);
        }

        private void Update()
        {
            EnsureUI();

            bool isPlaying = GameManager.Instance == null || GameManager.Instance.IsPlaying;
            bool isEvacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;

            PlayerController local = PlayerController.Local;
            if (cachedLocalPlayer != local)
            {
                cachedLocalPlayer = local;
                cachedLocalHealth = local != null ? local.GetComponent<PlayerHealth>() : null;
            }
            PlayerHealth localHealth = cachedLocalHealth;

            bool isMatchActive =
                local != null &&
                isPlaying &&
                !PauseMenuUI.IsPaused &&
                !RoomLobbyUI.IsLobbyVisible &&
                !HUDManager.IsEndMatchVisible;

            bool isLivingSurvivor =
                isMatchActive &&
                !local.IsMonster &&
                (localHealth == null || localHealth.IsAlive);

            if (isEvacuating && !wasEvacuatingLastFrame && isLivingSurvivor)
            {
                wasEvacuatingLastFrame = true;
                TriggerEvacuationAlert();
            }
            else if (!isEvacuating)
            {
                wasEvacuatingLastFrame = false;
            }

            bool activeMatch = isMatchActive && !PauseMenuUI.IsPaused;
            bool activeSurvivor = isLivingSurvivor && !PauseMenuUI.IsPaused;

            if (!activeSurvivor)
            {
                UpdateSoundtrack(activeMatch, false, isEvacuating, float.MaxValue, !isMatchActive, !isLivingSurvivor);
                HorrorVisualFXDirector.SetTerrorSignal(0f, 0f);
                SetEdgeAlpha(0f);
                SetWarningBannerVisible(false);
                dubPending = false;
                visualPulse = 0f;
                return;
            }

            float nearestDist = FindNearestShadeDistance(local.transform.position);
            UpdateSoundtrack(true, true, isEvacuating, nearestDist, false, false);
            float intensity = nearestDist <= TerrorMaxDistance
                ? Mathf.Clamp01(1f - ((nearestDist - TerrorMinDistance) / (TerrorMaxDistance - TerrorMinDistance)))
                : 0f;

            if (intensity <= 0.01f)
            {
                visualPulse = Mathf.MoveTowards(visualPulse, 0f, Time.unscaledDeltaTime * 3.5f);
                HorrorVisualFXDirector.SetTerrorSignal(0f, visualPulse);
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
                PlayHeartbeatClip(heartbeatLubClip, Mathf.Lerp(0.10f, 0.34f, intensity));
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
                    PlayHeartbeatClip(heartbeatDubClip, Mathf.Lerp(0.07f, 0.24f, intensity));
                }
            }

            visualPulse = Mathf.MoveTowards(visualPulse, 0f, Time.unscaledDeltaTime * 2.8f);

            // Subtle vignette alpha so it never blocks minigame readability
            float modalScale = HUDManager.IsAnyGameplayModalOpen ? 0.65f : 1.0f;
            float baseRedAlpha = Mathf.Lerp(0.05f, 0.34f, intensity);
            float pulseBoost = visualPulse * Mathf.Lerp(0.08f, 0.24f, intensity);
            SetEdgeAlpha((baseRedAlpha + pulseBoost) * modalScale);
            HorrorVisualFXDirector.SetTerrorSignal(intensity, visualPulse);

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
                    "[!] CẢNH BÁO SƠ TÁN: LỐI THOÁT ĐÃ MỞ! CHẠY VỀ PHÒNG AN TOÀN NGAY!",
                    "[!] EVACUATION ALERT: EXITS UNLOCKED! RUN TO SAFE ROOM EXIT NOW!"),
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
            float clamped = Mathf.Clamp01(alpha);
            if (Mathf.Approximately(lastEdgeAlpha, clamped)) return;
            lastEdgeAlpha = clamped;

            Color c = new Color(0.80f, 0.04f, 0.06f, clamped);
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

            stationAmbientClip = CreateStationDarkAmbientLoopClip();
            evacMusicClip = CreateEvacuationEscapeLoopClip();
            tensionMusicClip = CreateProximityTensionLoopClip();
            chaseMusicClip = Resources.Load<AudioClip>(ChaseMusicResourcePath);
            chaseMusicIsResourceAsset = chaseMusicClip != null;
            if (chaseMusicClip == null)
            {
                chaseMusicClip = CreateProximityChaseLoopClip();
            }

            stationAmbientSource = CreateLoopMusicSource(stationAmbientClip);
            evacMusicSource = CreateLoopMusicSource(evacMusicClip);
            tensionMusicSource = CreateLoopMusicSource(tensionMusicClip);
            chaseMusicSource = CreateLoopMusicSource(chaseMusicClip);
        }

        private AudioSource CreateLoopMusicSource(AudioClip clip)
        {
            AudioSource src = gameObject.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = true;
            src.spatialBlend = 0f;
            src.volume = 0f;
            src.clip = clip;
            return src;
        }

        private void UpdateSoundtrack(
            bool activeMatch,
            bool activeSurvivor,
            bool isEvacuating,
            float nearestDist,
            bool stopMatchImmediately,
            bool stopTerrorImmediately)
        {
            if (stopMatchImmediately)
            {
                StopMusicLayerImmediate(stationAmbientSource);
                StopMusicLayerImmediate(evacMusicSource);
                StopMusicLayerImmediate(tensionMusicSource);
                StopMusicLayerImmediate(chaseMusicSource);
                return;
            }

            if (stopTerrorImmediately)
            {
                StopMusicLayerImmediate(tensionMusicSource);
                StopMusicLayerImmediate(chaseMusicSource);
            }

            if (AudioListener.pause) return;

            float modalScale = HUDManager.IsAnyGameplayModalOpen ? 0.70f : 1.0f;
            float targetTension = 0f;
            float targetChase = 0f;
            float chaseRatio = 0f;
            float tensionRatio = 0f;

            if (activeSurvivor && nearestDist <= MusicMaxDistance)
            {
                tensionRatio = Mathf.Clamp01(1f - ((nearestDist - TerrorMinDistance) / (MusicMaxDistance - TerrorMinDistance)));
                targetTension = Mathf.Lerp(0.05f, 0.18f, Mathf.Pow(tensionRatio, 0.90f)) * modalScale;

                if (nearestDist <= MusicChaseStartDistance)
                {
                    chaseRatio = Mathf.Clamp01(1f - ((nearestDist - TerrorMinDistance) / (MusicChaseStartDistance - TerrorMinDistance)));
                    targetChase = Mathf.Lerp(0.08f, 0.38f, Mathf.Pow(chaseRatio, 1.05f)) * modalScale;
                    // Duck tension drone slightly as the main chase track takes over
                    targetTension *= (1f - chaseRatio * 0.65f);
                }
            }

            // 1) Space Station Dark Ambient: ultra-subtle atmosphere during exploration,
            // smoothly ducked when Shade music or Evacuation tension ramps up.
            float targetAmbient = 0f;
            if (activeMatch)
            {
                float dangerDuck = Mathf.Max(tensionRatio * 0.60f, chaseRatio * 0.85f);
                float evacDuck = isEvacuating ? 0.65f : 0f;
                float duckFactor = 1f - Mathf.Max(dangerDuck, evacDuck);
                targetAmbient = 0.22f * Mathf.Clamp(duckFactor, 0.12f, 1f) * modalScale;
            }

            // 2) Final Escape / Evacuation synth pulse after activating the Reactor Core
            float targetEvac = 0f;
            if (activeMatch && isEvacuating)
            {
                float chaseDuck = 1f - chaseRatio * 0.78f;
                targetEvac = 0.24f * Mathf.Clamp(chaseDuck, 0.15f, 1f) * modalScale;
            }

            StepMusicLayer(stationAmbientSource, targetAmbient, 0.22f, 0.25f);
            StepMusicLayer(evacMusicSource, targetEvac, 0.45f, 0.35f);
            if (!stopTerrorImmediately)
            {
                StepMusicLayer(tensionMusicSource, targetTension, 0.65f, 0.30f);
                StepMusicLayer(chaseMusicSource, targetChase, 0.95f, 0.34f);
            }
        }

        private static void StopMusicLayerImmediate(AudioSource src)
        {
            if (src == null) return;
            src.volume = 0f;
            if (src.isPlaying) src.Stop();
        }

        private static void StepMusicLayer(AudioSource src, float targetVolume, float attackRate, float releaseRate)
        {
            if (src == null || src.clip == null) return;

            float rate = targetVolume > src.volume ? attackRate : releaseRate;
            src.volume = Mathf.MoveTowards(src.volume, targetVolume, Time.unscaledDeltaTime * rate);

            if (src.volume > 0.002f)
            {
                if (!src.isPlaying) src.Play();
            }
            else if (targetVolume <= 0.0005f)
            {
                src.volume = 0f;
                if (src.isPlaying) src.Stop();
            }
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

        private static AudioClip CreateStationDarkAmbientLoopClip()
        {
            const int sampleRate = 22050;
            const float duration = 16.0f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];

            // Quantized over 16s (0.0625 Hz multiples) for seamless loop without phase drift
            const float subHullHz = 32.0f;
            const float harmonicHullHz = 48.0f;
            const float powerHumHz = 60.0f;

            float ventLp1 = 0f;
            float ventLp2 = 0f;
            float creakPhase1 = 0f;
            float creakPhase2 = 0f;

            for (int i = 0; i < samples; i++)
            {
                float sec = i / (float)sampleRate;

                // Subtle deep hull rumble breathing slowly every 8s
                float rumbleBreath = 0.68f + 0.32f * Mathf.Sin(2f * Mathf.PI * 0.125f * sec);
                float hullRumble = (Mathf.Sin(2f * Mathf.PI * subHullHz * sec) * 0.48f
                                  + Mathf.Sin(2f * Mathf.PI * harmonicHullHz * sec) * 0.22f) * rumbleBreath;

                // Warm low-passed ventilation / cold air draft (no harsh hiss to keep footsteps crystal clear)
                float rawNoise = ProceduralAudioUtility.HashNoise(i, 919u);
                ventLp1 = ventLp1 * 0.962f + rawNoise * 0.038f;
                ventLp2 = ventLp2 * 0.940f + ventLp1 * 0.060f;
                float airSwell = 0.62f + 0.38f * Mathf.Sin(2f * Mathf.PI * 0.0625f * sec + 1.1f);
                float ventFlow = ventLp2 * airSwell * 1.35f;

                // Faint electrical transformer hum
                float elecHum = Mathf.Sin(2f * Mathf.PI * powerHumHz * sec) * 0.045f;

                // Two distant metallic hull groans/creaks (~5.2s and ~12.0s)
                float creak1 = 0f;
                if (sec >= 5.0f && sec <= 6.5f)
                {
                    float u = (sec - 5.0f) / 1.5f;
                    creakPhase1 += 2f * Mathf.PI * Mathf.Lerp(178f, 128f, u) / sampleRate;
                    float env = Mathf.Sin(u * Mathf.PI) * Mathf.Sin(u * Mathf.PI);
                    creak1 = (Mathf.Sin(creakPhase1) * 0.65f + Mathf.Sin(creakPhase1 * 2.03f) * 0.35f) * env * 0.14f;
                }

                float creak2 = 0f;
                if (sec >= 11.8f && sec <= 13.2f)
                {
                    float u = (sec - 11.8f) / 1.4f;
                    creakPhase2 += 2f * Mathf.PI * Mathf.Lerp(142f, 196f, u * u) / sampleRate;
                    float env = Mathf.Sin(u * Mathf.PI) * Mathf.Sin(u * Mathf.PI);
                    creak2 = (Mathf.Sin(creakPhase2) * 0.70f + Mathf.Sin(creakPhase2 * 1.52f) * 0.30f) * env * 0.12f;
                }

                data[i] = hullRumble * 0.55f + ventFlow + elecHum + creak1 + creak2;
            }

            ProceduralAudioUtility.CrossfadeLoopSeams(data, 4096);
            return ProceduralAudioUtility.BuildClip("Station_DarkAmbientLoop", data, sampleRate, 0f, 0f, 0.36f);
        }

        private static AudioClip CreateEvacuationEscapeLoopClip()
        {
            const int sampleRate = 22050;
            const float duration = 4.0f; // 120 BPM (0.5s beat, 0.25s eighth-note = 16 steps)
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];

            // Quantized to 0.25 Hz multiples over 4s for glitch-free loop
            float[] bassNotes = { 55.0f, 55.0f, 65.5f, 82.5f, 87.25f, 82.5f, 73.5f, 65.5f };
            float[] arpNotes  = { 440.0f, 523.25f, 659.25f, 523.25f, 698.5f, 659.25f, 587.25f, 523.25f };
            float bassPhase = 0f;
            float arpPhase = 0f;
            float kickPhase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float sec = i / (float)sampleRate;
                float stepTime = sec * 4.0f; // 16 eighth-notes in 4s
                int idx = Mathf.FloorToInt(stepTime) % bassNotes.Length;
                float stepPos = stepTime - Mathf.Floor(stepTime);

                // Warm urgent sci-fi synth bass pulse
                bassPhase += 2f * Mathf.PI * bassNotes[idx] / sampleRate;
                float bassEnv = Mathf.Sin(Mathf.Min(1f, stepPos * 12f) * Mathf.PI * 0.5f) * Mathf.Exp(-stepPos * 3.4f);
                float bassWave = Mathf.Sin(bassPhase) * 0.68f + ProceduralAudioUtility.SoftSquare(bassPhase) * 0.32f;
                float bass = bassWave * bassEnv * 0.56f;

                // Tense countdown arpeggio shimmer
                arpPhase += 2f * Mathf.PI * arpNotes[idx] / sampleRate;
                float arpEnv = Mathf.Sin(Mathf.Min(1f, stepPos * 14f) * Mathf.PI * 0.5f) * Mathf.Exp(-stepPos * 5.2f);
                float arp = Mathf.Sin(arpPhase) * arpEnv * 0.22f;

                // Steady 120 BPM escape heartbeat kick
                float beatPos = (sec * 2.0f) % 1f;
                kickPhase += 2f * Mathf.PI * Mathf.Lerp(110f, 44f, Mathf.Clamp01(beatPos * 5f)) / sampleRate;
                float kickEnv = Mathf.Sin(Mathf.Min(1f, beatPos * 18f) * Mathf.PI * 0.5f) * Mathf.Exp(-beatPos * 7.5f);
                float kick = Mathf.Sin(kickPhase) * kickEnv * 0.44f;

                data[i] = bass + arp + kick;
            }

            ProceduralAudioUtility.CrossfadeLoopSeams(data, 2048);
            return ProceduralAudioUtility.BuildClip("Evac_FinalEscapeLoop", data, sampleRate, 0f, 0f, 0.58f);
        }

        private static AudioClip CreateProximityTensionLoopClip()
        {
            const int sampleRate = 22050;
            const float duration = 8.0f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];

            // Quantized to exact integer cycles over 8s so loop seam phase stays continuous
            const float d1Hz = 36.75f;
            const float ab1Hz = 51.875f;
            const float d2Hz = 73.50f;
            const float d4Hz = 293.625f;
            const float eb4Hz = 311.125f;
            const float a4Hz = 440.0f;
            float pulsePhase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float sec = i / (float)sampleRate;

                // Deep cinematic horror braam drone
                float droneBreath = 0.58f + 0.42f * Mathf.Sin(2f * Mathf.PI * 0.25f * sec);
                float rawBass = Mathf.Sin(2f * Mathf.PI * d1Hz * sec) * 0.50f
                              + Mathf.Sin(2f * Mathf.PI * ab1Hz * sec) * 0.30f
                              + ProceduralAudioUtility.SoftSquare(2f * Mathf.PI * d2Hz * sec) * 0.24f;
                float subDrone = rawBass * droneBreath;

                // Unsettling high horror glass / waterphone dissonance
                float padSwell = 0.42f + 0.58f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * 0.125f * sec - Mathf.PI * 0.35f));
                float eeriePad = (Mathf.Sin(2f * Mathf.PI * d4Hz * sec) * 0.16f
                                + Mathf.Sin(2f * Mathf.PI * eb4Hz * sec) * 0.17f
                                + Mathf.Sin(2f * Mathf.PI * a4Hz * sec) * 0.08f) * padSwell;

                // Heavy 1-second thriller stalking drum pulse (8 beats across 8s)
                float beatPos = sec % 1.0f;
                float beatFreq = Mathf.Lerp(95f, 38f, Mathf.Clamp01(beatPos * 4f));
                pulsePhase += 2f * Mathf.PI * beatFreq / sampleRate;
                float beatEnv = Mathf.Sin(Mathf.Min(1f, beatPos * 16f) * Mathf.PI * 0.5f) * Mathf.Exp(-beatPos * 5.2f);
                float darkKick = (Mathf.Sin(pulsePhase) * 0.7f + ProceduralAudioUtility.SoftSquare(pulsePhase) * 0.3f) * beatEnv * 0.52f;

                data[i] = subDrone * 0.58f + eeriePad * 0.46f + darkKick;
            }

            ProceduralAudioUtility.CrossfadeLoopSeams(data, 2048);
            return ProceduralAudioUtility.BuildClip("Shade_ProximityTensionLoop", data, sampleRate, 0f, 0f, 0.72f);
        }

        private static AudioClip CreateProximityChaseLoopClip()
        {
            const int sampleRate = 22050;
            const float duration = 3.2f; // Exact 2 bars @ 150 BPM (0.4s/beat, 0.2s/eighth-note = 16 steps)
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];

            // Quantized to exact 0.3125 Hz multiples over 3.2s for seamless looping
            float[] bassPattern = { 73.4375f, 73.4375f, 77.8125f, 73.4375f, 103.75f, 98.125f, 87.1875f, 77.8125f };
            float[] stabAccent  = { 1.00f,    0.35f,    0.85f,    0.45f,    1.00f,   0.55f,   0.92f,    1.00f };
            const float gs4Hz = 415.3125f;
            const float cs5Hz = 554.375f;
            const float d5Hz  = 587.1875f;

            float bassPhase = 0f;
            float kickPhase = 0f;
            float lpNoise = 0f;

            for (int i = 0; i < samples; i++)
            {
                float sec = i / (float)sampleRate;
                float stepTime = sec * 5.0f; // 150 BPM eighth-notes (5 notes/sec, 16 notes across 3.2s)
                int stepIdx = Mathf.FloorToInt(stepTime) % bassPattern.Length;
                float stepPos = stepTime - Mathf.Floor(stepTime);

                // 1) Aggressive driving Phrygian synth-bass ostinato
                float bassHz = bassPattern[stepIdx];
                bassPhase += 2f * Mathf.PI * bassHz / sampleRate;
                float bassEnv = Mathf.Sin(Mathf.Min(1f, stepPos * 14f) * Mathf.PI * 0.5f) * Mathf.Exp(-stepPos * 3.8f);
                float bassWave = Mathf.Sin(bassPhase) * 0.45f
                               + ProceduralAudioUtility.SoftSquare(bassPhase) * 0.40f
                               + Mathf.Sin(bassPhase * 2f) * 0.20f;
                float ostinato = bassWave * bassEnv * 0.62f;

                // 2) Relentless Hollywood slasher war-kick + metallic snare slam (beats + syncopation)
                float beatTime = sec * 2.5f; // 150 BPM quarter-note beats (8 beats in 3.2s)
                int beatIdx = Mathf.FloorToInt(beatTime) % 4;
                float beatPos = beatTime - Mathf.Floor(beatTime);
                float kickHz = Mathf.Lerp(148f, 44f, Mathf.Clamp01(beatPos * 6.5f));
                kickPhase += 2f * Mathf.PI * kickHz / sampleRate;
                float kickEnv = Mathf.Sin(Mathf.Min(1f, beatPos * 20f) * Mathf.PI * 0.5f) * Mathf.Exp(-beatPos * 6.0f);
                float warKick = (Mathf.Sin(kickPhase) * 0.65f + ProceduralAudioUtility.SoftSquare(kickPhase) * 0.35f) * kickEnv * 0.68f;

                // Crisp industrial backbeat slam on beats 2 & 4
                lpNoise = lpNoise * 0.55f + ProceduralAudioUtility.HashNoise(i, 777u) * 0.45f;
                float snareWeight = (beatIdx == 1 || beatIdx == 3) ? 1.0f : 0.25f;
                float snareEnv = Mathf.Exp(-beatPos * 14f);
                float slam = (lpNoise * 0.42f + Mathf.Sin(2f * Mathf.PI * 220f * sec) * 0.25f) * snareEnv * snareWeight * 0.48f;

                // 3) Hysterical Psycho-style minor-second violin stabs & tremolo screeches
                float accent = stabAccent[stepIdx];
                float stabEnv = Mathf.Sin(Mathf.Min(1f, stepPos * 16f) * Mathf.PI * 0.5f) * Mathf.Exp(-stepPos * 3.2f) * accent;
                float tremolo = 0.72f + 0.28f * Mathf.Sin(2f * Mathf.PI * 8.125f * sec);
                float screech = (Mathf.Sin(2f * Mathf.PI * cs5Hz * sec) * 0.24f
                               + Mathf.Sin(2f * Mathf.PI * d5Hz * sec) * 0.24f
                               + Mathf.Sin(2f * Mathf.PI * gs4Hz * sec) * 0.14f) * stabEnv * tremolo * 0.56f;

                data[i] = ostinato + warKick + slam + screech;
            }

            ProceduralAudioUtility.CrossfadeLoopSeams(data, 2048);
            return ProceduralAudioUtility.BuildClip("Shade_ProximityChaseLoop", data, sampleRate, 0f, 0f, 0.86f);
        }
    }
}
