using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Environment
{
    public enum NodeBPowerRoute : byte
    {
        North_Airlock = 0,
        South_CargoHold = 1,
        West_MessHall = 2,
        East_VentShaft = 3,
        Blackout_Overload = 4
    }

    /// <summary>
    /// Zero-Sum Auxiliary Power Shunt Breaker Matrix at Node B Central Pedestal.
    /// Hardcore Survival Horror Mechanic:
    /// - Strictly ONLY 1 Cardinal Route can be powered at a time.
    /// - Powering one route forces the other 3 routes to lose power (corridor lights out, blast doors slam locked).
    /// - Limited fuse durability (3 switches max): Overload triggers a facility Blackout!
    /// - The Monster can smash the matrix in 1.0s to trigger instant blackout and isolate survivors.
    /// </summary>
    [RequireComponent(typeof(Collider2D), typeof(AudioSource))]
    public class NodeBJunctionTerminal : NetworkInteractableBase
    {
        [Header("Zero-Sum State")]
        [SerializeField] private NodeBPowerRoute activeRoute = NodeBPowerRoute.North_Airlock;
        [SerializeField] private int maxFuseSwitches = 3;
        [SerializeField] private int remainingFuseSwitches = 3;
        [SerializeField] private float survivorChannelDuration = 2.5f;
        [SerializeField] private float monsterChannelDuration = 1.0f;
        [SerializeField] private float emergencyResetDuration = 5.0f;

        [Header("Door References")]
        [SerializeField] private DoorController doorNorth;
        [SerializeField] private DoorController doorSouth;
        [SerializeField] private DoorController doorWest;
        [SerializeField] private DoorController doorEast;

        [Header("Light References")]
        [SerializeField] private Light2D keySpotlight;
        [SerializeField] private Light2D coreIndicatorLight;
        [SerializeField] private List<Light2D> northCorridorLights = new List<Light2D>();
        [SerializeField] private List<Light2D> southCorridorLights = new List<Light2D>();
        [SerializeField] private List<Light2D> westCorridorLights = new List<Light2D>();
        [SerializeField] private List<Light2D> eastCorridorLights = new List<Light2D>();
        [SerializeField] private List<Light2D> redNeonStrips = new List<Light2D>();

        private readonly List<TheLastSignal.Systems.Lighting.GameplayLightSource> northCorridorSources = new List<TheLastSignal.Systems.Lighting.GameplayLightSource>();
        private readonly List<TheLastSignal.Systems.Lighting.GameplayLightSource> southCorridorSources = new List<TheLastSignal.Systems.Lighting.GameplayLightSource>();
        private readonly List<TheLastSignal.Systems.Lighting.GameplayLightSource> westCorridorSources = new List<TheLastSignal.Systems.Lighting.GameplayLightSource>();
        private readonly List<TheLastSignal.Systems.Lighting.GameplayLightSource> eastCorridorSources = new List<TheLastSignal.Systems.Lighting.GameplayLightSource>();
        private Color initialKeySpotlightColor = Color.white;
        private bool hasInitialKeySpotlightColor = false;

        [Header("Audio Feedback")]
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private AudioClip clankClip;
        [SerializeField] private AudioClip arcFlashClip;
        [SerializeField] private AudioClip smashClip;
        [SerializeField] private AudioClip alarmClip;
        [SerializeField] private AudioClip humClip;

        // Network-authoritative replicated state
        private readonly NetworkVariable<NodeBPowerRoute> netActiveRoute = new NetworkVariable<NodeBPowerRoute>(
            NodeBPowerRoute.North_Airlock, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<int> netRemainingFuses = new NetworkVariable<int>(
            3, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<bool> netOpenActiveDoor = new NetworkVariable<bool>(
            true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public event Action OnHubStateChanged;

        // Channeling Runtime State
        private NodeBPowerRoute initialRoute;
        private PlayerController activeChanneler = null;
        private float channelProgress = 0f;
        private bool isChannelingAsMonster = false;
        private bool isChannelingReset = false;
        private Coroutine alarmCoroutine;
        private Coroutine sparksCoroutine;

        // In-world Progress Bar UI
        private GameObject progressCanvasGo;
        private Slider progressSlider;
        private Image progressFillImage;
        private TextMeshProUGUI progressText;

        public static NodeBJunctionTerminal ActiveInstance { get; private set; }

        public NodeBPowerRoute ActiveRoute => activeRoute;
        public int MaxFuseSwitches => maxFuseSwitches;
        public int RemainingFuseSwitches => remainingFuseSwitches;
        public bool IsBlackout => activeRoute == NodeBPowerRoute.Blackout_Overload;
        public bool IsChanneling => activeChanneler != null;

        public bool IsDoorPoweredByActiveRoute(DoorController door)
        {
            if (door == null || IsBlackout) return false;
            return (activeRoute == NodeBPowerRoute.North_Airlock && door == doorNorth) ||
                   (activeRoute == NodeBPowerRoute.South_CargoHold && door == doorSouth) ||
                   (activeRoute == NodeBPowerRoute.West_MessHall && door == doorWest) ||
                   (activeRoute == NodeBPowerRoute.East_VentShaft && door == doorEast);
        }

        private void Awake()
        {
            ActiveInstance = this;
            initialRoute = activeRoute;
            if (audioSource == null) audioSource = GetComponent<AudioSource>();
            if (audioSource != null)
            {
                TheLastSignal.Core.Audio.ProceduralAudioUtility.Configure3DSource(audioSource, 2.5f, 18.0f);
                audioSource.volume = 0.65f;
            }

            ResolveReferences();
            if (keySpotlight != null)
            {
                initialKeySpotlightColor = keySpotlight.color;
                hasInitialKeySpotlightColor = true;
            }
            bool isDedicated = TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer
                || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;
            if (!isDedicated)
            {
                CreateProceduralAudioClips();
                EnsureProgressBarUI();
            }
            ApplyPowerRoute(activeRoute, playAudio: false, alertMonster: false, openActiveDoor: true);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            netActiveRoute.OnValueChanged += HandleNetHubChanged;
            netRemainingFuses.OnValueChanged += HandleNetFusesChanged;
            netOpenActiveDoor.OnValueChanged += HandleNetDoorFlagChanged;

            if (IsServer)
            {
                netActiveRoute.Value = activeRoute;
                netRemainingFuses.Value = remainingFuseSwitches;
                netOpenActiveDoor.Value = true;
            }
            else
            {
                activeRoute = netActiveRoute.Value;
                remainingFuseSwitches = netRemainingFuses.Value;
                ApplyPowerRoute(activeRoute, playAudio: false, alertMonster: false, openActiveDoor: netOpenActiveDoor.Value);
                OnHubStateChanged?.Invoke();
            }
        }

        public override void OnNetworkDespawn()
        {
            if (ActiveInstance == this) ActiveInstance = null;
            netActiveRoute.OnValueChanged -= HandleNetHubChanged;
            netRemainingFuses.OnValueChanged -= HandleNetFusesChanged;
            netOpenActiveDoor.OnValueChanged -= HandleNetDoorFlagChanged;
            base.OnNetworkDespawn();
        }

        private void HandleNetHubChanged(NodeBPowerRoute prev, NodeBPowerRoute curr)
        {
            if (IsServer) return;
            activeRoute = curr;
            remainingFuseSwitches = netRemainingFuses.Value;
            ApplyPowerRoute(curr, playAudio: false, alertMonster: false, openActiveDoor: netOpenActiveDoor.Value);
            OnHubStateChanged?.Invoke();
        }

        private void HandleNetFusesChanged(int prev, int curr)
        {
            if (IsServer) return;
            remainingFuseSwitches = curr;
            OnHubStateChanged?.Invoke();
        }

        private void HandleNetDoorFlagChanged(bool prev, bool curr)
        {
            if (IsServer) return;
            ApplyPowerRoute(netActiveRoute.Value, playAudio: false, alertMonster: false, openActiveDoor: curr);
        }

        private void Start()
        {
            ResolveReferences();
            if (!IsNetworkSessionActive || IsServer)
            {
                ApplyPowerRoute(activeRoute, playAudio: false, alertMonster: false, openActiveDoor: true);
            }
        }

        private void Update()
        {
            HandleChannelingInput();
        }

        public override string GetInteractionPrompt()
        {
            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            if (isMonster)
            {
                return IsBlackout
                    ? TheLastSignal.Core.GameLocalization.Text("Trạm Điện Node B (Đã bị phá hủy)", "Node B Power Hub (Sabotaged)")
                    : TheLastSignal.Core.GameLocalization.Text("[E] Giữ 1.0s: Phá Hủy Trạm Điện Node B", "[E] Hold 1.0s: Sabotage Node B Power");
            }

            if (IsBlackout)
            {
                return TheLastSignal.Core.GameLocalization.Text("[E] Khởi Động Lại Cầu Chì Node B (MẤT ĐIỆN)", "[E] Restart Node B Breakers (BLACKOUT)");
            }

            return TheLastSignal.Core.GameLocalization.Text(
                $"[E] Bảng Điều Khiển Điện Node B [{GetRouteDisplayName(activeRoute)} | Cầu chì: {remainingFuseSwitches}/{maxFuseSwitches}]",
                $"[E] Node B Power Control [{GetRouteDisplayName(activeRoute)} | Fuses: {remainingFuseSwitches}/{maxFuseSwitches}]");
        }

        public override bool CanInteract(PlayerController player)
        {
            if (player == null) return false;
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return false;
            if (activeChanneler != null && activeChanneler != player) return false;

            bool isMonster = player.IsMonster;

            if (IsBlackout)
            {
                // In blackout, only survivors can crank the manual reset
                if (isMonster) return false;
            }

            Collider2D col = GetComponent<Collider2D>();
            if (col != null)
            {
                Vector2 closest = col.ClosestPoint(player.transform.position);
                float distSqr = (closest - (Vector2)player.transform.position).sqrMagnitude;
                float maxAllowed = Mathf.Max(player.InteractionRange + 0.8f, 2.5f);
                if (distSqr > maxAllowed * maxAllowed) return false;
            }

            return true;
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            if (player == null) return;

            if (!player.IsMonster)
            {
                NodeBPowerControlUI.GetOrCreate().Open(this, player);
                return;
            }

            if (activeChanneler != null) return;
            StartChanneling(player, true, IsBlackout);
        }

        private void StartChanneling(PlayerController player, bool asMonster, bool isReset)
        {
            activeChanneler = player;
            isChannelingAsMonster = asMonster;
            isChannelingReset = isReset;
            channelProgress = 0f;

            if (clankClip != null && audioSource != null)
            {
                audioSource.PlayOneShot(clankClip, 0.7f);
            }

            if (progressCanvasGo != null)
            {
                progressCanvasGo.SetActive(true);
                if (progressSlider != null) progressSlider.value = 0f;

                if (progressText != null)
                {
                    if (asMonster)
                    {
                        progressText.text = TheLastSignal.Core.GameLocalization.Text(
                            "ĐANG PHÁ HỦY CẦU DAO (0%)...",
                            "SABOTAGING BREAKER (0%)...");
                        progressText.color = new Color(1f, 0.25f, 0.15f);
                    }
                    else if (isReset)
                    {
                        progressText.text = TheLastSignal.Core.GameLocalization.Text(
                            "ĐANG KHỞI ĐỘNG LẠI THỦ CÔNG (0%)...",
                            "CRANKING MANUAL RESET (0%)...");
                        progressText.color = new Color(1f, 0.85f, 0.2f);
                    }
                    else
                    {
                        NodeBPowerRoute next = GetNextRoute(activeRoute);
                        progressText.text = TheLastSignal.Core.GameLocalization.Text(
                            $"ĐANG GẠT CẦU CHÌ -> {GetRouteDisplayName(next)} (0%)...",
                            $"SWITCHING FUSE -> {GetRouteDisplayName(next)} (0%)...");
                        progressText.color = new Color(0.25f, 0.9f, 1f);
                    }
                }

                if (progressFillImage != null)
                {
                    progressFillImage.color = asMonster ? new Color(0.9f, 0.2f, 0.1f, 0.9f)
                        : (isReset ? new Color(1.0f, 0.8f, 0.2f, 0.9f) : new Color(0.2f, 0.85f, 1f, 0.9f));
                }
            }

            Debug.Log($"<color=yellow>[NodeBJunctionTerminal]</color> {(asMonster ? "Monster" : "Survivor")} started channeling.");
        }

        private void HandleChannelingInput()
        {
            if (activeChanneler == null) return;

            // 1. Proximity check
            Collider2D col = GetComponent<Collider2D>();
            Vector2 closest = col != null ? col.ClosestPoint(activeChanneler.transform.position) : (Vector2)transform.position;
            float distSqr = (closest - (Vector2)activeChanneler.transform.position).sqrMagnitude;
            float maxAllowedDist = Mathf.Max(activeChanneler.InteractionRange + 0.8f, 2.5f);

            if (distSqr > maxAllowedDist * maxAllowedDist)
            {
                CancelChanneling();
                return;
            }

            // 2. Key hold & pause/alive/stun guard
            if (PauseMenuUI.IsPaused || SurvivorChatUI.IsTyping || activeChanneler.IsMovementLocked)
            {
                CancelChanneling();
                return;
            }
            if (activeChanneler.TryGetComponent(out ShadeStunState stun) && stun.IsStunned)
            {
                CancelChanneling();
                return;
            }
            if (activeChanneler.TryGetComponent(out PlayerHealth chHealth) && !chHealth.IsAlive)
            {
                CancelChanneling();
                return;
            }

            bool isHoldingE = false;
#if ENABLE_INPUT_SYSTEM
            if (UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Keyboard.current.eKey.isPressed)
            {
                isHoldingE = true;
            }
#endif

            if (!isHoldingE)
            {
                CancelChanneling();
                return;
            }

            // 3. Progress computation
            float duration = isChannelingAsMonster ? monsterChannelDuration : (isChannelingReset ? emergencyResetDuration : survivorChannelDuration);
            channelProgress += Time.deltaTime;

            float pct = Mathf.Clamp01(channelProgress / duration);
            if (progressSlider != null) progressSlider.value = pct;

            if (progressText != null)
            {
                int p = Mathf.RoundToInt(pct * 100f);
                if (isChannelingAsMonster)
                    progressText.text = TheLastSignal.Core.GameLocalization.Text($"ĐANG PHÁ HỦY CẦU DAO ({p}%)...", $"SABOTAGING BREAKER ({p}%)...");
                else if (isChannelingReset)
                    progressText.text = TheLastSignal.Core.GameLocalization.Text($"ĐANG KHỞI ĐỘNG LẠI THỦ CÔNG ({p}%)...", $"CRANKING MANUAL RESET ({p}%)...");
                else
                {
                    NodeBPowerRoute next = GetNextRoute(activeRoute);
                    progressText.text = TheLastSignal.Core.GameLocalization.Text(
                        $"ĐANG GẠT CẦU CHÌ -> {GetRouteDisplayName(next)} ({p}%)...",
                        $"SWITCHING FUSE -> {GetRouteDisplayName(next)} ({p}%)...");
                }
            }

            if (channelProgress >= duration)
            {
                CompleteChanneling();
            }
        }

        private void CompleteChanneling()
        {
            if (progressCanvasGo != null) progressCanvasGo.SetActive(false);

            bool asMonster = isChannelingAsMonster;
            bool isReset = isChannelingReset;
            activeChanneler = null;

            if (!IsNetworkSessionActive || IsServer)
            {
                if (asMonster) TriggerBlackout(isSabotage: true);
                else if (isReset) ResetFromBlackout();
                else SwitchToNextRoute();
            }
            else if (IsSpawned)
            {
                if (asMonster) RequestSmashHubServerRpc();
                else if (isReset) RequestResetBlackoutServerRpc();
            }
        }

        private void CancelChanneling()
        {
            if (progressCanvasGo != null) progressCanvasGo.SetActive(false);
            activeChanneler = null;
            channelProgress = 0f;
            Debug.Log("[NodeBJunctionTerminal] Channeling cancelled.");
        }

        private void SwitchToNextRoute()
        {
            if (remainingFuseSwitches <= 0)
            {
                TriggerBlackout(isSabotage: false);
                return;
            }

            remainingFuseSwitches--;
            NodeBPowerRoute nextRoute = GetNextRoute(activeRoute);
            ServerCommitRoute(nextRoute, openActiveDoor: true, playAudio: true, alertMonster: true);
        }

        private void ServerCommitRoute(NodeBPowerRoute nextRoute, bool openActiveDoor, bool playAudio, bool alertMonster)
        {
            activeRoute = nextRoute;
            if (IsNetworkSessionActive && IsSpawned && IsServer)
            {
                netRemainingFuses.Value = remainingFuseSwitches;
                netOpenActiveDoor.Value = openActiveDoor;
                netActiveRoute.Value = activeRoute;
                if (playAudio)
                {
                    PlayHubAudioEventClientRpc(0);
                }
            }
            ApplyPowerRoute(activeRoute, playAudio: !IsNetworkSessionActive && playAudio, alertMonster: alertMonster, openActiveDoor: openActiveDoor);
            OnHubStateChanged?.Invoke();
        }

        private Coroutine sabotageEscapeWindowCoroutine;

        private void TriggerBlackout(bool isSabotage)
        {
            NodeBPowerRoute previousRoute = activeRoute;
            activeRoute = NodeBPowerRoute.Blackout_Overload;
            remainingFuseSwitches = 0;

            if (IsNetworkSessionActive && IsSpawned && IsServer)
            {
                netRemainingFuses.Value = 0;
                netOpenActiveDoor.Value = false;
                netActiveRoute.Value = NodeBPowerRoute.Blackout_Overload;
                PlayHubAudioEventClientRpc(isSabotage ? (byte)2 : (byte)3);
            }
            else
            {
                PlayBlackoutLocalFx(isSabotage);
            }

            Debug.Log(isSabotage
                ? "<color=red>[NodeBJunctionTerminal] MONSTER SABOTAGE! Breaker smashed, facility blackout!</color>"
                : "<color=red>[NodeBJunctionTerminal] FUSE OVERLOAD BLOWOUT! Matrix tripped, total blackout!</color>");

            ApplyPowerRoute(activeRoute, playAudio: false, alertMonster: true);

            // Prevent trapping The Shade inside Node B after sabotage: keep 1 non-Airlock escape door open for 5s
            if (isSabotage && (!IsNetworkSessionActive || IsServer))
            {
                DoorController escapeDoor = ResolveSabotageEscapeDoor(previousRoute);
                if (escapeDoor != null)
                {
                    escapeDoor.SetState(DoorState.Open);
                    if (sabotageEscapeWindowCoroutine != null) StopCoroutine(sabotageEscapeWindowCoroutine);
                    sabotageEscapeWindowCoroutine = StartCoroutine(CloseSabotageEscapeDoorAfterDelay(escapeDoor, 5.0f));
                }
            }

            OnHubStateChanged?.Invoke();
        }

        private DoorController ResolveSabotageEscapeDoor(NodeBPowerRoute previousRoute)
        {
            DoorController preferred = previousRoute switch
            {
                NodeBPowerRoute.South_CargoHold => doorSouth,
                NodeBPowerRoute.West_MessHall => doorWest,
                NodeBPowerRoute.East_VentShaft => doorEast,
                _ => null
            };
            if (preferred != null) return preferred;
            if (doorSouth != null) return doorSouth;
            if (doorWest != null) return doorWest;
            if (doorEast != null) return doorEast;
            return null;
        }

        private IEnumerator CloseSabotageEscapeDoorAfterDelay(DoorController door, float delaySeconds)
        {
            yield return new WaitForSeconds(delaySeconds);
            if (IsBlackout && door != null && (!IsNetworkSessionActive || IsServer))
            {
                door.SetState(DoorState.Closed);
            }
            sabotageEscapeWindowCoroutine = null;
        }

        private void ResetFromBlackout()
        {
            StopLocalFxCoroutines();
            if (sabotageEscapeWindowCoroutine != null)
            {
                StopCoroutine(sabotageEscapeWindowCoroutine);
                sabotageEscapeWindowCoroutine = null;
            }
            if (keySpotlight != null && hasInitialKeySpotlightColor)
            {
                keySpotlight.color = initialKeySpotlightColor;
            }
            remainingFuseSwitches = maxFuseSwitches > 0 ? maxFuseSwitches : 3;
            NodeBPowerRoute target = NodeBPowerRoute.North_Airlock;

            if (IsNetworkSessionActive && IsSpawned && IsServer)
            {
                netRemainingFuses.Value = remainingFuseSwitches;
                netOpenActiveDoor.Value = true;
                netActiveRoute.Value = target;
                PlayHubAudioEventClientRpc(1);
            }
            else
            {
                PlaySound(clankClip);
            }

            ApplyPowerRoute(target, playAudio: !IsNetworkSessionActive, alertMonster: false, openActiveDoor: true);
            OnHubStateChanged?.Invoke();
            Debug.Log("<color=green>[NodeBJunctionTerminal] Emergency power hand-cranked. Reserve route active: NORTH.</color>");
        }

        public void PlayClickAudio()
        {
            PlaySound(clankClip);
        }

        public void SelectRouteFromUI(NodeBPowerRoute targetRoute)
        {
            if (IsBlackout || targetRoute == activeRoute || targetRoute == NodeBPowerRoute.Blackout_Overload) return;

            if (IsNetworkSessionActive && IsSpawned && !IsServer)
            {
                RequestSelectRouteServerRpc(targetRoute);
                return;
            }

            if (remainingFuseSwitches <= 0)
            {
                TriggerBlackout(isSabotage: false);
                return;
            }

            remainingFuseSwitches--;
            ServerCommitRoute(targetRoute, openActiveDoor: true, playAudio: true, alertMonster: true);
        }

        public void ResetFromBlackoutFromUI()
        {
            if (!IsBlackout) return;

            if (IsNetworkSessionActive && IsSpawned && !IsServer)
            {
                RequestResetBlackoutServerRpc();
                return;
            }

            ResetFromBlackout();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestSelectRouteServerRpc(NodeBPowerRoute targetRoute, RpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (IsBlackout) return;
            if (!Enum.IsDefined(typeof(NodeBPowerRoute), targetRoute) || targetRoute == NodeBPowerRoute.Blackout_Overload) return;
            if (targetRoute == activeRoute) return;
            if (!TryGetPlayerByClientId(rpcParams.Receive.SenderClientId, out PlayerController player)) return;
            if (player.IsMonster) return;
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return;
            if (!IsWithinInteractionRange(player, Mathf.Max(player.InteractionRange + 1.2f, 3.4f))) return;

            if (remainingFuseSwitches <= 0)
            {
                TriggerBlackout(isSabotage: false);
                return;
            }

            remainingFuseSwitches--;
            ServerCommitRoute(targetRoute, openActiveDoor: true, playAudio: true, alertMonster: true);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestResetBlackoutServerRpc(RpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (!IsBlackout) return;
            if (!TryGetPlayerByClientId(rpcParams.Receive.SenderClientId, out PlayerController player)) return;
            if (player.IsMonster) return;
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return;
            if (!IsWithinInteractionRange(player, Mathf.Max(player.InteractionRange + 1.2f, 3.4f))) return;

            ResetFromBlackout();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestSmashHubServerRpc(RpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (IsBlackout) return;
            if (!TryGetPlayerByClientId(rpcParams.Receive.SenderClientId, out PlayerController player)) return;
            if (!player.IsMonster) return;
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return;
            if (!IsWithinInteractionRange(player, Mathf.Max(player.InteractionRange + 0.8f, 2.5f))) return;

            TriggerBlackout(isSabotage: true);
        }

        [ClientRpc]
        private void PlayHubAudioEventClientRpc(byte eventType)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            switch (eventType)
            {
                case 0: // Switch route
                    PlaySound(arcFlashClip);
                    PlaySound(humClip);
                    break;
                case 1: // Blackout reset
                    PlaySound(clankClip);
                    PlaySound(arcFlashClip);
                    PlaySound(humClip);
                    break;
                case 2: // Monster sabotage
                    PlayBlackoutLocalFx(isSabotage: true);
                    break;
                case 3: // Fuse overload
                    PlayBlackoutLocalFx(isSabotage: false);
                    break;
            }
        }

        private void PlayBlackoutLocalFx(bool isSabotage)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            PlaySound(isSabotage ? smashClip : arcFlashClip);
            StopLocalFxCoroutines();
            if (sabotageEscapeWindowCoroutine != null)
            {
                StopCoroutine(sabotageEscapeWindowCoroutine);
                sabotageEscapeWindowCoroutine = null;
            }
            if (keySpotlight != null && hasInitialKeySpotlightColor)
            {
                keySpotlight.color = initialKeySpotlightColor;
            }
            alarmCoroutine = StartCoroutine(AlarmRoutine());
            sparksCoroutine = StartCoroutine(ArcFlashSparksRoutine());
        }

        private void StopLocalFxCoroutines()
        {
            if (alarmCoroutine != null) { StopCoroutine(alarmCoroutine); alarmCoroutine = null; }
            if (sparksCoroutine != null) { StopCoroutine(sparksCoroutine); sparksCoroutine = null; }
        }

        public void ApplyPowerRoute(NodeBPowerRoute route, bool playAudio, bool alertMonster, bool openActiveDoor = true)
        {
            activeRoute = route;

            if (doorNorth == null || (northCorridorLights.Count == 0 && northCorridorSources.Count == 0))
            {
                ResolveReferences();
            }

            // 1. Resolve Door States only on authoritative Host/Server (DoorController replicates to clients).
            if (!IsNetworkSessionActive || IsServer)
            {
                if (doorNorth != null) doorNorth.SetState(openActiveDoor && route == NodeBPowerRoute.North_Airlock ? DoorState.Open : DoorState.Closed);
                if (doorSouth != null) doorSouth.SetState(openActiveDoor && route == NodeBPowerRoute.South_CargoHold ? DoorState.Open : DoorState.Closed);
                if (doorWest != null) doorWest.SetState(openActiveDoor && route == NodeBPowerRoute.West_MessHall ? DoorState.Open : DoorState.Closed);
                if (doorEast != null) doorEast.SetState(openActiveDoor && route == NodeBPowerRoute.East_VentShaft ? DoorState.Open : DoorState.Closed);
            }

            // 2. Resolve Corridor Lights (Only active route is illuminated; other 3 are PITCH-BLACK)
            SetLightsActive(northCorridorLights, northCorridorSources, route == NodeBPowerRoute.North_Airlock);
            SetLightsActive(southCorridorLights, southCorridorSources, route == NodeBPowerRoute.South_CargoHold);
            SetLightsActive(westCorridorLights, westCorridorSources, route == NodeBPowerRoute.West_MessHall);
            SetLightsActive(eastCorridorLights, eastCorridorSources, route == NodeBPowerRoute.East_VentShaft);

            // 3. Central Console Visuals
            if (coreIndicatorLight != null)
            {
                switch (route)
                {
                    case NodeBPowerRoute.North_Airlock:
                        coreIndicatorLight.color = new Color(0.15f, 0.90f, 1.0f, 1f); // Cyan
                        coreIndicatorLight.intensity = 0.75f;
                        break;
                    case NodeBPowerRoute.South_CargoHold:
                        coreIndicatorLight.color = new Color(1.0f, 0.65f, 0.15f, 1f); // Amber / Logistics
                        coreIndicatorLight.intensity = 0.75f;
                        break;
                    case NodeBPowerRoute.West_MessHall:
                        coreIndicatorLight.color = new Color(1.0f, 0.85f, 0.35f, 1f); // Warm Gold
                        coreIndicatorLight.intensity = 0.75f;
                        break;
                    case NodeBPowerRoute.East_VentShaft:
                        coreIndicatorLight.color = new Color(0.20f, 0.95f, 0.75f, 1f); // Emerald Teal
                        coreIndicatorLight.intensity = 0.75f;
                        break;
                    case NodeBPowerRoute.Blackout_Overload:
                        coreIndicatorLight.color = new Color(1.0f, 0.15f, 0.10f, 1f); // Warning Crimson
                        coreIndicatorLight.intensity = 1.1f;
                        break;
                }
            }

            if (keySpotlight != null)
            {
                if (route == NodeBPowerRoute.Blackout_Overload)
                {
                    keySpotlight.intensity = 0.0f; // Spotlight dies in blackout!
                }
                else
                {
                    if (hasInitialKeySpotlightColor) keySpotlight.color = initialKeySpotlightColor;
                    keySpotlight.intensity = (remainingFuseSwitches <= 1) ? 1.0f : 1.75f;
                }
            }

            // 4. Audio Feedback
            if (playAudio)
            {
                if (arcFlashClip != null)
                {
                    TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayWorldOneShot(arcFlashClip, transform.position, 0.56f, 1f, 2.5f, 18.0f);
                }
                if (humClip != null)
                {
                    TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayWorldOneShot(humClip, transform.position, 0.35f, 1f, 2.5f, 18.0f);
                }
            }

            // 5. Monster Alert (Noise detection)
            if (alertMonster)
            {
                AlertNearbyMonsters();
            }

            Debug.Log($"<color=cyan>[NodeBJunctionTerminal]</color> Shunted power to: {route}. Doors & lights updated across all 4 corridors.");
        }

        private static void SetLightsActive(
            List<Light2D> lights,
            List<TheLastSignal.Systems.Lighting.GameplayLightSource> sources,
            bool active)
        {
            if (lights != null)
            {
                foreach (var l in lights)
                {
                    if (l == null) continue;
                    l.enabled = active;
                    if (l.TryGetComponent(out TheLastSignal.Systems.Lighting.GameplayLightSource gameplayLight))
                    {
                        gameplayLight.ServerSetEnabled(active);
                    }
                }
            }
            if (sources != null)
            {
                foreach (var src in sources)
                {
                    if (src != null) src.ServerSetEnabled(active);
                }
            }
        }

        private void AlertNearbyMonsters()
        {
            // Loud arc flash & mechanical noise informs nearby monsters of survivor activity
            TheLastSignal.Entities.Monster.ShadeAIController.NotifyNoise(transform.position, 24.0f);
            Debug.LogWarning("[NodeBJunctionTerminal] Breaker arc flash & noise emitted at Node B!");
        }

        /// <summary>Restores Node B power matrix and fuse charges on session restart.</summary>
        public void ResetTerminal()
        {
            if (NodeBPowerControlUI.Instance != null && NodeBPowerControlUI.Instance.IsOpen)
            {
                NodeBPowerControlUI.Instance.Close();
            }

            if (activeChanneler != null)
            {
                CancelChanneling();
            }

            StopLocalFxCoroutines();
            if (sabotageEscapeWindowCoroutine != null)
            {
                StopCoroutine(sabotageEscapeWindowCoroutine);
                sabotageEscapeWindowCoroutine = null;
            }
            if (keySpotlight != null && hasInitialKeySpotlightColor)
            {
                keySpotlight.color = initialKeySpotlightColor;
            }
            remainingFuseSwitches = maxFuseSwitches;
            if (IsNetworkSessionActive && IsSpawned && IsServer)
            {
                netRemainingFuses.Value = remainingFuseSwitches;
                netOpenActiveDoor.Value = true;
                netActiveRoute.Value = initialRoute;
            }
            ApplyPowerRoute(initialRoute, playAudio: false, alertMonster: false, openActiveDoor: true);
            OnHubStateChanged?.Invoke();
        }

        private IEnumerator AlarmRoutine()
        {
            if (alarmClip == null || audioSource == null) yield break;
            audioSource.PlayOneShot(alarmClip, 0.8f);
            yield return new WaitForSeconds(3.0f);
        }

        private IEnumerator ArcFlashSparksRoutine()
        {
            if (keySpotlight == null) yield break;
            for (int i = 0; i < 4; i++)
            {
                keySpotlight.intensity = 2.8f;
                keySpotlight.color = new Color(1f, 0.95f, 0.5f, 1f);
                yield return new WaitForSeconds(0.06f);
                keySpotlight.intensity = 0.1f;
                keySpotlight.color = new Color(1f, 0.1f, 0.1f, 1f);
                yield return new WaitForSeconds(0.08f);
            }
            keySpotlight.intensity = 0.0f;
        }

        private NodeBPowerRoute GetNextRoute(NodeBPowerRoute current)
        {
            switch (current)
            {
                case NodeBPowerRoute.North_Airlock: return NodeBPowerRoute.South_CargoHold;
                case NodeBPowerRoute.South_CargoHold: return NodeBPowerRoute.West_MessHall;
                case NodeBPowerRoute.West_MessHall: return NodeBPowerRoute.East_VentShaft;
                case NodeBPowerRoute.East_VentShaft: return NodeBPowerRoute.North_Airlock;
                default: return NodeBPowerRoute.North_Airlock;
            }
        }

        private string GetRouteDisplayName(NodeBPowerRoute route)
        {
            switch (route)
            {
                case NodeBPowerRoute.North_Airlock: return TheLastSignal.Core.GameLocalization.Text("BẮC (Khí Áp)", "NORTH (Airlock)");
                case NodeBPowerRoute.South_CargoHold: return TheLastSignal.Core.GameLocalization.Text("NAM (Kho Hàng)", "SOUTH (Cargo Hold)");
                case NodeBPowerRoute.West_MessHall: return TheLastSignal.Core.GameLocalization.Text("TÂY (Nhà Ăn)", "WEST (Mess Hall)");
                case NodeBPowerRoute.East_VentShaft: return TheLastSignal.Core.GameLocalization.Text("ĐÔNG (Hành Lang Gió)", "EAST (Vent Shaft)");
                case NodeBPowerRoute.Blackout_Overload: return TheLastSignal.Core.GameLocalization.Text("MẤT ĐIỆN TOÀN KHU", "SECTOR BLACKOUT");
                default: return route.ToString();
            }
        }

        private void PlaySound(AudioClip clip)
        {
            if (audioSource != null && clip != null)
            {
                audioSource.PlayOneShot(clip, 0.75f);
            }
        }

        private void ResolveReferences()
        {
            // Resolve 4 Doors
            if (doorNorth == null) doorNorth = GameObject.Find("Door_Airlock_South")?.GetComponent<DoorController>();
            if (doorSouth == null) doorSouth = GameObject.Find("Door_CargoHold_North")?.GetComponent<DoorController>();
            if (doorWest == null) doorWest = GameObject.Find("Door_MessHall")?.GetComponent<DoorController>();
            if (doorEast == null) doorEast = GameObject.Find("Door_VentShaft")?.GetComponent<DoorController>();

            // Resolve Central Lights
            if (keySpotlight == null) keySpotlight = GameObject.Find("Light_NodeB_Junction_KeySpot")?.GetComponent<Light2D>();
            if (coreIndicatorLight == null) coreIndicatorLight = GameObject.Find("Light_NodeB_Junction_CoreLED")?.GetComponent<Light2D>();

            // Resolve Corridor Lights
            CollectLights(northCorridorLights, northCorridorSources, "Light_Corridor_N_1", "Light_Corridor_N_2", "Light_Door_N_L", "Light_Door_N_R", "Light_Sign_Airlock");
            CollectLights(southCorridorLights, southCorridorSources, "Light_Corridor_S_1", "Light_Corridor_S_2", "Light_Door_S_L", "Light_Door_S_R", "Light_Sign_CargoHold");
            CollectLights(westCorridorLights, westCorridorSources, "Light_Corridor_W_1", "Light_Corridor_W_2", "Light_Door_W_T", "Light_Door_W_B", "Light_Sign_MessHall");
            CollectLights(eastCorridorLights, eastCorridorSources, "Light_Corridor_E_1", "Light_Corridor_E_2", "Light_Door_E_T", "Light_Door_E_B", "Light_Sign_VentShaft");

            // Resolve Red Neon Strips
            redNeonStrips.Clear();
            var lightingRoot = GameObject.Find("Lighting");
            if (lightingRoot != null)
            {
                for (int i = 0; i < lightingRoot.transform.childCount; i++)
                {
                    var child = lightingRoot.transform.GetChild(i);
                    if (child.name.StartsWith("Light_NodeB_RedNeonStrip_"))
                    {
                        var l = child.GetComponent<Light2D>();
                        if (l != null) redNeonStrips.Add(l);
                    }
                }
            }
        }

        private static void CollectLights(
            List<Light2D> targetList,
            List<TheLastSignal.Systems.Lighting.GameplayLightSource> sourceList,
            params string[] names)
        {
            targetList.Clear();
            sourceList.Clear();
            foreach (var n in names)
            {
                var go = GameObject.Find(n);
                if (go == null) continue;
                var l = go.GetComponent<Light2D>();
                if (l != null) targetList.Add(l);
                var gls = go.GetComponent<TheLastSignal.Systems.Lighting.GameplayLightSource>();
                if (gls != null) sourceList.Add(gls);
            }
        }

        private void EnsureProgressBarUI()
        {
            if (progressCanvasGo != null) return;

            Transform existing = transform.Find("Progress_Canvas");
            if (existing != null)
            {
                progressCanvasGo = existing.gameObject;
                progressSlider = progressCanvasGo.GetComponentInChildren<Slider>();
                progressText = progressCanvasGo.GetComponentInChildren<TextMeshProUGUI>();
                progressFillImage = progressSlider != null && progressSlider.fillRect != null ? progressSlider.fillRect.GetComponent<Image>() : null;
                progressCanvasGo.SetActive(false);
                return;
            }

            // Create Canvas
            progressCanvasGo = new GameObject("Progress_Canvas");
            progressCanvasGo.transform.SetParent(transform, false);
            progressCanvasGo.transform.localPosition = new Vector3(0f, 1.25f, 0f);

            Canvas canvas = progressCanvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingLayerName = "Obstacles";
            canvas.sortingOrder = 25;

            RectTransform rtCanvas = progressCanvasGo.GetComponent<RectTransform>();
            rtCanvas.sizeDelta = new Vector2(240, 48);
            rtCanvas.localScale = new Vector3(0.012f, 0.012f, 1f);

            // Background Slider
            GameObject sliderGo = new GameObject("Slider");
            sliderGo.transform.SetParent(progressCanvasGo.transform, false);
            RectTransform rtSlider = sliderGo.AddComponent<RectTransform>();
            rtSlider.sizeDelta = new Vector2(220, 18);
            rtSlider.anchoredPosition = new Vector2(0, -8);

            progressSlider = sliderGo.AddComponent<Slider>();
            progressSlider.minValue = 0f;
            progressSlider.maxValue = 1f;
            progressSlider.value = 0f;

            Image bgImg = sliderGo.AddComponent<Image>();
            bgImg.color = new Color(0.1f, 0.12f, 0.15f, 0.85f);

            // Fill Area
            GameObject fillArea = new GameObject("Fill Area");
            fillArea.transform.SetParent(sliderGo.transform, false);
            RectTransform rtFillArea = fillArea.AddComponent<RectTransform>();
            rtFillArea.sizeDelta = new Vector2(216, 14);

            GameObject fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            RectTransform rtFill = fill.AddComponent<RectTransform>();
            rtFill.sizeDelta = new Vector2(0, 0);

            progressFillImage = fill.AddComponent<Image>();
            progressFillImage.color = new Color(0.2f, 0.85f, 1f, 0.95f);
            progressSlider.fillRect = rtFill;

            // Action Text
            GameObject textGo = new GameObject("Text_Action");
            textGo.transform.SetParent(progressCanvasGo.transform, false);
            RectTransform rtText = textGo.AddComponent<RectTransform>();
            rtText.sizeDelta = new Vector2(240, 24);
            rtText.anchoredPosition = new Vector2(0, 16);

            progressText = textGo.AddComponent<TextMeshProUGUI>();
            var sharedFont = TheLastSignal.UI.VietnameseUiFontUtility.GetSharedFont();
            if (sharedFont != null) progressText.font = sharedFont;
            progressText.text = TheLastSignal.Core.GameLocalization.Text(
                "ĐANG GẠT CẦU CHÌ CHUYỂN MẠCH...",
                "SWITCHING POWER FUSE...");
            progressText.fontSize = 14;
            progressText.fontStyle = FontStyles.Bold;
            progressText.alignment = TextAlignmentOptions.Center;
            progressText.color = new Color(0.3f, 0.9f, 1f, 1f);

            progressCanvasGo.SetActive(false);
        }

        private void CreateProceduralAudioClips()
        {
            if (clankClip == null) clankClip = GenerateToneClip("BreakerClank", 180, 0.25f, isPercussive: true);
            if (arcFlashClip == null) arcFlashClip = GenerateToneClip("ArcFlash", 360, 0.40f, isPercussive: true);
            if (smashClip == null) smashClip = GenerateToneClip("BreakerSmash", 90, 0.45f, isPercussive: true);
            if (alarmClip == null) alarmClip = GenerateToneClip("AlarmBuzzer", 520, 0.8f, isPercussive: false);
            if (humClip == null) humClip = GenerateToneClip("PowerHum", 60, 1.0f, isPercussive: false);
        }

        private static AudioClip GenerateToneClip(string name, float freq, float length, bool isPercussive)
        {
            int sampleRate = 44100;
            int samples = (int)(sampleRate * length);
            float[] data = new float[samples];
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float envelope = isPercussive ? Mathf.Exp(-t * 8f) : Mathf.Sin(Mathf.Min(1f, (t / length) * 6f) * Mathf.PI * 0.5f);
                float wave = Mathf.Sin(2f * Mathf.PI * freq * t) * 0.7f + Mathf.Sin(4f * Mathf.PI * freq * t) * 0.3f;
                if (isPercussive)
                {
                    lp = lp * 0.68f + TheLastSignal.Core.Audio.ProceduralAudioUtility.HashNoise(i, 913u) * 0.32f;
                    wave += lp * 0.25f;
                }
                data[i] = wave * envelope * 0.4f;
            }

            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.005f, 0.025f, 0.78f);
        }
    }
}
