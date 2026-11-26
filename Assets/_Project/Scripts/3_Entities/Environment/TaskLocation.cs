using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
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

        public string StationId => stationId;
        public string StationDisplayName => stationDisplayName;
        public TaskStationType StationType => stationType;
        public bool IsCompleted => isCompleted;

        public string InteractionPrompt
        {
            get
            {
                if (isCompleted) return $"{stationDisplayName} (Finished)";

                if (TryGetComponent(out StationRepair repair))
                {
                    if (repair.IsLocked)
                    {
                        return $"{stationDisplayName} (In use)";
                    }

                    int steps = repair.CompletedSteps;
                    if (steps > 0)
                    {
                        return $"Repair {stationDisplayName} [Stage {steps}/5]";
                    }
                }
                return $"Interact with {stationDisplayName}";
            }
        }

        public string GetInteractionPrompt() => InteractionPrompt;

        public bool CanInteract(PlayerController player)
        {
            if (isCompleted || player == null) return false;

            // Block The Shade (Monster) and Downed/Dead Survivors from repairing machines (F-06 / DS-02b)
            if (player.IsMonster) return false;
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

        private void Awake()
        {
            if (markerRenderer == null)
            {
                markerRenderer = GetComponentInChildren<SpriteRenderer>();
            }
            EnsureSubTasksPlaylist(forceReshuffle: true);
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
        /// Generates a deterministic non-repeating sequence of 5 minigames for this station.
        /// </summary>
        private void EnsureSubTasksPlaylist(bool forceReshuffle = false)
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

            // Deterministic stable shuffle based on stationId polynomial hash
            int seed = GetStableHash(!string.IsNullOrEmpty(stationId) ? stationId : stationDisplayName);
            System.Random rng = new System.Random(seed);
            for (int i = 0; i < subTasksPlaylist.Count; i++)
            {
                int r = rng.Next(i, subTasksPlaylist.Count);
                (subTasksPlaylist[i], subTasksPlaylist[r]) = (subTasksPlaylist[r], subTasksPlaylist[i]);
            }
        }

        private static int GetStableHash(string str)
        {
            if (string.IsNullOrEmpty(str)) return 42;
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < str.Length; i++)
                {
                    hash = hash * 31 + str[i];
                }
                return Mathf.Abs(hash);
            }
        }

        public void Interact(PlayerController player)
        {
            if (player == null)
            {
                player = PlayerController.Local ?? UnityEngine.Object.FindAnyObjectByType<PlayerController>();
            }

            if (!CanInteract(player)) return;

            Debug.Log($"<color=yellow>[TaskLocation]</color> Player interacted with {stationDisplayName} ({stationId} - {stationType})!");

            if (TryGetComponent(out StationRepair repair))
            {
                if (!repair.TryClaimRepairLock(player, out string lockReason))
                {
                    Debug.LogWarning($"<color=orange>[TaskLocation]</color> Cannot interact: {lockReason}");
                    return;
                }
            }

            if (useMinigame && !isCompleted)
            {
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
                    var gridUI = PowerGridTaskUI.Instance ?? PowerGridTaskUI.GetOrCreateInstance();
                    gridUI?.Open(player, this);
                    openedUI = gridUI;
                    break;

                case TaskMinigameType.IsotopeDecryption:
                    var isoUI = IsotopeTaskUI.Instance ?? IsotopeTaskUI.GetOrCreateInstance();
                    isoUI?.Open(player, this);
                    openedUI = isoUI;
                    break;

                case TaskMinigameType.CipherRingAlignment:
                    var cipherUI = CipherRingTaskUI.Instance ?? CipherRingTaskUI.GetOrCreateInstance();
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

        private void OnDestroy()
        {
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

            if (operatorPlayer != null)
            {
                operatorPlayer.SetControlEnabled(true);
            }

            Debug.Log($"<color=orange>[TaskLocation]</color> Force-closed repair session on '{stationDisplayName}' because operator became {newState}.");
        }

        /// <summary>
        /// Called when any minigame completes. Advances the repair pipeline and either completes the station
        /// or presents the Intermission screen allowing the player to continue or exit and save.
        /// </summary>
        public void OnSubTaskCompleted(PlayerController player, MonoBehaviour currentMinigameUI)
        {
            if (TryGetComponent(out StationRepair repair))
            {
                repair.AdvanceRepairStep(player, out bool isStationCompleted);

                if (isStationCompleted)
                {
                    StopLifeStateMonitor();
                    SetCompleted(true);
                    repair.ReleaseRepairLock(player);
                    CloseMinigame(currentMinigameUI);

                    PlayerController targetPlayer = player != null ? player : PlayerController.Local;
                    if (targetPlayer != null)
                    {
                        targetPlayer.SetControlEnabled(true);
                    }
                    return;
                }

                // Station requires more sub-tasks!
                // Close current minigame UI
                CloseMinigame(currentMinigameUI);

                // Show Intermission screen (keep life-state monitor active across intermission!)
                int current = repair.CompletedSteps;
                int target = repair.GetTargetStepsForPlayer(player);
                TaskMinigameType nextType = subTasksPlaylist[current % subTasksPlaylist.Count];
                string nextName = GetMinigameDisplayName(nextType);

                var intermission = TaskIntermissionUI.Instance ?? TaskIntermissionUI.GetOrCreateInstance();
                if (intermission != null)
                {
                    StartLifeStateMonitor(player, null);
                    intermission.ShowIntermission(player, this, current, target, nextName,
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
                    // Fallback if intermission UI not in scene: proceed directly
                    OpenCurrentSubTask(player);
                }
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
                case TaskMinigameType.WireBridging: return "ELECTRICAL WIRE BRIDGING";
                case TaskMinigameType.ValveBalancing: return "PRESSURE VALVE BALANCING";
                case TaskMinigameType.MemorySequence: return "REACTOR MEMORY CORE KEYPAD";
                case TaskMinigameType.WaveformTuning: return "RADIO WAVEFORM SYNCHRONIZER";
                case TaskMinigameType.TimingCalibration: return "POWER SURGE PULSE CALIBRATION";
                case TaskMinigameType.PowerGridRouting: return "HIGH-VOLTAGE POWER GRID ROUTING";
                case TaskMinigameType.IsotopeDecryption: return "REACTOR ISOTOPE DECRYPTION";
                case TaskMinigameType.CipherRingAlignment: return "CONCENTRIC CIPHER RING ALIGNMENT";
                default: return "SYSTEM MAINTENANCE";
            }
        }

        public void SetCompleted(bool completed)
        {
            isCompleted = completed;
            if (markerRenderer != null)
            {
                markerRenderer.color = completed ? completedColor : activeColor;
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
