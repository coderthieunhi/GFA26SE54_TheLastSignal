using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Dedicated ScreenSpaceOverlay HUD providing:
    /// 1. Bottom-Right Survivor Role & Active Ability Panel (Logistics [Q] EMP Stun, Engineer, Drone Operator).
    /// 2. Top-Center Shared Machine Repair Progress Counter + remaining station names.
    /// 3. Screen-edge directional Repair Waypoint Icons pointing Survivors toward active stations (and Exits when unlocked).
    /// Strictly visual (ARCHITECTURE_RULES.md Rule 2); disabled on DedicatedServer.
    /// </summary>
    public class SurvivorRoleHUD : MonoBehaviour
    {
        public static SurvivorRoleHUD Instance { get; private set; }

        // Bottom-Right Role & Ability Panel
        private GameObject rolePanel;
        private Image leftAccentBar;
        private TextMeshProUGUI roleTitleText;
        private TextMeshProUGUI abilityTitleText;
        private TextMeshProUGUI statusDetailText;
        private Image cooldownBarTrack;
        private Image cooldownBarFill;

        // Top-Center Shared Repair Progress & Match Survival Clock Panel
        private GameObject repairProgressPanel;
        private RectTransform repairPanelRect;
        private Image repairAccentLine;
        private Image matchClockDivider;
        private Image matchClockBg;
        private TextMeshProUGUI matchClockLabelText;
        private TextMeshProUGUI matchClockValueText;
        private TextMeshProUGUI repairCounterText;
        private TextMeshProUGUI repairTargetsListText;
        private Image repairProgressFill;
        private string lastClockDisplay;
        private string lastClockLabel;
        private Color lastClockColor;

        // Screen-edge Repair Waypoint Icons
        private class WaypointMarker
        {
            public GameObject root;
            public RectTransform rect;
            public Image iconImage;
            public TextMeshProUGUI distanceText;
            public int lastDistMeters = -1;
            public int lastKind = -1;
            public GameLanguage lastLang;
            public string lastLabel;
        }
        private readonly List<WaypointMarker> waypointPool = new List<WaypointMarker>();
        private Transform waypointContainer;

        private PlayerController localPlayer;
        private PlayerRole localRole;
        private PlayerHealth localHealth;
        private PlayerStamina localStamina;
        private LogisticsStunAbility localStunAbility;
        private DroneController droneController;
        private UnityEngine.Camera cachedMainCam;
        private ExitZone[] cachedExits;
        private ReactorCoreInteractionProxy cachedReactorProxy;
        private ReactorCoreConsole cachedReactorConsole;
        private float nextSceneLookupTime;
        private float nextEmpRangeCheckTime;
        private bool cachedEmpInRange;
        private float cachedEmpDist;
        private float nextTacticalCheckTime;
        private string cachedTacticalSuffix = string.Empty;

        private int lastRepairedCount = -1;
        private int lastRequiredRepairs = -1;
        private bool lastExitsUnlocked;
        private bool lastRepairIsMonster;
        private int lastStationStateHash = int.MinValue;
        private GameLanguage lastRepairLang;
        private bool lastRepairPulsePhase;
        private string cachedRoleTitleText;
        private string cachedAbilityTitleText;
        private string cachedStatusDetailText;
        private readonly List<string> reusableRemainingNames = new List<string>(8);

        private string feedbackRawKey = string.Empty;
        private string feedbackMessage = string.Empty;
        private bool feedbackSuccess = false;
        private float feedbackTimer = 0f;

        private static Sprite cachedSolidWhite;

        private static readonly Color ColorAmber = new Color(0.96f, 0.62f, 0.04f, 1f);
        private static readonly Color ColorCyan = new Color(0.05f, 0.85f, 1.0f, 1f);
        private static readonly Color ColorGreen = new Color(0.18f, 0.84f, 0.45f, 1f);
        private static readonly Color ColorReadyPulse = new Color(0.05f, 0.95f, 1.0f, 1f);
        private static readonly Color ColorCooldown = new Color(0.45f, 0.55f, 0.65f, 1f);
        private static readonly Color ColorDanger = new Color(0.95f, 0.25f, 0.25f, 1f);

        private void Awake()
        {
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
        }

        private void OnEnable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
            UnbindEvents();
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            bool isMonster = localPlayer != null && localPlayer.IsMonster;
            RefreshRepairProgressDisplay(isMonster);
            if (localRole != null)
            {
                RefreshRoleDisplay();
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
            UnbindEvents();
        }

        private static bool ShouldShowGameplayHud()
        {
            if (RoomLobbyUI.IsLobbyVisible) return false;
            if (PauseMenuUI.IsPaused) return false;
            if (HUDManager.IsEndMatchVisible) return false;
            if (HUDManager.IsAnyGameplayModalOpen) return false;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return false;
            return true;
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            BindLocalPlayerIfNeeded();

            bool isMonster = localPlayer != null && localPlayer.IsMonster;
            bool isPilotingDrone = IsLocalPilotingDrone();
            bool canShowHud = localPlayer != null && !isPilotingDrone && ShouldShowGameplayHud();

            // 1. Update Shared Machine Repair Progress HUD (Top-Center)
            if (repairProgressPanel != null)
            {
                bool showRepair = canShowHud;
                if (repairProgressPanel.activeSelf != showRepair)
                {
                    repairProgressPanel.SetActive(showRepair);
                }

                if (showRepair)
                {
                    if (repairPanelRect != null)
                    {
                        repairPanelRect.anchoredPosition = new Vector2(0f, isMonster ? -68f : -18f);
                    }
                    RefreshRepairProgressDisplay(isMonster);
                    RefreshMatchClockDisplay();
                }
            }

            // 2. Update Screen-Edge Waypoint Icons (Survivors only, outside Drone)
            UpdateObjectiveWaypoints(canShowHud && !isMonster);

            // 3. Update Role & Ability HUD (Bottom-Right, Survivors only)
            if (rolePanel == null) return;

            bool shouldShowRole = canShowHud && !isMonster;
            if (rolePanel.activeSelf != shouldShowRole)
            {
                rolePanel.SetActive(shouldShowRole);
            }

            if (!shouldShowRole || localRole == null) return;

            if (feedbackTimer > 0f)
            {
                feedbackTimer -= Time.deltaTime;
                if (feedbackTimer <= 0f)
                {
                    feedbackMessage = string.Empty;
                }
            }

            RefreshRoleDisplay();
        }

        private void RefreshRepairProgressDisplay(bool isMonster)
        {
            int repaired = 0;
            int required = 6;
            bool exitsUnlocked = false;

            if (GameManager.Instance != null)
            {
                repaired = GameManager.Instance.RepairedMachinesCount;
                required = GameManager.Instance.RequiredRepairs;
                exitsUnlocked = GameManager.Instance.AreEmergencyExitsUnlocked;
            }
            else if (NetworkGameState.Instance != null)
            {
                repaired = NetworkGameState.Instance.RepairedMachinesCount;
                required = NetworkGameState.Instance.RequiredRepairs;
                exitsUnlocked = false;
            }

            required = Mathf.Max(1, required);
            bool allRepairsComplete = repaired >= required;

            var stations = TaskLocation.AllStations;
            int stationHash = stations.Count;
            for (int i = 0; i < stations.Count; i++)
            {
                TaskLocation s = stations[i];
                if (s != null && s.HasStationRepair && s.IsActiveForMatch)
                {
                    stationHash = (stationHash * 31) ^ (i + 1) ^ (s.IsCompleted ? 1024 : 0);
                }
            }

            bool pulsePhase = (exitsUnlocked || allRepairsComplete) && ((0.5f + 0.5f * Mathf.Sin(Time.time * 6f)) > 0.5f);
            GameLanguage curLang = GameLocalization.CurrentLanguage;
            if (repaired == lastRepairedCount &&
                required == lastRequiredRepairs &&
                exitsUnlocked == lastExitsUnlocked &&
                isMonster == lastRepairIsMonster &&
                stationHash == lastStationStateHash &&
                curLang == lastRepairLang &&
                pulsePhase == lastRepairPulsePhase)
            {
                return;
            }

            lastRepairedCount = repaired;
            lastRequiredRepairs = required;
            lastExitsUnlocked = exitsUnlocked;
            lastRepairIsMonster = isMonster;
            lastStationStateHash = stationHash;
            lastRepairLang = curLang;
            lastRepairPulsePhase = pulsePhase;

            float ratio = Mathf.Clamp01((float)repaired / required);

            if (repairProgressFill != null)
            {
                repairProgressFill.fillAmount = ratio;
                repairProgressFill.color = exitsUnlocked ? ColorGreen : (allRepairsComplete ? ColorAmber : ColorCyan);
            }

            if (repairAccentLine != null)
            {
                int tier = GameManager.Instance != null ? GameManager.Instance.SurvivalEscalationTier : 0;
                repairAccentLine.color = exitsUnlocked
                    ? ColorDanger
                    : (tier >= 2 ? ColorDanger : (allRepairsComplete || tier == 1 ? ColorAmber : ColorCyan));
            }

            if (repairCounterText != null)
            {
                if (exitsUnlocked)
                {
                    string hex = pulsePhase ? "#22C55E" : "#86EFAC";
                    repairCounterText.text = GameLocalization.IsEnglish
                        ? $"<b><color={hex}>SAFE ROOM EXIT UNLOCKED — EXTRACT AT AIRLOCK!</color></b>"
                        : $"<b><color={hex}>LỐI THOÁT ĐÃ MỞ — RÚT VỀ PHÒNG AN TOÀN!</color></b>";
                }
                else if (allRepairsComplete)
                {
                    string hex = pulsePhase ? "#F59E0B" : "#FDE68A";
                    repairCounterText.text = GameLocalization.IsEnglish
                        ? $"<b><color={hex}>ALL MACHINES REPAIRED ({repaired} / {required}) — ACTIVATE REACTOR CORE!</color></b>"
                        : $"<b><color={hex}>ĐÃ SỬA ĐỦ TRẠM ({repaired} / {required}) — KÍCH HOẠT LÒ PHẢN ỨNG!</color></b>";
                }
                else
                {
                    repairCounterText.text = GameLocalization.IsEnglish
                        ? $"<b><color=#E2E8F0>MACHINES REPAIRED:</color> <color=#00E5FF>{repaired} / {required}</color></b>"
                        : $"<b><color=#E2E8F0>ĐÃ SỬA CHỮA:</color> <color=#00E5FF>{repaired} / {required}</color></b>";
                }
            }

            if (repairTargetsListText != null)
            {
                if (isMonster || exitsUnlocked)
                {
                    if (repairTargetsListText.gameObject.activeSelf)
                        repairTargetsListText.gameObject.SetActive(false);
                }
                else if (allRepairsComplete)
                {
                    if (!repairTargetsListText.gameObject.activeSelf)
                        repairTargetsListText.gameObject.SetActive(true);
                    repairTargetsListText.text = GameLocalization.IsEnglish
                        ? "<color=#FBBF24>NEXT STEP:</color> <color=#FDE68A>Pull Reactor Core lever on Lower Deck to unlock Exits</color>"
                        : "<color=#FBBF24>BƯỚC TIẾP THEO:</color> <color=#FDE68A>Gạt cần Lò Phản Ứng ở Tầng Dưới để mở Lối Thoát</color>";
                }
                else
                {
                    if (!repairTargetsListText.gameObject.activeSelf)
                        repairTargetsListText.gameObject.SetActive(true);
                    reusableRemainingNames.Clear();
                    for (int i = 0; i < stations.Count; i++)
                    {
                        TaskLocation s = stations[i];
                        if (s != null && s.HasStationRepair && s.IsActiveForMatch && !s.IsCompleted)
                        {
                            reusableRemainingNames.Add(FormatStationNameForHud(s.StationDisplayName));
                        }
                    }

                    repairTargetsListText.text = reusableRemainingNames.Count > 0
                        ? (GameLocalization.IsEnglish
                            ? $"<color=#FBBF24>NEED REPAIR:</color> <color=#CBD5E1>{string.Join(" | ", reusableRemainingNames)}</color>"
                            : $"<color=#FBBF24>CẦN SỬA:</color> <color=#CBD5E1>{string.Join(" | ", reusableRemainingNames)}</color>")
                        : string.Empty;
                }
            }
        }

        private static string FormatStationNameForHud(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return GameLocalization.Text("Trạm máy", "Station");
            string lower = rawName.ToLowerInvariant();

            if (!GameLocalization.IsEnglish)
            {
                if (lower.Contains("catwalk") || lower.Contains("bridge")) return "Cầu Nối Trung Tâm";
                if (lower.Contains("mega-containment") || lower.Contains("stasis")) return "Buồng Ngủ Đông";
                if (lower.Contains("dual-pods") || lower.Contains("preservation")) return "Buồng Mẫu Kép";
                if (lower.Contains("cryo-vault")) return "Kho Lạnh 01";
                if (lower.Contains("cryo-decon") || lower.Contains("rapid freezing")) return "Buồng Khử Khuẩn";
                if (lower.Contains("xenobiology")) return "Trạm Sinh Học";
                if (lower.Contains("archive bank")) return "Kho Lưu Trữ Lạnh";
                if (lower.Contains("purge")) return "Trạm Khử Trùng";
                if (lower.Contains("substation") || lower.Contains("breaker")) return "Cầu Dao Trạm Phụ";
            }

            int slashIdx = rawName.IndexOf("//", StringComparison.Ordinal);
            string compact = slashIdx > 0 ? rawName.Substring(0, slashIdx).Trim() : rawName.Trim();
            int parenIdx = compact.IndexOf('(');
            if (parenIdx > 4) compact = compact.Substring(0, parenIdx).Trim();
            return GameLocalization.LocalizeStationName(compact);
        }

        private void UpdateObjectiveWaypoints(bool visible)
        {
            if (waypointContainer == null) return;

            if (!visible)
            {
                for (int i = 0; i < waypointPool.Count; i++)
                {
                    if (waypointPool[i].root.activeSelf) waypointPool[i].root.SetActive(false);
                }
                return;
            }

            if (cachedMainCam == null || !cachedMainCam.isActiveAndEnabled)
            {
                cachedMainCam = UnityEngine.Camera.main;
            }
            UnityEngine.Camera cam = cachedMainCam;
            if (cam == null) return;

            bool exitsUnlocked = GameManager.Instance != null && GameManager.Instance.AreEmergencyExitsUnlocked;
            bool allRepairsComplete = !exitsUnlocked && (
                (GameManager.Instance != null && GameManager.Instance.RepairedMachinesCount >= GameManager.Instance.RequiredRepairs) ||
                (GameManager.Instance == null && NetworkGameState.Instance != null && NetworkGameState.Instance.RepairedMachinesCount >= NetworkGameState.Instance.RequiredRepairs));
            Vector2 playerPos = localPlayer.transform.position;
            int usedMarkers = 0;

            if (exitsUnlocked)
            {
                if ((cachedExits == null || cachedExits.Length == 0) && Time.unscaledTime >= nextSceneLookupTime)
                {
                    nextSceneLookupTime = Time.unscaledTime + 1.0f;
                    cachedExits = FindObjectsByType<ExitZone>(FindObjectsInactive.Exclude);
                }
                if (cachedExits != null)
                {
                    for (int i = 0; i < cachedExits.Length; i++)
                    {
                        if (cachedExits[i] == null || !cachedExits[i].gameObject.activeInHierarchy) continue;
                        PlaceWaypointIfOffscreen(usedMarkers++, cam, playerPos, cachedExits[i].transform.position, isExit: true, isReactor: false);
                    }
                }
            }
            else if (allRepairsComplete)
            {
                if (cachedReactorProxy == null && cachedReactorConsole == null && Time.unscaledTime >= nextSceneLookupTime)
                {
                    nextSceneLookupTime = Time.unscaledTime + 1.0f;
                    cachedReactorProxy = FindAnyObjectByType<ReactorCoreInteractionProxy>(FindObjectsInactive.Exclude);
                    if (cachedReactorProxy == null)
                    {
                        cachedReactorConsole = FindAnyObjectByType<ReactorCoreConsole>(FindObjectsInactive.Exclude);
                    }
                }
                if (cachedReactorProxy != null)
                {
                    PlaceWaypointIfOffscreen(usedMarkers++, cam, playerPos, cachedReactorProxy.transform.position, isExit: false, isReactor: true);
                }
                else if (cachedReactorConsole != null)
                {
                    PlaceWaypointIfOffscreen(usedMarkers++, cam, playerPos, cachedReactorConsole.transform.position, isExit: false, isReactor: true);
                }
            }
            else
            {
                var stations = TaskLocation.AllStations;
                for (int i = 0; i < stations.Count; i++)
                {
                    TaskLocation st = stations[i];
                    if (st == null || !st.HasStationRepair || !st.IsActiveForMatch || st.IsCompleted)
                    {
                        continue;
                    }
                    PlaceWaypointIfOffscreen(usedMarkers++, cam, playerPos, st.transform.position, isExit: false, isReactor: false, label: FormatStationNameForHud(st.StationDisplayName));
                }
            }

            for (int i = usedMarkers; i < waypointPool.Count; i++)
            {
                if (waypointPool[i].root.activeSelf) waypointPool[i].root.SetActive(false);
            }

            if (usedMarkers > 1)
            {
                SeparateOverlappingWaypoints(usedMarkers);
            }
        }

        private void SeparateOverlappingWaypoints(int activeCount)
        {
            int limit = Mathf.Min(activeCount, waypointPool.Count);
            const float minDx = 0.068f;
            const float minDy = 0.088f;

            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < limit; i++)
                {
                    WaypointMarker mi = waypointPool[i];
                    if (!mi.root.activeSelf) continue;

                    for (int j = i + 1; j < limit; j++)
                    {
                        WaypointMarker mj = waypointPool[j];
                        if (!mj.root.activeSelf) continue;

                        Vector2 a = mi.rect.anchorMin;
                        Vector2 b = mj.rect.anchorMin;
                        float dx = b.x - a.x;
                        float dy = b.y - a.y;

                        if (Mathf.Abs(dx) >= minDx || Mathf.Abs(dy) >= minDy) continue;

                        bool onSideEdge = a.x < 0.12f || a.x > 0.88f || b.x < 0.12f || b.x > 0.88f;
                        if (onSideEdge)
                        {
                            float push = (minDy - Mathf.Abs(dy)) * 0.52f;
                            float sign = dy >= 0f ? 1f : -1f;
                            a.y = Mathf.Clamp(a.y - sign * push, 0.10f, 0.88f);
                            b.y = Mathf.Clamp(b.y + sign * push, 0.10f, 0.88f);
                        }
                        else
                        {
                            float push = (minDx - Mathf.Abs(dx)) * 0.52f;
                            float sign = dx >= 0f ? 1f : -1f;
                            a.x = Mathf.Clamp(a.x - sign * push, 0.045f, 0.955f);
                            b.x = Mathf.Clamp(b.x + sign * push, 0.045f, 0.955f);
                        }

                        mi.rect.anchorMin = a;
                        mi.rect.anchorMax = a;
                        mj.rect.anchorMin = b;
                        mj.rect.anchorMax = b;
                    }
                }
            }
        }

        private void PlaceWaypointIfOffscreen(int poolIndex, UnityEngine.Camera cam, Vector2 playerPos, Vector3 worldPos, bool isExit, bool isReactor, string label = null)
        {
            Vector3 vp = cam.WorldToViewportPoint(worldPos);
            bool inFront = vp.z > 0f;

            // If target is already clearly visible on screen, let the world icon highlight it without HUD clutter
            if (inFront && vp.x >= 0.06f && vp.x <= 0.94f && vp.y >= 0.08f && vp.y <= 0.90f)
            {
                if (poolIndex < waypointPool.Count && waypointPool[poolIndex].root.activeSelf)
                {
                    waypointPool[poolIndex].root.SetActive(false);
                }
                return;
            }

            WaypointMarker marker = GetOrCreateWaypointMarker(poolIndex);
            marker.root.SetActive(true);

            if (!inFront)
            {
                vp.x = 1f - vp.x;
                vp.y = 1f - vp.y;
            }

            Vector2 dirFromCenter = new Vector2(vp.x - 0.5f, vp.y - 0.5f);
            if (dirFromCenter.sqrMagnitude < 0.0001f) dirFromCenter = Vector2.up;

            // Project ray onto clamped viewport box [0.045..0.955, 0.10..0.88]
            float scaleX = Mathf.Abs(dirFromCenter.x) > 0.0001f ? 0.45f / Mathf.Abs(dirFromCenter.x) : 99f;
            float scaleY = Mathf.Abs(dirFromCenter.y) > 0.0001f ? 0.38f / Mathf.Abs(dirFromCenter.y) : 99f;
            float scale = Mathf.Min(scaleX, scaleY);
            Vector2 clampedVp = new Vector2(
                Mathf.Clamp(0.5f + dirFromCenter.x * scale, 0.045f, 0.955f),
                Mathf.Clamp(0.5f + dirFromCenter.y * scale, 0.10f, 0.88f)
            );

            marker.rect.anchorMin = clampedVp;
            marker.rect.anchorMax = clampedVp;
            marker.rect.anchoredPosition = Vector2.zero;

            int kind = isExit ? 1 : (isReactor ? 2 : 0);
            int distMeters = Mathf.RoundToInt(Vector2.Distance(playerPos, worldPos));
            GameLanguage lang = GameLocalization.CurrentLanguage;
            bool needTextUpdate = marker.lastDistMeters != distMeters || marker.lastKind != kind || marker.lastLang != lang ||
                                  !string.Equals(marker.lastLabel, label, StringComparison.Ordinal);

            if (isExit)
            {
                marker.iconImage.sprite = TaskLocation.GetCheckIconSprite();
                marker.iconImage.color = ColorGreen;
                if (needTextUpdate)
                {
                    marker.distanceText.text = $"{(GameLocalization.IsEnglish ? "EXIT" : "LỐI RA")}\n{distMeters}m";
                    marker.distanceText.color = new Color(0.55f, 1.0f, 0.70f, 1f);
                }
            }
            else if (isReactor)
            {
                marker.iconImage.sprite = TaskLocation.GetWrenchIconSprite();
                float pulse = 0.80f + 0.20f * Mathf.Sin(Time.time * 6f);
                marker.iconImage.color = new Color(1.0f, 0.58f, 0.12f, pulse);
                if (needTextUpdate)
                {
                    marker.distanceText.text = $"{(GameLocalization.IsEnglish ? "REACTOR" : "LÒ P.ỨNG")}\n{distMeters}m";
                    marker.distanceText.color = new Color(1.0f, 0.72f, 0.25f, 1f);
                }
            }
            else
            {
                marker.iconImage.sprite = TaskLocation.GetWrenchIconSprite();
                float pulse = 0.85f + 0.15f * Mathf.Sin(Time.time * 5f + poolIndex);
                marker.iconImage.color = new Color(1f, 0.92f, 0.7f, pulse);
                if (needTextUpdate)
                {
                    marker.distanceText.text = string.IsNullOrEmpty(label) ? $"{distMeters}m" : $"{label}\n{distMeters}m";
                    marker.distanceText.color = new Color(1.0f, 0.82f, 0.30f, 1f);
                }
            }

            if (needTextUpdate)
            {
                marker.lastDistMeters = distMeters;
                marker.lastKind = kind;
                marker.lastLang = lang;
                marker.lastLabel = label;
            }
        }

        private WaypointMarker GetOrCreateWaypointMarker(int index)
        {
            while (waypointPool.Count <= index)
            {
                GameObject go = new GameObject($"RepairWaypoint_{waypointPool.Count}", typeof(RectTransform));
                go.transform.SetParent(waypointContainer, false);
                RectTransform rt = go.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(36f, 44f);
                rt.pivot = new Vector2(0.5f, 0.5f);

                GameObject iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                iconGo.transform.SetParent(go.transform, false);
                RectTransform iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.anchorMin = new Vector2(0.5f, 1f);
                iconRt.anchorMax = new Vector2(0.5f, 1f);
                iconRt.pivot = new Vector2(0.5f, 1f);
                iconRt.anchoredPosition = Vector2.zero;
                iconRt.sizeDelta = new Vector2(26f, 26f);
                Image img = iconGo.GetComponent<Image>();
                img.raycastTarget = false;

                GameObject distGo = new GameObject("Distance", typeof(RectTransform), typeof(TextMeshProUGUI));
                distGo.transform.SetParent(go.transform, false);
                RectTransform dRt = distGo.GetComponent<RectTransform>();
                dRt.anchorMin = new Vector2(0.5f, 0f);
                dRt.anchorMax = new Vector2(0.5f, 0f);
                dRt.pivot = new Vector2(0.5f, 0f);
                dRt.anchoredPosition = Vector2.zero;
                dRt.sizeDelta = new Vector2(106f, 34f);
                TextMeshProUGUI txt = distGo.GetComponent<TextMeshProUGUI>();
                TMP_FontAsset sharedFont = VietnameseUiFontUtility.GetSharedFont();
                if (sharedFont != null) txt.font = sharedFont;
                txt.fontSize = 10.5f;
                txt.enableAutoSizing = true;
                txt.fontSizeMin = 8.5f;
                txt.fontSizeMax = 11f;
                txt.lineSpacing = -8f;
                txt.fontStyle = FontStyles.Bold;
                txt.alignment = TextAlignmentOptions.Center;
                txt.raycastTarget = false;

                go.SetActive(false);
                waypointPool.Add(new WaypointMarker
                {
                    root = go,
                    rect = rt,
                    iconImage = img,
                    distanceText = txt
                });
            }

            return waypointPool[index];
        }

        private void BindLocalPlayerIfNeeded()
        {
            PlayerController current = PlayerController.Local;
            if (current == null || current == localPlayer) return;

            UnbindEvents();

            localPlayer = current;
            localRole = localPlayer.GetComponent<PlayerRole>();
            localHealth = localPlayer.GetComponent<PlayerHealth>();
            localStamina = localPlayer.GetComponent<PlayerStamina>();
            localStunAbility = localPlayer.GetComponent<LogisticsStunAbility>();

            if (localStunAbility != null)
            {
                localStunAbility.OnAbilityFeedback += HandleAbilityFeedback;
            }
        }

        private void UnbindEvents()
        {
            if (localStunAbility != null)
            {
                localStunAbility.OnAbilityFeedback -= HandleAbilityFeedback;
                localStunAbility = null;
            }
            localPlayer = null;
            localRole = null;
        }

        private bool IsLocalPilotingDrone()
        {
            if (droneController == null)
            {
                droneController = DroneController.Instance;
            }
            return droneController != null && droneController.IsFlightActive && droneController.CurrentOperator == localPlayer;
        }

        private static void SetTmpTextIfChanged(TextMeshProUGUI tmp, ref string cached, string next)
        {
            if (tmp == null) return;
            if (!string.Equals(cached, next, StringComparison.Ordinal))
            {
                cached = next;
                tmp.text = next;
            }
        }

        private void HandleAbilityFeedback(string message, bool success)
        {
            feedbackRawKey = message ?? string.Empty;
            feedbackMessage = LocalizeEmpFeedback(feedbackRawKey);
            feedbackSuccess = success;
            feedbackTimer = 2.2f;
        }

        private static string LocalizeEmpFeedback(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            if (message == "emp_wrong_role" || message == "LOGISTICS ROLE REQUIRED")
                return GameLocalization.Text("CẦN VAI TRÒ HẬU CẦN", "LOGISTICS ROLE REQUIRED");
            if (message == "emp_incapacitated" || message == "DISABLED WHILE DOWNED")
                return GameLocalization.Text("VÔ HIỆU KHI ĐANG GỤC NGÃ", "DISABLED WHILE DOWNED");
            if (message == "emp_no_target" || message == "NO SHADE DETECTED")
                return GameLocalization.Text("CHƯA PHÁT HIỆN THE SHADE", "NO SHADE DETECTED");
            if (message == "emp_occluded" || message == "BLOCKED BY OBSTACLE")
                return GameLocalization.Text("BỊ VẬT CẢN CHE KHUẤT", "BLOCKED BY OBSTACLE");
            if (message.StartsWith("emp_cooldown:", StringComparison.Ordinal))
            {
                string sec = message.Substring("emp_cooldown:".Length);
                return GameLocalization.Text($"ĐANG NẠP TỤ ({sec}s)", $"RECHARGING ({sec}s)");
            }
            if (message.StartsWith("emp_out_of_range:", StringComparison.Ordinal))
            {
                string rangeInfo = message.Substring("emp_out_of_range:".Length).Replace("/", "m / ") + "m";
                return GameLocalization.Text($"NGOÀI TẦM XUNG ({rangeInfo})", $"OUT OF RANGE ({rangeInfo})");
            }
            if (message.StartsWith("emp_hit:", StringComparison.Ordinal))
            {
                string sec = message.Substring("emp_hit:".Length);
                return GameLocalization.Text($"TRÚNG EMP! SHADE BỊ CHOÁNG ({sec}s)", $"EMP HIT! SHADE STUNNED ({sec}s)");
            }
            if (message.StartsWith("RECHARGING ("))
                return message.Replace("RECHARGING", GameLocalization.Text("ĐANG NẠP TỤ", "RECHARGING"));
            if (message.StartsWith("OUT OF RANGE ("))
                return message.Replace("OUT OF RANGE", GameLocalization.Text("NGOÀI TẦM XUNG", "OUT OF RANGE"));
            if (message.StartsWith("EMP HIT! SHADE STUNNED ("))
                return message.Replace("EMP HIT! SHADE STUNNED", GameLocalization.Text("TRÚNG EMP! SHADE BỊ CHOÁNG", "EMP HIT! SHADE STUNNED"));
            return message;
        }

        private void RefreshRoleDisplay()
        {
            SurvivorRole role = localRole.Role;
            RoleData data = localRole.Data;

            if (RoleAbilityValidator.IsSoloAllRolesActive)
            {
                UpdateLogisticsView(data);
                SetTmpTextIfChanged(roleTitleText, ref cachedRoleTitleText,
                    GameLocalization.IsEnglish ? "<color=#38BDF8>SOLO ALL-ROLES</color>" : "<color=#38BDF8>CHẾ ĐỘ ĐƠN (ĐỦ VAI TRÒ)</color>");
                return;
            }

            switch (role)
            {
                case SurvivorRole.Logistics:
                    UpdateLogisticsView(data);
                    break;
                case SurvivorRole.Engineer:
                    UpdateEngineerView(data);
                    break;
                default:
                    UpdateDroneOperatorView(data);
                    break;
            }
        }

        private void UpdateLogisticsView(RoleData data)
        {
            if (leftAccentBar != null) leftAccentBar.color = ColorAmber;
            SetTmpTextIfChanged(roleTitleText, ref cachedRoleTitleText,
                GameLocalization.IsEnglish ? "<color=#F59E0B>LOGISTICS</color>" : "<color=#F59E0B>HẬU CẦN</color>");

            if (cooldownBarTrack != null && !cooldownBarTrack.gameObject.activeSelf) cooldownBarTrack.gameObject.SetActive(true);

            if (localStunAbility == null)
            {
                SetTmpTextIfChanged(abilityTitleText, ref cachedAbilityTitleText,
                    GameLocalization.IsEnglish ? "<b>[Q] EMP SHOCKWAVE</b>" : "<b>[Q] XUNG EMP</b>");
                SetTmpTextIfChanged(statusDetailText, ref cachedStatusDetailText,
                    GameLocalization.IsEnglish ? "<color=#94A3B8>INITIALIZING...</color>" : "<color=#94A3B8>ĐANG KHỞI TẠO...</color>");
                return;
            }

            float cooldown = localStunAbility.CooldownRemaining;
            float maxCd = Mathf.Max(0.1f, localStunAbility.MaxCooldown);
            float range = data != null ? data.stunRange : 4f;
            float duration = data != null ? data.stunDuration : 3f;
            bool isDowned = localHealth != null && !localHealth.IsAlive;

            if (!isDowned && cooldown <= 0f && Time.unscaledTime >= nextEmpRangeCheckTime)
            {
                nextEmpRangeCheckTime = Time.unscaledTime + 0.1f;
                cachedEmpInRange = localStunAbility.HasShadeInRangeAndSight(out cachedEmpDist);
            }
            else if (isDowned || cooldown > 0f)
            {
                cachedEmpInRange = false;
            }

            if (cooldownBarFill != null)
            {
                float ratio = 1f - Mathf.Clamp01(cooldown / maxCd);
                cooldownBarFill.fillAmount = ratio;

                if (isDowned)
                {
                    cooldownBarFill.color = ColorDanger;
                }
                else if (cooldown > 0f)
                {
                    cooldownBarFill.color = ColorCooldown;
                }
                else
                {
                    cooldownBarFill.color = cachedEmpInRange ? ColorReadyPulse : ColorAmber;
                }
            }

            if (abilityTitleText != null)
            {
                string nextTitle;
                if (isDowned)
                    nextTitle = GameLocalization.IsEnglish ? "<b>[Q] EMP SHOCKWAVE</b>  <color=#EF4444>[LOCKED]</color>" : "<b>[Q] XUNG EMP</b>  <color=#EF4444>[BỊ KHÓA]</color>";
                else if (cooldown > 0f)
                    nextTitle = GameLocalization.IsEnglish ? "<b>[Q] EMP SHOCKWAVE</b>" : "<b>[Q] XUNG EMP</b>";
                else
                    nextTitle = GameLocalization.IsEnglish ? "<b>[Q] EMP SHOCKWAVE</b>  <color=#22C55E>[READY]</color>" : "<b>[Q] XUNG EMP</b>  <color=#22C55E>[SẴN SÀNG]</color>";
                SetTmpTextIfChanged(abilityTitleText, ref cachedAbilityTitleText, nextTitle);
            }

            if (statusDetailText != null)
            {
                string nextDetail;
                if (feedbackTimer > 0f && !string.IsNullOrEmpty(feedbackRawKey))
                {
                    string hex = feedbackSuccess ? "#00E5FF" : "#FF5555";
                    nextDetail = $"<b><color={hex}>{LocalizeEmpFeedback(feedbackRawKey)}</color></b>";
                }
                else if (isDowned)
                {
                    nextDetail = GameLocalization.IsEnglish ? "<color=#EF4444>DISABLED WHILE DOWNED</color>" : "<color=#EF4444>VÔ HIỆU KHI ĐANG GỤC NGÃ</color>";
                }
                else if (cooldown > 0f)
                {
                    nextDetail = GameLocalization.IsEnglish
                        ? $"<color=#94A3B8>CAPACITOR RECHARGING ({cooldown:0.0}s)</color>"
                        : $"<color=#94A3B8>ĐANG NẠP TỤ ({cooldown:0.0}s)</color>";
                }
                else if (cachedEmpInRange)
                {
                    bool flashHigh = (0.5f + 0.5f * Mathf.Sin(Time.time * 10f)) > 0.5f;
                    string col = flashHigh ? "#00E5FF" : "#FDE047";
                    nextDetail = GameLocalization.IsEnglish
                        ? $"<b><color={col}>SHADE IN RANGE ({cachedEmpDist:0.1}m) — PRESS [Q]!</color></b>"
                        : $"<b><color={col}>SHADE TRONG TẦM ({cachedEmpDist:0.1}m) — BẤM [Q]!</color></b>";
                }
                else
                {
                    nextDetail = GameLocalization.IsEnglish
                        ? $"<color=#CBD5E1>Range: {range:0.0}m  |  Stun: {duration:0.0}s  |  +25% Revive</color>"
                        : $"<color=#CBD5E1>Tầm: {range:0.0}m  |  Choáng: {duration:0.0}s  |  +25% Tốc độ cứu</color>";
                }
                nextDetail += GetTacticalStatusSuffix();
                SetTmpTextIfChanged(statusDetailText, ref cachedStatusDetailText, nextDetail);
            }
        }

        private void UpdateEngineerView(RoleData data)
        {
            if (leftAccentBar != null) leftAccentBar.color = ColorCyan;
            SetTmpTextIfChanged(roleTitleText, ref cachedRoleTitleText,
                GameLocalization.IsEnglish ? "<color=#38BDF8>ENGINEER</color>" : "<color=#38BDF8>KỸ SƯ</color>");

            float maxStamina = localStamina != null && localStamina.MaxStamina > 1f
                ? localStamina.MaxStamina
                : (data != null && data.staminaCapacity > 1f ? data.staminaCapacity : 140f);
            float curStamina = localStamina != null ? Mathf.Clamp(localStamina.CurrentStamina, 0f, maxStamina) : maxStamina;
            float repairMult = data != null ? data.repairSpeedMultiplier : 1.4f;
            int bonusPct = Mathf.RoundToInt((repairMult - 1f) * 100f);

            SetTmpTextIfChanged(abilityTitleText, ref cachedAbilityTitleText,
                GameLocalization.IsEnglish ? "<b>OVERHAUL // +SANITY AURA</b>" : "<b>SỬA NHANH // HÀO QUANG LÝ TRÍ</b>");
            if (statusDetailText != null)
            {
                int curInt = Mathf.RoundToInt(curStamina);
                int maxInt = Mathf.RoundToInt(maxStamina);
                string next = GameLocalization.IsEnglish
                    ? $"<color=#CBD5E1>Repair: +{bonusPct}%  |  [Shift] Stamina: {curInt}/{maxInt}</color>"
                    : $"<color=#CBD5E1>Sửa: +{bonusPct}%  |  [Shift] Thể lực: {curInt}/{maxInt}</color>";
                next += GetTacticalStatusSuffix();
                SetTmpTextIfChanged(statusDetailText, ref cachedStatusDetailText, next);
            }
            if (cooldownBarTrack != null && !cooldownBarTrack.gameObject.activeSelf) cooldownBarTrack.gameObject.SetActive(true);
            if (cooldownBarFill != null)
            {
                float ratio = maxStamina > 0.01f ? Mathf.Clamp01(curStamina / maxStamina) : 1f;
                cooldownBarFill.fillAmount = ratio;
                cooldownBarFill.color = ratio > 0.25f ? ColorCyan : ColorAmber;
            }
        }

        private void UpdateDroneOperatorView(RoleData data)
        {
            if (leftAccentBar != null) leftAccentBar.color = ColorGreen;
            SetTmpTextIfChanged(roleTitleText, ref cachedRoleTitleText,
                GameLocalization.IsEnglish ? "<color=#22C55E>DRONE OPERATOR</color>" : "<color=#22C55E>ĐIỀU KHIỂN DRONE</color>");
            SetTmpTextIfChanged(abilityTitleText, ref cachedAbilityTitleText,
                GameLocalization.IsEnglish ? "<b>RECON DRONE</b>" : "<b>DRONE TRINH SÁT</b>");

            if (droneController == null)
                droneController = DroneController.Instance;

            if (droneController != null)
            {
                float battery = droneController.BatteryPercent;
                bool isFlying = droneController.IsFlightActive;
                bool isRecharging = !isFlying && battery < 1f;
                int pctInt = Mathf.RoundToInt(battery * 100f);

                if (statusDetailText != null)
                {
                    string next;
                    if (isFlying)
                        next = GameLocalization.IsEnglish ? $"<color=#22C55E>DRONE AIRBORNE // BATTERY: {pctInt}%</color>" : $"<color=#22C55E>DRONE ĐANG BAY // PIN: {pctInt}%</color>";
                    else if (isRecharging)
                        next = GameLocalization.IsEnglish ? $"<color=#F59E0B>RECHARGING // {pctInt}%</color>" : $"<color=#F59E0B>ĐANG SẠC // {pctInt}%</color>";
                    else
                        next = GameLocalization.IsEnglish ? "<color=#CBD5E1>Airlock Console [E]: Deploy Drone</color>" : "<color=#CBD5E1>Trạm Khoang Khí Áp [E]: Lái Drone</color>";
                    next += GetTacticalStatusSuffix();
                    SetTmpTextIfChanged(statusDetailText, ref cachedStatusDetailText, next);
                }

                if (cooldownBarTrack != null && !cooldownBarTrack.gameObject.activeSelf) cooldownBarTrack.gameObject.SetActive(true);
                if (cooldownBarFill != null)
                {
                    cooldownBarFill.fillAmount = battery;
                    if (battery > 0.6f)
                        cooldownBarFill.color = ColorGreen;
                    else if (battery > 0.25f)
                        cooldownBarFill.color = ColorAmber;
                    else
                        cooldownBarFill.color = ColorDanger;
                }
            }
            else
            {
                SetTmpTextIfChanged(statusDetailText, ref cachedStatusDetailText,
                    (GameLocalization.IsEnglish ? "<color=#CBD5E1>Airlock Console [E]: Deploy Drone</color>" : "<color=#CBD5E1>Trạm Khoang Khí Áp [E]: Lái Drone</color>") + GetTacticalStatusSuffix());
                if (cooldownBarTrack != null && cooldownBarTrack.gameObject.activeSelf) cooldownBarTrack.gameObject.SetActive(false);
            }
        }

        private string GetTacticalStatusSuffix()
        {
            if (localPlayer == null || localPlayer.IsMonster) return string.Empty;
            if (Time.unscaledTime < nextTacticalCheckTime) return cachedTacticalSuffix;

            nextTacticalCheckTime = Time.unscaledTime + 0.25f;
            var sanityCfg = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            float radius = sanityCfg != null ? sanityCfg.TeammateRadius : 4f;
            float distThresholdSqr = radius * radius;
            bool nearEngineer = false;

            var states = PlayerHealth.ActivePlayers;
            Vector2 selfPos = localPlayer.transform.position;
            for (int i = 0; i < states.Count; i++)
            {
                PlayerHealth ph = states[i];
                if (ph == null || !ph.IsAlive || ph.gameObject == localPlayer.gameObject) continue;
                if (!ph.TryGetComponent(out PlayerController pc) || pc.IsMonster) continue;
                if (((Vector2)pc.transform.position - selfPos).sqrMagnitude <= distThresholdSqr &&
                    pc.TryGetComponent(out PlayerRole pr) &&
                    pr.Role == SurvivorRole.Engineer)
                {
                    nearEngineer = true;
                    break;
                }
            }

            string suffix = string.Empty;
            if (nearEngineer)
            {
                suffix += GameLocalization.IsEnglish
                    ? "  <color=#38BDF8>★ Eng Aura</color>"
                    : "  <color=#38BDF8>★ Aura Kỹ Sư</color>";
            }

            if (localPlayer.TryGetComponent(out PlayerSanityState sanityState))
            {
                float breakTh = sanityCfg != null ? sanityCfg.BreakingThreshold : 15f;
                float distTh = sanityCfg != null ? sanityCfg.DistressedThreshold : 40f;
                if (sanityState.Sanity <= breakTh)
                {
                    suffix += GameLocalization.IsEnglish
                        ? "  <color=#EF4444>⚠ Breaking (+1 step)</color>"
                        : "  <color=#EF4444>⚠ Sụp Đổ (+1 bước)</color>";
                }
                else if (sanityState.Sanity <= distTh)
                {
                    suffix += GameLocalization.IsEnglish
                        ? "  <color=#F59E0B>⚠ Distressed (+1 step)</color>"
                        : "  <color=#F59E0B>⚠ Hoảng Loạn (+1 bước)</color>";
                }
            }

            cachedTacticalSuffix = suffix;
            return suffix;
        }

        // =====================================================================
        // PROCEDURAL DEDICATED CANVAS & HUD BUILDER
        // =====================================================================

        private void EnsureCanvasAndHierarchy()
        {
            if (transform.parent != null)
            {
                transform.SetParent(null, false);
            }

            Canvas canvas = GetComponent<Canvas>();
            if (canvas == null) canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 95;

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (waypointContainer == null)
            {
                GameObject wpObj = new GameObject("Waypoint_Container", typeof(RectTransform));
                wpObj.transform.SetParent(transform, false);
                RectTransform wpRt = wpObj.GetComponent<RectTransform>();
                wpRt.anchorMin = Vector2.zero;
                wpRt.anchorMax = Vector2.one;
                wpRt.offsetMin = Vector2.zero;
                wpRt.offsetMax = Vector2.zero;
                waypointContainer = wpObj.transform;
            }

            BuildRepairProgressPanel();
            BuildRolePanel();
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
        }

        private void BuildRepairProgressPanel()
        {
            if (repairProgressPanel != null) return;
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            repairProgressPanel = new GameObject("Repair_Progress_HUD_Panel");
            repairProgressPanel.transform.SetParent(transform, false);

            repairPanelRect = repairProgressPanel.AddComponent<RectTransform>();
            repairPanelRect.anchorMin = new Vector2(0.5f, 1f);
            repairPanelRect.anchorMax = new Vector2(0.5f, 1f);
            repairPanelRect.pivot = new Vector2(0.5f, 1f);
            repairPanelRect.anchoredPosition = new Vector2(0f, -18f);
            repairPanelRect.sizeDelta = new Vector2(792f, 82f);

            repairProgressPanel.AddComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(repairProgressPanel, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 0f);

            // Top accent line
            GameObject accentObj = new GameObject("Top_Accent");
            accentObj.transform.SetParent(repairProgressPanel.transform, false);
            repairAccentLine = accentObj.AddComponent<Image>();
            repairAccentLine.color = ColorCyan;
            repairAccentLine.raycastTarget = false;
            RectTransform acRt = accentObj.GetComponent<RectTransform>();
            acRt.anchorMin = new Vector2(0f, 1f);
            acRt.anchorMax = new Vector2(1f, 1f);
            acRt.pivot = new Vector2(0.5f, 1f);
            acRt.anchoredPosition = Vector2.zero;
            acRt.offsetMin = new Vector2(8f, -2.5f);
            acRt.offsetMax = new Vector2(-4f, 0f);

            // Counter Label (Left Column)
            GameObject textObj = new GameObject("Repair_Counter_Text");
            textObj.transform.SetParent(repairProgressPanel.transform, false);
            repairCounterText = textObj.AddComponent<TextMeshProUGUI>();
            if (monoFont != null) repairCounterText.font = monoFont;
            repairCounterText.fontSize = 13.5f;
            repairCounterText.alignment = TextAlignmentOptions.MidlineLeft;
            repairCounterText.raycastTarget = false;
            repairCounterText.text = GameLocalization.Text("<b>ĐÃ SỬA CHỮA: 0 / 6</b>", "<b>MACHINES REPAIRED: 0 / 6</b>");
            RectTransform txtRt = textObj.GetComponent<RectTransform>();
            txtRt.anchorMin = new Vector2(0f, 1f);
            txtRt.anchorMax = new Vector2(1f, 1f);
            txtRt.pivot = new Vector2(0.5f, 1f);
            txtRt.offsetMin = new Vector2(16f, -28f);
            txtRt.offsetMax = new Vector2(-216f, -6f);

            // Active Targets List (Left Column)
            GameObject targetsObj = new GameObject("Repair_Targets_Text");
            targetsObj.transform.SetParent(repairProgressPanel.transform, false);
            repairTargetsListText = targetsObj.AddComponent<TextMeshProUGUI>();
            repairTargetsListText.fontSize = 12.2f;
            repairTargetsListText.enableAutoSizing = true;
            repairTargetsListText.fontSizeMin = 10.8f;
            repairTargetsListText.fontSizeMax = 12.2f;
            repairTargetsListText.alignment = TextAlignmentOptions.MidlineLeft;
            repairTargetsListText.raycastTarget = false;
            repairTargetsListText.text = string.Empty;
            RectTransform tgRt = targetsObj.GetComponent<RectTransform>();
            tgRt.anchorMin = new Vector2(0f, 1f);
            tgRt.anchorMax = new Vector2(1f, 1f);
            tgRt.pivot = new Vector2(0.5f, 1f);
            tgRt.offsetMin = new Vector2(16f, -58f);
            tgRt.offsetMax = new Vector2(-216f, -29f);

            // Progress Bar Track (Left Column Bottom)
            GameObject trackObj = new GameObject("Repair_Bar_Track");
            trackObj.transform.SetParent(repairProgressPanel.transform, false);
            trackObj.AddComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyBeveledControl(trackObj, SciFiUiTheme.TrackBg, SciFiUiTheme.BorderSubtle);
            RectTransform trRt = trackObj.GetComponent<RectTransform>();
            trRt.anchorMin = new Vector2(0f, 0f);
            trRt.anchorMax = new Vector2(1f, 0f);
            trRt.pivot = new Vector2(0.5f, 0f);
            trRt.offsetMin = new Vector2(16f, 8f);
            trRt.offsetMax = new Vector2(-216f, 15f);

            // Progress Bar Fill
            GameObject fillObj = new GameObject("Repair_Bar_Fill");
            fillObj.transform.SetParent(trackObj.transform, false);
            repairProgressFill = fillObj.AddComponent<Image>();
            repairProgressFill.sprite = GetSolidWhiteSprite();
            repairProgressFill.type = Image.Type.Filled;
            repairProgressFill.fillMethod = Image.FillMethod.Horizontal;
            repairProgressFill.fillOrigin = (int)Image.OriginHorizontal.Left;
            repairProgressFill.fillAmount = 0f;
            repairProgressFill.color = ColorCyan;
            repairProgressFill.raycastTarget = false;
            RectTransform flRt = fillObj.GetComponent<RectTransform>();
            flRt.anchorMin = Vector2.zero;
            flRt.anchorMax = Vector2.one;
            flRt.sizeDelta = Vector2.zero;

            // Vertical Divider before Clock
            GameObject divObj = new GameObject("Clock_Divider", typeof(RectTransform), typeof(Image));
            divObj.transform.SetParent(repairProgressPanel.transform, false);
            matchClockDivider = divObj.GetComponent<Image>();
            matchClockDivider.color = new Color(0.22f, 0.74f, 0.97f, 0.35f);
            matchClockDivider.raycastTarget = false;
            RectTransform divRt = divObj.GetComponent<RectTransform>();
            divRt.anchorMin = new Vector2(1f, 0f);
            divRt.anchorMax = new Vector2(1f, 1f);
            divRt.pivot = new Vector2(1f, 0.5f);
            divRt.offsetMin = new Vector2(-204f, 9f);
            divRt.offsetMax = new Vector2(-202.5f, -9f);

            // Right Survival Clock Pill
            GameObject clockBox = new GameObject("Match_Clock_Box", typeof(RectTransform), typeof(Image));
            clockBox.transform.SetParent(repairProgressPanel.transform, false);
            matchClockBg = clockBox.GetComponent<Image>();
            matchClockBg.color = new Color(0.03f, 0.08f, 0.14f, 0.75f);
            matchClockBg.raycastTarget = false;
            RectTransform cbRt = clockBox.GetComponent<RectTransform>();
            cbRt.anchorMin = new Vector2(1f, 0f);
            cbRt.anchorMax = new Vector2(1f, 1f);
            cbRt.pivot = new Vector2(1f, 0.5f);
            cbRt.offsetMin = new Vector2(-196f, 7f);
            cbRt.offsetMax = new Vector2(-8f, -7f);

            GameObject clockLblObj = new GameObject("Match_Clock_Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            clockLblObj.transform.SetParent(clockBox.transform, false);
            matchClockLabelText = clockLblObj.GetComponent<TextMeshProUGUI>();
            if (monoFont != null) matchClockLabelText.font = monoFont;
            matchClockLabelText.fontSize = 10.5f;
            matchClockLabelText.fontStyle = FontStyles.Bold;
            matchClockLabelText.alignment = TextAlignmentOptions.Center;
            matchClockLabelText.color = ColorCyan;
            matchClockLabelText.raycastTarget = false;
            RectTransform clRt = clockLblObj.GetComponent<RectTransform>();
            clRt.anchorMin = new Vector2(0f, 1f);
            clRt.anchorMax = new Vector2(1f, 1f);
            clRt.pivot = new Vector2(0.5f, 1f);
            clRt.offsetMin = new Vector2(4f, -22f);
            clRt.offsetMax = new Vector2(-4f, -3f);

            GameObject clockValObj = new GameObject("Match_Clock_Value", typeof(RectTransform), typeof(TextMeshProUGUI));
            clockValObj.transform.SetParent(clockBox.transform, false);
            matchClockValueText = clockValObj.GetComponent<TextMeshProUGUI>();
            if (monoFont != null) matchClockValueText.font = monoFont;
            matchClockValueText.fontSize = 26f;
            matchClockValueText.fontStyle = FontStyles.Bold;
            matchClockValueText.alignment = TextAlignmentOptions.Center;
            matchClockValueText.color = Color.white;
            matchClockValueText.raycastTarget = false;
            RectTransform cvRt = clockValObj.GetComponent<RectTransform>();
            cvRt.anchorMin = new Vector2(0f, 0f);
            cvRt.anchorMax = new Vector2(1f, 1f);
            cvRt.offsetMin = new Vector2(4f, 4f);
            cvRt.offsetMax = new Vector2(-4f, -20f);

            repairProgressPanel.SetActive(false);
        }

        private void RefreshMatchClockDisplay()
        {
            if (matchClockLabelText == null || matchClockValueText == null || GameManager.Instance == null)
            {
                return;
            }

            GameManager gm = GameManager.Instance;
            bool isEvac = gm.IsEvacuating;
            float remaining = isEvac
                ? HUDManager.LatestEvacuationRemainingSeconds
                : gm.MatchRemainingSeconds;
            remaining = Mathf.Max(0f, remaining);

            int tier = isEvac ? 3 : gm.SurvivalEscalationTier;
            bool criticalFlash = isEvac || tier >= 2;
            float pulse = criticalFlash ? (0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * (tier >= 3 ? 9f : 5.5f))) : 1f;

            string lblText;
            Color accentCol;
            if (isEvac)
            {
                lblText = GameLocalization.Text("THOÁT HIỂM KHẨN", "EVACUATE NOW");
                accentCol = new Color(1.0f, 0.24f, 0.28f, 1f);
            }
            else if (tier >= 3)
            {
                lblText = GameLocalization.Text("SẮP SỤP ĐỔ", "COLLAPSE IMMINENT");
                accentCol = new Color(1.0f, 0.22f, 0.24f, 1f);
            }
            else if (tier == 2)
            {
                lblText = GameLocalization.Text("NGUY KỊCH • CUỒNG NỘ", "CRITICAL • FRENZY");
                accentCol = new Color(0.98f, 0.45f, 0.14f, 1f);
            }
            else if (tier == 1)
            {
                lblText = GameLocalization.Text("ĐIỆN CHẬP CHỜN", "POWER UNSTABLE");
                accentCol = ColorAmber;
            }
            else
            {
                lblText = GameLocalization.Text("DƯỠNG KHÍ TRẠM", "LIFE SUPPORT");
                accentCol = ColorCyan;
            }

            int mins = Mathf.FloorToInt(remaining / 60f);
            int secs = Mathf.FloorToInt(remaining % 60f);
            bool showTenths = isEvac || remaining <= 60f;
            int tenths = showTenths ? Mathf.FloorToInt((remaining * 10f) % 10f) : 0;
            string clockStr = showTenths
                ? $"{mins:00}:{secs:00}.{tenths}"
                : $"{mins:00}:{secs:00}";

            if (!string.Equals(lastClockLabel, lblText, StringComparison.Ordinal))
            {
                lastClockLabel = lblText;
                matchClockLabelText.text = lblText;
            }

            matchClockLabelText.color = accentCol;
            if (!string.Equals(lastClockDisplay, clockStr, StringComparison.Ordinal))
            {
                lastClockDisplay = clockStr;
                matchClockValueText.text = clockStr;
            }

            Color valCol = isEvac || tier >= 3
                ? new Color(1f, 0.28f, 0.30f, pulse)
                : (tier == 2 ? new Color(1f, 0.56f, 0.20f, pulse) : (tier == 1 ? new Color(0.99f, 0.80f, 0.32f, 1f) : Color.white));
            if (valCol != lastClockColor)
            {
                lastClockColor = valCol;
                matchClockValueText.color = valCol;
            }

            if (matchClockBg != null)
            {
                matchClockBg.color = criticalFlash
                    ? new Color(0.18f, 0.03f, 0.05f, 0.78f + 0.14f * (pulse - 0.65f))
                    : new Color(0.03f, 0.08f, 0.14f, 0.78f);
            }
            if (matchClockDivider != null)
            {
                matchClockDivider.color = new Color(accentCol.r, accentCol.g, accentCol.b, 0.45f);
            }
            if (repairAccentLine != null)
            {
                repairAccentLine.color = accentCol;
            }

            if (!isEvac && gm.CurrentState == GameSessionState.Gameplay && remaining > 0f && remaining <= 10.2f)
            {
                TheLastSignal.Core.Audio.GameAudioDirector.PlaySurvivalFinalSecondsTick(Mathf.CeilToInt(remaining));
            }
        }

        private void BuildRolePanel()
        {
            if (rolePanel != null) return;
            TMP_FontAsset sharedFont = VietnameseUiFontUtility.GetSharedFont();
            TMP_FontAsset displayFont = VietnameseUiFontUtility.GetDisplayFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            rolePanel = new GameObject("Role_HUD_Panel");
            rolePanel.transform.SetParent(transform, false);

            RectTransform panelRect = rolePanel.AddComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(1f, 0f);
            panelRect.anchorMax = new Vector2(1f, 0f);
            panelRect.pivot = new Vector2(1f, 0f);
            panelRect.anchoredPosition = new Vector2(-24f, 22f);
            panelRect.sizeDelta = new Vector2(400f, 114f);

            rolePanel.AddComponent<Image>().raycastTarget = false;
            SciFiUiTheme.ApplyChamferedCard(rolePanel, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderSubtle, 0f);

            // Left color accent bar
            GameObject accentObj = new GameObject("Accent_Bar");
            accentObj.transform.SetParent(rolePanel.transform, false);
            leftAccentBar = accentObj.AddComponent<Image>();
            leftAccentBar.color = ColorAmber;
            leftAccentBar.raycastTarget = false;
            RectTransform accentRt = accentObj.GetComponent<RectTransform>();
            accentRt.anchorMin = new Vector2(0f, 0f);
            accentRt.anchorMax = new Vector2(0f, 1f);
            accentRt.pivot = new Vector2(0f, 0.5f);
            accentRt.anchoredPosition = Vector2.zero;
            accentRt.offsetMin = new Vector2(0f, 4f);
            accentRt.offsetMax = new Vector2(4f, -8f);

            // Role header
            GameObject roleObj = new GameObject("Role_Title");
            roleObj.transform.SetParent(rolePanel.transform, false);
            roleTitleText = roleObj.AddComponent<TextMeshProUGUI>();
            if (monoFont != null) roleTitleText.font = monoFont;
            roleTitleText.fontSize = 13.5f;
            roleTitleText.fontStyle = FontStyles.Bold;
            roleTitleText.alignment = TextAlignmentOptions.Left;
            roleTitleText.raycastTarget = false;
            RectTransform roleRt = roleObj.GetComponent<RectTransform>();
            roleRt.anchorMin = new Vector2(0f, 1f);
            roleRt.anchorMax = new Vector2(1f, 1f);
            roleRt.pivot = new Vector2(0.5f, 1f);
            roleRt.anchoredPosition = new Vector2(6f, -10f);
            roleRt.sizeDelta = new Vector2(-28f, 20f);

            // Ability headline
            GameObject abilityObj = new GameObject("Ability_Title");
            abilityObj.transform.SetParent(rolePanel.transform, false);
            abilityTitleText = abilityObj.AddComponent<TextMeshProUGUI>();
            if (displayFont != null) abilityTitleText.font = displayFont;
            abilityTitleText.fontSize = 18.5f;
            abilityTitleText.color = SciFiUiTheme.TextPrimary;
            abilityTitleText.alignment = TextAlignmentOptions.Left;
            abilityTitleText.raycastTarget = false;
            RectTransform abRt = abilityObj.GetComponent<RectTransform>();
            abRt.anchorMin = new Vector2(0f, 1f);
            abRt.anchorMax = new Vector2(1f, 1f);
            abRt.pivot = new Vector2(0.5f, 1f);
            abRt.anchoredPosition = new Vector2(6f, -34f);
            abRt.sizeDelta = new Vector2(-28f, 26f);

            // Status / Feedback detail
            GameObject statusObj = new GameObject("Status_Detail");
            statusObj.transform.SetParent(rolePanel.transform, false);
            statusDetailText = statusObj.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset detailFont = sharedFont ?? monoFont;
            if (detailFont != null) statusDetailText.font = detailFont;
            statusDetailText.fontSize = 13f;
            statusDetailText.alignment = TextAlignmentOptions.Left;
            statusDetailText.raycastTarget = false;
            RectTransform stRt = statusObj.GetComponent<RectTransform>();
            stRt.anchorMin = new Vector2(0f, 0f);
            stRt.anchorMax = new Vector2(1f, 0f);
            stRt.pivot = new Vector2(0.5f, 0f);
            stRt.anchoredPosition = new Vector2(6f, 22f);
            stRt.sizeDelta = new Vector2(-28f, 20f);

            // Cooldown charge bar track
            GameObject trackObj = new GameObject("Cooldown_Track");
            trackObj.transform.SetParent(rolePanel.transform, false);
            cooldownBarTrack = trackObj.AddComponent<Image>();
            cooldownBarTrack.raycastTarget = false;
            SciFiUiTheme.ApplyBeveledControl(trackObj, SciFiUiTheme.TrackBg, SciFiUiTheme.BorderSubtle);
            RectTransform trRt = trackObj.GetComponent<RectTransform>();
            trRt.anchorMin = new Vector2(0f, 0f);
            trRt.anchorMax = new Vector2(1f, 0f);
            trRt.pivot = new Vector2(0.5f, 0f);
            trRt.anchoredPosition = new Vector2(5f, 9f);
            trRt.sizeDelta = new Vector2(-28f, 8f);

            // Cooldown fill bar (must assign a sprite for Image.Type.Filled)
            GameObject fillObj = new GameObject("Cooldown_Fill");
            fillObj.transform.SetParent(trackObj.transform, false);
            cooldownBarFill = fillObj.AddComponent<Image>();
            cooldownBarFill.sprite = GetSolidWhiteSprite();
            cooldownBarFill.type = Image.Type.Filled;
            cooldownBarFill.fillMethod = Image.FillMethod.Horizontal;
            cooldownBarFill.fillOrigin = (int)Image.OriginHorizontal.Left;
            cooldownBarFill.fillAmount = 1f;
            cooldownBarFill.color = ColorAmber;
            cooldownBarFill.raycastTarget = false;
            RectTransform flRt = fillObj.GetComponent<RectTransform>();
            flRt.anchorMin = Vector2.zero;
            flRt.anchorMax = Vector2.one;
            flRt.sizeDelta = Vector2.zero;

            rolePanel.SetActive(false);
        }

        private static Sprite GetSolidWhiteSprite()
        {
            if (cachedSolidWhite == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.filterMode = FilterMode.Point;
                tex.SetPixel(0, 0, Color.white);
                tex.SetPixel(0, 1, Color.white);
                tex.SetPixel(1, 0, Color.white);
                tex.SetPixel(1, 1, Color.white);
                tex.Apply();
                cachedSolidWhite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 100f);
            }
            return cachedSolidWhite;
        }

        public static SurvivorRoleHUD GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null) return Instance;

            SurvivorRoleHUD existing = FindAnyObjectByType<SurvivorRoleHUD>(FindObjectsInactive.Include);
            if (existing != null) return existing;

            GameObject go = new GameObject("SurvivorRoleHUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(null, false);
            return go.AddComponent<SurvivorRoleHUD>();
        }
    }
}
