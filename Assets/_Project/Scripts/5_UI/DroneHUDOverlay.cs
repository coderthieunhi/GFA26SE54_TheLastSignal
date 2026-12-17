using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Brutalist Sci-Fi Full-Screen CRT Overlay for Recon Drone (FR-SUR-06, BR-17, GDD 9.1.1).
    /// Features:
    /// - True full-screen 1920x1080 canvas anchoring (no center clumping).
    /// - High-tech top telemetry header with real-time grid coordinates, velocity, and battery gauge.
    /// - Crisp bottom controls & operator vulnerability monitor.
    /// - Dedicated bottom-right circular motion radar scope with concentric range rings and blips.
    /// - Hostile proximity warning banner (The Shade detection).
    /// - Tactical center reticle and subtle CRT surveillance corner brackets.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class DroneHUDOverlay : MonoBehaviour
    {
        public static DroneHUDOverlay Instance { get; private set; }

        /// <summary>
        /// Safe singleton getter/factory ensuring DroneHUDOverlay always exists in its own
        /// dedicated ScreenSpaceOverlay Canvas at resolution 1920x1080 (never parented to WorldSpace canvases).
        /// </summary>
        public static DroneHUDOverlay GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null)
            {
                Instance.gameObject.SetActive(true);
                Instance.EnsureCanvasAndHierarchy();
                return Instance;
            }

            DroneHUDOverlay existing = FindAnyObjectByType<DroneHUDOverlay>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.gameObject.SetActive(true);
                existing.EnsureCanvasAndHierarchy();
                return existing;
            }

            GameObject hudGo = new GameObject("DroneHUDCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            hudGo.transform.SetParent(null, false);

            Canvas canvas = hudGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 95;

            CanvasScaler scaler = hudGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            DroneHUDOverlay overlay = hudGo.AddComponent<DroneHUDOverlay>();
            overlay.EnsureCanvasAndHierarchy();
            return overlay;
        }

        [Header("Telemetry Labels")]
        [SerializeField] private TextMeshProUGUI titleText;
        [SerializeField] private TextMeshProUGUI signalText;
        [SerializeField] private TextMeshProUGUI coordsText;
        [SerializeField] private TextMeshProUGUI flightSpeedText;
        [SerializeField] private TextMeshProUGUI operatorStatusText;
        [SerializeField] private TextMeshProUGUI controlsPromptText;

        [Header("Battery Display")]
        [SerializeField] private Image batteryBarFill;
        [SerializeField] private TextMeshProUGUI batteryText;
        [SerializeField] private GameObject lowBatteryWarningBanner;

        [Header("Radar Display")]
        [SerializeField] private RectTransform radarScopeRect;
        [SerializeField] private RectTransform radarSweepArm;
        [SerializeField] private TextMeshProUGUI radarTargetCountText;
        [SerializeField] private GameObject radarBlipContainer;
        [SerializeField] private GameObject threatAlertBanner;
        [SerializeField] private TextMeshProUGUI threatAlertText;

        [Header("Tactical Modules & Alerts")]
        [SerializeField] private TextMeshProUGUI uvFlashStatusText;
        [SerializeField] private Image uvFlashFillBar;
        [SerializeField] private TextMeshProUGUI doorOverrideStatusText;
        [SerializeField] private Image doorOverrideAccentBar;
        [SerializeField] private GameObject statusToastBanner;
        [SerializeField] private TextMeshProUGUI statusToastText;

        [Header("Root")]
        [SerializeField] private GameObject overlayRoot;

        [Header("Reticle & Crosshair")]
        [SerializeField] private bool showCenterReticle = false;

        private DroneController activeDrone;
        private Rigidbody2D cachedDroneRb;
        private TheLastSignal.Entities.Player.PlayerController cachedPilotController;
        private TheLastSignal.Entities.Player.PlayerHealth cachedPilotHealth;
        private float nextTelemetryTextTime;
        private string cachedCoordsText;
        private string cachedTitleText;
        private string cachedControlsText;
        private string cachedSpeedText;
        private string cachedSignalText;
        private string cachedOperatorText;
        private string cachedUvStatusText;
        private string cachedDoorStatusText;
        private readonly List<GameObject> activeBlipObjects = new List<GameObject>();
        private float sweepAngle = 0f;
        private bool isOpen = false;
        private float statusToastTimer = 0f;
        private TheLastSignal.Core.GameLanguage? builtLanguage = null;

        public bool IsOpen => isOpen;

        private void OnEnable()
        {
            TheLastSignal.Core.GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            TheLastSignal.Core.GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            TheLastSignal.Core.GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
        }

        private void HandleLanguageChanged(TheLastSignal.Core.GameLanguage _)
        {
            cachedCoordsText = null;
            cachedTitleText = null;
            cachedControlsText = null;
            cachedSpeedText = null;
            cachedSignalText = null;
            cachedOperatorText = null;
            cachedUvStatusText = null;
            cachedDoorStatusText = null;
            if (isOpen && activeDrone != null)
            {
                EnsureCanvasAndHierarchy();
                if (overlayRoot != null) overlayRoot.SetActive(true);
                HandleBatteryChanged(activeDrone.CurrentBattery);
                RefreshTacticalModulesUI();
            }
        }

        private void Awake()
        {
            Instance = this;

            // Dedicated Server safety guard (ARCHITECTURE_RULES.md Rule 2 & 4)
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                gameObject.SetActive(false);
                return;
            }

            EnsureCanvasAndHierarchy();
            if (!showCenterReticle)
            {
                RemoveExistingReticles();
            }
            Close();
        }

        public void Open(DroneController drone)
        {
            if (drone == null) return;

            if (activeDrone != null)
            {
                activeDrone.OnBatteryChanged -= HandleBatteryChanged;
                activeDrone.OnRadarSweep -= HandleRadarSweep;
                activeDrone.OnFlightStateChanged -= HandleFlightStateChanged;
                activeDrone.OnFlashBurstStarted -= HandleFlashBurstStarted;
                activeDrone.OnDoorOverrideResult -= HandleDoorOverrideResult;
                activeDrone.OnDroneStatusAlert -= HandleDroneStatusAlert;
                activeDrone.OnDroneJammed -= HandleDroneJammed;
                activeDrone = null;
            }

            gameObject.SetActive(true);
            EnsureCanvasAndHierarchy();
            if (overlayRoot != null) overlayRoot.SetActive(true);

            activeDrone = drone;
            activeDrone.OnBatteryChanged += HandleBatteryChanged;
            activeDrone.OnRadarSweep += HandleRadarSweep;
            activeDrone.OnFlightStateChanged += HandleFlightStateChanged;
            activeDrone.OnFlashBurstStarted += HandleFlashBurstStarted;
            activeDrone.OnDoorOverrideResult += HandleDoorOverrideResult;
            activeDrone.OnDroneStatusAlert += HandleDroneStatusAlert;
            activeDrone.OnDroneJammed += HandleDroneJammed;

            isOpen = true;
            statusToastTimer = 0f;

            if (!showCenterReticle)
            {
                RemoveExistingReticles();
            }

            HandleBatteryChanged(activeDrone.CurrentBattery);
            RefreshTacticalModulesUI();
            if (lowBatteryWarningBanner != null) lowBatteryWarningBanner.SetActive(false);
            if (threatAlertBanner != null) threatAlertBanner.SetActive(false);
            if (statusToastBanner != null) statusToastBanner.SetActive(false);
        }

        public void Close()
        {
            isOpen = false;
            statusToastTimer = 0f;
            if (activeDrone != null)
            {
                activeDrone.OnBatteryChanged -= HandleBatteryChanged;
                activeDrone.OnRadarSweep -= HandleRadarSweep;
                activeDrone.OnFlightStateChanged -= HandleFlightStateChanged;
                activeDrone.OnFlashBurstStarted -= HandleFlashBurstStarted;
                activeDrone.OnDoorOverrideResult -= HandleDoorOverrideResult;
                activeDrone.OnDroneStatusAlert -= HandleDroneStatusAlert;
                activeDrone.OnDroneJammed -= HandleDroneJammed;
                activeDrone = null;
            }

            ClearBlips();
            if (overlayRoot != null) overlayRoot.SetActive(false);
            gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (activeDrone != null)
            {
                activeDrone.OnBatteryChanged -= HandleBatteryChanged;
                activeDrone.OnRadarSweep -= HandleRadarSweep;
                activeDrone.OnFlightStateChanged -= HandleFlightStateChanged;
                activeDrone.OnFlashBurstStarted -= HandleFlashBurstStarted;
                activeDrone.OnDoorOverrideResult -= HandleDoorOverrideResult;
                activeDrone.OnDroneStatusAlert -= HandleDroneStatusAlert;
                activeDrone.OnDroneJammed -= HandleDroneJammed;
                activeDrone = null;
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void HandleFlashBurstStarted()
        {
            ShowStatusBanner(TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#66F0FF>[UV FLASH]</color> ĐÃ KÍCH HOẠT XUNG CỰC TÍM — LÀM CHẬM & CHẶN LƯỚT THE SHADE!</b>",
                "<b><color=#66F0FF>[UV FLASH]</color> HIGH-ENERGY UV BURST ACTIVE — SHADE SLOWED & DASH SUPPRESSED!</b>"), 2.2f);
        }

        private void HandleDoorOverrideResult(string doorDisplayName, bool isNowOpen, float tempDurationSeconds)
        {
            string doorLabel = string.IsNullOrEmpty(doorDisplayName)
                ? TheLastSignal.Core.GameLocalization.Text("CỬA", "DOOR")
                : TheLastSignal.Core.GameLocalization.LocalizeStationName(doorDisplayName).ToUpperInvariant();
            string stateLabel = tempDurationSeconds > 0.01f
                ? TheLastSignal.Core.GameLocalization.Text($"MỞ TẠM {tempDurationSeconds:0.0}s", $"TEMP OPEN {tempDurationSeconds:0.0}s")
                : (isNowOpen
                    ? TheLastSignal.Core.GameLocalization.Text("ĐÃ MỞ", "OPENED")
                    : TheLastSignal.Core.GameLocalization.Text("ĐÃ ĐÓNG", "SEALED"));
            ShowStatusBanner(TheLastSignal.Core.GameLocalization.Text(
                $"<b><color=#00FFCC>[ĐIỀU KHIỂN CỬA]</color> {doorLabel}: {stateLabel} (-{activeDrone?.DoorOverrideCost ?? 10f:0} PIN)</b>",
                $"<b><color=#00FFCC>[DOOR OVERRIDE]</color> {doorLabel}: {stateLabel} (-{activeDrone?.DoorOverrideCost ?? 10f:0} BAT)</b>"), 2.0f);
        }

        private void HandleDroneStatusAlert(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            ShowStatusBanner($"<b><color=#FFAA33>[!] {message}</color></b>", 2.2f);
        }

        private void HandleDroneJammed(float duration)
        {
            ShowStatusBanner(TheLastSignal.Core.GameLocalization.Text(
                $"<b><color=#FF3333>[MẤT TÍN HIỆU]</color> THE SHADE PHÁ NHIỄU DRONE ({duration:0}s)!</b>",
                $"<b><color=#FF3333>[SIGNAL LOST]</color> SHADE JAMMED DRONE ({duration:0}s)!</b>"), 2.5f);
        }

        private void ShowStatusBanner(string richMessage, float duration)
        {
            if (statusToastBanner == null || statusToastText == null) return;
            statusToastText.text = richMessage;
            statusToastTimer = duration;
            statusToastBanner.SetActive(true);
        }

        private void HandleFlightStateChanged(bool active)
        {
            if (!active)
            {
                Close();
            }
        }

        private void HandleBatteryChanged(float battery)
        {
            if (!isOpen || activeDrone == null) return;

            float pct = activeDrone.BatteryPercent;
            if (batteryBarFill != null)
            {
                batteryBarFill.fillAmount = pct;
                if (pct > 0.40f)
                {
                    batteryBarFill.color = new Color(0.0f, 0.95f, 0.85f, 1f); // Vibrant Cyan
                }
                else if (pct > 0.20f)
                {
                    batteryBarFill.color = new Color(1.0f, 0.72f, 0.12f, 1f); // Warning Amber
                }
                else
                {
                    // Flashing critical red
                    float flash = (Mathf.Sin(Time.time * 10f) + 1f) * 0.5f;
                    batteryBarFill.color = Color.Lerp(new Color(1f, 0.15f, 0.15f, 1f), new Color(1f, 0.65f, 0.65f, 1f), flash);
                }
            }

            if (batteryText != null)
            {
                string status = pct > 0.40f
                    ? TheLastSignal.Core.GameLocalization.Text("<color=#00FFCC>ỔN ĐỊNH</color>", "<color=#00FFCC>NOMINAL</color>")
                    : (pct > 0.20f
                        ? TheLastSignal.Core.GameLocalization.Text("<color=#FFAA00>PIN YẾU</color>", "<color=#FFAA00>LOW BATTERY</color>")
                        : TheLastSignal.Core.GameLocalization.Text("<color=#FF2222>PIN NGUY KỊCH</color>", "<color=#FF2222>CRITICAL BATTERY</color>"));
                string dockStatus = TheLastSignal.Core.GameLocalization.Text(" [ĐANG BAY]", " [DEPLOYED]");
                if (activeDrone.IsAtDockStation)
                {
                    if (battery < activeDrone.MaxBattery - 0.5f && activeDrone.BatteryRechargeRate > 0.01f)
                    {
                        float remainingSec = Mathf.Max(0f, (activeDrone.MaxBattery - battery) / activeDrone.BatteryRechargeRate);
                        int mins = Mathf.FloorToInt(remainingSec / 60f);
                        int secs = Mathf.FloorToInt(remainingSec % 60f);
                        string timeStr = mins > 0 ? $"{mins}m{secs:00}s" : $"{secs}s";
                        dockStatus = TheLastSignal.Core.GameLocalization.Text($" [ĐANG SẠC: {timeStr}]", $" [RECHARGING: {timeStr}]");
                    }
                    else
                    {
                        dockStatus = TheLastSignal.Core.GameLocalization.Text(" [TẠI TRẠM - ĐẦY]", " [DOCKED - FULL]");
                    }
                }
                int pctRounded = Mathf.RoundToInt(pct * 100f);
                batteryText.text = TheLastSignal.Core.GameLocalization.Text(
                    $"PIN: {battery:0}/{activeDrone.MaxBattery:0} ({pctRounded}%) [{status}]{dockStatus}",
                    $"BAT: {battery:0}/{activeDrone.MaxBattery:0} ({pctRounded}%) [{status}]{dockStatus}");
            }

            if (lowBatteryWarningBanner != null)
            {
                lowBatteryWarningBanner.SetActive(pct <= 0.25f);
            }
        }

        private void HandleRadarSweep(IReadOnlyList<RadarPingData> targets)
        {
            if (!isOpen || activeDrone == null || radarBlipContainer == null) return;

            ClearBlips();
            bool threatFound = false;
            string threatInfo = "";
            float maxRadarRadius = activeDrone.RadarRadius > 0.1f ? activeDrone.RadarRadius : 12f;
            float uiScopeRadius = 78f; // Half radius of radar scope inner circle

            int count = targets != null ? targets.Count : 0;
            if (radarTargetCountText != null)
            {
                radarTargetCountText.text = TheLastSignal.Core.GameLocalization.Text($"MỤC TIÊU: [{count}] TRONG TẦM", $"TARGETS: [{count}] IN RANGE");
            }

            for (int i = 0; i < count; i++)
            {
                RadarPingData data = targets[i];
                if (data.IsHostile)
                {
                    threatFound = true;
                    threatInfo = $"{data.EntityName} ({data.Distance:0.0}m)";
                }

                // Create visual blip on radar scope
                GameObject blip = new GameObject($"Blip_{i}", typeof(RectTransform), typeof(Image));
                blip.transform.SetParent(radarBlipContainer.transform, false);

                RectTransform rt = blip.GetComponent<RectTransform>();
                rt.sizeDelta = data.IsHostile ? new Vector2(10f, 10f) : new Vector2(7f, 7f);

                // Map relative offset [-radarRadius, +radarRadius] to radar scope circle
                Vector2 normOffset = data.RelativeOffset / maxRadarRadius;
                if (normOffset.magnitude > 1f) normOffset = normOffset.normalized;
                rt.anchoredPosition = normOffset * uiScopeRadius;

                Image img = blip.GetComponent<Image>();
                img.color = data.IsHostile ? new Color(1f, 0.15f, 0.15f, 1f) : new Color(0.15f, 1f, 0.40f, 1f);

                activeBlipObjects.Add(blip);
            }

            if (threatAlertBanner != null)
            {
                threatAlertBanner.SetActive(threatFound);
                if (threatFound && threatAlertText != null)
                {
                    threatAlertText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"<b><color=#FF2222>[!] CẢNH BÁO: PHÁT HIỆN THỰC THỂ THÙ ĐỊCH TRONG TẦM // {threatInfo}</color></b>",
                        $"<b><color=#FF2222>[!] WARNING: HOSTILE ANOMALY IN RANGE // {threatInfo}</color></b>");
                }
            }
        }

        private void ClearBlips()
        {
            for (int i = 0; i < activeBlipObjects.Count; i++)
            {
                if (activeBlipObjects[i] != null) Destroy(activeBlipObjects[i]);
            }
            activeBlipObjects.Clear();
        }

        private static void SetTmpIfChanged(TextMeshProUGUI tmp, ref string cached, string next)
        {
            if (tmp == null) return;
            if (!string.Equals(cached, next, System.StringComparison.Ordinal))
            {
                cached = next;
                tmp.text = next;
            }
        }

        private void Update()
        {
            if (!isOpen || activeDrone == null) return;

            // 1. Rotate radar sweep arm smoothly
            sweepAngle = (sweepAngle + (180f * Time.deltaTime)) % 360f;
            if (radarSweepArm != null)
            {
                radarSweepArm.localRotation = Quaternion.Euler(0f, 0f, -sweepAngle);
            }

            if (statusToastBanner != null && statusToastTimer > 0f)
            {
                statusToastTimer -= Time.deltaTime;
                if (statusToastTimer <= 0f)
                {
                    statusToastBanner.SetActive(false);
                }
            }

            if (Time.unscaledTime < nextTelemetryTextTime)
            {
                return;
            }
            nextTelemetryTextTime = Time.unscaledTime + 0.1f;

            // 2. Update telemetry readouts (throttled to 10 Hz + dirty-checked)
            Vector3 pos = activeDrone.transform.position;
            if (coordsText != null)
            {
                string nextCoords;
                if (activeDrone.IsReturningToDock)
                {
                    float rangeToDock = Vector2.Distance(pos, activeDrone.DockPosition);
                    nextCoords = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<color=#00FFCC>AUTOPILOT RTH</color> | DOCK RANGE: {rangeToDock:0.0}m"
                        : $"<color=#00FFCC>TỰ HÀNH VỀ TRẠM</color> | CỰ LY: {rangeToDock:0.0}m";
                }
                else
                {
                    nextCoords = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"GRID: [X: {pos.x:+00.0;-00.0} | Y: {pos.y:+00.0;-00.0}]"
                        : $"TỌA ĐỘ: [X: {pos.x:+00.0;-00.0} | Y: {pos.y:+00.0;-00.0}]";
                }
                SetTmpIfChanged(coordsText, ref cachedCoordsText, nextCoords);
            }

            if (titleText != null)
            {
                string nextTitle = activeDrone.IsReturningToDock
                    ? (TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#FFAA00>AUTOPILOT RETURNING</color> // <color=#FFFFFF>HOMING TO AIRLOCK DOCK</color></b>"
                        : "<b><color=#FFAA00>ĐANG TỰ QUAY VỀ</color> // <color=#FFFFFF>ĐANG VỀ KHOANG KHÍ ÁP</color></b>")
                    : (TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#00FFCC>RECON DRONE FEED</color> // <color=#FFFFFF>AIRLOCK TERMINAL</color></b>"
                        : "<b><color=#00FFCC>CAMERA DRONE TRINH SÁT</color> // <color=#FFFFFF>TRẠM KHOANG KHÍ ÁP</color></b>");
                SetTmpIfChanged(titleText, ref cachedTitleText, nextTitle);
            }

            if (controlsPromptText != null)
            {
                string nextControls = activeDrone.IsReturningToDock
                    ? (TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b><color=#00FFCC>RETURNING TO DOCK...</color></b>"
                        : "<b><color=#00FFCC>ĐANG TỰ QUAY VỀ TRẠM...</color></b>")
                    : (TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<b>[WASD]</b> Move  |  <b>[Mouse]</b> Aim  |  <b>[G]</b> Ping  |  <b><color=#FFAA00>[ESC/Space]</color></b> Recall"
                        : "<b>[WASD]</b> Bay  |  <b>[Chuột]</b> Xoay đèn  |  <b>[G]</b> Đánh dấu  |  <b><color=#FFAA00>[ESC/Space]</color></b> Thu hồi");
                SetTmpIfChanged(controlsPromptText, ref cachedControlsText, nextControls);
            }

            if (flightSpeedText != null)
            {
                if (cachedDroneRb == null || cachedDroneRb.gameObject != activeDrone.gameObject)
                {
                    cachedDroneRb = activeDrone.GetComponent<Rigidbody2D>();
                }
                float spd = cachedDroneRb != null ? cachedDroneRb.linearVelocity.magnitude : 0f;
                string nextSpeed = TheLastSignal.Core.GameLocalization.IsEnglish
                    ? $"SPEED: {spd:0.0} m/s"
                    : $"TỐC ĐỘ: {spd:0.0} m/s";
                SetTmpIfChanged(flightSpeedText, ref cachedSpeedText, nextSpeed);
            }

            if (signalText != null)
            {
                string nextSignal = activeDrone.IsJammed
                    ? TheLastSignal.Core.GameLocalization.Text("<color=#FF4444>TÍN HIỆU: BỊ PHÁ NHIỄU</color>", "<color=#FF4444>UPLINK: JAMMED</color>")
                    : TheLastSignal.Core.GameLocalization.Text("<color=#55CCAA>KẾT NỐI: ỔN ĐỊNH</color>", "<color=#55CCAA>UPLINK: ONLINE</color>");
                SetTmpIfChanged(signalText, ref cachedSignalText, nextSignal);
            }

            // 3. Monitor Operator physical body status
            if (operatorStatusText != null && activeDrone.CurrentOperator != null)
            {
                if (cachedPilotController != activeDrone.CurrentOperator)
                {
                    cachedPilotController = activeDrone.CurrentOperator;
                    cachedPilotHealth = cachedPilotController.GetComponent<TheLastSignal.Entities.Player.PlayerHealth>();
                }
                var pilotHealth = cachedPilotHealth;
                if (pilotHealth != null)
                {
                    string nextOp;
                    if (pilotHealth.HealthPercent <= 0.35f)
                    {
                        nextOp = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<b><color=#FF2222>YOUR BODY: CRITICAL [{pilotHealth.CurrentHealth:0}/{pilotHealth.MaxHealth:0} HP] @ AIRLOCK!</color></b>"
                            : $"<b><color=#FF2222>CƠ THỂ BẠN: NGUY KỊCH [{pilotHealth.CurrentHealth:0}/{pilotHealth.MaxHealth:0} HP] TẠI KHOANG KHÍ ÁP!</color></b>";
                    }
                    else
                    {
                        nextOp = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<color=#00FFCC>YOUR BODY @ AIRLOCK [UNPROTECTED • HP {pilotHealth.CurrentHealth:0}/{pilotHealth.MaxHealth:0}]</color>"
                            : $"<color=#00FFCC>CƠ THỂ BẠN TẠI KHOANG KHÍ ÁP [KHÔNG ĐƯỢC BẢO VỆ • HP {pilotHealth.CurrentHealth:0}/{pilotHealth.MaxHealth:0}]</color>";
                    }
                    SetTmpIfChanged(operatorStatusText, ref cachedOperatorText, nextOp);
                }
            }

            // 4. Update low battery flashing in real-time
            if (activeDrone.BatteryPercent <= 0.25f)
            {
                HandleBatteryChanged(activeDrone.CurrentBattery);
            }

            // 5. Update tactical module cards
            RefreshTacticalModulesUI();
        }

        private void RefreshTacticalModulesUI()
        {
            if (activeDrone == null) return;

            if (uvFlashStatusText != null)
            {
                string nextUv;
                if (activeDrone.IsFlashBurstActive)
                {
                    float rem = activeDrone.FlashBurstRemaining;
                    float dur = Mathf.Max(0.1f, activeDrone.FlashBurstDuration);
                    nextUv = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<color=#66F0FF>UV ACTIVE ({rem:0.1}s) — SHADE SUPPRESSED</color>"
                        : $"<color=#66F0FF>ĐANG CHIẾU UV ({rem:0.1}s) — CHẾ ÁP SHADE</color>";
                    if (uvFlashFillBar != null)
                    {
                        uvFlashFillBar.fillAmount = Mathf.Clamp01(rem / dur);
                        uvFlashFillBar.color = new Color(0.35f, 0.94f, 1.0f, 1f);
                    }
                }
                else if (activeDrone.FlashCooldownRemaining > 0.05f)
                {
                    float cd = activeDrone.FlashCooldownRemaining;
                    float maxCd = Mathf.Max(0.1f, activeDrone.FlashBurstCooldown);
                    nextUv = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<color=#FFAA33>RECHARGING CAPACITOR ({cd:0.1}s)</color>"
                        : $"<color=#FFAA33>ĐANG HỒI TỤ ĐIỆN ({cd:0.1}s)</color>";
                    if (uvFlashFillBar != null)
                    {
                        uvFlashFillBar.fillAmount = 1f - Mathf.Clamp01(cd / maxCd);
                        uvFlashFillBar.color = new Color(1.0f, 0.68f, 0.16f, 0.9f);
                    }
                }
                else if (activeDrone.CurrentBattery < activeDrone.FlashBurstCost)
                {
                    nextUv = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<color=#FF5555>LOW BATTERY ({activeDrone.FlashBurstCost:0} BAT REQ)</color>"
                        : $"<color=#FF5555>THIẾU PIN (CẦN {activeDrone.FlashBurstCost:0} PIN)</color>";
                    if (uvFlashFillBar != null)
                    {
                        uvFlashFillBar.fillAmount = 1f;
                        uvFlashFillBar.color = new Color(0.85f, 0.2f, 0.2f, 0.7f);
                    }
                }
                else
                {
                    nextUv = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? $"<color=#00FFCC>READY TO FIRE (-{activeDrone.FlashBurstCost:0} BAT)</color>"
                        : $"<color=#00FFCC>SẴN SÀNG CHIẾU UV (-{activeDrone.FlashBurstCost:0} PIN)</color>";
                    if (uvFlashFillBar != null)
                    {
                        uvFlashFillBar.fillAmount = 1f;
                        uvFlashFillBar.color = new Color(0.0f, 0.95f, 0.85f, 1f);
                    }
                }
                SetTmpIfChanged(uvFlashStatusText, ref cachedUvStatusText, nextUv);
            }

            if (doorOverrideStatusText != null)
            {
                string nextDoor;
                if (activeDrone.TryGetNearestDoorTarget(out DoorController door, out bool isTempOverrideDoor) && door != null)
                {
                    if (door.IsNodeBControlledDoor && door.IsOpen && !door.HasTemporaryOpenActive)
                    {
                        nextDoor = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<color=#66EEAA>{door.DisplayName.ToUpperInvariant()} ALREADY OPEN</color>"
                            : $"<color=#66EEAA>{door.DisplayName.ToUpperInvariant()} ĐANG MỞ SẴN</color>";
                        if (doorOverrideAccentBar != null) doorOverrideAccentBar.color = new Color(0.28f, 0.78f, 0.55f, 0.75f);
                    }
                    else if (activeDrone.CurrentBattery < activeDrone.DoorOverrideCost)
                    {
                        nextDoor = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<color=#FF5555>LOW BATTERY ({activeDrone.DoorOverrideCost:0} BAT REQ)</color>"
                            : $"<color=#FF5555>THIẾU PIN (CẦN {activeDrone.DoorOverrideCost:0} PIN)</color>";
                        if (doorOverrideAccentBar != null) doorOverrideAccentBar.color = new Color(0.85f, 0.25f, 0.25f, 0.8f);
                    }
                    else if (isTempOverrideDoor)
                    {
                        nextDoor = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<color=#FFCC44>TEMP OPEN {door.DisplayName.ToUpperInvariant()} (1.5s) (-{activeDrone.DoorOverrideCost:0} BAT)</color>"
                            : $"<color=#FFCC44>MỞ TẠM {door.DisplayName.ToUpperInvariant()} (1.5s) (-{activeDrone.DoorOverrideCost:0} PIN)</color>";
                        if (doorOverrideAccentBar != null) doorOverrideAccentBar.color = new Color(1.0f, 0.78f, 0.22f, 1f);
                    }
                    else
                    {
                        string actionLabel = door.IsOpen
                            ? (TheLastSignal.Core.GameLocalization.IsEnglish ? "CLOSE" : "ĐÓNG")
                            : (TheLastSignal.Core.GameLocalization.IsEnglish ? "OPEN" : "MỞ");
                        nextDoor = TheLastSignal.Core.GameLocalization.IsEnglish
                            ? $"<color=#00FFCC>{actionLabel} {door.DisplayName.ToUpperInvariant()} (-{activeDrone.DoorOverrideCost:0} BAT)</color>"
                            : $"<color=#00FFCC>{actionLabel} {door.DisplayName.ToUpperInvariant()} (-{activeDrone.DoorOverrideCost:0} PIN)</color>";
                        if (doorOverrideAccentBar != null) doorOverrideAccentBar.color = new Color(0.0f, 0.95f, 0.85f, 1f);
                    }
                }
                else
                {
                    nextDoor = TheLastSignal.Core.GameLocalization.IsEnglish
                        ? "<color=#7E9BA8>FLY NEAR DOOR TO OVERRIDE</color>"
                        : "<color=#7E9BA8>BAY GẦN CỬA ĐỂ ĐÓNG/MỞ TỪ XA</color>";
                    if (doorOverrideAccentBar != null) doorOverrideAccentBar.color = new Color(0.28f, 0.40f, 0.48f, 0.65f);
                }
                SetTmpIfChanged(doorOverrideStatusText, ref cachedDoorStatusText, nextDoor);
            }
        }

        // =====================================================================
        // FULLSCREEN PROCEDURAL UI LAYOUT
        // =====================================================================

        private void EnsureCanvasAndHierarchy()
        {
            // 1. Always detach to root so DroneHUDOverlay is never a child of any UI panel or world object
            if (transform.parent != null)
            {
                transform.SetParent(null, false);
            }

            // 2. Ensure Canvas is present and set to ScreenSpaceOverlay
            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = gameObject.AddComponent<Canvas>();
            }
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 95;

            // 3. Ensure CanvasScaler scales with screen size (1920x1080 reference)
            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = gameObject.AddComponent<CanvasScaler>();
            }
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (GetComponent<GraphicRaycaster>() == null)
            {
                gameObject.AddComponent<GraphicRaycaster>();
            }

            // NOTE: Do NOT modify root RectTransform anchors, offsets, or scale!
            // Unity Canvas and CanvasScaler fully control the root Canvas RectTransform.

            // 4. If hierarchy is already built for the active language, enforce overlayRoot stretches full-screen
            if (overlayRoot != null &&
                overlayRoot.transform.childCount > 0 &&
                builtLanguage.HasValue &&
                builtLanguage.Value == TheLastSignal.Core.GameLocalization.CurrentLanguage)
            {
                RectTransform rootRt = overlayRoot.GetComponent<RectTransform>();
                if (rootRt != null)
                {
                    rootRt.anchorMin = Vector2.zero;
                    rootRt.anchorMax = Vector2.one;
                    rootRt.offsetMin = Vector2.zero;
                    rootRt.offsetMax = Vector2.zero;
                    rootRt.pivot = new Vector2(0.5f, 0.5f);
                    rootRt.localScale = Vector3.one;
                    rootRt.localRotation = Quaternion.identity;
                }
                VietnameseUiFontUtility.EnsureValidFonts(gameObject);
                Canvas.ForceUpdateCanvases();
                return;
            }

            if (overlayRoot != null)
            {
                overlayRoot.SetActive(false);
                overlayRoot = null;
            }
            ClearBlips();
            titleText = null;
            signalText = null;
            coordsText = null;
            flightSpeedText = null;
            operatorStatusText = null;
            controlsPromptText = null;
            batteryBarFill = null;
            batteryText = null;
            lowBatteryWarningBanner = null;
            radarScopeRect = null;
            radarSweepArm = null;
            radarTargetCountText = null;
            radarBlipContainer = null;
            threatAlertBanner = null;
            threatAlertText = null;
            uvFlashStatusText = null;
            uvFlashFillBar = null;
            doorOverrideStatusText = null;
            doorOverrideAccentBar = null;
            statusToastBanner = null;
            statusToastText = null;

            // 5. Clear any old or pre-baked children before building in current language
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                DestroyImmediate(transform.GetChild(i).gameObject);
            }

            BuildProceduralDroneHUD();
            builtLanguage = TheLastSignal.Core.GameLocalization.CurrentLanguage;
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            Canvas.ForceUpdateCanvases();
        }

        private void BuildProceduralDroneHUD()
        {
            // Root container stretched full-screen
            overlayRoot = new GameObject("OverlayRoot", typeof(RectTransform));
            overlayRoot.transform.SetParent(transform, false);
            RectTransform rootRt = overlayRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            rootRt.localScale = Vector3.one;
            rootRt.localRotation = Quaternion.identity;

            // 1. Subtle CRT Tint & Surveillance Corner Brackets
            GameObject tintGo = new GameObject("CRT_Tint", typeof(RectTransform), typeof(Image));
            tintGo.transform.SetParent(overlayRoot.transform, false);
            RectTransform tintRt = tintGo.GetComponent<RectTransform>();
            tintRt.anchorMin = Vector2.zero;
            tintRt.anchorMax = Vector2.one;
            tintRt.offsetMin = Vector2.zero;
            tintRt.offsetMax = Vector2.zero;
            Image tintImg = tintGo.GetComponent<Image>();
            tintImg.color = new Color(0.02f, 0.05f, 0.07f, 0.18f); // Very light sci-fi glass tint
            tintImg.raycastTarget = false;

            CreateCornerBrackets(overlayRoot.transform);

            // 2. Full-Width Top Telemetry Header Bar
            GameObject topBar = new GameObject("TopBar", typeof(RectTransform), typeof(Image));
            topBar.transform.SetParent(overlayRoot.transform, false);
            RectTransform topBarRt = topBar.GetComponent<RectTransform>();
            topBarRt.anchorMin = new Vector2(0f, 1f);
            topBarRt.anchorMax = new Vector2(1f, 1f);
            topBarRt.pivot = new Vector2(0.5f, 1f);
            topBarRt.anchoredPosition = Vector2.zero;
            topBarRt.sizeDelta = new Vector2(0f, 68f);
            Image topBarBg = topBar.GetComponent<Image>();
            Color droneBarBg = SciFiUiTheme.PanelBgDark;
            droneBarBg.a = 0.88f;
            topBarBg.color = droneBarBg;

            // Bottom accent border line for TopBar
            GameObject topBorder = new GameObject("BorderLine", typeof(RectTransform), typeof(Image));
            topBorder.transform.SetParent(topBar.transform, false);
            RectTransform tbRt = topBorder.GetComponent<RectTransform>();
            tbRt.anchorMin = new Vector2(0f, 0f);
            tbRt.anchorMax = new Vector2(1f, 0f);
            tbRt.sizeDelta = new Vector2(0f, 1.5f);
            tbRt.anchoredPosition = Vector2.zero;
            Image tbImg = topBorder.GetComponent<Image>();
            tbImg.color = SciFiUiTheme.AccentCyan;

            // Left: Header Title & Uplink Telemetry
            GameObject titleGo = new GameObject("TitleText", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(topBar.transform, false);
            titleText = titleGo.GetComponent<TextMeshProUGUI>();
            titleText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#00FFCC>CAMERA DRONE TRINH SÁT</color> // <color=#FFFFFF>TRẠM CRT AIRLOCK</color></b>",
                "<b><color=#00FFCC>RECON DRONE FEED</color> // <color=#FFFFFF>AIRLOCK CRT TERMINAL</color></b>");
            titleText.fontSize = 17;
            titleText.alignment = TextAlignmentOptions.Left;
            titleText.textWrappingMode = TextWrappingModes.NoWrap;
            titleText.enableAutoSizing = true;
            titleText.fontSizeMin = 12f;
            titleText.fontSizeMax = 17f;
            titleText.overflowMode = TextOverflowModes.Ellipsis;
            RectTransform titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.5f);
            titleRt.anchorMax = new Vector2(0f, 0.5f);
            titleRt.pivot = new Vector2(0f, 0.5f);
            titleRt.anchoredPosition = new Vector2(30f, 10f);
            titleRt.sizeDelta = new Vector2(560f, 26f);

            GameObject sigGo = new GameObject("SignalText", typeof(RectTransform), typeof(TextMeshProUGUI));
            sigGo.transform.SetParent(topBar.transform, false);
            signalText = sigGo.GetComponent<TextMeshProUGUI>();
            signalText.text = TheLastSignal.Core.GameLocalization.Text(
                "<color=#55CCAA>KẾT NỐI: ỔN ĐỊNH</color>",
                "<color=#55CCAA>UPLINK: ONLINE</color>");
            signalText.fontSize = 12;
            signalText.color = new Color(0.65f, 0.80f, 0.85f, 1f);
            signalText.textWrappingMode = TextWrappingModes.NoWrap;
            signalText.overflowMode = TextOverflowModes.Ellipsis;
            RectTransform sigRt = sigGo.GetComponent<RectTransform>();
            sigRt.anchorMin = new Vector2(0f, 0.5f);
            sigRt.anchorMax = new Vector2(0f, 0.5f);
            sigRt.pivot = new Vector2(0f, 0.5f);
            sigRt.anchoredPosition = new Vector2(30f, -14f);
            sigRt.sizeDelta = new Vector2(460f, 22f);

            // Center: Grid Coordinates & Velocity
            GameObject coordsGo = new GameObject("CoordsText", typeof(RectTransform), typeof(TextMeshProUGUI));
            coordsGo.transform.SetParent(topBar.transform, false);
            coordsText = coordsGo.GetComponent<TextMeshProUGUI>();
            coordsText.text = TheLastSignal.Core.GameLocalization.Text("TỌA ĐỘ: [X: +00.0 | Y: +00.0]", "GRID: [X: +00.0 | Y: +00.0]");
            coordsText.fontSize = 13;
            coordsText.fontStyle = FontStyles.Bold;
            coordsText.alignment = TextAlignmentOptions.Center;
            coordsText.color = new Color(0.7f, 0.9f, 1f, 1f);
            coordsText.textWrappingMode = TextWrappingModes.NoWrap;
            RectTransform coordsRt = coordsGo.GetComponent<RectTransform>();
            coordsRt.anchorMin = new Vector2(0.5f, 0.5f);
            coordsRt.anchorMax = new Vector2(0.5f, 0.5f);
            coordsRt.anchoredPosition = new Vector2(0f, 10f);
            coordsRt.sizeDelta = new Vector2(300f, 24f);

            GameObject speedGo = new GameObject("SpeedText", typeof(RectTransform), typeof(TextMeshProUGUI));
            speedGo.transform.SetParent(topBar.transform, false);
            flightSpeedText = speedGo.GetComponent<TextMeshProUGUI>();
            flightSpeedText.text = TheLastSignal.Core.GameLocalization.Text("TỐC ĐỘ: 0.0 m/s", "SPEED: 0.0 m/s");
            flightSpeedText.fontSize = 12;
            flightSpeedText.alignment = TextAlignmentOptions.Center;
            flightSpeedText.color = new Color(0.55f, 0.75f, 0.85f, 1f);
            flightSpeedText.textWrappingMode = TextWrappingModes.NoWrap;
            RectTransform spdRt = speedGo.GetComponent<RectTransform>();
            spdRt.anchorMin = new Vector2(0.5f, 0.5f);
            spdRt.anchorMax = new Vector2(0.5f, 0.5f);
            spdRt.anchoredPosition = new Vector2(0f, -14f);
            spdRt.sizeDelta = new Vector2(300f, 22f);

            // Right: Tactical Battery Gauge
            GameObject battCont = new GameObject("BatteryContainer", typeof(RectTransform));
            battCont.transform.SetParent(topBar.transform, false);
            RectTransform battContRt = battCont.GetComponent<RectTransform>();
            battContRt.anchorMin = new Vector2(1f, 0.5f);
            battContRt.anchorMax = new Vector2(1f, 0.5f);
            battContRt.pivot = new Vector2(1f, 0.5f);
            battContRt.anchoredPosition = new Vector2(-30f, 0f);
            battContRt.sizeDelta = new Vector2(380f, 48f);

            GameObject battLabel = new GameObject("BatteryLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            battLabel.transform.SetParent(battCont.transform, false);
            batteryText = battLabel.GetComponent<TextMeshProUGUI>();
            batteryText.text = TheLastSignal.Core.GameLocalization.Text("PIN: 100.0% [ỔN ĐỊNH]", "BATTERY: 100.0% [NOMINAL]");
            batteryText.fontSize = 13;
            batteryText.fontStyle = FontStyles.Bold;
            batteryText.alignment = TextAlignmentOptions.Right;
            batteryText.textWrappingMode = TextWrappingModes.NoWrap;
            batteryText.enableAutoSizing = true;
            batteryText.fontSizeMin = 11f;
            batteryText.fontSizeMax = 13f;
            batteryText.color = Color.white;
            RectTransform bltRt = battLabel.GetComponent<RectTransform>();
            bltRt.anchorMin = new Vector2(0f, 0.5f);
            bltRt.anchorMax = new Vector2(1f, 1f);
            bltRt.offsetMin = Vector2.zero;
            bltRt.offsetMax = Vector2.zero;

            Sprite whiteSprite = GetSolidWhiteSprite();
            GameObject battTrack = new GameObject("BatteryTrack", typeof(RectTransform), typeof(Image));
            battTrack.transform.SetParent(battCont.transform, false);
            RectTransform btRt = battTrack.GetComponent<RectTransform>();
            btRt.anchorMin = new Vector2(0f, 0f);
            btRt.anchorMax = new Vector2(1f, 0.42f);
            btRt.offsetMin = Vector2.zero;
            btRt.offsetMax = Vector2.zero;
            Image btImg = battTrack.GetComponent<Image>();
            btImg.sprite = whiteSprite;
            btImg.color = new Color(0.10f, 0.15f, 0.22f, 1f);

            GameObject battFill = new GameObject("BatteryFill", typeof(RectTransform), typeof(Image));
            battFill.transform.SetParent(battTrack.transform, false);
            RectTransform bfRt = battFill.GetComponent<RectTransform>();
            bfRt.anchorMin = Vector2.zero;
            bfRt.anchorMax = Vector2.one;
            bfRt.offsetMin = new Vector2(2f, 2f);
            bfRt.offsetMax = new Vector2(-2f, -2f);
            batteryBarFill = battFill.GetComponent<Image>();
            batteryBarFill.sprite = whiteSprite;
            batteryBarFill.type = Image.Type.Filled;
            batteryBarFill.fillMethod = Image.FillMethod.Horizontal;
            batteryBarFill.fillAmount = 1f;
            batteryBarFill.color = new Color(0.0f, 0.95f, 0.85f, 1f);

            // 3. Threat Alert Banner (Centered below TopBar)
            threatAlertBanner = new GameObject("ThreatAlertBanner", typeof(RectTransform), typeof(Image));
            threatAlertBanner.transform.SetParent(overlayRoot.transform, false);
            RectTransform thRt = threatAlertBanner.GetComponent<RectTransform>();
            thRt.anchorMin = new Vector2(0.5f, 1f);
            thRt.anchorMax = new Vector2(0.5f, 1f);
            thRt.pivot = new Vector2(0.5f, 1f);
            thRt.anchoredPosition = new Vector2(0f, -78f);
            thRt.sizeDelta = new Vector2(620f, 36f);
            Image thBg = threatAlertBanner.GetComponent<Image>();
            thBg.color = new Color(0.65f, 0.08f, 0.08f, 0.92f);

            GameObject thTextGo = new GameObject("ThreatText", typeof(RectTransform), typeof(TextMeshProUGUI));
            thTextGo.transform.SetParent(threatAlertBanner.transform, false);
            threatAlertText = thTextGo.GetComponent<TextMeshProUGUI>();
            threatAlertText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b><color=#FFFFFF>[!] CẢNH BÁO: PHÁT HIỆN THỰC THỂ THÙ ĐỊCH (THE SHADE) TRONG TẦM RADAR</color></b>",
                "<b><color=#FFFFFF>[!] WARNING: HOSTILE ANOMALY (THE SHADE) DETECTED IN SENSOR RANGE</color></b>");
            threatAlertText.fontSize = 13;
            threatAlertText.fontStyle = FontStyles.Bold;
            threatAlertText.alignment = TextAlignmentOptions.Center;
            RectTransform thtRt = thTextGo.GetComponent<RectTransform>();
            thtRt.anchorMin = Vector2.zero;
            thtRt.anchorMax = Vector2.one;
            thtRt.offsetMin = Vector2.zero;
            thtRt.offsetMax = Vector2.zero;
            threatAlertBanner.SetActive(false);

            // Low Battery Banner
            lowBatteryWarningBanner = new GameObject("LowBatteryBanner", typeof(RectTransform), typeof(Image));
            lowBatteryWarningBanner.transform.SetParent(overlayRoot.transform, false);
            RectTransform lbRt = lowBatteryWarningBanner.GetComponent<RectTransform>();
            lbRt.anchorMin = new Vector2(0.5f, 1f);
            lbRt.anchorMax = new Vector2(0.5f, 1f);
            lbRt.pivot = new Vector2(0.5f, 1f);
            lbRt.anchoredPosition = new Vector2(0f, -120f);
            lbRt.sizeDelta = new Vector2(540f, 32f);
            Image lbBg = lowBatteryWarningBanner.GetComponent<Image>();
            lbBg.color = new Color(0.70f, 0.40f, 0.05f, 0.92f);

            GameObject lbtGo = new GameObject("LowBatteryText", typeof(RectTransform), typeof(TextMeshProUGUI));
            lbtGo.transform.SetParent(lowBatteryWarningBanner.transform, false);
            TextMeshProUGUI lbtText = lbtGo.GetComponent<TextMeshProUGUI>();
            lbtText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b>PIN YẾU NGHIÊM TRỌNG // CẦN QUAY VỀ TRẠM AIRLOCK</b>",
                "<b>CRITICAL LOW BATTERY // RECALL TO AIRLOCK STATION REQUIRED</b>");
            lbtText.fontSize = 12;
            lbtText.alignment = TextAlignmentOptions.Center;
            lbtText.color = Color.white;
            RectTransform lbtrRt = lbtGo.GetComponent<RectTransform>();
            lbtrRt.anchorMin = Vector2.zero;
            lbtrRt.anchorMax = Vector2.one;
            lbtrRt.offsetMin = Vector2.zero;
            lbtrRt.offsetMax = Vector2.zero;
            lowBatteryWarningBanner.SetActive(false);

            // Module Action Status Toast Banner (Centered below LowBatteryBanner)
            statusToastBanner = new GameObject("ModuleStatusBanner", typeof(RectTransform), typeof(Image));
            statusToastBanner.transform.SetParent(overlayRoot.transform, false);
            RectTransform stRt = statusToastBanner.GetComponent<RectTransform>();
            stRt.anchorMin = new Vector2(0.5f, 1f);
            stRt.anchorMax = new Vector2(0.5f, 1f);
            stRt.pivot = new Vector2(0.5f, 1f);
            stRt.anchoredPosition = new Vector2(0f, -158f);
            stRt.sizeDelta = new Vector2(640f, 32f);
            Image stBg = statusToastBanner.GetComponent<Image>();
            stBg.color = new Color(0.04f, 0.14f, 0.20f, 0.92f);
            stBg.raycastTarget = false;

            GameObject stTextGo = new GameObject("ModuleStatusText", typeof(RectTransform), typeof(TextMeshProUGUI));
            stTextGo.transform.SetParent(statusToastBanner.transform, false);
            statusToastText = stTextGo.GetComponent<TextMeshProUGUI>();
            statusToastText.fontSize = 12.5f;
            statusToastText.alignment = TextAlignmentOptions.Center;
            statusToastText.color = Color.white;
            statusToastText.textWrappingMode = TextWrappingModes.NoWrap;
            statusToastText.raycastTarget = false;
            RectTransform sttRt = stTextGo.GetComponent<RectTransform>();
            sttRt.anchorMin = Vector2.zero;
            sttRt.anchorMax = Vector2.one;
            sttRt.offsetMin = new Vector2(10f, 0f);
            sttRt.offsetMax = new Vector2(-10f, 0f);
            statusToastBanner.SetActive(false);

            // 3B. Bottom-Center Tactical Modules Row (UV Flash + Remote Door Override)
            BuildTacticalModuleCards(overlayRoot.transform, whiteSprite);

            // 4. Tactical Motion Radar Scope (Cleanly docked in Bottom-Right Corner)
            GameObject radarScopeGo = new GameObject("RadarScopeWidget", typeof(RectTransform), typeof(Image));
            radarScopeGo.transform.SetParent(overlayRoot.transform, false);
            radarScopeRect = radarScopeGo.GetComponent<RectTransform>();
            radarScopeRect.anchorMin = new Vector2(1f, 0f);
            radarScopeRect.anchorMax = new Vector2(1f, 0f);
            radarScopeRect.pivot = new Vector2(1f, 0f);
            radarScopeRect.anchoredPosition = new Vector2(-30f, 75f);
            radarScopeRect.sizeDelta = new Vector2(210f, 210f);
            Image radarBg = radarScopeGo.GetComponent<Image>();
            radarBg.color = new Color(0.04f, 0.08f, 0.12f, 0.92f);

            // Radar Header Label
            GameObject radarTitleGo = new GameObject("RadarTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            radarTitleGo.transform.SetParent(radarScopeGo.transform, false);
            TextMeshProUGUI rTitle = radarTitleGo.GetComponent<TextMeshProUGUI>();
            rTitle.text = TheLastSignal.Core.GameLocalization.Text("RADAR CHUYỂN ĐỘNG // 12m", "MOTION RADAR // 12m");
            rTitle.fontSize = 12f;
            rTitle.fontStyle = FontStyles.Bold;
            rTitle.alignment = TextAlignmentOptions.Center;
            rTitle.color = new Color(0.0f, 1f, 0.85f, 1f);
            RectTransform rtlRt = radarTitleGo.GetComponent<RectTransform>();
            rtlRt.anchorMin = new Vector2(0f, 1f);
            rtlRt.anchorMax = new Vector2(1f, 1f);
            rtlRt.pivot = new Vector2(0.5f, 1f);
            rtlRt.anchoredPosition = new Vector2(0f, -8f);
            rtlRt.sizeDelta = new Vector2(210f, 20f);

            // Concentric Range Rings (4m, 8m, 12m)
            CreateRadarRings(radarScopeGo.transform);

            // Rotating Sweep Arm
            GameObject sweepGo = new GameObject("RadarSweepArm", typeof(RectTransform), typeof(Image));
            sweepGo.transform.SetParent(radarScopeGo.transform, false);
            radarSweepArm = sweepGo.GetComponent<RectTransform>();
            radarSweepArm.anchorMin = new Vector2(0.5f, 0.48f);
            radarSweepArm.anchorMax = new Vector2(0.5f, 0.48f);
            radarSweepArm.pivot = new Vector2(0.5f, 0f);
            radarSweepArm.anchoredPosition = Vector2.zero;
            radarSweepArm.sizeDelta = new Vector2(2f, 80f);
            Image sweepImg = sweepGo.GetComponent<Image>();
            sweepImg.color = new Color(0.0f, 1f, 0.85f, 0.65f);

            // Center Drone Marker (Cyan Dot)
            GameObject centerDot = new GameObject("CenterDroneDot", typeof(RectTransform), typeof(Image));
            centerDot.transform.SetParent(radarScopeGo.transform, false);
            RectTransform cdRt = centerDot.GetComponent<RectTransform>();
            cdRt.anchorMin = new Vector2(0.5f, 0.48f);
            cdRt.anchorMax = new Vector2(0.5f, 0.48f);
            cdRt.anchoredPosition = Vector2.zero;
            cdRt.sizeDelta = new Vector2(6f, 6f);
            Image cdImg = centerDot.GetComponent<Image>();
            cdImg.color = new Color(0.0f, 1f, 1f, 1f);

            // Radar Blip Container
            radarBlipContainer = new GameObject("RadarBlips", typeof(RectTransform));
            radarBlipContainer.transform.SetParent(radarScopeGo.transform, false);
            RectTransform blipsRt = radarBlipContainer.GetComponent<RectTransform>();
            blipsRt.anchorMin = new Vector2(0.5f, 0.48f);
            blipsRt.anchorMax = new Vector2(0.5f, 0.48f);
            blipsRt.anchoredPosition = Vector2.zero;
            blipsRt.sizeDelta = new Vector2(170f, 170f);

            // Radar Footer Target Counter
            GameObject radarFooterGo = new GameObject("RadarFooter", typeof(RectTransform), typeof(TextMeshProUGUI));
            radarFooterGo.transform.SetParent(radarScopeGo.transform, false);
            radarTargetCountText = radarFooterGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset radarMono = VietnameseUiFontUtility.GetMonoFont();
            if (radarMono != null) radarTargetCountText.font = radarMono;
            radarTargetCountText.text = TheLastSignal.Core.GameLocalization.Text("MỤC TIÊU: [0] TRONG TẦM", "TARGETS: [0] IN RANGE");
            radarTargetCountText.fontSize = 12.5f;
            radarTargetCountText.alignment = TextAlignmentOptions.Center;
            radarTargetCountText.color = new Color(0.6f, 0.8f, 0.9f, 0.9f);
            RectTransform rftRt = radarFooterGo.GetComponent<RectTransform>();
            rftRt.anchorMin = new Vector2(0f, 0f);
            rftRt.anchorMax = new Vector2(1f, 0f);
            rftRt.pivot = new Vector2(0.5f, 0f);
            rftRt.anchoredPosition = new Vector2(0f, 6f);
            rftRt.sizeDelta = new Vector2(210f, 18f);

            // 5. Full-Width Bottom Controls & Pilot Status Bar
            GameObject bottomBar = new GameObject("BottomBar", typeof(RectTransform), typeof(Image));
            bottomBar.transform.SetParent(overlayRoot.transform, false);
            RectTransform botBarRt = bottomBar.GetComponent<RectTransform>();
            botBarRt.anchorMin = new Vector2(0f, 0f);
            botBarRt.anchorMax = new Vector2(1f, 0f);
            botBarRt.pivot = new Vector2(0.5f, 0f);
            botBarRt.anchoredPosition = Vector2.zero;
            botBarRt.sizeDelta = new Vector2(0f, 54f);
            Image botBarBg = bottomBar.GetComponent<Image>();
            botBarBg.color = droneBarBg;

            // Top accent border line for BottomBar
            GameObject botBorder = new GameObject("BorderLine", typeof(RectTransform), typeof(Image));
            botBorder.transform.SetParent(bottomBar.transform, false);
            RectTransform bbRt = botBorder.GetComponent<RectTransform>();
            bbRt.anchorMin = new Vector2(0f, 1f);
            bbRt.anchorMax = new Vector2(1f, 1f);
            bbRt.sizeDelta = new Vector2(0f, 1.5f);
            bbRt.anchoredPosition = Vector2.zero;
            Image bbImg = botBorder.GetComponent<Image>();
            bbImg.color = SciFiUiTheme.AccentCyan;

            // Left: Operator Body Status
            GameObject opGo = new GameObject("OperatorStatusText", typeof(RectTransform), typeof(TextMeshProUGUI));
            opGo.transform.SetParent(bottomBar.transform, false);
            operatorStatusText = opGo.GetComponent<TextMeshProUGUI>();
            operatorStatusText.text = TheLastSignal.Core.GameLocalization.Text(
                "<color=#00FFCC>CƠ THỂ BẠN TẠI KHOANG KHÍ ÁP [KHÔNG ĐƯỢC BẢO VỆ]</color>",
                "<color=#00FFCC>YOUR BODY @ AIRLOCK [UNPROTECTED]</color>");
            operatorStatusText.fontSize = 13;
            operatorStatusText.fontStyle = FontStyles.Bold;
            operatorStatusText.alignment = TextAlignmentOptions.Left;
            operatorStatusText.textWrappingMode = TextWrappingModes.NoWrap;
            operatorStatusText.enableAutoSizing = true;
            operatorStatusText.fontSizeMin = 11f;
            operatorStatusText.fontSizeMax = 13f;
            RectTransform opRt = opGo.GetComponent<RectTransform>();
            opRt.anchorMin = new Vector2(0f, 0.5f);
            opRt.anchorMax = new Vector2(0f, 0.5f);
            opRt.pivot = new Vector2(0f, 0.5f);
            opRt.anchoredPosition = new Vector2(30f, 0f);
            opRt.sizeDelta = new Vector2(520f, 30f);

            // Right: Flight Controls Prompt
            GameObject ctrlGo = new GameObject("ControlsText", typeof(RectTransform), typeof(TextMeshProUGUI));
            ctrlGo.transform.SetParent(bottomBar.transform, false);
            controlsPromptText = ctrlGo.GetComponent<TextMeshProUGUI>();
            controlsPromptText.text = TheLastSignal.Core.GameLocalization.Text(
                "<b>[WASD]</b> Bay  |  <b>[Chuột]</b> Xoay đèn  |  <b>[G]</b> Đánh dấu  |  <b><color=#FFAA00>[ESC/Space]</color></b> Thu hồi",
                "<b>[WASD]</b> Move  |  <b>[Mouse]</b> Aim  |  <b>[G]</b> Ping  |  <b><color=#FFAA00>[ESC/Space]</color></b> Recall");
            controlsPromptText.fontSize = 12.5f;
            controlsPromptText.alignment = TextAlignmentOptions.Right;
            controlsPromptText.color = Color.white;
            controlsPromptText.textWrappingMode = TextWrappingModes.NoWrap;
            controlsPromptText.enableAutoSizing = true;
            controlsPromptText.fontSizeMin = 10f;
            controlsPromptText.fontSizeMax = 12.5f;
            RectTransform ctrlRt = ctrlGo.GetComponent<RectTransform>();
            ctrlRt.anchorMin = new Vector2(1f, 0.5f);
            ctrlRt.anchorMax = new Vector2(1f, 0.5f);
            ctrlRt.pivot = new Vector2(1f, 0.5f);
            ctrlRt.anchoredPosition = new Vector2(-30f, 0f);
            ctrlRt.sizeDelta = new Vector2(960f, 30f);

            // 6. Tactical Center Reticle (Disabled by default per user request)
            if (showCenterReticle)
            {
                CreateTacticalCenterReticle(overlayRoot.transform);
            }

            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
        }

        private void RemoveExistingReticles()
        {
            Transform[] allChildren = GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allChildren.Length; i++)
            {
                if (allChildren[i] != null && allChildren[i].name == "CenterReticle")
                {
                    DestroyImmediate(allChildren[i].gameObject);
                }
            }
        }

        private void BuildTacticalModuleCards(Transform parent, Sprite whiteSprite)
        {
            GameObject rowGo = new GameObject("TacticalModulesRow", typeof(RectTransform));
            rowGo.transform.SetParent(parent, false);
            RectTransform rowRt = rowGo.GetComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0.5f, 0f);
            rowRt.anchorMax = new Vector2(0.5f, 0f);
            rowRt.pivot = new Vector2(0.5f, 0f);
            rowRt.anchoredPosition = new Vector2(0f, 66f);
            rowRt.sizeDelta = new Vector2(700f, 62f);

            (uvFlashStatusText, uvFlashFillBar) = CreateModuleCard(
                rowGo.transform,
                "UVFlashCard",
                new Vector2(-175f, 0f),
                new Vector2(340f, 62f),
                whiteSprite,
                TheLastSignal.Core.GameLocalization.Text(
                    "<b><color=#66F0FF>[Q / CHUỘT TRÁI]</color> ĐÈN CHÓI UV</b>",
                    "<b><color=#66F0FF>[Q / LMB]</color> UV FLASH BURST</b>"),
                TheLastSignal.Core.GameLocalization.Text("SẴN SÀNG (-18 PIN)", "READY (-18 BAT)"),
                new Color(0.35f, 0.94f, 1.0f, 1f),
                isFilledProgressBar: true);

            (doorOverrideStatusText, doorOverrideAccentBar) = CreateModuleCard(
                rowGo.transform,
                "DoorOverrideCard",
                new Vector2(175f, 0f),
                new Vector2(340f, 62f),
                whiteSprite,
                TheLastSignal.Core.GameLocalization.Text(
                    "<b><color=#00FFCC>[E]</color> CAN THIỆP CỬA TỪ XA</b>",
                    "<b><color=#00FFCC>[E]</color> REMOTE DOOR OVERRIDE</b>"),
                TheLastSignal.Core.GameLocalization.Text("BAY GẦN CỬA ĐỂ ĐÓNG/MỞ", "FLY NEAR DOOR TO OVERRIDE"),
                new Color(0.0f, 0.95f, 0.85f, 1f),
                isFilledProgressBar: false);
        }

        private static (TextMeshProUGUI statusText, Image accentFill) CreateModuleCard(
            Transform parent,
            string name,
            Vector2 anchoredPos,
            Vector2 size,
            Sprite whiteSprite,
            string titleRichText,
            string initialStatusText,
            Color accentColor,
            bool isFilledProgressBar)
        {
            GameObject cardGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            cardGo.transform.SetParent(parent, false);
            RectTransform cardRt = cardGo.GetComponent<RectTransform>();
            cardRt.anchorMin = new Vector2(0.5f, 0.5f);
            cardRt.anchorMax = new Vector2(0.5f, 0.5f);
            cardRt.pivot = new Vector2(0.5f, 0.5f);
            cardRt.anchoredPosition = anchoredPos;
            cardRt.sizeDelta = size;
            Image cardBg = cardGo.GetComponent<Image>();
            cardBg.color = new Color(0.05f, 0.10f, 0.14f, 0.88f);
            cardBg.raycastTarget = false;

            GameObject barTrackGo = new GameObject("AccentTrack", typeof(RectTransform), typeof(Image));
            barTrackGo.transform.SetParent(cardGo.transform, false);
            RectTransform trackRt = barTrackGo.GetComponent<RectTransform>();
            trackRt.anchorMin = new Vector2(0f, 1f);
            trackRt.anchorMax = new Vector2(1f, 1f);
            trackRt.pivot = new Vector2(0.5f, 1f);
            trackRt.anchoredPosition = Vector2.zero;
            trackRt.sizeDelta = new Vector2(0f, 4f);
            Image trackImg = barTrackGo.GetComponent<Image>();
            trackImg.sprite = whiteSprite;
            trackImg.color = new Color(0.09f, 0.16f, 0.22f, 0.95f);
            trackImg.raycastTarget = false;

            GameObject barFillGo = new GameObject("AccentFill", typeof(RectTransform), typeof(Image));
            barFillGo.transform.SetParent(barTrackGo.transform, false);
            RectTransform fillRt = barFillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            Image fillImg = barFillGo.GetComponent<Image>();
            fillImg.sprite = whiteSprite;
            fillImg.color = accentColor;
            fillImg.raycastTarget = false;
            if (isFilledProgressBar)
            {
                fillImg.type = Image.Type.Filled;
                fillImg.fillMethod = Image.FillMethod.Horizontal;
                fillImg.fillAmount = 1f;
            }

            GameObject titleGo = new GameObject("ModuleTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(cardGo.transform, false);
            TextMeshProUGUI titleTmp = titleGo.GetComponent<TextMeshProUGUI>();
            titleTmp.text = titleRichText;
            titleTmp.fontSize = 13f;
            titleTmp.fontStyle = FontStyles.Bold;
            titleTmp.alignment = TextAlignmentOptions.Left;
            titleTmp.color = Color.white;
            titleTmp.textWrappingMode = TextWrappingModes.NoWrap;
            titleTmp.enableAutoSizing = true;
            titleTmp.fontSizeMin = 11f;
            titleTmp.fontSizeMax = 13f;
            titleTmp.raycastTarget = false;
            RectTransform titleRt = titleGo.GetComponent<RectTransform>();
            titleRt.anchorMin = new Vector2(0f, 0.52f);
            titleRt.anchorMax = new Vector2(1f, 0.92f);
            titleRt.offsetMin = new Vector2(12f, 0f);
            titleRt.offsetMax = new Vector2(-12f, 0f);

            GameObject subGo = new GameObject("ModuleStatus", typeof(RectTransform), typeof(TextMeshProUGUI));
            subGo.transform.SetParent(cardGo.transform, false);
            TextMeshProUGUI subTmp = subGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset modMono = VietnameseUiFontUtility.GetMonoFont();
            if (modMono != null) subTmp.font = modMono;
            subTmp.text = initialStatusText;
            subTmp.fontSize = 12.5f;
            subTmp.alignment = TextAlignmentOptions.Left;
            subTmp.color = new Color(0.80f, 0.92f, 0.95f, 1f);
            subTmp.textWrappingMode = TextWrappingModes.NoWrap;
            subTmp.enableAutoSizing = true;
            subTmp.fontSizeMin = 10.5f;
            subTmp.fontSizeMax = 12.5f;
            subTmp.raycastTarget = false;
            RectTransform subRt = subGo.GetComponent<RectTransform>();
            subRt.anchorMin = new Vector2(0f, 0.08f);
            subRt.anchorMax = new Vector2(1f, 0.50f);
            subRt.offsetMin = new Vector2(12f, 0f);
            subRt.offsetMax = new Vector2(-12f, 0f);

            return (subTmp, fillImg);
        }

        private void CreateRadarRings(Transform parent)
        {
            float[] ringDiameters = new float[] { 54f, 108f, 162f };
            for (int i = 0; i < ringDiameters.Length; i++)
            {
                GameObject ring = new GameObject($"RangeRing_{i}", typeof(RectTransform), typeof(Image));
                ring.transform.SetParent(parent, false);
                RectTransform rRt = ring.GetComponent<RectTransform>();
                rRt.anchorMin = new Vector2(0.5f, 0.48f);
                rRt.anchorMax = new Vector2(0.5f, 0.48f);
                rRt.anchoredPosition = Vector2.zero;
                rRt.sizeDelta = new Vector2(ringDiameters[i], ringDiameters[i]);
                Image rImg = ring.GetComponent<Image>();
                rImg.color = new Color(0.12f, 0.35f, 0.32f, 0.35f);
            }
        }

        private void CreateCornerBrackets(Transform parent)
        {
            Vector2[] anchors = new Vector2[]
            {
                new Vector2(0f, 1f), // Top Left
                new Vector2(1f, 1f), // Top Right
                new Vector2(0f, 0f), // Bottom Left
                new Vector2(1f, 0f)  // Bottom Right
            };

            Vector2[] pivots = new Vector2[]
            {
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(0f, 0f),
                new Vector2(1f, 0f)
            };

            Vector2[] offsets = new Vector2[]
            {
                new Vector2(25f, -80f),
                new Vector2(-25f, -80f),
                new Vector2(25f, 70f),
                new Vector2(-25f, 70f)
            };

            for (int i = 0; i < 4; i++)
            {
                GameObject bracket = new GameObject($"Bracket_{i}", typeof(RectTransform), typeof(Image));
                bracket.transform.SetParent(parent, false);
                RectTransform bRt = bracket.GetComponent<RectTransform>();
                bRt.anchorMin = anchors[i];
                bRt.anchorMax = anchors[i];
                bRt.pivot = pivots[i];
                bRt.anchoredPosition = offsets[i];
                bRt.sizeDelta = new Vector2(24f, 24f);
                Image bImg = bracket.GetComponent<Image>();
                bImg.color = new Color(0.0f, 0.85f, 0.75f, 0.35f);
                bImg.raycastTarget = false;
            }
        }

        private void CreateTacticalCenterReticle(Transform parent)
        {
            GameObject reticle = new GameObject("CenterReticle", typeof(RectTransform));
            reticle.transform.SetParent(parent, false);
            RectTransform retRt = reticle.GetComponent<RectTransform>();
            retRt.anchorMin = new Vector2(0.5f, 0.5f);
            retRt.anchorMax = new Vector2(0.5f, 0.5f);
            retRt.anchoredPosition = Vector2.zero;
            retRt.sizeDelta = new Vector2(40f, 40f);

            // 4 ticks
            float offset = 12f;
            float length = 8f;
            float thickness = 2f;

            // North
            CreateTick(reticle.transform, new Vector2(0f, offset + length / 2f), new Vector2(thickness, length));
            // South
            CreateTick(reticle.transform, new Vector2(0f, -(offset + length / 2f)), new Vector2(thickness, length));
            // West
            CreateTick(reticle.transform, new Vector2(-(offset + length / 2f), 0f), new Vector2(length, thickness));
            // East
            CreateTick(reticle.transform, new Vector2(offset + length / 2f, 0f), new Vector2(length, thickness));
        }

        private static void CreateTick(Transform parent, Vector2 pos, Vector2 size)
        {
            GameObject tick = new GameObject("Tick", typeof(RectTransform), typeof(Image));
            tick.transform.SetParent(parent, false);
            RectTransform tRt = tick.GetComponent<RectTransform>();
            tRt.anchoredPosition = pos;
            tRt.sizeDelta = size;
            Image tImg = tick.GetComponent<Image>();
            tImg.color = new Color(0.0f, 1f, 0.85f, 0.45f);
            tImg.raycastTarget = false;
        }

        private static Sprite cachedSolidSprite;
        private static Sprite GetSolidWhiteSprite()
        {
            if (cachedSolidSprite == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.filterMode = FilterMode.Point;
                tex.SetPixel(0, 0, Color.white);
                tex.SetPixel(0, 1, Color.white);
                tex.SetPixel(1, 0, Color.white);
                tex.SetPixel(1, 1, Color.white);
                tex.Apply();
                cachedSolidSprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 100f);
            }
            return cachedSolidSprite;
        }
    }
}
