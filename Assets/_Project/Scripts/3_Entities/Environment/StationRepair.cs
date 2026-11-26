using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Core;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Server-authoritative multi-stage repair progression for a TaskLocation.
    /// Manages sequential sub-tasks, persistent progress saving, role-based quotas computed
    /// authoritatively on the server (3 steps for Engineer, 5 steps for Logistics / Drone Operator),
    /// concurrency locking, and automatic lock release if the repairing Survivor becomes Downed/Dead.
    /// </summary>
    [RequireComponent(typeof(TaskLocation))]
    [RequireComponent(typeof(NetworkObject))]
    public class StationRepair : NetworkBehaviour
    {
        [Tooltip("Progress added per [E] interact at repairSpeedMultiplier = 1 (Mechanic/Logistics baseline).")]
        [SerializeField, Range(0.05f, 1f)] private float baseProgressPerInteract = 0.34f;

        [Tooltip("Optional: the room's light zone, switched on when this station completes.")]
        [SerializeField] private RepairStationLightZone lightZone;

        private readonly NetworkVariable<float> progress = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> completed = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> completedSteps = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ulong> activeRepairerClientId = new NetworkVariable<ulong>(
            ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private TaskLocation taskLocation;
        private float offlineProgress;
        private bool offlineCompleted;
        private int offlineCompletedSteps = 0;
        private ulong offlineRepairerId = ulong.MaxValue;
        private int engineerSessionStartSteps = -1;

        // Server-side record of the starting step count per client session (prevents Engineer hand-off spoofing)
        private readonly Dictionary<ulong, int> serverSessionStartSteps = new Dictionary<ulong, int>();
        private bool hasNotifiedCompletion = false;

        public float Progress => IsSpawned ? progress.Value : offlineProgress;
        public bool IsCompleted => IsSpawned ? completed.Value : offlineCompleted;
        public int CompletedSteps => IsSpawned ? completedSteps.Value : offlineCompletedSteps;
        public ulong ActiveRepairerClientId => IsSpawned ? activeRepairerClientId.Value : offlineRepairerId;
        public bool IsLocked => ActiveRepairerClientId != ulong.MaxValue;

        private void Awake()
        {
            taskLocation = GetComponent<TaskLocation>();
        }

        private void Update()
        {
            // Server watchdog: automatically release lock if the currently repairing player gets Downed, Dead, or disconnected
            if (IsSpawned && IsServer && activeRepairerClientId.Value != ulong.MaxValue)
            {
                ulong holderId = activeRepairerClientId.Value;
                if (!TryResolveLivingSurvivorByClientId(holderId, out _))
                {
                    activeRepairerClientId.Value = ulong.MaxValue;
                    serverSessionStartSteps.Remove(holderId);
                    Debug.Log($"<color=orange>[StationRepair]</color> Released repair lock on '{taskLocation.StationDisplayName}' because holder {holderId} is no longer an active living Survivor.");
                }
            }
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            progress.OnValueChanged += HandleProgressChanged;
            completed.OnValueChanged += HandleCompletedChanged;
            completedSteps.OnValueChanged += HandleStepsChanged;

            if (IsServer && NetworkManager != null)
            {
                NetworkManager.OnClientDisconnectCallback += HandleClientDisconnect;
            }

            ApplyCompletionVisual(IsCompleted);
        }

        public override void OnNetworkDespawn()
        {
            progress.OnValueChanged -= HandleProgressChanged;
            completed.OnValueChanged -= HandleCompletedChanged;
            completedSteps.OnValueChanged -= HandleStepsChanged;

            if (IsServer && NetworkManager != null)
            {
                NetworkManager.OnClientDisconnectCallback -= HandleClientDisconnect;
            }

            base.OnNetworkDespawn();
        }

        private void HandleClientDisconnect(ulong clientId)
        {
            if (activeRepairerClientId.Value == clientId)
            {
                activeRepairerClientId.Value = ulong.MaxValue;
            }
            serverSessionStartSteps.Remove(clientId);
        }

        private ulong GetClientId(PlayerController player)
        {
            if (player != null && player.IsSpawned)
            {
                return player.OwnerClientId;
            }
            return 0;
        }

        /// <summary>
        /// Checks whether another survivor is currently working on this station.
        /// </summary>
        public bool IsStationLockedByOther(PlayerController requester, out string reason)
        {
            reason = string.Empty;
            if (IsCompleted) return false;

            ulong myId = GetClientId(requester);
            ulong lockId = ActiveRepairerClientId;

            if (lockId != ulong.MaxValue && lockId != myId)
            {
                reason = "Station is in use by another survivor.";
                return true;
            }
            return false;
        }

        /// <summary>
        /// Claims exclusive repair lock for a living Survivor while interacting with minigames.
        /// Rejects Monsters (The Shade) and Downed/Dead Survivors.
        /// </summary>
        public bool TryClaimRepairLock(PlayerController requester, out string reason)
        {
            reason = string.Empty;
            if (IsCompleted)
            {
                reason = "Station is already repaired.";
                return false;
            }

            if (!IsEligibleLivingSurvivor(requester, out reason))
            {
                return false;
            }

            ulong myId = GetClientId(requester);

            if (IsSpawned)
            {
                if (activeRepairerClientId.Value != ulong.MaxValue && activeRepairerClientId.Value != myId)
                {
                    reason = "Station is currently in use by another survivor.";
                    return false;
                }

                if (IsServer)
                {
                    activeRepairerClientId.Value = myId;
                    serverSessionStartSteps[myId] = completedSteps.Value;
                }
                else
                {
                    ClaimLockRpc();
                }
            }
            else
            {
                if (offlineRepairerId != ulong.MaxValue && offlineRepairerId != myId)
                {
                    reason = "Station is in use.";
                    return false;
                }
                offlineRepairerId = myId;
            }

            // Local prediction tracking for Engineer hand-off UI display
            if (requester.TryGetComponent(out PlayerRole r) && r.Role == SurvivorRole.Engineer)
            {
                engineerSessionStartSteps = CompletedSteps;
            }
            else
            {
                engineerSessionStartSteps = -1;
            }

            return true;
        }

        /// <summary>
        /// Releases exclusive repair lock when player exits, gets Downed, or finishes minigames.
        /// </summary>
        public void ReleaseRepairLock(PlayerController requester)
        {
            ulong myId = GetClientId(requester);
            if (IsSpawned)
            {
                if (IsServer)
                {
                    if (activeRepairerClientId.Value == myId)
                    {
                        activeRepairerClientId.Value = ulong.MaxValue;
                    }
                    serverSessionStartSteps.Remove(myId);
                }
                else
                {
                    ReleaseLockRpc();
                }
            }
            else
            {
                if (offlineRepairerId == myId)
                {
                    offlineRepairerId = ulong.MaxValue;
                }
            }
        }

        /// <summary>
        /// Computes the target number of minigame steps required for this survivor role.
        /// - Engineer: Normally 3 steps. If station was already >= 3 and < 5, requires 1 additional step.
        /// - Drone Operator / Logistics: 5 steps.
        /// </summary>
        public int GetTargetStepsForPlayer(PlayerController player)
        {
            if (player != null && player.TryGetComponent(out PlayerRole r) && r.Role == SurvivorRole.Engineer)
            {
                int current = CompletedSteps;
                if (current >= 3 && current < 5)
                {
                    return current + 1;
                }
                return 3;
            }
            return 5;
        }

        /// <summary>
        /// Advances completed minigames counter and evaluates whether the station is now 100% finished.
        /// In networked mode, the Server authoritatively validates role, life state, range, and lock
        /// ownership, and computes completion itself without trusting client flags.
        /// </summary>
        public bool AdvanceRepairStep(PlayerController player, out bool isStationCompleted)
        {
            isStationCompleted = false;
            if (IsCompleted)
            {
                isStationCompleted = true;
                return true;
            }

            if (!IsEligibleLivingSurvivor(player, out string denyReason))
            {
                Debug.LogWarning($"[StationRepair] Rejected AdvanceRepairStep on '{taskLocation.StationDisplayName}': {denyReason}");
                return false;
            }

            int current = CompletedSteps;
            int next = current + 1;
            bool predictedFinished = EvaluateFinishedForPlayer(player, next, engineerSessionStartSteps);

            if (IsSpawned)
            {
                if (IsServer)
                {
                    int startSteps = serverSessionStartSteps.TryGetValue(GetClientId(player), out int s) ? s : current;
                    bool serverFinished = EvaluateFinishedForPlayer(player, next, startSteps);
                    ServerApplyStep(next, serverFinished);
                    isStationCompleted = serverFinished;
                }
                else
                {
                    // Client only notifies step completion; Server independently verifies role & computes finished!
                    AdvanceStepRpc();
                    isStationCompleted = predictedFinished;
                }
            }
            else
            {
                offlineCompletedSteps = next;
                offlineProgress = predictedFinished ? 1f : Mathf.Clamp01(next / 5f);
                if (predictedFinished)
                {
                    offlineCompleted = true;
                    offlineRepairerId = ulong.MaxValue;
                    ApplyCompletionVisual(true);
                    lightZone?.ServerSetLit(true);
                    NotifyStationCompletedOnce();
                }
                isStationCompleted = predictedFinished;
            }

            return true;
        }

        private static bool EvaluateFinishedForPlayer(PlayerController player, int nextStepCount, int sessionStartSteps)
        {
            bool isEngineer = player != null && player.TryGetComponent(out PlayerRole r) && r.Role == SurvivorRole.Engineer;
            if (isEngineer)
            {
                if (sessionStartSteps >= 3 && sessionStartSteps < 5)
                {
                    return nextStepCount > sessionStartSteps;
                }
                return nextStepCount >= 3;
            }

            return nextStepCount >= 5;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ClaimLockRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (IsCompleted) return;

            if (!TryGetValidatedSender(sender, out _))
            {
                Debug.LogWarning($"[StationRepair] Server rejected ClaimLockRpc from client {sender} on '{taskLocation.StationDisplayName}'.");
                return;
            }

            if (activeRepairerClientId.Value == ulong.MaxValue || activeRepairerClientId.Value == sender)
            {
                activeRepairerClientId.Value = sender;
                serverSessionStartSteps[sender] = completedSteps.Value;
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReleaseLockRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (activeRepairerClientId.Value == sender)
            {
                activeRepairerClientId.Value = ulong.MaxValue;
            }
            serverSessionStartSteps.Remove(sender);
        }

        /// <summary>
        /// Server-authoritative step progression. Never accepts client-supplied step counts or completion flags.
        /// Validates sender is a living Survivor (not Monster, not Downed/Dead), in range, and holds the station lock.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void AdvanceStepRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (IsCompleted) return;

            if (!TryGetValidatedSender(sender, out PlayerController requester))
            {
                Debug.LogWarning($"[StationRepair] Server rejected AdvanceStepRpc from client {sender} on '{taskLocation.StationDisplayName}': invalid state/role/range.");
                return;
            }

            if (activeRepairerClientId.Value != ulong.MaxValue && activeRepairerClientId.Value != sender)
            {
                Debug.LogWarning($"[StationRepair] Server rejected AdvanceStepRpc from client {sender}: lock held by {activeRepairerClientId.Value}.");
                return;
            }

            int current = completedSteps.Value;
            int next = current + 1;
            int startSteps = serverSessionStartSteps.TryGetValue(sender, out int s) ? s : current;
            bool finished = EvaluateFinishedForPlayer(requester, next, startSteps);

            ServerApplyStep(next, finished);
        }

        private void ServerApplyStep(int nextSteps, bool finished)
        {
            completedSteps.Value = nextSteps;
            if (finished || nextSteps >= 5)
            {
                progress.Value = 1f;
                completed.Value = true;
                activeRepairerClientId.Value = ulong.MaxValue;
                serverSessionStartSteps.Clear();
                lightZone?.ServerSetLit(true);
                NotifyStationCompletedOnce();
            }
            else
            {
                progress.Value = Mathf.Clamp01(nextSteps / 5f);
            }
        }

        public void RequestRepair(PlayerController requester)
        {
            if (IsCompleted) return;

            if (!IsEligibleLivingSurvivor(requester, out string reason))
            {
                Debug.LogWarning($"[StationRepair] Rejected RequestRepair on '{taskLocation.StationDisplayName}': {reason}");
                return;
            }

            if (IsSpawned)
            {
                RequestRepairRpc();
            }
            else
            {
                ApplyRepair(requester);
            }
        }

        /// <summary>
        /// Server/Offline-only direct completion hook (e.g. for automated tests). Clients cannot call this remotely.
        /// </summary>
        public void CompleteRepair()
        {
            if (IsCompleted) return;

            if (IsSpawned)
            {
                if (!IsServer)
                {
                    Debug.LogWarning($"[StationRepair] Client attempted server-only CompleteRepair on '{taskLocation.StationDisplayName}'; rejected.");
                    return;
                }

                completedSteps.Value = 5;
                progress.Value = 1f;
                completed.Value = true;
                activeRepairerClientId.Value = ulong.MaxValue;
                serverSessionStartSteps.Clear();
                lightZone?.ServerSetLit(true);
                NotifyStationCompletedOnce();
            }
            else
            {
                offlineCompletedSteps = 5;
                offlineProgress = 1f;
                offlineCompleted = true;
                offlineRepairerId = ulong.MaxValue;
                ApplyCompletionVisual(true);
                lightZone?.ServerSetLit(true);
                NotifyStationCompletedOnce();
            }
        }

        /// <summary>
        /// Resets this station back to broken/unrepaired state for a new match/session restart.
        /// </summary>
        public void ServerResetStation()
        {
            hasNotifiedCompletion = false;
            engineerSessionStartSteps = -1;
            serverSessionStartSteps.Clear();

            if (IsSpawned)
            {
                if (!IsServer) return;
                progress.Value = 0f;
                completed.Value = false;
                completedSteps.Value = 0;
                activeRepairerClientId.Value = ulong.MaxValue;
            }
            else
            {
                offlineProgress = 0f;
                offlineCompleted = false;
                offlineCompletedSteps = 0;
                offlineRepairerId = ulong.MaxValue;
                ApplyCompletionVisual(false);
            }

            lightZone?.ServerSetLit(false);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestRepairRpc(RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (!TryGetValidatedSender(senderId, out PlayerController requester))
            {
                Debug.LogWarning($"[StationRepair] Rejecting RequestRepairRpc on '{taskLocation.StationDisplayName}' from client {senderId}: invalid state/role/range.");
                return;
            }

            ApplyRepair(requester);
        }

        private void ApplyRepair(PlayerController requester)
        {
            if (IsCompleted) return;

            float multiplier = 1f;
            if (requester != null && requester.TryGetComponent(out PlayerRole role) && role.Data != null)
            {
                multiplier = role.Data.repairSpeedMultiplier;
            }

            float newValue = Mathf.Clamp01(Progress + baseProgressPerInteract * multiplier);
            bool nowCompleted = newValue >= 1f;

            if (IsSpawned)
            {
                if (!IsServer) return;

                progress.Value = newValue;
                if (nowCompleted)
                {
                    completedSteps.Value = 5;
                    completed.Value = true;
                    activeRepairerClientId.Value = ulong.MaxValue;
                    serverSessionStartSteps.Clear();
                    lightZone?.ServerSetLit(true);
                    NotifyStationCompletedOnce();
                }
            }
            else
            {
                offlineProgress = newValue;
                offlineCompleted = nowCompleted;
                if (nowCompleted)
                {
                    offlineCompletedSteps = 5;
                    offlineRepairerId = ulong.MaxValue;
                }
                ApplyCompletionVisual(nowCompleted);
                if (nowCompleted)
                {
                    lightZone?.ServerSetLit(true);
                    NotifyStationCompletedOnce();
                }
            }
        }

        private void NotifyStationCompletedOnce()
        {
            if (hasNotifiedCompletion) return;
            hasNotifiedCompletion = true;
            GameManager.Instance?.NotifyMachineRepaired(this);
        }

        private bool TryGetValidatedSender(ulong clientId, out PlayerController requester)
        {
            requester = null;
            if (!TryResolveLivingSurvivorByClientId(clientId, out requester))
            {
                return false;
            }

            return IsSenderInRange(requester);
        }

        private bool TryResolveLivingSurvivorByClientId(ulong clientId, out PlayerController player)
        {
            player = null;
            if (NetworkManager == null || !NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)
                || client.PlayerObject == null)
            {
                return false;
            }

            if (!client.PlayerObject.TryGetComponent(out player))
            {
                return false;
            }

            return IsEligibleLivingSurvivor(player, out _);
        }

        private static bool IsEligibleLivingSurvivor(PlayerController player, out string reason)
        {
            reason = string.Empty;
            if (player == null)
            {
                reason = "Missing player reference.";
                return false;
            }

            if (player.IsMonster)
            {
                reason = "The Shade cannot repair Survivor machines.";
                return false;
            }

            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                reason = "Downed or Dead Survivors cannot repair machines.";
                return false;
            }

            return true;
        }

        private bool IsSenderInRange(PlayerController requester)
        {
            float range = requester.InteractionRange + 1.5f;
            return ((Vector2)requester.transform.position - (Vector2)transform.position).sqrMagnitude <= range * range;
        }

        private void HandleProgressChanged(float previous, float current)
        {
        }

        private void HandleStepsChanged(int previous, int current)
        {
        }

        private void HandleCompletedChanged(bool previous, bool current)
        {
            ApplyCompletionVisual(current);
        }

        private void ApplyCompletionVisual(bool isCompleted)
        {
            if (taskLocation != null)
            {
                taskLocation.SetCompleted(isCompleted);
            }
        }
    }
}
