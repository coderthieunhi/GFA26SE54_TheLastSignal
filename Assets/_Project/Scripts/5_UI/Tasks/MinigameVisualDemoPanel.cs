using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.UI.Tasks
{
    /// <summary>
    /// Live 60fps animated visual miniature demo for each of the 8 minigames.
    /// Replaces text-heavy paragraphs with immediate visual intuition:
    /// shows real-time motion, target zones, keycap prompts, and success states.
    /// </summary>
    public class MinigameVisualDemoPanel : MonoBehaviour
    {
        private TaskMinigameType currentType = TaskMinigameType.WireBridging;
        private float animTimer;
        private int forcedStep = -1;

        private RectTransform stageArea;

        // 1. Wire demo refs
        private GameObject wireGroup;
        private readonly RectTransform[] wireLines = new RectTransform[4];
        private readonly Image[] wireLineImgs = new Image[4];
        private readonly Image[] wireLeftNodes = new Image[4];
        private readonly Image[] wireRightNodes = new Image[4];
        private RectTransform wireCursor;
        private readonly Vector2[] wireLeftPos = new Vector2[4];
        private readonly Vector2[] wireRightPos = new Vector2[4];

        // 2. Valve demo refs
        private GameObject valveGroup;
        private RectTransform valveNeedle;
        private RectTransform valveWheel;
        private Image valveFillBar;
        private TextMeshProUGUI valveZoneTag;
        private Image valveKeyA, valveKeyD;

        // 3. Memory demo refs
        private GameObject memoryGroup;
        private readonly Image[] memMonTiles = new Image[9];
        private readonly Image[] memPadTiles = new Image[9];
        private TextMeshProUGUI memPhaseTag;

        // 4. Waveform demo refs
        private GameObject waveGroup;
        private WaveformGraphic waveGraphic;
        private Image waveKeyFreq, waveKeyAmp;
        private TextMeshProUGUI waveLockTag;

        // 5. Calibration demo refs
        private GameObject calibGroup;
        private RectTransform calibNeedle;
        private RectTransform calibZone;
        private Image calibZoneImg;
        private Image calibSpaceKey;
        private Image calibFeedbackBadge;
        private TextMeshProUGUI calibFeedbackText;

        // 6. PowerGrid demo refs
        private GameObject gridGroup;
        private readonly Image[,] gridTiles = new Image[4, 4];
        private readonly RectTransform[,] gridLines = new RectTransform[4, 4];
        private readonly Image[,] gridLineImgs = new Image[4, 4];
        private RectTransform gridRotateTile;
        private TextMeshProUGUI gridStatusTag;

        // 7. Isotope demo refs
        private GameObject isoGroup;
        private readonly Image[] isoRow1Pins = new Image[4];
        private readonly Image[] isoRow2Slots = new Image[4];
        private readonly Image[] isoRow2Pins = new Image[4];
        private TextMeshProUGUI isoStatusTag;

        // 8. CipherRing demo refs
        private GameObject cipherGroup;
        private readonly RectTransform[] cipherRings = new RectTransform[3];
        private readonly Image[] cipherNotches = new Image[3];
        private Image cipherLaser;
        private TextMeshProUGUI cipherStatusTag;
        private Texture2D ringTex;

        private static readonly Color Cyan = new Color(0.22f, 0.84f, 0.98f, 1f);
        private static readonly Color Green = new Color(0.16f, 0.86f, 0.50f, 1f);
        private static readonly Color Amber = new Color(0.98f, 0.70f, 0.18f, 1f);
        private static readonly Color Red = new Color(0.94f, 0.26f, 0.28f, 1f);
        private static readonly Color DarkSlot = new Color(0.08f, 0.11f, 0.16f, 1f);

        private void Awake()
        {
            BuildAllDemos();
        }

        private void OnDestroy()
        {
            if (ringTex != null)
            {
                Destroy(ringTex);
                ringTex = null;
            }
        }

        public void ShowMinigame(TaskMinigameType type, int focusStep = -1)
        {
            if (stageArea == null) BuildAllDemos();

            currentType = MinigameTutorialCatalog.NormalizeType(type);
            forcedStep = focusStep;
            animTimer = focusStep >= 0 ? focusStep * 1.4f : 0f;

            SetAllGroupsActive(false);
            switch (currentType)
            {
                case TaskMinigameType.WireBridging: if (wireGroup != null) wireGroup.SetActive(true); break;
                case TaskMinigameType.ValveBalancing: if (valveGroup != null) valveGroup.SetActive(true); break;
                case TaskMinigameType.MemorySequence: if (memoryGroup != null) memoryGroup.SetActive(true); break;
                case TaskMinigameType.WaveformTuning: if (waveGroup != null) waveGroup.SetActive(true); break;
                case TaskMinigameType.TimingCalibration: if (calibGroup != null) calibGroup.SetActive(true); break;
                case TaskMinigameType.PowerGridRouting: if (gridGroup != null) gridGroup.SetActive(true); break;
                case TaskMinigameType.IsotopeDecryption: if (isoGroup != null) isoGroup.SetActive(true); break;
                case TaskMinigameType.CipherRingAlignment: if (cipherGroup != null) cipherGroup.SetActive(true); break;
            }

            UpdateDemoFrame(0f);
        }

        public void JumpToStep(int stepIndex)
        {
            forcedStep = stepIndex;
            animTimer = Mathf.Clamp(stepIndex, 0, 2) * 1.4f;
            UpdateDemoFrame(0f);
        }

        private void Update()
        {
            if (!gameObject.activeInHierarchy) return;
            UpdateDemoFrame(Time.unscaledDeltaTime);
        }

        private void UpdateDemoFrame(float dt)
        {
            animTimer += dt;
            float cycle = (animTimer % 4.5f) / 4.5f;

            switch (currentType)
            {
                case TaskMinigameType.WireBridging: AnimateWire(cycle); break;
                case TaskMinigameType.ValveBalancing: AnimateValve(cycle); break;
                case TaskMinigameType.MemorySequence: AnimateMemory(cycle); break;
                case TaskMinigameType.WaveformTuning: AnimateWaveform(cycle); break;
                case TaskMinigameType.TimingCalibration: AnimateCalibration(cycle); break;
                case TaskMinigameType.PowerGridRouting: AnimatePowerGrid(cycle); break;
                case TaskMinigameType.IsotopeDecryption: AnimateIsotope(cycle); break;
                case TaskMinigameType.CipherRingAlignment: AnimateCipher(cycle); break;
            }
        }

        private void SetAllGroupsActive(bool active)
        {
            if (wireGroup != null) wireGroup.SetActive(active);
            if (valveGroup != null) valveGroup.SetActive(active);
            if (memoryGroup != null) memoryGroup.SetActive(active);
            if (waveGroup != null) waveGroup.SetActive(active);
            if (calibGroup != null) calibGroup.SetActive(active);
            if (gridGroup != null) gridGroup.SetActive(active);
            if (isoGroup != null) isoGroup.SetActive(active);
            if (cipherGroup != null) cipherGroup.SetActive(active);
        }

        private void BuildAllDemos()
        {
            if (stageArea != null) return;
            stageArea = GetComponent<RectTransform>();

            BuildWireDemo();
            BuildValveDemo();
            BuildMemoryDemo();
            BuildWaveformDemo();
            BuildCalibrationDemo();
            BuildPowerGridDemo();
            BuildIsotopeDemo();
            BuildCipherDemo();
            SetAllGroupsActive(false);
        }

        #region 1. Wire Bridging Demo
        private void BuildWireDemo()
        {
            wireGroup = CreateGroup("WireDemo");
            Color[] leftCols = { Green, Cyan, Amber, Red };
            int[] rightMap = { 2, 0, 3, 1 };

            for (int i = 0; i < 4; i++)
            {
                float y = 60f - i * 40f;
                wireLeftPos[i] = new Vector2(-120f, y);
                wireRightPos[i] = new Vector2(120f, y);

                wireLeftNodes[i] = CreateCircle($"L_{i}", wireGroup.transform, wireLeftPos[i], 20f, leftCols[i]);
                wireRightNodes[i] = CreateCircle($"R_{i}", wireGroup.transform, wireRightPos[i], 20f, leftCols[rightMap[i]]);

                GameObject lineGo = CreateUiObj($"WireLine_{i}", wireGroup.transform);
                wireLines[i] = lineGo.GetComponent<RectTransform>();
                wireLines[i].pivot = new Vector2(0f, 0.5f);
                wireLineImgs[i] = lineGo.AddComponent<Image>();
                wireLineImgs[i].sprite = VietnameseUiFontUtility.GetSolidWhiteSprite();
                wireLineImgs[i].color = leftCols[i];
                lineGo.SetActive(false);
            }

            Image cursorImg = CreateCircle("DragCursor", wireGroup.transform, Vector2.zero, 14f, Color.white);
            wireCursor = cursorImg.rectTransform;
        }

        private void AnimateWire(float t)
        {
            int[] targetRightIdx = { 1, 3, 0, 2 }; // Maps left i -> right node of same color
            float scaled = t * 4.4f;
            for (int i = 0; i < 4; i++)
            {
                Vector2 a = wireLeftPos[i];
                Vector2 b = wireRightPos[targetRightIdx[i]];
                float segProgress = Mathf.Clamp01(scaled - i * 0.95f);

                if (segProgress <= 0f)
                {
                    wireLines[i].gameObject.SetActive(false);
                }
                else
                {
                    wireLines[i].gameObject.SetActive(true);
                    Vector2 tip = Vector2.Lerp(a, b, segProgress);
                    PositionLine(wireLines[i], a, tip, 5f);
                    if (segProgress < 1f)
                    {
                        wireCursor.anchoredPosition = tip;
                    }
                }
            }
            wireCursor.gameObject.SetActive(scaled < 3.9f);
        }
        #endregion

        #region 2. Valve Balancing Demo
        private void BuildValveDemo()
        {
            valveGroup = CreateGroup("ValveDemo");

            // Left gauge track
            Image gaugeBg = CreateRect("GaugeTrack", valveGroup.transform, new Vector2(-115f, 8f), new Vector2(170f, 34f), DarkSlot);
            AddOutline(gaugeBg.gameObject, SciFiUiTheme.BorderSubtle);

            CreateRect("GreenZone", gaugeBg.transform, new Vector2(0f, 0f), new Vector2(58f, 30f), new Color(0.14f, 0.74f, 0.42f, 0.72f));
            CreateRect("RedZone", gaugeBg.transform, new Vector2(64f, 0f), new Vector2(38f, 30f), new Color(0.86f, 0.20f, 0.22f, 0.72f));
            Image needleImg = CreateRect("Needle", gaugeBg.transform, Vector2.zero, new Vector2(6f, 44f), Color.white);
            valveNeedle = needleImg.rectTransform;

            // Stabilization bar below gauge
            Image stabBg = CreateRect("StabTrack", valveGroup.transform, new Vector2(-115f, -44f), new Vector2(170f, 14f), DarkSlot);
            valveFillBar = CreateRect("StabFill", stabBg.transform, Vector2.zero, new Vector2(166f, 10f), Green);
            valveFillBar.type = Image.Type.Filled;
            valveFillBar.fillMethod = Image.FillMethod.Horizontal;

            valveZoneTag = CreateLabel("ZoneTag", valveGroup.transform, new Vector2(-115f, 44f), new Vector2(190f, 22f), "GREEN = OK", 12f, Green);

            // Right rotating valve wheel (uses exact ValveWheel sprite from main minigame)
            Sprite realValveSprite = Resources.Load<Sprite>("UI/Tasks/ValveWheel");
            if (realValveSprite != null)
            {
                Image wheelImg = CreateRect("ValveWheelReal", valveGroup.transform, new Vector2(115f, 8f), new Vector2(106f, 106f), Color.white);
                wheelImg.sprite = realValveSprite;
                wheelImg.preserveAspect = true;
                valveWheel = wheelImg.rectTransform;
            }
            else
            {
                if (ringTex == null) ringTex = CreateRingTexture(128);
                Image outer = CreateRect("WheelOuter", valveGroup.transform, new Vector2(115f, 8f), new Vector2(96f, 96f), Cyan);
                outer.sprite = Sprite.Create(ringTex, new Rect(0, 0, 128, 128), new Vector2(0.5f, 0.5f));
                valveWheel = outer.rectTransform;
                CreateRect("SpokeH", valveWheel, Vector2.zero, new Vector2(82f, 8f), Cyan);
                CreateRect("SpokeV", valveWheel, Vector2.zero, new Vector2(8f, 82f), Cyan);
                CreateCircle("Hub", valveWheel, Vector2.zero, 22f, SciFiUiTheme.PanelBgDark);
            }

            valveKeyA = CreateKeyBadge("KeyA", valveGroup.transform, new Vector2(72f, -60f), "[A/←]", 56f);
            valveKeyD = CreateKeyBadge("KeyD", valveGroup.transform, new Vector2(158f, -60f), "[D/→]", 56f);
        }

        private void AnimateValve(float t)
        {
            // Needle starts low (-60), gets pushed by [D] into green zone (0) and holds
            float x;
            bool pressingD = false;
            bool pressingA = false;
            float fill;
            if (t < 0.30f)
            {
                float u = t / 0.30f;
                x = Mathf.Lerp(-68f, -4f, u);
                pressingD = true;
                fill = 0.1f;
            }
            else if (t < 0.85f)
            {
                float u = (t - 0.30f) / 0.55f;
                x = Mathf.Sin(u * 12f) * 14f;
                pressingD = Mathf.Sin(u * 12f) < 0f;
                pressingA = !pressingD;
                fill = Mathf.Lerp(0.1f, 1f, u);
            }
            else
            {
                x = 0f;
                fill = 1f;
            }

            valveNeedle.anchoredPosition = new Vector2(x, 0f);
            valveFillBar.fillAmount = fill;
            valveWheel.localEulerAngles = new Vector3(0f, 0f, -t * 260f);
            valveKeyD.color = pressingD ? Cyan : DarkSlot;
            valveKeyA.color = pressingA ? Amber : DarkSlot;
            valveZoneTag.text = fill >= 0.99f
                ? GameLocalization.Text("✓ ĐÃ KHÓA 100%", "✓ 100% LOCKED")
                : GameLocalization.Text("GIỮ KIM Ở VÙNG XANH", "HOLD IN GREEN ZONE");
            valveZoneTag.color = fill >= 0.99f ? Green : Cyan;
        }
        #endregion

        #region 3. Memory Sequence Demo
        private void BuildMemoryDemo()
        {
            memoryGroup = CreateGroup("MemoryDemo");

            CreateLabel("WatchLbl", memoryGroup.transform, new Vector2(-115f, 70f), new Vector2(130f, 20f), "1. WATCH", 11.5f, Cyan);
            CreateLabel("RepeatLbl", memoryGroup.transform, new Vector2(115f, 70f), new Vector2(130f, 20f), "2. REPEAT [1-9]", 11.5f, Green);
            memPhaseTag = CreateLabel("ArrowLbl", memoryGroup.transform, new Vector2(0f, 0f), new Vector2(60f, 30f), "→", 26f, Color.white);

            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int idx = r * 3 + c;
                    Vector2 offset = new Vector2((c - 1) * 34f, (1 - r) * 34f);
                    memMonTiles[idx] = CreateRect($"Mon_{idx}", memoryGroup.transform, new Vector2(-115f, -4f) + offset, new Vector2(28f, 28f), DarkSlot);
                    memPadTiles[idx] = CreateRect($"Pad_{idx}", memoryGroup.transform, new Vector2(115f, -4f) + offset, new Vector2(28f, 28f), DarkSlot);
                    CreateLabel($"Num_{idx}", memPadTiles[idx].transform, Vector2.zero, new Vector2(28f, 28f), (idx + 1).ToString(), 11f, SciFiUiTheme.TextMuted);
                }
            }
        }

        private void AnimateMemory(float t)
        {
            int[] seq = { 0, 4, 8 };
            for (int i = 0; i < 9; i++)
            {
                memMonTiles[i].color = DarkSlot;
                memPadTiles[i].color = DarkSlot;
            }

            if (t < 0.48f)
            {
                int step = Mathf.Min(2, Mathf.FloorToInt((t / 0.48f) * 3f));
                memMonTiles[seq[step]].color = Cyan;
                memPhaseTag.color = Cyan;
            }
            else
            {
                int step = Mathf.Min(2, Mathf.FloorToInt(((t - 0.48f) / 0.48f) * 3f));
                for (int s = 0; s <= step; s++)
                {
                    memPadTiles[seq[s]].color = Green;
                }
                memPhaseTag.color = Green;
            }
        }
        #endregion

        #region 4. Waveform Tuning Demo
        private void BuildWaveformDemo()
        {
            waveGroup = CreateGroup("WaveDemo");

            Image scope = CreateRect("ScopeBg", waveGroup.transform, new Vector2(0f, 14f), new Vector2(360f, 114f), new Color(0.02f, 0.04f, 0.06f, 1f));
            AddOutline(scope.gameObject, SciFiUiTheme.BorderCyan);

            GameObject wgGo = CreateUiObj("WaveformGraphic", scope.transform);
            RectTransform wgRt = wgGo.GetComponent<RectTransform>();
            wgRt.anchorMin = Vector2.zero;
            wgRt.anchorMax = Vector2.one;
            wgRt.offsetMin = new Vector2(8f, 6f);
            wgRt.offsetMax = new Vector2(-8f, -6f);
            waveGraphic = wgGo.AddComponent<WaveformGraphic>();
            waveGraphic.TargetFrequency = 3.2f;
            waveGraphic.TargetAmplitude = 0.70f;

            waveKeyFreq = CreateKeyBadge("KeyAD", waveGroup.transform, new Vector2(-115f, -64f), "[A/D] FREQ", 112f);
            waveKeyAmp = CreateKeyBadge("KeyWS", waveGroup.transform, new Vector2(15f, -64f), "[W/S] AMP", 112f);
            waveLockTag = CreateLabel("WaveTag", waveGroup.transform, new Vector2(140f, -64f), new Vector2(115f, 24f), "MATCH", 12f, Green);
        }

        private void AnimateWaveform(float t)
        {
            if (waveGraphic == null) return;
            float f;
            float a;
            bool locked = false;
            bool adjFreq = false;
            bool adjAmp = false;

            if (t < 0.35f)
            {
                float u = t / 0.35f;
                f = Mathf.Lerp(1.4f, 3.2f, u);
                a = 0.28f;
                adjFreq = true;
            }
            else if (t < 0.70f)
            {
                float u = (t - 0.35f) / 0.35f;
                f = 3.2f;
                a = Mathf.Lerp(0.28f, 0.70f, u);
                adjAmp = true;
            }
            else
            {
                f = 3.2f;
                a = 0.70f;
                locked = true;
            }

            waveGraphic.PlayerFrequency = f;
            waveGraphic.PlayerAmplitude = a;
            waveGraphic.MatchFactor = locked ? 1f : (t > 0.35f ? 0.65f : 0.2f);
            waveGraphic.IsLocked = locked;

            waveKeyFreq.color = adjFreq ? Cyan : DarkSlot;
            waveKeyAmp.color = adjAmp ? Cyan : DarkSlot;
            waveLockTag.text = locked
                ? GameLocalization.Text("✓ ĐÃ KHÓA", "✓ LOCKED")
                : GameLocalization.Text("CHỈNH KHỚP", "ALIGNING");
            waveLockTag.color = locked ? Green : Amber;
        }
        #endregion

        #region 5. Timing Calibration Demo
        private void BuildCalibrationDemo()
        {
            calibGroup = CreateGroup("CalibDemo");

            Image track = CreateRect("Track", calibGroup.transform, new Vector2(0f, 26f), new Vector2(360f, 38f), DarkSlot);
            AddOutline(track.gameObject, SciFiUiTheme.BorderSubtle);

            calibZoneImg = CreateRect("TargetZone", track.transform, new Vector2(40f, 0f), new Vector2(72f, 32f), new Color(0.14f, 0.80f, 0.45f, 0.78f));
            calibZone = calibZoneImg.rectTransform;

            Image needle = CreateRect("Needle", track.transform, Vector2.zero, new Vector2(6f, 48f), Color.white);
            calibNeedle = needle.rectTransform;

            calibFeedbackBadge = CreateRect("FeedbackBadge", calibGroup.transform, new Vector2(0f, -22f), new Vector2(210f, 28f), DarkSlot);
            calibFeedbackBadge.sprite = SciFiUiTheme.GetBeveledPillSprite();
            calibFeedbackBadge.type = Image.Type.Sliced;
            AddOutline(calibFeedbackBadge.gameObject, SciFiUiTheme.BorderSubtle);
            calibFeedbackText = CreateLabel("FeedbackTxt", calibFeedbackBadge.transform, Vector2.zero, new Vector2(198f, 24f), "WAIT", 12.5f, Color.white);

            calibSpaceKey = CreateKeyBadge("SpaceKey", calibGroup.transform, new Vector2(0f, -64f), "[SPACE] / CLICK", 150f);
        }

        private void AnimateCalibration(float t)
        {
            // Sweep back & forth across track; highlight both a MISS outside zone (early) and HIT inside zone
            float x = Mathf.Sin(t * Mathf.PI * 2f) * 160f;
            calibNeedle.anchoredPosition = new Vector2(x, 0f);
            bool inZone = Mathf.Abs(x - calibZone.anchoredPosition.x) <= 36f;
            bool demoMissFlash = !inZone && t > 0.42f && t < 0.56f;

            if (inZone)
            {
                calibSpaceKey.color = Green;
                calibNeedle.GetComponent<Image>().color = Green;
                calibZoneImg.color = new Color(0.18f, 0.96f, 0.55f, 0.95f);
                calibFeedbackBadge.color = new Color(0.08f, 0.36f, 0.22f, 0.98f);
                calibFeedbackText.color = Green;
                calibFeedbackText.text = GameLocalization.Text("✓ ĐÚNG! TRÚNG VÙNG XANH", "✓ HIT! GREEN ZONE");
            }
            else if (demoMissFlash)
            {
                calibSpaceKey.color = Red;
                calibNeedle.GetComponent<Image>().color = Red;
                calibZoneImg.color = new Color(0.14f, 0.80f, 0.45f, 0.55f);
                calibFeedbackBadge.color = new Color(0.38f, 0.08f, 0.10f, 0.98f);
                calibFeedbackText.color = Red;
                calibFeedbackText.text = GameLocalization.Text("✗ SAI! TRƯỢT VÙNG XANH", "✗ MISS! OUTSIDE ZONE");
            }
            else
            {
                calibSpaceKey.color = DarkSlot;
                calibNeedle.GetComponent<Image>().color = Color.white;
                calibZoneImg.color = new Color(0.14f, 0.80f, 0.45f, 0.72f);
                calibFeedbackBadge.color = DarkSlot;
                calibFeedbackText.color = SciFiUiTheme.TextSecondary;
                calibFeedbackText.text = GameLocalization.Text("CHỜ KIM VÀO VÙNG XANH...", "WAIT FOR GREEN ZONE...");
            }
        }
        #endregion

        #region 6. Power Grid Routing Demo
        private void BuildPowerGridDemo()
        {
            gridGroup = CreateGroup("GridDemo");
            CreateLabel("InTag", gridGroup.transform, new Vector2(-132f, 52f), new Vector2(46f, 22f), "IN →", 11.5f, Green);
            CreateLabel("OutTag", gridGroup.transform, new Vector2(132f, -52f), new Vector2(54f, 22f), "→ OUT", 11.5f, Cyan);

            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    Vector2 pos = new Vector2((c - 1.5f) * 38f, (1.5f - r) * 36f);
                    Image tile = CreateRect($"G_{r}_{c}", gridGroup.transform, pos, new Vector2(32f, 30f), DarkSlot);
                    AddOutline(tile.gameObject, SciFiUiTheme.BorderSubtle);
                    gridTiles[r, c] = tile;

                    Image bar = CreateRect($"Pipe_{r}_{c}", tile.transform, Vector2.zero, new Vector2(26f, 7f), new Color(0.28f, 0.34f, 0.44f, 1f));
                    gridLineImgs[r, c] = bar;
                    gridLines[r, c] = bar.rectTransform;

                    if (r == 1 && c == 2)
                    {
                        tile.color = new Color(0.26f, 0.06f, 0.06f, 1f);
                        bar.gameObject.SetActive(false);
                        CreateLabel("Hazard", tile.transform, Vector2.zero, new Vector2(30f, 28f), "!", 15f, Red);
                    }
                    if (r == 0 && c == 2)
                    {
                        gridRotateTile = tile.rectTransform;
                    }
                }
            }

            gridStatusTag = CreateLabel("GridKey", gridGroup.transform, new Vector2(0f, -84f), new Vector2(280f, 20f), "CLICK / [Q/E] ROTATE • AVOID [!]", 11.5f, Amber);
        }

        private void AnimatePowerGrid(float t)
        {
            // Path: (0,0) -> (0,1) -> (0,2 rotates!) -> (0,3) -> (1,3) -> (2,3) -> (3,3)
            (int r, int c)[] path = { (0, 0), (0, 1), (0, 2), (0, 3), (1, 3), (2, 3), (3, 3) };
            bool rotated = t >= 0.25f;
            if (gridRotateTile != null)
            {
                gridRotateTile.localRotation = Quaternion.Euler(0f, 0f, rotated ? 0f : 90f);
            }

            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    if (r == 1 && c == 2) continue;
                    gridLineImgs[r, c].color = new Color(0.28f, 0.34f, 0.44f, 1f);
                    if (c == 3 && r > 0)
                    {
                        gridLines[r, c].localRotation = Quaternion.Euler(0f, 0f, 90f);
                    }
                }
            }

            int lit = rotated ? Mathf.Clamp(Mathf.FloorToInt(((t - 0.25f) / 0.6f) * path.Length) + 2, 2, path.Length) : 2;
            for (int i = 0; i < lit; i++)
            {
                gridLineImgs[path[i].r, path[i].c].color = lit == path.Length ? Green : Cyan;
            }
            gridStatusTag.color = lit == path.Length ? Green : Cyan;
        }
        #endregion

        #region 7. Isotope Decryption Demo
        private void BuildIsotopeDemo()
        {
            isoGroup = CreateGroup("IsotopeDemo");
            Color[] codeCols = { Green, Cyan, Amber, Red };

            // Row 1 (clue)
            for (int i = 0; i < 4; i++)
            {
                int pick = i == 0 ? 0 : (i == 1 ? 2 : (i == 2 ? 4 : 5));
                Color c = pick < codeCols.Length ? codeCols[pick] : new Color(0.35f, 0.45f, 0.85f, 1f);
                CreateRect($"R1S_{i}", isoGroup.transform, new Vector2(-130f + i * 42f, 34f), new Vector2(34f, 34f), c);
                isoRow1Pins[i] = CreateCircle($"R1P_{i}", isoGroup.transform, new Vector2(68f + i * 24f, 34f), 14f, i == 0 ? Green : (i == 1 ? Amber : DarkSlot));
            }

            // Row 2 (solved)
            for (int i = 0; i < 4; i++)
            {
                isoRow2Slots[i] = CreateRect($"R2S_{i}", isoGroup.transform, new Vector2(-130f + i * 42f, -18f), new Vector2(34f, 34f), DarkSlot);
                isoRow2Pins[i] = CreateCircle($"R2P_{i}", isoGroup.transform, new Vector2(68f + i * 24f, -18f), 14f, DarkSlot);
            }

            isoStatusTag = CreateLabel("IsoLegend", isoGroup.transform, new Vector2(0f, -70f), new Vector2(380f, 22f),
                "<color=#22C55E>●</color> EXACT   <color=#F59E0B>●</color> WRONG SPOT   <color=#64748B>●</color> NONE", 12f, SciFiUiTheme.TextPrimary);
        }

        private void AnimateIsotope(float t)
        {
            Color[] codeCols = { Green, Cyan, Amber, Red };
            int filled = Mathf.Clamp(Mathf.FloorToInt(t * 5f), 0, 4);
            for (int i = 0; i < 4; i++)
            {
                isoRow2Slots[i].color = i < filled ? codeCols[i] : DarkSlot;
                isoRow2Pins[i].color = filled == 4 ? Green : DarkSlot;
            }
        }
        #endregion

        #region 8. Cipher Ring Alignment Demo
        private void BuildCipherDemo()
        {
            cipherGroup = CreateGroup("CipherDemo");
            ringTex = CreateRingTexture(128);
            Sprite ringSprite = Sprite.Create(ringTex, new Rect(0, 0, 128, 128), new Vector2(0.5f, 0.5f));

            float[] sizes = { 138f, 98f, 60f };
            for (int i = 0; i < 3; i++)
            {
                GameObject rGo = CreateUiObj($"Ring_{i}", cipherGroup.transform);
                RectTransform rt = rGo.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(sizes[i], sizes[i]);
                rt.anchoredPosition = new Vector2(0f, -6f);

                Image img = rGo.AddComponent<Image>();
                img.sprite = ringSprite;
                img.color = new Color(0.24f, 0.56f, 0.78f, 0.85f);

                // Top notch indicator on the ring
                Image notch = CreateRect($"Notch_{i}", rGo.transform, new Vector2(0f, sizes[i] * 0.47f), new Vector2(8f, 14f), Amber);
                cipherRings[i] = rt;
                cipherNotches[i] = notch;
            }

            cipherLaser = CreateRect("TopLaser", cipherGroup.transform, new Vector2(0f, 44f), new Vector2(4f, 92f), Red);
            cipherStatusTag = CreateLabel("CipherTag", cipherGroup.transform, new Vector2(0f, -84f), new Vector2(360f, 20f), "[1/2/3] RING  •  [A/D] ALIGN TO 0°", 11.5f, Cyan);
        }

        private void AnimateCipher(float t)
        {
            float align = Mathf.Clamp01(t / 0.72f);
            float[] startAngles = { 75f, -110f, 45f };
            bool allAligned = align >= 0.99f;

            for (int i = 0; i < 3; i++)
            {
                float ang = Mathf.Lerp(startAngles[i], 0f, align);
                cipherRings[i].localRotation = Quaternion.Euler(0f, 0f, ang);
                cipherNotches[i].color = allAligned ? Green : Amber;
            }
            cipherLaser.color = allAligned ? Green : Red;
            cipherStatusTag.color = allAligned ? Green : Cyan;
            cipherStatusTag.text = allAligned
                ? GameLocalization.Text("✓ 3 VÒNG THẲNG HÀNG (0°)", "✓ ALL 3 RINGS ALIGNED (0°)")
                : "[1/2/3] SELECT  •  [A/D] ALIGN 0°";
        }

        private static Texture2D CreateRingTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            float c = (size - 1) * 0.5f;
            float outer = c - 2f;
            float inner = outer - 8f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), new Vector2(c, c));
                    float a = (d <= outer && d >= inner) ? 1f : 0f;
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            tex.Apply();
            return tex;
        }
        #endregion

        #region UI Primitive Builders
        private GameObject CreateGroup(string name)
        {
            GameObject go = CreateUiObj(name, stageArea);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            return go;
        }

        private static GameObject CreateUiObj(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private static Image CreateRect(string name, Transform parent, Vector2 pos, Vector2 size, Color col)
        {
            GameObject go = CreateUiObj(name, parent);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            Image img = go.AddComponent<Image>();
            img.sprite = VietnameseUiFontUtility.GetSolidWhiteSprite();
            img.color = col;
            img.raycastTarget = false;
            return img;
        }

        private static Image CreateCircle(string name, Transform parent, Vector2 pos, float diameter, Color col)
        {
            Image img = CreateRect(name, parent, pos, new Vector2(diameter, diameter), col);
            img.sprite = SciFiUiTheme.GetCapsuleSprite();
            img.type = Image.Type.Sliced;
            return img;
        }

        private static Image CreateKeyBadge(string name, Transform parent, Vector2 pos, string text, float width)
        {
            Image bg = CreateRect(name, parent, pos, new Vector2(width, 24f), DarkSlot);
            bg.sprite = SciFiUiTheme.GetBeveledPillSprite();
            bg.type = Image.Type.Sliced;
            AddOutline(bg.gameObject, SciFiUiTheme.BorderCyan);
            CreateLabel("Lbl", bg.transform, Vector2.zero, new Vector2(width - 6f, 22f), text, 11f, Color.white);
            return bg;
        }

        private static TextMeshProUGUI CreateLabel(string name, Transform parent, Vector2 pos, Vector2 size, string text, float fontSize, Color col)
        {
            GameObject go = CreateUiObj(name, parent);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = col;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.richText = true;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static void AddOutline(GameObject go, Color col)
        {
            Outline ol = go.AddComponent<Outline>();
            ol.effectColor = col;
            ol.effectDistance = new Vector2(1.2f, -1.2f);
        }

        private static void PositionLine(RectTransform lineRt, Vector2 a, Vector2 b, float thickness)
        {
            Vector2 dir = b - a;
            float dist = dir.magnitude;
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            lineRt.anchoredPosition = a;
            lineRt.sizeDelta = new Vector2(dist, thickness);
            lineRt.localRotation = Quaternion.Euler(0f, 0f, angle);
        }
        #endregion
    }
}
