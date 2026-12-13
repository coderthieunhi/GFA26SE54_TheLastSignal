using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI.Tasks;

namespace TheLastSignal.Entities.Environment
{
    public enum TaskMinigameType
    {
        Automatic,
        WireBridging,
        ValveBalancing,
        MemorySequence,
        WaveformTuning,
        TimingCalibration,
        PowerGridRouting,
        IsotopeDecryption,
        CipherRingAlignment
    }
    public enum TaskStationType
    {
        Generator,
        Computer,
        Mechanical,
        ControlPanel,
        Exit
    }

    /// <summary>
    /// Interactive repair station that orchestrates multi-stage minigame sequences.
    /// Manages randomized non-repeating sub-task playlists (5 minigames),
    /// role quotas (3 for Engineer, 5 for Drone Operator / Logistics),
    /// persistent partial progress saving, and seamless intermission transitions.
    /// </summary>
    public class TaskLocation : MonoBehaviour, IInteractable
    {
        [Header("Task Info")]
        [SerializeField] private string stationId = "TASK_01";
        [SerializeField] private string stationDisplayName = "Station";
        [SerializeField] private TaskStationType stationType = TaskStationType.Generator;
        [SerializeField] private bool isCompleted = false;

        [Header("Minigame")]
        [SerializeField] private bool useMinigame = true;
        [SerializeField] private bool forceSpecificMinigame = false;
        [SerializeField] private TaskMinigameType minigameType = TaskMinigameType.Automatic;

        [Header("Multi-Stage Repair Playlist")]
        [SerializeField] private List<TaskMinigameType> subTasksPlaylist = new List<TaskMinigameType>();

        [Header("Feedback")]
        [SerializeField] private SpriteRenderer markerRenderer;
        [SerializeField] private Color activeColor = Color.white;
        [SerializeField] private Color completedColor = new Color(0.3f, 1f, 0.5f, 0.8f);

        private bool isActiveForMatch = true;
        private bool hasStationRepair;
        private GameObject worldIconObject;
        private SpriteRenderer worldIconRenderer;
        private Light2D worldIconLight;

        private static Sprite cachedWrenchSprite;
        private static Sprite cachedCheckSprite;

        public static readonly List<TaskLocation> AllStations = new List<TaskLocation>();

        public string StationId => stationId;
        public string StationDisplayName => stationDisplayName;
        public TaskStationType StationType => stationType;
        public bool IsCompleted => isCompleted;
        public bool IsActiveForMatch => isActiveForMatch;
        public bool HasStationRepair => hasStationRepair;

        public string LocalizedStationName => TheLastSignal.Core.GameLocalization.LocalizeStationName(stationDisplayName);

        public string InteractionPrompt
        {
            get
            {
                if (!isActiveForMatch) return string.Empty;
                string localizedName = LocalizedStationName;
                if (isCompleted) return TheLastSignal.Core.GameLocalization.Text($"{localizedName} (Đã hoàn thành)", $"{localizedName} (Completed)");

                if (TryGetComponent(out StationRepair repair))
                {
                    if (PlayerController.Local != null && PlayerController.Local.IsMonster)
                    {
                        if (repair.CanMonsterSabotage(out float sabCd))
                        {
                            return TheLastSignal.Core.GameLocalization.Text(
                                $"[E] Phá hoại {localizedName} (-1 bước)",
                                $"[E] Sabotage {localizedName} (-1 step)");
                        }
                        if (repair.CompletedSteps > 0 && sabCd > 0.05f)
                        {
                            return TheLastSignal.Core.GameLocalization.Text(
                                $"{localizedName} (Hồi phá hoại {sabCd:0}s)",
                                $"{localizedName} (Sabotage CD {sabCd:0}s)");
                        }
                        return string.Empty;
                    }

                    if (repair.IsLocked)
                    {
                        return TheLastSignal.Core.GameLocalization.Text($"{localizedName} (Đang có người sửa)", $"{localizedName} (In Use)");
                    }

                    int steps = repair.CompletedSteps;
                    if (steps > 0)
                    {
                        int targetSteps = repair.GetTargetStepsForPlayer(PlayerController.Local);
                        return TheLastSignal.Core.GameLocalization.Text($"[E] Sửa {localizedName} [Bước {steps}/{targetSteps}]", $"[E] Repair {localizedName} [Step {steps}/{targetSteps}]");
                    }
                    return TheLastSignal.Core.GameLocalization.Text($"[E] Sửa {localizedName}", $"[E] Repair {localizedName}");
                }
                return TheLastSignal.Core.GameLocalization.Text($"[E] Kiểm Tra {localizedName}", $"[E] Inspect {localizedName}");
            }
        }

        public string GetInteractionPrompt() => InteractionPrompt;

        public bool CanInteract(PlayerController player)
        {
            if (!hasStationRepair || !isActiveForMatch || isCompleted || player == null) return false;

            if (player.IsMonster)
            {
                if (player.TryGetComponent(out PlayerHealth monsterHealth) && !monsterHealth.IsAlive) return false;
                return TryGetComponent(out StationRepair sabRepair) && sabRepair.CanMonsterSabotage(out _);
            }

            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive) return false;
            if (TryGetComponent(out StationRepair repair))
            {
                if (repair.IsStationLockedByOther(player, out _))
                {
                    return false;
                }
            }
            return true;
        }

        private void OnEnable()
        {
            if (!AllStations.Contains(this))
            {
                AllStations.Add(this);
            }
        }

        private void OnDisable()
        {
            AllStations.Remove(this);
            if (pendingCloseCoroutine != null)
            {
                StopCoroutine(pendingCloseCoroutine);
                pendingCloseCoroutine = null;
            }
        }

        private void Awake()
        {
            hasStationRepair = GetComponent<StationRepair>() != null;
            if (markerRenderer == null)
            {
                markerRenderer = GetComponentInChildren<SpriteRenderer>();
            }
            EnsureSubTasksPlaylist(forceReshuffle: true);
            EnsureWorldRepairIcon();
        }

        private void Update()
        {
            UpdateWorldRepairIconVisual();
        }

        private void EnsureWorldRepairIcon()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer || !hasStationRepair || worldIconObject != null)
            {
                return;
            }

            worldIconObject = new GameObject("RepairObjectiveIcon");
            worldIconObject.transform.SetParent(transform, false);
            worldIconObject.transform.localPosition = new Vector3(0f, 0.72f, -0.05f);

            worldIconRenderer = worldIconObject.AddComponent<SpriteRenderer>();
            worldIconRenderer.sprite = GetWrenchIconSprite();
            worldIconRenderer.sortingLayerName = SortingLayer.NameToID("OverheadUI") != 0 ? "OverheadUI" : "Characters";
            worldIconRenderer.sortingOrder = 450;

            worldIconLight = worldIconObject.AddComponent<Light2D>();
            worldIconLight.lightType = Light2D.LightType.Point;
            worldIconLight.color = new Color(1.0f, 0.72f, 0.12f, 1.0f);
            worldIconLight.intensity = 0.55f;
            worldIconLight.pointLightInnerRadius = 0.15f;
            worldIconLight.pointLightOuterRadius = 1.65f;
            worldIconLight.falloffIntensity = 0.75f;

            UpdateWorldRepairIconVisual();
        }

        private void UpdateWorldRepairIconVisual()
        {
            if (worldIconObject == null || GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                return;
            }

            bool shouldShow = hasStationRepair && isActiveForMatch;
            if (worldIconObject.activeSelf != shouldShow)
            {
                worldIconObject.SetActive(shouldShow);
            }

            if (!shouldShow) return;

            if (isCompleted)
            {
                if (worldIconRenderer != null)
                {
                    worldIconRenderer.sprite = GetCheckIconSprite();
                    worldIconRenderer.color = new Color(0.25f, 1.0f, 0.50f, 0.92f);
                }
                worldIconObject.transform.localPosition = new Vector3(0f, 0.64f, -0.05f);
                worldIconObject.transform.localScale = Vector3.one * 0.90f;
                if (worldIconLight != null)
                {
                    worldIconLight.color = new Color(0.20f, 1.0f, 0.45f, 1.0f);
                    worldIconLight.intensity = 0.35f;
                }
            }
            else
            {
                float bob = Mathf.Sin(Time.time * 3.4f) * 0.08f;
                float pulse = 0.94f + 0.08f * Mathf.Sin(Time.time * 4.5f);
                worldIconObject.transform.localPosition = new Vector3(0f, 0.72f + bob, -0.05f);
                worldIconObject.transform.localScale = Vector3.one * pulse;

                if (worldIconRenderer != null)
                {
                    worldIconRenderer.sprite = GetWrenchIconSprite();
                    worldIconRenderer.color = Color.white;
                }
                if (worldIconLight != null)
                {
                    worldIconLight.color = new Color(1.0f, 0.72f, 0.12f, 1.0f);
                    worldIconLight.intensity = 0.45f + 0.22f * Mathf.Sin(Time.time * 4.5f);
                }
            }
        }

        public static Sprite GetWrenchIconSprite()
        {
            if (cachedWrenchSprite != null) return cachedWrenchSprite;

            const int size = 24;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;

            Color clear = new Color(0, 0, 0, 0);
            Color outline = new Color(0.10f, 0.08f, 0.02f, 0.95f);
            Color badgeBg = new Color(0.12f, 0.14f, 0.18f, 0.92f);
            Color amber = new Color(1.0f, 0.76f, 0.10f, 1.0f);
            Color goldHighlight = new Color(1.0f, 0.95f, 0.65f, 1.0f);

            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float manhattan = Mathf.Abs(x - half) + Mathf.Abs(y - half);
                    if (manhattan <= 11.2f && manhattan >= 9.6f)
                    {
                        tex.SetPixel(x, y, amber);
                    }
                    else if (manhattan < 9.6f)
                    {
                        tex.SetPixel(x, y, badgeBg);
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }

            // Crisp diagonal wrench glyph inside badge
            string[] glyph = new string[]
            {
                "............",
                ".......###..",
                "......##.##.",
                "......##....",
                ".....####...",
                "....###.....",
                "...###......",
                "..###.......",
                ".###........",
                ".##.........",
                "..#.........",
                "............"
            };
            int offset = (size - 12) / 2;
            for (int row = 0; row < 12; row++)
            {
                string line = glyph[11 - row];
                for (int col = 0; col < 12; col++)
                {
                    if (line[col] == '#')
                    {
                        int px = offset + col;
                        int py = offset + row;
                        tex.SetPixel(px, py, (row >= 8) ? goldHighlight : amber);
                        if (px > 0 && tex.GetPixel(px - 1, py).a < 0.99f) tex.SetPixel(px - 1, py, outline);
                    }
                }
            }

            tex.Apply();
            cachedWrenchSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 28f);
            return cachedWrenchSprite;
        }

        public static Sprite GetCheckIconSprite()
        {
            if (cachedCheckSprite != null) return cachedCheckSprite;

            const int size = 24;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;

            Color clear = new Color(0, 0, 0, 0);
            Color badgeBg = new Color(0.06f, 0.16f, 0.10f, 0.92f);
            Color green = new Color(0.18f, 0.92f, 0.45f, 1.0f);

            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), new Vector2(half, half));
                    if (dist <= 11f && dist >= 9.2f)
                    {
                        tex.SetPixel(x, y, green);
                    }
                    else if (dist < 9.2f)
                    {
                        tex.SetPixel(x, y, badgeBg);
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }

            string[] glyph = new string[]
            {
                "............",
                "..........#.",
                ".........##.",
                "........##..",
                ".......##...",
                ".#....##....",
                ".##..##.....",
                "..####......",
                "...##.......",
                "............",
                "............",
                "............"
            };
            int offset = (size - 12) / 2;
            for (int row = 0; row < 12; row++)
            {
                string line = glyph[11 - row];
                for (int col = 0; col < 12; col++)
                {
                    if (line[col] == '#')
                    {
                        tex.SetPixel(offset + col, offset + row, green);
                    }
                }
            }

            tex.Apply();
            cachedCheckSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 28f);
            return cachedCheckSprite;
        }

        public void Initialize(string id, string displayName, TaskStationType type)
        {
            stationId = id;
            stationDisplayName = displayName;
            stationType = type;
            isCompleted = false;
            EnsureSubTasksPlaylist(forceReshuffle: true);
        }

        /// <summary>
        /// Applies per-match active state (selected among random active stations) and reshuffles minigames cleanly.
        /// </summary>
        public void ApplyMatchConfiguration(bool active, int randomSeed)
        {
            isActiveForMatch = active;
            if (markerRenderer == null)
            {
                markerRenderer = GetComponentInChildren<SpriteRenderer>();
            }

            if (markerRenderer != null)
            {
                markerRenderer.enabled = active;
                if (active)
                {
                    markerRenderer.color = isCompleted ? completedColor : activeColor;
                }
            }

            if (active && randomSeed != 0)
            {
                EnsureSubTasksPlaylist(forceReshuffle: true, customSeed: randomSeed);
            }
        }

        /// <summary>
        /// Generates a randomized non-repeating sequence across all 8 minigames for this station.
        /// Uses the provided match seed (for multiplayer sync) or a fresh true random seed per session.
        /// </summary>
        private void EnsureSubTasksPlaylist(bool forceReshuffle = false, int? customSeed = null)
        {
            if (!forceReshuffle && subTasksPlaylist != null && subTasksPlaylist.Count >= 8) return;

            subTasksPlaylist = new List<TaskMinigameType>
            {
                TaskMinigameType.WireBridging,
                TaskMinigameType.ValveBalancing,
                TaskMinigameType.MemorySequence,
                TaskMinigameType.WaveformTuning,
                TaskMinigameType.TimingCalibration,
                TaskMinigameType.PowerGridRouting,
                TaskMinigameType.IsotopeDecryption,
                TaskMinigameType.CipherRingAlignment
            };

            int seed = (customSeed.HasValue && customSeed.Value != 0)
                ? customSeed.Value
                : unchecked(System.Environment.TickCount ^ Guid.NewGuid().GetHashCode());

            System.Random rng = new System.Random(seed);
            for (int i = 0; i < subTasksPlaylist.Count; i++)
            {
                int r = rng.Next(i, subTasksPlaylist.Count);
                (subTasksPlaylist[i], subTasksPlaylist[r]) = (subTasksPlaylist[r], subTasksPlaylist[i]);
            }
        }

        public void Interact(PlayerController player)
        {
            if (player == null)
            {
                player = PlayerController.Local ?? UnityEngine.Object.FindAnyObjectByType<PlayerController>();
            }

            if (!CanInteract(player)) return;

            if (player.IsMonster)
            {
                if (TryGetComponent(out StationRepair sabRepair))
                {
                    sabRepair.RequestMonsterSabotage(player);
                }
                return;
            }

            Debug.Log($"<color=yellow>[TaskLocation]</color> Player interacted with {stationDisplayName} ({stationId} - {stationType})!");

            if (TryGetComponent(out StationRepair repair))
            {
                BindLockDeniedHandler(repair);
                if (!repair.TryClaimRepairLock(player, out string lockReason))
                {
                    Debug.LogWarning($"<color=orange>[TaskLocation]</color> Cannot interact: {lockReason}");
                    GameAudioDirector.PlayStationInteract(false);
                    return;
                }
            }

            if (useMinigame && !isCompleted)
            {
                GameAudioDirector.PlayStationInteract(true);
                OpenCurrentSubTask(player);
                return;
            }

            // Fallback: non-minigame direct repair
            if (TryGetComponent(out StationRepair directRepair))
            {
                directRepair.RequestRepair(player);
            }
        }

        public void Interact(GameObject player)
        {
            PlayerController pc = null;
            if (player != null)
            {
                pc = player.GetComponent<PlayerController>() ?? player.GetComponentInParent<PlayerController>();
            }
            if (pc == null)
            {
                pc = PlayerController.Local ?? UnityEngine.Object.FindAnyObjectByType<PlayerController>();
            }
            Interact(pc);
        }

        /// <summary>
        /// Resolves the current sub-task minigame type based on playlist and completed steps.
        /// Guaranteed to rotate across all 5 minigames for all task locations unless explicitly forced.
        /// </summary>
        public TaskMinigameType GetCurrentSubTaskType()
        {
            if (forceSpecificMinigame && minigameType != TaskMinigameType.Automatic)
            {
                return minigameType;
            }

            EnsureSubTasksPlaylist();
            int currentStep = 0;
            if (TryGetComponent(out StationRepair repair))
            {
                currentStep = repair.CompletedSteps;
            }

            if (subTasksPlaylist == null || subTasksPlaylist.Count == 0)
            {
                EnsureSubTasksPlaylist(forceReshuffle: true);
            }

            return subTasksPlaylist[currentStep % subTasksPlaylist.Count];
        }

        private PlayerController monitoredPlayer;
        private PlayerHealth monitoredHealth;
        private MonoBehaviour activeOpenMinigameUI;
        private StationRepair subscribedRepairLock;

        private void BindLockDeniedHandler(StationRepair repair)
        {
            if (subscribedRepairLock == repair) return;
            UnbindLockDeniedHandler();
            subscribedRepairLock = repair;
            if (subscribedRepairLock != null)
            {
                subscribedRepairLock.OnLockDenied += HandleRepairLockDenied;
            }
        }

        private void UnbindLockDeniedHandler()
        {
            if (subscribedRepairLock != null)
            {
                subscribedRepairLock.OnLockDenied -= HandleRepairLockDenied;
                subscribedRepairLock = null;
            }
        }

        private void HandleRepairLockDenied(string reason)
        {
            PlayerController operatorPlayer = monitoredPlayer;
            MonoBehaviour uiToClose = activeOpenMinigameUI;
            StopLifeStateMonitor();

            if (uiToClose != null)
            {
                CloseMinigame(uiToClose);
            }
            if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen)
            {
                TaskIntermissionUI.Instance.TriggerExit();
            }
            if (operatorPlayer != null && (Core.GameManager.Instance == null || Core.GameManager.Instance.IsPlaying))
            {
                operatorPlayer.SetControlEnabled(true);
            }
            TheLastSignal.Core.Audio.GameAudioDirector.PlayStationInteract(false);
            string toast = reason switch
            {
                "unavailable" => TheLastSignal.Core.GameLocalization.Text("Trạm này hiện không khả dụng!", "Station is unavailable."),
                "out_of_range" => TheLastSignal.Core.GameLocalization.Text("Bạn đứng quá xa hoặc không thể sửa trạm lúc này!", "Too far away or unable to repair right now."),
                _ => TheLastSignal.Core.GameLocalization.Text("Trạm đang có người khác sửa!", "Station is currently occupied!")
            };
            TheLastSignal.UI.HUDManager.ShowToast(toast, new Color(1f, 0.55f, 0.2f, 1f), 2.5f);
        }

        /// <summary>
        /// Opens the appropriate minigame for the current sub-task and monitors the Survivor's health
        /// so the minigame automatically closes and releases locks if the Survivor becomes Downed/Dead.
        /// </summary>
        public void OpenCurrentSubTask(PlayerController player)
        {
            if (player == null || player.IsMonster) return;
            if (player.TryGetComponent(out PlayerHealth h) && !h.IsAlive) return;

            TaskMinigameType activeType = GetCurrentSubTaskType();
            MonoBehaviour openedUI = null;

            switch (activeType)
            {
                case TaskMinigameType.TimingCalibration:
                    var calibUI = CalibrationTaskUI.Instance ?? CalibrationTaskUI.GetOrCreateInstance();
                    calibUI?.Open(player, this);
                    openedUI = calibUI;
                    break;

                case TaskMinigameType.WaveformTuning:
                    var waveUI = WaveformTaskUI.Instance ?? WaveformTaskUI.GetOrCreateInstance();
                    waveUI?.Open(player, this);
                    openedUI = waveUI;
                    break;

                case TaskMinigameType.MemorySequence:
                    var memUI = MemoryTaskUI.Instance ?? MemoryTaskUI.GetOrCreateInstance();
                    memUI?.Open(player, this);
                    openedUI = memUI;
                    break;

                case TaskMinigameType.ValveBalancing:
                    var valveUI = ValveTaskUI.Instance ?? ValveTaskUI.GetOrCreateInstance();
                    valveUI?.Open(player, this);
                    openedUI = valveUI;
                    break;

                case TaskMinigameType.PowerGridRouting:
                    var gridUI = PowerGridTaskUI.GetOrCreateInstance();
                    gridUI?.Open(player, this);
                    openedUI = gridUI;
                    break;

                case TaskMinigameType.IsotopeDecryption:
                    var isoUI = IsotopeTaskUI.GetOrCreateInstance();
                    isoUI?.Open(player, this);
                    openedUI = isoUI;
                    break;

                case TaskMinigameType.CipherRingAlignment:
                    var cipherUI = CipherRingTaskUI.GetOrCreateInstance();
                    cipherUI?.Open(player, this);
                    openedUI = cipherUI;
                    break;

                case TaskMinigameType.WireBridging:
                default:
                    var wireUI = WireTaskUI.Instance ?? WireTaskUI.GetOrCreateInstance();
                    wireUI?.Open(player, this);
                    openedUI = wireUI;
                    break;
            }

            StartLifeStateMonitor(player, openedUI);
        }

        private void StartLifeStateMonitor(PlayerController player, MonoBehaviour minigameUI)
        {
            StopLifeStateMonitor();
            monitoredPlayer = player;
            activeOpenMinigameUI = minigameUI;

            if (player != null && player.TryGetComponent(out PlayerHealth health))
            {
                monitoredHealth = health;
                monitoredHealth.OnLifeStateChanged += HandleOperatorLifeStateChanged;
            }
        }

        private void StopLifeStateMonitor()
        {
            if (monitoredHealth != null)
            {
                monitoredHealth.OnLifeStateChanged -= HandleOperatorLifeStateChanged;
                monitoredHealth = null;
            }
            monitoredPlayer = null;
            activeOpenMinigameUI = null;
        }

        public void NotifyMinigameClosed()
        {
            StopLifeStateMonitor();
            if (TryGetComponent(out StationRepair repair))
            {
                repair.CancelPendingClientStepCallback();
            }
        }

        private void OnDestroy()
        {
            UnbindLockDeniedHandler();
            StopLifeStateMonitor();
        }

        private void HandleOperatorLifeStateChanged(PlayerLifeState newState)
        {
            if (newState == PlayerLifeState.Alive) return;

            // Survivor was struck Downed or Dead while repairing — immediately close UI and release station lock
            PlayerController operatorPlayer = monitoredPlayer;
            MonoBehaviour uiToClose = activeOpenMinigameUI;
            StopLifeStateMonitor();

            if (uiToClose != null)
            {
                CloseMinigame(uiToClose);
            }

            if (TaskIntermissionUI.Instance != null && TaskIntermissionUI.Instance.IsOpen)
            {
                TaskIntermissionUI.Instance.TriggerExit();
            }

            if (TryGetComponent(out StationRepair repair) && operatorPlayer != null)
            {
                repair.ReleaseRepairLock(operatorPlayer);
            }

            bool canRestoreControl = newState == PlayerLifeState.Downed &&
                (TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying) &&
                !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible &&
                !TheLastSignal.Entities.Drone.DroneController.IsLocalOperatorFlying;

            if (operatorPlayer != null && canRestoreControl)
            {
                operatorPlayer.SetControlEnabled(true);
            }

            Debug.Log($"<color=orange>[TaskLocation]</color> Force-closed repair session on '{stationDisplayName}' because operator became {newState}.");
        }

        private Coroutine pendingCloseCoroutine;

        /// <summary>
        /// Emits a localized (and networked in multiplayer) acoustic fault alert so The Shade
        /// (AI or human player) hears the error and can pinpoint the station's location.
        /// </summary>
        public void ReportMinigameFault(PlayerController player, float hearingRadius = 24f)
        {
            if (TryGetComponent(out StationRepair repair))
            {
                repair.ReportMinigameFault(player, hearingRadius);
            }
            else
            {
                Vector2 faultPos = player != null ? (Vector2)player.transform.position : (Vector2)transform.position;
                TheLastSignal.Systems.NoiseAlertSystem.EmitMinigameFault(faultPos, hearingRadius, stationDisplayName);
            }
        }

        /// <summary>
        /// Called when any minigame completes. Advances the repair pipeline and either completes the station
        /// or presents the Intermission screen allowing the player to continue or exit and save.
        /// </summary>
        public void OnSubTaskCompleted(PlayerController player, MonoBehaviour currentMinigameUI)
        {
            if (TryGetComponent(out StationRepair repair))
            {
                repair.AdvanceRepairStepAsync(player, (accepted, currentSteps, isStationCompleted) =>
                {
                    if (!accepted)
                    {
                        StopLifeStateMonitor();
                        repair.ReleaseRepairLock(player);
                        CloseMinigame(currentMinigameUI);
                        PlayerController target = player != null ? player : PlayerController.Local;
                        if (target != null &&
                            (!target.TryGetComponent(out PlayerHealth th) || th.IsAlive) &&
                            (Core.GameManager.Instance == null || Core.GameManager.Instance.IsPlaying) &&
                            !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                            !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible)
                        {
                            target.SetControlEnabled(true);
                        }
                        return;
                    }

                    if (isStationCompleted)
                    {
                        StopLifeStateMonitor();
                        SetCompleted(true);
                        repair.ReleaseRepairLock(player);
                        CloseMinigame(currentMinigameUI);

                        PlayerController targetPlayer = player != null ? player : PlayerController.Local;
                        if (targetPlayer != null &&
                            (!targetPlayer.TryGetComponent(out PlayerHealth th2) || th2.IsAlive) &&
                            (TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying) &&
                            !TheLastSignal.UI.PauseMenuUI.IsPaused &&
                            !TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible)
                        {
                            targetPlayer.SetControlEnabled(true);
                        }
                        return;
                    }

                    // Abort async intermission if player cancelled, wandered away, paused, died, or match ended during RTT
                    if (player == null ||
                        (player.TryGetComponent(out PlayerHealth opHealth) && !opHealth.IsAlive) ||
                        (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying) ||
                        TheLastSignal.UI.PauseMenuUI.IsPaused ||
                        TheLastSignal.UI.RoomLobbyUI.IsLobbyVisible ||
                        Vector2.Distance(player.transform.position, transform.position) > 3.5f)
                    {
                        StopLifeStateMonitor();
                        repair.ReleaseRepairLock(player);
                        CloseMinigame(currentMinigameUI);
                        return;
                    }

                    // Station requires more sub-tasks!
                    CloseMinigame(currentMinigameUI);

                    int current = Mathf.Max(currentSteps, repair.CompletedSteps);
                    int targetQuota = repair.GetTargetStepsForPlayer(player);
                    EnsureSubTasksPlaylist();
                    TaskMinigameType nextType = subTasksPlaylist[current % subTasksPlaylist.Count];
                    string nextName = GetMinigameDisplayName(nextType);

                    var intermission = TaskIntermissionUI.Instance ?? TaskIntermissionUI.GetOrCreateInstance();
                    if (intermission != null)
                    {
                        StartLifeStateMonitor(player, null);
                        intermission.ShowIntermission(player, this, current, targetQuota, nextName,
                            onContinue: () =>
                            {
                                OpenCurrentSubTask(player);
                            },
                            onExit: () =>
                            {
                                StopLifeStateMonitor();
                                repair.ReleaseRepairLock(player);
                            });
                    }
                    else
                    {
                        OpenCurrentSubTask(player);
                    }
                });
            }
            else
            {
                SetCompleted(true);
                CloseMinigame(currentMinigameUI);
                if (player != null) player.SetControlEnabled(true);
            }
        }

        /// <summary>
        /// Helper to close any minigame UI instance.
        /// </summary>
        public void CloseMinigame(MonoBehaviour minigameUI)
        {
            if (minigameUI is WireTaskUI wire) wire.CloseMinigame();
            else if (minigameUI is ValveTaskUI valve) valve.CloseMinigame();
            else if (minigameUI is MemoryTaskUI mem) mem.CloseMinigame();
            else if (minigameUI is WaveformTaskUI wave) wave.CloseMinigame();
            else if (minigameUI is CalibrationTaskUI calib) calib.CloseMinigame();
            else if (minigameUI is PowerGridTaskUI grid) grid.CloseMinigame();
            else if (minigameUI is IsotopeTaskUI iso) iso.CloseMinigame();
            else if (minigameUI is CipherRingTaskUI cipher) cipher.CloseMinigame();
        }

        public string GetMinigameDisplayName(TaskMinigameType type)
        {
            switch (type)
            {
                case TaskMinigameType.WireBridging:
                    return TheLastSignal.Core.GameLocalization.Text("ĐẤU NỐI MẠCH ĐIỆN", "WIRE BRIDGING");
                case TaskMinigameType.ValveBalancing:
                    return TheLastSignal.Core.GameLocalization.Text("ĐIỀU CHỈNH ÁP SUẤT VAN", "PRESSURE REGULATOR");
                case TaskMinigameType.MemorySequence:
                    return TheLastSignal.Core.GameLocalization.Text("GHI NHỚ MÃ LÒ PHẢN ỨNG", "REACTOR MEMORY CORE");
                case TaskMinigameType.WaveformTuning:
                    return TheLastSignal.Core.GameLocalization.Text("ĐỒNG BỘ SÓNG RADIO", "RADIO WAVEFORM TUNING");
                case TaskMinigameType.TimingCalibration:
                    return TheLastSignal.Core.GameLocalization.Text("HIỆU CHUẨN XUNG ĐIỆN", "POWER PULSE CALIBRATION");
                case TaskMinigameType.PowerGridRouting:
                    return TheLastSignal.Core.GameLocalization.Text("ĐỊNH TUYẾN LƯỚI ĐIỆN", "POWER GRID ROUTING");
                case TaskMinigameType.IsotopeDecryption:
                    return TheLastSignal.Core.GameLocalization.Text("GIẢI MÃ ĐỒNG VỊ LÒ PHẢN ỨNG", "REACTOR ISOTOPE DECRYPTION");
                case TaskMinigameType.CipherRingAlignment:
                    return TheLastSignal.Core.GameLocalization.Text("CĂN CHỈNH VÒNG MẬT MÃ", "CIPHER RING ALIGNMENT");
                default:
                    return TheLastSignal.Core.GameLocalization.Text("BẢO TRÌ HỆ THỐNG", "SYSTEM MAINTENANCE");
            }
        }

        public void SetCompleted(bool completed)
        {
            bool wasCompleted = isCompleted;
            isCompleted = completed;
            if (markerRenderer != null)
            {
                markerRenderer.enabled = isActiveForMatch;
                markerRenderer.color = completed ? completedColor : activeColor;
            }
            if (completed && !wasCompleted)
            {
                GameAudioDirector.PlayStationRestored(transform.position);
            }
        }

        public void ResetTask()
        {
            if (pendingCloseCoroutine != null)
            {
                StopCoroutine(pendingCloseCoroutine);
                pendingCloseCoroutine = null;
            }
            SetCompleted(false);
            if (TryGetComponent(out StationRepair repair))
            {
                repair.ResetRepairState();
            }
        }

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            Color gizmoColor;
            switch (stationType)
            {
                case TaskStationType.Generator: gizmoColor = new Color(1f, 0.8f, 0.1f, 0.85f); break; // Yellow
                case TaskStationType.Computer: gizmoColor = new Color(0.2f, 0.8f, 1f, 0.85f); break;   // Cyan
                case TaskStationType.Mechanical: gizmoColor = new Color(0.9f, 0.5f, 0.2f, 0.85f); break; // Orange
                case TaskStationType.ControlPanel: gizmoColor = new Color(0.9f, 0.2f, 0.3f, 0.85f); break; // Red
                case TaskStationType.Exit: gizmoColor = new Color(0.2f, 1f, 0.4f, 0.85f); break;       // Green
                default: gizmoColor = Color.white; break;
            }

            Gizmos.color = gizmoColor;
            Gizmos.DrawWireCube(transform.position, new Vector3(1f, 1f, 0.1f));

            UnityEditor.Handles.Label(transform.position + Vector3.up * 0.7f, $"[{stationType}] {stationDisplayName}");
        }
#endif
    }
}
