using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Core;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Server-authoritative multi-stage repair progression for a TaskLocation.
    /// Manages match-level random station activation (e.g. 6 active out of all stations),
    /// per-match random minigame playlist seeding, sequential sub-tasks, role-based quotas
    /// (3 for Engineer, 5 for Logistics / Drone Operator), and automatic lock release if Downed/Dead.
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

        private readonly NetworkVariable<bool> isActiveForMatch = new NetworkVariable<bool>(
            true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> playlistSeed = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private TaskLocation taskLocation;
        private float offlineProgress;
        private bool offlineCompleted;
        private int offlineCompletedSteps = 0;
        private ulong offlineRepairerId = ulong.MaxValue;
        private bool offlineActiveForMatch = true;
        private int offlinePlaylistSeed = 0;
        private int engineerSessionStartSteps = -1;

        private readonly Dictionary<ulong, int> serverSessionStartSteps = new Dictionary<ulong, int>();
        private bool hasNotifiedCompletion = false;
        private float lastFaultReportTime = -10f;
        private System.Action<bool, int, bool> pendingClientStepCallback;

        public event System.Action<string> OnLockDenied;

        public float Progress => IsSpawned ? progress.Value : offlineProgress;
        public bool IsCompleted => IsSpawned ? completed.Value : offlineCompleted;
        public int CompletedSteps => IsSpawned ? completedSteps.Value : offlineCompletedSteps;
        public ulong ActiveRepairerClientId => IsSpawned ? activeRepairerClientId.Value : offlineRepairerId;
        public bool IsLocked => ActiveRepairerClientId != ulong.MaxValue;
        public bool IsActiveForMatch => IsSpawned ? isActiveForMatch.Value : offlineActiveForMatch;
        public int PlaylistSeed => IsSpawned ? playlistSeed.Value : offlinePlaylistSeed;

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
            isActiveForMatch.OnValueChanged += HandleActiveForMatchChanged;
            playlistSeed.OnValueChanged += HandlePlaylistSeedChanged;

            if (IsServer)
            {
                // Push any match configuration chosen prior to NGO spawn (e.g. from Lobby -> Host transition)
                isActiveForMatch.Value = offlineActiveForMatch;
                if (offlinePlaylistSeed != 0)
                {
                    playlistSeed.Value = offlinePlaylistSeed;
                }

                if (NetworkManager != null)
                {
                    NetworkManager.OnClientDisconnectCallback += HandleClientDisconnect;
                }
            }

            ApplyCompletionVisual(IsCompleted);
            ApplyMatchVisualAndPlaylist(IsActiveForMatch, PlaylistSeed);
        }

        public override void OnNetworkDespawn()
        {
            progress.OnValueChanged -= HandleProgressChanged;
            completed.OnValueChanged -= HandleCompletedChanged;
            completedSteps.OnValueChanged -= HandleStepsChanged;
            isActiveForMatch.OnValueChanged -= HandleActiveForMatchChanged;
            playlistSeed.OnValueChanged -= HandlePlaylistSeedChanged;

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
            if (IsCompleted || !IsActiveForMatch) return false;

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
        /// Rejects inactive stations, Monsters (The Shade), and Downed/Dead Survivors.
        /// </summary>
        public bool TryClaimRepairLock(PlayerController requester, out string reason)
        {
            reason = string.Empty;
            if (!IsActiveForMatch)
            {
                reason = "Station is on standby (not required in this match).";
                return false;
            }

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

            if (requester.TryGetComponent(out PlayerRole r) && RoleAbilityValidator.HasEngineerBonus(r.Role, allowSoloAllRoles: true))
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

        private static int GetBaseQuotaForPlayer(PlayerController player)
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceConfig.Active;
            if (player != null && player.TryGetComponent(out PlayerRole r))
            {
                if (RoleAbilityValidator.HasEngineerBonus(r.Role, allowSoloAllRoles: true))
                {
                    return Mathf.Max(1, cfg.engineerStationSubtasks);
                }
                if (r.Role == SurvivorRole.Logistics)
                {
                    return Mathf.Max(1, cfg.logisticsStationSubtasks);
                }
            }
            return Mathf.Max(1, cfg.droneOperatorStationSubtasks);
        }

        public int GetTargetStepsForPlayer(PlayerController player)
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceConfig.Active;
            int sanityExtraStep = HasSevereSanityPenalty(player) ? Mathf.Max(0, cfg.sanityDistressedExtraSubtasks) : 0;
            int baseQuota = GetBaseQuotaForPlayer(player);
            int standardMaxQuota = Mathf.Max(cfg.droneOperatorStationSubtasks, cfg.logisticsStationSubtasks);

            if (player != null && player.TryGetComponent(out PlayerRole r) && RoleAbilityValidator.HasEngineerBonus(r.Role, allowSoloAllRoles: true))
            {
                int current = CompletedSteps;
                if (current >= baseQuota && current < standardMaxQuota + sanityExtraStep)
                {
                    return current + 1;
                }
                return baseQuota + sanityExtraStep;
            }
            return baseQuota + sanityExtraStep;
        }

        /// <summary>
        /// Advances completed minigames counter and evaluates whether the station is now 100% finished.
        /// </summary>
        public bool AdvanceRepairStep(PlayerController player, out bool isStationCompleted)
        {
            isStationCompleted = false;
            if (!IsActiveForMatch)
            {
                return false;
            }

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
                    player?.RecordMachineRepaired();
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

        public void AdvanceRepairStepAsync(PlayerController player, System.Action<bool, int, bool> onOutcome)
        {
            if (!IsSpawned || IsServer)
            {
                bool ok = AdvanceRepairStep(player, out bool completedNow);
                onOutcome?.Invoke(ok, CompletedSteps, completedNow);
                return;
            }

            if (!IsActiveForMatch)
            {
                onOutcome?.Invoke(false, CompletedSteps, false);
                return;
            }

            if (IsCompleted)
            {
                onOutcome?.Invoke(true, CompletedSteps, true);
                return;
            }

            if (!IsEligibleLivingSurvivor(player, out _))
            {
                onOutcome?.Invoke(false, CompletedSteps, false);
                return;
            }

            pendingClientStepCallback = onOutcome;
            AdvanceStepRpc();
        }

        private static bool HasSevereSanityPenalty(PlayerController player)
        {
            if (player == null || player.IsMonster) return false;
            if (!player.TryGetComponent(out PlayerSanityState sanity)) return false;

            float threshold = GameManager.Instance != null && GameManager.Instance.SanityConfig != null
                ? GameManager.Instance.SanityConfig.DistressedThreshold
                : 40f;
            return sanity.Sanity <= threshold;
        }

        private static float GetSanityActionSpeedMultiplier(PlayerController player)
        {
            if (player == null || player.IsMonster) return 1f;
            if (!player.TryGetComponent(out PlayerSanityState sanity)) return 1f;

            var config = GameManager.Instance != null ? GameManager.Instance.SanityConfig : null;
            if (config != null) return config.GetActionSpeedMultiplier(sanity.Sanity);

            if (sanity.Sanity <= 15f) return 0.65f;
            if (sanity.Sanity <= 40f) return 0.80f;
            return 1f;
        }

        private static bool EvaluateFinishedForPlayer(PlayerController player, int nextStepCount, int sessionStartSteps)
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceConfig.Active;
            int sanityExtraStep = HasSevereSanityPenalty(player) ? Mathf.Max(0, cfg.sanityDistressedExtraSubtasks) : 0;
            int baseQuota = GetBaseQuotaForPlayer(player);
            int standardMaxQuota = Mathf.Max(cfg.droneOperatorStationSubtasks, cfg.logisticsStationSubtasks);

            bool isEngineer = player != null && player.TryGetComponent(out PlayerRole r) && RoleAbilityValidator.HasEngineerBonus(r.Role, allowSoloAllRoles: true);
            if (isEngineer)
            {
                if (sessionStartSteps >= baseQuota && sessionStartSteps < standardMaxQuota + sanityExtraStep)
                {
                    return nextStepCount > sessionStartSteps;
                }
                return nextStepCount >= baseQuota + sanityExtraStep;
            }

            return nextStepCount >= baseQuota + sanityExtraStep;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ClaimLockRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if ((GameManager.Instance != null && !GameManager.Instance.IsPlaying) || IsCompleted || !IsActiveForMatch)
            {
                SendLockDenied(sender, "Station unavailable.");
                return;
            }

            if (!TryGetValidatedSender(sender, out _))
            {
                Debug.LogWarning($"[StationRepair] Server rejected ClaimLockRpc from client {sender} on '{taskLocation.StationDisplayName}'.");
                SendLockDenied(sender, "Out of range or ineligible.");
                return;
            }

            if (activeRepairerClientId.Value == ulong.MaxValue || activeRepairerClientId.Value == sender)
            {
                activeRepairerClientId.Value = sender;
                serverSessionStartSteps[sender] = completedSteps.Value;
            }
            else
            {
                SendLockDenied(sender, "Station is currently in use by another survivor.");
            }
        }

        private void SendLockDenied(ulong clientId, string reason)
        {
            var rpcParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            };
            NotifyLockDeniedClientRpc(reason, rpcParams);
        }

        [ClientRpc]
        private void NotifyLockDeniedClientRpc(string reason, ClientRpcParams rpcParams = default)
        {
            OnLockDenied?.Invoke(reason);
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

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void AdvanceStepRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                SendStepOutcome(sender, false, completedSteps.Value, IsCompleted);
                return;
            }

            if (!IsActiveForMatch)
            {
                SendStepOutcome(sender, false, completedSteps.Value, false);
                return;
            }

            if (IsCompleted)
            {
                SendStepOutcome(sender, true, completedSteps.Value, true);
                return;
            }

            if (!TryGetValidatedSender(sender, out PlayerController requester))
            {
                Debug.LogWarning($"[StationRepair] Server rejected AdvanceStepRpc from client {sender} on '{taskLocation.StationDisplayName}': invalid state/role/range.");
                SendStepOutcome(sender, false, completedSteps.Value, false);
                return;
            }

            if (activeRepairerClientId.Value != ulong.MaxValue && activeRepairerClientId.Value != sender)
            {
                Debug.LogWarning($"[StationRepair] Server rejected AdvanceStepRpc from client {sender}: lock held by {activeRepairerClientId.Value}.");
                SendStepOutcome(sender, false, completedSteps.Value, false);
                return;
            }

            int current = completedSteps.Value;
            int next = current + 1;
            int startSteps = serverSessionStartSteps.TryGetValue(sender, out int s) ? s : current;
            bool finished = EvaluateFinishedForPlayer(requester, next, startSteps);

            if (finished)
            {
                requester?.RecordMachineRepaired();
            }
            ServerApplyStep(next, finished);
            SendStepOutcome(sender, true, completedSteps.Value, IsCompleted);
        }

        private void SendStepOutcome(ulong clientId, bool accepted, int confirmedSteps, bool stationCompleted)
        {
            var rpcParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            };
            NotifyStepOutcomeClientRpc(accepted, confirmedSteps, stationCompleted, rpcParams);
        }

        [ClientRpc]
        private void NotifyStepOutcomeClientRpc(bool accepted, int confirmedSteps, bool stationCompleted, ClientRpcParams rpcParams = default)
        {
            var cb = pendingClientStepCallback;
            pendingClientStepCallback = null;
            cb?.Invoke(accepted, confirmedSteps, stationCompleted);
        }

        private void ServerApplyStep(int nextSteps, bool finished)
        {
            completedSteps.Value = nextSteps;
            if (finished || nextSteps >= 6)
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
            if (IsCompleted || !IsActiveForMatch) return;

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
            if (IsCompleted || !IsActiveForMatch) return;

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
        /// Configures this station for a newly started match: resets all progress,
        /// marks whether it is one of the randomly chosen active repair spots, and assigns a random minigame seed.
        /// </summary>
        public void ServerConfigureForMatch(bool active, int randomSeed)
        {
            hasNotifiedCompletion = false;
            engineerSessionStartSteps = -1;
            serverSessionStartSteps.Clear();
            offlineActiveForMatch = active;
            offlinePlaylistSeed = randomSeed;

            if (IsSpawned)
            {
                if (!IsServer) return;
                progress.Value = 0f;
                completed.Value = false;
                completedSteps.Value = 0;
                activeRepairerClientId.Value = ulong.MaxValue;
                isActiveForMatch.Value = active;
                playlistSeed.Value = randomSeed;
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
            ApplyMatchVisualAndPlaylist(active, randomSeed);
        }

        /// <summary>
        /// Resets this station back to broken/unrepaired state while keeping its current match active flag.
        /// </summary>
        public void ServerResetStation()
        {
            ServerConfigureForMatch(offlineActiveForMatch, offlinePlaylistSeed);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestRepairRpc(RpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (IsCompleted || !IsActiveForMatch) return;

            if (!TryGetValidatedSender(senderId, out PlayerController requester))
            {
                Debug.LogWarning($"[StationRepair] Rejecting RequestRepairRpc on '{taskLocation.StationDisplayName}' from client {senderId}: invalid state/role/range.");
                return;
            }

            ApplyRepair(requester);
        }

        private void ApplyRepair(PlayerController requester)
        {
            if (IsCompleted || !IsActiveForMatch) return;

            float multiplier = 1f;
            if (requester != null && requester.TryGetComponent(out PlayerRole role) && role.Data != null)
            {
                multiplier = role.Data.repairSpeedMultiplier;
            }
            if (RoleAbilityValidator.IsSoloAllRolesActive)
            {
                multiplier = Mathf.Max(multiplier, 1.4f);
            }
            multiplier *= GetSanityActionSpeedMultiplier(requester);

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

        /// <summary>
        /// Broadcasts a minigame malfunction/error noise alert from this station so both AI Shades
        /// (Solo) and human Shade players (Multiplayer) hear and locate the mistake.
        /// </summary>
        public void ReportMinigameFault(PlayerController requester, float radius = 24f)
        {
            float scaledRadius = radius * Mathf.Max(0.1f, TheLastSignal.Core.Backend.GameBalanceConfig.Active.minigameFaultNoiseScale);
            float clampedRadius = Mathf.Clamp(scaledRadius, 4f, 60f);
            Vector2 faultPos = requester != null ? (Vector2)requester.transform.position : (Vector2)transform.position;
            string stationLabel = (taskLocation != null && !string.IsNullOrEmpty(taskLocation.StationDisplayName))
                ? taskLocation.StationDisplayName
                : gameObject.name;

            if (IsSpawned && NetworkManager != null && NetworkManager.IsListening)
            {
                ReportMinigameFaultRpc(faultPos, clampedRadius, stationLabel ?? string.Empty);
            }
            else
            {
                TheLastSignal.Systems.NoiseAlertSystem.EmitMinigameFault(faultPos, clampedRadius, stationLabel);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReportMinigameFaultRpc(Vector2 clientPos, float radius, string stationLabel, RpcParams rpcParams = default)
        {
            if (IsCompleted || !IsActiveForMatch) return;
            if (!TryGetValidatedSender(rpcParams.Receive.SenderClientId, out PlayerController requester)) return;

            if (Time.unscaledTime - lastFaultReportTime < 0.6f) return;
            lastFaultReportTime = Time.unscaledTime;

            Vector2 authPos = requester != null ? (Vector2)requester.transform.position : clientPos;
            string authLabel = (taskLocation != null && !string.IsNullOrEmpty(taskLocation.StationDisplayName))
                ? taskLocation.StationDisplayName
                : (stationLabel ?? string.Empty);
            BroadcastMinigameFaultClientRpc(authPos, Mathf.Clamp(radius, 8f, 40f), authLabel);
        }

        [Rpc(SendTo.Everyone)]
        private void BroadcastMinigameFaultClientRpc(Vector2 worldPos, float radius, string stationLabel)
        {
            TheLastSignal.Systems.NoiseAlertSystem.EmitMinigameFault(worldPos, radius, stationLabel);
        }

        private bool TryGetValidatedSender(ulong clientId, out PlayerController requester)
        {
            requester = null;
            if (!IsActiveForMatch) return false;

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

        private void HandleActiveForMatchChanged(bool previous, bool current)
        {
            ApplyMatchVisualAndPlaylist(current, PlaylistSeed);
        }

        private void HandlePlaylistSeedChanged(int previous, int current)
        {
            ApplyMatchVisualAndPlaylist(IsActiveForMatch, current);
        }

        private void ApplyCompletionVisual(bool isCompleted)
        {
            if (taskLocation != null)
            {
                taskLocation.SetCompleted(isCompleted);
            }
        }

        private void ApplyMatchVisualAndPlaylist(bool active, int seed)
        {
            if (taskLocation != null)
            {
                taskLocation.ApplyMatchConfiguration(active, seed);
            }
        }

        public void ResetRepairState()
        {
            hasNotifiedCompletion = false;
            serverSessionStartSteps.Clear();
            pendingClientStepCallback = null;
            engineerSessionStartSteps = -1;
            offlineProgress = 0f;
            offlineCompleted = false;
            offlineCompletedSteps = 0;
            offlineRepairerId = ulong.MaxValue;

            if (IsSpawned && IsServer)
            {
                progress.Value = 0f;
                completed.Value = false;
                completedSteps.Value = 0;
                activeRepairerClientId.Value = ulong.MaxValue;
            }

            ApplyCompletionVisual(false);
            lightZone?.ServerSetLit(false);
        }
    }
}
