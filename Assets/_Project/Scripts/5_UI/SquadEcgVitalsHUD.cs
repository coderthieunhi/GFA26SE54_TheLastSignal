using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Live biometric Squad ECG Vitals strip rendered cleanly below the Top-Left Objective card
    /// for Survivors (respecting ARCHITECTURE_RULES.md Rule 5 by staying hidden on The Shade).
    /// Displays an animated medical ECG pulse waveform whose BPM and color accelerate dynamically
    /// with low HP, Downed bleedout countdowns, and danger so spectators can read survival tension at a glance.
    /// </summary>
    public class SquadEcgVitalsHUD : MonoBehaviour
    {
        public static SquadEcgVitalsHUD Instance { get; private set; }

        private sealed class EcgRowWidget
        {
            public GameObject root;
            public Image leftStripe;
            public RawImage waveImage;
            public TextMeshProUGUI nameText;
            public TextMeshProUGUI statusText;
            public Image hpFill;
            public float scrollPhase;
            public string cachedName;
            public string cachedStatus;
            public Color cachedColor;
        }

        private GameObject panelRoot;
        private TextMeshProUGUI headerText;
        private readonly List<EcgRowWidget> rows = new List<EcgRowWidget>(3);
        private readonly List<PlayerHealth> scratchSurvivors = new List<PlayerHealth>(4);

        private Texture2D ecgPulseTex;
        private Texture2D ecgFlatTex;
        private Sprite solidSprite;
        private FontStatusHelper fontCache;

        private struct FontStatusHelper
        {
            public TMP_FontAsset mono;
            public TMP_FontAsset ui;
            public bool loaded;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            GetOrCreate();
        }

        public static SquadEcgVitalsHUD GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null) return Instance;

            SquadEcgVitalsHUD existing = FindAnyObjectByType<SquadEcgVitalsHUD>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.EnsureCanvasAndUi();
                return existing;
            }

            GameObject go = new GameObject("SquadEcgVitalsHUD");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<SquadEcgVitalsHUD>();
            Instance.EnsureCanvasAndUi();
            return Instance;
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
            EnsureCanvasAndUi();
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
            if (headerText != null)
            {
                headerText.text = GameLocalization.Text("SINH HIỆU ĐỘI // ECG", "CREW BIOMETRICS // ECG");
            }
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].cachedName = null;
                rows[i].cachedStatus = null;
            }
        }

        private void OnDestroy()
        {
            if (ecgPulseTex != null) Destroy(ecgPulseTex);
            if (ecgFlatTex != null) Destroy(ecgFlatTex);
            if (solidSprite != null) Destroy(solidSprite);
            if (Instance == this) Instance = null;
        }

        private void EnsureCanvasAndUi()
        {
            if (panelRoot != null) return;

            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 94;

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            BuildEcgTextures();

            if (!fontCache.loaded)
            {
                fontCache.mono = VietnameseUiFontUtility.GetMonoFont();
                fontCache.ui = VietnameseUiFontUtility.GetSharedFont();
                fontCache.loaded = true;
            }

            panelRoot = new GameObject("Squad_ECG_Panel", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter));
            panelRoot.transform.SetParent(transform, false);
            RectTransform rt = panelRoot.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(24f, -152f);
            rt.sizeDelta = new Vector2(344f, 0f);

            panelRoot.GetComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(panelRoot, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 1.5f, SciFiUiTheme.AccentCyan);

            ContentSizeFitter csf = panelRoot.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            VerticalLayoutGroup vlg = panelRoot.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(10, 10, 8, 9);
            vlg.spacing = 5f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            GameObject hdrGo = new GameObject("ECG_Header", typeof(RectTransform), typeof(LayoutElement));
            hdrGo.transform.SetParent(panelRoot.transform, false);
            hdrGo.GetComponent<LayoutElement>().preferredHeight = 16f;
            headerText = hdrGo.AddComponent<TextMeshProUGUI>();
            if (fontCache.mono != null) headerText.font = fontCache.mono;
            headerText.fontSize = 10.5f;
            headerText.fontStyle = FontStyles.Bold;
            headerText.color = new Color(0.22f, 0.82f, 0.98f, 0.92f);
            headerText.text = GameLocalization.Text("SINH HIỆU ĐỘI // ECG", "CREW BIOMETRICS // ECG");
            headerText.raycastTarget = false;

            for (int i = 0; i < 3; i++)
            {
                rows.Add(CreateRowWidget(panelRoot.transform, i));
            }

            panelRoot.SetActive(false);
        }

        private EcgRowWidget CreateRowWidget(Transform parent, int index)
        {
            EcgRowWidget row = new EcgRowWidget();

            row.root = new GameObject($"ECG_Row_{index}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            row.root.transform.SetParent(parent, false);
            LayoutElement le = row.root.GetComponent<LayoutElement>();
            le.minHeight = 32f;
            le.preferredHeight = 32f;
            Image bg = row.root.GetComponent<Image>();
            bg.color = new Color(0.03f, 0.07f, 0.12f, 0.84f);
            bg.raycastTarget = false;

            GameObject stripeGo = new GameObject("Stripe", typeof(RectTransform), typeof(Image));
            stripeGo.transform.SetParent(row.root.transform, false);
            row.leftStripe = stripeGo.GetComponent<Image>();
            row.leftStripe.raycastTarget = false;
            RectTransform stRt = stripeGo.GetComponent<RectTransform>();
            stRt.anchorMin = new Vector2(0f, 0f);
            stRt.anchorMax = new Vector2(0f, 1f);
            stRt.offsetMin = Vector2.zero;
            stRt.offsetMax = new Vector2(3f, 0f);

            GameObject waveGo = new GameObject("ECG_Wave", typeof(RectTransform), typeof(RawImage));
            waveGo.transform.SetParent(row.root.transform, false);
            row.waveImage = waveGo.GetComponent<RawImage>();
            row.waveImage.texture = ecgPulseTex;
            row.waveImage.raycastTarget = false;
            RectTransform wRt = waveGo.GetComponent<RectTransform>();
            wRt.anchorMin = new Vector2(0f, 0.5f);
            wRt.anchorMax = new Vector2(0f, 0.5f);
            wRt.pivot = new Vector2(0f, 0.5f);
            wRt.anchoredPosition = new Vector2(8f, 2f);
            wRt.sizeDelta = new Vector2(78f, 22f);

            GameObject nameGo = new GameObject("Name", typeof(RectTransform), typeof(TextMeshProUGUI));
            nameGo.transform.SetParent(row.root.transform, false);
            row.nameText = nameGo.GetComponent<TextMeshProUGUI>();
            if (fontCache.ui != null) row.nameText.font = fontCache.ui;
            row.nameText.fontSize = 11.5f;
            row.nameText.fontStyle = FontStyles.Bold;
            row.nameText.alignment = TextAlignmentOptions.MidlineLeft;
            row.nameText.color = Color.white;
            row.nameText.raycastTarget = false;
            RectTransform nRt = nameGo.GetComponent<RectTransform>();
            nRt.anchorMin = new Vector2(0f, 0f);
            nRt.anchorMax = new Vector2(1f, 1f);
            nRt.offsetMin = new Vector2(92f, 6f);
            nRt.offsetMax = new Vector2(-86f, -2f);

            GameObject statusGo = new GameObject("Status", typeof(RectTransform), typeof(TextMeshProUGUI));
            statusGo.transform.SetParent(row.root.transform, false);
            row.statusText = statusGo.GetComponent<TextMeshProUGUI>();
            if (fontCache.mono != null) row.statusText.font = fontCache.mono;
            row.statusText.fontSize = 11f;
            row.statusText.fontStyle = FontStyles.Bold;
            row.statusText.alignment = TextAlignmentOptions.MidlineRight;
            row.statusText.raycastTarget = false;
            RectTransform sRt = statusGo.GetComponent<RectTransform>();
            sRt.anchorMin = new Vector2(1f, 0f);
            sRt.anchorMax = new Vector2(1f, 1f);
            sRt.offsetMin = new Vector2(-84f, 6f);
            sRt.offsetMax = new Vector2(-8f, -2f);

            GameObject barBg = new GameObject("HP_Track", typeof(RectTransform), typeof(Image));
            barBg.transform.SetParent(row.root.transform, false);
            Image barBgImg = barBg.GetComponent<Image>();
            barBgImg.color = new Color(0.08f, 0.13f, 0.20f, 0.9f);
            barBgImg.raycastTarget = false;
            RectTransform bbRt = barBg.GetComponent<RectTransform>();
            bbRt.anchorMin = new Vector2(0f, 0f);
            bbRt.anchorMax = new Vector2(1f, 0f);
            bbRt.offsetMin = new Vector2(8f, 2f);
            bbRt.offsetMax = new Vector2(-8f, 5f);

            GameObject fillGo = new GameObject("HP_Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(barBg.transform, false);
            row.hpFill = fillGo.GetComponent<Image>();
            row.hpFill.sprite = solidSprite;
            row.hpFill.type = Image.Type.Filled;
            row.hpFill.fillMethod = Image.FillMethod.Horizontal;
            row.hpFill.fillOrigin = (int)Image.OriginHorizontal.Left;
            row.hpFill.raycastTarget = false;
            RectTransform fRt = fillGo.GetComponent<RectTransform>();
            fRt.anchorMin = Vector2.zero;
            fRt.anchorMax = Vector2.one;
            fRt.sizeDelta = Vector2.zero;

            return row;
        }

        private void BuildEcgTextures()
        {
            if (solidSprite == null)
            {
                Texture2D white = Texture2D.whiteTexture;
                solidSprite = Sprite.Create(white, new Rect(0, 0, white.width, white.height), new Vector2(0.5f, 0.5f));
            }

            if (ecgPulseTex == null)
            {
                const int w = 128;
                const int h = 32;
                ecgPulseTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear
                };

                Color[] pixels = new Color[w * h];
                float[] curve = new float[w];
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)(w - 1);
                    float y = 0.5f;
                    // P wave
                    if (u >= 0.14f && u < 0.24f) y += 0.12f * Mathf.Sin(((u - 0.14f) / 0.10f) * Mathf.PI);
                    // Q dip
                    else if (u >= 0.34f && u < 0.38f) y -= 0.14f * ((u - 0.34f) / 0.04f);
                    // R tall spike
                    else if (u >= 0.38f && u < 0.44f) y += Mathf.Lerp(-0.14f, 0.44f, (u - 0.38f) / 0.06f);
                    else if (u >= 0.44f && u < 0.50f) y += Mathf.Lerp(0.44f, -0.26f, (u - 0.44f) / 0.06f);
                    // S rebound
                    else if (u >= 0.50f && u < 0.54f) y += Mathf.Lerp(-0.26f, 0f, (u - 0.50f) / 0.04f);
                    // T wave
                    else if (u >= 0.64f && u < 0.78f) y += 0.18f * Mathf.Sin(((u - 0.64f) / 0.14f) * Mathf.PI);
                    curve[x] = Mathf.Clamp01(y);
                }

                for (int x = 0; x < w; x++)
                {
                    float cy = curve[x] * (h - 1);
                    float prevY = curve[Mathf.Max(0, x - 1)] * (h - 1);
                    float segMin = Mathf.Min(cy, prevY) - 1.2f;
                    float segMax = Mathf.Max(cy, prevY) + 1.2f;

                    for (int py = 0; py < h; py++)
                    {
                        float dist = py < segMin ? segMin - py : (py > segMax ? py - segMax : 0f);
                        float alpha = dist <= 0f ? 1f : Mathf.Clamp01(1f - dist / 2.2f);
                        pixels[py * w + x] = new Color(1f, 1f, 1f, alpha);
                    }
                }
                ecgPulseTex.SetPixels(pixels);
                ecgPulseTex.Apply();
            }

            if (ecgFlatTex == null)
            {
                const int w = 32;
                const int h = 32;
                ecgFlatTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear
                };
                Color[] pixels = new Color[w * h];
                for (int py = 0; py < h; py++)
                {
                    float dist = Mathf.Abs(py - (h * 0.5f));
                    float alpha = Mathf.Clamp01(1f - dist / 1.8f);
                    for (int px = 0; px < w; px++)
                    {
                        pixels[py * w + px] = new Color(1f, 1f, 1f, alpha * 0.75f);
                    }
                }
                ecgFlatTex.SetPixels(pixels);
                ecgFlatTex.Apply();
            }
        }

        private void Update()
        {
            if (panelRoot == null) return;

            GameManager gm = GameManager.Instance;
            PlayerController local = PlayerController.Local;
            bool shouldShow = gm != null
                && gm.IsPlaying
                && local != null
                && !local.IsMonster
                && !RoomLobbyUI.IsLobbyVisible
                && !PauseMenuUI.IsPaused
                && !HUDManager.IsEndMatchVisible
                && !HUDManager.IsAnyGameplayModalOpen
                && !DroneController.IsLocalOperatorFlying;

            if (!shouldShow)
            {
                if (panelRoot.activeSelf) panelRoot.SetActive(false);
                return;
            }

            CollectSortedSurvivors();
            if (scratchSurvivors.Count == 0)
            {
                if (panelRoot.activeSelf) panelRoot.SetActive(false);
                return;
            }

            if (!panelRoot.activeSelf) panelRoot.SetActive(true);

            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < rows.Count; i++)
            {
                EcgRowWidget widget = rows[i];
                if (i >= scratchSurvivors.Count)
                {
                    if (widget.root.activeSelf) widget.root.SetActive(false);
                    continue;
                }

                if (!widget.root.activeSelf) widget.root.SetActive(true);

                PlayerHealth ph = scratchSurvivors[i];
                PlayerController pc = ph.GetComponent<PlayerController>();
                PlayerRole pr = ph.GetComponent<PlayerRole>();
                bool isLocal = pc != null && pc == PlayerController.Local;

                string roleShort = pr != null ? GetShortRoleTag(pr.Role) : "CRW";
                string roleName = pr != null ? GetRoleDisplayName(pr.Role) : GameLocalization.Text("Phi Hành Đoàn", "Crew");
                int slotNum = pc != null ? Mathf.Max(1, pc.SlotIndex + 1) : (i + 1);
                string labelText = isLocal
                    ? $"{roleShort} • P{slotNum} {roleName} {(GameLocalization.IsEnglish ? "(YOU)" : "(BẠN)")}"
                    : $"{roleShort} • P{slotNum} {roleName}";

                if (!string.Equals(widget.cachedName, labelText, System.StringComparison.Ordinal))
                {
                    widget.cachedName = labelText;
                    widget.nameText.text = labelText;
                }

                float hpRatio = ph.IsDead || ph.IsDowned ? 0f : (ph.IsEscaped ? 1f : ph.HealthPercent);
                widget.hpFill.fillAmount = hpRatio;

                Color stateColor;
                string statusStr;
                float scrollSpeed;
                bool flatline = false;

                if (ph.IsEscaped)
                {
                    stateColor = new Color(0.18f, 0.90f, 0.56f, 1f);
                    statusStr = GameLocalization.Text("THOÁT", "ESCAPED");
                    scrollSpeed = 0.65f;
                }
                else if (ph.IsDead)
                {
                    stateColor = new Color(0.50f, 0.56f, 0.64f, 0.85f);
                    statusStr = GameLocalization.Text("HY SINH", "KIA");
                    scrollSpeed = 0f;
                    flatline = true;
                }
                else if (ph.IsDowned)
                {
                    float flash = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 8.5f);
                    stateColor = new Color(1.0f, 0.18f, 0.22f, flash);
                    int bleed = Mathf.CeilToInt(Mathf.Max(0f, ph.BleedoutRemaining));
                    statusStr = ph.IsBleedoutEnabled
                        ? GameLocalization.Text($"GỤC {bleed}s", $"DOWN {bleed}s")
                        : GameLocalization.Text("GỤC NGÃ", "DOWNED");
                    scrollSpeed = 1.65f;
                }
                else
                {
                    int hpInt = Mathf.CeilToInt(ph.CurrentHealth);
                    statusStr = $"{hpInt} HP";
                    if (hpRatio <= 0.30f)
                    {
                        stateColor = new Color(0.98f, 0.26f, 0.24f, 1f);
                        scrollSpeed = 1.48f;
                    }
                    else if (hpRatio <= 0.65f)
                    {
                        stateColor = new Color(0.96f, 0.64f, 0.10f, 1f);
                        scrollSpeed = 1.08f;
                    }
                    else
                    {
                        stateColor = new Color(0.15f, 0.84f, 0.58f, 1f);
                        scrollSpeed = 0.78f;
                    }
                }

                if (!string.Equals(widget.cachedStatus, statusStr, System.StringComparison.Ordinal))
                {
                    widget.cachedStatus = statusStr;
                    widget.statusText.text = statusStr;
                }

                widget.leftStripe.color = stateColor;
                widget.statusText.color = stateColor;
                widget.hpFill.color = stateColor;
                widget.waveImage.color = stateColor;

                Texture desiredTex = flatline ? ecgFlatTex : ecgPulseTex;
                if (widget.waveImage.texture != desiredTex)
                {
                    widget.waveImage.texture = desiredTex;
                }

                if (!flatline)
                {
                    widget.scrollPhase = (widget.scrollPhase + dt * scrollSpeed) % 1f;
                    widget.waveImage.uvRect = new Rect(widget.scrollPhase, 0f, 1.35f, 1f);
                }
                else
                {
                    widget.waveImage.uvRect = new Rect(0f, 0f, 1f, 1f);
                }
            }
        }

        private void CollectSortedSurvivors()
        {
            scratchSurvivors.Clear();
            var active = PlayerHealth.ActivePlayers;
            for (int i = 0; i < active.Count; i++)
            {
                PlayerHealth ph = active[i];
                if (ph == null) continue;
                PlayerController pc = ph.GetComponent<PlayerController>();
                if (pc != null && pc.IsMonster) continue;
                scratchSurvivors.Add(ph);
            }

            scratchSurvivors.Sort((a, b) =>
            {
                PlayerController pa = a.GetComponent<PlayerController>();
                PlayerController pb = b.GetComponent<PlayerController>();
                bool la = pa != null && pa == PlayerController.Local;
                bool lb = pb != null && pb == PlayerController.Local;
                if (la != lb) return la ? -1 : 1;
                int sa = pa != null ? pa.SlotIndex : 99;
                int sb = pb != null ? pb.SlotIndex : 99;
                return sa.CompareTo(sb);
            });
        }

        private static string GetRoleDisplayName(SurvivorRole role)
        {
            return role switch
            {
                SurvivorRole.Engineer => GameLocalization.Text("Kỹ Sư", "Engineer"),
                SurvivorRole.Logistics => GameLocalization.Text("Hậu Cần", "Logistics"),
                SurvivorRole.DroneOperator => GameLocalization.Text("Drone", "Drone Op"),
                _ => GameLocalization.Text("Phi Hành Đoàn", "Crew")
            };
        }

        private static string GetShortRoleTag(SurvivorRole role)
        {
            return role switch
            {
                SurvivorRole.Engineer => "ENG",
                SurvivorRole.Logistics => "LOG",
                SurvivorRole.DroneOperator => "DRN",
                _ => "CRW"
            };
        }
    }
}
