using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Systems.Monster;
using TheLastSignal.Systems.Objectives;
using TheLastSignal.Core.EventBus;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Core
{
    /// <summary>
    /// The only class allowed to touch both the 2_Systems/ (Pure C#) layer and the Netcode layer. Holds
    /// every NetworkVariable in the project and bridges Host-side system state to replicated state that
    /// clients can read, and to EventChannelSO events that clients can subscribe to. Per
    /// ARCHITECTURE_RULES.md Rule 1, all writes to these NetworkVariables happen only when IsServer is true.
    ///
    /// ==================== Story 3.5 — Host-Authoritative States ====================
    /// Exactly four kinds of gameplay state are now Host-owned. All are read-everyone/write-server:
    ///   1. Session Phase        -> networkSessionState (GameSessionState: GameStart..GameOver).
    ///      Set only via GameManager.SetState() on the Host; clients mirror it via
    ///      GameManager.ApplyReplicatedSessionState(), never write it themselves.
    ///   2. Door Open/Closed     -> owned PER-DOOR by DoorController's own NetworkVariable&lt;DoorState&gt;,
    ///      NOT here — 12 independent doors can't share one singleton NetworkVariable. See DoorController.cs.
    ///   3. Reactor Activated    -> networkReactorActivated (bool). Set only via RequestActivateReactorRpc
    ///      after Host-side validation (not already activated, session is in Gameplay phase, requesting
    ///      player is actually in range).
    ///   4. Objective Phase + Evacuation Countdown -> networkObjectivePhase/networkObjectiveStatus (the
    ///      2-phase objective from SimpleObjectiveSystem) and networkEvacuationSeconds (ticked only by
    ///      the Host's GameManager.Update(), never by a client).
    /// A client requests a change via ServerRpc; the Host validates and writes the NetworkVariable; every
    /// peer (Host included) reacts only through the NetworkVariable's OnValueChanged callback — never by
    /// mutating local state directly. See ARCHITECTURE_RULES.md Rule 2/3.
    ///
    /// OUT OF SCOPE for Story 3.5 (left as TODOs, not attempted):
    ///   // TODO: Task Ticket System synchronization not yet implemented.
    ///   // TODO: Enemy (The Shade) state synchronization not yet implemented.
    ///   // TODO: Inventory/Pin item synchronization not yet implemented.
    /// =================================================================================
    /// </summary>
    public class NetworkGameState : NetworkBehaviour
    {
        /// <summary>Local-process singleton, mirroring GameManager's own convention. Set on spawn.</summary>
        public static NetworkGameState Instance { get; private set; }

        [SerializeField] private FloatEventChannelSO onSanityChanged;
        [SerializeField] private MonsterStateEventChannelSO onMonsterStateChanged;

        // Pre-existing Story 1 scaffold state — unrelated to Story 3.5, still TODO.
        private readonly NetworkVariable<float> sanity = new NetworkVariable<float>();
        private readonly NetworkVariable<MonsterState> monsterState = new NetworkVariable<MonsterState>();

        // ---- Story 3.5: Host-authoritative gameplay state ----
        private readonly NetworkVariable<GameSessionState> networkSessionState = new NetworkVariable<GameSessionState>(
            GameSessionState.GameStart, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> networkReactorActivated = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> networkObjectivePhase = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ObjectiveStatus> networkObjectiveStatus = new NetworkVariable<ObjectiveStatus>(
            ObjectiveStatus.NotStarted, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> networkEvacuationSeconds = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> networkRepairedMachines = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> networkRequiredRepairs = new NetworkVariable<int>(
            6, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> networkMatchGeneration = new NetworkVariable<int>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> networkMatchDurationSeconds = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> networkMatchRemainingSeconds = new NetworkVariable<float>(
            480f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> networkMatchTimeLimitSeconds = new NetworkVariable<float>(
            480f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> networkStationCollapsed = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public struct ReplicatedEndMatchEntry
        {
            public int SlotIndex;
            public ulong ClientId;
            public string RoleCode;
            public string StatusCode;
            public bool IsMonster;
            public int Score;
            public bool IsMvp;
            public string AwardCode;
            public int MetricA;
            public int MetricB;
            public int MetricC;
            public int DownedCount;
            public bool ActivatedReactor;
            public string Grade;
        }

        private readonly List<ReplicatedEndMatchEntry> latestEndMatchRoster = new List<ReplicatedEndMatchEntry>();
        private ReactorCoreConsole reactorConsoleCache;
        private float nextEvacNetSyncTime;
        private float lastReplicatedEvacSeconds = -1f;
        private float nextMatchCountdownNetSyncTime;
        private float lastReplicatedMatchRemainingSeconds = -1f;

        public int RepairedMachinesCount => networkRepairedMachines.Value;
        public int RequiredRepairs => networkRequiredRepairs.Value;
        public float MatchDurationSeconds => networkMatchDurationSeconds.Value;
        public float MatchRemainingSeconds => networkMatchRemainingSeconds.Value;
        public float MatchTimeLimitSeconds => Mathf.Max(1f, networkMatchTimeLimitSeconds.Value);
        public bool IsStationCollapsed => networkStationCollapsed.Value;
        public bool IsReactorActivated => networkReactorActivated.Value;
        public IReadOnlyList<ReplicatedEndMatchEntry> LatestEndMatchRoster => latestEndMatchRoster;
        public event Action<int, int> OnRepairProgressChanged;

        public override void OnNetworkSpawn()
        {
            Instance = this;

            // TODO: subscribe to sanity.OnValueChanged / monsterState.OnValueChanged to raise the
            // matching EventChannelSO on every peer (Host included) when replicated values change.
            // TODO: Enemy (The Shade) state synchronization not yet implemented.

            networkSessionState.OnValueChanged += HandleSessionStateChanged;
            networkReactorActivated.OnValueChanged += HandleReactorActivatedChanged;
            networkObjectivePhase.OnValueChanged += HandleObjectiveChanged;
            networkObjectiveStatus.OnValueChanged += HandleObjectiveChanged;
            networkEvacuationSeconds.OnValueChanged += HandleEvacuationSecondsChanged;
            networkRepairedMachines.OnValueChanged += HandleRepairProgressChanged;
            networkRequiredRepairs.OnValueChanged += HandleRepairProgressChanged;
            networkMatchGeneration.OnValueChanged += HandleMatchGenerationChanged;
            networkMatchRemainingSeconds.OnValueChanged += HandleMatchRemainingSecondsChanged;
            networkMatchTimeLimitSeconds.OnValueChanged += HandleMatchTimeLimitChanged;

            if (IsServer)
            {
                if (GameManager.Instance != null)
                {
                    ServerSetSessionState(GameManager.Instance.CurrentState);
                    ServerSetRepairProgress(GameManager.Instance.RepairedMachinesCount, GameManager.Instance.RequiredRepairs);
                    ServerSetMatchCountdown(GameManager.Instance.MatchRemainingSeconds, GameManager.Instance.MatchTimeLimitSeconds, force: true);
                    if (GameManager.Instance.CurrentObjective.Status != ObjectiveStatus.NotStarted)
                    {
                        int phase = GameManager.Instance.IsEvacuating ? 1 : 0;
                        ServerSetObjective(phase, GameManager.Instance.CurrentObjective.Status);
                    }
                }
            }
            else
            {
                // Late-join / non-Host safety net: apply whatever the Host has already replicated right
                // now, in case a NetworkVariable's already-synced initial value doesn't itself raise
                // OnValueChanged on this peer.
                GameManager.Instance?.ApplyMatchResetFromNetwork();
                GameManager.Instance?.ApplyReplicatedSessionState(networkSessionState.Value);
                GameManager.Instance?.ApplyReplicatedObjective(networkObjectivePhase.Value, networkObjectiveStatus.Value);
                GameManager.Instance?.ApplyReplicatedEvacuationSeconds(networkEvacuationSeconds.Value);
                GameManager.Instance?.ApplyReplicatedRepairProgress(networkRepairedMachines.Value, networkRequiredRepairs.Value);
                GameManager.Instance?.ApplyReplicatedMatchCountdown(networkMatchRemainingSeconds.Value, networkMatchTimeLimitSeconds.Value);
                ApplyReactorActivationToScene(networkReactorActivated.Value);
            }
        }

        public override void OnNetworkDespawn()
        {
            // TODO: unsubscribe from sanity/monsterState OnValueChanged callbacks (Story 1 scaffold).

            networkSessionState.OnValueChanged -= HandleSessionStateChanged;
            networkReactorActivated.OnValueChanged -= HandleReactorActivatedChanged;
            networkObjectivePhase.OnValueChanged -= HandleObjectiveChanged;
            networkObjectiveStatus.OnValueChanged -= HandleObjectiveChanged;
            networkEvacuationSeconds.OnValueChanged -= HandleEvacuationSecondsChanged;
            networkRepairedMachines.OnValueChanged -= HandleRepairProgressChanged;
            networkRequiredRepairs.OnValueChanged -= HandleRepairProgressChanged;
            networkMatchGeneration.OnValueChanged -= HandleMatchGenerationChanged;
            networkMatchRemainingSeconds.OnValueChanged -= HandleMatchRemainingSecondsChanged;
            networkMatchTimeLimitSeconds.OnValueChanged -= HandleMatchTimeLimitChanged;
            latestEndMatchRoster.Clear();

            if (Instance == this)
            {
                Instance = null;
            }
        }

        /// <summary>Called by the Host to push a new sanity value from SanitySystem into replicated state.</summary>
        public void ServerSetSanity(float newValue)
        {
            // TODO: guard with IsServer, then assign sanity.Value = newValue.
        }

        /// <summary>Called by the Host to push a new monster state from MonsterFSM into replicated state.</summary>
        public void ServerSetMonsterState(MonsterState newState)
        {
            // TODO: Enemy (The Shade) state synchronization not yet implemented.
        }

        /// <summary>Client entry point for input: forwards a station interaction request to the Host.</summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestInteractRpc(RpcParams rpcParams = default)
        {
            // TODO: Task Ticket System synchronization not yet implemented.
        }

        /// <summary>
        /// Called only by GameManager, and only when it is Host-authoritative (see
        /// GameManager.IsHostAuthoritative), to replicate the session phase to every client.
        /// </summary>
        public void ServerSetSessionState(GameSessionState state)
        {
            if (!IsServer)
            {
                return;
            }

            networkSessionState.Value = state;

            if (state == GameSessionState.GameStart)
            {
                // A new session is starting: reset reactor, evac timer & shared machine repair progress
                networkReactorActivated.Value = false;
                networkStationCollapsed.Value = false;
                networkEvacuationSeconds.Value = 0f;
                networkMatchDurationSeconds.Value = 0f;
                lastReplicatedMatchRemainingSeconds = -1f;
                networkRepairedMachines.Value = 0;
                latestEndMatchRoster.Clear();
                if (GameManager.Instance != null)
                {
                    networkRequiredRepairs.Value = Mathf.Max(1, GameManager.Instance.RequiredRepairs);
                    ServerSetMatchCountdown(GameManager.Instance.MatchRemainingSeconds, GameManager.Instance.MatchTimeLimitSeconds, force: true);
                }
                networkMatchGeneration.Value++;
            }
        }

        /// <summary>
        /// Server-only: replicates the shared repaired machines counter to all peers (F-08).
        /// </summary>
        public void ServerSetRepairProgress(int repaired, int required)
        {
            if (!IsServer)
            {
                return;
            }

            networkRequiredRepairs.Value = Mathf.Max(1, required);
            networkRepairedMachines.Value = Mathf.Max(0, repaired);
            OnRepairProgressChanged?.Invoke(networkRepairedMachines.Value, networkRequiredRepairs.Value);
        }

        /// <summary>
        /// Client entry point when a living Survivor steps onto an unlocked Emergency Exit.
        /// Validates on the Host that exits are unlocked, requester is a living Survivor (not Shade/Downed),
        /// and is actually near an ExitZone before awarding Survivor Victory.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestExitExtractionRpc(Vector3 claimedExitPos, RpcParams rpcParams = default)
        {
            if (GameManager.Instance == null || !GameManager.Instance.AreEmergencyExitsUnlocked)
            {
                return;
            }

            ulong senderId = rpcParams.Receive.SenderClientId;
            if (NetworkManager == null || !NetworkManager.ConnectedClients.TryGetValue(senderId, out NetworkClient client)
                || client.PlayerObject == null)
            {
                return;
            }

            PlayerController player = client.PlayerObject.GetComponent<PlayerController>();
            if (player == null || player.IsMonster)
            {
                Debug.LogWarning($"[NetworkGameState] Rejected exit extraction from client {senderId}: not a Survivor.");
                return;
            }

            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                Debug.LogWarning($"[NetworkGameState] Rejected exit extraction from client {senderId}: Downed/Dead.");
                return;
            }

            // Validate sender is genuinely touching an ExitZone on the server
            ExitZone[] exits = FindObjectsByType<ExitZone>(FindObjectsInactive.Exclude);
            bool nearAnyExit = false;
            for (int i = 0; i < exits.Length; i++)
            {
                if (exits[i] == null) continue;
                if (exits[i].IsPointInsideOrNear(player.transform.position, 1.5f))
                {
                    nearAnyExit = true;
                    break;
                }
            }

            if (!nearAnyExit)
            {
                Debug.LogWarning($"[NetworkGameState] Rejected exit extraction from client {senderId}: player not near any ExitZone.");
                return;
            }

            GameManager.Instance.NotifySurvivorEscaped(player);
        }

        /// <summary>
        /// Called only by GameManager's Host-authoritative objective callbacks to replicate the current
        /// 2-phase objective (phase index + status) to every client.
        /// </summary>
        public void ServerSetObjective(int phase, ObjectiveStatus status)
        {
            if (!IsServer)
            {
                return;
            }

            networkObjectivePhase.Value = phase;
            networkObjectiveStatus.Value = status;
        }

        /// <summary>
        /// Called only by GameManager's Host-authoritative timer callback, once per Host tick, to
        /// replicate the remaining Evacuation Countdown seconds to every client.
        /// </summary>
        public void ServerSetEvacuationSeconds(float seconds)
        {
            if (!IsServer)
            {
                return;
            }

            float clamped = Mathf.Max(0f, seconds);
            float now = Time.unscaledTime;
            bool forceSync = clamped <= 0f || lastReplicatedEvacSeconds < 0f || Mathf.Abs(clamped - lastReplicatedEvacSeconds) >= 0.25f || now >= nextEvacNetSyncTime;
            if (forceSync && !Mathf.Approximately(networkEvacuationSeconds.Value, clamped))
            {
                lastReplicatedEvacSeconds = clamped;
                nextEvacNetSyncTime = now + 0.1f;
                networkEvacuationSeconds.Value = clamped;
            }
        }

        public void ServerSetMatchDuration(float seconds)
        {
            if (!IsServer)
            {
                return;
            }

            networkMatchDurationSeconds.Value = Mathf.Max(0f, seconds);
        }

        public void ServerSetStationCollapsed(bool collapsed)
        {
            if (!IsServer)
            {
                return;
            }

            networkStationCollapsed.Value = collapsed;
        }

        public void ServerSetMatchCountdown(float remainingSeconds, float timeLimitSeconds, bool force = false)
        {
            if (!IsServer)
            {
                return;
            }

            float limit = Mathf.Max(1f, timeLimitSeconds);
            if (!Mathf.Approximately(networkMatchTimeLimitSeconds.Value, limit))
            {
                networkMatchTimeLimitSeconds.Value = limit;
            }

            float clamped = Mathf.Clamp(remainingSeconds, 0f, limit);
            float now = Time.unscaledTime;
            float threshold = clamped <= 60f ? 0.15f : 0.45f;
            float interval = clamped <= 60f ? 0.15f : 0.45f;
            bool shouldSync = force
                || clamped <= 0f
                || lastReplicatedMatchRemainingSeconds < 0f
                || Mathf.Abs(clamped - lastReplicatedMatchRemainingSeconds) >= threshold
                || now >= nextMatchCountdownNetSyncTime;

            if (shouldSync && !Mathf.Approximately(networkMatchRemainingSeconds.Value, clamped))
            {
                lastReplicatedMatchRemainingSeconds = clamped;
                nextMatchCountdownNetSyncTime = now + interval;
                networkMatchRemainingSeconds.Value = clamped;
            }
        }

        public void ServerBroadcastSurvivalEvent(int eventKind, float valueSeconds)
        {
            if (!IsServer)
            {
                return;
            }

            NotifySurvivalEventClientRpc((byte)Mathf.Clamp(eventKind, 0, 255), valueSeconds);
        }

        [Rpc(SendTo.Everyone)]
        private void NotifySurvivalEventClientRpc(byte eventKind, float valueSeconds)
        {
            GameManager.Instance?.HandleSurvivalNotificationFromNetwork(eventKind, valueSeconds);
        }

        public void ServerBroadcastEndMatchRoster(string serializedRoster)
        {
            if (!IsServer || string.IsNullOrEmpty(serializedRoster))
            {
                return;
            }

            BroadcastEndMatchRosterRpc(serializedRoster);
        }

        [Rpc(SendTo.Everyone)]
        private void BroadcastEndMatchRosterRpc(string serializedRoster)
        {
            latestEndMatchRoster.Clear();
            if (!string.IsNullOrEmpty(serializedRoster))
            {
                string[] entries = serializedRoster.Split(';');
                for (int i = 0; i < entries.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(entries[i])) continue;
                    string[] parts = entries[i].Split('|');
                    if (parts.Length < 5) continue;

                    int.TryParse(parts[0], out int slot);
                    ulong.TryParse(parts[1], out ulong cid);
                    bool isMon = parts[4] == "1";

                    int score = 0;
                    bool isMvp = false;
                    string awardCode = TheLastSignal.Core.Scoring.MatchScoreCalculator.AwardNone;
                    int metricA = 0;
                    int metricB = 0;
                    int metricC = 0;
                    int downedCount = 0;
                    bool activatedReactor = false;
                    string grade = "C";

                    if (parts.Length >= 13)
                    {
                        int.TryParse(parts[5], out score);
                        isMvp = parts[6] == "1";
                        awardCode = string.IsNullOrEmpty(parts[7]) ? awardCode : parts[7];
                        int.TryParse(parts[8], out metricA);
                        int.TryParse(parts[9], out metricB);
                        int.TryParse(parts[10], out metricC);
                        if (int.TryParse(parts[11], out int flags))
                        {
                            activatedReactor = (flags & 1) != 0;
                            downedCount = flags >> 1;
                        }
                        grade = string.IsNullOrEmpty(parts[12]) ? "C" : parts[12];
                    }

                    latestEndMatchRoster.Add(new ReplicatedEndMatchEntry
                    {
                        SlotIndex = slot,
                        ClientId = cid,
                        RoleCode = parts[2],
                        StatusCode = parts[3],
                        IsMonster = isMon,
                        Score = score,
                        IsMvp = isMvp,
                        AwardCode = awardCode,
                        MetricA = metricA,
                        MetricB = metricB,
                        MetricC = metricC,
                        DownedCount = downedCount,
                        ActivatedReactor = activatedReactor,
                        Grade = grade
                    });
                }
            }

            TheLastSignal.UI.HUDManager.Instance?.RefreshEndMatchRosterIfVisible();
        }

        /// <summary>
        /// Client entry point for activating the Reactor Core console. The Host validates that the
        /// console isn't already activated, the session is actually in the Gameplay phase, and the
        /// requesting player is really within interaction range of the console (server-computed from
        /// the sender's own PlayerObject position — never trusts a client-supplied position) before
        /// applying the change. This is the ONLY path that may set networkReactorActivated.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestActivateReactorRpc(RpcParams rpcParams = default)
        {
            if (networkReactorActivated.Value)
            {
                return;
            }

            if (GameManager.Instance == null || GameManager.Instance.CurrentState != GameSessionState.Gameplay)
            {
                return;
            }

            if (GameManager.Instance.RepairedMachinesCount < GameManager.Instance.RequiredRepairs)
            {
                Debug.LogWarning($"[NetworkGameState] Rejected reactor activation: repairs {GameManager.Instance.RepairedMachinesCount}/{GameManager.Instance.RequiredRepairs} incomplete.");
                return;
            }

            ReactorCoreConsole console = ResolveReactorConsole();
            if (console == null)
            {
                return;
            }

            ulong senderId = rpcParams.Receive.SenderClientId;
            if (!IsSenderInRangeOfReactor(senderId, console))
            {
                Debug.LogWarning($"[NetworkGameState] Rejected reactor activation from client {senderId}: out of range.");
                return;
            }

            networkReactorActivated.Value = true;
            GameManager.Instance.RecordReactorActivatedBy(senderId);
            GameManager.Instance.NotifyReactorActivated();
        }

        /// <summary>
        /// Server-side range check supporting both the central reactor collider (via ClosestPoint)
        /// and any linked <see cref="ReactorCoreInteractionProxy"/> terminal.
        /// </summary>
        private bool IsSenderInRangeOfReactor(ulong clientId, ReactorCoreConsole console)
        {
            if (NetworkManager == null || !NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)
                || client.PlayerObject == null)
            {
                return false;
            }

            PlayerController player = client.PlayerObject.GetComponent<PlayerController>();
            if (player == null || player.IsMonster)
            {
                return false;
            }
            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                return false;
            }
            float range = player.InteractionRange + 1.2f;
            float sqrRange = range * range;
            Vector2 playerPos = client.PlayerObject.transform.position;

            if (IsWithinRange(playerPos, console.gameObject, sqrRange))
            {
                return true;
            }

            ReactorCoreConsole[] allConsoles = FindObjectsByType<ReactorCoreConsole>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allConsoles.Length; i++)
            {
                if (allConsoles[i] != null && IsWithinRange(playerPos, allConsoles[i].gameObject, sqrRange))
                {
                    return true;
                }
            }

            ReactorCoreInteractionProxy[] proxies = FindObjectsByType<ReactorCoreInteractionProxy>(FindObjectsSortMode.None);
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i] != null && IsWithinRange(playerPos, proxies[i].gameObject, sqrRange))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ApplyReactorActivationToScene(bool activated)
        {
            ReactorCoreConsole[] consoles = FindObjectsByType<ReactorCoreConsole>(FindObjectsInactive.Include);
            for (int i = 0; i < consoles.Length; i++)
            {
                consoles[i]?.ApplyNetworkActivation(activated);
            }
        }

        private static bool IsWithinRange(Vector2 playerPos, GameObject target, float sqrRange)
        {
            Collider2D col = target.GetComponent<Collider2D>();
            Vector2 targetPoint = col != null ? col.ClosestPoint(playerPos) : (Vector2)target.transform.position;
            return (playerPos - targetPoint).sqrMagnitude <= sqrRange;
        }

        private ReactorCoreConsole ResolveReactorConsole()
        {
            if (reactorConsoleCache == null)
            {
                reactorConsoleCache = FindAnyObjectByType<ReactorCoreConsole>();
            }

            return reactorConsoleCache;
        }

        private void HandleSessionStateChanged(GameSessionState previous, GameSessionState current)
        {
            if (current == GameSessionState.GameStart)
            {
                latestEndMatchRoster.Clear();
            }

            if (IsServer)
            {
                // The Host's own GameManager.SetState() already applied this locally before pushing it
                // here; re-applying its own echo would be redundant (harmless, but pointless).
                return;
            }

            GameManager.Instance?.ApplyReplicatedSessionState(current);
        }

        private void HandleReactorActivatedChanged(bool previous, bool current)
        {
            // No IsServer guard: unlike session state, nothing else updates the Host's own console
            // visuals/availability — this callback is the only path that ever does, on every peer.
            ApplyReactorActivationToScene(current);
        }

        private void HandleObjectiveChanged(int previous, int current)
        {
            if (IsServer)
            {
                return;
            }

            GameManager.Instance?.ApplyReplicatedObjective(networkObjectivePhase.Value, networkObjectiveStatus.Value);
        }

        private void HandleObjectiveChanged(ObjectiveStatus previous, ObjectiveStatus current)
        {
            if (IsServer)
            {
                return;
            }

            GameManager.Instance?.ApplyReplicatedObjective(networkObjectivePhase.Value, networkObjectiveStatus.Value);
        }

        private void HandleEvacuationSecondsChanged(float previous, float current)
        {
            if (IsServer)
            {
                return;
            }

            GameManager.Instance?.ApplyReplicatedEvacuationSeconds(current);
        }

        private void HandleRepairProgressChanged(int previous, int current)
        {
            if (!IsServer)
            {
                OnRepairProgressChanged?.Invoke(networkRepairedMachines.Value, networkRequiredRepairs.Value);
                GameManager.Instance?.ApplyReplicatedRepairProgress(networkRepairedMachines.Value, networkRequiredRepairs.Value);
            }
        }

        private void HandleMatchGenerationChanged(int previous, int current)
        {
            if (!IsServer)
            {
                GameManager.Instance?.ApplyMatchResetFromNetwork();
            }
        }

        private void HandleMatchRemainingSecondsChanged(float previous, float current)
        {
            if (!IsServer)
            {
                GameManager.Instance?.ApplyReplicatedMatchCountdown(current, networkMatchTimeLimitSeconds.Value);
            }
        }

        private void HandleMatchTimeLimitChanged(float previous, float current)
        {
            if (!IsServer)
            {
                GameManager.Instance?.ApplyReplicatedMatchCountdown(networkMatchRemainingSeconds.Value, current);
            }
        }
    }
}
